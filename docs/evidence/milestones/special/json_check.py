"""Keep the JSON benchmark launcher, generated job and observed workloads distinct."""
import argparse
import csv
import hashlib
import io
import itertools
import json
from pathlib import Path
import re
from statistics import mean, median, stdev
import subprocess

HERE = Path(__file__).resolve().parent
APP = 'System.Text.Xml.Json.Benchmarks'
LIBS = ['System.Text.Xml', 'System.Text.Xml.Json', APP]
ENGINE = 'd460626b2e1a9fa2f786e09e6c85cdf4d7b73deca636450a0e23892c8ce6192b'
CASES = set(itertools.product([1, 50, 500, 5000], ['ToXml', 'ToJson', 'HopToXml', 'HopToJson']))
FIXTURES = ['Verified rows=1, XML=159, JSON=130', 'Verified rows=50, XML=7400, JSON=5754',
            'Verified rows=500, XML=75825, JSON=59329', 'Verified rows=5000, XML=778075, JSON=613079']
PATTERN = r'TranscodeBench\.(\w+)\(Count: (\d+)\)'


def digest(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def hashes(folder, head):
    result = {}
    for lib in [*LIBS, 'BenchmarkDotNet']:
        path = folder / (lib + '.dll')
        if lib in LIBS:
            versions = re.findall(rb'0\.1\.0-preview\.1\+([0-9a-f]{40})', path.read_bytes())
            assert versions == [head.encode()], (lib, versions)
        result[lib] = digest(path)
    assert result['BenchmarkDotNet'] == ENGINE
    return result


def extract(report):
    host = report['HostEnvironmentInfo']
    assert host['RuntimeVersion'].startswith('.NET 10.0.8 ') and host['DotNetCliVersion'] == '11.0.101'
    assert host['BenchmarkDotNetVersion'] == '0.15.8' and host['Architecture'] == 'X64'
    cases = []
    for b in report['Benchmarks']:
        assert b['Type'] == 'TranscodeBench'
        assert re.fullmatch('Count=[0-9]+', b['Parameters'])
        memory = b['Memory']
        row = dict(count=int(b['Parameters'][6:]), method=b['Method'], operations=memory['TotalOperations'],
                   B_op=memory['BytesAllocatedPerOperation'])
        for i in range(3):
            row['gen' + str(i)] = memory[f'Gen{i}Collections']
        for stage, n in [('Warmup', 16), ('Actual', 20), ('Result', 20)]:
            values = [s for s in b['Measurements'] if s['IterationMode'] == 'Workload' and s['IterationStage'] == stage]
            assert [s['IterationIndex'] for s in values] == list(range(1, n + 1))
            assert all(s['Operations'] == row['operations'] for s in values)
            row[stage] = [s['Nanoseconds'] for s in values]
        assert abs(mean(row['Result']) / row['operations'] - b['Statistics']['Mean']) < 0.01
        cases.append(row)
    return cases


def capture(tree, src):
    head, tree_id = (src / 'revision.txt').read_text().splitlines()
    assert all(re.fullmatch('[0-9a-f]{40}', v) for v in (head, tree_id))
    assert subprocess.check_output(['git', 'rev-parse', 'HEAD', 'HEAD^{tree}'], cwd=tree,
                                   text=True).splitlines() == [head, tree_id]
    assert not subprocess.check_output(['git', 'status', '--porcelain'], cwd=tree)
    subprocess.run(['sha256sum', '-c', '--quiet', src.resolve() / 'assemblies.sha256'], check=True, cwd=tree)
    host = tree / 'benchmarks' / APP / 'bin/Release/net10.0'
    generated, = host.glob(APP + '-Job-*')
    child = generated / 'bin/Release/net10.0'
    entry = generated.name
    tfm = json.loads((child / (entry + '.runtimeconfig.json')).read_text())['runtimeOptions']['tfm']
    assert tfm == 'net10.0'
    logs = (src / 'bench.log').read_text().splitlines()
    launches = [line for line in logs if line.startswith('// Execute: dotnet ')]
    runtimes = [line for line in logs if line.startswith('// Runtime=')]
    exits = [line for line in logs if re.fullmatch('// Benchmark Process [0-9]+ has exited with code 0[.]', line)]
    assert len(launches) == len(exits) == len(runtimes) == 16
    assert all(line.startswith('// Runtime=.NET 10.0.8 ') for line in runtimes)
    assert all('dotnet ' + entry + '.dll ' in line and line.endswith(' in ' + str(child.resolve())) for line in launches)
    observed = {(int(n), name) for line in launches for name, n in re.findall(PATTERN, line)}
    assert observed == CASES
    assert (src / 'verify.log').read_text().splitlines() == FIXTURES
    before = hashes(child, head)
    verified = subprocess.check_output(['dotnet', (child / (APP + '.dll')).resolve(), '--verify'],
                                       cwd=tree, text=True, timeout=150).splitlines()
    assert verified == FIXTURES and hashes(child, head) == before
    artifact, = src.glob('artifacts/results/TranscodeBench-report-full-*.json')
    return dict(head=head, tree=tree_id, parent=hashes(host, head), child=before,
                entry_sha256=digest(child / (entry + '.dll')), log_sha256=digest(src / 'bench.log'),
                full_sha256=digest(artifact), fixtures=verified, cases=extract(json.loads(artifact.read_bytes())))


def summary(data):
    assert data['fixtures'] == FIXTURES
    for k in ('parent', 'child'):
        assert data[k].keys() == {*LIBS, 'BenchmarkDotNet'} and data[k]['BenchmarkDotNet'] == ENGINE
        assert all(re.fullmatch('[a-f0-9]{64}', x) for x in data[k].values())
    for k in ('entry_sha256', 'log_sha256', 'full_sha256'):
        assert re.fullmatch('[a-f0-9]{64}', data[k])
    assert len(data['cases']) == 16 and {(r['count'], r['method']) for r in data['cases']} == CASES
    out = io.StringIO()
    writer = csv.writer(out, lineterminator='\n')
    writer.writerow(['revision', 'records', 'method', 'mean_ns', 'median_ns', 'stdev_ns', 'allocated_B_op',
                     'gc_operations', 'gen0', 'gen1', 'gen2'])
    for item in data['cases']:
        for stage, n in [('Warmup', 16), ('Actual', 20), ('Result', 20)]:
            assert len(item[stage]) == n and min(item[stage]) > 0
        assert item['operations'] > 0 and item['B_op'] >= 0
        assert 0 <= item['gen2'] <= item['gen1'] <= item['gen0']
        ns = [v / item['operations'] for v in item['Result']]
        writer.writerow([data['head'], item['count'], item['method'], *[round(f(ns), 3) for f in (mean, median, stdev)],
                         *[item[f] for f in ('B_op', 'operations', 'gen0', 'gen1', 'gen2')]])
    return out.getvalue().encode()


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--capture', nargs=2, type=Path, metavar=('WORKTREE', 'ARTIFACT_ROOT'))
    args = parser.parse_args()
    raw, table = HERE / 'json-run.json', HERE / 'json-summary.csv'
    expected = (HERE.parent / 'micro/product.txt').read_text().splitlines()
    if args.capture:
        record = capture(*args.capture)
        assert [record['head'], record['tree']] == expected
        content = summary(record)
        with raw.open('x') as f:
            json.dump(record, f, indent=2)
            f.write('\n')
        with table.open('xb') as f:
            f.write(content)
    data = json.loads(raw.read_bytes())
    assert [data['head'], data['tree']] == expected
    assert summary(data) == table.read_bytes()
    print('PASS', len(data['cases']), 'cases', digest(raw), digest(table))
