"""Finite report controls only; run separately at the authorized Python gate."""
import base64
import copy
import hashlib
import importlib.util
from pathlib import Path
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('name_events', Path(__file__).with_name('verify-name-events.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)


class OwnedNameMetadataTests(unittest.TestCase):
    def test_owned_metadata_and_legacy_rejections_are_exact(self):
        for owned, selected in ((False, 'System.Xml.XmlException'),
                                (True, 'System.Text.Xml.XmlProcessingException')):
            value = dict(Classification='xml-exception-rejection', ExceptionType=selected,
                         Detail='ordinary diagnostic')
            v.metadata(value, 'synthetic', owned)
            for wrong in ('OtherException', 'System.ArgumentException',
                          'System.Xml.XmlException' if owned else 'System.Text.Xml.XmlProcessingException'):
                with self.subTest(owned=owned, wrong=wrong), self.assertRaises(ValueError):
                    v.metadata(dict(value, ExceptionType=wrong), 'synthetic', owned)
            v.rejection(dict(value, Classification='argument-exception-rejection',
                             ExceptionType='System.ArgumentException'), 'synthetic', owned)
        for marker in (b'null', b'"System.Xml.XmlException"', b'"OtherException"'):
            with patch.object(v, 'snapshot', return_value=b'{"OwnedExceptionType":' + marker + b'}'), \
                    self.assertRaisesRegex(ValueError, 'owned exception marker'):
                v.bind_report('unused', 'unused', [])

    def test_owned_tree_paths_do_not_translate_native_controls(self):
        root = dict(Name='root', LocalName='root', Prefix='', Namespace='')
        paths = {}
        for route in ('ProductionReader', 'ProductionTextReader', 'DomViaProductionReader',
                      'DomViaCandidateReader', 'LinqViaProductionReader', 'LinqViaCandidateReader'):
            observed = dict(Name='root', LocalName='root', Prefix='', NamespaceUri='')
            if route.startswith('Linq'):
                observed.update(Name=None, Prefix=None)
            paths[route] = dict(Classification='accepted', ReaderEOF=True, Root=observed,
                PolicyReason=None, Exception=None, Stage='read-production-reader' if route in
                ('ProductionReader', 'ProductionTextReader') else 'read-after-root-subtree')
        paths['NativeControls'] = copy.deepcopy(paths)
        failure = dict(Type='System.Text.Xml.XmlProcessingException', Message='ordinary diagnostic', Line=2, Column=3)
        paths['DomViaProductionReader'].update(Classification='rejected', ReaderEOF=False,
            Root=None, Exception=failure, Stage='load-root-subtree-dom-pipeline')
        v.dependencies(paths, v.PUBLIC_SCHEMA, root, 'synthetic', True, True)
        paths['DomViaProductionReader']['Exception']['Type'] = 'System.Xml.XmlException'
        v.dependencies(paths, v.PUBLIC_SCHEMA, root, 'synthetic', True, True)
        for wrong in ('OtherException', 'System.Text.Xml.XmlProcessingException'):
            changed = copy.deepcopy(paths)
            changed['NativeControls']['DomViaProductionReader'].update(Classification='rejected',
                ReaderEOF=False, Root=None, Exception=dict(failure, Type=wrong), Stage='load-root-subtree-dom-pipeline')
            with self.subTest(wrong=wrong), self.assertRaisesRegex(ValueError, 'XML rejection only'):
                v.dependencies(changed, v.PUBLIC_SCHEMA, root, 'synthetic', True, True)


class MarkedNameProvenanceTests(unittest.TestCase):
    def test_bind_report_checks_genuine_historical_identity_before_archive(self):
        from test_reader_routing import identity_fixture, provenance_fixture

        class ArchivePhase(Exception):
            pass

        for schema in v.SCHEMAS:
            report = dict(provenance_fixture(False), Schema=schema,
                          ArchiveSha256=v.ARCHIVE_SHA256, PinsSha256=v.PINS_SHA256, Results=[])
            encoded = v.json.dumps(report).encode()
            with self.subTest(schema=schema), patch.object(v, 'snapshot', side_effect=[encoded, ArchivePhase]):
                with self.assertRaises(ArchivePhase):
                    v.bind_report('report', 'archive', [])
            for route in ('owned', 'event', 'decoded'):
                changed = copy.deepcopy(report)
                changed['HistoricalReaderProvenance']['Identity'] = identity_fixture(route)
                with self.subTest(schema=schema, route=route), patch.object(
                        v, 'snapshot', return_value=v.json.dumps(changed).encode()) as snapshot:
                    with self.assertRaises(ValueError):
                        v.bind_report('report', 'archive', [])
                    snapshot.assert_called_once_with('report', 32 * 1024 * 1024)
            changed = copy.deepcopy(report)
            changed['HistoricalReaderProvenance']['ReaderBackend'] = 'owned-core-reader'
            with patch.object(v, 'snapshot', return_value=v.json.dumps(changed).encode()) as snapshot:
                with self.assertRaisesRegex(ValueError, 'historical reader provenance'):
                    v.bind_report('report', 'archive', [])
                self.assertEqual(snapshot.call_count, 1)
            # Unmarked archives still require the original archive/pin identity.
            legacy = {k: value for k, value in report.items()
                      if k not in ('RoutingContract', 'HistoricalReaderProvenance')}
            legacy['ArchiveSha256'] = '0' * 64
            with patch.object(v, 'snapshot', return_value=v.json.dumps(legacy).encode()) as snapshot:
                with self.assertRaisesRegex(ValueError, 'report input identity'):
                    v.bind_report('report', 'archive', [])
                self.assertEqual(snapshot.call_count, 1)


class OptionalReportTests(unittest.TestCase):
    def setUp(self):
        self.events = [dict(Kind=k, Name='root', LocalName='root', Prefix='', Namespace='', Value='', Depth=0)
                       for k in ('element', 'end')]
        self.hash = hashlib.sha256(b'<root/>').hexdigest()
        self.native = dict(Classification='matched', OutputSha256=self.hash, ReachedEof=True,
                           ObservedEventCount=2, ObservedEvents=self.events, SuccessfulReads=1,
                           Stage='compare', ExceptionType=None, Detail=None)
        self.metadata = dict(Kind='element', LocalName='root', NamespaceUri='', Classification='accepted',
                             ExceptionType=None, Detail=None)
        scalar_wire = '<root>scalar &lt;&amp;&gt; "quoted" \'apostrophe\' — Ω</root>'.encode('utf-8')
        member_wire = b'<probe>' + scalar_wire + b'</probe>'
        self.scalar = dict(Classification='matched', Stage='complete', WireLength=len(scalar_wire),
                           WireSha256=hashlib.sha256(scalar_wire).hexdigest(), WireReachedEof=True, ValueMatched=True,
                           WireClassification='matched', DeserializeClassification='matched',
                           ExceptionType=None, Detail=None)
        self.member = dict(self.scalar, WireLength=len(member_wire), WireSha256=hashlib.sha256(member_wire).hexdigest())
        self.root = dict(InputLocalName='root', InputNamespaceUri='', ObservedLocalName='root',
                         ObservedNamespaceUri='', Classification='accepted', ExceptionType=None, Detail=None)
        self.shipping = dict(Classification='matched', OutputSha256=self.hash, BytesWritten=7,
                             WrittenCount=7, CandidateReachedEof=True, CandidateEventCount=2,
                             Stage='candidate-compare', ExceptionType=None, Detail=None,
                             ProductionOutputReread=self.native)
        self.stream = dict(Classification='matched', Stage='compare-bytes', BytesWritten=7,
                           CompletedWriteBytes=7, ActualLength=7, OutputSha256=self.hash,
                           WrittenEventCount=2, SourceEventCount=2, Completed=True, Flushed=True,
                           ExactBytesEqual=True, ExceptionType=None, Detail=None)

    def row(self, schema):
        fields = dict(MetadataPaths=[self.metadata], RootMetadata=self.root, ScalarRoundtrip=self.scalar,
                      MemberRoundtrip=[dict(Kind='element', LocalName='root', NamespaceUri='', Roundtrip=self.member)],
                      ProductionOutputReread=self.native, ProductionOutputTextReader=self.native,
                      Utf8WriterRoundtrip=self.shipping, StreamWriterRoundtrip=self.stream)
        if schema == 'name-event-roundtrip-public-v1':
            fields['NativeOutputReread'] = self.native
            fields['NativeNameControls'] = [dict(Kind='element', Name='root', XmlConvertRejected=False,
                Writer=dict(self.metadata))]
            fields['ScalarRoundtrip'] = dict(self.scalar, WireBase64=base64.b64encode(
                '<root>scalar &lt;&amp;&gt; "quoted" \'apostrophe\' — Ω</root>'.encode()).decode())
            fields['MemberRoundtrip'][0]['Roundtrip'] = dict(self.member, WireBase64=base64.b64encode(
                '<probe><root>scalar &lt;&amp;&gt; "quoted" \'apostrophe\' — Ω</root></probe>'.encode()).decode())
        paths = {}
        for route in ('ProductionReader', 'DomViaProductionReader', 'DomViaCandidateReader'):
            paths[route] = dict(Classification='accepted', ReaderEOF=True,
                Root=dict(Name='root', LocalName='root', Prefix='', NamespaceUri=''),
                PolicyReason=None, Exception=None,
                Stage='read-production-reader' if route == 'ProductionReader' else 'read-after-root-subtree')
        if schema == 'name-event-roundtrip-v3':
            for route in ('LinqViaProductionReader', 'LinqViaCandidateReader'):
                paths[route] = dict(paths['DomViaProductionReader'],
                                   Root=dict(Name=None, LocalName='root', Prefix=None, NamespaceUri=''))
        if schema == 'name-event-roundtrip-v4':
            paths['ProductionTextReader'] = copy.deepcopy(paths['ProductionReader'])
        if schema == 'name-event-roundtrip-public-v1':
            paths['ProductionTextReader'] = copy.deepcopy(paths['ProductionReader'])
            for route in ('LinqViaProductionReader', 'LinqViaCandidateReader'):
                paths[route] = dict(paths['DomViaProductionReader'],
                                   Root=dict(Name=None, LocalName='root', Prefix=None, NamespaceUri=''))
            paths['NativeControls'] = copy.deepcopy(paths)
        fields['DependencyPaths'] = paths
        row = dict(OutputSha256=self.hash, **{key: fields[key] for key in v.SCHEMAS[schema]})
        if schema == 'name-event-roundtrip-public-v1':
            row['ObservedLocations'] = []
        return copy.deepcopy(row)

    def check(self, row, schema):
        v.verify_optional(row, schema, self.events, 'control')

    def test_raw_dependency_exception_identity_requires_exact_routing_generation(self):
        schema = 'name-event-roundtrip-v3'
        root = dict(Name='root', LocalName='root', Prefix='', Namespace='')
        for contract, expected in ((False, 'System.Text.Xml.Experimental.Reader.ParserFailure'),
                ('historical-native-reader-source-v1', 'System.Text.Xml.Experimental.Reader.ParserFailure'),
                ('consolidated-core-reader-source-v2', 'System.Text.Xml.Internal.Reader.ParserFailure')):
            paths = self.row(schema)['DependencyPaths']
            paths['DomViaCandidateReader'].update(Classification='rejected', ReaderEOF=False,
                Root=None, Stage='load-root-subtree-dom-pipeline', Exception=dict(
                    Type=expected, Message='ordinary diagnostic', Line=2, Column=3))
            v.dependencies(paths, schema, root, 'synthetic', routing_contract=contract)
            wrong = ('System.Text.Xml.Experimental.Reader.ParserFailure' if expected ==
                     'System.Text.Xml.Internal.Reader.ParserFailure' else 'System.Text.Xml.Internal.Reader.ParserFailure')
            paths['DomViaCandidateReader']['Exception']['Type'] = wrong
            with self.subTest(contract=contract), self.assertRaisesRegex(ValueError, 'XML rejection only'):
                v.dependencies(paths, schema, root, 'synthetic', routing_contract=contract)

    def test_every_actual_schema_and_exact_optional_fields(self):
        for schema in v.SCHEMAS:
            with self.subTest(schema=schema):
                row = self.row(schema)
                self.check(row, schema)
                for key in v.SCHEMAS[schema]:
                    changed = copy.deepcopy(row)
                    del changed[key]
                    with self.assertRaises(ValueError):
                        self.check(changed, schema)
                row['StreamWriterRoundtrip' if 'StreamWriterRoundtrip' not in row else 'RootMetadata'] = None
                with self.assertRaises(ValueError):
                    self.check(row, schema)

    def test_public_schema_literal_and_native_controls(self):
        schema = 'name-event-roundtrip-public-v1'
        self.assertEqual(v.PUBLIC_SCHEMA, schema)
        self.assertEqual(v.SCHEMAS[schema], ('DependencyPaths', 'MetadataPaths', 'RootMetadata',
            'ScalarRoundtrip', 'MemberRoundtrip', 'ProductionOutputReread', 'ProductionOutputTextReader',
            'NativeOutputReread', 'NativeNameControls'))
        row = self.row(schema)
        self.check(row, schema)
        self.assertEqual(set(row['DependencyPaths']['NativeControls']), {
            'ProductionReader', 'ProductionTextReader', 'DomViaProductionReader',
            'DomViaCandidateReader', 'LinqViaProductionReader', 'LinqViaCandidateReader'})
        for field in ('ScalarRoundtrip', 'MemberRoundtrip'):
            for value in ('', base64.b64encode(b'<root>wrong</root>').decode(), 1):
                changed = copy.deepcopy(row)
                target = changed[field][0]['Roundtrip'] if field == 'MemberRoundtrip' else changed[field]
                target['WireBase64'] = value
                with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                    self.check(changed, schema)
        for path, key, value in (
                (('DependencyPaths', 'NativeControls'), 'NativeControls', {}),
                (('DependencyPaths', 'NativeControls', 'ProductionReader'), 'ReaderEOF', False),
                (('DependencyPaths', 'ProductionReader'), 'Classification', 'rejected'),
                (('NativeNameControls', 0), 'XmlConvertRejected', True),
                (('NativeNameControls', 0, 'Writer'), 'LocalName', 'other'),
                (('NativeOutputReread',), 'OutputSha256', 'b' * 64)):
            changed = copy.deepcopy(row)
            target = changed
            for part in path:
                target = target[part]
            target[key] = value
            with self.subTest(path=path, key=key), self.assertRaises(ValueError):
                self.check(changed, schema)
        for field in ('NativeOutputReread', 'NativeNameControls'):
            changed = self.row('name-event-roundtrip-v1')
            changed[field] = row[field]
            with self.assertRaisesRegex(ValueError, 'exact opt-in'):
                self.check(changed, 'name-event-roundtrip-v1')

    def test_public_modern_name_acceptance_keeps_true_native_rejection(self):
        schema = 'name-event-roundtrip-public-v1'
        name = '\u037f'
        events = [dict(e, Name=name, LocalName=name) for e in self.events]
        row = self.row(schema)
        wire = ('<' + name + '/>').encode()
        digest = hashlib.sha256(wire).hexdigest()
        row.update(OutputSha256=digest, ObservedLocations=[dict(Placement='element', Name=name)])
        row['MetadataPaths'][0]['LocalName'] = name
        row['RootMetadata'].update(InputLocalName=name, ObservedLocalName=name)
        row['MemberRoundtrip'][0]['LocalName'] = name
        text = 'scalar &lt;&amp;&gt; "quoted" \'apostrophe\' — Ω'
        for field, payload in (('ScalarRoundtrip', ('<' + name + '>' + text + '</' + name + '>').encode()),
                ('MemberRoundtrip', ('<probe><' + name + '>' + text + '</' + name + '></probe>').encode())):
            observation = row[field][0]['Roundtrip'] if field == 'MemberRoundtrip' else row[field]
            observation.update(WireBase64=base64.b64encode(payload).decode(), WireLength=len(payload),
                               WireSha256=hashlib.sha256(payload).hexdigest())
        for field in ('ProductionOutputReread', 'ProductionOutputTextReader'):
            row[field].update(OutputSha256=digest, ObservedEvents=events)
        rejected = dict(self.native, Classification='xml-exception-rejection', OutputSha256=digest,
                        ReachedEof=False, ObservedEventCount=0, ObservedEvents=[], SuccessfulReads=0,
                        Stage='read', ExceptionType='System.Xml.XmlException', Detail='native name rejection')
        row['NativeOutputReread'] = rejected
        row['NativeNameControls'] = [dict(Kind='element', Name=name, XmlConvertRejected=True,
            Writer=dict(Kind='element', LocalName=name, NamespaceUri='',
                        Classification='argument-exception-rejection',
                        ExceptionType='System.ArgumentException', Detail='native writer rejection'))]
        paths = row['DependencyPaths']
        for route, observation in paths.items():
            if route == 'NativeControls':
                continue
            observation['Root']['LocalName'] = name
            if not route.startswith('Linq'):
                observation['Root']['Name'] = name
        for observation in paths['NativeControls'].values():
            observation.update(Classification='rejected', ReaderEOF=False, Root=None,
                Stage='read-to-document-element',
                Exception=dict(Type='System.Xml.XmlException', Message='native name rejection', Line=1, Column=2))
        v.verify_optional(row, schema, events, 'modern-name', wire)
        row['NativeNameControls'][0]['XmlConvertRejected'] = False
        with self.assertRaisesRegex(ValueError, 'frozen name oracle'):
            v.verify_optional(row, schema, events, 'modern-name', wire)

    def test_root_and_ordered_member_identity(self):
        for field, key, wrong in (('RootMetadata', 'ObservedNamespaceUri', 'other'),
                                  ('RootMetadata', 'InputLocalName', 'other'),
                                  ('MetadataPaths', 'LocalName', 'other')):
            schema = 'name-event-roundtrip-metadata-v2'
            row = self.row(schema)
            target = row[field][0] if field == 'MetadataPaths' else row[field]
            target[key] = wrong
            with self.assertRaises(ValueError):
                self.check(row, schema)
        row = self.row(schema)
        row['MetadataPaths'] *= 2
        with self.assertRaises(ValueError):
            self.check(row, schema)

    def test_every_schema_requires_exactly_one_original_root(self):
        for schema in v.SCHEMAS:
            for events in ([], [dict(self.events[0], Depth=1), self.events[1]], self.events * 2):
                with self.subTest(schema=schema, events=events):
                    with self.assertRaisesRegex(ValueError, 'one original root'):
                        v.verify_optional(self.row(schema), schema, events, 'control')

    def test_member_observations_require_list_shape_and_exact_cardinality(self):
        for schema, field in (('name-event-roundtrip-metadata-v1', 'MetadataPaths'),
                              ('name-event-roundtrip-member-v1', 'MemberRoundtrip')):
            original = self.row(schema)[field]
            for observations in ([], original * 2, original[0]):
                with self.subTest(schema=schema, observations=observations):
                    row = self.row(schema)
                    row[field] = observations
                    with self.assertRaisesRegex(ValueError, 'ordered distinct eligible members'):
                        self.check(row, schema)

    def test_dependency_routes_and_root_shape_are_exact(self):
        schema = 'name-event-roundtrip-v4'
        for extra in (False, True):
            row = self.row(schema)
            if extra:
                row['DependencyPaths']['UnexpectedReader'] = copy.deepcopy(row['DependencyPaths']['ProductionReader'])
            else:
                del row['DependencyPaths']['ProductionTextReader']
            with self.assertRaisesRegex(ValueError, 'dependency routes'):
                self.check(row, schema)
        for key, wrong in (('Name', 'other'), ('LocalName', 'other'),
                           ('Prefix', 'p'), ('NamespaceUri', 'urn:other')):
            row = self.row(schema)
            row['DependencyPaths']['ProductionReader']['Root'][key] = wrong
            with self.subTest(key=key):
                with self.assertRaisesRegex(ValueError, 'root expanded/lexical identity'):
                    self.check(row, schema)
        for extra in (False, True):
            row = self.row(schema)
            root = row['DependencyPaths']['ProductionReader']['Root']
            if extra:
                root['Unexpected'] = ''
            else:
                del root['Prefix']
            with self.assertRaisesRegex(ValueError, 'root expanded/lexical identity'):
                self.check(row, schema)

    def test_constructor_rejection_is_not_postconstruction_failure(self):
        for member in (False, True):
            rejection = dict(self.scalar, Classification='argument-exception-rejection',
                Stage='construct-member' if member else 'construct-metadata', WireLength=None,
                WireSha256=None, WireReachedEof=False, ValueMatched=False,
                WireClassification='not-reached', DeserializeClassification='not-reached',
                ExceptionType='System.ArgumentException', Detail='constructor observation')
            v.scalar(rejection, member, 'control')
            for key, wrong in (('Stage', 'serialize'), ('WireLength', 10),
                               ('ExceptionType', 'System.ArgumentNullException'), ('ValueMatched', True)):
                with self.assertRaises(ValueError):
                    v.scalar(dict(rejection, **{key: wrong}), member, 'control')

    def test_native_rejection_remains_observational_and_partial(self):
        pi = dict(self.events[0], Kind='PI', Name='p', LocalName='p', Value='data')
        events = [pi, *self.events]
        wire = v.shipping_wire(events)
        digest = hashlib.sha256(wire).hexdigest()
        rejection = dict(self.native, Classification='xml-exception-rejection', ReachedEof=False,
                         OutputSha256=digest, ObservedEventCount=1, ObservedEvents=[pi],
                         SuccessfulReads=1, Stage='read', ExceptionType='System.Xml.XmlException',
                         Detail='native observation')
        v.production(rejection, events, digest, 'control', wire)
        v.production(dict(rejection, Stage='capture', SuccessfulReads=2), events, digest, 'control', wire)
        v.production(dict(rejection, Stage='create-reader', SuccessfulReads=0, ObservedEvents=[],
                          ObservedEventCount=0), events, digest, 'control', wire)
        for key, wrong in (('Stage', 'decode-utf8'), ('Classification', 'harness-error'),
                           ('ReachedEof', True), ('OutputSha256', 'b' * 64), ('ObservedEventCount', 2),
                           ('SuccessfulReads', 2), ('Stage', 'create-reader'), ('Stage', 'capture')):
            with self.assertRaises(ValueError):
                v.production(dict(rejection, **{key: wrong}), events, digest, 'control', wire)
        # Empty elements append both start/end events in one capture.
        with self.assertRaisesRegex(ValueError, 'split a capture'):
            v.production(dict(rejection, ObservedEvents=events[:2], ObservedEventCount=2,
                              SuccessfulReads=2), events, digest, 'control', wire)

    def test_dependency_route_root_eof_and_paired_classification(self):
        schema = 'name-event-roundtrip-v4'
        for key, wrong in (('ReaderEOF', False), ('Root', None), ('Classification', 'harness-error')):
            row = self.row(schema)
            row['DependencyPaths']['ProductionTextReader'][key] = wrong
            with self.assertRaises(ValueError):
                self.check(row, schema)
        schema = 'name-event-roundtrip-v3'
        row = self.row(schema)
        row['DependencyPaths']['LinqViaCandidateReader']['Root']['Name'] = 'root'
        with self.assertRaises(ValueError):
            self.check(row, schema)

    def test_stream_completion_counts_and_baseline_are_all_mandatory(self):
        schema = 'name-event-roundtrip-utf8-writer-v2'
        for key, wrong in (('Classification', 'partial'), ('Flushed', False), ('Completed', False),
                           ('BytesWritten', 6), ('CompletedWriteBytes', True), ('ActualLength', 8),
                           ('SourceEventCount', 1), ('WrittenEventCount', 1),
                           ('OutputSha256', 'b' * 64), ('ExactBytesEqual', False)):
            row = self.row(schema)
            row['StreamWriterRoundtrip'][key] = wrong
            with self.assertRaises(ValueError):
                self.check(row, schema)
        row = self.row(schema)
        row['Utf8WriterRoundtrip']['CandidateReachedEof'] = False
        with self.assertRaises(ValueError):
            self.check(row, schema)


if __name__ == '__main__':
    unittest.main()
