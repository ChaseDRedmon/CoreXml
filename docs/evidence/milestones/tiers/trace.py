"""Collect independent .NET 11 tiering diagnostics with the exact retained BenchmarkDotNet child binaries."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess

HERE = Path(__file__).resolve().parent
# Includes a synchronous completion, true suspension, deferred read and a BCL control.
CASES = ['AsyncFlatWriteBench.GeneratedDefaultWriteAsync', 'SuspendedAsyncFlatWriteBench.GeneratedDefaultWrite',
         'DeferredAsyncScalarReadBench.Read', 'SuspendedTokenReadBench.NativeRead']
MODES = ['off', 'core', 'both']
PROVIDERS = 'Microsoft-Windows-DotNETRuntime:0x10018:5,BenchmarkDotNet.EngineEventSource:0xffffffffffffffff:5'
APP = 'System.Text.Xml.Benchmarks-gen'
NAMES = ['System.Text.Xml', 'System.Text.Xml.Benchmarks', APP, 'BenchmarkDotNet']


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def check(root, manifest):
    subprocess.run(['sha256sum', '--check', '--quiet', manifest.resolve()], cwd=root, check=True)


def launch(log, case, entry, net10):
    lines = log.read_text().splitlines()
    start, = [i for i, line in enumerate(lines) if line.startswith('// Execute: dotnet ') and
              shlex.split(line.split(' in ', 1)[0].split(' --benchmarkName ', 1)[1])[0] == 'P4Performance.' + case]
    end = next(i for i in range(start + 1, len(lines)) if lines[i].startswith('// Benchmark Process ')
               and ' has exited with code 0.' in lines[i])
    assert not any(line.startswith('// Execute: dotnet ') for line in lines[start + 1:end])
    oracle, = [line for line in lines[start:end] if line.startswith('BDN-') and 'PREFLIGHT' in line]
    args = shlex.split(lines[start].split(' in ', 1)[0][len('// Execute: dotnet '):])
    assert args[0] == entry + '.dll'
    if net10:
        assert args[1] == '--anonymousPipes' and args[2].isdecimal() and args[3].isdecimal()
        assert args[4::2] == ['--benchmarkName', '--job', '--benchmarkId']
        count = 4
    else:
        assert args[1] == '--ipcPort' and args[2].isdecimal()
        assert args[3::2] == ['--benchmarkName', '--job', '--diagnoserRunMode', '--benchmarkId']
        count = 3
    assert args[count + 1] == 'P4Performance.' + case and args[-1].isdecimal()
    # Use the runner's console host. Do not replay parent-process IPC endpoints.
    return [args[0], *args[count:]], oracle


def run(root, product, mode, tool, out, cpu, *, net10=False, tiered=True, warmups=24):
    work = root.resolve()
    assert (work / 'revision.txt').read_text().split()[0] == product
    proof = work / 'proof'
    child = work / ('generated/bin/Release/net10.0' if net10 else 'generated/1/b')
    check(proof, proof / 'manifest')
    check(work, proof / 'results.sha256')
    check(child, proof / 'child.sha256')
    options = (proof / 'mode').read_text().split()
    entry = json.loads((proof / 'entry.jsonl').read_text())['name']
    if net10:
        assert options == ['10', 'off', 'off', 'off', 'async', '20']
        assert re.fullmatch(r'System[.]Text[.]Xml[.]Benchmarks-Job-[A-Z0-9]+-1', entry)
        runtime, engine = '10.0.8', '0.15.8'
    else:
        assert options == ['11', mode, 'off' if mode == 'off' else 'on',
                           'on' if mode == 'both' else 'off', 'async', '20']
        assert entry == APP
        runtime, engine = '11.0.1', '0.16.0-preview.2'
    names = [entry if n == APP else n for n in NAMES]
    modules = {name:sha(child / (name + '.dll')) for name in names}
    for role, name in zip(('core', 'host', 'entry'), names):
        info = json.loads((proof / (role + '.jsonl')).read_text())
        assert info['name'] == name and info['sha256'].lower() == modules[name]
    log = work / 'bdn.log'
    for case in (CASES if tiered else CASES[::2]):
        key = mode + ('-' if tiered else '-single-') + case
        trace = out / (key + '.nettrace')
        args, expected = launch(log, case, entry, net10)
        env = dict(os.environ, DOTNET_TieredCompilation=str(int(tiered)), DOTNET_TieredPGO='1',
                   DOTNET_TC_QuickJit='1', DOTNET_TC_QuickJitForLoops='0', DOTNET_ReadyToRun='1')
        command = ['dotnet-trace', 'collect', '--providers', PROVIDERS, '--show-child-io',
                   '--output', trace, '--', 'taskset', '-c', cpu, 'dotnet', *args]
        file = out / (key + '.log')
        with file.open('xb') as f:
            subprocess.run(command, cwd=child, check=True, timeout=240, env=env, stdout=f, stderr=subprocess.STDOUT)
        lines = file.read_text().splitlines()
        assert any(line.startswith('// Runtime=.NET ' + runtime + ' ') for line in lines)
        assert any(line.strip() == '// BenchmarkDotNet v' + engine for line in lines)
        oracle, = [line for line in lines if line.startswith('BDN-') and 'PREFLIGHT' in line]
        assert oracle == expected
        operation_counts = {}
        assert 'coreSha256=' + modules['System.Text.Xml'].upper() in oracle
        for name in ('Warmup', 'Actual', 'Result'):
            counts = [(int(m[1]), int(m[2])) for line in lines if
                      (m := re.match(r'Workload' + name + r'\s+(\d+):\s+(\d+) op,', line))]
            length = warmups if name == 'Warmup' else 24
            assert [number for number, _ in counts] == list(range(1, length + 1)), (case, name, counts)
            operation_counts[name.lower()] = [count for _, count in counts]
        report = json.loads(subprocess.check_output(['dotnet', tool, trace, child, entry, str(warmups)], timeout=120))
        assert report['Modules'] == modules and report['EventsLost'] == 0
        assert operation_counts['result'] == operation_counts['actual']
        assert all(w['Operations'] == operation_counts[w['Stage']][w['Index'] - 1] for w in report['Rounds'])
        report.update(case=case, mode=mode, product=product, cpu=cpu, source_log_sha256=sha(log),
                      command=args, oracle=oracle, log_sha256=sha(file), trace_sha256=sha(trace))
        if net10:
            report['tiered'] = tiered
        with (out / (key + '.json')).open('x') as f:
            json.dump(report, f, separators=(',', ':'))
            f.write('\n')
        print('PASS', key, flush=True)
    check(child, proof / 'child.sha256')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('series', type=Path)
    parser.add_argument('out', type=Path)
    parser.add_argument('--cpu', default='2')
    parser.add_argument('--trial', type=int, choices=range(1, 7), default=1)
    parser.add_argument('--extended', action='store_true', help='Replay both extended Task jobs')
    parser.add_argument('--task-comparison', action='store_true', help='Replay .NET 10 Task overload inputs')
    args = parser.parse_args()
    root, out = args.series.resolve(), args.out.resolve()
    assert args.cpu.isdecimal()
    assert Path('/sys/devices/system/cpu/cpu' + args.cpu + '/cpufreq/scaling_governor').read_text().strip() == 'performance'
    check(root, root / 'final.sha256')
    out.mkdir()
    shutil.copytree(HERE / 'ReadTiers', out / 'ReadTiers')
    subprocess.run(['dotnet', 'build', 'ReadTiers', '-c', 'Release'], cwd=out, check=True)
    tool = out / 'ReadTiers/bin/Release/net11.0/ReadTiers.dll'
    if args.extended:
        assert not args.task_comparison and args.trial == 1
        for n in ('10', '11'):
            for arm in ('bool', 'enum'):
                work = root / (n + '-' + arm + '-1')
                product = (work / 'revision.txt').read_text().split()[0]
                assert re.fullmatch(r'[0-9a-f]{40}', product)
                folder = out / (n + '-' + arm)
                folder.mkdir()
                run(work, product, arm if n == '10' else 'both', tool, folder, args.cpu, net10=n == '10', warmups=96)
    elif args.task_comparison:
        assert args.trial == 1
        for arm in ('bool', 'enum'):
            work = root / ('10-' + arm + '-1')
            product = (work / 'revision.txt').read_text().split()[0]
            assert re.fullmatch(r'[0-9a-f]{40}', product)
            for tiered in (True, False):
                run(work, product, arm, tool, out, args.cpu, net10=True, tiered=tiered)
    else:
        product = (root / 'product').read_text().strip()
        assert re.fullmatch(r'[0-9a-f]{40}', product)
        for mode in MODES:
            run(root / (str(args.trial) + '-' + mode), product, mode, tool, out, args.cpu)
