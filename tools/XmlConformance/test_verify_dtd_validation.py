"""Source-only report-oracle mutation checks; no SDK or subject parser."""
import base64
import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('dtd', Path(__file__).with_name('verify-dtd-validation.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)

SA01 = (b'<root><child>&#10;    The whitespace around this element would be'
        b'&#10;    invalid as standalone were the DTD external.&#10;    </child></root>')

SA091 = (b"<!DOCTYPE doc [\n<!NOTATION n SYSTEM 'http://www.w3.org/'>\n"
         b"<!ENTITY e SYSTEM 'http://www.w3.org/' NDATA n>\n]>\n<doc a=\"e\"></doc>")

P54 = (
         b"<!DOCTYPE root [\n"
         b"<!NOTATION UTF-8 SYSTEM 'UTF-8'>\n"
         b"<!NOTATION gif SYSTEM 'gif'>\n"
         b"<!ENTITY IBMlogo SYSTEM 'IBMlogo.gif' NDATA gif>\n"
         b"<!ENTITY xmltech SYSTEM 'xmltech.gif' NDATA gif>\n"
         b"]>\n"
         b"<root>&#10;  <a aattr1=\"a1\"> Element type a </a>&#10;  <b battr1=\"anyvalue\" battr2=\"good\" battr3=\"b1\"> Element type b </b>&#10;  <c c_reference=\"b1\"> Element type c </c>&#10;  <d d_reference=\"a1 b1\"> Element type d </d>&#10;  <e eattr1=\"xmltech\"> Element type e </e>&#10;  <f fattr1=\"xmltech IBMlogo\"> Element type f </f>&#10;  <g gattr1=\"xml4j3_0_0_EA3\"> Element type g </g>&#10;  <h hattr1=\"xml4j3_0_0_EA3 Xerces-J_1_0_1\"> Element type h </h>&#10;  <i iattr1=\"UTF-8\"> Element type i </i>&#10;  <j jattr1=\"anyvalue\" jattr2=\"good\" jattr3=\"fixed\"> Element type j </j>&#10;</root>"
)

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
                row('id08', 'invalid'), row('id09', 'invalid'),
                row('ibm-invalid-P56-ibm56i01.xml', 'invalid'),
                row('ibm-invalid-P56-ibm56i02.xml', 'invalid'),
                row('ibm-valid-P56-ibm56v04.xml'), row('sa01'), row('valid-sa-091'), row('ibm-valid-P54-ibm54v01.xml')]
        for r in (rows[1], rows[3], rows[4], rows[5], rows[6]):
            identity = r['Id']
            target, replacement, _ = v.REPAIRS[identity]
            r['Controls'] = dict(Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
                                 RepairedSha256=self.hashes[identity], Syntax=row(identity, syntax=True), Repaired=row(identity))
        rows[2]['Requests'] = [dict(Uri='https://dtd-fixture-2.invalid/xmlconf/xmltest/valid/ext-sa/001.ent',
                                   Status='served-authenticated-bytes', Bytes=6, Sha256=v.PINS[3][3])]
        for r, literal in ((rows[0], b'<doc a="v"></doc>'), (rows[2], b'<doc>Data&#10;</doc>'), (rows[8], SA01), (rows[9], SA091), (rows[10], P54)):
            r['ThirdForm'] = dict(Classification='actual-third-form-utf8', Detail='Bounded finite subset only; not compared to OUTPUT3.',
                                  Utf8Base64=base64.b64encode(literal).decode(), Sha256=v.digest(literal), Bytes=len(literal))
        self.report = dict(Mode='finite-pinned-dtd-validation', Stage='complete', Failure=None,
                           FailureClassification=None, Authenticated=True, ArchiveSha256=v.ARCHIVE_HASH,
                           Authentication=[], Results=rows)

    def verify(self, report):
        v.validate_report(report, [], self.hashes)

    def test_positive_report(self):
        self.verify(self.report)

    def test_sa01_form_confusion(self):
        original_output = SA01.replace(b'<root>', b'<root>&#10;    ').replace(b'</root>', b'&#10;</root>')
        self.assertEqual(v.digest(original_output), '2dcda68d49c95653c74161aa6f51a71e1a24f63b99dfd8aef18665e369607bb4')
        for wire in (original_output, SA01.replace(b'&#10;    ', b''), SA01.replace(b'</root>', b'&#10;</root>'), SA01.replace(b'&#10;', b'\n')):
            report = copy.deepcopy(self.report)
            report['Results'][8]['ThirdForm'].update(Utf8Base64=base64.b64encode(wire).decode(), Sha256=v.digest(wire), Bytes=len(wire))
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_sa091_form_confusion(self):
        notation = b"<!NOTATION n SYSTEM 'http://www.w3.org/'>\n"
        entity = b"<!ENTITY e SYSTEM 'http://www.w3.org/' NDATA n>\n"
        original_output = SA091.replace(entity, b'')
        self.assertEqual(v.digest(original_output),
                         'ee16ad8c52f9962cba4e388546d63de7c45c6e79f12aa322b1597544822cb5a9')
        for wire in (original_output, SA091.replace(notation, b''),
                     SA091.replace(notation + entity, entity + notation),
                     SA091.replace(entity, entity.replace(b'http://www.w3.org/', b'http://example.invalid/')),
                     SA091.replace(entity, entity.replace(b'NDATA n', b'NDATA other')),
                     SA091.replace(notation, notation.replace(b'http://www.w3.org/', b'http://example.invalid/')),
                     SA091.replace(b' a="e"', b'')):
            with self.subTest(wire=wire):
                report = copy.deepcopy(self.report)
                report['Results'][9]['ThirdForm'].update(
                    Utf8Base64=base64.b64encode(wire).decode(), Sha256=v.digest(wire), Bytes=len(wire))
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_sa091_falsifications(self):
        mutations = [
            lambda r: r['Results'].pop(),
            lambda r: r['Results'].reverse(),
            lambda r: r['Results'][9].update(Eof=False),
            lambda r: r['Results'][9].update(ValidityErrors=1),
            lambda r: r['Results'][9].update(Controls={}),
            lambda r: r['Results'][9]['Requests'].append(dict(
                Uri='http://www.w3.org/', Status='served-authenticated-bytes')),
            lambda r: r['Results'][9]['ThirdForm'].update(Sha256='0' * 64),
            lambda r: r['Results'][9]['ThirdForm'].update(Bytes=len(SA091) + 1),
        ]
        for number, mutate in enumerate(mutations):
            with self.subTest(mutation=number):
                report = copy.deepcopy(self.report)
                mutate(report)
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_p54_form_confusion(self):
        utf8 = b"<!NOTATION UTF-8 SYSTEM 'UTF-8'>\n"
        gif = b"<!NOTATION gif SYSTEM 'gif'>\n"
        ibm = b"<!ENTITY IBMlogo SYSTEM 'IBMlogo.gif' NDATA gif>\n"
        xmltech = b"<!ENTITY xmltech SYSTEM 'xmltech.gif' NDATA gif>\n"
        historical = P54.replace(ibm, b'').replace(xmltech, b'')
        self.assertEqual(v.digest(historical),
                         '1ebe45f5fb5036e72f31ae46d67ca23b4d60c2a4de6b2bfad2b1a8354584a004')
        wires = [
            historical,
            P54.replace(utf8 + gif, gif + utf8),
            P54.replace(ibm + xmltech, xmltech + ibm),
            P54.replace(ibm, b''), P54.replace(xmltech, b''),
            P54.replace(gif, b''), P54.replace(utf8, b''),
            P54.replace(b' NDATA gif', b''),
            P54.replace(b' NDATA gif', b' NDATA UTF-8'),
            P54.replace(b"'IBMlogo.gif'", b"'other.gif'"),
            P54.replace(b'IBMlogo', b'other'),
            P54.replace(b'xmltech', b'other'),
            P54.replace(b'&#10;  ', b''),
            P54.replace(b'&#10;', b'\n'),
            P54.replace(b' Element type a ', b'Element type a'),
            P54.replace(b'</root>', b'&#10;</root>'),
            P54.replace(b'</a>', b''),
        ]
        # Alter every source attribute, including IDs, references and ENTITY(S).
        for value in (b'a1', b'b1', b'anyvalue', b'good', b'a1 b1',
                      b'xmltech', b'xmltech IBMlogo', b'xml4j3_0_0_EA3',
                      b'xml4j3_0_0_EA3 Xerces-J_1_0_1', b'UTF-8', b'fixed'):
            wires.append(P54.replace(b'="' + value + b'"', b'="changed"'))
        for wire in wires:
            with self.subTest(wire=wire):
                report = copy.deepcopy(self.report)
                # Recompute metadata: byte equality must still reject the lie.
                report['Results'][10]['ThirdForm'].update(
                    Utf8Base64=base64.b64encode(wire).decode(),
                    Sha256=v.digest(wire), Bytes=len(wire))
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_p54_falsifications(self):
        mutations = [
            lambda r: r['Results'].pop(),
            lambda r: r['Results'][10].update(Eof=False),
            lambda r: r['Results'][10].update(ValidityErrors=1),
            lambda r: r['Results'][10]['Diagnostics'].append(dict(Severity='Warning')),
            lambda r: r['Results'][10].update(Controls={}),
            lambda r: r['Results'][10]['Requests'].append(dict(Uri='xmltech.gif')),
            lambda r: r['Results'][10].update(ThirdForm=copy.deepcopy(EXCLUDED)),
            lambda r: r['Results'][10]['ThirdForm'].update(Sha256='0' * 64),
            lambda r: r['Results'][10]['ThirdForm'].update(Bytes=len(P54) + 1),
            lambda r: r['Results'][7].update(ThirdForm=copy.deepcopy(r['Results'][10]['ThirdForm'])),
        ]
        for number, mutate in enumerate(mutations):
            with self.subTest(mutation=number):
                report = copy.deepcopy(self.report)
                mutate(report)
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_ibm_falsifications(self):
        mutations = [
            # Original validity cannot be substituted for a derived repair (or vice versa).
            lambda r: r['Results'][7].update(Controls=copy.deepcopy(r['Results'][6]['Controls'])),
            lambda r: r['Results'][6]['Controls'].update(Repaired=copy.deepcopy(r['Results'][7])),
            lambda r: r['Results'][7].update(**copy.deepcopy(r['Results'][6]['Controls']['Repaired'])),
            lambda r: r['Results'][5].update(Controls=copy.deepcopy(r['Results'][6]['Controls'])),
            lambda r: r['Results'][6].update(Controls=copy.deepcopy(r['Results'][5]['Controls'])),
        ]
        for index in (5, 6, 7):
            mutations.extend([
                lambda r, i=index: r['Results'][i].update(Expected='valid' if i < 7 else 'invalid'),
                lambda r, i=index: r['Results'][i].update(Status='fail'),
                lambda r, i=index: r['Results'][i].update(Eof=False),
                lambda r, i=index: r['Results'][i]['Requests'].append(dict(Status='served-authenticated-bytes')),
                lambda r, i=index: r['Results'][i].update(ThirdForm=copy.deepcopy(r['Results'][0]['ThirdForm'])),
            ])
        mutations.extend([
            lambda r: r['Results'][7].update(ValidityErrors=1),
            lambda r: r['Results'][7]['Diagnostics'].append(dict(Severity='Error')),
        ])
        for number, mutate in enumerate(mutations):
            with self.subTest(mutation=number):
                report = copy.deepcopy(self.report)
                mutate(report)
                with self.assertRaises((RuntimeError, KeyError, TypeError)):
                    self.verify(report)

    def test_mutations(self):
        mutations = [
            lambda r: r['Results'].append(copy.deepcopy(r['Results'][3])),
            lambda r: r['Results'][3]['Controls'].update(RepairedSha256=self.hashes['id09']),
            lambda r: r['Results'][3].update(Controls=copy.deepcopy(r['Results'][4]['Controls'])),
        ]
        for index in (1, 3, 4, 5, 6):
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
