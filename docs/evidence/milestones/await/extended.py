"""Validate the 96-warmup experiment and compare it to all 160 original 24-warmup launches."""
import argparse
import csv
from datetime import datetime
import json
from pathlib import Path
import re
import runpy
from statistics import median

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
DATA = HERE / 'extended'
CHECK = runpy.run_path(str(HERE / 'compare.py'))
TIERS = runpy.run_path(str(ROOT / 'tiers/verify.py'))
TRACE = TIERS['TRACE']


def records(folder, arm, n, trial):
    mode = 'off' if n == '10' else 'both'
    path = folder / 'data' / f'{arm}-{n}-async-{mode}-{trial}.jsonl'
    header, *items = map(json.loads, path.read_text().splitlines())
    return header, items


def images():
    path = DATA / 'images.csv'
    # CheckImages.cs compares complete files and method IL on the machine with the binaries.
    # Reconnect the results to the original launcher and preflight hashes in the portable report.
    with path.open() as f:
        evidence = list(csv.DictReader(f))
    assert len(evidence) == 16
    index = {(r['target'],r['arm'],int(r['trial']),r['role']):r for r in evidence}
    assert len(index) == len(evidence)
    seen = {}
    for n, arm, trial in CHECK['ORDER']:
        short, _ = records(HERE, arm, n, trial)
        long, _ = records(DATA, arm, n, trial)
        for role in ['core','host']:
            r = index.pop((n,arm,trial,role))
            a, b = r['short_sha256'], r['long_sha256']
            assert a == short[role + '_sha256'] and b == long[role + '_sha256']
            assert int(r['bytes']) > 0 and int(r['method_count']) > 0
            assert all(re.fullmatch('[0-9a-f]{64}', r[s]) for s in ['checked_sha256','il_sha256'])
            ids = (a,b,r['checked_sha256'],r['il_sha256'],r['method_count'])
            assert seen.setdefault((n,arm,role),ids) == ids
            if n == '11':
                assert a == b == r['checked_sha256'] and r['different_bytes'] == '0'
                assert r['short_job'] == r['long_job'] == ''
            else:
                assert a != b and 0 < int(r['different_bytes']) <= 78
                assert r['short_job'] == 'GPEMZI' and r['long_job'] == 'NGITTS'
    assert not index


def matched(folder, ref):
    images()
    first = CHECK['summarize'](folder, ref)
    extended = CHECK['summarize'](folder, ref, folder=DATA, warmups=96)
    names = ['head', 'tree', 'parent_host_sha256', 'engine_sha256']
    for n, arm, trial in CHECK['ORDER']:
        old, _ = records(HERE, arm, n, trial)
        new, _ = records(DATA, arm, n, trial)
        assert all(old[k] == new[k] for k in names)
        assert datetime.fromisoformat(old['end']) < datetime.fromisoformat(new['start'])
        assert old['log_sha256'] != new['log_sha256']
    lookup = {(r['runtime'],r['stage'],r['trial'],r['family'],r['method'],r['parameters']):r for r in first}
    assert len(lookup) == len(first) == len(extended) == 160
    changes = []
    for b in extended:
        a = lookup.pop((b['runtime'],b['stage'],b['trial'],b['family'],b['method'],b['parameters']))
        assert all(a[k] == b[k] for k in ('common_sha256', 'native_sha256', 'unit', 'document_units'))
        row = {k:a[k] for k in ['runtime', 'stage', 'trial', 'family', 'method', 'parameters']}
        for k in ['B_op', 'mean_ns', 'docs_s', 'cv_pct', 'actual_movement_pct', 'low_n_or_high_cv']:
            row['short_' + k], row['long_' + k] = a[k], b[k]
        row['warmup_rate_pct'] = round(100 * (b['docs_s'] / a['docs_s'] - 1), 5)
        changes.append(row)
    assert not lookup
    return extended, changes


def windows(n, arm):
    original, observations = records(DATA, arm, n, 1)
    mode = arm if n == '10' else 'both'
    source = DATA / (n + '-' + arm)
    assert {f.name for f in source.glob('*.json')} == {mode + '-' + case + '.json' for case in TRACE['CASES']}
    for case in TRACE['CASES']:
        report = json.loads((source / (mode + '-' + case + '.json')).read_text())
        assert (report['case'], report['mode'], report['product'], report['EventsLost']) == (case, mode, original['head'], 0)
        assert report['source_log_sha256'] == original['log_sha256'] and report['cpu'] == '2'
        assert all(re.fullmatch('[a-f0-9]{64}', report[k]) for k in ('log_sha256', 'trace_sha256'))
        args = report['command']
        if n == '10':
            assert report['tiered'] is True
            assert re.fullmatch(r'System[.]Text[.]Xml[.]Benchmarks-Job-[A-Z0-9]+-1[.]dll', args[0])
            assert args[1::2] == ['--benchmarkName', '--job', '--benchmarkId']
        else:
            assert args[0] == TRACE['APP'] + '.dll'
            assert args[1::2] == ['--benchmarkName', '--job', '--diagnoserRunMode', '--benchmarkId']
            assert args[6] == '3'
        assert args[2] == 'P4Performance.' + case and args[-1].isdecimal()
        assert args[4] == 'OutlierMode=DontRemove, IterationCount=24, IterationTime=250ms, WarmupCount=96'
        names = [name if name != TRACE['APP'] else args[0][:-4] for name in TRACE['NAMES']]
        assert report['Modules'] == {name:original[role + '_sha256'] for role, name in
                                     zip(['core','host','entry','engine'], names, strict=True)}
        workload, = [r for r in observations if r['family'] + '.' + r['method'] == case]
        assert 'sha256=' + workload['common_sha256'] in report['oracle']
        assert 'coreSha256=' + original['core_sha256'].upper() in report['oracle']
        for row in TIERS['windows'](report, case, mode, names, warmups=96):
            yield dict(runtime=original['runtime'], arm=arm, **row)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--micro', type=Path, default=ROOT / 'micro')
    parser.add_argument('--history', type=Path, default=ROOT.parent / 'p7-p12')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    trials, moves = matched(args.micro, args.history / 'post-warm.csv')
    pairs = list(CHECK['comparison'](trials))
    intervals = [row for n in ('10', '11') for arm in ('bool','enum') for row in windows(n, arm)]
    assert len(intervals) == 16 * 120
    for name, data in [('trials', trials), ('moves', moves), ('pairs', pairs), ('events', intervals)]:
        CHECK['table'](DATA / (name + '.csv'), data, args.create)
    for version in ('10.0.8','11.0.1'):
        rows = [r for r in pairs if r['runtime'] == version and not r['native_control']]
        stable = [r for r in rows if not r['noisy_runs']]
        assert len(rows) == 18
        active = [r for r in intervals if r['runtime'] == version and r['stage'] == 'actual']
        print(version, 'CV over 5% of 80', sum(r['long_low_n_or_high_cv'] for r in moves if r['runtime'] == version),
              'stable library cases', len(stable), 'of 18, median %', median(r['docs_s_pct'] for r in stable) if stable else 'n/a',
              'Tier 1 loads', sum(r['during_tier1'] for r in active), 'of which in core', sum(r['during_core_tier1'] for r in active))
    print('PASS 160 extended launches, 40 revision pairs and 1,920 windows across 16 traces')
