"""Offline metadata controls; no SDK or corpus execution."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('driver', Path(__file__).with_name('verify-canonical-corpus.py'))
driver = importlib.util.module_from_spec(spec)
spec.loader.exec_module(driver)


class MetadataControls(unittest.TestCase):
    def row(self, status='pass', actual=None, difference=None):
        expected = driver.identity(b'abc')
        return dict(Status=status, Expected=expected,
                    Actual=expected if actual is None else actual,
                    FirstDifferingByte=difference)

    def test_pass(self):
        driver.validate_comparison(self.row())
        for row in [self.row(actual=driver.identity(b'abd')), self.row(difference=0)]:
            with self.assertRaises(RuntimeError):
                driver.validate_comparison(row)

    def test_mismatch(self):
        driver.validate_comparison(self.row('mismatch', driver.identity(b'abd'), 2))
        for row in [self.row('mismatch'),
                    self.row('mismatch', driver.identity(b'abd'), None),
                    self.row('mismatch', driver.identity(b'abd'), 3),
                    self.row('mismatch', driver.identity(b'abd'), True),
                    self.row('unsupported', driver.identity(b'abd'), 0)]:
            with self.assertRaises(RuntimeError):
                driver.validate_comparison(row)

    def test_selection(self):
        inventory = [dict(Id=str(i), Attributes={'TYPE': 'valid', 'OUTPUT': 'x'}) for i in range(366)]
        # Neither a nonempty plausible count nor zero targets may pass without the pinned IDs.
        for selected in [[], inventory[:227], inventory[:226], inventory]:
            with self.assertRaises(RuntimeError):
                driver.validate_selection(inventory, selected)


if __name__ == '__main__':
    unittest.main()
