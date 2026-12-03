"""Offline metadata controls; no SDK or corpus execution."""
import copy
import importlib.util
from pathlib import Path
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location('driver', Path(__file__).with_name('verify-canonical-corpus.py'))
driver = importlib.util.module_from_spec(spec)
spec.loader.exec_module(driver)


class ReferenceInventoryRoutingTests(unittest.TestCase):
    def test_actual_main_refuses_supplementary_execution_but_accepts_absent_or_null(self):
        from test_reader_routing import matrix_fixture

        class SelectionPhase(Exception):
            pass

        # Metadata placeholders only: catalog and archive access are mocked, not XML inputs.
        manifest = b'synthetic manifest metadata'
        overlay = b'{}'
        correction = dict(Correction={}, CaseIds=['hst-bh-%03d' % i for i in range(1, 7)] +
                          ['hst-lhs-%03d' % i for i in range(7, 10)])
        reference = dict(matrix_fixture('inventory'), Manifest='/synthetic/manifest', AppliedOverlay=correction,
                         Transport='none', BehaviorSelection='inventory', SelectedCases=[], Executions=0,
                         ProcessingAxes=dict(Dtd='not-run', Transport='none'),
                         ManifestSha256=driver.digest(manifest),
                         Baseline=dict(HistoricalIdentity=dict(ReportSha256=driver.OVERLAY_BASELINE), IdentityVerified=True),
                         Provenance=dict(SelectedSnapshotVerified=True, ArchiveSha256=driver.ARCHIVE),
                         Rows=[dict(Profile=dict(Id='XML10-ed5', ProcessingCombination='XML10-ed5/NS10-ed3'), Results=[])])
        original_digest = driver.digest
        pins = {b'archive metadata': driver.ARCHIVE, b'baseline metadata': driver.OVERLAY_BASELINE,
                overlay: 'c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f'}
        archive = mock.MagicMock()
        archive.infolist.return_value = [None] * 3697
        archive.read.return_value = manifest
        argv = ['verifier']
        for option in ('archive', 'baseline-report', 'overlay', 'manifest', 'tool', 'output'):
            argv.extend(['--' + option, '/synthetic/' + option])
        variants = [('absent', {})]
        variants.append(('null', dict(OptionalEncodingProbe=None, InternalDtdValidityProbe=None)))
        for field in ('OptionalEncodingProbe', 'InternalDtdValidityProbe'):
            for value in ({}, [], False, dict(Status='not-run')):
                variants.append((field, {field: value}))
        for label, patch in variants:
            report = dict(copy.deepcopy(reference), **patch)
            def read(path):
                return {'archive': b'archive metadata', 'baseline-report': b'baseline metadata',
                        'overlay': overlay, 'manifest': manifest,
                        'reference.json': driver.json.dumps(report).encode()}[Path(path).name]

            with self.subTest(label=label, patch=patch), \
                    mock.patch.object(driver.sys, 'argv', argv), mock.patch.object(driver.sys, 'platform', 'linux'), \
                    mock.patch.object(driver, 'read', side_effect=read), \
                    mock.patch.object(driver, 'digest', side_effect=lambda raw: pins.get(raw, original_digest(raw))), \
                    mock.patch.object(driver.zipfile, 'ZipFile', return_value=archive), \
                    mock.patch.object(driver, 'catalog', return_value=[]), \
                    mock.patch.object(driver, 'validate_selection', side_effect=SelectionPhase) as selection, \
                    mock.patch.object(Path, 'resolve', lambda path: path), \
                    mock.patch.object(Path, 'mkdir'), mock.patch.object(Path, 'write_text'), \
                    mock.patch.object(Path, 'open', mock.mock_open()), mock.patch.object(Path, 'exists', return_value=False), \
                    mock.patch.object(driver.subprocess, 'Popen') as popen, \
                    mock.patch.object(driver.os, 'killpg'):
                popen.return_value.wait.return_value = 0
                if label in ('absent', 'null'):
                    with self.assertRaises(SelectionPhase):
                        driver.main()
                    selection.assert_called_once_with([], [])
                else:
                    with self.assertRaisesRegex(RuntimeError, 'reference inventory contains supplementary execution evidence'):
                        driver.main()
                    selection.assert_not_called()
                # Only the simulated inventory child; no canonical target is dispatched.
                self.assertEqual(popen.call_count, 1)
                self.assertIn('--edition-matrix', popen.call_args.args[0])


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
