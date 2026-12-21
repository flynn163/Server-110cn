"""Build a new 110CN PVF with the Bakal hard-mode opening trigger (offline)."""
import argparse
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Festival2021"))
import patch_pvf as pvf


TARGET = "contents/2022/bakalraid/monster/bakal_2phase/action/etc_incoming_1.act"
# Pin the script, not an entire installation. Both expressions must already exist.
ORIGINAL = "6a32ea21d7a981c8a6526444589f538c3b6eee3a06c9ff3729516e7b6bbf12ec"
PATCHED = "51e0586378eb957168eeebf512815f3342114d3dde86360ca192918851b2ae37"
OLD = "getDungeonSymbol(`Bakal2PhaseIncommingPattern`)"
NEW = "getRaidSymbol(256)"
NEW_REF = 13713265
SITES = (104, 261)


def specification(archive):
    index = archive.find_targets({TARGET: TARGET})[TARGET]
    raw = archive.raw(index)
    digest = pvf.sha256(raw)
    if digest == PATCHED:
        raise ValueError("already patched")
    if digest != ORIGINAL or archive.row(index)[5] != 1:
        raise ValueError("unsupported opening script")
    if archive.string(NEW_REF) != NEW:
        raise ValueError("incompatible raid symbol reference")
    edits = []
    for pos in SITES:
        kind, ref = struct.unpack_from("<Bi", raw, pos * 5)
        if kind != 10 or archive.string(ref) != OLD:
            raise ValueError("unexpected opening expression")
        edits.append({"at": pos, "deleteCount": 1,
                      "insert": [{"rawHex": struct.pack("<Bi", kind, NEW_REF).hex()}]})
    for pos in (100, 240, 257):
        kind, ref = struct.unpack_from("<Bi", raw, pos * 5)
        if kind != 10 or archive.string(ref) != "getRaidSymbol(240)":
            raise ValueError("incompatible counter weapon condition")
    spec = {"path": TARGET, "expectedRawSha256": digest, "tokenSplices": edits}
    if pvf.sha256(archive.replacement(spec, raw, 1)) != PATCHED:
        raise ValueError("unexpected candidate script")
    return spec


def prepare(source, sidecar, profile):
    envelope = pvf.Client100Envelope(sidecar.read_bytes(), profile)
    data = source.read_bytes()
    digest = pvf.sha256(data)
    archive = pvf.Archive(data, envelope)
    return {"format": pvf.FORMAT, "sourceSha256": digest,
            "replacements": [specification(archive)]}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("source", "sidecar", "profile", "output"):
        parser.add_argument("--" + option, type=Path, required=True)
    args = parser.parse_args(argv)
    try:
        if args.output.exists() or args.output.is_symlink():
            print("Choose a new output file. Existing files are never replaced.", file=sys.stderr)
            return 2
        print("Checking the opening script and symbol references...", flush=True)
        manifest = prepare(args.source, args.sidecar, args.profile)
        print("Building and verifying a separate candidate...", flush=True)
        report = pvf.patch_archive(args.source, args.sidecar, args.profile, manifest, args.output)
        print("Candidate SHA256:", report["candidateSha256"])
        return 0
    except (OSError, ValueError, TypeError, KeyError, IndexError, struct.error):
        # Do not print paths, profile contents or arbitrary parser input.
        print("Rejected. Check the original 110CN files, script version and output path.", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
