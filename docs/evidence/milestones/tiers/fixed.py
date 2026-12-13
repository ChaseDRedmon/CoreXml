"""Supplemental .NET 10 Task comparison. Reuse the exact generated jobs and disable tiering."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import runpy
from statistics import mean, median, stdev
import subprocess

HERE = Path(__file__).resolve().parent
TRACE = runpy.run_path(str(HERE / 'trace.py'))
ARMS = [('bool', 1), ('enum', 1), ('enum', 2), ('bool', 2)]
FLAGS = dict(DOTNET_TieredCompilation='0', DOTNET_TieredPGO='1', DOTNET_TC_QuickJit='1',
             DOTNET_TC_QuickJitForLoops='0', DOTNET_ReadyToRun='1')


def path(base, arm, trial):
    return base / 'data' / f'{arm}-10-async-off-{trial}.jsonl'


def workloads(source):
    header, *rows = map(json.loads, source.read_text().splitlines())
    assert header['runtime'] == '10.0.8' and header['scope'] == 'async'
    assert header['count'] == len(rows) == 20
    by_name = {}
    for row in rows:
        name = row['family'] + '.' + row['method']
        if row['parameters']:
            name += '(' + row['parameters'].replace('=', ': ') + ')'
        assert name not in by_name
        by_name[name] = row
    return header, by_name


def parse(lines):
    assert '// BenchmarkDotNet v0.15.8' in lines
    assert any(line.startswith('// Runtime=.NET 10.0.8 ') for line in lines)
    assert any(line.startswith('// GC=Concurrent Workstation') for line in lines)
    series = {}
    counts = set()
    for key in ('Warmup', 'Actual', 'Result'):
        values = [(int(m[1]), int(m[2]), float(m[3])) for line in lines if
                  (m := re.match('Workload' + key + r'\s+(\d+):\s+(\d+) op, ([0-9.]+) ns,', line))]
        assert [index for index, _, _ in values] == list(range(1, 25))
        series[key] = [value for _, _, value in values]
        counts.update(ops for _, ops, _ in values)
    operations, = counts
    gc, = [line.split()[2:] for line in lines if line.startswith('// GC:')]
    gen0, gen1, gen2, allocated, gc_ops = map(int, gc)
    assert operations == gc_ops
    return {**series, 'operations': operations, 'allocated': allocated, 'gen0': gen0, 'gen1': gen1, 'gen2': gen2}


def capture(series, target, cpu):
    source = series.resolve()
    TRACE['check'](source, source / 'final.sha256')
    target.mkdir()
    assert cpu.isdecimal()
    assert Path('/sys/devices/system/cpu/cpu' + cpu + '/cpufreq/scaling_governor').read_text().strip() == 'performance'
    for arm, trial in ARMS:
        folder = source / f'10-{arm}-{trial}'
        proof, child = folder / 'proof', folder / 'generated/bin/Release/net10.0'
        for d, file in [(proof, 'manifest'), (folder, 'results.sha256'), (child, 'child.sha256')]:
            TRACE['check'](d, proof / file)
        log = folder / 'bdn.log'
        entry = json.loads((proof / 'entry.jsonl').read_text())['name']
        names = [n if n != TRACE['APP'] else entry for n in TRACE['NAMES']]
        modules = [TRACE['sha'](child / (name + '.dll')) for name in names]
        results = []
        source_run, cases = workloads(path(source, arm, trial))
        assert source_run['log_sha256'] == TRACE['sha'](log)
        for index, case in enumerate(sorted(cases)):
            args, expected = TRACE['launch'](log, case, entry, True)
            command = ['taskset', '-c', cpu, 'dotnet', *args]
            output = target / f'{arm}-{trial}-{index:02}.log'
            with output.open('xb') as sink:
                start = datetime.now(timezone.utc).isoformat()
                subprocess.run(command, env=dict(os.environ, **FLAGS), cwd=child, stdout=sink,
                               stderr=subprocess.STDOUT, timeout=240, check=True)
                end = datetime.now(timezone.utc).isoformat()
            lines = output.read_text().splitlines()
            oracle, = [line for line in lines if line.startswith('BDN-') and 'PREFLIGHT' in line]
            assert oracle == expected
            results.append(dict(case=case, command=command, flags=FLAGS, start=start, end=end, oracle=oracle,
                                log_sha256=TRACE['sha'](output), **parse(lines)))
            print(arm, trial, case, flush=True)
        TRACE['check'](child, proof / 'child.sha256')
        with (target / f'{arm}-{trial}.json').open('x') as out:
            json.dump(dict(modules=modules, entry=entry, source_log_sha256=TRACE['sha'](log), runs=results),
                      out, separators=(',', ':'))
            out.write('\n')


def verify(base, data):
    previous = None
    cpu = None
    names = None
    assert {p.name for p in data.glob('*.json')} == {f'{arm}-{trial}.json' for arm, trial in ARMS}
    for arm, trial in ARMS:
        source, cases = workloads(path(base, arm, trial))
        names = names or sorted(cases)
        assert names == sorted(cases)
        rec = json.loads((data / f'{arm}-{trial}.json').read_text())
        assert rec['source_log_sha256'] == source['log_sha256']
        assert rec['modules'] == [source[name + '_sha256'] for name in ('core', 'host', 'entry', 'engine')]
        assert re.fullmatch(r'System[.]Text[.]Xml[.]Benchmarks-Job-[A-Z0-9]+-1', rec['entry'])
        assert [r['case'] for r in rec['runs']] == names
        for r in rec['runs']:
            case = r['case']
            original = cases[case]
            assert 'sha256=' + original['common_sha256'] in r['oracle']
            assert 'coreSha256=' + source['core_sha256'].upper() in r['oracle']
            assert re.fullmatch('[0-9a-f]{64}', r['log_sha256'])
            assert r['flags'] == FLAGS
            command = r['command']
            cpu = cpu or command[2]
            assert cpu.isdecimal() and command[-1].isdecimal()
            assert command[:-1] == ['taskset', '-c', cpu, 'dotnet', rec['entry'] + '.dll',
                                    '--benchmarkName', 'P4Performance.' + case, '--job',
                                    'OutlierMode=DontRemove, IterationCount=24, IterationTime=250ms, WarmupCount=24',
                                    '--benchmarkId']
            begin, end = map(datetime.fromisoformat, (r['start'], r['end']))
            assert begin.tzinfo and begin < end and (previous is None or previous <= begin)
            previous = end
            for tag in ('Warmup', 'Actual', 'Result'):
                assert len(r[tag]) == 24 and min(r[tag]) > 0
            ops = r['operations']
            assert ops > 0 and all(r[k] >= 0 for k in ('gen0', 'gen1', 'gen2', 'allocated'))
            ns = [x / ops for x in r['Result']]
            yield dict(case=case, arm=arm, trial=trial, operations=ops, B_op=round(r['allocated'] / ops, 5),
                       ns_op=round(mean(ns), 5), docs_s=round(1e9 / mean(ns), 3), cv_pct=round(100 * stdev(ns) / mean(ns), 5))


def compare(rows):
    assert len(rows) == 80
    for case in sorted({r['case'] for r in rows}):
        arms = {(r['arm'], r['trial']): r for r in rows if r['case'] == case}
        assert set(arms) == set(ARMS)
        row = dict(case=case, native_control='.Native' in case,
                   noisy_runs=sum(r['cv_pct'] > 5 for r in arms.values()))
        for arm in ('bool', 'enum'):
            row[arm + '_B_op'] = round(median(arms[arm, i]['B_op'] for i in (1, 2)), 5)
        deltas = [100 * (arms['enum', i]['docs_s'] / arms['bool', i]['docs_s'] - 1) for i in (1, 2)]
        row['delta_B'] = round(row['enum_B_op'] - row['bool_B_op'], 5)
        row['first_pct'], row['second_pct'] = [round(delta, 5) for delta in deltas]
        row['rate_pct'] = round(median(deltas), 5)
        yield row


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--capture', nargs=2, type=Path, metavar=('SERIES', 'OUT'))
    parser.add_argument('--cpu', default='2')
    parser.add_argument('--base', type=Path, default=HERE.parent / 'await')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    if args.capture:
        capture(*args.capture, args.cpu)
    else:
        table = runpy.run_path(str(args.base / 'compare.py'))['table']
        records = list(verify(args.base, HERE / 'fixed'))
        table(HERE / 'fixed.csv', records, args.create)
        table(HERE / 'fixed-pairs.csv', list(compare(records)), args.create)
        print('PASS', len(records), 'single-tier measurements')
