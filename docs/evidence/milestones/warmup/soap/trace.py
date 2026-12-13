"""Isolate allocation samples in the 400 measured CoreWCF order-256 operations per mode."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
import tarfile

HERE = Path(__file__).resolve().parent
M = runpy.run_path(str(HERE.parent / 'measure.py'))
B, V, APP, DLL, DRIVER, digest = (M[k] for k in ('B','V','APP','DLL','DRIVER','digest'))
BENCH = Path('benchmarks') / APP
SOURCE = BENCH / 'BenchmarkMetrics.cs'
BEFORE = 'd950437b143094f01f910eaf80ebcc356daada5befe3c408ca96c8a9d5b79947'
SESSIONS = '1e97356a7a328eec34014258a78b3c693086b05dd962a15448ccc2a79d7e32ad'
PROVIDER = 'SystemTextXml-SOAP256-Alloc:0xffffffffffffffff:5'
MARKER = '''
[global::System.Diagnostics.Tracing.EventSource(Name = "SystemTextXml-SOAP256-Alloc")]
internal sealed class SoapAllocationWindows : global::System.Diagnostics.Tracing.EventSource
{
    internal static readonly SoapAllocationWindows Log = new();

    [global::System.Diagnostics.Tracing.Event(1)]
    public void Boundary(string mode, int phase, int count) => WriteEvent(1, mode, phase, count);
}
'''


def changed(data):
    assert V['digest'](data) == BEFORE
    code = data.decode()
    points = ['long allocBefore =', 'int gen2 = GC.CollectionCount(2) - gen2Before;']
    for i, point in enumerate(points):
        assert code.count(point) == 1
        mark = ('if (suite == "corewcf" && workload == "order-256" && operation == "SOAP") '
                f'SoapAllocationWindows.Log.Boundary(mode, {i}, measureCount);')
        code = code.replace(point, mark + '\n        ' + point if i == 0 else point + '\n        ' + mark)
    # The launched RSS helper must not suspend for its parent's private dotnet-trace session.
    start = 'using var proc = Process.Start(psi)'
    assert code.count(start) == 1
    code = code.replace(start, 'psi.Environment.Remove("DOTNET_DiagnosticPorts");\n        ' + start)
    return (code + MARKER).encode()


def build(out, project):
    source = out / 'source'
    source.mkdir()
    args = ['git','archive',DRIVER,'src','Directory.Build.props','Directory.Build.targets','.editorconfig',
            'global.json',str(BENCH),'benchmarks/System.Text.Xml.Healthcare.Contracts']
    with subprocess.Popen(args, cwd=project, stdout=subprocess.PIPE) as proc:
        with tarfile.open(fileobj=proc.stdout, mode='r|') as archive:
            archive.extractall(path=source, filter='data')
        assert proc.wait() == 0
    metrics = source / SOURCE
    metrics.write_bytes(changed(metrics.read_bytes()))
    assert subprocess.check_output(['dotnet','--version'],cwd=source).strip() == b'11.0.101'
    shutil.copytree(HERE / 'Read', out / 'Read')
    with (out / 'build.log').open('xb') as f:
        for path, extra in [(out / 'Read', []), (source / BENCH, []),
                            (source / BENCH, ['-p:EnableNet11Benchmarks=true','-p:UseRuntimeAsync=true'])]:
            subprocess.run(['dotnet','build',path,'-c','Release','-m:4',*extra], cwd=source, stdout=f,
                           stderr=subprocess.STDOUT, timeout=720, check=True)
    tool = out / 'Read/bin/Release/net11.0/Read.dll'
    drivers = {n:source / BENCH / 'bin/Release' / ('net'+n+'.0') / DLL for n in B['VERSIONS']}
    info = dict(before=BEFORE, after=digest(metrics), build=digest(out / 'build.log'), reader=digest(tool),
                drivers={n:digest(path) for n,path in drivers.items()})
    return tool, drivers, info


def schedule():
    for trial in (1, 2):
        for n in (['11','10'] if trial == 1 else ['10','11']):
            early = (trial == 1) == (n == '11')
            for policy in (['default','extended'] if early else ['extended','default']):
                yield trial, n, policy


def run(out, project, prior, input_hash):
    out.mkdir()
    record = prior / 'sessions.json'
    assert digest(record) == input_hash
    original = json.loads(record.read_text())
    assert original['product'] == M['PRODUCT'] and original['driver'] == DRIVER and original['flags'] == B['FLAGS']
    tool, drivers, build_info = build(out, project)
    info = dict(input=input_hash, driver=DRIVER, build=build_info, flags=B['FLAGS'], provider=PROVIDER,
                profile='gc-verbose', hosts={}, runs=[])
    for n, driver in drivers.items():
        old, host = (p / ('net'+n) for p in (prior, out))
        host.mkdir()
        files = original['hosts'][n]
        assert B['inventory'](old) == files and digest(driver) != files[DLL]
        for name in files:
            shutil.copyfile(driver if name == DLL else old / name, host / name)
        if (old / 'runtimes').is_dir():
            shutil.copytree(old / 'runtimes', host / 'runtimes')
        info['hosts'][n] = {**files, DLL:digest(driver)}
        assert B['inventory'](host) == info['hosts'][n]
    for trial, n, policy in schedule():
        host = out / ('net'+n)
        assert B['inventory'](host) == info['hosts'][n]
        tag = f'{trial}-{n}-{policy}'
        trace, log, table, events = (out / (tag + suffix) for suffix in ('.nettrace','.log','.csv','.json'))
        extra = ['--min-warmup-ms','2000'] if policy == 'extended' else []
        command = ['dotnet-trace','collect','--profile','gc-verbose','--providers',PROVIDER,'--output',trace,
                   '--show-child-io','--','dotnet',DLL,'--run-all','--suite','corewcf',
                   '--commit',DRIVER[:7],'--csv',table,*extra]
        assert not trace.exists() and not table.exists()
        with log.open('xb') as f:
            start = datetime.now(timezone.utc).isoformat()
            subprocess.run(command, cwd=host, stdout=f, stderr=subprocess.STDOUT,
                           env=dict(os.environ, **B['FLAGS']), check=True, timeout=660)
            stop = datetime.now(timezone.utc).isoformat()
        assert B['inventory'](host) == info['hosts'][n]
        text = log.read_text()
        assert text.count('[PASS]') == 3 and f'Wrote 15 rows to {table}' in text
        rows = V['read'](table)
        M['validate'](rows,n,'corewcf',policy)
        assert V['encode'](rows) == table.read_bytes()
        with events.open('xb') as f:
            subprocess.run(['dotnet',tool,trace], stdout=f, cwd=out, timeout=720, check=True)
        info['runs'].append(dict(trial=trial, runtime=n, policy=policy, start=start, stop=stop,
                                 trace=digest(trace), log=digest(log), csv=digest(table), events=digest(events)))
        print('PASS', tag, [(r['mode'],r['managed_b_per_req']) for r in rows if r['workload']=='order-256'], flush=True)
    with (out / 'sessions.json').open('x') as f:
        json.dump(info,f,indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('--project',type=Path,required=True)
    parser.add_argument('--prior',type=Path,required=True,help='Original HTTP warmup output, with the two hosts.')
    parser.add_argument('--input-sha256',default=SESSIONS,help='Digest of the chosen warmup sessions.json for a new study.')
    args = parser.parse_args()
    run(args.out.resolve(),args.project.resolve(),args.prior.resolve(),args.input_sha256)
