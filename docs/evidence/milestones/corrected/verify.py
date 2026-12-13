"""Capture the corrected fixed hosts and reproduce the reader correction checks."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import runpy
import subprocess
from xml.etree import ElementTree

HERE = Path(__file__).resolve().parent
PIPE = HERE.parent / 'pipelines'
V = runpy.run_path(str(PIPE / 'verify.py'))
OLD = '02046109f77eaaf30b9e75ef3a0eb7e10e6c42af'
REV = 'e3d4525509f0f03287c7c1cbd878ab261905c41c'
TREE = '5c209d94f851fa3c089d43e66150c7ac99a54ab4'
MANIFESTS = ['f74e9e7e2b6e846dc085cc31166e5c0e59873e05b26b0f9dfb7329a021d56af2',
             '90f97f3533c5a55260d3f1f036e9fb18a1607099485acbd38e152ef8cc32d012',
             '5c64550050c5857df0af6c246f0a73d9bc2912ccce8139e1f4e12fa36e8d0382']


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def verify(path, *files):
    subprocess.run(['sha256sum', '-c', '--quiet', *files], cwd=path, check=True)


def bundles(folders):
    hosts = {}
    for folder in folders[:2]:
        verify(folder, 'manifest')
        verify(folder / 'tree', '../sources.sha256', '../assemblies.sha256')
        assert '[e2e-verify] ALL PASSED' in (folder / 'preflight.log').read_text()
        values = (folder / 'identity').read_text().splitlines()
        label = 'fixed' + values[4]
        assemblies = {}
        for line in (folder / 'assemblies.sha256').read_text().splitlines():
            digest, file = line.split('  ', 1)
            if file.endswith('.dll'):
                name = Path(file).stem
                assert name not in assemblies
                assemblies[name] = digest
        hosts[label] = dict(identity=values, projects=V['read'](folder / 'projects.csv'),
                            trees=(folder / 'source-trees').read_text().splitlines(), assemblies=assemblies,
                            source_manifest=sha(folder / 'sources.sha256'), host_manifest=sha(folder / 'manifest'),
                            preflight=sha(folder / 'preflight.log'))
    return dict(product=REV, tree=TREE, hosts=hosts)


def bundle(folders):
    data = bundles(folders[:2])
    gates = []
    for i, folder in enumerate(folders[2:]):
        verify(folder, 'manifest')
        receipt = (folder / 'receipt').read_text().splitlines()
        assert receipt[1] == 'head: ' + (OLD if i < 2 else REV)
        assert receipt[2] == 'sha256: ' + ('994bb5971b0fa4b1233e31f6e3dcebd79f800a6e656bcd2a2bf69cbfc9e35c12' if i == 0 else
                                           '9ea81147df40a428ee60585aa5ee80031d47ee0be276ea9e69db07a02b997d98')
        gate = dict(manifest=sha(folder / 'manifest'), runs=[])
        for configuration in (['trx'] if i < 2 else ['Release', 'Debug']):
            for file in sorted((folder / configuration).glob('*.trx')):
                root = ElementTree.parse(file).getroot()
                counts = root.find('.//{*}Counters').attrib
                failed = [r.attrib['testName'] for r in root.findall('.//{*}UnitTestResult')
                          if r.attrib['outcome'] != 'Passed']
                gate['runs'].append(dict(target=file.stem.split('_')[-1], configuration=configuration,
                                          digest=sha(file), failures=failed, total=int(counts['total']),
                                          passed=int(counts['passed']), skipped=int(counts['notExecuted'])))
        if i == 2:
            gate['builds'] = {}
            for c in ['Release','Debug']:
                log = folder / ('build-' + c + '.log')
                assert all(re.search(r'^\s*0 ' + k + r'\(s\)\s*$', log.read_text(), re.M) for k in ('Warning','Error'))
                gate['builds'][c] = sha(log)
        gates.append(gate)
    return dict(data, gates=gates)


def check(root, *, hosts_only=False):
    data = json.loads((root / 'receipts.json').read_text())
    assert [data['product'], data['tree']] == [REV, TREE]
    assert set(data['hosts']) == {'fixed10','fixed11'}
    for label, host in data['hosts'].items():
        stage, n, mode = V['CONFIG'][label]
        assert host['identity'] == [REV, TREE, V['POST'], stage, n, mode]
        for row in host['projects']:
            assert row['product'] == REV and row['harness'] == V['POST']
            if row['project'] != V['CORE'] + '.SourceGeneration':
                assert row['sha256'] == host['assemblies'][row['project']]
    if hosts_only:
        print('PASS corrected host identities')
        return
    assert [g['manifest'] for g in data['gates']] == MANIFESTS
    for i, gate in enumerate(data['gates']):
        configurations = ['trx'] if i < 2 else ['Release', 'Debug']
        assert sorted((r['configuration'], r['target']) for r in gate['runs']) == sorted(
            (c, n) for c in configurations for n in ('net10.0', 'net11.0'))
        for r in gate['runs']:
            assert r['total'] == (35 if i < 2 else 280) and r['skipped'] == 0
            assert r['passed'] == r['total'] - len(r['failures'])
            assert len(r['failures']) == (3 if i == 0 else 0)
            assert all('Failed_scalar_leaves_the_child_owning_its_attributes' in name for name in r['failures'])
    assert set(data['gates'][2]['builds']) == {'Release','Debug'}
    print('PASS six stale reads reproduced, 70 focused and 1,120 CoreWCF checks passed')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser()
    group = parser.add_mutually_exclusive_group()
    group.add_argument('--hosts', type=Path, nargs=2, metavar=('FIXED10','FIXED11'))
    group.add_argument('--capture', type=Path, nargs=5, metavar=('FIXED10','FIXED11','CONTROL','TARGET','FULL'))
    args = parser.parse_args()
    if args.capture or args.hosts:
        with (HERE / 'receipts.json').open('x') as f:
            json.dump(bundle(args.capture) if args.capture else bundles(args.hosts), f, indent=2)
            f.write('\n')
    check(HERE, hosts_only=bool(args.hosts))
