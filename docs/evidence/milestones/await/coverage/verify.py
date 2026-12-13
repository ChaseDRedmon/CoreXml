"""Replay the Task-site snapshots and match the untimed cases to the two timed comparisons."""
from collections import Counter, defaultdict
import csv
from hashlib import sha256
import io
import json
from pathlib import Path
import re
import runpy
import subprocess
import sys

HERE = Path(__file__).resolve().parent
STUDY = HERE.parent
C = runpy.run_path(str(HERE / 'collect.py'))
rows, digest = C['rows'], C['digest']
# Fixture lines (one-based) in the original 63-line benchmark preflight.
SETUPS = [28] * 3 + [29] * 3 + [30, 31, 52] + [51] * 3 + [45] * 3 + [46, 54, 54, 53, 53]
N = 256


def check_inputs(data, jobs):
    assert data['sources'] == C['files'](HERE / k for k in C['SOURCES'])
    index = {}
    for arm in C['LABELS']:
        head, = {r['head'] for name, r in jobs.items() if name.split('-')[1] == arm}

        def read(name):
            return subprocess.check_output(['git', '--no-replace-objects', 'show', head + ':' + name],
                                           cwd=HERE.parents[4])

        changes = C['instrument'](arm, read)
        assert data['rewrites'][arm] == {path: sha256(b).hexdigest() for path, b in changes.items()}
        for site, (name, line, col, receiver, argument) in enumerate(C['sites'](arm)):
            original = read(name).decode().splitlines()[line - 1]
            assert original[col - 1:].startswith(argument + ')')
            current = changes[name].decode().splitlines()[line - 1]
            assert current.count(C['PROBE']) == 1
            assert current.replace(C['PROBE'] + '(', '').replace(f', {site}).ConfigureAwait(',
                                                                  '.ConfigureAwait(') == original
            loc = (name, line, receiver)
            assert index.setdefault(site, loc) == loc
    assert index[19][:2] == ('src/System.Text.Xml/Writers/Utf8XmlStreamWriter.cs', 474)
    assert index[20][:2] == ('src/System.Text.Xml/XmlSerializer.AsyncRead.cs', 91)
    assert len(index) == 25


def check_metadata(jobs):
    observed = rows(HERE / 'metadata.csv')
    original = rows(STUDY / 'children.csv')
    assert len(observed) == len(original) == 8
    images = {}
    for i, (r, parent) in enumerate(zip(observed, original, strict=True)):
        key = r['target'][3:5] + '-' + r['arm'] + '-' + str(i // 2 % 2 + 1)
        for column in ('arm', 'target', 'config', 'library', 'async_flags', 'state_machines',
                       'iterators', 'task_bool_refs', 'task_option_refs'):
            assert r[column] == parent[column]
        assert parent['sha256'] == jobs[key]['core_sha256'] != r['sha256']
        assert int(r['definitions']) == int(parent['definitions']) + 3
        assert r['method_identity_sha256'] == observed[i ^ 1]['method_identity_sha256']
        images[key] = r['sha256']
    assert set(images) == set(jobs) and len(set(images.values())) == 4
    return images


def check_run(run, job, core, fixtures, cases):
    counting = run['flavor'] == 'count'
    assert run['host'] == job['host_sha256'] and run['core'] == (core if counting else job['core_sha256'])
    assert run['processors'] == {'2': 1, '2-5': 4}[run['cpus']]
    assert all(re.fullmatch('[a-f0-9]{64}', run[k]) for k in ('driver', 'host', 'core', 'input_files', 'log'))
    hashes = ' '.join(run[k].upper() for k in ('host', 'core', 'driver'))
    log = [f"IMAGES {job['runtime']} {run['processors']} {hashes}"]
    for result, case, setup in zip(run['results'], cases, SETUPS, strict=True):
        family, method, parameters, checksum, size = case
        assert (result['family'], result['name'], result['parameters']) == (family, method, parameters)
        assert (result['bytes'], result['expectedHash'], result['repeats']) == (int(size), checksum, N)
        fixture = fixtures[setup - 1]
        assert f'bytes={size} sha256={checksum} coreSha256=<CORE>' in fixture
        log.extend([fixture.replace('<CORE>', run['core'].upper()),
                    'CASE ' + json.dumps(result, separators=(',', ':'))])
        if counting:
            assert len(result['slots']) == N and all(type(s) is int and -1 <= s < 50 for s in result['slots'])
        else:
            assert result['slots'] is None
    assert sha256(('\n'.join(log) + '\n').encode()).hexdigest() == run['log']


def replay():
    jobs = {r['job']: r for r in rows(STUDY / 'code/runs.csv')}
    assert len(jobs) == 8
    cases = C['cases']()
    data = json.loads((HERE / 'visits.json').read_bytes())
    check_inputs(data, jobs)
    images = check_metadata(jobs)
    fixtures = (STUDY / 'code/preflight.txt').read_text().splitlines()
    receipts = {name: h for h, name in (l.split('  ') for l in (HERE / 'receipts').read_text().splitlines())}
    assert len(receipts) == 38 and all(re.fullmatch('[a-f0-9]{64}', h) for h in receipts.values())
    for name in ('visits.json', 'metadata.csv'):
        assert digest(HERE / name) == receipts[name]
    listing = ''.join(','.join(r) + '\n' for r in cases)
    assert sha256(listing.encode()).hexdigest() == receipts['cases.txt']
    planned = [(j, cpus, mode) for j in jobs for cpus in ('2', '2-5') for mode in ('control', 'count')]
    drivers, inputs, counts = {}, {}, defaultdict(Counter)
    for run, expected in zip(data['runs'], planned, strict=True):
        name, cpus, mode = expected
        assert (run['job'], run['cpus'], run['flavor']) == expected
        assert run['log'] == receipts[f'{name}-{mode}-{cpus}.log']
        assert inputs.setdefault(name, run['input_files']) == run['input_files']
        runtime = jobs[name]['runtime']
        assert drivers.setdefault(runtime, run['driver']) == run['driver']
        check_run(run, jobs[name], images[name], fixtures, cases)
        if mode == 'count':
            for row in run['results']:
                key = (runtime, row['family'], row['name'], row['parameters'], cpus)
                counts[key].update(row['slots'])
    assert len(counts) == 80 and all(sum(values.values()) == 4 * N for values in counts.values())
    return counts


def table(counts):
    comparisons = {}
    for warmups, path in [(24, STUDY), (96, STUDY / 'extended')]:
        pairs = rows(path / 'pairs.csv')
        assert len(pairs) == 40
        for p in pairs:
            key = tuple(p[k] for k in ('runtime', 'family', 'method', 'parameters'))
            assert float(p['delta_B']) == float(p['enum_B_op']) - float(p['bool_B_op'])
            comparisons[key, warmups] = p
    assert len(comparisons) == 80
    for key, visits in sorted(counts.items()):
        runtime, family, method, parameters, cpus = key
        assert set(visits) <= {-1, 38, 39, 40}
        if 'ScalarRead' in family:
            assert visits == {40: 4 * N}
        elif family == 'SuspendedAsyncFlatFlushWriteBench':
            assert visits[39] > 0 and 40 not in visits
        else:
            assert visits == {-1: 4 * N}
        record = dict(runtime=runtime, family=family, method=method, parameters=parameters, cpus=cpus,
                      operations=sum(visits.values()), no_call=visits[-1], read_completed=visits[40],
                      flush_completed=visits[38], flush_pending=visits[39])
        if cpus == '2':
            for k in (24, 96):
                p = comparisons[key[:-1], k]
                record.update({f'delta_B_op_{k}': p['delta_B'], f'noisy_runs_{k}': p['noisy_runs'],
                               f'rate_pct_{k}': p['docs_s_pct'] if p['noisy_runs'] == '0' else ''})
        yield record


if __name__ == '__main__':
    if not __debug__ or sys.argv[1:] not in ([], ['--create']):
        raise SystemExit('Enable assertions and optionally supply --create for the archived visits')
    output = list(table(replay()))
    stream = io.StringIO()
    writer = csv.DictWriter(stream, fieldnames=output[0], lineterminator='\n')
    writer.writeheader()
    writer.writerows(output)
    path = HERE / 'cases.csv'
    if sys.argv[1:]:
        with path.open('xb') as dest:
            dest.write(stream.getvalue().encode())
    assert path.read_bytes() == stream.getvalue().encode()
    print('PASS 25 Task sites, 32 launches, 163840 invocations and 80 rows')
