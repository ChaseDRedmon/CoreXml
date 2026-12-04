"""Metadata-only identity prefix checks; no corpus rows or XML inputs."""
import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location(
    'verify_xml11_matrix', Path(__file__).with_name('verify-xml11-matrix.py'))
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)


class NextPhase(Exception):
    pass


class IdentityPrefix(dict):
    def __getitem__(self, key):
        # This is the first actual verifier access after all identity checks.
        if key == 'ProcessingAxes':
            raise NextPhase
        return super().__getitem__(key)


def component(role, name):
    return dict(Role=role, Name=name, Sha256='a' * 64,
                HashStatus='observed-on-disk-file-not-verified-loaded-image')


def report(marker=True):
    components = [component('decoded-xml11-experimental', 'System.Text.Xml.Reader'),
                  component('System.Xml-support-not-production-parser', 'System.Private.Xml')]
    identity = dict(Engine='decoded-xml11', VerifiedSourceBinaryProvenance=False,
                    BuildAssertion=dict(Status='unverified-build-assertion'),
                    Tool=component('XmlConformance', 'XmlConformance'), Components=components)
    decoded = {}
    if marker:
        decoded['ReaderContract'] = 'System.Text.Xml.CoreXmlReader'
        components.insert(1, component('decoded-owned-reader-base', 'System.Text.Xml'))
    return IdentityPrefix(Mode='edition-matrix', Engine='decoded-xml11',
                          BehaviorSelection='all-applicable', SelectedCases=[],
                          ManifestSha256=v.MANIFEST_HASH, HistoricalEditionAdjudication=None,
                          EngineIdentity=identity, DecodedPolicy=decoded)


class MarkedIdentityPrefixTests(unittest.TestCase):
    def test_marked_xml11_requires_owned_base_and_exact_current_identity(self):
        from test_reader_routing import matrix_fixture

        for consolidated in (False, True):
            value = report()
            value.update(matrix_fixture('decoded-xml11', consolidated=consolidated))
            with self.subTest(consolidated=consolidated), self.assertRaises(NextPhase):
                v.verify(value, None)
        # Keep the original v1 mutation controls below.
        value = report()
        value.update(matrix_fixture('decoded-xml11'))
        for change in ('missing-contract', 'missing-base', 'wrong-base', 'wrong-assembly', 'extra-base'):
            changed = copy.deepcopy(value)
            components = changed['EngineIdentity']['Components']
            if change == 'missing-contract':
                changed['DecodedPolicy'].pop('ReaderContract')
            elif change == 'missing-base':
                components.pop(1)
            elif change == 'wrong-base':
                components[1]['Role'] = 'historical-owned-reader-base'
            elif change == 'wrong-assembly':
                components[0]['Name'] = 'System.Text.Xml.Reader'
            else:
                components.insert(1, copy.deepcopy(components[1]))
            with self.subTest(change=change), self.assertRaises((ValueError, KeyError)):
                v.verify(changed, None)


class IdentityPrefixTests(unittest.TestCase):
    def test_current_and_legacy_prefixes_reach_processing_axes(self):
        for marker in (True, False):
            with self.subTest(marker=marker), self.assertRaises(NextPhase):
                v.verify(report(marker), None)

    def test_invalid_reader_contract_markers_fail_before_next_phase(self):
        for marker in (None, '', 'OtherReader'):
            value = report()
            value['DecodedPolicy']['ReaderContract'] = marker
            with self.subTest(marker=marker), self.assertRaisesRegex(ValueError, 'ReaderContract:'):
                v.verify(value, None)

    def test_component_role_migrations_are_strict(self):
        current, legacy = report(), report(False)
        expected = current['EngineIdentity']['Components']
        role_lists = [legacy['EngineIdentity']['Components'], expected[:-1],
                      expected + [expected[-1]], [expected[0], expected[0], expected[2]],
                      list(reversed(expected))]
        for roles in role_lists:
            value = report()
            value['EngineIdentity']['Components'] = copy.deepcopy(roles)
            with self.subTest(roles=[c['Role'] for c in roles]), self.assertRaisesRegex(ValueError, 'Wrong engine components'):
                v.verify(value, None)
        legacy['EngineIdentity']['Components'] = copy.deepcopy(expected)
        with self.assertRaisesRegex(ValueError, 'Wrong engine components'):
            v.verify(legacy, None)
        current['EngineIdentity']['Components'][1]['Name'] = 'Other'
        with self.assertRaisesRegex(ValueError, 'Name:'):
            v.verify(current, None)

    def test_component_and_tool_hashes_are_required(self):
        for marker in (True, False):
            for target in ('component', 'tool'):
                for patch in (dict(Sha256=None), dict(Sha256='A' * 64),
                              dict(Sha256='a' * 63), dict(HashStatus='wrong')):
                    value = report(marker)
                    identity = value['EngineIdentity']
                    item = identity['Components'][0] if target == 'component' else identity['Tool']
                    item.update(patch)
                    with self.subTest(marker=marker, target=target, patch=patch), self.assertRaisesRegex(ValueError, 'Missing component identity'):
                        v.verify(value, None)

    def test_engine_provenance_and_build_status_are_strict(self):
        for marker in (True, False):
            for key, invalid in (('Engine', 'other'), ('VerifiedSourceBinaryProvenance', True)):
                value = report(marker)
                value['EngineIdentity'][key] = invalid
                with self.subTest(marker=marker, key=key), self.assertRaisesRegex(ValueError, key + ':'):
                    v.verify(value, None)
            value = report(marker)
            value['EngineIdentity']['BuildAssertion']['Status'] = 'passed'
            with self.subTest(marker=marker, key='Status'), self.assertRaisesRegex(ValueError, 'Status:'):
                v.verify(value, None)


if __name__ == '__main__':
    unittest.main()
