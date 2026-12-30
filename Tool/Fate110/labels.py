"""Repair verified Destiny II placeholders in a user-supplied 110CN archive."""
import argparse
from collections import defaultdict
from hashlib import sha256
from pathlib import Path
import re
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'TextRestore110'))
import restore


EVENT = 'string/event.chn.str'
SKILLS = 'string/skill.chn.str'
ABILITY = 'live/event/chn/2021/0914_decisionsuntodestiny2/etc/decisionsuntodestinyability.co'
ABILITY_SHA = '69b8a3f5c44c8e3419abbf92e480a744b75241b08b555c674881ce10584823ca'
NAMES_SHA = '03ce8a636cafef1a48cb6b499b2448b2ab8014c3b73e1d15ec1526efe6908402'
EVENT_SHA = '7c6610e44905f61e2732eaa8e3236ca80a12ff56bc5e8d7d44c98e35841e8454'
UPDATED_SHA = 'b9da7bf6c569472f7a4c9bb0bc14568985200fb2a1882f22e765651f22a44419'


def panel_labels():
    # The numbers below apply only to the reviewed ability member. Regeneration
    # has no verified per-second conversion, so do not display a numeric rate.
    labels = {}
    for index, (title, detail) in enumerate((
        ('攻击精通', '所有攻击力 +15%'),
        ('暴击专注', r'物理暴击率 +20%\n魔法暴击率 +20%'),
        ('元素协调', '所有属性强化 +30'),
        ('迅捷', r'攻击速度 +15%\n施放速度 +15%\n移动速度 +15%'),
        ('石肤', r'物理防御力 +6000\n魔法防御力 +6000'),
        ('生命与魔力恢复', r'提升HP恢复速度\n提升MP恢复速度'),
    )):
        labels[f'DUD_ability_status_name_{index:02}'] = title
        labels[f'DUD_ability_status_explain_{index:02}'] = detail
    for index, title in enumerate(('嫉妒', '愤怒', '懒惰', '贪婪', '暴食', '色欲'), 1):
        labels[f'DUD_ProfileUI_7Sins_Title_{index:02}'] = title
    for index, effect in {
        0: '缩短怪物出现间隔', 1: '增加怪物最大生命值', 2: '增加怪物出现数量',
        4: '第1至第3阶段追加出现领主', 5: r'每隔几层失去属性\n最初获得的属性不会消失',
    }.items():
        labels[f'DUD_ProfileUI_7Sins_Tootip_{index:02}'] = effect + r'\n七大原罪点数增加%d点。'
    labels['DUD_ProfileUI_Bless_Explain_04'] = '通关房间时恢复HP和MP'
    labels['DUD_ProfileUI_Bless_Explain_05'] = '攻击力、基础HP和MP+'
    for index, effect in enumerate((
        '提高技能强化类属性出现几率', '提高装备效果类属性出现几率', '提升基础属性效果',
        '延长使用紧急遁走时的无敌时间', '通关房间时恢复HP和MP', '提升攻击力、基础HP和MP',
        '提升攻击速度、移动速度和施放速度',
    )):
        labels[f'DUD_ProfileUI_Bless_Tootip_{index:02}'] = effect + r'\n获得祝福需要%d点大天使的庇佑。'
    return labels


def members(archive):
    result = {}
    for i, (name, directory, _, _, _, kind) in enumerate(struct.iter_unpack('<6i', archive.table)):
        if kind not in (1, 3) or min(name, directory) < 0:
            continue
        leaf = archive.string(name).lower()
        if not leaf.endswith(('.skl', '.lst', '.co', '.chn.str')):
            continue
        path = (archive.string(directory) + '/' + leaf).replace('\\', '/').lower()
        if path in (ABILITY, SKILLS, EVENT) or path.startswith('skill/'):
            if path in result:
                raise ValueError('Duplicate member: ' + path)
            result[path] = i
    return result


def skill_names(archive, index):
    def tokens(path):
        for kind, value in struct.iter_unpack('<Bi', archive.raw(index[path])):
            yield kind, archive.string(value) if kind in (3, 6, 8) else value

    def job_list(job):
        base = {'knight': 'knight', 'demonic_swordman': 'dsswordmanskill'}.get(
            job, job.replace('_', '') + 'skill')
        rows = tokens('skill/' + base + '.lst')
        paths = {}
        for (number_type, number), (path_type, path) in zip(rows, rows, strict=True):
            if (number_type, path_type) != (0, 6) or number in paths:
                raise ValueError('Invalid skill index: ' + job)
            path = path.replace('\\', '/').lower()
            paths[number] = path if path.startswith('skill/') else 'skill/' + path
        return paths

    if sha256(archive.raw(index[ABILITY])).hexdigest() != ABILITY_SHA:
        raise ValueError('Unreviewed Destiny II ability definition')
    keys = {value[5:-1] for kind, value in tokens(ABILITY)
            if kind == 8 and re.fullmatch(r'<23::[a-z_]+_\d+_name>', value)}
    chinese = defaultdict(set)
    for line in archive.raw(index[SKILLS]).decode('utf-16-le').splitlines():
        key, sep, name = line.partition('>')
        if sep and not key.lstrip().startswith('//'):
            chinese[key.strip().lower()].add(name.strip())
    # Three old cards still point to named scripts absent from today's job lists.
    legacy = {'mage_72_name': 'skill/mage/darkmoon.skl',
              'priest_128_name': 'skill/priest/inviteofdevil.skl',
              'swordman_101_name': 'skill/swordman/bloodblastex.skl'}
    jobs, result = {}, {}
    for key in sorted(keys):
        job, number, _ = key.rsplit('_', 2)
        if job not in jobs:
            jobs[job] = job_list(job)
        path = jobs[job].get(int(number), legacy.get(key))
        if not path:
            raise ValueError('Unregistered card: ' + key)
        rows = tokens(path)
        if (3, '[name]') not in rows:
            raise ValueError('Missing skill name: ' + path)
        kind, ref = next(rows)
        if kind != 8 or not re.fullmatch(r'<12::[^>]+>', ref):
            raise ValueError('Invalid name reference: ' + key)
        names = chinese[ref[5:-1].lower()]
        if len(names) != 1:
            raise ValueError('Missing or ambiguous skill name: ' + key)
        result[key] = next(iter(names))
    canonical = '\n'.join(f'{key}>{name}' for key, name in result.items())
    if sha256(canonical.encode()).hexdigest() != NAMES_SHA:
        raise ValueError('Unreviewed skill name bindings')
    return result


def replace_placeholders(raw, labels):
    lines = raw.decode('utf-16-le', 'surrogatepass').split('\n')
    seen, changed = set(), set()
    for i, line in enumerate(lines):
        key, sep, old = line.partition('>')
        if key not in labels:
            continue
        if not sep or key in seen:
            raise ValueError('Malformed or duplicate event key: ' + key)
        seen.add(key)
        if old.removesuffix('\r') == key:
            lines[i] = key + '>' + labels[key] + ('\r' if old.endswith('\r') else '')
            changed.add(key)
    if seen != labels.keys():
        raise ValueError('Missing event keys: ' + ', '.join(sorted(labels.keys() - seen)))
    return '\n'.join(lines).encode('utf-16-le', 'surrogatepass'), changed


def build(source, profile, output=None):
    if output is not None and output.exists():
        raise FileExistsError('Output must be a new file')
    envelope = restore.pvf.Client100Envelope(source.with_name('sk.dat').read_bytes(), profile)
    archive = restore.pvf.Archive(source.read_bytes(), envelope)
    index = members(archive)
    event = index[EVENT]
    original = archive.raw(event)
    if sha256(original).hexdigest() not in (EVENT_SHA, UPDATED_SHA):
        raise ValueError('Unreviewed Chinese event table')
    titles = skill_names(archive, index)
    updated, changed = replace_placeholders(original, titles | panel_labels())
    if sha256(updated).hexdigest() != UPDATED_SHA:
        raise ValueError('Unexpected Chinese event result')
    if not changed:
        print('No matching placeholders. No file written.')
        return
    changes = {event: updated}
    image = restore.assemble(archive, changes, envelope, archive.names)
    check = restore.pvf.Archive(image, envelope)
    restore.verify(archive, check, changes, archive.names)
    if output is not None:
        with output.open('xb') as stream:
            stream.write(image)
    print(f'Verified {len(changed & titles.keys())} skill names and '
          f'{len(changed - titles.keys())} status/profile entries. SHA256 {sha256(image).hexdigest()}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--profile', type=Path, required=True)
    parser.add_argument('--output', type=Path, help='New archive path. Omit for an in-memory check.')
    args = parser.parse_args()
    build(args.source, args.profile, args.output)
