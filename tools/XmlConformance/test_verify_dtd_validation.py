"""Source-only report-oracle mutation checks; no SDK or subject parser."""
import base64
import copy
import importlib.util
import json
import re
import zipfile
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
                row('ibm-valid-P56-ibm56v04.xml'), row('sa01'), row('valid-sa-091'), row('ibm-valid-P54-ibm54v01.xml'), row('valid-not-sa-007'), row('valid-not-sa-005'),
                row('ibm-invalid-P32-ibm32i01.xml', 'invalid'),
                row('ibm-invalid-P32-ibm32i03.xml', 'invalid'),
                row('ibm-invalid-P32-ibm32i04.xml', 'invalid')]
        rows[15]['ValidityErrors'] = 3
        rows[15]['Diagnostics'] *= 3
        for r in (rows[1], rows[3], rows[4], rows[5], rows[6], rows[13], rows[14], rows[15]):
            identity = r['Id']
            target, replacement, _ = v.REPAIRS[identity]
            r['Controls'] = dict(Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
                                 RepairedSha256=self.hashes[identity], Syntax=row(identity, syntax=True), Repaired=row(identity))
        rows[2]['Requests'] = [dict(Uri='https://dtd-fixture-2.invalid/xmlconf/xmltest/valid/ext-sa/001.ent',
                                   Status='served-authenticated-bytes', Bytes=6, Sha256=v.PINS[3][3])]
        for ordinal, dependencies in ((11, (
                ('007.ent', 56, 'cf4639ae052de30278cf41f5f15f6e4f1b8f73fec3934061ddeda1ce66bdf851'),)),
                (12, (
                ('005-1.ent', 61, '40fdf576937b66e503d956146747fcac69fc7f50e23ed4af7a3a4169ae908113'),
                ('005-2.ent', 30, 'ed6b0fb3986c93740daaffb2d8a85bb8dfca17b644869d1823991dbcfaf0384b')))):
            rows[ordinal]['DefaultAttribute'] = dict(Name='a1', Value='v1', IsDefault=True)
            rows[ordinal]['Requests'] = [
                dict(Uri=f'https://dtd-fixture-{ordinal}.invalid/xmlconf/xmltest/valid/not-sa/{name}',
                     Status='served-authenticated-bytes', Bytes=length, Sha256=sha)
                for name, length, sha in dependencies]
        for r, literal in ((rows[11], b'<doc a1="v1"></doc>'), (rows[12], b'<doc a1="v1"></doc>'), (rows[0], b'<doc a="v"></doc>'), (rows[2], b'<doc>Data&#10;</doc>'), (rows[8], SA01), (rows[9], SA091), (rows[10], P54)):
            r['ThirdForm'] = dict(Classification='actual-third-form-utf8', Detail='Bounded finite subset only; not compared to OUTPUT3.',
                                  Utf8Base64=base64.b64encode(literal).decode(), Sha256=v.digest(literal), Bytes=len(literal))
        for ordinal, number, length, sha in (
                (13, '01', 45, '64e55647c7ac58ac8a735caa4ccc2eac9f797de71aacfddd33577dbb864d1ce1'),
                (14, '03', 40, '81b43cb8c44ebec3f9a869bdeea2ba26120008837e1c3536e9ecc5818be7cbd9'),
                (15, '04', 83, 'cbe06e79bc8723d5d24fbbb6544b509c6e5191506babae0d31981a759d051654')):
            r = rows[ordinal]
            for witness in (r, r['Controls']['Syntax'], r['Controls']['Repaired']):
                witness['Requests'] = [dict(
                    Uri=f'https://dtd-fixture-{ordinal}.invalid/xmlconf/ibm/invalid/P32/ibm32i{number}.dtd',
                    Status='served-authenticated-bytes', Bytes=length, Sha256=sha)]
        r = row(v.P49_ID, 'invalid')
        target, replacement, sha = v.REPAIRS[v.P49_ID]
        r['Controls'] = dict(
            Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
            RepairedMember=v.P49_MEMBER, RepairedSha256=sha,
            Syntax=row(v.P49_ID, syntax=True), Repaired=row(v.P49_ID))
        for witness in (r, r['Controls']['Syntax'], r['Controls']['Repaired']):
            repaired = witness is r['Controls']['Repaired']
            witness['Requests'] = [dict(
                Uri=f'https://dtd-fixture-16.invalid/{v.P49_MEMBER}', Bytes=241,
                Sha256=sha if repaired else v.P49_DTD_SHA256,
                Status='served-derived-repair-bytes' if repaired else 'served-authenticated-bytes')]
        rows.append(r)
        r = row('id05', 'invalid')
        r['Controls'] = dict(
            Repair='Only #FIXED "x23" -> #IMPLIED; derived bytes, not a corpus member',
            RepairedSha256=self.hashes['id05'], Syntax=row('id05', syntax=True), Repaired=row('id05'))
        for witness in (r, r['Controls']['Syntax'], r['Controls']['Repaired']):
            witness['Rule'] = ('XML 1.0 Fifth Edition section 3.3.1, VC: ID Attribute Default '
                               '(https://www.w3.org/TR/2008/REC-xml-20081126/#id-default)')
        rows.append(r)
        r = row('id04', 'invalid')
        id_error = dict(Severity='Error', Message='An ID attribute must have default #IMPLIED or #REQUIRED.', Line=3, Position=9)
        root_error = dict(Severity='Error', Message="The 'root' element is not declared.", Line=11, Position=2)
        r.update(ValidityErrors=2, Diagnostics=[id_error, root_error], Rule=v.ID04_RULE)
        r['CompoundControls'] = {}
        for name, (length, sha) in v.ID04_PINS.items():
            observation = row('id04', 'invalid' if name in ('DefaultOnly', 'RootOnly') else 'valid', name == 'Syntax')
            observation['Rule'] = v.ID04_RULE
            if name in ('DefaultOnly', 'RootOnly'):
                observation['Diagnostics'] = [dict(root_error) if name == 'DefaultOnly' else dict(id_error, Line=4)]
            r['CompoundControls'][name] = dict(Sha256=sha, Bytes=length, Observation=observation)
        rows.append(r)
        r = row(v.P60_ID, 'invalid')
        target, replacement, sha = v.REPAIRS[v.P60_ID]
        r['Controls'] = dict(
            Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
            RepairedSha256=sha, Syntax=row(v.P60_ID, syntax=True), Repaired=row(v.P60_ID))
        r['OmittedControl'] = dict(Bytes=v.P60_OMITTED[0], Sha256=v.P60_OMITTED[1],
                                   Observation=row(v.P60_ID))
        for witness, value, default in ((r, 'JavaBeans', False),
                (r['Controls']['Syntax'], 'JavaBeans', False),
                (r['Controls']['Repaired'], 'Introduction', False),
                (r['OmittedControl']['Observation'], 'Introduction', True)):
            witness.update(Rule=v.P60_RULE,
                           DefaultAttribute=dict(Name='chapter', Value=value, IsDefault=default))
        rows.append(r)
        for identity in v.P58_IDS:
            r = row(identity, 'invalid')
            target, replacement, sha = v.REPAIRS[identity]
            r['Controls'] = dict(
                Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
                RepairedSha256=sha, Syntax=row(identity, syntax=True), Repaired=row(identity))
            if identity == v.P58_IDS[1]:
                r['Diagnostics'] = [dict(Severity='Error', Message=f"Notation '{name}' is not declared.",
                                         Line=9, Position=43) for name in ('raw', 'ascii')]
                r['ValidityErrors'] = 2
            for witness in (r, r['Controls']['Syntax'], r['Controls']['Repaired']):
                witness['Rule'] = v.P58_RULE
            rows.append(r)
        for ordinal, name, value, default in (
                (13, 'color', 'yellow', True),
                (14, 'class', 'NMTOKEN_with_leading_and_trailing_space', False)):
            rows[ordinal]['DefaultAttribute'] = dict(Name=name, Value=value, IsDefault=default)
            rows[ordinal]['Controls']['Repaired']['DefaultAttribute'] = dict(Name=name, Value=value, IsDefault=False)
        # Synthetic reports exercise the oracle only; these are not native observations.
        for identity, errors in zip((p[0] for p in v.NEW_PINS), (0, 0, 1, 1, 0, 0, 1, 1, 0, 1)):
            r = row(identity, 'invalid' if errors else 'valid')
            if identity in v.REPAIRS:
                target, replacement, sha = v.REPAIRS[identity]
                r['Controls'] = dict(
                    Repair=f'Only {target.decode()} -> {replacement.decode()}; derived bytes, not a corpus member',
                    RepairedSha256=sha, Syntax=row(identity, syntax=True), Repaired=row(identity))
            if identity in ('rmt-e2e-9a', 'rmt-e2e-9b'):
                r['DefaultAttribute'] = dict(Name='bar', Value='declared', IsDefault=False)
                if r['Controls']:
                    r['Controls']['Repaired']['DefaultAttribute'] = copy.deepcopy(r['DefaultAttribute'])
            if identity in ('valid-sa-069', 'rmt-e2e-24'):
                wire = (b"<!DOCTYPE doc [\n<!NOTATION n PUBLIC 'whatever'>\n]>\n<doc></doc>"
                        if identity == 'valid-sa-069' else b'<foo>You can use ]]&gt; or ]]&gt;</foo>')
                r['ThirdForm'] = dict(Classification='actual-third-form-utf8',
                    Detail='Bounded finite subset only; not compared to OUTPUT3.',
                    Utf8Base64=base64.b64encode(wire).decode(), Sha256=v.digest(wire), Bytes=len(wire))
            for witness in (r, *((r['Controls']['Syntax'], r['Controls']['Repaired']) if r['Controls'] else ())):
                witness['Rule'] = v.NEW_RULES[identity]
            rows.append(r)
        self.report = dict(Mode='finite-pinned-dtd-validation', Stage='complete', Failure=None,
                           FailureClassification=None, Authenticated=True, ArchiveSha256=v.ARCHIVE_HASH,
                           Authentication=[], Results=rows)

    def verify(self, report):
        v.validate_report(report, [], self.hashes)

    def test_native_comparison_keeps_actual_misses_and_strict_default(self):
        self.verify(self.report)
        v.validate_report(self.report, [], self.hashes, native_comparison=True)
        for ids in (('rmt-e2e-15g',), ('rmt-e2e-15h',), ('rmt-e2e-15g', 'rmt-e2e-15h')):
            report = copy.deepcopy(self.report)
            for item in report['Results']:
                if item['Id'] in ids:
                    item.update(Status='fail', ValidityErrors=0, Diagnostics=[])
            with self.subTest(ids=ids):
                v.validate_report(report, [], self.hashes, native_comparison=True)
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_e9b_missing_location_is_native_comparison_only_and_exact(self):
        report = copy.deepcopy(self.report)
        e9b = next(r for r in report['Results'] if r['Id'] == 'rmt-e2e-9b')
        e9b.update(Status='pass', ValidityErrors=1, Diagnostics=[dict(
            Severity='Error', Message="The default value of 'bar' attribute is invalid according to its datatype.",
            Line=0, Position=0)])
        with self.assertRaises(RuntimeError):
            v.validate_report(report, [], self.hashes)
        v.validate_report(report, [], self.hashes, native_comparison=True)
        e9b['Diagnostics'][0]['Position'] = 1
        with self.assertRaises(RuntimeError):
            v.validate_report(report, [], self.hashes, native_comparison=True)
        e9b['Diagnostics'][0].update(Position=0, Message='different')
        with self.assertRaises(RuntimeError):
            v.validate_report(report, [], self.hashes, native_comparison=True)
        e9b['Diagnostics'][0].update(Message="The default value of 'bar' attribute is invalid according to its datatype.")
        e9b['Diagnostics'].append(copy.deepcopy(e9b['Diagnostics'][0]))
        with self.assertRaises(RuntimeError):
            v.validate_report(report, [], self.hashes, native_comparison=True)

    def test_new_rows_and_controls_reject_tampering(self):
        self.verify(self.report)
        self.assertEqual(len(self.report['Results']), 32)
        for ordinal in range(22, 32):
            r = self.report['Results'][ordinal]
            for route in ([None, 'Syntax', 'Repaired'] if r['Controls'] else [None]):
                for key, value in (('Id', 'substituted'), ('Expected', 'not-wf'), ('Status', 'fail'),
                        ('Rule', 'wrong normative attribution'),
                        ('Stage', 'read-to-eof'), ('Eof', False), ('ValidityErrors', 9),
                        ('Requests', [{}]), ('Diagnostics', [dict(Severity='Warning')]),
                        ('ThirdForm', {}), ('CompoundControls', {}), ('OmittedControl', {}),
                        ('NonvalidatingOriginal', {}), ('DefaultAttribute', {})):
                    with self.subTest(ordinal=ordinal, route=route, key=key):
                        report = copy.deepcopy(self.report)
                        witness = report['Results'][ordinal]
                        if route:
                            witness = witness['Controls'][route]
                        witness[key] = value
                        with self.assertRaises((RuntimeError, KeyError, TypeError)):
                            self.verify(report)
            if r['Controls']:
                for key, value in (('Repair', 'changed'), ('RepairedSha256', '0' * 64), ('RepairedMember', 'other.xml')):
                    report = copy.deepcopy(self.report)
                    report['Results'][ordinal]['Controls'][key] = value
                    with self.assertRaises(RuntimeError):
                        self.verify(report)
        for ordinal in (13, 14, 30, 31):
            for route in (None, 'Repaired') if self.report['Results'][ordinal]['Controls'] else (None,):
                for key, value in (('Name', 'other'), ('Value', 'other'), ('IsDefault', 1),
                                   ('IsDefault', not (ordinal == 13 and route is None))):
                    report = copy.deepcopy(self.report)
                    witness = report['Results'][ordinal]
                    if route:
                        witness = witness['Controls'][route]
                    witness['DefaultAttribute'][key] = value
                    with self.assertRaises(RuntimeError):
                        self.verify(report)

    def test_new_output_wires_and_metadata_are_not_expected_substitutes(self):
        for ordinal, wires in (
                (22, (b'<doc></doc>', b"<!DOCTYPE doc [\n<!NOTATION n SYSTEM 'whatever'>\n]>\n<doc></doc>")),
                (23, (b'<foo>You can use ]]> or ]]></foo>', b'<foo>You can use ]]&#62; or ]]&#62;</foo>',
                      b'<foo>You can use ]]&gt; or ]]&gt;</foo>\n'))):
            for wire in wires:
                report = copy.deepcopy(self.report)
                report['Results'][ordinal]['ThirdForm'].update(Utf8Base64=base64.b64encode(wire).decode(),
                    Sha256=v.digest(wire), Bytes=len(wire))
                with self.assertRaises(RuntimeError):
                    self.verify(report)
            for key, value in (('Classification', 'historical-output'), ('Detail', 'Compared to OUTPUT3.'),
                               ('Bytes', float(self.report['Results'][ordinal]['ThirdForm']['Bytes']))):
                report = copy.deepcopy(self.report)
                report['Results'][ordinal]['ThirdForm'][key] = value
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_new_original_bytes_repairs_and_output_identity(self):
        # Byte transcription from the original ZIP, not C# pins or observed reports.
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('shared pinned original ZIP unavailable')
        authentication, hashes = v.authenticate(archive)
        self.assertEqual(len(authentication), 40)
        originals = {
            'valid-sa-069': b'<!DOCTYPE doc [\r\n<!ELEMENT doc (#PCDATA)>\r\n<!NOTATION n PUBLIC "whatever">\r\n]>\r\n<doc></doc>\r\n',
            'rmt-e2e-24': b'<!DOCTYPE foo [\n<!ELEMENT foo ANY>\n<!ENTITY gt ">">\n]>\n<foo>You can use ]]&gt; or ]]&#62;</foo>\n',
            'rmt-e2e-2a': b'<!DOCTYPE foo [\n<!ELEMENT foo ANY>\n<!ATTLIST foo bar (one|one) #IMPLIED>\n]>\n<foo/>\n\n',
            'rmt-e2e-2b': b'<!DOCTYPE foo [\n<!ELEMENT foo ANY>\n<!NOTATION one SYSTEM "file:///usr/bin/awk">\n<!ATTLIST foo bar NOTATION (one|one) #IMPLIED>\n]>\n<foo/>\n',
            'rmt-e2e-15e': b'<!DOCTYPE foo [\n<!ELEMENT foo (foo*)>\n<!ENTITY space " ">\n]>\n<foo><foo/>&space;<foo/></foo>\n',
            'rmt-e2e-15f': b'<!DOCTYPE foo [\n<!ELEMENT foo (foo*)>\n<!ENTITY space "&#32;">\n]>\n<foo><foo/>&space;<foo/></foo>\n',
            'rmt-e2e-15g': b'<!DOCTYPE foo [\n<!ELEMENT foo (foo*)>\n]>\n<foo><foo/>&#32;<foo/></foo>\n',
            'rmt-e2e-15h': b'<!DOCTYPE foo [\n<!ELEMENT foo (foo*)>\n<!ENTITY space "&#38;#32;">\n]>\n<foo><foo/>&space;<foo/></foo>\n',
            'rmt-e2e-9a': b'<!DOCTYPE foo [\n<!ELEMENT foo ANY>\n<!NOTATION gif SYSTEM "file:///usr/X11R6/bin/xv">\n<!ENTITY declared SYSTEM "xyzzy" NDATA gif>\n<!ATTLIST foo bar ENTITY "undeclared">\n]>\n<foo bar="declared"/>\n',
            'rmt-e2e-9b': b'<!DOCTYPE foo [\n<!ELEMENT foo ANY>\n<!NOTATION gif SYSTEM "file:///usr/X11R6/bin/xv">\n<!ENTITY declared SYSTEM "xyzzy" NDATA gif>\n<!ATTLIST foo bar ENTITY "7">\n]>\n<foo bar="declared"/>\n',
        }
        with zipfile.ZipFile(archive) as source:
            for identity, member, length, sha in v.NEW_PINS:
                raw = source.read(member)
                self.assertEqual(raw, originals[identity])
                self.assertEqual((len(raw), v.digest(raw)), (length, sha))
            historical = source.read('xmlconf/xmltest/valid/sa/out/069.xml')
            self.assertEqual((len(historical), v.digest(historical)),
                (62, 'c1226c652433e38594c91e99c5a6106a7ac9891dbf613bad47c8a1c7c59ba007'))
        for identity, before, after, length in (
                ('rmt-e2e-2a', b'(one|one)', b'(one)', 80),
                ('rmt-e2e-2b', b'(one|one)', b'(one)', 133),
                ('rmt-e2e-15g', b'&#32;', b' ', 66),
                ('rmt-e2e-15h', b'&#38;#32;', b'&#32;', 96),
                ('rmt-e2e-9b', b'ENTITY "7"', b'ENTITY "undeclared"', 193)):
            self.assertEqual(originals[identity].count(before), 1)
            repaired = originals[identity].replace(before, after)
            self.assertEqual((len(repaired), v.digest(repaired)), (length, hashes[identity]))
        self.assertNotEqual(originals['rmt-e2e-15h'], originals['rmt-e2e-15f'])
        self.assertEqual(originals['rmt-e2e-15h'].replace(b'&#38;#32;', b'&#32;'), originals['rmt-e2e-15f'])
        self.assertEqual(originals['rmt-e2e-9b'].replace(b'ENTITY "7"', b'ENTITY "undeclared"'), originals['rmt-e2e-9a'])
        wire = b'<foo>You can use ]]&gt; or ]]&gt;</foo>'
        self.assertEqual((len(wire), v.digest(wire)), (39, '16f7edb164ba2fc480e3fb4874a8facfefe659266865512c767a1eecb7c31c44'))

    def paired_report(self):
        report = copy.deepcopy(self.report)
        report['Mode'] += '-paired-originals'
        for r in report['Results']:
            identity, member, length, sha = next(p for p in v.PINS if p[0] == r['Id'] and p[1].endswith('.xml'))
            syntax = row(identity, syntax=True)
            for key in ('ThirdForm', 'Controls'):
                syntax.pop(key)
            syntax.update(Mode='native-ValidationType.None-original', Expected=r['Expected'],
                Input=dict(Path=member, Sha256=sha, Length=length),
                DependenciesComplete=True, Requests=copy.deepcopy(r['Requests']))
            r['NonvalidatingOriginal'] = syntax
        return report

    def test_paired_originals_metadata_and_legacy_equality(self):
        report = self.paired_report()
        v.validate_paired_report(report, self.report, [], self.hashes)
        for ordinal in range(32):
            for key, value in (('Mode', 'derived'), ('Expected', 'not-wf'), ('Id', 'wrong'),
                    ('Input', {}), ('DependenciesComplete', False), ('Requests', [{}]),
                    ('ValidityErrors', 1), ('Eof', False), ('Controls', {})):
                altered = copy.deepcopy(report)
                altered['Results'][ordinal]['NonvalidatingOriginal'][key] = value
                with self.subTest(ordinal=ordinal, key=key), self.assertRaises((RuntimeError, KeyError)):
                    v.validate_paired_report(altered, self.report, [], self.hashes)
        altered = copy.deepcopy(report)
        altered['Results'][23]['NonvalidatingOriginal']['Input']['Length'] = 96.0
        with self.assertRaises(RuntimeError):
            v.validate_paired_report(altered, self.report, [], self.hashes)
        for altered in (dict(report, Results=report['Results'][:-1]),
                        dict(report, Results=list(reversed(report['Results'])))):
            with self.assertRaises((RuntimeError, KeyError)):
                v.validate_paired_report(altered, self.report, [], self.hashes)

    def test_p58_mutations(self):
        self.verify(self.report)
        for index in (20, 21):
            for route in (None, 'Syntax', 'Repaired'):
                for key, value in (('Rule', v.P60_RULE), ('Requests', [{}]),
                        ('Eof', False), ('ValidityErrors', 9),
                        ('Diagnostics', [dict(Severity='Warning')] if route else []),
                        ('ThirdForm', {}), ('CompoundControls', {}), ('OmittedControl', {}),
                        ('DefaultAttribute', {}), ('Status', 'fail')):
                    report = copy.deepcopy(self.report)
                    w = report['Results'][index]
                    if route:
                        w = w['Controls'][route]
                    w[key] = value
                    with self.subTest(index=index, route=route, key=key), self.assertRaises(RuntimeError):
                        self.verify(report)
                if route:
                    report = copy.deepcopy(self.report)
                    report['Results'][index]['Controls'][route]['Controls'] = {}
                    with self.assertRaises(RuntimeError):
                        self.verify(report)
            for key, value in (('Repair', 'false repair'), ('RepairedSha256', '0' * 64),
                               ('RepairedMember', 'other')):
                report = copy.deepcopy(self.report)
                report['Results'][index]['Controls'][key] = value
                with self.assertRaises(RuntimeError):
                    self.verify(report)
        for messages in (("Notation 'raw' is not declared.",) * 2,
                ("Notation 'raw' is not declared.", "Notation 'other' is not declared."),
                ("Notation 'raw' and 'ascii' are not declared.", 'Notation is not declared.')):
            report = copy.deepcopy(self.report)
            for d, message in zip(report['Results'][21]['Diagnostics'], messages):
                d['Message'] = message
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_p58_archive_repairs(self):
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        authentication, hashes = v.authenticate(archive)
        self.assertEqual(len(authentication), 40)
        with zipfile.ZipFile(archive) as source:
            for number, before, after, length, sha in (
                    ('01', b'<blob content-encoding = "raw">', b'<blob content-encoding = "base64">',
                     563, '33b6dc6ed16a3be4f3dbf6d4123de32b61788e70db6718c3be4ab6e2aadd3c80'),
                    ('02', b' <!ATTLIST blob', b' <!NOTATION raw SYSTEM "raw">\r\n <!NOTATION ascii SYSTEM "ascii">\r\n <!ATTLIST blob',
                     613, 'a10def18e01cc6ad62820f5d3727dd15b26d66e1f91890c1d850d55ec7f12be6')):
                original = source.read(f'xmlconf/ibm/invalid/P58/ibm58i{number}.xml')
                self.assertEqual(original.count(before), 1)
                repaired = original.replace(before, after)
                self.assertEqual((len(repaired), v.digest(repaired)), (length, sha))
                self.assertEqual(hashes[f'ibm-invalid-P58-ibm58i{number}.xml'], sha)
                if number == '02':
                    self.assertIn(b'<blob content-encoding = "raw">', repaired)
                    self.assertIn(b'(base64|uuencode|raw|ascii)', repaired)

    def test_p60_mutations(self):
        self.verify(self.report)
        for route in ('Original', 'Syntax', 'Repaired', 'Omitted'):
            for key, value in (('DefaultAttribute', None), ('Rule', v.ID04_RULE),
                    ('Eof', False), ('ValidityErrors', 0 if route == 'Original' else 1),
                    ('Expected', 'valid' if route == 'Original' else 'invalid'),
                    ('Classification', 'harness'), ('Status', 'fail'),
                    ('Requests', [{}]), ('ThirdForm', {}), ('CompoundControls', {})):
                report = copy.deepcopy(self.report)
                r = report['Results'][19]
                w = r if route == 'Original' else (r['OmittedControl']['Observation']
                    if route == 'Omitted' else r['Controls'][route])
                w[key] = value
                with self.subTest(route=route, key=key), self.assertRaises((RuntimeError, KeyError, TypeError)):
                    self.verify(report)
            for key, value in (('Name', 'other'), ('Value', 'wrong'), ('IsDefault', 1),
                               ('IsDefault', route != 'Omitted')):
                report = copy.deepcopy(self.report)
                r = report['Results'][19]
                w = r if route == 'Original' else (r['OmittedControl']['Observation']
                    if route == 'Omitted' else r['Controls'][route])
                w['DefaultAttribute'][key] = value
                with self.subTest(route=route, attribute=key), self.assertRaises(RuntimeError):
                    self.verify(report)
        for route, key, value in (('Controls', 'Repair', 'change DTD'),
                ('Controls', 'RepairedSha256', '0' * 64),
                ('Controls', 'RepairedMember', 'other.dtd'),
                ('OmittedControl', 'Sha256', '0' * 64),
                ('OmittedControl', 'Bytes', True)):
            report = copy.deepcopy(self.report)
            report['Results'][19][route][key] = value
            with self.assertRaises(RuntimeError):
                self.verify(report)
        for index in range(19):
            report = copy.deepcopy(self.report)
            report['Results'][index]['OmittedControl'] = copy.deepcopy(report['Results'][19]['OmittedControl'])
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_p60_archive_repairs(self):
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        _, hashes = v.authenticate(archive)
        with zipfile.ZipFile(archive) as source:
            original = source.read('xmlconf/ibm/invalid/P60/ibm60i02.xml')
        target = b'<one chapter="JavaBeans">'
        self.assertEqual(original.count(target), 1)
        for replacement, length, sha in (
                (b'<one chapter="Introduction">', 446,
                 'f7f50417d64bd4c474bbf93e40c1db5777e7a0fbb80b8c0de27d6714308be9b1'),
                (b'<one>', 423,
                 'cfc4f8e417b93c554f40906259b595b37f83e6d25d14a02983d45b8d7171e7e1')):
            derived = original.replace(target, replacement)
            self.assertEqual((len(derived), v.digest(derived)), (length, sha))
            self.assertIn(b'<!ATTLIST one chapter CDATA #FIXED "Introduction">', derived)
            self.assertEqual(derived.replace(replacement, target), original)
        self.assertEqual(hashes[v.P60_ID], v.REPAIRS[v.P60_ID][2])
        for altered in (
                original.replace(b'#FIXED "Introduction"', b'#IMPLIED'),
                original.replace(b'JavaBeans', b'OtherValue'),
                original.replace(b'Introduction', b'JavaBeans'),
                original.replace(b'\r\n', b'\n')):
            report = copy.deepcopy(self.report)
            report['Results'][19]['Controls']['RepairedSha256'] = v.digest(altered)
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_id04_compound_proofs(self):
        self.verify(self.report)
        for name in v.ID04_PINS:
            for key, value in (('Sha256', '0' * 64), ('Bytes', False), ('Observation', {})):
                report = copy.deepcopy(self.report)
                report['Results'][18]['CompoundControls'][name][key] = value
                with self.subTest(name=name, key=key), self.assertRaises((RuntimeError, KeyError, TypeError)):
                    self.verify(report)
            for key, value in (('Eof', False), ('Status', 'fail'), ('ValidityErrors', 9),
                               ('Rule', 'IDREF'), ('Requests', [{}]), ('Controls', {}),
                               ('CompoundControls', {}), ('DefaultAttribute', {}), ('ThirdForm', {})):
                report = copy.deepcopy(self.report)
                report['Results'][18]['CompoundControls'][name]['Observation'][key] = value
                with self.subTest(name=name, key=key), self.assertRaises((RuntimeError, KeyError, TypeError)):
                    self.verify(report)
        for mutation in ('missing', 'old', 'controls', 'swap', 'causes', 'position', 'absent', 'warning'):
            report = copy.deepcopy(self.report)
            r = report['Results'][18]
            c = r['CompoundControls']
            if mutation == 'missing':
                del r['CompoundControls']
            elif mutation == 'old':
                report['Results'][17]['CompoundControls'] = c
            elif mutation == 'controls':
                r['Controls'] = {}
            elif mutation == 'swap':
                c['DefaultOnly']['Sha256'], c['RootOnly']['Sha256'] = c['RootOnly']['Sha256'], c['DefaultOnly']['Sha256']
            elif mutation == 'causes':
                c['DefaultOnly']['Observation']['Diagnostics'], c['RootOnly']['Observation']['Diagnostics'] = c['RootOnly']['Observation']['Diagnostics'], c['DefaultOnly']['Observation']['Diagnostics']
            elif mutation == 'position':
                c['RootOnly']['Observation']['Diagnostics'][0]['Position'] += 1
            elif mutation == 'absent':
                r['Diagnostics'] = []
            else:
                c['Both']['Observation']['Diagnostics'] = [dict(Severity='Warning')]
            with self.subTest(mutation=mutation), self.assertRaises((RuntimeError, KeyError, TypeError)):
                self.verify(report)

    def test_id04_independent_bytes(self):
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        authentication, _ = v.authenticate(archive)
        with zipfile.ZipFile(archive) as source:
            original = source.read('xmlconf/sun/invalid/id04.xml')
        self.assertEqual(original.count(b'"x23"'), 1)
        self.assertNotIn(b'<!ELEMENT root', original)
        self.assertEqual(next(p for p in authentication if p['Case'] == 'id04')['Bytes'], 150)
        for name in v.ID04_PINS:
            wire = original
            if name in ('DefaultOnly', 'Both'):
                wire = wire.replace(b'"x23"', b'#IMPLIED')
            if name in ('RootOnly', 'Both'):
                wire = wire.replace(b'<!DOCTYPE root [\n', b'<!DOCTYPE root [\n    <!ELEMENT root ANY>\n')
            self.assertEqual((len(wire), v.digest(wire)), v.ID04_PINS[name])

    def test_id05_independent_repair(self):
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        _, hashes = v.authenticate(archive)
        with zipfile.ZipFile(archive) as source:
            original = source.read('xmlconf/sun/invalid/id05.xml')
        self.assertEqual(len(original), 182)
        self.assertEqual(v.digest(original), '64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a')
        self.assertEqual(original.count(b'#FIXED "x23"'), 1)
        repaired = original.replace(b'#FIXED "x23"', b'#IMPLIED')
        self.assertEqual(len(repaired), 178)
        self.assertEqual(v.digest(repaired), 'a5d61daf084ef3c7443217adbcc6491332bbf47f85d7519eae9cebe9bd0a09f0')
        self.assertEqual(hashes['id05'], v.digest(repaired))
        for fragment in (b'<!ELEMENT root ANY>', b'id2\tID\t#IMPLIED', b'<root/>'):
            self.assertIn(fragment, repaired)
        for altered in (original, repaired.replace(b'ANY', b'EMPTY'),
                        repaired.replace(b'\tID\t', b'\tCDATA\t'),
                        repaired.replace(b'<root/>', b'<root id2="x23"/>'),
                        original.replace(b'#FIXED "x23"', b'#REQUIRED')):
            report = copy.deepcopy(self.report)
            report['Results'][17]['Controls']['RepairedSha256'] = v.digest(altered)
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_id05_falsifications(self):
        for route in (None, 'Syntax', 'Repaired'):
            report = copy.deepcopy(self.report)
            r = report['Results'][17]
            del (r if route is None else r['Controls'][route])['Rule']
            with self.assertRaises(RuntimeError):
                self.verify(report)
            for key, value in (
                    ('Rule', 'IDREF'), ('Eof', False), ('Expected', 'invalid' if route else 'valid'),
                    ('Status', 'fail'), ('Stage', 'syntax'), ('Classification', 'harness'),
                    ('ValidityErrors', 2), ('Requests', [dict(Uri='https://example.invalid/')]),
                    ('Diagnostics', [dict(Severity='Warning')]),
                    ('ThirdForm', self.report['Results'][0]['ThirdForm']),
                    ('DefaultAttribute', dict(Name='id2', Value='x23', IsDefault=True)),
                    ('Controls', {})):
                report = copy.deepcopy(self.report)
                r = report['Results'][17]
                (r if route is None else r['Controls'][route])[key] = value
                with self.subTest(route=route, key=key), self.assertRaises((RuntimeError, KeyError)):
                    self.verify(report)
        for key, value in (('Repair', 'Unrelated repair'), ('RepairedSha256', '0' * 64),
                           ('RepairedMember', 'xmlconf/sun/invalid/id08.xml'),
                           ('Syntax', row('id05', 'invalid')), ('Repaired', row('id08'))):
            report = copy.deepcopy(self.report)
            report['Results'][17]['Controls'][key] = value
            with self.assertRaises(RuntimeError):
                self.verify(report)
        for index in (17, 0):
            report = copy.deepcopy(self.report)
            report['Results'].pop(index)
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_positive_report(self):
        # Former 22-case gate: 30 ordered input/dependency tuples, unchanged from
        # dc861157194636df640a67982bbdd43fd723977d. Independently checked against
        # the pinned ZIP and DtdValidationOracle's input-then-dependencies order.
        # The former 19e7c0... literal did not fingerprint these historical tuples.
        legacy = v.PINS[:30]
        self.assertEqual(len(legacy), 30)
        self.assertEqual(len({pin[0] for pin in legacy}), 22)
        wire = json.dumps(legacy, separators=(',', ':')).encode('ascii')
        self.assertEqual(len(wire), 3963)
        self.assertEqual(v.digest(wire),
                         '5cbadbcaef857adc66039bbb0d23d94a8eaf3895c3259daced44bcd2d3599cc2')
        self.verify(self.report)
        for witness in (self.report['Results'][17],
                        self.report['Results'][17]['Controls']['Syntax'],
                        self.report['Results'][17]['Controls']['Repaired']):
            witness['Rule'] = ('XML 1.0 Fifth Edition section 3.3.1, VC: ID Attribute Default '
                               '(https://www.w3.org/TR/2008/REC-xml-20081126/#id-default)')
        self.verify(self.report)

    def test_p49_falsifications(self):
        for route in (None, 'Syntax', 'Repaired'):
            for key, value in (
                    ('Uri', 'https://dtd-fixture-16.invalid/xmlconf/ibm/invalid/P49/ibm49i01.xml'),
                    ('Uri', 'https://dtd-fixture-15.invalid/' + v.P49_MEMBER),
                    ('Status', 'served-authenticated-bytes' if route == 'Repaired' else 'served-derived-repair-bytes'),
                    ('Sha256', v.P49_DTD_SHA256 if route == 'Repaired' else self.hashes[v.P49_ID]),
                    ('Bytes', 0)):
                report = copy.deepcopy(self.report)
                r = report['Results'][16]
                witness = r if route is None else r['Controls'][route]
                witness['Requests'][0][key] = value
                with self.subTest(route=route, key=key), self.assertRaises(RuntimeError):
                    self.verify(report)
            for key, value in (('Requests', []), ('Eof', False),
                               ('ThirdForm', self.report['Results'][0]['ThirdForm']),
                               ('DefaultAttribute', dict(Name='a', Value='b', IsDefault=True))):
                report = copy.deepcopy(self.report)
                r = report['Results'][16]
                (r if route is None else r['Controls'][route])[key] = value
                with self.assertRaises(RuntimeError):
                    self.verify(report)
        for key, value in (('RepairedMember', 'xmlconf/ibm/invalid/P49/ibm49i01.xml'),
                           ('RepairedSha256', v.P49_DTD_SHA256), ('Repair', 'root repair')):
            report = copy.deepcopy(self.report)
            report['Results'][16]['Controls'][key] = value
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_p49_independent_dependency_repair(self):
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        authentication, hashes = v.authenticate(archive)
        self.assertEqual(len(authentication), 40)
        with zipfile.ZipFile(archive) as source:
            original = source.read('xmlconf/ibm/invalid/P49/ibm49i01.dtd')
            instance = source.read('xmlconf/ibm/invalid/P49/ibm49i01.xml')
        before = b'<!ENTITY % choice1 "(a|b">\r\n<!ENTITY % choice2 "|c)">'
        after = b'<!ENTITY % choice1 "(a|b|c)">\r\n<!ENTITY % choice2 "">'
        self.assertEqual(original.count(before), 1)
        repaired = original.replace(before, after)
        self.assertIn(b'<!ELEMENT child1 %choice1;%choice2; >', repaired)
        self.assertEqual(v.digest(instance), '661c2dbd6832dc4af639b95173619b7e9588bf0e82520f1cc3e8b2dcf8c4aa59')
        self.assertEqual(hashes[v.P49_ID], v.digest(repaired))
        self.assertEqual(v.digest(repaired), '4315834c2623bb4b216d5ab58854a41d476e4c73995c02607d1a182562b4bd85')
        for altered in (instance, original,
                        repaired.replace(b'%choice1;%choice2;', b'(a|b|c)'),
                        repaired.replace(b'%choice2;', b''),
                        repaired.replace(b'(a|b|c)', b'(a|b)')):
            report = copy.deepcopy(self.report)
            controls = report['Results'][16]['Controls']
            controls['RepairedSha256'] = v.digest(altered)
            controls['Repaired']['Requests'][0].update(Sha256=v.digest(altered), Bytes=len(altered))
            with self.assertRaises(RuntimeError):
                self.verify(report)

    def test_p32_falsifications(self):
        for index in (13, 14, 15):
            for route in (None, 'Syntax', 'Repaired'):
                def witness(report):
                    r = report['Results'][index]
                    return r if route is None else r['Controls'][route]
                mutations = [
                    lambda r: witness(r).update(Requests=[]),
                    lambda r: witness(r)['Requests'].append(copy.deepcopy(witness(r)['Requests'][0])),
                    lambda r: witness(r).update(Requests=copy.deepcopy(r['Results'][27-index]['Requests'])),
                    lambda r: witness(r)['Requests'][0].update(Uri='https://dtd-fixture-99.invalid/wrong.dtd'),
                    lambda r: witness(r)['Requests'][0].update(Sha256='0' * 64),
                    lambda r: witness(r)['Requests'][0].update(Bytes=0),
                    lambda r: witness(r)['Requests'][0].update(Status='rejected'),
                    lambda r: witness(r).update(Eof=False),
                    lambda r: witness(r).update(Classification='harness'),
                    lambda r: witness(r).update(Status='fail'),
                    lambda r: witness(r).update(Expected='invalid' if route else 'valid'),
                    lambda r: witness(r)['Diagnostics'].append(dict(Severity='Warning')),
                    lambda r: witness(r).update(ThirdForm=copy.deepcopy(r['Results'][0]['ThirdForm'])),
                    lambda r: witness(r).update(DefaultAttribute=dict(Name='color', Value='wrong', IsDefault=True)),
                    lambda r: witness(r).update(DefaultAttribute=None) if index in (13, 14) and route != 'Syntax'
                              else witness(r).update(DefaultAttribute=dict(Name='color', Value='yellow', IsDefault=True)),
                ]
                if route is None:
                    mutations.append(lambda r: witness(r)['Diagnostics'][0].update(Severity='Warning'))
                else:
                    mutations.append(lambda r: witness(r).update(Controls={}))
                for number, mutate in enumerate(mutations):
                    with self.subTest(index=index, route=route, mutation=number):
                        report = copy.deepcopy(self.report)
                        mutate(report)
                        with self.assertRaises((RuntimeError, KeyError, TypeError)):
                            self.verify(report)
            for key, value in (('Repair', 'Only standalone="yes" -> standalone="no"; derived bytes, not a corpus member'),
                               ('RepairedSha256', '0' * 64)):
                report = copy.deepcopy(self.report)
                report['Results'][index]['Controls'][key] = value
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_p32_independent_repairs(self):
        # Independent source literals: standalone=yes and every DTD byte survive.
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        authentication, hashes = v.authenticate(archive)
        self.assertEqual(len(authentication), 40)
        with zipfile.ZipFile(archive) as source:
            for number, before, after, sha in (
                    ('01', b'<animal/>', b'<animal color="yellow"/>',
                     '2efaa789fec3c848a70b3bc596644815dc35f73a6287db387d0c85db7e8b8e40'),
                    ('03', b'class="   NMTOKEN_with_leading_and_trailing_space\t "',
                     b'class="NMTOKEN_with_leading_and_trailing_space"',
                     'bf91c1f16c19996489649da304a4844c45c7fc1e4753ce5d4727129fc784fca7'),
                    ('04', b'</a> <b/>\r\n<c/>\r\n\r\n</animal>', b'</a><b/><c/></animal>',
                     'e2b034fda7aa64e810445050cad6bbbb4a8cf1fa0333506aba005925eec4f020')):
                identity = f'ibm-invalid-P32-ibm32i{number}.xml'
                original = source.read(f'xmlconf/ibm/invalid/P32/ibm32i{number}.xml')
                repaired = original.replace(before, after)
                self.assertEqual(original.count(before), 1)
                self.assertIn(b"standalone='yes'" if number == '04' else b'standalone="yes"', repaired)
                self.assertEqual(v.digest(repaired), sha)
                self.assertEqual(hashes[identity], sha)
                changed_standalone = v.digest(repaired.replace(b"standalone='yes'", b"standalone='no'")
                                              .replace(b'standalone="yes"', b'standalone="no"'))
                self.assertNotEqual(changed_standalone, sha)
                report = copy.deepcopy(self.report)
                report['Results'][{'01': 13, '03': 14, '04': 15}[number]]['Controls']['RepairedSha256'] = changed_standalone
                with self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_exact_error_counts(self):
        for index, original in enumerate(self.report['Results']):
            for count in (0, 1, 2, 3, 4):
                if count == original['ValidityErrors']:
                    continue
                report = copy.deepcopy(self.report)
                report['Results'][index].update(
                    ValidityErrors=count, Diagnostics=[dict(
                        Severity='Error', Message='falsified', Line=1, Position=1)
                        for _ in range(count)])
                with self.subTest(index=index, count=count), self.assertRaises(RuntimeError):
                    self.verify(report)

    def test_p32_whitespace_repair_preserves_child_and_flags(self):
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.is_file():
            self.skipTest('original pinned archive unavailable')
        with zipfile.ZipFile(archive) as source:
            original = source.read('xmlconf/ibm/invalid/P32/ibm32i04.xml')
        before = b'</a> <b/>\r\n<c/>\r\n\r\n</animal>'
        repaired = original.replace(before, b'</a><b/><c/></animal>')
        self.assertEqual(original.count(before), 1)
        self.assertIn(b'<a>This is a \r\n\r\nyellow tiger</a>', repaired)
        self.assertIn(b"standalone='yes'", repaired)
        self.assertIn(b"xml:space (default|preserve) 'preserve'", repaired)
        for altered in (
                repaired.replace(b' \r\n\r\nyellow', b' yellow'),
                repaired.replace(b"standalone='yes'", b"standalone='no'"),
                repaired.replace(b"'preserve'", b"'default'")):
            report = copy.deepcopy(self.report)
            report['Results'][15]['Controls']['RepairedSha256'] = v.digest(altered)
            with self.assertRaises(RuntimeError):
                self.verify(report)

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

    def test_external_defaults_falsifications(self):
        mutations = [
            lambda r: r['Results'].__setitem__(slice(11, 13), r['Results'][11:13][::-1]),
            lambda r: r['Results'][12]['Requests'].reverse(),
            lambda r: r['Results'][11].update(Id='valid-not-sa-005'),
            lambda r: r['Results'][11].update(Requests=copy.deepcopy(r['Results'][12]['Requests'])),
            lambda r: r['Results'][0].update(DefaultAttribute=dict(Name='a1', Value='v1', IsDefault=True)),
        ]
        for index in (11, 12):
            mutations.extend([
                lambda r, i=index: r['Results'].pop(i),
                lambda r, i=index: r['Results'].append(copy.deepcopy(r['Results'][i])),
                lambda r, i=index: r['Results'][i].update(Eof=False),
                lambda r, i=index: r['Results'][i].update(ValidityErrors=1),
                lambda r, i=index: r['Results'][i]['Diagnostics'].append(dict(Severity='Warning')),
                lambda r, i=index: r['Results'][i].update(Controls={}),
                lambda r, i=index: r['Results'][i].update(DefaultAttribute=None),
                lambda r, i=index: r['Results'][i]['DefaultAttribute'].update(IsDefault=False),
                lambda r, i=index: r['Results'][i]['DefaultAttribute'].update(IsDefault=1),
                lambda r, i=index: r['Results'][i]['DefaultAttribute'].update(Name='a2'),
                lambda r, i=index: r['Results'][i]['DefaultAttribute'].update(Value='v2'),
                lambda r, i=index: r['Results'][i].update(ThirdForm=copy.deepcopy(EXCLUDED)),
                # Same wire/hash/length cannot masquerade as another renderer route.
                lambda r, i=index: r['Results'][i]['ThirdForm'].update(Classification='historical-output'),
                lambda r, i=index: r['Results'][i]['ThirdForm'].update(Detail='Compared to OUTPUT3.'),
            ])
            for request in range(index - 10):
                for key, value in (
                        ('Uri', 'https://dtd-fixture-99.invalid/xmlconf/xmltest/valid/not-sa/007.ent'),
                        ('Uri', 'http://dtd-fixture-11.invalid/xmlconf/xmltest/valid/not-sa/007.ent'),
                        ('Sha256', '0' * 64), ('Bytes', 0), ('Status', 'rejected')):
                    mutations.append(lambda r, i=index, j=request, k=key, val=value:
                                     r['Results'][i]['Requests'][j].update({k: val}))
                mutations.extend([
                    lambda r, i=index, j=request: r['Results'][i]['Requests'].pop(j),
                    lambda r, i=index, j=request: r['Results'][i]['Requests'].append(
                        copy.deepcopy(r['Results'][i]['Requests'][j])),
                ])
        for number, mutate in enumerate(mutations):
            with self.subTest(mutation=number):
                report = copy.deepcopy(self.report)
                mutate(report)
                with self.assertRaises((RuntimeError, KeyError, TypeError)):
                    self.verify(report)

    def test_external_defaults_canonical_drift(self):
        for index in (11, 12):
            for wire in (b'<doc></doc>', b'<doc a1="v2"></doc>',
                         b'<doc a1="v1"/>', b'<doc a1="v1"></doc>\n'):
                with self.subTest(index=index, wire=wire):
                    report = copy.deepcopy(self.report)
                    report['Results'][index]['ThirdForm'].update(
                        Utf8Base64=base64.b64encode(wire).decode(),
                        Sha256=v.digest(wire), Bytes=len(wire))
                    with self.assertRaises(RuntimeError):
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


class LocalRuleSourceShapeTests(unittest.TestCase):
    """Source-contract checks only: no Python local-report validator exists yet."""
    def test_separate_local_rule_report_records(self):
        source = Path(__file__).with_name('DtdValidationComparison.cs').read_text()
        shapes = {
            'RequiredAttributeCheck': 'ElementName AttributeName Line Position Present IsDefault',
            'RequiredAttributeObservation': 'Status Stage Eof ReadState HasExternalSubset DeclarationsComplete UnresolvedReferenceObserved EvidenceIncomplete Checks FirstLocalViolation ExpectedLocalObservation RuleAgreement Detail',
            'RequiredAttributeResult': 'Id Expected Rule Input LocalRule NativeValidation NonvalidatingOriginal',
            'ChildrenViolation': 'ParentName ParentLocation Location Kind',
            'ChildrenObservation': 'Status Stage Eof ReadState RootName RootContentKind DtdDeclaredChildren HasExternalSubset UnresolvedReferenceObserved EvidenceIncomplete FirstLocalViolation ExpectedLocalObservation RuleAgreement Qualified Detail',
            'ChildrenAdjudication': 'Qualified Outcome NativeOutcome Basis ExpectedAgreement Detail',
            'ChildrenResult': 'Id Expected Rule Input LocalRule NativeValidation NonvalidatingOriginal Adjudication',
        }
        for name, fields in shapes.items():
            match = re.search(r'private sealed record ' + name + r'\((.*?)\);', source, re.S)
            self.assertIsNotNone(match, name)
            actual = [parameter.split()[-1] for parameter in match[1].split(',')]
            self.assertEqual(actual, fields.split(), name)
        self.assertIn('Mode = "finite-pinned-required-attribute-rule"', source)
        self.assertIn('Mode = "finite-pinned-children-content-rule"', source)
        self.assertIn('Cases = 2', source)
        self.assertIn('Cases = 4', source)
        self.assertIn('FileMode.CreateNew', source)

    def test_required_original_oracle_is_separate_from_historical_dtd32(self):
        source = Path(__file__).with_name('DtdValidationOracle.cs').read_text()
        local, historical = source.split('internal static readonly IReadOnlyList<DtdCasePin> Cases', 1)
        for identity, sha, length, expectation in (
                ('ibm-valid-P60-ibm60v02.xml', 'c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5', 477, 'no-local-violation'),
                ('ibm-invalid-P60-ibm60i01.xml', '49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe', 472, 'missing:two.chapter')):
            self.assertIn('"' + identity + '"', local)
            self.assertIn('"' + sha + '", ' + str(length), local)
            self.assertIn('"' + expectation + '"', local)
            self.assertNotIn('"' + identity + '"', historical)
            self.assertNotIn(identity, [pin[0] for pin in v.PINS])


if __name__ == '__main__':
    unittest.main()
