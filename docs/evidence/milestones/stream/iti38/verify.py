"""Check the 18 complete healthcare suite trials. Keep this sensitivity study out of the main medians."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import runpy
from statistics import median

HERE = Path(__file__).resolve().parent
V = runpy.run_path(str(HERE.parents[1] / 'pipelines/verify.py'))
M = runpy.run_path(str(HERE / 'measure.py'))
read, digest = V['read'], M['digest']
ARM = M['COUNTS']
METRICS = ['requests_per_second', 'managed_b_per_req', 'p50_ms', 'p95_ms', 'p99_ms',
           'gen0_per_1k', 'gen1_per_1k', 'gen2_per_1k']


def capture(folder, target):
    sessions = folder / 'sessions.json'
    rec = json.loads(sessions.read_text())
    assert digest(folder / 'build.log') == rec['build']['log']
    assert digest(folder / 'source' / M['SOURCE']) == rec['build']['after']
    assert len(list(folder.glob('*.csv'))) == 18 and len(list(folder.glob('*.log'))) == 22
    for arm, check in rec['checks'].items():
        log = folder / (arm + '.log')
        assert digest(log) == check['log'] and '[e2e-verify] ALL PASSED' in log.read_text()
        expected = rec['unmodified'].copy()
        if arm != 'unmodified':
            expected[M['HOST']] = rec['changed']
        M['check'](folder / arm, arm, expected)
    raw = []
    for run in rec['runs']:
        tag = '{trial}-{arm}'.format(**run)
        path, log = folder / (tag + '.csv'), folder / (tag + '.log')
        assert digest(log) == run['log'] and digest(path) == run['csv']
        assert log.read_text().count('[PASS]') == 15
        rows = read(path)
        assert len(rows) == 69 and V['encode'](rows) == path.read_bytes()
        raw.extend(dict(trial=run['trial'], arm=run['arm'], **r) for r in rows)
    with (target / 'sessions.json').open('xb') as f:
        f.write(sessions.read_bytes())
    V['publish'](target / 'trials.csv', raw, True)


def verify(target, http):
    rec = json.loads((target / 'sessions.json').read_text())
    assert rec['flags'] == M['M']['FLAGS'] and rec['counts'] == ARM
    assert digest(http / 'receipts.json') == '11cb4c0906118202d375e0d8b7bfab714aa5a270e20249b7950cf7a84447e0b7'
    assert digest(http / 'trials.csv') == '7b697f3393ff0f2497e6ab6ad2dda7653bc215c2aacf7c087146fd6011aabf96'
    original = json.loads((http / 'receipts.json').read_text())
    assert rec['product'] == M['PRODUCT'] == original['product']
    assert rec['tree'] == M['TREE'] == original['tree']
    original = original['hosts']['current11']
    files = {k + '.dll':v for k, v in original['assemblies'].items()}
    files[M['APP'] + '.deps.json'] = '9e42e8a1e0408c26f738f5672b5f1aa89b8b83698e657e66a280a09199f0baea'
    files[M['APP'] + '.runtimeconfig.json'] = '1c1d530a0c5048f8086c8d8289aab7513c02a9f836e1c1ba733b312cda3122a6'
    assert files == rec['unmodified'] and files[M['HOST']] != rec['changed']
    assert re.fullmatch('[a-f0-9]{64}', rec['changed'])
    build = rec['build']
    assert build['before'] == M['ORIGINAL'] and build['sdk'] == '11.0.101'
    assert build['after'] == '1bc96aac69659062939d4f501d313135577133483e7e5779a5e5ceb6baee267d'
    assert re.fullmatch('[a-f0-9]{64}', build['log'])
    assert list(rec['checks']) == list(ARM)
    end = None
    for event in [*rec['checks'].values(), *rec['runs']]:
        a, b = (datetime.fromisoformat(event[k]) for k in ('start', 'end'))
        assert a.tzinfo and a < b and (end is None or end <= a)
        assert re.fullmatch('[a-f0-9]{64}', event['log'])
        end = b
    baseline = {V['key'](r):r for r in read(http / 'trials.csv') if r['stage'] == 'current11'
                and r['repeat'] == '1' and r['suite'] not in ('aspnetcore', 'corewcf')}
    assert len(baseline) == 69
    rows = read(target / 'trials.csv')
    assert len(rows) == 1242 and sum(int(r['requests']) for r in rows) == 196614
    assert V['encode'](rows) == (target / 'trials.csv').read_bytes()
    split = iter(rows)
    for run, (trial, arm) in zip(rec['runs'], M['schedule'](), strict=True):
        assert (run['trial'], run['arm']) == (trial, arm)
        group = [next(split).copy() for _ in range(69)]
        assert {V['key'](r) for r in group} == set(baseline)
        for r in group:
            assert (r.pop('trial'), r.pop('arm')) == (str(trial), arm)
            V['validate'](r)
            ref = baseline[V['key'](r)]
            for col in ('runtime', 'commit', 'request_bytes', 'response_bytes', 'requests'):
                assert r[col] == ref[col], (V['key'](r), col, ref[col], r[col])
        assert V['digest'](V['encode'](group)) == run['csv']
    assert next(split, None) is None
    focus = {(int(r['trial']), r['arm'], r['mode']):r for r in rows if r['suite'] == 'tefca-corewcf'
             and r['workload'] == 'iti38-50' and r['operation'] == 'SOAP12'}
    assert len(focus) == 54 and all(r['requests'] == '200' and r['concurrency'] == '1' for r in focus.values())
    return focus


def tables(group):
    for arm in ARM:
        for mode in V['MODES']:
            data = dict(arm=arm, warmups=ARM[arm], mode=mode)
            for metric in METRICS:
                rates = [float(group[i, arm, mode][metric]) for i in range(1, 7)]
                data[metric] = round(median(rates), 6)
                data[metric + '_min'] = min(rates)
                data[metric + '_max'] = max(rates)
                if metric in METRICS[:2]:
                    ratios = [val / float(group[i, arm, 'native'][metric]) for i, val in enumerate(rates, 1)]
                    data[metric + '_vs_native'] = round(median(ratios), 6)
                    data[metric + '_above_native'] = sum(x > 1 for x in ratios)
            yield data


def pairs(group):
    for trial in range(1, 7):
        for mode in V['MODES']:
            row = dict(trial=trial, mode=mode)
            for metric in METRICS:
                short = float(group[trial, 'short', mode][metric])
                long = float(group[trial, 'long', mode][metric])
                row[metric + '_short'] = short
                row[metric + '_long'] = long
                row[metric + '_pct'] = round((long / short - 1) * 100, 5) if short else ''
            yield row


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--out', type=Path, default=HERE)
    parser.add_argument('--http', type=Path, default=HERE.parent / 'http')
    parser.add_argument('--capture', type=Path)
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    if args.capture:
        assert args.create
        args.out.mkdir(exist_ok=True)
        capture(args.capture, args.out)
    group = verify(args.out, args.http)
    V['publish'](args.out / 'summary.csv', list(tables(group)), args.create)
    V['publish'](args.out / 'paired.csv', list(pairs(group)), args.create)
