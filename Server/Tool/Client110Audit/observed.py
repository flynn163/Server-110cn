"""Aggregate DispatchCompleted only. No connection, character or payload data is exported."""
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
import csv
import json

FIELDS = ("transport", "packet_class", "opcode", "dispatch_count",
          "unsupported_count", "zero_reply_count", "rejected_count")


def collect(sources, destination):
    paths = set()
    for source in sources:
        path = Path(source)
        if path.is_file():
            paths.add(path.resolve())
        elif path.is_dir():
            paths.update(p.resolve() for p in path.glob("events.jsonl*") if p.is_file())
        else:
            raise FileNotFoundError(path)
    if sources and not paths:
        raise ValueError("No events.jsonl files found in the specified directories")
    counts, seen = defaultdict(Counter), set()
    first = last = None
    bad = 0
    for path in sorted(paths):
        with path.open("rb") as stream:
            for line in stream:
                if not line.strip():
                    continue
                try:
                    entry = json.loads(line)
                    state = {field["Key"]: field["Value"] for field in entry["State"]}
                    if state.get("Outcome") != "DispatchCompleted" or state.get("Direction") != "ClientToServer":
                        continue
                    run, record = entry["RunId"], entry["RecordId"]
                    if not isinstance(run, str) or not run or type(record) is not int:
                        raise ValueError("missing log identity")
                    if (run, record) in seen:
                        continue
                    transport = state["Transport"].lower()
                    key = transport, int(state["Class"]), int(state["Opcode"])
                    if transport not in {"game", "channel"} or not 0 <= key[1] <= 255 or not 0 <= key[2] <= 65535:
                        raise ValueError("invalid route")
                    detail = json.loads(state["Detail"])
                    result, queued = detail["Result"], detail["QueuedPackets"]
                    if not isinstance(result, str) or type(queued) is not int or queued < 0:
                        raise ValueError("invalid outcome")
                    at = datetime.fromisoformat(entry["Time"].replace("Z", "+00:00"))
                    if at.tzinfo is None:
                        raise ValueError("missing timezone")
                    at = at.astimezone(timezone.utc)
                except (ValueError, KeyError, AttributeError, TypeError, OverflowError):
                    bad += 1
                    continue
                seen.add((run, record))
                first = at if first is None else min(first, at)
                last = at if last is None else max(last, at)
                row = counts[key]
                row["dispatch_count"] += 1
                row["unsupported_count"] += int(result == "UnsupportedOpcode")
                row["zero_reply_count"] += int(queued == 0)
                row["rejected_count"] += int(result.endswith(("Rejected", "Invalid", "Denied")))

    with Path(destination).open("w", encoding="utf-8", newline="") as fp:
        writer = csv.writer(fp)
        writer.writerow(FIELDS)
        for key, row in sorted(counts.items()):
            writer.writerow((*key, *(row[field] for field in FIELDS[3:])))
    return dict(files=len(paths), routes=len(counts), malformed=bad,
                first_utc=first.isoformat() if first else None,
                last_utc=last.isoformat() if last else None,
                **{field: sum(row[field] for row in counts.values()) for field in FIELDS[3:]})
