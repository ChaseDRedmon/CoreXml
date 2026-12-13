"""Render the project tables from verified receipts. See README.md for the exact command order."""
import argparse
import csv
import hashlib
from pathlib import Path
import runpy
from statistics import geometric_mean

HERE = Path(__file__).resolve().parent
PROJECT = HERE.parents[2]
MICRO = HERE / 'micro'
PIPE = HERE / 'pipelines'
ATTR = HERE / 'attributes'
NUM = HERE / 'numbers'
LAST = runpy.run_path(str(NUM / 'verify.py'))
STREAM = runpy.run_path(str(HERE / 'stream/http.py'))
TASK = runpy.run_path(str(HERE / 'await/http.py'))
FOLLOWUP = runpy.run_path(str(ATTR / 'verify.py'))
STUDY = runpy.run_path(str(PIPE / 'verify.py'))
VERSIONS, MODES = STUDY['VERSIONS'], STUDY['MODES']
MODE_NAMES = dict(zip(MODES, ('Native', 'Reflection', 'Source generation'), strict=True))
SUITES = {
    'aspnetcore': ('MVC', 'ASP.NET Core MVC'),
    'corewcf': ('CoreWCF', 'CoreWCF SOAP 1.1'),
    'tefca-aspnetcore': ('TEFCA MVC', 'TEFCA on ASP.NET Core'),
    'tefca-corewcf': ('TEFCA CoreWCF', 'TEFCA on CoreWCF SOAP 1.2'),
    'cq-aspnetcore': ('Carequality MVC', 'Carequality on ASP.NET Core'),
    'cq-corewcf': ('Carequality CoreWCF', 'Carequality XUA on CoreWCF SOAP 1.2'),
    'fhir-aspnetcore': ('FHIR MVC', 'FHIR R4 on ASP.NET Core'),
    'fhir-httpclient': ('FHIR client', 'FHIR R4 HTTP client')
}
STAGES = {'p9': 'P9', 'prior': 'Before #584', 'pre': 'At #587', 'post': 'After P7/P12'}
OPERATIONS = [('Write to `byte[]`', 'FlatBench', 'Write'), ('Write to borrowed `Stream`', 'BorrowedFlatBench', 'Write'),
              ('Read from `byte[]`', 'FlatBench', 'Read'), ('Read from borrowed `Stream`', 'BorrowedFlatBench', 'Read')]
P4 = '60c9ab47821a5c331a5704e266397fbc0bc0fb5d9828d7aaf4d0cc74b5ba8cc1'
LINK = 'docs/evidence/milestones/'
PREVIOUS_README = '77c0740d561b2fe64199058216131bfe84c9c762b6003b931c1ac5715b1ea0fb'


def table(header, rows, labels=1):
    def markdown(fields):
        assert len(fields) == len(header)
        assert all('|' not in str(f) and '\n' not in str(f) for f in fields)
        return '| ' + ' | '.join(map(str, fields)) + ' |'
    return [markdown(header), markdown(['---'] * labels + ['---:'] * (len(header) - labels)),
            *(markdown(r) for r in rows)]


def read(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def workload(key):
    return f'`{key[1]}` {key[2]} ×{key[3]}'


def cell(row, separator=' / '):
    return f"{row['requests_per_second']:,.1f}{separator}{row['managed_b_per_req']:,.0f}"


def short(row):
    return f"{float(row['mean_ns']):,.1f} / {int(row['B_op']):,}"


def get_defaults(path, latest):
    rows = read(path)
    assert len(rows) == 128
    rows.extend(read(latest))
    assert len(rows) == 160
    assert all(r['scope'] == 'default' and r['trial'] == '1' and r['low_n_or_high_cv'] == 'False'
               and int(r['retained_n']) >= 12 and float(r['cv_pct']) <= 5 for r in rows)
    data = {(r['stage'], r['runtime'].split('.')[0], r['family'], r['method']): r for r in rows}
    assert len(data) == len(rows)
    assert all(r['document_units'] == '69' and r['unit'] == 'utf8-bytes' for r in rows)
    return data


def ordering(history):
    post = [r for r in read(history / 'e2e-medians.csv')
            if r['stage'] == 'post' and r['runtime'] == VERSIONS['11'] and r['mode'] == 'native']
    result = [STUDY['key'](r)[:-1] for k in SUITES for r in post if r['suite'] == k]
    assert len(set(result)) == len(result) == 38
    return result


def compare(pairs):
    values = list(pairs)
    assert len(values) == 38
    memory = [b['managed_b_per_req'] / a['managed_b_per_req'] for a, b in values]
    rate = [b['requests_per_second'] / a['requests_per_second'] for a, b in values]
    return [f'{sum(m < 1 for m in memory)}/38', f'{sum(r > 1 for r in rate)}/38',
            f'{geometric_mean(memory):.3f}×', f'{geometric_mean(rate):.3f}×']


def native_rows(title, data, order):
    return [[title, MODE_NAMES[mode],
             *compare((data[k + ('native',)], data[k + (mode,)]) for k in order)] for mode in MODES[1:]]


def flat_rows(defaults, n):
    return [[title, *[short(defaults['stream', n, family, mode + op])
                      for mode in ('Native', 'Reflection', 'GeneratedDefault')]]
            for title, family, op in OPERATIONS]


def pipeline_rows(data, keys):
    return [[SUITES[k[0]][0], workload(k), *[cell(data[k + (m,)]) for m in MODES]] for k in keys]


def protocol_rows(order, fresh):
    groups = [('ASP.NET Core MVC', 25, lambda key: key[0].endswith('aspnetcore')),
              ('CoreWCF SOAP 1.1', 5, lambda key: key[2] == 'SOAP'),
              ('CoreWCF SOAP 1.2', 7, lambda key: key[2] == 'SOAP12'),
              ('FHIR HTTP client', 1, lambda key: key[0] == 'fhir-httpclient')]
    assert all(sum(check(key) for _, _, check in groups) == 1 for key in order)
    for label, count, check in groups:
        keys = [key for key in order if check(key)]
        assert len(keys) == count
        row = [label, str(count)]
        for n in ('11', '10'):
            data = fresh['current' + n]
            memory, rate = [geometric_mean(data[k + ('stx-sourcegen',)][field] / data[k + ('native',)][field]
                                           for k in keys)
                            for field in ('managed_b_per_req', 'requests_per_second')]
            row += [f'{memory - 1:+.2%}', f'{rate:.2f}×']
        yield row


def readme(tree, defaults, order, old, combined, numeric, task, fresh):
    rows, evolution = [], []
    for n in ('11', '10'):
        rows.extend(native_rows(VERSIONS[n], fresh['current' + n], order))
        for mode in MODES[1:]:
            series = [old['prior', n], old['pre', n], old['post', n], combined['fixed' + n],
                      numeric['fixed' + n], task['fixed' + n], fresh['fixed' + n]]
            deltas = []
            for left, right in zip(series, series[1:]):
                pairs = [(left[k + (mode,)], right[k + (mode,)]) for k in order]
                ratios = [geometric_mean(b[metric] / a[metric] for a, b in pairs)
                          for metric in ['managed_b_per_req', 'requests_per_second']]
                deltas.append(' / '.join(f'{(r - 1) * 100:+.1f}%' for r in ratios))
            evolution.append([VERSIONS[n], MODE_NAMES[mode], *deltas])
    def same_inputs(stage, n, mode):
        a, b = old[stage, n], fresh['fixed' + n]
        keys = [k + (mode,) for k in order]
        return [100 * (geometric_mean(b[k][metric] / a[k][metric] for k in keys) - 1)
                for metric in ('managed_b_per_req', 'requests_per_second')]

    p9_bytes, p9_rate = same_inputs('p9', '10', 'stx-sourcegen')
    native_bytes, native_rate = same_inputs('p9', '10', 'native')
    prior_bytes, prior_rate = same_inputs('prior', '11', 'stx-sourcegen')
    pre_bytes, pre_rate = same_inputs('pre', '11', 'stx-sourcegen')
    post_bytes, post_rate = same_inputs('post', '11', 'stx-sourcegen')
    lines = ['## Measured performance', '',
             f'We measured **38 end-to-end XML workloads** per runtime on a Ryzen 9 5900X running Linux x64. '
             f'The latest [pipeline run]({LINK}README.md) includes [CoreWCF reader improvements]({LINK}numbers/README.md), '
             f'[Task await changes]({LINK}await/README.md) and [streaming numeric reads]({LINK}stream/README.md) at `{STREAM["PATCH"][0][:7]}`. '
             'Each run includes the client and the Kestrel server in one process. We tested the native XML serializer, '
             'System.Text.Xml reflection and source generation on each workload.', '',
             *table(['Runtime', 'Mode', 'Fewer B/request', 'Higher req/s', 'B/request vs native', 'Rate vs native'], rows, 2),
             '', 'Counts compare observed medians with the matching native XML control. '
             'Ratios are geometric means with equal weight per workload. '
             'For example, 0.40× allocation means 60% fewer managed bytes per request.', '',
             'Source generation compared with native XML on the updated inputs, including healthcare workloads '
             'in each applicable pipeline.', '',
             *table(['Pipeline', 'Cases', '.NET 11 B/request', '.NET 11 rate', '.NET 10 B/request', '.NET 10 rate'],
                    list(protocol_rows(order, fresh))), '',
             '### Changes on the same workloads', '',
             'Each cell shows **change in managed B/request / change in requests/s** across the 38 original workloads. '
             'Negative allocation and positive throughput changes are improvements. '
             'All revisions in this table use the original benchmark inputs. The last four columns cover the '
             'combined milestone work (#655), CoreWCF updates (#656 and #657), Task awaits (#659) and streaming reads (#663).', '',
             *table(['Runtime', 'Mode', 'Before #584 → #587', '#587 → P7/P12', 'P7/P12 → combined', 'Combined → SOAP updates',
                     'SOAP updates → Task awaits', 'Task awaits → Streaming reads'], evolution, 2), '',
             'With source generation on the original 38 inputs, the .NET 10 comparison with the previous '
             f'README (P9) was **{p9_bytes:+.2f}% managed bytes and {p9_rate:+.2f}% requests/s**. '
             f'Native XML moved {native_bytes:+.2f}% and {native_rate:+.2f}% respectively. '
             'P9 is one historical run. The newer numbers use medians of three runs. '
             'There is no matching .NET 11 run for P9.', '',
             'On .NET 11 with source generation, the final reader changed managed bytes/request and requests/s by '
             f'**{prior_bytes:+.2f}% / {prior_rate:+.2f}%** compared with the version before #584. '
             f'Against #587 the changes were **{pre_bytes:+.2f}% / {pre_rate:+.2f}%**. '
             f'Against the P7/P12 result they were **{post_bytes:+.2f}% / {post_rate:+.2f}%**. '
             f'The [workload breakdown]({LINK}README.md#how-much-changed-on-the-same-requests) '
             'shows which requests got faster and which ones saved memory.', '',
             f'[Compare individual workloads from P9 onward]({LINK}pipelines/history.md) or '
             f'[inspect the original P7/P12 results](docs/evidence/p7-p12/README.md). '
             f'These sequential runs include host variation. [We also alternated which build ran first]({LINK}stream/README.md#reversing-the-launch-order) '
             'when comparing P7/P12 with the latest build.', '',
             '### Serializer microbenchmarks', '',
             'Each cell shows **mean ns/op / allocated B/op** for a 69-byte XML document with BenchmarkDotNet '
             f'`DefaultJob` on the latest tree `{tree[:12]}`. For #659, the [async study]({LINK}await/README.md) still shows enough variation after 96 warmups to leave strict parity unresolved. '
             f'[See results by revision]({LINK}micro/flat.md) and [the full suite]({LINK}micro/README.md).', '']
    flat = [[VERSIONS[n], *r] for n in ('11', '10') for r in flat_rows(defaults, n)]
    lines += table(['Runtime', 'Operation', *MODE_NAMES.values()], flat, 2)
    lines += ['', '### Kestrel, ASP.NET Core and CoreWCF SOAP', '',
              'Each cell shows **requests/s / managed B per request** for the updated fixtures, using the median '
              'of three runs per metric. The label after × gives client concurrency. SOAP uses SOAP 1.1. '
              'SOAP12 uses SOAP 1.2 and WS-Addressing. FHIR `sync-50` includes client deserialization. '
              'All healthcare data are synthetic.', '',
              f'The main tables keep the original warmup counts. See the [two-second warmup comparison]({LINK}warmup/README.md) '
              f'for all 38 workloads and the [ITI-38 SOAP traces]({LINK}stream/iti38/README.md) '
              'for an example where optimized code loaded during measurement.', '',
              f'[Latency, GC and peak RSS]({LINK}stream/http/latency.md) · '
              f'[Payload sizes and fixture changes]({LINK}pipelines/sizes.md) · '
              f'[Trial data]({LINK}stream/http/trials.csv) · [Before the SOAP updates]({LINK}pipelines/latency.md)', '']
    header = ['Pipeline', 'Operation × concurrency', *MODE_NAMES.values()]
    for n in ('11', '10'):
        entries = pipeline_rows(fresh['current' + n], order)
        if n == '11':
            lines += ['#### ' + VERSIONS[n], '', *table(header, entries[:15], 2), '']
        lines += ['<details>', f"<summary>All {'23 healthcare' if n == '11' else '38 pipeline'} "
                  f"cases on {VERSIONS[n]}</summary>", '',
                  *table(header, entries[15:] if n == '11' else entries, 2), '', '</details>', '']
    data = fresh['current11']
    source = data['corewcf', 'order-1mb', 'SOAP', '1', 'stx-sourcegen']
    native = data['corewcf', 'order-1mb', 'SOAP', '1', 'native']
    mvc = data['tefca-aspnetcore', 'iti39-250k', 'POST', '1', 'stx-sourcegen']
    soap = data['tefca-corewcf', 'iti39-250k', 'SOAP12', '1', 'stx-sourcegen']
    lines += [f"On .NET 11.0.1 the 1 MiB CoreWCF order still allocated {source['managed_b_per_req'] / 1048576:,.2f} MiB "
              f"per round trip with source generation and {native['managed_b_per_req'] / 1048576:,.2f} MiB with native XML. "
              'The same case used '
              f"{source['peak_rss_kib'] / 1024:,.1f} MiB peak RSS with source generation and "
              f"{native['peak_rss_kib'] / 1024:,.1f} MiB with native serialization. "
              'These are process peaks from dedicated runs. [Estimate allocation traffic at your request rate]'
              f'({LINK}method.md#compare-workloads-offline) in the offline comparison. In the TEFCA `iti39-250k` case, source generation delivered '
              f"{mvc['mib_per_second']:,.2f} MiB/s over MVC and {soap['mib_per_second']:,.2f} MiB/s over CoreWCF SOAP 1.2. "
              'The rates include request and response bytes.', '',
              f'In a separate [CoreWCF buffer pool experiment]({LINK}warmup/soap/README.md), changing the server pool '
              'limit from 512 KiB to 8 MiB cut generated .NET 11 allocation on the 1 MiB SOAP order by 44.97%. '
              'Smaller orders saw less benefit. Check post-GC memory as well as bytes per request before changing a service.', '',
              f'The [seven-encoding study]({LINK}special/encodings.md) covers UTF-8, UTF-16, Latin-1, '
              'Windows-1252 and US-ASCII. The [healthcare and streaming studies]'
              f'({LINK}special/README.md) cover ITI-55, SOAP attachments, FHIR conversion and compression. '
              f'The [deferred callback check]({LINK}special/name/README.md) includes a later correction '
              'to the synthetic name model. The library source stayed unchanged.', '',
              f'[Measurement method]({LINK}method.md) · [Performance history](docs/PERFORMANCE.md)']
    return lines


def history_tables(order, old, combined, attributes, numeric, task, fresh):
    out = ['# End-to-end history on the original XML workloads', '',
           'The cells show **requests/s · managed B/request**. Combined is `fc8ac49`. The first attribute reuse prototype is `0204610`. '
           'The SOAP updates column includes both the attribute correction and numeric reuse at `455eb8b`. '
           'Task awaits is `2d8eb59`. The final two columns compare streaming reads at `42e0f4a` '
           'with the P7/P12 candidate. A negative byte change means less allocated memory. '
           'The fixtures, number of requests and payload lengths for each route match. '
           'P9 contributes a single historical .NET 10 run. Later values use per-metric medians from three runs.', '',
           'All five later revisions also use the P7/P12 harness here. The [new inputs](sizes.md) include changes to the '
           'healthcare messages. Their results are in the [project README](../../../../README.md#measured-performance) '
           'and [detail tables](../stream/http/latency.md). See [native controls](../stream/http/summary.csv), '
           '[runtime async comparisons](../stream/http/comparisons.csv), [per-run ranges](../stream/http/medians.csv), '
           '[the original combined run](latency.md) and the [paired follow-up](../stream/http/paired.csv).', '']
    for n in ('11', '10'):
        stages = {name: old[stage, n] for stage, name in STAGES.items() if (stage, n) in old}
        stages['Combined'] = combined['fixed' + n]
        stages['Initial attributes'] = attributes['fixed' + n]
        stages['SOAP updates'] = numeric['fixed' + n]
        stages['Task awaits'] = task['fixed' + n]
        stages['Streaming reads'] = fresh['fixed' + n]
        rows = [r for title, data in stages.items() for r in native_rows(title, data, order)]
        out += ['## ' + VERSIONS[n], '',
                *table(['Revision', 'Mode', 'Fewer B/request', 'Higher req/s', 'B/request vs native', 'Rate vs native'],
                       rows, 2), '',
                'Each ratio is the geometric mean of 38 workload ratios against the native control from that same '
                'revision and runtime. Counts compare observed medians.', '']
        for suite, (_, title) in SUITES.items():
            header = ['Workload', 'Mode', *stages.keys(), 'Δ B/request', 'Δ rate']
            rows = []
            for k in order:
                if k[0] != suite:
                    continue
                for m in MODES:
                    chain = [g[k + (m,)] for g in stages.values()]
                    assert len({(r['request_bytes'], r['response_bytes'], r['requests']) for r in chain}) == 1
                    a, b = old['post', n][k + (m,)], chain[-1]
                    diff = b['managed_b_per_req'] - a['managed_b_per_req']
                    rate = b['requests_per_second'] / a['requests_per_second'] - 1
                    rows.append([workload(k), MODE_NAMES[m], *[cell(r, ' · ') for r in chain],
                                 f'{diff:+,}' if diff else '0', f'{rate:+.1%}'])
            out += ['### ' + title + ' on ' + VERSIONS[n], '', *table(header, rows, 2), '']
    return out


def fmt(row, field, precision=0):
    value = row[field]
    return '—' if value == '' else f'{float(value):,.{precision}f}'


def lengths(row):
    return ' / '.join(fmt(row, name) for name in ('request_bytes', 'response_bytes'))


def sizes(order, fresh):
    out = ['# Payloads for the two end-to-end harnesses', '',
           'Each cell shows **request bytes / response bytes**. The paired runs on `fc8ac49`, `0204610`, `455eb8b`, `2d8eb59` and `42e0f4a` agreed on every size and count shown here. The original '
           'harness uses `df6ece1`, which has the same tree as `87a34ba`. The updated harness comes from the combined tree. The accompanying '
           '[history](history.md) holds the old workloads fixed, including FHIR. The [combined tables](latency.md) and [follow-up tables](../stream/http/latency.md) '
           'use the updated ones. A missing response size means the client test did not measure it. '
           'Equal lengths alone cannot establish identical document contents.', '']
    for n in ('11', '10'):
        rows = []
        for k in order:
            sizes_by_mode = {}
            for m in MODES:
                original, updated = [fresh[kind + n][k + (m,)] for kind in ('fixed', 'current')]
                assert original['requests'] == updated['requests']
                pair = lengths(original), lengths(updated), int(updated['requests'])
                sizes_by_mode.setdefault(pair, []).append(MODE_NAMES[m])
            for (before, after, count), names in sizes_by_mode.items():
                rows.append([SUITES[k[0]][0], workload(k), 'All' if len(names) == 3 else ', '.join(names),
                             f'{count:,}', before, after])
        out += ['## ' + VERSIONS[n], '',
                *table(['Pipeline', 'Workload', 'Mode', 'Requests/run', 'Original B', 'Updated B'], rows, 3), '']
    return out


def latency(order, fresh, revision):
    out = ['# End-to-end latency, allocation and GC', '',
           f'These measurements use the updated inputs on `{revision[:7]}`. The median of the three per-run percentiles summarizes '
           'each latency column. Small runs can have p99 close to the maximum. Header timing ends at '
           'response headers. Reported MiB/s includes requests and responses. The allocation counter covers '
           'client and server work in one process. Collection counts include higher-generation collections. '
           'Peak RSS is in MiB from a separate process for each large MVC or SOAP case. A dash means unavailable.', '',
           'See the [individual trials](trials.csv), [sizes and counts](../pipelines/sizes.md), '
           '[allocation and rate ranges](medians.csv) and [measurement method](../method.md).', '']
    header = ['Workload', 'Mode', 'B/request', 'Req/s', 'MiB/s', 'p50 ms', 'p95 ms', 'p99 ms',
              'Headers p50 ms', 'Gen 0 / 1 / 2 per 1k', 'Peak MiB']
    for n in ('11', '10'):
        out += ['## ' + VERSIONS[n], '']
        for suite, (_, title) in SUITES.items():
            rows = []
            for k in order:
                if k[0] != suite:
                    continue
                for m in MODES:
                    r = fresh['current' + n][k + (m,)]
                    gc = ' / '.join(fmt(r, f'gen{i}_per_1k', 2) for i in range(3))
                    peak = f"{r['peak_rss_kib'] / 1024:.1f}" if r['peak_rss_kib'] else '—'
                    rows.append([workload(k), MODE_NAMES[m], fmt(r, 'managed_b_per_req'),
                                 fmt(r, 'requests_per_second', 1), fmt(r, 'mib_per_second', 2),
                                 *[fmt(r, f, 4) for f in ('p50_ms', 'p95_ms', 'p99_ms', 'ttfb_p50_ms')], gc, peak])
            out += ['### ' + title + ' on ' + VERSIONS[n], '', *table(header, rows, 2), '']
    return out


def flat_history(defaults, evidence):
    path = evidence / 'p4-r3-defaultjob-summary.csv'
    assert hashlib.sha256(path.read_bytes()).hexdigest() == P4
    data = {(r['family'], r['method']): r for r in read(path) if r['family'] in ('FlatBench', 'BorrowedFlatBench')}
    assert len(data) == 16
    out = ['# Flat XML and borrowed streams', '',
           'Each cell shows **mean ns/op / managed B/op** for the 69-byte document. All columns use '
           'BenchmarkDotNet `DefaultJob`. P4 is the [published .NET 10.0.8 run](../../p4-r3-defaultjob-summary.csv) '
           'with SDK 10.0.300. See [job receipts](runs.csv) for the fresh runs and engine versions. '
           'The .NET 11 measurements use the benchmark project changes from #651 on the earlier product revisions.', '',
           'All [128 original](default.csv) and [32 streaming](../stream/serializer/default.csv) observations retained '
           'at least 12 samples with a coefficient of variation at or below 5%. No calibrated case needed a repeat. '
           'The .NET 10 combined native borrowed read includes a changed EOF check. '
           'The [numeric comparisons](history.csv) omit the affected deltas. The [final comparison](../stream/serializer/changes.csv) uses the same driver on the combined and streaming revisions.', '']
    for n in ('11', '10'):
        rows = []
        header = ['Operation', 'Mode', *(['P4'] if n == '10' else []),
                  'Before #584', 'At #587', 'After P7/P12', 'Combined', 'Streaming reads']
        for op, family, suffix in OPERATIONS:
            for prefix, name in [('Native', 'Native'), ('Reflection', 'Reflection'), ('GeneratedMetadata', 'Metadata'),
                                 ('GeneratedDefault', 'Source generation')]:
                index = (family, prefix + suffix)
                previous = data[index]
                r = [op, name]
                if n == '10':
                    assert previous['job'] == 'DefaultJob'
                    r.append(f"{float(previous['mean_ns']):,.1f} / {int(float(previous['managed_B_per_op'])):,}")
                for stage in ('prior', 'pre', 'post', 'combined', 'stream'):
                    entry = defaults[(stage, n) + index]
                    assert entry['common_sha256'].lower() == previous['common_utf8_sha256'].lower()
                    r.append(short(entry))
                rows.append(r)
        out += ['## ' + VERSIONS[n], '', *table(header, rows, 2), '']
    return out


def document(rows):
    return ('\n'.join(rows).rstrip() + '\n').encode()


def publish(path, rows, create):
    data = document(rows)
    if create:
        with path.open('xb') as f:
            f.write(data)
    assert data == path.read_bytes(), path
    print('PASS', path.name, hashlib.sha256(data).hexdigest())


def main(create):
    history = HERE.parent / 'p7-p12'
    old = STUDY['earlier'](history)
    combined, attributes = FOLLOWUP['paired'](old)
    _, numeric = FOLLOWUP['paired'](old, PIPE, NUM, patch=LAST['PATCH'])
    _, task = TASK['matched'](old)
    before_stream, fresh = STREAM['matched'](old)
    assert before_stream == task
    assert (MICRO / 'product.txt').read_text().splitlines() == FOLLOWUP['BASE']
    order = ordering(history)
    tree = STREAM['PATCH'][1]
    defaults = get_defaults(MICRO / 'default.csv', HERE / 'stream/serializer/default.csv')
    publish(PIPE / 'history.md', history_tables(order, old, combined, attributes, numeric, task, fresh), create)
    publish(PIPE / 'latency.md', latency(order, combined, FOLLOWUP['BASE'][0]), create)
    publish(ATTR / 'latency.md', latency(order, attributes, FOLLOWUP['PATCH'][0]), create)
    publish(NUM / 'latency.md', latency(order, numeric, LAST['PATCH'][0]), create)
    for study, data in [(TASK,task), (STREAM,fresh)]:
        latest = [line.replace('](../', '](../../') for line in latency(order, data, study['PATCH'][0])]
        publish(study['HTTP'] / 'latency.md', latest, create)
    publish(PIPE / 'sizes.md', sizes(order, fresh), create)
    publish(MICRO / 'flat.md', flat_history(defaults, HERE.parent), create)
    path = PROJECT / 'README.md'
    source = path.read_bytes()
    start = source.index(b'## Measured performance\n')
    end = source.index(b'## Capabilities at a Glance\n', start)
    rendered = document(readme(tree, defaults, order, old, combined, numeric, task, fresh)) + b'\n'
    if create:
        assert hashlib.sha256(source).hexdigest() == PREVIOUS_README
        path.write_bytes(source[:start] + rendered + source[end:])
    content = path.read_bytes()
    assert rendered == content[start:content.index(b'## Capabilities at a Glance\n', start)]
    print('PASS README performance section', hashlib.sha256(rendered).hexdigest())


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--create', action='store_true')
    main(parser.parse_args().create)
