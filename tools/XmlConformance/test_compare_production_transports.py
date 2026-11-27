"""Report-only controls; not archive, parser or execution authentication."""
import copy
import importlib.util
from pathlib import Path
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location('transport_comparator', Path(__file__).with_name('compare-production-transports.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)


class ObservationStatusTests(unittest.TestCase):
    def case(self, status, digest=None, coverage='applicable', recommendation='XML1.0'):
        execution = 'not-run' if digest is None else {'pass': 'pass', 'fail': 'mismatch',
                    'policy-excluded': 'policy-excluded'}.get(status, 'indeterminate')
        return dict(Status=status, InputSha256=digest, CoverageStatus=coverage,
                    Attributes=dict(RECOMMENDATION=recommendation), ExecutionStatus=execution)

    def test_inventory_and_pre_post_hash_errors(self):
        for status in ('applicable', 'not-evaluated'):
            v.index.validate_case_status(self.case(status), 'XML10-ed1')
        for digest in (None, 'a' * 64):
            v.index.validate_case_status(self.case('harness-error', digest), 'XML10-ed5')
        for status in ('pass', 'fail', 'policy-excluded', 'unverified'):
            v.index.validate_case_status(self.case(status, 'a' * 64), 'XML10-ed5')

    def test_impossible_inventory_hash_family_coverage_and_execution(self):
        cases = [self.case(s, 'a' * 64) for s in ('applicable', 'not-evaluated')]
        cases += [self.case(s) for s in ('pass', 'fail')]
        cases += [self.case('pass', 'a' * 64, recommendation='NS1.0'),
                  self.case('applicable', coverage='not-applicable'),
                  self.case('harness-error', 'a' * 64, coverage='harness-error')]
        cases += [dict(self.case('not-evaluated'), ExecutionStatus='pass')]
        for case in cases:
            with self.subTest(case=case), self.assertRaises(ValueError):
                v.index.validate_case_status(case, 'XML10-ed5')


class ComparisonTests(unittest.TestCase):
    def reports(self):
        # Validation is tested separately; this isolates comparison/status semantics.
        row = dict(Ordinal=1, Id='control', Attributes={}, InputSha256='a' * 64,
                   Status='fail', ExecutionStatus='mismatch', CoverageStatus='applicable',
                   CoverageReason='control', Reason='shared failure')
        left = dict.fromkeys(('EngineIdentity', 'Runtime', 'ManifestSha256', 'AppliedOverlay',
                             'Provenance', 'Baseline', 'BehaviorSelection', 'SelectedCases',
                             'SnapshotBytes', 'Executions', 'ReservedWork'))
        left['Rows'] = [dict(Profile=dict(Id='XML10-ed5'), Results=[row])]
        return left, copy.deepcopy(left)

    def test_shared_failure_agrees_without_pass_credit(self):
        left, right = self.reports()
        with mock.patch.object(v, 'validate', return_value={'fail': 1}):
            result = v.compare(left, right)
        self.assertIs(result['Agreement'], True)
        self.assertEqual(result['OrdinaryCounts'], {'fail': 1})
        self.assertIn('not pass', result['Claim'])

    def test_changed_outcome_and_identity(self):
        left, right = self.reports()
        right['Rows'][0]['Results'][0]['Reason'] = 'different failure'
        with mock.patch.object(v, 'validate', return_value={'fail': 1}):
            result = v.compare(left, right)
            self.assertIs(result['Agreement'], False)
            self.assertEqual(result['DifferenceCount'], 1)
            self.assertEqual(result['Differences'][0]['Fields']['Reason']['ShortRead'], 'different failure')
            right['Rows'][0]['Results'][0]['InputSha256'] = 'b' * 64
            with self.assertRaisesRegex(ValueError, 'case identity'):
                v.compare(left, right)

    def test_vacuous_actual_execution_refused(self):
        # A complete candidate pair must still pass validate's independent roster,
        # snapshot and nonempty execution checks; this is not a miniature matrix.
        left, _ = self.reports()
        with self.assertRaises((ValueError, KeyError)):
            v.validate(left, False)


if __name__ == '__main__':
    unittest.main()
