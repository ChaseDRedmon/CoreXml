"""Collect the independent part, order and lexical controls, or replay the compact records."""
import argparse
from collections import Counter, defaultdict
import csv
import hashlib
import io
import json
import math
from pathlib import Path
import re
from statistics import median
import subprocess

HERE = Path(__file__).resolve().parent
VERSIONS = {'11': '11.0.1', '10': '10.0.8'}
LIMITS = {'finite': 16_777_216, 'control': 2**63 - 1}
CASES = {'parts': ('xua', 'iti55', 'iti38', 'iti39'), 'numbers': ('order-256', 'integers', 'decimals')}
SEQUENCE = [('finite', ''), ('control', ''), ('control', '-2'), ('finite', '-2')]
CORE = 'System.Text.Xml'
ADAPTER = CORE + '.CoreWCF'
FIXTURES = {'parts': CORE + '.Healthcare.Contracts', 'numbers': CORE + '.IntegrationBenchmarks'}


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def publish(path, data, create):
    if create:
        with path.open('xb') as f:
            f.write(data)
    assert path.read_bytes() == data
    print('PASS', path.name, sha(path))


def table(rows):
    result = io.StringIO()
    writer = csv.DictWriter(result, rows[0], lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)
    return result.getvalue().encode()


def collect_trace(folder, tag):
    lines = (folder / (tag + '.counts')).read_text().split()
    assert lines[:1] == ['Total'] and lines[2:6] == ['lost', '0', 'Allocation', 'ticks']
    prefix = 'System.Text.Xml.CoreWCF.XmlDictionaryCoreXmlReader.'
    count = 0
    buckets = Counter()
    examples = {}
    with (folder / (tag + '.ndjson')).open() as f:
        for line in f:
            row = json.loads(line)
            count += 1
            calls = row['calls']
            for method in ('CheckNode', 'get_Value', 'ReadElementContentAsInt', 'ReadElementContentAsDecimal'):
                member = prefix + method + '('
                if not any(c.startswith(member) for c in calls):
                    continue
                source = 'decoded' if any('XmlBufferReader.GetString(' in c for c in calls) else 'other'
                k = ' '.join([method, source, row['TypeName']])
                buckets[k] += 1
                examples.setdefault(k, calls[:1 + next(i for i,c in enumerate(calls) if c.startswith(member))])
    assert count == int(lines[6]) > 0
    return dict(trace=sha(folder / (tag + '.nettrace')), parsed=sha(folder / (tag + '.ndjson')),
                events=int(lines[1]), ticks=count, lost=0, buckets=dict(buckets), examples=examples)


def collect(study, folder):
    subprocess.run(['sha256sum', '-c', '--quiet', 'manifest'], cwd=folder, check=True)
    data = dict(manifest=sha(folder / 'manifest'), sessions=[], traces={}, assemblies={}, inputs={})
    for n in VERSIONS:
        host = folder / ('net' + n)
        subprocess.run(['sha256sum', '-c', '--quiet', 'inputs'], cwd=host, check=True)
        subprocess.run(['sha256sum', '-c', '--quiet', '../assemblies'], cwd=host / 'bin-release', check=True)
        data['inputs'][n] = {f:sha(host / f) for f in ('Program.cs', 'Probe.csproj')}
        hashes = {Path(f).stem:digest for digest, f in
                  (line.split() for line in (host / 'assemblies').read_text().splitlines())}
        data['assemblies'][n] = {k:hashes[k] for k in (ADAPTER + '.Tests', 'CoreWCF.Primitives', CORE, ADAPTER, FIXTURES[study])}
        for mode, suffix in SEQUENCE:
            key = f'{n}-{mode}{suffix}'
            log = folder / (key + '.log')
            payload = (folder / (key + '.csv')).read_bytes()
            headers = log.read_text().splitlines()[:3]
            assert log.read_bytes() == ('\n'.join(headers) + '\n').encode() + payload
            data['sessions'].append(dict(key=key, headers=headers, raw=payload.decode(), sha256=sha(log)))
            if n == '11' and not suffix:
                trace = 'trace-' + key
                traced = (folder / (trace + '.log')).read_text().splitlines()
                assert all(line in traced for line in headers)
                end = 10 if study == 'parts' else 8
                traced_rows = list(csv.reader(line for line in traced if line.startswith('11.0.1,')))
                plain_rows = list(csv.reader(io.StringIO(payload.decode())))
                identities = [row[:end] for row in traced_rows]
                assert len(identities) == len(CASES[study])*3 and identities == [row[:end] for row in plain_rows]
                data['traces'][mode] = dict(collect_trace(folder, trace), identities=identities)
    return data


def check(inputs, baseline, latest, *, revision='02046109f77eaaf30b9e75ef3a0eb7e10e6c42af'):
    summaries = []
    traces = []
    payloads = {}
    samples = defaultdict(list)
    base = json.loads((baseline / 'receipts.json').read_text())
    patch = json.loads((latest / 'receipts.json').read_text())
    assert base['product'] == 'fc8ac49ef908607ea04024d0a2dcb13aba44cc1f'
    assert patch['product'] == revision
    for study in CASES:
        for side, revision in [('base', base), ('patch', patch)]:
            record = inputs[study + '-' + side]
            assert len(record['sessions']) == 8 and set(record['traces']) == set(LIMITS)
            for n in VERSIONS:
                assert record['inputs'][n] == {f:sha(HERE / study / f) for f in ('Program.cs', 'Probe.csproj')}
                for project in (CORE, ADAPTER, 'CoreWCF.Primitives', FIXTURES[study]):
                    target = revision if project == ADAPTER else base
                    expected = target['hosts']['fixed' + n]['assemblies'][project]
                    assert record['assemblies'][n][project] == expected
            for index, session in enumerate(record['sessions']):
                n = list(VERSIONS)[index // 4]
                mode, suffix = SEQUENCE[index % 4]
                assert session['key'] == f'{n}-{mode}{suffix}'
                text = '\n'.join(session['headers']) + '\n' + session['raw']
                assert hashlib.sha256(text.encode()).hexdigest() == session['sha256']
                loaded = {name:d.lower() for name,d in (x.split() for x in session['headers'])}
                assert set(loaded) == {CORE, ADAPTER, FIXTURES[study]}
                assert all(record['assemblies'][n][key] == value for key,value in loaded.items())
                rows = list(csv.reader(io.StringIO(session['raw'])))
                assert len(rows) == 3*len(CASES[study])
                for i, row in enumerate(rows):
                    version, arm, case, limit, size, digest = row[:6]
                    assert (version, arm, case) == (VERSIONS[n], mode, CASES[study][i//3])
                    assert int(limit) == LIMITS[mode] and int(size) > 0 and re.fullmatch('[0-9A-F]{64}', digest)
                    if study == 'parts':
                        assert len(row) == 14 and int(row[6]) > 0 and int(row[7]) > 0
                        assert 0 < float(row[10]) <= float(row[11])
                        pos = 8
                    else:
                        assert len(row) == 10
                        pos = 6
                    assert payloads.setdefault(case, row[4:pos]) == row[4:pos]
                    assert int(row[pos]) == i%3 and int(row[pos+1]) == (4096 if study == 'parts' else 1024)
                    b, us = map(float, row[-2:])
                    assert 0 < b < math.inf and 0 < us < math.inf
                    samples[n,case,side,arm].append((b,us))
            for mode, trace in record['traces'].items():
                untraced = next(s for s in record['sessions'] if s['key'] == '11-' + mode)
                end = 10 if study == 'parts' else 8
                assert trace['identities'] == [r[:end] for r in csv.reader(io.StringIO(untraced['raw']))]
                assert trace['events'] >= trace['ticks'] > 0 and trace['lost'] == 0
                assert set(trace['examples']) == set(trace['buckets'])
                for key, value in trace['buckets'].items():
                    assert 0 < value <= trace['ticks']
                    method, bucket, kind = key.split(' ',2)
                    example = trace['examples'][key]
                    assert example[-1].startswith(ADAPTER + '.XmlDictionaryCoreXmlReader.' + method + '(')
                    assert any('XmlBufferReader.GetString(' in f for f in example) == (bucket == 'decoded')
                    traces.append(dict(study=study, adapter=side, quota=mode, total_ticks=trace['ticks'],
                                       method=method, source=bucket, type=kind, samples=value))
    for n in VERSIONS:
        for case, facts in payloads.items():
            out = dict(runtime=VERSIONS[n], case=case, input_bytes=facts[0], sha256=facts[1],
                       attributes=facts[2] if len(facts)>2 else '', utf16_units=facts[3] if len(facts)>2 else '')
            for side in ('base', 'patch'):
                for mode in LIMITS:
                    values = samples[n,case,side,mode]
                    assert len(values) == 6
                    memory, time = zip(*values)
                    field = side + '_' + mode
                    out[field + '_bytes'] = median(memory)
                    out[field + '_min'] = min(memory)
                    out[field + '_max'] = max(memory)
                    out[field + '_us'] = round(median(time), 4)
                out[side+'_quota_cost'] = out[side+'_finite_bytes'] - out[side+'_control_bytes']
            out['bytes_saved'] = out['base_finite_bytes'] - out['patch_finite_bytes']
            summaries.append(out)
    assert len(summaries)==14 and len(samples)==56
    return summaries, traces


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--capture', nargs=4, type=Path, metavar=('PARTS_BASE','PARTS_PATCH','NUMBERS_BASE','NUMBERS_PATCH'))
    parser.add_argument('--create', action='store_true')
    parser.add_argument('--baseline', type=Path, default=HERE.parents[1] / 'pipelines')
    args = parser.parse_args()
    path = HERE / 'observations.json'
    if args.capture:
        observations = {key:collect(key.split('-')[0], folder) for key, folder in
                        zip(('parts-base','parts-patch','numbers-base','numbers-patch'),args.capture,strict=True)}
        check(observations, args.baseline, HERE.parent)
        publish(path,(json.dumps(observations,indent=2)+'\n').encode(),args.create)
    summary, traces = check(json.loads(path.read_text()), args.baseline, HERE.parent)
    publish(HERE / 'summary.csv', table(summary), args.create)
    publish(HERE / 'trace.csv', table(traces), args.create)
