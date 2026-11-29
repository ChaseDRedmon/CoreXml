#!/usr/bin/env python3
"""Offline root-only namespace-copy oracle (no SDK invocation).

python3 tools/XmlConformance/verify-namespace-copy.py REPORT --archive ZIP --corpus DIR
Checks the assigned producer route contract; does not invoke or authenticate a producer.
"""
import argparse
import importlib.util
import base64
import hashlib
import json
from pathlib import Path
import sys
import xml.parsers.expat as expat
import zipfile

# Load only the trusted repository helper, including under Python -I -S -B.
_routing_spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).resolve().with_name('reader-routing.py'))
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

ROUTES = ('stream', 'nonseekable-short-read', 'text-reader-strict-utf8')
REPORT_LIMIT = 20 * 1024 * 1024
ARCHIVE_HASH = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
PINS = dict(zip(('020', '021', '022', '024', '027'), (
    '4e2a874b1f498459612513f9f2df2786d5cd1965b39ee255fd744e3b1558ef06',
    '2640a64e246c774fbeebb4988cb73614e2585096b08c88c2687ac73ec7c1254e',
    'eb1608f45edbe1e891d56ef8d5ed295024003fe58da43cdb3f6c98df4e93b003',
    'b132e36f940d41123d5588acde29ab7c0bb4a733a0941f71b6527eec3b207cfe',
    '37201b398a41bef883c8f058b924a71b0c885f8648d8f78703d97acd78d85ca4'), strict=True))

PINS.update({
    '040': '051d767fc95489601c86cb04589070859a2c55a157b88f02518597d9787a1eb5',
    '028': '7ab821f1f5505bb4b177ce3185b4eadb54255f8ca66a0bbba3869c4eaeb42814',
    '034': 'f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719',
    '047': '9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119',
    '048': '6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986',
})
CATALOG_HASH = 'c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e'
DOCTYPES = {'ht-ns10-047': 'xml:foo', 'ht-ns10-048': 'x'}


def identity(number):
    return ('ht-ns10-' if number in ('047', '048') else 'rmt-ns10-') + number


def require(ok, message):
    if not ok:
        raise ValueError(message)


def same(left, right):
    return json.dumps(left, sort_keys=True) == json.dumps(right, sort_keys=True)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'duplicate JSON key: ' + key)
        result[key] = value
    return result


def relative(number):
    return f'eduni/namespaces/1.0/{number}.xml'


def read_report(path):
    # Bound the read itself: stat-only checks race file growth and miss streams.
    with path.open('rb') as stream:
        raw = stream.read(REPORT_LIMIT + 1)
    require(len(raw) <= REPORT_LIMIT, 'report size limit')
    return json.loads(raw.decode('utf-8', errors='strict'), object_pairs_hook=unique)


def originals(archive, corpus):
    require(hashlib.sha256(archive.read_bytes()).hexdigest() == ARCHIVE_HASH, 'archive hash')
    result = {}
    with zipfile.ZipFile(archive) as z:
        require(len(z.namelist()) == len(set(z.namelist())), 'duplicate archive members')
        for number, digest in PINS.items():
            raw = z.read('xmlconf/' + relative(number))
            require(hashlib.sha256(raw).hexdigest() == digest, number + ': archive input hash')
            require((corpus / relative(number)).read_bytes() == raw, number + ': original drift')
            result[identity(number)] = raw
    return result


def root_events(raw, output=False, document_type=None, named=False):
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
    doctypes = []
    observations = []

    def observe(kind, expanded, name, value, depth, scope):
        observations.append(dict(Kind=kind, Name=name, LocalName=expanded[1], Prefix=expanded[0],
            Namespace=expanded[2], Value=value, Depth=depth, DefaultBinding=scope.get('', ''),
            ABinding=scope.get('a'), XmlBinding='http://www.w3.org/XML/1998/namespace',
            XmlnsBinding='http://www.w3.org/2000/xmlns/'))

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
        observe('element', expanded, name, '', len(stack), scope)
        for key, value in attrs.items():
            if key == 'xmlns':
                attr = ('', 'xmlns', 'http://www.w3.org/2000/xmlns/')
            elif key.startswith('xmlns:'):
                attr = ('xmlns', key[6:], 'http://www.w3.org/2000/xmlns/')
            else:
                attr = resolve(key, scope, True)
            observe('attribute', attr, key, value, len(stack) + 1, scope)
        stack.append((scope, expanded))

    def end(name):
        scope, expanded = stack.pop()
        require(resolve(name, scope) == expanded, 'end name')
        events.append(('end', expanded))
        observe('end', expanded, name, '', len(stack), scope)

    def text(value):
        if stack:
            scope = stack[-1][0]
            if observations and observations[-1]['Kind'] == 'text':
                observations[-1]['Value'] += value
            else:
                observe('text', ('', '', ''), '', value, len(stack), scope)
            if events and events[-1][0] == 'text':
                events[-1] = ('text', events[-1][1] + value)
            else:
                events.append(('text', value))
        elif output:
            require(not value, 'outside-root text/whitespace')

    def misc(*args):
        require(not output, 'output comment/PI/declaration/DTD')

    def dtd(name, system_id, public_id, has_internal_subset):
        require(not output and document_type is not None and not doctypes and roots == 0 and
                name == document_type and system_id is None and public_id is None and has_internal_subset,
                'DTD not in finite cohort or external identifier')
        doctypes.append(name)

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
    require(doctypes == ([] if document_type is None else [document_type]), 'source DocumentType identity')
    # Expat does not expose document-level whitespace through CharacterDataHandler.
    if output:
        decoded = raw.decode('utf-8', errors='strict')
        require(decoded.startswith('<') and not decoded.startswith(('<?', '<!')) and decoded.endswith('>'), 'root-only UTF-8 output')
    return observations if named else events


def decode_wire(encoded, label):
    require(isinstance(encoded, str) and len(encoded) <= 1400000, label + ': base64 size/type')
    wire = base64.b64decode(encoded, validate=True)
    require(base64.b64encode(wire).decode('ascii') == encoded, label + ': canonical base64')
    return wire


def verify_tokens(actual, expected, length, label):
    kinds = dict(element='StartElement', end='EndElement', text='Text', attribute='Attribute')
    tokens = [dict(Kind='NamespaceDeclaration' if e['Kind'] == 'attribute' and
                   e['Namespace'] == 'http://www.w3.org/2000/xmlns/' else kinds[e['Kind']],
                   Name=e['Name'], Value=e['Value'], NamespaceUri=e['Namespace'],
                   HasExpandedName=None if e['Kind'] == 'text' else True) for e in expected]
    require(actual['Matched'] is True and actual['EOF'] is True and
            same(actual['Tokens'], tokens) and actual['HasUtf8Preamble'] is False,
            label + ': independent token sequence/expanded names/terminal null')
    for key in ('BytesProcessed', 'CompletedReadBytes'):
        require(type(actual[key]) is int and actual[key] == length <= 4096, label + ': token ' + key)


def public_shape(report, stream_output, sync_token_reread):
    """The opt-in profile has one exact shape; historical fixtures retain their rules."""
    def fields(value, names):
        require(isinstance(value, dict) and set(value) == set(names.split()), 'public profile fields: ' + names)

    fields(report, 'Mode Schema Profile CatalogSha256 Projection Limitations Results' +
           (' RoutingContract ReaderBackend EngineIdentity' if 'RoutingContract' in report else ''))
    require(report['Profile'] == 'public-default-reader', 'public reader profile identity')
    for row in report['Results']:
        fields(row, 'Id InputSha256 Routes')
        for route in row['Routes']:
            fields(route, 'Route OutputBase64 Matched Detail SourceEvents OutputEvents' +
                   (' StreamOutput' if stream_output else ''))
            if stream_output:
                stream = route['StreamOutput']
                fields(stream, 'OutputBase64 Matched Detail OutputEvents BytesWritten CompletedWriteBytes DestinationLength TokenReread' +
                       (' SyncTokenReread' if sync_token_reread else ''))
                for key in ('TokenReread', 'SyncTokenReread') if sync_token_reread else ('TokenReread',):
                    fields(stream[key], 'Matched Detail EOF Tokens BytesProcessed CompletedReadBytes HasUtf8Preamble')


def verify(report, sources, stream_output=False, sync_token_reread=False, public_reader=False):
    current = routing.backend(report, historical=not public_reader)
    require(current or 'EngineIdentity' not in report, 'engine identity without routing contract')
    require(not sync_token_reread or stream_output, 'sync token reread requires stream output')
    schema = 'namespace-copy-public-v1' if public_reader else 'namespace-copy-v1'
    require(report['Mode'] == 'namespace-copy' and report['Schema'] == schema and
            report['CatalogSha256'] == CATALOG_HASH, 'Mode/schema/catalog')
    if public_reader:
        public_shape(report, stream_output, sync_token_reread)
    else:
        require('Profile' not in report, 'historical schema must not claim a public profile')
    rows = report['Results']
    require([r['Id'] for r in rows] == list(sources), 'result IDs/count/order')
    for row in rows:
        key = row['Id']
        require(row['InputSha256'] == hashlib.sha256(sources[key]).hexdigest(), key + ': input digest')
        actual = row['Routes']
        require([r['Route'] for r in actual] == list(ROUTES), key + ': routes')
        expected = root_events(sources[key], document_type=DOCTYPES.get(key))
        named = root_events(sources[key], document_type=DOCTYPES.get(key), named=True)
        for route in actual:
            label = key + '/' + route['Route']
            wire = decode_wire(route['OutputBase64'], label)
            require(root_events(wire, output=True) == expected, label + ': root semantics')
            require(route['Matched'] is True, label + ': Matched')
            require(same(route['SourceEvents'], named) and same(route['OutputEvents'], named) and
                    root_events(wire, output=True, named=True) == named, label + ': exact named events/scopes')
            require(('StreamOutput' in route) == stream_output, label + ': requested stream record/legacy omission')
            if stream_output:
                stream = route['StreamOutput']
                streamed = decode_wire(stream['OutputBase64'], label + '/stream')
                require(stream['Matched'] is True and same(stream['OutputEvents'], named) and
                        root_events(streamed, output=True, named=True) == named,
                        label + ': independent stream output')
                for field in ('BytesWritten', 'CompletedWriteBytes', 'DestinationLength'):
                    require(type(stream[field]) is int and stream[field] == len(streamed) <= 4096,
                            label + ': stream ' + field)
                verify_tokens(stream['TokenReread'], named, len(streamed), label)
                require(('SyncTokenReread' in stream) == sync_token_reread, label + ': requested sync record/omission')
                if sync_token_reread:
                    verify_tokens(stream['SyncTokenReread'], named, len(streamed), label + '/sync')


def main():
    p = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    p.add_argument('report', type=Path)
    p.add_argument('--archive', type=Path, required=True)
    p.add_argument('--corpus', type=Path, required=True)
    p.add_argument('--public-reader', action='store_true')
    p.add_argument('--stream-output', action='store_true')
    p.add_argument('--sync-token-reread', action='store_true')
    args = p.parse_args()
    flags = sys.argv[1:]
    if (flags.count('--public-reader') > 1 or flags.count('--stream-output') > 1 or
            flags.count('--sync-token-reread') > 1 or
            args.public_reader and args.stream_output and
            flags.index('--public-reader') > flags.index('--stream-output') or
            args.sync_token_reread and (not args.stream_output or
            flags.index('--sync-token-reread') < flags.index('--stream-output'))):
        p.error('expected [--public-reader] [--stream-output [--sync-token-reread]], once and in order')
    report = read_report(args.report)
    verify(report, originals(args.archive, args.corpus), args.stream_output, args.sync_token_reread, args.public_reader)
    print('PASS: ten authenticated inputs; three independent root-output checks each')


if __name__ == '__main__':
    try:
        main()
    except (ValueError, KeyError, TypeError, OSError, expat.ExpatError) as error:
        print('FAIL:', error, file=sys.stderr)
        sys.exit(1)
