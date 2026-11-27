"""Standalone: python3 -B tools/stx-workflow/test_record_batch.py"""
import copy
import importlib.util
import json
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('record_batch', Path(__file__).with_name('record-batch.py'))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class RecordBatchTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.path = Path(self.directory.name) / 'checkpoint.json'
        self.document = {'other': {'keep': [1, 'é']}, 'coordinator_summary': {
            'keep': True, 'batch_trial': {'records': [], 'limit': 3, 'extra': 'keep'}}}
        self.save(self.document)
        self.path.chmod(0o640)

    def save(self, value):
        self.path.write_text(json.dumps(value), encoding='utf-8')

    def row(self, batch='one', **changes):
        row = dict(batch_id=batch, criterion='criterion', before_status='open',
                   after_status='open', accepted_criteria_count=0, elapsed_seconds=1,
                   reviewer_defects=0, coordinator_redone_assignments=0, evidence_ref='local:proof')
        row.update(changes)
        return row

    def reject(self, row):
        before = self.path.read_bytes()
        with self.assertRaises(ValueError):
            module.record_batch(self.path, row)
        self.assertEqual(before, self.path.read_bytes())
        self.assertEqual(['checkpoint.json'], sorted(p.name for p in self.path.parent.iterdir()))

    def test_records_preserve_fields_mode_and_replan(self):
        self.assertFalse(module.record_batch(self.path, self.row()))
        self.assertTrue(module.record_batch(self.path, self.row('two')))
        self.reject(self.row('three'))
        self.assertFalse(module.record_batch(self.path, self.row(
            'three', blocker='parser: awaiting named owner decision', after_status='done')))
        actual = json.loads(self.path.read_text())
        actual['coordinator_summary']['batch_trial']['records'] = []
        self.assertEqual(self.document, actual)
        self.assertEqual(0o640, stat.S_IMODE(self.path.stat().st_mode))
        self.reject(self.row('four', criterion='new'))

    def test_new_criterion_unlocks_replan(self):
        module.record_batch(self.path, self.row())
        module.record_batch(self.path, self.row('two'))
        self.assertTrue(module.record_batch(self.path, self.row('three', criterion='new')))

    def test_repeat_and_invalid_inputs(self):
        module.record_batch(self.path, self.row())
        self.reject(self.row())
        for field in module.TEXT_FIELDS:
            for value in ('', '  ', None, 4):
                with self.subTest(field=field, value=value):
                    self.reject(self.row('two', **{field: value}))
        for field in module.COUNT_FIELDS:
            for value in (-1, True, 1.5, '1', None):
                with self.subTest(field=field, value=value):
                    self.reject(self.row('two', **{field: value}))
        for blocker in ('', 'name', ':detail', 'name: ', 1):
            self.reject(self.row('two', blocker=blocker))

    def test_malformed_trials(self):
        for trial in (None, [], {}, {'records': [], 'limit': True},
                      {'records': [], 'limit': 4}, {'records': {}, 'limit': 3},
                      {'records': [None], 'limit': 3},
                      {'records': [self.row(), self.row()], 'limit': 3}):
            document = copy.deepcopy(self.document)
            document['coordinator_summary']['batch_trial'] = trial
            self.save(document)
            self.reject(self.row('two'))
        for document in ({}, [], {'coordinator_summary': None}):
            self.save(document)
            self.reject(self.row())
        for text in ('{', '{"a":1,"a":2}', '{"a":NaN}'):
            self.path.write_text(text)
            self.reject(self.row())

    def test_stale_write_and_replace_failure(self):
        original_fsync = module.os.fsync

        def change_after_read(fd):
            original_fsync(fd)
            self.path.write_text('{"concurrent":true}')

        with patch.object(module.os, 'fsync', side_effect=change_after_read):
            with self.assertRaisesRegex(ValueError, 'stale'):
                module.record_batch(self.path, self.row())
        self.assertEqual('{"concurrent":true}', self.path.read_text())
        self.assertEqual(1, len(list(self.path.parent.iterdir())))
        self.save(self.document)
        before = self.path.read_bytes()
        with patch.object(module.os, 'replace', side_effect=OSError('failure')):
            with self.assertRaises(OSError):
                module.record_batch(self.path, self.row())
        self.assertEqual(before, self.path.read_bytes())
        self.assertEqual(1, len(list(self.path.parent.iterdir())))

    def test_cli(self):
        command = [sys.executable, '-B', str(Path(module.__file__)), str(self.path)]
        for key, value in self.row().items():
            command.extend(['--' + key.replace('_', '-'), str(value)])
        result = subprocess.run(command, capture_output=True, text=True)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual('batch recorded\n', result.stdout)
        result = subprocess.run(command, capture_output=True, text=True)
        self.assertNotEqual(0, result.returncode)
        self.assertIn('already recorded', result.stderr)


if __name__ == '__main__':
    unittest.main()
