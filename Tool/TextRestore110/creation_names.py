"""Translate the plain UTF-8 numeric text table used by the 110CN creation UI."""
import re

from restore import TERMS


# Each block has selector lists, then 21 slots per job, then short descriptions.
# The two variants differ in layout text and in the representation of unused slots.
BLOCKS = (101031000, 501031000)
ROLE_TERMS = (
    '暗狱魔神', '帝魔焚天', '裁决女神', '猩红法师', '赤狱伯爵', '赤狱君主',
    '光职者', '光启·', '光明骑士', '光明歌颂者', '蓝拳使者', '惩戒者', '末日守卫者',
    '不朽战士', '正义审判者', '神焰守卫者', '炎狱守卫者', '御龙仙女', '除恶者',
    '判罪者', '拯救者', '暗星', '黑夜术士', '狂怒冥神', '毁灭之魂', '光杖',
)
ROLE_PATTERN = re.compile('|'.join(map(re.escape, ROLE_TERMS)))
# Shared job labels and instructions also appear outside the paired creation tables.
# Do not translate general ranks such as 100086178 or unrelated uses of 暗星.
RELATED = {
    1243, 3580, 3585, 5169, 5354, 5440, 11348, 11349, 13290, 13291, 13293,
    15002, 22621, 23042, 23045, 27129, 27130, 27131, 27137, 27138, 27139,
    31015, 31440, 32071, 33023, 33024, 33172, 35416, 38089, 39063, 39387,
    39395, 52000, 52001, 52002, 52003, 60477, 60737, 60797, 60864, 60949,
    70199, 70200, 70207, 70208, 70453, 70465, 73298, 100013, 100083,
    100084, 100085, 100086, 100087, 100088, 150309, 100002083, 100002084,
    100002362, 100002363, 100030109, 100089206, 100089208, 100089209,
    100089212, 300002029,
}


def restore_creation_names(raw):
    """Keep row order, unknown records, formatting and line endings byte-for-byte."""
    lines = raw.decode('utf-8').split('\n')
    seen = set()
    changed = []
    for i, line in enumerate(lines):
        key, sep, value = line.partition('>')
        if not sep or not key.isascii() or not key.isdecimal():
            continue
        number = int(key)
        slot = next((number - start for start in BLOCKS if start <= number < start + 1000), None)
        if number not in RELATED and not (slot is not None and
                (slot in (35, 37, 39, 45) or 101 <= slot <= 457 or 701 <= slot <= 802)):
            continue
        if number in seen:
            raise ValueError(f'Duplicate role id {number}')
        seen.add(number)
        updated = ROLE_PATTERN.sub(lambda m: TERMS[m[0]], value)
        if slot in (45, 398, 413) or number == 100086:
            updated = re.sub(r'驱魔师(?:[ \t]*[(（]女[）)])?', TERMS['驱魔师'], updated)
        if slot == 403:
            updated = updated.replace('龙女', TERMS['龙女'])
        if updated != value:
            lines[i] = key + sep + updated
            changed.append(number)
    return '\n'.join(lines).encode('utf-8'), changed


def convert_table(source, output):
    data, changed = restore_creation_names(source.read_bytes())
    if restore_creation_names(data) != (data, []):
        raise ValueError('Unstable creation table')
    with output.open('xb') as stream:
        stream.write(data)
    return changed


if __name__ == '__main__':
    import argparse
    from pathlib import Path

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path, help='Plain UTF-8 numeric table exported from dstr.dat')
    parser.add_argument('output', type=Path, help='New plain UTF-8 output file')
    args = parser.parse_args()
    print('Changed records:', len(convert_table(args.source, args.output)))
