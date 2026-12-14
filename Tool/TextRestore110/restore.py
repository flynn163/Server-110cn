"""Restore 110CN display names."""
import argparse
import collections
import hashlib
import json
from pathlib import Path
import re
import struct
import sys
import zlib

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / 'Festival2021'))
import patch_pvf as pvf


def load_terms():
    result = {}
    for row in (HERE / 'terms.tsv').read_text(encoding='utf-8-sig').splitlines():
        if not row or row.startswith('#'):
            continue
        src, dst = row.split('\t')
        if not src or not dst or src in result or re.search(r'[<>\x00\\%{}\[\]]', src + dst):
            raise ValueError(f'Invalid term: {src}')
        result[src] = dst
    return result


TERMS = load_terms()
BY_FIRST = collections.defaultdict(list)
for term in sorted(TERMS, key=len, reverse=True):
    BY_FIRST[term[0]].append(re.escape(term[1:]))
START = re.compile('[' + re.escape(''.join(BY_FIRST)) + ']')
TAIL = {first: re.compile('|'.join(rest)) for first, rest in BY_FIRST.items()}
FEMALE = re.compile(r'(?i)(^growtype_name_(?:253|332)$|vestal|shaman|_shm$|_14_0?3$|_10_MN$|'
                    r'armor_m_c_mk|MikoMastery|TalismanOf|PrayForOracle|EffortSphere|Cintamani|'
                    r'RitualForDragon|LifeDepriveDisposition|SkySorceressUnite|PowerOfAgent)')
# The female priest series uses priest/at_avatar, separate from priest/avatar.
FEMALE_KEYS = {
    'equipment': re.compile(r'chn_name_(?:4155\d{5}|400330241)$'),
    'stackable': re.compile(r'booster_category_(?:12_3|14_3_3)$|(?:chn_)?(?:name|explain)_'
                            r'(?:10164852|10301530|10302318|10302710|10304204|490005929|490007446|'
                            r'490018390|490018765|490020991|490025291)$'),
    'event': re.compile(r'event_quiz_a(?:1_[QA](?:1029|1306)|2_[QA](?:2118|2119|2196|2197))$'),
}
SEX = re.compile(r'[ \t]*[(（]([男女])[）)]')
SKILL_HINTS = {
    '撕裂': 'CuttingNeck', '挑空': 'HoldUp', '追袭': 'GotoHell', '瞬袭': 'Assassination',
    '摧心': 'ExtractHeart', '追踪目标': 'Targeting', '饥渴': 'name_18035',
    '索菲亚': 'SOPHIA', '炙烤': 'barbeque', '火之净化': 'BurnAtTheStake',
    '疯狂召唤': 'Summon', '力量唤醒': 'Blood', '终结之击': 'HitEnd',
    '中子爆弹': 'MSC', '集束炸弹': 'FSC', '疯狂射击': 'CrazyShot',
    '狂暴之力': 'Frenzy', '魔镰之舞': 'DeathCut', '无尽毁灭': 'Slaughter',
}
MARKERS = re.compile(r'<[^>\r\n]*>|\\[rnt]|%[0-9$.\-+]*[dsifu]|[{}]|\r|\n|\x00')
SPECIAL = re.compile(r'<[^>\r\n]*>|https?://[^\s]+|[\w./\\-]{1,90}\.(?:img|ani|wav|ogg|npk|equ|stk|skl|qst)\b', re.I)
# These literal captions look like markup. Never edit arbitrary tag contents.
CAPTION = re.compile(
    r'<(?:[男女]?光职者(?: 三次觉醒！|三觉惊喜礼包|二次觉醒|专用(?: - [黑红])?)|追忆之光职者|'
    r'惩戒者等级预约|GSC炎狱守卫者 · 米莉娅限定奖励|追踪目标|雷米迪亚大殿堂|蓝色真谛|'
    r'墓穴小怪骨狱息|礼官贝雷安|光明骑士|蓝拳使者|惩戒者|暗星|黑夜术士)>')
CLASS_CONTEXT = re.compile(r'(?:礼包|/影舞者|2期或3期勇者|的胜利姿势|武器装饰礼盒|等级预约|的像素帽子|'
                           r'广寒秋|清平乐|\(匕首\)|\(双剑\)| · 一代目)')


def choose(src, table, key, value, start, end):
    left, right = value[max(0, start - 12):start], value[end:end + 12]
    exact = value.strip() == src
    reference = (left.endswith(('[', '【', '「', '(', '（', ' - ', '·', '：', ': ', '、 ', ', '))
                 or right.startswith((']', '】', '」', '技能', ' 等级', '冷却时间', '攻击力')))
    female = src in ('驱魔师', '龙女') and table in FEMALE_KEYS and FEMALE_KEYS[table].fullmatch(key)
    if src == '驱魔师':
        sex = SEX.match(right)
        if sex:
            return ('巫女' if sex[1] == '女' else '驱魔师', end + sex.end())
        if not (female or FEMALE.search(key)
                or (table == 'skill' and re.search('神龙|女光职者|巫女|神谕', value))
                or (table in ('equipment', 'stackable') and re.search(
                    '百八念珠|神龙升天祭|神谕|龙魂之怒|夺命大念阵|不动珠箔阵|因果业火符|'
                    '大蛇奚|退魔阴阳符|和合之玉|女光职者|天坠阴阳玉|龙威如狱|神龙如意珠|天龙与共|'
                    '心魂爆流|无真言咒术|咒缚|业火罗网|魔魂爆炎阵|霹雳阴阳玉', value))):
            return src, end
    elif src == '龙女':
        if not (female or table in ('character', 'skill') or FEMALE.search(key)
                or (table in ('equipment', 'stackable', 'etc') and (exact or left.endswith(' - ')))):
            return src, end
    elif src == '光启' and not exact:
        return src, end
    elif src == '气息':
        if not ((table == 'etc' and key in ('character_awaken_0_3_2', 'character_awaken_0_3_3'))
                or (table == 'etc' and key == 'swordman_explanation' and left.endswith('暴走模式和'))
                or (table == 'skill' and key in ('hellbenter_explain', 'level_property_17680')
                    and right.startswith('爆炸'))):
            return src, end
    elif src == '狂气':
        if not (key in ('bloodblast_ex_basic_explain', 'bloodblast_ex_explain')
                or (left.endswith('鬼剑士(男) (') and right.startswith(')'))):
            return src, end
    elif src == '图样' and not (table == 'equipment' and ('name' in key or key == 'catalog')
                                 or key.startswith('hc_tattoo')):
        return src, end
    elif src == '黑暗之触' and not (table == 'skill' or exact or reference):
        return src, end
    elif src in ('暗星', '判罪者', '惩戒者', '拯救者', '不朽战士', '毁灭之魂') and (
            CLASS_CONTEXT.match(right) or (src == '判罪者' and re.fullmatch(r'chn_name_4155\d{5}', key))
            or (src == '暗星' and (left.endswith('某位') or right.startswith('组织')))):
        return TERMS[src], end
    elif src == '暗星' and not (exact or reference or table in ('skill', 'character', 'quest')
                             or re.search('称号宝珠|白金徽章|转职|符文|护石|职业|隐夜|专用|暗夜使者|觉醒|皮甲专精', value)
                             or right.startswith(('皮甲专精', '转职', '专属', '职业'))
                             or left.endswith(('迷你', '转职为', '转职成'))):
        return src, end
    elif src in ('惩戒者', '拯救者', '不朽战士', '判罪者', '毁灭之魂', '末日守卫者'):
        if not (exact or reference or table in ('character', 'skill', 'quest')
                or right.startswith(('满江红', '重甲专精', '专属', '基本攻击', '转职', '觉醒'))
                or left.endswith(('迷你', '转职为', '转职成', '成为', '神启·', '光启·'))
                or re.search('光职者|圣职者|转职|觉醒|三觉|二觉|一觉|光启·|狩猎者|除恶者|复仇者|职业|魔化|称号宝珠|白金徽章|符文|护石|专用|可获得供', value)):
            return src, end
    elif src in SKILL_HINTS:
        skill = table == 'skill' and (key.lower().startswith(SKILL_HINTS[src].lower())
                                     or 'name' in key.lower() or src in ('炙烤', '饥渴', '狂暴之力', '火之净化'))
        if not (skill or reference or (exact and table in ('etc', 'ui'))
                or (src == '火之净化' and right.startswith(('执行者', '台')))):
            return src, end
    elif src in ('特性点', '特性点数', '特性技能') and (
            '装备特性' in value or 'equipmentSpecificity' in key or 'newRandomOption' in key
            or 'option_tag' in key or left.endswith('装备')):
        return src, end
    elif src == '花舞千魂' and right.startswith('杀'):
        return src, end
    elif src == '光明骑士' and right.startswith('挑衅'):
        return src, end
    elif src == '光杖' and left.endswith(('荧', '发', '激')):
        return src, end
    elif src == '求知者' and not ('蓝色真谛' in value or 'GBL' in value
                              or re.search(r'罗特斯|堕落的|奇怪的|爆裂的|奥菲利亚|天帷|章鱼|教徒|教主|大祭司|大礼官|神殿', value)
                              or table in ('monster', 'dungeon', 'npc', 'quest', 'equipment', 'stackable')):
        return src, end
    elif src == '礼官' and left.endswith(('司', '婚')):
        return src, end
    elif src == '击败' and (table not in ('quest', 'equipment', 'stackable', 'mission', 'ui', 'etc')
                           or not right.startswith(('敌人', '怪物', '领主', '精英怪', '对手'))):
        return src, end
    return TERMS[src], end


def translate(table, key, value, counts):
    at = cursor = 0
    pieces = []
    protected = None
    while True:
        hit = START.search(value, at)
        if not hit:
            break
        i = hit.start()
        at = i + 1
        tail = TAIL[value[i]].match(value, at)
        if not tail:
            continue
        if protected is None:
            protected = list(SPECIAL.finditer(value)) if '<' in value or '.' in value else []
        if any(m.start() <= i < m.end() for m in protected):
            continue
        src = value[i:tail.end()]
        dst, at = choose(src, table, key, value, i, tail.end())
        if value[i:at] == dst:
            continue
        counts[(value[i:at], dst)] += 1
        pieces.extend((value[cursor:i], dst))
        cursor = at
    if not pieces:
        return value
    pieces.append(value[cursor:])
    new = ''.join(pieces)
    if MARKERS.findall(value) != MARKERS.findall(new):
        raise ValueError(f'Changed control sequence in {table}/{key}')
    return new


def translate_table(path, raw, counts, record=None):
    table = Path(path).name.split('.')[0]
    lines = raw.decode('utf-16le', 'surrogatepass').split('\n')
    changes = 0
    for i, line in enumerate(lines):
        key, sep, value = line.partition('>')
        if not sep or not key.strip() or key.lstrip('\ufeff \t').startswith(('//', '#')) or '<' in key:
            continue
        def caption(match):
            title = match[0][1:-1]
            label = translate(table, key, title, counts)
            if title == '追踪目标' and table == 'equipment':
                label = TERMS[title]
                counts[(title, label)] += 1
            return '<' + label + '>'

        display = CAPTION.sub(caption, value) if '<' in value else value
        new = translate(table, key.lstrip('\ufeff \t'), display, counts)
        if value != new:
            if record:
                record(table, key, value, new)
            lines[i] = key + sep + new
            changes += 1
    return '\n'.join(lines).encode('utf-16le', 'surrogatepass'), changes


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def indices(archive):
    # Only directory entries for Unicode text tables, never scripts or the shared pool.
    for i, (name, directory, _, _, _, kind) in enumerate(struct.iter_unpack('<6i', archive.table)):
        if kind == 3:
            leaf = archive.string(name)
            if leaf.lower().endswith('.chn.str'):
                yield i, archive.string(directory) + '/' + leaf


CATALOGS = {
    'etc/iteminfo.dat': ('equipment', 9, 3),
    'etc/weaponskiniteminfo.dat': ('equipment', 5, 2),
    'etc/chn_avatarmarket/chn_avatarmarketsearchtitle.etc': ('equipment', 3, 2),
    'etc/itemdictionary/(r)itemdictionary.etc': ('equipment', None, None),
    'etc/itemdictionary/(r)stackabledictionary.etc': ('stackable', None, None),
}


def resource_indices(archive, paths):
    leaves = {p.rsplit('/', 1)[1] for p in paths}
    matches = {}
    for i, (name, directory, _, _, _, kind) in enumerate(struct.iter_unpack('<6i', archive.table)):
        if kind != 1 or name < 0 or directory < 0:
            continue
        if archive.string(name).lower() in leaves:
            path = (archive.string(directory) + '/' + archive.string(name)).lower()
            if path in paths:
                if path in matches:
                    raise ValueError('Duplicate resource: ' + path)
                matches[path] = i
    if matches.keys() != set(paths):
        raise ValueError('Missing resources: ' + str(set(paths) - matches.keys()))
    return matches


def catalog_names(archive, path, raw, counts):
    """Replace references to literal display names only. Never edit shared strings in place."""
    table, stride, column = CATALOGS[path]
    if len(raw) % 5 or (stride and len(raw) % (5 * stride)):
        raise ValueError('Unexpected catalog layout: ' + path)
    result = bytearray(raw)
    changed = 0
    for j, (kind, value) in enumerate(struct.iter_unpack('<Bi', raw)):
        if kind == 0:
            continue
        if kind != 6:
            raise ValueError('Unexpected catalog token: ' + path)
        original = archive.string(value)
        if not original or (stride and j % stride != column):
            continue
        key = 'catalog'
        if path.startswith('etc/chn_avatarmarket/'):
            key = 'chn_name_' + str(struct.unpack_from('<i', raw, (j-1)*5+1)[0])
        name = translate(table, key, original, counts)
        if name != original:
            if translate(table, key, name, collections.Counter()) != name:
                raise ValueError(f'Unstable catalog text: {path} at {j}')
            index = archive.append_string(name)
            struct.pack_into('<i', result, j * 5 + 1, index)
            changed += 1
    return bytes(result), changed


def encoded_names(archive):
    return archive.names[:8] + b''.join(p.encoded() for p in archive.pools) + archive.name_suffix


def assemble(archive, changes, envelope, names):
    """Repack only the touched groups. Preserve original file order, types and group IDs."""
    groups = {archive.row(i)[2]: [] for i in changes}
    for i, (_, _, g, offset, size, _) in enumerate(struct.iter_unpack('<6i', archive.table)):
        if g in groups:
            groups[g].append((offset, i, size))
    table = bytearray(archive.table)
    directory = bytearray()
    header = bytearray(archive.header)
    body = bytearray()
    for g, (start, (end, original_length)) in enumerate(zip([0] + [x[0] for x in archive.groups], archive.groups)):
        if g not in groups:
            body.extend(memoryview(archive.data)[archive.body_start + start:archive.body_start + end])
            length = original_length
        else:
            archive.raw(groups[g][0][1])
            block = archive._chunks[g]
            if len(block) != original_length:
                raise ValueError('Unexpected expanded group length')
            packed = bytearray()
            cursor = 0
            for offset, i, size in sorted(groups[g]):
                if offset < cursor:
                    raise ValueError('Unexpected overlapping files in string block')
                packed.extend(block[cursor:offset])
                content = changes[i] if i in changes else block[offset:offset+size]
                struct.pack_into('<ii', table, i * 24 + 12, len(packed), len(content))
                packed.extend(content)
                cursor = offset + size
            packed.extend(block[cursor:])
            length = len(packed)
            body.extend(pvf._crypt('mAIn', zlib.compress(packed, 6)))
        directory.extend(struct.pack('<ii', len(body), length))
    struct.pack_into('<i', header, 32, archive.body_size + len(body) - archive.body_end)
    # The body follows the 48-byte header, fixed index, hash table, pools and group directory.
    struct.pack_into('<I', header, 28, 48 + len(table) + len(archive.hash_block) + len(names) + len(directory))
    struct.pack_into('<i', header, 44, len(names))
    image = bytearray(pvf._crypt('iNfO', header))
    image.extend(table)
    image.extend(archive.hash_block)
    image.extend(names)
    image.extend(pvf._crypt('Gidx', directory))
    image.extend(body)
    image.extend(archive.data[archive.body_start + archive.body_end:])
    envelope.apply_in_place(image, encrypt=True)
    return image


def verify(before, after, changes, names):
    if struct.unpack_from('<I', after.header, 28)[0] != after.body_start:
        raise ValueError('Body offset does not match rebuilt directory')
    if (before.count, before.hash_block, names, before.group_count) != (
            after.count, after.hash_block, after.names, after.group_count):
        raise ValueError('Index, shared pool or group count changed')
    if any(a.raw != b.raw for a, b in zip(before.pools, after.pools)):
        raise ValueError('String pool did not round-trip')
    touched = {before.row(i)[2] for i in changes}
    for g in range(before.group_count):
        if g not in touched:
            def chunk(a):
                start = a.groups[g-1][0] if g else 0
                return memoryview(a.data)[a.body_start+start:a.body_start+a.groups[g][0]]
            if chunk(before) != chunk(after) or before.groups[g][1] != after.groups[g][1]:
                raise ValueError(f'Unrelated group changed: {g}')
    for i, (a, b) in enumerate(zip(struct.iter_unpack('<6i', before.table), struct.iter_unpack('<6i', after.table))):
        if a[2] not in touched:
            if a != b:
                raise ValueError(f'Unrelated index changed: {i}')
            continue
        if (a[:3], a[5]) != (b[:3], b[5]):
            raise ValueError(f'File identity changed: {i}')
        if after.raw(i) != (changes[i] if i in changes else before.raw(i)):
            raise ValueError(f'Readback mismatch: {i}')


def build(source, profile, output, report):
    if output.exists() or report.exists() or output.resolve() == report.resolve():
        raise ValueError('Use new output and report paths')
    envelope = pvf.Client100Envelope(source.with_name('sk.dat').read_bytes(), profile)
    data = source.read_bytes()
    base_hash = digest(data)
    a = pvf.Archive(data, envelope)
    del data
    tables = dict(indices(a))
    if not {'string/character.chn.str', 'string/skill.chn.str', 'string/equipment.chn.str'} <= set(tables.values()):
        raise ValueError('Missing 110CN localization tables')
    changes = {}
    counts = collections.Counter()
    stats = {}
    for i, path in tables.items():
        raw = a.raw(i)
        changed, rows = translate_table(path, raw, counts)
        if not rows:
            continue
        if translate_table(path, changed, collections.Counter())[0] != changed:
            raise ValueError(f'Non-idempotent substitution: {path}')
        if len(changed) % 2 or raw.count(b'\r\x00\n\x00') != changed.count(b'\r\x00\n\x00'):
            raise ValueError('Invalid UTF-16 or line endings')
        changes[i] = changed
        stats[path] = rows
    resources = resource_indices(a, set(CATALOGS))
    catalogs = {}
    for path in CATALOGS:
        i = resources[path]
        edited_names, n = catalog_names(a, path, a.raw(i), counts)
        if n:
            catalogs[path] = n
            changes[i] = edited_names
    if not changes:
        raise ValueError('No changes needed')
    print(len(tables), 'tables checked,', sum(stats.values()), 'lines changed', flush=True)
    names = encoded_names(a)
    image = assemble(a, changes, envelope, names)
    result = pvf.Archive(image, envelope)
    verify(a, result, changes, names)
    meta = dict(baseSha256=base_hash, sha256=digest(image), size=len(image), entries=a.count,
                checked=len(tables), changed=stats, lines=sum(stats.values()), matches=sum(counts.values()),
                catalogs=catalogs, rules=[(src, dst, n) for (src, dst), n in counts.most_common()])
    with output.open('xb') as f:
        f.write(image)
    with report.open('x', encoding='utf8') as f:
        json.dump(meta, f, indent=2, ensure_ascii=False)
    print('Verified', meta['entries'], 'entries,', len(changes), 'tables changed, SHA256', meta['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'profile', 'output', 'report'):
        parser.add_argument(name, type=Path)
    build(**vars(parser.parse_args()))
