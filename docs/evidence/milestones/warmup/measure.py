"""Repeat the 38 updated XML pipelines using the same host with two warmup policies."""
import argparse
import json
from pathlib import Path
import runpy
import shutil

HERE = Path(__file__).resolve().parent
B = runpy.run_path(str(HERE.parent / 'balanced/measure.py'))
V = runpy.run_path(str(HERE.parent / 'pipelines/verify.py'))
APP = B['APP']
DLL = APP + '.dll'
PRODUCT = '42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82'
DRIVER = '265c075087c2a3818509a5fd5ec43dbf5c27bfdc'
EXTRA = ['min_warmup_ms', 'warmup_requests', 'warmup_elapsed_ms']
MINIMUM_MS = 2000
HEADER = ('commit,os,runtime,suite,workload,operation,mode,concurrency,request_bytes,response_bytes,requests,'
          'elapsed_s,requests_per_second,mib_per_second,mean_ms,p50_ms,p95_ms,p99_ms,ttfb_p50_ms,managed_b_per_req,'
          'gen0_per_1k,gen1_per_1k,gen2_per_1k,peak_rss_kib,rps_ratio_vs_native,alloc_ratio_vs_native').split(',')
# Fixture order per mode in the five suite drivers.
COUNTS = {'aspnetcore':[300,400,200,200,100,100,5,5,2,1], 'corewcf':[250,300,150,80,3],
          'cq-aspnetcore':[40,15,5,15], 'cq-corewcf':[80,40,25], 'fhir-aspnetcore':[40,15,3,30,10,2],
          'fhir-httpclient':[25], 'tefca-aspnetcore':[100,50,50,30,30], 'tefca-corewcf':[100,50,30,30]}
digest, execute, inventory = (B[k] for k in ('digest', 'execute', 'inventory'))


def schedule():
    for key, trial, suite in B['schedule']():
        yield key[-2:], trial, suite, 'default' if key.startswith('post') else 'extended'


def validate(rows, n, suite, policy):
    assert len(rows) == B['SUITES'][suite][0]
    extended = policy == 'extended'
    assert list(rows[0]) == HEADER + (EXTRA if extended else [])
    minima = {k:iter(v) for k,v in COUNTS.items()}
    by_case = {}
    for row in rows:
        V['validate'](row)
        assert row['runtime'] == B['VERSIONS'][n] and row['commit'] == DRIVER[:7]
        name = row['suite']
        assert (name if name in ('aspnetcore', 'corewcf') else 'healthcare') == suite
        key = V['key'](row)[:-1]
        if key not in by_case:
            by_case[key] = next(minima[name])
        if extended:
            assert int(row['min_warmup_ms']) == MINIMUM_MS
            assert int(row['warmup_requests']) >= by_case[key]
            assert MINIMUM_MS <= float(row['warmup_elapsed_ms']) < 960000
    assert len(by_case) * 3 == len(rows)
    assert len({V['key'](r) for r in rows}) == len(rows)


def collect(out, sources):
    out.mkdir()
    hosts = {}
    info = dict(product=PRODUCT, driver=DRIVER, flags=B['FLAGS'], minimum_ms=MINIMUM_MS,
                original={}, hosts={}, checks={}, runs=[])
    for n, (src, driver) in sources.items():
        host = out / ('net' + n)
        host.mkdir()
        files = inventory(src)
        assert APP + '.runtimeconfig.json' in files and APP + '.deps.json' in files
        assert DLL in files and driver.name == DLL and digest(driver) != files[DLL]
        for name in files:
            shutil.copyfile(driver if name == DLL else src / name, host / name)
        if (src / 'runtimes').is_dir():
            shutil.copytree(src / 'runtimes', host / 'runtimes')
        info['original'][n] = files
        info['hosts'][n] = inventory(host)
        assert info['hosts'][n] == {**files, DLL:digest(driver)}
        hosts[n] = host
        log = out / ('verify-' + n + '.log')
        info['checks'][n] = execute(host, ['--e2e-verify'], log)
        assert '[e2e-verify] ALL PASSED' in log.read_text()
    for n, trial, suite, policy in schedule():
        host = hosts[n]
        assert inventory(host) == info['hosts'][n]
        tag = f'{n}-{trial}-{suite}-{policy}'
        path, log = out / (tag + '.csv'), out / (tag + '.log')
        options = ['--min-warmup-ms', str(MINIMUM_MS)] if policy == 'extended' else []
        argv = ['--run-all', '--suite', suite, '--commit', DRIVER[:7], '--csv', str(path), *options]
        assert not path.exists()
        result = execute(host, argv, log)
        expected, passes = B['SUITES'][suite]
        text = log.read_text()
        assert text.count('[PASS]') == passes and f'Wrote {expected} rows to {path}' in text
        assert ('[warmup]' in text) == bool(options)
        rows = V['read'](path)
        validate(rows, n, suite, policy)
        assert V['encode'](rows) == path.read_bytes() and inventory(host) == info['hosts'][n]
        info['runs'].append(dict(runtime=n, trial=trial, suite=suite, policy=policy, csv=digest(path), **result))
        print('PASS', tag, expected, flush=True)
    for n, (src, driver) in sources.items():
        assert inventory(src) == info['original'][n] and digest(driver) == info['hosts'][n][DLL]
    with (out / 'sessions.json').open('x') as f:
        json.dump(info, f, indent=2)
        f.write('\n')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('out', type=Path)
    for n in B['VERSIONS']:
        parser.add_argument('--host' + n, required=True, type=Path)
        parser.add_argument('--driver' + n, required=True, type=Path)
    args = parser.parse_args()
    collect(args.out.resolve(), {n:(getattr(args,'host'+n).resolve(), getattr(args,'driver'+n).resolve())
                                 for n in B['VERSIONS']})
