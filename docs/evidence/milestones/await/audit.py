"""Reconcile #659 against both the issue revision and the reviewed integration patch."""
import argparse
from collections import Counter
import csv
from hashlib import sha256
import io
from pathlib import Path
import re
import runpy
import subprocess

HERE = Path(__file__).resolve().parent
review_patch = runpy.run_path(str(HERE.parent / "verification/patch.py"))["review_patch"]
REVS = {'prior': 'f11b2b47c57c547773fb96b993651ffe81dc36b8', 'base': '455eb8ba0467fb7cbd071b701c91100fd97f3f2e', 'new': '2d8eb59cc187990a8738171961dec2440981c214'}
PATCH = '97c85f02e71264b765e6e1c307f8024b57d7899ac890ef7b05f27a5b9f41200d'
KINDS = ('Task', 'Task`1', 'ValueTask', 'ValueTask`1', 'IAsyncDisposable', 'IAsyncEnumerable`1')
GENERATOR = 'src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.PipeStream.cs'


def inspect(project, record):
    def git(*args):
        return subprocess.check_output(['git', *args], cwd=project)

    assert git('rev-parse', REVS['new'] + '^').decode().strip() == REVS['base']
    assert sha256(review_patch(project, REVS['base'], REVS['new'])).hexdigest() == PATCH
    tables = {}
    stats = []
    for label, rev in REVS.items():
        path = record / (label + '.csv')
        rows = list(csv.DictReader(io.StringIO(path.read_text())))
        expected = set()
        for file in git('grep', '-l', '-F', 'ConfigureAwait(', rev, '--', 'src/*.cs').decode().splitlines():
            file = file.removeprefix(rev + ':')
            lines = git('show', rev + ':' + file).decode('utf-8-sig').splitlines()
            if file == GENERATOR:
                calls = [s for s in lines if 'ConfigureAwait(' in s]
                assert len(calls) == 7 and all('ConfigureAwait(false)' in s for s in calls)
                assert all(sum(name in s for s in calls) == n for name, n in (
                    ('WriteLargeBase64StreamingAsync', 2), ('FlushFinalAsync', 1), ('FlushChunkAsync', 2),
                    ('__SerializePipeBody_', 2)))
                assert any('ValueTask<int> __SerializePipeBody_' in s for s in lines)
                continue
            for line, s in enumerate(lines, 1):
                for m in re.finditer(r'ConfigureAwait\(([^)]*)\)', s):
                    expected.add((file, line, m.start(1) + 1, m.group(1)))
        points = set()
        sites = {}
        for r in rows:
            f = r['file']
            arg = r['argument']
            key = (f, int(r['line']), int(r['column']), arg)
            point = (r['target'], key)
            assert point not in points
            points.add(point)
            assert sites.setdefault(key, r['receiver']) == r['receiver'] in KINDS
            if label == 'new' and r['receiver'] in KINDS[:2]:
                assert (arg, r['parameter']) == ('ConfigureAwaitOptions.None', 'ConfigureAwaitOptions')
            else:
                assert (arg, r['parameter']) == ('false', 'Boolean')
        assert expected == set(sites)
        for k in expected:
            targets = {t for t, site in points if site == k}
            project_name = k[0].split('/')[1]
            assert targets == {'System.Text.Xml.Json': {'net10.0'}, 'System.Text.Xml.Compression': {'net11.0'}}.get(
                project_name, {'net10.0', 'net11.0'})
        assert len({(k[0], k[1]) for k in expected}) == (557 if label == 'prior' else 629)
        counts = [list(sites.values()).count(k) for k in KINDS]
        assert counts == ([13, 43, 238, 292, 5, 3] if label == 'prior' else [20, 38, 288, 313, 5, 2])
        tables[label] = rows
        for f in sorted({k[0] for k in sites}):
            n = Counter(t for (file, *_), t in sites.items() if file == f)
            stats.append([label, f, *[n[t] for t in KINDS], sha256(path.read_bytes()).hexdigest()])
    for a, b in zip(tables['base'], tables['new'], strict=True):
        assert all(a[k] == b[k] for k in ('file', 'line', 'receiver', 'target'))
    changed = git('diff', '--name-only', REVS['base'], REVS['new'], '--', 'src').decode().splitlines()
    assert len(changed) == 14
    assert set(changed) == {r['file'] for r in tables['new'] if r['receiver'] in KINDS[:2]}
    for path in changed:
        initial, after = (git('show', REVS[k] + ':' + path) for k in ('base', 'new'))
        assert after.replace(b'ConfigureAwait(ConfigureAwaitOptions.None)', b'ConfigureAwait(false)') == initial
    return stats


def lowering():
    with (HERE / 'lowering.csv').open() as f:
        data = list(csv.DictReader(f))
    assert len(data) == 32
    cases = {(r['config'], r['target'], r['library']) for r in data}
    for config in ('Debug', 'Release'):
        for target in ('net10.0', 'net11.0'):
            for name in ('System.Text.Xml', 'System.Net.Http.Xml', 'System.Text.Xml.AspNetCore',
                         'System.Text.Xml.Json' if target == 'net10.0' else 'System.Text.Xml.Compression'):
                cases.remove((config, target, name))
    assert not cases
    for a, b in zip(data[::2], data[1::2], strict=True):
        assert [a['arm'], b['arm']] == ['bool', 'enum']
        assert all(a[k] == b[k] for k in ('config', 'target', 'library', 'definitions', 'async_flags',
                                          'state_machines', 'iterators', 'method_identity_sha256'))
        for k in ('sha256', 'method_identity_sha256'):
            assert all(re.fullmatch('[0-9a-f]{64}', r[k]) for r in (a, b))
        assert a['sha256'] != b['sha256']
        assert int(a['task_bool_refs']) == int(b['task_option_refs']) > 0
        assert a['task_option_refs'] == b['task_bool_refs'] == '0'
        if a['target'] == 'net10.0':
            assert a['async_flags'] == '0'
        elif a['library'] == 'System.Text.Xml':
            assert int(a['async_flags']) > 0


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--project', type=Path, default=Path.cwd())
    parser.add_argument('--capture', type=Path, help='directory holding prior.csv, base.csv and new.csv from Classify')
    args = parser.parse_args()
    rows = inspect(args.project, args.capture or HERE / 'bindings')
    result = io.StringIO()
    out = csv.writer(result, lineterminator='\n')
    out.writerow(['revision', 'file', *KINDS, 'revision_binding_file_sha256'])
    out.writerows(rows)
    if args.capture:
        with (HERE / 'audit.csv').open('x') as f:
            f.write(result.getvalue())
        (HERE / 'bindings').mkdir()
        for label in REVS:
            path = label + '.csv'
            with (HERE / 'bindings' / path).open('xb') as f:
                f.write((args.capture / path).read_bytes())
    else:
        assert (HERE / 'audit.csv').read_text() == result.getvalue()
        lowering()
    print('PASS 601 historical and 673 integration sites including 7 generated. 58 Task calls changed.')
