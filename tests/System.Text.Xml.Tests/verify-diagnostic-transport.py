#!/usr/bin/env python3
"""Opt-in compiled CLI regression. No build/download is performed.

python3 -I verify-diagnostic-transport.py --host /absolute/dotnet \
  --dll /absolute/XmlConformance.dll --corpus /absolute/xmlconf \
  --zip /absolute/original.zip --overlay /absolute/w3c-20130923-paths.json \
  --evidence /absolute/new-directory

Run only at the coordinator-authorized gate against a trusted compiled CLI.
"""
import argparse
import importlib.util
import copy
from contextlib import contextmanager
import hashlib
import json
import re
from pathlib import Path
import subprocess
import sys
import zipfile
import xml.parsers.expat

# Load only the trusted repository helper, including under Python -I -S -B.
_routing_spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).resolve().parents[2] / 'tools/XmlConformance/reader-routing.py')
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

PINS = {
    'not-wf-sa-102': ('xmltest/not-wf/sa/102.xml', 38, 'fb4b62a170914a0971cc71cb7a75a25d26880705fe07002472c77610b4222d72'),
    'o-p26fail1': ('oasis/p26fail1.xml', 32, 'bc7d5972546842d7af7b2690b120111dd05acd2fb6e735c79c21769d496bf48b'),
    'o-p26fail2': ('oasis/p26fail2.xml', 32, '26d605e9456b1a5cd9b76e0348c9b00a30489b8754564f33fbf4e32bde220097'),
    'rmt-ns-e1.0-13c': ('eduni/namespaces/errata-1e/NE13c.xml', 131, '16569bc38e866ff0c49d7c8534efac7193ff5f85dc7b0b4fde7663db8d73bcaa'),
}
PINS.update({
    'rmt-ns10-043': ('eduni/namespaces/1.0/043.xml', 119, '8adddafc4435c4303a3e0a6b823cc6aeffa9f6e1a4983a228f0a94ffb0734bc7'),
    'rmt-ns10-044': ('eduni/namespaces/1.0/044.xml', 131, '47555bc24bcb1b73f0c01d060614b4d994296ef9d225860ab8261748a7511ed2'),
})
CATEGORIES = {identity: ('colon-in-dtd-declaration-name' if identity.startswith('rmt-ns10-')
                         else 'reserved-xmlns-element-prefix' if identity == 'rmt-ns-e1.0-13c'
                         else 'invalid-version-number') for identity in PINS}
# Raw source addresses, deliberately NOT required parser line/column coordinates.
SPANS = {'not-wf-sa-102': (18, 1), 'o-p26fail1': (18, 1), 'o-p26fail2': (18, 1),
         'rmt-ns-e1.0-13c': (119, 5), 'rmt-ns10-043': (97, 1), 'rmt-ns10-044': (99, 1)}
DTD_KINDS = {'rmt-ns10-043': 'ENTITY', 'rmt-ns10-044': 'NOTATION'}
EXPANDED = 'rmt-ns10-012'
PINS[EXPANDED] = ('eduni/namespaces/1.0/012.xml', 472,
                  '4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b')
CATEGORIES[EXPANDED] = 'duplicate-expanded-attribute'
SPANS[EXPANDED] = (450, 6)
BOM = 'hst-lhs-007'
PINS[BOM] = ('eduni/misc/007.xml', 51,
             '0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce')
CATEGORIES[BOM] = 'encoding-bom-conflict'
SPANS[BOM] = (33, 10)
BOM_EXPLICIT_ATTRIBUTES = dict(ID=BOM, SECTIONS='4.3.3', URI='007.xml', TYPE='not-wf')
BOM_ATTRIBUTES = dict(BOM_EXPLICIT_ATTRIBUTES, ENTITIES='none', NAMESPACE='yes', RECOMMENDATION='XML1.0')
BOM_GUARDS = {'production-secure': 'The XML encoding declaration conflicts with the UTF-8 byte order mark.',
              'decoded-experimental': 'XML encoding declaration contradicts the byte-order mark or signature.'}
WIDE_BOM = 'hst-lhs-008'
PINS[WIDE_BOM] = ('eduni/misc/008.xml', 86,
                  'b79f9e33fed1756114406089b89d7dd77edd7d5e10512703c6d35cd1281f8783')
CATEGORIES[WIDE_BOM] = 'encoding-bom-conflict'
SPANS[WIDE_BOM] = (62, 10)
WIDE_ATTRIBUTES = dict(BOM_ATTRIBUTES, ID=WIDE_BOM, URI='008.xml')
WIDE_GUARDS = dict(BOM_GUARDS, **{'production-secure':
    'The XML encoding declaration conflicts with the byte order mark.'})
PUBLICATION = dict(Count=1, LastName='foo', RootNamespaceA='urn:xyzzy', RootNamespaceB='urn:xyzzy')
GUARDS = {'production-secure': 'Duplicate expanded XML attribute name.',
          'decoded-experimental': 'Duplicate expanded attribute name.'}
FIELDS = {'Engine', 'Outcome', 'Category', 'ExceptionType', 'Code', 'HResult',
          'Message', 'Line', 'Column', 'SourceUri', 'EntityId'}
MATCH = ('Outcome', 'Category', 'Code', 'ExceptionType', 'Line', 'Column')
ENGINES = {'production-secure', 'decoded-experimental'}
# Append-only selections; the original nine fixtures and self-test oracles stay intact.
EXTRA_PINS = {
    'not-wf-sa-025': ('xmltest/not-wf/sa/025.xml', 16, '4be90368f0a9acfb3b102c65ba0ea99852a6ad2a0c30769b005e42a4cc2893e4'),
    'not-wf-sa-026': ('xmltest/not-wf/sa/026.xml', 17, '9db3402d9d62b52f23f83c5c87267fe965567471f00620901e5530210b6450b6'),
    'not-wf-sa-029': ('xmltest/not-wf/sa/029.xml', 23, '20a1018ff90a2b9752b392bff19cf341516cee34836e7d85bc5c50bb52b3d5af'),
    'rmt-e2e-27': ('eduni/errata-2e/E27.xml', 56, '65a9c205013317498d5c20db00c7cd9df7a00fadc442fafa72d7206648a04edb'),
    'rmt-e2e-61': ('eduni/errata-2e/E61.xml', 48, 'ff6abbe1012405bf727942aacac975423362e809e4641ad38fab1d282d4cd8ea'),
}
ALL_PINS = dict(PINS, **EXTRA_PINS)
RAW_CLOSE = {'not-wf-sa-025', 'not-wf-sa-026', 'not-wf-sa-029'}
SPANS.update({'not-wf-sa-025': (5, 3), 'not-wf-sa-026': (6, 3), 'not-wf-sa-029': (9, 3),
              'rmt-e2e-27': (43, 6), 'rmt-e2e-61': (30, 6)})
CATEGORIES.update({identity: 'raw-cdata-close-in-character-data' for identity in RAW_CLOSE})
CATEGORIES.update({'rmt-e2e-27': 'malformed-utf8', 'rmt-e2e-61': 'encoding-declaration-byte-mismatch'})
EXTRA_ATTRIBUTE_HASHES = {
    'not-wf-sa-025': '7ecc2b634ca1b6e16b88ebc97b1abe6fd21a4c823c0e771ed346479302f46480',
    'not-wf-sa-026': '144874ec5061bc96cfd5fdd9279d9371d50c281a16efc56a72968518d384689c',
    'not-wf-sa-029': 'c92862ab752cf37cb3b531007f4acd12fd3e567e9ccab4fd80abffff0b24a180',
    'rmt-e2e-27': '6d755e8cba262df1fda4b1baa190839129b571f92bd55cd7e318ee936fd10d19',
    'rmt-e2e-61': 'ff9a87f8a0ace5a5efa5e1768f5e8f367b8da9fd7f60fc10ba8c0a3ad07bf505',
}
E27_BASIS = ('experimental-owned-decoder: InvalidEncoding + Invalid or truncated XML byte sequence. '
             '+ immediate System.Text.DecoderFallbackException')


def require(value, message):
    if not value:
        raise RuntimeError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def check_expanded_source(original):
    # Corroborate declarations, lexical inequality, normalized data and instance span
    # independently of the CLI's category/MatchesBaseline claims.
    subset_end = original.index(b']>') + 2
    require(re.search(rb'xmlns:a\s+CDATA\s+#IMPLIED', original[:subset_end]) is not None and
            re.search(rb'xmlns:b\s+NMTOKEN\s+#IMPLIED', original[:subset_end]) is not None,
            EXPANDED + ': CDATA versus NMTOKEN declarations')
    root = re.search(rb'<foo\s+xmlns:a="([^"]*)"\s+xmlns:b="([^"]*)">', original[subset_end:])
    require(root is not None and root.groups() == (b'urn:xyzzy', b' urn:xyzzy '),
            EXPANDED + ': lexically different namespace values')
    child = re.search(rb'<bar\s+(a:attr)="1"\s+(b:attr)="2"/>', original[subset_end:])
    require(child is not None and subset_end + child.start(2) == SPANS[EXPANDED][0]
            and original[450:456] == b'b:attr', EXPANDED + ': instance attribute span')
    names = [name.split(b':') for name in child.groups()]
    require(names[0][0] != names[1][0] and names[0][1] == names[1][1] == b'attr',
            EXPANDED + ': different prefixes, same local name')
    parser = xml.parsers.expat.ParserCreate(namespace_separator='|')
    declarations, namespaces, elements = {}, {}, []
    parser.AttlistDeclHandler = lambda element, name, kind, default, required: declarations.update(
        {(element, name): kind})
    parser.StartNamespaceDeclHandler = lambda prefix, uri: namespaces.update({prefix: uri})
    parser.StartElementHandler = lambda name, attributes: elements.append(name)
    try:
        parser.Parse(original, True)
    except xml.parsers.expat.ExpatError as error:
        require(error.code == xml.parsers.expat.errors.codes[
            xml.parsers.expat.errors.XML_ERROR_DUPLICATE_ATTRIBUTE], EXPANDED + ': independent rejection cause')
    else:
        raise RuntimeError(EXPANDED + ': independent parser accepted duplicate')
    require(declarations[('foo', 'xmlns:a')] == 'CDATA' and
            declarations[('foo', 'xmlns:b')] == 'NMTOKEN' and
            namespaces == {'a': 'urn:xyzzy', 'b': 'urn:xyzzy'} and elements == ['foo'],
            EXPANDED + ': independently normalized namespace equality before child publication')


def check_bom_source(original):
    require(original[:3] == b'\xef\xbb\xbf', BOM + ': original UTF8 BOM')
    declaration = re.search(rb"encoding='([^']+)'", original)
    require(declaration is not None and declaration.group(1) == b'iso-8859-1'
            and (declaration.start(1), len(declaration.group(1))) == SPANS[BOM],
            BOM + ': actual encoding-name raw span')


def check_wide_source(original):
    require(len(original) == 86 and original[:2] == b'\xfe\xff', WIDE_BOM + ': physical BE BOM')
    text = original[2:].decode('utf-16-be', errors='strict')
    require(text == "<?xml version='1.0' encoding='utf-8'?><x/>", WIDE_BOM + ': strict BE text')
    declaration = re.search(r"encoding='([^']+)'", text)
    require(declaration is not None and declaration.group(1) == 'utf-8'
            and (2 + declaration.start(1) * 2, len(declaration.group(1)) * 2) == SPANS[WIDE_BOM]
            and original[62:72] == 'utf-8'.encode('utf-16-be'),
            WIDE_BOM + ': raw byte span, not character offset')


def check_decoded(row):
    identity = row['Oracle']['Id']
    if identity not in (BOM, WIDE_BOM):
        require('DecodedControls' not in row, identity + ': unexpected decoded controls')
        return
    require('DecodedControls' in row, BOM + ': decoded controls required')
    controls = row['DecodedControls']
    require(len(controls) == 2 and {c['Engine'] for c in controls} == ENGINES,
            BOM + ': exact decoded engines')
    for control in controls:
        require(set(control) == {'Engine', 'DeclaredEncoding', 'RootName', 'Eof', 'Outcome'}
                and control['DeclaredEncoding'] == ('utf-8' if identity == WIDE_BOM else 'iso-8859-1')
                and control['RootName'] == 'x'
                and control['Eof'] is True and control['Outcome'] == 'accepted-decoded-control',
                BOM + ': complete accepted decoded control')


def owned_contract(report):
    if 'OwnedExceptionType' not in report:
        return False
    require(report['OwnedExceptionType'] == 'System.Text.Xml.XmlProcessingException', 'owned exception marker')
    return True


def check_observation(identity, observation, owned=False, consolidated=False):
    if owned:
        # The logical decoded label is retained; only v2 moves its raw parser
        # identity into Core. Historical v1/unmarked identities stay exact.
        expected_type = ('System.Xml.XmlException' if observation['Engine'] == 'production-secure'
                         else ('System.Text.Xml.Internal.Reader.ParserFailure' if consolidated
                               else 'System.Text.Xml.Experimental.Reader.ParserFailure'))
        require(observation['ExceptionType'] == expected_type, identity + ': exact historical exception type')
    if identity in EXTRA_PINS:
        check_extra_observation(identity, observation, consolidated)
        return
    fields = FIELDS | {'PublishedElements'} if identity == EXPANDED else FIELDS
    require(set(observation) == fields, identity + ': observation fields')
    if identity == EXPANDED:
        publication = observation['PublishedElements']
        require(publication == PUBLICATION and type(publication['Count']) is int,
                identity + ': only normalized root published before child rejection')
        phrase = GUARDS[observation['Engine']]
        require(isinstance(observation['Message'], str) and
                (observation['Message'] == phrase or observation['Message'].startswith(phrase + ' ')),
                identity + ': precise owned duplicate guard')
        if observation['Engine'] == 'decoded-experimental':
            require(observation['Code'] == 'MalformedDocument', identity + ': candidate code')
    require(observation['Outcome'] == 'normative-rejection-corroborated' and
            observation['Category'] == CATEGORIES[identity], identity + ': exact normative category')
    require(isinstance(observation['Message'], str) and observation['Message'] and
            isinstance(observation['ExceptionType'], str) and observation['ExceptionType'],
            identity + ': nonvacuous diagnostic')
    require(all(type(observation[k]) is int and observation[k] >= 0 for k in ('Line', 'Column')),
            identity + ': reported coordinates')
    if identity in (BOM, WIDE_BOM):
        if observation['Engine'] == 'decoded-experimental':
            require(observation['Code'] == 'InvalidEncoding', BOM + ': owned candidate encoding rejection')
        phrase = (WIDE_GUARDS if identity == WIDE_BOM else BOM_GUARDS)[observation['Engine']]
        require(observation['Message'] == phrase or observation['Message'].startswith(phrase + ' '),
                BOM + ': owned byte-reader contradiction')
    if identity in DTD_KINDS:
        require('DTD entity and notation declaration names must not contain a colon.' in
                observation['Message'], identity + ': owned declaration guard')
        if observation['Engine'] == 'decoded-experimental':
            require(observation['Code'] == 'ColonInDtdDeclarationName', identity + ': precise namespace constraint code')


def check_extra_observation(identity, observation, consolidated=False):
    extra = {'NativeResourceTextMatch'} if identity == 'rmt-e2e-61' else (
        {'DiagnosticBasis', 'ImmediateInnerExceptionType'} if identity == 'rmt-e2e-27' else set())
    require(FIELDS <= set(observation) <= FIELDS | extra, identity + ': precise observation fields')
    require(isinstance(observation['Message'], str) and observation['Message'] and
            isinstance(observation['ExceptionType'], str) and observation['ExceptionType'] and
            all(type(observation[k]) is int and observation[k] >= 0 for k in ('Line', 'Column')),
            identity + ': diagnostic evidence')
    if observation['Engine'] == 'decoded-experimental':
        code, phrase = ('MalformedDocument', "']]>' is forbidden in character data.") if identity in RAW_CLOSE else (
            ('InvalidEncoding', 'Invalid or truncated XML byte sequence.') if identity == 'rmt-e2e-27' else
            ('InvalidEncoding', 'Generic UTF-16 requires a matching byte-order mark.'))
        require(observation['Outcome'] == 'normative-rejection-corroborated' and
                observation['Category'] == CATEGORIES[identity] and observation['Code'] == code and
                observation['ExceptionType'] == ('System.Text.Xml.Internal.Reader.ParserFailure' if consolidated
                                                 else 'System.Text.Xml.Experimental.Reader.ParserFailure') and
                (observation['Message'] == phrase or observation['Message'].startswith(phrase + ' ')),
                identity + ': owned candidate code/guard/category')
        if identity == 'rmt-e2e-27':
            require(observation.get('DiagnosticBasis') == E27_BASIS and
                    observation.get('ImmediateInnerExceptionType') == 'System.Text.DecoderFallbackException',
                    identity + ': immediate decoder evidence, not a parser byte cursor')
        else:
            require(not (set(observation) & extra), identity + ': candidate cannot claim native resource marker')
    else:
        require(observation['Engine'] == 'production-secure' and
                observation['Outcome'] == 'rejection-unclassified' and observation['Category'] is None and
                observation['Code'] is None and observation['ExceptionType'] == 'System.Xml.XmlException',
                identity + ': native generic rejection never earns normative pass')
        if identity == 'rmt-e2e-61':
            marker = (observation['Line'] == observation['Column'] == 0 and observation['Message'] ==
                      'There is no Unicode byte order mark. Cannot switch to Unicode.')
            require(('NativeResourceTextMatch' in observation) == marker and
                    (not marker or observation['NativeResourceTextMatch'] == 'Xml_MissingByteOrderMark'),
                    identity + ': exact optional English native resource marker only')
        require('DiagnosticBasis' not in observation, identity + ': native decoder basis is not owned')


def check_raw_close(row, parity):
    identity = row['Oracle']['Id']
    if identity not in RAW_CLOSE:
        require(not any(k in row for k in ('Utf8Span', 'Utf8FeedSplits', 'Utf8Sequence')),
                identity + ': unexpected shipping raw-close evidence')
        return
    end = SPANS[identity][0] + 3
    span = row['Utf8Span']
    require(span['Engine'] == 'shipping-utf8-span' and span['Outcome'] == 'normative-rejection-corroborated' and
            span['ExceptionType'] == 'System.FormatException' and span['Message'] == 'Raw ]]> is forbidden.' and
            type(span['Consumed']) is int and span['Consumed'] == end and
            type(span['BytesProcessed']) is int and span['BytesProcessed'] == end,
            identity + ': independent shipping consumed/processed byte position')
    if not parity:
        require('Utf8FeedSplits' not in row and 'Utf8Sequence' not in row, identity + ': legacy omission')
        return
    sequence = row['Utf8Sequence']
    require(sequence['Engine'] == 'shipping-utf8-sequence' and
            sequence['Length'] == EXTRA_PINS[identity][1] and sequence['SegmentCount'] == 2 * sequence['Length'] + 1 and
            sequence['Consumed'] == sequence['BytesProcessed'] == end and
            sequence['ExceptionType'] == 'System.FormatException' and sequence['Message'] == 'Raw ]]> is forbidden.' and
            sequence['Outcome'] == 'normative-rejection-corroborated', identity + ': sequence position/segments')
    splits = row['Utf8FeedSplits']
    require(len(splits) == EXTRA_PINS[identity][1] + 1, identity + ': every original split')
    for index, split in enumerate(splits):
        require(split['Split'] == index and split['FeedPhase'] == ('first-nonfinal' if index >= end else 'second-final') and
                split['FirstConsumed'] == min(index, end) and
                split['SecondConsumed'] == (None if index >= end else end - index) and
                split['TotalConsumed'] == split['BytesProcessed'] == end and
                split['ExceptionType'] == 'System.FormatException' and split['Message'] == 'Raw ]]> is forbidden.' and
                split['Outcome'] == 'normative-rejection-corroborated', identity + ': feed split position')


def check_oracle(row):
    identity = row['Oracle']['Id']
    oracle = row['Oracle']
    path, length, sha = ALL_PINS[identity]
    require((oracle['RelativePath'], oracle['Length'], oracle['Sha256']) == (path, length, sha)
            and row['InputSha256'] == sha, identity + ': report input identity')
    require((oracle['Offset'], oracle['SpanLength']) == SPANS[identity] and
            oracle['Category'] == CATEGORIES[identity], identity + ': independent source span/category')
    attributes = row['Attributes']
    if identity in EXTRA_PINS:
        require(oracle['AttributesSha256'] == EXTRA_ATTRIBUTE_HASHES[identity], identity + ': original catalog attributes pin')
    require(digest(''.join(k + '=' + attributes[k] + '\n' for k in sorted(attributes)).encode()) ==
            oracle['AttributesSha256'], identity + ': metadata digest')
    if identity in (BOM, WIDE_BOM):
        require(attributes == (WIDE_ATTRIBUTES if identity == WIDE_BOM else BOM_ATTRIBUTES),
                identity + ': exact catalog metadata')
    if identity == EXPANDED:
        require(attributes == {'ENTITIES': 'none', 'ID': identity, 'NAMESPACE': 'yes',
                'RECOMMENDATION': 'NS1.0', 'SECTIONS': '1', 'TYPE': 'not-wf',
                'URI': '012.xml'}, identity + ': exact catalog metadata')
    if identity in DTD_KINDS:
        require(attributes == {'ENTITIES': 'none', 'ID': identity, 'NAMESPACE': 'yes',
                'RECOMMENDATION': 'NS1.0', 'SECTIONS': 'NE08', 'TYPE': 'not-wf',
                'URI': identity[-3:] + '.xml'}, identity + ': exact catalog metadata')


def check_parity(baseline, report):
    require(routing.provenance(baseline, diagnostic=True) == routing.provenance(report, diagnostic=True),
            'same reader routing generation')
    for key in ('RoutingContract', 'HistoricalReaderProvenance'):
        require(baseline.get(key) == report.get(key), 'same reader routing metadata: ' + key)
    consolidated = baseline.get('RoutingContract') == 'consolidated-core-reader-source-v2'
    owned = owned_contract(baseline)
    require(owned_contract(report) == owned, 'same owned exception contract')
    require(bool(baseline['Results']), 'Nonempty selection required')
    require(len(report['Results']) == len(baseline['Results']), 'Selected result count')
    # Only the opt-in per-case TransportParity property may change the baseline.
    stripped = dict(report, Results=[{k: v for k, v in row.items() if k != 'TransportParity' and
                                     not (row['Oracle']['Id'] in RAW_CLOSE and k in ('Utf8FeedSplits', 'Utf8Sequence'))}
                                     for row in report['Results']])
    for row in baseline['Results']:
        check_raw_close(row, False)
    require(stripped == baseline, 'Opt-in changed baseline report')
    for row in report['Results']:
        check_oracle(row)
        check_decoded(row)
        check_raw_close(row, True)
        identity = row['Oracle']['Id']
        observations = {o['Engine']: o for o in row['Observations']}
        require(set(observations) == ENGINES and len(row['Observations']) == 2,
                identity + ': baseline engines')
        for observation in observations.values():
            check_observation(identity, observation, owned, consolidated)
        parity = row['TransportParity']
        require(len(parity) == 4, identity + ': four extra rows')
        require({(p['Engine'], p['MaxReadSize']) for p in parity} ==
                {(e, size) for e in ENGINES for size in (1, 7)}, identity + ': exact transports')
        for p in parity:
            require(set(p) == {'Engine', 'MaxReadSize', 'BytesDelivered', 'ReadCalls',
                               'Observation', 'MatchesBaseline'}, identity + ': parity fields')
            require(type(p['BytesDelivered']) is int and
                    0 < p['BytesDelivered'] <= ALL_PINS[identity][1], identity + ': delivered bytes')
            require(type(p['ReadCalls']) is int and p['ReadCalls'] > 0, identity + ': read calls')
            require(p['ReadCalls'] * p['MaxReadSize'] >= p['BytesDelivered'],
                    identity + ': physical read bound')
            if p['MaxReadSize'] == 1:
                require(p['BytesDelivered'] > 1 and p['ReadCalls'] >= p['BytesDelivered'],
                        identity + ': physical one-byte evidence')
            actual = p['Observation']
            check_observation(identity, actual, owned, consolidated)
            expected = observations[p['Engine']]
            require(actual['Engine'] == p['Engine'],
                    identity + ': same observation schema/engine')
            keys = (*MATCH, 'PublishedElements') if identity == EXPANDED else MATCH
            matches = all(actual[k] == expected[k] for k in keys)
            matches = matches and all(actual.get(k) == expected.get(k) for k in
                ('NativeResourceTextMatch', 'DiagnosticBasis', 'ImmediateInnerExceptionType'))
            require(type(p['MatchesBaseline']) is bool and p['MatchesBaseline'] == matches
                    and matches, identity + ': outcome/category/code/type/line/column parity')


def self_test():
    rows = []
    for identity, (path, length, sha) in PINS.items():
        if identity in (BOM, WIDE_BOM):
            continue  # Preserve the previous seven-row mutation oracles below.
        attributes = ({'ENTITIES': 'none', 'ID': identity, 'NAMESPACE': 'yes',
                       'RECOMMENDATION': 'NS1.0', 'SECTIONS': 'NE08', 'TYPE': 'not-wf',
                       'URI': identity[-3:] + '.xml'} if identity in DTD_KINDS else {})
        if identity == EXPANDED:
            attributes = dict(ENTITIES='none', ID=identity, NAMESPACE='yes',
                              RECOMMENDATION='NS1.0', SECTIONS='1', TYPE='not-wf', URI='012.xml')
        oracle = dict(Id=identity, RelativePath=path, Length=length, Sha256=sha,
                      Offset=SPANS[identity][0], SpanLength=SPANS[identity][1],
                      Category=CATEGORIES[identity], AttributesSha256=digest(''.join(
                          k + '=' + attributes[k] + '\n' for k in sorted(attributes)).encode()))
        observations = [dict.fromkeys(FIELDS) for _ in ENGINES]
        for engine, observation in zip(sorted(ENGINES), observations):
            observation.update(Engine=engine, Outcome='normative-rejection-corroborated',
                Category=CATEGORIES[identity], ExceptionType='synthetic', Code='MalformedSubset',
                Message='DTD entity and notation declaration names must not contain a colon.',
                Line=3, Column=2)
            if identity in DTD_KINDS and engine == 'decoded-experimental':
                observation['Code'] = 'ColonInDtdDeclarationName'
            if identity == EXPANDED:
                observation.update(PublishedElements=copy.deepcopy(PUBLICATION),
                                   Message=GUARDS[engine], Code='MalformedDocument')
        rows.append(dict(Oracle=oracle, InputSha256=sha, Attributes=attributes,
                         Observations=observations))
    baseline = dict(Results=rows)
    report = copy.deepcopy(baseline)
    for row in report['Results']:
        row['TransportParity'] = [dict(Engine=o['Engine'], MaxReadSize=size,
            BytesDelivered=7, ReadCalls=7, Observation=copy.deepcopy(o), MatchesBaseline=True)
            for o in row['Observations'] for size in (1, 7)]
    check_parity(baseline, report)  # Coordinates intentionally differ from oracle addresses.

    def rejected(base, candidate):
        try:
            check_parity(base, candidate)
        except RuntimeError:
            return
        raise RuntimeError('Self-test accepted a mutated report')

    rejected(dict(Results=[]), dict(Results=[]))
    for field, value in (('Category', 'wrong-category'), ('Category', None),
                         ('Outcome', 'rejection-unclassified'), ('Message', ''),
                         ('Code', 'MalformedDocument')):
        base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
        # Mutate every route together: agreement alone must never pass.
        for target in (base['Results'][-2], candidate['Results'][-2]):
            for observation in target['Observations']:
                observation[field] = value
        for route in candidate['Results'][-2]['TransportParity']:
            route['Observation'][field] = value
        rejected(base, candidate)
    candidate = copy.deepcopy(report)
    candidate['Results'][-1]['TransportParity'][0]['Observation']['Column'] += 1
    rejected(baseline, candidate)
    for field, value in (('Offset', 98), ('SpanLength', 2)):
        base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
        base['Results'][-1]['Oracle'][field] = value
        candidate['Results'][-1]['Oracle'][field] = value
        rejected(base, candidate)
    # All six routes can agree and MatchesBaseline can lie: require independent facts.
    for field, value in (('Category', 'colon-in-dtd-declaration-name'),
                         ('Code', 'MalformedSubset'), ('Message', 'Unrelated malformed document.'),
                         ('PublishedElements', dict(PUBLICATION, Count=2, LastName='bar')),
                         ('PublishedElements', dict(PUBLICATION, RootNamespaceB=' urn:xyzzy ')),
                         ('PublishedElements', None)):
        base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
        for target in (base['Results'][-1], candidate['Results'][-1]):
            for observation in target['Observations']:
                observation[field] = value
        for route in candidate['Results'][-1]['TransportParity']:
            route['Observation'][field] = value
        rejected(base, candidate)
    for index in range(4):
        candidate = copy.deepcopy(report)
        candidate['Results'][-1]['TransportParity'][index]['Observation']['PublishedElements']['Count'] = 2
        rejected(baseline, candidate)
    base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
    for target in (base['Results'][-1], candidate['Results'][-1]):
        for observation in target['Observations']:
            del observation['PublishedElements']
    for route in candidate['Results'][-1]['TransportParity']:
        del route['Observation']['PublishedElements']
    rejected(base, candidate)
    base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
    for target in (base['Results'][-1], candidate['Results'][-1]):
        target['Attributes']['SECTIONS'] = 'NE08'
        target['Oracle']['AttributesSha256'] = digest(''.join(
            k + '=' + target['Attributes'][k] + '\n' for k in sorted(target['Attributes'])).encode())
    rejected(base, candidate)
    base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
    for target in (base['Results'][-1], candidate['Results'][-1]):
        target['Oracle']['Offset'] = 318  # DTD occurrence, not instance attribute.
    rejected(base, candidate)
    for index in range(6):
        base, candidate = copy.deepcopy(baseline), copy.deepcopy(report)
        for target in (base['Results'][index], candidate['Results'][index]):
            for observation in target['Observations']:
                observation['PublishedElements'] = copy.deepcopy(PUBLICATION)
        for route in candidate['Results'][index]['TransportParity']:
            route['Observation']['PublishedElements'] = copy.deepcopy(PUBLICATION)
        rejected(base, candidate)
    attributes = BOM_ATTRIBUTES.copy()
    path, length, sha = PINS[BOM]
    row = dict(Oracle=dict(Id=BOM, RelativePath=path, Length=length, Sha256=sha,
        Offset=SPANS[BOM][0], SpanLength=SPANS[BOM][1], Category=CATEGORIES[BOM],
        AttributesSha256=digest(''.join(k + '=' + attributes[k] + '\n' for k in sorted(attributes)).encode())),
        InputSha256=sha, Attributes=attributes,
        DecodedControls=[dict(Engine=e, DeclaredEncoding='iso-8859-1', RootName='x',
                             Eof=True, Outcome='accepted-decoded-control') for e in sorted(ENGINES)],
        Observations=[dict(Engine=e, Outcome='normative-rejection-corroborated', Category=CATEGORIES[BOM],
            ExceptionType='synthetic', Code='InvalidEncoding', HResult=None, Message=BOM_GUARDS[e],
            Line=1, Column=1, SourceUri=None, EntityId=None) for e in sorted(ENGINES)])
    base = dict(Results=[row])
    candidate = copy.deepcopy(base)
    candidate['Results'][0]['TransportParity'] = [dict(Engine=o['Engine'], MaxReadSize=size,
        BytesDelivered=7, ReadCalls=7, Observation=copy.deepcopy(o), MatchesBaseline=True)
        for o in row['Observations'] for size in (1, 7)]
    check_parity(base, candidate)
    check_parity(dict(Results=baseline['Results'] + base['Results']),
                 dict(Results=report['Results'] + candidate['Results']))
    b, c = copy.deepcopy(base), copy.deepcopy(candidate)
    for observation in (b['Results'][0]['Observations'] + c['Results'][0]['Observations'] +
                        [r['Observation'] for r in c['Results'][0]['TransportParity']]):
        if observation['Engine'] == 'decoded-experimental':
            observation['Message'] = 'Invalid or truncated XML byte sequence.'
    rejected(b, c)
    for field, value in (('DeclaredEncoding', 'utf-8'), ('RootName', 'wrong'), ('Eof', False),
                         ('Eof', 1), ('Outcome', 'accepted'), ('Engine', 'fake')):
        b, c = copy.deepcopy(base), copy.deepcopy(candidate)
        for target in (b, c):
            for control in target['Results'][0]['DecodedControls']:
                control[field] = value
        rejected(b, c)
    for field, value in (('Code', 'MalformedDocument'), ('Code', 'UnsupportedEncoding'),
                         ('Category', 'invalid-version-number'), ('Outcome', 'rejection-unclassified'),
                         ('Outcome', 'accepted-decoded-control'), ('Message', 'Unrelated rejection.')):
        b, c = copy.deepcopy(base), copy.deepcopy(candidate)
        for target in (b, c):
            for observation in target['Results'][0]['Observations']:
                observation[field] = value
        for route in c['Results'][0]['TransportParity']:
            route['Observation'][field] = value
        rejected(b, c)
    b, c = copy.deepcopy(base), copy.deepcopy(candidate)
    for target in (b, c):
        del target['Results'][0]['DecodedControls']
    rejected(b, c)
    for field, value in (('Offset', 3), ('SpanLength', 3)):
        b, c = copy.deepcopy(base), copy.deepcopy(candidate)
        for target in (b, c):
            target['Results'][0]['Oracle'][field] = value
        rejected(b, c)
    for controls in ([], row['DecodedControls'][:1], row['DecodedControls'] * 2):
        b, c = copy.deepcopy(base), copy.deepcopy(candidate)
        for target in (b, c):
            target['Results'][0]['DecodedControls'] = controls
        rejected(b, c)
    # Append the ninth case without changing any of the eight older oracles.
    wide = copy.deepcopy(row)
    path, length, sha = PINS[WIDE_BOM]
    wide['Oracle'].update(Id=WIDE_BOM, RelativePath=path, Length=length, Sha256=sha,
                         Offset=62, SpanLength=10)
    wide['InputSha256'] = sha
    wide['Attributes'] = WIDE_ATTRIBUTES.copy()
    wide['Oracle']['AttributesSha256'] = digest(''.join(
        k + '=' + wide['Attributes'][k] + '\n' for k in sorted(wide['Attributes'])).encode())
    for control in wide['DecodedControls']:
        control['DeclaredEncoding'] = 'utf-8'
    for observation in wide['Observations']:
        observation['Message'] = WIDE_GUARDS[observation['Engine']]
    wide_base = dict(Results=[wide])
    wide_report = copy.deepcopy(wide_base)
    wide_report['Results'][0]['TransportParity'] = [dict(Engine=o['Engine'], MaxReadSize=size,
        BytesDelivered=7, ReadCalls=7, Observation=copy.deepcopy(o), MatchesBaseline=True)
        for o in wide['Observations'] for size in (1, 7)]
    check_parity(wide_base, wide_report)
    check_parity(dict(Results=baseline['Results'] + base['Results'] + wide_base['Results']),
                 dict(Results=report['Results'] + candidate['Results'] + wide_report['Results']))
    for identity_base, identity_report, wrong in (
            (wide_base, wide_report, BOM_GUARDS['production-secure']),
            (base, candidate, WIDE_GUARDS['production-secure'])):
        b, c = copy.deepcopy(identity_base), copy.deepcopy(identity_report)
        for observation in (b['Results'][0]['Observations'] + c['Results'][0]['Observations'] +
                            [r['Observation'] for r in c['Results'][0]['TransportParity']]):
            if observation['Engine'] == 'production-secure':
                observation['Message'] = wrong
        rejected(b, c)
    for field, value in (('Code', 'MalformedDocument'), ('Code', 'UnsupportedEncoding'),
                         ('Message', 'Invalid or truncated XML byte sequence.'),
                         ('Category', 'invalid-version-number'), ('Outcome', 'accepted-decoded-control')):
        b, c = copy.deepcopy(wide_base), copy.deepcopy(wide_report)
        for observation in (b['Results'][0]['Observations'] + c['Results'][0]['Observations'] +
                            [r['Observation'] for r in c['Results'][0]['TransportParity']]):
            if observation['Engine'] == 'decoded-experimental':
                observation[field] = value
        rejected(b, c)
    for field, value in (('Offset', 30), ('Offset', 31), ('SpanLength', 5)):
        b, c = copy.deepcopy(wide_base), copy.deepcopy(wide_report)
        for target in (b, c):
            target['Results'][0]['Oracle'][field] = value
        rejected(b, c)
    for field in ('Observations', 'DecodedControls'):
        b = dict(Results=copy.deepcopy(base['Results'] + wide_base['Results']))
        c = dict(Results=copy.deepcopy(candidate['Results'] + wide_report['Results']))
        for target in (b, c):
            target['Results'][0][field], target['Results'][1][field] = (
                target['Results'][1][field], target['Results'][0][field])
        if field == 'Observations':
            c['Results'][0]['TransportParity'], c['Results'][1]['TransportParity'] = (
                c['Results'][1]['TransportParity'], c['Results'][0]['TransportParity'])
        rejected(b, c)
    for field, value in (('DeclaredEncoding', 'iso-8859-1'), ('RootName', 'wrong'),
                         ('Eof', False), ('Outcome', 'accepted')):
        b, c = copy.deepcopy(wide_base), copy.deepcopy(wide_report)
        for target in (b, c):
            for control in target['Results'][0]['DecodedControls']:
                control[field] = value
        rejected(b, c)
    source = b'\xfe\xff' + "<?xml version='1.0' encoding='utf-8'?><x/>".encode('utf-16-be')
    check_wide_source(source)
    for changed in (b'\xff\xfe' + source[2:],
                    b'\xfe\xff' + source[2:].decode('utf-16-be').encode('utf-16-le')):
        try:
            check_wide_source(changed)
        except (RuntimeError, UnicodeError):
            pass
        else:
            raise RuntimeError('Self-test accepted wrong wide endianness')
    for identity in EXTRA_PINS:
        candidate = dict.fromkeys(FIELDS)
        code, phrase = ('MalformedDocument', "']]>' is forbidden in character data.") if identity in RAW_CLOSE else (
            ('InvalidEncoding', 'Invalid or truncated XML byte sequence.') if identity == 'rmt-e2e-27' else
            ('InvalidEncoding', 'Generic UTF-16 requires a matching byte-order mark.'))
        candidate.update(Engine='decoded-experimental', Outcome='normative-rejection-corroborated',
            Category=CATEGORIES[identity], ExceptionType='System.Text.Xml.Experimental.Reader.ParserFailure',
            Code=code, Message=phrase, Line=1, Column=1)
        if identity == 'rmt-e2e-27':
            candidate.update(DiagnosticBasis=E27_BASIS, ImmediateInnerExceptionType='System.Text.DecoderFallbackException')
        check_extra_observation(identity, candidate)
        consolidated_candidate = dict(candidate, ExceptionType='System.Text.Xml.Internal.Reader.ParserFailure')
        check_extra_observation(identity, consolidated_candidate, consolidated=True)
        for wrong_generation, consolidated in ((candidate, True), (consolidated_candidate, False)):
            try:
                check_extra_observation(identity, wrong_generation, consolidated)
            except RuntimeError:
                pass
            else:
                raise RuntimeError('Self-test accepted a parser identity from the wrong routing generation')
        for key, wrong in (('Code', 'MalformedSubset'), ('Outcome', 'rejection-unclassified'),
                           ('Category', None), ('Message', 'Unrelated rejection')):
            try:
                check_extra_observation(identity, dict(candidate, **{key: wrong}))
            except RuntimeError:
                pass
            else:
                raise RuntimeError('Self-test accepted changed owned extra diagnostic')
    native = dict.fromkeys(FIELDS)
    native.update(Engine='production-secure', Outcome='rejection-unclassified', Category=None,
        ExceptionType='System.Xml.XmlException', Message='There is no Unicode byte order mark. Cannot switch to Unicode.',
        Line=0, Column=0, NativeResourceTextMatch='Xml_MissingByteOrderMark')
    check_extra_observation('rmt-e2e-61', native)
    for key, wrong in (('Line', 1), ('Message', 'translated'), ('NativeResourceTextMatch', 'other'),
                       ('Outcome', 'normative-rejection-corroborated')):
        try:
            check_extra_observation('rmt-e2e-61', dict(native, **{key: wrong}))
        except RuntimeError:
            pass
        else:
            raise RuntimeError('Self-test accepted false native resource/category credit')
    # Marker-gated historical routes remain native/experimental, never owned.
    require(not owned_contract({}), 'legacy exception marker control')
    require(owned_contract({'OwnedExceptionType': 'System.Text.Xml.XmlProcessingException'}),
            'owned exception marker control')
    for wrong in (None, 'System.Xml.XmlException', 'OtherException'):
        try:
            owned_contract({'OwnedExceptionType': wrong})
        except RuntimeError:
            pass
        else:
            raise RuntimeError('Self-test accepted wrong owned exception marker')
    for original in baseline['Results'][0]['Observations']:
        observed = copy.deepcopy(original)
        observed['ExceptionType'] = ('System.Xml.XmlException' if observed['Engine'] == 'production-secure'
                                     else 'System.Text.Xml.Experimental.Reader.ParserFailure')
        check_observation(baseline['Results'][0]['Oracle']['Id'], observed, True)
        # The unmarked legacy assertion above remains unchanged, including its synthetic type.
        for wrong in ('System.Text.Xml.XmlProcessingException', 'OtherException'):
            altered = dict(observed, ExceptionType=wrong)
            try:
                check_observation(baseline['Results'][0]['Oracle']['Id'], altered, True)
            except RuntimeError:
                pass
            else:
                raise RuntimeError('Self-test translated a historical exception type')
    # v2 changes only raw decoded parser identity, never the retained v1/unmarked oracle.
    for original in baseline['Results'][0]['Observations']:
        observed = dict(original, ExceptionType=(
            'System.Xml.XmlException' if original['Engine'] == 'production-secure'
            else 'System.Text.Xml.Internal.Reader.ParserFailure'))
        check_observation(baseline['Results'][0]['Oracle']['Id'], observed, True, consolidated=True)
        if original['Engine'] == 'decoded-experimental':
            for wrong in ('System.Text.Xml.Experimental.Reader.ParserFailure',
                          'System.Text.Xml.XmlProcessingException', 'OtherException'):
                try:
                    check_observation(baseline['Results'][0]['Oracle']['Id'],
                                      dict(observed, ExceptionType=wrong), True, consolidated=True)
                except RuntimeError:
                    pass
                else:
                    raise RuntimeError('Self-test accepted wrong consolidated raw parser identity')
    print('PASS: synthetic diagnostic verifier controls (not parser execution)')


# Complete catalog closure for the pinned root, not a roster of test fixtures.
CATALOG_MEMBERS = (
    'xmlconf.xml', 'testcases.dtd',
    'sun/sun-valid.xml', 'sun/sun-invalid.xml', 'sun/sun-not-wf.xml', 'sun/sun-error.xml',
    'xmltest/xmltest.xml', 'japanese/japanese.xml', 'oasis/oasis.xml',
    'ibm/ibm_oasis_invalid.xml', 'ibm/ibm_oasis_not-wf.xml', 'ibm/ibm_oasis_valid.xml',
    'ibm/xml-1.1/ibm_invalid.xml', 'ibm/xml-1.1/ibm_not-wf.xml', 'ibm/xml-1.1/ibm_valid.xml',
    'eduni/errata-2e/errata2e.xml', 'eduni/xml-1.1/xml11.xml',
    'eduni/namespaces/1.0/rmt-ns10.xml', 'eduni/namespaces/1.1/rmt-ns11.xml',
    'eduni/errata-3e/errata3e.xml', 'eduni/namespaces/errata-1e/errata1e.xml',
    'eduni/errata-4e/errata4e.xml', 'eduni/misc/ht-bh.xml',
)


def catalog_metadata(archive, shared):
    metadata = {}
    for relative in CATALOG_MEMBERS:
        member = 'xmlconf/' + relative
        require(archive.namelist().count(member) == 1, relative + ': unique catalog member')
        data = archive.read(member)
        require(data == (shared / relative).read_bytes(), relative + ': shared catalog bytes')
        metadata[relative] = data
    root = metadata['xmlconf.xml']
    require(digest(root) == 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52',
            'Catalog root identity')
    # This finite lexical check is only for authenticated catalog declarations.
    # Never follow TEST/@URI, stylesheet PIs, or resolve anything externally.
    references = re.findall(rb'<!DOCTYPE\s+TESTSUITE\s+SYSTEM\s+"([^"]+)"|'
                            rb'<!ENTITY\s+[\w.-]+\s+SYSTEM\s+"([^"]+)"', root)
    dependencies = [next(value for value in pair if value).decode('ascii') for pair in references]
    require(len(dependencies) == len(CATALOG_MEMBERS) - 1
            and set(dependencies) == set(CATALOG_MEMBERS[1:]), 'Exact root catalog dependencies')
    for relative, data in metadata.items():
        if relative != 'xmlconf.xml':
            require(re.search(rb'<!\s*(?:DOCTYPE|ENTITY)\b', data) is None,
                    relative + ': unexpected nested catalog dependency')
    return metadata


@contextmanager
def private_corpus(archive, shared, evidence):
    # MatrixSnapshot requires real files (including overlay) under the manifest root.
    originals = catalog_metadata(archive, shared)
    originals.update((relative, archive.read('xmlconf/' + relative))
                     for relative, _, _ in ALL_PINS.values())
    corpus = evidence / 'xmlconf'
    files = [corpus / relative for relative in originals]
    files += [corpus / 'diagnostic-overlay.json']
    files += [corpus / ('corrupt-overlay-' + suffix + '.json') for suffix in ('baseline', 'parity')]
    for identity in (next(iter(PINS)), BOM, WIDE_BOM):
        fixture = corpus / PINS[identity][0]
        for flag in ('baseline', 'parity'):
            suffix = ('wide-' if identity == WIDE_BOM else '') + flag
            files.append(fixture.with_suffix('.' + suffix + '.saved'))
    directories = sorted({parent for file in files for parent in file.parents
                          if parent != corpus and corpus in parent.parents},
                         key=lambda path: (len(path.parts), str(path)))
    corpus.mkdir(exist_ok=False)
    created_directories = [corpus]
    try:
        for directory in directories:
            directory.mkdir(exist_ok=False)
            created_directories.append(directory)
        for relative, data in originals.items():
            with (corpus / relative).open('xb') as output:
                output.write(data)
        yield corpus
    finally:
        # No tree walk or recursive deletion: leave unknown paths visible as an error.
        # Reports, command receipts, stdout/stderr and the existing-report sentinel stay.
        for file in files:
            file.unlink(missing_ok=True)
        for directory in reversed(created_directories):
            directory.rmdir()


def main():
    if sys.argv[1:] == ['--self-test']:
        require(sys.flags.isolated, 'Use python3 -I')
        self_test()
        return
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('host', 'dll', 'corpus', 'zip', 'overlay', 'evidence'):
        parser.add_argument('--' + name, required=True, type=Path)
    args = parser.parse_args()
    require(sys.flags.isolated, 'Use python3 -I')
    for name in ('host', 'dll', 'zip', 'overlay'):
        path = getattr(args, name)
        require(path.is_absolute() and path.is_file(), name + ': absolute existing file required')
    require(args.corpus.is_absolute() and args.corpus.is_dir(), 'Absolute corpus required')
    require(args.evidence.is_absolute(), 'Absolute evidence required')
    args.evidence.mkdir(exist_ok=False)
    evidence = args.evidence
    require(digest(args.zip.read_bytes()) ==
            'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb', 'Archive hash')
    overlay_data = json.loads(args.overlay.read_bytes())
    require(overlay_data['ManifestSha256'] == 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'
            and overlay_data['FromBaseUri'] == 'eduni/namespaces/misc/'
            and overlay_data['ToBaseUri'] == 'eduni/misc/', 'Exact expected catalog-base overlay')
    with zipfile.ZipFile(args.zip) as archive:
        for identity, (relative, length, sha) in ALL_PINS.items():
            member = 'xmlconf/' + relative
            require(archive.namelist().count(member) == 1, identity + ': archive member')
            original = (args.corpus / relative).read_bytes()
            require(original == archive.read(member) and len(original) == length
                    and digest(original) == sha, identity + ': original bytes')
            if identity in (BOM, WIDE_BOM):
                (check_wide_source if identity == WIDE_BOM else check_bom_source)(original)
                catalog = archive.read('xmlconf/eduni/misc/ht-bh.xml')
                require(digest(catalog) == 'ef18c32b7867c63ab08caf6e8fd6ce7cad08939378b3fc161443b6e34ae986c3',
                        BOM + ': original catalog')
                parser = xml.parsers.expat.ParserCreate()
                records = []
                parser.StartElementHandler = lambda name, attrs: records.append(attrs) if name == 'TEST' and attrs.get('ID') == identity else None
                parser.Parse(catalog, True)
                require(records == [dict(BOM_EXPLICIT_ATTRIBUTES, ID=identity, URI=identity[-3:] + '.xml')],
                        identity + ': authenticated catalog attributes')
                dtd = archive.read('xmlconf/testcases.dtd')
                for name, value in (('ENTITIES', 'none'), ('NAMESPACE', 'yes'), ('RECOMMENDATION', 'XML1.0')):
                    require(re.search(name.encode() + rb'\s+[^>]*?"' + value.encode() + rb'"', dtd) is not None,
                            BOM + ': catalog default ' + name)
            if identity in EXTRA_PINS:
                offset, size = SPANS[identity]
                literal = b']]>' if identity in RAW_CLOSE else (bytes.fromhex('ed a0 80 ed b0 80')
                          if identity == 'rmt-e2e-27' else b'UTF-16')
                require(original[offset:offset + size] == literal, identity + ': original raw source span')
            if identity == EXPANDED:
                check_expanded_source(original)
            if identity in DTD_KINDS:
                declaration = re.search(rb'<!' + DTD_KINDS[identity].encode() + rb'\s+(a:b)\s', original)
                require(declaration is not None and declaration.start(1) + 1 == SPANS[identity][0]
                        and original[SPANS[identity][0]:SPANS[identity][0] + 1] == b':',
                        identity + ': actual declaration kind and original colon address')
        # Negative controls operate only on selected private files, never shared bytes.
        with private_corpus(archive, args.corpus, evidence) as corpus:
            run_scenarios(args, corpus)


def run_scenarios(args, corpus):
    evidence = args.evidence
    manifest = corpus / 'xmlconf.xml'
    local_overlay = corpus / 'diagnostic-overlay.json'
    with local_overlay.open('xb') as output:
        output.write(args.overlay.read_bytes())
    overlay = ['--overlay', str(local_overlay)]

    def run(label, options, expected=0, target=None, source=manifest):
        target = target or evidence / (label + '.json')
        command = [str(args.host), str(args.dll), '--diagnostics', str(source), str(target), *options]
        receipt = {'Command': command, 'TimeoutSeconds': 60}
        try:
            with (evidence / (label + '.stdout')).open('xb') as out, \
                    (evidence / (label + '.stderr')).open('xb') as err:
                result = subprocess.run(command, cwd=evidence, stdin=subprocess.DEVNULL,
                                        stdout=out, stderr=err, timeout=60, check=False)
            receipt['ExitCode'] = result.returncode
        except subprocess.TimeoutExpired:
            receipt['TimedOut'] = True
            raise
        finally:
            with (evidence / (label + '.command.json')).open('x') as output:
                json.dump(receipt, output, indent=2)
        require(result.returncode == expected, label + ': exit ' + str(result.returncode))
        if expected == 2:
            if target.name != 'existing.json':
                require(not target.exists(), label + ': error created report')
            return None
        require(target.stat().st_size <= 4 * 1024 * 1024, label + ': bounded report')
        return json.loads(target.read_bytes())

    for index, identity in enumerate(PINS):
        selection = ['--case', identity]
        for suffix, extra in (('plain', []), ('overlay', overlay)):
            label = str(index) + '-' + suffix
            if identity in (BOM, WIDE_BOM) and suffix == 'plain':
                run(label + '-baseline', selection, 2)
                run(label + '-parity', [*selection, '--transport-parity'], 2)
                continue
            baseline = run(label + '-baseline', [*extra, *selection])
            require([r['Oracle']['Id'] for r in baseline['Results']] == [identity], 'Exact selected ID')
            require(all('TransportParity' not in r for r in baseline['Results']), 'Baseline schema changed')
            check_parity(baseline, run(label + '-parity', [*extra, '--transport-parity', *selection]))
    # These five native rejections are deliberately unclassified, hence actual CLI exit 1.
    # Do not expand the legacy successful selection or turn observation into acceptance.
    for identity in EXTRA_PINS:
        selection = ['--case', identity]
        baseline = run(identity + '-baseline', selection, 1)
        require([r['Oracle']['Id'] for r in baseline['Results']] == [identity], 'Exact extra selected ID')
        check_parity(baseline, run(identity + '-parity', [*selection, '--transport-parity'], 1))
    all_cases = [arg for identity in PINS for arg in ('--case', identity)]
    run('all-raw-baseline', all_cases, 2)
    run('all-raw-parity', [*all_cases, '--transport-parity'], 2)
    previous = [arg for identity in PINS if identity not in (BOM, WIDE_BOM) for arg in ('--case', identity)]
    previous_baseline = run('previous-all-baseline', previous)
    check_parity(previous_baseline, run('previous-all-parity', [*previous, '--transport-parity']))
    eight = [arg for identity in PINS if identity != WIDE_BOM for arg in ('--case', identity)]
    eight_baseline = run('eight-overlay-baseline', [*overlay, *eight])
    require(len(eight_baseline['Results']) == 8, 'Previous eight retained')
    check_parity(eight_baseline, run('eight-overlay-parity', [*overlay, *eight, '--transport-parity']))
    baseline = run('all-baseline', [*overlay, *all_cases])
    require([r['Oracle']['Id'] for r in baseline['Results']] == sorted(PINS), 'Exact all-case selection')
    check_parity(baseline, run('all-parity', [*overlay, *all_cases, '--transport-parity']))
    one = ['--case', next(iter(PINS))]
    run('repeated-option', [*one, '--transport-parity', '--transport-parity'], 2)
    for flag in ([], ['--transport-parity']):
        suffix = 'parity' if flag else 'baseline'
        options = [*one, *flag]
        run('missing-manifest-' + suffix, options, 2, source=corpus / 'missing.xml')
        run('missing-overlay-' + suffix,
            [*options, '--overlay', str(corpus / 'missing-overlay.json')], 2)
        corrupt_overlay = corpus / ('corrupt-overlay-' + suffix + '.json')
        corrupt_overlay.write_bytes(b'{broken json')
        run('corrupt-overlay-' + suffix,
            [*options, '--overlay', str(corrupt_overlay)], 2)
        before = manifest.read_bytes()
        manifest.write_bytes(before + b'corrupt')
        run('corrupt-manifest-' + suffix, options, 2)
        manifest.write_bytes(before)
        fixture = corpus / PINS[next(iter(PINS))][0]
        original = fixture.read_bytes()
        fixture.rename(fixture.with_suffix('.' + suffix + '.saved'))
        run('missing-input-' + suffix, options, 2)
        fixture.write_bytes(original[:-1] + bytes([original[-1] ^ 1]))
        run('corrupt-input-' + suffix, options, 2)
        fixture.write_bytes(original)
        target = evidence / 'existing.json'
        if not target.exists():
            target.write_bytes(b'Existing report sentinel\n')
        sentinel = target.read_bytes()
        run('overwrite-' + suffix, options, 2, target=target)
        require(target.read_bytes() == sentinel, 'Existing report overwritten')
    for identity, flag in ((identity, flag) for identity in (BOM, WIDE_BOM)
                           for flag in ([], ['--transport-parity'])):
        suffix = ('wide-' if identity == WIDE_BOM else '') + ('parity' if flag else 'baseline')
        options = [*overlay, '--case', identity, *flag]
        fixture = corpus / PINS[identity][0]
        original = fixture.read_bytes()
        fixture.rename(fixture.with_suffix('.' + suffix + '.saved'))
        run('bom-missing-input-' + suffix, options, 2)
        fixture.write_bytes(original[:-1] + bytes([original[-1] ^ 1]))
        run('bom-corrupt-input-' + suffix, options, 2)
        fixture.write_bytes(original)
        target = evidence / 'existing.json'
        sentinel = target.read_bytes()
        run('bom-overwrite-' + suffix, options, 2, target=target)
        require(target.read_bytes() == sentinel, 'Existing report overwritten')
    print('PASS: finite compiled diagnostic transport regression; evidence: ' + str(evidence))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, RuntimeError,
            subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        sys.exit(1)
