"""Metadata-only regression tests; no historical XML or runtime required."""
import copy
import json
from pathlib import Path
import runpy
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
verifier = runpy.run_path(str(HERE / 'verify-sealed-validity.py'))


class SealedValidityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.artifact = json.loads((HERE / 'rules/sealed-validity-453d668.json').read_bytes())
        cls.registry = json.loads((HERE / 'rules/registry.json').read_bytes())

    def inputs(self):
        # Reconstruct only the fields used by the projection, not the source payloads.
        report = dict(qualifiedRevision=self.artifact['QualifiedRevision'], fixtureCount=123,
                      observationCount=984, completeNormativeMatches=952, nonNormativeMatches=32,
                      schema='stx-finite-dual-edition-internal-dtd-v1', mismatches=0, contractMatched=True)
        receipt = report.copy()
        rows = []
        for row in self.artifact['Observations']:
            expected = dict(row['Expected'], DocumentTypeName=None, Standalone=None)
            actual = row['Actual']
            exception = None
            if actual['Outcome'] == 'XmlProcessingException':
                exception = dict(type=actual['ExceptionType'], line=actual['Line'], column=actual['Column'])
                observed = None
            else:
                observed = dict(Validity=actual['Outcome'], ReachedEndOfFile=actual['ReachedEndOfFile'],
                                IsComplete=actual['IsComplete'], DocumentTypeName=None, Standalone=None,
                                Rule=actual['Rule'], LineNumber=actual['Line'], LinePosition=actual['Column'])
            rows.append(dict(fixtureId=row['Fixture'], edition=row['Edition'], transport=row['Transport'],
                             readCap=row['ReadCap'], expected=expected, actual=observed, exception=exception,
                             matched=True, differences=[], classification=row['Classification'],
                             citations=list(row['Citations'])))
        report['observations'] = rows
        return report, receipt, copy.deepcopy(self.registry)

    def test_projection_preserves_literal_results_and_dispositions(self):
        args = self.inputs()
        before = copy.deepcopy(args)
        actual = verifier['project'](*args)
        self.assertEqual(actual, self.artifact)
        self.assertEqual(args, before)
        rows = actual['Observations']
        for profile in actual['Profiles']:
            rules = {r['Key']: r for r in profile['Rules']}
            self.assertEqual(len(rules), 26)
            self.assertEqual(sum(r['Disposition'] == 'representative-complete-invalid' for r in rules.values()), 22)
            self.assertEqual(len(rules['ValueType']['Rows']), 28)
            self.assertEqual(len(set(rules['id']['Rows']) & set(rules['ValueType']['Rows'])), 4)
            for key in ('nmtok', 'defattrvalid'):
                self.assertLessEqual(set(rules[key]['Rows']), set(rules['ValueType']['Rows']))
            for key in ('vc-PEinGroup', 'vc-entdeclared', 'condsec-nesting'):
                self.assertEqual(rules[key]['Rows'], [])
            self.assertEqual(len(rules['vc-PEinMarkupDecl']['Rows']), 4)
            linked = {row for rule in rules.values() for row in rule['Rows']}
            self.assertEqual(len(linked), 212)  # 208 complete Invalid + four structural Valid
            self.assertTrue(all(rows[i]['Actual']['IsComplete'] for i in linked))
            self.assertTrue(all(rows[i]['Actual']['Outcome'] == 'Invalid' for i in profile['Determinism']['Rows']))
            self.assertEqual(profile['Determinism']['Anchor'], 'sec-element-content')
            self.assertEqual(len(profile['Determinism']['Rows']), 4)
            for i in rules['idref']['Rows']:
                self.assertNotIn(i, rules['vc-check-rmd']['Rows'])
            self.assertFalse(any(rows[i]['Fixture'] == 'pe.empty.yes.incomplete' for i in linked))

    def test_metadata_mutations_rejected(self):
        def first(report, predicate):
            return next(row for row in report['observations'] if predicate(row))

        def wrong_anchor(report, receipt, registry):
            profile = next(p for p in registry['Profiles'] if p['Id'] == 'XML10-ed4')
            next(r for r in profile['Rules'] if r['Key'] == 'id')['Anchor'] = 'idref'

        def wrong_rule(report, receipt, registry):
            row = first(report, lambda r: r['expected']['Rule'] == 'IDREF')
            row['expected']['Rule'] = row['actual']['Rule'] = 'StandaloneDocumentDeclaration'

        def accompanying_citation_only(report, receipt, registry):
            row = first(report, lambda r: r['fixtureId'] == 'pe.entity-origin.idref-missing.yes')
            row['citations'] = [c for c in row['citations'] if not c.endswith('#idref')]

        for name, mutate in (
            ('edition', lambda r, q, g: r['observations'][0].update(edition='other')),
            ('anchor', wrong_anchor),
            ('rule', wrong_rule),
            ('missing-axis', lambda r, q, g: r['observations'].pop()),
            ('duplicate-axis', lambda r, q, g: r['observations'].append(r['observations'][0])),
            ('false-completeness', lambda r, q, g: first(r, lambda x: x['expected']['Outcome'] == 'Invalid')['actual'].update(IsComplete=False)),
            ('control-promotion', lambda r, q, g: first(r, lambda x: x['expected']['Outcome'] == 'Incomplete').update(classification='FiniteCompleteLiteralMatch')),
            ('citation', accompanying_citation_only),
        ):
            with self.subTest(name=name):
                args = self.inputs()
                mutate(*args)
                with self.assertRaises(ValueError):
                    verifier['project'](*args)

    def test_digest_checked_before_json_decode(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / 'report.json'
            path.write_bytes(b'not a report')
            with self.assertRaisesRegex(ValueError, 'unexpected digest'):
                verifier['pinned'](path, verifier['REPORT_SHA'])
