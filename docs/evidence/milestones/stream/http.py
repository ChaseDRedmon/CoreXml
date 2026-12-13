"""Pair the streaming reader with the same end-to-end workloads on #662."""
import argparse
import json
import hashlib
import subprocess
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
HTTP = HERE / 'http'
PATCH = ['42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82', '4f4c54afa4edf9eafae779c52b70f8b9a8229849']
BEFORE = runpy.run_path(str(ROOT / 'await/http.py'))['PATCH']
A = runpy.run_path(str(ROOT / 'attributes/verify.py'))
V = A['V']


DIFF = 'cb04d248f98398a4d0bcd9f30b160c0ef892c06b0dd6a2e8fe392caa602dab8e'


def git_check(project):
    def command(*args):
        return subprocess.check_output(['git', *args], cwd=project)
    assert command('rev-parse', PATCH[0] + '^', PATCH[0] + '^{tree}').decode().splitlines() == [BEFORE[0], PATCH[1]]
    assert command('rev-parse', BEFORE[0] + '^{tree}').decode().strip() == BEFORE[1]
    for rev, tree in [(BEFORE[0], '277b924c822be8538a5b097da654666ebfbe916f'),
                      (PATCH[0], 'f50194e694cfc4d3c9eafc9be4c19f883c4b7a42')]:
        assert command('rev-parse', rev + ':src').decode().strip() == tree
    data = command('diff', '--no-ext-diff', '--no-textconv', '--binary', BEFORE[0], PATCH[0])
    assert hashlib.sha256(data).hexdigest() == DIFF
    print('PASS streaming reader', DIFF)


def matched(old):
    previous = ROOT / 'await/http'
    before = V['current'](previous, old, expected=BEFORE)
    after = V['current'](HTTP, old, expected=PATCH)
    a, b = [json.loads((p / 'receipts.json').read_text()) for p in (previous, HTTP)]
    assert a['timing_manifest'] != b['timing_manifest'] and a['loader_manifest'] != b['loader_manifest']
    for label in V['CONFIG']:
        left, right = a['hosts'][label], b['hosts'][label]
        assert left['trees'][0] == '277b924c822be8538a5b097da654666ebfbe916f'
        assert right['trees'][0] == 'f50194e694cfc4d3c9eafc9be4c19f883c4b7a42'
        assert left['trees'][1:] == right['trees'][1:]
        assert left['assemblies']['System.Text.Xml'] != right['assemblies']['System.Text.Xml']
        assert len(list(V['matched'](before[label], after[label]))) == 114
    return before, after


def paired_summaries(before, after):
    for label in V['CONFIG']:
        for scope, test, count in [('all', lambda k: True, 38),
                                   ('SOAP', lambda k: k[0].endswith('corewcf'), 12),
                                   ('All MVC', lambda k: k[0].endswith('aspnetcore'), 25)]:
            for mode in V['MODES']:
                pairs = [(a, b) for k, a, b in V['matched'](before[label], after[label]) if k[-1] == mode and test(k)]
                assert len(pairs) == count
                yield dict(stage=label, scope=scope, mode=mode, **V['stats'](pairs, BEFORE[0][:7], PATCH[0][:7]))


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--project', type=Path)
    parser.add_argument('--history', type=Path, default=ROOT.parent / 'p7-p12')
    parser.add_argument('--capture', type=Path, nargs=2, metavar=('TIMINGS', 'LOADER'))
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    if args.project:
        git_check(args.project)
    if args.capture:
        HTTP.mkdir()
        runpy.run_path(str(ROOT / 'pipelines/capture.py'))['bundle'](*args.capture, HTTP)
    old = V['earlier'](args.history)
    original, followup = matched(old)
    tables = {'medians': [r for label in V['CONFIG'] for r in followup[label].values()],
              'comparisons': list(V['deltas'](old, followup)), 'summary': list(V['summaries'](old, followup)),
              'paired': list(A['comparisons'](original, followup)), 'paired-summary': list(paired_summaries(original, followup))}
    assert [len(rows) for rows in tables.values()] == [684, 1596, 270, 684, 54]
    for name, rows in tables.items():
        V['publish'](HTTP / (name + '.csv'), rows, args.create)
