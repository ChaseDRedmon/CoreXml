"""Verify the final end-to-end run and pair it with the same workload on #661."""
import argparse
import json
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
HTTP = HERE / 'http'
PATCH = ['2d8eb59cc187990a8738171961dec2440981c214', '74196f53ee3f5c72b48245c923064f950fc7aceb']
BEFORE = runpy.run_path(str(ROOT / 'numbers/verify.py'))['PATCH']
A = runpy.run_path(str(ROOT / 'attributes/verify.py'))
V = A['V']


def matched(old):
    previous = ROOT / 'numbers'
    before = V['current'](previous, old, expected=BEFORE)
    after = V['current'](HTTP, old, expected=PATCH)
    a, b = [json.loads((p / 'receipts.json').read_text()) for p in (previous, HTTP)]
    assert a['timing_manifest'] != b['timing_manifest'] and a['loader_manifest'] != b['loader_manifest']
    for label in V['CONFIG']:
        left, right = a['hosts'][label], b['hosts'][label]
        assert left['trees'][0] == '5c511c29c356dbdb2fae6a31a6f939ed924fee19'
        assert right['trees'][0] == '277b924c822be8538a5b097da654666ebfbe916f'
        assert left['trees'][1:] == right['trees'][1:]
        for project in ('System.Text.Xml', 'System.Text.Xml.AspNetCore', 'System.Net.Http.Xml'):
            assert left['assemblies'][project] != right['assemblies'][project]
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
    parser.add_argument('--history', type=Path, default=ROOT.parent / 'p7-p12')
    parser.add_argument('--capture', type=Path, nargs=2, metavar=('TIMINGS', 'LOADER'))
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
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
