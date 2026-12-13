"""Compare control coverage on both revisions and replay the retained ITI entities."""
from argparse import ArgumentParser
import csv
from datetime import datetime
from pathlib import Path
import re
import runpy

HERE = Path(__file__).resolve().parent
AFTER = HERE / 'verification'


def rows(path):
    with path.open(newline='') as f:
        return list(csv.DictReader(f))


def check(base, history, *, after=AFTER, revision='02046109f77eaaf30b9e75ef3a0eb7e10e6c42af', added=13, serializer_added=0):
    def pairs(name, columns, count, source=None):
        before = rows(base / (source or name))
        rows_after = rows(after / name)
        assert len(before) == len(rows_after) == count
        for a, b in zip(before, rows_after, strict=True):
            assert a.keys() == b.keys() and all(a[k] == b[k] for k in columns)
            for key, value in b.items():
                if key.endswith('sha256'):
                    assert re.fullmatch('[0-9a-f]{64}', value)
            yield a, b

    tests = list(pairs('tests.csv', ('configuration', 'suite', 'target', 'assembly'), 34))
    for a, b in tests:
        delta = added if b['suite'] == 'CoreWCF' else 0
        if b['assembly'] == 'system.text.xml.tests.dll':
            delta += serializer_added
        assert int(b['passed']) == int(a['passed']) + delta
        assert b['failed'] == b['skipped'] == '0'
    assert sum(int(b['passed']) for a,b in tests) == 40722 + 4 * (added + serializer_added)
    origins = {}
    for _, r in pairs('solution-copies.csv', ('configuration', 'target', 'destination', 'origin'), 56):
        k = (r['configuration'], r['target'], r['origin'])
        assert origins.setdefault(k, r['sha256']) == r['sha256']
    groups = set()
    for _, r in pairs('checks.csv', ('group', 'command', 'status'), 106):
        assert r['status'] == 'PASS' and datetime.fromisoformat(r['started']) <= datetime.fromisoformat(r['finished'])
        groups.add(r['group'])
    assert groups == {b['group'] for _,b in pairs('manifests.csv', ('group','manifest'), 6)}
    for a,b in pairs('dependencies.csv', ('project','target','cryptography','web_utilities','nuget_audit_codes'),
                     12, 'combined-dependencies.csv'):
        assert a['revision'] == 'fc8ac49ef908607ea04024d0a2dcb13aba44cc1f' and b['revision'] == revision
        assert not b['nuget_audit_codes']
    replay = runpy.run_path(str(base / 'metadata.py'))['verify']
    data = (after / 'metadata.csv').read_bytes()
    assert data == replay(history, saved=data.decode()).encode()
    print(f'PASS {40722 + 4 * (added + serializer_added):,} tests, 56 copies, 106 gate commands, 12 dependency graphs, 192 HTTP entities')


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = ArgumentParser()
    parser.add_argument('--baseline', type=Path, default=HERE.parent / 'verification')
    parser.add_argument('--history', type=Path, default=HERE.parents[1] / 'p15/metadata')
    args = parser.parse_args()
    check(args.baseline, args.history)
