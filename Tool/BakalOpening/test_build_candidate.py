"""Synthetic scripts only. Exercise the repository's real token splice implementation."""
import contextlib
import io
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

import build_candidate as opening


class Fixture(opening.pvf.Archive):
    def __init__(self):
        self.refs = {1: opening.OLD, 2: "getRaidSymbol(240)", opening.NEW_REF: opening.NEW}
        self.script = bytearray(300 * 5)
        for pos in (100, 240, 257):
            struct.pack_into("<Bi", self.script, pos * 5, 10, 2)
        for pos in (104, 261):
            struct.pack_into("<Bi", self.script, pos * 5, 10, 1)

    def find_targets(self, requested):
        return {opening.TARGET: 0}

    def row(self, index):
        return (0, 0, 0, 0, len(self.script), 1)

    def raw(self, index):
        return bytes(self.script)

    def string(self, ref):
        return self.refs[ref]


class OpeningTests(unittest.TestCase):
    def setUp(self):
        self.archive = Fixture()
        self.old = self.archive.raw(0)
        changed = bytearray(self.old)
        for pos in (104, 261):
            struct.pack_into("<Bi", changed, pos * 5, 10, opening.NEW_REF)
        self.expected = bytes(changed)
        hashes = patch.multiple(opening, ORIGINAL=opening.pvf.sha256(self.old),
                                PATCHED=opening.pvf.sha256(self.expected))
        hashes.start()
        self.addCleanup(hashes.stop)

    def test_two_references_only(self):
        spec = opening.specification(self.archive)
        self.assertEqual([104, 261], [edit["at"] for edit in spec["tokenSplices"]])
        self.assertEqual(self.expected, self.archive.replacement(spec, self.old, 1))
        self.assertEqual(self.old, self.archive.raw(0))

    def test_unknown_script(self):
        self.archive.script[-1] = 1
        with self.assertRaisesRegex(ValueError, "unsupported"):
            opening.specification(self.archive)

    def test_already_patched(self):
        self.archive.script[:] = self.expected
        with self.assertRaisesRegex(ValueError, "already patched"):
            opening.specification(self.archive)

    def test_wrong_string_pool(self):
        for ref in self.archive.refs:
            with self.subTest(ref=ref), patch.dict(self.archive.refs, {ref: "unrelated"}):
                with self.assertRaises(ValueError):
                    opening.specification(self.archive)

    def test_existing_output_is_untouched(self):
        with tempfile.TemporaryDirectory() as directory:
            source = Path(directory) / "sample.pvf"
            source.write_bytes(self.old)
            with contextlib.redirect_stderr(io.StringIO()) as errors:
                status = opening.main(["--source", str(source), "--sidecar", "unused",
                                       "--profile", "unused", "--output", str(source)])
            self.assertEqual(2, status)
            self.assertEqual(self.old, source.read_bytes())
            self.assertNotIn(directory, errors.getvalue())

    def test_no_paths_in_failure_message(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "candidate.pvf"
            with contextlib.redirect_stderr(io.StringIO()) as errors:
                status = opening.main(["--source", "unused", "--sidecar", directory,
                                       "--profile", "unused", "--output", str(output)])
            self.assertEqual(2, status)
            self.assertFalse(output.exists())
            self.assertNotIn(directory, errors.getvalue())


if __name__ == "__main__":
    unittest.main()
