"""Verify loader receipts against the untraced runs and count tier changes by iteration."""
import argparse
import csv
import io
import json
from pathlib import Path
import re
import runpy

HERE = Path(__file__).resolve().parent
TRACE = runpy.run_path(str(HERE / 'trace.py'))


def tier1(row):
    return row['Tier'].startswith('OptimizedTier1')


def windows(r, case, mode, names, *, warmups=24):
    assert len(r['Rounds']) == warmups + 24
    previous = -1
    methods_seen = {}
    prior_tiers = {}
    for i, window in enumerate(r['Rounds']):
        assert window['Stage'] == ('warmup' if i < warmups else 'actual')
        assert window['Index'] == (i if i < warmups else i - warmups) + 1
        assert previous <= window['Start'] < window['End']
        assert window['Operations'] > 0
        row = dict(mode=mode, case=case, stage=window['Stage'], iteration=window['Index'],
                   operations=window['Operations'])
        assert [m['Time'] for m in window['Methods']] == sorted(m['Time'] for m in window['Methods'])
        for when in ('preceding', 'during'):
            tests = [e for e in window['Tiers'] if e['During'] == (when == 'during')]
            core = [e for e in tests if e['Group'] == 'System.Text.Xml']
            updates = [e for e in window['Adjustments'] if e['During'] == (when == 'during')]
            methods = [e for e in window['Methods'] if e['During'] == (when == 'during')]
            assert len(methods) == sum(e['Count'] for e in tests if e['Group'] in names)
            changes = 0
            for m in methods:
                assert previous < m['Time'] <= window['End'] and m['During'] == (m['Time'] >= window['Start'])
                key = (m['Module'], m['Method'])
                assert methods_seen.setdefault(key, (m['Assembly'], m['Name'])) == (m['Assembly'], m['Name'])
                prior = prior_tiers.get(key)
                if (m['Assembly'] == 'System.Text.Xml' and prior and prior != m['Tier']
                        and prior != 'Unknown' and tier1(m)):
                    changes += 1
                prior_tiers[key] = m['Tier']
            row[when + '_jit'] = sum(e['Count'] for e in tests)
            row[when + '_tier1'] = sum(e['Count'] for e in tests if tier1(e))
            row[when + '_core_jit'] = sum(e['Count'] for e in core)
            row[when + '_core_tier1'] = sum(e['Count'] for e in core if tier1(e))
            assert sum(m['Assembly'] == 'System.Text.Xml' and tier1(m) for m in methods) == row[when + '_core_tier1']
            row[when + '_core_to_tier1'] = changes
            row[when + '_worker_updates'] = len(updates)
        previous = window['End']
        yield row


def observations(data, micro, product):
    inputs = {}
    for path in micro.glob('combined-11-async-*.jsonl'):
        header, *rows = [json.loads(line) for line in path.read_text().splitlines()]
        inputs[header['log_sha256']] = (header, rows)
    assert len(inputs) == 18
    assert {p.stem for p in data.glob('*.json')} == {
        mode + '-' + case for mode in TRACE['MODES'] for case in TRACE['CASES']}
    trials = set()
    for mode in TRACE['MODES']:
        for case in TRACE['CASES']:
            r = json.loads((data / (mode + '-' + case + '.json')).read_text())
            assert (r['case'], r['mode'], r['product'], r['EventsLost']) == (case, mode, product, 0)
            assert all(re.fullmatch('[a-f0-9]{64}', r[key]) for key in ('log_sha256', 'trace_sha256'))
            header, raw = inputs[r['source_log_sha256']]
            trials.add(header['trial'])
            assert (header['mode'], header['scope'], header['head']) == (mode, 'async', product)
            assert r['Modules'] == {name:header[role + '_sha256'] for role, name in
                                    zip(['core', 'host', 'entry', 'engine'], TRACE['NAMES'])}
            assert r['command'][2] == 'P4Performance.' + case
            workload, = [row for row in raw if row['family'] + '.' + row['method'] == case]
            assert 'sha256=' + workload['common_sha256'] in r['oracle']
            assert 'coreSha256=' + header['core_sha256'].upper() in r['oracle']
            yield from windows(r, case, mode, TRACE['NAMES'])
    assert len(trials) == 1


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    micro = HERE.parent / 'micro'
    product = (micro / 'product.txt').read_text().splitlines()[0]
    rows = list(observations(HERE / 'data', micro / 'data', product))
    output = io.StringIO()
    writer = csv.DictWriter(output, rows[0], lineterminator='\n')
    writer.writeheader()
    writer.writerows(rows)
    result = HERE / 'events.csv'
    if args.create:
        with result.open('xb') as f:
            f.write(output.getvalue().encode())
    assert result.read_bytes() == output.getvalue().encode()
    print('PASS', len(rows), 'iteration windows')
