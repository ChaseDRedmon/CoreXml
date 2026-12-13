"""Retain raw pipeline trials, ordering and identities from the measured and loader runs."""
import json
from pathlib import Path
import runpy
import subprocess
import sys

HERE = Path(__file__).resolve().parent
VERIFY = runpy.run_path(str(HERE / 'verify.py'))
read, encode, digest = [VERIFY[x] for x in ('read','encode','digest')]


def verify(folder, file):
    subprocess.run(['sha256sum', '--check', '--quiet', file.resolve()], cwd=folder, check=True)


def bundle(measures, loaders, out):
    verify(measures, measures / 'final.sha256')
    verify(loaders, loaders / 'final.sha256')
    names = {name:Path(value) for name, value in (line.split() for line in (measures / 'hosts').read_text().splitlines())}
    assert set(names) == set(VERIFY['CONFIG'])
    product, tree = (measures / 'current11/identity').read_text().splitlines()[:2]
    records = {}
    for label, name in names.items():
        # The timings and loader runs retain receipts in their own folders.
        # Verify both against the complete staging manifest before compacting.
        assert name.name == str(name) and name.name not in ('', '.', '..')
        host = measures.parent / name
        verify(host, host / 'manifest')
        verify(host / 'tree', host / 'assemblies.sha256')
        verify(host / 'tree', host / 'sources.sha256')
        for receipt in ('identity', 'manifest', 'projects.csv', 'assemblies.sha256'):
            assert all((root / label / receipt).read_bytes() == (host / receipt).read_bytes() for root in (measures, loaders))
        assert (host / 'source-trees').read_bytes() == (measures / label / 'source-trees').read_bytes()
        assert '[e2e-verify] ALL PASSED' in (host / 'preflight.log').read_text()
        checks = {}
        for file in (host / 'assemblies.sha256').read_text().splitlines():
            sha, assembly = file.split('  ', 1)
            if not assembly.endswith('.dll'):
                continue
            key = Path(assembly).stem
            assert key not in checks
            checks[key] = sha
        records[label] = dict(identity=(host / 'identity').read_text().splitlines(), projects=read(host / 'projects.csv'),
                              trees=(host / 'source-trees').read_text().splitlines(), assemblies=checks,
                              source_manifest=digest((host / 'sources.sha256').read_bytes()),
                              host_manifest=digest((host / 'manifest').read_bytes()),
                              preflight=digest((host / 'preflight.log').read_bytes()))
    sessions = []
    rows = []
    events = [line.split() for line in (measures / 'status').read_text().splitlines()]
    assert len(events) == 108
    for label, trial in VERIFY['schedule']():
        for section in VERIFY['SUITES']:
            base = f'e2e-{label[-2:]}-{trial}-{section}'
            name = label + '-' + base
            csv_path = measures / label / (base + '.csv')
            log_path = measures / (name + '.log')
            start, stop = events[2*len(sessions):2*len(sessions)+2]
            assert start[1:] == ['START', name] and stop[1:] == ['PASS', name]
            data = read(csv_path)
            assert encode(data) == csv_path.read_bytes()
            rows.extend(dict(stage=label, repeat=trial, **r) for r in data)
            sessions.append(dict(job=name, start=start[0], end=stop[0], log_sha256=digest(log_path.read_bytes()),
                                 csv_sha256=digest(csv_path.read_bytes())))
    receipts = dict(product=product, tree=tree, hosts=records, sessions=sessions,
                    timing_manifest=digest((measures / 'final.sha256').read_bytes()),
                    loader_manifest=digest((loaders / 'final.sha256').read_bytes()))
    for name, data in [('receipts.json', (json.dumps(receipts, indent=2) + '\n').encode()), ('trials.csv', encode(rows)),
                       ('loaded.csv', (loaders / 'loaded.csv').read_bytes())]:
        assert b'/home/' not in data and b'/var/tmp/' not in data
        with (out / name).open('xb') as f:
            f.write(data)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    bundle(Path(sys.argv[1]), Path(sys.argv[2]), HERE)
