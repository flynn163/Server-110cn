#!/usr/bin/env python3
"""
110CN 奇迹缝纫机（490712829）与奇迹线团（490712830）商城上架及去过期 PVF 补丁脚本（幂等）。
1. 在 etc/(r)cerashop.etc 的 [item event] 分区上架（参考国服原价）：
   - SKU 106651: 490712829 奇迹缝纫机 (1个, 500 点券)
   - SKU 106652: 490712830 奇迹线团   (1个, 1000 点券)
2. 移除 490712829、490712830 及 S/A 组全部装扮套装礼盒的 [expiration date] 过期标签。
"""
import argparse
import shutil
import struct
import sys
import zlib
from pathlib import Path

TOOL_DIR = Path(__file__).resolve().parent.parent / "Festival2021"
sys.path.insert(0, str(TOOL_DIR))
import patch_pvf as pvf  # noqa: E402

SEWING_ID = 490712829
THREAD_ID = 490712830
SEWING_SKU = 106651
THREAD_SKU = 106652
SEWING_CERA = 500
THREAD_CERA = 1000


def decode_tokens(archive: pvf.Archive, index: int) -> list[tuple[int, int]]:
    return list(struct.iter_unpack("<Bi", archive.raw(index)))


def encode_tokens(tokens: list[tuple[int, int]]) -> bytes:
    buf = bytearray(len(tokens) * 5)
    for i, (k, v) in enumerate(tokens):
        struct.pack_into("<Bi", buf, i * 5, k, v)
    return bytes(buf)


def strip_expiration(archive: pvf.Archive, tokens: list[tuple[int, int]]) -> tuple[list[tuple[int, int]], bool]:
    out: list[tuple[int, int]] = []
    changed = False
    i = 0
    n = len(tokens)
    while i < n:
        k, v = tokens[i]
        if k == 3 and archive.string(v) == "[expiration date]":
            changed = True
            i += 1
            while i < n and tokens[i][0] != 3:
                i += 1
            continue
        out.append((k, v))
        i += 1
    return out, changed


def patch_cerashop(archive: pvf.Archive, tokens: list[tuple[int, int]]) -> tuple[list[tuple[int, int]], bool]:
    # 定位 [item event] 与 [/item event]
    start_idx = None
    end_idx = None
    for i, (k, v) in enumerate(tokens):
        if k == 3:
            s = archive.string(v)
            if s == "[item event]":
                start_idx = i
            elif s == "[/item event]" and start_idx is not None:
                end_idx = i
                break
    if start_idx is None or end_idx is None:
        raise RuntimeError("etc/(r)cerashop.etc 缺少 [item event] 分区")

    # 查找已有 '1个' 的字符串表索引
    one_str_idx = None
    for i in range(start_idx + 1, end_idx):
        k, v = tokens[i]
        if k == 6 and archive.string(v) == "1个":
            one_str_idx = v
            break
    if one_str_idx is None:
        for k, v in tokens:
            if k == 6 and archive.string(v) == "1个":
                one_str_idx = v
                break
    if one_str_idx is None:
        raise RuntimeError("字符串表中未找到 '1个'")

    # 检查是否已上架
    existing_skus = set()
    existing_items = set()
    body = tokens[start_idx + 1 : end_idx]
    for pos in range(0, len(body), 9):
        row = body[pos : pos + 9]
        if len(row) == 9 and row[0][0] == 0 and row[1][0] == 0:
            existing_skus.add(row[0][1])
            existing_items.add(row[1][1])

    to_add: list[tuple[int, int]] = []
    if SEWING_SKU not in existing_skus and SEWING_ID not in existing_items:
        to_add.extend([
            (0, SEWING_SKU), (0, SEWING_ID), (0, 1), (0, 0), (0, 0), (0, SEWING_CERA),
            (6, one_str_idx), (0, 0), (0, 0),
        ])
    if THREAD_SKU not in existing_skus and THREAD_ID not in existing_items:
        to_add.extend([
            (0, THREAD_SKU), (0, THREAD_ID), (0, 1), (0, 0), (0, 0), (0, THREAD_CERA),
            (6, one_str_idx), (0, 0), (0, 0),
        ])
    if not to_add:
        return tokens, False

    new_tokens = tokens[:end_idx] + to_add + tokens[end_idx:]
    return new_tokens, True


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--pvf", default=r"C:\Games\110CN\110CN\Script.pvf")
    parser.add_argument("--sidecar", default=r"C:\Games\110CN\110CN\sk.dat")
    parser.add_argument("--profile", default=r"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--no-backup", action="store_true")
    args = parser.parse_args()

    pvf_path = Path(args.pvf)
    sidecar_path = Path(args.sidecar)
    profile_path = Path(args.profile)

    envelope = pvf.Client100Envelope(sidecar_path.read_bytes(), profile_path)
    archive = pvf.Archive(pvf_path.read_bytes(), envelope)

    base = archive.find_targets({
        "etc/(r)cerashop.etc": "etc/(r)cerashop.etc",
        "list/stackable.lst": "list/stackable.lst",
        "stackable/cash/chn_490712829.stk": "stackable/cash/chn_490712829.stk",
        "stackable/cash/chn_490712830.stk": "stackable/cash/chn_490712830.stk",
    })

    # 提取 490712829 的 S/A 组礼盒 ID
    sew_toks = decode_tokens(archive, base["stackable/cash/chn_490712829.stk"])
    sa_ids: set[int] = set()
    grp = None
    for k, v in sew_toks:
        if k == 3:
            grp = archive.string(v)
        elif grp in ("[s group]", "[a group]") and k == 0 and v >= 490000000:
            sa_ids.add(v)

    # 解析 stackable.lst 定位 S/A 组路径
    stk_map: dict[int, str] = {}
    last_id = None
    for k, v in struct.iter_unpack("<Bi", archive.raw(base["list/stackable.lst"])):
        if k == 0:
            last_id = v
        elif k == 6 and last_id is not None:
            rel = archive.string(v).replace("\\", "/").lstrip("/").lower()
            if not rel.startswith("stackable/"):
                rel = "stackable/" + rel
            stk_map[last_id] = rel

    sa_paths = {stk_map[i]: stk_map[i] for i in sorted(sa_ids) if i in stk_map}
    sa_indices = archive.find_targets(sa_paths) if sa_paths else {}

    replacements: dict[int, bytes] = {}

    # 1. 上架 cerashop
    cera_idx = base["etc/(r)cerashop.etc"]
    cera_new, cera_changed = patch_cerashop(archive, decode_tokens(archive, cera_idx))
    if cera_changed:
        replacements[cera_idx] = encode_tokens(cera_new)

    # 2. 清理 490712829 / 490712830 / S+A 组礼盒过期时间
    exp_cleaned = 0
    for key in ("stackable/cash/chn_490712829.stk", "stackable/cash/chn_490712830.stk"):
        idx = base[key]
        new_t, ch = strip_expiration(archive, decode_tokens(archive, idx))
        if ch:
            replacements[idx] = encode_tokens(new_t)
            exp_cleaned += 1

    for path, idx in sa_indices.items():
        new_t, ch = strip_expiration(archive, decode_tokens(archive, idx))
        if ch:
            replacements[idx] = encode_tokens(new_t)
            exp_cleaned += 1

    print(f"cerashop_changed={cera_changed}, sa_boxes_found={len(sa_indices)}, expiration_stripped={exp_cleaned}, total_replacements={len(replacements)}")
    if args.dry_run or not replacements:
        return 0

    if not args.no_backup:
        bak = pvf_path.with_suffix(".pvf.bak_before_sewing")
        if not bak.exists():
            shutil.copy2(pvf_path, bak)
            print(f"Backup written: {bak}")

    payload = bytearray()
    new_group = archive.group_count
    prepared = list(replacements.items())
    for index, raw in prepared:
        struct.pack_into("<3i", archive.table, index * 24 + 8, new_group, len(payload), len(raw))
        payload.extend(raw)
    compressed = pvf._crypt("mAIn", zlib.compress(payload, 9))
    names = archive.names[:8] + b"".join(pool.encoded() for pool in archive.pools) + archive.name_suffix
    body_end = archive.body_end + len(compressed)
    body_size = archive.body_size + len(compressed)
    group_bytes = archive.group_bytes + struct.pack("<2i", body_end, len(payload))
    struct.pack_into("<i", archive.header, 32, body_size)
    struct.pack_into("<i", archive.header, 36, new_group + 1)
    struct.pack_into("<i", archive.header, 44, len(names))
    candidate = bytearray(pvf._crypt("iNfO", archive.header))
    candidate.extend(archive.table)
    candidate.extend(archive.hash_block)
    candidate.extend(names)
    candidate.extend(pvf._crypt("Gidx", group_bytes))
    candidate.extend(memoryview(archive.data)[archive.body_start : archive.body_start + archive.body_end])
    candidate.extend(compressed)
    candidate.extend(memoryview(archive.data)[archive.body_start + archive.body_end :])
    envelope.apply_in_place(candidate, encrypt=True)

    # Readback 校验
    verification = pvf.Archive(candidate, envelope)
    for index, raw in prepared:
        if verification.raw(index) != raw:
            raise RuntimeError(f"PVF readback verification failed for index {index}")

    tmp = pvf_path.with_suffix(".pvf.tmp_sewing")
    tmp.write_bytes(candidate)
    tmp.replace(pvf_path)
    print(f"Patched PVF written & verified: {pvf_path} ({len(candidate)} bytes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
