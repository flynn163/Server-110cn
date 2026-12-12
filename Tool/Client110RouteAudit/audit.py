#!/usr/bin/env python3
"""Compare 110CN client request evidence with the assembled 110CN Host registry."""
from __future__ import annotations

import argparse
from collections import Counter
import csv
import hashlib
import os
import json
from pathlib import Path
import shutil
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[2]
KNOWLEDGE = ROOT / "Docs/110CN/protocol-db"
DEFAULT_PACKETS = KNOWLEDGE / "exports/packets.jsonl"
DEFAULT_BINARY_CACHE = KNOWLEDGE / ".binary_scan_cache.json"
WIRE_CLASSES = {"channel": 0, "game": 1}


def load_requests(path):
    requests = {}
    with path.open(encoding="utf-8-sig") as source:
        for line in source:
            packet = json.loads(line)
            if packet["direction"] != "C2S":
                continue
            transport = packet["transport"]
            key = (transport, packet.get("packet_class", WIRE_CLASSES.get(transport)), packet["opcode"])
            if key in requests:
                raise ValueError(f"Duplicate request in knowledge export: {key}")
            requests[key] = packet
    if not requests:
        raise ValueError("Knowledge export contains no client requests")
    return requests


def add_binary_enum(requests, path):
    if path is None:
        return 0
    source = json.loads(path.read_text(encoding="utf-8"))
    names = source["data"]["cmd_names"]
    for opcode, name in names.items():
        requests.setdefault(("game", 1, int(opcode)), {
            "verified_level": "enum_only",
            "name_en": name,
            "verified_source": "matched 110CN DNF.exe command-name enum (no C2S sender asserted)",
        })
    return len(names)


def load_observations(path):
    if path is None:
        return {}
    counts = {}
    with path.open(encoding="utf-8-sig", newline="") as source:
        for row in csv.DictReader(source):
            key = (row["transport"].lower(), int(row["packet_class"]), int(row["opcode"]))
            if key in counts:
                raise ValueError(f"Duplicate observation row: {key}")
            counts[key] = {field: int(value) for field, value in row.items() if field.endswith("_count") and value}
    return counts


def export_host(dll, work, pvf, profile, raid_lobbies):
    root = work / ("raid-on" if raid_lobbies else "raid-off")
    config = root / "config"
    data = root / "Data"
    config.mkdir(parents=True)
    data.mkdir()
    shutil.copyfile(ROOT / "Server/Data/channel_info.etc", data / "channel_info.etc")
    settings = json.loads((ROOT / "Server/config/server.json").read_text(encoding="utf-8-sig"))
    settings["Server"]["Client110BridgeEnabled"] = True
    settings["Gameplay"]["RaidLobbiesEnabled"] = raid_lobbies
    settings["Resources"].update(Version="110", Pvf=str(pvf), ClientProfile=str(profile))
    (config / "server.json").write_text(json.dumps(settings), encoding="utf-8")
    result = subprocess.run(
        ["dotnet", str(dll), "--export-client110-routes", str(root)],
        cwd=root, check=True, stdout=subprocess.PIPE, encoding="utf-8",
        env={key: value for key, value in os.environ.items() if not key.upper().startswith("SERVE100_NEXT_")},
        timeout=180,
    )
    report = json.loads(result.stdout)
    if report["raidLobbiesEnabled"] != raid_lobbies:
        raise ValueError("Effective raid lobby option differs from the requested audit configuration")
    routes = {(row["transport"], row["packetClass"], row["opcode"]): row for row in report["routes"]}
    if len(routes) != len(report["routes"]):
        raise ValueError("Host exported duplicate routes")
    return routes, report["pvfSha256"]


def merge(requests, primary, alternate, observations, observations_supplied, notes=None):
    notes = notes or {}
    keys = sorted(set(requests) | set(primary) | set(alternate) | set(observations),
                  key=lambda key: (key[0], -1 if key[1] is None else key[1], key[2]))
    for key in keys:
        request = requests.get(key, {})
        route = primary.get(key, {})
        other = alternate.get(key, {})
        counts = observations.get(key, {})
        verified_case = notes.get(key, {})
        active = bool(route)
        alternate_active = bool(other)
        status = "no_route"
        if active:
            status = route.get("status") or ("handler" if route.get("registered") else "conditional_dispatcher")
        raid_difference = ""
        if active != alternate_active:
            raid_difference = "presence"
        elif any(route.get(field) != other.get(field) for field in ("handler", "partyModes", "status")):
            raid_difference = "handler_or_mode"
        elif route.get("handlerChain") != other.get("handlerChain"):
            raid_difference = "wrapper_chain"
        yield dict(
            transport=key[0], packet_class=key[1], opcode=key[2],
            route_status=status,
            raid_lobby_difference=raid_difference,
            handler=route.get("handler"), handler_chain=route.get("handlerChain", []),
            party_modes=route.get("partyModes", []),
            raid_off_handler=other.get("handler"),
            raid_off_handler_chain=other.get("handlerChain", []),
            raid_off_party_modes=other.get("partyModes", []),
            client_evidence=request.get("verified_level"),
            sender_rvas=request.get("client_rvas", []), expects_ack=request.get("expects_ack"),
            name_en=request.get("name_en"), name_cn=request.get("name_cn"),
            domain=request.get("domain"), logical_len=request.get("logical_len"),
            knowledge_status=request.get("server_status"), knowledge_handler=request.get("server_handler"),
            verified_source=request.get("verified_source"), notes=request.get("notes"),
            audited_boundary=verified_case.get("boundary"),
            audited_source=verified_case.get("source"),
            observation_status=("observed" if key in observations else
                                "no_sample_in_input" if observations_supplied else "input_not_supplied"),
            dispatch_count=counts.get("dispatch_count"), unsupported_count=counts.get("unsupported_count"),
            zero_reply_count=counts.get("zero_reply_count"), rejected_count=counts.get("rejected_count"),
        )


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host-dll", type=Path, required=True)
    parser.add_argument("--pvf", type=Path, required=True)
    parser.add_argument("--profile", type=Path, required=True)
    parser.add_argument("--packets", type=Path, default=DEFAULT_PACKETS)
    parser.add_argument("--binary-cache", type=Path,
                        default=DEFAULT_BINARY_CACHE if DEFAULT_BINARY_CACHE.exists() else None)
    parser.add_argument("--observed", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()

    requests = load_requests(args.packets)
    knowledge_count = len(requests)
    enum_count = add_binary_enum(requests, args.binary_cache)
    observations = load_observations(args.observed)
    notes = {("game", 1, int(opcode)): note for opcode, note in json.loads(
        Path(__file__).with_name("behavior-notes.json").read_text(encoding="utf-8-sig")).items()}
    inputs = [path.resolve(strict=True) for path in (args.host_dll, args.pvf, args.profile)]
    with tempfile.TemporaryDirectory(prefix="dnf110-route-audit-") as work:
        primary, pvf_digest = export_host(inputs[0], Path(work), inputs[1], inputs[2], raid_lobbies=True)
        alternate, alternate_pvf_digest = export_host(inputs[0], Path(work), inputs[1], inputs[2], raid_lobbies=False)
    if pvf_digest != alternate_pvf_digest:
        raise ValueError("PVF changed between route configurations")
    rows = list(merge(requests, primary, alternate, observations, args.observed is not None, notes))
    args.output.mkdir(parents=True, exist_ok=True)
    with (args.output / "client-requests.csv").open("w", encoding="utf-8-sig", newline="") as output:
        writer = csv.DictWriter(output, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows({key: "|".join(value) if isinstance(value, list) else value for key, value in row.items()}
                         for row in rows)
    with (args.output / "client-requests.jsonl").open("w", encoding="utf-8") as output:
        for row in rows:
            print(json.dumps(row, ensure_ascii=False), file=output)
    summary = dict(
        knowledge_requests=knowledge_count, named_enum_entries=enum_count,
        enum_only_requests=len(requests) - knowledge_count, compared_requests=len(rows),
        host_sha256=digest(inputs[0]), pvf_sha256=pvf_digest, profile_sha256=digest(inputs[2]),
        knowledge_sha256=digest(args.packets),
        binary_cache_sha256=digest(args.binary_cache) if args.binary_cache else None,
        observation_sha256=digest(args.observed) if args.observed else None,
        registry_routes=sum(row["registered"] for row in primary.values()),
        raid_off_registry_routes=sum(row["registered"] for row in alternate.values()),
        by_route_status=Counter(row["route_status"] for row in rows),
        by_observation_status=Counter(row["observation_status"] for row in rows),
        raid_lobby_differences=Counter(row["raid_lobby_difference"] for row in rows if row["raid_lobby_difference"]),
        observed_silent_with_registered_ack=[
            row["opcode"] for row in rows if row["route_status"] == "observation_only"
            and row["dispatch_count"] and row["expects_ack"] == 1
        ],
        no_route_by_client_evidence=Counter(row["client_evidence"] or "no_knowledge_row"
                                           for row in rows if row["route_status"] == "no_route"),
        historical_unsupported_with_route=[
            row["opcode"] for row in rows if row["unsupported_count"] and row["route_status"] != "no_route"
        ],
        observed_without_current_route=[
            row["opcode"] for row in rows if row["dispatch_count"] and row["route_status"] == "no_route"
        ],
    )
    encoded = json.dumps(summary, ensure_ascii=False, indent=2) + "\n"
    (args.output / "route-summary.json").write_text(encoded, encoding="utf-8")
    print(encoded, end="")


if __name__ == "__main__":
    main()
