"""Small offline checks: python3 -m unittest discover -s tools/XmlConformance -p test_rule_index.py"""
import copy
import hashlib
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('rule_index', Path(__file__).with_name('rule-index.py'))
index = importlib.util.module_from_spec(spec)
spec.loader.exec_module(index)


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
    return dict(Id=id, Attributes=attrs, Status=status,
                InputSha256=None if status == 'not-run' else sha)


def vc_rules():
    return [dict(Kind='VC', Key=key, Anchor=key, Name=key)
            for key in ('id-default', 'elementvalid', 'idref', 'FixedAttr')]


class RuleIndexTests(unittest.TestCase):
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
        self.assertEqual(sum(p['Kind'] == 'WFC' for p in index.CURATED_NAMED.values()), 9)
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
                self.assertEqual(evidence['RequiresValidation'], pin['Kind'] == 'VC')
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
        for id in ('rmt-ns10-034', 'ht-ns10-047', 'ht-ns10-048'):
            self.assertEqual(index.curated({'Id': id}, 'NS10-ed3', []), [])

    def test_vc_links_independent_oracle_and_observation_boundary(self):
        for id, (_, keys) in VC_FIXTURES.items():
            pin = index.CURATED_NAMED[id]
            self.assertEqual((pin['Profile'], pin['Kind'], pin['Key']),
                             ('XML10-ed5', 'VC', keys[0]))
            additional = pin.get('AdditionalRules', [])
            self.assertEqual([(r['Kind'], r['Key']) for r in additional],
                             [('VC', key) for key in keys[1:]])
            for rule in [pin, *additional]:
                self.assertEqual(rule['Expectation'], 'constraint-violated')
                self.assertTrue(rule['Rationale'].strip())
            for status in ('pass', 'fail', 'policy-excluded', 'not-run'):
                with self.subTest(id=id, status=status):
                    case = vc_case(id, status)
                    before = copy.deepcopy(case)
                    evidence = index.curated(case, 'XML10-ed5', vc_rules())
                    self.assertEqual([(e['Kind'], e['Key']) for e in evidence],
                                     [('VC', key) for key in keys])
                    self.assertEqual(case, before)
                    for e in evidence:
                        self.assertTrue(e['RequiresValidation'])
                        self.assertEqual(e['Expectation'], 'constraint-violated')
                        self.assertEqual(e['InputHashMatched'], status != 'not-run')
                        self.assertEqual(e['CatalogAttributes'], before['Attributes'])
                        self.assertNotIn('Status', e)
                        self.assertNotIn('Diagnostic', e)
                    self.assertEqual(index.curated(case, 'NS10-ed3', vc_rules()), [])
            for key in keys:
                rules = [r for r in vc_rules() if r['Key'] != key]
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

    def test_vc_forward_and_reverse_report_synthetic_fixture(self):
        # Exercise report wiring only: synthetic provenance assertions are not authentication.
        cases = [vc_case(id) for id in VC_FIXTURES]
        cases += [dict(Id=f'synthetic-{i}', Attributes={}, Status='not-run', InputSha256=None)
                  for i in range(2585 - len(cases))]
        for ordinal, case in enumerate(cases, 1):
            case.update(Ordinal=ordinal, ExecutionStatus='pass' if case['InputSha256'] else 'not-run',
                        CoverageStatus='fixture', CoverageReason='synthetic', Reason='synthetic')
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
        before = copy.deepcopy(matrix)
        fingerprint = index.digest(index.encode([[c['Id'], c['Attributes']] for c in cases]))
        with patch.object(index, 'FINGERPRINT', fingerprint):
            report = index.build(matrix, registry)
        self.assertEqual(matrix, before)
        self.assertEqual(report['ProcessingAxes']['Validation'], 'nonvalidating')
        profile = report['Profiles'][0]
        for case in profile['Cases'][:len(VC_FIXTURES)]:
            keys = VC_FIXTURES[case['Id']][1]
            self.assertEqual([(e['Kind'], e['Key']) for e in case['CuratedFixtureEvidence']],
                             [('VC', key) for key in keys])
            self.assertEqual(case['Citation']['RawSections'], vc_case(case['Id'])['Attributes']['SECTIONS'])
            self.assertEqual(case['Citation']['ExactRuleKeys'], [])
            self.assertEqual(case['Observation']['Status'], 'pass')
        for rule in profile['Rules']:
            self.assertEqual(rule['ExplicitCitationIds'], [])
            self.assertEqual(rule['CuratedFixtureIds'],
                             [id for id, (_, keys) in VC_FIXTURES.items() if rule['Key'] in keys])
        self.assertTrue(all(not c['CuratedFixtureEvidence'] for c in report['Profiles'][1]['Cases']))
        duplicate_registry = copy.deepcopy(registry)
        duplicate_registry['Profiles'][0]['Rules'].append(copy.deepcopy(vc_rules()[0]))
        with patch.object(index, 'FINGERPRINT', fingerprint):
            with self.assertRaisesRegex(ValueError, 'duplicate rule'):
                index.build(matrix, duplicate_registry)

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
        archive = Path('/var/tmp/stx-p3-corpuszip01/original.zip')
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
                self.assertEqual(entries, [vc_case(id)['Attributes']])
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
        archive = Path('/var/tmp/stx-p3-corpuszip01/original.zip')
        if not archive.exists():
            self.skipTest('original ZIP not supplied; unit controls remain runnable offline')
        self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), index.ARCHIVE)
        with zipfile.ZipFile(archive) as source:
            for id, pin in index.CURATED_NAMED.items():
                self.assertEqual(hashlib.sha256(source.read(pin['Member'])).hexdigest(), pin['Sha256'])
                catalog = source.read(pin['Catalog']).decode('utf-8')
                entries = []
                for tag in re.findall(r'<TEST\b([^>]+)>', catalog):
                    attrs = {k: v for k, quote, v in re.findall(r'''([A-Z]+)\s*=\s*(["'])(.*?)\2''', tag)}
                    if attrs.get('ID') == id:
                        entries.append(attrs)
                self.assertEqual(entries, [pin['CatalogAttributes']])

    def test_dated_recommendation_bytes(self):
        import hashlib
        root = Path('/var/tmp/stx-rule-registry-evidence-20261126T051046Z')
        if not root.exists():
            self.skipTest('dated REC snapshots not supplied')
        for filename, profile in (('xml.html', 'XML10-ed5'), ('ns.html', 'NS10-ed3')):
            raw = (root / filename).read_bytes()
            self.assertEqual(hashlib.sha256(raw).hexdigest(), index.NAMED_SOURCES[profile])
            for pin in index.CURATED_NAMED.values():
                if pin['Profile'] == profile:
                    self.assertIn(('id="' + pin['Key'] + '"').encode(), raw)
                    for additional in pin.get('AdditionalRules', []):
                        self.assertIn(('id="' + additional['Key'] + '"').encode(), raw)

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
