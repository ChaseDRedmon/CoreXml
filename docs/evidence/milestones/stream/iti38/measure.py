"""Repeat the .NET 11 ITI-38 SOAP workload with a longer, separately compiled warmup."""
import argparse
import itertools
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import tarfile

HERE = Path(__file__).resolve().parent
M = runpy.run_path(str(HERE.parents[1] / 'balanced/measure.py'))
APP = M['APP']
HOST = APP + '.dll'
BENCH = Path('benchmarks', APP)
SOURCE = BENCH / 'TefcaBenchmarks.cs'
FROM = b'"iti38-50", "SOAP12", mode, 1, s38.Length, 50, 200,'
TO = FROM.replace(b', 50,', b', int.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, '
                  b'"iti38-warmup.txt")), global::System.Globalization.CultureInfo.InvariantCulture),')
PRODUCT = '42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82'
TREE = '4f4c54afa4edf9eafae779c52b70f8b9a8229849'
ORIGINAL = '66ad745d1af4f9053ec3fff21544d3d4c3affcaa160438b16f4640535e8ccd63'
COUNTS = {'unmodified': 50, 'short': 50, 'long': 2048}
digest, execute, inventory = (M[k] for k in ('digest', 'execute', 'inventory'))


def schedule():
    for trial, order in enumerate(itertools.permutations(COUNTS), start=1):
        for arm in order:
            yield trial, arm


def build(out, project):
    def git(*args):
        return subprocess.check_output(['git', *args], cwd=project).decode().strip()

    assert git('rev-parse', PRODUCT + '^{tree}') == TREE
    tree = out / 'source'
    tree.mkdir()
    command = ['git', 'archive', PRODUCT, 'src', 'Directory.Build.props', 'Directory.Build.targets',
               '.editorconfig', 'global.json', str(BENCH), 'benchmarks/System.Text.Xml.Healthcare.Contracts']
    with subprocess.Popen(command, cwd=project, stdout=subprocess.PIPE) as proc:
        with tarfile.open(fileobj=proc.stdout, mode='r|') as archive:
            archive.extractall(path=tree, filter='data')
        assert proc.wait() == 0
    code = tree / SOURCE
    original = code.read_bytes()
    assert digest(code) == ORIGINAL and original.count(FROM) == 1
    code.write_bytes(original.replace(FROM, TO))
    assert subprocess.check_output(['dotnet', '--version'], cwd=tree).strip() == b'11.0.101'
    buildlog = out / 'build.log'
    with buildlog.open('xb') as f:
        subprocess.run(['dotnet', 'build', str(BENCH), '-m:4', '-c', 'Release',
                        '-p:EnableNet11Benchmarks=true', '-p:UseRuntimeAsync=true'],
                       cwd=tree, stdout=f, stderr=subprocess.STDOUT, timeout=780, check=True)
    assert code.read_bytes() == original.replace(FROM, TO)
    return (tree / BENCH / 'bin/Release/net11.0' / HOST,
            dict(sdk='11.0.101', before=ORIGINAL, after=digest(code), log=digest(buildlog)))


def check(work, arm, files):
    assert inventory(work) == files
    setting = work / 'iti38-warmup.txt'
    if arm == 'unmodified':
        assert not setting.exists()
    else:
        assert setting.read_text() == str(COUNTS[arm])


def collect(out, project, retained):
    out.mkdir()
    control = inventory(retained)
    assert HOST in control and len(control) == 30
    dll, buildinfo = build(out, project)
    assert digest(dll) != control[HOST]
    rec = dict(product=PRODUCT, tree=TREE, flags=M['FLAGS'], build=buildinfo, counts=COUNTS,
               unmodified=control, changed=digest(dll), checks={}, runs=[])
    hosts = {}
    for arm in COUNTS:
        host = out / arm
        host.mkdir()
        for name in control:
            shutil.copyfile(dll if name == HOST and arm != 'unmodified' else retained / name, host / name)
        if (retained / 'runtimes').is_dir():
            shutil.copytree(retained / 'runtimes', host / 'runtimes')
        files = control.copy()
        if arm != 'unmodified':
            files[HOST] = rec['changed']
            (host / 'iti38-warmup.txt').write_text(str(COUNTS[arm]))
        hosts[arm] = host, files
        check(host, arm, files)
        log = out / (arm + '.log')
        rec['checks'][arm] = execute(host, ['--e2e-verify'], log)
        assert '[e2e-verify] ALL PASSED' in log.read_text()
    for trial, arm in schedule():
        host, files = hosts[arm]
        check(host, arm, files)
        tag = f'{trial}-{arm}'
        csv, log = out / (tag + '.csv'), out / (tag + '.log')
        assert not csv.exists()
        run = execute(host, ['--run-all', '--suite', 'healthcare', '--commit', PRODUCT[:7], '--csv', str(csv)], log)
        text = log.read_text()
        assert text.count('[PASS]') == 15 and f'Wrote 69 rows to {csv}' in text
        rec['runs'].append(dict(trial=trial, arm=arm, csv=digest(csv), **run))
        check(host, arm, files)
        print('PASS', tag, flush=True)
    assert inventory(retained) == control and digest(dll) == rec['changed']
    with (out / 'sessions.json').open('x') as f:
        json.dump(rec, f, indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('out', type=Path)
    parser.add_argument('--project', type=Path, required=True)
    parser.add_argument('--retained', type=Path, required=True, help='Unmodified current11 Release directory')
    args = parser.parse_args()
    collect(args.out.resolve(), args.project.resolve(), args.retained.resolve())
