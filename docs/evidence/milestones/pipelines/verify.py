"""Check the E2E receipts. Recompute all published pipeline statistics from individual suite trials."""
import argparse
import csv
from collections import Counter, defaultdict
from datetime import datetime
import hashlib
import io
import json
from math import isfinite
from pathlib import Path
from statistics import geometric_mean, median

HERE = Path(__file__).resolve().parent
HISTORY = HERE.parents[1] / 'p7-p12'
INPUTS = {'e2e-runs.csv': 'b70c79192ae8a5a3d573ee6c44ea62fadb28593c3c1c3ceb604eb92b507449b7',
          'e2e-medians.csv': 'd9f6eb6f2c632365eb7a5e8132e59a48f4348643bc92fb6c1f1650750e024183'}
VERSIONS = {'10': '.NET 10.0.8', '11': '.NET 11.0.1'}
CONFIG = {'fixed10': ('fixed', '10', 'off'), 'fixed11': ('fixed', '11', 'both'),
          'current10': ('current', '10', 'off'), 'current11': ('current', '11', 'both'),
          'core11': ('current', '11', 'core'), 'off11': ('current', '11', 'off')}
SUITES = {'healthcare': 69, 'aspnetcore': 30, 'corewcf': 15}
OPERATIONS = {'aspnetcore': 10, 'corewcf': 5, 'tefca-aspnetcore': 5, 'tefca-corewcf': 4,
              'cq-aspnetcore': 4, 'cq-corewcf': 3, 'fhir-aspnetcore': 6, 'fhir-httpclient': 1}
KEY = ['suite', 'workload', 'operation', 'concurrency', 'mode']
METRICS = ['requests_per_second', 'managed_b_per_req', 'p50_ms', 'p95_ms', 'p99_ms', 'ttfb_p50_ms',
           'mean_ms', 'mib_per_second', 'gen0_per_1k', 'gen1_per_1k', 'gen2_per_1k', 'peak_rss_kib']
MODES = ['native', 'stx-reflection', 'stx-sourcegen']
HASHES = {'p9': '3813ef9', 'prior': 'f41d716', 'pre': 'f11b2b4', 'post': '87a34ba'}
POST = 'df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf'
CORE = 'System.Text.Xml'
HOST = CORE + '.IntegrationBenchmarks'
ADAPTERS = {CORE + '.AspNetCore', CORE + '.CoreWCF', 'System.Net.Http.Xml'}
SERVICE = {'CoreWCF.Http', 'CoreWCF.Primitives', 'System.ServiceModel.Http', 'System.ServiceModel.Primitives'}
BRIDGE = {CORE + '.Json', CORE + '.Json.AspNetCore'}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def encode(rows):
    content = io.StringIO()
    writer = csv.DictWriter(content, rows[0], lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)
    return content.getvalue().encode()


def key(row):
    return tuple(row[k] for k in KEY)


def validate(r):
    assert r['mode'] in MODES and r['os'] == 'CachyOS' and r['concurrency'] in ('1', '4')
    assert int(r['requests']) > 0 and int(r['request_bytes']) >= 0
    client = r['suite'] == 'fhir-httpclient'
    for col in ('response_bytes', 'mib_per_second', 'ttfb_p50_ms'):
        assert (r[col] == '') == client, (col, r)
    if not client:
        assert int(r['response_bytes']) >= 0 and float(r['mib_per_second']) > 0
    for col in METRICS + ['elapsed_s']:
        if r[col] == '':
            assert client and col in ('ttfb_p50_ms', 'mib_per_second')
            continue
        v = float(r[col])
        assert v >= 0 and isfinite(v), (col, r)
    assert float(r['elapsed_s']) > 0
    assert float(r['requests_per_second']) > 0 and float(r['managed_b_per_req']) > 0
    assert float(r['p50_ms']) <= float(r['p95_ms']) <= float(r['p99_ms'])


def aggregate(trials, count):
    assert len(trials) == 114 * count
    groups = defaultdict(list)
    for r in trials:
        validate(r)
        groups[key(r)].append(r)
    assert len(groups) == 114
    for mode in MODES:
        assert Counter(k[0] for k in groups if k[-1] == mode) == OPERATIONS
    out = {}
    for k in sorted(groups):
        rows = groups[k]
        assert sorted(int(r['repeat']) for r in rows) == list(range(1, count + 1))
        summary = {}
        for column in ['stage', 'commit', 'runtime', *KEY, 'request_bytes', 'response_bytes', 'requests']:
            value, = {r[column] for r in rows}
            summary[column] = value
        summary['repeats'] = count
        for col in METRICS:
            values = [float(r[col]) for r in rows if r[col]]
            assert not values or len(values) == count
            if not values or col == 'peak_rss_kib' and not any(values):
                summary[col] = ''
            else:
                v = median(values)
                summary[col] = int(v) if v.is_integer() else v
                if col == 'peak_rss_kib':
                    assert min(values) > 0
        for col in METRICS[:2]:
            values = [float(r[col]) for r in rows]
            summary[col + '_min'] = min(values)
            summary[col + '_max'] = max(values)
        out[k] = summary
    for k, row in out.items():
        native = out[k[:-1] + ('native',)]
        for col in METRICS[:2]:
            row[col + '_vs_native'] = round(row[col] / native[col], 5)
    return out


def earlier(history):
    for file, hash_value in INPUTS.items():
        assert digest((history / file).read_bytes()) == hash_value
    previous = read(history / 'e2e-runs.csv')
    assert len(previous) == 2052
    for suite in SUITES:
        rows = read(history.parent / f'p9-{suite}-e2e-summary.csv')
        assert len(rows) == SUITES[suite]
        for r in rows:
            if r['suite'] == 'fhir-httpclient':
                # This historical benchmark used placeholders, including response size.
                for col in ('response_bytes', 'mib_per_second', 'ttfb_p50_ms'):
                    r[col] = ''
            previous.append(dict(stage='p9', repeat='1', **r))
    reference = read(history / 'e2e-medians.csv')
    assert len(reference) == 798
    result = {}
    for n, version in VERSIONS.items():
        for stage, prefix in HASHES.items():
            if n == '11' and stage == 'p9':
                continue
            trials = [r for r in previous if r['stage'] == stage and r['runtime'] == version]
            assert all(r['commit'] == prefix for r in trials)
            group = aggregate(trials, 1 if stage == 'p9' else 3)
            original = [r for r in reference if r['stage'] == stage and r['runtime'] == version]
            assert len(original) == len(group) and {key(r) for r in original} == set(group)
            for row in original:
                assert {k:str(v) for k, v in group[key(row)].items()} == row, row
            result[stage, n] = group
    return result


def schedule():
    for label in ('fixed10', 'fixed11', 'current10'):
        for i in (1, 2, 3):
            yield label, i
    arms = ['current11', 'core11', 'off11']
    for i in range(3):
        for label in arms[i:] + arms[:i]:
            yield label, i + 1


def configuration(h, proof, label, product, tree):
    stage, n, mode = CONFIG[label]
    source = POST if stage == 'fixed' else product
    assert h['identity'] == [product, tree, source, stage, n, mode]
    common = {CORE, HOST, CORE + '.Healthcare.Contracts'}
    extras = {CORE + '.Compression'} if stage == 'current' and n == '11' else set()
    checks = {'e2e':common | ADAPTERS | SERVICE | extras}
    if stage == 'current':
        checks['bridge'] = common | BRIDGE
    analyzer = CORE + '.SourceGeneration'
    expected = set.union(*checks.values()) - SERVICE
    projects = {row['project']:row for row in h['projects']}
    assert expected | {analyzer} == projects.keys() and len(projects) == len(h['projects'])
    flagged = set()
    for name, row in projects.items():
        assert row['host'] == 'net' + n + '.0' and row['mode'] == mode and row['stage'] == stage
        assert row['harness'] == source and row['product'] == product
        assert row['target'] == ('net10.0' if name in BRIDGE | {analyzer} else row['host'])
        if name == analyzer:
            assert name not in h['assemblies']
        else:
            assert row['sha256'] == h['assemblies'][name] and int(row['methods']) >= int(row['async_flags']) >= 0
            if int(row['async_flags']):
                flagged.add(name)
    required = {CORE} if mode in ('core','both') else set()
    if mode == 'both':
        required |= {HOST, CORE + '.AspNetCore', 'System.Net.Http.Xml'}
    optional = {CORE + '.CoreWCF', CORE + '.Healthcare.Contracts'} if mode == 'both' else set()
    assert required <= flagged <= required | optional
    assert {row['suite'] for row in proof} == set(checks)
    for suite, targets in checks.items():
        measurements = [r for r in proof if r['suite'] == suite]
        names = {r['project'] for r in measurements}
        assert len(names) == len(measurements) and targets <= names <= expected | SERVICE
        assert len({r['trace_sha256'] for r in measurements}) == 1
        for r in measurements:
            assert (r['product'], r['tree'], r['harness']) == (product, tree, source)
            assert r['sha256'] == h['assemblies'][r['project']]


def current(folder, previous, *, expected=None):
    controls = json.loads((folder / 'receipts.json').read_text())
    product, tree = controls['product'], controls['tree']
    if expected is None:
        expected = (folder.parent / 'micro/product.txt').read_text().splitlines()
    assert [product, tree] == expected
    observations = read(folder / 'trials.csv')
    modules = read(folder / 'loaded.csv')
    assert len(observations) == 2052 and sum(int(r['requests']) for r in observations) == 1_071_144
    assert {r['label'] for r in modules} == set(CONFIG)
    documents = []
    for label, repeat in schedule():
        for section in SUITES:
            documents.append((label, repeat, section))
    assert len(controls['sessions']) == len(documents) == 54
    last = None
    for (label, repeat, section), record in zip(documents, controls['sessions']):
        stage, n, mode = CONFIG[label]
        assert record['job'] == f'{label}-e2e-{n}-{repeat}-{section}'
        start, end = (datetime.fromisoformat(record[k]) for k in ('start', 'end'))
        assert start.tzinfo and start < end and (not last or last <= start)
        last = end
        subset = [r for r in observations if r['stage'] == label and r['repeat'] == str(repeat)
                  and (r['suite'] if r['suite'] in SUITES else 'healthcare') == section]
        assert len(subset) == len({key(r) for r in subset}) == SUITES[section]
        data = [{k:v for k, v in row.items() if k not in ('stage', 'repeat')} for row in subset]
        assert digest(encode(data)) == record['csv_sha256']
    headers = controls['hosts']
    assert set(headers) == set(CONFIG)
    assert len({headers[label]['source_manifest'] for label in ('current11','off11','core11')}) == 1
    assert len({tuple(h['trees'][:1]) for h in headers.values()}) == 1
    for stage in ('fixed','current'):
        assert len({tuple(headers[label]['trees']) for label in CONFIG if CONFIG[label][0] == stage}) == 1
    results = {}
    for label, (stage, n, mode) in CONFIG.items():
        configuration(headers[label], [r for r in modules if r['label'] == label], label, product, tree)
        subset = [r for r in observations if r['stage'] == label]
        assert sum(int(r['requests']) for r in subset) == 178_524
        assert all(r['commit'] == product[:7] and r['runtime'] == VERSIONS[n] for r in subset)
        assert all((int(r['peak_rss_kib']) > 0) == (r['suite'] in ('aspnetcore','corewcf')
                   and r['workload'] in ('order-1mb', 'order-10mb')) for r in subset)
        group = aggregate(subset, 3)
        baseline = previous['post', n]
        assert group.keys() == baseline.keys()
        assert all(row['requests'] == baseline[k]['requests'] for k, row in group.items())
        results[label] = group
    return results


def matched(first, second):
    assert len(first) == len(second) == 114 and first.keys() == second.keys()
    for k, row in first.items():
        other = second[k]
        assert all(row[field] == other[field] for field in ['runtime', 'request_bytes', 'response_bytes', 'requests']), (row, other)
        yield k, row, other


def history_pairs(old, fresh):
    for n in VERSIONS:
        stages = {s:g for (s, version), g in old.items() if version == n}
        stages['fixed' + n] = fresh['fixed' + n]
        for a, b in [('p9', 'fixed' + n), ('prior', 'pre'), ('pre', 'post'), ('post', 'fixed' + n),
                     ('prior', 'fixed' + n), ('pre', 'fixed' + n)]:
            if a not in stages:
                continue
            yield a, b, stages[a], stages[b]
    for a, b in [('off11', 'core11'), ('core11', 'current11'), ('off11', 'current11')]:
        yield a, b, fresh[a], fresh[b]


def deltas(old, fresh):
    for a, b, left, right in history_pairs(old, fresh):
        for k, first, last in matched(left, right):
            row = dict(runtime=first['runtime'], earlier=a, later=b, **dict(zip(KEY, k)))
            for metric in ('managed_b_per_req', 'requests_per_second', 'p95_ms', 'p99_ms', 'gen2_per_1k', 'peak_rss_kib'):
                x, y = first[metric], last[metric]
                row['old_' + metric] = x
                row['new_' + metric] = y
                row[metric + '_pct'] = round(100 * (y / x - 1), 5) if x and y != '' else ''
            row['managed_B_change'] = last['managed_b_per_req'] - first['managed_b_per_req']
            yield row


def stats(rows, before, after):
    sample = list(rows)
    assert sample
    metric = dict(earlier=before, later=after, count=len(sample))
    for field in METRICS[:2]:
        ratios = [b[field] / a[field] for a, b in sample]
        metric[field + '_ratio'] = round(geometric_mean(ratios), 7)
        metric[field + '_pct'] = round(100 * (geometric_mean(ratios) - 1), 5)
        metric[field + '_lower'] = sum(v < 1 for v in ratios)
        metric[field + '_higher'] = sum(v > 1 for v in ratios)
    return metric


def summaries(old, fresh):
    for scope, predicate in {
        'all': lambda k:True,
        'MVC': lambda k:k[0] == 'aspnetcore',
        'SOAP 1.1': lambda k:k[0] == 'corewcf',
        'healthcare': lambda k:k[0] not in ('aspnetcore', 'corewcf'),
        'SOAP 1.2': lambda k:k[0] in ('tefca-corewcf', 'cq-corewcf'),
    }.items():
        for a, b, left, right in history_pairs(old, fresh):
            for mode in MODES:
                pairs = ((r,t) for k,r,t in matched(left, right) if k[-1] == mode and predicate(k))
                yield dict(runtime=next(iter(left.values()))['runtime'], scope=scope, mode=mode, **stats(pairs, a, b))
        for label, group in fresh.items():
            for mode in MODES[1:]:
                pairs = ((group[k[:-1]+('native',)],r) for k,r in group.items() if k[-1] == mode and predicate(k))
                yield dict(runtime=next(iter(group.values()))['runtime'], scope=scope, mode=mode, **stats(pairs, 'native', label))


def publish(path, rows, create):
    data = encode(rows)
    if create:
        with path.open('xb') as f:
            f.write(data)
    assert path.read_bytes() == data
    print('PASS', path.name, len(rows))


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--history', type=Path, default=HISTORY)
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    old = earlier(args.history)
    fresh = current(HERE, old)
    publish(HERE / 'medians.csv', [row for label in CONFIG for row in fresh[label].values()], args.create)
    publish(HERE / 'comparisons.csv', list(deltas(old, fresh)), args.create)
    publish(HERE / 'summary.csv', list(summaries(old, fresh)), args.create)
