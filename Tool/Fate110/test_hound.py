"""Synthetic ACT tests. No client files required."""
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

import hound


class PortalTests(unittest.TestCase):
    def setUp(self):
        self.pool = []

        def make(kind, *names):
            data = bytearray()
            for name in names:
                data.extend(hound.WORD.pack(kind, len(self.pool)))
                self.pool.append(name)
            return bytes(data)

        self.prefix = make(3, '[TRIGGER]')
        self.portal = (self.prefix + make(3, '[BEGIN IF]', '[COMPARE VAR]') +
                       make(10, hound.DOOR, '1', '3') + make(3, '[END IF]') +
                       make(3, '[BEHAVIOR]', 'unrelated', '[/BEHAVIOR]',
                            '[BEHAVIOR]', '[DESTROY]', '[/BEHAVIOR]'))
        self.reference = (make(3, '[>=]', '[<=]', '[WHICH MONSTER]', '[CHECKUP]', '[IS TEAM]',
                               '[/IS TEAM]', '[IS INDEX]', '[/IS INDEX]', '[/CHECKUP]',
                               '[CHECKED NO]', '[DO BEHAVIOR]') +
                          make(6, 'CHECKUP OBJECT', 'MONSTER TEAM'))

    def test_door_and_team_filter(self):
        result = hound.insert_cleanup(self.portal, self.reference, self.pool.__getitem__)
        cut = len(self.prefix)
        end = cut + len(result) - len(self.portal)
        self.assertEqual(result[:cut] + result[end:], self.portal)
        rule = [self.pool[v] if k else v for k, v in hound.WORD.iter_unpack(result[cut:end])]
        self.assertEqual(rule[:10], ['[BEGIN IF]', '[COMPARE VAR]', hound.DOOR, '[>=]', '1',
                                     '[COMPARE VAR]', hound.DOOR, '[<=]', '3', '[WHICH MONSTER]'])
        self.assertEqual(rule[10:18], ['[CHECKUP]', '[IS TEAM]', 'MONSTER TEAM', '[/IS TEAM]',
                                      '[IS INDEX]', 407002158, '[/IS INDEX]', '[/CHECKUP]'])
        # The synthetic destroy action is at index 1, independent of the real portal's ordering.
        self.assertEqual(rule[18:], ['[CHECKED NO]', '[>=]', 1, '[DO BEHAVIOR]',
                                     'CHECKUP OBJECT', 1, '[END IF]'])

        def apply(door, room):
            selected = (rule[12], rule[15])
            if int(rule[4]) <= door <= int(rule[8]) and room.count(selected) >= rule[20]:
                return [obj for obj in room if obj != selected]
            return room

        keep = [('PLAYER TEAM', 407002158), ('MONSTER TEAM', 407002159), ('PASSIVE', 1)]
        for door in (-1, 0, 1, 2, 3, 4, 255):
            for count in (0, 1, 2, 4, 9):
                with self.subTest(door=door, count=count):
                    room = keep + [('MONSTER TEAM', 407002158)] * count
                    expected = keep if door in (1, 2, 3) else room
                    actual = apply(door, room)
                    self.assertEqual(actual, expected)
                    self.assertEqual(apply(door, actual), expected)

    def test_missing_symbol(self):
        with self.assertRaisesRegex(ValueError, 'Missing ACT symbol'):
            hound.insert_cleanup(self.portal, self.reference[:-hound.WORD.size], self.pool.__getitem__)

    def test_unrecognized_and_fixed_portals(self):
        archive = Mock()
        archive.raw.return_value = self.portal
        indices = {hound.PORTAL: 1, hound.REFERENCE: 2}
        with patch.object(hound.restore, 'resource_indices', return_value=indices):
            with self.assertRaisesRegex(ValueError, 'Unrecognized'):
                hound.hound_changes(archive)
            with patch.object(hound, 'FIXED', hound.restore.digest(self.portal)):
                self.assertEqual(hound.hound_changes(archive), {})
            with patch.object(hound, 'ORIGINAL', hound.restore.digest(self.portal)):
                archive.raw.side_effect = {1: self.portal, 2: self.reference}.__getitem__
                archive.string.side_effect = self.pool.__getitem__
                with self.assertRaisesRegex(ValueError, 'ACT symbols differ'):
                    hound.hound_changes(archive)

    def test_output_conflicts(self):
        with TemporaryDirectory() as folder:
            source = Path(folder) / 'source'
            profile = source.with_name('profile')
            out = source.with_name('output')
            report = source.with_name('report')
            for path in (source, source.with_name('sk.dat'), profile, report):
                with self.assertRaises(ValueError):
                    hound.build(source, profile, path, report)
            out.write_bytes(b'keep')
            with self.assertRaises(FileExistsError):
                hound.build(source, profile, out, report)
            self.assertEqual(out.read_bytes(), b'keep')


if __name__ == '__main__':
    unittest.main()
