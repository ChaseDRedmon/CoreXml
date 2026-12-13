"""Render the allocation and timing comparisons from the verified benchmark tables."""
import argparse
import csv
from pathlib import Path
import runpy
from statistics import median

HERE = Path(__file__).resolve().parent
RENDER = runpy.run_path(str(HERE.parent / 'render.py'))
STAGES = {'prior':'Before #584', 'pre':'At #587', 'post':'P7/P12', 'combined':'Combined', 'stream':'Streaming'}
PAIRS = [('prior','pre'), ('pre','post'), ('post','combined'), ('combined','stream'), ('prior','stream')]
ALL = PAIRS + [('pre','stream'), ('post','stream'), ('prior','combined')]


def read(file):
    with (HERE / file).open(newline='') as f:
        return list(csv.DictReader(f))


def label(row):
    parameters = ' ' + row['parameters'] if row['parameters'] else ''
    return '`' + row['family'] + '.' + row['method'] + parameters + '`'


def integer(number):
    return f'{float(number):,.0f}' if float(number).is_integer() else f'{float(number):,.2f}'


def all_stages():
    def identity(r):
        return tuple(r[k] for k in ('runtime', 'family', 'method', 'parameters'))

    history = [r for r in read('history.csv') if r['scope'] == 'full']
    fresh = [r for r in read('../stream/serializer/changes.csv') if r['scope'] == 'full']
    change = {identity(r):r for r in fresh}
    assert len(history) == len(change) == len(fresh) == 744
    approved = {(r['stage'],identity(r)):r['low_n_or_high_cv'] == 'False' for r in read('full.csv')}
    final = {identity(r):r['low_n_or_high_cv'] == 'False' for r in read('../stream/serializer/full.csv')}
    assert len(approved) == 2946 and len(final) == 744
    for row in history:
        idx = identity(row)
        last = change.pop(idx)
        for tag in ('B_op', 'mean_ns', 'cv_pct', 'retained_n'):
            assert last['combined_' + tag] == row['combined_' + tag]
            row['stream_' + tag] = last['stream_' + tag]
        # The final comparison verified all hashes against the combined driver.
        # Carry forward exclusions on every earlier interval that a comparison crosses.
        for stage in ('prior', 'pre', 'post', 'combined'):
            key = stage + '_to_stream'
            for field in ('_B_change', '_mean_pct', '_both_pass_n_cv'):
                row[key + field] = ''
            if not last['unit']:
                continue
            if stage == 'pre':
                if not row['pre_to_post_B_change'] or not row['post_to_combined_B_change']:
                    continue
            elif stage != 'combined' and not row[stage + '_to_combined_B_change']:
                continue
            row[key + '_B_change'] = str(int(row['stream_B_op']) - int(row[stage + '_B_op']))
            if stage == 'pre' and row['limit'].startswith('potential'):
                continue
            ratio = float(row['stream_mean_ns']) / float(row[stage + '_mean_ns'])
            row[key + '_mean_pct'] = round((ratio - 1) * 100, 4)
            ok = approved[stage, idx] and final[idx]
            row[key + '_both_pass_n_cv'] = str(ok)
            if stage == 'combined':
                assert last['B_change'] == row[key + '_B_change']
                assert last['both_pass_n_cv'] == str(ok) and float(last['mean_pct']) == row[key + '_mean_pct']
            row[key + '_mean_pct'] = str(row[key + '_mean_pct'])
    assert not change
    return history


def mini_summary():
    rows = all_stages()
    assert len(rows) == 744
    out = []
    for runtime in ('11.0.1','10.0.8'):
        block = [r for r in rows if r['runtime'] == runtime]
        assert len(block) == 372
        for a,b in ALL:
            key = a + '_to_' + b
            sizes = [float(r[key+'_B_change']) for r in block if r[key+'_B_change']]
            times = [float(r[key+'_mean_pct']) for r in block if r[key+'_mean_pct'] and r[key+'_both_pass_n_cv'] == 'True']
            assert 0 < len(times) <= len(sizes)
            out.append([runtime, STAGES[a]+' → '+STAGES[b], len(sizes), sum(b<0 for b in sizes),
                        sum(b==0 for b in sizes), sum(b>0 for b in sizes), len(times), f'{median(times):+.2f}%'])
    lines = ['# Serializer comparisons', '',
             'The full sweep includes the native controls and all serializer modes. Each allocation column '
             'counts benchmark cases. The time change is the median of the percentage changes in mean ns/op '
             'for the eligible pairs. Lower values mean less time. Each case has equal weight. '
             'The mix of payloads and operations in a service can differ substantially.', '',
             *RENDER['table'](['Runtime','Comparison','B/op pairs','Lower','Equal','Higher','Time pairs','Median Δ time'],out,2),
             '', 'We keep allocation comparisons when the case identities and input and output checks match. '
             'Timing also requires at least 12 retained samples in both runs, a sample coefficient of variation '
             'no greater than 5% in each, and no known measurement overlap. Those cutoffs flag noisy cases. '
             'They do not establish statistical significance. The [history](history.csv) and [latest comparisons](../stream/serializer/changes.csv) explain gaps, '
             'including the changed benchmark callback, native EOF check, new cases and cases without a single wire size.', '',
             'Combined is `fc8ac49` on #655. Streaming is `42e0f4a` on #664, including the Task await change. '
             'All measured iterations, including those flagged for variation, remain in the [run data](README.md).', '']
    for runtime in ('11.0.1','10.0.8'):
        lines += ['## Allocation changes on .NET ' + runtime, '',
                  'The table includes every case with a nonzero comparable allocation change in at least '
                  'one successive interval or from before #584 to the streaming revision. A dash marks a missing or excluded pair. The last five columns are changes '
                  'in B/op. See [the first eight runs](full.csv) and [the last two runs](../stream/serializer/full.csv) for the original measurements.', '']
        changes = []
        for r in rows:
            if r['runtime'] != runtime:
                continue
            diff = [r[a + '_to_' + b + '_B_change'] for a,b in PAIRS]
            if any(x and float(x) for x in diff):
                def format_delta(value):
                    if not value:
                        return '—'
                    return ('+' if float(value) > 0 else '') + integer(value)
                changes.append([label(r), *[integer(r[s + '_B_op']) if r[s + '_B_op'] else '—' for s in STAGES],
                                *[format_delta(x) for x in diff]])
        if changes:
            lines += [*RENDER['table'](['Case', *STAGES.values(),'Δ through #587','Δ P7/P12','Δ combined','Δ streaming','Δ overall'],
                                       changes), '']
        else:
            lines += ['All eligible allocations matched.', '']
    return lines


def async_table():
    pairs = read('async-pairs.csv')
    assert len(pairs) == 20
    rows = []
    for r in pairs:
        timing = [f"{float(r['off_to_both_' + k + '_pct']):+.2f}%" for k in ('mean_ns','actual_last4_ns')]
        rows.append([label(r), *[integer(r[m+'_B_op']) for m in ('off','core','both')],
                     r['off_to_both_lower_B']+'/6', *timing, r['off_to_both_lower_mean_ns']+'/6',
                     ' / '.join(r[m+'_cv_above_5'] for m in ('off','core','both'))])
    return ['## .NET 11 runtime async', '',
            'Off uses compiler state machines. Core selects runtime async for System.Text.Xml alone. '
            'Both enables it for the library and the benchmark host. We rotated the order through all six '
            'permutations. B/op is the median for each mode. The remaining changes compare Off to Both in '
            'matched trials. A negative time change means that Both finished sooner. The last column counts '
            'trials flagged for timing variation by mode in the same order.', '',
            *RENDER['table'](['Case','Off B/op','Core B/op','Both B/op','Fewer B','Δ mean time','Δ last 4',
                              'Faster mean','Flags'],rows), '',
            'The paired timing changes are medians of six percentage changes. Each trial uses 24 warmups '
            'and 24 measured iterations. The last-four comparison uses raw workload medians for the final '
            'four measured iterations. The mean uses the overhead-adjusted results. See [all paired '
            'changes](async-pairs.csv), [all trials](async.csv) and [separate JIT events](../tiers/events.csv). '
            'The trace runs are separate from the timed trials.']


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    RENDER['publish'](HERE / 'changes.md', mini_summary() + async_table(), args.create)
