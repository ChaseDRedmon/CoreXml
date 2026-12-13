"""Compare the two balanced async benchmark pairs for #659."""
import argparse
from datetime import datetime
import csv
import io
import json
from pathlib import Path
import re
import runpy
from statistics import median

HERE = Path(__file__).resolve().parent
CONTROL = ('455eb8ba0467fb7cbd071b701c91100fd97f3f2e', 'ec01dec0ee260fdd4047386049cb4f80225d8c71')
UPDATED = ('2d8eb59cc187990a8738171961dec2440981c214', '74196f53ee3f5c72b48245c923064f950fc7aceb')
ORDER = [('10', 'bool', 1), ('10', 'enum', 1), ('11', 'enum', 1), ('11', 'bool', 1),
         ('11', 'bool', 2), ('11', 'enum', 2), ('10', 'enum', 2), ('10', 'bool', 2)]


def table(path, data, create):
    buffer = io.StringIO()
    out = csv.DictWriter(buffer, fieldnames=list(data[0]), lineterminator='\n')
    out.writeheader()
    out.writerows(data)
    if create:
        with path.open('x') as f:
            f.write(buffer.getvalue())
    assert path.read_bytes() == buffer.getvalue().encode()


def summarize(micro, ref, *, folder=HERE, warmups=24):
    compare = runpy.run_path(str(micro / 'verify.py'))
    code = compare['CODE']
    assert code['sha'](ref) == compare['REFERENCE']
    cases = code['keys'](ref, 'combined', 'async')
    inputs, seen, counts, builds = {}, set(), {}, {}
    prior = None
    rows = []
    with (HERE / 'lowering.csv').open() as f:
        releases = {(r['arm'], r['target']): r for r in csv.DictReader(f)
                    if r['config'] == 'Release' and r['library'] == 'System.Text.Xml'}
    children = {}
    with (folder / 'children.csv').open() as f:
        for i, r in enumerate(csv.DictReader(f)):
            n, arm, pair = str(10 + i // 4), ('bool', 'enum')[i % 2], i // 2 % 2 + 1
            qualified = releases[arm, 'net' + n + '.0']
            assert r.keys() == qualified.keys()
            assert all(r[k] == v for k,v in qualified.items() if k != 'sha256')
            children[n, arm, pair] = r
    assert len(children) == 8
    for n, arm, pair in ORDER:
        mode = 'off' if n == '10' else 'both'
        path = folder / 'data' / f'{arm}-{n}-async-{mode}-{pair}.jsonl'
        assert path not in seen
        seen.add(path)
        header, *raw = [json.loads(line) for line in path.read_text().splitlines()]
        assert header['stage'] == arm and header['trial'] == pair and header['scope'] == 'async'
        assert header['mode'] == mode and header['runtime'] == code['RUNTIME'][n]
        assert header['engine'] == code['ENGINE'][n]
        assert (header['head'], header['tree']) == (CONTROL if arm == 'bool' else UPDATED)
        assert len(raw) == header['count'] == len(cases) and {compare['keys'](r) for r in raw} == cases
        assert set(header['reports']) == {'P4Performance.' + k[0] + '-report-full.json' for k in cases}
        for digest in [*(v for k,v in header.items() if k.endswith('_sha256')), *header['reports'].values()]:
            assert re.fullmatch('[0-9a-f]{64}', digest)
        for role in ('host', 'core', 'entry'):
            number = header[role + '_async_flags']
            assert (number > 0) == (n == '11') and counts.setdefault((role,n), number) == number
        child = children[n, arm, pair]
        assert header['core_async_flags'] == int(child['async_flags'])
        assert header['core_sha256'] == child['sha256']
        # Record each child. A new generated entry can have a new module ID.
        identity = (header['parent_host_sha256'], header['engine_sha256'])
        assert builds.setdefault((n,arm), identity) == identity
        begin, end = (datetime.fromisoformat(header[k]) for k in ('start','end'))
        assert begin.tzinfo and begin < end and (prior is None or prior <= begin)
        prior = end
        for r in raw:
            key = (n, *compare['keys'](r))
            ident = tuple(r[k] for k in code['UNITS'])
            assert inputs.setdefault(key, ident) == ident
            rows.append(compare['summarize'](header, r, warmups=warmups))
    assert seen == set((folder / 'data').glob('*.jsonl')) and len(rows) == 160
    for n in ('10', '11'):
        assert builds[n, 'bool'][1] == builds[n, 'enum'][1]
        assert builds[n, 'bool'][0] != builds[n, 'enum'][0]
        assert {children[n, 'bool', i]['sha256'] for i in (1, 2)}.isdisjoint(
            children[n, 'enum', i]['sha256'] for i in (1, 2))
    return rows


def comparison(rows):
    grouped = {}
    for r in rows:
        k = tuple(r[p] for p in ('runtime', 'family', 'method', 'parameters'))
        grouped.setdefault(k, {})[r['stage'], r['trial']] = r
    assert len(grouped) == 40
    for key, runs in sorted(grouped.items()):
        assert len(runs) == 4
        result = dict(zip(('runtime', 'family', 'method', 'parameters'), key))
        for arm in ('bool', 'enum'):
            for field in ('B_op', 'mean_ns', 'actual_last4_ns', 'docs_s'):
                result[arm + '_' + field] = round(median(runs[arm, n][field] for n in (1,2)), 5)
        result['delta_B'] = result['enum_B_op'] - result['bool_B_op']
        result['native_control'] = key[2].startswith('Native')
        result['noisy_runs'] = sum(r['low_n_or_high_cv'] for r in runs.values())
        for name in ('mean_ns', 'actual_last4_ns', 'docs_s'):
            deltas = []
            for n in (1,2):
                change = 100 * (runs['enum', n][name] / runs['bool', n][name] - 1)
                result[f'pair{n}_{name}_pct'] = round(change, 5)
                deltas.append(change)
            result[name + '_pct'] = round(median(deltas), 5)
        yield result


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--micro', type=Path, default=HERE.parent / 'micro')
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p7-p12')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    trials = summarize(args.micro, args.history / 'post-warm.csv')
    table(HERE / 'trials.csv', trials, args.create)
    changes = list(comparison(trials))
    table(HERE / 'pairs.csv', changes, args.create)
    for runtime in ('10.0.8', '11.0.1'):
        cases = [r for r in changes if r['runtime'] == runtime and not r['native_control']]
        eligible = [r for r in cases if not r['noisy_runs']]
        assert len(cases) == 18
        print(runtime, 'delta B/op range', min(r['delta_B'] for r in cases), max(r['delta_B'] for r in cases),
              'median rate change %', median(r['docs_s_pct'] for r in cases), 'passing CV', len(eligible),
              'eligible median %', median(r['docs_s_pct'] for r in eligible) if eligible else 'none')
    print('PASS 160 observations and 40 case comparisons including native controls')
