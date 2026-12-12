"""Repeatable offline checks for the 110CN bridge. Uses no running game or player database."""
from __future__ import annotations

import argparse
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
    options = parser.parse_args()
    pvf, profile, packets = (path.resolve(strict=True) for path in (options.pvf, options.profile, options.packets))
    dest = options.output.resolve()
    dest.mkdir(parents=True, exist_ok=True)
    if any(dest.iterdir()):
        parser.error("Choose an empty directory to keep previous results separate")
    env = os.environ.copy()
    for name in ("S9A1_MYSQL_TEST_CONFIG", "DNF110_MAINLINE_AUDIT"):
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
                    reused_build=options.skip_build, sha256={p.name: digest(p) for p in inputs},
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
        "quests": (["dotnet", TESTS, "--root", dest / "test-root", "--suite", "basic",
                    "--group", "Client110MainlineAuditTests"], dict(env, DNF110_MAINLINE_AUDIT=str(dest / "quests")),
                   "quests/summary.json"),
        "items": (["dotnet", TESTS, "--audit-110cn-items", pvf, profile, dest / "items"], env, "items/summary.json"),
    }
    staged = dest / "test-root/artifacts/bin/Serve100.Host/release"
    staged.mkdir(parents=True)
    for path in HOST.parent.glob("Serve100.*.dll"):
        shutil.copy2(path, staged / path.name)

    def check(name):
        cmd, settings, report = checks[name]
        try:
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
