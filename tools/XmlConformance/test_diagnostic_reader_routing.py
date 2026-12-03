"""Metadata-only caller controls; never invoke a CLI, parser or self-test."""
import copy
import importlib.util
from pathlib import Path
import unittest
from unittest import mock

from test_reader_routing import provenance_fixture


def load_fixed(name, filename):
    path = Path(__file__).resolve().parents[2] / 'tests/System.Text.Xml.Tests' / filename
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


historical = load_fixed('historical_diagnostic_transport', 'verify-diagnostic-transport.py')
public = load_fixed('public_diagnostic_transport', 'verify-public-diagnostic-transport.py')


class NextPhase(Exception):
    pass


class RowBoundary(dict):
    def __getitem__(self, key):
        if key == 'Results':
            raise NextPhase('row access')
        return super().__getitem__(key)


class DiagnosticReaderRoutingTests(unittest.TestCase):
    def test_generation_and_exact_metadata_parity_precede_rows_or_definitions(self):
        current = provenance_fixture(True)
        legacy = {k: value for k, value in current.items()
                  if k not in ('RoutingContract', 'HistoricalReaderProvenance')}
        consolidated = dict(current, RoutingContract='consolidated-core-reader-source-v2')
        for module, rejection in ((historical, RuntimeError), (public, ValueError)):
            def check(left, right):
                if module is historical:
                    module.check_parity(RowBoundary(left), RowBoundary(right))
                else:
                    module.verify(left, right, 'unused-archive')

            with mock.patch.object(public, 'definitions', side_effect=NextPhase('definitions')) as definitions, \
                    mock.patch.object(public, 'read') as read:
                for value in (legacy, current, consolidated):
                    with self.subTest(module=module.__name__, generation='equal'), self.assertRaises(NextPhase):
                        check(value, copy.deepcopy(value))
                definitions.reset_mock()
                for left, right in ((legacy, current), (current, legacy),
                                    (current, consolidated), (consolidated, current),
                                    (legacy, consolidated), (consolidated, legacy)):
                    with self.subTest(module=module.__name__, generation='mixed'), \
                            self.assertRaisesRegex(rejection, 'routing generation'):
                        check(left, right)
                # Individually valid identities still must be exactly equal across reports.
                for key in ('Sha256', 'InformationalVersion', 'SourceRevisionBuildAssertion'):
                    changed = copy.deepcopy(current)
                    identity = changed['HistoricalReaderProvenance']['Identity']
                    for component in (identity['Tool'], identity['Components'][0]):
                        component[key] = 'c' * 64 if key == 'Sha256' else 'other-synthetic-assertion'
                    with self.subTest(module=module.__name__, key=key), \
                            self.assertRaisesRegex(rejection, 'routing metadata: HistoricalReaderProvenance'):
                        check(current, changed)
                definitions.assert_not_called()
                read.assert_not_called()

    def test_actual_diagnostic_callers_reject_name_provenance_before_required_fields(self):
        wrong = provenance_fixture(False)
        source = mock.Mock()
        with self.assertRaisesRegex(ValueError, 'historical reader provenance'):
            public.validate(wrong, {}, source, False)
        source.assert_not_called()
        self.assertEqual(source.mock_calls, [])
        with self.assertRaisesRegex(ValueError, 'historical reader provenance'):
            historical.check_parity(wrong, wrong)
        with mock.patch.object(public, 'definitions') as definitions, mock.patch.object(public, 'read') as read:
            with self.assertRaisesRegex(ValueError, 'historical reader provenance'):
                public.verify(wrong, wrong, 'unused-archive')
            definitions.assert_not_called()
            read.assert_not_called()


if __name__ == '__main__':
    unittest.main()
