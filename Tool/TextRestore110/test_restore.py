import collections
from pathlib import Path
import struct
import tempfile
import unittest

from creation_names import convert_table, restore_creation_names
from restore import catalog_names, translate_table


def run_text(table, text):
    data = text.encode('utf-16le')
    output, _ = translate_table('string/' + table + '.chn.str', data, collections.Counter())
    return output.decode('utf-16le')


class TextRestoreTests(unittest.TestCase):
    def test_creation_slots_and_variant_lists(self):
        for start in (101031000, 501031000):
            rows = {
                35: ('光明骑士 / 蓝拳使者 / 驱魔师 / 惩戒者', '圣骑士 / 蓝拳圣使 / 驱魔师 / 复仇者'),
                45: (r'正义审判者 / 驱魔师\n除恶者', r'异端审判者 / 巫女\n诱魔者'),
                109: ('暗狱魔神', '狱血魔神'), 114: ('帝魔焚天', '帝血弑天'),
                185: ('光职者', '圣职者'), 189: ('惩戒者', '复仇者'),
                194: ('末日守卫者', '末日审判者'), 199: ('不朽战士', '永生者'),
                203: ('光启·驱魔师', '神启·驱魔师'), 204: ('光启·惩戒者', '神启·复仇者'),
                395: ('光职者', '圣职者'), 398: ('驱魔师  (女)', '巫女'),
                403: ('龙女', '神女'), 409: ('拯救者', '救世主'),
                413: ('光启·驱魔师', '神启·巫女'),
                729: ('惩戒恶魔的光职者。', '惩戒恶魔的圣职者。'),
            }
            def table(column):
                return ''.join(f'{start+k}>{v[column]}\r\n' for k, v in rows.items()).encode()

            result, changed = restore_creation_names(table(0))
            self.assertEqual(result, table(1))
            self.assertEqual(changed, [start+k for k in rows])
            self.assertEqual(restore_creation_names(result), (result, []))

    def test_creation_preserves_rank_literals_and_other_records(self):
        raw = ('// 光职者\r\n100086178>拯救者\n123>暗星\r\n501031188>驱魔师  (男)\r\n'
               '101031400>\r\n501031400>未定\n27141>驱魔师(魔攻)').encode()
        self.assertEqual(restore_creation_names(raw), (raw, []))
        with self.assertRaisesRegex(ValueError, 'Duplicate role id'):
            restore_creation_names(b'101031185>A\n101031185>B')
        with self.assertRaises(UnicodeDecodeError):
            restore_creation_names(b'101031185>\xff')

    def test_character_names(self):
        text = 'growtype_name_91>暗狱魔神\ngrowtype_name_92>帝魔焚天\ngrowtype_name_100>光职者\ngrowtype_name_250>光职者'
        self.assertEqual(run_text('character', text),
                         'growtype_name_91>狱血魔神\ngrowtype_name_92>帝血弑天\ngrowtype_name_100>圣职者\ngrowtype_name_250>圣职者')

    def test_creation_export_preserves_input_and_refuses_overwrite(self):
        with tempfile.TemporaryDirectory() as folder:
            source = Path(folder) / 'input.txt'
            output = Path(folder) / 'output.txt'
            original = '101031185>光职者\r\n'.encode()
            source.write_bytes(original)
            self.assertEqual(convert_table(source, output), [101031185])
            self.assertEqual(output.read_bytes(), '101031185>圣职者\r\n'.encode())
            with self.assertRaises(FileExistsError):
                convert_table(source, output)
            with self.assertRaises(FileExistsError):
                convert_table(source, source)
            self.assertEqual(source.read_bytes(), original)

    def test_gender_by_key_or_label(self):
        text = 'growtype_name_115>驱魔师\r\ngrowtype_name_253>驱魔师\r\n' \
               'growtype_name_322>光启·驱魔师\r\ngrowtype_name_332>光启·驱魔师'
        self.assertEqual(run_text('character', text),
                         'growtype_name_115>驱魔师\r\ngrowtype_name_253>巫女\r\n'
                         'growtype_name_322>神启·驱魔师\r\ngrowtype_name_332>神启·巫女')
        self.assertEqual(run_text('etc', 'a>驱魔师  (女) / 驱魔师(男)'), 'a>巫女 / 驱魔师')
        self.assertEqual(run_text('skill', 'armor_m_c_mk_name>驱魔师布甲专精\narmor_m_c_ec_name>驱魔师布甲专精'),
                         'armor_m_c_mk_name>巫女布甲专精\narmor_m_c_ec_name>驱魔师布甲专精')

    def test_priest_avatars_boxes_and_quiz(self):
        for table, male, female in [('equipment', 'chn_name_408550329', 'chn_name_415520332'),
                                    ('stackable', 'booster_category_4_3_3', 'booster_category_14_3_3'),
                                    ('event', 'event_quiz_a1_Q1303', 'event_quiz_a1_Q1306')]:
            pair = f'{male}>光启·驱魔师\n{female}>光启·驱魔师'
            self.assertEqual(run_text(table, pair), f'{male}>神启·驱魔师\n{female}>神启·巫女')
        self.assertEqual(run_text('stackable', 'a>驱魔师的[落雷符 - 鸣]护石\nb>驱魔师的[心魂爆流]护石'),
                         'a>驱魔师的[落雷符 - 鸣]护石\nb>巫女的[心魂爆流]护石')
        self.assertEqual(run_text('event', 'event_quiz_a2_Q2118>龙女是驱魔师 (女)的一次觉醒名。'),
                         'event_quiz_a2_Q2118>神女是巫女的一次觉醒名。')

    def test_homonyms(self):
        plain = 'name>苍穹暗星\nname>赤血龙女\nexplain>召唤龙女空空伊\nname>空间撕裂者\nname>苍穹惩戒者'
        self.assertEqual(run_text('equipment', plain), plain)
        # The matching historical 100300380.equ actually uses 暴动的刺客.
        self.assertEqual(run_text('equipment', 'name_100300380>精 · 暴动的暗星项链[活动]'),
                         'name_100300380>精 · 暴动的刺客项链[活动]')
        self.assertEqual(run_text('equipment', 'n>装备 [撕裂] 但撕裂范围不变'), 'n>装备 [割喉] 但撕裂范围不变')
        self.assertEqual(run_text('ui', 'equipmentSpecificity_03>特性点数'), 'equipmentSpecificity_03>特性点数')
        self.assertEqual(run_text('etc', 'guide_title_21>特性技能/特性点'), 'guide_title_21>TP技能/TP点')

    def test_literal_captions_and_control_tags(self):
        rows = 'priest_explanation><光明骑士> <蓝拳使者> <驱魔师> <惩戒者>\n' \
               'thief_explanation><暗星> <黑夜术士> 召唤复苏者\n' \
               'x><光职者专用 - 黑><font::光职者><monster::复活的蓝色真谛礼官><int>'
        expected = 'priest_explanation><圣骑士> <蓝拳圣使> <驱魔师> <复仇者>\n' \
                   'thief_explanation><刺客> <死灵术士> 召唤死灵\n' \
                   'x><圣职者专用 - 黑><font::光职者><monster::复活的蓝色真谛礼官><int>'
        self.assertEqual(run_text('etc', rows), expected)
        self.assertEqual(run_text('etc', expected), expected)
        self.assertEqual(run_text('character', 'growtype_name_191>裁决女神'), 'growtype_name_191>复仇女神')
        self.assertEqual(run_text('etc', 'character_awaken_0_3_2>将气息淬炼\nx>强烈的气息'),
                         'character_awaken_0_3_2>将血气淬炼\nx>强烈的气息')

    def test_catalog_keeps_ids_and_other_references(self):
        class Catalog:
            def __init__(self):
                self.pool = ['帝魔焚天', '光职者', '无关文字']

            def string(self, value):
                return self.pool[value]

            def append_string(self, value):
                self.pool.append(value)
                return len(self.pool) - 1

        archive = Catalog()
        path = 'etc/iteminfo.dat'
        raw = b''.join(struct.pack('<Bi', kind, n) for kind, n in
                       [(0, 100), (0, 2), (0, 5), (6, 0), (6, 1), (0, 4), (0, 5), (0, 6), (0, 7)])
        edited, changed = catalog_names(archive, path, raw, collections.Counter())
        self.assertEqual(changed, 1)
        self.assertEqual(archive.pool, ['帝魔焚天', '光职者', '无关文字', '帝血弑天'])
        self.assertEqual(edited, raw[:16] + struct.pack('<i', 3) + raw[20:])
        self.assertEqual(catalog_names(archive, path, edited, collections.Counter()), (edited, 0))
        for bad in [raw[:-5], bytes([3]) + raw[1:]]:
            with self.assertRaises(ValueError):
                catalog_names(archive, path, bad, collections.Counter())

    def test_controls_and_keys(self):
        text = '\ufeff// 生命值\r\n光职者>生命值最大值 +%d%%\\n<npc::234> <font::光职者> [十字刃]\r\n'
        self.assertEqual(run_text('etc', text),
                         '\ufeff// 生命值\r\n光职者>HP MAX +%d%%\\n<npc::234> <font::光职者> [十字斩]\r\n')

    def test_overlaps_and_second_pass(self):
        patch = run_text('skill', 'name>追袭逐影丝\nname>花舞千魂\nname>启示 : 颂歌\nname>狂暴之力\nn>回旋十字刃')
        self.assertEqual(patch, 'name>追命索魂丝\nname>花舞千魂杀\nname>启示 : 圣歌\nname>血之狂暴\nn>回旋十字斩')
        self.assertEqual(run_text('skill', patch), patch)
        raw = 'event_quiz_a1_Q1304>惩戒者的三觉名是光启·惩戒者。'
        self.assertEqual(run_text('event', raw), 'event_quiz_a1_Q1304>复仇者的三觉名是神启·复仇者。')


if __name__ == '__main__':
    unittest.main()
