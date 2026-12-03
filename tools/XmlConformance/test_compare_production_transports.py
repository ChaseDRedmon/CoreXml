"""Report-only controls; not archive, parser or execution authentication."""
import copy
import importlib.util
import io
from collections import Counter
from contextlib import ExitStack
import hashlib
import json
from pathlib import Path
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location('transport_comparator', Path(__file__).with_name('compare-production-transports.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)

# Fixed-path import also works with Python -I -S -B; no sys.path mutation.
fixture_spec = importlib.util.spec_from_file_location('routing_metadata_fixtures',
    Path(__file__).with_name('test_reader_routing.py'))
routing_fixtures = importlib.util.module_from_spec(fixture_spec)
fixture_spec.loader.exec_module(routing_fixtures)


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

    def structured_pair(self, outcome='rejected'):
        left, right = self.reports()
        evidence = dict(Outcome=outcome, ExceptionType='System.Xml.XmlException',
                        LineNumber=2, LinePosition=3, SourceUri='file:///fixture.xml')
        if outcome == 'accepted-to-eof':
            evidence = dict.fromkeys(evidence)
            evidence['Outcome'] = outcome
        for report in (left, right):
            report['ProductionStructuredOutcomes'] = True
            report['Rows'][0]['Results'][0]['ProductionEvaluation'] = copy.deepcopy(evidence)
        return left, right

    def binding(self, report):
        # Synthetic binder response only, with the real exact-bound record shape.
        # No original archive bytes or reported parser outcomes are authenticated.
        return dict(ArchiveSha256=v.index.ARCHIVE, Profiles=[dict(Id=row['Profile']['Id'],
            Bindings=[dict(Ordinal=c['Ordinal'], Id=c['Id'], Sha256=c['InputSha256'],
                           CatalogInputMember='xmlconf/control.xml', Member='xmlconf/control.xml', Bytes=9)
                      for c in row['Results'] if c['InputSha256'] is not None])
            for row in report['Rows']])

    def test_status_location_keeps_raw_disagreement_and_equal_failure(self):
        left, right = self.structured_pair()
        right['Rows'][0]['Results'][0]['Reason'] = 'short-read wording'
        archive = Path('fixture-only.zip')
        binding = self.binding(left)
        with mock.patch.object(v, 'validate', return_value={'fail': 1}) as validate, \
                mock.patch.object(v.index, 'bind_archive', return_value=binding) as bind:
            strict = v.compare(left, right)
            self.assertFalse(strict['Agreement'])
            bind.assert_not_called()
            result = v.compare(left, right, 'status-location', archive)
            self.assertTrue(result['Agreement'])
            self.assertEqual(result['RawReasonDifferenceCount'], 1)
            self.assertEqual(result['RawReasonDifferences'][0]['ShortRead'], 'short-read wording')
            self.assertEqual(result['EqualExpectationMismatchCount'], 1)
            self.assertEqual(result['OutcomeAgreementCounts'],
                             {'accepted-to-eof': 0, 'rejected': 1, 'policy-excluded': 0})
            self.assertEqual(result['ArchiveBinding']['BoundProfiles'], {'XML10-ed5': 1})
            self.assertIn('not pass, acceptance', result['Claim'])
            bind.assert_called_once_with(left, archive)
            self.assertEqual(validate.call_args_list[-2:],
                             [mock.call(left, False, True), mock.call(right, True, True)])

    def test_status_location_missing_and_changed_evidence_never_agrees(self):
        for field, value in (('LineNumber', None), ('LinePosition', 0), ('SourceUri', None),
                             ('ExceptionType', 'Other.Exception')):
            left, right = self.structured_pair()
            right['Rows'][0]['Results'][0]['ProductionEvaluation'][field] = value
            with mock.patch.object(v, 'validate', return_value={}), \
                    mock.patch.object(v.index, 'bind_archive', return_value=dict(ArchiveSha256=v.index.ARCHIVE, Profiles=[])):
                self.assertFalse(v.compare(left, right, 'status-location', Path('fixture.zip'))['Agreement'])
        left, right = self.structured_pair()
        with mock.patch.object(v, 'validate') as validate:
            with self.assertRaisesRegex(ValueError, 'requires --archive'):
                v.compare(left, right, 'status-location')
            validate.assert_not_called()
        right['ProductionPolicy'] = {}
        with mock.patch.object(v, 'validate', return_value={}):
            with self.assertRaisesRegex(ValueError, 'cross production profile'):
                v.compare(left, right)

    def test_status_location_requires_exact_binding_not_another_original_member(self):
        for uri in (None, 'file:///fixture.xml'):
            for field, value in (('Profile', 'NS10-ed3'), ('Profile', 'XML10-ed4'),
                                 ('Ordinal', 2), ('Id', 'another-original'), ('Sha256', 'b' * 64),
                                 ('OtherMember', None), ('Missing', None)):
                left, right = self.structured_pair()
                for report in (left, right):
                    report['Rows'][0]['Results'][0]['ProductionEvaluation']['SourceUri'] = uri
                binding = self.binding(left)
                profile = binding['Profiles'][0]
                item = profile['Bindings'][0]
                if field == 'Profile':
                    profile['Id'] = value
                elif field == 'OtherMember':
                    # Synthetic stand-in for another original member, not this binding.
                    item.update(Ordinal=2, Id='another-original', Sha256='b' * 64,
                                Member='xmlconf/another-original.xml',
                                CatalogInputMember='xmlconf/another-original.xml')
                elif field == 'Missing':
                    profile['Bindings'] = []
                else:
                    item[field] = value
                with self.subTest(uri=uri, field=field, value=value), \
                        mock.patch.object(v, 'validate', return_value={'fail': 1}), \
                        mock.patch.object(v.index, 'bind_archive', return_value=binding):
                    result = v.compare(left, right, 'status-location', Path('synthetic-only.zip'))
                self.assertFalse(result['Agreement'])
                self.assertEqual(result['OutcomeAgreementCounts']['rejected'], 0)
                self.assertEqual(result['EqualExpectationMismatchCount'], 0)
                self.assertIn('InsufficientEvidence', result['Differences'][0]['Fields'])

    def test_status_location_changed_outcome_and_type_keep_raw_evidence(self):
        for change in (dict(Outcome='accepted-to-eof', ExceptionType=None, LineNumber=None,
                            LinePosition=None, SourceUri=None), dict(ExceptionType='Other.Exception')):
            left, right = self.structured_pair()
            right['Rows'][0]['Results'][0]['ProductionEvaluation'].update(change)
            right['Rows'][0]['Results'][0]['Reason'] = 'different synthetic reason'
            with mock.patch.object(v, 'validate', return_value={'fail': 1}), \
                    mock.patch.object(v.index, 'bind_archive', return_value=self.binding(left)):
                result = v.compare(left, right, 'status-location', Path('synthetic-only.zip'))
            self.assertFalse(result['Agreement'])
            self.assertIn('ProductionEvaluation', result['Differences'][0]['Fields'])
            self.assertEqual(result['RawReasonDifferenceCount'], 1)
            self.assertFalse(any(result['OutcomeAgreementCounts'].values()))

    def test_policy_unexecuted_and_harness_reasons_are_not_waived(self):
        # Comparison isolation: these synthetic single rows bypass matrix validation.
        for status, execution, digest, outcome in (
                ('policy-excluded', 'policy-excluded', 'a' * 64, 'policy-excluded'),
                ('not-run', 'not-run', None, None),
                ('harness-error', 'indeterminate', 'a' * 64, None),
                ('harness-error', 'not-run', None, None),
                ('unverified', 'indeterminate', 'a' * 64, None)):
            for different_reason in (False, True):
                left, right = self.structured_pair()
                for report in (left, right):
                    case = report['Rows'][0]['Results'][0]
                    case.update(Status=status, ExecutionStatus=execution, InputSha256=digest)
                    if outcome is None:
                        case['ProductionEvaluation'] = None
                    else:
                        case['ProductionEvaluation']['Outcome'] = outcome
                if different_reason:
                    right['Rows'][0]['Results'][0]['Reason'] = 'different synthetic reason'
                with self.subTest(status=status, digest=digest, different_reason=different_reason), \
                        mock.patch.object(v, 'validate', return_value={status: 1}), \
                        mock.patch.object(v.index, 'bind_archive', return_value=self.binding(left)):
                    result = v.compare(left, right, 'status-location', Path('synthetic-only.zip'))
                self.assertEqual(result['RawReasonDifferenceCount'], int(different_reason))
                if different_reason:
                    self.assertFalse(result['Agreement'])
                    self.assertIn('Reason', result['Differences'][0]['Fields'])
                if status in ('harness-error', 'unverified'):
                    self.assertFalse(result['Agreement'])
                    self.assertIn('InsufficientEvidence', result['Differences'][0]['Fields'])
                self.assertEqual(result['OutcomeAgreementCounts']['rejected'], 0)
                self.assertEqual(result['EqualExpectationMismatchCount'], 0)
                if status != 'policy-excluded' or different_reason:
                    self.assertFalse(any(result['OutcomeAgreementCounts'].values()))

    def test_binding_failure_precedes_output_creation(self):
        left, right = self.structured_pair()
        with mock.patch.object(v.sys, 'argv', ['compare-production-transports.py',
                '--ordinary', 'synthetic-left.json', '--short-read', 'synthetic-right.json',
                '--archive', 'synthetic-only.zip', '--equivalence', 'status-location',
                '--output', 'must-not-be-created.json']), \
                mock.patch.object(v.sys, 'flags', mock.Mock(isolated=1)), \
                mock.patch.object(v.index, 'load', side_effect=[(left, 'c' * 64), (right, 'd' * 64)]), \
                mock.patch.object(v, 'validate', return_value={'fail': 1}), \
                mock.patch.object(v.index, 'bind_archive', side_effect=ValueError('synthetic binding failure')) as bind, \
                mock.patch.object(Path, 'open') as output:
            with self.assertRaisesRegex(ValueError, 'synthetic binding failure'):
                v.main()
            bind.assert_called_once_with(left, Path('synthetic-only.zip'))
            output.assert_not_called()

    def test_decoded_and_missing_structured_opt_in_refused(self):
        with self.assertRaisesRegex(ValueError, 'decoded observer'):
            v.validate(dict(Mode='edition-matrix', Engine='production', ProductionDecodedPolicy={}), False)
        with self.assertRaisesRegex(ValueError, 'opt in'):
            v.validate(dict(ProductionStructuredOutcomes=False), False, True)

    def test_structured_outcomes_validate_independently(self):
        for outcome, category, status in (('accepted-to-eof', 'valid', 'pass'),
                ('accepted-to-eof', 'not-wf', 'fail'), ('rejected', 'valid', 'fail'),
                ('rejected', 'not-wf', 'pass'), ('policy-excluded', 'valid', 'policy-excluded')):
            left, _ = self.structured_pair(outcome)
            case = left['Rows'][0]['Results'][0]
            case.update(Attributes={'TYPE': category}, Status=status)
            v.validate_evaluation(case)
            changed = copy.deepcopy(case)
            changed['Status'] = 'fail' if status != 'fail' else 'pass'
            with self.assertRaises(ValueError):
                v.validate_evaluation(changed)
        case['ProductionEvaluation']['LineNumber'] = True
        with self.assertRaisesRegex(ValueError, 'coordinate'):
            v.validate_evaluation(case)
        case.update(InputSha256=None, ProductionEvaluation=None)
        v.validate_evaluation(case)
        case['ProductionEvaluation'] = {}
        with self.assertRaisesRegex(ValueError, 'must be null'):
            v.validate_evaluation(case)

    def test_vacuous_actual_execution_refused(self):
        # A complete candidate pair must still pass validate's independent roster,
        # snapshot and nonempty execution checks; this is not a miniature matrix.
        left, _ = self.reports()
        with self.assertRaises((ValueError, KeyError)):
            v.validate(left, False)


class CompleteSyntheticMatrixTests(unittest.TestCase):
    """Schema controls only: 12 x 2585 invented metadata rows, never corpus runs.

    Only the catalog fingerprint trust anchor is replaced by the independent
    synthetic roster's hash. validate/compare/status/summary checks remain real;
    no archive binding or empirical execution/acceptance is claimed.
    """
    def reports(self, candidate=False):
        def summary(cases):
            return dict(Total=len(cases), Attempted=sum(c['InputSha256'] is not None for c in cases),
                        Mismatch=sum(c['ExecutionStatus'] == 'mismatch' for c in cases),
                        Unverified=sum(c['Status'] in ('unverified', 'unresolved') or c['ExecutionStatus'] == 'indeterminate' for c in cases),
                        Excluded=sum(c['Status'] == 'policy-excluded' for c in cases),
                        NotRun=sum(c['ExecutionStatus'] == 'not-run' for c in cases), HarnessErrors=0,
                        CountsOverlap=True, Completeness='unverified', CompleteProfile=False,
                        ExitCodeIsAcceptance=False, CountUnit='recommendation-row-observations-may-share-execution',
                        Acceptance='mismatch-or-harness-error' if any(c['ExecutionStatus'] == 'mismatch' for c in cases) else
                                   'bounded-observations-only' if any(c['InputSha256'] for c in cases) else 'not-run')

        catalog = [dict(Id=f'synthetic-{i:04d}', Attributes=dict(ID=f'synthetic-{i:04d}',
                       TYPE='valid', RECOMMENDATION='NS1.0' if i == 2 else 'XML1.0')) for i in range(2585)]
        # Deliberately independent serialization, not comparator.encode/digest.
        fingerprint = hashlib.sha256(json.dumps([[c['Id'], c['Attributes']] for c in catalog],
            ensure_ascii=True, sort_keys=True, separators=(',', ':')).encode()).hexdigest()
        selected = [catalog[i]['Id'] for i in range(3)]
        rows = []
        profiles = [
            ('XML10-ed1', '1998/REC-xml-19980210'), ('XML10-ed2', '2000/REC-xml-20001006'),
            ('XML10-ed3', '2004/REC-xml-20040204/'), ('XML10-ed4', '2006/REC-xml-20060816/'),
            ('XML10-ed5', '2008/REC-xml-20081126/'), ('XML11-ed1', '2004/REC-xml11-20040204/'),
            ('XML11-ed2', '2006/REC-xml11-20060816/'), ('NS10-ed1', '1999/REC-xml-names-19990114/'),
            ('NS10-ed2', '2006/REC-xml-names-20060816/'), ('NS10-ed3', '2009/REC-xml-names-20091208/'),
            ('NS11-ed1', '2004/REC-xml-names11-20040204/'), ('NS11-ed2', '2006/REC-xml-names11-20060816/')]
        refs = {'NS10-ed1': ['XML10-ed1'], 'NS10-ed2': ['XML10-ed4'],
                'NS10-ed3': ['XML1.0-edition-unspecified'], 'NS11-ed1': ['XML10-ed3', 'XML11-ed1'],
                'NS11-ed2': ['XML10-ed4', 'XML11-ed2']}
        for pid, date in profiles:
            supported = pid in ('XML10-ed5', 'NS10-ed3')
            profile = dict(Id=pid, RecommendationUri='https://www.w3.org/TR/' + date,
                Status='unsupported' if '11' in pid else 'unverified',
                Availability='supported-processing-combination' if supported else
                             'unsupported-deferred' if '11' in pid else 'historical-no-selectable-mode',
                CompleteConformance='unverified', HistoricalBinarySupport='unverified',
                RecommendationFamily='namespaces' if pid.startswith('NS') else 'xml',
                Version='1.1' if '11' in pid else '1.0', Edition=pid[-1],
                PairingAuthority='harness-choice-not-w3c-required',
                ExecutionPolicy='explicit-selection-and-legacy-policy-only' if supported else 'inventory-only',
                ProcessingCombination='XML10-ed5/NS10-ed3' if supported else None,
                AvailabilityReason='Synthetic schema control, not execution.', NormativeXmlReferences=refs.get(pid, []))
            cases = []
            for i, identity in enumerate(catalog):
                executed = supported and ((pid == 'XML10-ed5' and i in (0, 1)) or (pid == 'NS10-ed3' and i == 2))
                status = ('fail' if i == 1 else 'pass') if executed else 'not-run'
                evidence = None
                if executed:
                    evidence = dict(Outcome='rejected' if i == 1 else 'accepted-to-eof',
                        ExceptionType='System.Xml.XmlException' if i == 1 else None,
                        LineNumber=2 if i == 1 else None, LinePosition=3 if i == 1 else None,
                        SourceUri='file:///synthetic.xml' if i == 1 else None)
                cases.append(dict(copy.deepcopy(identity), Ordinal=i + 1, Status=status,
                    ExecutionStatus='mismatch' if status == 'fail' else 'pass' if executed else 'not-run',
                    CoverageStatus='applicable', CoverageReason='synthetic', Reason='synthetic rejected' if status == 'fail' else 'synthetic',
                    InputSha256='a' * 64 if executed else None, OriginalCoverageStatus=None,
                    OriginalCoverageReason=None, ProductionEvaluation=evidence))
            rows.append(dict(Profile=profile, Results=cases, Total=2585,
                             Counts=dict(Counter(c['Status'] for c in cases)), ReportAcceptance=summary(cases)))
        component = dict(Name='synthetic', AssemblyVersion='1', InformationalVersion='1', FileVersion='1',
                         SourceRevisionBuildAssertion='unverified', Sha256='b' * 64,
                         HashStatus='observed-on-disk-file-not-verified-loaded-image')
        roles = ('production-public-candidate-reader', 'System.Xml-support-not-production-parser') if candidate else (
                 'production-secure-wrapper', 'System.Xml-parser')
        ordinary = 'Public candidate original-byte Stream; strict UTF8/UTF16' if candidate else 'Stream'
        axes = dict(Xml='XML10-ed5', Namespaces='NS10-ed3', PairingAuthority='harness-choice-not-w3c-required',
                    NamespaceProcessing='aware', NamespaceDisabled='not-implemented', Validation='nonvalidating',
                    Validating='not-implemented', Dtd='bounded-internal-public-candidate' if candidate else 'internal-allowed',
                    ExternalResolution='denied', Source='retained-local-snapshot-bytes',
                    Transport='public-candidate-original-byte-stream-strict-utf8-utf16' if candidate else 'original-byte-stream-bom-and-declaration',
                    SourceByteLimit=4194304, DocumentCharacterLimit=16777216, OutputCharacterLimit=None,
                    ElementDepthLimit=1024, EntityCharacterLimit=1048576, EntityDepthLimit=64 if candidate else None,
                    ContentModelDepthLimit=64 if candidate else None, CompleteProfile=False)
        report = dict(Mode='edition-matrix', Engine='production', Transport=ordinary, ProcessingAxes=axes,
            DecodedPolicy=None, OptionalEncodingProbe=None, InternalDtdValidityProbe=None, HistoricalEditionAdjudication=None,
            CaseCharacters=16777216, ExecutionLimit=10000, WorkLimit=167772160000, FileLimit=4194304,
            TotalLimit=67108864, AttributeLimit=1048576, ReportLimit=67108864,
            ManifestSha256='a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52',
            Baseline=dict(ExpectedCases=2585, ActualCases=2585, CountMatches=True, IdentityVerified=False,
                          HistoricalIdentity=None, TransitionLedger=None), AppliedOverlay=None,
            Provenance=dict(ArchiveSha256='f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb',
                MatchesPinnedArchive=True, SelectedSnapshotVerified=True, ExtractedCorpusVerified=False,
                SelectedSnapshot=dict(Verified=True, ArchiveMemberPrefix='xmlconf/', OverlayControlExcluded=True,
                    ArchiveLimit=67108864, MemberLimit=100000, ExpandedLimit=268435456,
                    Members=[dict(Member='xmlconf/synthetic.xml', Bytes=9, Sha256='a' * 64)],
                    Files=1, Bytes=9, ArchiveMembers=3697)),
            EngineIdentity=dict(Engine='production', VerifiedSourceBinaryProvenance=False,
                BuildAssertion=dict(Status='unverified-build-assertion'), Runtime=dict(Framework='synthetic-runtime'),
                Tool=dict(component, Role='XmlConformance'), Components=[dict(component, Role=r) for r in roles]),
            Runtime='synthetic-runtime', BehaviorSelection='selected-ids', SelectedCases=selected,
            SnapshotBytes=9, Executions=3, ReservedWork=50331648, Rows=rows,
            ProductionStructuredOutcomes=True, ReportAcceptance=summary([c for row in rows for c in row['Results']]))
        if candidate:
            report['ProductionPolicy'] = dict(Reader='XmlSerializerOptions.CreateReader(Stream)', UseNativeReader=False,
                AllowDtd=True, Parser='Core candidate behind public production facade; not System.Xml byte parser',
                Encoding='strict-utf8-utf16-bom-and-declaration', Dtd='bounded-internal-only', ExternalResolution='denied',
                UnresolvedValues='denied', EntityDepthLimit=64, ContentModelDepthLimit=64, BufferSize=4096, CompleteProfile=False)
        short = copy.deepcopy(report)
        short['Transport'] = ('Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16'
                              if candidate else 'Original-byte nonseekable Stream (maximum 3 bytes/read)')
        short['ProcessingAxes']['Transport'] = ('public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16'
                                               if candidate else 'original-byte-nonseekable-stream-max-3-bytes-per-read-bom-and-declaration')
        return report, short, fingerprint

    def current_reports(self, candidate):
        # Reuse every existing synthetic row/multiplicity; replace metadata only.
        ordinary, capped, fingerprint = self.reports(candidate)
        for report in (ordinary, capped):
            report.update(RoutingContract=routing_fixtures.CONTRACT,
                          EngineLabelSemantics=routing_fixtures.MATRIX_LABEL,
                          EngineIdentity=routing_fixtures.identity_fixture('owned' if candidate else 'historical'))
            if candidate:
                report['ProductionPolicy'].pop('UseNativeReader')
                report['ProductionPolicy']['ReaderBackend'] = 'owned-core-reader'
                for row in report['Rows']:
                    for case in row['Results']:
                        evidence = case['ProductionEvaluation']
                        if evidence is not None and evidence['Outcome'] == 'rejected':
                            evidence['ExceptionType'] = 'System.Text.Xml.XmlProcessingException'
        return ordinary, capped, fingerprint

    def test_current_full_schema_routing_reports_preserve_counts_and_raw_metadata(self):
        for candidate in (False, True):
            left, right, fingerprint = self.current_reports(candidate)
            before = copy.deepcopy((left, right))
            with self.subTest(candidate=candidate), mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                for report, short in ((left, False), (right, True)):
                    self.assertEqual(v.validate(report, short, True), {'not-run': 31017, 'pass': 2, 'fail': 1})
                result = v.compare(left, right)
                self.assertTrue(result['Agreement'])
                self.assertEqual(result['DifferenceCount'], 0)
                self.assertEqual((left, right), before)

    def test_current_full_schema_historical_and_owned_exception_distinctions(self):
        for candidate in (False, True):
            left, right, fingerprint = self.current_reports(candidate)
            expected = 'System.Text.Xml.XmlProcessingException' if candidate else 'System.Xml.XmlException'
            with mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                for report, short in ((left, False), (right, True)):
                    rejected = [case['ProductionEvaluation'] for row in report['Rows'] for case in row['Results']
                                if case['ProductionEvaluation'] is not None and
                                case['ProductionEvaluation']['Outcome'] == 'rejected']
                    self.assertEqual(len(rejected), 1)
                    self.assertEqual(rejected[0]['ExceptionType'], expected)
                    changed = copy.deepcopy(report)
                    evidence = next(case['ProductionEvaluation'] for row in changed['Rows'] for case in row['Results']
                                    if case['ProductionEvaluation'] is not None and
                                    case['ProductionEvaluation']['Outcome'] == 'rejected')
                    evidence['ExceptionType'] = ('System.Xml.XmlException' if candidate else
                                                 'System.Text.Xml.XmlProcessingException')
                    with self.subTest(candidate=candidate, short=short), self.assertRaisesRegex(ValueError, 'exception type/outcome'):
                        v.validate(changed, short, True)

    def test_current_full_schema_bad_routing_policy_and_identity_metadata(self):
        for candidate in (False, True):
            left, right, fingerprint = self.current_reports(candidate)
            mutations = [
                lambda r: r.update(RoutingContract='unknown'),
                lambda r: r.pop('RoutingContract'),
                lambda r: r.update(ReaderBackend='owned-core-reader'),
                lambda r: r.update(EngineLabelSemantics='shortened'),
                lambda r: r['EngineIdentity'].update(OwnedExceptionType='System.Xml.XmlException'),
                lambda r: r['EngineIdentity'].update(VerifiedSourceBinaryProvenance=True),
                lambda r: r['EngineIdentity']['Runtime'].update(Framework='different-runtime'),
                lambda r: r['EngineIdentity']['Components'][0].update(Name='wrong-assembly'),
                lambda r: r['EngineIdentity']['Tool'].update(Sha256='c' * 64),
                lambda r: r['EngineIdentity'].update(Unexpected='extra')]
            if candidate:
                # Owned tool hash need not equal reader hash; use an invalid hash instead.
                mutations[8] = lambda r: r['EngineIdentity']['Tool'].update(Sha256='invalid')
                mutations += [lambda r: r['ProductionPolicy'].update(UseNativeReader=False),
                              lambda r: r['ProductionPolicy'].pop('ReaderBackend'),
                              lambda r: r['ProductionPolicy'].update(ReaderBackend='nonshipping-historical-native-reader')]
            with mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                for report, short in ((left, False), (right, True)):
                    for index, mutate in enumerate(mutations):
                        changed = copy.deepcopy(report)
                        mutate(changed)
                        with self.subTest(candidate=candidate, short=short, mutation=index), self.assertRaises(ValueError):
                            v.validate(changed, short, True)

    def test_current_and_legacy_full_schema_generations_cannot_be_compared(self):
        for candidate in (False, True):
            current, current_short, fingerprint = self.current_reports(candidate)
            legacy, legacy_short, legacy_fingerprint = self.reports(candidate)
            self.assertEqual(fingerprint, legacy_fingerprint)
            with mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                for ordinary, capped in ((current, legacy_short), (legacy, current_short)):
                    with self.subTest(candidate=candidate, current_first=ordinary is current), self.assertRaisesRegex(ValueError, 'incompatible routing'):
                        v.compare(ordinary, capped)
        owned, _, fingerprint = self.current_reports(True)
        _, historical_short, _ = self.current_reports(False)
        with mock.patch.object(v.index, 'FINGERPRINT', fingerprint), self.assertRaisesRegex(ValueError, 'cross production profile'):
            v.compare(owned, historical_short)

    def test_marked_complete_reports_keep_candidate_and_native_types_distinct(self):
        for candidate in (False, True):
            ordinary, capped, fingerprint = self.reports(candidate)
            selected = 'System.Text.Xml.XmlProcessingException' if candidate else 'System.Xml.XmlException'
            for report in (ordinary, capped):
                report['EngineIdentity']['OwnedExceptionType'] = 'System.Text.Xml.XmlProcessingException'
                for row in report['Rows']:
                    for case in row['Results']:
                        evidence = case['ProductionEvaluation']
                        if evidence is not None and evidence['Outcome'] == 'rejected':
                            evidence['ExceptionType'] = selected
            with mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                for short, report in ((False, ordinary), (True, capped)):
                    with self.subTest(candidate=candidate, short=short):
                        v.validate(report, short, True)
                    for path, wrong in ((('OwnedExceptionType',), 'System.Xml.XmlException'),
                                        (('Engine',), 'native'), (('Tool', 'Role'), 'other-tool')):
                        changed = copy.deepcopy(report)
                        owner = changed['EngineIdentity']
                        for key in path[:-1]:
                            owner = owner[key]
                        owner[path[-1]] = wrong
                        with self.subTest(candidate=candidate, short=short, path=path), self.assertRaises(ValueError):
                            v.validate(changed, short, True)
                    changed = copy.deepcopy(report)
                    evidence = next(c['ProductionEvaluation'] for row in changed['Rows'] for c in row['Results']
                                    if c['ProductionEvaluation'] is not None and
                                    c['ProductionEvaluation']['Outcome'] == 'rejected')
                    evidence['ExceptionType'] = ('System.Xml.XmlException' if candidate
                                                 else 'System.Text.Xml.XmlProcessingException')
                    with self.assertRaisesRegex(ValueError, 'exception type/outcome'):
                        v.validate(changed, short, True)

    def test_complete_native_and_candidate_ordinary_capped_schema(self):
        for candidate in (False, True):
            left, right, fingerprint = self.reports(candidate)
            with self.subTest(candidate=candidate), mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                for report, short in ((left, False), (right, True)):
                    counts = v.validate(report, short, True)
                    self.assertEqual(counts, {'not-run': 31017, 'pass': 2, 'fail': 1})
                result = v.compare(left, right)
                self.assertTrue(result['Agreement'])
                self.assertEqual(result['ObservationCount'], 31020)
                self.assertEqual(result['OrdinaryCounts']['fail'], 1)
                self.assertIn('not pass', result['Claim'])

    def test_complete_exact_bound_null_uri_agreement_and_location_controls(self):
        # Real matrix validation and comparison; explicitly synthetic binder records.
        # This does not authenticate an archive, XML execution or parser result.
        for candidate in (False, True):
            left, right, fingerprint = self.reports(candidate)
            for report in (left, right):
                report['Rows'][4]['Results'][1]['ProductionEvaluation']['SourceUri'] = None
            right['Rows'][4]['Results'][1]['Reason'] = 'different synthetic raw wording'
            binding = ComparisonTests().binding(left)
            before = copy.deepcopy((left, right, binding))
            with self.subTest(candidate=candidate), \
                    mock.patch.object(v.index, 'FINGERPRINT', fingerprint), \
                    mock.patch.object(v.index, 'bind_archive', return_value=binding):
                self.assertFalse(v.compare(left, right)['Agreement'])
                result = v.compare(left, right, 'status-location', Path('synthetic-only.zip'))
                self.assertTrue(result['Agreement'])
                self.assertEqual(result['OutcomeAgreementCounts'],
                                 {'accepted-to-eof': 2, 'rejected': 1, 'policy-excluded': 0})
                self.assertEqual(result['EqualExpectationMismatchCount'], 1)
                self.assertEqual(result['RawReasonDifferenceCount'], 1)
                self.assertEqual(result['RawReasonDifferences'][0]['ShortRead'],
                                 'different synthetic raw wording')
                self.assertEqual(result['ArchiveBinding']['BoundProfiles']['XML10-ed5'], 2)
                self.assertEqual(result['ArchiveBinding']['BoundProfiles']['NS10-ed3'], 1)
                self.assertIsNone(left['Rows'][4]['Results'][1]['ProductionEvaluation']['SourceUri'])
                self.assertEqual((left, right, binding), before)
                for field, value in (('SourceUri', ''), ('SourceUri', 'file:///synthetic.xml'),
                                     ('LineNumber', 4), ('LinePosition', 5),
                                     ('ExceptionType', 'Synthetic.OtherFailure')):
                    changed = copy.deepcopy(right)
                    changed['Rows'][4]['Results'][1]['ProductionEvaluation'][field] = value
                    with self.subTest(field=field, value=value):
                        mismatch = v.compare(left, changed, 'status-location', Path('synthetic-only.zip'))
                        self.assertFalse(mismatch['Agreement'])
                        self.assertEqual(mismatch['OutcomeAgreementCounts']['rejected'], 0)
                        self.assertIn('ProductionEvaluation', mismatch['Differences'][0]['Fields'])
                        self.assertEqual(mismatch['RawReasonDifferenceCount'], 1)
                for coordinates in ((None, None), (0, 3), (2, 0)):
                    pair = copy.deepcopy((left, right))
                    for report in pair:
                        evidence = report['Rows'][4]['Results'][1]['ProductionEvaluation']
                        evidence.update(LineNumber=coordinates[0], LinePosition=coordinates[1])
                    with self.subTest(coordinates=coordinates):
                        missing = v.compare(*pair, 'status-location', Path('synthetic-only.zip'))
                        self.assertFalse(missing['Agreement'])
                        self.assertEqual(missing['OutcomeAgreementCounts']['rejected'], 0)
                        self.assertIn('InsufficientEvidence', missing['Differences'][0]['Fields'])
                for field in ('LineNumber', 'LinePosition'):
                    for value in (True, None, 'absent'):
                        changed = copy.deepcopy(right)
                        evidence = changed['Rows'][4]['Results'][1]['ProductionEvaluation']
                        if value == 'absent':
                            evidence.pop(field)
                        else:
                            evidence[field] = value
                        with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                            v.compare(left, changed, 'status-location', Path('synthetic-only.zip'))

    def test_complete_raw_mismatch_is_not_agreement(self):
        for candidate in (False, True):
            left, right, fingerprint = self.reports(candidate)
            right['Rows'][4]['Results'][1]['Reason'] = 'different synthetic raw wording'
            with mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                result = v.compare(left, right)
            self.assertFalse(result['Agreement'])
            self.assertEqual(result['DifferenceCount'], 1)
            self.assertIn('Reason', result['Differences'][0]['Fields'])

    def test_complete_schema_negative_controls(self):
        for candidate in (False, True):
            left, right, fingerprint = self.reports(candidate)
            for mutate in (
                lambda r: r.update(Transport='decoded observer'),
                lambda r: r.update(ProductionDecodedPolicy={}),
                lambda r: r['Rows'].pop(),
                lambda r: r['Rows'][4]['Results'].pop(),
                lambda r: r['Rows'][4]['Counts'].update(fail=0),
                lambda r: r['ProcessingAxes'].update(EntityDepthLimit=True),
                lambda r: r['Provenance']['SelectedSnapshot']['Members'][0].update(Member='xmlconf/../bad'),
                lambda r: r['Rows'][4]['Results'][1]['ProductionEvaluation'].update(LineNumber=True),
                lambda r: r['ReportAcceptance'].update(ExitCodeIsAcceptance=True),
                lambda r: r.update(Executions=0)):
                changed = copy.deepcopy(right)
                mutate(changed)
                with self.subTest(candidate=candidate, mutation=mutate), mock.patch.object(v.index, 'FINGERPRINT', fingerprint):
                    with self.assertRaises(ValueError):
                        v.validate(changed, True, True)
        native, _, native_fp = self.reports(False)
        _, candidate, _ = self.reports(True)
        with mock.patch.object(v.index, 'FINGERPRINT', native_fp), self.assertRaisesRegex(ValueError, 'cross production profile'):
            v.compare(native, candidate)


class PublicDiagnosticReportSchemaTests(unittest.TestCase):
    """Synthetic report metadata only; no XML, parser or normative verdict."""
    @classmethod
    def setUpClass(cls):
        path = Path(__file__).resolve().parents[2] / 'tests/System.Text.Xml.Tests/verify-public-diagnostic-transport.py'
        spec = importlib.util.spec_from_file_location('public_diagnostic_verifier', path)
        cls.verifier = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.verifier)

    def fixture(self, capped):
        cause = dict(ExceptionType='Synthetic.ParserFailure', HResult=-1, Message='raw inner cause',
                     Line=None, Column=None, SourceUri=None, Cause=None)
        observation = dict(Engine='public-candidate-original-byte-stream-strict-utf8-utf16', Outcome='rejected',
                           PolicyReason=None, Category=None, DiagnosticBasis=None,
                           Error=dict(ExceptionType='System.Xml.XmlException', HResult=-2, Message='raw outer message',
                                      Line=2, Column=3, SourceUri='file:///synthetic', Cause=cause))
        return dict(Observation=observation,
                    Transports=[dict(MaxReadSize=cap, BytesDelivered=7, ReadCalls=7,
                                     Observation=copy.deepcopy(observation), MatchesOutcomeLocation=True, MatchesWording=True)
                                for cap in (1, 7)] if capped else None,
                    Gate='report-only-missing-rule-evidence',
                    MissingEvidence=['Fresh independent review and coordinator-authorized runtime qualification.',
                                     'No accessible exact rule diagnostic evidence; expected category is not observation evidence.'] +
                                    ([] if capped else ['Capped public-candidate transports were not requested.']))

    def test_owned_public_diagnostic_metadata_selftest(self):
        self.verifier.self_test()

    def test_ordinary_capped_cause_retention_without_acceptance(self):
        for capped in (False, True):
            value = self.fixture(capped)
            before = copy.deepcopy(value)
            self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), capped)
            self.assertEqual(value, before)
            self.assertEqual(value['Observation']['Error']['Cause']['Message'], 'raw inner cause')
            self.assertEqual(value['Gate'], 'report-only-missing-rule-evidence')

    def test_raw_mismatches_retained_and_flags_recomputed(self):
        value = self.fixture(True)
        route = value['Transports'][0]
        route['Observation']['Error']['Cause']['Message'] = 'different raw cause'
        route['MatchesWording'] = False
        self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), True)
        route['MatchesWording'] = True
        with self.assertRaisesRegex(ValueError, 'match flags'):
            self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), True)
        route['MatchesWording'] = False
        route['Observation']['Error']['Cause']['ExceptionType'] = 'Synthetic.OtherFailure'
        route['MatchesOutcomeLocation'] = False
        value['Gate'] = 'report-only-transport-outcome-location-mismatch'
        self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), True)

    def test_owned_rule_evidence_is_outer_diagnostic_not_labels_or_cause(self):
        for capped in (False, True):
            value = self.fixture(capped)
            observations = [value['Observation']] + [t['Observation'] for t in value['Transports'] or []]
            for item in observations:
                item.update(Category='invalid-version-number',
                            DiagnosticBasis='exact-owned-public-diagnostic: Invalid XML version.')
                item['Error']['Message'] = 'Invalid XML version. Line 2, position 3.'
            value['Gate'] = 'report-only-rule-corroborated'
            value['MissingEvidence'].remove('No accessible exact rule diagnostic evidence; expected category is not observation evidence.')
            self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), capped)
            for mutate in (
                lambda o: o.update(Category='invented-rule'),
                lambda o: o.update(DiagnosticBasis='invented-basis'),
                lambda o: o['Error'].update(Message='different raw wording'),
                lambda o: o['Error'].update(Message='Invalid XML version. Line 9, position 3.'),
                lambda o: (o['Error'].update(Message='unclassified outer'),
                           o['Error']['Cause'].update(Message='Invalid XML version.'))):
                changed = copy.deepcopy(value)
                mutate(changed['Observation'])
                with self.assertRaisesRegex(ValueError, 'producer rule evidence'):
                    self.verifier.candidate(changed, dict(Length=38, Category='invalid-version-number'), capped)

    def outcome_fixture(self, capped, outcome):
        value = self.fixture(capped)
        observations = [value['Observation']] + [t['Observation'] for t in value['Transports'] or []]
        for item in observations:
            item.update(Outcome=outcome)
            if outcome == 'policy-excluded':
                item['PolicyReason'] = 'dtd-prohibited-policy'
                item['Error']['Message'] = 'DTD processing is prohibited.'
            else:
                item['Error'].update(ExceptionType='System.IO.IOException', Line=None, Column=None, SourceUri=None)
        value['Gate'] = 'report-only-policy-excluded' if outcome == 'policy-excluded' else 'report-only-noncorroborating-outcome'
        if outcome == 'policy-excluded':
            value['MissingEvidence'].append('Policy exclusion, including unresolved DTD policy or unsupported encoding families (#249/#250), is not syntax credit.')
        return value

    def test_policy_and_harness_never_supply_rule_credit(self):
        for outcome in ('policy-excluded', 'harness-error'):
            for capped in (False, True):
                value = self.outcome_fixture(capped, outcome)
                self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), capped)
                value['Observation'].update(Category='invalid-version-number', DiagnosticBasis='arbitrary')
                with self.assertRaisesRegex(ValueError, 'producer rule evidence'):
                    self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), capped)
        value = self.outcome_fixture(False, 'policy-excluded')
        value['Observation']['PolicyReason'] = 'invented-policy'
        with self.assertRaisesRegex(ValueError, 'producer policy reason'):
            self.verifier.observation(value['Observation'])

    def report_pair(self):
        # Independently specified report metadata and inert byte markers only.
        # No XML payload, ZIP generation, real corpus access or parser invocation.
        attrs = dict(ID='ordinary-control', TYPE='not-wf')
        sha = lambda raw: hashlib.sha256(raw).hexdigest()
        member = b'ordinary member identity marker'
        manifest = b'ordinary manifest identity marker'
        archive = b'ordinary archive identity marker'
        pin = dict(Id='ordinary-control', RelativePath='ordinary-control', Sha256=sha(member),
                   Length=len(member), AttributesSha256=sha(b'ID=ordinary-control\nTYPE=not-wf\n'),
                   Rule='ordinary-rule', Category='invalid-version-number', Offset=0, SpanLength=0,
                   Rationale='Synthetic report binding, not execution.')
        observations = [dict(Engine=engine, Outcome='opaque-historical-outcome', Category=None,
            ExceptionType=None, Code=None, HResult=None, Message=None, Line=None, Column=None,
            SourceUri=None, EntityId=None) for engine in ('production-secure', 'decoded-experimental')]
        ordinary = dict(Mode='selected-original-diagnostics-with-public-candidate', Manifest='ordinary metadata',
            ManifestSha256=sha(manifest), Overlay=None, OverlaySha256=None, Runtime='synthetic-runtime',
            ExtractedCorpusVerified=False, Limitations='Report control only.', Results=[dict(Oracle=pin,
                InputPath='ordinary-control', InputSha256=sha(member), Attributes=attrs,
                Observations=observations, PublicCandidate=self.fixture(False))])
        capped = copy.deepcopy(ordinary)
        capped['Results'][0]['PublicCandidate'] = self.fixture(True)
        source = mock.MagicMock()
        source.namelist.return_value = ['xmlconf/xmlconf.xml', 'xmlconf/ordinary-control']
        source.infolist.return_value = [None] * 3697
        source.getinfo.return_value = mock.Mock(file_size=len(member))
        source.read.side_effect = lambda key: manifest if key == 'xmlconf/xmlconf.xml' else member
        return ordinary, capped, {pin['Id']: pin}, source, archive, sha(archive), sha(manifest)

    def verify_reports(self, left, right, pins, source, archive, archive_sha, manifest_sha):
        with ExitStack() as stack:
            stack.enter_context(mock.patch.object(self.verifier, 'definitions', return_value=(pins, 'd' * 64)))
            stack.enter_context(mock.patch.object(self.verifier, 'read', return_value=archive))
            stack.enter_context(mock.patch.object(self.verifier, 'ARCHIVE', archive_sha))
            stack.enter_context(mock.patch.object(self.verifier, 'MANIFEST', manifest_sha))
            stack.enter_context(mock.patch.object(self.verifier.zipfile, 'ZipFile', return_value=source))
            source.__enter__.return_value = source
            return self.verifier.verify(left, right, Path('unused-control'))

    def test_complete_report_binding_and_final_indeterminate(self):
        data = self.report_pair()
        before = copy.deepcopy(data[:3])
        result = self.verify_reports(*data)
        self.assertEqual(result['Status'], 'report-consistency-only')
        self.assertEqual(result['Acceptance'], 'unverified')
        self.assertEqual(result['NormativeAcceptance'], 'not-assessed-separate-gate')
        self.assertEqual(result['Results'][0]['ObservationStatus'], 'unverified')
        self.assertEqual(data[:3], before)
        for outcome in ('policy-excluded', 'harness-error'):
            for index in (0, 1):
                data = self.report_pair()
                data[index]['Results'][0]['PublicCandidate'] = self.outcome_fixture(index == 1, outcome)
                result = self.verify_reports(*data)
                self.assertEqual(result['Acceptance'], 'unverified')
                self.assertEqual(result['Results'][0]['ObservationStatus'],
                                 'indeterminate' if outcome == 'harness-error' else 'unverified')
        data = self.report_pair()
        route = data[1]['Results'][0]['PublicCandidate']['Transports'][0]
        route['Observation'] = self.outcome_fixture(False, 'harness-error')['Observation']
        route['Observation']['Error']['Message'] = 'different harness wording'
        route.update(MatchesOutcomeLocation=False, MatchesWording=False)
        data[1]['Results'][0]['PublicCandidate']['Gate'] = 'report-only-transport-outcome-location-mismatch'
        self.assertEqual(self.verify_reports(*data)['Results'][0]['ObservationStatus'], 'indeterminate')

    def test_null_uri_report_retention_without_normative_acceptance(self):
        for outcome in ('rejected', 'policy-excluded', 'harness-error'):
            for coordinates in ((None, None), (0, 0), (2147483647, 2147483647)):
                with self.subTest(outcome=outcome, coordinates=coordinates):
                    data = self.report_pair()
                    for index, report in enumerate(data[:2]):
                        value = (self.fixture(index == 1) if outcome == 'rejected' else
                                 self.outcome_fixture(index == 1, outcome))
                        report['Results'][0]['PublicCandidate'] = value
                        for item in [value['Observation']] + [t['Observation'] for t in value['Transports'] or []]:
                            item['Error']['SourceUri'] = None
                            item['Error']['Cause'].update(Line=coordinates[0], Column=coordinates[1], SourceUri=None)
                    before = copy.deepcopy(data[:3])
                    result = self.verify_reports(*data)
                    self.assertEqual(data[:3], before)
                    self.assertEqual(result['Status'], 'report-consistency-only')
                    self.assertEqual(result['Acceptance'], 'unverified')
                    self.assertEqual(result['NormativeAcceptance'], 'not-assessed-separate-gate')
                    row = result['Results'][0]
                    self.assertEqual(row['ObservationStatus'],
                                     'indeterminate' if outcome == 'harness-error' else 'unverified')
                    self.assertTrue(row['OrdinaryBaselineRawAgreement'])
                    self.assertEqual(row['Ordinary'], before[0]['Results'][0]['PublicCandidate'])
                    self.assertEqual(row['Capped'], before[1]['Results'][0]['PublicCandidate'])
                    self.assertIsNone(row['Ordinary']['Observation']['Error']['SourceUri'])
                    self.assertEqual(row['Ordinary']['Observation']['Error']['Cause'],
                                     dict(ExceptionType='Synthetic.ParserFailure', HResult=-1,
                                          Message='raw inner cause', Line=coordinates[0], Column=coordinates[1],
                                          SourceUri=None, Cause=None))
                    self.assertIsNone(row['Ordinary']['Observation']['Category'])
                    self.assertIsNone(row['Ordinary']['Observation']['DiagnosticBasis'])
                    self.assertEqual(row['Ordinary']['Gate'],
                                     'report-only-missing-rule-evidence' if outcome == 'rejected' else
                                     'report-only-policy-excluded' if outcome == 'policy-excluded' else
                                     'report-only-noncorroborating-outcome')

    def test_null_uri_report_coordinates_remain_paired_and_bounded(self):
        for report_index, route_index in ((0, None), (1, None), (1, 0), (1, 1)):
            for cause in (False, True):
                invalid = [dict(Line=x) for x in (True, -1, 2147483648, 1.5, '2')]
                invalid += [dict(Column=x) for x in (True, -1, 2147483648, 1.5, '3')]
                invalid += [dict(Line=None, Column=3), dict(Line=2, Column=None), dict(SourceUri=7)]
                if not cause:
                    invalid.append(dict(Line=None, Column=None))
                for change in invalid + [None]:
                    with self.subTest(report=report_index, route=route_index, cause=cause, change=change):
                        data = self.report_pair()
                        value = data[report_index]['Results'][0]['PublicCandidate']
                        item = value['Observation'] if route_index is None else value['Transports'][route_index]['Observation']
                        item['Error']['SourceUri'] = None
                        error = item['Error']['Cause'] if cause else item['Error']
                        error.update(Line=2, Column=3, SourceUri=None)
                        if change is None:
                            error.pop('SourceUri')
                        else:
                            error.update(change)
                        with self.assertRaises(ValueError):
                            self.verify_reports(*data)

    def test_null_and_string_uri_report_differences_and_match_flags(self):
        # Empty is a raw string, not an invented replacement URI for null.
        for cause in (False, True):
            for baseline_uri, route_uri in ((None, ''), ('', None)):
                with self.subTest(cause=cause, baseline=baseline_uri, route=route_uri):
                    data = self.report_pair()
                    for report in data[:2]:
                        value = report['Results'][0]['PublicCandidate']
                        for item in [value['Observation']] + [t['Observation'] for t in value['Transports'] or []]:
                            item['Error']['SourceUri'] = None
                            error = item['Error']['Cause'] if cause else item['Error']
                            error['SourceUri'] = baseline_uri
                    value = data[1]['Results'][0]['PublicCandidate']
                    route = value['Transports'][0]
                    error = route['Observation']['Error']['Cause'] if cause else route['Observation']['Error']
                    error['SourceUri'] = route_uri
                    with self.assertRaisesRegex(ValueError, 'match flags'):
                        self.verify_reports(*data)
                    route['MatchesOutcomeLocation'] = False
                    value['Gate'] = 'report-only-transport-outcome-location-mismatch'
                    before = copy.deepcopy(data[:3])
                    result = self.verify_reports(*data)
                    self.assertEqual(data[:3], before)
                    row = result['Results'][0]
                    self.assertEqual(row['Capped'], before[1]['Results'][0]['PublicCandidate'])
                    self.assertFalse(row['Capped']['Transports'][0]['MatchesOutcomeLocation'])
                    self.assertTrue(row['Capped']['Transports'][0]['MatchesWording'])
                    self.assertEqual(result['Acceptance'], 'unverified')
                    self.assertEqual(result['NormativeAcceptance'], 'not-assessed-separate-gate')
                    self.assertEqual(row['ObservationStatus'], 'unverified')
                    route['MatchesWording'] = False
                    with self.assertRaisesRegex(ValueError, 'match flags'):
                        self.verify_reports(*data)
                    route['MatchesWording'] = True
                    # Cross-report baseline equality also retains null vs string.
                    ordinary = data[0]['Results'][0]['PublicCandidate']['Observation']['Error']
                    (ordinary['Cause'] if cause else ordinary)['SourceUri'] = route_uri
                    result = self.verify_reports(*data)
                    self.assertFalse(result['Results'][0]['OrdinaryBaselineRawAgreement'])
                    self.assertEqual(result['Acceptance'], 'unverified')

    def test_report_archive_manifest_case_and_historical_shape_controls(self):
        mutations = (
            lambda d: d[0].update(ManifestSha256='0' * 64),
            lambda d: d[0]['Results'][0].update(InputSha256='0' * 64),
            lambda d: d[0]['Results'][0]['Oracle'].update(Length=999),
            lambda d: d[0]['Results'][0]['Attributes'].update(TYPE='valid'),
            lambda d: d[0]['Results'][0].pop('Observations'),
            lambda d: d[0]['Results'][0].update(Observations=[]),
            lambda d: d[0]['Results'][0]['Observations'][0].pop('Outcome'),
            lambda d: d[0]['Results'][0]['Observations'][0].update(Line=True),
            lambda d: d[1]['Results'][0]['Observations'][0].update(Message='different historical raw text'),
            lambda d: d[3].namelist.configure_mock(return_value=['xmlconf/xmlconf.xml']),
            lambda d: d[3].infolist.configure_mock(return_value=[]),
            lambda d: d[3].getinfo.configure_mock(return_value=mock.Mock(file_size=999)),
            lambda d: d[3].read.configure_mock(side_effect=None, return_value=b'different identity marker'),
        )
        for mutate in mutations:
            data = self.report_pair()
            # Avoid aliasing the independent trusted pins and reported oracle.
            data[0]['Results'][0]['Oracle'] = copy.deepcopy(data[0]['Results'][0]['Oracle'])
            mutate(data)
            with self.subTest(mutation=mutate), self.assertRaises((ValueError, KeyError)):
                self.verify_reports(*data)
        data = list(self.report_pair())
        data[5] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'archive pin'):
            self.verify_reports(*data)

    def test_load_duplicate_nonfinite_and_digest_controls(self):
        for raw in (b'{"ordinary":1,"ordinary":2}', b'{"ordinary":NaN}', b'{"ordinary":Infinity}'):
            path = mock.Mock()
            path.open.return_value = io.BytesIO(raw)
            with self.assertRaises(ValueError):
                self.verifier.load(path)
        raw = b'{"ordinary":"metadata"}'
        path = mock.Mock()
        path.open.return_value = io.BytesIO(raw)
        value, sha = self.verifier.load(path)
        self.assertEqual(value, {'ordinary': 'metadata'})
        self.assertEqual(sha, hashlib.sha256(raw).hexdigest())

    def test_selected_definition_source_and_shape_controls(self):
        # Real fixed repository metadata only; no selected input access.
        pins, sha = self.verifier.definitions()
        path = Path(__file__).with_name('DiagnosticOracle.cs')
        self.assertEqual(sha, hashlib.sha256(path.read_bytes()).hexdigest())
        self.assertTrue(pins)
        producer = Path(__file__).with_name('SelectedDiagnostics.cs').read_text()
        table = producer.split('foreach (var rule in new (string Message, string Category)[] {', 1)[1].split('})', 1)[0]
        # Independently compare the exact ordered producer table, not just count.
        import re
        self.assertEqual(tuple(re.findall(r'\("([^"]+)", "([^"]+)"\)', table)), self.verifier.PUBLIC_RULES)
        source = ('new DiagnosticCase("ordinary-control", "ordinary-control", "' + 'a' * 64 +
                  '", 38, "' + 'b' * 64 + '", "ordinary-rule", "invalid-version-number", 0, 0, "ordinary rationale")')
        with mock.patch.object(Path, 'read_bytes', return_value=source.encode()):
            selected, _ = self.verifier.definitions()
            self.assertEqual(selected['ordinary-control']['Length'], 38)
        for raw in ('', source + source, source + 'new DiagnosticCase('):
            with mock.patch.object(Path, 'read_bytes', return_value=raw.encode()), self.assertRaises(ValueError):
                self.verifier.definitions()

    def test_malformed_public_reports_refused(self):
        for mutate in (
            lambda r: r.update(Gate='accepted'),
            lambda r: r.update(Transports=None),
            lambda r: r['Transports'][0].update(MaxReadSize=True),
            lambda r: r['Transports'][0].update(BytesDelivered=39),
            lambda r: r['Transports'][0].update(ReadCalls=0),
            lambda r: r['Observation'].update(Engine='decoded-experimental'),
            lambda r: r['Observation']['Error'].update(Line=True),
            lambda r: r['Observation']['Error']['Cause'].pop('Cause'),
            lambda r: r.update(MissingEvidence=[])):
            value = self.fixture(True)
            mutate(value)
            with self.assertRaises((ValueError, KeyError)):
                self.verifier.candidate(value, dict(Length=38, Category='invalid-version-number'), True)


if __name__ == '__main__':
    unittest.main()
