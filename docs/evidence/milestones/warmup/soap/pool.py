"""Keep the warmed SOAP suite unchanged apart from a binding pool setting and a post-GC sample."""
import argparse
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import tarfile

HERE = Path(__file__).resolve().parent
T = runpy.run_path(str(HERE / 'trace.py'))
M, B, V, digest, DLL, DRIVER, BENCH = (T[k] for k in ('M','B','V','digest','DLL','DRIVER','BENCH'))
BINDING = BENCH / 'CoreWcfBenchmarks.cs'
ORIGINAL = 'b48c7d16c6cc2bbeaab38ac4832facd29d74f409f421b9883e184afd09d9850b'
POOLS = {'basic':524288, 'same':524288, '2m':2097152, '8m':8388608}
SWITCH = '''var custom = new global::CoreWCF.Channels.CustomBinding(basic);
                var transport = custom.Elements.Find<global::CoreWCF.Channels.HttpTransportBindingElement>()
                    ?? throw new InvalidOperationException("Missing HTTP transport.");
                if (transport.MaxBufferPoolSize != 524288 || transport.MaxBufferSize != 64 * 1024 * 1024 ||
                    transport.MaxReceivedMessageSize != 64 * 1024 * 1024)
                    throw new InvalidOperationException("Unexpected HTTP quotas.");
                string profile = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "pool.txt"));
                switch (profile)
                {
                    case "basic":
                    case "same":
                        break;
                    case "2m":
                        transport.MaxBufferPoolSize = 2 * 1024 * 1024;
                        break;
                    case "8m":
                        transport.MaxBufferPoolSize = 8 * 1024 * 1024;
                        break;
                    default:
                        throw new InvalidOperationException("Unexpected profile.");
                }
                global::CoreWCF.Channels.Binding binding = profile == "basic" ? basic : custom;
                Console.WriteLine($"[pool] {profile} {singleMode ?? "verify"} {transport.MaxBufferPoolSize}");

                app.UseServiceModel(builder =>'''


def instrument(path, data):
    code = data.decode()
    if path == BINDING:
        assert V['digest'](data) == ORIGINAL
        decl = 'var binding = new global::CoreWCF.BasicHttpBinding'
        setup = 'app.UseServiceModel(builder =>'
        assert code.count(decl) == code.count(setup) == 1
        return code.replace(decl, decl.replace('binding','basic')).replace(setup, SWITCH).encode()
    assert path == T['SOURCE'] and V['digest'](data) == T['BEFORE']
    arrays = 'double[] latenciesMs = new double[measureCount];'
    stop = 'int gen2 = GC.CollectionCount(2) - gen2Before;'
    assert code.count(arrays) == code.count(stop) == 1
    code = code.replace(arrays, 'long heap = GC.GetTotalMemory(false);\n        ' + arrays)
    code = code.replace(stop, stop + '\n        Console.WriteLine($"[heap] {mode} {workload} {concurrency} {heap}");')
    return code.encode()


def build(out, project):
    source = out / 'source'
    source.mkdir()
    args = ['git','archive',DRIVER,'src','Directory.Build.props','Directory.Build.targets','.editorconfig',
            'global.json',str(BENCH),'benchmarks/System.Text.Xml.Healthcare.Contracts']
    with subprocess.Popen(args, cwd=project, stdout=subprocess.PIPE) as proc:
        with tarfile.open(fileobj=proc.stdout, mode='r|') as archive:
            archive.extractall(path=source, filter='data')
        assert proc.wait() == 0
    after = {}
    for path in (BINDING, T['SOURCE']):
        target = source / path
        target.write_bytes(instrument(path,target.read_bytes()))
        after[path.name] = digest(target)
    assert subprocess.check_output(['dotnet','--version'],cwd=source).strip() == b'11.0.101'
    with (out / 'build.log').open('xb') as f:
        for flags in ([], ['-p:EnableNet11Benchmarks=true','-p:UseRuntimeAsync=true']):
            subprocess.run(['dotnet','build',source/BENCH,'-c','Release','-m:4',*flags],cwd=source,stdout=f,
                           stderr=subprocess.STDOUT,timeout=720,check=True)
    binaries = {n:source / BENCH / 'bin/Release' / ('net'+n+'.0') / DLL for n in B['VERSIONS']}
    return binaries, dict(source=after, build=digest(out / 'build.log'),
                          drivers={n:digest(p) for n,p in binaries.items()})


def schedule():
    # For each runtime, each profile comes before each other profile once in the same block.
    names = list(POOLS)
    orders = [(0,1,3,2),(1,2,0,3),(2,3,1,0),(3,0,2,1)]
    for trial, order in enumerate(orders,1):
        for n in (['11','10'] if trial % 2 else ['10','11']):
            for i in (order if n == '11' else reversed(order)):
                yield trial,n,names[i]


def parse(log, rows, profile):
    text = log.read_text()
    assert text.count('[PASS]') == 3 and '[warmup]' in text and 'Wrote 15 rows' in text
    assert [s for s in text.splitlines() if s.startswith('[pool]')] == [
        f'[pool] {profile} {mode} {POOLS[profile]}' for mode in ['verify',*V['MODES']]]
    sizes = [s.split() for s in text.splitlines() if s.startswith('[heap]')]
    heaps = []
    for r, (label,mode,workload,c,heap) in zip(rows,sizes,strict=True):
        assert label == '[heap]' and (mode,workload,c) == (r['mode'],r['workload'],r['concurrency'])
        assert int(heap) > 0
        heaps.append(int(heap))
    return heaps


def run(out, project, prior, input_hash):
    out.mkdir()
    record = prior / 'sessions.json'
    assert digest(record) == input_hash
    original = json.loads(record.read_text())
    assert original['product'] == M['PRODUCT'] and original['driver'] == DRIVER and original['flags'] == B['FLAGS']
    drivers, meta = build(out, project)
    info = dict(input=input_hash, driver=DRIVER, build=meta, flags=B['FLAGS'], pools=POOLS, hosts={}, runs=[])
    for n, driver in drivers.items():
        old = prior / ('net'+n)
        files = original['hosts'][n]
        assert B['inventory'](old) == files and digest(driver) != files[DLL]
        info['hosts'][n] = {**files, DLL:digest(driver)}
        for profile in POOLS:
            host = out / (n+'-'+profile)
            host.mkdir()
            for name in files:
                shutil.copyfile(driver if name == DLL else old / name, host / name)
            if (old / 'runtimes').is_dir():
                shutil.copytree(old / 'runtimes', host / 'runtimes')
            (host/'pool.txt').write_text(profile)
            assert B['inventory'](host) == info['hosts'][n]
    for trial,n,profile in schedule():
        host = out / (n+'-'+profile)
        assert B['inventory'](host) == info['hosts'][n] and (host/'pool.txt').read_text() == profile
        tag = f'{trial}-{n}-{profile}'
        log, table = out / (tag+'.log'), out / (tag+'.csv')
        assert not table.exists()
        result = B['execute'](host,['--run-all','--suite','corewcf','--commit',DRIVER[:7],'--csv',str(table),
                                    '--min-warmup-ms','2000'],log)
        assert B['inventory'](host) == info['hosts'][n] and (host/'pool.txt').read_text() == profile
        rows = V['read'](table)
        M['validate'](rows,n,'corewcf','extended')
        assert V['encode'](rows) == table.read_bytes()
        heaps = parse(log, rows, profile)
        info['runs'].append(dict(trial=trial, runtime=n, profile=profile, csv=digest(table), heaps=heaps, **result))
        print('PASS',tag,[(r['mode'],r['managed_b_per_req']) for r in rows if r['workload']=='order-256'],flush=True)
    with (out / 'sessions.json').open('x') as f:
        json.dump(info,f,indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('--project',type=Path,required=True)
    parser.add_argument('--prior',type=Path,required=True)
    parser.add_argument('--input-sha256',default=T['SESSIONS'],help='Digest of the chosen warmup sessions.json for a new study.')
    args = parser.parse_args()
    run(args.out.resolve(),args.project.resolve(),args.prior.resolve(),args.input_sha256)
