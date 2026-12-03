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
        pins = [(1664, 'ibm-valid-P01-ibm01v01.xml', 'valid/P01/ibm01v01.xml', '2.1', 565,
                 '7536063c2b83f1734324f4f864c1cfbd5881d1320be1c8cb74d0556a09109e7d'),
                (1665, 'ibm-valid-P02-ibm02v01.xml', 'valid/P02/ibm02v01.xml', '2.2', 345,
                 '5baa979a00fc368794a8fa26e7003990dabacad90030ccdea575863f3fa72e9a'),
                (1666, 'ibm-valid-P03-ibm03v01.xml', 'valid/P03/ibm03v01.xml', '2.3', 269,
                 '8bb41248ddfa811853c01117d84c53425c1cc587844dd7b474b8872603b9a05b'),
                (1700, 'ibm-valid-P18-ibm18v01.xml', 'valid/P18/ibm18v01.xml', '2.7', 211,
                 'fc5ddfa1fc80109253c8d142bb8e3b6b9fd3ab8e6084d36b58c49e4e3d39ae41'),
                (1718, 'ibm-valid-P24-ibm24v01.xml', 'valid/P24/ibm24v01.xml', '2.8', 74,
                 'f581fdc268846625b3ed26e91823985732168be9b58205873a01838943e0220e'),
                (1719, 'ibm-valid-P24-ibm24v02.xml', 'valid/P24/ibm24v02.xml', '2.8', 74,
                 '26be0a63c83865dc2c1883afec986cb61a063bf6206a84750dafcbc0acd61e84'),
                (1721, 'ibm-valid-P25-ibm25v02.xml', 'valid/P25/ibm25v02.xml', '2.8', 75,
                 '5da5c94975f8e71c4fcff74d421d07fca9d792ef05a4c34aeef537096c63ee19'),
                (1722, 'ibm-valid-P25-ibm25v03.xml', 'valid/P25/ibm25v03.xml', '2.8', 75,
                 'e70a75af8a6bde16662465a3f8d19bb23c5d95ff2fc27d377e7d64d5b3bef714'),
                (1723, 'ibm-valid-P25-ibm25v04.xml', 'valid/P25/ibm25v04.xml', '2.8', 76,
                 'f9b3e753750a3720f13223646ccfd04d62c747bbe6273f9a61fd0d1621987ce8'),
                (1768, 'ibm-valid-P56-ibm56v07.xml', 'valid/P56/ibm56v07.xml', '3.3.1', 673,
                 '754afd187ff58e17d8c665752a6ead5399352b0f8c283b737cac453b939e17db'),
                (1798, 'ibm-valid-P66-ibm66v01.xml', 'valid/P66/ibm66v01.xml', '4.1', 363,
                 '4f19a350e46f0faa31fe52a2fa1f63bf240fa015352e98306a39d1c7f085dd99'),
                (1809, 'ibm-valid-P86-ibm86v01.xml', 'valid/P86/ibm86v01.xml', 'B.', 302,
                 'a6161fd791ec42e4e40e7256addaea134167f4fe3dc7e95817a9123dacd08de0'),
                (1810, 'ibm-valid-P87-ibm87v01.xml', 'valid/P87/ibm87v01.xml', 'B.', 2200,
                 '8bfae28f6ebeeefcb6587067e321b0a8c38d68a225a8f463c7d9209e1cf5a17e'),
                (1812, 'ibm-valid-P89-ibm89v01.xml', 'valid/P89/ibm89v01.xml', 'B.', 382,
                 'b074dc6a46d2445ce31f6bfdc50b810758cdf2780a105d0fe76afb9f98045ee7')]
        inventory, records, identities = [], [], {}
        non_ibm = [(256, 'xmlconf/xmltest/valid/sa/053.xml', 97,
                    'cb72801034f2a474a26b5626f9d838fd8af941e1638f4eff7e80cf80fef2ad0a',
                    dict(TYPE='valid', ENTITIES='none', ID='valid-sa-053', URI='valid/sa/053.xml',
                         SECTIONS='4.4.2', OUTPUT='valid/sa/out/053.xml', RECOMMENDATION='XML1.0', NAMESPACE='yes')),
                   (261, 'xmlconf/xmltest/valid/sa/058.xml', 111,
                    '39bbe31e5a853122a02f4913b87e636c92b26427b953d195b4311def1f615cfe',
                    dict(TYPE='valid', ENTITIES='none', ID='valid-sa-058', URI='valid/sa/058.xml',
                         SECTIONS='3.3.3', OUTPUT='valid/sa/out/058.xml', RECOMMENDATION='XML1.0', NAMESPACE='yes')),
                   (557, 'xmlconf/oasis/p46pass1.xml', 113,
                    '9be953fe0fe228d29044ff14dfa1073bdc99b7f32f023cbf2c7a813fc41241ca',
                    dict(TYPE='valid', SECTIONS='3.2 3.2.1 3.2.2 [45] [46] [47] [51]', ID='o-p46pass1',
                         URI='p46pass1.xml', ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes')),
                   (567, 'xmlconf/oasis/p56pass1.xml', 441,
                    '2ea9e60b0a546b4d071c95831bfc370922db86fc975993affbc8842807cd604c',
                    dict(TYPE='valid', SECTIONS='3.3.1 [56]', ID='o-p56pass1', URI='p56pass1.xml',
                         ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes')),
                   (568, 'xmlconf/oasis/p57pass1.xml', 216,
                    'e4f8ba96bf577bfa9864c5b9a4b9fd4661ab8fc8510603c8b376699104547203',
                    dict(TYPE='valid', SECTIONS='3.3.1 [57]', ID='o-p57pass1', URI='p57pass1.xml',
                         ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes')),
                   (571, 'xmlconf/oasis/p60pass1.xml', 302,
                    '26067e90012a0cea6b5c84fdeda1bb3617b37c14652e61a4d1b28ae3dee055e2',
                    dict(TYPE='valid', SECTIONS='3.3.2 [60]', ID='o-p60pass1', URI='p60pass1.xml',
                         ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes')),
                   (582, 'xmlconf/oasis/p76pass1.xml', 192,
                    '9e383d60b668f899d7cf6a6d05e0bb2e6e9c072bfcc8db1547c2a04ce027e7dc',
                    dict(TYPE='valid', SECTIONS='4.2.2 [76]', ID='o-p76pass1', URI='p76pass1.xml',
                         ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes'))]
        for ordinal, member, size, sha, attrs in non_ibm:
            inventory.append(dict(Id=attrs['ID'], Attributes=attrs, InputMember=member))
            identities[member] = dict(Bytes=size, Sha256=sha)
            records.append(dict(case(), Ordinal=ordinal, Id=attrs['ID'], Attributes=attrs, InputSha256=sha))
        for ordinal, identity, uri, sections, size, sha in pins:
            attrs = dict(URI=uri, TYPE='valid', ID=identity, ENTITIES='none', SECTIONS=sections,
                         RECOMMENDATION='XML1.0', NAMESPACE='yes')
            if ordinal in (1664, 1700, 1768, 1798) or sections == '2.8':
                directory, filename = uri.rsplit('/', 1)
                attrs['OUTPUT'] = directory + '/out/' + filename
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
        self.assertEqual([(r['Key'], r['Name']) for r in linked[:3]], [('1', 'document'), ('2', 'Char'), ('3', 'S')])
        self.assertEqual(len(profile['Cases']), 21)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        for ordinal, rule in zip((1664, 1665, 1666), linked[:3]):
            result, original = cases[ordinal], records[ordinal]
            self.assertEqual(rule['CuratedFixtureIds'], [original['Id']])
            self.assertEqual(result['OrdinaryObservation'], original)
            self.assertEqual(result['CappedObservation'], original)
            self.assertEqual(result['Citation']['ExactRuleKeys'], [])
            self.assertEqual(result['Citation']['Qualification'], 'section-only')
            link = result['CuratedFixtureEvidence'][0]
            self.assertEqual((link['Key'], link['Expectation'], link['RequiresValidation']),
                             (rule['Key'], 'production-satisfied', False))

    def test_version_declaration_links_are_complete_and_case_specific(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = [c for c in profile['Cases'] if c['Attributes']['SECTIONS'] == '2.8']
        self.assertEqual([c['Ordinal'] for c in cases], [1718, 1719, 1721, 1722, 1723])
        ids = [c['Id'] for c in cases]
        expected_rules = [('23', 'XMLDecl'), ('24', 'VersionInfo'), ('25', 'Eq'), ('26', 'VersionNum')]
        linked = [r for r in profile['Rules'] if r['CuratedFixtureIds']]
        self.assertEqual(len(linked), 72)
        version_rules = [r for r in linked if r['Key'] in ('23', '24', '25', '26')]
        self.assertEqual([(r['Key'], r['Name']) for r in version_rules], expected_rules)
        self.assertTrue(all(r['CuratedFixtureIds'] == ids for r in version_rules))
        self.assertEqual(sum(len(c['CuratedFixtureEvidence']) for c in profile['Cases']), 132)
        spacing = ['no whitespace before or after', 'no whitespace before or after',
                   'one ASCII space before and none after', 'no whitespace before and one ASCII space after',
                   'one ASCII space before and after']
        records = {c['Id']: c for c in args[0]['Rows'][0]['Results']}
        for c, quote, spaces in zip(cases,
                ['single', 'double', 'single', 'single', 'single'], spacing):
            original = records[c['Id']]
            self.assertEqual(c['OrdinaryObservation'], original)
            self.assertEqual(c['CappedObservation'], original)
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertEqual(c['Citation']['Qualification'], 'section-only')
            links = c['CuratedFixtureEvidence']
            self.assertEqual([(r['Key'], r['Name']) for r in links], expected_rules)
            self.assertTrue(all(r['Expectation'] == 'production-satisfied' and not r['RequiresValidation'] for r in links))
            self.assertIn(quote + '-quoted 1.0', links[1]['Rationale'])
            self.assertIn(spaces, links[2]['Rationale'])

    def test_element_tag_links_reuse_only_the_original_document_fixture(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        original = next(c for c in args[0]['Rows'][0]['Results'] if c['Ordinal'] == 1664)
        document = next(c for c in profile['Cases'] if c['Ordinal'] == 1664)
        self.assertEqual(document['Ordinal'], 1664)
        self.assertEqual(document['Id'], 'ibm-valid-P01-ibm01v01.xml')
        self.assertEqual(document['OrdinaryObservation'], original)
        self.assertEqual(document['CappedObservation'], original)
        self.assertEqual(document['Citation']['RawSections'], '2.1')
        self.assertEqual(document['Citation']['ExactRuleKeys'], [])
        expected = [('39', 'element'), ('40', 'STag'), ('41', 'Attribute'),
                    ('42', 'ETag'), ('43', 'content'), ('44', 'EmptyElemTag')]
        self.assertEqual([(e['Key'], e['Name']) for e in document['CuratedFixtureEvidence'][:7]], [('1', 'document'), *expected])
        for rule in profile['Rules']:
            if (rule['Key'], rule['Name']) in expected:
                self.assertEqual(rule['CuratedFixtureIds'], [document['Id']])
        self.assertFalse(any((e['Key'], e['Name']) in expected
                             for c in profile['Cases'] if c['Ordinal'] != 1664 for e in c['CuratedFixtureEvidence']))
        self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation']
                            for e in document['CuratedFixtureEvidence']))

    def test_markup_links_reuse_p01_p02_and_add_cdata_fixture(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        expected = [('14', 'CharData', [1664]), ('15', 'Comment', [1664]),
                    ('16', 'PI', [1664, 1665]), ('17', 'PITarget', [1664, 1665]),
                    ('18', 'CDSect', [1700]), ('19', 'CDStart', [1700]),
                    ('20', 'CData', [1700]), ('21', 'CDEnd', [1700])]
        keys = {key for key, _, _ in expected}
        rules = [r for r in profile['Rules'] if r['Key'] in keys and r['Kind'] == 'production']
        self.assertEqual([(r['Key'], r['Name']) for r in rules], [(key, name) for key, name, _ in expected])
        for rule, (key, name, ordinals) in zip(rules, expected):
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == key and e['Name'] == name for e in c['CuratedFixtureEvidence'])], ordinals)
        for ordinal in (1664, 1665, 1700):
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertEqual(c['Citation']['Qualification'], 'section-only')
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation']
                                for e in c['CuratedFixtureEvidence']))
        self.assertIn('NAME_09- ends at the tab', next(e['Rationale'] for e in cases[1665]['CuratedFixtureEvidence'] if e['Key'] == '17'))
        self.assertIn('angle brackets are literal text', next(e['Rationale'] for e in cases[1700]['CuratedFixtureEvidence'] if e['Key'] == '20'))

    def test_internal_prolog_links_reuse_three_cases_without_external_credit(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        expected = [('22', 'prolog'), ('27', 'Misc'), ('28', 'doctypedecl'),
                    ('28a', 'DeclSep'), ('28b', 'intSubset'), ('29', 'markupdecl'), ('32', 'SDDecl')]
        keys = {key for key, _ in expected}
        rules = [r for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in keys]
        self.assertEqual([(r['Key'], r['Name']) for r in rules], expected)
        for rule in rules:
            ordinals = [1664] if rule['Key'] == '32' else [1664, 1665, 1700]
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == rule['Key'] for e in c['CuratedFixtureEvidence'])], ordinals)
        for ordinal in (1664, 1665, 1700):
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertEqual(c['Citation']['Qualification'], 'section-only')
            links = {e['Key']: e for e in c['CuratedFixtureEvidence'] if e['Key'] in keys}
            self.assertEqual(list(links), [key for key, _ in expected if key != '32' or ordinal == 1664])
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation'] for e in links.values()))
            self.assertIn('no ExternalID', links['28']['Rationale'])
            self.assertIn('not PEReference', links['28a']['Rationale'])
        self.assertTrue(all(not r['CuratedFixtureIds'] for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in ('30', '31')))
        self.assertIn('subset Comment and PI are not Misc', next(e['Rationale'] for e in cases[1665]['CuratedFixtureEvidence'] if e['Key'] == '27'))
        self.assertIn('double-quoted standalone=yes', next(e['Rationale'] for e in cases[1664]['CuratedFixtureEvidence'] if e['Key'] == '32'))

    def test_content_model_links_bind_exact_non_ibm_catalogs_and_citations(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        self.assertEqual(list(cases), [256, 261, 557, 567, 568, 571, 582, 1664, 1665, 1666, 1700, 1718, 1719, 1721, 1722, 1723, 1768, 1798, 1809, 1810, 1812])
        expected = [('45', 'elementdecl', [256, 557, 1664]), ('46', 'contentspec', [256, 557, 1664]),
                    ('47', 'children', [256, 557, 1664]), ('48', 'cp', [256, 557, 1664]),
                    ('49', 'choice', [1664]), ('50', 'seq', [256, 557]), ('51', 'Mixed', [557, 1664])]
        keys = {key for key, _, _ in expected}
        rules = [r for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in keys]
        self.assertEqual([(r['Key'], r['Name']) for r in rules], [(key, name) for key, name, _ in expected])
        for rule, (key, name, ordinals) in zip(rules, expected):
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == key and e['Name'] == name for e in c['CuratedFixtureEvidence'])], ordinals)
        self.assertEqual((cases[256]['Catalog'], cases[256]['Member']),
                         ('xmlconf/xmltest/xmltest.xml', 'xmlconf/xmltest/valid/sa/053.xml'))
        self.assertEqual((cases[557]['Catalog'], cases[557]['Member']),
                         ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p46pass1.xml'))
        self.assertNotIn('OUTPUT', cases[557]['Attributes'])
        self.assertEqual(cases[557]['Citation']['Qualification'], 'historical-or-edition-unspecified')
        self.assertEqual(cases[557]['Citation']['ProductionKeys'], ['45', '46', '47', '51'])
        for ordinal in (256, 557, 1664):
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Attributes'], records[ordinal]['Attributes'])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation']
                                for e in c['CuratedFixtureEvidence']))
        self.assertIn('singleton sequence', next(e['Rationale'] for e in cases[256]['CuratedFixtureEvidence'] if e['Key'] == '50'))
        self.assertIn('zero named repetitions', next(e['Rationale'] for e in cases[557]['CuratedFixtureEvidence'] if e['Key'] == '51'))
        # Output ownership must not mutate the static non-IBM pin across calls.
        cases[256]['Attributes']['SECTIONS'] = 'other'
        rebuilt, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(rebuilt['Cases'][0]['Attributes'], records[256]['Attributes'])

    def test_attribute_declaration_links_preserve_syntax_only_scope(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        all_four = [567, 568, 571, 1664]
        expected = [('52', 'AttlistDecl', all_four), ('53', 'AttDef', all_four), ('54', 'AttType', all_four),
                    ('55', 'StringType', [571, 1664]), ('56', 'TokenizedType', [567]),
                    ('57', 'EnumeratedType', [568]), ('58', 'NotationType', [568]),
                    ('59', 'Enumeration', [568]), ('60', 'DefaultDecl', all_four)]
        keys = {key for key, _, _ in expected}
        rules = [r for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in keys]
        self.assertEqual([(r['Key'], r['Name']) for r in rules], [(key, name) for key, name, _ in expected])
        for rule, (key, name, ordinals) in zip(rules, expected):
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == key and e['Name'] == name for e in c['CuratedFixtureEvidence'])], ordinals)
        for ordinal in all_four:
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Attributes'], records[ordinal]['Attributes'])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            links = {e['Key']: e for e in c['CuratedFixtureEvidence'] if e['Key'] in keys}
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation'] for e in links.values()))
            if ordinal != 1664:
                self.assertEqual(c['Catalog'], 'xmlconf/oasis/oasis.xml')
                self.assertEqual(c['Member'], 'xmlconf/oasis/' + c['Attributes']['URI'])
                self.assertNotIn('OUTPUT', c['Attributes'])
                self.assertEqual(c['Citation']['Qualification'], 'historical-or-edition-unspecified')
        self.assertIn('no token-value or entity-use', next(e['Rationale'] for e in cases[567]['CuratedFixtureEvidence'] if e['Key'] == '56'))
        self.assertIn('inert system identifiers', next(e['Rationale'] for e in cases[568]['CuratedFixtureEvidence'] if e['Key'] == '58'))
        self.assertIn('No default insertion or fixed-value enforcement', next(e['Rationale'] for e in cases[571]['CuratedFixtureEvidence'] if e['Key'] == '60'))

    def test_literal_and_reference_links_keep_internal_syntax_scope(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        expected = [('9', 'EntityValue', [256]), ('10', 'AttValue', [571, 1664]),
                    ('66', 'CharRef', [1798]), ('67', 'Reference', [256, 1798]),
                    ('68', 'EntityRef', [256]), ('70', 'EntityDecl', [256]),
                    ('71', 'GEDecl', [256]), ('73', 'EntityDef', [256])]
        keys = {key for key, _, _ in expected}
        rules = [r for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in keys]
        self.assertEqual([(r['Key'], r['Name']) for r in rules], [(key, name) for key, name, _ in expected])
        for rule, (key, name, ordinals) in zip(rules, expected):
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == key and e['Name'] == name for e in c['CuratedFixtureEvidence'])], ordinals)
        for ordinal in (256, 571, 1664, 1798):
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Attributes'], records[ordinal]['Attributes'])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation']
                                for e in c['CuratedFixtureEvidence']))
        self.assertEqual((cases[1798]['Catalog'], cases[1798]['Member']),
                         ('xmlconf/ibm/ibm_oasis_valid.xml', 'xmlconf/ibm/valid/P66/ibm66v01.xml'))
        self.assertIn('four decimal and twenty hexadecimal', next(e['Rationale'] for e in cases[1798]['CuratedFixtureEvidence'] if e['Key'] == '66'))
        self.assertIn('not ExternalID', next(e['Rationale'] for e in cases[256]['CuratedFixtureEvidence'] if e['Key'] == '73'))
        self.assertTrue(all(not r['CuratedFixtureIds'] for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in ('69', '72', '74')))
        self.assertFalse(any(e['Key'] in ('75', '76') for e in cases[256]['CuratedFixtureEvidence']))

    def test_fourth_name_links_use_historical_classes_and_lexical_contexts(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        expected = [('4', 'NameChar', [1665]), ('5', 'Name', [1664]), ('6', 'Names', [1768]),
                    ('7', 'Nmtoken', [261]), ('8', 'Nmtokens', [261]), ('84', 'Letter', [1664]),
                    ('85', 'BaseChar', [1664]), ('86', 'Ideographic', [1809]),
                    ('87', 'CombiningChar', [1810]), ('88', 'Digit', [1665]), ('89', 'Extender', [1812])]
        keys = {key for key, _, _ in expected}
        rules = [r for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in keys]
        self.assertEqual([(r['Key'], r['Name']) for r in rules], [(key, name) for key, name, _ in expected])
        for rule, (key, name, ordinals) in zip(rules, expected):
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == key and e['Name'] == name for e in c['CuratedFixtureEvidence'])], ordinals)
        for ordinal in (261, 1664, 1665, 1768, 1809, 1810, 1812):
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Attributes'], records[ordinal]['Attributes'])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertEqual(c['Citation']['Qualification'], 'section-only')
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation']
                                for e in c['CuratedFixtureEvidence']))
        self.assertEqual((cases[261]['Catalog'], cases[261]['Member']),
                         ('xmlconf/xmltest/xmltest.xml', 'xmlconf/xmltest/valid/sa/058.xml'))
        self.assertTrue(all('OUTPUT' not in cases[o]['Attributes'] for o in (1809, 1810, 1812)))
        self.assertIn('later samples are PI data', next(e['Rationale'] for e in cases[1665]['CuratedFixtureEvidence'] if e['Key'] == '4'))
        self.assertIn('not an observed delivered value', next(e['Rationale'] for e in cases[261]['CuratedFixtureEvidence'] if e['Key'] == '8'))
        self.assertIn('210 distinct non-ASCII', next(e['Rationale'] for e in cases[1810]['CuratedFixtureEvidence'] if e['Key'] == '87'))
        self.assertIn('16 distinct non-ASCII', next(e['Rationale'] for e in cases[1812]['CuratedFixtureEvidence'] if e['Key'] == '89'))

    def test_encoding_and_notation_links_are_inert_syntax_only(self):
        args = self.index_fixture()
        before = copy.deepcopy(args)
        profile, = verifier.fourth_rule_index(*args)['Profiles']
        self.assertEqual(args, before)
        cases = {c['Ordinal']: c for c in profile['Cases']}
        records = {c['Ordinal']: c for c in args[0]['Rows'][0]['Results']}
        expected = [('11', 'SystemLiteral', [568, 582]), ('12', 'PubidLiteral', [582]),
                    ('13', 'PubidChar', [582]), ('75', 'ExternalID', [568, 582]),
                    ('76', 'NDataDecl', [582]), ('80', 'EncodingDecl', [1664, 1665]),
                    ('81', 'EncName', [1664, 1665]), ('82', 'NotationDecl', [568, 582]),
                    ('83', 'PublicID', [582])]
        keys = {key for key, _, _ in expected}
        rules = [r for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in keys]
        self.assertEqual([(r['Key'], r['Name']) for r in rules], [(key, name) for key, name, _ in expected])
        for rule, (key, name, ordinals) in zip(rules, expected):
            self.assertEqual(rule['CuratedFixtureIds'], [cases[o]['Id'] for o in ordinals])
            self.assertEqual([c['Ordinal'] for c in profile['Cases'] if any(
                e['Key'] == key and e['Name'] == name for e in c['CuratedFixtureEvidence'])], ordinals)
        for ordinal in (568, 582, 1664, 1665):
            c = cases[ordinal]
            self.assertEqual(c['OrdinaryObservation'], records[ordinal])
            self.assertEqual(c['CappedObservation'], records[ordinal])
            self.assertEqual(c['Attributes'], records[ordinal]['Attributes'])
            self.assertEqual(c['Citation']['ExactRuleKeys'], [])
            self.assertTrue(all(e['Expectation'] == 'production-satisfied' and not e['RequiresValidation']
                                for e in c['CuratedFixtureEvidence']))
        self.assertEqual((cases[582]['Catalog'], cases[582]['Member']),
                         ('xmlconf/oasis/oasis.xml', 'xmlconf/oasis/p76pass1.xml'))
        self.assertNotIn('OUTPUT', cases[582]['Attributes'])
        self.assertEqual(cases[582]['Citation']['Qualification'], 'historical-or-edition-unspecified')
        self.assertIn('not the PUBLIC ExternalID alternative', next(e['Rationale'] for e in cases[582]['CuratedFixtureEvidence'] if e['Key'] == '75'))
        self.assertIn('neither entity is referenced', next(e['Rationale'] for e in cases[582]['CuratedFixtureEvidence'] if e['Key'] == '76'))
        self.assertIn('double-quoted utf-8', next(e['Rationale'] for e in cases[1664]['CuratedFixtureEvidence'] if e['Key'] == '80'))
        self.assertIn('double-quoted UTF-8', next(e['Rationale'] for e in cases[1665]['CuratedFixtureEvidence'] if e['Key'] == '80'))
        self.assertTrue(all(not r['CuratedFixtureIds'] for r in profile['Rules'] if r['Kind'] == 'production' and r['Key'] in ('30', '31', '77', '78')))

    def test_fourth_index_rejects_unbound_curated_metadata(self):
        def item(args, identity):
            return next(c for c in args[3] if c['Id'] == identity)

        def observation(args, carrier, ordinal):
            return next(c for c in args[carrier]['Rows'][0]['Results'] if c['Ordinal'] == ordinal)

        for label, mutate in (
            ('registry', lambda a: a[2]['Profiles'][-1]['Rules'][0].update(Anchor='other')),
            ('member', lambda a: item(a, 'ibm-valid-P01-ibm01v01.xml').update(InputMember='other')),
            ('attribute', lambda a: item(a, 'ibm-valid-P01-ibm01v01.xml')['Attributes'].update(SECTIONS='other')),
            ('missing', lambda a: a[0]['Rows'][0]['Results'].remove(observation(a, 0, 1664))),
            ('hash', lambda a: observation(a, 0, 1664).update(InputSha256=None)),
            ('status', lambda a: observation(a, 0, 1664).update(Status='policy-excluded')),
            ('transport', lambda a: observation(a, 1, 1664).update(Reason='other')),
            ('xmltest-member', lambda a: item(a, 'valid-sa-053').update(InputMember='xmlconf/ibm/valid/sa/053.xml')),
            ('oasis-output', lambda a: item(a, 'o-p46pass1')['Attributes'].update(OUTPUT='other')),
            ('oasis-hash', lambda a: observation(a, 1, 557).update(InputSha256=None)),
            ('version-member', lambda a: item(a, 'ibm-valid-P25-ibm25v04.xml').update(InputMember='other')),
            ('version-hash', lambda a: observation(a, 1, 1723).update(InputSha256=None)),
            ('cdata-member', lambda a: item(a, 'ibm-valid-P18-ibm18v01.xml').update(InputMember='other')),
            ('cdata-hash', lambda a: observation(a, 1, 1700).update(InputSha256=None)),
            ('notation-member', lambda a: item(a, 'o-p57pass1').update(InputMember='other')),
            ('default-hash', lambda a: observation(a, 1, 571).update(InputSha256=None)),
            ('charref-member', lambda a: item(a, 'ibm-valid-P66-ibm66v01.xml').update(InputMember='other')),
            ('charref-hash', lambda a: observation(a, 1, 1798).update(InputSha256=None)),
            ('names-member', lambda a: item(a, 'ibm-valid-P56-ibm56v07.xml').update(InputMember='other')),
            ('combining-hash', lambda a: observation(a, 1, 1810).update(InputSha256=None)),
            ('ndata-member', lambda a: item(a, 'o-p76pass1').update(InputMember='other')),
            ('ndata-hash', lambda a: observation(a, 1, 582).update(InputSha256=None))):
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
