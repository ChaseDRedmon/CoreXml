"""ITI-38 comparison with and without tiering. Keep EventPipe measurements in separate processes."""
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
M = runpy.run_path(str(HERE / 'measure.py'))
V = runpy.run_path(str(HERE.parents[1] / 'pipelines/verify.py'))
digest, check, HOST = M['digest'], M['check'], M['HOST']
PROVIDERS = 'Microsoft-Windows-DotNETRuntime:0x10019:5,SystemTextXml-ITI38-Windows:0xffffffffffffffff:5'
ARMS = ('on-short', 'on-long', 'off-short', 'off-long')
METRICS = M['BENCH'] / 'BenchmarkMetrics.cs'
BASE = 'c9f24a4d86ebd5e96d634ab08cc5e18559283691396898088511b2e5f1620ef4'
MARKERS = '''
[global::System.Diagnostics.Tracing.EventSource(Name = "SystemTextXml-ITI38-Windows")]
internal sealed class ItiWindows : global::System.Diagnostics.Tracing.EventSource
{
    internal static readonly ItiWindows Log = new();

    [global::System.Diagnostics.Tracing.Event(1)]
    public void Boundary(string mode, int phase, int requests) => WriteEvent(1, mode, phase, requests);
}
'''


def instrument(source):
    assert V['digest'](source) == BASE
    code = source.decode()
    points = ['// Warmup to stabilize', '// Force clean GC', 'long allocBefore =', 'int gen2 = GC.CollectionCount(2) - gen2Before;']
    for phase, point in enumerate(points):
        assert code.count(point) == 1
        argument = 'warmupCount' if phase < 2 else 'measureCount'
        marker = ('if (suite == "tefca-corewcf" && workload == "iti38-50" && operation == "SOAP12") '
                  f'ItiWindows.Log.Boundary(mode, {phase}, {argument});')
        code = code.replace(point, marker + '\n        ' + point if phase < 3 else point + '\n        ' + marker)
    return (code + MARKERS).encode()


def schedule(trace):
    # Each arm occupies each position once and follows each other arm once within a four-run block.
    orders = [(0, 1, 3, 2), (1, 2, 0, 3), (2, 3, 1, 0), (3, 0, 2, 1)]
    if trace:
        orders = [orders[0], orders[2]]
    for trial, order in enumerate(orders, start=1):
        for i in order:
            yield trial, ARMS[i]


def build(out, project, old):
    source = out / 'source'
    source.mkdir()
    args = ['git', 'archive', M['PRODUCT'], 'src', 'Directory.Build.props', 'Directory.Build.targets', '.editorconfig',
            'global.json', str(M['BENCH']), 'benchmarks/System.Text.Xml.Healthcare.Contracts']
    with subprocess.Popen(args, cwd=project, stdout=subprocess.PIPE) as proc:
        with tarfile.open(fileobj=proc.stdout, mode='r|') as archive:
            archive.extractall(path=source, filter='data')
        assert proc.wait() == 0
    code = source / M['SOURCE']
    assert digest(code) == M['ORIGINAL']
    code.write_bytes(code.read_bytes().replace(M['FROM'], M['TO']))
    assert digest(code) == old['build']['after']
    metrics = source / METRICS
    metrics.write_bytes(instrument(metrics.read_bytes()))
    assert subprocess.check_output(['dotnet', '--version'], cwd=source).strip() == b'11.0.101'
    shutil.copytree(HERE / 'ReadEvents', out / 'ReadEvents')
    with (out / 'build.log').open('xb') as f:
        for path in (source / M['BENCH'], out / 'ReadEvents'):
            subprocess.run(['dotnet', 'build', str(path), '-m:4', '-c', 'Release',
                            '-p:EnableNet11Benchmarks=true', '-p:UseRuntimeAsync=true'],
                           cwd=source, stdout=f, stderr=subprocess.STDOUT, timeout=780, check=True)
    dll = source / M['BENCH'] / 'bin/Release/net11.0' / HOST
    tool = out / 'ReadEvents/bin/Release/net11.0/ReadEvents.dll'
    info = dict(metrics_before=BASE, metrics_after=digest(metrics), warmup=digest(code),
                build=digest(out / 'build.log'), driver=digest(dll), parser=digest(tool))
    return dll, tool, info


def run(out, hosts, inventories, trace, tool):
    folder = out / ('diagnostic' if trace else 'untraced')
    folder.mkdir()
    results = []
    for trial, arm in schedule(trace):
        tier, count = arm.split('-')
        work, files = hosts[count], inventories[count]
        check(work, count, files)
        tag = f'{trial}-{arm}'
        csv, log = folder / (tag + '.csv'), folder / (tag + '.log')
        flags = dict(M['M']['FLAGS'], DOTNET_TieredCompilation='1' if tier == 'on' else '0')
        cmd = ['dotnet', HOST, '--run-all', '--suite', 'healthcare', '--commit', M['PRODUCT'][:7], '--csv', str(csv)]
        capture = folder / (tag + '.nettrace')
        if trace:
            cmd = ['dotnet-trace', 'collect', '--providers', PROVIDERS, '--show-child-io', '--output', str(capture),
                   '--', *cmd]
        assert Path('/sys/devices/system/cpu/cpu2/cpufreq/scaling_governor').read_text().strip() == 'performance'
        assert not capture.exists() and not csv.exists()
        with log.open('xb') as f:
            start = datetime.now(timezone.utc).isoformat()
            subprocess.run(cmd, cwd=work, env=dict(os.environ, **flags), stdout=f, stderr=subprocess.STDOUT,
                           check=True, timeout=960)
            end = datetime.now(timezone.utc).isoformat()
        text = log.read_text()
        assert text.count('[PASS]') == 15 and f'Wrote 69 rows to {csv}' in text
        data = V['read'](csv)
        assert len(data) == 69 and V['encode'](data) == csv.read_bytes()
        check(work, count, files)
        rec = dict(arm=arm, trial=trial, flags=flags, start=start, end=end, log=digest(log), csv=digest(csv))
        if trace:
            events = folder / (tag + '.json')
            with events.open('xb') as f:
                subprocess.run(['dotnet', tool, capture, work], cwd=folder, check=True, timeout=600, stdout=f)
            rec.update(trace=digest(capture), events=digest(events))
        results.append(rec)
        print('PASS', folder.name, tag, flush=True)
    return results


def study(out, project, prior, trace):
    out.mkdir()
    old = json.loads((prior / 'sessions.json').read_text())
    assert old['product'] == M['PRODUCT'] and old['tree'] == M['TREE'] and old['counts'] == M['COUNTS']
    files = {**old['unmodified'], HOST:old['changed']}
    names = ['short', 'long']
    hosts = {k:prior / k for k in names}
    for name in names:
        check(hosts[name], name, files)
    rec = dict(prior=digest(prior / 'sessions.json'), providers=PROVIDERS)
    if not trace:
        rec['untraced'] = run(out, hosts, dict.fromkeys(names, files), False, None)
        with (out / 'sessions.json').open('x') as f:
            json.dump(rec, f, indent=2)
            f.write('\n')
        return
    dll, tool, rec['build'] = build(out, project, old)
    assert digest(dll) != files[HOST]
    new = {**files, HOST:digest(dll)}
    traced = {}
    for name in names:
        host = out / name
        host.mkdir()
        for path in files:
            shutil.copyfile(dll if path == HOST else hosts[name] / path, host / path)
        if (hosts[name] / 'runtimes').is_dir():
            shutil.copytree(hosts[name] / 'runtimes', host / 'runtimes')
        (host / 'iti38-warmup.txt').write_text(str(M['COUNTS'][name]))
        check(host, name, new)
        traced[name] = host
    rec['diagnostic'] = run(out, traced, dict.fromkeys(names, new), True, tool)
    with (out / 'sessions.json').open('x') as f:
        json.dump(rec, f, indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('out', type=Path)
    parser.add_argument('--project', type=Path, required=True)
    parser.add_argument('--prior', type=Path, required=True, help='Directory containing short, long and sessions.json')
    parser.add_argument('--trace', action='store_true')
    args = parser.parse_args()
    study(args.out.resolve(), args.project.resolve(), args.prior.resolve(), args.trace)
