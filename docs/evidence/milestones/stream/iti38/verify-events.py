"""Verify the separate ITI-38 tiering controls and the runtime windows. Exclude traced times from comparisons."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import runpy
import shutil
from statistics import median

HERE = Path(__file__).resolve().parent
E = runpy.run_path(str(HERE / 'events.py'))
M, V, HOST, digest = (E[k] for k in ('M', 'V', 'HOST', 'digest'))
SETS = ['untraced', 'diagnostic']
TARGETS = ['System.Text.Xml', 'System.Text.Xml.CoreWCF', 'CoreWCF.Primitives', 'CoreWCF.Http',
           'System.Text.Xml.IntegrationBenchmarks', 'System.Text.Xml.Healthcare.Contracts']
PIN = 'a391136701a6ce9f5d18af2adbcb064b46b73a8a6d42d51f24e68c17f2ce56bf'


def capture(folders, out):
    out.mkdir()
    rows = []
    for label, folder in zip(SETS, folders, strict=True):
        path = folder / 'sessions.json'
        rec = json.loads(path.read_text())
        shutil.copyfile(path, out / (label + '.json'))
        if label == 'diagnostic':
            assert digest(folder / 'source' / E['METRICS']) == PIN
            assert digest(folder / 'build.log') == rec['build']['build']
            assert digest(folder / 'ReadEvents/bin/Release/net11.0/ReadEvents.dll') == rec['build']['parser']
            for count in ('short', 'long'):
                assert digest(folder / count / HOST) == rec['build']['driver']
        for run in rec[label]:
            tag = '{trial}-{arm}'.format(**run)
            log, csv = [folder / label / (tag + ext) for ext in ('.log', '.csv')]
            assert digest(csv) == run['csv'] and digest(log) == run['log']
            assert log.read_text().count('[PASS]') == 15
            group = V['read'](csv)
            assert len(group) == 69 and V['encode'](group) == csv.read_bytes()
            rows.extend(dict(series=label, trial=run['trial'], arm=run['arm'], **r) for r in group)
            if label == 'diagnostic':
                assert digest(folder / label / (tag + '.nettrace')) == run['trace']
                shutil.copyfile(folder / label / (tag + '.json'), out / (tag + '.json'))
    V['publish'](out / 'trials.csv', rows, True)


def windows(path, run, files, cases):
    assert digest(path) == run['events']
    assert re.fullmatch('[0-9a-f]{64}', run['trace'])
    info = json.loads(path.read_text())
    assert info['EventsLost'] == 0
    assert info['Modules'] == {name:files[name + '.dll'] for name in TARGETS}
    assert len(info['Windows']) == 9
    setting = M['COUNTS'][run['arm'].split('-')[1]]
    previous = 0
    for i, part in enumerate(info['Windows']):
        mode, phase = V['MODES'][i // 3], i % 3 + 1
        assert part['Mode'] == mode and part['Phase'] == phase
        assert part['Before'] == (setting if phase < 3 else 200)
        assert part['After'] == (setting if phase == 1 else 200)
        assert previous <= part['Start'] < part['End']
        if phase != 1:
            assert part['Start'] == previous
        previous = part['End']
        loads = part['Loads']
        assert len(loads) == len({(x['Assembly'], x['Tier']) for x in loads})
        assert all(x['Count'] > 0 and x['Tier'] and x['Assembly'] for x in loads)
        assert all(d in (0, 1, 2) for d in part['Collections'])
        assert all(t['Goal'] >= 0 and t['Reason'] for t in part['Changes'])
        tier1 = [x for x in loads if x['Tier'].startswith('OptimizedTier1')]
        if run['arm'].startswith('off-'):
            assert not tier1
        if phase == 3:
            assert part['End'] - part['Start'] + .51 >= float(cases[mode]['elapsed_s']) * 1000
        yield dict(trial=run['trial'], arm=run['arm'], mode=mode, phase=['warmup', 'gap', 'measured'][phase-1],
                   requests=[setting, 0, 200][phase-1], method_loads=sum(x['Count'] for x in loads),
                   optimized_tier1=sum(x['Count'] for x in tier1),
                   tier1_library=sum(x['Count'] for x in tier1 if x['Assembly'] in TARGETS[:2]),
                   tier1_wcf=sum(x['Count'] for x in tier1 if x['Assembly'] in TARGETS[2:4]),
                   tier1_driver=sum(x['Count'] for x in tier1 if x['Assembly'] in TARGETS[4:]),
                   thread_adjustments=len(part['Changes']), gc_starts=len(part['Collections']),
                   gen2_starts=part['Collections'].count(2))


def validate(archive, out):
    prior = archive / 'sessions.json'
    assert digest(prior) == 'b5cd94cc98c8b9d93ee43b17db2c2af5fb49e154737955d924618c33ece68347'
    old = json.loads(prior.read_text())
    reference = {V['key'](r):r for r in V['read'](archive / 'trials.csv')
                 if r['trial'] == '1' and r['arm'] == 'short'}
    assert len(reference) == 69
    rows = V['read'](out / 'trials.csv')
    assert len(rows) == 1656 and sum(int(r['requests']) for r in rows) == 262152
    assert V['encode'](rows) == (out / 'trials.csv').read_bytes()
    source = iter(rows)
    end = datetime.fromisoformat(old['runs'][-1]['end'])
    events, focus = [], {}
    for label in SETS:
        trace = label == 'diagnostic'
        rec = json.loads((out / (label + '.json')).read_text())
        assert rec['prior'] == digest(prior) and rec['providers'] == E['PROVIDERS']
        if trace:
            build = rec['build']
            assert build['metrics_before'] == E['BASE'] and build['metrics_after'] == PIN
            assert build['warmup'] == old['build']['after']
            assert build['driver'] not in (old['changed'], old['unmodified'][HOST])
            assert all(re.fullmatch('[0-9a-f]{64}', v) for v in build.values())
            files = {**old['unmodified'], HOST:build['driver']}
        for run, (trial, arm) in zip(rec[label], E['schedule'](trace), strict=True):
            start, stop = (datetime.fromisoformat(run[k]) for k in ('start', 'end'))
            assert end <= start < stop
            end = stop
            assert (trial, arm) == (run['trial'], run['arm'])
            assert re.fullmatch('[0-9a-f]{64}', run['log'])
            assert run['flags'] == dict(old['flags'], DOTNET_TieredCompilation='1' if arm.startswith('on-') else '0')
            group = [next(source).copy() for _ in range(69)]
            assert {V['key'](r) for r in group} == set(reference)
            for row in group:
                assert (row.pop('series'), row.pop('trial'), row.pop('arm')) == (label, str(trial), arm)
                V['validate'](row)
                original = reference[V['key'](row)]
                for field in ('runtime', 'commit', 'requests', 'request_bytes', 'response_bytes'):
                    assert original[field] == row[field]
            assert V['digest'](V['encode'](group)) == run['csv']
            samples = {r['mode']:r for r in group if r['suite'] == 'tefca-corewcf' and r['workload'] == 'iti38-50'}
            assert set(samples) == set(V['MODES'])
            if trace:
                events.extend(windows(out / f'{trial}-{arm}.json', run, files, samples))
            else:
                for mode, r in samples.items():
                    focus[trial, arm, mode] = r
    assert len(events) == 72 and len(focus) == 48 and next(source, None) is None
    return events, focus


def summary(focus):
    for tier in ('on', 'off'):
        for mode in V['MODES']:
            row = dict(tiering=tier, mode=mode)
            for metric in ('managed_b_per_req', 'requests_per_second', 'p95_ms', 'p99_ms'):
                short, long = [[float(focus[i, tier + '-' + arm, mode][metric]) for i in range(1,5)]
                               for arm in ('short', 'long')]
                ratios = [b/a for a,b in zip(short, long, strict=True)]
                row[metric + '_short'] = round(median(short), 6)
                row[metric + '_long'] = round(median(long), 6)
                row[metric + '_pair_pct'] = round((median(ratios) - 1) * 100, 5)
                row[metric + '_higher'] = sum(v > 1 for v in ratios)
            yield row


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--archive', type=Path, default=HERE)
    parser.add_argument('--out', type=Path, default=HERE / 'control')
    parser.add_argument('--capture', type=Path, nargs=2, metavar=('TIMES', 'TRACES'))
    args = parser.parse_args()
    if args.capture:
        capture(args.capture, args.out)
    events, focus = validate(args.archive, args.out)
    V['publish'](args.out / 'events.csv', events, bool(args.capture))
    V['publish'](args.out / 'summary.csv', list(summary(focus)), bool(args.capture))
