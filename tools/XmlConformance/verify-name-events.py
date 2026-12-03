#!/usr/bin/env python3
"""Verify a finite name-event projection report against immutable original inputs."""
import argparse
import importlib.util
import base64
import binascii
import collections
import hashlib
import json
from pathlib import Path
import re
import sys
import zipfile

# Load only the trusted repository helper, including under Python -I -S -B.
_routing_spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).resolve().with_name('reader-routing.py'))
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

ARCHIVE_SHA256 = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
PINS_SHA256 = '9285c904addeaf708a3c595d39dd54458b67768815ca4f676176d422bec0000c'


def require(condition, message):
    if not condition:
        raise ValueError(message)


def event(role, location, target):
    return {'Role': role, 'Location': location, 'Target': target,
            'CodePoints': [f'U+{ord(c):04X}' for c in target]}


def derive(text):
    # Full matches only, on hash-qualified original UTF8. No general XML grammar.
    m = re.fullmatch(r'<!DOCTYPE animal \[\r\n<!ELEMENT animal ANY>\r\n<\?([^\s<>?]+) ([^<>]*)\?>\r\n\]>\r\n<animal/>\r\n', text)
    if m:
        return 'subset-pi', [event('processing-instruction', 'internal-subset', m[1])]
    m = re.fullmatch(r'<\?([^\s<>?]+) ([^<>]*)\?>\r\n<([^\s<>/]+)/>\r\n', text)
    if m:
        return 'prolog-pi-element', [event('processing-instruction', 'prolog', m[1]),
                                    event('element', 'document', m[3])]
    m = re.fullmatch(r'<!DOCTYPE doc \[\r\n<!ENTITY e "<([^<>]+)></\1>">\r\n\]>\r\n<doc>&e;</doc>\r\n', text)
    if m:
        require(m[1] in ('&#x309a;', 'X&#xe5c;'), 'unknown replacement text')
        target = '\u309a' if m[1] == '&#x309a;' else 'X\u0e5c'
        return 'entity-element', [event('element', 'entity-replacement', target)]
    m = re.fullmatch(r'<!--[^<>]*-->\n<([^\s<>/]+)/>\n\n?', text)
    if m:
        return 'element', [event('element', 'document', m[1])]
    # One finite multi-name fixture. Declarations and child tags must agree exactly.
    m = re.fullmatch(r'<!DOCTYPE LegalNameChar \[\n(.*?)\]>\n<!--[^<>]*-->\n<LegalNameChar>\t\n(.*?)</LegalNameChar>', text, re.S)
    require(m is not None, 'unrecognized cohort template')
    declarations = m[1].splitlines()
    require(declarations[0] == '<!ELEMENT LegalNameChar ANY>', 'root declaration')
    names = []
    for line in declarations[1:]:
        d = re.fullmatch(r'<!ELEMENT (LegalNameChar[^\s<>]*) ANY>', line)
        require(d is not None, 'declaration template')
        names.append(d[1])
    require(m[2] == ''.join('\t<' + n + '/>\n' for n in names), 'child/declaration order')
    return 'dtd-element', ([event('element-declaration', 'internal-subset', n) for n in names]
                           + [event('element', 'document', n) for n in names])


# Canonical JSON of all ordered rows, including identities, roles and literals.
ORACLE_SHA256 = 'a4600bafaffe7de45b32fb5eccbcffe03c24892a13d7056b93f422997dd83093'

def snapshot(path, limit):
    with path.open('rb') as stream:
        data = stream.read(limit + 1)
    require(len(data) <= limit, str(path) + ': size limit exceeded')
    return data


def canonical(value):
    return json.dumps(value, ensure_ascii=True, sort_keys=True, separators=(',', ':')).encode()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'duplicate JSON key: ' + key)
        result[key] = value
    return result


def verify(archive, pins):
    pin_bytes = snapshot(pins, 1024 * 1024)
    require(hashlib.sha256(pin_bytes).hexdigest() == PINS_SHA256, 'pins identity')
    archive_bytes = snapshot(archive, 64 * 1024 * 1024)
    require(hashlib.sha256(archive_bytes).hexdigest() == ARCHIVE_SHA256, 'archive identity')
    cases = json.loads(pin_bytes)['Cases']
    ids = [c['Id'] for c in cases]
    require(len(ids) == 313 and ids == sorted(set(ids)), 'case count/duplicates/ID order')
    require(len({c['Path'] for c in cases}) == 313, 'duplicate case paths')
    rows = []
    hashes = collections.defaultdict(list)
    import io
    with zipfile.ZipFile(io.BytesIO(archive_bytes)) as z:
        members = z.namelist()
        require(len(members) == len(set(members)), 'duplicate ZIP member')
        for c in cases:
            info = z.getinfo('xmlconf/' + c['Path'])
            require(info.file_size <= 1024 * 1024, c['Id'] + ': member size limit')
            with z.open(info) as stream:
                raw = stream.read(1024 * 1024 + 1)
            require(len(raw) == info.file_size, c['Id'] + ': member size mismatch')
            require(hashlib.sha256(raw).hexdigest() == c['Sha256'], c['Id'] + ': source hash')
            require(not raw.startswith(b'\xef\xbb\xbf'), 'unexpected BOM')
            cohort, events = derive(raw.decode('utf-8', errors='strict'))

            hashes[c['Sha256']].append(c['Id'])
            rows.append(dict(c, Cohort=cohort, ExpectedNameEvents=events))
    duplicates = [v for v in hashes.values() if len(v) > 1]
    require(duplicates == [['ibm-valid-P85-ibm85n14.xml', 'ibm-valid-P85-ibm85n15.xml']], 'duplicate-byte inventory')
    require(hashlib.sha256(canonical(rows)).hexdigest() == ORACLE_SHA256, 'ordered literal oracle drift')
    return {'Schema': 'stx-original-name-oracle-v1', 'ArchiveSha256': ARCHIVE_SHA256,
            'PinsSha256': PINS_SHA256, 'CaseCount': len(rows),
            'Cohorts': dict(sorted(collections.Counter(r['Cohort'] for r in rows).items())),
            'DuplicateByteIds': duplicates,
            'Cases': rows}


def projected(text, cohort, names):
    def node(kind, name, depth=0, value=''):
        return dict(Kind=kind, Name=name, LocalName=name, Prefix='', Namespace='', Value=value, Depth=depth)

    def element(name, depth=0):
        return [node('element', name, depth), node('end', name, depth)]

    pis = [node('PI', m[1], value=m[2].replace('\r\n', '\n').replace('\r', '\n'))
           for m in re.finditer(r'<\?([^\s<>?]+) ([^<>]*)\?>', text)]
    if cohort == 'subset-pi':
        return pis + element('animal')
    if cohort == 'prolog-pi-element':
        return pis + element(names[-1]['Target'])
    if cohort == 'entity-element':
        return [node('element', 'doc')] + element(names[0]['Target'], 1) + [node('end', 'doc')]
    if cohort == 'element':
        return element(names[0]['Target'])
    result = [node('element', 'LegalNameChar')]
    body = text.split('<LegalNameChar>', 1)[1].split('</LegalNameChar>', 1)[0]
    for token in re.split(r'(<[^<>]+/>)', body):
        if token.startswith('<'):
            result.extend(element(token[1:-2], 1))
        elif token:
            result.append(node('text', '', 1, token))
    return result + [node('end', 'LegalNameChar')]


def projected_wire(text, cohort, names):
    """Exact bytes for the five hash-qualified templates, not an XML serializer.

    WriteNode preserves empty source tags via WriteEndElement and explicit end
    tags via WriteFullEndElement. The structured writer emits no indentation,
    uses '/>', and inserts one PI separator only for nonempty data.
    """
    pis = ''.join('<?' + m[1] + (' ' + m[2] if m[2] else '') + '?>'
                  for m in re.finditer(r'<\?([^\s<>?]+) ([^<>]*)\?>',
                                       text.replace('\r\n', '\n').replace('\r', '\n')))
    if cohort == 'subset-pi':
        wire = pis + '<animal/>'
    elif cohort == 'prolog-pi-element':
        wire = pis + '<' + names[-1]['Target'] + '/>'
    elif cohort == 'entity-element':
        name = names[0]['Target']
        wire = '<doc><' + name + '></' + name + '></doc>'
    elif cohort == 'element':
        wire = '<' + names[0]['Target'] + '/>'
    else:
        require(cohort == 'dtd-element', 'unknown wire cohort')
        # The frozen body contains only tabs/LFs and empty child tags. No
        # entities, escaping, attributes, namespaces or arbitrary XML accepted.
        wire = '<LegalNameChar>' + text.split('<LegalNameChar>', 1)[1]
    return wire.encode('utf-8', errors='strict')


def verify_wire(actual, expected, label):
    encoded = actual['OutputBase64']
    limit = 4 * 1024 * 1024
    require(isinstance(encoded, str) and len(encoded) <= 4 * ((limit + 2) // 3),
            label + ': output base64 limit/type')
    wire = base64.b64decode(encoded, validate=True)
    require(len(wire) <= limit and base64.b64encode(wire).decode('ascii') == encoded,
            label + ': output base64 noncanonical or oversized')
    wire.decode('utf-8', errors='strict')
    require(hashlib.sha256(wire).hexdigest() == actual['OutputSha256'],
            label + ': output digest mismatch')
    require(wire == expected, label + ': emitted wire differs from independent finite projection')


# Each schema enables exactly these fields; earlier report shapes remain unchanged.
PUBLIC_SCHEMA = 'name-event-roundtrip-public-v1'
SCHEMAS = {
    PUBLIC_SCHEMA: ('DependencyPaths', 'MetadataPaths', 'RootMetadata', 'ScalarRoundtrip',
                    'MemberRoundtrip', 'ProductionOutputReread', 'ProductionOutputTextReader',
                    'NativeOutputReread', 'NativeNameControls'),
    'name-event-roundtrip-v1': (),
    'name-event-roundtrip-v2': ('DependencyPaths',),
    'name-event-roundtrip-v3': ('DependencyPaths',),
    'name-event-roundtrip-v4': ('DependencyPaths',),
    'name-event-roundtrip-metadata-v1': ('MetadataPaths',),
    'name-event-roundtrip-metadata-v2': ('MetadataPaths', 'RootMetadata'),
    'name-event-roundtrip-scalar-v1': ('MetadataPaths', 'RootMetadata', 'ScalarRoundtrip'),
    'name-event-roundtrip-member-v1': ('MetadataPaths', 'MemberRoundtrip'),
    'name-event-roundtrip-production-output-v1': ('ProductionOutputReread',),
    'name-event-roundtrip-production-output-v2': ('ProductionOutputReread', 'ProductionOutputTextReader'),
    'name-event-roundtrip-utf8-writer-v1': ('Utf8WriterRoundtrip',),
    'name-event-roundtrip-utf8-writer-v2': ('Utf8WriterRoundtrip', 'StreamWriterRoundtrip'),
}
OPTIONAL_FIELDS = set().union(*SCHEMAS.values())


def count(value, limit, label):
    require(type(value) is int and 0 <= value <= limit, label + ': integer count/limit')


def rejection(actual, label, owned=False):
    expected = {'xml-exception-rejection': (
                    'System.Text.Xml.XmlProcessingException' if owned else 'System.Xml.XmlException'),
                'argument-exception-rejection': 'System.ArgumentException'}
    require(actual['Classification'] in expected and
            actual['ExceptionType'] == expected[actual['Classification']] and
            isinstance(actual['Detail'], str) and 0 < len(actual['Detail']) <= 512,
            label + ': constructor rejection type/detail')


def metadata(actual, label, owned=False):
    if actual['Classification'] == 'accepted':
        require(actual['ExceptionType'] is None and actual['Detail'] is None, label + ': accepted error')
    else:
        rejection(actual, label, owned)


SCALAR_TEXT = 'scalar <&> "quoted" \'apostrophe\' — Ω'


def scalar_wire(name, namespace, member):
    # The authenticated finite inventory has no namespaced or attribute members.
    # Do not guess native prefix allocation or claim a general serializer oracle.
    require(namespace == '', 'finite scalar oracle: unexpected namespace')
    text = SCALAR_TEXT.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')
    wire = '<' + name + '>' + text + '</' + name + '>'
    return ('<probe>' + wire + '</probe>' if member else wire).encode('utf-8')


def scalar(actual, member, label, name='root', namespace='', current=False, owned=False):
    if current:
        require(actual['Classification'] == 'matched', label + ': current public roundtrip must match')
    if actual['Classification'] != 'matched':
        rejection(actual, label, owned)
        require(actual['Stage'] == ('construct-member' if member else 'construct-metadata') and
                actual['WireLength'] is None and actual['WireSha256'] is None and
                actual['WireReachedEof'] is False and actual['ValueMatched'] is False and
                actual['WireClassification'] == actual['DeserializeClassification'] == 'not-reached',
                label + ': only constructor rejection is observational')
        return
    count(actual['WireLength'], 65536, label)
    require(actual['WireLength'] > 0 and isinstance(actual['WireSha256'], str) and
            re.fullmatch('[0-9a-f]{64}', actual['WireSha256']) and actual['Stage'] == 'complete' and
            actual['WireReachedEof'] is True and actual['ValueMatched'] is True and
            actual['WireClassification'] == actual['DeserializeClassification'] == 'matched' and
            actual['ExceptionType'] is None and actual['Detail'] is None,
            label + ': scalar/member complete wire and independent value checks')
    wire = scalar_wire(name, namespace, member)
    require(actual['WireLength'] == len(wire) and actual['WireSha256'] == hashlib.sha256(wire).hexdigest(),
            label + ': independent finite scalar/member wire identity')
    if current:
        encoded = actual['WireBase64']
        require(isinstance(encoded, str) and len(encoded) <= 4 * ((65536 + 2) // 3),
                label + ': bounded current scalar/member wire')
        observed = base64.b64decode(encoded, validate=True)
        require(base64.b64encode(observed).decode('ascii') == encoded and observed == wire,
                label + ': actual current scalar/member bytes differ from independent literal wire')


def native_capture_boundaries(expected, wire, label):
    # This is the finite authenticated writer projection, not a general XML parser.
    # One native Read/Capture emits both events of an empty element together.
    offset, i, boundaries = 0, 0, [0]
    while i < len(expected):
        event = expected[i]
        kind, name, value = event['Kind'], event['Name'], event['Value']
        if kind == 'element':
            start = ('<' + name).encode('utf-8')
            if wire.startswith(start + b'/>', offset):
                require(i + 1 < len(expected) and expected[i + 1] == dict(event, Kind='end'),
                        label + ': expected empty element pair')
                part = start + b'/>'
                i += 1
            else:
                part = start + b'>'
        elif kind == 'end':
            part = ('</' + name + '>').encode('utf-8')
        elif kind == 'PI':
            part = ('<?' + name + (' ' + value if value else '') + '?>').encode('utf-8')
        else:
            require(kind == 'text', label + ': unknown finite projection kind')
            part = value.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;').encode('utf-8')
        require(wire.startswith(part, offset), label + ': native capture wire boundary')
        offset += len(part)
        i += 1
        boundaries.append(i)
    require(offset == len(wire), label + ': unconsumed finite projection bytes')
    return boundaries


def production(actual, expected, digest, label, wire=None):
    require(actual['OutputSha256'] == digest, label + ': exact output identity')
    events = actual['ObservedEvents']
    require(isinstance(events, list), label + ': event array')
    count(actual['ObservedEventCount'], len(expected), label)
    count(actual['SuccessfulReads'], 4 * 1024 * 1024, label)
    require(actual['ObservedEventCount'] == len(events) and
            canonical(events) == canonical(expected[:len(events)]), label + ': ordered partial/full native projection')
    if wire is None:
        wire = shipping_wire(expected)
    boundaries = native_capture_boundaries(expected, wire, label)
    require(len(events) in boundaries, label + ': partial native events split a capture')
    captures = boundaries.index(len(events))
    reads = actual['SuccessfulReads']
    if actual['Classification'] == 'matched':
        require(reads == len(boundaries) - 1, label + ': exact finite native successful-read count')
        require(actual['ReachedEof'] is True and events == expected and actual['Stage'] == 'compare'
                and actual['ExceptionType'] is None and actual['Detail'] is None,
                label + ': native match needs EOF/full events')
    else:
        require(actual['Classification'] == 'xml-exception-rejection' and
                actual['ReachedEof'] is False and actual['Stage'] in ('create-reader', 'read', 'capture') and
                actual['ExceptionType'] == 'System.Xml.XmlException' and
                isinstance(actual['Detail'], str) and 0 < len(actual['Detail']) <= 512,
                label + ': native rejection observation only; no decoder/failure credit')
        stage = actual['Stage']
        require((stage == 'create-reader' and reads == captures == 0) or
                (stage == 'read' and reads == captures) or
                (stage == 'capture' and reads == captures + 1 and reads < len(boundaries)),
                label + ': native rejection stage/read count disagreement')


def dependencies(actual, schema, root, label, current=False, owned=False, routing_contract=False):
    routes = {'ProductionReader': 'read-production-reader',
              'DomViaProductionReader': 'read-after-root-subtree',
              'DomViaCandidateReader': 'read-after-root-subtree'}
    if schema.endswith('v3') or current:
        routes.update(LinqViaProductionReader='read-after-root-subtree',
                      LinqViaCandidateReader='read-after-root-subtree')
    if schema.endswith('v4') or current:
        routes['ProductionTextReader'] = 'read-production-reader'
    require(set(actual) == set(routes) | ({'NativeControls'} if current else set()),
            label + ': dependency routes')
    if current:
        # Same pipelines, but explicitly selected native source readers. The raw
        # experimental subtree routes remain independent, not native parser credit.
        native = actual['NativeControls']
        require('NativeControls' not in native, label + ': recursive native controls')
        native_routes = dict(native)
        text = native_routes.pop('ProductionTextReader')
        dependencies(native_routes, 'name-event-roundtrip-v3', root, label + '/native',
                     routing_contract=routing_contract)
        dependencies(dict(ProductionReader=native['ProductionReader'],
                          DomViaProductionReader=native['DomViaProductionReader'],
                          DomViaCandidateReader=native['DomViaCandidateReader'],
                          ProductionTextReader=text), 'name-event-roundtrip-v4', root, label + '/native-text', routing_contract=routing_contract)
        for route in ('ProductionReader', 'ProductionTextReader'):
            require(actual[route]['Classification'] == 'accepted', label + '/' + route + ': current public literal admission')
    for route, completed_stage in routes.items():
        observation = actual[route]
        classification = observation['Classification']
        observed_root = observation['Root']
        expected_root = dict(Name=root['Name'], LocalName=root['LocalName'],
                             Prefix=root['Prefix'], NamespaceUri=root['Namespace'])
        if route.startswith('Linq'):
            expected_root.update(Name=None, Prefix=None)
        if observed_root is not None:
            require(observed_root == expected_root, label + '/' + route + ': root expanded/lexical identity')
        if classification == 'accepted':
            require(observation['ReaderEOF'] is True and observed_root == expected_root and
                    observation['Stage'] == completed_stage and observation['Exception'] is None and
                    observation['PolicyReason'] is None, label + '/' + route + ': accepted EOF/root')
        else:
            require(classification in ('rejected', 'policy-excluded'), label + '/' + route + ': hard route failure')
            error = observation['Exception']
            require(isinstance(error, dict) and isinstance(error['Type'], str) and error['Type'] and
                    isinstance(error['Message'], str) and 0 < len(error['Message']) <= 1024,
                    label + ': dependency rejection evidence')
            require(observation['ReaderEOF'] is None or type(observation['ReaderEOF']) is bool,
                    label + ': partial EOF type')
            stages = {'create-reader', 'read-to-document-element', 'load-root-subtree-dom-pipeline',
                      'load-root-subtree-linq-pipeline', 'read-after-root-subtree', 'read-production-reader'}
            require(observation['Stage'] in stages, label + ': rejection stage (not decoding/disposal)')
            if classification == 'rejected':
                types = ('System.Xml.XmlException', routing.RAW_EXCEPTION if routing_contract == routing.ROUTING
                         else routing.LEGACY_RAW_EXCEPTION)
                if owned and current:
                    if route in ('ProductionReader', 'ProductionTextReader'):
                        types = ('System.Text.Xml.XmlProcessingException',)
                    elif 'ViaProductionReader' in route:
                        # Tree pipelines can fail in either the owned reader or the native loader.
                        types = ('System.Text.Xml.XmlProcessingException', 'System.Xml.XmlException')
                require(error['Type'] in types and
                        observation['PolicyReason'] is None, label + ': XML rejection only')
            else:
                require(observation['PolicyReason'] in ('external-resource-policy', 'resource-limit-policy',
                        'unsupported-profile-policy'), label + ': known policy reason')
            for key in ('Line', 'Column'):
                require(error[key] is None or type(error[key]) is int and error[key] > 0,
                        label + ': error coordinates')
    if 'ProductionTextReader' in routes:
        stream, text = actual['ProductionReader'], actual['ProductionTextReader']
        require(stream['Classification'] == text['Classification'], label + ': paired route classification')
        if stream['Classification'] == 'policy-excluded':
            require(stream['PolicyReason'] == text['PolicyReason'], label + ': paired policy reason')


def shipping_wire(expected):
    # Replay the finite, namespace-free event inventory, not arbitrary XML.
    parts, pending = [], False
    for item in expected:
        kind, name, value = item['Kind'], item['Name'], item['Value']
        if kind == 'end' and pending:
            parts.append('/>')
            pending = False
            continue
        if pending:
            parts.append('>')
            pending = False
        if kind == 'element':
            parts.append('<' + name)
            pending = True
        elif kind == 'end':
            parts.append('</' + name + '>')
        elif kind == 'PI':
            parts.append('<?' + name + (' ' + value if value else '') + '?>')
        else:
            require(kind == 'text', 'finite shipping inventory: no unmodeled attributes')
            parts.append(value.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;'))
    require(not pending, 'finite shipping inventory: unclosed start')
    return ''.join(parts).encode('utf-8')


def verify_optional(actual, schema, expected, label, baseline_wire=None, owned=False, routing_contract=False):
    fields = SCHEMAS[schema]
    current = schema == PUBLIC_SCHEMA
    require(set(actual) & OPTIONAL_FIELDS == set(fields), label + ': exact opt-in fields/schema')
    roots = [e for e in expected if e['Kind'] == 'element' and e['Depth'] == 0]
    require(len(roots) == 1, label + ': one original root')
    root = roots[0]
    if 'DependencyPaths' in fields:
        dependencies(actual['DependencyPaths'], schema, root, label, current, owned, routing_contract)
    members = list(dict.fromkeys((e['Kind'], e['LocalName'], e['Namespace']) for e in expected
                   if e['Kind'] in ('element', 'attribute') and
                   not (e['Kind'] == 'attribute' and e['Namespace'] == 'http://www.w3.org/2000/xmlns/')))
    for field in ('MetadataPaths', 'MemberRoundtrip'):
        if field not in fields:
            continue
        observations = actual[field]
        require(isinstance(observations, list) and
                [(o['Kind'], o['LocalName'], o['NamespaceUri']) for o in observations] == members,
                label + ': ordered distinct eligible members')
        for observation in observations:
            if field == 'MetadataPaths':
                metadata(observation, label, owned)
                if current:
                    require(observation['Classification'] == 'accepted', label + ': current public member metadata')
            else:
                require(observation['Kind'] == 'element', label + ': unmodeled finite member kind')
                scalar(observation['Roundtrip'], True, label, observation['LocalName'], observation['NamespaceUri'], current, owned)
    if 'RootMetadata' in fields:
        observation = actual['RootMetadata']
        require((observation['InputLocalName'], observation['InputNamespaceUri']) ==
                (root['LocalName'], root['Namespace']), label + ': root input identity')
        metadata(observation, label, owned)
        if current:
            require(observation['Classification'] == 'accepted', label + ': current public root metadata')
        if observation['Classification'] == 'accepted':
            require((observation['ObservedLocalName'], observation['ObservedNamespaceUri']) ==
                    (root['LocalName'], root['Namespace']), label + ': constructed root identity')
        else:
            require(observation['ObservedLocalName'] is None and observation['ObservedNamespaceUri'] is None,
                    label + ': constructor rejection cannot expose constructed identity')
    if 'ScalarRoundtrip' in fields:
        scalar(actual['ScalarRoundtrip'], False, label, root['LocalName'], root['Namespace'], current, owned)
    for field in ('ProductionOutputReread', 'ProductionOutputTextReader'):
        if field in fields:
            production(actual[field], expected, actual['OutputSha256'], label + '/' + field, baseline_wire)
            if current:
                require(actual[field]['Classification'] == 'matched', label + '/' + field + ': current public output must match')
    if 'ProductionOutputTextReader' in fields:
        require(actual['ProductionOutputReread']['Classification'] ==
                actual['ProductionOutputTextReader']['Classification'], label + ': paired output classifications')
    if current:
        production(actual['NativeOutputReread'], expected, actual['OutputSha256'], label + '/native-output', baseline_wire)
        controls = actual['NativeNameControls']
        names = list(dict.fromkeys((e['Kind'], e['Name']) for e in expected
                                  if e['Kind'] in ('PI', 'element', 'attribute')))
        require(isinstance(controls, list) and [(c['Kind'], c['Name']) for c in controls] == names,
                label + ': ordered independent native name controls')
        rejected = {w['Name'] for w in actual['ObservedLocations']}
        for control in controls:
            require(type(control['XmlConvertRejected']) is bool and
                    control['XmlConvertRejected'] == (control['Name'] in rejected),
                    label + ': native XmlConvert control differs from frozen name oracle')
            writer = control['Writer']
            require((writer['Kind'], writer['LocalName'], writer['NamespaceUri']) ==
                    (control['Kind'], control['Name'], ''), label + ': native writer control identity')
            metadata(writer, label + '/native-writer')
            require((writer['Classification'] != 'accepted') == (control['Name'] in rejected),
                    label + ': true native writer negative/positive control')
    if 'Utf8WriterRoundtrip' in fields:
        observation = actual['Utf8WriterRoundtrip']
        wire = shipping_wire(expected)
        digest = hashlib.sha256(wire).hexdigest()
        require(observation['Classification'] == 'matched' and observation['Stage'] == 'candidate-compare'
                and observation['CandidateReachedEof'] is True and
                type(observation['CandidateEventCount']) is int and observation['CandidateEventCount'] == len(expected)
                and observation['ExceptionType'] is None and observation['Detail'] is None,
                label + ': qualified shipping candidate projection/EOF')
        require(type(observation['BytesWritten']) is int and type(observation['WrittenCount']) is int and
                observation['BytesWritten'] == observation['WrittenCount'] == len(wire) and
                observation['OutputSha256'] == digest, label + ': finite shipping wire count/hash')
        production(observation['ProductionOutputReread'], expected, digest, label + '/shipping-native', wire)
        if 'StreamWriterRoundtrip' in fields:
            stream = actual['StreamWriterRoundtrip']
            require(stream['Classification'] == 'matched' and stream['Stage'] == 'compare-bytes' and
                    stream['Completed'] is True and stream['Flushed'] is True and stream['ExactBytesEqual'] is True
                    and stream['ExceptionType'] is None and stream['Detail'] is None,
                    label + ': stream completion/flush/exact bytes')
            for key in ('BytesWritten', 'CompletedWriteBytes', 'ActualLength'):
                require(type(stream[key]) is int and stream[key] == len(wire), label + ': stream ' + key)
            for key in ('WrittenEventCount', 'SourceEventCount'):
                require(type(stream[key]) is int and stream[key] == len(expected), label + ': stream ' + key)
            require(stream['OutputSha256'] == digest, label + ': stream identity')


def bind_report(path, archive, rows):
    report = json.loads(snapshot(path, 32 * 1024 * 1024), object_pairs_hook=unique)
    # Describes available historical routes; individual rows need not reach them.
    routing_contract = routing.provenance(report)
    owned = 'OwnedExceptionType' in report
    if owned:
        require(report['OwnedExceptionType'] == 'System.Text.Xml.XmlProcessingException', 'owned exception marker')
    require(report['Schema'] in SCHEMAS, 'unknown name-event report schema')
    require(report['ArchiveSha256'] == ARCHIVE_SHA256 and report['PinsSha256'] == PINS_SHA256, 'report input identity')
    results = report['Results']
    require(len(results) == len(rows), 'report row count')
    # Native controls in the one finite bulk fixture (XML 1.0 legacy NameChar).
    native_suffixes = set('\u00c0\u00c1\u00c2\u00c3-.Az0\u00b7\u0300\u0301')
    import io
    archive_bytes = snapshot(archive, 64 * 1024 * 1024)
    require(hashlib.sha256(archive_bytes).hexdigest() == ARCHIVE_SHA256, 'archive changed before binding')
    with zipfile.ZipFile(io.BytesIO(archive_bytes)) as z:
        for row, actual in zip(rows, results):
            label = row['Id']
            require((actual['Id'], actual['Path'], actual['InputSha256']) ==
                    (label, row['Path'], row['Sha256']), label + ': report row identity/order')
            require(actual['Status'] == 'pass', label + ': report did not pass')
            require(isinstance(actual['OutputSha256'], str) and re.fullmatch('[0-9a-f]{64}', actual['OutputSha256']), label + ': output digest missing')
            info = z.getinfo('xmlconf/' + row['Path'])
            require(info.file_size <= 1024 * 1024, label + ': member limit')
            with z.open(info) as stream:
                raw = stream.read(1024 * 1024 + 1)
            require(hashlib.sha256(raw).hexdigest() == row['Sha256'], label + ': source identity')
            text = raw.decode('utf-8', errors='strict')
            verify_wire(actual, projected_wire(text, row['Cohort'], row['ExpectedNameEvents']), label)
            expected = projected(text, row['Cohort'], row['ExpectedNameEvents'])
            for field in ('SourceEvents', 'OutputEvents'):
                require(canonical(actual[field]) == canonical(expected), label + ': ' + field + ' differs from independent literal PI/data/element projection; require complete ordered events including native controls')
            observed = []
            for e in expected:
                name = e['Name']
                if e['Kind'] not in ('PI', 'element', 'attribute') or name in ('animal', 'doc', 'LegalNameChar'):
                    continue
                if row['Cohort'] == 'dtd-element' and name[-1] in native_suffixes:
                    continue
                placement = ('internal-subset-pi' if row['Cohort'] == 'subset-pi' else 'document-pi') if e['Kind'] == 'PI' else e['Kind']
                observed.append(dict(Placement=placement, Name=name))
            require(actual['ObservedLocations'] == observed, label + ': observed target roles/order/multiplicity')
            require(actual['Status'] == ('pass' if observed else 'no target witness'), label + ': witness status')
            verify_optional(actual, report['Schema'], expected, label,
                            projected_wire(text, row['Cohort'], row['ExpectedNameEvents']), owned, routing_contract)


def self_test():
    # Synthetic representatives only; never substitute for authenticated corpus.
    samples = [
        ('<!DOCTYPE animal [\r\n<!ELEMENT animal ANY>\r\n<?\u037f data\r\nnext?>\r\n]>\r\n<animal/>\r\n',
         '<?\u037f data\nnext?><animal/>'),
        ('<?\u037f ?>\r\n<\u037f/>\r\n', '<?\u037f?><\u037f/>'),
        ('<!DOCTYPE doc [\r\n<!ENTITY e "<&#x309a;></&#x309a;>">\r\n]>\r\n<doc>&e;</doc>\r\n',
         '<doc><\u309a></\u309a></doc>'),
        ('<!--control-->\n<\u037f/>\n', '<\u037f/>'),
        ('<!DOCTYPE LegalNameChar [\n<!ELEMENT LegalNameChar ANY>\n<!ELEMENT LegalNameCharA ANY>\n]>\n<!--control-->\n<LegalNameChar>\t\n\t<LegalNameCharA/>\n</LegalNameChar>',
         '<LegalNameChar>\t\n\t<LegalNameCharA/>\n</LegalNameChar>'),
    ]
    for source, literal in samples:
        cohort, names = derive(source)
        expected = literal.encode('utf-8')
        require(projected_wire(source, cohort, names) == expected, 'self-test projection')
        def report(wire):
            return dict(OutputBase64=base64.b64encode(wire).decode('ascii'),
                        OutputSha256=hashlib.sha256(wire).hexdigest())
        verify_wire(report(expected), expected, 'self-test')
        # Wire-only changes with a matching digest must still fail.
        for wire in (expected + b' ', expected.replace(b'/>', b'></wrong>'),
                     expected.replace(b'<?', b'<!--'), expected.replace(b'data', b'edit'),
                     expected.replace(b'\t', b' '), expected.replace(b'next', b'lost'), b'\xff'):
            if wire == expected:
                continue
            try:
                verify_wire(report(wire), expected, 'self-test mutation')
            except ValueError:
                pass
            else:
                raise ValueError('self-test accepted mutated wire')
        for encoded in ('!', 'Zg===', 'Zh==', base64.b64encode(expected).decode('ascii')):
            try:
                verify_wire(dict(OutputBase64=encoded, OutputSha256='0' * 64), expected, 'self-test base64')
            except ValueError:
                pass
            else:
                raise ValueError('self-test accepted invalid base64/digest')
    print('PASS: finite wire projections and tamper rejection')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--archive', type=Path, required=True)
    parser.add_argument('--report', type=Path, required=True)
    parser.add_argument('--pins', type=Path, default=Path(__file__).resolve().parents[2] / 'docs/evidence/candidate-name-corpus-pins.json')
    args = parser.parse_args()
    try:
        oracle = verify(args.archive, args.pins)
        bind_report(args.report, args.archive, oracle['Cases'])
        print(json.dumps({'Status': 'pass', 'CaseCount': 313, 'OracleSha256': ORACLE_SHA256}, sort_keys=True))
    except (ValueError, binascii.Error, KeyError, TypeError, RecursionError, OSError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    if sys.argv[1:] == ['--self-test']:
        self_test()
    else:
        sys.exit(main())
