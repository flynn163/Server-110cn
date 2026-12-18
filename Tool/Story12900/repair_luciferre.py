#!/usr/bin/env python3
"""Build a new local PVF to restore Luciferre's visibility after quest 12900's intro."""
import argparse
import base64
import json
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Festival2021'))
import patch_pvf

ORIGINAL_ARCHIVE = '849e4cf3d874ee1b2cda31d9e61bedff14a527488e65555b800c4603ad54b72e'
ORIGINAL_SCENE = '6b63f4391361890fc0fb8f1919ba1318bda7b50b5874c56ed80c96fe3b0b1f25'
FIXED_SCENE = '991f801558051b6d1929d47a9f9a63578ac3180e54e5cf1a56e6a4828cb6c949'
DONOR_SCENE = 'ace6ee34c933a3494ef1e4c7f47ef54178ee5172ceb14e911567f5131e7feee1'
DIRECTORY = 'Contents/2022/110LevelScenario/SanctusBellum/Cinematic'
TARGET_INDEX, DONOR_INDEX = 2981049, 2981059
TARGET_NAME, DONOR_NAME = 'Q12900_13021.cmt', 'Q12908_13029.cmt'
INSERT_AT, DONOR_AT = 477, 523
SHOW_DONOR = (
    '[BEHAVIOR]', '[ACTOR]', '[TYPE]', '[MONSTER]', '[INDEX]', 1, '[POS]', 894, 271,
    '[/ACTOR]', '[OBJECT VISIBLE]', '[VISIBLE]', 1, '[SUMMON EFFECT]', 0,
    '[SUB OBJECTS ONLY]', 0, '[/OBJECT VISIBLE]', '[/BEHAVIOR]',
)
END_OF_MOVE = (
    '[ACTOR]', '[TYPE]', '[WAY POINT]', '[INDEX]', 1, '[POS]', 894, 278,
    '[/ACTOR]', '[/MOVE]', '[/BEHAVIOR]', '[/SCENE]',
)


def checked_entry(archive, index, expected_name):
    if not 0 <= index < archive.count:
        raise ValueError('Cinematic index does not match the verified resource version')
    name, directory, _, _, _, data_type = archive.row(index)
    if (data_type != 1 or archive.string(name).casefold() != expected_name.casefold()
            or archive.string(directory).replace('\\', '/').casefold() != DIRECTORY.casefold()):
        raise ValueError('Cinematic path or resource type differs from the verified version')
    return archive.raw(index)


def values(archive, raw):
    return tuple(archive.string(value) if kind == 3 else value
                 for kind, value in struct.iter_unpack('<Bi', raw))


def patched_scene(archive, original, donor):
    if patch_pvf.sha256(original) != ORIGINAL_SCENE or patch_pvf.sha256(donor) != DONOR_SCENE:
        raise ValueError('Original or donor cinematic digest changed')
    if len(original) != (INSERT_AT + 1) * 5 or values(archive, original[-5 * len(END_OF_MOVE):]) != END_OF_MOVE:
        raise ValueError('Final Boss move no longer matches the verified scene')
    offset = DONOR_AT * 5
    show = donor[offset:offset + len(SHOW_DONOR) * 5]
    if values(archive, show) != SHOW_DONOR:
        raise ValueError('Donor no longer performs the verified monster show action')
    # Reuse existing native tags and the original final Y coordinate; introduce no strings.
    y = original[(INSERT_AT - 4) * 5:(INSERT_AT - 3) * 5]
    if y != struct.pack('<Bi', 0, END_OF_MOVE[7]):
        raise ValueError('Final Boss coordinate is not a native integer token')
    at = INSERT_AT * 5
    result = original[:at] + show[:8 * 5] + y + show[9 * 5:] + original[at:]
    if patch_pvf.sha256(result) != FIXED_SCENE:
        raise ValueError('Generated cinematic does not match the verified fix')
    return result


def build(source, sidecar, profile, output, receipt=None):
    source, sidecar, profile, output = (Path(p).resolve() for p in (source, sidecar, profile, output))
    receipt = Path(receipt).resolve() if receipt else None
    inputs = {source, sidecar, profile}
    if len(inputs) != 3 or output in inputs or receipt in inputs | {output}:
        raise ValueError('Use different paths for source, companion files, and outputs')
    wrapped = source.read_bytes()
    source_hash = patch_pvf.sha256(wrapped)
    envelope = patch_pvf.Client100Envelope(sidecar.read_bytes(), profile)
    archive = patch_pvf.Archive(wrapped, envelope)
    original = checked_entry(archive, TARGET_INDEX, TARGET_NAME)
    donor = checked_entry(archive, DONOR_INDEX, DONOR_NAME)
    if patch_pvf.sha256(original) == FIXED_SCENE:
        at = INSERT_AT * 5
        unpatched = original[:at] + original[at + len(SHOW_DONOR) * 5:]
        if patched_scene(archive, unpatched, donor) != original:
            raise ValueError('Fixed cinematic no longer matches the verified resource')
        # Re-running against a candidate does not rewrite input, create another candidate, or append another stanza.
        return {'status': 'ALREADY_FIXED', 'sourceSha256': source_hash}
    if source_hash != ORIGINAL_ARCHIVE:
        raise ValueError('Source archive SHA256 does not match the verified original 110CN version')
    if output.exists() or (receipt and receipt.exists()):
        raise FileExistsError('Output already exists; choose a new path')
    fixed = patched_scene(archive, original, donor)
    del wrapped, archive, envelope
    manifest = {
        'format': patch_pvf.FORMAT,
        'sourceSha256': ORIGINAL_ARCHIVE,
        'replacements': [{
            'path': DIRECTORY + '/' + TARGET_NAME,
            'expectedRawSha256': ORIGINAL_SCENE,
            'rawBase64': base64.b64encode(fixed).decode('ascii'),
        }],
    }
    # Existing packer revalidates the source, matches a unique path, reopens the
    # new archive, and publishes with an exclusive atomic link, never in place.
    return patch_pvf.patch_archive(source, sidecar, profile, manifest, output, receipt)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('source', 'sidecar', 'profile', 'output'):
        parser.add_argument('--' + name, required=True, type=Path)
    parser.add_argument('--receipt', type=Path)
    args = parser.parse_args(argv)
    try:
        report = build(args.source, args.sidecar, args.profile, args.output, args.receipt)
    except (ValueError, OSError, struct.error) as error:
        print('Q12900 candidate rejected: ' + str(error), file=sys.stderr)
        return 2
    print(json.dumps({key: report[key] for key in ('status', 'sourceSha256', 'candidateSha256') if key in report}))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
