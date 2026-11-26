"""Small offline checks: python3 -m unittest discover -s tools/XmlConformance -p test_rule_index.py"""
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('rule_index', Path(__file__).with_name('rule-index.py'))
index = importlib.util.module_from_spec(spec)
spec.loader.exec_module(index)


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
            rules = [{'Kind': pin['Kind'], 'Key': pin['Key'], 'Name': 'Entity Declared'},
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
