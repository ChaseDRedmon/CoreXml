"""Python-only controls, not producer execution evidence.

Set STX_NAMESPACE_COPY_ARCHIVE and STX_NAMESPACE_COPY_CORPUS for real-input tests.
Missing inputs are explicitly skipped, not claimed as passes.
"""
import base64
import copy
import importlib.util
import os
import re
from unittest import mock
from pathlib import Path
import tempfile
import unittest

spec = importlib.util.spec_from_file_location('namespace_oracle', Path(__file__).with_name('verify-namespace-copy.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)


class NamespaceOracleTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        archive = os.environ.get('STX_NAMESPACE_COPY_ARCHIVE')
        corpus = os.environ.get('STX_NAMESPACE_COPY_CORPUS')
        if not archive or not corpus:
            raise unittest.SkipTest('set STX_NAMESPACE_COPY_ARCHIVE and STX_NAMESPACE_COPY_CORPUS')
        cls.archive, cls.corpus = Path(archive), Path(corpus)
        if not cls.archive.is_file() or not cls.corpus.is_dir():
            raise unittest.SkipTest('configured archive/corpus unavailable')
        cls.sources = v.originals(cls.archive, cls.corpus)
        cls.routes = v.ROUTES
        cls.report = dict(Mode='namespace-copy', Schema='namespace-copy-v1',
                          CatalogSha256=v.CATALOG_HASH, Results=[])
        for key, raw in cls.sources.items():
            # Independently selected finite root slice, not output from the producer.
            start = re.search(rb'<(?:foo|a:foo|xml:foo|x)(?=[\s/>])', raw)
            wire = raw[start.start():].rstrip(b'\r\n')
            events = v.root_events(raw, document_type=v.DOCTYPES.get(key), named=True)
            cls.report['Results'].append(dict(Id=key, InputSha256=v.hashlib.sha256(raw).hexdigest(),
                Routes=[dict(Route=r, OutputBase64=base64.b64encode(wire).decode(), Matched=True,
                             SourceEvents=events, OutputEvents=events) for r in cls.routes]))

    def test_all_originals_and_three_routes(self):
        v.verify(self.report, self.sources)

    def test_mutations_despite_matched_true(self):
        mutations = [
            lambda b: b.replace(b' a:attr="1"', b''),
            lambda b: b.replace(b'a:attr="1"', b'a:attr="2"'),
            lambda b: b.replace(b'xmlns:a=', b'xmlns:b='),
            lambda b: b.replace(b'http://example.org/namespace', b'http://example.org/wrong'),
            lambda b: b'\n' + b,
            lambda b: b + b'\n',
            lambda b: b + b'<extra/>',
            lambda b: b'<!--extra-->' + b,
        ]
        for index in range(3):
            for mutate in mutations:
                report = copy.deepcopy(self.report)
                route = report['Results'][0]['Routes'][index]
                route['OutputBase64'] = base64.b64encode(mutate(base64.b64decode(route['OutputBase64']))).decode()
                with self.subTest(route=index, mutation=mutate), self.assertRaises((ValueError, v.expat.ExpatError)):
                    v.verify(report, self.sources)

    def test_scopes_text_and_end(self):
        for number in (1, 2, 3):
            report = copy.deepcopy(self.report)
            route = report['Results'][number]['Routes'][0]
            raw = base64.b64decode(route['OutputBase64'])
            for changed in (raw.replace(b'\n ', b'\n'), raw.replace(b'</', b'</wrong', 1),
                            raw.replace(b'xmlns=""', b'xmlns="urn:wrong"').replace(b'other-namespace', b'wrong')):
                if changed == raw:
                    continue
                route['OutputBase64'] = base64.b64encode(changed).decode()
                with self.assertRaises((ValueError, v.expat.ExpatError)):
                    v.verify(report, self.sources)

    def test_private_original_drift(self):
        # Retain private evidence; never write or clean immutable corpus/archive.
        root = Path(tempfile.mkdtemp(prefix='stx-namespace-oracle-drift-'))
        print('Retained private drift copy:', root)
        for number in v.PINS:
            path = root / v.relative(number)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(self.sources[v.identity(number)])
        v.originals(self.archive, root)
        path = root / v.relative('020')
        path.write_bytes(path.read_bytes() + b' ')
        with self.assertRaisesRegex(ValueError, 'original drift'):
            v.originals(self.archive, root)

    def test_stream_and_token_reports(self):
        report = copy.deepcopy(self.report)
        kinds = dict(element='StartElement', end='EndElement', text='Text', attribute='Attribute')
        for row in report['Results']:
            for route in row['Routes']:
                wire = base64.b64decode(route['OutputBase64'])
                events = route['OutputEvents']
                tokens = [dict(Kind='NamespaceDeclaration' if e['Namespace'] == 'http://www.w3.org/2000/xmlns/'
                               else kinds[e['Kind']], Name=e['Name'], Value=e['Value'], NamespaceUri=e['Namespace'],
                               HasExpandedName=None if e['Kind'] == 'text' else True) for e in events]
                token = dict(Matched=True, Detail='control', EOF=True, Tokens=tokens,
                             BytesProcessed=len(wire), CompletedReadBytes=len(wire), HasUtf8Preamble=False)
                route['StreamOutput'] = dict(OutputBase64=route['OutputBase64'], Matched=True, Detail='control',
                    OutputEvents=events, BytesWritten=len(wire), CompletedWriteBytes=len(wire),
                    DestinationLength=len(wire), TokenReread=token, SyncTokenReread=copy.deepcopy(token))
        v.verify(report, self.sources, True, True)
        for field, wrong in (('EOF', False), ('Tokens', []), ('HasUtf8Preamble', True),
                              ('BytesProcessed', 0), ('CompletedReadBytes', True), ('Matched', False)):
            changed = copy.deepcopy(report)
            changed['Results'][0]['Routes'][0]['StreamOutput']['SyncTokenReread'][field] = wrong
            with self.subTest(field=field), self.assertRaises(ValueError):
                v.verify(changed, self.sources, True, True)
        for field, wrong in (('BytesWritten', 0), ('CompletedWriteBytes', True),
                              ('DestinationLength', 4097), ('OutputEvents', []), ('Matched', False)):
            changed = copy.deepcopy(report)
            changed['Results'][0]['Routes'][0]['StreamOutput'][field] = wrong
            with self.subTest(field=field), self.assertRaises(ValueError):
                v.verify(changed, self.sources, True, True)
        with self.assertRaisesRegex(ValueError, 'requested sync'):
            v.verify(report, self.sources, True, False)

    def test_optional_stream_records_required_and_legacy_omission(self):
        with self.assertRaisesRegex(ValueError, 'requested stream'):
            v.verify(self.report, self.sources, stream_output=True)
        report = copy.deepcopy(self.report)
        report['Results'][0]['Routes'][0]['StreamOutput'] = None
        with self.assertRaisesRegex(ValueError, 'requested stream'):
            v.verify(report, self.sources)

    def test_report_events_cannot_replace_independent_oracle(self):
        report = copy.deepcopy(self.report)
        report['Results'][0]['Routes'][0]['SourceEvents'] = []
        with self.assertRaisesRegex(ValueError, 'named events'):
            v.verify(report, self.sources)

    def test_route_names_are_pinned(self):
        self.assertEqual(v.ROUTES, ('stream', 'nonseekable-short-read', 'text-reader-strict-utf8'))
        for name in ('synthetic-one', 'STREAM', 'text-reader'):
            report = copy.deepcopy(self.report)
            report['Results'][0]['Routes'][0]['Route'] = name
            with self.assertRaisesRegex(ValueError, 'routes'):
                v.verify(report, self.sources)

    def test_base64_bound_before_decode(self):
        report = copy.deepcopy(self.report)
        report['Results'][0]['Routes'][0]['OutputBase64'] = 'A' * 1400001
        with mock.patch.object(v.base64, 'b64decode') as decode:
            with self.assertRaisesRegex(ValueError, 'base64 size/type'):
                v.verify(report, self.sources)
            decode.assert_not_called()

    def test_report_identity_controls(self):
        for field, value in [('Mode', 'wrong'), ('Results', self.report['Results'][:-1])]:
            report = copy.deepcopy(self.report)
            report[field] = value
            with self.assertRaises(ValueError):
                v.verify(report, self.sources)
        report = copy.deepcopy(self.report)
        report['Results'][0]['InputSha256'] = '0' * 64
        with self.assertRaises(ValueError):
            v.verify(report, self.sources)


class ReportBoundaryTests(unittest.TestCase):
    def test_bounded_read_before_json(self):
        stream = mock.MagicMock()
        stream.__enter__.return_value = stream
        stream.read.return_value = b'x' * 33
        path = mock.Mock()
        path.open.return_value = stream
        with mock.patch.object(v, 'REPORT_LIMIT', 32), mock.patch.object(v.json, 'loads') as loads:
            with self.assertRaisesRegex(ValueError, 'report size limit'):
                v.read_report(path)
            stream.read.assert_called_once_with(33)
            loads.assert_not_called()

    def test_cli_requires_explicit_inputs(self):
        for options in ([], ['--archive', 'archive.zip'], ['--corpus', 'corpus']):
            with mock.patch.object(v.sys, 'argv', ['verifier', 'report.json', *options]), \
                    mock.patch('sys.stderr'), self.assertRaises(SystemExit) as error:
                v.main()
            self.assertEqual(error.exception.code, 2)

    def test_optional_flag_refusals_before_input(self):
        for flags in (['--sync-token-reread'], ['--stream-output', '--stream-output'],
                      ['--sync-token-reread', '--stream-output'],
                      ['--stream-output', '--sync-token-reread', '--sync-token-reread']):
            with mock.patch.object(v.sys, 'argv', ['verifier', 'report.json', '--archive', 'archive.zip',
                                                 '--corpus', 'corpus', *flags]), \
                    mock.patch.object(v, 'read_report') as read, mock.patch('sys.stderr'), \
                    self.assertRaises(SystemExit) as error:
                v.main()
            self.assertEqual(error.exception.code, 2)
            read.assert_not_called()

    def test_report_read(self):
        path = mock.Mock()
        stream = mock.MagicMock()
        stream.__enter__.return_value.read.return_value = b'{"Mode":"namespace-copy"}'
        path.open.return_value = stream
        self.assertEqual(v.read_report(path), {'Mode': 'namespace-copy'})


if __name__ == '__main__':
    unittest.main()
