"""Compact one actual BenchmarkDotNet invocation and its child receipts. Arguments are described in README."""
import argparse
import csv
import datetime as dt
import hashlib
import json
import math
from pathlib import Path
import re
import statistics as st

RUNTIME = {'10': '10.0.8', '11': '11.0.1'}
ENGINE = {'10': '0.15.8', '11': '0.16.0-preview.2'}
SCOPES = ('full', 'default', 'flat', 'borrowed', 'async', 'mixed')
STAGES = ('prior', 'pre', 'post', 'combined')
MODES = {'off': ('off', 'off'), 'core': ('on', 'off'), 'both': ('on', 'on')}
HOST = 'System.Text.Xml.Benchmarks'
CORE = 'System.Text.Xml'
KEYS = ('family', 'method', 'parameters')
UNITS = ('common_sha256', 'native_sha256', 'unit', 'document_units')


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def check(root, manifest):
    expected = {}
    for row in manifest.read_text().splitlines():
        digest, name = row.split('  ', 1)
        if name in expected or Path(name).is_absolute() or '..' in Path(name).parts:
            raise ValueError(name)
        assert sha(root / name) == digest, name
        expected[name] = digest
    assert expected
    return expected


def normalize(s):
    return (s or '').replace('"', '').replace(' ', '')


def key(row):
    return row['Type'].split('.')[-1], row['Method'], normalize(row['Parameters'])


def keys(path, stage, scope):
    with path.open(newline='') as file:
        items = [(r['family'], r['method'], normalize(r['parameters'])) for r in csv.DictReader(file)]
    assert len(items) == len(set(items)) == 367
    wanted = set(items)
    if scope in ('default', 'flat', 'borrowed'):
        choices = {'FlatBench', 'BorrowedFlatBench'}
        if scope != 'default':
            choices.remove('FlatBench' if scope == 'borrowed' else 'BorrowedFlatBench')
        wanted = {k for k in wanted if k[0] in choices}
        assert len(wanted) == 8 * len(choices)
    elif scope == 'mixed':
        wanted = {k for k in wanted if k[0] == 'MixedNamespaceBench'}
        assert len(wanted) == 8
    elif scope == 'async':
        wanted = {k for k in wanted if 'Async' in k[0] or k[0].startswith('SuspendedToken')}
        assert len(wanted) == 20
    elif stage == 'combined':
        wanted.update(('WideAttributeBench', 'ReadAttributes', 'Count=' + str(i)) for i in [24, 64, 256, 1024, 4096])
    return wanted


def timing(log, name):
    events = [r.split() for r in log.read_text().splitlines() if r.endswith(' ' + name)]
    assert [r[1] for r in events] == ['START', 'PASS'], events
    start, end = (dt.datetime.fromisoformat(r[0]) for r in events)
    assert start.tzinfo and start < end
    return start.isoformat(), end.isoformat()


def child_evidence(source, child, proof, runtime, mode, scope, count):
    recorded = {}
    core, host = MODES[mode]
    if proof:
        check(proof, proof / 'manifest')
        check(child, proof / 'child.sha256')
        check(source, proof / 'results.sha256')
        assert (proof / 'mode').read_text().split() == [runtime, mode, core, host, scope, str(count)]
        for role, flag in [('core', core), ('host', host), ('entry', host)]:
            info = json.loads((proof / (role + '.jsonl')).read_text())
            assert info['count'] == len(info['methods'])
            assert (info['count'] > 0) == (flag == 'on')
            recorded[role] = info
    else:
        assert runtime == '10' and mode == 'off' and scope in ('full', 'default')
        if scope == 'full':
            folder = source / 'bdn-child'
            check(folder, folder / 'binaries.sha256')
            for name in [CORE, HOST, 'BenchmarkDotNet']:
                assert sha(folder / (name + '.dll')) == sha(child / (name + '.dll'))
    entry, = [p.name.removesuffix('.runtimeconfig.json') for p in child.glob((HOST + '-*.runtimeconfig.json'))]
    assert json.loads((child / (entry + '.runtimeconfig.json')).read_text())['runtimeOptions']['tfm'] == 'net' + runtime + '.0'
    assert ('"BenchmarkDotNet/' + ENGINE[runtime] + '"') in (child / (HOST + '.deps.json')).read_text()
    facts = {}
    for role, name in [('core', CORE), ('host', HOST), ('entry', entry), ('engine', 'BenchmarkDotNet')]:
        digest = sha(child / (name + '.dll'))
        facts[role + '_sha256'] = digest
        if role in recorded:
            assert recorded[role]['name'] == name and recorded[role]['sha256'].lower() == digest
        if role != 'engine':
            facts[role + '_async_flags'] = recorded[role]['count'] if role in recorded else ''
    return entry, facts


def measure(b, item, fixed, digest):
    idx = key(b)
    stats, memory = b['Statistics'], b['Memory']
    assert b['Namespace'] == 'P4Performance' and idx == key(item)
    if fixed:
        assert all(x in item['Job'] for x in ('OutlierMode=DontRemove', 'WarmupCount=24',
                                               'IterationTime=250ms', 'IterationCount=24')), item['Job']
        assert stats['N'] == 24
    else:
        assert item['Job'] == 'DefaultJob'
    assert math.isclose(stats['Mean'], item['MeanNanoseconds'], rel_tol=1e-8)
    pf = item['Preflight']
    assert pf and pf.startswith('BDN-')
    fields = dict(re.findall(r'([A-Za-z0-9]+)=([^ ]+)', pf))
    assert fields['coreSha256'].lower() == digest
    rate = item['Rate']
    assert (rate is None) == (idx[0] == 'EnumValidationBench')
    if rate:
        assert rate['DocumentUnits'] > 0
        assert math.isclose(rate['DocumentsPerSecond'], 1e9 / stats['Mean'], rel_tol=1e-8)
        if rate['Unit'] == 'utf8-bytes':
            assert math.isclose(rate['MebibytesPerSecond'], rate['DocumentsPerSecond'] * rate['DocumentUnits'] / 1048576)
        else:
            assert rate['Unit'] == 'utf16-code-units' and rate['MebibytesPerSecond'] is None
    observed = dict(zip(KEYS, idx))
    observed.update(common_sha256=fields['sha256'], native_sha256=fields.get('nativeSha256', ''),
                    unit=rate['Unit'] if rate else '', document_units=rate['DocumentUnits'] if rate else '',
                    B_op=memory['BytesAllocatedPerOperation'], operations=memory['TotalOperations'])
    assert observed['B_op'] >= 0 and observed['operations'] > 0
    for gen in range(3):
        observed['gen' + str(gen)] = memory[f'Gen{gen}Collections']
    for which in ('Warmup', 'Actual', 'Result'):
        rows = [m for m in b['Measurements'] if m['IterationMode'] == 'Workload' and m['IterationStage'] == which]
        assert rows and (len(rows) == 24 or not fixed)
        assert all(r['LaunchIndex'] == 1 and r['Operations'] == memory['TotalOperations'] and r['Nanoseconds'] > 0 for r in rows)
        if fixed:
            assert [m['IterationIndex'] for m in rows] == list(range(1, 25))
        observed[which] = [r['Nanoseconds'] for r in rows]
    adjusted = [t / memory['TotalOperations'] for t in observed['Result']]
    assert len(adjusted) == stats['N']
    for name, method in [('Mean', st.mean), ('Median', st.median), ('StandardDeviation', st.stdev)]:
        assert math.isclose(method(adjusted), stats[name], rel_tol=1e-7, abs_tol=1e-7), (idx, name)
    return observed


def compact(source, child, proof, reference, stage, runtime, mode, scope, trial):
    assert runtime == '11' or mode == 'off'
    if scope == 'async':
        assert stage == 'combined' and runtime == '11' and 1 <= trial <= 6
    else:
        assert mode == ('off' if runtime == '10' else 'both') and trial == 1
    if scope == 'mixed':
        assert (stage, runtime) == ('pre', '11')
    cases = keys(reference, stage, scope)
    entry, binary = child_evidence(source, child, proof, runtime, mode, scope, len(cases))
    name = 'default' if scope == 'default' and proof is None else 'bdn'
    first, last = timing(source / 'status', name)
    log = source / (name + '.log')
    text = log.read_text().splitlines()
    launches = [line for line in text if line.startswith('// Execute: dotnet ')]
    exits = [line for line in text if re.fullmatch('// Benchmark Process [0-9]+ has exited with code 0[.]', line)]
    versions = [line for line in text if line.startswith('// Runtime=')]
    preflights = [line for line in text if line.startswith('BDN-') and 'PREFLIGHT' in line]
    assert all(line.startswith('// Runtime=.NET ' + RUNTIME[runtime] + ' ') for line in versions)
    assert len(cases) == len(launches) == len(exits) == len(versions) == len(preflights)
    original = (proof / 'original.path').read_text().strip() if proof else str(child.resolve())
    assert all('dotnet ' + entry + '.dll ' in line and line.endswith(' in ' + original) for line in launches)
    identity = (source / 'revision.txt').read_text().splitlines()
    head, tree = identity[0].split()[:2]
    assert identity[1] == '11.0.101' and identity.count('performance') == 1
    assert all(re.fullmatch('[0-9a-f]{40}', x) for x in (head, tree))
    hosts = {Path(p).name: digest for digest, p in (line.split() for line in (source / 'assemblies.sha256').read_text().splitlines())}
    throughput, = (source / name).glob('**/stx-throughput-*.json')
    report = json.loads(throughput.read_text())
    assert report['Profile'] == 'bdn-document-throughput-v1'
    assert report['ParentBenchmarkInformationalVersion'].endswith('+' + head)
    assert report['ParentBenchmarkSha256'].lower() == hosts[HOST + '.dll']
    items = {key(r): r for r in report['Rows']}
    assert sorted(i['Preflight'] for i in items.values()) == sorted(preflights)
    assert len(items) == len(report['Rows']) and items.keys() == cases, items.keys() ^ cases
    rows = {}
    files = {}
    for file in sorted((source / name).glob('**/*-report-full.json')):
        data = json.loads(file.read_text())
        env = data['HostEnvironmentInfo']
        assert env['RuntimeVersion'].startswith('.NET ' + RUNTIME[runtime] + ' ')
        assert env['BenchmarkDotNetVersion'] == ENGINE[runtime] and env['Configuration'] == 'RELEASE'
        assert env['DotNetCliVersion'] == identity[1] and not env['HasAttachedDebugger']
        assert env['Architecture'] == 'X64' and env['ProcessorName'] == 'AMD Ryzen 9 5900X'
        assert file.name not in files
        files[file.name] = sha(file)
        for b in data['Benchmarks']:
            idx = key(b)
            assert idx not in rows
            rows[idx] = measure(b, items[idx], scope in ('full', 'async', 'mixed'), binary['core_sha256'])
    assert rows.keys() == cases, rows.keys() ^ cases
    invocation = dict(stage=stage, runtime=RUNTIME[runtime], engine=ENGINE[runtime], mode=mode,
                      scope=scope, trial=trial, start=first, end=last, count=len(cases),
                      head=head, tree=tree, parent_host_sha256=hosts[HOST + '.dll'], **binary,
                      log_sha256=sha(log), throughput_sha256=sha(throughput), reports=files)
    return invocation, [rows[idx] for idx in sorted(rows)]


def main():
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('source', type=Path)
    parser.add_argument('child', type=Path)
    parser.add_argument('reference', type=Path)
    parser.add_argument('dest', type=Path)
    parser.add_argument('stage', choices=STAGES)
    parser.add_argument('runtime', choices=RUNTIME)
    parser.add_argument('mode', choices=MODES)
    parser.add_argument('scope', choices=SCOPES)
    parser.add_argument('trial', type=int)
    parser.add_argument('--proof', type=Path)
    args = vars(parser.parse_args())
    dest = args.pop('dest')
    header, rows = compact(**args)
    tag = '-'.join(str(args[k]) for k in ('stage', 'runtime', 'scope', 'mode', 'trial'))
    with (dest / (tag + '.jsonl')).open('x') as out:
        for obj in [header, *rows]:
            print(json.dumps(obj, allow_nan=False, separators=(',', ':')), file=out)
    print('PASS', tag, len(rows), 'cases', header['core_sha256'])


if __name__ == '__main__':
    main()
