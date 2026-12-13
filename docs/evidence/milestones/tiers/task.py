"""Match .NET 10 tiering diagnostics to the retained first Task comparison on both arms."""
import argparse
import json
from pathlib import Path
import re
import runpy

HERE = Path(__file__).resolve().parent
COMMON = runpy.run_path(str(HERE / 'verify.py'))
TRACE = COMMON['TRACE']


def diagnostic(data, base, arm, tiered, case):
    key = arm + ('-' if tiered else '-single-') + case
    report = json.loads((data / (key + '.json')).read_text())
    run, *rows = map(json.loads, (base / 'data' / (arm + '-10-async-off-1.jsonl')).read_text().splitlines())
    assert (run['stage'], run['trial'], run['engine'], run['runtime']) == (arm, 1, '0.15.8', '10.0.8')
    assert (report['case'], report['mode'], report['product'], report['EventsLost']) == (case, arm, run['head'], 0)
    assert report['source_log_sha256'] == run['log_sha256'] and report['tiered'] is tiered
    assert all(re.fullmatch('[a-f0-9]{64}', report[k]) for k in ('log_sha256', 'trace_sha256'))
    command = report['command']
    assert re.fullmatch(r'System[.]Text[.]Xml[.]Benchmarks-Job-[A-Z0-9]+-1[.]dll', command[0])
    assert command[1::2] == ['--benchmarkName', '--job', '--benchmarkId']
    assert command[2] == 'P4Performance.' + case
    assert command[4] == 'OutlierMode=DontRemove, IterationCount=24, IterationTime=250ms, WarmupCount=24'
    assert command[6].isdecimal()
    names = [n if n != TRACE['APP'] else command[0][:-4] for n in TRACE['NAMES']]
    assert report['Modules'] == {name:run[role + '_sha256'] for role, name in
                                 zip(['core', 'host', 'entry', 'engine'], names)}
    workload, = [r for r in rows if r['family'] + '.' + r['method'] == case]
    assert 'sha256=' + workload['common_sha256'] in report['oracle']
    assert 'coreSha256=' + run['core_sha256'].upper() in report['oracle']
    if not tiered:
        tiers = {e['Tier'] for w in report['Rounds'] for e in w['Tiers']}
        assert tiers == {'Optimized'}, f'Unexpected tier with tiering disabled: {tiers}'
    for row, window in zip(COMMON['windows'](report, case, arm, names), report['Rounds'], strict=True):
        row['tiered'] = tiered
        row['interval_ms'] = round(window['End'] - window['Start'], 6)
        row['observed_ns_per_op'] = round((window['End'] - window['Start']) * 1e6 / window['Operations'], 5)
        yield row


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--base', type=Path, default=HERE.parent / 'await')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    comparison = runpy.run_path(str(args.base / 'compare.py'))
    events = HERE / 'task'
    expected = set()
    rows = []
    for arm in ('bool', 'enum'):
        for tiered in (True, False):
            for case in (TRACE['CASES'] if tiered else TRACE['CASES'][::2]):
                expected.add(arm + ('-' if tiered else '-single-') + case)
                rows.extend(diagnostic(events, args.base, arm, tiered, case))
    assert len(rows) == 576 and {p.stem for p in events.glob('*.json')} == expected
    comparison['table'](HERE / 'task.csv', rows, args.create)
    print('PASS', len(rows), 'Task iteration windows')
