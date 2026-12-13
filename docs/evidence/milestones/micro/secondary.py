"""Capture first-call and fixed-count probes, then validate and summarize their compact records."""
import argparse
from collections import Counter
import csv
import io
import json
import math
from pathlib import Path
import re
import runpy
from statistics import mean, median, stdev

HERE = Path(__file__).resolve().parent
CODE = runpy.run_path(str(HERE / 'capture.py'))
HOST, CORE, sha = CODE['HOST'], CODE['CORE'], CODE['sha']
HISTORY = HERE.parents[1] / 'p7-p12'
PROBES = {'cold-flat': 40, 'cold-nested': 48, 'nested-retention': 24, 'token-peak-memory': 12}
ROUTES = {name + '-' + mode for name in ('native', 'reflection', 'metadata', 'default')
          for mode in ('read', 'write')}
FIELDS = ('commit', 'profile', 'route', 'round', 'items', 'wire_bytes', 'wire_sha256', 'event_sha256',
          'elapsed_ms', 'allocated_B', 'operations', 'retained_objects', 'retained_slots',
          'estimated_managed_delta_B', 'committed_before_B', 'committed_after_B', 'process_peak_rss_KiB',
          'loaded_host_sha256', 'loaded_core_sha256', 'stdout_sha256')


def document(path):
    return json.loads(path.read_text())


def process(root, header, folder, n):
    base = root / folder
    info, run = document(base / 'complete.json'), document(base / 'run.json')
    assert info['head'] == run['head'] == header['head']
    assert info.get('samples', len(info.get('observations', []))) == n
    assert run['tree'] == header['tree'] and run['clean']
    assert run['affinity'] == [2] and run['sdk'] == '11.0.101'
    tfm = 'net' + header['runtime'].split('.')[0] + '.0'
    assert run.get('targetFramework', 'net10.0') == tfm
    peak = folder == 'token-peak-memory'
    pins = run['buildAndSourcePins' if peak else 'buildPins']
    pinned = {Path(k).name: v.lower() for k, v in pins.items()}
    assert all(header[name] == pinned[name + '.dll'] for name in (HOST, CORE))
    listing = sorted(base.glob('*/stdout.json'))
    assert len(listing) == n
    identities = set()
    for file in listing:
        s = document(file)
        assert s['Framework'] == '.NET ' + header['runtime'] and s['Valid'] and not s['ServerGC']
        identities.add(s['ProcessId'])
        assert s['Profile'] == run['profile'] and s['Architecture'] == 'X64'
        loaded = {x['Name']: x for x in s['AssembliesAfterOperation']}
        assert HOST in loaded and (s['Route'].startswith('native') or CORE in loaded)
        endpoints = document(file.parent / 'assembly-endpoint-pins.json') if peak else {}
        for name in {CORE, HOST} & set(loaded):
            item = loaded[name]
            assert (item.get('Sha256') or endpoints[name]).lower() == header[name]
            assert Path(item['Path']).parent.name == tfm
        row = dict.fromkeys(FIELDS, '')
        row.update(commit=header['head'], profile=s['Profile'], route=s['Route'], round=int(file.parent.name[:3]),
                   items=s.get('Items', ''), wire_bytes=s['WireBytes'],
                   wire_sha256=s.get('WireSha256', s.get('ExpectedWireSha256')),
                   event_sha256=s.get('ExpectedEventSha256', ''), loaded_host_sha256=header[HOST],
                   loaded_core_sha256=header[CORE] if CORE in loaded else '', stdout_sha256=sha(file))
        if peak:
            child = document(file.parent / 'process.json')
            assert not child['timedOut'] and not child['exit'] and child['pid'] == s['ProcessId']
            assert s['Eof'] and s['BorrowedReadOnly']
            assert sha(base / f"{s['Items']}.xml") == row['wire_sha256'].lower()
            fixture = run['fixtures'][str(s['Items'])]
            assert fixture[:2] == [s['WireBytes'], s['Events']]
            assert fixture[2:4] == [row[k].lower() for k in ('wire_sha256', 'event_sha256')]
            row['process_peak_rss_KiB'] = child['peakRssKiB']
        else:
            if folder == 'cold-nested':
                size, digest = run['fixtures'][str(s['Items'])]
            else:
                size, digest = run['wireBytes'], run['wireSha256']
            assert size == row['wire_bytes'] and digest.lower() == row['wire_sha256'].lower()
            if folder.startswith('cold-'):
                row['elapsed_ms'] = round(s['ElapsedTicks'] * 1e3 / s['StopwatchFrequency'], 6)
                row['allocated_B'] = s['CallingThreadAllocatedBytes']
            else:
                assert run['operations'] == s['Operations'] and run['warmups'] == s['Warmups']
                row.update(operations=s['Operations'], retained_objects=sum(s['Alive']),
                           retained_slots=' '.join(f'{k}={v}' for k, v in zip(s['Slots'], s['Alive'], strict=True)),
                           estimated_managed_delta_B=s['EstimatedManagedDeltaBytes'],
                           committed_before_B=s['Baseline']['TotalCommittedBytes'],
                           committed_after_B=s['After']['TotalCommittedBytes'])
        yield row
    assert len(identities) == n


def labels():
    yield from ('equivalent-string', 'tokens')
    for i in range(1, 4):
        yield from (f'write-cost-{i}', f'generated-write-cost-{i}')
        for size in ('tiny', 'medium', 'large'):
            for op in ('native-read', 'public-read', 'native-write', 'public-write'):
                yield f'tc-{i}-{size}-{op}'


def batches(root, header, label):
    path = root / (label + '.log')
    r = document(path)
    assert r['Framework'] == '.NET ' + header['runtime'] and not r['VerifyOnly'] and not r['ServerGC']
    assert r.get('LogicalProcessors', r.get('ProcessorCount')) == 1
    if label not in ('tokens', 'equivalent-string'):
        assert r['TargetBatchMs'] == 250
    if 'Cases' in r:
        fixtures = r['Cases']
    elif 'Fixtures' in r:
        fixtures = r['Fixtures']
    elif 'Fixture' in r:
        fixtures = [dict(r['Fixture'], Operations=[dict(r, Name=r['Operation'])])]
    else:
        fixtures = [dict(r, Name='flat')]
    used = 0
    for fixture in fixtures:
        for op in fixture['Operations']:
            samples = [t for t in r['Trials'] if t['Operation'] == op['Name']
                       and t.get('Case', fixture['Name']) == fixture['Name']]
            used += len(samples)
            assert [t['Round'] for t in samples] == list(range(r.get('Rounds', r.get('MeasuredBatchCount'))))
            # The equivalent-string probe records per-operation values directly.
            if 'Ns' in samples[0]:
                fields = ['Iterations', 'Ns', 'Bytes']
            else:
                fields = ['Count', 'Ticks', 'AllocatedBytes', 'Gen0', 'Gen1', 'Gen2']
            yield dict(commit=header['head'], profile=r['Profile'], run=label, fixture=fixture['Name'],
                       operation=op['Name'], route=op.get('ActualRoute', ''), wire_sha256=fixture['WireSha256'],
                       wire_bytes=fixture.get('WireBytes', fixture.get('WireUtf8Bytes')),
                       event_sha256=fixture.get('EventSha256', ''), below_target=op.get('MeasuredBatchesBelowTarget', ''),
                       frequency=r['Frequency'], ns=op['MedianNs'], allocated=op['MedianBytes'],
                       input_sha256=sha(path), samples=[[t[k] for k in fields] for t in samples])
    assert used == len(r['Trials'])


def capture(root, dest, stage, n):
    head, tree = (root / 'revision.txt').read_text().split()[:2]
    assemblies = {Path(name).stem: digest for digest, name in
                  (line.split() for line in (root / 'assemblies.sha256').read_text().splitlines())
                  if '/System.Text.Xml.Benchmarks/bin/' in name}
    header = dict(stage=stage, runtime=CODE['RUNTIME'][n], head=head, tree=tree,
                  **{name: assemblies[name] for name in (CORE, HOST)})
    for name in [*PROBES, *labels()]:
        CODE['timing'](root / 'status', name)
    fresh = [row for folder, count in PROBES.items() for row in process(root, header, folder, count)]
    loops = [row for label in labels() for row in batches(root, header, label)]
    assert len(fresh) == 124 and len(loops) == 78
    with (dest / f'{stage}-{n}-secondary.json').open('x') as file:
        json.dump(dict(header=header, fresh=fresh, loops=loops), file, separators=(',', ':'))
        file.write('\n')


def summarize(r):
    samples = r['samples']
    count, = {s[0] for s in samples}
    direct = r['run'] == 'equivalent-string'
    n = 6 if direct or r['run'] == 'tokens' else 15 if r['run'].startswith('tc-') else 16
    assert count > 0 and len(samples) == n
    assert all(len(s) == (3 if direct else 6) and min(s) >= 0 for s in samples)
    if direct:
        times = [s[1] for s in samples]
        alloc = [s[2] for s in samples]
    else:
        times = [s[1] / r['frequency'] * 1e9 / count for s in samples]
        alloc = [s[2] / count for s in samples]
    if n != 6:
        assert r['below_target'] == sum(s[1] * 1000.0 / r['frequency'] < 250 for s in samples)
    assert min(times) > 0 and math.isclose(median(times), r['ns'])
    assert math.isclose(median(alloc), r['allocated'])
    row = {k: r[k] for k in ['commit', 'profile', 'run', 'fixture', 'operation', 'route',
                             'wire_sha256', 'wire_bytes', 'event_sha256']}
    row.update(iterations=count, batches=n, below_target=r['below_target'],
               median_ns=round(median(times), 5), min_ns=round(min(times), 5), max_ns=round(max(times), 5),
               cv_pct=round(100 * stdev(times) / mean(times), 4),
               median_B_op=round(median(alloc), 4), min_B_op=round(min(alloc), 4), max_B_op=round(max(alloc), 4))
    for g in range(3):
        row[f'gen{g}_1k'] = '' if direct else round(1000 * sum(s[3 + g] for s in samples) / (n * count), 5)
    row['input_sha256'] = r['input_sha256']
    return row


def receipt(r, header):
    assert r['commit'] == header['head']
    assert r['wire_bytes'] > 0
    for key, value in r.items():
        if key.endswith('_sha256') and (value or key not in ('event_sha256', 'loaded_core_sha256')):
            assert re.fullmatch('[a-fA-F0-9]{64}', value), key
    return r['wire_bytes'], r['wire_sha256'], r['event_sha256']


def validate(data, full):
    h, fresh, loops = data['header'], data['fresh'], data['loops']
    assert (h['head'], h['tree'], h[HOST]) == (full['head'], full['tree'], full['parent_host_sha256'])
    assert (h['stage'], h['runtime']) == (full['stage'], full['runtime'])
    assert full['scope'] == 'full' and full['trial'] == 1
    assert len(loops) == 78 and len(fresh) == 124
    fixtures = {}
    remaining = set()
    for kind, size, names, repeats in [
        ('flat-first-operation', '', ROUTES, 5), ('nested-first-operation', 10, ROUTES, 3),
        ('nested-first-operation', 256, ROUTES, 3), ('nested-post-full-gc', 32768, ROUTES, 3),
        ('incremental-token-read', 40000, ['public', 'native'], 3),
        ('incremental-token-read', 100000, ['public', 'native'], 3)
    ]:
        remaining.update(('process-fresh-' + kind + '-v1', size, route, i)
                         for route in names for i in range(1, repeats + 1))
    for r in fresh:
        k = (r['profile'], r['items'], r['route'], r['round'])
        remaining.remove(k)
        assert tuple(r) == FIELDS
        assert r['loaded_host_sha256'] == h[HOST]
        if r['loaded_core_sha256']:
            assert r['loaded_core_sha256'] == h[CORE]
        else:
            assert r['route'].startswith('native')
        if 'first-operation' in r['profile']:
            assert r['elapsed_ms'] > 0 and r['allocated_B'] >= 0
        elif 'post-full-gc' in r['profile']:
            slots = dict(t.split('=') for t in r['retained_slots'].split())
            read = r['route'].endswith('read')
            expected = {'root', 'firstItem', 'lastItem', 'firstCode', 'lastCode'} if read else {'bytes'}
            assert slots.keys() == expected and r['operations'] == 20
            assert r['retained_objects'] == sum(map(int, slots.values()))
        else:
            assert r['process_peak_rss_KiB'] > 0 and r['event_sha256']
        fixtures[k] = receipt(r, h)
    assert not remaining
    assert {r['run'] for r in loops} == set(labels())
    for r in loops:
        k = tuple(r[x] for x in ('profile', 'run', 'fixture', 'operation', 'route'))
        assert k not in fixtures
        fixtures[k] = receipt(r, h)
    return fixtures, fresh, [summarize(r) for r in loops]


def compare(history, stage, label, rows):
    with (history / f'{stage}-{label}.csv').open(newline='') as f:
        prior = list(csv.DictReader(f))
    assert len(prior) == len(rows)
    for old, new in zip(prior, rows, strict=True):
        assert old == {k: str(new[k]) for k in old}, (old, new)


def publish(path, rows, create):
    stream = io.StringIO()
    writer = csv.DictWriter(stream, fieldnames=list(rows[0]), lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)
    content = stream.getvalue().encode()
    if create:
        with path.open('xb') as f:
            f.write(content)
    assert path.read_bytes() == content
    print('PASS', path.name, len(rows), sha(path))


def verify(root, history, create):
    reference = None
    outputs = {'fresh': [], 'loops': []}
    for stage in CODE['STAGES']:
        for n, runtime in CODE['RUNTIME'].items():
            data = root / 'data'
            mode = 'off' if n == '10' else 'both'
            with (data / f'{stage}-{n}-full-{mode}-1.jsonl').open() as f:
                header = json.loads(f.readline())
            assert header['stage'] == stage and header['runtime'] == runtime
            payload = document(data / f'{stage}-{n}-secondary.json')
            signature, fresh, loops = validate(payload, header)
            if reference is None:
                reference = signature
            assert reference == signature, (stage, n)
            for kind, rows in [('fresh', fresh), ('loops', loops)]:
                if n == '10' and stage in ['pre', 'post']:
                    compare(history, stage, kind, rows)
                outputs[kind].extend(dict(stage=stage, runtime=runtime, **r) for r in rows)
    for kind, rows in outputs.items():
        publish(root / (kind + '.csv'), rows, create)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    subs = parser.add_subparsers(dest='action', required=True)
    extract = subs.add_parser('capture')
    extract.add_argument('source', type=Path)
    extract.add_argument('stage', choices=CODE['STAGES'])
    extract.add_argument('framework', choices=CODE['RUNTIME'])
    extract.add_argument('--dest', type=Path, default=HERE / 'data')
    check = subs.add_parser('verify')
    check.add_argument('--history', type=Path, default=HISTORY)
    check.add_argument('--create', action='store_true')
    args = parser.parse_args()
    if args.action == 'capture':
        capture(args.source, args.dest, args.stage, args.framework)
    else:
        verify(HERE, args.history, args.create)
