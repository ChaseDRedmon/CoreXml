"""Small offline checks: python3 -m unittest discover -s tools/XmlConformance -p test_rule_index.py"""
import copy
from collections import Counter
import hashlib
import importlib.util
import json
import os
import zipfile
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('rule_index', Path(__file__).with_name('rule-index.py'))
index = importlib.util.module_from_spec(spec)
spec.loader.exec_module(index)

routing_spec = importlib.util.spec_from_file_location(
    'rule_routing_fixtures', Path(__file__).with_name('test_reader_routing.py'))
routing_fixtures = importlib.util.module_from_spec(routing_spec)
routing_spec.loader.exec_module(routing_fixtures)


class OwnedExceptionMetadataTests(unittest.TestCase):
    def test_marker_selects_candidate_but_not_native_type(self):
        for candidate in (False, True):
            roles = (['production-public-candidate-reader', 'System.Xml-support-not-production-parser']
                     if candidate else ['production-secure-wrapper', 'System.Xml-parser'])
            identity = dict(Engine='production', Tool=dict(Role='XmlConformance'),
                Components=[dict(Role=role) for role in roles])
            self.assertEqual(index.processing_exception_type(identity, candidate), 'System.Xml.XmlException')
            identity['OwnedExceptionType'] = 'System.Text.Xml.XmlProcessingException'
            expected = identity['OwnedExceptionType'] if candidate else 'System.Xml.XmlException'
            self.assertEqual(index.processing_exception_type(identity, candidate), expected)
            for field, wrong in (('OwnedExceptionType', None), ('OwnedExceptionType', 'System.Xml.XmlException'),
                                 ('Engine', 'native')):
                with self.subTest(candidate=candidate, field=field, wrong=wrong), self.assertRaises(ValueError):
                    index.processing_exception_type(dict(identity, **{field: wrong}), candidate)
            for position in range(3):
                changed = copy.deepcopy(identity)
                [changed['Tool'], *changed['Components']][position]['Role'] = 'other-role'
                with self.subTest(candidate=candidate, position=position), self.assertRaisesRegex(ValueError, 'roles'):
                    index.processing_exception_type(changed, candidate)

    def test_processing_categories_and_locations_remain_exact(self):
        for selected in ('System.Xml.XmlException', 'System.Text.Xml.XmlProcessingException'):
            evidence = dict(Outcome='rejected', ExceptionType=selected,
                            LineNumber=2, LinePosition=3, SourceUri='ordinary-source')
            index.validate_processing_exception(evidence, selected)
            for wrong in ('System.ArgumentException', 'OtherException',
                          'System.Xml.XmlException' if selected != 'System.Xml.XmlException'
                          else 'System.Text.Xml.XmlProcessingException'):
                with self.subTest(selected=selected, wrong=wrong), self.assertRaises(ValueError):
                    index.validate_processing_exception(dict(evidence, ExceptionType=wrong), selected)
            with self.assertRaises(ValueError):
                index.validate_processing_exception(dict(evidence, LineNumber=None), selected)
            for outcome, allowed in (('rejected', 'System.FormatException'),
                                     ('policy-excluded', 'System.NotSupportedException')):
                ordinary = dict(Outcome=outcome, ExceptionType=allowed,
                                LineNumber=None, LinePosition=None, SourceUri=None)
                index.validate_processing_exception(ordinary, selected)
                with self.assertRaises(ValueError):
                    index.validate_processing_exception(dict(ordinary, LineNumber=2), selected)


# Independent fixture oracle: reviewed original ZIP bytes, not CURATED_NAMED.
VC_FIXTURES = {
    'id04': ('dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d',
             ['id-default', 'elementvalid']),
    'id05': ('64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a', ['id-default']),
    'id08': ('3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a', ['idref']),
    'id09': ('dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f', ['idref']),
    'ibm-invalid-P60-ibm60i02.xml': (
        'b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9', ['FixedAttr']),
}


def vc_case(id, status='pass'):
    sha, _ = VC_FIXTURES[id]
    attrs = (dict(URI='invalid/P60/ibm60i02.xml', TYPE='invalid', ID=id, ENTITIES='none',
                  SECTIONS='3.3.2', OUTPUT='invalid/P60/out/ibm60i02.xml')
             if id.startswith('ibm-') else
             dict(URI=f'invalid/{id}.xml', ID=id, SECTIONS='3.3.1', TYPE='invalid'))
    if id == 'id09':
        attrs.update(ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes')
    return dict(Id=id, Attributes=attrs, Status=status,
                InputSha256=None if status == 'not-run' else sha)


def vc_links(id):
    links = [('VC', key) for key in VC_FIXTURES[id][1]]
    # IDREFS "d36 ee38" satisfies Names [6]; only ee38 lacks an ID target.
    # REC 2.3/3.3.1 makes this a validation-only value grammar, not a WFC.
    if id == 'id09':
        links.append(('production', '6'))
    # The P60 fixture declares a legal #FIXED default [60], independently of
    # the violating explicit value. DefaultDecl is local declaration syntax.
    if id == 'ibm-invalid-P60-ibm60i02.xml':
        links.append(('production', '60'))
    return links


def vc_rules():
    return [dict(Kind='VC', Key=key, Anchor=key, Name=key)
            for key in ('id-default', 'elementvalid', 'idref', 'FixedAttr')] + [
                dict(Kind='production', Key='6', Anchor='NT-Names', Name='Names'),
                dict(Kind='production', Key='60', Anchor='NT-DefaultDecl', Name='DefaultDecl')]


class RuleIndexTests(unittest.TestCase):
    def test_tracked_registry_preserves_exact_edition_inventories(self):
        # Ordered projections from the pinned dated recommendations. The
        # canonical digest also preserves the original Fifth/NS objects.
        registry = json.loads(Path(__file__).with_name('rules').joinpath('registry.json').read_bytes())
        expected = [
            ('XML10-ed5', {'production': 79, 'WFC': 12, 'VC': 26},
             '2f155711b3a5bd3a06bbc5350740ec852f8bd71c5ae8bbc7ddd99c1735da0a77'),
            ('NS10-ed3', {'production': 19, 'NSC': 4},
             '7e7c50feaa7343d437c14e747dd599ede09c78165aec7b1acd38286fddfa1b5d'),
            ('XML10-ed4', {'production': 84, 'WFC': 12, 'VC': 26},
             '1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace'),
        ]
        self.assertEqual([p['Id'] for p in registry['Profiles']], [x[0] for x in expected])
        for profile, (identity, counts, digest) in zip(registry['Profiles'], expected):
            with self.subTest(profile=identity):
                self.assertEqual(Counter(rule['Kind'] for rule in profile['Rules']), counts)
                self.assertEqual(len({(r['Kind'], r['Key']) for r in profile['Rules']}), len(profile['Rules']))
                self.assertEqual(len({r['Anchor'] for r in profile['Rules']}), len(profile['Rules']))
                self.assertEqual(hashlib.sha256(json.dumps(profile, sort_keys=True,
                    separators=(',', ':'), ensure_ascii=True).encode()).hexdigest(), digest)

    def test_fourth_inventory_does_not_expand_existing_index_targets(self):
        tracked = json.loads(Path(__file__).with_name('rules').joinpath('registry.json').read_bytes())
        fourth, = [p for p in tracked['Profiles'] if p['Id'] == 'XML10-ed4']
        matrix, registry, fingerprint = self.synthetic_fixture()
        with patch.object(index, 'FINGERPRINT', fingerprint):
            before = index.build(matrix, registry)
            registry['Profiles'].append(fourth)
            self.assertEqual(index.build(matrix, registry), before)
        archive, matrix, registry = self.candidate_fixture()
        before = index.build(matrix, registry, archive=archive)
        registry['Profiles'].append(fourth)
        self.assertEqual(index.build(matrix, registry, archive=archive), before)
        self.assertEqual([p['Id'] for p in before['Profiles']], ['XML10-ed5', 'NS10-ed3'])

    def test_finite_required_and_e15_links_never_award_validity(self):
        # Independent finite pins; metadata relevance does not adjudicate a runtime report.
        fixtures = [
            ('ibm-valid-P60-ibm60v02.xml', 'c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5', 'RequiredAttr', 'constraint-satisfied'),
            ('ibm-invalid-P60-ibm60i01.xml', '49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe', 'RequiredAttr', 'constraint-violated'),
            ('rmt-e2e-15e', '05482fd04cd5644212186a938e3fa058f87fbdb98fb1026f7c454b0876820b3b', 'elementvalid', 'constraint-satisfied'),
            ('rmt-e2e-15f', '2d257b9c68b70e2d0447b6a3890ed034b8036da9f86e7d2cef7f6884d57b0d1e', 'elementvalid', 'constraint-satisfied'),
            ('rmt-e2e-15g', '5f3a35757058984efb8d664c9d3a7d13c9fcb998d0f7968a9ea575d46bffafdc', 'elementvalid', 'constraint-violated'),
            ('rmt-e2e-15h', 'a6fc844add6b6483a3108fde489e64f1f1475b69764b600a02ae81362cf32003', 'elementvalid', 'constraint-violated'),
        ]
        for identity, sha, key, expectation in fixtures:
            pin = index.CURATED_NAMED.get(identity) or index.CURATED_PRODUCTIONS[identity]
            self.assertEqual(pin['Sha256'], sha)
            rules = [dict(Kind=r['Kind'], Key=r['Key']) for r in [pin, *pin.get('AdditionalRules', [])]]
            for status, digest in (('pass', sha), ('fail', sha), ('not-run', None)):
                case = dict(Id=identity, Attributes=copy.deepcopy(pin['CatalogAttributes']),
                            InputSha256=digest, Status=status)
                before = copy.deepcopy(case)
                evidence = index.curated(case, 'XML10-ed5', rules)
                constraint, = [e for e in evidence if e['Kind'] == 'VC' and e['Key'] == key]
                self.assertEqual(constraint['Expectation'], expectation)
                self.assertTrue(constraint['RequiresValidation'])
                self.assertEqual(constraint['InputHashMatched'], digest is not None)
                self.assertNotIn('Status', constraint)
                self.assertNotIn('Adjudication', constraint)
                self.assertEqual(case, before)
                with self.assertRaisesRegex(ValueError, 'rule missing'):
                    index.curated(case, 'XML10-ed5', [r for r in rules if (r['Kind'], r['Key']) != ('VC', key)])

    def test_strict_brackets(self):
        self.assertEqual(index.references('2.3 [4a][10] [77, 78]'), ['4a', '10', '77', '78'])
        for raw in ('[4-8]', '[E2]', '[04]', '[[4]]', '[4', '[4,]', '[4 5]'):
            self.assertIsNone(index.references(raw), raw)
        self.assertEqual(index.references('B. 2.3'), [])

    def test_citation_not_behavior(self):
        attrs = {'SECTIONS': '4.3.3 [84]', 'RECOMMENDATION': 'XML1.0'}
        result = index.citation(attrs, 'XML10-ed5', {'84'})
        self.assertEqual(result['Qualification'], 'historical-or-edition-unspecified')
        self.assertEqual(result['OriginalEditionNames'], {'84': 'Letter'})
        self.assertEqual(result['ExactRuleKeys'], [])
        attrs.update(SECTIONS='2.3 [4a]', EDITION='5')
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a'})['ExactRuleKeys'], [])
        attrs['SECTIONS'] = '[4a][5]'
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a', '5'})['Qualification'],
                         'historical-or-edition-unspecified')
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a'})['Qualification'],
                         'historical-or-edition-unspecified')
        attrs['VERSION'] = '1.1'
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a'})['ExactRuleKeys'], [])

    def test_actual_ambiguous_citation_attributes(self):
        for number, key in ((140, '4'), (141, '5')):
            attrs = dict(NAMESPACE='yes', RECOMMENDATION='XML1.0-errata4e', TYPE='invalid',
                         ENTITIES='none', ID=f'invalid-sa-{number}', URI=f'{number}.xml',
                         SECTIONS=f'2.3 [{key}]', EDITION='5', VERSION='1.0')
            result = index.citation(attrs, 'XML10-ed5', {'4', '5'})
            self.assertEqual(result['Qualification'], 'historical-or-other-recommendation')
            self.assertEqual(result['ExactRuleKeys'], [])
        for profile, family in (('XML10-ed5', 'XML1.0'), ('NS10-ed3', 'NS1.0')):
            for suffix in ('-errata4e', '-other', 'garbage', ' '):
                attrs = dict(SECTIONS='[4]', RECOMMENDATION=family + suffix, EDITION='5')
                self.assertEqual(index.citation(attrs, profile, {'4'})['Qualification'],
                                 'historical-or-other-recommendation')

    def test_curated_transport_identity_and_no_behavior_invention(self):
        rules = [{'Kind': 'production', 'Key': key} for key in ('1', '42', '80', '81')]
        self.assertEqual(len(index.CURATED_TRANSPORT), 5)
        for id, (sha, key, _) in index.CURATED_TRANSPORT.items():
            for status in ('pass', 'policy-excluded', 'not-run'):
                case = dict(Id=id, InputSha256=None if status == 'not-run' else sha, Status=status)
                evidence = index.curated(case, 'XML10-ed5', rules)
                self.assertEqual(evidence[0]['Key'], key)
                self.assertEqual(evidence[0]['InputHashMatched'], status != 'not-run')
                self.assertNotIn('Status', evidence[0])
                self.assertNotIn('Diagnostic', evidence[0])
                self.assertEqual(index.curated(case, 'NS10-ed3', rules), [])
            other_sha = next(pin[0] for pin in index.CURATED_TRANSPORT.values() if pin[0] != sha)
            for wrong_sha in ('0' * 64, other_sha):
                case['InputSha256'] = wrong_sha
                with self.assertRaisesRegex(ValueError, 'hash mismatch'):
                    index.curated(case, 'XML10-ed5', rules)
            case['InputSha256'] = sha
            with self.assertRaisesRegex(ValueError, 'rule missing'):
                index.curated(case, 'XML10-ed5', [])

    def test_named_constraints_identity_controls_and_validity_boundary(self):
        historical_wfc = [f'ibm-not-wf-P68-ibm68n{n:02d}.xml' for n in (4, 5, 7)] + [
            f'not-wf-sa-{n:03d}' for n in (72, 73, 76, 77, 78, 180)]
        self.assertEqual(len(historical_wfc), 9)
        for identity in historical_wfc:
            self.assertEqual((index.CURATED_NAMED[identity]['Kind'], index.CURATED_NAMED[identity]['Key']),
                             ('WFC', 'wf-entdeclared'))
        for id, pin in index.CURATED_NAMED.items():
            rules = [*pin.get('AdditionalRules', []),
                     {'Kind': pin['Kind'], 'Key': pin['Key'], 'Name': 'Entity Declared'},
                     {'Kind': 'VC' if pin['Kind'] == 'WFC' else 'WFC',
                      'Key': pin['Key'], 'Name': 'Entity Declared'}]
            for status in ('pass', 'fail', 'policy-excluded', 'not-run'):
                case = dict(Id=id, Attributes=dict(pin['CatalogAttributes']), Status=status,
                            InputSha256=None if status == 'not-run' else pin['Sha256'])
                before = index.encode(case)
                evidence = index.curated(case, pin['Profile'], rules)[0]
                self.assertEqual(index.encode(case), before)
                self.assertEqual((evidence['Kind'], evidence['Key']), (pin['Kind'], pin['Key']))
                self.assertEqual(evidence.get('RequiresValidation', False),
                                 pin['Kind'] == 'VC' or pin.get('RequiresValidation') is True)
                self.assertNotIn('Status', evidence)
                self.assertNotIn('Diagnostic', evidence)
                self.assertEqual(evidence['InputHashMatched'], status != 'not-run')
            case['InputSha256'] = '0' * 64
            with self.assertRaisesRegex(ValueError, 'hash mismatch'):
                index.curated(case, pin['Profile'], rules)
            case['InputSha256'] = pin['Sha256']
            with self.assertRaisesRegex(ValueError, 'rule missing'):
                index.curated(case, pin['Profile'], rules[1:])
            case['Attributes']['TYPE'] = 'valid' if pin['CatalogAttributes']['TYPE'] != 'valid' else 'not-wf'
            with self.assertRaisesRegex(ValueError, 'metadata mismatch'):
                index.curated(case, pin['Profile'], rules)
            other = 'NS10-ed3' if pin['Profile'] == 'XML10-ed5' else 'XML10-ed5'
            self.assertEqual(index.curated(case, other, rules), [])
        for identity, suffix, category, sections, sha, expectation in (
            ('rmt-ns10-034', '034', 'invalid', 'NE05',
             'f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719',
             'processor-must-not-treat-as-fatal-error'),
            ('ht-ns10-047', '047', 'valid', 'NE03',
             '9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119', 'constraint-satisfied'),
            ('ht-ns10-048', '048', 'valid', 'NE03',
             '6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986', 'constraint-satisfied')):
            attrs = dict(RECOMMENDATION='NS1.0', SECTIONS=sections, URI=suffix + '.xml', ID=identity, TYPE=category)
            pin = index.CURATED_NAMED[identity]
            self.assertEqual((pin['Member'], pin['Catalog'], pin['Sha256'], pin['CatalogAttributes']),
                ('xmlconf/eduni/namespaces/1.0/' + suffix + '.xml',
                 'xmlconf/eduni/namespaces/1.0/rmt-ns10.xml', sha, attrs))
            for observed in (None, sha):
                case = dict(Id=identity, Attributes=attrs, Status='not-run' if observed is None else 'pass', InputSha256=observed)
                evidence, = index.curated(case, 'NS10-ed3', [dict(Kind='NSC', Key='xmlReserved')])
                self.assertEqual((evidence['Kind'], evidence['Key'], evidence['Expectation']),
                                 ('NSC', 'xmlReserved', expectation))
                self.assertFalse(evidence['RequiresValidation'])
                self.assertEqual(evidence['InputHashMatched'], observed is not None)
                self.assertEqual(index.curated(case, 'XML10-ed5', []), [])
                self.assertEqual(index.citation(attrs, 'NS10-ed3', set())['ExactRuleKeys'], [])
                with self.assertRaisesRegex(ValueError, 'rule missing'):
                    index.curated(case, 'NS10-ed3', [])

    def test_vc_links_independent_oracle_and_observation_boundary(self):
        for id, (_, keys) in VC_FIXTURES.items():
            pin = index.CURATED_NAMED[id]
            self.assertEqual((pin['Profile'], pin['Kind'], pin['Key']),
                             ('XML10-ed5', 'VC', keys[0]))
            additional = pin.get('AdditionalRules', [])
            self.assertEqual([(r['Kind'], r['Key']) for r in additional], vc_links(id)[1:])
            for rule in [pin, *additional]:
                self.assertEqual(rule['Expectation'],
                                 'production-satisfied' if rule['Kind'] == 'production' else 'constraint-violated')
                self.assertTrue(rule['Rationale'].strip())
            for status in ('pass', 'fail', 'policy-excluded', 'not-run'):
                with self.subTest(id=id, status=status):
                    case = vc_case(id, status)
                    before = copy.deepcopy(case)
                    evidence = index.curated(case, 'XML10-ed5', vc_rules())
                    self.assertEqual([(e['Kind'], e['Key']) for e in evidence], vc_links(id))
                    self.assertEqual(case, before)
                    for e in evidence:
                        requires_validation = (e['Kind'] == 'VC' or
                                               (id == 'id09' and e['Kind'] == 'production' and e['Key'] == '6'))
                        self.assertEqual(e.get('RequiresValidation', False), requires_validation)
                        self.assertEqual(e['Expectation'],
                                         'production-satisfied' if e['Kind'] == 'production' else 'constraint-violated')
                        if e['Kind'] == 'production':
                            self.assertEqual(e['Claim'],
                                'Reviewed fixture relevance only; nonvalidating observations cannot prove validity.'
                                if requires_validation else
                                'Reviewed fixture relevance only; not general rule conformance or an execution verdict.')
                        self.assertEqual(e['InputHashMatched'], status != 'not-run')
                        self.assertEqual(e['CatalogAttributes'], before['Attributes'])
                        self.assertNotIn('Status', e)
                        self.assertNotIn('Diagnostic', e)
                    self.assertEqual(index.curated(case, 'NS10-ed3', vc_rules()), [])
            for kind, key in vc_links(id):
                rules = [r for r in vc_rules() if (r['Kind'], r['Key']) != (kind, key)]
                with self.assertRaisesRegex(ValueError, 'rule missing'):
                    index.curated(vc_case(id), 'XML10-ed5', rules)
                rules.append(dict(Kind='WFC', Key=key))
                with self.assertRaisesRegex(ValueError, 'rule missing'):
                    index.curated(vc_case(id), 'XML10-ed5', rules)
            case = vc_case(id)
            case['InputSha256'] = '0' * 64
            with self.assertRaisesRegex(ValueError, 'hash mismatch'):
                index.curated(case, 'XML10-ed5', vc_rules())
            for field in vc_case(id)['Attributes']:
                case = vc_case(id)
                case['Attributes'][field] += '-wrong'
                with self.assertRaisesRegex(ValueError, 'metadata mismatch'):
                    index.curated(case, 'XML10-ed5', vc_rules())

    def synthetic_fixture(self):
        # Exercise report wiring only: synthetic provenance assertions are not authentication.
        cases = [vc_case(id) for id in VC_FIXTURES]
        cases += [dict(Id=f'synthetic-{i}', Attributes={}, Status='not-run', InputSha256=None)
                  for i in range(2585 - len(cases))]
        for ordinal, case in enumerate(cases, 1):
            case.update(Ordinal=ordinal, ExecutionStatus='pass' if case['InputSha256'] else 'not-run',
                        CoverageStatus='applicable' if case['InputSha256'] else 'not-applicable',
                        CoverageReason='synthetic', Reason='synthetic')
        axes = dict(Xml='XML10-ed5', Namespaces='NS10-ed3', Validation='nonvalidating',
                    NamespaceProcessing='aware', Dtd='internal-allowed', ExternalResolution='denied',
                    Source='retained-local-snapshot-bytes',
                    Transport='original-byte-stream-bom-and-declaration', CompleteProfile=False)
        matrix = dict(Mode='edition-matrix', Engine='production', Transport='Stream',
                      ProcessingAxes=axes, ManifestSha256=index.MANIFEST,
                      Baseline=dict(IdentityVerified=True, HistoricalIdentity=dict(
                          IdentityVerified=True, OrderedIdsVerified=True, EffectiveTestAttributesVerified=True)),
                      EngineIdentity=dict(Engine='production', Components=[], Tool=dict(
                          Sha256='0' * 64, HashStatus='observed-on-disk-file-not-verified-loaded-image')),
                      Provenance=dict(ArchiveSha256=index.ARCHIVE, MatchesPinnedArchive=True,
                                      SelectedSnapshotVerified=True, SelectedSnapshot=dict(
                                          Verified=True, Members=[dict(Member=id, Bytes=1, Sha256=sha)
                                                                  for id, (sha, _) in VC_FIXTURES.items()])),
                      Rows=[dict(Profile=dict(Id=target, ProcessingCombination='XML10-ed5/NS10-ed3',
                                              RecommendationUri=uri), Results=copy.deepcopy(cases))
                            for target, uri in index.TARGETS.items()])
        registry = dict(Profiles=[dict(Id=target, RecommendationUri=uri,
                                      SourceSha256=index.NAMED_SOURCES[target],
                                      Rules=vc_rules() if target == 'XML10-ed5' else
                                      [dict(Kind='NSC', Key='synthetic', Name='synthetic', Anchor='synthetic')])
                                 for target, uri in index.TARGETS.items()])
        for case in matrix['Rows'][1]['Results']:
            case.update(InputSha256=None, Status='not-applicable', ExecutionStatus='not-run',
                        CoverageStatus='not-applicable')
        fingerprint = index.digest(index.encode([[c['Id'], c['Attributes']] for c in cases]))
        return matrix, registry, fingerprint

    def test_vc_forward_and_reverse_report_synthetic_fixture(self):
        matrix, registry, fingerprint = self.synthetic_fixture()
        before = copy.deepcopy(matrix)
        with patch.object(index, 'FINGERPRINT', fingerprint):
            report = index.build(matrix, registry)
        self.assertEqual(matrix, before)
        self.assertEqual(report['ProcessingAxes']['Validation'], 'nonvalidating')
        profile = report['Profiles'][0]
        for case in profile['Cases'][:len(VC_FIXTURES)]:
            self.assertEqual([(e['Kind'], e['Key']) for e in case['CuratedFixtureEvidence']],
                             vc_links(case['Id']))
            self.assertEqual(case['Citation']['RawSections'], vc_case(case['Id'])['Attributes']['SECTIONS'])
            self.assertEqual(case['Citation']['ExactRuleKeys'], [])
            self.assertEqual(case['Observation']['Status'], 'pass')
        for rule in profile['Rules']:
            self.assertEqual(rule['ExplicitCitationIds'], [])
            self.assertEqual(rule['CuratedFixtureIds'],
                             [id for id in VC_FIXTURES if (rule['Kind'], rule['Key']) in vc_links(id)])
        self.assertTrue(all(not c['CuratedFixtureEvidence'] for c in report['Profiles'][1]['Cases']))
        duplicate_registry = copy.deepcopy(registry)
        duplicate_registry['Profiles'][0]['Rules'].append(copy.deepcopy(vc_rules()[0]))
        with patch.object(index, 'FINGERPRINT', fingerprint):
            with self.assertRaisesRegex(ValueError, 'duplicate rule'):
                index.build(matrix, duplicate_registry)

    def test_all_production_source_links_null_hash_and_tamper_controls(self):
        for identity, production_pin in index.CURATED_PRODUCTIONS.items():
            # Existing named primary takes precedence (notably P56 i12); keep its ordered links.
            pin = index.CURATED_NAMED.get(identity, production_pin)
            links = [pin, *pin.get('AdditionalRules', [])]
            rules = [dict(Kind=p['Kind'], Key=p['Key']) for p in links]
            for sha in (None, pin['Sha256']):
                case = dict(Id=identity, Attributes=copy.deepcopy(pin['CatalogAttributes']),
                            InputSha256=sha, Status='not-run' if sha is None else 'pass')
                before = copy.deepcopy(case)
                evidence = index.curated(case, pin['Profile'], rules)
                self.assertEqual(case, before)
                self.assertEqual([(e['Kind'], e['Key'], e['Expectation']) for e in evidence],
                                 [(p['Kind'], p['Key'], p['Expectation']) for p in links])
                for e, p in zip(evidence, links):
                    self.assertEqual(e['InputHashMatched'], sha is not None)
                    self.assertEqual(e.get('RequiresValidation', False),
                                     p['Kind'] == 'VC' or p.get('RequiresValidation') is True)
                    self.assertNotIn('Status', e)
                    self.assertNotIn('Diagnostic', e)
            case['InputSha256'] = '0' * 64
            with self.subTest(identity=identity), self.assertRaisesRegex(ValueError, 'hash mismatch'):
                index.curated(case, pin['Profile'], rules)
            case['InputSha256'] = pin['Sha256']
            for pair in rules:
                with self.assertRaisesRegex(ValueError, 'rule missing'):
                    index.curated(case, pin['Profile'], [p for p in rules if p != pair])
            case['Attributes']['TYPE'] = 'tampered'
            with self.assertRaisesRegex(ValueError, 'metadata mismatch'):
                index.curated(case, pin['Profile'], rules)

    def test_status_hash_family_and_coverage_boundaries(self):
        matrix, registry, fingerprint = self.synthetic_fixture()
        for status, sha, execution, coverage, family, accepted in (
                ('applicable', None, 'not-run', 'applicable', 'XML1.0', True),
                ('not-evaluated', None, 'not-run', 'applicable', 'XML1.0', True),
                ('pass', None, 'not-run', 'applicable', 'XML1.0', False),
                ('fail', None, 'not-run', 'applicable', 'XML1.0', False),
                ('applicable', VC_FIXTURES['id04'][0], 'pass', 'applicable', 'XML1.0', False),
                ('not-evaluated', VC_FIXTURES['id04'][0], 'indeterminate', 'applicable', 'XML1.0', False),
                ('pass', VC_FIXTURES['id04'][0], 'pass', 'not-applicable', 'XML1.0', False),
                ('pass', VC_FIXTURES['id04'][0], 'pass', 'applicable', 'NS1.0', False),
                ('not-evaluated', None, 'not-run', 'applicable', 'NS1.0', False),
                ('harness-error', None, 'not-run', 'applicable', 'XML1.0', True),
                ('harness-error', VC_FIXTURES['id04'][0], 'indeterminate', 'applicable', 'XML1.0', True)):
            # Build, not just the helper: constraints apply even without --archive.
            candidate = copy.deepcopy(matrix)
            for row in candidate['Rows']:
                row['Results'][0]['Attributes']['RECOMMENDATION'] = family
            candidate['Rows'][0]['Results'][0].update(Status=status, InputSha256=sha,
                ExecutionStatus=execution, CoverageStatus=coverage)
            fp = index.digest(index.encode([[c['Id'], c['Attributes']] for c in candidate['Rows'][0]['Results']]))
            with self.subTest(status=status, sha=sha, coverage=coverage, family=family), patch.object(index, 'FINGERPRINT', fp):
                if accepted:
                    report = index.build(candidate, registry)
                    self.assertEqual(report['Profiles'][0]['Cases'][0]['Observation']['InputSha256'], sha)
                else:
                    with self.assertRaises(ValueError):
                        index.build(candidate, registry)

    def archive_inventory(self):
        archive = Path(os.environ.get('STX_NAMESPACE_COPY_ARCHIVE',
            '/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip'))
        if not archive.is_file():
            self.skipTest('shared pinned original ZIP unavailable')
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(),
                         'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb')
        spec = importlib.util.spec_from_file_location('original_catalog', Path(__file__).with_name('verify-canonical-corpus.py'))
        catalog = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(catalog)
        with zipfile.ZipFile(archive) as source:
            inventory = catalog.catalog(source)
        self.assertEqual(len(inventory), 2585)
        self.assertEqual(len({c['Id'] for c in inventory}), 2585)
        self.assertEqual(index.digest(index.encode([[c['Id'], c['Attributes']] for c in inventory])),
                         '453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77')
        return archive, inventory

    def archive_matrix(self):
        archive, inventory = self.archive_inventory()
        matrix, registry, _ = self.synthetic_fixture()
        matrix['AppliedOverlay'] = dict(Correction=dict(ManifestSha256=index.MANIFEST,
            FromBaseUri='eduni/namespaces/misc/', ToBaseUri='eduni/misc/',
            Reason='The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, '
                   'but the eduni-misc entity and all nine inputs reside in eduni/misc/. '
                   'Change only xml:base in memory.'),
            CaseIds=[f'hst-bh-{i:03d}' for i in range(1, 7)] + [f'hst-lhs-{i:03d}' for i in range(7, 10)])
        matrix['Provenance']['SelectedSnapshot']['Members'] = []
        for row in matrix['Rows']:
            row['Results'] = [dict(Id=c['Id'], Attributes=c['Attributes'], Ordinal=i, Status='not-run',
                InputSha256=None, ExecutionStatus='not-run', CoverageStatus='not-applicable',
                CoverageReason='static inventory only', Reason='no execution') for i, c in enumerate(inventory, 1)]
        return archive, inventory, matrix

    def candidate_fixture(self):
        """Synthetic observations, real catalog/ZIP binding; never parser evidence.

        Reuse the transport tests' full profile schema, not their invented catalog,
        patched fingerprint or synthetic binder. Only three ordinary observations
        are supplied; all remaining original identities stay unexecuted.
        """
        archive, inventory, original = self.archive_matrix()
        spec = importlib.util.spec_from_file_location('transport_test_helpers',
            Path(__file__).with_name('test_compare_production_transports.py'))
        helpers = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(helpers)
        matrix, _, _ = helpers.CompleteSyntheticMatrixTests().reports(candidate=True)
        matrix.update(AppliedOverlay=original['AppliedOverlay'], BehaviorSelection='all-applicable',
                      SelectedCases=[], Executions=3, ReservedWork=50331648)
        # Independent expectations, not outcomes derived by the validator or a parser.
        observations = {
            'id04': ('xmlconf/sun/invalid/id04.xml', VC_FIXTURES['id04'][0], 'pass', 'pass',
                     dict(Outcome='accepted-to-eof', ExceptionType=None, LineNumber=None,
                          LinePosition=None, SourceUri=None)),
            'id05': ('xmlconf/sun/invalid/id05.xml', VC_FIXTURES['id05'][0], 'fail', 'mismatch',
                     dict(Outcome='rejected', ExceptionType='System.Xml.XmlException',
                          LineNumber=2, LinePosition=3, SourceUri=None)),
            'rmt-e3e-13': ('xmlconf/eduni/errata-3e/E13.xml',
                '40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14',
                'policy-excluded', 'policy-excluded', dict(Outcome='policy-excluded',
                    ExceptionType='System.NotSupportedException', LineNumber=None,
                    LinePosition=None, SourceUri=None)),
        }
        with zipfile.ZipFile(archive) as source:
            members = []
            for name in sorted(['xmlconf/xmlconf.xml', *(o[0] for o in observations.values())]):
                raw = source.read(name)
                members.append(dict(Member=name, Bytes=len(raw), Sha256=hashlib.sha256(raw).hexdigest()))
        snapshot = matrix['Provenance']['SelectedSnapshot']
        snapshot.update(Members=members, Files=4, Bytes=sum(m['Bytes'] for m in members), ArchiveMembers=3697)
        matrix['SnapshotBytes'] = snapshot['Bytes']

        def summary(cases):
            statuses = Counter(c['Status'] for c in cases)
            attempted = sum(c['InputSha256'] is not None for c in cases)
            return dict(matrix['ReportAcceptance'], Total=len(cases), Attempted=attempted,
                Mismatch=statuses['fail'], Unverified=0, Excluded=statuses['policy-excluded'],
                NotRun=statuses['not-run'], HarnessErrors=0,
                Acceptance='mismatch-or-harness-error' if statuses['fail'] else
                           'bounded-observations-only' if attempted else 'not-run')

        for row in matrix['Rows']:
            xml = row['Profile']['Id'] == 'XML10-ed5'
            row['Results'] = []
            for ordinal, entry in enumerate(inventory, 1):
                case = dict(Id=entry['Id'], Attributes=copy.deepcopy(entry['Attributes']), Ordinal=ordinal,
                    Status='not-run', ExecutionStatus='not-run', CoverageStatus='not-applicable',
                    CoverageReason='Synthetic report control only', Reason='No parser execution',
                    InputSha256=None, OriginalCoverageStatus=None, OriginalCoverageReason=None,
                    ProductionEvaluation=None)
                if xml and entry['Id'] in observations:
                    member, sha, status, execution, evidence = observations[entry['Id']]
                    self.assertEqual(entry['InputMember'], member)
                    self.assertEqual(entry['Attributes']['TYPE'], 'invalid')
                    self.assertEqual(next(m['Sha256'] for m in members if m['Member'] == member), sha)
                    case.update(Status=status, ExecutionStatus=execution, InputSha256=sha,
                        CoverageStatus='applicable',
                        Reason='Invented schema observation; not empirical acceptance',
                        ProductionEvaluation=copy.deepcopy(evidence))
                row['Results'].append(case)
            row['Counts'] = dict(Counter(c['Status'] for c in row['Results']))
            row['ReportAcceptance'] = summary(row['Results'])
        matrix['ReportAcceptance'] = summary([c for row in matrix['Rows'] for c in row['Results']])
        pins = {**index.CURATED_PRODUCTIONS, **index.CURATED_NAMED}
        registry = dict(Profiles=[])
        for target, uri in index.TARGETS.items():
            pairs = {(link['Kind'], link['Key']) for pin in pins.values() if pin['Profile'] == target
                     for link in (pin, *pin.get('AdditionalRules', []))}
            if target == 'XML10-ed5':
                pairs.update(('production', key) for _, key, _ in index.CURATED_TRANSPORT.values())
            registry['Profiles'].append(dict(Id=target, RecommendationUri=uri,
                SourceSha256=index.NAMED_SOURCES[target], Rules=[dict(Kind=kind, Key=key,
                    Name=key, Anchor=key) for kind, key in sorted(pairs)]))
        return archive, matrix, registry

    def test_candidate_api_and_cli_real_binding_synthetic_observations(self):
        archive, matrix, registry = self.candidate_fixture()
        before = copy.deepcopy(matrix)
        report = index.build(matrix, registry, archive=archive)
        self.assertEqual(matrix, before)
        self.assertEqual(report['ProductionPolicy'], matrix['ProductionPolicy'])
        self.assertIs(report['ProductionStructuredOutcomes'], True)
        self.assertEqual(report['Baseline'], dict(ExpectedCases=2585, ActualCases=2585,
            CountMatches=True, IdentityVerified=False, HistoricalIdentity=None, TransitionLedger=None))
        self.assertIs(report['ProductionPolicy']['CompleteProfile'], False)
        self.assertIs(report['EngineIdentity']['VerifiedSourceBinaryProvenance'], False)
        self.assertEqual(report['ArchiveBinding']['SelectedSnapshot'], matrix['Provenance']['SelectedSnapshot'])
        for profile, bound in zip(report['Profiles'], report['ArchiveBinding']['Profiles']):
            originals = next(r['Results'] for r in matrix['Rows'] if r['Profile']['Id'] == profile['Id'])
            expected_ids = [c['Id'] for c in originals if c['InputSha256'] is not None]
            self.assertEqual(bound['Id'], profile['Id'])
            self.assertEqual([b['Id'] for b in bound['Bindings']], expected_ids)
            for binding in bound['Bindings']:
                original = originals[binding['Ordinal'] - 1]
                self.assertEqual(binding['Id'], original['Id'])
                self.assertEqual(binding['CatalogInputMember'], binding['Member'])
                self.assertEqual({k: binding[k] for k in ('Member', 'Bytes', 'Sha256')}, next(
                    m for m in matrix['Provenance']['SelectedSnapshot']['Members'] if m['Member'] == binding['Member']))
            for identity in expected_ids:
                actual = next(c for c in profile['Cases'] if c['Id'] == identity)
                original = next(c for c in originals if c['Id'] == identity)
                self.assertEqual(actual['ProductionEvaluation'], original['ProductionEvaluation'])
                self.assertIsNone(actual['ProductionEvaluation']['SourceUri'])
                self.assertEqual(actual['Observation']['Status'], original['Status'])
            e13 = next(c for c in profile['Cases'] if c['Id'] == 'rmt-e3e-13')
            if profile['Id'] == 'XML10-ed5':
                self.assertEqual(e13['Observation']['Status'], 'policy-excluded')
                self.assertEqual(e13['ProductionEvaluation']['Outcome'], 'policy-excluded')
            else:
                self.assertEqual(e13['Observation']['Status'], 'not-run')
                self.assertIsNone(e13['ProductionEvaluation'])
        # Real file loading, CLI argument handling, validation and exclusive output;
        # no subprocess, parser, fingerprint replacement or binder mocking.
        with tempfile.TemporaryDirectory() as root:
            paths = [Path(root) / name for name in ('matrix.json', 'registry.json', 'report.json')]
            paths[0].write_text(json.dumps(matrix))
            paths[1].write_text(json.dumps(registry))
            argv = ['rule-index', '--matrix', str(paths[0]), '--registry', str(paths[1]),
                    '--output', str(paths[2]), '--archive', str(archive)]
            with patch('sys.argv', argv):
                index.main()
            actual = json.loads(paths[2].read_text())
            self.assertEqual(actual.pop('Inputs'), dict(MatrixSha256=hashlib.sha256(paths[0].read_bytes()).hexdigest(),
                RegistrySha256=hashlib.sha256(paths[1].read_bytes()).hexdigest()))
            self.assertEqual(actual, report)

    def test_marked_owned_index_preserves_routing_and_requires_current_policy(self):
        # MatrixEngineIdentity.Capture("production") and CandidateProductionPolicy:
        # actual assembly names, not role-as-name placeholders or verifier constants.
        archive, matrix, registry = self.candidate_fixture()
        matrix.update(routing_fixtures.matrix_fixture('owned'))
        matrix['ProductionPolicy'].pop('UseNativeReader')
        matrix['ProductionPolicy']['ReaderBackend'] = 'owned-core-reader'
        for row in matrix['Rows']:
            for case in row['Results']:
                evidence = case['ProductionEvaluation']
                if evidence is not None and evidence['Outcome'] == 'rejected':
                    evidence['ExceptionType'] = 'System.Text.Xml.XmlProcessingException'
        before = copy.deepcopy(matrix)
        report = index.build(matrix, registry, archive=archive)
        self.assertEqual(matrix, before)
        for key in ('RoutingContract', 'EngineLabelSemantics', 'EngineIdentity', 'ProductionPolicy'):
            self.assertEqual(report[key], matrix[key])
        rejected = next(c for c in report['Profiles'][0]['Cases'] if c['Id'] == 'id05')
        self.assertEqual(rejected['ProductionEvaluation']['ExceptionType'],
                         'System.Text.Xml.XmlProcessingException')
        for legacy, backend in ((False, None), (True, 'owned-core-reader'),
                                (True, None), (False, 'nonshipping-historical-native-reader')):
            changed = copy.deepcopy(matrix)
            policy = changed['ProductionPolicy']
            policy.pop('ReaderBackend')
            if backend is not None:
                policy['ReaderBackend'] = backend
            if legacy:
                policy['UseNativeReader'] = False
            with self.subTest(legacy=legacy, backend=backend), self.assertRaisesRegex(ValueError, 'candidate policy'):
                index.build(changed, registry, archive=archive)
        for path, wrong in ((('EngineIdentity', 'Components', 0, 'Name'), 'production-public-candidate-reader'),
                            (('EngineIdentity', 'Components', 0, 'Role'), 'production-public-event-reader'),
                            (('EngineIdentity', 'Engine'), 'native')):
            changed = copy.deepcopy(matrix)
            owner = changed
            for key in path[:-1]:
                owner = owner[key]
            owner[path[-1]] = wrong
            with self.subTest(path=path), self.assertRaises(ValueError):
                index.build(changed, registry, archive=archive)
        changed = copy.deepcopy(matrix)
        changed.pop('RoutingContract')
        with self.assertRaisesRegex(ValueError, 'without routing contract'):
            index.build(changed, registry, archive=archive)

    def test_marked_historical_index_and_archived_unmarked_distinction(self):
        matrix, registry, fingerprint = self.synthetic_fixture()
        with patch.object(index, 'FINGERPRINT', fingerprint):
            archived = index.build(matrix, registry)
            self.assertNotIn('RoutingContract', archived)
            self.assertNotIn('EngineLabelSemantics', archived)
            self.assertEqual(archived['EngineIdentity'], matrix['EngineIdentity'])
            matrix.update(routing_fixtures.matrix_fixture('historical'))
            before = copy.deepcopy(matrix)
            report = index.build(matrix, registry)
            self.assertEqual(matrix, before)
            for key in ('RoutingContract', 'EngineLabelSemantics', 'EngineIdentity'):
                self.assertEqual(report[key], matrix[key])
            self.assertNotIn('ProductionPolicy', report)
            self.assertEqual(report['Profiles'], archived['Profiles'])
            for route in ('owned', 'event'):
                changed = copy.deepcopy(matrix)
                changed['EngineIdentity'] = routing_fixtures.identity_fixture(route)
                with self.subTest(route=route), self.assertRaises(ValueError):
                    index.build(changed, registry)
            changed = copy.deepcopy(matrix)
            changed.pop('RoutingContract')
            changed.pop('EngineLabelSemantics')
            with self.assertRaisesRegex(ValueError, 'historical component without routing contract'):
                index.build(changed, registry)
            changed = copy.deepcopy(matrix)
            changed['EngineIdentity']['Components'][0]['Sha256'] = 'a' * 64
            with self.assertRaisesRegex(ValueError, 'guard/tool identity mismatch'):
                index.build(changed, registry)

    def test_candidate_requires_archive_without_output(self):
        matrix = dict(ProductionPolicy={})
        with self.assertRaisesRegex(ValueError, 'requires a real pinned archive'):
            index.build(matrix, {})
        with tempfile.TemporaryDirectory() as root:
            output = Path(root) / 'refused.json'
            argv = ['rule-index', '--matrix', 'unused', '--registry', 'unused', '--output', str(output)]
            with patch('sys.argv', argv), patch.object(index, 'load', side_effect=[(matrix, '0' * 64), ({}, '0' * 64)]):
                with self.assertRaisesRegex(ValueError, 'requires a real pinned archive'):
                    index.main()
            self.assertFalse(output.exists())

    def test_candidate_schema_binding_and_structured_refusals_leave_no_output(self):
        archive, matrix, registry = self.candidate_fixture()
        snapshot = ('Provenance', 'SelectedSnapshot')
        rejected = next(i for i, c in enumerate(matrix['Rows'][4]['Results']) if c['Id'] == 'id05')
        case = ('Rows', 4, 'Results', rejected)
        evidence = (*case, 'ProductionEvaluation')
        changes = [
            ((*snapshot, 'ArchiveMembers'), 3697.0),
            ((*snapshot, 'Files'), 4.0),
            ((*snapshot, 'Bytes'), float(matrix['SnapshotBytes'])),
            ((*snapshot, 'Members', 0, 'Sha256'), '0' * 64),
            (('ProcessingAxes', 'Validation'), 'validating'),
            (('ProcessingAxes', 'Transport'), 'original-byte-stream-bom-and-declaration'),
            (('ProductionPolicy', 'ExternalResolution'), 'allowed'),
            (('EngineIdentity', 'Components', 0, 'Role'), 'production-secure-wrapper'),
            (('ExecutionLimit',), 3),
            (('Transport',), 'Stream'),
            (('Transport',), 'Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16'),
            (('ProductionDecodedPolicy',), {}),
            (('DecodedPolicy',), {}),
            (('BehaviorSelection',), 'selected-ids'),
            (('Baseline', 'IdentityVerified'), True),
            ((*case, 'Attributes', 'URI'), 'changed-original.xml'),
            ((*case, 'Attributes', 'TYPE'), 'not-wf'),
            ((*case, 'Ordinal'), rejected + 2),
            ((*case, 'InputSha256'), '0' * 64),
            ((*case, 'InputSha256'), None),
            ((*evidence, 'Outcome'), 'unknown'),
            (('status-disagreement',), None),
            # Invalid documents can be accepted by a nonvalidating reader; rejection
            # is a mismatch here. The fixture must not turn TYPE=invalid into not-wf.
            ((*case, 'ProductionEvaluation'), dict(Outcome='accepted-to-eof', ExceptionType=None,
                LineNumber=None, LinePosition=None, SourceUri=None)),
            ((*evidence, 'InputSha256'), VC_FIXTURES['id05'][0]),
            ((*evidence, 'ExceptionType'), 'System.NotSupportedException'),
            ((*evidence, 'LineNumber'), True),
            ((*evidence, 'LinePosition'), None),
            ((*evidence, 'SourceUri'), 42),
            (('ProductionStructuredOutcomes',), False),
        ]
        with tempfile.TemporaryDirectory() as root:
            output = Path(root) / 'refused.json'
            argv = ['rule-index', '--matrix', 'unused', '--registry', 'unused',
                    '--output', str(output), '--archive', str(archive)]
            for path, value in changes + [(('indeterminate',), None)]:
                altered = copy.deepcopy(matrix)
                if path == ('indeterminate',):
                    altered['Rows'][4]['Results'][rejected].update(Status='unverified', ExecutionStatus='indeterminate')
                elif path == ('status-disagreement',):
                    altered['Rows'][4]['Results'][rejected].update(Status='pass', ExecutionStatus='pass')
                else:
                    owner = altered
                    for key in path[:-1]:
                        owner = owner[key]
                    owner[path[-1]] = value
                # Only file loading is substituted to avoid serializing the full
                # inventory for each mutation. The schema and archive binder are real.
                with self.subTest(path=path), patch('sys.argv', argv), patch.object(index, 'load',
                        side_effect=[(altered, '0' * 64), (registry, '0' * 64)]):
                    with self.assertRaises(ValueError):
                        index.main()
                    self.assertFalse(output.exists())

    def test_full_source_coverage_presence_not_runtime_credit(self):
        archive, inventory, matrix = self.archive_matrix()
        raw = (Path(__file__).resolve().parents[2] / 'docs/evidence/candidate-name-corpus-pins.json').read_bytes()
        self.assertEqual(hashlib.sha256(raw).hexdigest(), '9285c904addeaf708a3c595d39dd54458b67768815ca4f676176d422bec0000c')
        names = json.loads(raw)['Cases']
        self.assertEqual(len(names), 313)
        name_ids = {p['Id'] for p in names}
        self.assertEqual(len(name_ids), 313)
        mandatory = {'XML10-ed5': set(), 'NS10-ed3': set()}
        for case in inventory:
            a = case['Attributes']
            ns = a['RECOMMENDATION'].startswith('NS')
            if ns:
                if a['RECOMMENDATION'] == 'NS1.1':
                    continue
            else:
                if ('EDITION' in a and 'VERSION' not in a) or ('VERSION' in a and '1.0' not in a['VERSION'].split()):
                    continue
                if 'EDITION' in a and '5' not in a['EDITION'].split():
                    continue
            if a['NAMESPACE'] == 'no' or a['ENTITIES'] != 'none' or a['TYPE'] == 'error':
                continue
            mandatory['NS10-ed3' if ns else 'XML10-ed5'].add(case['Id'])
        self.assertEqual({k: len(v) for k, v in mandatory.items()}, {'XML10-ed5': 1670, 'NS10-ed3': 48})
        pins = {**index.CURATED_PRODUCTIONS, **index.CURATED_NAMED}
        curated_xml = {identity for identity in mandatory['XML10-ed5'] if identity in pins and pins[identity]['Profile'] == 'XML10-ed5'}
        transport = set(index.CURATED_TRANSPORT) & mandatory['XML10-ed5']
        self.assertEqual((len(curated_xml), len(transport)), (1352, 5))
        self.assertFalse(curated_xml & name_ids or transport & name_ids or transport & curated_xml)
        self.assertEqual(curated_xml | transport | name_ids, mandatory['XML10-ed5'])
        self.assertEqual({identity for identity in mandatory['NS10-ed3'] if identity in pins and pins[identity]['Profile'] == 'NS10-ed3'}, mandatory['NS10-ed3'])
        with zipfile.ZipFile(archive) as source:
            for p in names:
                self.assertEqual(hashlib.sha256(source.read('xmlconf/' + p['Path'])).hexdigest(), p['Sha256'])
        registry = dict(Profiles=[])
        for target, uri in index.TARGETS.items():
            pairs = {(link['Kind'], link['Key']) for p in pins.values() if p['Profile'] == target
                     for link in (p, *p.get('AdditionalRules', []))}
            if target == 'XML10-ed5':
                pairs.update(('production', key) for _, key, _ in index.CURATED_TRANSPORT.values())
            registry['Profiles'].append(dict(Id=target, RecommendationUri=uri,
                SourceSha256=index.NAMED_SOURCES[target], Rules=[dict(Kind=kind, Key=key,
                    Name=key, Anchor=key) for kind, key in sorted(pairs)]))
        before = copy.deepcopy(matrix)
        report = index.build(matrix, registry)
        self.assertEqual(matrix, before)
        for profile in report['Profiles']:
            self.assertEqual(len(profile['Cases']), 2585)
            for case in profile['Cases']:
                self.assertIsNone(case['Observation']['InputSha256'])
                self.assertEqual(case['Observation']['ExecutionStatus'], 'not-run')
                self.assertTrue(all(not e['InputHashMatched'] for e in case['CuratedFixtureEvidence']))
            for rule in profile['Rules']:
                forward = [c['Id'] for c in profile['Cases'] if any((e['Kind'], e['Key']) ==
                    (rule['Kind'], rule['Key']) for e in c['CuratedFixtureEvidence'])]
                self.assertEqual(rule['CuratedFixtureIds'], forward)
            summary = index.evidence_summary(profile)
            self.assertEqual(summary['StatusCounts'], [dict(Status='not-run',
                WithCuratedFixtureEvidence=sum(bool(c['CuratedFixtureEvidence']) for c in profile['Cases']),
                WithoutCuratedFixtureEvidence=sum(not c['CuratedFixtureEvidence'] for c in profile['Cases']))])
            self.assertEqual((summary['FailIds'], summary['HarnessErrorIds']), ([], []))
            self.assertEqual(summary['RulesWithoutCuratedFixtureIds'], [
                dict(Kind=r['Kind'], Key=r['Key']) for r in sorted(profile['Rules'], key=lambda r: (r['Kind'], r['Key']))
                if not r['CuratedFixtureIds']])
        ns = report['Profiles'][1]
        reserved = next(r for r in ns['Rules'] if (r['Kind'], r['Key']) == ('NSC', 'xmlReserved'))
        for identity in ('rmt-ns10-027', 'rmt-ns10-029', 'rmt-ns10-034', 'ht-ns10-047', 'ht-ns10-048'):
            self.assertIn(identity, reserved['CuratedFixtureIds'])

    def test_full_archive_fixture_outputs_overlay_and_explicit_guards(self):
        archive, inventory, matrix = self.archive_matrix()
        before = copy.deepcopy(matrix)
        bound = index.bind_archive(matrix, archive, fixture_outputs=True)
        self.assertEqual(matrix, before)
        self.assertTrue(all(not p['Bindings'] for p in bound['Profiles']))
        fixtures = bound['StaticFixtureSourceVerification']['Fixtures']
        pins = {**index.CURATED_PRODUCTIONS, **index.CURATED_NAMED}
        expected = {(p['Profile'], identity) for identity, p in pins.items() if 'RequiredCompanions' in p}
        self.assertEqual({(f['Profile'], f['Id']) for f in fixtures}, expected)
        self.assertEqual(len(fixtures), len(expected))
        by_id = {c['Id']: c for c in inventory}
        # Independent approved tuple digests for the final two explicit XMLTEST cohorts.
        for chapter2, total, selected, size, digest in (
                (True, 100, 34, 726, 'a736460469a25333f8dd88b61a0619b17abed92ac701e96ee7b69ccf5da55ece'),
                (False, 120, 62, 1523, '896db8a5f0e2e3045c05fcb75023b7c52a571392f61e6fdfdbf558b3ebaa369f')):
            cohort = [f for f in fixtures if pins[f['Id']]['Catalog'] == 'xmlconf/xmltest/xmltest.xml'
                      and 'HistoricalOutput' in pins[f['Id']] and
                      by_id[f['Id']]['Attributes']['SECTIONS'].startswith('2.') == chapter2]
            self.assertEqual(len(cohort), total)
            self.assertTrue(all(not f['RequiredCompanions'] for f in cohort))
            tuples = [[f['Id'], f['HistoricalOutput']['Member'], f['HistoricalOutput']['Bytes'],
                       f['HistoricalOutput']['Sha256']] for f in sorted(cohort, key=lambda f: f['Id'])
                      if f['HistoricalOutput'] is not None]
            self.assertEqual((len(tuples), sum(t[2] for t in tuples)), (selected, size))
            self.assertEqual(hashlib.sha256(json.dumps(tuples, separators=(',', ':')).encode()).hexdigest(), digest)
        with zipfile.ZipFile(archive) as source:
            def identity(member):
                raw = source.read(member)
                return dict(Member=member, Bytes=len(raw), Sha256=hashlib.sha256(raw).hexdigest())
            for f in fixtures:
                original = by_id[f['Id']]
                member = original['InputMember']
                if f['Id'] in matrix['AppliedOverlay']['CaseIds']:
                    member = 'xmlconf/eduni/misc/' + original['Attributes']['URI']
                self.assertEqual(f['Original'], identity(member))
                output = original['ExpectedMember']
                self.assertEqual(f['HistoricalOutput'], identity(output) if output else None)
                self.assertEqual(f['RequiredCompanions'], pins[f['Id']]['RequiredCompanions'])
        # Explicit pin equality must reject both dict/null inversion and every identity component.
        for fixture_id in ('valid-sa-001', 'not-wf-sa-001'):
            owner = index.CURATED_NAMED if fixture_id in index.CURATED_NAMED else index.CURATED_PRODUCTIONS
            pin = copy.deepcopy(owner[fixture_id])
            actual = next(f['HistoricalOutput'] for f in fixtures if f['Id'] == fixture_id)
            self.assertIn('HistoricalOutput', pin)
            for wrong in ([None, {}, [], 'OUTPUT', dict(actual, Member=pin['Member']), dict(actual, Bytes=actual['Bytes'] + 1),
                           dict(actual, Sha256='0' * 64), dict(actual, Extra='not an identity'),
                           # Exact structured identity requires an integer byte count, not Python numeric equality.
                           dict(actual, Bytes=float(actual['Bytes']))]
                          if actual else [{}, [], 'OUTPUT', dict(Member=pin['Member'], Bytes=0, Sha256='0' * 64)]):
                altered = dict(pin, HistoricalOutput=wrong)
                with patch.dict(owner, {fixture_id: altered}), self.assertRaisesRegex(ValueError, 'OUTPUT identity mismatch'):
                    index.bind_archive(matrix, archive, fixture_outputs=True)
        original_pin = index.CURATED_PRODUCTIONS['valid-sa-001']
        without_explicit_output = {k: v for k, v in original_pin.items() if k != 'HistoricalOutput'}
        with patch.dict(index.CURATED_PRODUCTIONS, {'valid-sa-001': without_explicit_output}):
            self.assertEqual(index.bind_archive(matrix, archive, fixture_outputs=True), bound)
        for field, value in (('Member', 'xmlconf/xmltest/valid/sa/002.xml'), ('Sha256', '0' * 64),
                ('CatalogAttributes', dict(original_pin['CatalogAttributes'], OUTPUT='')),
                ('RequiredCompanions', [dict(Member=original_pin['Member'], Bytes=0, Sha256='0' * 64)])):
            with patch.dict(index.CURATED_PRODUCTIONS, {'valid-sa-001': dict(original_pin, **{field: value})}), \
                    self.assertRaises(ValueError):
                index.bind_archive(matrix, archive, fixture_outputs=True)
        legacy = index.bind_archive(matrix, archive)
        self.assertNotIn('HistoricalOutputScope', legacy['StaticFixtureSourceVerification'])
        self.assertTrue(all('HistoricalOutput' not in f for f in legacy['StaticFixtureSourceVerification']['Fixtures']))
        for key, value in (('CaseIds', list(reversed(matrix['AppliedOverlay']['CaseIds']))), ('Correction', {})):
            altered = copy.deepcopy(matrix)
            altered['AppliedOverlay'][key] = value
            with self.assertRaisesRegex(ValueError, 'unapproved matrix overlay'):
                index.bind_archive(altered, archive, fixture_outputs=True)

    def test_nine_overlay_member_identities_and_snapshot_tampering(self):
        archive, inventory, matrix = self.archive_matrix()
        pins = (
            (108, 'b2ca9dde9200bcdaefa3283086042873e4324c7bfac24f020fef8dc3acafc6fc'),
            (108, '7481b3fc7c50b7adb7ff28a82664ec7293c1453f042a9b7f4da0eb3dcc3a97b5'),
            (108, '1227d4d627648bd055521a734caeb3ee1aee65af27a4f570b23b6433bd56e27a'),
            (108, 'e350568ae35e236404b102baf397d754e2750d708e06cf7f289dc1c5315292dd'),
            (90, 'c930086b623e842c8ba1ad0463f026b0059a9c301eaef4762a71ea9e9cf698fd'),
            (72, '72e049020e89f3d3aa9557294feff27bc67f4e35f277d772c3e25f41fe055791'),
            (51, '0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce'),
            (86, 'b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783'),
            (31, '56e5b24929e94ad20dd3c8038391554253fd7a26cd5cb2c14078b939fad09375'))
        expected = []
        for number, (case_id, (length, sha)) in enumerate(zip(matrix['AppliedOverlay']['CaseIds'], pins), 1):
            case = next(c for c in matrix['Rows'][0]['Results'] if c['Id'] == case_id)
            case.update(InputSha256=sha, Status='unverified', ExecutionStatus='indeterminate', CoverageStatus='applicable')
            member = dict(Member=f'xmlconf/eduni/misc/{number:03d}.xml', Bytes=length, Sha256=sha)
            matrix['Provenance']['SelectedSnapshot']['Members'].append(member)
            expected.append(dict(Ordinal=case['Ordinal'], Id=case_id,
                CatalogInputMember=f'xmlconf/eduni/namespaces/misc/{number:03d}.xml', **member))
        bound = index.bind_archive(matrix, archive)
        self.assertEqual(bound['Profiles'][0]['Bindings'], expected)
        self.assertEqual(bound['Profiles'][1]['Bindings'], [])
        for field, value in (('Member', 'xmlconf/eduni/misc/002.xml'), ('Bytes', 109), ('Sha256', '0' * 64)):
            altered = copy.deepcopy(matrix)
            altered['Provenance']['SelectedSnapshot']['Members'][0][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'exact archive/snapshot member'):
                index.bind_archive(altered, archive)
        for status in ('pass', 'fail'):
            altered = copy.deepcopy(matrix)
            altered['Rows'][0]['Results'][0].update(Status=status, InputSha256=None)
            with self.assertRaisesRegex(ValueError, 'null input cannot pass/fail'):
                index.bind_archive(altered, archive)

    def test_duplicate_curated_pairs_rejected(self):
        pin = copy.deepcopy(index.CURATED_NAMED['id04'])
        duplicate = {k: pin[k] for k in ('Kind', 'Key', 'Expectation', 'Rationale')}
        for additions in ([duplicate], [*pin['AdditionalRules'], pin['AdditionalRules'][0]]):
            pin['AdditionalRules'] = additions
            with patch.dict(index.CURATED_NAMED, {'id04': pin}):
                with self.assertRaises(ValueError):
                    index.curated(vc_case('id04'), 'XML10-ed5', vc_rules())

    def test_vc_original_bytes_catalog_and_dated_rec_independent_oracle(self):
        import re
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.exists():
            self.skipTest('original ZIP not supplied')
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(),
                         'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb')
        with zipfile.ZipFile(archive) as source:
            for id, (sha, keys) in VC_FIXTURES.items():
                ibm = id.startswith('ibm-')
                member = ('xmlconf/ibm/invalid/P60/ibm60i02.xml' if ibm else
                          f'xmlconf/sun/invalid/{id}.xml')
                catalog = ('xmlconf/ibm/ibm_oasis_invalid.xml' if ibm else
                           'xmlconf/sun/sun-invalid.xml')
                self.assertEqual(hashlib.sha256(source.read(member)).hexdigest(), sha)
                entries = []
                for tag in re.findall(r'<TEST\b([^>]+)>', source.read(catalog).decode()):
                    attrs = {k: v for k, quote, v in re.findall(r'''([A-Z]+)\s*=\s*(["'])(.*?)\2''', tag)}
                    if attrs.get('ID') == id:
                        entries.append(attrs)
                attrs = vc_case(id)['Attributes']
                if id == 'id09':
                    # Raw TEST omits these DTD defaults; retain exact raw-entry equality.
                    attrs = {k: v for k, v in attrs.items()
                             if k not in ('ENTITIES', 'RECOMMENDATION', 'NAMESPACE')}
                self.assertEqual(entries, [attrs])
                pin = index.CURATED_NAMED[id]
                self.assertEqual((pin['Member'], pin['Catalog'], pin['Sha256']), (member, catalog, sha))
        rec = Path('/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html')
        if not rec.exists():
            self.skipTest('dated XML REC not supplied; ZIP checks completed')
        raw = rec.read_bytes()
        self.assertEqual(hashlib.sha256(raw).hexdigest(),
                         'f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec')
        for key in ('id-default', 'elementvalid', 'FixedAttr', 'idref'):
            self.assertIn(('id="' + key + '"').encode(), raw)

    def test_original_named_bytes_and_catalog(self):
        import hashlib
        import re
        import zipfile
        archive = Path('/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip')
        if not archive.exists():
            self.skipTest('original ZIP not supplied; unit controls remain runnable offline')
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), index.ARCHIVE)
        with zipfile.ZipFile(archive) as source:
            for id, pin in {**index.CURATED_PRODUCTIONS, **index.CURATED_NAMED}.items():
                self.assertEqual(hashlib.sha256(source.read(pin['Member'])).hexdigest(), pin['Sha256'])
                catalog = source.read(pin['Catalog']).decode('utf-8')
                entries = []
                for tag in re.findall(r'<TEST\b([^>]+)>', catalog):
                    attrs = {k: v for k, quote, v in re.findall(r'''([A-Z]+)\s*=\s*(["'])(.*?)\2''', tag)}
                    if attrs.get('ID') == id:
                        entries.append(attrs)
                defaults = dict(ENTITIES='none', RECOMMENDATION='XML1.0', NAMESPACE='yes')
                self.assertEqual([dict(defaults, **entry) for entry in entries],
                                 [dict(defaults, **pin['CatalogAttributes'])])

    def test_dated_recommendation_bytes(self):
        import hashlib
        root = Path('/var/tmp/stx-rule-registry-evidence-20261126T051046Z')
        if not root.exists():
            self.skipTest('dated REC snapshots not supplied')
        for filename, profile in (('xml.html', 'XML10-ed5'), ('ns.html', 'NS10-ed3')):
            raw = (root / filename).read_bytes()
            self.assertEqual(hashlib.sha256(raw).hexdigest(), index.NAMED_SOURCES[profile])
            import re
            plain = re.sub(r'<[^>]*>', '', raw.decode('utf-8'))
            for pin in index.CURATED_NAMED.values():
                if pin['Profile'] == profile:
                    for link in (pin, *pin.get('AdditionalRules', [])):
                        if link['Kind'] == 'production':
                            # Production keys are numbers, not REC id anchors.
                            self.assertRegex(plain, r'\[\s*' + re.escape(link['Key']) + r'\s*\]')
                        else:
                            self.assertIn(('id="' + link['Key'] + '"').encode(), raw)
                    for uri in pin.get('RecommendationLinks', []):
                        self.assertTrue(uri.startswith(index.TARGETS[profile] + '#'))
                        self.assertIn(('id="' + uri.split('#', 1)[1] + '"').encode(), raw)

    def test_fixture_outputs_requires_archive_before_loading(self):
        argv = ['rule-index', '--matrix', 'unread', '--registry', 'unread', '--output', 'unwritten', '--fixture-outputs']
        with patch('sys.argv', argv), patch.object(index, 'load') as load, patch.object(index, 'build') as build:
            with self.assertRaises(SystemExit) as caught:
                index.main()
            self.assertEqual(caught.exception.code, 2)
            load.assert_not_called()
            build.assert_not_called()

    def test_summary_counts_distinct_cases_and_preserves_failures(self):
        profile = dict(Cases=[dict(Id=identity, Observation=dict(Status=status),
            CuratedFixtureEvidence=[{}, {}] if mapped else []) for identity, status, mapped in (
                ('original-fail', 'fail', True), ('null-prehash-harness', 'harness-error', False),
                ('hashed-harness', 'harness-error', True), ('unrun', 'not-run', False))],
            Rules=[dict(Kind='VC', Key='z', CuratedFixtureIds=[]),
                   dict(Kind='WFC', Key='a', CuratedFixtureIds=['original-fail']),
                   dict(Kind='VC', Key='a', CuratedFixtureIds=[])])
        before = copy.deepcopy(profile)
        self.assertEqual(index.evidence_summary(profile), dict(StatusCounts=[
            dict(Status='fail', WithCuratedFixtureEvidence=1, WithoutCuratedFixtureEvidence=0),
            dict(Status='harness-error', WithCuratedFixtureEvidence=1, WithoutCuratedFixtureEvidence=1),
            dict(Status='not-run', WithCuratedFixtureEvidence=0, WithoutCuratedFixtureEvidence=1)],
            FailIds=['original-fail'], HarnessErrorIds=['null-prehash-harness', 'hashed-harness'],
            RulesWithoutCuratedFixtureIds=[dict(Kind='VC', Key='a'), dict(Kind='VC', Key='z')]))
        self.assertEqual(profile, before)

    def test_bounded_regular_input_and_duplicates(self):
        with tempfile.TemporaryDirectory() as root:
            path = Path(root) / 'input.json'
            path.write_text('{"x":1,"x":2}')
            with self.assertRaises(ValueError):
                index.load(path)
            path.write_text('{}')
            link = Path(root) / 'link'
            link.symlink_to(path)
            with self.assertRaises(OSError):
                index.load(link)
            old = index.LIMIT
            try:
                index.LIMIT = 1
                with self.assertRaises(ValueError):
                    index.load(path)
            finally:
                index.LIMIT = old

    def test_exclusive_output_and_output_bound(self):
        with tempfile.TemporaryDirectory() as root:
            output = Path(root) / 'report.json'
            argv = ['rule-index', '--matrix', 'matrix', '--registry', 'registry', '--output', str(output)]
            with patch('sys.argv', argv), patch.object(index, 'load', return_value=({}, '0' * 64)), \
                    patch.object(index, 'build', return_value={'Claim': 'fixture'}):
                index.main()
                original = output.read_bytes()
                with self.assertRaises(FileExistsError):
                    index.main()
                self.assertEqual(output.read_bytes(), original)
                with patch.object(index, 'OUTPUT_LIMIT', 1):
                    with self.assertRaises(ValueError):
                        index.main()
                self.assertEqual(output.read_bytes(), original)

    def test_wrong_engine_rejected(self):
        with self.assertRaises(ValueError):
            index.build({'Mode': 'edition-matrix', 'Engine': 'candidate'}, {})


if __name__ == '__main__':
    unittest.main()
