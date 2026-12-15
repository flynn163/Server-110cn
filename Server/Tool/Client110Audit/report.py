"""Validate the three independent exports and produce filterable review queues."""
from collections import Counter
import csv
import json
from pathlib import Path


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def safe(value):
    if isinstance(value, str) and value.lstrip().startswith(("=", "+", "-", "@")):
        return "'" + value
    return value


def review(path, headings, rows):
    with path.open("w", encoding="utf-8-sig", newline="") as output:
        writer = csv.writer(output)
        writer.writerow(headings)
        for row in rows:
            writer.writerow(map(safe, row))


def number_list(values):
    return "、".join(map(str, values)) or "无"


def route_rows(dest, routes, observations):
    with (dest / "routes/client-requests.csv").open(encoding="utf-8-sig", newline="") as fp:
        rows = list(csv.DictReader(fp))
    keys = {(row["transport"], row["packet_class"], row["opcode"]) for row in rows}
    require(len(keys) == len(rows) == routes["compared_requests"], "Request inventory mismatch")
    require(Counter(r["route_status"] for r in rows) == routes["by_route_status"], "Route status mismatch")
    require(sum(int(r["dispatch_count"] or 0) for r in rows) == observations["dispatch_count"],
            "Lost observed requests")
    def priority(row):
        samples = int(row["dispatch_count"] or 0)
        if samples and row["route_status"] == "no_route":
            return 0, -samples
        if samples and row["route_status"] == "observation_only" and row["expects_ack"] == "1":
            return 1, -samples
        if row["client_evidence"] == "curated" and row["route_status"] == "no_route":
            return 2, -samples
        return 3, -samples

    selected = sorted(rows, key=priority)
    review(dest / "请求待查.csv", ["连接", "类别", "请求号", "说明", "英文名", "处理方式", "客户端证据",
                                  "有应答处理", "样本次数", "历史不支持", "未排队回包", "历史拒绝", "备注"],
           ([r[k] for k in ("transport", "packet_class", "opcode", "name_cn", "name_en", "route_status",
                            "client_evidence", "expects_ack", "dispatch_count", "unsupported_count", "zero_reply_count",
                            "rejected_count", "notes")]
            for r in selected if r["route_status"] != "handler" or int(r["unsupported_count"] or 0)))


def quest_rows(dest, quests):
    rows = read(dest / "quests/inventory.json")
    main = [r for r in rows if (r["Raw"] or {}).get("Grade") == "epic"]
    require(len({r["Id"] for r in rows}) == len(rows) ==
            quests["Mainline"] + quests["Episodes"] + quests["DependencyRows"], "Quest index mismatch")
    require(len(main) == quests["Mainline"] and Counter(r["Flow"]["Submission"] for r in main) == quests["Submission"],
            "Quest submission count mismatch")

    def export(row):
        flow, raw, definition = row["Flow"], row["Raw"] or {}, row["Definition"] or {}
        return [row["Id"], raw.get("Grade"), raw.get("Type"), definition.get("MinimumLevel"),
                " | ".join(flow["Findings"]), flow["Acceptance"], flow["Projection"], flow["Objective"],
                flow["Submission"], number_list(f'{r["Gate"]}/{r["Dungeon"]}/{r["Maze"]}/{r["Difficulty"]}'
                                                for r in flow["Routes"]),
                number_list(flow["Unlocked"]), raw.get("Path")]

    headings = ["任务", "类型", "条件", "最低等级", "待核对", "接取", "展示", "目标", "交付",
                "区域/副本/迷宫/难度", "后继候选", "资源路径"]
    review(dest / "主线明细.csv", headings, map(export, sorted(rows, key=lambda r: (not r["Flow"]["Findings"], r["Id"]))))
    # Keep pending coverage separate from observed transaction failures.
    pending = []
    for row in sorted(rows, key=lambda row: row["Id"]):
        flow = row["Flow"]
        submitted = flow["Submission"].endswith("/ submitted / replay")
        if submitted and not flow["Findings"]:
            continue
        if flow["Acceptance"] == "probe failed":
            status = "检查异常"
        elif not row["Definition"] and not row["Raw"]:
            status = "依赖定义未收录"
        elif submitted:
            status = "已提交并重放，另有待核对项"
        elif flow["Submission"].startswith(("not exercised", "not run")):
            status = "未验证交付"
        else:
            status = "交付流程待查"
        pending.append([status, *export(row)])
    review(dest / "任务待查.csv", ["检查结果", *headings], pending)
    return Counter(r["Flow"]["Objective"] for r in main), Counter(r["Flow"]["Submission"].split(" / ")[0] for r in main)


def item_rows(dest, items):
    require(items.get("GiftChecks") == "attempted", "Gift scan was skipped")
    seen, status, routes, fatigue_dual = set(), Counter(), Counter(), []

    def records():
        with (dest / "items/stackables.tsv").open(encoding="utf-8-sig", newline="") as fp:
            for r in csv.DictReader(fp, delimiter="\t", quoting=csv.QUOTE_NONE):
                key = int(r["id"])
                require(key not in seen, f"Duplicate item {key}")
                seen.add(key)
                status[r["status"]] += 1
                rules = r["prepared_routes"].split("; ") if r["prepared_routes"] else []
                routes.update(rules)
                if "C44/client-effect" in rules and "[add fatigue]" in r["pvf_action"]:
                    fatigue_dual.append(key)
                if r["status"] in ("definition-incomplete", "candidate-without-prepared-route", "resource-read-error"):
                    yield [key, r["name"], r["intent"], r["status"], r["reasons"], r["pvf_lifetime"],
                           r["pvf_type"], r["pvf_action"], r["prepared_routes"], r["path"]]

    review(dest / "道具待查.csv", ["道具", "名称", "用途", "检查状态", "原因", "期限标记", "类型", "动作",
                                  "已有定义", "资源路径"], records())
    require(len(seen) == items["Count"] and status == items["ByStatus"] and routes == items["ByRoute"],
            "Item counts or prepared routes do not match")
    return status, routes, fatigue_dual


def summarize(dest):
    dest = Path(dest)
    manifest, observed = read(dest / "inputs.json"), read(dest / "observed-summary.json")
    routes = read(dest / "routes/route-summary.json")
    quests, items = (read(dest / group / "summary.json") for group in ("quests", "items"))
    hashes = manifest["sha256"]
    require(routes["pvf_sha256"] == quests["PvfSha256"] == items["PvfSha256"] == hashes[manifest["pvf"]]
            and routes["profile_sha256"] == quests["ProfileSha256"] == items["ProfileSha256"] == hashes[manifest["profile"]]
            and items["SidecarSha256"] == hashes["sk.dat"] and routes["host_sha256"] == hashes["Serve100.Host.dll"]
            and routes["knowledge_sha256"] == hashes[manifest.get("packets", "packets.jsonl")], "Mixed input versions")
    route_rows(dest, routes, observed)
    objectives, submissions = quest_rows(dest, quests)
    status, rules, unsafe = item_rows(dest, items)
    states = Counter(routes["by_route_status"])
    gaps = Counter(routes["no_route_by_client_evidence"])
    missing = routes["observed_without_current_route"]
    flagged = quests["Acceptance"].get("probe failed", 0)
    simulated = sum(count for label, count in quests["Submission"].items() if "synthetic clear" in label)
    dialogue = sum(count for label, count in quests["Submission"].items() if " / callback / " in label)
    arrival = sum(count for label, count in quests["Submission"].items() if "movement receipt restored" in label)
    report = f"""# 110CN 三项 P0 检查

检查按本地代码和指定资源执行。输入版本与 SHA-256 在 [inputs.json](inputs.json) 中。扫描完成仅表示清单通过一致性核对。

## 请求分发

{routes['compared_requests']:,} 个连接、类别和请求号组合。主业务处理 {states['handler']} 个，专用分发 {states['conditional_dispatcher']} 个，仅观察 {states['observation_only']} 个，遥测 {states['telemetry']} 个，固定或兼容应答 {states['static_reply'] + states['compatibility_reply']} 个。

未注册 {states['no_route']:,} 个，其中 {gaps['enum_only']} 个只有枚举名称，{gaps['auto_binary']} 个来自客户端自动识别，{gaps['curated']} 个已有人工整理的协议记录。不能把历史枚举全部计作当前故障。

- 本地日志 {observed['files']} 份，去重后 {observed['dispatch_count']:,} 次请求，覆盖 {observed['routes']} 个组合，跳过 {observed['malformed']} 条无效记录。未提供的日志不在统计中。
- 有样本但无当前路由的请求为 {number_list(missing)}。有应答处理证据但样本静默的请求为 {number_list(routes['observed_silent_with_registered_ack'])}。零回包也可能是单向通知或异步处理，需按业务复核。
- [请求待查](请求待查.csv) · [全部请求](routes/client-requests.csv) · [历史请求统计](observed-summary.json)

## 主线与外传

索引 {quests['Indexed']:,} 项，逐条检查主线 {quests['Mainline']} 项、剧情外传 {quests['Episodes']} 项、额外依赖 {quests['DependencyRows']} 项。预置前置条件和职业分支后，主线接取成功 {quests['Acceptance'].get('accepted with seeded prerequisites and character branch', 0)} 项，匹配副本路线 {quests['MainlineWithRoute']} 项，检查异常 {flagged} 项。

- {submissions['SQLite accepted']} 项通过隔离 SQLite 的接取、提前提交拒绝、目标推进、交付、重复提交验证。其中模拟清图 {simulated} 项、对话 {dialogue} 项、移动到达并重连 {arrival} 项。其余见交付列。匹配路线不验证打怪、出生和开门。
- {quests['MainlineWithFindings']} 项带待核对记录，其中城镇目标采样未命中 {objectives['no sampled reachable target position']} 项。只预置直接前置，城镇相位和原生移动仍需交叉核对。
- 后继候选根据提交前后的实际状态差异推算。未执行交付的任务保留空候选。单项验证按任务准备角色，未模拟同一角色连续升级。
- [任务待查](任务待查.csv) · [主线明细](主线明细.csv) · [任务汇总](quests/summary.json) · [完整任务记录](quests/inventory.json) · [迷宫异常](quests/maze-issues.json)

## 可堆叠道具

{items['Count']:,} 个唯一 ID。已准备定义 {status['definition-prepared']:,} 项，定义不完整 {status['definition-incomplete']:,} 项，尚未匹配定义的候选 {status['candidate-without-prepared-route']:,} 项，材料或被动 {status['material-or-passive']:,} 项，其他专用逻辑待确认 {status['special-route-unverified']:,} 项。资源读取异常 {status['resource-read-error']} 项，目录错误 {len(items['CatalogErrors'])} 项。

- 制造配方 C25 共 {rules['C25/recipe']:,} 项，疲劳恢复 C507 共 {rules['C507/fatigue']} 项。仍走普通客户端效果的疲劳动作共 {len(unsafe)} 项。
- 礼包独立重试 {items.get('IsolatedGiftRetries', 0)} 项，转换源定义 {rules['transformation-source']} 项，米娅通讯器定义 {rules['C507/communicator']} 项。
- 已准备定义只表示相应解析器识别了资源。分类包含历史活动、过期道具、专用功能和材料，需结合获取渠道及真实使用请求复核。
- [道具待查](道具待查.csv) · [完整道具表](items/stackables.tsv) · [道具汇总](items/summary.json)
"""
    (dest / "总览.md").write_text(report, encoding="utf-8")
    require(not unsafe and not items["CatalogErrors"] and not status["resource-read-error"] and not flagged,
            f"Inspect audit errors in {dest} before accepting the result")


if __name__ == "__main__":
    import sys
    summarize(sys.argv[1])
