"""Offline executable boundary checks; fixtures do not claim authenticated provenance."""
import hashlib
import importlib.util
import os
import subprocess
import sys
import json
from pathlib import Path
import tempfile
import unittest
from unittest import mock

spec = importlib.util.spec_from_file_location('verify_rule_ci', Path(__file__).with_name('verify-rule-ci.py'))
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)


class VerifyRuleCiTests(unittest.TestCase):
    def fixture(self, root):
        # Minimal input reaching the real CLI provenance guard, not a corpus pack.
        report = {
            'Mode': 'edition-matrix', 'Engine': 'production', 'Transport': 'Stream',
            'ProcessingAxes': {
                'Xml': 'XML10-ed5', 'Namespaces': 'NS10-ed3',
                'Validation': 'nonvalidating', 'NamespaceProcessing': 'aware',
                'Dtd': 'internal-allowed', 'ExternalResolution': 'denied',
                'Source': 'retained-local-snapshot-bytes',
                'Transport': 'original-byte-stream-bom-and-declaration', 'CompleteProfile': False},
            'ManifestSha256': 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52',
            'Baseline': {'IdentityVerified': False},
            'Provenance': {'ArchiveSha256': None, 'SelectedSnapshotVerified': False}}
        matrix = root / 'matrix.json'
        matrix.write_text(json.dumps(report))
        return matrix

    def test_real_cli_expected_rejection_and_exclusive_evidence(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            matrix = self.fixture(root)
            original = matrix.read_bytes()
            output = root / 'evidence'
            verify.verify(matrix, output)
            self.assertEqual(matrix.read_bytes(), original)
            self.assertFalse((output / 'index.json').exists())
            scope = json.loads((output / 'scope.json').read_text())
            self.assertEqual(scope['exitCode'], 1)
            self.assertEqual(scope['matrixSha256'], hashlib.sha256(original).hexdigest())
            self.assertEqual((output / 'matrix.json').read_bytes(), original)
            with self.assertRaises(FileExistsError):
                verify.verify(matrix, output)

    def test_unsafe_or_oversized_inputs_are_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            matrix = self.fixture(root)
            link = root / 'link'
            link.symlink_to(matrix)
            with self.assertRaises(OSError):
                verify.verify(link, root / 'evidence')
            fifo = root / 'fifo'
            os.mkfifo(fifo)
            with self.assertRaisesRegex(RuntimeError, 'not regular'):
                verify.verify(fifo, root / 'evidence')
            with mock.patch.object(verify, 'LIMIT', 8):
                with self.assertRaisesRegex(RuntimeError, 'input size limit'):
                    verify.verify(matrix, root / 'evidence')
            self.assertFalse((root / 'evidence').exists())

    def test_child_output_is_bounded_and_timeout_logs_survive(self):
        real_popen = subprocess.Popen
        for timeout, script in [
                (5, "import os; os.write(1, b'x' * 1000000); os.write(2, b'y' * 1000000)"),
                (0.2, "import os,time; os.write(2,b'partial diagnostic'); time.sleep(10)")]:
            with self.subTest(timeout=timeout), tempfile.TemporaryDirectory() as directory:
                root = Path(directory)
                matrix = self.fixture(root)
                output = root / 'evidence'
                def child(command, **kwargs):
                    return real_popen([sys.executable, '-c', script], **kwargs)
                with mock.patch.object(verify.subprocess, 'Popen', side_effect=child), \
                        mock.patch.object(verify, 'TIMEOUT', timeout):
                    with self.assertRaisesRegex(RuntimeError, 'Unexpected rule-index result'):
                        verify.verify(matrix, output)
                for name in ('stdout.log', 'stderr.log'):
                    self.assertLessEqual((output / name).stat().st_size, verify.LOG_LIMIT)
                scope = json.loads((output / 'scope.json').read_text())
                self.assertEqual(scope['timedOut'], timeout == 0.2)
                if scope['timedOut']:
                    self.assertEqual((output / 'stderr.log').read_bytes(), b'partial diagnostic')

    def test_other_cli_failure_is_not_success(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            matrix = self.fixture(root)
            report = json.loads(matrix.read_text())
            report['Engine'] = 'candidate'
            matrix.write_text(json.dumps(report))
            with self.assertRaisesRegex(RuntimeError, 'Unexpected rule-index result'):
                verify.verify(matrix, root / 'evidence')

    def test_authenticated_assertions_are_not_silently_accepted(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            matrix = self.fixture(root)
            report = json.loads(matrix.read_text())
            report['Baseline']['IdentityVerified'] = True
            matrix.write_text(json.dumps(report))
            with self.assertRaisesRegex(RuntimeError, 'unauthenticated offline smoke'):
                verify.verify(matrix, root / 'evidence')
            self.assertFalse((root / 'evidence').exists())


if __name__ == '__main__':
    unittest.main()
