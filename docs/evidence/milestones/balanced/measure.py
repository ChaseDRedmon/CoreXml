"""Run retained P7/P12 and latest HTTP hosts in alternating order on the original workload definitions."""
import argparse
import csv
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import subprocess

APP = 'System.Text.Xml.IntegrationBenchmarks'
VERSIONS = {'10': '.NET 10.0.8', '11': '.NET 11.0.1'}
SUITES = {'healthcare': (69, 15), 'aspnetcore': (30, 3), 'corewcf': (15, 3)}
FLAGS = dict(DOTNET_TieredCompilation='1', DOTNET_TieredPGO='1', DOTNET_TC_QuickJit='1',
             DOTNET_TC_QuickJitForLoops='0', DOTNET_ReadyToRun='1')
HEADS = {'post': '87a34ba', 'latest': '2d8eb59'}
LABELS = [name + n for n in VERSIONS for name in HEADS]


def schedule():
    for trial in range(1, 5):
        for n in (['10', '11'] if trial % 2 else ['11', '10']):
            first = (trial in (1, 4)) == (n == '10')
            for name in (['post', 'latest'] if first else ['latest', 'post']):
                for suite in SUITES:
                    yield name + n, trial, suite


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def inventory(folder):
    return {p.name:digest(p) for p in sorted(folder.iterdir()) if p.suffix in {'.dll', '.json'}}


def execute(work, argv, path):
    assert Path('/sys/devices/system/cpu/cpu2/cpufreq/scaling_governor').read_text().strip() == 'performance'
    with path.open('xb') as f:
        start = datetime.now(timezone.utc).isoformat()
        subprocess.run(['dotnet', APP + '.dll', *argv], cwd=work, stdout=f, stderr=subprocess.STDOUT,
                       env=dict(os.environ, **FLAGS), timeout=960, check=True)
        end = datetime.now(timezone.utc).isoformat()
    return dict(start=start, end=end, log=digest(path))


def collect(target, folders, heads):
    out = target.resolve()
    out.mkdir()
    rec = dict(heads=heads, flags=FLAGS, files={}, checks={}, runs=[])
    for key, work in folders.items():
        rec['files'][key] = inventory(work)
        assert APP + '.dll' in rec['files'][key]
        log = out / (key + '.log')
        rec['checks'][key] = execute(work, ['--e2e-verify'], log)
        assert '[e2e-verify] ALL PASSED' in log.read_text()
    for key, trial, suite in schedule():
        work = folders[key]
        assert inventory(work) == rec['files'][key]
        tag = f'{key}-{trial}-{suite}'
        log = out / (tag + '.log')
        path = out / (tag + '.csv')
        assert not path.exists()
        meta = execute(work, ['--run-all', '--suite', suite, '--commit', heads[key[:-2]], '--csv', str(path)], log)
        text = log.read_text()
        expected, passed = SUITES[suite]
        assert text.count('[PASS]') == passed and f'Wrote {expected} rows to {path}' in text
        with path.open(newline='') as f:
            rows = list(csv.DictReader(f))
        assert len(rows) == expected
        assert all(r['runtime'] == VERSIONS[key[-2:]] and r['commit'] == heads[key[:-2]] for r in rows)
        rec['runs'].append(dict(key=key, trial=trial, suite=suite, csv=digest(path), passed=passed, **meta))
        assert inventory(work) == rec['files'][key]
        print('PASS', tag, expected, flush=True)
    with (out / 'sessions.json').open('x') as f:
        json.dump(rec, f, indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('destination', type=Path)
    for label in LABELS:
        parser.add_argument('--' + label, required=True, type=Path, help='The Release application directory')
    parser.add_argument('--post-label', choices=('87a34ba', 'df6ece1'), default='87a34ba')
    parser.add_argument('--stream', action='store_true', help='Use the final streaming number revision')
    args = parser.parse_args()
    hosts = {label:getattr(args, label).resolve() for label in LABELS}
    assert len(set(hosts.values())) == len(hosts)
    heads = dict(HEADS, post=args.post_label)
    if args.stream:
        heads['latest'] = '42e0f4a'
    collect(args.destination, hosts, heads)
