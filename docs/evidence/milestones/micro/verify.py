"""Recompute the process, case and paired trial tables from the archived iteration data."""
import argparse
import csv
from datetime import datetime
import io
import json
from pathlib import Path
import re
import runpy
from statistics import mean, median, stdev

HERE = Path(__file__).resolve().parent
CODE = runpy.run_path(str(HERE / 'capture.py'))
HISTORY = HERE.parents[1] / 'p7-p12'
REFERENCE = 'f179b398bed6f2f824ef7682b308f1dac69efdaabd6d4aa891a2106b44a16b12'
STAGES = CODE['STAGES']
MODES = CODE['MODES']
RUNTIME = CODE['RUNTIME']
KEYS = CODE['KEYS']
ORDER = [('off', 'core', 'both'), ('core', 'both', 'off'), ('both', 'off', 'core'),
         ('both', 'core', 'off'), ('core', 'off', 'both'), ('off', 'both', 'core')]
IDENTITIES = {
    ('prior', '10'): ('f41d7166c19e35ef300406a17dccbfe63131ecbe', 'f9c586c874ec14819cd05bb27569ed5912d4f9b4'),
    ('pre', '10'): ('f11b2b47c57c547773fb96b993651ffe81dc36b8', '6bff18204186099da6b135c7a56710d12735d931'),
    ('post', '10'): ('87a34ba37800f73133cc7ad9381ab2d7c552c697', '93d1f06bb8628384b75532f3dae9df3101fbf0a0'),
    ('prior', '11'): ('8860aa3fef525f663d3e852cfadb4eed465d0522', 'c0057388ab8ab47c3fb54b4a57830c71646741d6'),
    ('pre', '11'): ('28dd1e277293352a75c9fc398456b04792d9a549', '44d4bb228cd9330d982332200af49938f38463c4'),
    ('post', '11'): ('875d819bff0cd792d440cffa449db8c7e6f08bd0', 'df8116992dcf02cad088384f076c62863d06a759'),
}


def csvdata(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def keys(row):
    return tuple(row[k] for k in KEYS)


def signature(row):
    result = [row[k] for k in ('common_sha256', 'document_units', 'unit')]
    if row['method'] == 'NativeWrite':
        result.append(row['native_sha256'])
    return tuple(map(str, result))


def summarize(info, raw, *, warmups=24):
    mode, scope = info['mode'], info['scope']
    fixed = scope in ('full', 'async', 'mixed')
    ops = raw['operations']
    r = {k:info[k] for k in ['stage', 'runtime', 'mode', 'scope', 'trial']}
    r.update({k:raw[k] for k in [*KEYS, *CODE['UNITS']]})
    assert ops > 0 and raw['B_op'] >= 0 and re.fullmatch(r'[0-9A-F]{64}', raw['common_sha256'])
    assert (r['document_units'] == '') == (r['family'] == 'EnumValidationBench')
    sample = [ns / ops for ns in raw['Result']]
    assert len(sample) > 1 and min(sample) > 0
    cv = 100 * stdev(sample) / mean(sample)
    r.update(B_op=raw['B_op'], mean_ns=round(mean(sample), 5), median_ns=round(median(sample), 5),
             retained_n=len(sample), cv_pct=round(cv, 5), low_n_or_high_cv=len(sample) < 12 or cv > 5,
             docs_s=round(1e9 / mean(sample), 3) if r['unit'] else '',
             mib_s=round(1e9 / mean(sample) * r['document_units'] / 1048576, 5) if r['unit'] == 'utf8-bytes' else '')
    for gen in ['gen0', 'gen1', 'gen2']:
        assert raw[gen] >= 0
        r[gen + '_1k'] = round(raw[gen] * 1000 / ops, 7)
    for tag in ('Warmup', 'Actual'):
        values = [ns / ops for ns in raw[tag]]
        expected = warmups if tag == 'Warmup' else 24
        assert min(values) > 0 and (not fixed or (len(values) == expected and len(sample) == 24))
        if fixed:
            a, b = median(values[:4]), median(values[-4:])
            r[tag.lower() + '_first4_ns'] = round(a, 5)
            r[tag.lower() + '_last4_ns'] = round(b, 5)
            r[tag.lower() + '_movement_pct'] = round(100 * (b / a - 1), 5)
    return r


def load(folder, history, product):
    reference = history / 'post-warm.csv'
    assert CODE['sha'](reference) == REFERENCE
    identifiers = dict(IDENTITIES)
    for n in RUNTIME:
        identifiers['combined', n] = product
    jobs = {}
    timeline = []
    for path in sorted(folder.glob('*.jsonl')):
        header, *records = [json.loads(line) for line in path.read_text().splitlines()]
        stage, mode, scope, trial = (header[k] for k in ('stage','mode','scope','trial'))
        assert stage in STAGES and mode in MODES and scope in CODE['SCOPES']
        n = header['runtime'].split('.')[0]
        assert header['runtime'] == RUNTIME[n] and header['engine'] == CODE['ENGINE'][n]
        assert (header['head'], header['tree']) == identifiers[stage, n]
        assert path.stem == '-'.join(map(str, [stage, n, scope, mode, trial]))
        assert trial == 1 or (scope == 'async' and 1 <= trial <= 6)
        if scope == 'async':
            assert n == '11' and stage == 'combined'
        else:
            assert mode == ('off' if n == '10' else 'both')
        for role, flag in zip(('core', 'host', 'entry'), (*MODES[mode], MODES[mode][1])):
            count = header[role + '_async_flags']
            if n == '11' or count != '':
                assert (count > 0) == (flag == 'on')
        for k, v in header.items():
            if k.endswith('_sha256'):
                assert re.fullmatch('[0-9a-f]{64}', v)
        reports = header.pop('reports')
        assert all(re.fullmatch('[0-9a-f]{64}', v) for v in reports.values())
        expected = CODE['keys'](reference, stage, scope)
        assert set(reports) == {f'P4Performance.{family}-report-full.json' for family, _, _ in expected}
        rows = {keys(r):summarize(header, r) for r in records}
        assert len(rows) == len(records) == header['count'] and rows.keys() == expected
        run = (stage, n, scope, mode, trial)
        assert run not in jobs
        jobs[run] = rows
        header['input_sha256'] = CODE['sha'](path)
        timeline.append(header)
    timeline.sort(key=lambda r:datetime.fromisoformat(r['start']))
    last = None
    for job in timeline:
        start, end = [datetime.fromisoformat(job[k]) for k in ('start', 'end')]
        assert start.tzinfo and start < end and (not last or start >= last)
        last = end
    return jobs, timeline


def historical_check(jobs, history):
    # Ensure the original P7/P12 records survive the new extraction unchanged.
    for stage in ('pre', 'post'):
        standard = [r for r in csvdata(history / 'default.csv') if r['stage'] == stage and r['trial'] == 'standard']
        for scope, old in [('full', csvdata(history / (stage + '-warm.csv'))), ('default', standard)]:
            current = jobs[stage, '10', scope, 'off', 1]
            assert len(old) == len(current)
            for row in old:
                result = current[keys(row)]
                assert signature(result) == signature(row)
                for k in ('retained_n', 'mean_ns', 'B_op', 'median_ns', 'cv_pct'):
                    assert abs(float(row[k]) - float(result[k])) < 0.0001, (stage, scope, keys(row), k)


def require_complete(jobs, timeline):
    expected = set()
    for stage in STAGES:
        for n, mode in [('10', 'off'), ('11', 'both')]:
            for scope in ['full', 'default']:
                expected.add((stage, n, scope, mode, 1))
            for row in jobs[stage, n, 'default', mode, 1].values():
                if row['low_n_or_high_cv']:
                    name = 'flat' if row['family'] == 'FlatBench' else 'borrowed'
                    expected.add((stage, n, name, mode, 1))
    expected.update(('combined', '11', 'async', m, i) for m in MODES for i in range(1, 7))
    expected.add(('pre', '11', 'mixed', 'both', 1))
    assert expected == jobs.keys(), expected ^ jobs.keys()
    ordered = [(r['trial'], r['mode']) for r in timeline if r['scope'] == 'async']
    assert ordered == [(i, m) for i, order in enumerate(ORDER, 1) for m in order]
    for n in RUNTIME:
        assert len({r['engine_sha256'] for r in timeline if r['runtime'] == RUNTIME[n]}) == 1
    for mode in MODES:
        subset = [r for r in timeline if r['scope'] == 'async' and r['mode'] == mode]
        for k in ['parent_host_sha256', 'core_async_flags', 'host_async_flags', 'entry_async_flags']:
            assert len({r[k] for r in subset}) == 1, (mode, k)


def comparison(jobs):
    for n, mode in [('10', 'off'), ('11', 'both')]:
        for scope in ('full', 'default'):
            study = {stage:jobs[stage, n, scope, mode, 1] for stage in STAGES}
            for idx in sorted(study['combined']):
                current = study['combined'][idx]
                matched = all(idx in items and signature(items[idx]) == signature(current) for items in study.values())
                bcl_check = n == '10' and idx[1] == 'NativeRead' and idx[0] in {
                    'BorrowedFlatBench', 'BorrowedNestedBench', 'StringFlatBench', 'StringNestedBench', 'ScalarRootBench'}
                if idx[0] == 'WideAttributeBench':
                    reason = 'combined only'
                elif idx[:2] == ('NamespaceTokenBench', 'PublicSequenceRead'):
                    reason = 'benchmark callback removed in #591'
                elif n == '11' and idx[0] == 'MixedNamespaceBench':
                    reason = 'potential host contention during pre, see mixed.csv'
                elif bcl_check:
                    reason = 'native EOF check changed in #651'
                elif not matched:
                    reason = 'input or output changed'
                elif not current['unit']:
                    reason = 'no single wire size'
                else:
                    reason = ''
                row = dict(runtime=RUNTIME[n], scope=scope, **dict(zip(KEYS, idx)), limit=reason)
                for stage, items in study.items():
                    for metric in ('B_op', 'mean_ns', 'cv_pct', 'retained_n'):
                        row[stage + '_' + metric] = items.get(idx, {}).get(metric, '')
                for a, b in [('prior', 'pre'), ('pre', 'post'), ('post', 'combined'), ('prior', 'combined')]:
                    first, last = study[a].get(idx), study[b].get(idx)
                    title = a + '_to_' + b
                    applicable = first and last and first['unit'] and signature(first) == signature(last)
                    if reason.startswith('benchmark') and a in ('prior', 'pre') and b in ('post', 'combined'):
                        applicable = False
                    if bcl_check and b == 'combined':
                        applicable = False
                    affected = reason.startswith('potential') and 'pre' in (a, b)
                    row[title + '_B_change'] = (last['B_op'] - first['B_op']) if applicable else ''
                    row[title + '_mean_pct'] = round(100 * (last['mean_ns'] / first['mean_ns'] - 1), 4) if applicable and not affected else ''
                    row[title + '_both_pass_n_cv'] = (not (first['low_n_or_high_cv'] or last['low_n_or_high_cv'])) if applicable else ''
                yield row


def paired(jobs):
    for idx in sorted(jobs['combined', '11', 'async', 'off', 1]):
        runs = {mode:[jobs['combined', '11', 'async', mode, trial][idx] for trial in range(1, 7)] for mode in MODES}
        assert len({signature(r) for batch in runs.values() for r in batch}) == 1
        assert signature(runs['both'][0]) == signature(jobs['combined', '11', 'full', 'both', 1][idx])
        row = dict(zip(KEYS, idx))
        for mode, trial in runs.items():
            for field in ('B_op', 'mean_ns', 'median_ns', 'cv_pct', 'warmup_movement_pct', 'actual_movement_pct',
                          'actual_last4_ns', 'gen0_1k', 'gen1_1k', 'gen2_1k'):
                observations = [r[field] for r in trial]
                row[mode + '_' + field] = round(median(observations), 5)
                if field in ('B_op', 'mean_ns'):
                    row[mode + '_min_' + field] = min(observations)
                    row[mode + '_max_' + field] = max(observations)
            row[mode + '_cv_above_5'] = sum(r['low_n_or_high_cv'] for r in trial)
        for a, b in [('off', 'core'), ('core', 'both'), ('off', 'both')]:
            title = a + '_to_' + b
            changes = [after['B_op'] - before['B_op'] for before, after in zip(runs[a], runs[b])]
            row[title + '_B_change'] = median(changes)
            row[title + '_lower_B'] = sum(x < 0 for x in changes)
            for k in ('mean_ns', 'actual_last4_ns'):
                changes = [(after[k] / before[k] - 1) * 100 for before, after in zip(runs[a], runs[b])]
                row[title + '_' + k + '_pct'] = round(median(changes), 5)
                row[title + '_lower_' + k] = sum(x < 0 for x in changes)
        yield row


def publish(path, rows, create):
    output = io.StringIO()
    table = csv.DictWriter(output, rows[0], lineterminator='\n')
    table.writeheader()
    table.writerows(rows)
    data = output.getvalue().encode()
    if create:
        with path.open('xb') as f:
            f.write(data)
    assert path.read_bytes() == data
    print('PASS', path.name, len(rows))


def tables(jobs, timeline, root, create):
    require_complete(jobs, timeline)
    publish(root / 'runs.csv', timeline, create)
    for name, selected in [('full', ['full']), ('default', ['default', 'flat', 'borrowed']), ('async', ['async'])]:
        rows = [r for job in sorted(jobs) if job[2] in selected for r in jobs[job].values()]
        publish(root / (name + '.csv'), rows, create)
    first = jobs['pre', '11', 'full', 'both', 1]
    repeat = jobs['pre', '11', 'mixed', 'both', 1]
    assert all(signature(first[k]) == signature(repeat[k]) for k in repeat)
    publish(root / 'mixed.csv', [row for k in repeat for row in (first[k], repeat[k])], create)
    publish(root / 'history.csv', list(comparison(jobs)), create)
    publish(root / 'async-pairs.csv', list(paired(jobs)), create)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--create', action='store_true')
    parser.add_argument('--history', type=Path, default=HISTORY)
    args = parser.parse_args()
    product = tuple((HERE / 'product.txt').read_text().splitlines())
    assert len(product) == 2 and all(re.fullmatch('[0-9a-f]{40}', value) for value in product)
    jobs, timeline = load(HERE / 'data', args.history, product)
    historical_check(jobs, args.history)
    tables(jobs, timeline, HERE, args.create)
