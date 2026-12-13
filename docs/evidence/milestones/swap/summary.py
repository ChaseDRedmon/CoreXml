"""Summarize the single-assembly CoreWCF experiment for every SOAP workload."""
import argparse
from statistics import geometric_mean
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent
R = runpy.run_path(str(HERE.parent / 'render.py'))
V = R['STUDY']
ARMS = ('base','attributes','numbers')


def values(data, key):
    def pretty(row):
        value = float(row[key])
        return f'{value:,.0f}' if key == 'managed_b_per_req' and value.is_integer() else f'{value:,.1f}'
    return ' → '.join(pretty(data[arm]) for arm in ARMS)


def ratios(rows, key):
    parts = [float(r['after_'+key])/float(r['before_'+key]) for r in rows]
    assert parts
    return f'{geometric_mean(parts)-1:+.2%}'


def tables():
    medians, changes = R['read'](HERE / 'medians.csv'), R['read'](HERE / 'changes.csv')
    assert len(medians) == len(changes) == 504
    out = ['# Holding the HTTP host constant', '',
           'The matched experiment changes only `System.Text.Xml.CoreWCF.dll` within each target. '
           'Its three values per cell run from the combined milestone adapter `fc8ac49` through '
           'corrected attribute reuse `e3d4525` to the selected numeric implementation `455eb8b`. '
           'All runs use the original P7/P12 inputs and retain application quotas.', '',
           'We tested the 12 SOAP workloads plus 16 other healthcare workloads as controls. '
           'Both runtimes ran each of the six adapter orders once. Across the 72 suite processes, '
           'the [3,024 observations](trials.csv) include native, reflection and source generation. '
           'The startup checks confirmed the loaded assemblies in separate processes. See the '
           '[receipts](receipts.json) and [method](../method.md).', '',
           'Each summary row reports the geometric mean of the per-workload median ratios, expressed '
           'as a percentage change. Lower B/request and higher req/s are favorable. Native SOAP '
           'and non-SOAP measurements give a sense of background variation. The managed allocation '
           'counter covers both client and server work. This comparison has no standalone MVC order suite.', '']
    for n in ('11','10'):
        runtime = V['VERSIONS'][n]
        totals = [r for r in changes if r['runtime'] == runtime and (r['before'],r['after']) == ('base','numbers')]
        assert len(totals) == 84
        head = []
        for soap in (True, False):
            for mode in V['MODES']:
                group = [r for r in totals if r['mode'] == mode and r['suite'].endswith('corewcf') == soap]
                assert len(group) == (12 if soap else 16)
                head.append(['SOAP' if soap else 'Non-SOAP control', R['MODE_NAMES'][mode], len(group),
                             ratios(group, 'managed_b_per_req'), ratios(group, 'requests_per_second')])
        out += ['## ' + runtime, '',
                *R['table'](['Scope', 'Mode', 'Cases','Δ B/request','Δ req/s'], head, 2), '',
                'The following tables show the median across six trials for each metric. The percentages '
                'compare the selected reader to the combined adapter. Counts compare those two readers '
                'within each repetition. They indicate the direction of the six results. [Changes by step](changes.csv) '
                'also include the median paired differences. [Medians and ranges](medians.csv) include latency and collections.', '']
        for mode in reversed(V['MODES']):
            detail = []
            for row in totals:
                if row['mode'] != mode or not row['suite'].endswith('corewcf'):
                    continue
                key = V['key'](row)
                data = {r['adapter']:r for r in medians if r['runtime'] == runtime and V['key'](r) == key}
                assert set(data) == set(ARMS)
                detail.append([R['SUITES'][key[0]][0], R['workload'](key),
                               values(data, 'managed_b_per_req'), values(data, 'requests_per_second'),
                               f"{float(row['managed_b_per_req_pct']):+.2f}%", row['managed_b_per_req_lower']+'/6',
                               f"{float(row['requests_per_second_pct']):+.2f}%", row['requests_per_second_higher']+'/6'])
            assert len(detail) == 12
            out += ['### ' + R['MODE_NAMES'][mode] + ' on ' + runtime, '',
                    *R['table'](['Pipeline', 'Operation', 'B/request', 'Requests/s', 'Δ B', 'Lower B', 'Δ rate', 'Faster'],
                                detail, 2), '']
    return out


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    R['publish'](HERE / 'README.md', tables(), args.create)
