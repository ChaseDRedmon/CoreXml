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

    def test_failed_render_has_no_actual_payload_or_difference(self):
        for status in ('unsupported', 'resource-limit', 'parse-error', 'invalid-input', 'invalid-selection'):
            row = self.row(status)
            row['Actual'] = None
            driver.validate_comparison(row)
            for key, value in (('Actual', driver.identity(b'abc')), ('FirstDifferingByte', 0)):
                changed = dict(row, **{key: value})
                with self.subTest(status=status, key=key), self.assertRaises(RuntimeError):
                    driver.validate_comparison(changed)

    def test_length_only_difference_is_not_equal_length_offset(self):
        driver.validate_comparison(self.row('mismatch', driver.identity(b'ab'), 2))
        driver.validate_comparison(self.row('mismatch', driver.identity(b'abcd'), 3))
        for actual, offset in ((b'ab', 3), (b'abcd', 4), (b'abd', 3), (b'abd', -1)):
            with self.subTest(actual=actual, offset=offset), self.assertRaises(RuntimeError):
                driver.validate_comparison(self.row('mismatch', driver.identity(actual), offset))
        for field, value in (('Length', True), ('Length', -1), ('Sha256', 'G' * 64), ('Extra', None)):
            actual = dict(driver.identity(b'abd'), **{field: value})
            with self.subTest(field=field), self.assertRaises(RuntimeError):
                driver.validate_comparison(self.row('mismatch', actual, 2))

    def test_original_archive_and_selection_pins_remain_literal(self):
        self.assertEqual(driver.ARCHIVE, 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb')
        self.assertEqual(driver.ELIGIBLE_DIGEST, '3ab9ed015507911a0f8af59635dbfcfa3a154ed30ba562227f5f7829d295d310')
        self.assertEqual(driver.OVERLAY_BASELINE, '0054ebf2fd13167a980611c8646d4b26a88a611d5b1d4ca0c9247d0f37953beb')

    def test_selection(self):
        inventory = [dict(Id=str(i), Attributes={'TYPE': 'valid', 'OUTPUT': 'x'}) for i in range(366)]
        # Neither a nonempty plausible count nor zero targets may pass without the pinned IDs.
        for selected in [[], inventory[:227], inventory[:226], inventory]:
            with self.assertRaises(RuntimeError):
                driver.validate_selection(inventory, selected)


if __name__ == '__main__':
    unittest.main()
