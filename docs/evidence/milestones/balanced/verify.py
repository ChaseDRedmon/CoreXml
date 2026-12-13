"""Verify each alternating-order HTTP comparison with the original P7/P12 hosts."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import runpy
import statistics

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
M = runpy.run_path(str(HERE / 'measure.py'))
V = runpy.run_path(str(ROOT / 'pipelines/verify.py'))
read, digest = V['read'], M['digest']
FIELDS = ['managed_b_per_req', 'requests_per_second', 'p95_ms', 'gen2_per_1k']
FAMILIES = {'all': (38, lambda k: True), 'MVC': (25, lambda k: k[0].endswith('aspnetcore')),
            'SOAP 1.1': (5, lambda k: k[2] == 'SOAP'), 'SOAP 1.2': (7, lambda k: k[2] == 'SOAP12'),
            'FHIR client': (1, lambda k: k[0] == 'fhir-httpclient')}


def check_hosts(files, history, latest, stream):
    assert digest(history / 'host-shas.csv') == 'c14ea17642442ff9afb616fb6165cb52ededdb16006e0039cf28ee944406c3e3'
    receipt = json.loads((latest / 'receipts.json').read_text())
    if stream:
        assert receipt['product'] == '42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82'
        assert receipt['tree'] == '4f4c54afa4edf9eafae779c52b70f8b9a8229849'
    else:
        assert digest(latest / 'receipts.json') == 'bb6b13475cc7a2de93ec8dc62fbe04c1f4b49a419876a18093e2070fe5c2cb7e'
        assert receipt['product'] == '2d8eb59cc187990a8738171961dec2440981c214'
    assert set(files) == set(M['LABELS'])
    for key, inventory in files.items():
        n = key[-2:]
        assert len(inventory) == 27 and all(re.fullmatch('[0-9a-f]{64}', v) for v in inventory.values())
        assert all(Path(p).name == p for p in inventory)
        dll = {p[:-4]:v for p, v in inventory.items() if p.endswith('.dll')}
        assert len(dll) == 25
        assert all(M['APP'] + ext in inventory for ext in ('.runtimeconfig.json', '.deps.json'))
        if key.startswith('post'):
            post = {r['project']:r['sha256'] for r in read(history / 'host-shas.csv')
                    if r['stage'] == 'post' and r['role'] == 'runtime' and r['host'] == 'net' + n + '.0'}
            assert len(post) == 6 and all(dll[p] == h for p, h in post.items())
        else:
            original = receipt['hosts']['fixed' + n]
            assert original['identity'][2:5] == [V['POST'], 'fixed', n]
            assert dll == original['assemblies']


def capture(folder, target):
    rec = json.loads((folder / 'sessions.json').read_text())
    assert len(list(folder.glob('*.log'))) == 52 and len(list(folder.glob('*.csv'))) == 48
    for key, check in rec['checks'].items():
        path = folder / (key + '.log')
        assert digest(path) == check['log'] and '[e2e-verify] ALL PASSED' in path.read_text()
    raw = []
    for r in rec['runs']:
        tag = '{key}-{trial}-{suite}'.format(**r)
        path = folder / (tag + '.csv')
        log = folder / (tag + '.log')
        assert digest(path) == r['csv'] and digest(log) == r['log']
        assert log.read_text().count('[PASS]') == r['passed']
        rows = read(path)
        assert len(rows) == M['SUITES'][r['suite']][0]
        assert V['encode'](rows) == path.read_bytes()
        raw.extend(dict(stage=r['key'], repeat=r['trial'], **row) for row in rows)
    with (target / 'sessions.json').open('xb') as f:
        f.write((folder / 'sessions.json').read_bytes())
    V['publish'](target / 'trials.csv', raw, True)


def series(target, history, latest, stream=False):
    heads = dict(M['HEADS'], latest='42e0f4a') if stream else M['HEADS']
    rec = json.loads((target / 'sessions.json').read_text())
    assert rec['heads'] == heads and rec['flags'] == M['FLAGS']
    check_hosts(rec['files'], history, latest, stream)
    assert list(rec['checks']) == M['LABELS']
    end = None
    for info in [*rec['checks'].values(), *rec['runs']]:
        first, last = (datetime.fromisoformat(info[k]) for k in ('start', 'end'))
        assert first.tzinfo and first < last and (end is None or end <= first)
        assert re.fullmatch('[a-f0-9]{64}', info['log'])
        end = last
    rows = read(target / 'trials.csv')
    assert len(rows) == 1824 and sum(int(row['requests']) for row in rows) == 952128
    assert V['encode'](rows) == (target / 'trials.csv').read_bytes()
    split = iter(rows)
    for run, expected in zip(rec['runs'], M['schedule'](), strict=True):
        name, trial, suite = expected
        assert (run['key'], run['trial'], run['suite']) == expected
        size, passed = M['SUITES'][suite]
        assert run['passed'] == passed and re.fullmatch('[a-f0-9]{64}', run['csv'])
        block = [next(split).copy() for _ in range(size)]
        for r in block:
            assert (r.pop('stage'), r.pop('repeat')) == (name, str(trial))
            assert r['runtime'] == M['VERSIONS'][name[-2:]] and r['commit'] == heads[name[:-2]]
            group = r['suite'] if r['suite'] in ('aspnetcore', 'corewcf') else 'healthcare'
            assert group == suite
        assert V['digest'](V['encode'](block)) == run['csv']
    assert next(split, None) is None
    summaries = {k:V['aggregate']([r for r in rows if r['stage'] == k], 4) for k in M['LABELS']}
    previous = V['earlier'](history)
    updated = read(latest / 'medians.csv')
    for n in M['VERSIONS']:
        fixed = {V['key'](r):r for r in updated if r['stage'] == 'fixed' + n}
        for left, right in [(previous['post', n], summaries['post' + n]),
                            (fixed, summaries['latest' + n]),
                            (summaries['post' + n], summaries['latest' + n])]:
            assert len(list(V['matched'](left, right))) == 114
    return summaries, rows


def changes(groups, rows):
    by_key = {(r['stage'], int(r['repeat']), V['key'](r)): r for r in rows}
    assert len(by_key) == len(rows)
    for n in M['VERSIONS']:
        for key, a, b in V['matched'](groups['post' + n], groups['latest' + n]):
            result = {k:a[k] for k in ['runtime', *V['KEY']]}
            for field in FIELDS:
                result['post_' + field] = a[field]
                result['latest_' + field] = b[field]
                if field == 'gen2_per_1k':
                    continue
                ratios = []
                for i in range(1, 5):
                    before, after = [float(by_key[arm + n, i, key][field]) for arm in ('post', 'latest')]
                    assert before > 0
                    ratios.append(after / before)
                    result[f'{field}_{i}_pct'] = round(100 * (ratios[-1] - 1), 5)
                result[field + '_median_ratio_pct'] = round(100 * (statistics.median(ratios) - 1), 5)
                result[field + '_lower'] = sum(v < 1 for v in ratios)
                result[field + '_higher'] = sum(v > 1 for v in ratios)
            yield result


def summary(groups, rows, changes_by_key):
    for n, runtime in M['VERSIONS'].items():
        for repeat in ['medians', 1, 2, 3, 4]:
            if repeat == 'medians':
                paired = list(V['matched'](groups['post' + n], groups['latest' + n]))
            else:
                collect = lambda stage: {V['key'](r):{**r, **{field:float(r[field]) for field in V['METRICS'][:2]}}
                                         for r in rows if r['stage'] == stage + n and int(r['repeat']) == repeat}
                paired = list(V['matched'](collect('post'), collect('latest')))
            for scope, (count, include) in FAMILIES.items():
                for mode in V['MODES']:
                    subset = [(k, a, b) for k, a, b in paired if k[-1] == mode and include(k)]
                    assert len(subset) == count
                    result = dict(runtime=runtime, group=scope, mode=mode, comparison=repeat,
                                  **V['stats']([(a, b) for k, a, b in subset], 'post', 'latest'))
                    for field in V['METRICS'][:2]:
                        for suffix in ('lower', 'higher'):
                            tag = field + '_' + suffix
                            result[tag + '_all_four'] = (sum(changes_by_key[runtime, k][tag] == 4 for k, a, b in subset)
                                                         if repeat == 'medians' else '')
                    yield result


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--capture', type=Path)
    parser.add_argument('--history', type=Path, default=ROOT.parent / 'p7-p12')
    parser.add_argument('--latest', type=Path)
    parser.add_argument('--stream', action='store_true')
    parser.add_argument('--out', type=Path)
    args = parser.parse_args()
    if args.latest is None:
        args.latest = ROOT / ('stream/http' if args.stream else 'await/http')
    if args.out is None:
        args.out = ROOT / 'stream/repeat' if args.stream else HERE
    if args.capture:
        capture(args.capture, args.out)
    groups, rows = series(args.out, args.history, args.latest, args.stream)
    deltas = list(changes(groups, rows))
    lookup = {(x['runtime'], V['key'](x)):x for x in deltas}
    assert len(lookup) == 228
    values = list(summary(groups, rows, lookup))
    assert len(values) == 150
    for table, records in [('medians', [r for g in groups.values() for r in g.values()]),
                           ('changes', deltas), ('summary', values)]:
        V['publish'](args.out / (table + '.csv'), records, args.capture is not None)
