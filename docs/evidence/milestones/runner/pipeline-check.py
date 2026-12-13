"""Verify application, project outputs, selected TFMs, method flags and benchmark-only fixture sources."""
import hashlib
import json
import sys
from pathlib import Path
import csv



def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def check(folder):
    product, tree, fixture, source, number, mode = (folder / 'identity').read_text().splitlines()
    assert number in ('10', '11') and mode in ('both', 'off', 'core')
    assert (number == '11' or mode == 'off') and (source == 'current' or source == 'fixed' and fixture == "df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf")
    if source == 'current':
        assert product == fixture
    base = (folder / 'tree').resolve()
    root = 'System.Text.Xml'
    entry = root + '.IntegrationBenchmarks'
    tfm = f'net{number}.0'
    bench = base / 'benchmarks' / entry
    host = bench / 'bin' / 'Release' / tfm
    analyzer = root + '.SourceGeneration'
    http = 'System.Net.Http.Xml'
    mvc = root + '.AspNetCore'
    contracts = root + '.Healthcare.Contracts'
    corewcf = root + '.CoreWCF'
    dependencies = {entry: tfm, contracts: tfm, root: tfm, http: tfm, mvc: tfm, corewcf: tfm}
    if source == 'current':
        dependencies.update({root + '.Json': 'net10.0', root + '.Json.AspNetCore': 'net10.0'})
        if number == '11':
            dependencies[root + '.Compression'] = tfm
    loaded = {x.stem for x in host.glob('System.*Xml*.dll') if x.name.startswith(('System.Text.Xml', 'System.Net.Http.Xml'))}
    assert loaded == set(dependencies), (loaded, dependencies)
    deps = json.loads((host / (entry + '.deps.json')).read_text())
    framework = '.NETCoreApp,Version=v' + number + '.0'
    app = deps['targets'][framework]
    assert deps['runtimeTarget']['name'] == framework
    assert json.loads((host / (entry + '.runtimeconfig.json')).read_text())['runtimeOptions']['tfm'] == tfm
    reports = [json.loads(line) for line in (folder / 'metadata.log').read_text().splitlines()]
    metadata = {i['name']: i for i in reports}
    assert len(reports) == len(metadata) and set(metadata) == set(dependencies)
    require = set()
    if mode in ('core', 'both'):
        require.add(root)
    if mode == 'both':
        require.update({entry, http, mvc})
    have = {project for project, report in metadata.items() if report['count']}
    allowed = require | ({corewcf, contracts} if mode == "both" else set())
    assert require <= have <= allowed, (have, require)
    rows = []
    for project, target in sorted({**dependencies, analyzer: 'net10.0'}.items()):
        group = 'benchmarks' if project in (entry, contracts) else 'src'
        producer = base / group / project / 'bin' / 'Release' / target / (project + '.dll')
        digest = sha(producer)
        if project != analyzer:
            assert sha(host / producer.name) == digest == metadata[project]['sha256'].lower(), project
            names = [r for r in app if r.split('/')[0] == project]
            assert len(names) == 1 and deps['libraries'][names[0]]['type'] == 'project', (project, names)
            assert producer.name in app[names[0]]['runtime']
        else:
            assert not (host / producer.name).exists()
        details = metadata.get(project, {})
        rows.append(dict(product=product, harness=fixture, stage=source, mode=mode, host=tfm, project=project,
                         target=target, sha256=digest, methods=details.get('definitions',''),
                         async_flags=details.get('count',''), method_il=details.get('methodIL','')))
    for required in ('CoreWCF.Http/1.9.2', 'CoreWCF.Primitives/1.9.2', 'System.ServiceModel.Http/8.1.2',
                     'System.ServiceModel.Primitives/8.1.2', 'Microsoft.Bcl.Cryptography/' + ('10.0.16' if number == '10' else '11.0.1')):
        assert required in app and deps['libraries'][required]['type'] == 'package', required
    assert not any(i.startswith('Microsoft.AspNetCore.WebUtilities/') for i in app)
    print(source, tfm, mode, len(rows), 'validated', ' '.join(f"{i}={metadata[i]['count']}" for i in sorted(have)))
    with (folder / 'projects.csv').open('x') as stream:
        writer = csv.DictWriter(stream, rows[0].keys(), lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    check(Path(sys.argv[1]))
