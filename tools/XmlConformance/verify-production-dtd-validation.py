#!/usr/bin/env python3
"""Offline finite public DTD validator launcher; trusted precompiled CLI only.

Run with python3 -I. No builds, downloads, native validation or derived inputs.
A successful comparison is finite evidence, not source/binary authentication,
complete DTD support, XML certification or execution/readiness authorization.
"""
import argparse
from datetime import datetime, timezone
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import subprocess
import sys
import zipfile


def sibling(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'),
                                                Path(__file__).resolve().with_name(name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


# Independent pre-existing Python oracle metadata, never producer code/reports.
legacy = sibling('verify-dtd-validation')
index = sibling('rule-index')
routing = index.routing
ARCHIVE = legacy.ARCHIVE_HASH
LIMIT = 4194304
EVENT_LIMIT = 67108864
OVERLAY_SHA256 = 'c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f'
OVERLAY = dict(Correction=dict(
    ManifestSha256=index.MANIFEST,
    FromBaseUri='eduni/namespaces/misc/', ToBaseUri='eduni/misc/',
    Reason='The 20130923 root catalog points its misc TESTCASES at eduni/namespaces/misc/, '
           'but the eduni-misc entity and all nine inputs reside in eduni/misc/. '
           'Change only xml:base in memory.'),
    CaseIds=[f'hst-bh-{i:03d}' for i in range(1, 7)] + [f'hst-lhs-{i:03d}' for i in range(7, 10)])
IDS = [*(f'XML10-ed{i}' for i in range(1, 6)), 'XML11-ed1', 'XML11-ed2',
       'NS10-ed1', 'NS10-ed2', 'NS10-ed3', 'NS11-ed1', 'NS11-ed2']
# The historical independent validating oracle's ordered errors, not observed
# native outcomes (including its known misses). Zero means catalog-valid.
ERRORS = (0, 1, 0, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 1, 1, 3, 1, 1, 2, 1, 1, 2) + legacy.NEW_ERRORS
EXCLUDED = {'valid-ext-sa-001', 'valid-not-sa-007', 'valid-not-sa-005',
            'ibm-invalid-P32-ibm32i01.xml', 'ibm-invalid-P32-ibm32i03.xml',
            'ibm-invalid-P32-ibm32i04.xml', 'ibm-invalid-P49-ibm49i01.xml'}
VERDICT = 'Validity ReachedEndOfFile IsComplete DocumentTypeName Standalone Rule Message BaseUri LineNumber LinePosition'
EXCEPTION = 'Type Message HResult SourceUri LineNumber LinePosition ParserCode Raw Inner'
ROW = ('Ordinal Cohort Id Expected Rule Input Dependencies Classification Status Ordinary Capped '
       'TransportAgreement Qualified ExpectedAgreement DenialAgreement')


def require(ok, message):
    if not ok:
        raise ValueError(message)


def encode(value):
    return json.dumps(value, sort_keys=True, separators=(',', ':'), allow_nan=False).encode('utf-8')


def exact(actual, expected, label):
    require(encode(actual) == encode(expected), label)


def shape(value, keys, label):
    require(type(value) is dict and set(value) == set(keys.split()), label + ': fields')


def nonempty(value):
    return isinstance(value, str) and bool(value.strip())


def positive(value):
    return type(value) is int and value > 0


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def read_bounded(path, limit):
    with path.open('rb') as source:
        raw = source.read(limit + 1)
    require(len(raw) <= limit, str(path) + ': size limit')
    return raw


def unique_object(pairs):
    value = {}
    for key, item in pairs:
        require(key not in value, 'duplicate JSON key: ' + key)
        value[key] = item
    return value


def load(path, limit):
    raw = read_bounded(path, limit)
    value = json.loads(raw, object_pairs_hook=unique_object, parse_constant=reject_constant)
    require(type(value) is dict, str(path) + ': report object')
    return value, digest(raw)


def reject_constant(value):
    raise ValueError('nonfinite JSON: ' + value)


def save(path, value):
    raw = json.dumps(value, indent=2, allow_nan=False).encode('utf-8') + b'\n'
    require(len(raw) <= LIMIT, 'comparison/receipt output limit')
    with path.open('xb') as output:
        output.write(raw)


def oracle():
    groups = {}
    for identity, member, length, sha in legacy.PINS:
        groups.setdefault(identity, []).append(dict(Path=member, Length=length, Sha256=sha))
    require(len(groups) == len(ERRORS) == 32, 'independent historical oracle inventory')
    rows = []
    for (identity, pins), errors in zip(groups.items(), ERRORS):
        require(pins[0]['Path'].endswith('.xml'), 'oracle input order')
        rows.append(dict(Id=identity, Expected='invalid' if errors else 'valid',
                         Input=pins[0], Dependencies=pins[1:]))
    for identity in ('ibm-valid-P60-ibm60v02.xml', 'ibm-invalid-P60-ibm60i01.xml'):
        pin = index.CURATED_PRODUCTIONS[identity]
        rows.append(dict(Id=identity, Expected=pin['CatalogAttributes']['TYPE'],
                         Input=dict(Path=pin['Member'], Length=pin['Bytes'], Sha256=pin['Sha256']),
                         Dependencies=[]))
    pin = index.CURATED_NAMED['rmt-e3e-13']
    rows.append(dict(Id='rmt-e3e-13', Expected=pin['CatalogAttributes']['TYPE'],
                     Input=dict(Path=pin['Member'], Length=252, Sha256=pin['Sha256']), Dependencies=[]))
    require({r['Id'] for r in rows if r['Dependencies']} == EXCLUDED, 'independent exclusion inventory')
    require(sum(1 + len(r['Dependencies']) for r in rows) == 43, 'independent authentication count')
    return rows


def authenticate(path, rows):
    raw = read_bounded(path, 1574648)
    require(len(raw) == 1574648 and digest(raw) == ARCHIVE, 'pinned archive identity')
    authentication = []
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        entries = archive.infolist()
        names = {e.filename for e in entries}
        require(len(entries) == len(names) == 3697, 'pinned archive layout')
        require(sum(e.file_size for e in entries) <= 268435456, 'archive expanded limit')
        for entry in entries:
            name = entry.filename.rstrip('/')
            require(name and '\\' not in name and ':' not in name and
                    all(p not in ('', '.', '..') and not any(ord(c) < 32 for c in p)
                        for p in name.split('/')), 'archive member path')
            kind = entry.external_attr >> 16 & 0xf000
            require(kind in (0, 0x4000 if entry.is_dir() else 0x8000), 'archive member kind')
            require(not entry.is_dir() or entry.file_size == 0, 'archive directory size')
            require(not entry.is_dir() or name not in names, 'archive file/directory conflict')
            require(all(name[:i] not in names for i, c in enumerate(name) if c == '/'),
                    'archive ancestor conflict')
        for row in rows:
            for pin in [row['Input'], *row['Dependencies']]:
                require(archive.getinfo(pin['Path']).file_size == pin['Length'] <= LIMIT,
                        'archive member length: ' + pin['Path'])
                with archive.open(pin['Path']) as member:
                    data = member.read(pin['Length'] + 1)
                require(len(data) == pin['Length'] and digest(data) == pin['Sha256'],
                        'archive member hash: ' + pin['Path'])
                authentication.append(dict(Case=row['Id'], Member=pin['Path'],
                                           Bytes=pin['Length'], Sha256=pin['Sha256']))
    return authentication, raw


def exception(value, depth=0):
    require(depth < 64, 'exception nesting limit')
    shape(value, EXCEPTION, 'exception')
    require(all(isinstance(value[k], str) for k in ('Type', 'Message', 'Raw')) and
            nonempty(value['Type']) and nonempty(value['Raw']) and type(value['HResult']) is int,
            'exception scalar types')
    for key in ('SourceUri', 'ParserCode'):
        require(value[key] is None or isinstance(value[key], str), 'exception ' + key)
    for key in ('LineNumber', 'LinePosition'):
        require(value[key] is None or type(value[key]) is int, 'exception ' + key)
    result = {k: v for k, v in value.items() if k not in ('Raw', 'Inner')}
    result['Inner'] = None if value['Inner'] is None else exception(value['Inner'], depth + 1)
    return result


def observation(value):
    shape(value, 'Status Validation Exception', 'observation')
    if value['Status'] == 'threw':
        require(value['Validation'] is None, 'threw with verdict')
        return dict(Status='threw', Validation=None, Exception=exception(value['Exception']))
    require(value['Status'] == 'returned' and value['Exception'] is None, 'observation status/exception')
    v = value['Validation']
    shape(v, VERDICT, 'verdict')
    require(v['Validity'] in ('Valid', 'Invalid', 'Incomplete'), 'actual validity')
    require(type(v['ReachedEndOfFile']) is bool and type(v['IsComplete']) is bool and
            (v['Standalone'] is None or type(v['Standalone']) is bool), 'verdict booleans')
    for key in ('DocumentTypeName', 'Rule', 'Message', 'BaseUri'):
        require(v[key] is None or isinstance(v[key], str), 'verdict ' + key)
    for key in ('LineNumber', 'LinePosition'):
        require(v[key] is None or type(v[key]) is int, 'verdict ' + key)
    return value


def qualified(value, e13):
    if value['Status'] != 'returned':
        return False
    v = value['Validation']
    if not v['ReachedEndOfFile'] or not nonempty(v['DocumentTypeName']):
        return False
    located = (v['BaseUri'] == '' and positive(v['LineNumber']) and positive(v['LinePosition'])
               and nonempty(v['Rule']) and nonempty(v['Message']))
    if e13:
        return (v['Validity'] == 'Invalid' and v['IsComplete'] is False and
                v['Rule'] == 'EntityDeclared' and located and v['Standalone'] is None)
    if not v['IsComplete']:
        return False
    if v['Validity'] == 'Valid':
        return all(v[k] is None for k in ('Rule', 'Message', 'BaseUri', 'LineNumber', 'LinePosition'))
    return v['Validity'] == 'Invalid' and located


def denial(value, owned=False):
    e = value['Exception']
    return (value['Status'] == 'threw' and e['Type'] == (
            'System.Text.Xml.XmlProcessingException' if owned else 'System.Xml.XmlException') and
            e['Inner'] is not None and
            e['Inner']['Type'] == 'System.Text.Xml.Internal.Reader.ParserFailure' and
            e['Inner']['ParserCode'] == 'ExternalResource' and
            (not owned or (e['ParserCode'] is None and
                all(positive(e[k]) and e[k] == e['Inner'][k]
                    for k in ('LineNumber', 'LinePosition')))))


def identity(value, runtime, event=False, current=False):
    if current:
        routing.identity(value, 'event' if event else 'owned', runtime)
    owned = 'OwnedExceptionType' in value
    if owned:
        exact(value['OwnedExceptionType'], 'System.Text.Xml.XmlProcessingException', 'owned exception marker')
    shape(value, 'Engine BuildAssertion VerifiedSourceBinaryProvenance Runtime Tool Components Limitations' +
          (' OwnedExceptionType' if owned else ''), 'identity')
    exact(value['Engine'], 'production', 'identity engine')
    exact(value['VerifiedSourceBinaryProvenance'], False, 'identity provenance limitation')
    exact(value['BuildAssertion']['Status'], 'unverified-build-assertion', 'build assertion')
    exact(value['Runtime']['Framework'], runtime, 'runtime identity')
    require(nonempty(value['Runtime']['Version']) and nonempty(value['Limitations']), 'identity description')
    components = [value['Tool'], *value['Components']]
    exact([c['Role'] for c in components], ['XmlConformance',
          'production-public-event-reader' if event else 'production-public-candidate-reader',
          'System.Xml-support-not-production-parser'], 'component roles')
    for component in components:
        require(all(nonempty(component[k]) for k in ('Name', 'AssemblyVersion', 'InformationalVersion',
                    'FileVersion', 'SourceRevisionBuildAssertion')), 'component metadata')
        require(isinstance(component['Sha256'], str) and len(component['Sha256']) == 64 and
                all(c in '0123456789abcdef' for c in component['Sha256']), 'component hash')
        exact(component['HashStatus'], 'observed-on-disk-file-not-verified-loaded-image', 'hash limitation')


def verify(report, rows, authentication):
    current = routing.marked(report)
    shape(report, 'Mode Stage Failure FailureClassification Scope Runtime EngineIdentity Route Policy '
          'ArchiveSha256 Authenticated Limits Authentication Results Summary' +
          (' RoutingContract' if current else ''), 'report')
    for key, expected in dict(Mode='finite-pinned-production-internal-dtd-validation', Stage='complete',
            Failure=None, FailureClassification=None, Authenticated=True, ArchiveSha256=ARCHIVE,
            Route='System.Text.Xml.XmlSerializerOptions.ValidateInternalDtd(Stream)',
            Authentication=authentication).items():
        exact(report[key], expected, 'report ' + key)
    require(nonempty(report['Scope']) and nonempty(report['Runtime']), 'report scope/runtime')
    identity(report['EngineIdentity'], report['Runtime'], current=current)
    owned = 'OwnedExceptionType' in report['EngineIdentity']
    exact(report['Policy'], dict(AllowDtd=True, **routing.policy(current), ExternalResolution='denied',
          SuppliedDependencies=0, SuppliedResolver=False, OrdinaryTransport='original-byte-readonly-MemoryStream',
          CappedTransport='original-byte-nonseekable-ShortReadStream', MaximumBytesPerRead=3), 'policy')
    exact(report['Limits'], dict(FileLimit=LIMIT, TotalLimit=33554432, Cases=35, SupportedCases=28,
          PolicyExcludedCases=7, DependencyLimit=128, DocumentLimit=LIMIT, EntityLimit=1048576,
          DepthLimit=128, OutputLimit=LIMIT, CandidateEntityDepthLimit=64, CandidateContentModelDepthLimit=64,
          DiagnosticScope='First actual public validity diagnostic; raw exceptions are separate and untruncated',
          ArchiveLimit=67108864, ArchiveMemberLimit=100000, ArchiveExpandedLimit=268435456), 'limits')
    require(type(report['Results']) is list and len(report['Results']) == 35, 'exact 35 results')
    observations = []
    for ordinal, (actual, pin) in enumerate(zip(report['Results'], rows)):
        label = str(ordinal) + ':' + pin['Id']
        shape(actual, ROW, label)
        for key, expected in dict(Ordinal=ordinal, Cohort='historical32' if ordinal < 32 else
                'required2' if ordinal < 34 else 'e13', **pin).items():
            exact(actual[key], expected, label + ': ' + key)
        require(nonempty(actual['Rule']), label + ': independent rule annotation missing')
        a, b = observation(actual['Ordinary']), observation(actual['Capped'])
        parity = encode(a) == encode(b)
        excluded = pin['Id'] in EXCLUDED
        q = not excluded and parity and all(qualified(o, ordinal == 34) for o in (a, b))
        # Only consult independent expected validity AFTER actual qualification.
        agreement = None if excluded else q and a['Validation']['Validity'].lower() == pin['Expected']
        denied = parity and denial(a, owned) and denial(b, owned) if excluded else None
        for key, expected in dict(TransportAgreement=parity, Qualified=q,
                ExpectedAgreement=agreement, DenialAgreement=denied,
                Classification='policy-excluded' if excluded else 'supported-internal',
                Status='policy-excluded' if excluded else 'pass' if agreement else 'fail').items():
            exact(actual[key], expected, label + ': recomputed ' + key)
        observations.append(dict(Ordinal=ordinal, Id=pin['Id'], Qualified=q,
                                 TransportAgreement=parity, Ordinary=a, Capped=b,
                                 ExpectedAgreement=agreement, DenialAgreement=denied))
    summary = dict(Passed=sum(r['ExpectedAgreement'] is True for r in observations),
                   Failed=sum(r['ExpectedAgreement'] is False for r in observations),
                   Excluded=7, DenialAgreed=sum(r['DenialAgreement'] is True for r in observations),
                   DenialFailed=sum(r['DenialAgreement'] is False for r in observations))
    exact(report['Summary'], summary, 'recomputed summary')
    return observations, summary == dict(Passed=28, Failed=0, Excluded=7, DenialAgreed=7, DenialFailed=0)


def verify_events(report, capped, archive_raw, production):
    current = routing.matrix(report, 'event')
    require(current == routing.marked(production), 'event/validator routing generation')
    if current:
        routing.identity(production['EngineIdentity'], 'owned', production['Runtime'])
    for key, expected in dict(Mode='edition-matrix', Engine='production',
            SelectedCases=['rmt-e3e-13'], BehaviorSelection='selected-ids',
            ProductionStructuredOutcomes=True, ManifestSha256=index.MANIFEST,
            AppliedOverlay=OVERLAY).items():
        exact(report[key], expected, 'event ' + key)
    require('ProductionPolicy' not in report and 'ProductionDecodedPolicy' not in report,
            'event route omits complete-value/decoded policies')
    identity(report['EngineIdentity'], report['Runtime'], event=True, current=current)
    event_identity = json.loads(json.dumps(report['EngineIdentity']))
    event_identity['Components'][0]['Role'] = 'production-public-candidate-reader'
    exact(event_identity, production['EngineIdentity'], 'event/validator engine identity')
    transport = 'Public event-reader original-byte ' + (
        'nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16' if capped else 'Stream; strict UTF8/UTF16')
    exact(report['Transport'], transport, 'event original transport')
    policy = report['ProductionEventPolicy']
    for key, expected in dict(Reader='XmlSerializerOptions.CreateEventReader(Stream)',
            ReferenceLimit=1024, AttributeSegmentLimit=1024, NameCharacterLimit=4096,
            ReplacementText='not supplied', Validity='unverified', EncodingConformance='unverified').items():
        exact(policy[key], expected, 'event policy ' + key)
    axes = report['ProcessingAxes']
    for key, expected in dict(Xml='XML10-ed5', Namespaces='NS10-ed3', Validation='nonvalidating',
            ExternalResolution='denied', Source='retained-local-snapshot-bytes',
            Dtd='bounded-internal-public-candidate', ElementDepthLimit=1024,
            Transport='public-event-reader-original-byte-' + (
                'nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16' if capped else 'stream-strict-utf8-utf16'),
            SourceByteLimit=LIMIT, OutputCharacterLimit=None,
            DocumentCharacterLimit=16777216, EntityCharacterLimit=1048576,
            EntityDepthLimit=64, ContentModelDepthLimit=64, CompleteProfile=False).items():
        exact(axes[key], expected, 'event axes ' + key)
    p = report['Provenance']
    for key, expected in dict(ArchiveSha256=ARCHIVE, MatchesPinnedArchive=True,
                             SelectedSnapshotVerified=True, ExtractedCorpusVerified=False).items():
        exact(p[key], expected, 'event provenance ' + key)
    snapshot = p['SelectedSnapshot']
    for key, expected in dict(Verified=True, ArchiveMemberPrefix='xmlconf/', OverlayControlExcluded=True,
            ArchiveMembers=3697, ArchiveLimit=67108864, MemberLimit=100000, ExpandedLimit=268435456).items():
        exact(snapshot[key], expected, 'event snapshot ' + key)
    members = snapshot['Members']
    require(type(members) is list and 1 <= len(members) <= 10000, 'event snapshot bound')
    names = [m['Member'] for m in members]
    exact(names, sorted(set(names), key=lambda n: n.encode('utf-16-be')), 'event snapshot ordered unique members')
    exact(snapshot['Files'], len(members), 'event snapshot file count')
    exact(snapshot['Bytes'], sum(m['Bytes'] for m in members), 'event snapshot byte count')
    require(any(m['Member'] == 'xmlconf/xmlconf.xml' and m['Sha256'] == index.MANIFEST for m in members),
            'event authenticated manifest membership')
    with zipfile.ZipFile(io.BytesIO(archive_raw)) as archive:
        for member in members:
            require(member['Member'].startswith('xmlconf/'), 'event snapshot prefix')
            require(archive.getinfo(member['Member']).file_size <= LIMIT, 'event snapshot member bound')
            with archive.open(member['Member']) as source:
                data = source.read(LIMIT + 1)
            exact(member, dict(Member=member['Member'], Bytes=len(data), Sha256=digest(data)), 'event member authentication')
    e13 = oracle()[-1]['Input']
    require(dict(Member=e13['Path'], Bytes=e13['Length'], Sha256=e13['Sha256']) in members,
            'event exact original E13 membership')
    exact([r['Profile']['Id'] for r in report['Rows']], IDS, 'event profile roster')
    retained = []
    for row in report['Rows']:
        cases = row['Results']
        require(len(cases) == 2585, 'event catalog size')
        exact(index.digest(index.encode([[c['Id'], c['Attributes']] for c in cases])),
              index.FINGERPRINT, 'event independent ordered catalog fingerprint')
        for ordinal, case in enumerate(cases, 1):
            exact(case['Ordinal'], ordinal, 'event ordinal')
            executed = row['Profile']['Id'] == 'XML10-ed5' and case['Id'] == 'rmt-e3e-13'
            if not executed:
                exact(case['ExecutionStatus'], 'not-run', 'event unexecuted row')
                if case['Id'] == 'rmt-e3e-13':
                    expected = 'not-applicable' if row['Profile']['Id'].startswith('NS') else 'applicable'
                    exact(case['CoverageStatus'], expected, 'event E13 original applicability')
                    exact(case['Status'], 'not-applicable' if expected == 'not-applicable' else 'not-evaluated',
                          'event E13 inventory status')
                require(case['InputSha256'] is None and case['EventEvaluation'] is None and
                        case['ProductionEvaluation'] is None and
                        case['Status'] not in ('pass', 'fail', 'harness-error') and
                        case['CoverageStatus'] != 'harness-error', 'event unexpected execution/error')
                continue
            exact(case['InputSha256'], e13['Sha256'], 'event E13 input')
            exact(case['Attributes']['TYPE'], 'invalid', 'event catalog expectation not syntax verdict')
            for key, expected in dict(Status='pass', ExecutionStatus='pass', CoverageStatus='applicable',
                                     OriginalCoverageStatus=None, OriginalCoverageReason=None).items():
                exact(case[key], expected, 'event E13 ' + key)
            exact(case['ProductionEvaluation'], dict(Outcome='accepted-to-eof', ExceptionType=None,
                  LineNumber=None, LinePosition=None, SourceUri=None), 'event actual EOF outcome')
            event = case['EventEvaluation']
            shape(event, 'ReachedEof ReadState ReferenceCount References AttributeSegments Attribution', 'event observation')
            exact(event['ReachedEof'], True, 'event true EOF')
            exact(event['ReadState'], 'EndOfFile', 'event EOF state')
            exact(event['ReferenceCount'], 1, 'event actual reference count')
            require(len(event['References']) == 1, 'event actual reference inventory')
            ref = event['References'][0]
            shape(ref, 'NodeType Name Context AttributeName LineNumber LinePosition', 'event reference')
            for key, expected in dict(NodeType='EntityReference', Name='ent2', Context='content', AttributeName=None).items():
                exact(ref[key], expected, 'event reference ' + key)
            require(positive(ref['LineNumber']) and positive(ref['LinePosition']), 'event actual location')
            exact(event['AttributeSegments'], [], 'event no attribute segments')
            require(nonempty(event['Attribution']), 'event attribution')
            retained.append(event)
    require(len(retained) == 1, 'event exact single applicable supported row observation')
    exact(report['Executions'], 1, 'event execution count')
    return retained[0]


def utc():
    return datetime.now(timezone.utc).isoformat()


def run(args, label, options):
    evidence = args.evidence
    report = evidence / (label + '.json')
    require(not report.exists(), 'report already exists')
    arguments = (options[:2] + [str(report)] + options[2:] if options[0] == '--edition-matrix'
                 else options + [str(report)])
    command = [str(args.host), str(args.dll), *arguments]
    receipt = dict(Command=command, Cwd=str(evidence), TimeoutSeconds=60, StartedUtc=utc(),
                   ExitCode=None, TimedOut=False, Error=None,
                   Stdout=str(evidence / (label + '.stdout')), Stderr=str(evidence / (label + '.stderr')))
    try:
        with Path(receipt['Stdout']).open('xb') as out, Path(receipt['Stderr']).open('xb') as err:
            completed = subprocess.run(command, cwd=evidence, stdin=subprocess.DEVNULL,
                                       stdout=out, stderr=err, timeout=60, check=False)
        receipt['ExitCode'] = completed.returncode
    except (OSError, subprocess.SubprocessError) as error:
        receipt['TimedOut'] = isinstance(error, subprocess.TimeoutExpired)
        receipt['Error'] = str(error)
        raise
    finally:
        receipt['EndedUtc'] = utc()
        save(evidence / (label + '.command.json'), receipt)
    require(completed.returncode in (0, 1), label + ': unexpected exit ' + str(completed.returncode))
    return report, completed.returncode


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    for name in ('host', 'dll', 'zip', 'evidence', 'corpus'):
        parser.add_argument('--' + name, type=Path, required=name != 'corpus')
    args = parser.parse_args()
    require(sys.flags.isolated, 'Run with python3 -I')
    for name in ('host', 'dll', 'zip'):
        path = getattr(args, name)
        require(path.is_absolute() and path.is_file(), '--' + name + ': absolute existing file required')
    require(args.evidence.is_absolute(), '--evidence: absolute new directory required')
    require(args.corpus is not None and args.corpus.is_absolute() and args.corpus.is_dir(),
            '--corpus: shared read-only xmlconf directory required for the E13 event gate')
    args.evidence.mkdir(parents=False, exist_ok=False)
    comparison = dict(SchemaVersion=1, Mode='independent-production-dtd-comparison', Qualified=False,
                      StartedUtc=utc(), Failure=None, Claim='Finite evidence only; no certification or source/binary authentication.')
    try:
        rows = oracle()
        authentication, archive_raw = authenticate(args.zip, rows)
        comparison.update(ArchiveSha256=ARCHIVE, Authentication=authentication)
        # The manifest is only an input to the existing event CLI, never an oracle path from a report.
        manifest = args.corpus / 'xmlconf.xml'
        require(digest(read_bounded(manifest, LIMIT)) == index.MANIFEST, 'shared manifest pin')
        # Fixed tracked control, never a corpus/report-selected overlay or a generated copy.
        overlay_path = Path(__file__).resolve().parent / 'overlays' / 'w3c-20130923-paths.json'
        overlay, overlay_sha = load(overlay_path, LIMIT)
        exact(overlay_sha, OVERLAY_SHA256, 'tracked canonical overlay byte pin')
        exact(overlay, OVERLAY['Correction'], 'tracked canonical overlay correction')
        path, code = run(args, 'production-validation', ['--validate-production-dtd', str(args.zip)])
        report, sha = load(path, LIMIT)
        comparison['ProductionReportSha256'] = sha
        exact(report['EngineIdentity']['Tool']['Sha256'],
              digest(read_bounded(args.dll, 134217728)), 'reported tool/on-disk DLL identity')
        observations, passed = verify(report, rows, authentication)
        comparison.update(Results=observations, ProductionQualified=passed, ProducerExitCode=code)
        exact(code, 0 if passed else 1, 'producer exit must reflect independently qualified result')
        events = []
        hashes = []
        comparison['EventReportSha256'] = hashes
        for capped in (False, True):
            label = 'e13-capped' if capped else 'e13-ordinary'
            options = ['--edition-matrix', str(manifest)]
            tail = ['--engine', 'production', '--archive', str(args.zip), '--overlay', str(overlay_path),
                    '--case', 'rmt-e3e-13',
                    '--production-event-reader', '--production-structured-outcomes']
            if capped:
                tail.append('--production-short-read')
            path, event_code = run(args, label, options + tail)
            event_report, event_sha = load(path, EVENT_LIMIT)
            hashes.append(event_sha)
            events.append(verify_events(event_report, capped, archive_raw, report))
            exact(event_code, 0, 'qualified original event producer exit')
        exact(events[0], events[1], 'ordinary/capped actual E13 events')
        comparison.update(EventReportSha256=hashes, EventObservation=events[0], Qualified=passed)
        require(passed, 'supported normative or separate denial gate failed')
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, RecursionError,
            subprocess.SubprocessError, zipfile.BadZipFile) as error:
        comparison['Failure'] = str(error)
        raise
    finally:
        comparison['EndedUtc'] = utc()
        save(args.evidence / 'comparison.json', comparison)
    print('QUALIFIED: finite production DTD and separate E13 event evidence: ' + str(args.evidence))
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, RecursionError,
            subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        sys.exit(1)
