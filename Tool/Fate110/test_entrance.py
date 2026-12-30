"""用合成数据验证命运的抉择Ⅱ的入口、礼盒及输出边界。"""
from pathlib import Path
import struct
import tempfile
import unittest

import entrance


class Scripts:
    def __init__(self):
        self.names = []
        self.files = {}

    def add(self, path, *values):
        raw = bytearray()
        for value in values:
            if isinstance(value, str):
                self.names.append(value)
                raw.extend(struct.pack('<Bi', 3, len(self.names) - 1))
            else:
                raw.extend(struct.pack('<Bi', 0, value))
        self.files[path] = bytes(raw)

    def find_targets(self, paths):
        return paths

    def raw(self, path):
        return self.files[path]

    def string(self, index):
        return self.names[index]


class EntranceTests(unittest.TestCase):
    def test_members_and_positions(self):
        archive = Scripts()
        for path in entrance.REGISTRATIONS:
            archive.add(path, 10, 20)
        for path in entrance.GATES:
            archive.add(path, '[NPC]', 7, '[/NPC]', 9)
        for item in (*range(490023189, 490023213), *range(490023498, 490023517)):
            archive.add(entrance.item_path(item), 1, '[expiration date]', 0)
        edits = {e['path']: e['tokenSplices'][0] for e in entrance.entrances(archive)}
        self.assertEqual(len(edits), 49)
        self.assertEqual(edits['list/event.lst']['insert'][0]['int'], 4171)
        for path in entrance.GATES:
            self.assertEqual(edits[path]['at'], 2)
            self.assertEqual(edits[path]['insert'][0]['int'], 400001285)
        for path in archive.files:
            if path.endswith('.stk'):
                self.assertEqual(edits[path], dict(at=2, deleteCount=1, insert=[entrance.token('2030-11-11 06:00:00')]))

    def test_seven_boxes_keep_individual_limits_and_prices(self):
        archive = Scripts()
        for item, (child, _, _) in entrance.OFFERS.items():
            archive.add(entrance.item_path(item), '[name]', 9, '[explain]', 0, '[flavor text]', 1,
                        '[rarity]', 1, '[icon]', 1, 1, '[etc]', 1, 0, 1000, 0,
                        '[purchase limit]', 8, item, 1, '[need material]', 490023498, item + 1)
            archive.add(entrance.item_path(child), '[rarity]', 4, '[icon]', 77, 88)
        edits = {e['path']: e['tokenSplices'][0] for e in entrance.shop(archive)}
        self.assertEqual(len(edits), 7)
        for item, (child, count, _) in entrance.OFFERS.items():
            rows = edits[entrance.item_path(item)]['insert']
            self.assertEqual((rows[13]['int'], rows[15]['int']), (child, count))
            values = [struct.unpack('<Bi', bytes.fromhex(rows[k]['rawHex']))[1] for k in (7, 9, 10, 18, 21, 22)]
            self.assertEqual(values, [4, 77, 88, item, 490023498, item + 1])

    def test_failures_keep_existing_files(self):
        with tempfile.TemporaryDirectory() as d:
            source, profile, output, report = (Path(d) / n for n in ('src', 'cfg', 'out', 'report'))
            source.write_bytes(b'unknown')
            with self.assertRaisesRegex(ValueError, '原版'):
                entrance.build(source, profile, output, report)
            self.assertFalse(output.exists())
            self.assertFalse(report.exists())
            with self.assertRaisesRegex(ValueError, '新路径'):
                entrance.build(source, profile, source, report)
            with self.assertRaisesRegex(ValueError, '新路径'):
                entrance.build(source, profile, output, output)
            self.assertEqual(source.read_bytes(), b'unknown')


if __name__ == '__main__':
    unittest.main()
