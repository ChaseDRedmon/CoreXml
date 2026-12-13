"""Recompute the fixed-host trial medians and paired changes, including native controls."""
import argparse
from collections import defaultdict
import csv
from datetime import datetime
import hashlib
import json
from pathlib import Path
import runpy
from statistics import median
import subprocess

HERE = Path(__file__).resolve().parent
V = runpy.run_path(str(HERE.parent / 'pipelines/verify.py'))
ADAPTER = 'System.Text.Xml.CoreWCF'
BASE = 'fc8ac49ef908607ea04024d0a2dcb13aba44cc1f'
ATTR = 'e3d4525509f0f03287c7c1cbd878ab261905c41c'
NUM = '455eb8ba0467fb7cbd071b701c91100fd97f3f2e'
ARMS = {'base':'pipelines', 'attributes':'corrected', 'numbers':'numbers'}


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def schedule(labels):
    assert labels == list(ARMS)
    indices = ('012','120','201','210','102','021')
    for trial, order in enumerate(indices, 1):
        for n in (['11','10'] if trial%2 else ['10','11']):
            for i in order:
                for suite in ('healthcare', 'corewcf'):
                    yield n, trial, labels[int(i)], suite


def collect(raw, dest):
    subprocess.run(['sha256sum', '-c', '--quiet', 'matched.sha256'], cwd=raw, check=True)
    labels = list(ARMS)
    details = dict(manifest=sha(raw/'matched.sha256'), hosts={}, samples=[])
    for n in ('10','11'):
        for label in labels:
            id = label + '-' + n
            folder = raw/id
            subprocess.run(['sha256sum','-c','--quiet','../binary.sha256'],cwd=folder/'host',check=True)
            binary = (folder/'binary.sha256').read_text().splitlines()
            other = (folder/'other.sha256').read_text().splitlines()
            assert [x for x in binary if not x.endswith('  ' + ADAPTER + '.dll')] == other
            assert '[e2e-verify] ALL PASSED' in (raw/f'load-{id}.log').read_text()
            details['hosts'][id] = dict(identity=(folder/'identity').read_text().splitlines(),
                swapped=sha(folder/'host'/(ADAPTER + '.dll')), other=sha(folder/'other.sha256'),
                trace=sha(raw/f'load-{id}.nettrace'), loader=json.loads((raw/f'load-{id}-reader.log').read_text()))
    # Match chronology to process boundaries. Every row carries its measured trial.
    timings = [line.split() for line in (raw/'status').read_text().splitlines()]
    assert all(len(parts)==3 for parts in timings)
    entries = list(schedule(labels))
    starts = 2 + 4*len(details['hosts'])
    assert len(timings)==starts + 2*len(entries)
    previous = None
    for start, stop in zip(timings[::2],timings[1::2],strict=True):
        assert start[1]=='START' and stop[1]=='PASS' and stop[2]==start[2]
        a,b = datetime.fromisoformat(start[0]), datetime.fromisoformat(stop[0])
        assert a.tzinfo and b.tzinfo and a<=b and (previous is None or previous<=a)
        previous=b
    rows=[]
    for i,(n,trial,label,suite) in enumerate(entries):
        key=f'{n}-{trial}-{label}-{suite}'
        begin,end=timings[starts+2*i:starts+2*i+2]
        assert begin[2] == key
        source=raw/(key+'.csv')
        data=V['read'](source)
        assert V['encode'](data)==source.read_bytes()
        rows.extend(dict(arm=label,repeat=trial,**r) for r in data)
        details['samples'].append(dict(key=key,start=begin[0],end=end[0],log=sha(raw/(key+'.log')),csv=sha(source)))
    for key, data in [('receipts.json',(json.dumps(details,indent=2)+'\n').encode()), ('trials.csv',V['encode'](rows))]:
        assert b'/var/tmp/' not in data and b'/home/' not in data
        with (dest/key).open('xb') as f:
            f.write(data)


def check(root, folders):
    details=json.loads((root/'receipts.json').read_text())
    hosts=details['hosts']
    labels = list(ARMS)
    assert set(hosts) == {label+'-'+n for label in labels for n in ('10','11')}
    references={label:json.loads((folders[label]/'receipts.json').read_text()) for label in labels}
    assert references['base']['product']==BASE and references['attributes']['product']==ATTR
    assert references['numbers']['product'] == NUM
    assert [references['attributes']['tree'], references['numbers']['tree']] == [
        '5c209d94f851fa3c089d43e66150c7ac99a54ab4', 'ec01dec0ee260fdd4047386049cb4f80225d8c71']
    assert len({ref['product'] for ref in references.values()})==len(labels)
    for n in ('10','11'):
        base=references['base']['hosts']['fixed'+n]
        assert len({hosts[label+'-'+n]['other'] for label in labels})==1
        assert len({hosts[label+'-'+n]['swapped'] for label in labels})==len(labels)
        for label in labels:
            record=hosts[label+'-'+n]
            target=references[label]['hosts']['fixed'+n]
            assert record['identity']==target['identity'] and target['trees'][1:]==base['trees'][1:]
            assert record['identity'][0]==references[label]['product']
            assert record['swapped']==target['assemblies'][ADAPTER]
            assert record['loader']['EventsLost']==0
            modules=record['loader']['records']
            needed=V['ADAPTERS']|V['SERVICE']|{V['CORE'],V['HOST'],V['CORE']+'.Healthcare.Contracts'}
            assert needed.issubset(modules)
            for name, digest in modules.items():
                assert digest == (record['swapped'] if name==ADAPTER else base['assemblies'][name])
    rows=V['read'](root/'trials.csv')
    original=V['read'](folders['base']/'medians.csv')
    seq=list(schedule(labels))
    assert len(seq)==len(details['samples']) and len(rows)==len(labels)*2*6*84
    groups=defaultdict(list)
    previous=None
    cursor=0
    for (n, trial,label,suite), sample in zip(seq,details['samples'],strict=True):
        assert sample['key']==f'{n}-{trial}-{label}-{suite}'
        start,end=(datetime.fromisoformat(sample[k]) for k in ('start','end'))
        assert start.tzinfo and end.tzinfo and start<end and (previous is None or previous<=start)
        previous=end
        expected={V['key'](r):r for r in original if r['stage']=='fixed'+n and
                  (r['suite']=='corewcf' if suite=='corewcf' else r['suite'] not in ('aspnetcore','corewcf'))}
        assert len(expected)==V['SUITES'][suite]
        batch=rows[cursor:cursor+len(expected)]
        cursor+=len(batch)
        assert set(expected)=={V['key'](r) for r in batch}
        assert V['digest'](V['encode']([{k:v for k,v in r.items() if k not in ('arm','repeat')} for r in batch]))==sample['csv']
        for r in batch:
            V['validate'](r)
            assert r['arm']==label and int(r['repeat'])==trial
            assert r['commit']==references[label]['product'][:7] and r['runtime']==V['VERSIONS'][n]
            key=V['key'](r)
            assert all(r[k]==expected[key][k] for k in ('request_bytes','response_bytes','requests'))
            groups[n,key,label].append(r)
    assert cursor==len(rows) and len(groups)==len(labels)*2*84
    assert all([int(r['repeat']) for r in group]==list(range(1,7)) for group in groups.values())
    return labels,groups


def summaries(labels,groups):
    for n,k,label in sorted(groups):
        group=groups[n,k,label]
        row=dict(runtime=group[0]['runtime'],adapter=label,**dict(zip(V['KEY'],k)))
        for field in ('managed_b_per_req','requests_per_second','p50_ms','p95_ms','p99_ms','gen0_per_1k','gen1_per_1k','gen2_per_1k'):
            values=[float(x[field]) for x in group]
            row[field]=round(median(values),6)
            row[field+'_min']=min(values)
            row[field+'_max']=max(values)
        yield row


def differences(labels,groups):
    transitions = [('base','attributes'),('attributes','numbers'),('base','numbers')]
    for n,k,label in sorted(groups):
        if label != 'base':
            continue
        for src,dst in transitions:
            first,second=groups[n,k,src],groups[n,k,dst]
            row=dict(runtime=first[0]['runtime'],before=src,after=dst,**dict(zip(V['KEY'],k)))
            for metric in ('managed_b_per_req','requests_per_second','p99_ms'):
                x=[float(t[metric]) for t in first]
                y=[float(t[metric]) for t in second]
                change=[b-a for a,b in zip(x,y,strict=True)]
                row['before_'+metric]=round(median(x),6)
                row['after_'+metric]=round(median(y),6)
                row[metric+'_pct']=round(100*(median(y)/median(x)-1),5) if median(x)>0 else ''
                row[metric+'_paired_change']=round(median(change),6)
                row[metric+'_lower']=sum(v<0 for v in change)
                row[metric+'_higher']=sum(v>0 for v in change)
            yield row


if __name__=='__main__':
    if not __debug__:
        raise SystemExit("Assertions required")
    parser=argparse.ArgumentParser()
    parser.add_argument('--capture',type=Path)
    parser.add_argument('--create',action='store_true')
    for label,folder in ARMS.items():
        parser.add_argument('--'+label,type=Path,default=HERE.parent/folder)
    args=parser.parse_args()
    if args.capture:
        collect(args.capture,HERE)
    labels,groups=check(HERE,{label:getattr(args,label) for label in ARMS})
    for name,action in [('medians',summaries),('changes',differences)]:
        V['publish'](HERE/(name+'.csv'),list(action(labels,groups)),args.create)
