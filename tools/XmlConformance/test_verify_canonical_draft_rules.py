"""Finite draft projections and report plumbing; mocked pins are not authentication."""
import base64
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location('draft_rules', Path(__file__).with_name('verify-canonical-draft-rules.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)

P29_WIRE = (b"<!DOCTYPE animal [\n<!NOTATION animal_class SYSTEM 'ibm29v01.txt'>\n]>\n"
    b'<?sound "This is a PI" ?><animal>&#10;   <cat>This is a small cat</cat>&#10;   '
    b'<tiger color="white">This is a white tiger in Mirage!!</tiger>&#10;   '
    b'<cat></cat>&#10;   <leopard>&#10;      <small></small>&#10;      '
    b'<big></big>&#10;   </leopard>&#10;</animal>')
SA02_WIRE = (b"<!DOCTYPE attributes [\n<!NOTATION bar SYSTEM '/dev/tty'>\n"
    b"<!NOTATION foo PUBLIC '-//public id//foo' '/dev/null'>\n"
    b"<!NOTATION nonce SYSTEM '/dev/null'>\n]>\n"
    b'<attributes cdata="nothing happens to this one!" entities="unparsed-1 unparsed-2" '
    b'entity="unparsed-1" id="internal42" idref="internal42" '
    b'idrefs="internal42 internal42 internal42" nmtoken="this-gets-normalized" '
    b'nmtokens="this also gets normalized" notation="nonce" token="a"></attributes>')


class DraftRuleTests(unittest.TestCase):
    def test_independent_literals_not_historical_output_rewrites(self):
        self.assertEqual(v.rule_expected(v.P29, 'file:///fixture/input.xml'), P29_WIRE)
        self.assertEqual(v.rule_expected('sa02', 'file:///fixture/input.xml'), SA02_WIRE)
        for case, wire in ((v.P29, P29_WIRE), ('sa02', SA02_WIRE)):
            pins = v.PINS[case]
            self.assertNotEqual(v.identity(wire), dict(Length=pins[2], Sha256=pins[3]))
        relative = SA02_WIRE.replace(b"'/dev/tty'", b"'tty'").replace(b"'/dev/null'", b"'null'")
        self.assertEqual(v.rule_expected('sa02', 'file:///dev/input.xml'), relative)
        for uri in ('https://example.invalid/input.xml', 'file:///fixture/a%20b.xml', 'file:///a/../input.xml'):
            with self.subTest(uri=uri), self.assertRaises(RuntimeError):
                v.rule_expected('sa02', uri)

    def test_first_difference_and_length_boundaries(self):
        for left, right, offset in ((b'', b'', None), (b'a', b'a', None), (b'ab', b'ac', 1),
                                    (b'a', b'ab', 1), (b'ab', b'a', 1), (b'', b'a', 0)):
            self.assertEqual(v.difference(left, right), offset)

    def observe(self, payload=P29_WIRE, capture=True, mutate=None, mutate_capture=None):
        # All archive/authentication boundaries below are mocks. This checks report
        # wiring only, never authenticates an archive or executes a corpus/parser.
        real_identity = v.identity
        originals = [dict(Id=case, InputMember='xmlconf/' + case + '.xml',
                          ExpectedMember='xmlconf/out/' + case + '.xml', Attributes={'ID': case})
                     for case in v.PINS]
        bytes_by_member = {'xmlconf/xmlconf.xml': b'manifest', v.SOURCE: b'draft source'}
        identities = {b'draft source': v.SOURCE_PIN}
        for original in originals:
            case = original['Id']
            pins = v.PINS[case]
            source, golden = ('input:' + case).encode(), ('historical:' + case).encode()
            bytes_by_member[original['InputMember']] = source
            bytes_by_member[original['ExpectedMember']] = golden
            identities[source] = dict(Length=pins[0], Sha256=pins[1])
            identities[golden] = dict(Length=pins[2], Sha256=pins[3])
        original = originals[0]
        result = dict(Id=v.P29, Attribute='OUTPUT', Input=identities[bytes_by_member[original['InputMember']]],
            Expected=identities[bytes_by_member[original['ExpectedMember']]],
            InputPath='/fixture/' + v.P29 + '.xml', ExpectedPath='/fixture/out/' + v.P29 + '.xml',
            Attributes=original['Attributes'], Status='mismatch', Detail='historical mismatch',
            Actual=real_identity(payload), FirstDifferingByte=0)
        report = dict(Profile=v.corpus['PROFILE'], FileLimit=4194304, TotalLimit=v.corpus['LIMIT'],
                      Manifest='/fixture/xmlconf.xml', ManifestIdentity=real_identity(b'manifest'), Results=[result])
        if mutate:
            mutate(report)
        report_bytes = json.dumps(report).encode()
        captured = dict(ComparisonReport=real_identity(report_bytes), Results=[dict(Id=v.P29,
                        Attribute='OUTPUT', OutputBase64=base64.b64encode(payload).decode())])
        if mutate_capture:
            mutate_capture(captured)
        archive = mock.MagicMock()
        archive.__enter__.return_value = archive
        archive.infolist.return_value = [None] * 3697
        archive.read.side_effect = bytes_by_member.__getitem__
        def identity(raw):
            return identities.get(raw, real_identity(raw))
        def read(path):
            return {'archive.zip': b'mocked archive', 'report.json': report_bytes,
                    'actual.json': json.dumps(captured).encode()}[path.name]
        with tempfile.TemporaryDirectory(prefix='stx-draft-report-') as root:
            output = Path(root) / 'observation.json'
            argv = ['verifier', '--archive', 'archive.zip', '--report', 'report.json', '--output', str(output)]
            if capture:
                argv += ['--actual-bytes', 'actual.json']
            with mock.patch('sys.argv', argv), mock.patch.object(v, 'read', side_effect=read), \
                    mock.patch.object(v, 'identity', side_effect=identity), \
                    mock.patch.object(v.zipfile, 'ZipFile', return_value=archive), \
                    mock.patch.dict(v.corpus, digest=lambda raw: v.corpus['ARCHIVE'], catalog=lambda archive: originals):
                exit_code = v.main()
            return exit_code, json.loads(output.read_bytes())

    def test_actual_draft_match_preserves_historical_mismatch(self):
        code, report = self.observe()
        self.assertEqual(code, 1)  # sa02 remains missing; one match is not closure.
        first, second = report['Results']
        self.assertEqual((first['HistoricalStatus'], first['RuleStatus']), ('mismatch', 'match'))
        self.assertEqual(first['RuleExpected'], v.identity(P29_WIRE))
        self.assertEqual(base64.b64decode(first['RuleExpectedBase64']), P29_WIRE)
        self.assertIsNone(first['RuleFirstDifferingByte'])
        self.assertEqual(second['RuleStatus'], 'missing-evidence')
        self.assertIsNotNone(report['ActualBytesReport'])
        self.assertIn('not W3C C14N', report['Scope'])

    def test_hashes_alone_are_missing_evidence_and_actual_difference_is_retained(self):
        _, report = self.observe(capture=False)
        self.assertEqual(report['Results'][0]['RuleStatus'], 'missing-evidence')
        self.assertIsNone(report['ActualBytesReport'])
        _, report = self.observe(payload=P29_WIRE + b'\n')
        self.assertEqual(report['Results'][0]['RuleStatus'], 'mismatch')
        self.assertEqual(report['Results'][0]['RuleFirstDifferingByte'], len(P29_WIRE))

    def test_capture_is_bound_to_report_selection_and_actual_identity(self):
        for mutate in (
                lambda capture: capture.update(ComparisonReport=v.identity(b'other report')),
                lambda capture: capture['Results'][0].update(Id='sa02'),
                lambda capture: capture['Results'][0].update(OutputBase64=base64.b64encode(b'other bytes').decode())):
            with self.subTest(mutate=mutate), self.assertRaises(RuntimeError):
                self.observe(mutate_capture=mutate)

    def test_historical_pass_cannot_be_fabricated_from_draft_bytes(self):
        def mutate(report):
            report['Results'][0].update(Status='pass', FirstDifferingByte=None)
        with self.assertRaisesRegex(RuntimeError, 'forged pass'):
            self.observe(mutate=mutate)


if __name__ == '__main__':
    unittest.main()
