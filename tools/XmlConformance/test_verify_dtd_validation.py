"""Source-only report-oracle mutation checks; no SDK or subject parser."""
import base64
import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('dtd', Path(__file__).with_name('verify-dtd-validation.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)

EXCLUDED = dict(Classification='excluded',
                Detail='Finite authenticated valid originals only; no OUTPUT3 comparison or validity effect.',
                Utf8Base64=None, Sha256=None, Bytes=None)


def row(identity, expected='valid', syntax=False):
    invalid = expected == 'invalid'
    return dict(Id=identity, Expected=expected, Status='pass', Stage='complete',
                Classification='nonvalidating-syntax' if syntax else 'schema-validity',
                Eof=True, ValidityErrors=int(invalid), Detail='', Requests=[], Controls=None,
                Diagnostics=[dict(Severity='Error', Message='validity error', Line=1, Position=1)] if invalid else [],
                ThirdForm=copy.deepcopy(EXCLUDED))


class OracleTests(unittest.TestCase):
    def setUp(self):
        self.hashes = {k: sha or 'original-repair-hash' for k, (_, _, sha) in v.REPAIRS.items()}
        rows = [row('valid-sa-078'), row('o-p08fail1', 'invalid'), row('valid-ext-sa-001'),
                row('id08', 'invalid'), row('id09', 'invalid')]
        for r in (rows[1], rows[3], rows[4]):
            identity = r['Id']
            target, replacement, _ = v.REPAIRS[identity]
            r['Controls'] = dict(Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
                                 RepairedSha256=self.hashes[identity], Syntax=row(identity, syntax=True), Repaired=row(identity))
        rows[2]['Requests'] = [dict(Uri='https://dtd-fixture-2.invalid/xmlconf/xmltest/valid/ext-sa/001.ent',
                                   Status='served-authenticated-bytes', Bytes=6, Sha256=v.PINS[3][3])]
        for r, literal in ((rows[0], b'<doc a="v"></doc>'), (rows[2], b'<doc>Data&#10;</doc>')):
            r['ThirdForm'] = dict(Classification='actual-third-form-utf8', Detail='Bounded finite subset only; not compared to OUTPUT3.',
                                  Utf8Base64=base64.b64encode(literal).decode(), Sha256=v.digest(literal), Bytes=len(literal))
        self.report = dict(Mode='finite-pinned-dtd-validation', Stage='complete', Failure=None,
                           FailureClassification=None, Authenticated=True, ArchiveSha256=v.ARCHIVE_HASH,
                           Authentication=[], Results=rows)

    def verify(self, report):
        v.validate_report(report, [], self.hashes)

    def test_positive_report(self):
        self.verify(self.report)

    def test_mutations(self):
        mutations = [
            lambda r: r['Results'].append(copy.deepcopy(r['Results'][3])),
            lambda r: r['Results'][3]['Controls'].update(RepairedSha256=self.hashes['id09']),
            lambda r: r['Results'][3].update(Controls=copy.deepcopy(r['Results'][4]['Controls'])),
        ]
        for index in (1, 3, 4):
            for severity in ('Warning', 'Fatal'):
                mutations.append(lambda r, i=index, s=severity: r['Results'][i]['Diagnostics'][0].update(Severity=s))
            mutations.extend([
                lambda r, i=index: r['Results'][i].update(Classification='policy-resource'),
                lambda r, i=index: r['Results'][i].update(ValidityErrors=2),
                lambda r, i=index: r['Results'][i]['Controls']['Syntax'].update(Eof=False),
                lambda r, i=index: r['Results'][i]['Controls']['Repaired']['Diagnostics'].append(dict(Severity='Error')),
                lambda r, i=index: r['Results'][i]['Requests'].append(dict(Status='rejected: unresolved')),
                lambda r, i=index: r['Results'][i]['ThirdForm'].update(Classification='actual-third-form-utf8'),
            ])
        for number, mutate in enumerate(mutations):
            with self.subTest(mutation=number):
                report = copy.deepcopy(self.report)
                mutate(report)
                with self.assertRaises((RuntimeError, KeyError, TypeError)):
                    self.verify(report)


if __name__ == '__main__':
    unittest.main()
