"""Synthetic production-report metadata checks; no XML or producer execution."""
import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location(
    'production_dtd', Path(__file__).with_name('verify-production-dtd-validation.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)

routing_spec = importlib.util.spec_from_file_location(
    'dtd_routing_fixtures', Path(__file__).with_name('test_reader_routing.py'))
routing_fixtures = importlib.util.module_from_spec(routing_spec)
routing_spec.loader.exec_module(routing_fixtures)


def returned(validity='Valid', complete=True, eof=True, rule=None):
    return dict(Status='returned', Exception=None, Validation=dict(
        Validity=validity, ReachedEndOfFile=eof, IsComplete=complete,
        DocumentTypeName='doc', Standalone=None, Rule=rule,
        Message='actual diagnostic' if rule else None,
        BaseUri='' if rule else None, LineNumber=1 if rule else None,
        LinePosition=1 if rule else None))


def denied():
    return dict(Status='threw', Validation=None, Exception=dict(
        Type='System.Xml.XmlException', Message='external resource denied', HResult=-2146232000,
        SourceUri=None, LineNumber=None, LinePosition=None, ParserCode=None, Raw='XmlException',
        Inner=dict(Type='System.Text.Xml.Internal.Reader.ParserFailure', Message='denied',
                   HResult=-2146232000, SourceUri=None, LineNumber=None, LinePosition=None,
                   ParserCode='ExternalResource', Raw='ParserFailure', Inner=None)))


class ProductionReportContractTests(unittest.TestCase):
    def test_owned_denial_requires_exact_type_cause_and_coordinates(self):
        value = denied()
        value['Exception'].update(Type='System.Text.Xml.XmlProcessingException', LineNumber=2, LinePosition=3)
        value['Exception']['Inner'].update(LineNumber=2, LinePosition=3)
        actual = v.observation(value)
        self.assertTrue(v.denial(actual, True))
        self.assertFalse(v.denial(actual))
        self.assertTrue(v.denial(v.observation(denied())))
        self.assertFalse(v.denial(v.observation(denied()), True))
        for path, wrong in ((('Type',), 'System.Xml.XmlException'),
                            (('ParserCode',), 'ExternalResource'), (('LineNumber',), 0),
                            (('LinePosition',), 4), (('Inner', 'Type'), 'OtherException'),
                            (('Inner', 'ParserCode'), 'OtherCode')):
            changed = copy.deepcopy(actual)
            owner = changed['Exception']
            for key in path[:-1]:
                owner = owner[key]
            owner[path[-1]] = wrong
            with self.subTest(path=path):
                self.assertFalse(v.denial(changed, True))

    def test_actual_valid_invalid_and_incomplete_observations(self):
        self.assertTrue(v.qualified(returned(), False))
        self.assertTrue(v.qualified(returned('Invalid', rule='ID'), False))
        self.assertFalse(v.qualified(returned('Incomplete', complete=False), False))
        self.assertFalse(v.qualified(returned(eof=False), False))
        # Independent expected validity is applied only after actual qualification.
        actual = returned('Invalid', rule='ID')
        expected = 'valid'
        self.assertTrue(v.qualified(actual, False))
        self.assertNotEqual(actual['Validation']['Validity'].lower(), expected)

    def test_policy_exclusion_is_not_a_pass_and_denial_is_separate(self):
        denied_observation = v.observation(denied())
        self.assertTrue(v.denial(denied_observation))
        self.assertEqual(denied_observation['Status'], 'threw')
        self.assertFalse(v.denial(returned()))

    def test_e13_requires_actual_invalid_incomplete_entity_event(self):
        e13 = returned('Invalid', complete=False, rule='EntityDeclared')
        e13['Validation']['Standalone'] = None
        self.assertTrue(v.qualified(e13, True))
        for key, value in (('Validity', 'Valid'), ('IsComplete', True),
                           ('ReachedEndOfFile', False), ('Rule', 'Other')):
            altered = returned('Invalid', complete=False, rule='EntityDeclared')
            altered['Validation'][key] = value
            self.assertFalse(v.qualified(altered, True))

    def test_ordinary_and_capped_facts_are_compared_as_actual_observations(self):
        ordinary = returned('Invalid', rule='ID')
        capped = returned('Invalid', rule='ID')
        ordinary = v.observation(ordinary)
        capped = v.observation(capped)
        self.assertEqual(v.encode(ordinary), v.encode(capped))
        capped['Validation']['Validity'] = 'Valid'
        self.assertNotEqual(v.encode(ordinary), v.encode(capped))

    def test_canonical_overlay_matches_tracked_control(self):
        self.assertEqual(v.OVERLAY['Correction']['FromBaseUri'], 'eduni/namespaces/misc/')
        self.assertEqual(v.OVERLAY['Correction']['ToBaseUri'], 'eduni/misc/')
        self.assertEqual(v.OVERLAY['CaseIds'], [f'hst-bh-{i:03d}' for i in range(1, 7)] +
                         [f'hst-lhs-{i:03d}' for i in range(7, 10)])
        self.assertEqual(v.OVERLAY_SHA256, 'c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f')
        overlay, sha = v.load(Path(__file__).parent / 'overlays' / 'w3c-20130923-paths.json', v.LIMIT)
        self.assertEqual(sha, v.OVERLAY_SHA256)
        self.assertEqual(overlay, v.OVERLAY['Correction'])
        # The real event verifier checks the actual single XML row and EOF.

    def current_report(self):
        # Same finite observations as the archived full-report test below;
        # only producer routing/policy/exception metadata is current.
        rows = v.oracle()
        authentication = [dict(Case=row['Id'], Member=pin['Path'], Bytes=pin['Length'], Sha256=pin['Sha256'])
                          for row in rows for pin in (row['Input'], *row['Dependencies'])]
        report = dict(Mode='finite-pinned-production-internal-dtd-validation', Stage='complete',
            Failure=None, FailureClassification=None, Scope='finite fixture', Runtime='synthetic-runtime',
            RoutingContract='historical-native-reader-source-v1',
            EngineIdentity=routing_fixtures.identity_fixture('owned'),
            Route='System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)',
            Policy=dict(AllowDtd=True, ReaderBackend='owned-core-reader', ExternalResolution='denied',
                SuppliedDependencies=0, SuppliedResolver=False, OrdinaryTransport='original-byte-readonly-MemoryStream',
                CappedTransport='original-byte-nonseekable-ShortReadStream', MaximumBytesPerRead=3),
            ArchiveSha256=v.ARCHIVE, Authenticated=True,
            Limits=dict(FileLimit=4194304, TotalLimit=33554432, Cases=35, SupportedCases=28,
                PolicyExcludedCases=7, DependencyLimit=128, DocumentLimit=4194304, EntityLimit=1048576,
                DepthLimit=128, OutputLimit=4194304, CandidateEntityDepthLimit=64, CandidateContentModelDepthLimit=64,
                DiagnosticScope='First actual public validity diagnostic; raw exceptions are separate and untruncated',
                ArchiveLimit=67108864, ArchiveMemberLimit=100000, ArchiveExpandedLimit=268435456),
            Authentication=authentication, Results=[],
            Summary=dict(Passed=28, Failed=0, Excluded=7, DenialAgreed=7, DenialFailed=0))
        for ordinal, pin in enumerate(rows):
            excluded = bool(pin['Dependencies'])
            actual = (denied() if excluded else returned('Invalid', complete=False, rule='EntityDeclared')
                      if ordinal == 34 else returned('Invalid', rule='ID') if pin['Expected'] == 'invalid' else returned())
            if excluded:
                actual['Exception'].update(Type='System.Text.Xml.XmlProcessingException', LineNumber=2, LinePosition=3)
                actual['Exception']['Inner'].update(LineNumber=2, LinePosition=3)
            report['Results'].append(dict(Ordinal=ordinal, Cohort='historical32' if ordinal < 32 else
                'required2' if ordinal < 34 else 'e13', **pin, Rule='fixture rule',
                Classification='policy-excluded' if excluded else 'supported-internal',
                Status='policy-excluded' if excluded else 'pass', Ordinary=actual, Capped=copy.deepcopy(actual),
                TransportAgreement=True, Qualified=not excluded, ExpectedAgreement=None if excluded else True,
                DenialAgreement=True if excluded else None))
        return report, rows, authentication

    def test_marked_full_report_requires_current_policy_and_producer_identity(self):
        report, rows, authentication = self.current_report()
        before = copy.deepcopy(report)
        observations, accepted = v.verify(report, rows, authentication)
        self.assertTrue(accepted)
        self.assertEqual(len(observations), 35)
        self.assertEqual(report, before)
        for path, wrong in ((('Policy', 'UseNativeReader'), False),
                            (('Policy', 'ReaderBackend'), 'nonshipping-historical-native-reader'),
                            (('EngineIdentity', 'Components', 0, 'Name'), 'production-public-candidate-reader'),
                            (('EngineIdentity', 'Components', 0, 'Role'), 'production-public-event-reader'),
                            (('EngineIdentity', 'Engine'), 'native')):
            changed = copy.deepcopy(report)
            owner = changed
            for key in path[:-1]:
                owner = owner[key]
            owner[path[-1]] = wrong
            with self.subTest(path=path), self.assertRaises(ValueError):
                v.verify(changed, rows, authentication)
        changed = copy.deepcopy(report)
        changed['Policy'].pop('ReaderBackend')
        changed['Policy']['UseNativeReader'] = False
        with self.assertRaisesRegex(ValueError, 'policy'):
            v.verify(changed, rows, authentication)
        changed = copy.deepcopy(report)
        changed.pop('RoutingContract')
        with self.assertRaisesRegex(ValueError, 'policy'):
            v.verify(changed, rows, authentication)
        changed['Policy'].pop('ReaderBackend')
        changed['Policy']['UseNativeReader'] = False
        # Archived unmarked owned-exception reports remain a distinct accepted schema.
        self.assertTrue(v.verify(changed, rows, authentication)[1])
        self.assertEqual(v.verify(changed, rows, authentication)[0], observations)

    def event_report(self, production, capped):
        # Reuse the existing shared ZIP/catalog fixture, never create XML inputs.
        # Report observations remain the existing literal E13 event/EOF contract.
        helper_spec = importlib.util.spec_from_file_location(
            'dtd_catalog_fixtures', Path(__file__).with_name('test_rule_index.py'))
        helpers = importlib.util.module_from_spec(helper_spec)
        helper_spec.loader.exec_module(helpers)
        archive, _, report = helpers.RuleIndexTests().archive_matrix()
        report.update(routing_fixtures.matrix_fixture('event'))
        report.update(SelectedCases=['rmt-e3e-13'], BehaviorSelection='selected-ids',
            ProductionStructuredOutcomes=True, Executions=1,
            Transport='Public event-reader original-byte ' + (
                'nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16' if capped else 'Stream; strict UTF8/UTF16'),
            ProductionEventPolicy=dict(Reader='XmlSerializerOptions.CreateEventReader(Stream)',
                ReferenceLimit=1024, AttributeSegmentLimit=1024, NameCharacterLimit=4096,
                ReplacementText='not supplied', Validity='unverified', EncodingConformance='unverified'))
        report['ProcessingAxes'].update(Dtd='bounded-internal-public-candidate', ElementDepthLimit=1024,
            Transport='public-event-reader-original-byte-' + (
                'nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16' if capped else 'stream-strict-utf8-utf16'),
            SourceByteLimit=4194304, OutputCharacterLimit=None, DocumentCharacterLimit=16777216,
            EntityCharacterLimit=1048576, EntityDepthLimit=64, ContentModelDepthLimit=64)
        raw = archive.read_bytes()
        e13 = production['Results'][-1]['Input']
        with v.zipfile.ZipFile(archive) as source:
            members = [dict(Member=name, Bytes=len(source.read(name)), Sha256=v.digest(source.read(name)))
                       for name in sorted(['xmlconf/xmlconf.xml', e13['Path']])]
        report['Provenance'].update(ExtractedCorpusVerified=False,
            SelectedSnapshot=dict(Verified=True, ArchiveMemberPrefix='xmlconf/', OverlayControlExcluded=True,
                ArchiveMembers=3697, ArchiveLimit=67108864, MemberLimit=100000, ExpandedLimit=268435456,
                Members=members, Files=2, Bytes=sum(m['Bytes'] for m in members)))
        event = dict(ReachedEof=True, ReadState='EndOfFile', ReferenceCount=1,
            References=[dict(NodeType='EntityReference', Name='ent2', Context='content', AttributeName=None,
                             LineNumber=2, LinePosition=3)], AttributeSegments=[], Attribution='synthetic observation')
        template = report['Rows'][0]['Results']
        report['Rows'] = [dict(Profile=dict(Id=profile), Results=copy.deepcopy(template)) for profile in (
            'XML10-ed1', 'XML10-ed2', 'XML10-ed3', 'XML10-ed4', 'XML10-ed5', 'XML11-ed1', 'XML11-ed2',
            'NS10-ed1', 'NS10-ed2', 'NS10-ed3', 'NS11-ed1', 'NS11-ed2')]
        for row in report['Rows']:
            for case in row['Results']:
                case.update(EventEvaluation=None, ProductionEvaluation=None)
                if case['Id'] == 'rmt-e3e-13':
                    ns = row['Profile']['Id'].startswith('NS')
                    case.update(CoverageStatus='not-applicable' if ns else 'applicable',
                                Status='not-applicable' if ns else 'not-evaluated')
                    if row['Profile']['Id'] == 'XML10-ed5':
                        case.update(InputSha256=e13['Sha256'], Status='pass', ExecutionStatus='pass',
                            OriginalCoverageStatus=None, OriginalCoverageReason=None,
                            ProductionEvaluation=dict(Outcome='accepted-to-eof', ExceptionType=None,
                                LineNumber=None, LinePosition=None, SourceUri=None), EventEvaluation=copy.deepcopy(event))
        return report, raw, event

    def test_event_and_validator_require_same_generation_and_exact_identity(self):
        production, rows, authentication = self.current_report()
        self.assertTrue(v.verify(production, rows, authentication)[1])
        for capped in (False, True):
            report, raw, event = self.event_report(production, capped)
            before = copy.deepcopy(report)
            self.assertEqual(v.verify_events(report, capped, raw, production), event)
            self.assertEqual(report, before)
            archived_production = copy.deepcopy(production)
            archived_production.pop('RoutingContract')
            archived_production['Policy'].pop('ReaderBackend')
            archived_production['Policy']['UseNativeReader'] = False
            archived_event = copy.deepcopy(report)
            archived_event.pop('RoutingContract')
            archived_event.pop('EngineLabelSemantics')
            self.assertTrue(v.verify(archived_production, rows, authentication)[1])
            self.assertEqual(v.verify_events(archived_event, capped, raw, archived_production), event)
            for a, b in ((report, archived_production), (archived_event, production)):
                with self.subTest(capped=capped, mismatch='generation'), \
                        self.assertRaisesRegex(ValueError, 'event/validator routing generation'):
                    v.verify_events(a, capped, raw, b)
            for path, wrong in ((('Components', 0, 'Role'), 'production-public-candidate-reader'),
                                (('Components', 0, 'Name'), 'production-public-event-reader'),
                                (('Engine',), 'native'), (('Runtime', 'Version'), 'other-version'),
                                (('Tool', 'Sha256'), 'a' * 64)):
                changed = copy.deepcopy(report)
                owner = changed['EngineIdentity']
                for key in path[:-1]:
                    owner = owner[key]
                owner[path[-1]] = wrong
                with self.subTest(capped=capped, path=path), self.assertRaises(ValueError):
                    v.verify_events(changed, capped, raw, production)
            changed = copy.deepcopy(production)
            changed['EngineIdentity']['Components'][0]['Role'] = 'production-public-event-reader'
            with self.assertRaisesRegex(ValueError, 'routing component role/assembly'):
                v.verify_events(report, capped, raw, changed)

    def test_complete_report_qualification_and_comparison(self):
        rows = v.oracle()
        authentication = [dict(Case=row['Id'], Member=pin['Path'], Bytes=pin['Length'], Sha256=pin['Sha256'])
                          for row in rows for pin in (row['Input'], *row['Dependencies'])]
        def component(role):
            return dict(Role=role, Name=role, AssemblyVersion='1', InformationalVersion='fixture',
                        FileVersion='1', SourceRevisionBuildAssertion='fixture', Sha256='0' * 64,
                        HashStatus='observed-on-disk-file-not-verified-loaded-image')
        report = dict(Mode='finite-pinned-production-internal-dtd-validation', Stage='complete',
            Failure=None, FailureClassification=None, Scope='finite fixture', Runtime='fixture',
            EngineIdentity=dict(Engine='production', BuildAssertion=dict(Status='unverified-build-assertion'),
                VerifiedSourceBinaryProvenance=False, Runtime=dict(Framework='fixture', Version='1'),
                Tool=component('XmlConformance'), Components=[component('production-public-candidate-reader'),
                component('System.Xml-support-not-production-parser')], Limitations='fixture'),
            Route='System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)',
            Policy=dict(AllowDtd=True, UseNativeReader=False, ExternalResolution='denied',
                SuppliedDependencies=0, SuppliedResolver=False, OrdinaryTransport='original-byte-readonly-MemoryStream',
                CappedTransport='original-byte-nonseekable-ShortReadStream', MaximumBytesPerRead=3),
            ArchiveSha256=v.ARCHIVE, Authenticated=True,
            Limits=dict(FileLimit=4194304, TotalLimit=33554432, Cases=35, SupportedCases=28,
                PolicyExcludedCases=7, DependencyLimit=128, DocumentLimit=4194304, EntityLimit=1048576,
                DepthLimit=128, OutputLimit=4194304, CandidateEntityDepthLimit=64, CandidateContentModelDepthLimit=64,
                DiagnosticScope='First actual public validity diagnostic; raw exceptions are separate and untruncated',
                ArchiveLimit=67108864, ArchiveMemberLimit=100000, ArchiveExpandedLimit=268435456),
            Authentication=authentication, Results=[],
            Summary=dict(Passed=28, Failed=0, Excluded=7, DenialAgreed=7, DenialFailed=0))
        for ordinal, pin in enumerate(rows):
            excluded = bool(pin['Dependencies'])
            actual = (denied() if excluded else returned('Invalid', complete=False, rule='EntityDeclared')
                      if ordinal == 34 else returned('Invalid', rule='ID') if pin['Expected'] == 'invalid' else returned())
            report['Results'].append(dict(Ordinal=ordinal, Cohort='historical32' if ordinal < 32 else
                'required2' if ordinal < 34 else 'e13', **pin, Rule='fixture rule',
                Classification='policy-excluded' if excluded else 'supported-internal',
                Status='policy-excluded' if excluded else 'pass', Ordinary=actual, Capped=copy.deepcopy(actual),
                TransportAgreement=True, Qualified=not excluded, ExpectedAgreement=None if excluded else True,
                DenialAgreement=True if excluded else None))
        self.assertTrue(v.verify(report, rows, authentication)[1])
        marked = copy.deepcopy(report)
        marked['EngineIdentity']['OwnedExceptionType'] = 'System.Text.Xml.XmlProcessingException'
        for row in marked['Results']:
            if row['Dependencies']:
                for route in ('Ordinary', 'Capped'):
                    error = row[route]['Exception']
                    error.update(Type='System.Text.Xml.XmlProcessingException', LineNumber=2, LinePosition=3)
                    error['Inner'].update(LineNumber=2, LinePosition=3)
        self.assertTrue(v.verify(marked, rows, authentication)[1])
        for path, wrong in ((('OwnedExceptionType',), 'System.Xml.XmlException'),
                            (('Engine',), 'native'), (('Components', 0, 'Role'), 'production-secure-wrapper')):
            changed = copy.deepcopy(marked)
            owner = changed['EngineIdentity']
            for key in path[:-1]:
                owner = owner[key]
            owner[path[-1]] = wrong
            with self.subTest(path=path), self.assertRaises(ValueError):
                v.verify(changed, rows, authentication)
        # Report metadata must agree with actual observations, not dictate their outcome.
        for field, wrong in (('ExpectedAgreement', False), ('TransportAgreement', False), ('Status', 'fail')):
            altered = copy.deepcopy(report)
            altered['Results'][0][field] = wrong
            with self.subTest(field=field), self.assertRaises(ValueError):
                v.verify(altered, rows, authentication)
        altered = copy.deepcopy(report)
        exclusion = next(r for r in altered['Results'] if r['Dependencies'])
        exclusion['DenialAgreement'] = False
        with self.assertRaises(ValueError):
            v.verify(altered, rows, authentication)
        altered = copy.deepcopy(report)
        altered['Results'][0].update(Ordinary=returned('Incomplete', complete=False),
            Capped=returned('Incomplete', complete=False), Qualified=False, ExpectedAgreement=False, Status='fail')
        altered['Summary'].update(Passed=27, Failed=1)
        self.assertFalse(v.verify(altered, rows, authentication)[1])


if __name__ == '__main__':
    unittest.main()
