"""Synthetic metadata-only checks. No XML payloads, archive or report execution.

Run when authorized: python3 -B -m unittest discover -s tools/XmlConformance \
    -p test_verify_fourth_edition.py
"""
import copy
import contextlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    'fourth_verifier', Path(__file__).with_name('verify-fourth-edition.py'))
verifier = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verifier)

routing_spec = importlib.util.spec_from_file_location(
    'fourth_routing_fixtures', Path(__file__).with_name('test_reader_routing.py'))
routing_fixtures = importlib.util.module_from_spec(routing_spec)
routing_spec.loader.exec_module(routing_fixtures)


def case(kind='valid', outcome='accepted-to-eof', status='pass'):
    return dict(Ordinal=1, Id='synthetic', Attributes=dict(TYPE=kind),
                InputSha256='a' * 64, Status=status, ExecutionStatus={
                    'pass': 'pass', 'fail': 'mismatch', 'policy-excluded': 'policy-excluded',
                    'unverified': 'indeterminate'}[status],
                CoverageStatus='applicable', CoverageReason='synthetic coverage', Reason='synthetic observation',
                OriginalCoverageStatus=None, OriginalCoverageReason=None,
                ProductionEvaluation=dict(Outcome=outcome,
                    ExceptionType=None if outcome in ('accepted-to-eof', 'incomplete') else 'SyntheticException',
                    LineNumber=None if outcome in ('accepted-to-eof', 'incomplete') else 2,
                    LinePosition=None if outcome in ('accepted-to-eof', 'incomplete') else 3,
                    SourceUri=None))


def policy_report():
    return dict(Mode='edition-matrix', Engine='production', ProductionFourthEdition=True,
        ProductionStructuredOutcomes=True, Transport='Public candidate original-byte Stream; strict UTF8/UTF16',
        ProcessingAxes=dict(Xml='XML10-ed4', Namespaces='NS10-ed3', PairingAuthority='harness-choice-not-w3c-required',
            NamespaceProcessing='aware', NamespaceDisabled='not-implemented', Validation='nonvalidating',
            Validating='not-implemented', Dtd='bounded-internal-public-candidate', ExternalResolution='denied',
            Source='retained-local-snapshot-bytes', Transport='public-candidate-original-byte-stream-strict-utf8-utf16',
            SourceByteLimit=4194304, DocumentCharacterLimit=16777216, OutputCharacterLimit=None,
            ElementDepthLimit=1024, EntityCharacterLimit=1048576, EntityDepthLimit=64,
            ContentModelDepthLimit=64, CompleteProfile=False),
        ProductionPolicy=dict(Reader='XmlSerializerOptions.CreateReader(Stream)', UseNativeReader=False,
            AllowDtd=True, Parser='Core candidate behind public production facade; not System.Xml byte parser',
            Encoding='strict-utf8-utf16-bom-and-declaration', Dtd='bounded-internal-only',
            ExternalResolution='denied', UnresolvedValues='denied', EntityDepthLimit=64,
            ContentModelDepthLimit=64, BufferSize=4096, CompleteProfile=False, XmlEdition='Fourth',
            ProcessingCombination='XML10-ed4/NS10-ed3',
            Scope='Public complete-value original-byte route; unresolved values including E13 remain policy-excluded'),
        CaseCharacters=16777216, ExecutionLimit=10000, WorkLimit=167772160000,
        FileLimit=4194304, TotalLimit=67108864, AttributeLimit=1048576, ReportLimit=67108864)


class FourthMetadataTests(unittest.TestCase):
    def index_fixture(self):
        # Synthetic report records over independently pinned original identities;
        # this exercises indexing, not archive authentication or parser execution.
        pins = [('ibm-valid-P01-ibm01v01.xml', 'valid/P01/ibm01v01.xml', '2.1', 565,
                 '7536063c2b83f1734324f4f864c1cfbd5881d1320be1c8cb74d0556a09109e7d'),
                ('ibm-valid-P02-ibm02v01.xml', 'valid/P02/ibm02v01.xml', '2.2', 345,
                 '5baa979a00fc368794a8fa26e7003990dabacad90030ccdea575863f3fa72e9a'),
                ('ibm-valid-P03-ibm03v01.xml', 'valid/P03/ibm03v01.xml', '2.3', 269,
                 '8bb41248ddfa811853c01117d84c53425c1cc587844dd7b474b8872603b9a05b')]
        inventory, records, identities = [], [], {}
        for ordinal, (identity, uri, sections, size, sha) in enumerate(pins, 1664):
            attrs = dict(URI=uri, TYPE='valid', ID=identity, ENTITIES='none', SECTIONS=sections,
                         RECOMMENDATION='XML1.0', NAMESPACE='yes')
            if ordinal == 1664:
                attrs['OUTPUT'] = 'valid/P01/out/ibm01v01.xml'
            member = 'xmlconf/ibm/' + uri
            inventory.append(dict(Id=identity, Attributes=attrs, InputMember=member))
            identities[member] = dict(Bytes=size, Sha256=sha)
            records.append(dict(case(), Ordinal=ordinal, Id=identity, Attributes=attrs, InputSha256=sha))
        ordinary = dict(policy_report(), Rows=[dict(Profile=dict(Id='XML10-ed4'), Results=records)],
                        EngineIdentity={'Synthetic': True}, HistoricalEditionAdjudication={'Cases': 309})
        registry = json.loads(Path(__file__).with_name('rules').joinpath('registry.json').read_bytes())
        return ordinary, copy.deepcopy(ordinary), registry, inventory, identities, {'Synthetic': True}

    def test_fourth_index_finite_links_preserve_observations_and_citations(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        report = verifier.fourth_rule_index(*args)
        self.assertEqual(args, before)
        profile, = report['Profiles']
        self.assertEqual(profile['Id'], 'XML10-ed4')
        self.assertEqual(len(profile['Rules']), 122)
        linked = [r for r in profile['Rules'] if r['CuratedFixtureIds']]
        self.assertEqual([(r['Key'], r['Name']) for r in linked], [('1', 'document'), ('2', 'Char'), ('3', 'S')])
        self.assertEqual(len(profile['Cases']), 3)
        for result, rule, original in zip(profile['Cases'], linked, args[0]['Rows'][0]['Results']):
            self.assertEqual(rule['CuratedFixtureIds'], [original['Id']])
            self.assertEqual(result['OrdinaryObservation'], original)
            self.assertEqual(result['CappedObservation'], original)
            self.assertEqual(result['Citation']['ExactRuleKeys'], [])
            self.assertEqual(result['Citation']['Qualification'], 'section-only')
            link, = result['CuratedFixtureEvidence']
            self.assertEqual((link['Key'], link['Expectation'], link['RequiresValidation']),
                             (rule['Key'], 'production-satisfied', False))

    def test_fourth_index_rejects_unbound_curated_metadata(self):
        for label, mutate in (
            ('registry', lambda a: a[2]['Profiles'][-1]['Rules'][0].update(Anchor='other')),
            ('member', lambda a: a[3][0].update(InputMember='other')),
            ('attribute', lambda a: a[3][0]['Attributes'].update(SECTIONS='other')),
            ('missing', lambda a: a[0]['Rows'][0]['Results'].pop(0)),
            ('hash', lambda a: a[0]['Rows'][0]['Results'][0].update(InputSha256=None)),
            ('status', lambda a: a[0]['Rows'][0]['Results'][0].update(Status='policy-excluded')),
            ('transport', lambda a: a[1]['Rows'][0]['Results'][0].update(Reason='other'))):
            args = self.index_fixture()
            mutate(args)
            with self.subTest(label=label), self.assertRaises((RuntimeError, ValueError)):
                verifier.fourth_rule_index(*args)

    def test_index_cli_preflight_failure_creates_no_output(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / 'index.json'
            with patch('sys.argv', ['verify-fourth-edition.py', '--archive', 'archive',
                                   '--ordinary', 'ordinary', '--capped', 'capped',
                                   '--registry', 'registry', '--rule-index-output', str(output)]), \
                 patch.object(verifier._original, 'read', return_value=b'metadata only') as read, \
                 contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(verifier.main(), 2)
                self.assertEqual(read.call_count, 1)
                self.assertFalse(output.exists())

    def test_full_policy_fields_are_required_and_pinned(self):
        report = policy_report()
        verifier.verify_policy(report, False)
        for section in ('ProcessingAxes', 'ProductionPolicy'):
            for key in report[section]:
                with self.subTest(section=section, key=key):
                    changed = copy.deepcopy(report)
                    del changed[section][key]
                    with self.assertRaises(RuntimeError):
                        verifier.verify_policy(changed, False)
        report['ProductionPolicy']['BufferSize'] = 8192
        with self.assertRaisesRegex(RuntimeError, 'production policy'):
            verifier.verify_policy(report, False)

    def test_marked_policy_routes_current_and_archived_schemas(self):
        # Identities independently pinned to MatrixEngineIdentity.Capture;
        # Fourth fields come from EditionMatrix.CandidateProductionPolicy(true).
        for capped in (False, True):
            archived = policy_report()
            if capped:
                archived['Transport'] = ('Public candidate original-byte nonseekable Stream '
                                         '(maximum 3 bytes/read); strict UTF8/UTF16')
                archived['ProcessingAxes']['Transport'] = (
                    'public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16')
            before = copy.deepcopy(archived)
            verifier.verify_policy(archived, capped)
            self.assertEqual(archived, before)
            current = copy.deepcopy(archived)
            current.update(routing_fixtures.matrix_fixture('owned'))
            current['ProductionPolicy'].pop('UseNativeReader')
            current['ProductionPolicy']['ReaderBackend'] = 'owned-core-reader'
            before = copy.deepcopy(current)
            verifier.verify_policy(current, capped)
            self.assertEqual(current, before)
            for legacy, backend in ((False, None), (True, 'owned-core-reader'),
                                    (True, None), (False, 'nonshipping-historical-native-reader')):
                changed = copy.deepcopy(current)
                policy = changed['ProductionPolicy']
                policy.pop('ReaderBackend')
                if legacy:
                    policy['UseNativeReader'] = False
                if backend is not None:
                    policy['ReaderBackend'] = backend
                with self.subTest(capped=capped, legacy=legacy, backend=backend), \
                        self.assertRaisesRegex(RuntimeError, 'production policy'):
                    verifier.verify_policy(changed, capped)
            changed = copy.deepcopy(archived)
            changed['ProductionPolicy']['ReaderBackend'] = 'owned-core-reader'
            with self.assertRaisesRegex(RuntimeError, 'production policy'):
                verifier.verify_policy(changed, capped)
            for path, wrong in ((('EngineIdentity', 'Engine'), 'native'),
                                (('EngineIdentity', 'Components', 0, 'Name'), 'production-public-candidate-reader'),
                                (('EngineIdentity', 'Components', 0, 'Role'), 'production-public-event-reader'),
                                (('ProductionPolicy', 'XmlEdition'), 'Fifth'),
                                (('ProductionPolicy', 'ProcessingCombination'), 'XML10-ed5/NS10-ed3')):
                changed = copy.deepcopy(current)
                owner = changed
                for key in path[:-1]:
                    owner = owner[key]
                owner[path[-1]] = wrong
                with self.subTest(capped=capped, path=path), self.assertRaises((ValueError, RuntimeError)):
                    verifier.verify_policy(changed, capped)
            changed = copy.deepcopy(current)
            changed.pop('RoutingContract')
            with self.assertRaisesRegex(ValueError, 'without routing contract'):
                verifier.verify_policy(changed, capped)

    def test_verify_rejects_omitted_catalog_entity_even_with_provenance_members(self):
        report = policy_report()
        def component(role):
            return dict(Role=role, Name=role, AssemblyVersion='1', InformationalVersion='fixture',
                FileVersion='1', SourceRevisionBuildAssertion='fixture', Sha256='a' * 64,
                HashStatus='observed-on-disk-file-not-verified-loaded-image')
        report.update(EngineIdentity=dict(Engine='production',
            VerifiedSourceBinaryProvenance=False, BuildAssertion=dict(Status='unverified-build-assertion'),
            Runtime=dict(Framework='fixture', Version='1'), Limitations='synthetic metadata only',
            Tool=component('XmlConformance'), Components=[
                component('production-public-candidate-reader'),
                component('System.Xml-support-not-production-parser')]),
            AppliedOverlay=verifier.OVERLAY, HistoricalEditionAdjudication=dict(
            CohortSha256=verifier.COHORT, Cases=309, Rationale=verifier.RATIONALE,
            Scope='Applicability only; no historical execution mode or new passes'),
            BehaviorSelection='all-applicable', SelectedCases=[], ManifestSha256=verifier.MANIFEST,
            Baseline=dict(ExpectedCases=2585, ActualCases=2585, CountMatches=True),
            Provenance=dict(ArchiveSha256=verifier._original.ARCHIVE, MatchesPinnedArchive=True,
                SelectedSnapshotVerified=True, SelectedSnapshot=dict(Verified=True,
                    OverlayControlExcluded=True, ArchiveMemberPrefix='xmlconf/',
                    Members=[dict(Member=name, Bytes=0, Sha256='a' * 64) for name in verifier.PROVENANCE])))
        with self.assertRaisesRegex(RuntimeError, 'catalog entities'):
            verifier.verify(report, False, [], {}, {'xmlconf/catalog.dtd'})

    def test_policy_reason_is_part_of_transport_agreement(self):
        record = case(outcome='policy-excluded', status='policy-excluded')
        changed = copy.deepcopy(record)
        changed['Reason'] = 'different policy observation'
        self.assertEqual(verifier.compare([record], [changed]), 1)

    def test_cli_rejects_unpinned_archive_before_reading_reports(self):
        with patch('sys.argv', ['verify-fourth-edition.py', '--archive', 'archive',
                               '--ordinary', 'ordinary', '--capped', 'capped']), \
             patch.object(verifier._original, 'read', return_value=b'metadata only') as read, \
             contextlib.redirect_stderr(io.StringIO()) as error:
            self.assertEqual(verifier.main(), 2)
            self.assertEqual(read.call_count, 1)
            self.assertIn('archive SHA256 pin', error.getvalue())

    def test_original_type_scores_actual_outcome(self):
        for kind, outcome, status in (
                ('valid', 'accepted-to-eof', 'pass'),
                ('invalid', 'accepted-to-eof', 'pass'),  # nonvalidating syntax only
                ('not-wf', 'rejected', 'pass'),
                ('not-wf', 'accepted-to-eof', 'fail'),
                ('valid', 'rejected', 'fail')):
            with self.subTest(kind=kind, outcome=outcome):
                record = case(kind, outcome, status)
                verifier.validate_outcome(record)
                record['Status'] = 'pass' if status == 'fail' else 'fail'
                record['ExecutionStatus'] = 'pass' if record['Status'] == 'pass' else 'mismatch'
                with self.assertRaises(RuntimeError):
                    verifier.validate_outcome(record)

    def test_exclusions_and_incomplete_are_not_passes(self):
        for outcome, status in (('policy-excluded', 'policy-excluded'), ('incomplete', 'unverified')):
            record = case(outcome=outcome, status=status)
            verifier.validate_outcome(record)
            record.update(Status='pass', ExecutionStatus='pass')
            with self.assertRaises(RuntimeError):
                verifier.validate_outcome(record)

    def test_no_credit_without_input(self):
        record = case()
        record.update(InputSha256=None, ProductionEvaluation=None, ExecutionStatus='not-run')
        with self.assertRaises(RuntimeError):
            verifier.validate_outcome(record)
        record['Status'] = 'not-evaluated'
        verifier.validate_outcome(record)

    def test_partial_location_rejected_and_transport_location_compared(self):
        record = case('valid', 'rejected', 'fail')
        changed = copy.deepcopy(record)
        changed['ProductionEvaluation']['LinePosition'] = 4
        self.assertEqual(verifier.compare([record], [changed]), 1)
        changed['ProductionEvaluation']['LinePosition'] = None
        with self.assertRaises(RuntimeError):
            verifier.validate_outcome(changed)

    def test_explicit_xml11_provenance_subset_does_not_exclude_other_shared_metadata(self):
        records = [dict(Id=id_, Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.0',
                        EDITION='1 2 3 4')) for id_ in ('rmt-014', 'rmt-016', 'rmt-019')]
        records.append(dict(Id='other', Attributes=dict(RECOMMENDATION='XML1.0-errata4e',
                            VERSION='1.0', EDITION='1 2 3 4')))
        verifier.verify_explicit_provenance(records)
        with self.assertRaisesRegex(RuntimeError, 'provenance rows'):
            verifier.verify_explicit_provenance(records[1:])
        records[-1]['Attributes']['RECOMMENDATION'] = 'XML1.1'
        with self.assertRaisesRegex(RuntimeError, 'provenance rows'):
            verifier.verify_explicit_provenance(records)

    def test_authentication_does_not_rewrite_original_version(self):
        attrs = dict(ID='synthetic', TYPE='valid', RECOMMENDATION='XML1.0', EDITION='1 2 3 4')
        before = attrs.copy()
        self.assertTrue(verifier.cohort_member(attrs))
        self.assertEqual(verifier.classification('XML10-ed4', attrs), 'unresolved')
        self.assertEqual(verifier.classification('XML10-ed4', dict(attrs, VERSION='1.0')), 'applicable')
        self.assertTrue(verifier.selectable(attrs))
        self.assertEqual(attrs, before)
        self.assertFalse(verifier.cohort_member(dict(attrs, VERSION='1.0')))
        self.assertEqual(verifier.classification('XML10-ed5', dict(attrs, VERSION='1.0')), 'not-applicable')

    def test_only_canonical_nine_receive_path_correction(self):
        original = dict(Id='hst-bh-001', InputMember='xmlconf/eduni/namespaces/misc/example.xml')
        self.assertEqual(verifier.input_member(original), 'xmlconf/eduni/misc/example.xml')
        original['Id'] = 'unrelated'
        self.assertEqual(verifier.input_member(original), original['InputMember'])
        original.update(Id='hst-bh-001', InputMember='xmlconf/unrelated/example.xml')
        with self.assertRaises(RuntimeError):
            verifier.input_member(original)

    def test_input_hash_must_belong_to_catalog_member_not_another_snapshot(self):
        original = dict(Id='synthetic', InputMember='xmlconf/original')
        identities = {'xmlconf/original': dict(Bytes=10, Sha256='a' * 64),
                      'xmlconf/other': dict(Bytes=10, Sha256='b' * 64)}
        record = case()
        verifier.bind_input(record, original, identities, identities)
        record['InputSha256'] = 'b' * 64
        with self.assertRaises(RuntimeError):
            verifier.bind_input(record, original, identities, identities)
        record['InputSha256'] = 'a' * 64
        with self.assertRaises(RuntimeError):
            verifier.bind_input(record, original, ['xmlconf/other'], identities)

    def test_marked_fourth_outcome_uses_exact_owned_type(self):
        identity = dict(OwnedExceptionType='System.Text.Xml.XmlProcessingException', Engine='production',
            Tool=dict(Role='XmlConformance'), Components=[dict(Role='production-public-candidate-reader'),
                dict(Role='System.Xml-support-not-production-parser')])
        selected = verifier._index.processing_exception_type(identity, True)
        record = case('not-wf', 'rejected', 'pass')
        record['ProductionEvaluation']['ExceptionType'] = selected
        verifier.validate_outcome(record, selected)
        for wrong in ('System.Xml.XmlException', 'SyntheticException', 'System.ArgumentException'):
            changed = copy.deepcopy(record)
            changed['ProductionEvaluation']['ExceptionType'] = wrong
            with self.subTest(wrong=wrong), self.assertRaises(ValueError):
                verifier.validate_outcome(changed, selected)
        # Unmarked archived schema-only observations retain their old interpretation.
        verifier.validate_outcome(case('not-wf', 'rejected', 'pass'))
        for field, wrong in (('OwnedExceptionType', 'System.Xml.XmlException'), ('Engine', 'native')):
            changed = dict(identity, **{field: wrong})
            with self.subTest(field=field), self.assertRaises(ValueError):
                verifier._index.processing_exception_type(changed, True)
        changed = copy.deepcopy(identity)
        changed['Components'][0]['Role'] = 'production-secure-wrapper'
        with self.assertRaisesRegex(ValueError, 'roles'):
            verifier._index.processing_exception_type(changed, True)

    def test_boolean_is_not_count(self):
        with self.assertRaises(RuntimeError):
            verifier.exact(True, 1, 'count')


if __name__ == '__main__':
    unittest.main()
