"""Check the paired SOAP follow-up and compute both historical and same-fixture changes."""
import argparse
import hashlib
import json
import runpy
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent
review_patch = runpy.run_path(str(HERE.parent / "verification/patch.py"))["review_patch"]
PIPE = HERE.parent / 'pipelines'
V = runpy.run_path(str(PIPE / 'verify.py'))
BASE = ['fc8ac49ef908607ea04024d0a2dcb13aba44cc1f', '726b107214f0ec722178087eb2444150d6772676']
PATCH = ['02046109f77eaaf30b9e75ef3a0eb7e10e6c42af', 'b7e0af5da000202c2b9f1c8ff0fde44456e8b525']
DIFF = 'd1b1dcc8dc1e38166c9d3207a456e4540e4e7c7df824e96dd9a8db07828e0140'


def git_check(project):
    def command(*args):
        return subprocess.check_output(['git', *args], cwd=project)
    for commit, tree in (BASE, PATCH):
        assert command('rev-parse', commit + '^{tree}').decode().strip() == tree
    assert command('rev-parse', PATCH[0] + '^').decode().strip() == BASE[0]
    changes = command('diff', '--name-only', BASE[0], PATCH[0]).decode().splitlines()
    assert changes == ['src/System.Text.Xml.CoreWCF/XmlDictionaryCoreXmlReader.cs',
                       'tests/System.Text.Xml.CoreWCF.Tests/ChargedAttributeTests.cs']
    data = review_patch(project, BASE[0], PATCH[0])
    assert hashlib.sha256(data).hexdigest() == DIFF
    print('PASS adapter patch', DIFF)


def paired(history, before_folder=PIPE, after_folder=HERE, *, patch=PATCH):
    original = V['current'](before_folder, history, expected=BASE)
    followup = V['current'](after_folder, history, expected=patch)
    a, b = [json.loads((p / 'receipts.json').read_text()) for p in (before_folder, after_folder)]
    assert a['timing_manifest'] != b['timing_manifest']
    assert a['loader_manifest'] != b['loader_manifest']
    for label in V['CONFIG']:
        one, two = a['hosts'][label], b['hosts'][label]
        assert one['trees'][0] != two['trees'][0] and one['trees'][1:] == two['trees'][1:]
        assert one['assemblies']['System.Text.Xml.CoreWCF'] != two['assemblies']['System.Text.Xml.CoreWCF']
        assert len(list(V['matched'](original[label], followup[label]))) == 114
    return original, followup


def comparisons(original, followup):
    for label in V['CONFIG']:
        for key, one, two in V['matched'](original[label], followup[label]):
            row = dict(stage=label, runtime=one['runtime'], **dict(zip(V['KEY'], key)))
            for name in ['request_bytes', 'response_bytes', 'requests']:
                row[name] = one[name]
            for field in ('managed_b_per_req', 'requests_per_second', 'p95_ms', 'p99_ms', 'gen2_per_1k', 'peak_rss_kib'):
                a, b = one[field], two[field]
                row['before_' + field] = a
                row['after_' + field] = b
                row[field + '_pct'] = round(100 * (b / a - 1), 5) if a and b != '' else ''
            row['managed_B_change'] = two['managed_b_per_req'] - one['managed_b_per_req']
            yield row


def groups(original, followup, *, patch=PATCH):
    for label in V['CONFIG']:
        for scope, test in [('all', lambda k: True), ('SOAP', lambda k: k[0].endswith('corewcf')),
                            ('XUA', lambda k: k[0] == 'cq-corewcf')]:
            for mode in V['MODES']:
                rows = [(a, b) for k, a, b in V['matched'](original[label], followup[label]) if k[-1] == mode and test(k)]
                assert len(rows) == {'all':38, 'SOAP':12, 'XUA':3}[scope]
                yield dict(stage=label, scope=scope, mode=mode, **V['stats'](rows, BASE[0][:7], patch[0][:7]))


def main(args):
    before = args.baseline
    if args.project:
        git_check(args.project)
    if args.capture:
        capture = runpy.run_path(str(PIPE / 'capture.py'))['bundle']
        capture(*args.capture, HERE)
    old = V['earlier'](args.history)
    original, followup = paired(old, before)
    tables = {'medians': [r for label in V['CONFIG'] for r in followup[label].values()],
              'comparisons': list(V['deltas'](old, followup)),
              'summary': list(V['summaries'](old, followup)),
              'paired': list(comparisons(original, followup)), 'paired-summary': list(groups(original, followup))}
    assert [len(rows) for rows in tables.values()] == [684, 1596, 270, 684, 54]
    for name, rows in tables.items():
        V['publish'](HERE / (name + '.csv'), rows, args.create)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--project', type=Path)
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p7-p12')
    parser.add_argument('--baseline', type=Path, default=PIPE)
    parser.add_argument('--capture', type=Path, nargs=2, metavar=('TIMINGS', 'LOADER'))
    parser.add_argument('--create', action='store_true')
    main(parser.parse_args())
