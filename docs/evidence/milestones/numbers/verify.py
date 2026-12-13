"""Verify the two SOAP follow-ups, same-driver history and the full numeric run."""
import argparse
import hashlib
import runpy
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
ATTR = HERE.parent / 'attributes'
A = runpy.run_path(str(ATTR / 'verify.py'))
V = A['V']
BASE = A['BASE']
CORRECTED = ['e3d4525509f0f03287c7c1cbd878ab261905c41c', '5c209d94f851fa3c089d43e66150c7ac99a54ab4']
FIRST = ['5a7ac320c5a729dfcd35c1ecf6b2a2869857914e', '95c3f554c6abc09236443230eb8cdaf7e2f03973']
PATCH = ['455eb8ba0467fb7cbd071b701c91100fd97f3f2e', 'ec01dec0ee260fdd4047386049cb4f80225d8c71']
CUTS = [
    (A['PATCH'], CORRECTED, '8e0a6a8b90581a4384a7afc6081efa2e88d81d7a49232bb00fbf819e40391d78'),
    (BASE, CORRECTED, '9ea81147df40a428ee60585aa5ee80031d47ee0be276ea9e69db07a02b997d98'),
    (CORRECTED, FIRST, 'a7a107500cc6792daea28aba725365773ed5fce892530873dfd4db142cc97c1b'),
    (FIRST, PATCH, 'c3dd1da9a11c4f3dfe43eacadca2a9586467acf9060747f027dd3949e5fcecc8'),
    (CORRECTED, PATCH, 'c44f7c724d52cda704b219ce02aafc39587ea7f2c91fc0f3d6bcc4c091b3f175'),
    (BASE, PATCH, '140e06dacade83192627ac5a78820ccf188fd725ad3fae144306ff6ce251be8f'),
]


def git_check(project):
    def command(*args):
        return subprocess.check_output(['git', *args], cwd=project)
    A['git_check'](project)
    for parent, child in ((A['PATCH'], CORRECTED), (CORRECTED, FIRST), (FIRST, PATCH)):
        assert command('rev-parse', child[0] + '^', child[0] + '^{tree}').decode().splitlines() == [parent[0], child[1]]
    for before, after, digest in CUTS:
        payload = command('diff', '--no-ext-diff', '--no-textconv', '--binary', before[0], after[0])
        assert hashlib.sha256(payload).hexdigest() == digest
    changes = command('diff', '--name-only', BASE[0], PATCH[0]).decode().splitlines()
    assert changes == ['src/System.Text.Xml.CoreWCF/XmlDictionaryCoreXmlReader.cs',
                       'tests/System.Text.Xml.CoreWCF.Tests/ChargedAttributeTests.cs',
                       'tests/System.Text.Xml.CoreWCF.Tests/ChargedNumberTests.cs']
    print('PASS follow-up revisions, trees, path set and six review receipts')


def main(args):
    if args.project:
        git_check(args.project)
    if args.capture:
        capture = runpy.run_path(str(A['PIPE'] / 'capture.py'))['bundle']
        capture(*args.capture, HERE)
    old = V['earlier'](args.history)
    original, followup = A['paired'](old, args.baseline, HERE, patch=PATCH)
    tables = {'medians': [r for label in V['CONFIG'] for r in followup[label].values()],
              'comparisons': list(V['deltas'](old, followup)),
              'summary': list(V['summaries'](old, followup)),
              'paired': list(A['comparisons'](original, followup)),
              'paired-summary': list(A['groups'](original, followup, patch=PATCH))}
    assert [len(rows) for rows in tables.values()] == [684, 1596, 270, 684, 54]
    for name, rows in tables.items():
        V['publish'](HERE / (name + '.csv'), rows, args.create)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--project', type=Path)
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p7-p12')
    parser.add_argument('--baseline', type=Path, default=A['PIPE'])
    parser.add_argument('--capture', type=Path, nargs=2, metavar=('TIMINGS', 'LOADER'))
    parser.add_argument('--create', action='store_true')
    main(parser.parse_args())
