"""Exact marked reader-routing metadata for offline report verification.

Unmarked reports keep their existing verifier contracts. This only validates
reported identities; disk-hash assertions do not authenticate loaded images.
"""
import re

LEGACY_ROUTING = 'historical-native-reader-source-v1'
ROUTING = 'consolidated-core-reader-source-v2'
RAW_READER = 'System.Text.Xml.Internal.Reader.CandidateXmlReader'
LEGACY_RAW_READER = 'System.Text.Xml.Experimental.Reader.CandidateXmlReader'
RAW_EXCEPTION = 'System.Text.Xml.Internal.Reader.ParserFailure'
LEGACY_RAW_EXCEPTION = 'System.Text.Xml.Experimental.Reader.ParserFailure'
OWNED = 'owned-core-reader'
HISTORICAL = 'nonshipping-historical-native-reader'
EXCEPTION = 'System.Text.Xml.XmlProcessingException'
MATRIX_LABEL = ('Engine is a logical selection key. production with --production-native-reader is the '
                'nonshipping historical native control, not the shipping owned factory; '
                'EngineIdentity.Components records the actual route. Other engines retain their existing meaning.')
DIAGNOSTIC_SCOPE = ('Observations, TransportParity and DecodedControls retain their legacy logical engine key; '
                    'plain reader loops, not serializer binding or a shipping wrapper.')
NAME_KEYS = ('When present: ProductionReader/ProductionTextReader and Dom/LinqViaProductionReader in non-public schemas, '
             'ProductionOutputReread/ProductionOutputTextReader in non-public schemas; '
             'Utf8WriterRoundtrip.ProductionOutputReread in every schema; NativeControls and NativeOutputReread in public schema. '
             'These are historical nonshipping controls, not shipping factories. ViaCandidateReader stays experimental in every schema.')
ROUTING_FIELDS = {'RoutingContract', 'ReaderBackend', 'EngineLabelSemantics', 'HistoricalReaderProvenance'}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def marked(report, *fields):
    present = ROUTING_FIELDS.intersection(report)
    if 'RoutingContract' not in report:
        require(not present, 'routing metadata without routing contract')
        return False
    require(report['RoutingContract'] in (LEGACY_ROUTING, ROUTING) and present == {'RoutingContract', *fields},
            'unknown or inconsistent reader routing contract')
    # Preserve the exact generation for cross-report parity, not just marked/unmarked.
    return report['RoutingContract']


def policy(current):
    return {'ReaderBackend': OWNED} if current else {'UseNativeReader': False}


def identity(value, route, runtime=None, contract=LEGACY_ROUTING):
    support = ('System.Xml-support-not-production-parser', 'System.Private.Xml')
    routes = {
        'owned': ('production', [('production-public-candidate-reader', 'System.Text.Xml'), support]),
        'event': ('production', [('production-public-event-reader', 'System.Text.Xml'), support]),
        'decoded-public': ('production', [('production-public-decoded-reader', 'System.Text.Xml'), support]),
        'historical': ('production', [('nonshipping-historical-native-reader-guard', 'XmlConformance'),
                                      ('System.Xml-parser', 'System.Private.Xml'),
                                      ('historical-owned-reader-base', 'System.Text.Xml')]),
        'experimental': ('experimental', [('public-experimental-UTF8-token', 'System.Text.Xml')]),
        'decoded': ('decoded', [('decoded-experimental', 'System.Text.Xml.Reader.Experimental'),
                                ('decoded-owned-reader-base', 'System.Text.Xml'), support]),
        'decoded-xml11': ('decoded-xml11', [('decoded-xml11-experimental', 'System.Text.Xml.Reader.Experimental'),
                                           ('decoded-owned-reader-base', 'System.Text.Xml'), support]),
        'inventory': ('none-inventory-only', []),
    }
    require(contract in (LEGACY_ROUTING, ROUTING), 'unknown identity routing contract')
    if contract == ROUTING:
        routes['decoded'] = ('decoded', [('decoded-historical-profile', 'System.Text.Xml'),
                                         ('decoded-owned-reader-base', 'System.Text.Xml'), support])
        routes['decoded-xml11'] = ('decoded-xml11', [('decoded-xml11-historical-profile', 'System.Text.Xml'),
                                                    ('decoded-owned-reader-base', 'System.Text.Xml'), support])
    engine, roles = routes[route]
    require(isinstance(value, dict) and set(value) == {'Engine', 'OwnedExceptionType', 'BuildAssertion',
            'VerifiedSourceBinaryProvenance', 'Runtime', 'Tool', 'Components', 'Limitations'}, 'routing identity shape')
    require(value['Engine'] == engine and value['OwnedExceptionType'] == EXCEPTION and
            value['VerifiedSourceBinaryProvenance'] is False, 'routing identity engine/exception/provenance')
    assertion = value['BuildAssertion']
    require(isinstance(assertion, dict) and set(assertion) == {'SourceRevisionId', 'NETCoreSdkVersion', 'Status'} and
            assertion['Status'] == 'unverified-build-assertion' and
            all(isinstance(v, str) and v for v in assertion.values()), 'routing build assertion')
    actual_runtime = value['Runtime']
    require(isinstance(actual_runtime, dict) and set(actual_runtime) == {'Framework', 'Version'} and
            all(isinstance(v, str) and v for v in actual_runtime.values()) and
            (runtime is None or actual_runtime['Framework'] == runtime), 'routing runtime identity')
    require(isinstance(value['Limitations'], str) and value['Limitations'], 'routing identity limitations')
    require(isinstance(value['Components'], list), 'routing components')
    components = [value['Tool'], *value['Components']]
    expected = [('XmlConformance', 'XmlConformance'), *roles]
    require(len(components) == len(expected), 'routing component count')
    for component, (role, name) in zip(components, expected):
        require(isinstance(component, dict) and set(component) == {'Role', 'Name', 'AssemblyVersion',
                'InformationalVersion', 'FileVersion', 'SourceRevisionBuildAssertion', 'Sha256', 'HashStatus'},
                'routing component shape')
        require((component['Role'], component['Name']) == (role, name), 'routing component role/assembly')
        require(all(isinstance(component[k], str) and component[k] for k in
                    ('AssemblyVersion', 'InformationalVersion', 'FileVersion', 'SourceRevisionBuildAssertion')),
                'routing component metadata')
        require(isinstance(component['Sha256'], str) and re.fullmatch('[0-9a-f]{64}', component['Sha256']) and
                component['HashStatus'] == 'observed-on-disk-file-not-verified-loaded-image', 'routing component hash')
    if contract == ROUTING and route in ('decoded', 'decoded-xml11'):
        require({k: v for k, v in value['Components'][0].items() if k != 'Role'} ==
                {k: v for k, v in value['Components'][1].items() if k != 'Role'},
                'decoded profile/base identity mismatch')
    if route == 'historical':
        require({k: v for k, v in components[0].items() if k != 'Role'} ==
                {k: v for k, v in components[1].items() if k != 'Role'}, 'historical guard/tool identity mismatch')


def matrix(report, route):
    current = marked(report, 'EngineLabelSemantics')
    if current:
        require(report['EngineLabelSemantics'] == MATRIX_LABEL, 'matrix engine label semantics')
        identity(report['EngineIdentity'], route, report['Runtime'], current)
        require(report.get('Mode') == 'edition-matrix' and report.get('Engine') == report['EngineIdentity']['Engine'],
                'matrix routing engine label mismatch')
    else:
        # Historical role names belong only to the new marked contract, even
        # when an old verifier would not have inspected components at all.
        value = report.get('EngineIdentity')
        if isinstance(value, dict) and isinstance(value.get('Components'), list):
            require(not any(isinstance(c, dict) and c.get('Role') in
                            ('nonshipping-historical-native-reader-guard', 'historical-owned-reader-base',
                             'decoded-historical-profile', 'decoded-xml11-historical-profile')
                            for c in value['Components']), 'historical component without routing contract')
            if route in ('decoded', 'decoded-xml11'):
                require(not any(isinstance(c, dict) and c.get('Role') in
                                ('decoded-experimental', 'decoded-xml11-experimental') and
                                c.get('Name') == 'System.Text.Xml' for c in value['Components']),
                        'consolidated decoded assembly without v2 routing contract')
    decoded = report.get('DecodedPolicy')
    if route in ('decoded', 'decoded-xml11') and current == ROUTING:
        require(isinstance(decoded, dict) and decoded.get('Reader') == RAW_READER and
                decoded.get('HistoricalExperimentalSemantics') is True and
                decoded.get('ReaderContract') == 'System.Text.Xml.CoreXmlReader', 'consolidated decoded policy')
    elif isinstance(decoded, dict):
        require('HistoricalExperimentalSemantics' not in decoded and
                decoded.get('Reader', LEGACY_RAW_READER) == LEGACY_RAW_READER,
                'consolidated decoded policy without v2 routing contract')
    return current


def provenance(report, diagnostic=False):
    current = marked(report, 'HistoricalReaderProvenance')
    if current:
        require(report.get('OwnedExceptionType') == EXCEPTION, 'routing owned exception marker')
        value = report['HistoricalReaderProvenance']
        expected = ({'LegacyEngineKey': 'production-secure', 'Scope': DIAGNOSTIC_SCOPE} if diagnostic else
                    {'LegacyLogicalKeys': NAME_KEYS})
        expected['ReaderBackend'] = HISTORICAL
        require(isinstance(value, dict) and set(value) == {*expected, 'Identity'} and
                all(value[k] == v for k, v in expected.items()), 'historical reader provenance')
        identity(value['Identity'], 'historical', report['Runtime'] if diagnostic else None, current)
    return current


def backend(report, historical):
    current = marked(report, 'ReaderBackend')
    if current:
        require(report['ReaderBackend'] == (HISTORICAL if historical else OWNED), 'reader backend')
        identity(report['EngineIdentity'], 'historical' if historical else 'owned', report.get('Runtime'), current)
    return current
