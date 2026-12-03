#!/usr/bin/env python3
"""Verify a saved, trusted decoded-xml11 --all-applicable --archive report.

  python3 -I tools/XmlConformance/verify-xml11-matrix.py \
    --report /absolute/matrix.json --zip /absolute/original.zip [--simple-attributes] [--content-models] [--text-entities]
  python3 -I tools/XmlConformance/verify-xml11-matrix.py --self-test

Read-only, Python stdlib only: never launches the SDK, parser, or a timing run.
Use the original pinned archive and the committed paths-only overlay. Checks
report consistency and finite independent original-input pins, not certification
or source/binary provenance. All 16 pinned originals must execute in their matching
second-edition target; shared applicability is not exclusive edition attribution.
"""
import argparse
import importlib.util
from collections import Counter
import hashlib
import io
import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET
import zipfile

# Load only the trusted repository helper, including under Python -I -S -B.
_routing_spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).resolve().with_name('reader-routing.py'))
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

ARCHIVE_HASH = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
MANIFEST_HASH = 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'
TARGETS = {'XML11-ed2', 'NS11-ed2'}
PROFILES = [f'XML10-ed{i}' for i in range(1, 6)] + ['XML11-ed1', 'XML11-ed2'] + [f'NS10-ed{i}' for i in range(1, 4)] + ['NS11-ed1', 'NS11-ed2']
# Independent committed oracles: CandidateXml11ElementProfileTests and
# CandidateXml11ProfileTests. Omitted EDITION means shared applicability, not
# exclusion from the selected second-edition execution target.
PINS = (
    ('rmt-007', 103, 'aad26bfbc3ad3d9c0623172624d23cba4072d859e5192ec8faf61b2fcad1fd88', 'valid'),
    ('rmt-011', 164, '15815488e756b37987440eec1da0abab141390ce37c54404810fd49b64c9e5cb', 'not-wf'),
    ('rmt-013', 157, '6c0d54a77b715270492700edb1ba48a06a3acdcbe22c6a45b746d5d7eccd67e8', 'not-wf'),
    ('rmt-023', 224, '56496ddc63a8106123601695df8f933aed8ec4e48eece2eb3c901222cee9b6f8', 'valid'),
    ('rmt-025', 206, '06668b02a09bc95e4c6472bd8524f3e882aede534a675342e1319f535d54940c', 'valid'),
    ('rmt-027', 216, 'bef0f26d2372d1fbbd6917c747edcbfa05f0eb0fdb461835f63654dd2d6d17da', 'valid'),
    ('rmt-029', 197, 'c2fd654e6cdd86ef1de32018b753e0c590fbc24e710f3bce1ba7f68908d15c67', 'valid'),
    ('rmt-043', 213, '95d60ea746f92c946bec97082220be8c7bed22839e5fb5c8ea1d15da6280c8c5', 'valid'),
    ('rmt-045', 248, '3fa252363c9c494438f34684725262bb8335a83020ec37e9baf858d69aa386ba', 'valid'),
    ('rmt-015', 120, '3fae5be0331768cf55264fc467198f7d1c5cadd06b5870cb45f8ff50eae11959', 'invalid'),
    ('rmt-017', 133, '19bb46518b18b007cdf2592eed7a5135b986e807f2df9307c564cba1efcbce25', 'invalid'),
    ('rmt-018', 98, '3b33d59d0813128db1e35dd0c64dfa736b89eb6bb8c028ac8c84356c8e9e8e77', 'invalid'),
    ('rmt-021', 142, '12a2593b28a92d72af76f6eea891bbcfdfdfaa8bce6f1a0e7185dbd7d14e9e35', 'not-wf'),
    ('rmt-ns11-005', 148, '451b46ee52eac4855449d0e9902338f70a1290201db8a84c6cfaf198e6ce3949', 'not-wf'),
    ('ht-bh-ns11-007', 44, 'f631bcbaee1fa38ae582dc24d4eb7a57600d4f9aeae61e0d68aa772cf579cdc3', 'not-wf'),
    ('ht-bh-ns11-008', 42, '2eb7b523be5a0ed53d3746bc8a3b02ae1f212c478ed58df5b5af7ab6c93fac91', 'not-wf'),
)


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def equal_fields(obj, **fields):
    for key, value in fields.items():
        require(type(obj[key]) is type(value) and obj[key] == value, f'{key}: expected {value!r}')


def declaration(data):
    # The pinned source uses UTF-8/Latin-1; also handle BOM-bearing inputs.
    if data.startswith((b'\xff\xfe', b'\xfe\xff')):
        text = data.decode('utf-16')
    else:
        text = data.decode('utf-8-sig', errors='replace')
    return re.match(r'''\A<\?xml\s+version\s*=\s*(['"])1\.1\1(?:\s+[^?]*)?\?>''', text) is not None


def execution(row, profile, source):
    status, attrs, sha = row['Status'], row['Attributes'], row['InputSha256']
    executed = status in ('pass', 'fail', 'unverified') or sha is not None
    if not executed:
        return False
    require(profile in TARGETS, 'Execution outside second-edition targets')
    recommendation = attrs.get('RECOMMENDATION')
    require(recommendation in ('XML1.1', 'NS1.1', 'XML1.0-errata2e')
            and attrs.get('VERSION') == '1.1', 'Execution without eligible XML 1.1 metadata')
    require(profile == ('NS11-ed2' if recommendation == 'NS1.1' else 'XML11-ed2'),
            'Execution in wrong recommendation family')
    if 'EDITION' in attrs:
        editions = attrs['EDITION'].split()
        require(editions and all(e in ('1', '2', '3', '4', '5') for e in editions),
                'Invalid EDITION metadata')
        require(recommendation == 'NS1.1' or '2' in editions, 'EDITION excludes XML11-ed2')
    require(attrs.get('ENTITIES', 'none') == 'none' and attrs.get('NAMESPACE', 'yes') == 'yes'
            and attrs['TYPE'] != 'error', 'Execution of excluded/optional case')
    require(sha in source, 'Executed input absent from authenticated snapshot')
    if status == 'pass':
        require(declaration(source[sha]), 'Pass without physical XML 1.1 declaration')
        reason = row['Reason']
        require(reason.startswith('CandidateXmlReader; original bytes; encoding='), 'Missing decoded reader evidence')
        if attrs['TYPE'] in ('valid', 'invalid'):
            require(reason.endswith('Document consumed to EOF; syntax-only acceptance.'), 'Acceptance without EOF')
        else:
            syntax = ('MalformedDocument', 'MalformedSubset', 'TruncatedToken', 'RecursiveEntity', 'InvalidEncoding')
            constraints = {
                'ColonInProcessingInstructionTarget': 'Namespace-aware PI target NCName constraint ([4], §7): ',
                'ColonInDtdDeclarationName': 'Namespace-aware entity or notation declaration NCName constraint: ',
                'ColonInNDataNotationName': 'Namespace-aware NDATA notation Name NCName constraint ([76], Namespaces §7): ',
                'ColonInNotationAttributeMember': 'Namespace-aware NOTATION attribute list member NCName constraint ([58], Namespaces §7): ',
                'ColonInGeneralEntityReference': 'Namespace-aware EntityRef Name NCName constraint ([68], Namespaces §7): ',
                'UnparsedEntityReference': 'Parsed Entity WFC (§4.1, #textent): ',
                'ExternalParsedEntityInAttributeValue': 'No External Entity References WFC (§3.1, NoExternalRefs): ',
            }
            require(any('; ' + code + ':' in reason for code in syntax) or
                    any('; ' + prefix + code + ':' in reason for code, prefix in constraints.items()) or
                    '; EntityBoundaryMismatch:' in reason or
                    '; Entity Declared WFC (§4.1): MalformedSubset:' in reason,
                    'Negative pass without precise syntax/namespace/WFC evidence')
        require(not any(s in reason for s in ('UnsupportedXml11Profile', 'UnsupportedDtdProfile',
                'DtdProhibited', 'ExternalResource', 'No complete validated', 'Failure before complete',
                'Unresolved entity reference', 'unresolved entity references', 'Unclassified XML failure',
                'MissingPriorParameterEntityBinding', 'SystemIdentifierFragment',
                'UnparsedEntityInEntityValue', 'InvalidXmlSpace')),
                'Policy/declaration rejection counted as pass')
    return True


def pinned_result(row, profile, sha, matching, source):
    if matching and profile in TARGETS:
        equal_fields(row, Status='pass', InputSha256=sha, CoverageStatus='applicable')
        require(execution(row, profile, source), 'Pinned original did not execute')
    else:
        equal_fields(row, Status='not-evaluated' if matching else 'not-applicable', InputSha256=None,
                     CoverageStatus='applicable' if matching else 'not-applicable')


def simple_attribute_result(row, sha, simple_attributes, source):
    equal_fields(row, Status='pass' if simple_attributes else 'policy-excluded',
                 InputSha256=sha, CoverageStatus='applicable')
    require(execution(row, 'XML11-ed2', source), 'Simple-attribute original did not execute')


CONTENT_MODEL_PINS = (
    ('047', 222, '9e6886b86a851e27f15585c89c2d9b7f8f4930e2d63e37c1d83c0883e812669c'),
    ('049', 205, '3fa42937929757eb49e04642b857f194bf204d232ac94ad0f4f2990ffacbca97'),
)


# Frozen finite scope: safe internal text only; no implicit ATTLIST/model selection,
# validation, generated markup, external resolution or complete DTD support.
TEXT_ENTITY_PINS = (
    ('035', 376, 'bc35339f2c81ef9c9719a99bde53d2d8a21b833570936b7e57a6e62d0fe838d7', 'valid', 'attributes'),
    ('037', 442, 'd887c03f6a728f7d44b5666809251353d9c69cf9782d333a93241d4c82d4308b', 'invalid', 'attributes'),
    ('051', 333, '5c00deed8d4bad65ac02dbf30b71b94f14cd888fbb76b6e02b1f10f24e33aa15', 'valid', 'models'),
    ('053', 405, 'c71c1f42216ba60644721c728ec3ac67df3dbc98ea0975606bc427395227a323', 'invalid', 'models'),
    ('054', 497, 'cafc882dbe72d95c4eb76694c862dfb23ec3fcf1a80eee3fa3b75ddad3675bfd', 'valid', 'entities'),
)


# Original IBM subset-misc inputs. v03 declares data but never references it;
# acceptance is declaration admission, not evidence of actual entity inclusion.
SUBSET_MISC_PINS = (
    ('01', 856, 'f2df564128bbc391f05511dd37b047bdcbace0d27c86d2dcf5417906a31226de', 'misc'),
    ('03', 656, 'd6fc7082792a3b2e7f89c3bf07397ebe0d2618616e2b58e233c93f2454e90590', 'entities'),
    ('04', 331, 'ff4249a6f5850fa148af6a81fbac2362340cd4be4d0764ac2024f0abe505a50d', 'models-and-entities'),
)


TOKENIZED_NAME_PINS = (
    ('P05', 'ibm05v04.xml', 7794, '0efa3cc24399d320a8bf8ab6009c77c9d0be6275ddaeea98bc1323e357899397'),
    ('P07', 'ibm07v01.xml', 3009, 'd21b8c29aec85dae2b18b74e977b5cc5d54d3f80e34319c751ee35a8d97471b8'),
)


def tokenized_policy(policy, enabled):
    if enabled:
        equal_fields(policy, Xml11TokenizedNames=True)
    else:
        require('Xml11TokenizedNames' not in policy, 'Unexpected tokenized-name policy')


def subset_misc_enabled(selection, content_models, text_entities):
    return selection == 'misc' or (text_entities and
            (selection == 'entities' or content_models))


def dtd_axis(simple_attributes, content_models, text_entities):
    axis = (('element-content-models-and-simple-attribute-declarations' if simple_attributes
             else 'element-content-model-declarations') if content_models else
            ('element-and-simple-attribute-declarations' if simple_attributes else 'element-declarations-only'))
    return axis + '+bounded-internal-general-text-entities' if text_entities else axis


def text_entity_policy(policy, enabled):
    if enabled:
        equal_fields(policy, Xml11TextEntities=True, TextEntityReplacementCharacterLimit=1024)
    else:
        require('Xml11TextEntities' not in policy and 'TextEntityReplacementCharacterLimit' not in policy,
                'Unexpected text-entity policy')


def text_entity_result(row, sha, kind, enabled, source):
    equal_fields(row['Attributes'], TYPE=kind, VERSION='1.1', RECOMMENDATION='XML1.1')
    simple_attribute_result(row, sha, enabled, source)


def verify(report, archive, simple_attributes=False, content_models=False, text_entities=False):
    equal_fields(report, Mode='edition-matrix', Engine='decoded-xml11', BehaviorSelection='all-applicable',
                 SelectedCases=[], ManifestSha256=MANIFEST_HASH, HistoricalEditionAdjudication=None)
    current = routing.matrix(report, 'decoded-xml11')
    if current:
        equal_fields(report['DecodedPolicy'], ReaderContract='System.Text.Xml.CoreXmlReader')
    identity = report['EngineIdentity']
    equal_fields(identity, Engine='decoded-xml11', VerifiedSourceBinaryProvenance=False)
    equal_fields(identity['BuildAssertion'], Status='unverified-build-assertion')
    roles = [('decoded-xml11-historical-profile' if current == routing.ROUTING
              else 'decoded-xml11-experimental'), 'System.Xml-support-not-production-parser']
    # Unmarked archived reports retain the exact framework-base component contract.
    # The owned contract executes inherited processing in a separate Core assembly.
    if 'ReaderContract' in report['DecodedPolicy']:
        equal_fields(report['DecodedPolicy'], ReaderContract='System.Text.Xml.CoreXmlReader')
        roles.insert(1, 'decoded-owned-reader-base')
    require([c['Role'] for c in identity['Components']] == roles, 'Wrong engine components')
    if 'ReaderContract' in report['DecodedPolicy']:
        equal_fields(identity['Components'][1], Name='System.Text.Xml')
    for component in [identity['Tool']] + identity['Components']:
        require(re.fullmatch('[0-9a-f]{64}', component['Sha256'] or '') is not None
                and component['HashStatus'] == 'observed-on-disk-file-not-verified-loaded-image', 'Missing component identity')
    equal_fields(report['ProcessingAxes'], Xml='XML11-ed2', Namespaces='NS11-ed2',
                 PairingAuthority='harness-choice-not-w3c-required', NamespaceProcessing='aware',
                 Validation='nonvalidating', Dtd=dtd_axis(simple_attributes, content_models, text_entities), ExternalResolution='denied',
                 Source='retained-local-snapshot-bytes', Transport='original-byte-stream-bom-and-declaration', CompleteProfile=False)
    equal_fields(report['DecodedPolicy'],
                 Reader=routing.RAW_READER if current == routing.ROUTING else routing.LEGACY_RAW_READER,
                 Input='Unmodified snapshot bytes including BOM and encoding declaration',
                 Xml11SubsetMisc=True, AllowDtd=False, Resolver='none', DocumentCharacters=report['CaseCharacters'],
                 EntityCharacters=1024 * 1024, ElementDepth=64, EntityDepth=64,
                 ContentModelDepth=64, BufferSize=4096,
                 UnresolvedReferences='unverified; never a normative syntax verdict')
    tokenized_policy(report['DecodedPolicy'], simple_attributes)
    if simple_attributes:
        equal_fields(report['DecodedPolicy'], Xml11SimpleAttributes=True)
    else:
        require('Xml11SimpleAttributes' not in report['DecodedPolicy'], 'Unexpected simple-attribute policy')
    if content_models:
        equal_fields(report['DecodedPolicy'], Xml11ContentModels=True)
    else:
        require('Xml11ContentModels' not in report['DecodedPolicy'], 'Unexpected content-model policy')
    text_entity_policy(report['DecodedPolicy'], text_entities)
    provenance = report['Provenance']
    equal_fields(provenance, ArchiveSha256=ARCHIVE_HASH, MatchesPinnedArchive=True,
                 ExtractedCorpusVerified=False, SelectedSnapshotVerified=True)
    overlay = report['AppliedOverlay']
    equal_fields(overlay['Correction'], ManifestSha256=MANIFEST_HASH,
                 FromBaseUri='eduni/namespaces/misc/', ToBaseUri='eduni/misc/')
    require(len(overlay['CaseIds']) == len(set(overlay['CaseIds'])) == 9, 'Paths-only overlay case set')
    snapshot = provenance['SelectedSnapshot']
    equal_fields(snapshot, Verified=True, OverlayControlExcluded=True, ArchiveMemberPrefix='xmlconf/')
    catalogs = {}
    for member, length, sha in (
        ('xmlconf/eduni/xml-1.1/xml11.xml', 13748, 'b37e310e974b07b0084215932dfe591b969035da84787af122a9877a85923d96'),
        ('xmlconf/eduni/namespaces/1.1/rmt-ns11.xml', 1405, 'db8718f72429caf857485107ef08d7d7176ae776e7c9852b1c7ded52d7512827'),
    ):
        data = archive.read(member)
        require(len(data) == length and digest(data) == sha, 'Independent catalog pin')
        catalogs.update((test.attrib['ID'], test.attrib) for test in ET.fromstring(data).iter('TEST'))
    source = {}
    members = snapshot['Members']
    require(len(members) == snapshot['Files'] and len({m['Member'] for m in members}) == len(members), 'Snapshot file count')
    require(sum(m['Bytes'] for m in members) == snapshot['Bytes'], 'Snapshot byte total')
    for member in members:
        data = archive.read(member['Member'])
        require(len(data) == member['Bytes'] and digest(data) == member['Sha256'], 'Snapshot pin mismatch')
        source[digest(data)] = data
    require([r['Profile']['Id'] for r in report['Rows']] == PROFILES, 'Profile set/order')
    executed = set()
    reference = None
    for matrix in report['Rows']:
        profile = matrix['Profile']['Id']
        equal_fields(matrix['Profile'], HistoricalBinarySupport='unverified', CompleteConformance='unverified')
        if profile in TARGETS:
            equal_fields(matrix['Profile'], Status='experimental', Availability='experimental-bounded-subset',
                         ExecutionPolicy='explicit-selection-bounded-xml11-subset',
                         ProcessingCombination='XML11-ed2/NS11-ed2')
        elif profile in ('XML11-ed1', 'NS11-ed1'):
            equal_fields(matrix['Profile'], Status='unsupported', Availability='unsupported-deferred',
                         ExecutionPolicy='inventory-only', ProcessingCombination=None)
        rows = matrix['Results']
        require(len(rows) == matrix['Total'] == report['Baseline']['ActualCases'] == 2585, 'Case census')
        require([r['Ordinal'] for r in rows] == list(range(1, len(rows) + 1)), 'Case ordinals')
        require(len({r['Id'] for r in rows}) == len(rows), 'Duplicate case IDs')
        identities = [(r['Id'], r['Attributes']) for r in rows]
        if reference is None:
            reference = identities
        require(identities == reference, 'Cross-profile case identity drift')
        require(dict(Counter(r['Status'] for r in rows)) == matrix['Counts'], 'Status count mismatch')
        require(not any(r['Status'] in ('fail', 'harness-error') for r in rows), 'Report contains failed cases')
        by_id = {r['Id']: r for r in rows}
        for row in rows:
            if execution(row, profile, source):
                executed.add(row['Ordinal'])
        for identity, length, sha, kind in PINS:
            ns = 'ns11' in identity
            directory = 'eduni/namespaces/1.1/' if ns else 'eduni/xml-1.1/'
            member = 'xmlconf/' + directory + identity[-3:] + '.xml'
            data = archive.read(member)
            require(len(data) == length and digest(data) == sha and declaration(data), f'{identity}: independent input pin')
            row = by_id[identity]
            attrs = row['Attributes']
            require(all(attrs.get(k) == v for k, v in catalogs[identity].items()), f'{identity}: original catalog attributes')
            require(attrs['TYPE'] == kind and attrs['VERSION'] == '1.1'
                    and attrs['RECOMMENDATION'] == ('NS1.1' if ns else 'XML1.1')
                    and 'EDITION' not in attrs and attrs['URI'] == identity[-3:] + '.xml', f'{identity}: catalog identity')
            matching = profile.startswith('NS11' if ns else 'XML11')
            pinned_result(row, profile, sha, matching, source)
        for production, filename, length, sha in TOKENIZED_NAME_PINS:
            # Preserve the original catalog's P047 typo; the source directory is P07.
            identity = 'ibm-1-1-valid-' + ('P047' if production == 'P07' else production) + '-' + filename
            data = archive.read('xmlconf/ibm/xml-1.1/valid/' + production + '/' + filename)
            require(len(data) == length and digest(data) == sha and declaration(data),
                    identity + ': independent tokenized-name input pin')
            original = ET.fromstring(data)
            if production == 'P05':
                require(original.tag == 'LegalName' and not original.attrib and len(original) == 0,
                        'IBM P05 apparent assignments must remain text, not attribute events')
                require('attr0=":" attr00=":"' in original.text and
                        'attr47="nullnullnull\u2040"' in original.text, 'IBM P05 text oracle')
            else:
                values = [':', '\u00c0', '\u00c1', '\u02fe', '\u00c0', '\u00c1', '\u02fe', '\u02ff',
                          '\u0370', '\u0371', '\u037c', '\u037d', '\u037f', '\u0380', '\u1ffe', '\u1fff',
                          '\u200c', '\u200d', '\u2070', '\u2071', '\u218e', '\u218f', '\u2c00', '\u2c01',
                          '\u2fee', '\u2fef', '\u3001', '\u3002', '\ud7fe', '\ud7ff', '\uf900', '\uf901',
                          '_', '.', '0', '\u00b7', '\u00c0', '\u037c']
                require(original.tag == 'NMtokenName' and original.attrib ==
                        {'thistoken' + str(i): value for i, value in enumerate(values)},
                        'IBM P07 independent original attribute values')
            row = by_id[identity]
            equal_fields(row['Attributes'], TYPE='valid', VERSION='1.1', RECOMMENDATION='XML1.1')
            if profile == 'XML11-ed2':
                simple_attribute_result(row, sha, simple_attributes, source)
            else:
                pinned_result(row, profile, None, profile == 'XML11-ed1', source)
        for identity in ('rmt-031', 'rmt-033'):
            row = by_id[identity]
            require(all(row['Attributes'].get(k) == v for k, v in catalogs[identity].items()),
                    f'{identity}: original catalog attributes')
            if profile == 'XML11-ed2':
                data = archive.read('xmlconf/eduni/xml-1.1/' + identity[-3:] + '.xml')
                sha = digest(data)
                require(sha in source, f'{identity}: missing authenticated snapshot input')
                simple_attribute_result(row, sha, simple_attributes, source)
            else:
                pinned_result(row, profile, None, profile == 'XML11-ed1', source)
        for suffix, length, sha in CONTENT_MODEL_PINS:
            identity = 'rmt-' + suffix
            data = archive.read('xmlconf/eduni/xml-1.1/' + suffix + '.xml')
            require(len(data) == length and digest(data) == sha and declaration(data),
                    identity + ': independent content-model pin')
            row = by_id[identity]
            require(all(row['Attributes'].get(k) == v for k, v in catalogs[identity].items()),
                    identity + ': original catalog attributes')
            if profile == 'XML11-ed2':
                require(sha in source, identity + ': missing authenticated input')
                simple_attribute_result(row, sha, content_models, source)
            else:
                pinned_result(row, profile, None, profile == 'XML11-ed1', source)
        # rmt-054 remains inventory-only/outside-family in all old profiles.
        if profile != 'XML11-ed2':
            pinned_result(by_id['rmt-054'], profile, None, profile == 'XML11-ed1', source)
        if profile == 'XML11-ed2':
            output = archive.read('xmlconf/eduni/xml-1.1/out/054.xml')
            require(len(output) == 37 and digest(output) ==
                    '5d710d2abb208abdbdbfc46a7f38c8f6792701fc208cbefcdd9a81b29d4ce0fd'
                    and output == b'<?xml version="1.1"?><foo>&#12;</foo>', 'rmt-054: output pin')
            for suffix, length, sha, selection in SUBSET_MISC_PINS:
                identity = 'ibm-1-1-valid-P02-ibm02v' + suffix + '.xml'
                data = archive.read('xmlconf/ibm/xml-1.1/valid/P02/ibm02v' + suffix + '.xml')
                require(len(data) == length and digest(data) == sha and declaration(data),
                        identity + ': independent subset-misc input pin')
                if suffix == '03':
                    require(b'&data;' not in data and b'<root/>' in data,
                            'IBM v03 is unused declaration admission, not inclusion')
                simple_attribute_result(by_id[identity], sha,
                        subset_misc_enabled(selection, content_models, text_entities), source)
            for suffix, length, sha, kind, selection in TEXT_ENTITY_PINS:
                identity = 'rmt-' + suffix
                data = archive.read('xmlconf/eduni/xml-1.1/' + suffix + '.xml')
                require(len(data) == length and digest(data) == sha and declaration(data),
                        identity + ': independent text-entity input pin')
                row = by_id[identity]
                require(all(row['Attributes'].get(k) == v for k, v in catalogs[identity].items()),
                        identity + ': original catalog attributes')
                enabled = text_entities and (simple_attributes if selection == 'attributes' else
                                            content_models if selection == 'models' else True)
                text_entity_result(row, sha, kind, enabled, source)
            for suffix in ('046', '048'):
                row = by_id['rmt-' + suffix]
                data = archive.read('xmlconf/eduni/xml-1.1/' + suffix + '.xml')
                require(not declaration(data), 'Physical XML 1.0 control drift')
                equal_fields(row, Status='policy-excluded', InputSha256=digest(data))
        if profile in ('XML11-ed1', 'XML11-ed2'):
            equal_fields(by_id['rmt-001'], Status='policy-excluded', InputSha256=None)
            equal_fields(by_id['rmt-008'], Status='optional', InputSha256=None)
    require(report['Executions'] == len(executed), 'Execution count mismatch')
    return len(executed)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--report', type=Path)
    parser.add_argument('--zip', type=Path)
    parser.add_argument('--self-test', action='store_true')
    parser.add_argument('--simple-attributes', action='store_true',
                        help='Require the explicit XML 1.1 simple-attribute refinement policy')
    parser.add_argument('--content-models', action='store_true',
                        help='Require the independent grouped/mixed XML 1.1 content-model refinement')
    parser.add_argument('--text-entities', action='store_true',
                        help='Require safe internal text entities; attributes/models remain independent')
    args = parser.parse_args()
    require(sys.flags.isolated, 'Run with python3 -I')
    if args.self_test:
        require(declaration(b'<?xml version="1.1"?><r/>'), 'Declaration control')
        for data in (b'<r/>', b'<?xml version="1.0"?><r/>', b'<?xml version="1.1"'):
            require(not declaration(data), 'Declaration rejection control')
        row = dict(Status='pass', Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', EDITION='2', TYPE='not-wf'), InputSha256='test', Reason='CandidateXmlReader; original bytes; encoding=utf-8; UnsupportedDtdProfile: rejected')
        for profile, data in [('XML10-ed5', b'<?xml version="1.1"?>'), ('XML11-ed2', b'<r/>'), ('XML11-ed2', b'<?xml version="1.1"?>')]:
            try:
                execution(row, profile, {'test': data})
            except ValueError:
                continue
            raise ValueError('False-pass mutation survived')
        # A good observation with omitted EDITION must pass; inventory-only must not.
        data = b'<?xml version="1.1"?><r/>'
        sha = digest(data)
        for identity, _, _, kind in PINS:
            ns = 'ns11' in identity
            profile = 'NS11-ed2' if ns else 'XML11-ed2'
            reason = ('Document consumed to EOF; syntax-only acceptance.' if kind in ('valid', 'invalid')
                      else 'MalformedDocument: controlled syntax rejection')
            good = dict(Status='pass', CoverageStatus='applicable', InputSha256=sha,
                        Attributes=dict(RECOMMENDATION='NS1.1' if ns else 'XML1.1', VERSION='1.1', TYPE=kind),
                        Reason='CandidateXmlReader; original bytes; encoding=utf-8; ' + reason)
            pinned_result(good, profile, sha, True, {sha: data})
            pinned_result(dict(good, Status='not-evaluated', InputSha256=None),
                          profile.replace('ed2', 'ed1'), sha, True, {sha: data})
            mutations = [dict(good, Status='not-evaluated', InputSha256=None),
                         dict(good, InputSha256=None), dict(good, InputSha256='wrong'),
                         dict(good, Reason='CandidateXmlReader; original bytes; encoding=utf-8; UnsupportedXml11Profile: rejected'),
                         dict(good, Reason='CandidateXmlReader; original bytes; encoding=utf-8; No complete validated declaration'),
                         dict(good, Reason='CandidateXmlReader; original bytes; encoding=utf-8; EOF reached with unresolved entity references; no normative syntax verdict.'),
                         dict(good, Reason='CandidateXmlReader; original bytes; encoding=utf-8; Unresolved entity reference; no normative syntax verdict. ; MalformedDocument: rejected')]
            for bad in mutations:
                try:
                    pinned_result(bad, profile, sha, True, {sha: data})
                except ValueError:
                    continue
                raise ValueError('Pinned false-pass mutation survived: ' + identity)
        # Source-level enum migrations exercise report strings, never new XML payloads.
        negative = dict(Status='pass', CoverageStatus='applicable', InputSha256=sha,
                        Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', TYPE='not-wf'))
        prefix = 'CandidateXmlReader; original bytes; encoding=utf-8; '
        for reason in (
                'Namespace-aware entity or notation declaration NCName constraint: ColonInDtdDeclarationName: observed',
                'Namespace-aware PI target NCName constraint ([4], §7): ColonInProcessingInstructionTarget: observed',
                'Parsed Entity WFC (§4.1, #textent): UnparsedEntityReference: observed',
                'No External Entity References WFC (§3.1, NoExternalRefs): ExternalParsedEntityInAttributeValue: observed'):
            require(execution(dict(negative, Reason=prefix + reason), 'XML11-ed2', {sha: data}),
                    'Precise constraint observation rejected')
        for code in ('ColonInDtdDeclarationName', 'InvalidXmlSpace', 'SystemIdentifierFragment',
                     'UnparsedEntityInEntityValue', 'MissingPriorParameterEntityBinding'):
            try:
                execution(dict(negative, Reason=prefix + code + ': observed'), 'XML11-ed2', {sha: data})
            except ValueError:
                continue
            raise ValueError('Unqualified/policy enum counted as syntax pass: ' + code)
        for enabled in (False, True):
            good = dict(Status='pass' if enabled else 'policy-excluded', CoverageStatus='applicable',
                        InputSha256=sha, Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', TYPE='valid'),
                        Reason='CandidateXmlReader; original bytes; encoding=utf-8; Document consumed to EOF; syntax-only acceptance.')
            simple_attribute_result(good, sha, enabled, {sha: data})
            for bad in (dict(good, Status='policy-excluded' if enabled else 'pass'),
                        dict(good, InputSha256=None)):
                try:
                    simple_attribute_result(bad, sha, enabled, {sha: data})
                except ValueError:
                    continue
                raise ValueError('Simple-attribute outcome mutation survived')
        for suffix, length, pinned_sha in CONTENT_MODEL_PINS:
            for enabled in (False, True):
                good = dict(Status='pass' if enabled else 'policy-excluded', CoverageStatus='applicable',
                            InputSha256=pinned_sha,
                            Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', TYPE='valid'),
                            Reason='CandidateXmlReader; original bytes; encoding=utf-8; Document consumed to EOF; syntax-only acceptance.')
                simple_attribute_result(good, pinned_sha, enabled, {pinned_sha: data})
                for bad in (dict(good, Status='policy-excluded' if enabled else 'pass'),
                            dict(good, InputSha256=None), dict(good, InputSha256='wrong')):
                    try:
                        simple_attribute_result(bad, pinned_sha, enabled, {pinned_sha: data})
                    except ValueError:
                        continue
                    raise ValueError('Content-model fixed outcome/hash mutation survived: ' + suffix)
        text_entity_policy({}, False)
        text_entity_policy(dict(Xml11TextEntities=True, TextEntityReplacementCharacterLimit=1024), True)
        for policy, enabled in ((dict(Xml11TextEntities=True), True),
                                (dict(Xml11TextEntities=True, TextEntityReplacementCharacterLimit=1025), True),
                                (dict(Xml11TextEntities=False, TextEntityReplacementCharacterLimit=1024), True),
                                (dict(Xml11TextEntities=True), False),
                                (dict(TextEntityReplacementCharacterLimit=1024), False)):
            try:
                text_entity_policy(policy, enabled)
            except (ValueError, KeyError):
                continue
            raise ValueError('Text-entity policy mutation survived')
        for attributes in (False, True):
            for models in (False, True):
                require(dtd_axis(attributes, models, True) ==
                        dtd_axis(attributes, models, False) + '+bounded-internal-general-text-entities', 'Dtd axis')
                for entities in (False, True):
                    tokenized_policy({'Xml11TokenizedNames': True} if attributes else {}, attributes)
                    for bad_policy in ({}, {'Xml11TokenizedNames': False}, {'Xml11TokenizedNames': 1}):
                        try:
                            tokenized_policy(bad_policy if attributes else {'Xml11TokenizedNames': True}, attributes)
                        except (ValueError, KeyError):
                            continue
                        raise ValueError('Tokenized-name marker mutation survived')
                    for _, filename, _, pinned_sha in TOKENIZED_NAME_PINS:
                        good = dict(Status='pass' if attributes else 'policy-excluded', CoverageStatus='applicable',
                                    InputSha256=pinned_sha,
                                    Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', TYPE='valid'),
                                    Reason='CandidateXmlReader; original bytes; encoding=utf-8; Document consumed to EOF; syntax-only acceptance.')
                        simple_attribute_result(good, pinned_sha, attributes, {pinned_sha: data})
                        for bad in (dict(good, Status='policy-excluded' if attributes else 'pass'),
                                    dict(good, InputSha256=None), dict(good, InputSha256='wrong')):
                            try:
                                simple_attribute_result(bad, pinned_sha, attributes, {pinned_sha: data})
                            except ValueError:
                                continue
                            raise ValueError('Tokenized-name outcome/hash mutation survived: ' + filename)
                    for suffix, _, pinned_sha, selection in SUBSET_MISC_PINS:
                        enabled = subset_misc_enabled(selection, models, entities)
                        require(enabled == (suffix == '01' or (entities and (suffix == '03' or models))),
                                'Subset-misc independent selection')
                        good = dict(Status='pass' if enabled else 'policy-excluded', CoverageStatus='applicable',
                                    InputSha256=pinned_sha,
                                    Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', TYPE='valid'),
                                    Reason='CandidateXmlReader; original bytes; encoding=utf-8; Document consumed to EOF; syntax-only acceptance.')
                        simple_attribute_result(good, pinned_sha, enabled, {pinned_sha: data})
                        for bad in (dict(good, Status='policy-excluded' if enabled else 'pass'),
                                    dict(good, InputSha256=None), dict(good, InputSha256='wrong')):
                            try:
                                simple_attribute_result(bad, pinned_sha, enabled, {pinned_sha: data})
                            except ValueError:
                                continue
                            raise ValueError('Subset-misc outcome/hash mutation survived: ' + suffix)
                    for suffix, _, pinned_sha, kind, selection in TEXT_ENTITY_PINS:
                        enabled = entities and (attributes if selection == 'attributes' else
                                                models if selection == 'models' else True)
                        good = dict(Status='pass' if enabled else 'policy-excluded', CoverageStatus='applicable',
                                    InputSha256=pinned_sha,
                                    Attributes=dict(RECOMMENDATION='XML1.1', VERSION='1.1', TYPE=kind),
                                    Reason='CandidateXmlReader; original bytes; encoding=iso-8859-1; Document consumed to EOF; syntax-only acceptance.')
                        text_entity_result(good, pinned_sha, kind, enabled, {pinned_sha: data})
                        for bad in (dict(good, Status='policy-excluded' if enabled else 'pass'),
                                    dict(good, InputSha256='wrong'),
                                    dict(good, Attributes=dict(good['Attributes'], TYPE='not-wf'))):
                            try:
                                text_entity_result(bad, pinned_sha, kind, enabled, {pinned_sha: data})
                            except ValueError:
                                continue
                            raise ValueError('Text-entity eligibility/type/hash mutation survived: ' + suffix)
        print('PASS: tokenized-name outcomes/hash/marker mutations across all 8 flag combinations; subset-misc outcomes/hash mutations across all 8 flag combinations; text-entity independent selection/type/hash controls; declaration, 16 pinned execution/false-pass controls, simple-attribute and content-model fixed outcome/hash controls (synthetic; not a corpus run)')
        return
    require(args.report is not None and args.zip is not None, '--report and --zip required')
    require(args.report.stat().st_size <= 128 * 1024 * 1024, 'Oversized report')
    require(args.zip.stat().st_size == 1574648, 'Archive length mismatch')
    data = args.zip.read_bytes()
    require(digest(data) == ARCHIVE_HASH, 'Archive SHA-256 mismatch')
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        require(len(archive.namelist()) == len(set(archive.namelist())), 'Duplicate ZIP members')
        count = verify(json.loads(args.report.read_bytes()), archive, args.simple_attributes, args.content_models, args.text_entities)
    print(f'PASS: saved XML11 matrix; {len(PINS)} independent original pins; {count} unique executions; not certification')


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, UnicodeError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        sys.exit(1)
