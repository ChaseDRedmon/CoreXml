#!/usr/bin/env python3
"""Offline, report-only consistency check; never executes a parser or copies inputs.

python3 -I tests/System.Text.Xml.Tests/verify-public-diagnostic-transport.py \
  --archive /absolute/original.zip --ordinary /absolute/ordinary.json \
  --capped /absolute/capped.json

Reports must come from --diagnostics --public-candidate, with the same selection;
only the capped report must request --transport-parity. Stdout retains the raw
public observations (including every cause). Exit zero means report consistency,
NOT normative acceptance, authentic execution, source/binary provenance or closure.
The historical verify-diagnostic-transport.py remains a separate normative gate.
"""
import argparse
import importlib.util
import hashlib
import io
import json
from pathlib import Path
import re
import sys
import zipfile

# Load only the trusted repository helper, including under Python -I -S -B.
_routing_spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).resolve().parents[2] / 'tools/XmlConformance/reader-routing.py')
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

ARCHIVE = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
MANIFEST = 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'
LIMIT = 67108864
ENGINE = 'public-candidate-original-byte-stream-strict-utf8-utf16'
ERROR_FIELDS = {'ExceptionType', 'HResult', 'Message', 'Line', 'Column', 'SourceUri', 'Cause'}
OBSERVATION_FIELDS = {'Engine', 'Outcome', 'PolicyReason', 'Category', 'DiagnosticBasis', 'Error'}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'duplicate JSON key: ' + key)
        result[key] = value
    return result


def read(path):
    with path.open('rb') as source:
        raw = source.read(LIMIT + 1)
    require(len(raw) <= LIMIT, 'input size limit')
    return raw


def load(path):
    raw = read(path)
    return json.loads(raw, object_pairs_hook=unique,
                      parse_constant=lambda value: require(False, 'nonfinite JSON: ' + value)), digest(raw)


def definitions():
    # Fixed, trusted repository metadata only. No C#/XML evaluation and no report-
    # supplied paths. These pins describe original sources, not observed outcomes.
    path = Path(__file__).resolve().parents[2] / 'tools/XmlConformance/DiagnosticOracle.cs'
    raw = path.read_bytes()
    text = raw.decode('utf-8')
    pattern = (r'new DiagnosticCase\(\s*"([^"]+)",\s*"([^"]+)",\s*'
               r'"([0-9a-f]{64})",\s*(\d+),\s*"([0-9a-f]{64})",\s*'
               r'"([^"]+)",\s*"([^"]+)",\s*(\d+),\s*(\d+),\s*"([^"]+)"\)')
    pins = {}
    for match in re.finditer(pattern, text):
        identity, relative, sha, length, attrs, rule, category, offset, span, rationale = match.groups()
        require(identity not in pins, 'duplicate selected definition')
        pins[identity] = dict(Id=identity, RelativePath=relative, Sha256=sha, Length=int(length),
                             AttributesSha256=attrs, Rule=rule, Category=category,
                             Offset=int(offset), SpanLength=int(span), Rationale=rationale)
    require(len(pins) == text.count('new DiagnosticCase(') and pins, 'selected definition shape drift')
    return pins, digest(raw)


def owned_contract(report):
    if 'OwnedExceptionType' not in report:
        return False
    require(report['OwnedExceptionType'] == 'System.Text.Xml.XmlProcessingException', 'owned exception marker')
    return True


def error(value, depth=0, owned=False):
    if value is None:
        return
    fields = ERROR_FIELDS | {'ParserCode'} if owned else ERROR_FIELDS
    require(depth < 32 and isinstance(value, dict) and set(value) == fields, 'public error schema/depth')
    require(isinstance(value['ExceptionType'], str) and value['ExceptionType'], 'exception type')
    require(type(value['HResult']) is int and -2147483648 <= value['HResult'] <= 2147483647, 'HResult')
    require(isinstance(value['Message'], str), 'raw message')
    for key in ('Line', 'Column'):
        require(value[key] is None or type(value[key]) is int and 0 <= value[key] <= 2147483647,
                'coordinate: ' + key)
    require((value['Line'] is None) == (value['Column'] is None), 'partial coordinates')
    require(value['SourceUri'] is None or isinstance(value['SourceUri'], str), 'source URI')
    if owned:
        code = value['ParserCode']
        private = value['ExceptionType'] == 'System.Text.Xml.Internal.Reader.ParserFailure'
        require((isinstance(code, str) and bool(code)) if private else code is None, 'private parser code')
        if private:
            require(depth > 0 and value['Line'] is not None, 'private parser cause/location')
    error(value['Cause'], depth + 1, owned)


# ObservePublic's ordered, owned diagnostic table; never infer rules from a
# private cause, a broad substring, or the oracle's expected category.
PUBLIC_RULES = (
    ("']]>' is forbidden in character data.", 'raw-cdata-close-in-character-data'),
    ('Invalid XML version.', 'invalid-version-number'),
    ("An XML version must match '1.' followed by ASCII digits.", 'invalid-version-number'),
    ('Processing-instruction targets must not contain a colon.', 'colon-in-pi-target'),
    ('DTD entity and notation declaration names must not contain a colon.', 'colon-in-dtd-declaration-name'),
    ('The xmlns prefix cannot name an element.', 'reserved-xmlns-element-prefix'),
    ("Element names must not have the reserved 'xmlns' prefix.", 'reserved-xmlns-element-prefix'),
    ('Duplicate expanded attribute name.', 'duplicate-expanded-attribute'),
    ('Duplicate expanded XML attribute name.', 'duplicate-expanded-attribute'),
    ('Generic UTF-16 requires a matching byte-order mark.', 'encoding-declaration-byte-mismatch'),
    ('XML encoding declaration contradicts the byte-order mark or signature.', 'encoding-bom-conflict'),
)


def exact_diagnostic(value, raw):
    # No runtime invocation or location parsing. This is the standard English
    # XmlException rendering; unknown/localized renderings fail closed.
    return value['Message'] == raw or (value['Line'] is not None and value['Line'] > 0 and
        value['Message'] == raw + f" Line {value['Line']}, position {value['Column']}.")


def public_policy(value):
    # Selection.PolicyReason uses the outer XmlException only, not its cause.
    policies = {
        'dtd-prohibited-policy': ('DTD processing is prohibited.',),
        'unresolved-entity-policy': ('Unexpanded XML entity references cannot be consumed as complete values.',),
        'unsupported-dtd-profile-policy': ('Unresolved references in namespace or XML context attributes are unsupported.',
                                           'Standalone entity reference origin is outside the supported profile.',
                                           'Undeclared raw entity references within parameter entities are outside the supported standalone profile.'),
        'encoding-profile-policy': ('The public byte reader supports only UTF-8 and UTF-16 encoding declarations.',
                                    'Unsupported XML byte signature/order.'),
        'resource-limit-policy': tuple('XML ' + tail for tail in (
            'document character limit exceeded.', 'expanded entity character limit exceeded.',
            'element nesting limit exceeded.', 'entity nesting limit exceeded.',
            'entity invocation identifier limit exceeded.', 'content-model nesting limit exceeded.',
            'line/column counter exceeds the supported range.')),
    }
    for policy, messages in policies.items():
        if any(exact_diagnostic(value, raw) for raw in messages):
            return policy
    for kind in ('external', 'nonempty internal'):
        prefix = f"Standalone documents with parameter entity references exclude the {kind} parameter binding '"
        message = value['Message']
        if message.startswith(prefix):
            end = message.find("'.", len(prefix))
            label = message[len(prefix):end]
            if end > len(prefix) and len(label.encode('utf-16-le')) // 2 <= 65 and not any(c in label for c in "\r\n'") and exact_diagnostic(value, message[:end + 2]):
                return 'unsupported-dtd-profile-policy'
    if 'External XML entities and DTDs are not permitted.' in value['Message']:
        return 'external-resource-policy'
    if any(raw in value['Message'] for raw in ('MaxCharactersInDocument', 'MaxCharactersFromEntities',
            'XML namespace comparison resource limit exceeded.', 'XML depth exceeds the limit of')):
        return 'resource-limit-policy'
    return None


def observation(value, owned=False):
    require(isinstance(value, dict) and set(value) == OBSERVATION_FIELDS, 'public observation schema')
    require(value['Engine'] == ENGINE, 'public byte engine (not decoded observer)')
    require(value['Outcome'] in ('accepted-to-eof', 'rejected', 'policy-excluded', 'harness-error'), 'raw outcome')
    for key in ('PolicyReason', 'Category', 'DiagnosticBasis'):
        require(value[key] is None or isinstance(value[key], str) and value[key], key)
    require((value['Category'] is None) == (value['DiagnosticBasis'] is None), 'partial rule evidence')
    require((value['Outcome'] == 'policy-excluded') == (value['PolicyReason'] is not None), 'policy/outcome')
    if value['Outcome'] == 'accepted-to-eof':
        require(all(value[k] is None for k in ('Error', 'Category', 'DiagnosticBasis')), 'EOF with error/rule')
    if value['Outcome'] in ('rejected', 'harness-error'):
        require(value['Error'] is not None, 'missing raw error')
    error(value['Error'], owned=owned)
    raw = value['Error']
    category = basis = policy = None
    if raw is None:
        require(value['Outcome'] in ('accepted-to-eof', 'policy-excluded'), 'error-free outcome')
        policy = 'unresolved-entity-policy' if value['Outcome'] == 'policy-excluded' else None
    elif raw['ExceptionType'] == ('System.Text.Xml.XmlProcessingException' if owned else 'System.Xml.XmlException'):
        # Base-less XML errors can have a null actual SourceUri; retain it as-is.
        # error() already requires paired, bounded coordinates and a null/string URI.
        require(raw['Line'] is not None, 'XML exception properties')
        if owned and raw['Cause'] is not None:
            cause = raw['Cause']
            require(cause['ExceptionType'] == 'System.Text.Xml.Internal.Reader.ParserFailure' and
                    all(raw[k] == cause[k] for k in ('Line', 'Column')), 'owned parser cause/location')
        policy = public_policy(raw)
        require(value['Outcome'] == ('policy-excluded' if policy else 'rejected'), 'XmlException outcome')
        if policy is None:
            for message, rule in PUBLIC_RULES:
                if exact_diagnostic(raw, message):
                    category, basis = rule, 'exact-owned-public-diagnostic: ' + message
                    break
    else:
        # Report strings cannot prove arbitrary exception inheritance. Admit
        # these known catch-family types only; unknown derived types fail closed.
        require(raw['ExceptionType'] in ('System.IO.IOException', 'System.ArgumentException',
                'System.ArgumentNullException', 'System.ArgumentOutOfRangeException',
                'System.NotSupportedException', 'System.InvalidOperationException',
                'System.ObjectDisposedException'), 'unverified exception catch family')
        require(raw['Line'] is None and raw['SourceUri'] is None, 'non-XML error properties')
        if raw['ExceptionType'] == 'System.NotSupportedException':
            policy = 'unsupported-operation-policy'
        require(value['Outcome'] == ('policy-excluded' if policy else 'harness-error'), 'non-XML error outcome')
    require(value['PolicyReason'] == policy, 'producer policy reason')
    require((value['Category'], value['DiagnosticBasis']) == (category, basis), 'producer rule evidence')


def same_error(left, right, wording=False, owned=False):
    if left is None or right is None:
        return left is None and right is None
    fields = ('Message',) if wording else ('ExceptionType', 'HResult', 'Line', 'Column', 'SourceUri') + (
        ('ParserCode',) if owned else ())
    return all(left[k] == right[k] for k in fields) and same_error(left['Cause'], right['Cause'], wording, owned)


def candidate(value, pin, capped, owned=False):
    require(isinstance(value, dict) and set(value) == {'Observation', 'Transports', 'Gate', 'MissingEvidence'},
            'candidate schema')
    base = value['Observation']
    observation(base, owned)
    missing = ['Fresh independent review and coordinator-authorized runtime qualification.']
    if base['Category'] is None:
        missing.append('No accessible exact rule diagnostic evidence; expected category is not observation evidence.')
    if not capped:
        missing.append('Capped public-candidate transports were not requested.')
    if base['PolicyReason'] is not None:
        missing.append('Policy exclusion, including unresolved DTD policy or unsupported encoding families (#249/#250), is not syntax credit.')
    require(value['MissingEvidence'] == missing, 'missing evidence semantics')
    gate = ('report-only-policy-excluded' if base['Outcome'] == 'policy-excluded' else
            'report-only-noncorroborating-outcome' if base['Outcome'] != 'rejected' else
            'report-only-missing-rule-evidence' if base['Category'] is None else
            'report-only-rule-corroborated' if base['Category'] == pin['Category'] else 'report-only-wrong-category')
    routes = value['Transports']
    if not capped:
        require(routes is None, 'ordinary report unexpectedly contains capped public routes')
    else:
        require(isinstance(routes, list) and len(routes) == 2, 'actual capped routes required')
        for route, cap in zip(routes, (1, 7)):
            require(set(route) == {'MaxReadSize', 'BytesDelivered', 'ReadCalls', 'Observation',
                                   'MatchesOutcomeLocation', 'MatchesWording'}, 'capped schema')
            require(type(route['MaxReadSize']) is int and route['MaxReadSize'] == cap, 'cap roster')
            delivered, calls = route['BytesDelivered'], route['ReadCalls']
            require(type(delivered) is int and 0 <= delivered <= pin['Length'] and
                    type(calls) is int and calls >= 0 and delivered <= calls * cap, 'actual transport counters')
            actual = route['Observation']
            observation(actual, owned)
            require(actual['Outcome'] != 'accepted-to-eof' or delivered == pin['Length'], 'EOF byte accounting')
            located = (base['Outcome'] == actual['Outcome'] and base['PolicyReason'] == actual['PolicyReason']
                       and same_error(base['Error'], actual['Error'], owned=owned))
            wording = same_error(base['Error'], actual['Error'], True, owned)
            require(route['MatchesOutcomeLocation'] is located and route['MatchesWording'] is wording,
                    'reported match flags disagree with raw observations')
        if any(not route['MatchesOutcomeLocation'] for route in routes):
            gate = 'report-only-transport-outcome-location-mismatch'
    require(value['Gate'] == gate, 'report-only gate semantics')


def historical(values):
    # CaseResult.Observations is always the two producer baselines. Validate only
    # transport shape/types, not historical categories, outcomes or acceptance.
    strings = {'Engine', 'Outcome', 'Category', 'ExceptionType', 'Code', 'Message', 'SourceUri'}
    integers = {'HResult', 'Line', 'Column', 'EntityId'}
    optional_strings = {'NativeResourceTextMatch', 'DiagnosticBasis', 'ImmediateInnerExceptionType'}
    optional = optional_strings | {'PublishedElements', 'IsInGeneralEntityReplacement'}
    required = strings | integers
    require(isinstance(values, list) and len(values) == 2, 'historical observations roster')
    for value, engine in zip(values, ('production-secure', 'decoded-experimental')):
        require(isinstance(value, dict) and required <= value.keys() <= required | optional,
                'historical observation schema')
        require(value['Engine'] == engine and isinstance(value['Outcome'], str), 'historical engine/outcome shape')
        for key in strings | optional_strings:
            if key in value:
                require(value[key] is None or isinstance(value[key], str), 'historical string: ' + key)
        for key in integers:
            require(value[key] is None or type(value[key]) is int, 'historical integer: ' + key)
        if 'IsInGeneralEntityReplacement' in value:
            require(type(value['IsInGeneralEntityReplacement']) is bool, 'historical entity flag')
        if 'PublishedElements' in value:
            published = value['PublishedElements']
            require(isinstance(published, dict) and set(published) ==
                    {'Count', 'LastName', 'RootNamespaceA', 'RootNamespaceB'}, 'historical published shape')
            require(type(published['Count']) is int and all(published[k] is None or isinstance(published[k], str)
                    for k in ('LastName', 'RootNamespaceA', 'RootNamespaceB')), 'historical published types')


def validate(report, pins, source, capped):
    routing.provenance(report, diagnostic=True)
    owned = owned_contract(report)
    require(report['Mode'] == 'selected-original-diagnostics-with-public-candidate', 'diagnostic mode')
    require(report['ManifestSha256'] == MANIFEST and report['ExtractedCorpusVerified'] is False, 'manifest/verification assertion')
    require(isinstance(report['Runtime'], str) and report['Runtime'], 'runtime assertion')
    require(isinstance(report['Manifest'], str) and isinstance(report['Limitations'], str), 'report metadata')
    rows = report['Results']
    require(isinstance(rows, list) and 1 <= len(rows) <= 32, 'selection size')
    overlay, overlay_sha = report['Overlay'], report['OverlaySha256']
    if overlay is None:
        require(overlay_sha is None, 'unexpected overlay hash')
    else:
        require(isinstance(overlay, dict) and set(overlay) == {'ManifestSha256', 'FromBaseUri', 'ToBaseUri', 'Reason'} and
                overlay['ManifestSha256'] == MANIFEST and overlay['FromBaseUri'] == 'eduni/namespaces/misc/' and
                overlay['ToBaseUri'] == 'eduni/misc/' and isinstance(overlay['Reason'], str) and overlay['Reason'].strip(),
                'selected path overlay')
        require(isinstance(overlay_sha, str) and re.fullmatch('[0-9a-f]{64}', overlay_sha), 'overlay hash assertion')
    ids = [row['Oracle']['Id'] for row in rows]
    require(not {'hst-lhs-007', 'hst-lhs-008'}.intersection(ids) or overlay is not None, 'explicit original path overlay required')
    require(ids == sorted(set(ids)) and set(ids) <= pins.keys(), 'selected original roster')
    for row in rows:
        pin = pins[row['Oracle']['Id']]
        require(json.dumps(row['Oracle'], sort_keys=True) == json.dumps(pin, sort_keys=True), 'selected definition drift')
        require(isinstance(row['InputPath'], str), 'input path assertion')
        historical(row['Observations'])
        attrs = row['Attributes']
        require(isinstance(attrs, dict) and all(isinstance(k, str) and isinstance(v, str) for k, v in attrs.items()), 'attributes')
        require(digest(''.join(k + '=' + attrs[k] + '\n' for k in sorted(attrs)).encode()) == pin['AttributesSha256'], 'effective attributes pin')
        require(attrs.get('ID') == pin['Id'] and row['InputSha256'] == pin['Sha256'], 'case identity/hash')
        member = 'xmlconf/' + pin['RelativePath']
        require(source.namelist().count(member) == 1, 'unique original member')
        info = source.getinfo(member)
        require(info.file_size == pin['Length'] and digest(source.read(info)) == pin['Sha256'], 'original member hash/length')
        candidate(row['PublicCandidate'], pin, capped, owned)
    return ids


def verify(ordinary, capped, archive):
    require(routing.provenance(ordinary, diagnostic=True) == routing.provenance(capped, diagnostic=True),
            'cross-report reader routing generation')
    for key in ('RoutingContract', 'HistoricalReaderProvenance'):
        require(ordinary.get(key) == capped.get(key), 'cross-report routing metadata: ' + key)
    require(owned_contract(ordinary) == owned_contract(capped), 'cross-report owned exception contract')
    pins, definition_sha = definitions()
    raw = read(archive)
    require(digest(raw) == ARCHIVE, 'archive pin')
    with zipfile.ZipFile(io.BytesIO(raw)) as source:
        require(len(source.infolist()) == 3697 and source.namelist().count('xmlconf/xmlconf.xml') == 1,
                'archive layout/manifest uniqueness')
        require(digest(source.read('xmlconf/xmlconf.xml')) == MANIFEST, 'original manifest hash')
        ids = validate(ordinary, pins, source, False)
        require(validate(capped, pins, source, True) == ids, 'cross-report selection')
    for key in ('Manifest', 'ManifestSha256', 'Overlay', 'OverlaySha256', 'Runtime', 'ExtractedCorpusVerified', 'Limitations'):
        require(ordinary[key] == capped[key], 'cross-report metadata: ' + key)
    records = []
    for left, right in zip(ordinary['Results'], capped['Results']):
        # Preserve all historical observations as opaque raw report data. This
        # checker deliberately does not apply the old normative acceptance oracle.
        require({k: v for k, v in left.items() if k not in ('PublicCandidate', 'TransportParity', 'Utf8FeedSplits', 'Utf8Sequence')} ==
                {k: v for k, v in right.items() if k not in ('PublicCandidate', 'TransportParity', 'Utf8FeedSplits', 'Utf8Sequence')},
                'cross-report original observations/identity')
        base, actual = left['PublicCandidate']['Observation'], right['PublicCandidate']['Observation']
        records.append(dict(Id=left['Oracle']['Id'], InputSha256=left['InputSha256'],
                            Ordinary=left['PublicCandidate'], Capped=right['PublicCandidate'],
                            OrdinaryBaselineRawAgreement=base == actual,
                            ObservationStatus='indeterminate' if any(o['Outcome'] == 'harness-error' for o in
                                [base, actual, *(t['Observation'] for t in right['PublicCandidate']['Transports'])]) else 'unverified'))
    return dict(SchemaVersion=1, Status='report-consistency-only', Acceptance='unverified',
                NormativeAcceptance='not-assessed-separate-gate', ExecutionAuthenticity='unverified',
                SourceBinaryProvenance='unverified', OverlayHash='report-assertion-only',
                ArchiveSha256=ARCHIVE, ManifestSha256=MANIFEST, SelectedDefinitionsSha256=definition_sha,
                Claim='Raw report observations only; equal rejection, rule labels and match flags are not normative acceptance or proof of execution.',
                Results=records)


def self_test():
    # Ordinary synthetic report metadata only; no XML inputs or parser execution.
    def rejected(action):
        try:
            action()
        except ValueError:
            return
        raise ValueError('Self-test accepted invalid owned diagnostic metadata')

    for raw_policy in ('Standalone entity reference origin is outside the supported profile.',
                       'Undeclared raw entity references within parameter entities are outside the supported standalone profile.'):
        require(public_policy(dict(Message=raw_policy + ' Line 2, position 3.', Line=2, Column=3)) ==
                'unsupported-dtd-profile-policy', 'standalone origin policy control')
        require(public_policy(dict(Message=raw_policy + ' Line 2, position 4.', Line=2, Column=3)) is None,
                'standalone origin policy requires exact coordinates')
        require(public_policy(dict(Message=raw_policy + ' extra', Line=2, Column=3)) is None,
                'standalone origin policy requires exact wording')
    require(public_policy(dict(Message="Standalone entity reference 'word' requires a declaration outside a parameter entity.", Line=1, Column=2)) is None,
            'standalone origin WFC is not a policy exclusion')
    require(not owned_contract({}), 'legacy marker control')
    require(owned_contract({'OwnedExceptionType': 'System.Text.Xml.XmlProcessingException'}), 'owned marker control')
    for wrong in (None, 'System.Xml.XmlException', 'OtherException'):
        rejected(lambda: owned_contract({'OwnedExceptionType': wrong}))
    for owned, selected in ((False, 'System.Xml.XmlException'),
                            (True, 'System.Text.Xml.XmlProcessingException')):
        raw = dict(ExceptionType=selected, HResult=-2146232000, Message='ordinary diagnostic',
                   Line=2, Column=3, SourceUri='ordinary-source', Cause=None)
        if owned:
            raw['ParserCode'] = None
        value = dict(Engine=ENGINE, Outcome='rejected', PolicyReason=None,
                     Category=None, DiagnosticBasis=None, Error=raw)
        observation(value, owned)
        wrong = dict(raw, ExceptionType='System.Xml.XmlException' if owned else
                     'System.Text.Xml.XmlProcessingException')
        rejected(lambda: observation(dict(value, Error=wrong), owned))
        caller = dict(raw, ExceptionType='System.IO.IOException', Line=None, Column=None, SourceUri=None)
        observation(dict(value, Outcome='harness-error', Error=caller), owned)
        rejected(lambda: observation(dict(value, Outcome='harness-error',
                                         Error=dict(caller, ExceptionType='OtherDerivedIOException')), owned))
        if owned:
            cause = dict(raw, ExceptionType='System.Text.Xml.Internal.Reader.ParserFailure',
                         ParserCode='OrdinaryCode', Cause=None)
            outer = dict(raw, Cause=cause)
            observation(dict(value, Error=outer), True)
            for changed in (dict(cause, Line=4), dict(cause, ParserCode=None),
                            dict(cause, ExceptionType='OtherException', ParserCode=None)):
                rejected(lambda: observation(dict(value, Error=dict(raw, Cause=changed)), True))
            rejected(lambda: observation(dict(value, Error=dict(raw, ParserCode='OrdinaryCode')), True))
            require(same_error(outer, dict(outer), owned=True), 'raw identity control')
            require(not same_error(outer, dict(outer, SourceUri='other-source'), owned=True), 'raw URI comparison')
            require(not same_error(outer, dict(outer, Message='other diagnostic'), wording=True, owned=True),
                    'display wording comparison')


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for key in ('archive', 'ordinary', 'capped'):
        parser.add_argument('--' + key, type=Path, required=True)
    args = parser.parse_args()
    ordinary, ordinary_sha = load(args.ordinary)
    capped, capped_sha = load(args.capped)
    result = verify(ordinary, capped, args.archive)
    result.update(OrdinaryReportSha256=ordinary_sha, CappedReportSha256=capped_sha)
    print(json.dumps(result, ensure_ascii=True, indent=2, allow_nan=False))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, RecursionError, zipfile.BadZipFile) as exc:
        print('FAIL: ' + str(exc), file=sys.stderr)
        sys.exit(2)
