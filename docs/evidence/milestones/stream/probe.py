"""Recheck the original allocation slope, swapped-assembly trials and sampled call stacks."""
from argparse import ArgumentParser
from collections import defaultdict
from hashlib import sha256
import json
from pathlib import Path
import re
import runpy
from statistics import median

HERE = Path(__file__).resolve().parent
JOB = runpy.run_path(str(HERE / 'collect.py'))
HTTP = runpy.run_path(str(HERE / 'http.py'))
BASE, PATCH = HTTP['BEFORE'][0], HTTP['PATCH'][0]
RUNTIMES = JOB['RUNTIMES']
CORE = JOB['CORE']
BATCH = dict(zip(JOB['CASES'][:5], ['1', '12345678', '-5432109876', '10.25', '10.25'], strict=True))
ORDERS = {256: (38495, 'C975DE5618545CE5FC16BEC75FF01D2FC013530C313BC764FB748047ED1649D9'),
          7500: (1131596, '1B65527E2F5AE4E1A823E211F0C215C0E8C215854E0224C43CC746D423CF764E')}
TRACED = ['int-long', 'price', 'string']


def digest(data):
    return sha256(data).hexdigest()


def encode(value):
    return (json.dumps(value, indent=2) + '\n').encode()


def capture(folder):
    index = (folder / 'final.sha256').read_text()
    for line in index.splitlines():
        value, name = line.split('  ')
        assert name == Path(name).name and digest((folder / name).read_bytes()) == value
    doc = json.loads((folder / 'sessions.json').read_text())
    csv = {(f.stem):f.read_text() for f in sorted(folder.glob('*.csv'))}
    samples = {}
    for d in doc['diagnostics']:
        label = d['label'] + '-' + d['workload']
        # Preserve every tick with its order and exact serialized stack. Share repeated strings.
        heads, stacks, ids = {}, {}, []
        for line in (folder / (label + '.jsonl')).read_text().splitlines():
            prefix, stack = line.split(',"calls":', 1)
            ids.append(str(heads.setdefault(prefix, len(heads))) + '/' + str(stacks.setdefault(stack, len(stacks))))
        samples[label] = dict(rows=list(heads), stacks=list(stacks), order=' '.join(ids),
                              counts=(folder / (label + '.counts')).read_text())
    return dict(index=index, sessions=doc, csv=csv, samples=samples)


def schedule(paired):
    for trial, order in enumerate(JOB['ORDERS'] if paired else [('base',)], 1):
        for n in ('11', '10') if trial % 2 else ('10', '11'):
            for arm in order if n == '11' else reversed(order):
                yield arm, n, trial


def check_workload(line, rev, n, trial, name):
    row = dict(zip(JOB['FIELDS'], line.split(','), strict=True))
    assert (row['product'], row['runtime'], row['trial'], row['workload']) == (
        rev, RUNTIMES[n], str(trial), name)
    if name in BATCH:
        wire = ('<Batch>' + ('<V>' + BATCH[name] + '</V>') * 257 + '</Batch>').encode()
        size, fingerprint = len(wire), digest(wire).upper()
        count = 2048 if trial else 8192
    else:
        assert trial and name in JOB['CASES'][5:]
        lines = int(name.split('-')[1])
        size, fingerprint = ORDERS[lines]
        count = 768 if lines == 256 else 32
    assert (int(row['wire_bytes']), row['input_sha256'], int(row['operations'])) == (size, fingerprint, count)
    assert all(int(row[k]) > 0 for k in ('allocated_bytes', 'ticks', 'frequency'))
    assert int(row['gen0']) >= int(row['gen1']) >= int(row['gen2']) >= 0
    return row


def trace(record, log, manifest):
    arm, name = record['label'], record['workload']
    file = arm + '-' + name
    counts = log['counts']
    match = re.fullmatch(r'Total (\d+) lost 0\nAllocation ticks (\d+)\n', counts)
    assert match and int(match[1]) >= int(match[2]) > 0
    for k, ext in [('trace','nettrace'), ('ticks','jsonl'), ('totals','counts'), ('log','log')]:
        assert manifest[file + '.' + ext] == record[k]
    assert digest(counts.encode()) == record['totals']
    raw = sha256()
    strings = site = 0
    indices = log['order'].split()
    assert len(indices) == int(match[2])
    for item in indices:
        a, b = map(int, item.split('/'))
        assert min(a, b) >= 0
        text = log['rows'][a] + ',"calls":' + log['stacks'][b] + '\n'
        raw.update(text.encode())
        sample = json.loads(text)
        if sample['TypeName'] != 'System.String':
            continue
        strings += 1
        stack = [x.partition('(')[0] for x in sample['calls']]
        if 'System.Text.Xml.XmlSerializer+StreamingDeserializer.HandleTextToken' in stack:
            assert stack[0] == 'System.Text.Xml.Utf8XmlReader.GetString'
            assert any(x.endswith('.ProcessStreamingBuffer') for x in stack)
            assert sample['ObjectSize'] == (40 if name == 'int-long' else 32)
            site += 1
    assert raw.hexdigest() == record['ticks']
    if arm == 'candidate11' and name != 'string':
        assert site == 0
    else:
        assert site > 0
    return dict(label=arm, workload=name, total_events=match[1], lost=0, ticks=match[2], strings=strings,
                get_string_under_text_handler=site, trace_sha256=record['trace'], ticks_sha256=record['ticks'])


def verify(data, hosts, paired):
    doc = data['sessions']
    manifest = {row[1]:row[0] for row in (line.split('  ') for line in data['index'].splitlines())}
    assert len(manifest) == len(data['index'].splitlines())
    assert digest(encode(doc)) == manifest['sessions.json']
    if not paired:
        assert digest(data['index'].encode()) == 'accfaeca9644cf08544b00a1872e5a20b33326801bada523ae2f68b0d24dacdc'
    revisions = {'base':BASE, 'candidate':PATCH} if paired else {'base':BASE}
    assert doc['flags'] == JOB['FLAGS'] and doc['revisions'] == revisions
    assert set(doc['inputs']) == {arm + n for arm in revisions for n in RUNTIMES}
    for n in RUNTIMES:
        first = doc['inputs']['base' + n]
        expected = hosts['base']['hosts']['current' + n]['assemblies']
        assert JOB['HOST'] in first and 'Probe.dll' in first
        for name, value in first.items():
            if name.endswith('.dll') and name != 'Probe.dll':
                assert value == expected[name[:-4]]
        if paired:
            second = doc['inputs']['candidate' + n]
            assert first.keys() == second.keys() and {k for k in first if first[k] != second[k]} == {CORE}
            assert second[CORE] == hosts['candidate']['hosts']['current' + n]['assemblies'][CORE[:-4]]
    trials, traces = [], []
    for (arm, n, trial), record in zip(schedule(paired), doc['sessions'], strict=True):
        label = arm + n
        assert record['label'] == label and record['trial'] == trial
        key = f'{trial}-{label}'
        csv = data['csv'][key]
        assert digest(csv.encode()) == record['csv'] == manifest[key + '.csv']
        for case, line in zip(JOB['CASES'], csv.splitlines(), strict=True):
            trials.append(check_workload(line, revisions[arm], n, trial, case))
    assert len(data['csv']) == len(doc['sessions'])
    assert len(data['samples']) == len(doc['diagnostics']) == len(revisions) * 3
    for (arm, name), record in zip(((a, w) for a in revisions for w in TRACED), doc['diagnostics'], strict=True):
        assert record['label'] == arm + '11' and record['workload'] == name
        check_workload(record['case'], revisions[arm], '11', 0, name)
        traces.append(trace(record, data['samples'][arm + '11-' + name], manifest))
    return trials, traces


def summarize(trials, original):
    groups = defaultdict(dict)
    for row in trials:
        key = row['runtime'], row['workload']
        groups[key][row['product'], row['trial']] = row
    assert len(groups) == 18
    baseline = {(r['runtime'], r['workload']):r for r in original}
    report = []
    for (runtime, name), group in sorted(groups.items()):
        def count(row):
            return int(row['allocated_bytes']) / int(row['operations'])

        def rate(row):
            return int(row['operations']) * int(row['frequency']) / int(row['ticks'])

        base, candidate = [[group[rev, str(t)] for t in range(1, 5)] for rev in (BASE, PATCH)]
        first, last = [median(map(count, arm)) for arm in (base, candidate)]
        assert first == count(baseline[runtime, name])
        assert last == first if name == 'string' else last < first
        deltas = [100 * (rate(b) / rate(a) - 1) for a, b in zip(base, candidate, strict=True)]
        summary = dict(runtime=runtime, workload=name, before_B=first, after_B=last, saved_B=first-last,
                       saved_pct=round(100 * (1 - last / first), 4),
                       before_per_s=round(median(map(rate, base)), 3), after_per_s=round(median(map(rate, candidate)), 3),
                       paired_rate_pct=round(median(deltas), 4), min_rate_pct=round(min(deltas), 4),
                       max_rate_pct=round(max(deltas), 4), faster_pairs=sum(x > 0 for x in deltas))
        for column in ['gen0','gen1','gen2']:
            for label, arm in [('before',base), ('after',candidate)]:
                summary[label + '_' + column + '_per_1k'] = round(median(1000 * int(r[column]) / int(r['operations'])
                                                                      for r in arm), 4)
        report.append(summary)
    for runtime in RUNTIMES.values():
        results = {r['workload']:r for r in report if r['runtime'] == runtime}
        a, b = results['int-short'], results['int-long']
        assert b['before_B'] - a['before_B'] == 257 * 16 and a['after_B'] == b['after_B']
    return report


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = ArgumentParser()
    parser.add_argument('--capture', type=Path, nargs=2, metavar=('BASELINE', 'PAIRED'))
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    archive = HERE / 'observations.json'
    if args.capture:
        with archive.open('xb') as file:
            file.write(encode([capture(path) for path in args.capture]))
    hosts = {tag:json.loads((HERE.parent / folder / 'http/receipts.json').read_text())
             for tag, folder in [('base','await'), ('candidate','stream')]}
    assert [hosts[tag]['product'] for tag in ('base','candidate')] == [BASE, PATCH]
    pre, actual = json.loads(archive.read_text())
    baseline, control = verify(pre, hosts, False)
    trials, traces = verify(actual, hosts, True)
    outputs = {'baseline':baseline, 'trials':trials, 'summary':summarize(trials, baseline),
               'samples':[dict(series=series, **r) for series, rows in [('baseline',control), ('pairs',traces)]
                          for r in rows]}
    for name, rows in outputs.items():
        HTTP['V']['publish'](HERE / (name + '.csv'), rows, args.create)
