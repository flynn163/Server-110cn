"""在自备的 110CN 原包上恢复命运的抉择Ⅱ入口，或将首版活动更新到七种材料礼盒。"""
import argparse
import json
from pathlib import Path
import struct
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
import patch_pvf as pvf


STOCK = 'e988ae05f854962153607ce203a126f6c52fcc65e5dc3ca92e5d89ee9771ebd6'
FIRST = '1864b7518661098051412d3f98277a89c152447f4a3be3a354121752909767ea'
ROOT = 'live/event/chn/2021/0914_decisionsuntodestiny2/'
REGISTRATIONS = {
    'list/town.lst': {135: 'town/decisionsuntodestiny2.twn'},
    'list/npc.lst': {
        400001285: 'npc/400001285_overis_decisionsuntodestiny2_seria.npc',
        400001286: 'npc/400001286_overis_decisionsuntodestiny2_town.npc',
        400001287: 'npc/400001287_lucille_decisionsuntodestiny2_town.npc',
        400001293: 'npc/400001293_helga_decisionsuntodestiny2_shop.npc',
    },
    'list/quest.lst': {8884: ROOT + 'quest/decisionsuntodestiny2_1.qst',
                       8885: ROOT + 'quest/decisionsuntodestiny2_2.qst'},
    'list/event.lst': {4171: ROOT + 'decisionsuntodestiny.evt'},
}
GATES = ('map/common/(r)gate_seria.map', 'map/common/(f)gate_seria.map')
OFFERS = {
    490023504: (10336286, 10, '扭曲的次元晶体'),
    490023506: (10345004, 36, '雾核'),
    490023507: (10336286, 2, '扭曲的次元晶体'),
    490023509: (10327281, 500, '炉岩核'),
    490023510: (10334795, 100, '金绿柱石'),
    490023514: (10344910, 200, '稀薄迷雾'),
    490023515: (10327282, 150, '协调结晶体'),
}


def item_path(item):
    prefix = 'chn_' if item >= 490023001 else ''
    return f'stackable/{(item - 1) // 1000 * 1000 + 1}/{prefix}{item}.stk'


def token(value):
    if isinstance(value, int):
        return {'type': 0, 'int': value}
    return {'type': 6, 'string': value}


def edit(path, raw, at, count, insert):
    return dict(path=path, expectedRawSha256=pvf.sha256(raw),
                tokenSplices=[dict(at=at, deleteCount=count, insert=insert)])


def tags(archive, raw):
    return {archive.string(value): i for i, (kind, value) in enumerate(struct.iter_unpack('<Bi', raw))
            if kind == 3}


def entrances(archive):
    items = [*range(490023189, 490023213), *range(490023498, 490023517)]
    paths = [*REGISTRATIONS, *GATES, *map(item_path, items)]
    files = archive.find_targets({path: path for path in paths})
    for path in paths:
        raw = archive.raw(files[path])
        if path in REGISTRATIONS:
            pairs = REGISTRATIONS[path].items()
            yield edit(path, raw, len(raw) // 5, 0, [token(v) for pair in pairs for v in pair])
        elif path in GATES:
            at = tags(archive, raw)['[/NPC]']
            yield edit(path, raw, at, 0, list(map(token, (400001285, '[right]', 280, 188, 0))))
        else:
            at = tags(archive, raw)['[expiration date]'] + 1
            yield edit(path, raw, at, 1, [token('2030-11-11 06:00:00')])


def shop(archive):
    items = set(OFFERS) | {child for child, _, _ in OFFERS.values()}
    files = archive.find_targets({item_path(i): item_path(i) for i in items})
    raw = {i: archive.raw(files[item_path(i)]) for i in items}
    positions = {i: tags(archive, raw[i]) for i in items}

    def copy(item, start, count):
        return [{'rawHex': raw[item][k * 5:(k + 1) * 5].hex()} for k in range(start, start + count)]

    # 用首版的确定奖励礼盒作模板。原样保留商品的限购、货币与价格。
    template = 490023506
    for item, (child, count, name) in OFFERS.items():
        rows = copy(template, 0, len(raw[template]) // 5)
        for source, field, size in [(item, '[flavor text]', 1), (child, '[rarity]', 1),
                                    (child, '[icon]', 2), (item, '[purchase limit]', 3),
                                    (item, '[need material]', 2)]:
            at = positions[template][field] + 1
            rows[at:at + size] = copy(source, positions[source][field] + 1, size)
        rows[positions[template]['[name]'] + 1] = token(f'{name}礼盒 ({count}个)')
        rows[positions[template]['[explain]'] + 1] = token(f'开启后，可获得{count}个{name}。获得的道具无法交易。')
        at = positions[template]['[etc]']
        rows[at + 2] = token(child)
        rows[at + 4] = token(count)
        yield edit(item_path(item), raw[item], 0, len(raw[item]) // 5, rows)


def stage(source, sidecar, profile, digest, changes, output):
    data = source.read_bytes()
    if pvf.sha256(data) != digest:
        raise ValueError('输入文件在构建期间发生变化')
    archive = pvf.Archive(data, pvf.Client100Envelope(sidecar.read_bytes(), profile))
    edits = list(changes(archive))
    del data, archive
    manifest = dict(format=pvf.FORMAT, sourceSha256=digest, replacements=edits)
    return pvf.patch_archive(source, sidecar, profile, manifest, output)


def build(source, profile, output, report):
    if output.exists() or report.exists() or output.resolve() == report.resolve():
        raise ValueError('输出包和报告请使用两个不同的新路径')
    sidecar = source.with_name('sk.dat')
    digest = pvf.file_sha256(source)
    if digest not in (STOCK, FIRST):
        raise ValueError('仅支持 110CN 原版或已核定的活动首版，未改动输入')
    output.parent.mkdir(parents=True, exist_ok=True)
    report.parent.mkdir(parents=True, exist_ok=True)
    steps = []
    with tempfile.TemporaryDirectory(dir=output.parent) as work:
        if digest == STOCK:
            first = Path(work) / 'Script.pvf'
            steps.append(stage(source, sidecar, profile, digest, entrances, first))
            source, digest = first, steps[0]['candidateSha256']
        steps.append(stage(source, sidecar, profile, digest, shop, output))
    meta = dict(sourceSha256=steps[0]['sourceSha256'], candidateSha256=steps[-1]['candidateSha256'], steps=steps)
    with report.open('x', encoding='utf-8') as stream:
        json.dump(meta, stream, indent=2)
    print('已回读各阶段改动', [len(s['replacements']) for s in steps], 'SHA256', meta['candidateSha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'profile', 'output', 'report'):
        parser.add_argument(name, type=Path)
    build(**vars(parser.parse_args()))
