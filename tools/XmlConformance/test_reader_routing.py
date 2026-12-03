"""Synthetic metadata assertions only, not execution or original corpus evidence."""
import copy
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).with_name('reader-routing.py'))
routing = importlib.util.module_from_spec(spec)
spec.loader.exec_module(routing)

# Independent literals: never derive expected identities from the verifier.
CONTRACT = 'historical-native-reader-source-v1'
EXCEPTION = 'System.Text.Xml.XmlProcessingException'
MATRIX_LABEL = ('Engine is a logical selection key. production with --production-native-reader is the '
                'nonshipping historical native control, not the shipping owned factory; '
                'EngineIdentity.Components records the actual route. Other engines retain their existing meaning.')
NAME_KEYS = ('When present: ProductionReader/ProductionTextReader and Dom/LinqViaProductionReader in non-public schemas, '
             'ProductionOutputReread/ProductionOutputTextReader in non-public schemas; '
             'Utf8WriterRoundtrip.ProductionOutputReread in every schema; NativeControls and NativeOutputReread in public schema. '
             'These are historical nonshipping controls, not shipping factories. ViaCandidateReader stays experimental in every schema.')
DIAGNOSTIC_SCOPE = ('Observations, TransportParity and DecodedControls retain their legacy logical engine key; '
                    'plain reader loops, not serializer binding or a shipping wrapper.')
ROUTES = {
    'owned': ('production', [('production-public-candidate-reader', 'System.Text.Xml'),
                             ('System.Xml-support-not-production-parser', 'System.Private.Xml')]),
    'event': ('production', [('production-public-event-reader', 'System.Text.Xml'),
                             ('System.Xml-support-not-production-parser', 'System.Private.Xml')]),
    'decoded-public': ('production', [('production-public-decoded-reader', 'System.Text.Xml'),
                                      ('System.Xml-support-not-production-parser', 'System.Private.Xml')]),
    'historical': ('production', [('nonshipping-historical-native-reader-guard', 'XmlConformance'),
                                  ('System.Xml-parser', 'System.Private.Xml'),
                                  ('historical-owned-reader-base', 'System.Text.Xml')]),
    'experimental': ('experimental', [('public-experimental-UTF8-token', 'System.Text.Xml')]),
    'decoded': ('decoded', [('decoded-experimental', 'System.Text.Xml.Reader.Experimental'),
                            ('decoded-owned-reader-base', 'System.Text.Xml'),
                            ('System.Xml-support-not-production-parser', 'System.Private.Xml')]),
    'decoded-xml11': ('decoded-xml11', [('decoded-xml11-experimental', 'System.Text.Xml.Reader.Experimental'),
                                      ('decoded-owned-reader-base', 'System.Text.Xml'),
                                      ('System.Xml-support-not-production-parser', 'System.Private.Xml')]),
    'inventory': ('none-inventory-only', []),
}


CONSOLIDATED_CONTRACT = 'consolidated-core-reader-source-v2'


def identity_fixture(route, consolidated=False):
    engine, roles = ROUTES[route]
    if consolidated and route in ('decoded', 'decoded-xml11'):
        roles = [('decoded-xml11-historical-profile' if route == 'decoded-xml11'
                  else 'decoded-historical-profile', 'System.Text.Xml'), *roles[1:]]
    def component(role, name):
        return dict(Role=role, Name=name, AssemblyVersion='1.0', InformationalVersion='synthetic-info',
                    FileVersion='1.0', SourceRevisionBuildAssertion='synthetic-source', Sha256='b' * 64,
                    HashStatus='observed-on-disk-file-not-verified-loaded-image')
    return dict(Engine=engine, OwnedExceptionType=EXCEPTION,
                BuildAssertion=dict(SourceRevisionId='synthetic-source', NETCoreSdkVersion='synthetic-sdk',
                                    Status='unverified-build-assertion'),
                VerifiedSourceBinaryProvenance=False,
                Runtime=dict(Framework='synthetic-runtime', Version='synthetic-version'),
                Tool=component('XmlConformance', 'XmlConformance'),
                Components=[component(role, name) for role, name in roles],
                Limitations='Invented report metadata; no execution or authenticated binary provenance.')


def matrix_fixture(route, consolidated=False):
    value = dict(RoutingContract=CONSOLIDATED_CONTRACT if consolidated else CONTRACT,
                 EngineLabelSemantics=MATRIX_LABEL, Mode='edition-matrix',
                 Engine=ROUTES[route][0], Runtime='synthetic-runtime',
                 EngineIdentity=identity_fixture(route, consolidated))
    if consolidated and route in ('decoded', 'decoded-xml11'):
        value['DecodedPolicy'] = dict(Reader='System.Text.Xml.Internal.Reader.CandidateXmlReader',
            ReaderContract='System.Text.Xml.CoreXmlReader', HistoricalExperimentalSemantics=True)
    return value


def provenance_fixture(diagnostic):
    value = dict(ReaderBackend='nonshipping-historical-native-reader', Identity=identity_fixture('historical'))
    value.update(dict(LegacyEngineKey='production-secure', Scope=DIAGNOSTIC_SCOPE) if diagnostic else
                 dict(LegacyLogicalKeys=NAME_KEYS))
    return dict(RoutingContract=CONTRACT, OwnedExceptionType=EXCEPTION,
                Runtime='synthetic-runtime', HistoricalReaderProvenance=value)


class ReaderRoutingMetadataTests(unittest.TestCase):
    def test_exact_marked_and_unmarked_shapes(self):
        for fields in (('EngineLabelSemantics',), ('HistoricalReaderProvenance',), ('ReaderBackend',)):
            self.assertFalse(routing.marked({}, *fields))
            value = dict(RoutingContract=CONTRACT, **{key: 'synthetic' for key in fields})
            self.assertTrue(routing.marked(value, *fields))
            for key in ('RoutingContract', *fields):
                changed = dict(value)
                changed.pop(key)
                with self.subTest(fields=fields, missing=key), self.assertRaises(ValueError):
                    routing.marked(changed, *fields)
            for key in {'EngineLabelSemantics', 'HistoricalReaderProvenance', 'ReaderBackend'} - set(fields):
                with self.subTest(fields=fields, extra=key), self.assertRaises(ValueError):
                    routing.marked(dict(value, **{key: 'mixed'}), *fields)
            for marker in ('unknown', '', None, True):
                with self.subTest(marker=marker), self.assertRaises(ValueError):
                    routing.marked(dict(value, RoutingContract=marker), *fields)

    def test_all_explicit_route_role_and_name_literals(self):
        for route, (engine, roles) in ROUTES.items():
            value = identity_fixture(route)
            before = copy.deepcopy(value)
            with self.subTest(route=route):
                routing.identity(value, route, 'synthetic-runtime')
                self.assertEqual(value, before)
                self.assertEqual(value['Engine'], engine)
                self.assertEqual([(c['Role'], c['Name']) for c in value['Components']], roles)
                for index in range(len(roles) + 1):
                    for key in ('Role', 'Name'):
                        changed = copy.deepcopy(value)
                        [changed['Tool'], *changed['Components']][index][key] = 'wrong-literal'
                        with self.subTest(index=index, key=key), self.assertRaises(ValueError):
                            routing.identity(changed, route)

    def test_identity_exact_shapes_and_provenance_markers(self):
        value = identity_fixture('owned')
        for path in ((), ('BuildAssertion',), ('Runtime',), ('Tool',)):
            original = value
            for key in path:
                original = original[key]
            for key in (*original, 'Unexpected'):
                changed = copy.deepcopy(value)
                target = changed
                for part in path:
                    target = target[part]
                if key == 'Unexpected':
                    target[key] = 'extra'
                else:
                    target.pop(key)
                with self.subTest(path=path, key=key), self.assertRaises(ValueError):
                    routing.identity(changed, 'owned')
        for key, wrong in (('Engine', 'experimental'), ('OwnedExceptionType', 'System.Xml.XmlException'),
                           ('VerifiedSourceBinaryProvenance', True), ('VerifiedSourceBinaryProvenance', 0),
                           ('Limitations', ''), ('Components', {})):
            with self.subTest(key=key, wrong=wrong), self.assertRaises(ValueError):
                routing.identity(dict(value, **{key: wrong}), 'owned')
        for path, key, wrong in (
                ('BuildAssertion', 'Status', 'verified'), ('BuildAssertion', 'SourceRevisionId', ''),
                ('BuildAssertion', 'NETCoreSdkVersion', None), ('Runtime', 'Version', ''),
                ('Runtime', 'Framework', None), ('Tool', 'Sha256', 'A' * 64),
                ('Tool', 'Sha256', 'b' * 63), ('Tool', 'HashStatus', 'verified-loaded-image'),
                ('Tool', 'AssemblyVersion', ''), ('Tool', 'InformationalVersion', None),
                ('Tool', 'FileVersion', 1), ('Tool', 'SourceRevisionBuildAssertion', '')):
            changed = copy.deepcopy(value)
            changed[path][key] = wrong
            with self.subTest(path=path, key=key), self.assertRaises(ValueError):
                routing.identity(changed, 'owned')
        for components in ([], value['Components'][::-1], value['Components'] * 2):
            with self.subTest(components=components), self.assertRaises(ValueError):
                routing.identity(dict(value, Components=components), 'owned')
        with self.assertRaises(ValueError):
            routing.identity(value, 'owned', 'different-runtime')

    def test_historical_guard_equals_tool_on_every_non_role_field(self):
        value = identity_fixture('historical')
        self.assertEqual({k: v for k, v in value['Tool'].items() if k != 'Role'},
                         {k: v for k, v in value['Components'][0].items() if k != 'Role'})
        for key in value['Tool'].keys() - {'Role'}:
            for target in ('tool', 'guard'):
                changed = copy.deepcopy(value)
                component = changed['Tool'] if target == 'tool' else changed['Components'][0]
                component[key] = 'c' * 64 if key == 'Sha256' else 'different'
                with self.subTest(key=key, target=target), self.assertRaises(ValueError):
                    routing.identity(changed, 'historical')
        changed = copy.deepcopy(value)
        for component in (changed['Tool'], changed['Components'][0]):
            component['Sha256'] = 'c' * 64
        routing.identity(changed, 'historical')

    def test_matrix_modes_engines_runtime_and_unmarked_history(self):
        for route in ROUTES:
            value = matrix_fixture(route)
            self.assertTrue(routing.matrix(value, route))
            for key, wrong in (('Mode', 'other-mode'), ('Engine', 'wrong-engine'),
                               ('Runtime', 'different-runtime'), ('EngineLabelSemantics', 'shortened')):
                with self.subTest(route=route, key=key), self.assertRaises(ValueError):
                    routing.matrix(dict(value, **{key: wrong}), route)
            unmarked = {k: v for k, v in value.items() if k not in ('RoutingContract', 'EngineLabelSemantics')}
            if route == 'historical':
                with self.assertRaises(ValueError):
                    routing.matrix(unmarked, route)
            else:
                self.assertFalse(routing.matrix(unmarked, route))
        for role in ('nonshipping-historical-native-reader-guard', 'historical-owned-reader-base'):
            with self.subTest(role=role), self.assertRaises(ValueError):
                routing.matrix(dict(EngineIdentity=dict(Components=[dict(Role=role)])), 'historical')

    def test_consolidated_routes_and_mixed_generation_controls(self):
        for route in ROUTES:
            value = matrix_fixture(route, consolidated=True)
            self.assertEqual(routing.matrix(value, route), 'consolidated-core-reader-source-v2')
            self.assertEqual(routing.matrix(matrix_fixture(route), route), 'historical-native-reader-source-v1')
            if route not in ('decoded', 'decoded-xml11'):
                continue
            for change in ('old-marker', 'unmarked', 'old-role', 'old-assembly', 'old-reader',
                           'missing-profile', 'false-profile', 'integer-profile', 'different-core'):
                changed = copy.deepcopy(value)
                if change == 'old-marker':
                    changed['RoutingContract'] = CONTRACT
                elif change == 'unmarked':
                    for key in ('RoutingContract', 'EngineLabelSemantics'):
                        changed.pop(key)
                elif change == 'old-role':
                    changed['EngineIdentity']['Components'][0]['Role'] = ROUTES[route][1][0][0]
                elif change == 'old-assembly':
                    changed['EngineIdentity']['Components'][0]['Name'] = 'System.Text.Xml.Reader.Experimental'
                elif change == 'old-reader':
                    changed['DecodedPolicy']['Reader'] = 'System.Text.Xml.Experimental.Reader.CandidateXmlReader'
                elif change == 'missing-profile':
                    changed['DecodedPolicy'].pop('HistoricalExperimentalSemantics')
                elif change in ('false-profile', 'integer-profile'):
                    changed['DecodedPolicy']['HistoricalExperimentalSemantics'] = False if change == 'false-profile' else 1
                else:
                    changed['EngineIdentity']['Components'][1]['Sha256'] = 'c' * 64
                with self.subTest(route=route, change=change), self.assertRaises(ValueError):
                    routing.matrix(changed, route)
            for marked in (False, True):
                legacy = matrix_fixture(route)
                if not marked:
                    for key in ('RoutingContract', 'EngineLabelSemantics'):
                        legacy.pop(key)
                legacy['DecodedPolicy'] = copy.deepcopy(value['DecodedPolicy'])
                with self.subTest(route=route, marked=marked), self.assertRaises(ValueError):
                    routing.matrix(legacy, route)
                legacy.pop('DecodedPolicy')
                legacy['EngineIdentity']['Components'][0]['Name'] = 'System.Text.Xml'
                with self.subTest(route=route, mixed_assembly=True), self.assertRaises(ValueError):
                    routing.matrix(legacy, route)
            legacy = matrix_fixture(route)
            legacy['RoutingContract'] = CONSOLIDATED_CONTRACT
            with self.assertRaises(ValueError):
                routing.matrix(legacy, route)

    def test_current_and_legacy_policy_literals(self):
        self.assertEqual(routing.policy(True), {'ReaderBackend': 'owned-core-reader'})
        self.assertEqual(routing.policy(False), {'UseNativeReader': False})

    def test_name_and_diagnostic_provenance_exact_keys_backend_and_scope(self):
        for diagnostic in (False, True):
            value = provenance_fixture(diagnostic)
            before = copy.deepcopy(value)
            self.assertTrue(routing.provenance(value, diagnostic))
            self.assertEqual(value, before)
            self.assertFalse(routing.provenance({}, diagnostic))
            for key in value['HistoricalReaderProvenance']:
                for action in ('missing', 'changed'):
                    changed = copy.deepcopy(value)
                    provenance = changed['HistoricalReaderProvenance']
                    if action == 'missing':
                        provenance.pop(key)
                    else:
                        provenance[key] = 'inconsistent'
                    with self.subTest(diagnostic=diagnostic, key=key, action=action), self.assertRaises(ValueError):
                        routing.provenance(changed, diagnostic)
            changed = copy.deepcopy(value)
            changed['HistoricalReaderProvenance']['Unexpected'] = 'extra'
            with self.assertRaises(ValueError):
                routing.provenance(changed, diagnostic)
            for key, wrong in (('OwnedExceptionType', 'System.Xml.XmlException'),
                               ('HistoricalReaderProvenance', None)):
                with self.subTest(key=key), self.assertRaises(ValueError):
                    routing.provenance(dict(value, **{key: wrong}), diagnostic)
            with self.assertRaises(ValueError):
                routing.provenance(value, not diagnostic)
        value = provenance_fixture(True)
        value['Runtime'] = 'different-runtime'
        with self.assertRaises(ValueError):
            routing.provenance(value, True)

    def test_namespace_backend_exact_owned_and_historical_metadata(self):
        for historical in (False, True):
            route = 'historical' if historical else 'owned'
            backend = 'nonshipping-historical-native-reader' if historical else 'owned-core-reader'
            value = dict(RoutingContract=CONTRACT, ReaderBackend=backend,
                         Runtime='synthetic-runtime', EngineIdentity=identity_fixture(route))
            self.assertTrue(routing.backend(value, historical))
            self.assertFalse(routing.backend({}, historical))
            for key, wrong in (('ReaderBackend', 'unknown'), ('Runtime', 'different-runtime'),
                               ('EngineIdentity', identity_fixture('event'))):
                with self.subTest(historical=historical, key=key), self.assertRaises(ValueError):
                    routing.backend(dict(value, **{key: wrong}), historical)
            with self.assertRaises(ValueError):
                routing.backend(value, not historical)


if __name__ == '__main__':
    unittest.main()
