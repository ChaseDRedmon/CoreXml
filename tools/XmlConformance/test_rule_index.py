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
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a'})['ExactRuleKeys'], ['4a'])
        attrs['SECTIONS'] = '[4a][5]'
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a', '5'})['Qualification'],
                         'multiple-production-citations')
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a'})['Qualification'], 'unmapped')
        attrs['VERSION'] = '1.1'
        self.assertEqual(index.citation(attrs, 'XML10-ed5', {'4a'})['ExactRuleKeys'], [])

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
