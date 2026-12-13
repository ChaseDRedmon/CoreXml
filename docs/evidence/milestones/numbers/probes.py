"""Replay direct SOAP parts and typed number probes for the corrected and final readers."""
import argparse
import json
from pathlib import Path
import runpy

HERE = Path(__file__).resolve().parent
V = runpy.run_path(str(HERE / 'verify.py'))
PROBES = V['ATTR'] / 'probes'
P = runpy.run_path(str(PROBES / 'verify.py'))


def collect(folders):
    result = {}
    for tag, folder in zip(('corrected-parts', 'corrected-numbers', 'final-parts', 'final-numbers'), folders, strict=True):
        result[tag] = P['collect'](tag.split('-')[1], folder)
    return result


def replay(data, baseline):
    original = json.loads((PROBES / 'observations.json').read_text())
    cases = {}
    samples = []
    observations = {}
    assert len(data) == 4
    for key, folder, expected in [('corrected', HERE.parent / 'corrected', V['CORRECTED']), ('final', HERE, V['PATCH'])]:
        inputs = {}
        for study in P['CASES']:
            inputs[study + '-base'] = original[study + '-base']
            inputs[study + '-patch'] = data[key + '-' + study]
        results, traces = P['check'](inputs, baseline, folder, revision=expected[0])
        for row in results:
            k = row['runtime'], row['case']
            common = {name:value for name,value in row.items() if not name.startswith('patch') and name!='bytes_saved'}
            assert cases.setdefault(k, common) == common
            out = observations.setdefault(k, dict(common))
            out.update({key+name[5:]:value for name,value in row.items() if name.startswith('patch')})
            out[key+'_saved_vs_base'] = row['bytes_saved']
        samples.extend(dict(r,adapter=key) for r in traces if r['adapter']=='patch')
    assert len(cases) == 14
    for row in observations.values():
        row['saved_vs_corrected'] = row['corrected_finite_bytes'] - row['final_finite_bytes']
    return list(observations.values()), samples


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    parser.add_argument('--capture', type=Path, nargs=4, metavar=('PARTS1','NUMBERS1','PARTS2','NUMBERS2'))
    parser.add_argument('--baseline', type=Path, default=HERE.parent / 'pipelines')
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    path = HERE / 'probes.json'
    if args.capture:
        P['publish'](path, (json.dumps(collect(args.capture),indent=2)+'\n').encode(), args.create)
    summary, samples = replay(json.loads(path.read_text()), args.baseline)
    P['publish'](HERE / 'probes.csv', P['table'](summary), args.create)
    P['publish'](HERE / 'trace.csv', P['table'](samples), args.create)
