"""Isolate the ordinary segmented XML reader in the measured MVC host. Use fresh outputs only."""
import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess

HERE = Path(__file__).resolve().parent
HOST = 'System.Text.Xml.IntegrationBenchmarks.dll'
CORE = 'System.Text.Xml.dll'
RUNTIMES = {'11':'11.0.1', '10':'10.0.8'}
FIELDS = 'product trial runtime workload wire_bytes input_sha256 operations allocated_bytes ticks frequency gen0 gen1 gen2'.split()
FLAGS = dict(DOTNET_gcServer='0', DOTNET_PROCESSOR_COUNT='1', DOTNET_GCHeapHardLimit='0x8000000',
             DOTNET_TieredCompilation='0', DOTNET_ReadyToRun='1')
CASES = ['int-short', 'int-long', 'int64', 'price', 'string', 'order-256-generated', 'order-256-reflection',
         'order-7500-generated', 'order-7500-reflection']
ORDERS = [('base','candidate'), ('candidate','base'), ('candidate','base'), ('base','candidate')]


def sha(file):
    with file.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def inventory(folder):
    return {p.name:sha(p) for p in sorted(folder.iterdir()) if p.suffix in ('.dll', '.json')}


def run(command, log, work, env=None):
    with log.open('xb') as f:
        subprocess.run(command, cwd=work, stdout=f, stderr=subprocess.STDOUT, check=True,
                       env=env, timeout=600)


def measure(out, revisions, hosts, alternative, trace):
    out.mkdir()
    env = dict(os.environ, **FLAGS)
    receipts = dict(flags=FLAGS, inputs={}, revisions=revisions, sessions=[], diagnostics=[])
    assemblies = receipts['inputs']
    for n, host in hosts.items():
        project = out / ('build-' + n)
        shutil.copytree(HERE / 'Probe', project)
        run(['dotnet', 'build', 'Probe.csproj', '-c', 'Release', '-p:ProbeTarget=net' + n + '.0',
             '-p:HostFolder=' + str(host)], out / f'build-{n}.log', project)
        base = project / 'bin/Release' / ('net' + n + '.0')
        for arm in revisions:
            label = arm + n
            folder = out / label
            shutil.copytree(base, folder, ignore=shutil.ignore_patterns(CORE))
            source = host / CORE if arm == 'base' else alternative[n]
            shutil.copyfile(source, folder / CORE)
            record = inventory(folder)
            assert record[HOST] == sha(host / HOST) and record[CORE] == sha(source)
            if arm == 'candidate':
                first = assemblies['base' + n]
                assert record.keys() == first.keys() and {k for k in record if first[k] != record[k]} == {CORE}
            assemblies[label] = record
    for trial, order in enumerate(ORDERS if alternative else [('base',)], 1):
        for n in (['11', '10'] if trial % 2 else ['10', '11']):
            for arm in (order if n == '11' else reversed(order)):
                label = arm + n
                folder = out / label
                known = assemblies[label]
                assert inventory(folder) == known
                assert Path('/sys/devices/system/cpu/cpu2/cpufreq/scaling_governor').read_text().strip() == 'performance'
                file = out / f'{trial}-{label}.csv'
                run(['taskset', '-c', '2', 'dotnet', 'Probe.dll', revisions[arm], str(trial),
                     'all', known[CORE], known[HOST]], file, folder, env)
                with file.open(newline='') as f:
                    rows = list(csv.DictReader(f, fieldnames=FIELDS))
                assert [r['workload'] for r in rows] == CASES
                assert all(r['runtime'] == RUNTIMES[n] and r['product'] == revisions[arm] and
                           r['trial'] == str(trial) and len(r) == len(FIELDS) for r in rows)
                receipts['sessions'].append(dict(label=label, trial=trial, csv=sha(file)))
                assert inventory(folder) == known
                print('PASS', trial, label, flush=True)
    shutil.copytree(trace, out / 'Trace')
    run(['dotnet', 'build', '-c', 'Release'], out / 'build-reader.log', out / 'Trace')
    tool = out / 'Trace/bin/Release/net11.0/Trace.dll'
    receipts['tool'] = sha(tool)
    for arm in revisions:
        label = arm + '11'
        folder = out / label
        known = assemblies[label]
        for workload in ('int-long', 'price', 'string'):
            key = label + '-' + workload
            source = out / (key + '.nettrace')
            log = out / (key + '.log')
            run(['dotnet-trace', 'collect', '--profile', 'gc-verbose', '--output', str(source),
                 '--show-child-io', '--', 'taskset', '-c', '2', 'dotnet', 'Probe.dll', revisions[arm],
                 '0', workload, known[CORE], known[HOST]], log, folder, env)
            row, = [line for line in log.read_text().splitlines() if line.startswith(revisions[arm] + ',0,')]
            assert row.split(',')[2:4] == [RUNTIMES['11'], workload]
            ticks, totals = out / (key + '.jsonl'), out / (key + '.counts')
            with ticks.open('xb') as data, totals.open('xb') as errors:
                subprocess.run(['dotnet', tool, source], stdout=data, stderr=errors, check=True, timeout=240)
            receipts['diagnostics'].append(dict(label=label, workload=workload, trace=sha(source),
                                                ticks=sha(ticks), log=sha(log), totals=sha(totals), case=row))
            assert inventory(folder) == known
            print('PASS', key, flush=True)
    with (out / 'sessions.json').open('x') as f:
        json.dump(receipts, f, indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('out', type=Path)
    parser.add_argument('base')
    parser.add_argument('ten', type=Path)
    parser.add_argument('eleven', type=Path)
    parser.add_argument('trace', type=Path)
    parser.add_argument('--candidate', nargs=3, metavar=('REVISION', 'NET10_DLL', 'NET11_DLL'))
    args = parser.parse_args()
    revisions = {'base':args.base}
    alternatives = {}
    if args.candidate:
        revisions['candidate'], ten, eleven = args.candidate
        alternatives = {'10':Path(ten).resolve(), '11':Path(eleven).resolve()}
    measure(args.out.resolve(), revisions, {'10':args.ten.resolve(), '11':args.eleven.resolve()},
            alternatives, args.trace.resolve())
