"""Verify sampled allocation sites and the independent CoreWCF pool sweep."""
import argparse
import collections
from datetime import datetime
import json
from pathlib import Path
import re
import runpy
import shutil
from statistics import median
import subprocess

HERE = Path(__file__).resolve().parent
P = runpy.run_path(str(HERE / 'pool.py'))
T, V, M, B, digest, DLL, DRIVER = (P[k] for k in ('T','V','M','B','digest','DLL','DRIVER'))
TRIALS = '90c2fa1753e0ab2732da8f57025bb781d43de3239da350be1e8bbae369fb18d9'
SESSIONS = {'trace':'038946d0b0603243005ae14d6ee939322ab09a65139c10e199037f0d6d850890',
            'pool':'2df8209343d487f2448352c4dbdb5bf1416adc4245d09849814450dfab212b9d'}


def code(project,path):
    return subprocess.check_output(['git','show',f'{DRIVER}:{path}'],cwd=project)


def capture(folder, out, trace):
    out.mkdir()
    manifest = folder / 'sessions.json'
    rec = json.loads(manifest.read_text())
    shutil.copyfile(manifest,out / 'sessions.json')
    raw = []
    for r in rec['runs']:
        mode = r['policy' if trace else 'profile']
        tag = f"{r['trial']}-{r['runtime']}-{mode}"
        log, table = (folder / (tag + ext) for ext in ('.log','.csv'))
        assert digest(log) == r['log'] and digest(table) == r['csv']
        rows = V['read'](table)
        if trace:
            assert log.read_text().count('[PASS]') == 3
            events = folder / (tag+'.json')
            assert digest(folder / (tag+'.nettrace')) == r['trace'] and digest(events) == r['events']
            shutil.copyfile(events,out / events.name)
        else:
            assert P['parse'](log,rows,mode) == r['heaps']
        for i,row in enumerate(rows):
            if trace and mode == 'default':
                row.update(dict.fromkeys(M['EXTRA'],''))
            raw.append(dict(trial=r['trial'],setting=mode,heap_bytes='' if trace else r['heaps'][i],**row))
    V['publish'](out / 'trials.csv',raw,True)


def verify(folder, project, parent, reference, study):
    trace = study == 'trace'
    path = folder / 'sessions.json'
    assert digest(path) == SESSIONS[study]
    rec = json.loads(path.read_text())
    assert rec['input'] == T['SESSIONS'] and rec['driver'] == DRIVER and rec['flags'] == B['FLAGS']
    build = rec['build']
    if trace:
        assert rec['provider'] == T['PROVIDER'] and rec['profile'] == 'gc-verbose'
        assert build['before'] == T['BEFORE'] and build['after'] == V['digest'](T['changed'](code(project,T['SOURCE'])))
    else:
        assert rec['pools'] == P['POOLS']
        assert build['source'] == {p.name:V['digest'](P['instrument'](p,code(project,p)))
                                   for p in (T['SOURCE'],P['BINDING'])}
    for n in B['VERSIONS']:
        assert build['drivers'][n] != parent['hosts'][n][DLL]
        assert rec['hosts'][n] == {**parent['hosts'][n], DLL:build['drivers'][n]}
    table = folder / 'trials.csv'
    raw = V['read'](table)
    assert V['encode'](raw) == table.read_bytes()
    assert len(raw) == (120 if trace else 480)
    rows = iter(raw)
    end = None
    schedule = (T if trace else P)['schedule']()
    for r, (trial,n,setting) in zip(rec['runs'],schedule,strict=True):
        assert (r['trial'],r['runtime'],r['policy' if trace else 'profile']) == (trial,n,setting)
        assert re.fullmatch('[a-f0-9]{64}',r['log'])
        t0,t1 = (datetime.fromisoformat(r[k]) for k in ['start','stop' if trace else 'end'])
        assert t0.tzinfo and t1.tzinfo and t0 < t1 and (end is None or end <= t0)
        end = t1
        policy = setting if trace else 'extended'
        part = [next(rows).copy() for _ in range(15)]
        original = [x for x in reference if x['stage']==policy+n and x['repeat']=='1' and x['suite']=='corewcf']
        for i,(row,ref) in enumerate(zip(part,original,strict=True)):
            assert (row.pop('trial'),row.pop('setting')) == (str(trial),setting)
            assert row.pop('heap_bytes') == ('' if trace else str(r['heaps'][i]))
            if not trace:
                assert r['heaps'][i] > 0
            if policy == 'default':
                for k in M['EXTRA']:
                    assert row.pop(k) == ''
            for k in [*V['KEY'],'requests','request_bytes','response_bytes']:
                assert row[k] == ref[k]
        M['validate'](part,n,'corewcf',policy)
        assert V['digest'](V['encode'](part)) == r['csv']
    assert next(rows,None) is None
    return rec,raw


def stacks(folder, manifest, rows):
    for r in manifest['runs']:
        trial,n,policy = r['trial'],r['runtime'],r['policy']
        events = folder / f'{trial}-{n}-{policy}.json'
        assert digest(events) == r['events'] and re.fullmatch('[a-f0-9]{64}',r['trace'])
        report = json.loads(events.read_text())
        assert report['EventsLost'] == 0
        last = 0
        for window,mode in zip(report['Windows'],V['MODES'],strict=True):
            assert last < window['Start'] < window['End'] and window['Mode'] == mode and window['Requests'] == 400
            last = window['End']
            hits = collections.Counter()
            total = 0
            for sample in window['Samples']:
                count = sample['Ticks']
                assert 0 < count and sample['Bytes'] >= 0
                total += count
                if sample['Bytes'] < 40000:
                    continue
                assert sample['Bytes'] == 65560 and sample['Type'] == 'System.Byte[]'
                s = sample['Frames']
                assert 'CoreWCF.Runtime.Fx.AllocateByteArray' in s
                inp = 'CoreWCF.Channels.HttpInput.GetMessageBuffer' in s
                out = 'CoreWCF.Channels.HttpOutput+<SendAsync>' in s
                assert inp != out
                hits['input' if inp else 'output'] += count
            assert total > 0 and hits['output'] > 0
            row, = [x for x in rows if x['runtime']==B['VERSIONS'][n] and x['trial']==str(trial)
                    and x['setting']==policy and x['mode']==mode and x['workload']=='order-256']
            yield dict(runtime=row['runtime'],trial=trial,setting=policy,mode=mode,requests=row['requests'],
                       traced_b_per_request=row['managed_b_per_req'],total_ticks=total,byte_array_65560_ticks=sum(hits.values()),
                       http_input_ticks=hits['input'],http_output_ticks=hits['output'])


def summarize(rows):
    groups = collections.defaultdict(dict)
    for r in rows:
        ids = (r['runtime'],r['workload'],r['concurrency'],r['mode'])
        key = r['setting'],int(r['trial'])
        assert key not in groups[ids]
        groups[ids][key] = r
    assert len(groups) == 30
    for (runtime,workload,c,mode), d in sorted(groups.items()):
        assert len(d) == 16
        for profile,size in P['POOLS'].items():
            result = dict(runtime=runtime,workload=workload,concurrency=c,mode=mode,
                          profile=profile,pool_limit_bytes=size)
            for field in ('managed_b_per_req','requests_per_second','heap_bytes','p95_ms','p99_ms',
                          'gen0_per_1k','gen1_per_1k','gen2_per_1k','peak_rss_kib'):
                original = [float(d['same',i][field]) for i in range(1,5)]
                target = [float(d[profile,i][field]) for i in range(1,5)]
                result[field] = median(target)
                if field in ('managed_b_per_req','requests_per_second','heap_bytes'):
                    result[field+'_min'] = min(target)
                    result[field+'_max'] = max(target)
                    result[field+'_delta'] = round(median(target)-median(original),5)
                    result[field+'_lower'] = sum(v<u for u,v in zip(original,target,strict=True))
                    result[field+'_higher'] = sum(v>u for u,v in zip(original,target,strict=True))
            yield result


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--project',type=Path,default=HERE.parents[4])
    parser.add_argument('--out',type=Path,default=HERE)
    parser.add_argument('--capture',nargs=2,type=Path,metavar=('TRACE','POOL'))
    args = parser.parse_args()
    parent = args.out.parent
    assert digest(parent / 'sessions.json') == T['SESSIONS'] and digest(parent / 'trials.csv') == TRIALS
    recorded = json.loads((parent / 'sessions.json').read_text())
    reference = V['read'](parent / 'trials.csv')
    if args.capture:
        args.out.mkdir()
        for folder,study in zip(args.capture,SESSIONS,strict=True):
            assert digest(folder / 'sessions.json') == SESSIONS[study]
            capture(folder,args.out/study,study=='trace')
    groups = {}
    for study in SESSIONS:
        groups[study] = verify(args.out/study,args.project,recorded,reference,study)
    V['publish'](args.out / 'samples.csv',list(stacks(args.out / 'trace',*groups['trace'])),bool(args.capture))
    V['publish'](args.out / 'pools.csv',list(summarize(groups['pool'][1])),bool(args.capture))
