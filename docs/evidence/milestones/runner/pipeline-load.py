"""Check untimed loader traces against host assembly manifests and produce a portable receipt."""
import csv
import hashlib
import json
import sys
from pathlib import Path

SERVICE = {'CoreWCF.Http', 'CoreWCF.Primitives', 'System.ServiceModel.Http', 'System.ServiceModel.Primitives'}
JSON = {'System.Text.Xml.Json', 'System.Text.Xml.Json.AspNetCore'}
COMMON = {'System.Text.Xml', 'System.Text.Xml.IntegrationBenchmarks', 'System.Text.Xml.Healthcare.Contracts'}
E2E = {'System.Net.Http.Xml', 'System.Text.Xml.AspNetCore', 'System.Text.Xml.CoreWCF'}
CONFIG = {
    'fixed10': ('fixed', '10', 'off'), 'fixed11': ('fixed', '11', 'both'),
    'current10': ('current', '10', 'off'), 'current11': ('current', '11', 'both'),
    'core11': ('current', '11', 'core'), 'off11': ('current', '11', 'off'),
}


def verify(root, product):
    traces = {f.split()[1]: f.split()[0] for f in (root / 'traces.sha256').read_text().splitlines()}
    assert len(traces) == 10
    rows = []
    for label, expected in CONFIG.items():
        folder = root / label
        head, tree, fixture, source, n, mode = (folder / 'identity').read_text().splitlines()
        assert head == product and expected == (source, n, mode)
        assert fixture == (head if source == 'current' else 'df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf')
        assemblies = {Path(f.split()[1]).stem: f.split()[0] for f in (folder / 'assemblies.sha256').read_text().splitlines()
                      if f.endswith('.dll')}
        built = {x['project']:x['sha256'] for x in csv.DictReader((folder / 'projects.csv').read_text().splitlines())
                 if x['project'] != 'System.Text.Xml.SourceGeneration'}
        extra = {'System.Text.Xml.Compression'} if source == 'current' and n == '11' else set()
        required = {'e2e': COMMON | E2E | SERVICE | extra}
        if source == 'current':
            required['bridge'] = COMMON | JSON
        assert set(built) | SERVICE == set.union(*required.values())
        for check, modules in required.items():
            key = label + '-' + check
            content = json.loads((root / (key + '-reader.log')).read_text())
            assert content['EventsLost'] == 0 and modules <= content['records'].keys() <= (set(built) | SERVICE)
            trace = key + '.nettrace'
            if (root / trace).is_file():
                assert hashlib.sha256((root / trace).read_bytes()).hexdigest() == traces[trace]
            for assembly, digest in sorted(content['records'].items()):
                assert digest == assemblies[assembly] and (assembly in SERVICE or digest == built[assembly])
                rows.append(dict(product=head, tree=tree, harness=fixture, label=label, suite=check,
                                 project=assembly, sha256=digest, trace_sha256=traces[trace]))
    table = csv.DictWriter(sys.stdout, rows[0].keys(), lineterminator='\n')
    table.writeheader()
    table.writerows(rows)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    verify(Path(sys.argv[1]), sys.argv[2])
