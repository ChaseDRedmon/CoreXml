"""Re-run the integration benchmark job on the stream patch and compare like-for-like documents."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent
HTTP = runpy.run_path(str(HERE / 'http.py'))
OUTPUT = HERE / 'serializer'


def compare(before, after, verify):
    for n, mode in [('10', 'off'), ('11', 'both')]:
        for scope in ('full', 'default'):
            first, last = [g['combined', n, scope, mode, 1] for g in (before, after)]
            assert first.keys() == last.keys()
            for key in sorted(first):
                a, b = first[key], last[key]
                assert verify['signature'](a) == verify['signature'](b)
                row = {k:a[k] for k in ['runtime', 'scope', *verify['KEYS'], 'unit', 'document_units']}
                for label, result in [('combined',a), ('stream',b)]:
                    for field in ['B_op', 'mean_ns', 'docs_s', 'retained_n', 'cv_pct']:
                        row[label + '_' + field] = result[field]
                row['B_change'] = b['B_op'] - a['B_op']
                row['mean_pct'] = round(100 * (b['mean_ns'] / a['mean_ns'] - 1), 4)
                row['rate_pct'] = round(100 * (a['mean_ns'] / b['mean_ns'] - 1), 4) if a['unit'] else ''
                row['both_pass_n_cv'] = not (a['low_n_or_high_cv'] or b['low_n_or_high_cv'])
                yield row


def validate(base, history):
    verify = runpy.run_path(str(base / 'verify.py'))
    secondary = runpy.run_path(str(base / 'secondary.py'))
    load = verify['load']
    product = (base / 'product.txt').read_text().splitlines()
    assert product == HTTP['A']['BASE']
    original, previous = load(base / 'data', history, tuple(product))
    verify['require_complete'](original, previous)
    # Reuse the original capture schema and case list for both integration sweeps.
    # Require the distinct commit and tree for every new process before labelling the output.
    fresh, current = load(OUTPUT / 'data', history, tuple(HTTP['PATCH']))
    expected = set()
    tables = {'full': [], 'default': [], 'fresh': [], 'loops': []}
    for n, runtime in verify['RUNTIME'].items():
        mode = 'off' if n == '10' else 'both'
        for scope in ('full', 'default'):
            expected.add(('combined', n, scope, mode, 1))
        for row in fresh['combined', n, 'default', mode, 1].values():
            if row['low_n_or_high_cv']:
                selected = 'flat' if row['family'] == 'FlatBench' else 'borrowed'
                expected.add(('combined', n, selected, mode, 1))
        fixtures = None
        for folder, meta in [(base, previous), (OUTPUT, current)]:
            header, = [h for h in meta if h['runtime'] == runtime and h['stage'] == 'combined' and h['scope'] == 'full']
            data = json.loads((folder / 'data' / f'combined-{n}-secondary.json').read_text())
            identity, cold, loops = secondary['validate'](data, header)
            if fixtures is None:
                fixtures = identity
            else:
                assert identity == fixtures
                tables['fresh'].extend(dict(stage='stream', runtime=runtime, **r) for r in cold)
                tables['loops'].extend(dict(stage='stream', runtime=runtime, **r) for r in loops)
        assert len({r['engine_sha256'] for r in previous + current if r['runtime'] == runtime}) == 1
    assert fresh.keys() == expected, fresh.keys() ^ expected
    last_end = None
    for run in sorted(previous + current, key=lambda r:datetime.fromisoformat(r['start'])):
        start = datetime.fromisoformat(run['start'])
        assert last_end is None or last_end <= start
        last_end = datetime.fromisoformat(run['end'])
    for job in sorted(fresh):
        table = 'full' if job[2] == 'full' else 'default'
        tables[table].extend(dict(row, stage='stream') for row in fresh[job].values())
    tables['runs'] = [dict(r, stage='stream') for r in current]
    tables['changes'] = list(compare(original, fresh, verify))
    assert len(tables['full']) == 744 and len(tables['changes']) == 776
    return verify, tables


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--base', type=Path, default=HERE.parent / 'micro')
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p7-p12')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    checks, tables = validate(args.base, args.history)
    for name, rows in tables.items():
        checks['publish'](OUTPUT / (name + '.csv'), rows, args.create)
