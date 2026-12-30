import tempfile
from pathlib import Path
import unittest

import labels


class LabelTests(unittest.TestCase):
    def test_status_and_profile_scope(self):
        entries = labels.panel_labels()
        self.assertEqual(32, len(entries))
        for key, value in entries.items():
            self.assertEqual(int('_Tootip_' in key), value.count('%d'))
            self.assertNotRegex(value, r'[\r\n<>]')
            self.assertNotIn('\\', value.replace(r'\n', ''))
        self.assertEqual('所有属性强化 +30', entries['DUD_ability_status_explain_02'])
        self.assertNotRegex(entries['DUD_ability_status_explain_05'], r'\d')
        self.assertEqual(3, entries['DUD_ability_status_explain_03'].count('+15%'))

    def test_only_exact_placeholders_change(self):
        table = 'other>other\r\nskill>skill\nfixed>现有译名\r\nend>end'
        content = table.encode('utf-16-le')
        targets = {'skill': '测试技能', 'fixed': '新译名', 'end': r'测试\n说明'}
        output, changed = labels.replace_placeholders(content, targets)
        self.assertEqual({'skill', 'end'}, changed)
        expected = 'other>other\r\nskill>测试技能\nfixed>现有译名\r\nend>测试\\n说明'
        self.assertEqual(expected.encode('utf-16-le'), output)
        self.assertEqual((output, set()), labels.replace_placeholders(output, targets))

    def test_invalid_target_stops_the_whole_update(self):
        for table in ('x>x', 'x>x\ny', 'x>x\ny>y\ny>已有内容'):
            with self.subTest(table=table), self.assertRaises(ValueError):
                labels.replace_placeholders(table.encode('utf-16-le'), {'x': '甲', 'y': '乙'})

    def test_unknown_ability_rejected_before_name_lookup(self):
        class UnknownArchive:
            def raw(self, index):
                return b'unknown'

        with self.assertRaisesRegex(ValueError, 'Unreviewed'):
            labels.skill_names(UnknownArchive(), {labels.ABILITY: 0})

    def test_existing_output_is_never_overwritten(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'original'
            path.write_bytes(b'keep')
            with self.assertRaises(FileExistsError):
                labels.build(path, path, path)
            self.assertEqual(b'keep', path.read_bytes())


if __name__ == '__main__':
    unittest.main()
