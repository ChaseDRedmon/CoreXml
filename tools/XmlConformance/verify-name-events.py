#!/usr/bin/env python3
"""Verify a finite name-event projection report against immutable original inputs."""
import argparse
import base64
import binascii
import collections
import hashlib
import json
from pathlib import Path
import re
import sys
import zipfile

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


def bind_report(path, archive, rows):
    report = json.loads(snapshot(path, 32 * 1024 * 1024))
    require(report['Schema'] == 'name-event-roundtrip-v1', 'report schema: require NameEventRoundtrip Results with SourceEvents, OutputEvents and ObservedLocations')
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
                require(actual[field] == expected, label + ': ' + field + ' differs from independent literal PI/data/element projection; require complete ordered events including native controls')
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
