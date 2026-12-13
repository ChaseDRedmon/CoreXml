"""Replay every HTTP warmup comparison from the raw trial rows and run manifest."""
import argparse
from datetime import datetime
import json
from pathlib import Path
import re
import runpy
import shutil
from statistics import median
import subprocess

HERE = Path(__file__).resolve().parent
review_patch = runpy.run_path(str(HERE.parent / "verification/patch.py"))["review_patch"]
M = runpy.run_path(str(HERE / 'measure.py'))
B, V, DLL, digest = (M[k] for k in ('B', 'V', 'DLL', 'digest'))
FAMILIES = runpy.run_path(str(HERE.parent / 'balanced/verify.py'))['FAMILIES']
SETTINGS = {
    '10': ('c8125708b6bde48a6e77fca24632c7dba446a1a4d08af8e22fa3878c0b0a5de1',
           'f8bd1713a3691d58eb332a71675f129385b91e852b66e7b6761cae1f34d4efd2'),
    '11': ('9e42e8a1e0408c26f738f5672b5f1aa89b8b83698e657e66a280a09199f0baea',
           '1c1d530a0c5048f8086c8d8289aab7513c02a9f836e1c1ba733b312cda3122a6')
}
TREE = '98f503f98a5c2aea3c2764a1be7ff284765aa1cf'
PATCH = 'dc1e0f0fed38e1a49f72ee49820c8ed84d72fb1fbf6cea2b20171927eadb28ae'
DRIVERS = {'10':'4fe485ec399d61311f2cb036e369f3e73bcb06a1f6095f9cd25ec4be7479a4d7', '11':'d2af28daecd2852098d3d75ba502da864a623dae3209ed6e8f398859598238c5'}


def check_gates(folder, base):
    assert digest(folder / 'manifests.csv') == '28a9cb700fdab08751de60f8573d1895e070d5bafd32a2fb12c528b369d9ed7b'
    info = V['read'](folder / 'manifests.csv')
    assert [r['label'] for r in info] == ['regression','http','failed-first-run']
    assert all(re.fullmatch('[0-9a-f]{64}', r['sha256']) for r in info)
    checks = V['read'](folder / 'checks.csv')
    assert len(checks) == len({(r['group'],r['command']) for r in checks}) == 33
    assert all(r['status'] == 'PASS' and re.fullmatch('[0-9a-f]{64}',r['log_sha256']) for r in checks)
    assert {r['command'] for r in checks if r['group']=='http'} == {
        'build11-Release','build11-Debug','cli10','cli11','bridge10','bridge11'}
    keys = ['configuration','suite','target','assembly']
    previous = {tuple(r[c] for c in keys):int(r['passed']) for r in V['read'](base / 'tests.csv')}
    tests = V['read'](folder / 'tests.csv')
    assert len(tests) == len(previous) == 34 and sum(int(r['passed']) for r in tests) == 40986
    for r in tests:
        count = previous.pop(tuple(r[c] for c in keys))
        added = 9 if r['assembly'] == 'system.text.xml.integration.tests.dll' else 0
        assert int(r['passed']) == count + added and r['failed'] == r['skipped'] == '0'
        assert re.fullmatch('[0-9a-f]{64}',r['trx_sha256'])
    assert not previous
    assert {r['tfm']:r['sha256'] for r in V['read'](folder / 'drivers.csv')} == {
        'net10.0':DRIVERS['10'],'net11.0':DRIVERS['11']}
    print('PASS 34 test reports and 33 commands')


def check_git(project):
    def git(*args):
        return subprocess.check_output(['git', *args], cwd=project)
    old, new = M['PRODUCT'], M['DRIVER']
    assert git('rev-parse', new + '^{tree}').decode().strip() == TREE
    assert git('rev-parse', new + ':src') == git('rev-parse', old + ':src')
    git('merge-base', '--is-ancestor', old, new)
    patch = review_patch(project, old, new)
    assert V['digest'](patch) == PATCH
    print('PASS benchmark patch', PATCH)


def capture(folder, out):
    sessions = folder / 'sessions.json'
    rec = json.loads(sessions.read_text())
    assert len(list(folder.glob('*.log'))) == 50 and len(list(folder.glob('*.csv'))) == 48
    for n, check in rec['checks'].items():
        log = folder / ('verify-' + n + '.log')
        assert digest(log) == check['log'] and '[e2e-verify] ALL PASSED' in log.read_text()
        assert B['inventory'](folder / ('net' + n)) == rec['hosts'][n]
    raw = []
    for r in rec['runs']:
        tag = '{runtime}-{trial}-{suite}-{policy}'.format(**r)
        path, log = folder / (tag + '.csv'), folder / (tag + '.log')
        assert digest(log) == r['log'] and digest(path) == r['csv']
        assert log.read_text().count('[PASS]') == B['SUITES'][r['suite']][1]
        rows = V['read'](path)
        assert V['encode'](rows) == path.read_bytes()
        for row in rows:
            if r['policy'] == 'default':
                row.update(dict.fromkeys(M['EXTRA'], ''))
            raw.append(dict(stage=r['policy'] + r['runtime'], repeat=r['trial'], **row))
    out.mkdir(exist_ok=True)
    assert not (out / 'sessions.json').exists()
    shutil.copyfile(sessions, out / 'sessions.json')
    V['publish'](out / 'trials.csv', raw, True)


def verify(out, http):
    rec = json.loads((out / 'sessions.json').read_text())
    assert rec['product'] == M['PRODUCT'] and rec['driver'] == M['DRIVER']
    assert rec['flags'] == B['FLAGS'] and rec['minimum_ms'] == 2000 == M['MINIMUM_MS']
    assert digest(http / 'receipts.json') == '11cb4c0906118202d375e0d8b7bfab714aa5a270e20249b7950cf7a84447e0b7'
    assert digest(http / 'trials.csv') == '7b697f3393ff0f2497e6ab6ad2dda7653bc215c2aacf7c087146fd6011aabf96'
    previous = json.loads((http / 'receipts.json').read_text())
    original = V['read'](http / 'trials.csv')
    assert previous['product'] == M['PRODUCT']
    assert list(rec['checks']) == list(rec['hosts']) == list(rec['original']) == ['10','11']
    for n, (deps, config) in SETTINGS.items():
        files = {k + '.dll':v for k,v in previous['hosts']['current' + n]['assemblies'].items()}
        files[M['APP'] + '.deps.json'] = deps
        files[M['APP'] + '.runtimeconfig.json'] = config
        assert rec['original'][n] == files and files[DLL] != DRIVERS[n]
        assert rec['hosts'][n] == {**files, DLL:DRIVERS[n]}
    end = None
    for entry in [*rec['checks'].values(), *rec['runs']]:
        start, stop = (datetime.fromisoformat(entry[k]) for k in ('start','end'))
        assert start.tzinfo and start < stop and (end is None or end <= start)
        assert re.fullmatch('[0-9a-f]{64}', entry['log'])
        end = stop
    rows = V['read'](out / 'trials.csv')
    assert len(rows) == 1824 and sum(int(r['requests']) for r in rows) == 952128
    assert V['encode'](rows) == (out / 'trials.csv').read_bytes()
    split = iter(rows)
    for run, expected in zip(rec['runs'], M['schedule'](), strict=True):
        assert tuple(run[k] for k in ('runtime','trial','suite','policy')) == expected
        n, trial, suite, policy = expected
        group = [next(split).copy() for _ in range(B['SUITES'][suite][0])]
        for row in group:
            assert (row.pop('stage'),row.pop('repeat')) == (policy + n,str(trial))
            if policy == 'default':
                for k in M['EXTRA']:
                    assert row.pop(k) == ''
        M['validate'](group, n, suite, policy)
        assert V['digest'](V['encode'](group)) == run['csv']
        prior = [r for r in original if r['stage'] == 'current' + n and r['repeat'] == '1' and
                 (r['suite'] if r['suite'] in ('aspnetcore','corewcf') else 'healthcare') == suite]
        assert list(map(V['key'], group)) == list(map(V['key'], prior))
    assert next(split,None) is None
    tables = {}
    for n in SETTINGS:
        ref = V['aggregate']([r for r in original if r['stage'] == 'current' + n], 3)
        for policy in ('default','extended'):
            stage = policy + n
            tables[stage] = V['aggregate']([r for r in rows if r['stage'] == stage], 4)
            assert len(list(V['matched'](ref,tables[stage]))) == 114
    return rows, tables


def changes(rows, tables):
    values = {(r['stage'],int(r['repeat']),V['key'](r)):r for r in rows}
    assert len(values) == len(rows)
    for n in SETTINGS:
        for k,a,b in V['matched'](tables['default'+n], tables['extended'+n]):
            row = {name:a[name] for name in ['runtime',*V['KEY'],'request_bytes','response_bytes','requests']}
            short = [values['default'+n,i,k] for i in range(1,5)]
            long = [values['extended'+n,i,k] for i in range(1,5)]
            for name in M['EXTRA'][1:]:
                stats = [float(r[name]) for r in long]
                row[name+'_min'] = min(stats)
                row[name+'_max'] = max(stats)
            for name in ('managed_b_per_req','requests_per_second','p95_ms','p99_ms','gen2_per_1k'):
                row['default_'+name] = a[name]
                row['extended_'+name] = b[name]
                if name == 'gen2_per_1k':
                    continue
                ratios = [float(y[name])/float(x[name]) for x,y in zip(short,long,strict=True)]
                row[name+'_paired_pct'] = round(100*(median(ratios)-1),5)
                row[name+'_higher'] = sum(v>1 for v in ratios)
                row[name+'_lower'] = sum(v<1 for v in ratios)
            yield row


def summary(tables):
    for n, runtime in B['VERSIONS'].items():
        pairs = list(V['matched'](tables['default'+n], tables['extended'+n]))
        for scope,(count,include) in FAMILIES.items():
            for mode in V['MODES']:
                group = [(a,b) for k,a,b in pairs if k[-1] == mode and include(k)]
                assert len(group) == count
                yield dict(runtime=runtime,scope=scope,mode=mode,**V['stats'](group,'default','extended'))


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--out', type=Path, default=HERE)
    parser.add_argument('--http', type=Path, default=HERE.parent / 'stream/http')
    parser.add_argument('--capture', type=Path)
    parser.add_argument('--project', type=Path, default=HERE.parents[3])
    args = parser.parse_args()
    check_git(args.project)
    check_gates(args.out / 'verification', args.http.parent / 'verification')
    if args.capture:
        capture(args.capture, args.out)
    rows, tables = verify(args.out, args.http)
    for file, data in (('medians', [r for group in tables.values() for r in group.values()]),
                       ('changes', list(changes(rows,tables))), ('summary', list(summary(tables)))):
        V['publish'](args.out / (file + '.csv'), data, bool(args.capture))
