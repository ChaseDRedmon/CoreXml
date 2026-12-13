"""Recalculate the balanced numeric comparison from independent process intervals."""
import argparse
import csv
from datetime import datetime
from hashlib import sha256
import io
import json
from pathlib import Path
import runpy
from statistics import median
import subprocess

HERE = Path(__file__).resolve().parent
V = runpy.run_path(str(HERE / 'verify.py'))
P = runpy.run_path(str(V['ATTR'] / 'probes/verify.py'))
VERSIONS = P['VERSIONS']
ARMS = dict(reference=V['CORRECTED'], initial=V['FIRST'], revised=V['PATCH'])
MANIFEST = 'd58f52fef349f7aebd0111e8f16f35d4355a84820cb0f23d0d5a4b726eebf2d2'
ADAPTER = P['ADAPTER']


def sequence():
    for trial, order in enumerate(['012', '120', '201', '210', '102', '021'], 1):
        for n in (['11','10'] if trial % 2 else ['10','11']):
            for i in order:
                yield trial, n, list(ARMS)[int(i)]


def capture(folder):
    subprocess.run(['sha256sum', '-c', '--quiet', 'manifest'], cwd=folder, check=True)
    out = dict(manifest=P['sha'](folder / 'manifest'), hosts={}, sessions=[])
    for label in ARMS:
        for n in VERSIONS:
            key = f'{label}-{n}'
            archive = folder / key
            subprocess.run(['sha256sum','-c','--quiet','../binary'],cwd=archive / 'host',check=True)
            out['hosts'][key] = dict(identity=(archive / 'identity').read_text().splitlines(),
                                     binary=(archive / 'binary').read_text())
    lines = (folder / 'status').read_text().splitlines()
    assert len(lines) == 72
    for index, (trial, n, label) in enumerate(sequence()):
        tag = f'{trial}-{n}-{label}'
        a,b = [s.split() for s in lines[2*index:2*index+2]]
        assert a[1:] == ['START', tag] and b[1:] == ['PASS', tag]
        log = folder / (tag + '.log')
        out['sessions'].append(dict(tag=tag, start=a[0], stop=b[0], raw=log.read_text(), digest=P['sha'](log)))
    return out


def check(data, path, manifest=MANIFEST):
    assert data['manifest'] == manifest
    reference = json.loads((path / 'receipts.json').read_text())['hosts']
    assert len(data['hosts']) == 6
    originals = json.loads((V['ATTR'] / 'probes/observations.json').read_text())['numbers-base']['sessions']
    controls = {r['key']:list(csv.reader(io.StringIO(r['raw']))) for r in originals}
    digests = {}
    for n in VERSIONS:
        others = set()
        adapters = set()
        for name, (revision, tree) in ARMS.items():
            key = name + '-' + n
            host = data['hosts'][key]
            assert host['identity'] == [revision, tree, V['V']['POST'], 'fixed', n, 'off' if n == '10' else 'both']
            entries = [line.split('  ') for line in host['binary'].splitlines()]
            files = {file:value for value,file in entries}
            assert len(files) == len(entries)
            others.add(tuple(sorted((k,v) for k,v in files.items() if k != ADAPTER + '.dll')))
            digest = files[ADAPTER + '.dll']
            adapters.add(digest)
            digests[key] = {k:files[k+'.dll'] for k in (ADAPTER, P['CORE'], P['FIXTURES']['numbers'])}
            for module in (P['CORE'], P['FIXTURES']['numbers']):
                assert digests[key][module] == reference['fixed'+n]['assemblies'][module]
            if name != 'initial':
                arm = HERE if name == 'revised' else HERE.parent / 'corrected'
                assert digest == json.loads((arm/'receipts.json').read_text())['hosts']['fixed'+n]['assemblies'][ADAPTER]
        assert len(others) == 1 and len(adapters) == 3
    previous = None
    trials = []
    for (trial, n, label), session in zip(sequence(), data['sessions'], strict=True):
        start, stop = [datetime.fromisoformat(session[k]) for k in ('start', 'stop')]
        assert start.tzinfo and stop.tzinfo and start < stop and (previous is None or previous <= start)
        previous = stop
        assert session['tag'] == f'{trial}-{n}-{label}'
        assert sha256(session['raw'].encode()).hexdigest() == session['digest']
        lines = session['raw'].splitlines()
        loaded = {k:v.lower() for k,v in [r.split() for r in lines[:3]]}
        assert loaded == digests[label + '-' + n]
        sample = list(csv.reader(lines[3:]))
        assert len(sample) == 9
        assert [r[:8] for r in sample] == [r[:8] for r in controls[n+'-finite']]
        for i, case in enumerate(P['CASES']['numbers']):
            group = sample[3*i:3*i+3]
            assert all(r[2] == case and len(r) == 10 for r in group)
            sizes = [float(r[-2]) for r in group]
            times = [float(r[-1]) for r in group]
            assert all(0 < x < float('inf') for x in sizes + times)
            trials.append(dict(runtime=VERSIONS[n], trial=trial, adapter=label, case=case,
                               bytes=median(sizes), us=median(times)))
    assert len(trials) == 108
    return trials


def results(trials):
    for runtime in VERSIONS.values():
        for case in P['CASES']['numbers']:
            group = [s for s in trials if s['runtime'] == runtime and s['case'] == case]
            times = {}
            result = dict(runtime=runtime, case=case)
            for name in ARMS:
                samples = [s for s in group if s['adapter'] == name]
                assert [s['trial'] for s in samples] == list(range(1,7))
                times[name] = [s['us'] for s in samples]
                result[name + '_us'] = round(median(times[name]),5)
                result[name + '_bytes'] = median(s['bytes'] for s in samples)
            for name in ['reference', 'initial']:
                delta = [b/a-1 for a,b in zip(times[name], times['revised'], strict=True)]
                result['vs_' + name + '_us_pct'] = round(100*(median(times['revised'])/median(times[name])-1),5)
                result['vs_' + name + '_paired_pct'] = round(100*median(delta),5)
                result['vs_' + name + '_faster'] = sum(v<0 for v in delta)
            yield result


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--capture', type=Path)
    parser.add_argument('--baseline', type=Path, default=HERE.parent / 'pipelines')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    path = HERE / 'selection.json'
    if args.capture:
        P['publish'](path, (json.dumps(capture(args.capture), indent=2)+'\n').encode(), args.create)
    manifest = P['sha'](args.capture / 'manifest') if args.capture else MANIFEST
    trials = check(json.loads(path.read_text()), args.baseline, manifest)
    P['publish'](HERE / 'selection.csv', P['table'](list(results(trials))), args.create)
