"""Collect untimed Task call counts using retained benchmark hosts in fresh launch directories."""
import argparse
import csv
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tarfile

HERE = Path(__file__).resolve().parent
STUDY = HERE.parent
CORE = 'System.Text.Xml'
HOST = CORE + '.Benchmarks'
TARGETS = {'10': '10.0.8', '11': '11.0.1'}
LABELS = {'bool': 'base', 'enum': 'new'}
COLUMNS = ('family', 'method', 'parameters', 'common_sha256', 'document_units')
PROBE = 'global::System.Text.Xml.TaskSites.Observe'
SOURCES = ('Exercise.cs', 'Exercise.csproj', 'TaskSites.cs', 'collect.py')


def rows(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def digest(path):
    with path.open('rb') as f:
        return sha256(f.read()).hexdigest()


def files(paths):
    return {p.name: digest(p) for p in sorted(paths)}


def cases():
    data = rows(STUDY / 'trials.csv')
    keys = [tuple(r[k] for k in COLUMNS) for r in data]
    assert len(keys) == 160 and len(set(keys)) == 20
    assert all(keys.count(k) == 8 and ',' not in ''.join(k) for k in keys)
    return sorted(set(keys))


def sites(arm):
    data = rows(STUDY / 'bindings' / (LABELS[arm] + '.csv'))
    points = {}
    for r in data:
        if r['receiver'] in ('Task', 'Task`1') and r['file'].startswith('src/' + CORE + '/'):
            place = (r['file'], int(r['line']), int(r['column']), r['receiver'], r['argument'])
            points.setdefault(place, []).append(r['target'])
    assert len(points) == 25 and all(sorted(v) == ['net10.0', 'net11.0'] for v in points.values())
    assert {p[-1] for p in points} == {'false' if arm == 'bool' else 'ConfigureAwaitOptions.None'}
    return sorted(points)


def instrument(arm, get):
    text, modified = {}, {}
    for index, (path, line, column, _, argument) in enumerate(sites(arm)):
        if path not in text:
            text[path] = get(path).decode('utf-8').splitlines(keepends=True)
        old = text[path][line - 1]
        call = '.ConfigureAwait(' + argument + ')'
        assert old.count(call) == old.count('await ') == 1
        assert old[column - 1:].startswith(argument + ')')
        prefix, suffix = old.split('await ')
        task, tail = suffix.split(call)
        assert task and PROBE not in old
        text[path][line - 1] = f'{prefix}await {PROBE}({task}, {index}){call}{tail}'
    for path, lines in text.items():
        modified[path] = ''.join(lines).encode('utf-8')
    assert len(modified) == 8 and sum(b.count(PROBE.encode()) for b in modified.values()) == 25
    return modified


def prepare(repo, work, arm, revision):
    tree = work / arm
    tree.mkdir()
    command = ['git', '--no-replace-objects', 'archive', revision, 'src/' + CORE, '.editorconfig',
               'Directory.Build.props', 'Directory.Build.targets', 'README.md', 'global.json']
    with subprocess.Popen(command, cwd=repo, stdout=subprocess.PIPE) as p:
        with tarfile.open(fileobj=p.stdout, mode='r|') as archive:
            archive.extractall(tree, filter='data')
        assert p.wait() == 0
    changed = instrument(arm, lambda name: (tree / name).read_bytes())
    for name, data in changed.items():
        (tree / name).write_bytes(data)
    project = tree / 'src' / CORE
    assert not (project / 'TaskSites.cs').exists()
    shutil.copyfile(HERE / 'TaskSites.cs', project / 'TaskSites.cs')
    build(tree, 'src/' + CORE, work / f'{arm}.log')
    return {path: sha256(data).hexdigest() for path, data in changed.items()}


def build(cwd, project, log):
    with log.open('xb') as stream:
        subprocess.run(['dotnet', 'build', project, '-c', 'Release', '-m:3', '-p:UseRuntimeAsync=true'],
                       cwd=cwd, stdout=stream, stderr=subprocess.STDOUT, check=True, timeout=300)
    saved = log.read_text()
    assert '0 Warning(s)' in saved and '0 Error(s)' in saved


def launch(series, work, run, check, flavor, cpus):
    job = run['job']
    n, arm, _ = job.split('-')
    source = series / job / 'generated' / ('bin/Release/net10.0' if n == '10' else '1/b')
    proof = series / job / 'proof'
    subprocess.run(['sha256sum', '--check', '--quiet', 'manifest'], cwd=proof, check=True)
    manifest = proof / 'child.sha256'
    subprocess.run(['sha256sum', '--check', '--quiet', manifest], cwd=source, check=True)
    binaries = [p for p in source.iterdir() if p.suffix == '.dll' or p.name.endswith(('.runtimeconfig.json', '.deps.json'))]
    original = files(binaries)
    assert original == {name: h for h, name in (l.split('  ') for l in manifest.read_text().splitlines())}
    assert (original[CORE + '.dll'], original[HOST + '.dll']) == (check['core_sha256'], check['host_sha256'])
    root = work / (job + '-' + flavor + '-' + cpus)
    root.mkdir()
    for p in binaries:
        shutil.copyfile(p, root / p.name)
    target = Path('bin', 'Release', 'net' + n + '.0')
    if flavor == 'count':
        scratch = work / arm / 'src' / CORE / target / (CORE + '.dll')
        assert digest(scratch) != original[CORE + '.dll']
        shutil.copyfile(scratch, root / (CORE + '.dll'))
    exercise = work / 'driver' / target / 'Exercise.dll'
    shutil.copyfile(exercise, root / exercise.name)
    loaded = files(root.iterdir())
    expected = original | {exercise.name: digest(exercise)}
    if flavor == 'count':
        expected[CORE + '.dll'] = digest(scratch)
    assert loaded == expected
    command = ['taskset', '-c', cpus, 'dotnet', 'exec', '--fx-version', TARGETS[n], '--roll-forward', 'Disable',
               '--runtimeconfig', HOST + '.runtimeconfig.json', '--depsfile', HOST + '.deps.json',
               exercise.name, flavor, str(work / 'cases.txt')]
    log = work / (root.name + '.log')
    with log.open('xb') as f:
        subprocess.run(command, cwd=root, stdout=f, stderr=subprocess.STDOUT, check=True, timeout=120)
    assert files(root.iterdir()) == expected and files(binaries) == original
    lines = log.read_text().splitlines()
    processors = 1 if cpus == '2' else 4
    assert lines[0].split() == ['IMAGES', TARGETS[n], str(processors), loaded[HOST + '.dll'].upper(),
                                loaded[CORE + '.dll'].upper(), digest(exercise).upper()]
    results = [json.loads(line[5:]) for line in lines if line.startswith('CASE ')]
    assert len(results) == 20
    print(job, cpus, flavor, len(results), flush=True)
    return dict(job=job, cpus=cpus, processors=processors, flavor=flavor, input_files=digest(manifest),
                core=loaded[CORE + '.dll'],
                host=loaded[HOST + '.dll'], driver=digest(exercise), log=digest(log), results=results)


def collect(repo, series, work):
    work.mkdir()
    assert subprocess.check_output(['dotnet', '--version'], cwd=repo).strip() == b'11.0.101'
    subprocess.run(['sha256sum', '--check', '--quiet', 'final.sha256'], cwd=series, check=True)
    runs = rows(STUDY / 'code/runs.csv')
    assert len(runs) == 8
    driver = work / 'driver'
    driver.mkdir()
    for name in ('Exercise.cs', 'Exercise.csproj'):
        shutil.copyfile(HERE / name, driver / name)
    build(driver, 'Exercise.csproj', work / 'driver.log')
    (work / 'cases.txt').write_text(''.join(','.join(r) + '\n' for r in cases()))
    sources = files(HERE / k for k in SOURCES)
    rewrites = {}
    for arm in LABELS:
        head, = {row['head'] for row in runs if row['job'].split('-')[1] == arm}
        rewrites[arm] = prepare(repo, work, arm, head)
    results = []
    for run in runs:
        n, arm, pair = run['job'].split('-')
        mode = 'off' if n == '10' else 'both'
        with (series / 'data' / f'{arm}-{n}-async-{mode}-{pair}.jsonl').open() as f:
            check = json.loads(f.readline())
        assert [check[k] for k in ('head', 'tree', 'runtime')] == [run[k] for k in ('head', 'tree', 'runtime')]
        for cpus in ('2', '2-5'):
            for flavor in ('control', 'count'):
                results.append(launch(series, work, run, check, flavor, cpus))
    assert sources == files(HERE / k for k in SOURCES)
    subprocess.run(['sha256sum', '--check', '--quiet', 'final.sha256'], cwd=series, check=True)
    with (work / 'visits.json').open('x') as f:
        json.dump(dict(sources=sources, rewrites=rewrites, runs=results), f, separators=(',', ':'))
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Enable assertions')
    parser = argparse.ArgumentParser()
    parser.add_argument('series', type=Path)
    parser.add_argument('fresh', type=Path)
    args = parser.parse_args()
    collect(HERE.parents[4], args.series.resolve(), args.fresh.resolve())
