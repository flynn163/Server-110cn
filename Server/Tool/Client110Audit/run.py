"""Repeatable offline checks for the 110CN bridge. Uses no running game or player database."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import os
import shutil
from pathlib import Path
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone

from observed import collect

ROOT = Path(__file__).resolve().parents[3]
SERVER = ROOT / "Server"
BIN = SERVER / "artifacts/bin"
TESTS = BIN / "Serve100.Tests/release/Serve100.Tests.dll"
HOST = BIN / "Serve100.Host/release/Serve100.Host.dll"
PACKETS = ROOT / "Docs/110CN/protocol-db/exports/packets.jsonl"


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest().upper()


def execute(args, env, logfile):
    print(f"{logfile.stem} ...", flush=True)
    with logfile.open("wb") as output:
        proc = subprocess.run(args, cwd=ROOT, env=env, stdout=output, stderr=subprocess.STDOUT)
    if proc.returncode:
        raise RuntimeError(f"Exit {proc.returncode}, see {logfile}")


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, encoding="utf-8").strip()


def merge_quest_shards(output, workers, count):
    """Validate runner identity and coverage before publishing a single quest report."""
    rows = []
    common = None
    for index in range(count):
        folder = output / f"shard-{index:02}-of-{count:02}"
        runner = read(workers / f"worker-{index:02}/artifacts/test-results/latest.json")
        if runner["Failed"] or not any(r["Passed"] and r["Group"] == "Client110MainlineAuditTests"
                                       and "inventory and flow audit" in r["Name"] for r in runner["Results"]):
            raise ValueError(f"Missing successful quest audit for shard {index}")
        source = runner["Build"]["Source"]
        summary = read(folder / "summary.json")
        entries = read(folder / "inventory.json")
        issues = read(folder / "maze-issues.json")
        if (summary["Shard"] != index or summary["Shards"] != count or not entries
                or len(entries) != summary["SelectedRows"] or len(issues) != summary["MazeIssueCount"]):
            raise ValueError(f"Quest shard {index} identity or size mismatch")
        identity = {k: summary[k] for k in ("PvfSha256", "ProfileSha256", "Indexed", "ExpectedRows", "MazeIssueCount")}
        identity.update(BuildId=source["BuildId"], SourceDigest=source["SourceDigest"])
        if common is None:
            common, maze_issues = identity, issues
        elif common != identity or issues != maze_issues:
            raise ValueError("Quest shards have different builds, resources or maze reports")
        rows.extend((row, index) for row in entries)
    rows.sort(key=lambda pair: pair[0]["Id"])
    if len(rows) != common["ExpectedRows"] or len({r["Id"] for r, _ in rows}) != len(rows):
        raise ValueError("Missing or duplicate quest IDs")
    if any(worker != i % count for i, (_, worker) in enumerate(rows)):
        raise ValueError("Quest belongs to a different shard")
    inventory = [r for r, _ in rows]
    main = [r for r in inventory if (r["Raw"] or {}).get("Grade") == "epic"]
    episodes = sum((r["Raw"] or {}).get("Grade") == "episode" for r in inventory)
    # Only mainline entries contribute to the activity counters consumed by report.py.
    merged = dict(common, Shards=count, SelectedRows=len(rows), Mainline=len(main), Episodes=episodes,
                  DependencyRows=len(rows) - len(main) - episodes, NativeClient="NOT_OBSERVED",
                  MainlineTypes=Counter(r["Raw"]["Type"] for r in main),
                  Acceptance=Counter(r["Flow"]["Acceptance"] for r in main),
                  Submission=Counter(r["Flow"]["Submission"] for r in main),
                  MainlineWithRoute=sum(bool(r["Flow"]["Routes"]) for r in main),
                  MainlineWithFindings=sum(bool(r["Flow"]["Findings"]) for r in main))
    write(output / "inventory.json", inventory)
    write(output / "maze-issues.json", maze_issues)
    write(output / "summary.json", merged)


def run_quests(dest, env, shards):
    output, workers = dest / "quests", dest / "test-root"

    def run_shard(index):
        root = workers if shards == 1 else workers / f"worker-{index:02}"
        staged = root / "artifacts/bin/Serve100.Host/release"
        staged.mkdir(parents=True)
        for path in HOST.parent.glob("Serve100.*.dll"):
            shutil.copy2(path, staged / path.name)
        settings = dict(env, DNF110_MAINLINE_AUDIT=str(output), DNF110_MAINLINE_AUDIT_SHARDS=str(shards),
                        DNF110_MAINLINE_AUDIT_SHARD=str(index))
        cmd = ["dotnet", TESTS, "--root", root, "--suite", "basic", "--group", "Client110MainlineAuditTests"]
        if index:
            cmd += ["--case", "inventory and flow audit"]  # First worker also exercises the Host lifecycle.
        execute(cmd, settings, dest / ("quests.log" if shards == 1 else f"quests-{index:02}.log"))

    if shards == 1:
        run_shard(0)
    else:
        with ThreadPoolExecutor(max_workers=shards) as pool:
            list(pool.map(run_shard, range(shards)))
        merge_quest_shards(output, workers, shards)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pvf", type=Path, required=True)
    parser.add_argument("--profile", type=Path, required=True)
    parser.add_argument("--packets", type=Path, default=PACKETS)
    parser.add_argument("--events", type=Path, action="append", default=[],
                        help="Repeat for local files or folders containing events.jsonl*")
    parser.add_argument("--output", type=Path, required=True, help="New or empty report directory")
    parser.add_argument("--skip-build", action="store_true", help="Reuse the current Release artifacts")
    parser.add_argument("--parallel", action="store_true", help="Allow two concurrent scans on high-memory machines")
    parser.add_argument("--quest-shards", type=int, choices=range(1, 5), default=1,
                        help="Independent quest workers. Each loads a separate PVF and creates isolated databases.")
    options = parser.parse_args()
    pvf, profile, packets = (path.resolve(strict=True) for path in (options.pvf, options.profile, options.packets))
    dest = options.output.resolve()
    dest.mkdir(parents=True, exist_ok=True)
    if any(dest.iterdir()):
        parser.error("Choose an empty directory to keep previous results separate")
    env = os.environ.copy()
    for name in ("S9A1_MYSQL_TEST_CONFIG", "S9A1_MYSQL_RUNTIME_CONNECTION", "S9A1_MYSQL_MAINTENANCE_CONNECTION",
                 "DNF110_MAINLINE_AUDIT", "DNF110_MAINLINE_AUDIT_SHARD", "DNF110_MAINLINE_AUDIT_SHARDS"):
        env.pop(name, None)
    env.update(DNF110_PVF_PATH=str(pvf), DNF110_PROFILE_PATH=str(profile), PYTHONUTF8="1")
    if not options.skip_build:
        execute(["dotnet", "build", SERVER / "tests/Serve100.Tests/Serve100.Tests.csproj",
                 "-m:2", "-c", "Release", "--nologo"], env, dest / "build.log")
    # Use a separate --root to preserve the developer's test result.
    inputs = [HOST, TESTS, packets, pvf, profile, pvf.with_name("sk.dat")]
    inputs += [HOST.parent / f"Serve100.{name}.dll" for name in ("Protocol", "Game", "Infrastructure")]
    manifest = dict(started_utc=datetime.now(timezone.utc).isoformat(), commit=git("rev-parse", "HEAD"),
                    dirty=bool(git("status", "--porcelain", "--", "Server", "Tool/Client110RouteAudit")),
                    reused_build=options.skip_build, quest_shards=options.quest_shards, sha256={p.name: digest(p) for p in inputs},
                    pvf=pvf.name, profile=profile.name, packets=packets.name)
    write(dest / "inputs.json", manifest)
    observed = collect(options.events, dest / "observed.csv")
    write(dest / "observed-summary.json", observed)
    routes = [sys.executable, "-B", ROOT / "Tool/Client110RouteAudit/audit.py",
              "--host-dll", HOST, "--pvf", pvf, "--profile", profile,
              "--packets", packets, "--output", dest / "routes"]
    if options.events:
        routes += ["--observed", dest / "observed.csv"]
    checks = {
        "routes": (routes, env, "routes/route-summary.json"),
        "quests": (None, env, "quests/summary.json"),
        "items": (["dotnet", TESTS, "--audit-110cn-items", pvf, profile, dest / "items"], env, "items/summary.json"),
    }

    def check(name):
        cmd, settings, report = checks[name]
        try:
            if name == "quests":
                run_quests(dest, settings, options.quest_shards)
            else:
                execute(cmd, settings, dest / f"{name}.log")
            if not read(dest / report):
                raise ValueError(f"Empty report {report}")
        except (OSError, RuntimeError, ValueError) as error:
            print(f"{name} failed: {error}", file=sys.stderr)
            return name
        return None

    with ThreadPoolExecutor(max_workers=2 if options.parallel else 1) as pool:
        failed = [name for name in pool.map(check, checks) if name]
    if failed:
        return 1
    if any(digest(p) != manifest["sha256"][p.name] for p in inputs):
        raise RuntimeError("Inputs changed during audit. Run again with a stable build and resources.")
    from report import summarize
    summarize(dest)
    print(dest / "总览.md")
    return 0


if __name__ == "__main__":
    sys.exit(main())
