"""Build a 110CN candidate that dismisses hostile hounds at the event exit."""
import argparse
import json
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'TextRestore110'))
import restore


EVENT = 'live/event/chn/2021/0914_decisionsuntodestiny2/'
PORTAL = EVENT + 'passiveobject/action/portalchakeup.act'
REFERENCE = EVENT + 'map/phase2/action/map_76307.act'
ORIGINAL = '9A26E3B9F057ACB488D6D3FE32E60113D31CA88F514498F25D3E668061F40FB3'
FIXED = '25EAD0C7705609AA00AFF6B3056AB3948D82B83DA7F2A42D0A0D5EB9D9086036'
HOUND = 407002158
DOOR = 'getDungeonSymbol(`SHOW_DOOR`)'
WORD = struct.Struct('<Bi')


def insert_cleanup(portal, reference, string):
    """Reuse typed ACT symbols from the two local files and the portal's destroy action."""
    symbols = {}

    def decode(data):
        result = []
        for kind, value in WORD.iter_unpack(data):
            if kind in (3, 6, 10):
                name = string(value)
                symbols[kind, name] = value
                result.append(name)
            else:
                result.append(value)
        return result

    decode(reference)
    tokens = decode(portal)
    start = tokens.index('[BEGIN IF]')
    if tokens[start + 1:start + 3] != ['[COMPARE VAR]', DOOR]:
        raise ValueError('Unexpected portal trigger')
    actions = [i for i, token in enumerate(tokens) if token == '[BEHAVIOR]']
    destroy, = [n for n, i in enumerate(actions)
                if tokens[i + 1:i + 3] == ['[DESTROY]', '[/BEHAVIOR]']]

    def symbol(name, kind=3):
        if (kind, name) not in symbols:
            raise ValueError(f'Missing ACT symbol: {name}')
        return WORD.pack(kind, symbols[kind, name])

    rule = [symbol('[BEGIN IF]')]
    for compare, limit in (('[>=]', '1'), ('[<=]', '3')):
        rule.extend([symbol('[COMPARE VAR]'), symbol(DOOR, 10), symbol(compare), symbol(limit, 10)])
    rule.extend([
        symbol('[WHICH MONSTER]'), symbol('[CHECKUP]'),
        symbol('[IS TEAM]'), symbol('MONSTER TEAM', 6), symbol('[/IS TEAM]'),
        symbol('[IS INDEX]'), WORD.pack(0, HOUND), symbol('[/IS INDEX]'), symbol('[/CHECKUP]'),
        symbol('[CHECKED NO]'), symbol('[>=]'), WORD.pack(0, 1),
        symbol('[DO BEHAVIOR]'), symbol('CHECKUP OBJECT', 6), WORD.pack(0, destroy), symbol('[END IF]'),
    ])
    offset = start * WORD.size
    return portal[:offset] + b''.join(rule) + portal[offset:]


def hound_changes(archive):
    indices = restore.resource_indices(archive, {PORTAL, REFERENCE})
    target = indices[PORTAL]
    raw = archive.raw(target)
    digest = restore.digest(raw)
    if digest == FIXED:
        return {}
    if digest != ORIGINAL:
        raise ValueError('Unrecognized event portal version')
    edited = insert_cleanup(raw, archive.raw(indices[REFERENCE]), archive.string)
    if restore.digest(edited) != FIXED:
        raise ValueError('ACT symbols differ from the reviewed 110CN version')
    return {target: edited}


def build(source, profile, output, report):
    pvf = restore.pvf
    sidecar = source.with_name('sk.dat')
    inputs = {path.resolve() for path in (source, profile, sidecar)}
    output = pvf._new_output(output, inputs)
    report = pvf._new_output(report, inputs | {output})
    envelope = pvf.Client100Envelope(sidecar.read_bytes(), profile)
    data = source.read_bytes()
    base_hash = restore.digest(data)
    before = pvf.Archive(data, envelope)
    del data
    changes = hound_changes(before)
    if not changes:
        print('Portal already fixed. No files written.')
        return
    image = restore.assemble(before, changes, envelope, before.names)
    after = pvf.Archive(image, envelope)
    restore.verify(before, after, changes, before.names)
    meta = dict(baseSha256=base_hash, sha256=restore.digest(image), entries=after.count,
                changed={PORTAL: dict(before=ORIGINAL, after=FIXED)})
    pvf._publish_new(output, image)
    pvf._publish_new(report, json.dumps(meta, indent=2).encode('utf-8'))
    print('Verified', after.count, 'entries, one ACT changed, SHA256', meta['sha256'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'profile', 'output', 'report'):
        parser.add_argument(name, type=Path)
    build(**vars(parser.parse_args()))
