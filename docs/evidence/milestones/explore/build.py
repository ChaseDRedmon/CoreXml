"""Pack the verified trials in a single, local HTML comparison."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import runpy
from statistics import median

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
R = runpy.run_path(str(ROOT / 'render.py'))
V = R['STUDY']
MATCH = runpy.run_path(str(ROOT / 'swap/verify.py'))
KEYS = ['managed_b_per_req', 'requests_per_second', 'p50_ms', 'p95_ms', 'p99_ms', 'gen0_per_1k', 'gen1_per_1k',
        'gen2_per_1k', 'peak_rss_kib', 'request_bytes', 'response_bytes', 'requests', 'managed_b_per_req_min',
        'managed_b_per_req_max', 'requests_per_second_min', 'requests_per_second_max', 'ttfb_p50_ms', 'mean_ms']


def matched(base):
    source = {label: ROOT / folder for label, folder in MATCH['ARMS'].items()}
    source['base'] = base
    labels, groups = MATCH['check'](ROOT / 'swap', source)
    names = dict(zip(labels, ('matched', 'matchedA', 'matchedN'), strict=True))
    result = {}
    for (n, key, label), trials in groups.items():
        row = {k: trials[0][k] for k in ['runtime', 'commit', *V['KEY'], 'request_bytes', 'response_bytes', 'requests']}
        for field in V['METRICS']:
            metrics = [float(t[field]) for t in trials if t[field] != '']
            assert not metrics or len(metrics) == 6
            row[field] = median(metrics) if metrics and (field != 'peak_rss_kib' or any(metrics)) else ''
            if field in KEYS[:2]:
                row[field + '_min'], row[field + '_max'] = min(metrics), max(metrics)
        result.setdefault(names[label] + n, {})[key] = row
    assert len(result) == 6
    return result


def bundle(history, base):
    old = V['earlier'](history)
    order = R['ordering'](history)
    stages = {stage + n:group for (stage,n),group in old.items()}
    combined, prototype = R['FOLLOWUP']['paired'](old, base, ROOT / 'attributes')
    _, final = R['FOLLOWUP']['paired'](old, base, ROOT / 'numbers', patch=R['LAST']['PATCH'])
    _, awaits = R['TASK']['matched'](old)
    _, stream = R['STREAM']['matched'](old)
    stages.update(combined)
    for patch, names in [(prototype, ('proto','protoOld','protoOff','protoCore')),
                         (final, ('numbers','numericOld','numericOff','numericCore')),
                         (awaits, ('task','taskOld','taskOff','taskCore')),
                         (stream, ('latest','patched','newOff','newCore'))]:
        remap = dict(zip(('current','fixed','off','core'), names, strict=True))
        stages.update({remap[k[:-2]] + k[-2:]:rows for k,rows in patch.items()})
    stages.update(matched(base))
    check = runpy.run_path(str(ROOT / 'balanced/verify.py'))
    controls, _ = check['series'](ROOT / 'balanced', history, ROOT / 'await/http')
    stages.update({'repeat' + key:group for key,group in controls.items()})
    controls, _ = check['series'](ROOT / 'stream/repeat', history, ROOT / 'stream/http', stream=True)
    stages.update({'final' + key:group for key,group in controls.items()})
    warm = runpy.run_path(str(ROOT / 'warmup/verify.py'))
    _, timed = warm['verify'](ROOT / 'warmup', ROOT / 'stream/http')
    stages.update(timed)
    assert len(stages) == 55
    heads, rows = {}, {}
    for label, group in stages.items():
        head, = {row['commit'] for row in group.values()}
        assert heads.setdefault(label[:-2], head) == head and len(head) >= 7
        subset = label.startswith('matched')
        assert len(group) == (84 if subset else 114)
        modes = []
        for mode in V['MODES']:
            body = []
            for k in order:
                if subset and k[0] == 'aspnetcore':
                    body.append(None)
                    continue
                r = group[k + (mode,)]
                assert r['runtime'] == V['VERSIONS'][label[-2:]]
                assert tuple(r[field] for field in V['KEY']) == k + (mode,)
                body.append([None if r[x] == '' else float(r[x]) for x in KEYS])
            modes.append(body)
        rows[label] = modes
    return dict(heads=heads, order=order, rows=rows, suites={key:t[1] for key,t in R['SUITES'].items()}, keys=KEYS)


def render(payload):
    data = json.dumps(payload, separators=(',',':'), allow_nan=False, ensure_ascii=True).replace('<', r'\u003c')
    template = (HERE / 'page.html.in').read_text()
    assert template.count('__DATA__') == 1
    page = template.replace('__DATA__', data)
    assert all(term not in page for term in ['https://','http://','/home/','/var/tmp/'])
    return page.encode()


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--history', type=Path, default=ROOT.parent / 'p7-p12')
    parser.add_argument('--baseline', type=Path, default=ROOT / 'pipelines')
    args = parser.parse_args()
    page = render(bundle(args.history, args.baseline))
    with args.output.open('xb') as f:
        f.write(page)
    print('Wrote', args.output, sha256(page).hexdigest())
