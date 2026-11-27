#!/usr/bin/env python3
"""Offline root-only namespace-copy oracle (no SDK invocation).

python3 tools/XmlConformance/verify-namespace-copy.py REPORT --archive ZIP --corpus DIR
Checks the assigned producer route contract; does not invoke or authenticate a producer.
"""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import sys
import xml.parsers.expat as expat
import zipfile

ROUTES = ('stream', 'nonseekable-short-read', 'text-reader-strict-utf8')
REPORT_LIMIT = 20 * 1024 * 1024
ARCHIVE_HASH = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
PINS = dict(zip(('020', '021', '022', '024', '027'), (
    '4e2a874b1f498459612513f9f2df2786d5cd1965b39ee255fd744e3b1558ef06',
    '2640a64e246c774fbeebb4988cb73614e2585096b08c88c2687ac73ec7c1254e',
    'eb1608f45edbe1e891d56ef8d5ed295024003fe58da43cdb3f6c98df4e93b003',
    'b132e36f940d41123d5588acde29ab7c0bb4a733a0941f71b6527eec3b207cfe',
    '37201b398a41bef883c8f058b924a71b0c885f8648d8f78703d97acd78d85ca4'), strict=True))


def require(ok, message):
    if not ok:
        raise ValueError(message)


def relative(number):
    return f'eduni/namespaces/1.0/{number}.xml'


def read_report(path):
    # Bound the read itself: stat-only checks race file growth and miss streams.
    with path.open('rb') as stream:
        raw = stream.read(REPORT_LIMIT + 1)
    require(len(raw) <= REPORT_LIMIT, 'report size limit')
    return json.loads(raw.decode('utf-8', errors='strict'))


def originals(archive, corpus):
    require(hashlib.sha256(archive.read_bytes()).hexdigest() == ARCHIVE_HASH, 'archive hash')
    result = {}
    with zipfile.ZipFile(archive) as z:
        require(len(z.namelist()) == len(set(z.namelist())), 'duplicate archive members')
        for number, digest in PINS.items():
            raw = z.read('xmlconf/' + relative(number))
            require(hashlib.sha256(raw).hexdigest() == digest, number + ': archive input hash')
            require((corpus / relative(number)).read_bytes() == raw, number + ': original drift')
            result['rmt-ns10-' + number] = raw
    return result


def root_events(raw, output=False):
    """Expat checks well-formedness; our stack resolves lexical scoped QNames.

    Preserve declaration evidence and prefixes as well as expanded names. Attribute
    order and empty/full end spelling are immaterial; XML whitespace is not stripped.
    Only source prolog/epilog is ignored. Output must contain only the root subtree.
    """
    require(len(raw) <= 1024 * 1024, 'XML size limit')
    parser = expat.ParserCreate()
    stack = []
    events = []
    roots = 0

    def resolve(name, scope, attribute=False):
        bits = name.split(':')
        require(len(bits) <= 2 and all(bits), 'invalid QName')
        if len(bits) == 2:
            require(bits[0] in scope and scope[bits[0]], 'unbound prefix')
            return (bits[0], bits[1], scope[bits[0]])
        return ('', name, '' if attribute else scope.get('', ''))

    def start(name, attrs):
        nonlocal roots
        if not stack:
            roots += 1
        scope = dict(stack[-1][0]) if stack else {'xml': 'http://www.w3.org/XML/1998/namespace'}
        declarations = {}
        for key, value in attrs.items():
            if key == 'xmlns' or key.startswith('xmlns:'):
                prefix = '' if key == 'xmlns' else key[6:]
                require(prefix != 'xmlns', 'reserved xmlns binding')
                require(value != 'http://www.w3.org/2000/xmlns/', 'reserved xmlns URI')
                require((prefix == 'xml') == (value == 'http://www.w3.org/XML/1998/namespace'), 'reserved xml binding')
                require(not prefix or value, 'NS1.0 prefix undeclaration')
                scope[prefix] = value
                declarations[prefix] = value
        expanded = resolve(name, scope)
        attributes = sorted((resolve(k, scope, True), v) for k, v in attrs.items()
                            if k != 'xmlns' and not k.startswith('xmlns:'))
        require(len({(k[2], k[1]) for k, _ in attributes}) == len(attributes), 'duplicate expanded attribute')
        events.append(('start', expanded, tuple(sorted(declarations.items())), tuple(attributes)))
        stack.append((scope, expanded))

    def end(name):
        scope, expanded = stack.pop()
        require(resolve(name, scope) == expanded, 'end name')
        events.append(('end', expanded))

    def text(value):
        if stack:
            if events and events[-1][0] == 'text':
                events[-1] = ('text', events[-1][1] + value)
            else:
                events.append(('text', value))
        elif output:
            require(not value, 'outside-root text/whitespace')

    def misc(*args):
        require(not output, 'output comment/PI/declaration/DTD')

    def dtd(*args):
        raise ValueError('DTD not in finite cohort')

    parser.StartElementHandler = start
    parser.EndElementHandler = end
    parser.CharacterDataHandler = text
    parser.CommentHandler = misc
    parser.ProcessingInstructionHandler = misc
    parser.XmlDeclHandler = misc
    parser.StartDoctypeDeclHandler = dtd
    parser.ExternalEntityRefHandler = lambda *args: 0
    # Expat validates the complete document, including trailing junk.
    parser.Parse(raw, True)
    require(roots == 1 and not stack, 'exactly one root')
    # Expat does not expose document-level whitespace through CharacterDataHandler.
    if output:
        decoded = raw.decode('utf-8', errors='strict')
        require(decoded.startswith('<') and not decoded.startswith(('<?', '<!')) and decoded.endswith('>'), 'root-only UTF-8 output')
    return events


def verify(report, sources):
    require(report['Mode'] == 'namespace-copy', 'Mode')
    rows = report['Results']
    require(len(rows) == len(sources) and {r['Id'] for r in rows} == set(sources), 'result IDs/count')
    for row in rows:
        key = row['Id']
        require(row['InputSha256'] == hashlib.sha256(sources[key]).hexdigest(), key + ': input digest')
        actual = row['Routes']
        require(len(actual) == 3 and {r['Route'] for r in actual} == set(ROUTES), key + ': routes')
        expected = root_events(sources[key])
        for route in actual:
            label = key + '/' + route['Route']
            encoded = route['OutputBase64']
            require(isinstance(encoded, str) and len(encoded) <= 1400000, label + ': base64 size/type')
            wire = base64.b64decode(encoded, validate=True)
            require(base64.b64encode(wire).decode('ascii') == encoded, label + ': canonical base64')
            require(root_events(wire, output=True) == expected, label + ': root semantics')
            require(route['Matched'] is True, label + ': Matched')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('report', type=Path)
    p.add_argument('--archive', type=Path, required=True)
    p.add_argument('--corpus', type=Path, required=True)
    args = p.parse_args()
    report = read_report(args.report)
    verify(report, originals(args.archive, args.corpus))
    print('PASS: five authenticated inputs; three independent root-output checks each')


if __name__ == '__main__':
    try:
        main()
    except (ValueError, KeyError, TypeError, OSError, expat.ExpatError) as error:
        print('FAIL:', error, file=sys.stderr)
        sys.exit(1)
