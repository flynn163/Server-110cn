#!/usr/bin/env python3
"""
110CN 协议与函数知识库全量构建管线 (build_knowledge_db.py)

数据源（全部只读）:
  1. DNF.exe (110CN 重建版 64位 PE, ImageBase=0x140000000)
     - 官方枚举名表: ENUM_CMDPACKET (2163), ENUM_NOTIPACKET (2475) [自动静态解密]
     - ACK 注册器: 0x45c8ee0, 0x45c8f20, 0x45cb510, 0x45cb7f0 (E8 + E9)
     - Notice 注册器: 0x45c8fd0, 0x45c9010, 0x45cc280, 0x45cc560 (E8 + E9)
     - C2S 发包入口: 0x591da00 (BeginPacket)
  2. 110CN 服务端源码 (Server/src)
     - Client110PacketCodec.cs (TrimKnownC2SPadding 逻辑长度)
     - Client110PacketCrypto.cs (14 槽加密算法与 BlockSize)
     - GameplayRoutes.cs (CreateClient110BridgeRoutes 挂载图) & 各模块路由
  3. 已有逆向资产 (index-110cn/*.json)
     - protocol-index-110cn.json
     - symbols-110cn-export.json
     - spec-m0-bakal-raid.json
     - spec-m0-legion-prebakal.json
  4. 人工精标覆盖层: overrides/*.json (最高优先级，只读不改)

产出（位于脚本同目录 docs/110CN/protocol-db/）:
  - dnf110_knowledge.db
  - exports/packets.jsonl
  - exports/functions.jsonl
  - exports/flows.jsonl
  - README.md
"""

from __future__ import annotations

import argparse
import bisect
import datetime
import json
import os
import re
import sqlite3
import struct
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

from capstone import CS_ARCH_X86, CS_MODE_64, Cs

# ---------------------------------------------------------------------------
# 路径与常量配置
# ---------------------------------------------------------------------------

SCRIPT_DIR = Path(__file__).resolve().parent
WORKTREE_ROOT = SCRIPT_DIR.parents[2]  # .../worktrees/bridge-110cn-20261123
SERVER_SRC_ROOT = WORKTREE_ROOT / "Server" / "src"

DNF_EXE_PATH = Path(
    r"C:\Games\110CN\analysis-20261123\startup-recovery\reconstructed-candidate-20261123-221604\DNF.exe"
)
INDEX_110CN_DIR = Path(r"C:\Games\110CN\analysis-20261123\index-110cn")

DB_PATH = SCRIPT_DIR / "dnf110_knowledge.db"
OVERRIDES_DIR = SCRIPT_DIR / "overrides"
EXPORTS_DIR = SCRIPT_DIR / "exports"
CACHE_PATH = SCRIPT_DIR / ".binary_scan_cache.json"
README_PATH = SCRIPT_DIR / "README.md"

IMAGE_BASE = 0x140000000
TEXT_START = 0x1000
TEXT_END = 0x7467000
RDATA_START = 0x7468000
RDATA_END = 0xAFFD000
PDATA_START = 0xCA56000
PDATA_SIZE = 0x3854B8

# 官方枚举字符串表初始化函数范围 (DNF.exe 实测)
ENUM_CMD_INIT_START = 0x76730
ENUM_CMD_INIT_END = 0x807D0
ENUM_NOTI_INIT_START = 0x807D0
ENUM_NOTI_INIT_END = 0x8BFA0

# 字符串解密函数 RVA
STR_DECRYPT_WCHAR_RVA = 0x5A04740
STR_DECRYPT_ASCII_RVA = 0x5A04720

# 协议注册器与发包入口 RVA (真实反汇编核实)
ACK_REG_DIRECT = {0x45C8EE0, 0x45CB510}
ACK_REG_STDFUNC = {0x45C8F20, 0x45CB7F0}
NOTI_REG_DIRECT = {0x45C8FD0, 0x45CC280}
NOTI_REG_STDFUNC = {0x45C9010, 0x45CC560}
C2S_BEGIN_PKT_RVA = 0x591DA00

# 14 槽密码算法与块大小 (Client110PacketCrypto.cs 实测)
CRYPTO_SLOT_NAMES = [
    "BigEndianXtea",      # 0
    "Cast5",              # 1
    "CustomByteKeyRc6",   # 2
    "Twofish256",         # 3
    "Aes128Ecb",          # 4
    "Skipjack",           # 5
    "Kasumi",             # 6
    "HalfInitBlowfish",   # 7
    "LittleEndianXtea",   # 8
    "TweakedAnubis",      # 9
    "Xor32",              # 10
    "Khazad",             # 11
    "Noekeon",            # 12
    "Multi2",             # 13
]
CRYPTO_BLOCK_SIZES = [16, 8, 16, 16, 16, 8, 8, 8, 8, 16, 4, 8, 16, 8]

# 64位寄存器规范化映射
REG_MAP: dict[str, str] = {}
for _base, _alts in [
    ("rax", ("rax", "eax", "ax", "al")),
    ("rbx", ("rbx", "ebx", "bx", "bl")),
    ("rcx", ("rcx", "ecx", "cx", "cl")),
    ("rdx", ("rdx", "edx", "dx", "dl")),
    ("rsi", ("rsi", "esi", "si", "sil")),
    ("rdi", ("rdi", "edi", "di", "dil")),
    ("rbp", ("rbp", "ebp", "bp", "bpl")),
    ("rsp", ("rsp", "esp", "sp", "spl")),
    ("r8", ("r8", "r8d", "r8w", "r8b")),
    ("r9", ("r9", "r9d", "r9w", "r9b")),
    ("r10", ("r10", "r10d", "r10w", "r10b")),
    ("r11", ("r11", "r11d", "r11w", "r11b")),
    ("r12", ("r12", "r12d", "r12w", "r12b")),
    ("r13", ("r13", "r13d", "r13w", "r13b")),
    ("r14", ("r14", "r14d", "r14w", "r14b")),
    ("r15", ("r15", "r15d", "r15w", "r15b")),
]:
    for _a in _alts:
        REG_MAP[_a] = _base

# 合并优先级
LEVEL_RANK = {"": 0, "auto_server": 1, "auto_binary": 2, "index_asset": 3, "curated": 4}


# ---------------------------------------------------------------------------
# 通用工具
# ---------------------------------------------------------------------------

def norm_rva(val: str | int | None) -> str | None:
    """将 RVA 或 VA 规范化为小写 hex RVA，如 '0x11f41f0'。"""
    if val is None:
        return None
    if isinstance(val, int):
        v = val
    else:
        s = str(val).strip().lower()
        if not s:
            return None
        # 处理区间表示如 '0x3da1992..0x3da1a4d' -> 取起点
        if ".." in s:
            s = s.split("..", 1)[0].strip()
        try:
            v = int(s, 16) if s.startswith("0x") else int(s, 0)
        except ValueError:
            return None
    if v >= IMAGE_BASE:
        v -= IMAGE_BASE
    if v <= 0:
        return None
    return hex(v)


def rva_to_va(rva_hex: str) -> str:
    return hex(IMAGE_BASE + int(rva_hex, 16))


def merge_list_unique(base: list[str] | None, extra: list[str] | None) -> list[str]:
    out: list[str] = []
    seen: set[str] = set()
    for src in (base or [], extra or []):
        for item in src:
            if not item:
                continue
            key = str(item).strip()
            if key and key not in seen:
                seen.add(key)
                out.append(key)
    return out


def merge_rva_list(base: list[str] | None, extra: list[str] | None) -> list[str]:
    out: list[str] = []
    seen: set[str] = set()
    for src in (base or [], extra or []):
        for item in src:
            nr = norm_rva(item)
            if nr and nr not in seen:
                seen.add(nr)
                out.append(nr)
    return out


def infer_domain_from_name(name_en: str | None, clues: str | None = None) -> str:
    """根据官方枚举名与二进制线索自动归类域（会被精标层覆盖）。"""
    text = f"{name_en or ''} {clues or ''}".upper()
    rules = [
        (("BAKAL", "LEGION", "ISPINS", "CLOISTER", "DIMENSION_CORRIDOR", "MACHINE_REVOLUTION", "WAR_PREPARATION"), "bakal_legion"),
        (("RAID", "SIROCO", "OZMA", "FIEND", "PREY", "ANTON", "LUKE"), "raid_shared"),
        (("ADVANCE_DUNGEON", "NOBLESSE", "MEISTER", "CANYON", "GAE_BOLG", "WHITE_CLOUD", "SOLIDARITY", "SEON_ADV"), "advanced_dungeon"),
        (("EQUIPMENT_GROWTH", "OPTION_GROWTH", "SEON_UPGRADE", "CARVING", "INHERIT", "FUSION", "CUSTOM_OPTION", "GROWTH", "REINFORCE", "AMPLIFY", "ENCHANT", "UPGRADE_ITEM", "FORGE"), "equipment_growth"),
        (("DUNGEON", "MONSTER", "DAMAGE", "REVIVE", "CLEAR", "STAGE", "OBJECT", "DROP_ITEM", "BOSS", "APC", "PVP", "ARENA", "TOURNAMENT", "COLOSSEUM"), "dungeon_combat"),
        (("PARTY", "QUICK_PARTY", "P2P", "UDP", "RELAY", "MATCH"), "party_coop"),
        (("GUILD",), "social_guild"),
        (("FRIEND", "CHAT", "MEGAPHONE", "WHISPER", "BLACKLIST", "EMOTICON", "QUICK_CHAT", "COMMUNITY"), "social_chat"),
        (("AUCTION", "TRADE", "SHOP", "CERA", "CASH", "MALL", "BUY", "SELL", "REPURCHASE", "MILEAGE", "BATTLE_PASS", "GIFT_BOX", "PACKAGE", "SERA"), "commerce_mall"),
        (("MAIL", "POST", "INVEN", "STORAGE", "CARGO", "ITEM_", "AVATAR", "CREATURE", "PET_", "TALISMAN", "RUNE", "EMBLEM", "SKIN", "DISASSEMBLE"), "inventory_assets"),
        (("SKILL", "BUFF_ENHANCE", "BUFF_REG", "QUICKSLOT", "HOTKEY", "COMMAND_LOCK"), "skills_prefs"),
        (("QUEST", "SCENARIO", "EPIC_QUEST", "SYNOPSIS", "STORY_DIGEST", "ADVENTURE", "ARAD", "COLLECTION", "ACHIEVEMENT", "TUTORIAL"), "quest_adventure"),
        (("CHANNEL", "LOGIN", "CHARACTER", "SELECT_CHAR", "CREATE_CHAR", "DELETE_CHAR", "SERVER", "TOWN", "MOVE_AREA", "PING", "SECURITY", "TELEMETRY", "LOG_", "REPORT"), "entry_system"),
        (("EVENT", "FESTIVAL", "MINIGAME", "BINGO", "LOTTERY", "GACHA", "ATTEND", "DUNGEON_AND_LIFE"), "events_misc"),
    ]
    for kws, dom in rules:
        if any(kw in text for kw in kws):
            return dom
    return "uncategorized"


def normalize_domain(dom: str | None) -> str:
    if not dom:
        return "uncategorized"
    mapping = {
        "频道与登录握手": "entry_system",
        "角色选角与进城初始化": "entry_system",
        "赛丽亚与偏好/选项": "skills_prefs",
        "背包/装备/资产与装扮": "inventory_assets",
        "技能与邮件": "skills_prefs",
        "任务与商业/商城": "commerce_mall",
        "副本地城与战斗": "dungeon_combat",
        "社交/聊天/组队/公会/拍卖": "social_chat",
        "巴卡尔与军团": "bakal_legion",
        "高级副本": "advanced_dungeon",
        "装备成长": "equipment_growth",
        "杂项与遥测": "events_misc",
    }
    d = dom.strip()
    return mapping.get(d, d)


# ---------------------------------------------------------------------------
# Stage 1: DNF.exe 二进制全量扫描
# ---------------------------------------------------------------------------

def decrypt_obf_string(raw: bytes, rva: int, unit_size: int) -> str:
    """静态解密 DNF.exe 内置混淆字符串 (0x5a04740 UTF-16 / 0x5a04720 ASCII)。"""
    if rva < RDATA_START or rva + 8 > len(raw):
        return ""
    if unit_size == 2 and struct.unpack_from("<H", raw, rva)[0] == 0x2CA1:
        end = raw.find(b"\x00\x00", rva + 4, min(len(raw), rva + 516))
        if end == -1:
            return ""
        # 保证偶数长度
        if (end - (rva + 4)) % 2 == 1:
            end += 1
        return raw[rva + 4 : end].decode("utf-16le", errors="ignore").rstrip("\x00")
    if unit_size == 1 and raw[rva] == 0xA1:
        end = raw.find(b"\x00", rva + 4, min(len(raw), rva + 516))
        if end == -1:
            return ""
        return raw[rva + 4 : end].decode("ascii", errors="ignore").rstrip("\x00")

    c = raw[rva + 1] & 0xFE
    key = (c | 0x9A714CA0) & 0xFFFFFFFF
    w = struct.unpack_from("<H", raw, rva + 2)[0]
    nchars = ((c << 7) | c) ^ w
    nbytes = nchars * unit_size
    if nbytes <= 0 or nbytes > 2048 or rva + 4 + nbytes > len(raw):
        return ""
    out = bytearray(nbytes)
    off = rva + 4
    i = 0
    while i + 4 <= nbytes:
        val = struct.unpack_from("<I", raw, off + i)[0]
        p = (key ^ val) & 0xFFFFFFFF
        struct.pack_into("<I", out, i, p)
        key = (key * 0x1003F + p) & 0xFFFFFFFF
        i += 4
    while i < nbytes:
        p = (key & 0xFF) ^ raw[off + i]
        out[i] = p
        key = (key * 0x107 + p) & 0xFFFFFFFF
        i += 1
    try:
        if unit_size == 2:
            s = out.decode("utf-16le", errors="strict").rstrip("\x00")
        else:
            s = out.decode("ascii", errors="strict").rstrip("\x00")
    except UnicodeDecodeError:
        return ""
    # 过滤乱码
    if not s or sum(1 for ch in s if ch.isprintable()) / len(s) < 0.85:
        return ""
    return s


def read_plain_rdata_string(raw: bytes, rva: int) -> str | None:
    """尝试从 .rdata 读取可读 ASCII 或 UTF-16LE 明文字符串或 RTTI 符号。"""
    if not (RDATA_START <= rva < RDATA_END - 8):
        return None
    # 检查 ASCII
    b0 = raw[rva]
    b1 = raw[rva + 1]
    if 0x20 <= b0 <= 0x7E and b1 != 0:
        end = raw.find(b"\x00", rva, min(RDATA_END, rva + 160))
        if end > rva + 3:
            bs = raw[rva:end]
            if all(0x20 <= x <= 0x7E or x in (9, 10, 13) for x in bs):
                s = bs.decode("ascii", errors="ignore").strip()
                if len(s) >= 4:
                    return s
    # 检查 UTF-16LE
    if 0x20 <= b0 <= 0x7E and b1 == 0:
        chars = []
        off = rva
        for _ in range(96):
            if off + 2 > RDATA_END:
                break
            ch = struct.unpack_from("<H", raw, off)[0]
            if ch == 0:
                break
            if 0x20 <= ch <= 0x7E or 0xAC00 <= ch <= 0xD7A3 or 0x4E00 <= ch <= 0x9FFF:
                chars.append(chr(ch))
            else:
                chars = []
                break
            off += 2
        if len(chars) >= 4:
            return "".join(chars).strip()
    return None


def parse_imm(s: str) -> int | None:
    s = s.strip()
    try:
        return int(s, 0)
    except ValueError:
        return None


def scan_dnf_exe(use_cache: bool = True) -> dict[str, Any]:
    """对 DNF.exe 执行全量扫描（带 mtime+size 缓存，--no-cache 强制重扫）。"""
    st = DNF_EXE_PATH.stat()
    sig = {"path": str(DNF_EXE_PATH), "size": st.st_size, "mtime": st.st_mtime, "ver": 3}
    if use_cache and CACHE_PATH.exists():
        try:
            cached = json.loads(CACHE_PATH.read_text(encoding="utf-8"))
            if cached.get("sig") == sig:
                return cached["data"]
        except Exception:
            pass

    t0 = time.perf_counter()
    raw = DNF_EXE_PATH.read_bytes()
    md = Cs(CS_ARCH_X86, CS_MODE_64)

    # 1. 解析 .pdata 精确函数表，并通过 UNW_FLAG_CHAININFO 还原所有子块的主函数入口
    pdata_entries: dict[int, tuple[int, int, int]] = {}
    funcs: list[tuple[int, int]] = []
    for off in range(PDATA_START, PDATA_START + PDATA_SIZE, 12):
        b, e, u = struct.unpack_from("<III", raw, off)
        if b == 0 and e == 0:
            break
        pdata_entries[b] = (b, e, u)
        funcs.append((b, e))
    funcs.sort()
    begins = [b for b, _ in funcs]

    root_cache: dict[int, int] = {}

    def resolve_root_func(b: int) -> int:
        if b in root_cache:
            return root_cache[b]
        cur = b
        seen: set[int] = set()
        while cur in pdata_entries and cur not in seen:
            seen.add(cur)
            _, _, u = pdata_entries[cur]
            if u == 0 or u + 4 > len(raw):
                break
            flags = raw[u] >> 3
            if not (flags & 4):  # UNW_FLAG_CHAININFO
                break
            cnt = raw[u + 2]
            chain_off = u + 4 + ((cnt + 1) & ~1) * 2
            if chain_off + 12 > len(raw):
                break
            pb, _pe, _pu = struct.unpack_from("<III", raw, chain_off)
            if pb == 0 or pb == cur:
                break
            cur = pb
        root_cache[b] = cur
        return cur

    def find_func(rva: int) -> tuple[int, int, bool]:
        """返回 (root_func_start, block_end, from_pdata)。不在 .pdata 中则回溯 int3 边界。"""
        i = bisect.bisect_right(begins, rva) - 1
        if i >= 0 and funcs[i][0] <= rva < funcs[i][1]:
            root = resolve_root_func(funcs[i][0])
            end = max(funcs[i][1], pdata_entries[root][1] if root in pdata_entries else funcs[i][1])
            return root, end, True
        # 回溯最近 0xCC (int3) 填充边界，完美覆盖无栈帧叶子函数
        back = max(TEXT_START, rva - 0x100)
        cc_idx = raw.rfind(b"\xcc\xcc", back, rva)
        if cc_idx != -1:
            p = cc_idx + 2
            while p < rva and raw[p] == 0xCC:
                p += 1
            return p, rva + 0x20, False
        return max(TEXT_START, (rva - 0x40) & ~0xF), rva + 0x20, False

    # 2. 解析官方 ENUM_CMDPACKET (2163) & ENUM_NOTIPACKET (2475) 枚举名表
    def parse_enum_table(start_rva: int, end_rva: int) -> dict[int, str]:
        out: dict[int, str] = {}
        cur_src = None
        idx = 0
        for ins in md.disasm(raw[start_rva:end_rva], IMAGE_BASE + start_rva):
            irva = ins.address - IMAGE_BASE
            if ins.mnemonic == "lea" and ins.op_str.startswith("rcx, [rip"):
                inner = ins.op_str.split("[", 1)[1].split("]", 1)[0][3:].replace(" ", "")
                disp = int(inner, 0) if inner else 0
                cur_src = irva + ins.size + disp
            elif ins.mnemonic == "call" and ins.op_str == hex(IMAGE_BASE + STR_DECRYPT_WCHAR_RVA) and cur_src is not None:
                s = decrypt_obf_string(raw, cur_src, 2)
                if s:
                    out[idx] = s
                idx += 1
                cur_src = None
        return out

    cmd_names = parse_enum_table(ENUM_CMD_INIT_START, ENUM_CMD_INIT_END)
    noti_names = parse_enum_table(ENUM_NOTI_INIT_START, ENUM_NOTI_INIT_END)

    # 3. 全 .text 扫描 E8 / E9 调用点
    all_targets = ACK_REG_DIRECT | ACK_REG_STDFUNC | NOTI_REG_DIRECT | NOTI_REG_STDFUNC | {C2S_BEGIN_PKT_RVA}
    hits: dict[int, list[int]] = {t: [] for t in all_targets}
    text = raw[TEXT_START:TEXT_END]
    n = len(text)
    for op_byte in (b"\xe8", b"\xe9"):
        pos = 0
        while True:
            idx = text.find(op_byte, pos)
            if idx == -1 or idx + 5 > n:
                break
            rel = struct.unpack_from("<i", text, idx + 1)[0]
            call_rva = TEXT_START + idx
            dst = call_rva + 5 + rel
            if dst in hits:
                if op_byte == b"\xe8" or dst != C2S_BEGIN_PKT_RVA:
                    hits[dst].append(call_rva)
            pos = idx + 1

    # 4. 静态寄存器常量 + RIP 相对地址追踪器
    def trace_regs(start_rva: int, call_rva: int) -> tuple[dict[str, int], dict[str, int], list[tuple[int, int]]]:
        if call_rva - start_rva > 0x10000:
            start_rva = call_rva - 0x400
        consts: dict[str, int] = {}
        rip_addrs: dict[str, int] = {}
        recent_text_leas: list[tuple[int, int]] = []
        for ins in md.disasm(raw[start_rva:call_rva], IMAGE_BASE + start_rva):
            mn = ins.mnemonic
            op = ins.op_str
            ins_rva = ins.address - IMAGE_BASE
            if mn == "call":
                for v in ("rax", "rcx", "rdx", "r8", "r9", "r10", "r11"):
                    consts.pop(v, None)
                    rip_addrs.pop(v, None)
                continue
            if "," not in op:
                continue
            dst_s, src_s = (x.strip() for x in op.split(",", 1))
            dst = REG_MAP.get(dst_s)
            if not dst:
                continue
            if mn == "xor" and dst_s == src_s:
                consts[dst] = 0
                rip_addrs.pop(dst, None)
            elif mn in ("mov", "movzx", "movsx", "movsxd"):
                imm = parse_imm(src_s)
                if imm is not None:
                    consts[dst] = imm
                    rip_addrs.pop(dst, None)
                elif src_s in REG_MAP:
                    sr = REG_MAP[src_s]
                    if sr in consts:
                        val = consts[sr]
                        if mn == "movzx":
                            if src_s.endswith("w") or src_s in ("ax", "bx", "cx", "dx", "si", "di", "bp", "sp"):
                                val &= 0xFFFF
                            elif src_s.endswith("b") or src_s in ("al", "bl", "cl", "dl", "sil", "dil", "bpl", "spl"):
                                val &= 0xFF
                        consts[dst] = val
                    else:
                        consts.pop(dst, None)
                    if sr in rip_addrs:
                        rip_addrs[dst] = rip_addrs[sr]
                    else:
                        rip_addrs.pop(dst, None)
                else:
                    consts.pop(dst, None)
                    rip_addrs.pop(dst, None)
            elif mn == "lea":
                if src_s.startswith("[rip"):
                    inner = src_s[1:-1].strip()[3:].replace(" ", "")
                    disp = int(inner, 0) if inner else 0
                    trva = ins_rva + ins.size + disp
                    rip_addrs[dst] = trva
                    consts.pop(dst, None)
                    if TEXT_START <= trva < TEXT_END:
                        recent_text_leas.append((ins_rva, trva))
                elif src_s.startswith("[") and src_s.endswith("]"):
                    inner = src_s[1:-1].strip()
                    resolved = False
                    for sep, sign in (("+", 1), ("-", -1)):
                        if sep in inner:
                            p0, p1 = (p.strip() for p in inner.split(sep, 1))
                            br = REG_MAP.get(p0)
                            im = parse_imm(p1)
                            if br and br in consts and im is not None:
                                consts[dst] = consts[br] + sign * im
                                rip_addrs.pop(dst, None)
                                resolved = True
                            break
                    if not resolved:
                        consts.pop(dst, None)
                        rip_addrs.pop(dst, None)
            elif mn == "add":
                im = parse_imm(src_s)
                if dst in consts and im is not None:
                    consts[dst] += im
                else:
                    consts.pop(dst, None)
                    rip_addrs.pop(dst, None)
            elif mn == "sub":
                im = parse_imm(src_s)
                if dst in consts and im is not None:
                    consts[dst] -= im
                else:
                    consts.pop(dst, None)
                    rip_addrs.pop(dst, None)
            elif mn in ("or", "and", "shl", "shr", "sar", "imul", "xchg"):
                consts.pop(dst, None)
                rip_addrs.pop(dst, None)
        return consts, rip_addrs, recent_text_leas

    # 按函数缓存批量处理：同一注册函数内有几十个调用点时只反汇编一次！
    # 先把所有待追踪的调用点按目标分类
    ack_map: dict[int, set[str]] = defaultdict(set)
    noti_map: dict[int, set[str]] = defaultdict(set)
    c2s_map: dict[int, set[str]] = defaultdict(set)
    c2s_callsites: dict[int, set[str]] = defaultdict(set)
    stats = Counter()

    def process_reg_targets(target_set: set[int], is_stdfunc: bool, dest_map: dict[int, set[str]], stat_prefix: str) -> None:
        for tgt in target_set:
            for call_rva in hits[tgt]:
                # 排除 wrapper 内部自身尾跳 (0x45c8ee0 -> 0x45cb510, 0x45c8fd0 -> 0x45cc280)
                fs, _fe, _fp = find_func(call_rva)
                if fs in (0x45C8EE0, 0x45C8F20, 0x45C8FD0, 0x45C9010):
                    continue
                consts, rips, text_leas = trace_regs(fs, call_rva)
                opv = consts.get("rdx")
                if opv is None or not (0 <= opv < 6000):
                    stats[f"{stat_prefix}_unresolved"] += 1
                    continue
                hr = rips.get("r8")
                if hr is None and is_stdfunc and text_leas:
                    near_leas = [t for ir, t in text_leas if call_rva - ir <= 0x90]
                    if near_leas:
                        hr = near_leas[-1]
                stats[f"{stat_prefix}_resolved"] += 1
                if hr is not None and TEXT_START <= hr < TEXT_END:
                    dest_map[opv].add(hex(hr))
                else:
                    dest_map[opv].add(hex(call_rva))

    process_reg_targets(ACK_REG_DIRECT, False, ack_map, "ack")
    process_reg_targets(ACK_REG_STDFUNC, True, ack_map, "ack")
    process_reg_targets(NOTI_REG_DIRECT, False, noti_map, "noti")
    process_reg_targets(NOTI_REG_STDFUNC, True, noti_map, "noti")

    # 处理 C2S BeginPacket (0x591da00)
    for call_rva in hits[C2S_BEGIN_PKT_RVA]:
        fs, _fe, _fp = find_func(call_rva)
        consts, _rips, _leas = trace_regs(fs, call_rva)
        opv = consts.get("rdx")
        if opv is None or not (0 <= opv < 6000):
            # Chained unwind 子块回退：尝试往前一个 .pdata 函数起扫
            i = bisect.bisect_right(begins, fs) - 2
            if i >= 0 and fs - funcs[i][0] <= 0x1000:
                consts2, _, _ = trace_regs(funcs[i][0], call_rva)
                opv = consts2.get("rdx")
                if opv is not None and 0 <= opv < 6000:
                    fs = funcs[i][0]
        if opv is None or not (0 <= opv < 6000):
            stats["c2s_unresolved"] += 1
            continue
        stats["c2s_resolved"] += 1
        c2s_map[opv].add(hex(fs))
        c2s_callsites[opv].add(hex(call_rva))

    # 5. 对扫描出的每个客户端函数轻量提取 auto_clues（明文串 + 静态解密加密串 + RTTI）
    clue_cache: dict[str, str] = {}

    def extract_func_clues(func_rva_hex: str) -> str:
        if func_rva_hex in clue_cache:
            return clue_cache[func_rva_hex]
        rva = int(func_rva_hex, 16)
        fs, fe, _ = find_func(rva)
        # 限制单函数扫描窗口，保证高速且聚焦
        scan_start = fs
        scan_end = min(fe, fs + 0xA00)
        clues: list[str] = []
        seen_c: set[str] = set()
        last_rcx_rva: int | None = None
        for ins in md.disasm(raw[scan_start:scan_end], IMAGE_BASE + scan_start):
            irva = ins.address - IMAGE_BASE
            mn = ins.mnemonic
            op = ins.op_str
            if mn == "lea" and "[rip" in op:
                inner = op.split("[", 1)[1].split("]", 1)[0][3:].replace(" ", "")
                disp = int(inner, 0) if inner else 0
                trva = irva + ins.size + disp
                if op.startswith("rcx,"):
                    last_rcx_rva = trva
                if RDATA_START <= trva < RDATA_END:
                    s = read_plain_rdata_string(raw, trva)
                    if s and s not in seen_c:
                        seen_c.add(s)
                        clues.append(s)
            elif mn == "call" and last_rcx_rva is not None:
                if op == hex(IMAGE_BASE + STR_DECRYPT_WCHAR_RVA):
                    s = decrypt_obf_string(raw, last_rcx_rva, 2)
                    if s and len(s) >= 3 and s not in seen_c:
                        seen_c.add(s)
                        clues.append(s)
                elif op == hex(IMAGE_BASE + STR_DECRYPT_ASCII_RVA):
                    s = decrypt_obf_string(raw, last_rcx_rva, 1)
                    if s and len(s) >= 3 and s not in seen_c:
                        seen_c.add(s)
                        clues.append(s)
                last_rcx_rva = None
            if len(clues) >= 6:
                break
        res = " | ".join(clues[:6])
        clue_cache[func_rva_hex] = res
        return res

    # 收集全部去重函数 RVA 提前提取 clues
    all_func_rvas: set[str] = set()
    for m in (ack_map, noti_map, c2s_map):
        for rset in m.values():
            all_func_rvas.update(rset)
    func_clues = {r: extract_func_clues(r) for r in all_func_rvas}

    elapsed = round(time.perf_counter() - t0, 2)
    data = {
        "elapsed_sec": elapsed,
        "stats": dict(stats),
        "cmd_names": {str(k): v for k, v in cmd_names.items()},
        "noti_names": {str(k): v for k, v in noti_names.items()},
        "ack": {str(k): sorted(v) for k, v in ack_map.items()},
        "noti": {str(k): sorted(v) for k, v in noti_map.items()},
        "c2s": {str(k): sorted(v) for k, v in c2s_map.items()},
        "c2s_callsites": {str(k): sorted(v) for k, v in c2s_callsites.items()},
        "func_clues": func_clues,
    }
    try:
        CACHE_PATH.write_text(json.dumps({"sig": sig, "data": data}, ensure_ascii=False), encoding="utf-8")
    except Exception:
        pass
    return data


# ---------------------------------------------------------------------------
# Stage 2: 110CN 服务端源码解析
# ---------------------------------------------------------------------------

def collect_csharp_constants(src_root: Path) -> dict[str, int]:
    """收集 Serve100.Protocol 与 Serve100.Host 中所有 const ushort/int/byte 定义。"""
    consts: dict[str, int] = {}
    for sub in ("Serve100.Protocol", "Serve100.Host", "Serve100.Game"):
        base = src_root / sub
        if not base.exists():
            continue
        for p in base.rglob("*.cs"):
            txt = p.read_text(encoding="utf-8", errors="ignore")
            parts = re.split(
                r"\b(?:public|internal|private|file)?\s*(?:static|sealed|abstract|partial|\s)*\b(?:class|struct)\s+(\w+)",
                txt,
            )
            for i in range(1, len(parts), 2):
                cname = parts[i]
                body = parts[i + 1]
                for m in re.finditer(
                    r"\bconst\s+(?:ushort|int|uint|byte)\s+(\w+)\s*=\s*(0x[0-9a-fA-F]+|\d+)\s*;",
                    body,
                ):
                    val = int(m.group(2), 0)
                    consts[f"{cname}.{m.group(1)}"] = val
                    consts.setdefault(m.group(1), val)
    return consts


def resolve_cs_token(tok: str, consts: dict[str, int], default_cls: str = "") -> int | None:
    t = tok.strip()
    if re.fullmatch(r"0x[0-9a-fA-F]+|\d+", t):
        return int(t, 0)
    if t in consts:
        return consts[t]
    if default_cls and f"{default_cls}.{t}" in consts:
        return consts[f"{default_cls}.{t}"]
    return None


def parse_trim_known_c2s_padding(src_root: Path, consts: dict[str, int]) -> dict[int, str]:
    """解析 Client110PacketCodec.cs 的 TrimKnownC2SPadding，返回 {opcode: logical_len_expr}。"""
    codec_path = src_root / "Serve100.Protocol" / "Client110PacketCodec.cs"
    if not codec_path.exists():
        return {}
    txt = codec_path.read_text(encoding="utf-8")
    m_start = re.search(r"int\?\s+logicalLength\s*=\s*opcode\s+switch\s*\{", txt)
    if not m_start:
        return {}
    # 找到对应的 `};`
    sub = txt[m_start.end() :]
    m_end = re.search(r"\n\s*_\s*=>\s*null\s*\n\s*\};", sub)
    block = sub[: m_end.start()] if m_end else sub[:15000]

    # 预处理：将多行 case 拼接成按逗号分隔的条目（注意嵌套 switch 里的花括号）
    entries: list[str] = []
    cur: list[str] = []
    depth = 0
    for line in block.splitlines():
        s = line.strip()
        if not s or s.startswith("//"):
            continue
        # 去除行尾注释
        s = re.sub(r"//.*$", "", s).strip()
        cur.append(s)
        depth += s.count("{") - s.count("}")
        if depth == 0 and s.endswith(","):
            entries.append(" ".join(cur).rstrip(","))
            cur = []
    if cur:
        entries.append(" ".join(cur).rstrip(","))

    # 也解析外包模块里的 TryKnownC2SLength / TryResolveC2SPaddingLength 精确长度
    sub_lengths: dict[tuple[str, int], str] = {}
    for helper_file, helper_cls in [
        ("Client110BakalRaidPackets.cs", "Client110BakalRaidPackets"),
        ("Client110LegionPreBakalPackets.cs", "Client110LegionPreBakalPackets"),
        ("Client110AdvancedDungeonPackets.cs", "Client110AdvancedDungeonPackets"),
        ("Client110NoblesseCodePackets.cs", "Client110NoblesseCodePackets"),
    ]:
        hp = src_root / "Serve100.Protocol" / helper_file
        if not hp.exists():
            continue
        htxt = hp.read_text(encoding="utf-8", errors="ignore")
        hm = re.search(r"(?:TryResolveC2SPaddingLength|TryKnownC2SLength)\s*\([^)]*\)[^{]*\{", htxt)
        if not hm:
            continue
        hsub = htxt[hm.end() : hm.end() + 4000]
        for cm in re.finditer(r"^\s*([A-Za-z0-9_.\s]+?)\s*(?:when\s+[^=]+?)?=>\s*([^,\n]+),", hsub, re.M):
            lhs, rhs = cm.group(1).strip(), cm.group(2).strip()
            if lhs == "_":
                continue
            for tok in re.split(r"\bor\b", lhs):
                op = resolve_cs_token(tok, consts, helper_cls)
                if op is not None and 0 <= op < 6000:
                    rv = resolve_cs_token(rhs, consts, helper_cls)
                    sub_lengths[(helper_cls, op)] = str(rv) if rv is not None else rhs

    out: dict[int, str] = {}
    for entry in entries:
        # 拆分首个 top-level `=>`
        if "=>" not in entry:
            continue
        lhs, rhs = entry.split("=>", 1)
        lhs = lhs.strip()
        rhs = rhs.strip()
        cond = ""
        if " when " in lhs:
            lhs, cond = lhs.split(" when ", 1)
            lhs = lhs.strip()
            cond = cond.strip()
        # 简化 rhs：如果是单个常量或 `Const + N`
        rhs_clean = rhs
        rv = resolve_cs_token(rhs, consts)
        if rv is not None:
            rhs_clean = str(rv)
        else:
            m_add = re.fullmatch(r"([A-Za-z0-9_.]+)\s*\+\s*(\d+)", rhs)
            if m_add:
                bv = resolve_cs_token(m_add.group(1), consts)
                if bv is not None:
                    rhs_clean = str(bv + int(m_add.group(2)))

        for tok in re.split(r"\bor\b", lhs):
            op = resolve_cs_token(tok, consts)
            if op is None or not (0 <= op < 6000):
                continue
            final_rhs = rhs_clean
            for helper_cls in (
                "Client110BakalRaidPackets",
                "Client110LegionPreBakalPackets",
                "Client110AdvancedDungeonPackets",
                "Client110NoblesseCodePackets",
            ):
                if helper_cls in rhs and (helper_cls, op) in sub_lengths:
                    final_rhs = sub_lengths[(helper_cls, op)]
                    break
            if cond and not final_rhs.isdigit():
                final_rhs = f"{final_rhs} [when {cond}]"
            out[op] = final_rhs
    return out


def parse_110cn_server_routes(src_root: Path, consts: dict[str, int]) -> dict[tuple[str, int], dict[str, str]]:
    """
    解析 GameplayRoutes.CreateClient110BridgeRoutes 挂载的 110CN 服务端全部路由。
    返回 {(transport, opcode): {"server_status": ..., "server_handler": ...}}
    """
    host_dir = src_root / "Serve100.Host"
    routes: dict[tuple[str, int], dict[str, str]] = {}

    def record(transport: str, op: int, status: str, handler: str, overwrite: bool = True) -> None:
        if not (0 <= op < 6000):
            return
        k = (transport, op)
        if k not in routes or overwrite:
            routes[k] = {"server_status": status, "server_handler": handler}
        elif routes[k]["server_status"] == "silent" and status == "implemented":
            routes[k] = {"server_status": status, "server_handler": handler}

    # 1. 读取 GameplayRoutes.cs 的 CreateClient110BridgeRoutes 定义体，精确识别 110CN 挂载的模块
    gp_path = host_dir / "GameplayRoutes.cs"
    gp_txt = gp_path.read_text(encoding="utf-8")
    m_bridge = re.search(r"private\s+static\s+IEnumerable<[^\n]+CreateClient110BridgeRoutes\s*\(", gp_txt)
    bridge_txt = gp_txt[m_bridge.start() :] if m_bridge else gp_txt

    # 提取其中所有 Module 类名
    mounted_modules = sorted(set(re.findall(r"\b((?:Client110|Local)[A-Za-z0-9_]*Module)\b", bridge_txt)))

    # 2. 专门解析 Client110BridgeModule.ObservedNoReplyOpcodes -> silent
    bridge_mod_path = host_dir / "Client110BridgeModule.cs"
    silent_ops: set[int] = set()
    if bridge_mod_path.exists():
        btxt = bridge_mod_path.read_text(encoding="utf-8")
        m_obs = re.search(r"ObservedNoReplyOpcodes\s*=\s*\[([^\]]+)\]", btxt, re.S)
        if m_obs:
            for tok in re.findall(r"[A-Za-z0-9_.]+", m_obs.group(1)):
                v = resolve_cs_token(tok, consts, "Client110BridgeModule")
                if v is not None:
                    silent_ops.add(v)
                    record("game", v, "silent", "Client110BridgeModule.cs::SilentObserveHandler", overwrite=False)

    # 3. 逐个扫描挂载的模块（含其 partial 文件如 Client110BakalRaidModule.*.cs）
    for mod in mounted_modules:
        files = sorted(host_dir.glob(f"{mod}.cs")) + sorted(host_dir.glob(f"{mod}.*.cs"))
        for fp in files:
            txt = fp.read_text(encoding="utf-8", errors="ignore")
            fname = fp.name

            # 3a. 静态 opcode 数组（排除 WrappedOpcodes / NonEntryVisibilityOpcodes / EntryReplacedOpcodes 等纯包装列表）
            array_map: dict[str, list[int]] = {}
            for am in re.finditer(
                r"(?:static\s+readonly|readonly)\s+(?:ushort|int)\[\]\s+(\w+)\s*=\s*(?:new\s+\w+\[\]\s*\{|\[)([^\]}]+)[\]}]",
                txt,
                re.S,
            ):
                aname, body = am.group(1), am.group(2)
                vals = []
                for tok in re.findall(r"[A-Za-z0-9_.]+", body):
                    v = resolve_cs_token(tok, consts, mod)
                    if v is not None and 0 <= v < 6000:
                        vals.append(v)
                array_map[aname] = vals

            # 记录非包装类的明确注册数组
            skip_arr_kws = ("Wrapped", "Visibility", "Replaced", "ObservedNoReply", "Passthrough", "Filter")
            for aname, vals in array_map.items():
                if any(kw in aname for kw in skip_arr_kws):
                    continue
                if "Opcode" in aname or "Command" in aname or "Channel" in aname:
                    tr = "channel" if "Channel" in aname else "game"
                    for op in vals:
                        if op not in silent_ops or mod != "Client110BridgeModule":
                            record(tr, op, "implemented", f"{fname}::{aname}")

            # 3b. 直接 Route(op, ...) / GameRoute(op, ...) / ChannelRoute(op, ...) / AddUnique(GameKey(op), ...)
            for rm in re.finditer(
                r"\b(GameRoute|ChannelRoute|Route|AddUnique|Replace|WrapOrAdd)\s*\(\s*(?:RouteTableBuilder\.(GameKey|ChannelKey)\s*\(\s*)?([A-Za-z0-9_.]+)",
                txt,
            ):
                fn_name, key_kind, arg = rm.group(1), rm.group(2) or "", rm.group(3)
                op = resolve_cs_token(arg, consts, mod)
                if op is not None and 0 <= op < 6000:
                    tr = "channel" if ("Channel" in fn_name or key_kind == "ChannelKey") else "game"
                    if op not in silent_ops or mod != "Client110BridgeModule":
                        record(tr, op, "implemented", f"{fname}::{fn_name}")

            # 3c. new(TransportKind.Game/Channel, PacketDirection.ClientToServer, cls, op)
            for nm in re.finditer(
                r"TransportKind\.(Game|Channel)\s*,\s*PacketDirection\.ClientToServer\s*,\s*[^,]+,\s*([A-Za-z0-9_.]+)\s*\)",
                txt,
            ):
                tr = nm.group(1).lower()
                op = resolve_cs_token(nm.group(2), consts, mod)
                if op is not None and 0 <= op < 6000:
                    record(tr, op, "implemented", f"{fname}::RouteKey")

            # 3d. BuildCommandHandlers / Dictionary<ushort, IFrameHandler> 中的 `[op] = new ...` 或 `handlers[op] = ...`
            if "IFrameHandler" in txt:
                # 仅在含 IFrameHandler 的字典构造/赋值处匹配，防止误伤怪物ID表
                for dm in re.finditer(
                    r"(?:handlers\s*)?\[\s*([A-Za-z0-9_.]+)\s*\]\s*=\s*(?:new\s+\w+|LocalSessionProjectionGate|[a-z]\w*Handler|questHandler|skillHandler|flow|revival|settlement|abaddon)",
                    txt,
                ):
                    op = resolve_cs_token(dm.group(1), consts, mod)
                    if op is not None and 0 <= op < 6000:
                        record("game", op, "implemented", f"{fname}::CommandHandler")

            # 3e. `foreach (ushort op in new ushort[] { ... })` / `foreach (... in (ushort[])[...])`
            for fm in re.finditer(
                r"foreach\s*\(\s*(?:ushort|var)\s+\w+\s+in\s+(?:\w+\s*\(\s*\)\s*|\[\s*([^\]]+)\s*\])",
                txt,
            ):
                if fm.group(1):
                    for tok in re.findall(r"[A-Za-z0-9_.]+", fm.group(1)):
                        op = resolve_cs_token(tok, consts, mod)
                        if op is not None and 0 <= op < 6000:
                            if op not in silent_ops or mod != "Client110BridgeModule":
                                record("game", op, "implemented", f"{fname}::Routes")

    # 4. 补录 LocalEntryModule 显式列出的游戏/频道路由（精确取第 4 个参数 opcode，避免把 class=0 当作 opcode）
    le_path = host_dir / "LocalEntryModule.cs"
    if le_path.exists():
        ltxt = le_path.read_text(encoding="utf-8", errors="ignore")
        for cm in re.finditer(
            r"TransportKind\.Channel\s*,\s*PacketDirection\.ClientToServer\s*,\s*[^,]+\s*,\s*([A-Za-z0-9_.]+)\s*\)",
            ltxt,
        ):
            v = resolve_cs_token(cm.group(1), consts, "LocalEntryModule")
            if v is not None and 1 <= v < 200:
                record("channel", v, "implemented", "LocalEntryModule.cs::Channel")
        # LocalEntryModule.Routes() 里的 RouteKey 数组
        m_routes = re.search(
            r"public\s+IEnumerable<KeyValuePair<RouteKey,\s*IFrameHandler>>\s+Routes\s*\([^)]*\)\s*\{(.+?)\n\s*\}",
            ltxt,
            re.S,
        )
        if m_routes:
            rbody = m_routes.group(1)
            for am in re.finditer(r"new\s+ushort\[\]\s*\{([^}]+)\}|\[([^\]]+)\]", rbody, re.S):
                chunk = am.group(1) or am.group(2) or ""
                for tok in re.findall(r"[A-Za-z0-9_.]+", chunk):
                    v = resolve_cs_token(tok, consts, "LocalEntryModule")
                    if v is not None and 0 <= v < 6000:
                        record("game", v, "implemented", "LocalEntryModule.cs::Routes", overwrite=False)

    # 5. 确保 LocalEntryModule 的 Channel 9/11/17 与 GameplayRoutes 明确替换/挂载的 op 被收录
    for ch_op in (9, 11, 17):
        record("channel", ch_op, "implemented", "LocalEntryModule.cs::Channel", overwrite=False)

    return routes


# ---------------------------------------------------------------------------
# 数据合并模型 (Packet / Function / Flow)
# ---------------------------------------------------------------------------

class KnowledgeStore:
    def __init__(self) -> None:
        # key: (transport, direction, opcode)
        self.packets: dict[tuple[str, str, int], dict[str, Any]] = {}
        # key: rva_hex (e.g. '0x11f41f0')
        self.functions: dict[str, dict[str, Any]] = {}
        # key: flow_id
        self.flows: dict[str, dict[str, Any]] = {}

    def upsert_packet(
        self,
        transport: str,
        direction: str,
        opcode: int,
        data: dict[str, Any],
        level: str,
    ) -> None:
        transport = transport.lower()
        direction = direction.upper()
        key = (transport, direction, int(opcode))
        new_rank = LEVEL_RANK.get(level, 0)

        if key not in self.packets:
            slot = int(opcode) % 14 if transport == "game" else None
            bsize = CRYPTO_BLOCK_SIZES[slot] if slot is not None else None
            self.packets[key] = {
                "transport": transport,
                "direction": direction,
                "opcode": int(opcode),
                "name_cn": None,
                "name_en": None,
                "domain": None,
                "crypto_slot": slot,
                "block_size": bsize,
                "logical_len": None,
                "expects_ack": None,
                "client_rvas": [],
                "server_status": None,
                "server_handler": None,
                "wire_layout": None,
                "notes": None,
                "auto_clues": None,
                "verified_level": level,
                "verified_source": data.get("verified_source"),
            }
        rec = self.packets[key]
        cur_rank = LEVEL_RANK.get(rec.get("verified_level") or "", 0)

        # client_rvas 始终做保序去重并集，绝不丢失二进制自动扫到的真实地址！
        if data.get("client_rvas"):
            rec["client_rvas"] = merge_rva_list(rec["client_rvas"], data["client_rvas"])

        # 其余标量字段：高优先级覆盖低优先级；同级或低级仅填空缺
        scalar_fields = (
            "name_cn",
            "name_en",
            "domain",
            "logical_len",
            "expects_ack",
            "server_status",
            "server_handler",
            "wire_layout",
            "notes",
            "auto_clues",
            "verified_source",
        )
        for f in scalar_fields:
            val = data.get(f)
            if val is None or val == "":
                continue
            existing = rec.get(f)
            if existing is None or existing == "" or new_rank > cur_rank:
                # 保护：如果已有明确 domain 且新来的是 'uncategorized'，不降级覆盖
                if f == "domain" and val == "uncategorized" and existing and existing != "uncategorized":
                    continue
                # 保护：如果已有官方 ENUM_* name_en，低级别不覆盖
                rec[f] = val
            elif new_rank == cur_rank and f in ("notes", "auto_clues") and str(val) not in str(existing):
                rec[f] = f"{existing} | {val}"

        if new_rank > cur_rank:
            rec["verified_level"] = level

    def upsert_function(self, rva: str | int, data: dict[str, Any], level: str) -> None:
        nr = norm_rva(rva)
        if not nr:
            return
        new_rank = LEVEL_RANK.get(level, 0)
        if nr not in self.functions:
            self.functions[nr] = {
                "rva": nr,
                "va": rva_to_va(nr),
                "name": None,
                "class_or_module": None,
                "domain": None,
                "summary_cn": None,
                "related_opcodes": [],
                "key_offsets": None,
                "verified_level": level,
                "verified_source": data.get("verified_source"),
            }
        rec = self.functions[nr]
        cur_rank = LEVEL_RANK.get(rec.get("verified_level") or "", 0)

        if data.get("related_opcodes"):
            rec["related_opcodes"] = merge_list_unique(rec["related_opcodes"], data["related_opcodes"])

        for f in ("name", "class_or_module", "domain", "summary_cn", "key_offsets", "verified_source"):
            val = data.get(f)
            if val is None or val == "":
                continue
            existing = rec.get(f)
            if existing is None or existing == "" or new_rank > cur_rank:
                if f == "domain" and val == "uncategorized" and existing and existing != "uncategorized":
                    continue
                rec[f] = val
            elif new_rank == cur_rank and f == "summary_cn" and str(val) not in str(existing):
                rec[f] = f"{existing} | {val}"

        if new_rank > cur_rank:
            rec["verified_level"] = level

    def upsert_flow(self, flow_id: str, data: dict[str, Any], overwrite: bool = True) -> None:
        fid = str(flow_id).strip()
        if not fid:
            return
        if fid not in self.flows:
            self.flows[fid] = {
                "flow_id": fid,
                "domain": normalize_domain(data.get("domain")),
                "title": data.get("title") or fid,
                "sequence_summary": data.get("sequence_summary") or "",
                "pitfalls": data.get("pitfalls") or "",
                "related_opcodes": merge_list_unique([], data.get("related_opcodes")),
                "related_rvas": merge_rva_list([], data.get("related_rvas")),
                "verified_source": data.get("verified_source") or "",
            }
            return
        rec = self.flows[fid]
        rec["related_opcodes"] = merge_list_unique(rec["related_opcodes"], data.get("related_opcodes"))
        rec["related_rvas"] = merge_rva_list(rec["related_rvas"], data.get("related_rvas"))
        if overwrite:
            for f in ("domain", "title", "sequence_summary", "pitfalls", "verified_source"):
                val = data.get(f)
                if val:
                    rec[f] = normalize_domain(val) if f == "domain" else val


# ---------------------------------------------------------------------------
# Stage 3: 导入现有逆向资产 (index-110cn/*.json)
# ---------------------------------------------------------------------------

def load_existing_assets(store: KnowledgeStore) -> dict[str, int]:
    counts = Counter()

    # 3.1 protocol-index-110cn.json
    pidx_path = INDEX_110CN_DIR / "protocol-index-110cn.json"
    if pidx_path.exists():
        pidx = json.loads(pidx_path.read_text(encoding="utf-8"))
        for dom_obj in pidx.get("domains", []):
            dom = normalize_domain(dom_obj.get("domain"))
            for e in dom_obj.get("entries", []):
                tr = (e.get("transport") or "game").lower()
                c_op = e.get("c2s_opcode")
                c_rvas = [v.get("rva") or v.get("va") for v in e.get("client_vas", []) if isinstance(v, dict)]
                if c_op is not None:
                    # 仅将明确归属该 c2s_opcode 的 RVA 或无 op 前缀的 RVA 挂到 C2S
                    matched_rvas = []
                    for v in e.get("client_vas", []):
                        if not isinstance(v, dict):
                            continue
                        sname = (v.get("suggested_name") or "").lower()
                        if f"_op{c_op}_" in sname or "_op" not in sname:
                            matched_rvas.append(v.get("rva") or v.get("va"))
                    status = "implemented"
                    sh = e.get("server_handler") or ""
                    if "SilentObserve" in sh or "仅记录" in sh:
                        status = "silent"
                    elif not sh or "未对接" in sh or "缺失" in sh:
                        status = "missing"
                    notes_parts = [p for p in (e.get("trigger_ui"), e.get("notes")) if p]
                    store.upsert_packet(
                        tr,
                        "C2S",
                        int(c_op),
                        {
                            "name_cn": e.get("feature"),
                            "name_en": e.get("c2s_name"),
                            "domain": dom,
                            "logical_len": e.get("c2s_padding_or_len"),
                            "client_rvas": matched_rvas,
                            "server_status": status,
                            "server_handler": sh or None,
                            "notes": " | ".join(notes_parts) if notes_parts else None,
                            "verified_source": "protocol-index-110cn.json",
                        },
                        level="index_asset",
                    )
                    counts["pidx_c2s"] += 1

                for s2c in e.get("s2c_opcodes", []) or []:
                    if not isinstance(s2c, dict) or s2c.get("opcode") is None:
                        continue
                    s_op = int(s2c["opcode"])
                    cls = s2c.get("class")
                    s_dir = "ACK" if cls == 1 else ("NOTI" if cls == 0 else "ACK")
                    s_rvas = []
                    for v in e.get("client_vas", []):
                        if isinstance(v, dict) and f"_op{s_op}_" in (v.get("suggested_name") or "").lower():
                            s_rvas.append(v.get("rva") or v.get("va"))
                    store.upsert_packet(
                        tr,
                        s_dir,
                        s_op,
                        {
                            "name_cn": s2c.get("name"),
                            "domain": dom,
                            "client_rvas": s_rvas,
                            "notes": s2c.get("notes"),
                            "verified_source": "protocol-index-110cn.json",
                        },
                        level="index_asset",
                    )
                    counts["pidx_s2c"] += 1

        # ghidra_symbols -> functions
        for sym in pidx.get("ghidra_symbols", []) or []:
            rva = sym.get("rva") or sym.get("va")
            sname = sym.get("suggested_name") or ""
            comment = sym.get("comment") or ""
            rel_ops = []
            for m in re.finditer(r"\b([CN]|ACK)(\d{1,4})\b", f"{sname} {comment}"):
                rel_ops.append(f"{m.group(1)}{m.group(2)}")
            m_op = re.search(r"_op(\d+)_(c2s|ack|noti)", sname, re.I)
            if m_op:
                pref = {"c2s": "C", "ack": "ACK", "noti": "N"}[m_op.group(2).lower()]
                rel_ops.append(f"{pref}{m_op.group(1)}")
            store.upsert_function(
                rva,
                {
                    "name": sname or None,
                    "domain": infer_domain_from_name(sname, comment),
                    "summary_cn": comment[:400] if comment else None,
                    "related_opcodes": rel_ops,
                    "verified_source": "protocol-index-110cn.json",
                },
                level="index_asset",
            )
            counts["pidx_syms"] += 1

    # 3.2 symbols-110cn-export.json
    sym_path = INDEX_110CN_DIR / "symbols-110cn-export.json"
    if sym_path.exists():
        sexp = json.loads(sym_path.read_text(encoding="utf-8"))
        comment_by_rva: dict[str, str] = {}
        for cm in sexp.get("comments", []) or []:
            nr = norm_rva(cm.get("rva") or cm.get("va"))
            if nr:
                txt = cm.get("plate") or cm.get("eol") or cm.get("pre") or ""
                if txt:
                    comment_by_rva[nr] = txt

        for fn in sexp.get("functions", []) or []:
            rva = fn.get("rva") or fn.get("va")
            nr = norm_rva(rva)
            fname = fn.get("name") or ""
            plate = fn.get("plate_comment") or (comment_by_rva.get(nr, "") if nr else "")
            rel_ops = [f"{m.group(1)}{m.group(2)}" for m in re.finditer(r"\b([CN]|ACK)(\d{1,4})\b", f"{fname} {plate}")]
            store.upsert_function(
                rva,
                {
                    "name": fname or None,
                    "class_or_module": fn.get("namespace") if fn.get("namespace") not in (None, "Global") else None,
                    "domain": infer_domain_from_name(fname, plate),
                    "summary_cn": plate[:400] if plate else None,
                    "related_opcodes": rel_ops,
                    "verified_source": "symbols-110cn-export.json",
                },
                level="index_asset",
            )
            counts["sym_funcs"] += 1

        for lb in sexp.get("labels", []) or []:
            rva = lb.get("rva") or lb.get("va")
            nr = norm_rva(rva)
            lname = lb.get("name") or ""
            if not lname or lname.startswith("LAB_") or lname.startswith("DAT_"):
                continue
            plate = comment_by_rva.get(nr, "") if nr else ""
            rel_ops = [f"{m.group(1)}{m.group(2)}" for m in re.finditer(r"\b([CN]|ACK)(\d{1,4})\b", f"{lname} {plate}")]
            store.upsert_function(
                rva,
                {
                    "name": lname,
                    "domain": infer_domain_from_name(lname, plate),
                    "summary_cn": plate[:400] if plate else None,
                    "related_opcodes": rel_ops,
                    "verified_source": "symbols-110cn-export.json",
                },
                level="index_asset",
            )
            counts["sym_labels"] += 1

    # 3.3 spec-m0-bakal-raid.json
    bakal_path = INDEX_110CN_DIR / "spec-m0-bakal-raid.json"
    if bakal_path.exists():
        bk = json.loads(bakal_path.read_text(encoding="utf-8"))
        # stream primitives -> functions
        for grp_name, prims in (bk.get("stream_primitives") or {}).items():
            if isinstance(prims, dict):
                for pname, prva in prims.items():
                    if isinstance(prva, str) and prva.startswith("0x"):
                        store.upsert_function(
                            prva,
                            {
                                "name": pname,
                                "class_or_module": f"stream_primitives.{grp_name}",
                                "domain": "bakal_legion",
                                "summary_cn": f"110CN 协议流/团本反序列化原语: {pname}",
                                "verified_source": "spec-m0-bakal-raid.json",
                            },
                            level="index_asset",
                        )

        # critical_breaking_diffs -> flows
        for diff in bk.get("critical_breaking_diffs_100_to_110", []) or []:
            did = (diff.get("id") or "diff").lower().replace("-", "_")
            store.upsert_flow(
                f"bakal_100_to_110_{did}",
                {
                    "domain": "bakal_legion",
                    "title": f"巴卡尔 100→110 协议破坏性差异 {diff.get('id')}: {', '.join(diff.get('opcodes', []))}",
                    "sequence_summary": diff.get("summary") or "",
                    "pitfalls": f"方向={diff.get('direction')}, 字节变化={diff.get('delta_bytes')}",
                    "related_opcodes": diff.get("opcodes") or [],
                    "verified_source": "spec-m0-bakal-raid.json",
                },
                overwrite=False,
            )

        g1 = bk.get("group1_shared_raid_diff") or {}
        for item in g1.get("c2s", []) or []:
            op = item.get("opcode")
            if op is None:
                continue
            wl = json.dumps(item.get("wire_layout"), ensure_ascii=False) if item.get("wire_layout") else None
            store.upsert_packet(
                "game",
                "C2S",
                int(op),
                {
                    "name_en": item.get("name"),
                    "domain": "bakal_legion",
                    "client_rvas": [item.get("rva")] if item.get("rva") else [],
                    "wire_layout": wl,
                    "notes": f"100→110状态: {item.get('status')} ({item.get('delta', '')})".strip(),
                    "verified_source": "spec-m0-bakal-raid.json",
                },
                level="index_asset",
            )
            counts["spec_bakal_pkt"] += 1

        for item in g1.get("acks", []) or []:
            op = item.get("opcode")
            if op is None:
                continue
            wl = f"success={item.get('success_body')} | failure={item.get('failure_body')}"
            store.upsert_packet(
                "game",
                "ACK",
                int(op),
                {
                    "domain": "bakal_legion",
                    "client_rvas": [item.get("rva")] if item.get("rva") else [],
                    "wire_layout": wl,
                    "notes": f"100→110状态: {item.get('status')}",
                    "verified_source": "spec-m0-bakal-raid.json",
                },
                level="index_asset",
            )
            counts["spec_bakal_pkt"] += 1

        for item in g1.get("s2c_notices", []) or []:
            op = item.get("opcode")
            if op is None:
                continue
            store.upsert_packet(
                "game",
                "NOTI",
                int(op),
                {
                    "domain": "bakal_legion",
                    "client_rvas": [item.get("rva")] if item.get("rva") else [],
                    "wire_layout": item.get("wire"),
                    "notes": item.get("note") or item.get("status"),
                    "verified_source": "spec-m0-bakal-raid.json",
                },
                level="index_asset",
            )
            counts["spec_bakal_pkt"] += 1

        for item in bk.get("group2_bakal_s2c_notices", []) or []:
            op = item.get("opcode")
            if op is None:
                continue
            rvas = [r for r in (item.get("entry_rva"), item.get("impl_rva")) if r]
            wl_parts = [item.get("wire")] if item.get("wire") else []
            if item.get("record_layout"):
                wl_parts.append(json.dumps(item["record_layout"], ensure_ascii=False))
            elif item.get("wire_layout"):
                wl_parts.append(json.dumps(item["wire_layout"], ensure_ascii=False))
            store.upsert_packet(
                "game",
                "NOTI",
                int(op),
                {
                    "name_en": item.get("name"),
                    "domain": "bakal_legion",
                    "client_rvas": rvas,
                    "wire_layout": " | ".join(wl_parts) if wl_parts else None,
                    "notes": item.get("log_string") or item.get("notes"),
                    "verified_source": "spec-m0-bakal-raid.json",
                },
                level="index_asset",
            )
            if item.get("impl_rva"):
                store.upsert_function(
                    item["impl_rva"],
                    {
                        "name": item.get("name"),
                        "class_or_module": "BakalRaid",
                        "domain": "bakal_legion",
                        "summary_cn": f"{item.get('name')} 实际消费者: {item.get('wire') or ''}",
                        "related_opcodes": [f"N{op}"],
                        "verified_source": "spec-m0-bakal-raid.json",
                    },
                    level="index_asset",
                )
            counts["spec_bakal_pkt"] += 1

        for item in bk.get("group3_bakal_c2s_requests", []) or []:
            op = item.get("opcode")
            if op is None:
                continue
            rvas = [item.get("sender_rva")] if item.get("sender_rva") else []
            rvas.extend(item.get("callers") or [])
            wl = json.dumps(item.get("wire_layout"), ensure_ascii=False) if item.get("wire_layout") else None
            note_extra = "含13B未初始化基类头(payload+13起为业务字段)" if item.get("has_13b_uninit_header") else None
            store.upsert_packet(
                "game",
                "C2S",
                int(op),
                {
                    "name_en": item.get("name"),
                    "domain": "bakal_legion",
                    "logical_len": str(item["wire_size"]) if item.get("wire_size") is not None else None,
                    "client_rvas": rvas,
                    "wire_layout": wl,
                    "notes": note_extra,
                    "verified_source": "spec-m0-bakal-raid.json",
                },
                level="index_asset",
            )
            counts["spec_bakal_pkt"] += 1

    # 3.4 spec-m0-legion-prebakal.json
    leg_path = INDEX_110CN_DIR / "spec-m0-legion-prebakal.json"
    if leg_path.exists():
        lg = json.loads(leg_path.read_text(encoding="utf-8"))
        # global packet rules & corrections -> flows
        gpr = (lg.get("meta") or {}).get("global_packet_rules") or {}
        if gpr.get("c2s_13b_header_padding"):
            rule = gpr["c2s_13b_header_padding"]
            store.upsert_flow(
                "legion_c2s_13b_uninit_header",
                {
                    "domain": "bakal_legion",
                    "title": "军团/巴卡尔结构体封包 13B 未初始化基类头规律",
                    "sequence_summary": rule.get("mechanism") or "",
                    "pitfalls": rule.get("server_requirement") or "",
                    "related_opcodes": rule.get("applies_to") or [],
                    "related_rvas": ["0x591e710", "0x5b677a0"],
                    "verified_source": "spec-m0-legion-prebakal.json",
                },
                overwrite=False,
            )
        if gpr.get("ack_callback_dl_convention"):
            rule = gpr["ack_callback_dl_convention"]
            store.upsert_flow(
                "legion_prebakal_ack_dl_flag",
                {
                    "domain": "bakal_legion",
                    "title": "军团与机械崛起:开战 ACK 回调 dl_flag 极性差异",
                    "sequence_summary": rule.get("legion_and_cloister_ack") or "",
                    "pitfalls": rule.get("pre_bakal_ack_2064") or "",
                    "related_opcodes": ["ACK2042", "ACK2043", "ACK2044", "ACK2045", "ACK2046", "ACK2079", "ACK2064"],
                    "related_rvas": ["0xe15b10"],
                    "verified_source": "spec-m0-legion-prebakal.json",
                },
                overwrite=False,
            )

        def ingest_legion_c2s_ack_list(items: list[dict[str, Any]], scope_note: str) -> None:
            for item in items or []:
                op = item.get("opcode")
                if op is None:
                    continue
                ename = item.get("enum_name")
                c2s = item.get("c2s") or {}
                ack = item.get("ack") or {}
                if c2s:
                    rvas = [c2s.get("sender_rva")] if c2s.get("sender_rva") else []
                    rvas.extend(c2s.get("callers") or [])
                    wl = json.dumps(c2s.get("fields"), ensure_ascii=False) if c2s.get("fields") else None
                    store.upsert_packet(
                        "game",
                        "C2S",
                        int(op),
                        {
                            "name_en": ename,
                            "domain": "bakal_legion",
                            "logical_len": str(c2s["payload_size"]) if c2s.get("payload_size") is not None else None,
                            "expects_ack": 1 if ack else None,
                            "client_rvas": rvas,
                            "wire_layout": wl,
                            "notes": c2s.get("note") or scope_note,
                            "verified_source": "spec-m0-legion-prebakal.json",
                        },
                        level="index_asset",
                    )
                    counts["spec_legion_pkt"] += 1
                if ack:
                    rvas = [r for r in (ack.get("handler_rva"), ack.get("consumer_rva")) if r]
                    wl = json.dumps(ack.get("fields"), ensure_ascii=False) if ack.get("fields") else ack.get("note")
                    store.upsert_packet(
                        "game",
                        "ACK",
                        int(op),
                        {
                            "name_en": ename,
                            "domain": "bakal_legion",
                            "logical_len": str(ack["payload_size"]) if ack.get("payload_size") is not None else None,
                            "client_rvas": rvas,
                            "wire_layout": wl,
                            "notes": ack.get("note") or scope_note,
                            "verified_source": "spec-m0-legion-prebakal.json",
                        },
                        level="index_asset",
                    )
                    counts["spec_legion_pkt"] += 1

        def ingest_legion_noti_list(items: list[dict[str, Any]], scope_note: str) -> None:
            for item in items or []:
                op = item.get("opcode")
                if op is None:
                    continue
                rvas = [r for r in (item.get("handler_rva"), item.get("consumer_rva")) if r]
                wl = json.dumps(item.get("fields"), ensure_ascii=False) if item.get("fields") else None
                store.upsert_packet(
                    "game",
                    "NOTI",
                    int(op),
                    {
                        "name_en": item.get("enum_name"),
                        "domain": "bakal_legion",
                        "logical_len": str(item["payload_size"]) if item.get("payload_size") is not None else None,
                        "client_rvas": rvas,
                        "wire_layout": wl,
                        "notes": item.get("note") or scope_note,
                        "verified_source": "spec-m0-legion-prebakal.json",
                    },
                    level="index_asset",
                )
                counts["spec_legion_pkt"] += 1

        g1 = lg.get("group1_legion_core_and_ispins") or {}
        ingest_legion_c2s_ack_list(g1.get("shared_c2s_and_ack"), "军团共用协议(伊斯大陆/次元回廊)")
        ingest_legion_noti_list(g1.get("shared_s2c_notices"), "军团共用通知")
        isp = g1.get("ispins_exclusive") or {}
        ingest_legion_c2s_ack_list(isp.get("c2s_and_ack"), "伊斯大陆专属协议")
        ingest_legion_noti_list(isp.get("s2c_notices"), "伊斯大陆专属通知")
        if g1.get("n2391_correction_guilty_gear"):
            gg = g1["n2391_correction_guilty_gear"]
            store.upsert_packet(
                "game",
                "NOTI",
                int(gg["opcode"]),
                {
                    "name_cn": "罪恶装备联动活动通知（非军团/伊斯大陆）",
                    "name_en": gg.get("enum_name"),
                    "domain": "events_misc",
                    "logical_len": str(gg["payload_size"]) if gg.get("payload_size") is not None else None,
                    "client_rvas": [gg.get("handler_rva")] if gg.get("handler_rva") else [],
                    "wire_layout": json.dumps(gg.get("fields"), ensure_ascii=False) if gg.get("fields") else None,
                    "notes": f"活动脚本={gg.get('event_script')}, UI={gg.get('ui_id')}",
                    "verified_source": "spec-m0-legion-prebakal.json",
                },
                level="index_asset",
            )

        g2 = lg.get("group2_dimension_cloister") or {}
        ingest_legion_c2s_ack_list(g2.get("exclusive_c2s_and_ack"), "大魔法师的次元回廊专属")
        ingest_legion_noti_list(g2.get("exclusive_s2c_notices"), "大魔法师的次元回廊专属通知")

        g3 = lg.get("group3_machine_revolution_pre_bakal") or {}
        ingest_legion_c2s_ack_list(g3.get("exclusive_c2s_and_ack"), "机械崛起:开战专属")
        ingest_legion_noti_list(g3.get("exclusive_s2c_notices"), "机械崛起:开战专属通知")

    return dict(counts)


# ---------------------------------------------------------------------------
# Stage 4: 加载 overrides/*.json 精标覆盖层 (只读!)
# ---------------------------------------------------------------------------

def load_overrides(store: KnowledgeStore) -> dict[str, int]:
    counts = Counter()
    if not OVERRIDES_DIR.exists():
        return dict(counts)
    for fp in sorted(OVERRIDES_DIR.glob("*.json")):
        try:
            doc = json.loads(fp.read_text(encoding="utf-8"))
        except Exception as exc:
            print(f"[WARN] 跳过无法解析的覆盖文件 {fp.name}: {exc}")
            continue
        file_domain = normalize_domain(doc.get("domain")) if doc.get("domain") else None
        src_default = f"overrides/{fp.name}"

        for p in doc.get("packets", []) or []:
            if not isinstance(p, dict) or p.get("opcode") is None:
                continue
            tr = (p.get("transport") or "game").lower()
            direction = (p.get("direction") or "C2S").upper()
            payload = dict(p)
            if not payload.get("domain") and file_domain:
                payload["domain"] = file_domain
            else:
                payload["domain"] = normalize_domain(payload.get("domain")) if payload.get("domain") else file_domain
            if not payload.get("verified_source"):
                payload["verified_source"] = src_default
            store.upsert_packet(tr, direction, int(p["opcode"]), payload, level="curated")
            counts["packets"] += 1

        for fn in doc.get("functions", []) or []:
            if not isinstance(fn, dict) or not fn.get("rva"):
                continue
            payload = dict(fn)
            if not payload.get("domain") and file_domain:
                payload["domain"] = file_domain
            else:
                payload["domain"] = normalize_domain(payload.get("domain")) if payload.get("domain") else file_domain
            if not payload.get("verified_source"):
                payload["verified_source"] = src_default
            store.upsert_function(fn["rva"], payload, level="curated")
            counts["functions"] += 1

        for fl in doc.get("flows", []) or []:
            if not isinstance(fl, dict) or not fl.get("flow_id"):
                continue
            payload = dict(fl)
            if not payload.get("domain") and file_domain:
                payload["domain"] = file_domain
            if not payload.get("verified_source"):
                payload["verified_source"] = src_default
            store.upsert_flow(fl["flow_id"], payload, overwrite=True)
            counts["flows"] += 1
        counts["files"] += 1
    return dict(counts)


# ---------------------------------------------------------------------------
# Stage 5: 写入 SQLite + 导出 JSONL & README.md
# ---------------------------------------------------------------------------

SCHEMA_SQL = """
DROP TABLE IF EXISTS packets;
DROP TABLE IF EXISTS functions;
DROP TABLE IF EXISTS flows;
DROP TABLE IF EXISTS meta;

CREATE TABLE packets (
    transport       TEXT NOT NULL,
    direction       TEXT NOT NULL,
    opcode          INTEGER NOT NULL,
    name_cn         TEXT,
    name_en         TEXT,
    domain          TEXT,
    crypto_slot     INTEGER,
    block_size      INTEGER,
    logical_len     TEXT,
    expects_ack     INTEGER,
    client_rvas     TEXT,
    server_status   TEXT,
    server_handler  TEXT,
    wire_layout     TEXT,
    notes           TEXT,
    auto_clues      TEXT,
    verified_level  TEXT NOT NULL,
    verified_source TEXT,
    PRIMARY KEY (transport, direction, opcode)
);

CREATE TABLE functions (
    rva             TEXT PRIMARY KEY,
    va              TEXT NOT NULL,
    name            TEXT,
    class_or_module TEXT,
    domain          TEXT,
    summary_cn      TEXT,
    related_opcodes TEXT,
    key_offsets     TEXT,
    verified_level  TEXT NOT NULL,
    verified_source TEXT
);

CREATE TABLE flows (
    flow_id          TEXT PRIMARY KEY,
    domain           TEXT,
    title            TEXT NOT NULL,
    sequence_summary TEXT,
    pitfalls         TEXT,
    related_opcodes  TEXT,
    related_rvas     TEXT,
    verified_source  TEXT
);

CREATE TABLE meta (
    key   TEXT PRIMARY KEY,
    value TEXT
);

CREATE INDEX idx_packets_opcode ON packets(opcode);
CREATE INDEX idx_packets_domain ON packets(domain);
CREATE INDEX idx_packets_status ON packets(server_status);
CREATE INDEX idx_functions_domain ON functions(domain);
CREATE INDEX idx_flows_domain ON flows(domain);
"""


def write_sqlite_and_exports(
    store: KnowledgeStore,
    meta_info: dict[str, Any],
) -> None:
    SCRIPT_DIR.mkdir(parents=True, exist_ok=True)
    EXPORTS_DIR.mkdir(parents=True, exist_ok=True)

    # 排序
    dir_order = {"C2S": 0, "ACK": 1, "NOTI": 2}
    sorted_packets = sorted(
        store.packets.values(),
        key=lambda r: (r["transport"], r["opcode"], dir_order.get(r["direction"], 9)),
    )
    sorted_functions = sorted(store.functions.values(), key=lambda r: int(r["rva"], 16))
    sorted_flows = sorted(store.flows.values(), key=lambda r: r["flow_id"])

    # 写入 SQLite (使用临时文件原子替换避免锁冲突)
    tmp_db = DB_PATH.with_suffix(".db.tmp")
    if tmp_db.exists():
        tmp_db.unlink()
    conn = sqlite3.connect(str(tmp_db))
    try:
        conn.executescript(SCHEMA_SQL)
        conn.executemany(
            """
            INSERT INTO packets (
                transport, direction, opcode, name_cn, name_en, domain,
                crypto_slot, block_size, logical_len, expects_ack,
                client_rvas, server_status, server_handler, wire_layout,
                notes, auto_clues, verified_level, verified_source
            ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
            [
                (
                    r["transport"],
                    r["direction"],
                    r["opcode"],
                    r["name_cn"],
                    r["name_en"],
                    r["domain"],
                    r["crypto_slot"],
                    r["block_size"],
                    r["logical_len"],
                    r["expects_ack"],
                    json.dumps(r["client_rvas"], ensure_ascii=False),
                    r["server_status"],
                    r["server_handler"],
                    r["wire_layout"],
                    r["notes"],
                    r["auto_clues"],
                    r["verified_level"],
                    r["verified_source"],
                )
                for r in sorted_packets
            ],
        )
        conn.executemany(
            """
            INSERT INTO functions (
                rva, va, name, class_or_module, domain, summary_cn,
                related_opcodes, key_offsets, verified_level, verified_source
            ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
            [
                (
                    r["rva"],
                    r["va"],
                    r["name"],
                    r["class_or_module"],
                    r["domain"],
                    r["summary_cn"],
                    json.dumps(r["related_opcodes"], ensure_ascii=False),
                    r["key_offsets"],
                    r["verified_level"],
                    r["verified_source"],
                )
                for r in sorted_functions
            ],
        )
        conn.executemany(
            """
            INSERT INTO flows (
                flow_id, domain, title, sequence_summary, pitfalls,
                related_opcodes, related_rvas, verified_source
            ) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
            """,
            [
                (
                    r["flow_id"],
                    r["domain"],
                    r["title"],
                    r["sequence_summary"],
                    r["pitfalls"],
                    json.dumps(r["related_opcodes"], ensure_ascii=False),
                    json.dumps(r["related_rvas"], ensure_ascii=False),
                    r["verified_source"],
                )
                for r in sorted_flows
            ],
        )
        conn.executemany(
            "INSERT INTO meta (key, value) VALUES (?, ?)",
            [(k, json.dumps(v, ensure_ascii=False) if not isinstance(v, str) else v) for k, v in meta_info.items()],
        )
        conn.commit()
    finally:
        conn.close()
    os.replace(tmp_db, DB_PATH)

    # 导出 JSONL
    with (EXPORTS_DIR / "packets.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for r in sorted_packets:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    with (EXPORTS_DIR / "functions.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for r in sorted_functions:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    with (EXPORTS_DIR / "flows.jsonl").open("w", encoding="utf-8", newline="\n") as f:
        for r in sorted_flows:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")

    # 生成 README.md
    write_readme(sorted_packets, sorted_functions, sorted_flows, meta_info)


def write_readme(
    packets: list[dict[str, Any]],
    functions: list[dict[str, Any]],
    flows: list[dict[str, Any]],
    meta_info: dict[str, Any],
) -> None:
    by_dir = Counter(p["direction"] for p in packets)
    by_lvl = Counter(p["verified_level"] for p in packets)
    c2s_status = Counter(p["server_status"] or "unknown" for p in packets if p["direction"] == "C2S")

    dom_stats: dict[str, Counter[str]] = defaultdict(Counter)
    for p in packets:
        d = p["domain"] or "uncategorized"
        dom_stats[d]["total"] += 1
        dom_stats[d][p["direction"]] += 1
        if p["direction"] == "C2S" and p["server_status"] == "implemented":
            dom_stats[d]["impl"] += 1
        if p["direction"] == "C2S" and p["server_status"] == "silent":
            dom_stats[d]["silent"] += 1
        if p["verified_level"] == "curated":
            dom_stats[d]["curated"] += 1

    lines = [
        "# 110CN 协议与函数知识库 (`dnf110_knowledge.db`)",
        "",
        f"> 生成时间：`{meta_info['generated_at']}` | 构建耗时：`{meta_info['total_elapsed_sec']}s` | 目标二进制：`DNF.exe` (ImageBase `0x140000000`)",
        "",
        "## 1. 数据总览",
        "",
        "| 维度 | 数量 | 说明 |",
        "| :--- | ---: | :--- |",
        f"| **协议总记录 (`packets`)** | **{len(packets)}** | C2S: {by_dir['C2S']} / ACK: {by_dir['ACK']} / NOTI: {by_dir['NOTI']} |",
        f"| **客户端函数 (`functions`)** | **{len(functions)}** | 含 Ghidra 符号、精标函数及关键反序列化原语 |",
        f"| **关键流程/避坑 (`flows`)** | **{len(flows)}** | 跨包顺序、13B基类头、dl_flag 极性等核心规则 |",
        f"| **DNF.exe 二进制直扫** | C2S {meta_info['binary_c2s_uniq']} / ACK {meta_info['binary_ack_uniq']} / NOTI {meta_info['binary_noti_uniq']} | 附官方枚举名表 CMD {meta_info['enum_cmd_count']} + NOTI {meta_info['enum_noti_count']} |",
        f"| **C2S 服务端对接状态** | implemented {c2s_status['implemented']} / silent {c2s_status['silent']} / missing {c2s_status['missing']} | 自动解析 `GameplayRoutes.CreateClient110BridgeRoutes` 与 `Client110BridgeModule` |",
        f"| **协议验证层级** | curated {by_lvl['curated']} / index_asset {by_lvl['index_asset']} / auto_binary {by_lvl['auto_binary']} / auto_server {by_lvl['auto_server']} | 合并优先级：`overrides/*.json` > `index-110cn` > 二进制/源码自动扫描 |",
        "",
        "## 2. 常用秒查与增量回写命令",
        "",
        "```powershell",
        "# 按 Opcode 秒查（同时列出 C2S / ACK / NOTI + 关联函数 + 关联流程）",
        "python query_110cn.py 2068",
        "python query_110cn.py N2294",
        "",
        "# 按 RVA / VA 查客户端函数及关联包",
        "python query_110cn.py --rva 0x11f41f0",
        "",
        "# 跨 packets / functions / flows 全文模糊搜索",
        "python query_110cn.py --search 血量",
        "",
        "# 按业务域浏览 / 查看客户端存在但服务端未对接的包",
        "python query_110cn.py --domain bakal_legion",
        "python query_110cn.py --missing --domain bakal_legion",
        "",
        "# 新反编译结果一键回写到 overrides/manual_updates.json 并自动入库",
        "python query_110cn.py --add-packet --opcode 2068 --direction C2S --name-cn 巴卡尔战报 --domain bakal_legion --logical-len 121",
        "python query_110cn.py --add-func --rva 0x11f41f0 --name HandleBakalMonsterInfo --domain bakal_legion --summary-cn \"怪物血量同步\"",
        "python query_110cn.py --add-flow --flow-id my_flow --domain bakal_legion --title \"流程标题\" --sequence \"C2061 -> N2\"",
        "",
        "# 全量重建数据库（--no-cache 强制重新扫描 DNF.exe）",
        "python build_knowledge_db.py",
        "python build_knowledge_db.py --no-cache",
        "```",
        "",
        "## 3. 各业务域数量汇总",
        "",
        "| 业务域 (`domain`) | 总协议数 | C2S | ACK | NOTI | C2S 已实现 | C2S 静默 | 精标 (`curated`) |",
        "| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    for dom, cnt in sorted(dom_stats.items(), key=lambda kv: (-kv[1]["total"], kv[0])):
        lines.append(
            f"| `{dom}` | {cnt['total']} | {cnt['C2S']} | {cnt['ACK']} | {cnt['NOTI']} | {cnt['impl']} | {cnt['silent']} | {cnt['curated']} |"
        )

    lines.extend(["", "## 4. 高频关键流程与避坑速查 (`flows`)", ""])
    if flows:
        for fl in flows[:30]:
            ops = ", ".join(fl.get("related_opcodes") or [])
            lines.append(f"- **`{fl['flow_id']}`** (`{fl['domain']}`) — **{fl['title']}**")
            if fl.get("sequence_summary"):
                lines.append(f"  - 流程：{fl['sequence_summary'][:240]}")
            if fl.get("pitfalls"):
                lines.append(f"  - 避坑：{fl['pitfalls'][:240]}")
            if ops:
                lines.append(f"  - 关联包：`{ops}`")
    else:
        lines.append("_暂无记录_")

    lines.append("")
    README_PATH.write_text("\n".join(lines), encoding="utf-8", newline="\n")


# ---------------------------------------------------------------------------
# 主流程编排
# ---------------------------------------------------------------------------

def build_all(use_cache: bool = True, quiet: bool = False) -> dict[str, Any]:
    t_total = time.perf_counter()
    store = KnowledgeStore()

    # 1. 二进制扫描
    bin_data = scan_dnf_exe(use_cache=use_cache)
    cmd_names: dict[int, str] = {int(k): v for k, v in bin_data["cmd_names"].items()}
    noti_names: dict[int, str] = {int(k): v for k, v in bin_data["noti_names"].items()}
    ack_rvas: dict[int, list[str]] = {int(k): v for k, v in bin_data["ack"].items()}
    noti_rvas: dict[int, list[str]] = {int(k): v for k, v in bin_data["noti"].items()}
    c2s_rvas: dict[int, list[str]] = {int(k): v for k, v in bin_data["c2s"].items()}
    func_clues: dict[str, str] = bin_data["func_clues"]

    def join_clues(rva_list: list[str]) -> str | None:
        parts: list[str] = []
        seen: set[str] = set()
        for r in rva_list[:4]:
            c = func_clues.get(r)
            if c:
                for seg in c.split(" | "):
                    if seg and seg not in seen:
                        seen.add(seg)
                        parts.append(seg)
        return " | ".join(parts[:8]) if parts else None

    # 写入二进制扫描出的 C2S / ACK / NOTI
    for op, rvas in c2s_rvas.items():
        ename = cmd_names.get(op)
        clues = join_clues(rvas)
        store.upsert_packet(
            "game",
            "C2S",
            op,
            {
                "name_en": ename,
                "domain": infer_domain_from_name(ename, clues),
                "expects_ack": 1 if op in ack_rvas else 0,
                "client_rvas": rvas,
                "auto_clues": clues,
                "verified_source": "DNF.exe::0x591da00",
            },
            level="auto_binary",
        )

    for op, rvas in ack_rvas.items():
        ename = cmd_names.get(op)
        clues = join_clues(rvas)
        store.upsert_packet(
            "game",
            "ACK",
            op,
            {
                "name_en": ename,
                "domain": infer_domain_from_name(ename, clues),
                "client_rvas": rvas,
                "auto_clues": clues,
                "verified_source": "DNF.exe::ACK_REG(0x45c8ee0/0x45c8f20/0x45cb510)",
            },
            level="auto_binary",
        )

    for op, rvas in noti_rvas.items():
        ename = noti_names.get(op)
        clues = join_clues(rvas)
        store.upsert_packet(
            "game",
            "NOTI",
            op,
            {
                "name_en": ename,
                "domain": infer_domain_from_name(ename, clues),
                "client_rvas": rvas,
                "auto_clues": clues,
                "verified_source": "DNF.exe::NOTI_REG(0x45c8fd0/0x45c9010/0x45cc280)",
            },
            level="auto_binary",
        )

    # 2. 服务端源码扫描 (logical_len + server_status + server_handler)
    consts = collect_csharp_constants(SERVER_SRC_ROOT)
    trim_lengths = parse_trim_known_c2s_padding(SERVER_SRC_ROOT, consts)
    srv_routes = parse_110cn_server_routes(SERVER_SRC_ROOT, consts)

    for op, lrule in trim_lengths.items():
        ename = cmd_names.get(op)
        store.upsert_packet(
            "game",
            "C2S",
            op,
            {
                "name_en": ename,
                "domain": infer_domain_from_name(ename),
                "logical_len": lrule,
                "verified_source": "Client110PacketCodec.cs::TrimKnownC2SPadding",
            },
            level="auto_server",
        )
        # 无论该包之前是不是 auto_binary，服务端显式裁剪长度始终可补充 logical_len
        rec = store.packets[("game", "C2S", op)]
        if not rec.get("logical_len"):
            rec["logical_len"] = lrule

    for (tr, op), info in srv_routes.items():
        ename = cmd_names.get(op) if tr == "game" else None
        store.upsert_packet(
            tr,
            "C2S",
            op,
            {
                "name_en": ename,
                "domain": infer_domain_from_name(ename),
                "server_status": info["server_status"],
                "server_handler": info["server_handler"],
                "verified_source": f"Server/src::{info['server_handler']}",
            },
            level="auto_server",
        )
        # 确保二进制已扫描出的 C2S 也被填上最新的服务端源码挂载状态
        rec = store.packets[(tr, "C2S", op)]
        rec["server_status"] = info["server_status"]
        rec["server_handler"] = info["server_handler"]

    # 未挂载的客户端 C2S 标记为 missing
    for (tr, direction, _op), rec in store.packets.items():
        if direction == "C2S" and not rec.get("server_status"):
            rec["server_status"] = "missing"

    # 3. 导入已有逆向资产 (index-110cn/*.json)
    asset_counts = load_existing_assets(store)

    # 对所有 Game 协议回填官方 ENUM_* 枚举名（如果 index_asset 覆盖成了短别名或为空，保留更丰富的信息）
    for (tr, direction, op), rec in store.packets.items():
        if tr != "game":
            continue
        official = noti_names.get(op) if direction == "NOTI" else cmd_names.get(op)
        if official:
            if not rec.get("name_en"):
                rec["name_en"] = official
            elif official not in rec["name_en"] and rec["verified_level"] != "curated":
                rec["name_en"] = f"{official} ({rec['name_en']})"
        if not rec.get("domain") or rec["domain"] == "uncategorized":
            rec["domain"] = infer_domain_from_name(rec.get("name_en"), rec.get("auto_clues"))

    # 4. 叠加 overrides/*.json 精标覆盖层（最高优先级）
    override_counts = load_overrides(store)

    # 5. 写入 SQLite + 导出 JSONL & README.md
    total_elapsed = round(time.perf_counter() - t_total, 2)
    meta_info = {
        "generated_at": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "total_elapsed_sec": total_elapsed,
        "binary_scan_sec": bin_data["elapsed_sec"],
        "binary_c2s_uniq": len(c2s_rvas),
        "binary_ack_uniq": len(ack_rvas),
        "binary_noti_uniq": len(noti_rvas),
        "enum_cmd_count": len(cmd_names),
        "enum_noti_count": len(noti_names),
        "server_trim_rules": len(trim_lengths),
        "server_mounted_routes": len(srv_routes),
        "asset_counts": asset_counts,
        "override_counts": override_counts,
        "total_packets": len(store.packets),
        "total_functions": len(store.functions),
        "total_flows": len(store.flows),
    }
    write_sqlite_and_exports(store, meta_info)

    if not quiet:
        print(f"[OK] 110CN 知识库构建完成 (耗时 {total_elapsed}s, 二进制扫描 {bin_data['elapsed_sec']}s)")
        print(
            f"     DNF.exe 扫出: C2S={len(c2s_rvas)} ({bin_data['stats'].get('c2s_resolved', 0)} calls), "
            f"ACK={len(ack_rvas)} ({bin_data['stats'].get('ack_resolved', 0)} regs), "
            f"NOTI={len(noti_rvas)} ({bin_data['stats'].get('noti_resolved', 0)} regs)"
        )
        print(f"     官方枚举表:   ENUM_CMDPACKET={len(cmd_names)}, ENUM_NOTIPACKET={len(noti_names)}")
        print(f"     服务端源码:   Trim规则={len(trim_lengths)}, 110CN挂载路由={len(srv_routes)}")
        print(f"     精标覆盖层:   {override_counts}")
        print(
            f"     合并入库总计: packets={len(store.packets)}, "
            f"functions={len(store.functions)}, flows={len(store.flows)}"
        )
        print(f"     数据库路径:   {DB_PATH}")
    return meta_info


def main() -> None:
    parser = argparse.ArgumentParser(description="110CN 协议与函数知识库全量构建管线")
    parser.add_argument("--no-cache", action="store_true", help="忽略二进制扫描缓存，强制全量重扫 DNF.exe")
    parser.add_argument("--quiet", action="store_true", help="静默模式")
    args = parser.parse_args()
    build_all(use_cache=not args.no_cache, quiet=args.quiet)


if __name__ == "__main__":
    main()
