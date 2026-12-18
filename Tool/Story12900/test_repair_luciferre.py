"""Synthetic checks for the quest 12900 delta; uses no game resources or profiles."""
import hashlib
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

import repair_luciferre as repair


def token(kind, value):
    return struct.pack('<Bi', kind, value)


def sha(value):
    return hashlib.sha256(value).hexdigest()


class Fixture:
    def __init__(self):
        self.pool = {}
        self.count = repair.DONOR_INDEX + 1
        self.original = token(5, 27) * (repair.INSERT_AT + 1 - len(repair.END_OF_MOVE))
        self.original += self.encode(repair.END_OF_MOVE)
        self.donor = token(7, 5) * repair.DONOR_AT + self.encode(repair.SHOW_DONOR)
        show = list(repair.SHOW_DONOR)
        show[8] = 278
        self.fixed = self.original[:-5] + self.encode(show) + self.original[-5:]
        self.entries = {repair.TARGET_INDEX: (repair.TARGET_NAME, self.original),
                        repair.DONOR_INDEX: (repair.DONOR_NAME, self.donor)}

    def offset(self, value):
        self.pool.setdefault(value, len(self.pool) + 1)
        return self.pool[value]

    def encode(self, sequence):
        return b''.join(token(0, value) if isinstance(value, int) else token(3, self.offset(value))
                        for value in sequence)

    def string(self, offset):
        return next(name for name, value in self.pool.items() if value == offset)

    def row(self, index):
        name, raw = self.entries[index]
        return self.offset(name), self.offset(repair.DIRECTORY), 0, 0, len(raw), 1

    def raw(self, index):
        return self.entries[index][1]


class Story12900Tests(unittest.TestCase):
    def setUp(self):
        self.fixture = Fixture()
        self.blob = b'synthetic original wrapped'
        constants = patch.multiple(repair, ORIGINAL_ARCHIVE=sha(self.blob), ORIGINAL_SCENE=sha(self.fixture.original),
                                   FIXED_SCENE=sha(self.fixture.fixed), DONOR_SCENE=sha(self.fixture.donor))
        constants.start()
        self.addCleanup(constants.stop)
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.source, self.sidecar, self.profile, self.output = (self.root / n for n in
                                                                ('input.pvf', 'sk.dat', 'profile.json', 'output.pvf'))
        self.source.write_bytes(self.blob)
        self.sidecar.write_bytes(b'synthetic')
        self.profile.write_bytes(b'synthetic')

    def invocation(self, output=None):
        return repair.build(self.source, self.sidecar, self.profile, output or self.output)

    def patched_archive(self):
        return patch.multiple(repair.patch_pvf, Client100Envelope=lambda *_: object(), Archive=lambda *_: self.fixture)

    def test_final_monster_slot_show_is_the_only_insertion(self):
        result = repair.patched_scene(self.fixture, self.fixture.original, self.fixture.donor)
        self.assertEqual(self.fixture.fixed, result)
        at = repair.INSERT_AT * 5
        self.assertEqual(self.fixture.original, result[:at] + result[at + 95:])

    def test_reject_drifted_donor_or_final_move_before_emitting_fix(self):
        source, donor = self.fixture.original, self.fixture.donor
        with self.assertRaisesRegex(ValueError, 'digest'):
            repair.patched_scene(self.fixture, source, donor + token(5, 1))
        broken = source[:-5] + token(3, self.fixture.offset('[SYNTHETIC]'))
        with patch.object(repair, 'ORIGINAL_SCENE', sha(broken)):
            with self.assertRaisesRegex(ValueError, 'Final Boss move'):
                repair.patched_scene(self.fixture, broken, donor)

    def test_submit_one_target_to_atomic_packer(self):
        with self.patched_archive(), patch.object(repair.patch_pvf, 'patch_archive', return_value={'status': 'PATCHED'}) as pack:
            self.assertEqual('PATCHED', self.invocation()['status'])
        manifest = pack.call_args.args[3]
        self.assertEqual(1, len(manifest['replacements']))
        self.assertEqual(repair.DIRECTORY + '/' + repair.TARGET_NAME, manifest['replacements'][0]['path'])
        self.assertEqual(self.blob, self.source.read_bytes())

    def test_reapplying_fixed_target_is_a_noop_and_writes_nothing(self):
        self.fixture.entries[repair.TARGET_INDEX] = repair.TARGET_NAME, self.fixture.fixed
        self.source.write_bytes(b'synthetic fixed wrapped')
        with self.patched_archive(), patch.object(repair.patch_pvf, 'patch_archive') as pack:
            self.assertEqual('ALREADY_FIXED', self.invocation()['status'])
        pack.assert_not_called()
        self.assertFalse(self.output.exists())
        self.assertEqual(b'synthetic fixed wrapped', self.source.read_bytes())

    def test_known_fixed_bytes_with_a_drifted_donor_are_not_accepted(self):
        self.fixture.entries[repair.TARGET_INDEX] = repair.TARGET_NAME, self.fixture.fixed
        self.fixture.entries[repair.DONOR_INDEX] = repair.DONOR_NAME, self.fixture.donor + token(0, 1)
        with self.patched_archive(), patch.object(repair.patch_pvf, 'patch_archive') as pack:
            with self.assertRaisesRegex(ValueError, 'donor cinematic digest'):
                self.invocation()
        pack.assert_not_called()
        self.assertFalse(self.output.exists())

    def test_reject_wrong_archive_with_same_original_cinematic(self):
        self.source.write_bytes(b'unknown version')
        with self.patched_archive(), patch.object(repair.patch_pvf, 'patch_archive') as pack:
            with self.assertRaisesRegex(ValueError, 'Source archive SHA256'):
                self.invocation()
        pack.assert_not_called()
        self.assertFalse(self.output.exists())

    def test_reject_wrong_resource_path_even_if_payload_matches(self):
        self.fixture.entries[repair.TARGET_INDEX] = 'unrelated.cmt', self.fixture.original
        with self.patched_archive(), patch.object(repair.patch_pvf, 'patch_archive') as pack:
            with self.assertRaisesRegex(ValueError, 'Cinematic path'):
                self.invocation()
        pack.assert_not_called()

    def test_existing_output_and_inplace_write_are_both_refused(self):
        self.output.write_bytes(b'previous untouched')
        with self.patched_archive(), patch.object(repair.patch_pvf, 'patch_archive') as pack:
            with self.assertRaises(FileExistsError):
                self.invocation()
            with self.assertRaisesRegex(ValueError, 'different paths'):
                self.invocation(self.source)
        pack.assert_not_called()
        self.assertEqual(b'previous untouched', self.output.read_bytes())
        self.assertEqual(self.blob, self.source.read_bytes())


if __name__ == '__main__':
    unittest.main()
