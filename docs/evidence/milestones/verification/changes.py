"""Verify each PR's submitted and applied patch plus every changed path in the Git graph."""
from collections import Counter
import csv
import hashlib
from pathlib import Path
import re
import runpy
import subprocess

HERE = Path(__file__).resolve().parent
review_patch = runpy.run_path(str(HERE / "patch.py"))["review_patch"]
BASE = 'f11b2b47c57c547773fb96b993651ffe81dc36b8'
GIT = ['git', '--no-pager', '--no-replace-objects', '--literal-pathspecs',
       '-c', 'core.fsmonitor=false', '-c', 'core.hooksPath=/dev/null']


def command(*args):
    return subprocess.check_output([*GIT, *args])


def text(*args):
    return command(*args).decode().strip()


def read(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def blob(rev, path):
    value = text('ls-tree', rev, '--', path)
    return value.split('\t')[0] if value else '-'


def token(mode, sha):
    if mode == '000000':
        assert sha == '0' * 40
        return '-'
    assert mode in ('100644', '100755', '120000')
    return f'{mode} blob {sha}'


def changes(a, b):
    parts = command('diff', '--no-ext-diff', '--no-textconv', '--no-renames', '--no-abbrev',
                    '--raw', '-z', a, b, '--').decode().split('\0')
    assert not parts.pop() and len(parts) % 2 == 0
    result = {}
    for line, path in zip(parts[::2], parts[1::2], strict=True):
        old_mode, mode, old_sha, sha, status = line[1:].split()
        assert path not in result and status in ('A', 'M', 'D', 'T')
        result[path] = (token(old_mode, old_sha), token(mode, sha))
    return result


def patch(a, b, paths, expected):
    assert paths and re.fullmatch('[0-9a-f]{64}', expected)
    assert hashlib.sha256(review_patch(".", a, b, *sorted(paths))).hexdigest() == expected, (a, b)
    assert hashlib.sha256(review_patch(".", a, b)).hexdigest() == expected, (a, b)


def verify(folder, product):
    if text('rev-parse', '--show-prefix'):
        raise ValueError('Run from the root of the repository')
    head, tree = product
    rows = read(folder / 'inputs.csv')
    overlaps = read(folder / 'overlap.csv')
    assert len(rows) == len({row['pr'] for row in rows}) > 0
    assert all(re.fullmatch('[0-9a-f]{40}', oid) for oid in product)
    assert text('rev-parse', head + '^{tree}') == tree
    chain = text('rev-list', '--reverse', '--first-parent', BASE + '..' + head).splitlines()
    assert chain == [row['commit'] for row in rows]
    previous = BASE
    changes_by_path, exceptions = {}, []
    for row in rows:
        key = row['pr']
        commit, base, incoming = [row[k] for k in ('commit', 'base', 'head')]
        assert all(re.fullmatch('[0-9a-f]{40}', oid) for oid in (commit, base, incoming))
        parents = text('show', '-s', '--format=%P', commit).split()
        if key.isdecimal():
            assert parents == [previous, incoming]
            command('merge-base', '--is-ancestor', base, incoming)
        else:
            assert (parents, base, incoming) == ([previous], previous, commit)
            assert key == 'verified-' + commit[:9]
        assert text('rev-parse', commit + '^{tree}') == row['tree']
        source = changes(base, incoming)
        combined = changes(previous, commit)
        assert len(source) == int(row['source_count']) and len(combined) == int(row['effective_count'])
        patch(base, incoming, source, row['reviewed_patch'])
        patch(previous, commit, combined, row['applied_patch'])
        fixes = [r['path'] for r in overlaps if r['pr'] == key and r['kind'] == 'resolved']
        assert len(fixes) == int(row['conflicts'])
        # The merge tool's transient pre-resolution tree is not a parent of the merge.
        # Its patch hash is recorded. The actual resolved blobs are checked below.
        if fixes:
            assert re.fullmatch('[0-9a-f]{64}', row['resolution_sha256'])
        else:
            assert not row['resolution_sha256']
        exact = 0
        for path in sorted(set(source) | set(combined)):
            if path in source:
                original, theirs = source[path]
            else:
                original = theirs = blob(base, path)
            if path in combined:
                prior, result = combined[path]
            else:
                prior = result = blob(previous, path)
            chain_for_file = changes_by_path.setdefault(path, [])
            if chain_for_file:
                assert chain_for_file[-1][1] == prior
            chain_for_file.append((prior, result))
            if (original, theirs) == (prior, result):
                exact += 1
                continue
            if path in fixes:
                kind = 'resolved'
            elif path not in source:
                assert original == theirs == result == '-'
                bases = text('merge-base', '--all', previous, incoming).splitlines()
                assert prior in [blob(t, path) for t in bases]
                kind = 'removed-intermediate'
            elif path not in combined:
                assert theirs == prior == result, path
                kind = 'already-present'
            else:
                kind = 'automatic'
            exceptions.append(dict(pr=key, path=path, kind=kind, original=original,
                                   incoming=theirs, prior=prior, out=result))
        assert exact == int(row['exact'])
        previous = commit
    assert exceptions == overlaps
    total = {path: (steps[0][0], steps[-1][1]) for path, steps in changes_by_path.items()}
    final = {path: diff for path, diff in total.items() if diff[0] != diff[1]}
    assert changes(BASE, head) == final
    for path in total.keys() - final.keys():
        assert blob(BASE, path) == total[path][0] == blob(head, path)
    print('PASS', sum(r['pr'].isdecimal() for r in rows), 'PRs,', len(rows), 'steps,', len(final), 'changed files')
    print(dict(Counter(r['kind'] for r in exceptions)))


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    verify(HERE, (HERE.parent / 'micro/product.txt').read_text().splitlines())
