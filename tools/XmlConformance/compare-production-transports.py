#!/usr/bin/env python3
"""Offline comparison of bounded production matrix observations, not acceptance."""
import argparse
from collections import Counter
import importlib.util
from pathlib import Path
import re
import sys

# Fixed trusted sibling only; report paths and URIs never select code or files.
spec = importlib.util.spec_from_file_location('transport_rule_index', Path(__file__).with_name('rule-index.py'))
index = importlib.util.module_from_spec(spec)
spec.loader.exec_module(index)
require = index.require
FIELDS = ('Status', 'ExecutionStatus', 'CoverageStatus', 'CoverageReason', 'Reason')
IDS = [*(f'XML10-ed{i}' for i in range(1, 6)), 'XML11-ed1', 'XML11-ed2',
       'NS10-ed1', 'NS10-ed2', 'NS10-ed3', 'NS11-ed1', 'NS11-ed2']
DATES = ('1998/REC-xml-19980210', '2000/REC-xml-20001006', '2004/REC-xml-20040204/',
         '2006/REC-xml-20060816/', '2008/REC-xml-20081126/', '2004/REC-xml11-20040204/',
         '2006/REC-xml11-20060816/', '1999/REC-xml-names-19990114/',
         '2006/REC-xml-names-20060816/', '2009/REC-xml-names-20091208/',
         '2004/REC-xml-names11-20040204/', '2006/REC-xml-names11-20060816/')
COVERAGE = {'applicable', 'policy-excluded', 'not-applicable', 'optional', 'unresolved', 'harness-error'}


def sha(value):
    return isinstance(value, str) and re.fullmatch('[0-9a-f]{64}', value) is not None


def exact(actual, expected, label):
    # JSON booleans must not masquerade as integer limits/counts.
    require(index.encode(actual) == index.encode(expected), label)


def validate_evaluation(case, xml_exception_type=None):
    evidence = case['ProductionEvaluation']  # Required even when null; never infer from Reason.
    if case['InputSha256'] is None or case['ExecutionStatus'] == 'indeterminate':
        require(evidence is None, 'unexecuted/indeterminate structured evidence must be null')
        return
    require(isinstance(evidence, dict) and set(evidence) ==
            {'Outcome', 'ExceptionType', 'LineNumber', 'LinePosition', 'SourceUri'}, 'structured evidence schema')
    outcome = evidence['Outcome']
    require(outcome in ('accepted-to-eof', 'rejected', 'policy-excluded'), 'structured outcome')
    if outcome == 'accepted-to-eof':
        require(all(evidence[k] is None for k in ('ExceptionType', 'LineNumber', 'LinePosition', 'SourceUri')),
                'EOF must not carry exception evidence')
    else:
        require(isinstance(evidence['ExceptionType'], str) and 0 < len(evidence['ExceptionType']) <= 65536,
                'exception type')
        if xml_exception_type is not None:
            index.validate_processing_exception(evidence, xml_exception_type)
        for key in ('LineNumber', 'LinePosition'):
            require(evidence[key] is None or (type(evidence[key]) is int and 0 <= evidence[key] <= 2147483647),
                    'exception coordinate')
        require((evidence['LineNumber'] is None) == (evidence['LinePosition'] is None), 'partial coordinates')
        require(evidence['SourceUri'] is None or
                (isinstance(evidence['SourceUri'], str) and len(evidence['SourceUri']) <= 65536), 'source URI')
    if outcome == 'policy-excluded':
        require(case['Status'] == 'policy-excluded', 'policy/outcome disagreement')
    else:
        expected_acceptance = case['Attributes'].get('TYPE') in ('valid', 'invalid')
        expected_status = 'pass' if (outcome == 'accepted-to-eof') == expected_acceptance else 'fail'
        require(case['Status'] == expected_status, 'syntax/outcome disagreement')


def validate(report, short, structured=False):
    if structured:
        require(report['ProductionStructuredOutcomes'] is True, 'both reports must opt in to structured outcomes')
    require(report['Mode'] == 'edition-matrix' and report['Engine'] == 'production', 'mode/engine')
    candidate = 'ProductionPolicy' in report
    current = index.routing.matrix(report, 'owned' if candidate else 'historical')
    require('ProductionDecodedPolicy' not in report, 'decoded observer is not a byte transport profile')
    if candidate:
        exact(report['ProductionPolicy'], dict(
            Reader='XmlSerializerOptions.CreateReader(Stream)', **index.routing.policy(current), AllowDtd=True,
            Parser='Core candidate behind public production facade; not System.Xml byte parser',
            Encoding='strict-utf8-utf16-bom-and-declaration', Dtd='bounded-internal-only',
            ExternalResolution='denied', UnresolvedValues='denied', EntityDepthLimit=64,
            ContentModelDepthLimit=64, BufferSize=4096, CompleteProfile=False), 'candidate policy')
    transport = ('Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16'
                 if short else 'Public candidate original-byte Stream; strict UTF8/UTF16') if candidate else (
                 'Original-byte nonseekable Stream (maximum 3 bytes/read)' if short else 'Stream')
    exact(report['Transport'], transport, 'transport')
    axes = dict(Xml='XML10-ed5', Namespaces='NS10-ed3', PairingAuthority='harness-choice-not-w3c-required',
                NamespaceProcessing='aware', NamespaceDisabled='not-implemented', Validation='nonvalidating',
                Validating='not-implemented', Dtd='internal-allowed', ExternalResolution='denied',
                Source='retained-local-snapshot-bytes',
                Transport='original-byte-nonseekable-stream-max-3-bytes-per-read-bom-and-declaration' if short else 'original-byte-stream-bom-and-declaration',
                SourceByteLimit=4194304, DocumentCharacterLimit=16777216, OutputCharacterLimit=None,
                ElementDepthLimit=1024, EntityCharacterLimit=1048576, EntityDepthLimit=None,
                ContentModelDepthLimit=None, CompleteProfile=False)
    if candidate:
        axes.update(Dtd='bounded-internal-public-candidate', EntityDepthLimit=64, ContentModelDepthLimit=64,
                    Transport='public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16'
                    if short else 'public-candidate-original-byte-stream-strict-utf8-utf16')
    exact(report['ProcessingAxes'], axes, 'processing axes/limits')
    for key in ('DecodedPolicy', 'OptionalEncodingProbe', 'InternalDtdValidityProbe', 'HistoricalEditionAdjudication'):
        require(report[key] is None, 'unsupported option: ' + key)
    limits = dict(CaseCharacters=16777216, ExecutionLimit=10000, WorkLimit=167772160000,
                  FileLimit=4194304, TotalLimit=67108864, AttributeLimit=1048576, ReportLimit=67108864)
    for key, value in limits.items():
        exact(report[key], value, key)
    require(report['ManifestSha256'] == index.MANIFEST, 'manifest pin')
    baseline = report['Baseline']
    for key, value in dict(ExpectedCases=2585, ActualCases=2585, CountMatches=True, IdentityVerified=False,
                           HistoricalIdentity=None, TransitionLedger=None).items():
        exact(baseline[key], value, 'baseline ' + key)
    overlay = report['AppliedOverlay']
    if overlay is not None:
        correction = overlay['Correction']
        require(correction['ManifestSha256'] == index.MANIFEST and
                correction['FromBaseUri'] == 'eduni/namespaces/misc/' and
                correction['ToBaseUri'] == 'eduni/misc/' and
                isinstance(correction['Reason'], str) and correction['Reason'].strip(), 'unsupported overlay')
        exact(overlay['CaseIds'], [f'hst-bh-{i:03d}' for i in range(1, 7)] +
              [f'hst-lhs-{i:03d}' for i in range(7, 10)], 'overlay case inventory')
    p = report['Provenance']
    require(p['ArchiveSha256'] == index.ARCHIVE and p['MatchesPinnedArchive'] is True
            and p['SelectedSnapshotVerified'] is True and p['ExtractedCorpusVerified'] is False, 'provenance')
    snapshot = p['SelectedSnapshot']
    for key, value in dict(Verified=True, ArchiveMemberPrefix='xmlconf/', OverlayControlExcluded=True,
                           ArchiveLimit=67108864, MemberLimit=100000, ExpandedLimit=268435456).items():
        exact(snapshot[key], value, 'snapshot ' + key)
    members = snapshot['Members']
    require(isinstance(members, list) and 1 <= len(members) <= 10000, 'member bound')
    names = set()
    for member in members:
        name = member['Member']
        require(isinstance(name, str) and name.startswith('xmlconf/') and '\\' not in name
                and all(part not in ('', '.', '..') for part in name.split('/')) and name not in names,
                'member inventory')
        names.add(name)
        require(type(member['Bytes']) is int and 0 <= member['Bytes'] <= 4194304 and sha(member['Sha256']), 'member identity')
    exact([m['Member'] for m in members], sorted(names, key=lambda n: n.encode('utf-16-be')), 'snapshot member order')
    exact(snapshot['Files'], len(members), 'snapshot files')
    exact(snapshot['Bytes'], sum(m['Bytes'] for m in members), 'snapshot bytes')
    require(type(snapshot['ArchiveMembers']) is int and len(members) <= snapshot['ArchiveMembers'] <= 100000, 'archive inventory count')
    require(type(report['SnapshotBytes']) is int and snapshot['Bytes'] <= report['SnapshotBytes'] <= 67108864, 'snapshot budget')
    identity = report['EngineIdentity']
    xml_exception_type = index.processing_exception_type(identity, candidate, current)
    # Unmarked archived reports retain their previous structured-schema validation.
    current_exceptions = 'OwnedExceptionType' in identity
    require(identity['Engine'] == 'production' and identity['VerifiedSourceBinaryProvenance'] is False
            and identity['BuildAssertion']['Status'] == 'unverified-build-assertion', 'engine assertion')
    require(identity['Runtime']['Framework'] == report['Runtime'] and all(isinstance(v, str) and v for v in identity['Runtime'].values()), 'runtime')
    components = [identity['Tool'], *identity['Components']]
    roles = ['XmlConformance', 'production-public-candidate-reader', 'System.Xml-support-not-production-parser'] if candidate else [
             'XmlConformance', 'production-secure-wrapper', 'System.Xml-parser']
    if not current:
        exact([c['Role'] for c in components], roles, 'component roles')
    for c in components:
        require(sha(c['Sha256']) and c['HashStatus'] == 'observed-on-disk-file-not-verified-loaded-image', 'component hash')
        require(all(isinstance(c[k], str) and c[k] for k in ('Name', 'AssemblyVersion', 'InformationalVersion', 'FileVersion', 'SourceRevisionBuildAssertion')), 'component shape')
    selected = report['SelectedCases']
    require(isinstance(selected, list) and all(isinstance(s, str) for s in selected), 'selection shape')
    require((report['BehaviorSelection'] == 'all-applicable' and not selected) or
            (report['BehaviorSelection'] == 'selected-ids' and 1 <= len(selected) <= 32 and selected == sorted(set(selected))), 'selection')
    rows = report['Rows']
    require(isinstance(rows, list) and len(rows) == 12, 'profile roster')
    hashes = {m['Sha256'] for m in members}
    executed = set()
    counts = Counter()
    cached = {}
    for row, pid, date in zip(rows, IDS, DATES):
        profile = row['Profile']
        supported = pid in ('XML10-ed5', 'NS10-ed3')
        availability = 'supported-processing-combination' if supported else 'unsupported-deferred' if '11' in pid else 'historical-no-selectable-mode'
        for key, value in dict(Id=pid, RecommendationUri='https://www.w3.org/TR/' + date,
                               Status='unsupported' if '11' in pid else 'unverified', Availability=availability,
                               CompleteConformance='unverified', HistoricalBinarySupport='unverified',
                               RecommendationFamily='namespaces' if pid.startswith('NS') else 'xml',
                               Version='1.1' if '11' in pid else '1.0', Edition=pid[-1],
                               PairingAuthority='harness-choice-not-w3c-required',
                               ExecutionPolicy='explicit-selection-and-legacy-policy-only' if supported else 'inventory-only',
                               ProcessingCombination='XML10-ed5/NS10-ed3' if supported else None).items():
            exact(profile[key], value, 'profile ' + key)
        require(isinstance(profile['AvailabilityReason'], str) and profile['AvailabilityReason'], 'profile reason')
        refs = {'NS10-ed1': ['XML10-ed1'], 'NS10-ed2': ['XML10-ed4'], 'NS10-ed3': ['XML1.0-edition-unspecified'],
                'NS11-ed1': ['XML10-ed3', 'XML11-ed1'], 'NS11-ed2': ['XML10-ed4', 'XML11-ed2']}
        exact(profile['NormativeXmlReferences'], refs.get(pid, []), 'normative references')
        cases = row['Results']
        require(len(cases) == 2585 and len({c['Id'] for c in cases}) == 2585, 'case roster')
        require(index.digest(index.encode([[c['Id'], c['Attributes']] for c in cases])) == index.FINGERPRINT, 'catalog fingerprint')
        require(set(selected) <= {c['Id'] for c in cases}, 'unknown selection')
        actual = Counter()
        for ordinal, case in enumerate(cases, 1):
            exact(case['Ordinal'], ordinal, 'ordinal')
            status, h = case['Status'], case['InputSha256']
            require(case['CoverageStatus'] in COVERAGE, 'unknown coverage status')
            require(all(isinstance(case[k], str) and len(case[k]) <= 65536 for k in FIELDS), 'outcome fields')
            require(h is None or (sha(h) and h in hashes), 'input hash')
            index.validate_case_status(case, pid)
            if structured or (current_exceptions and report.get('ProductionStructuredOutcomes') is True):
                validate_evaluation(case, xml_exception_type if current_exceptions else None)
                if h is not None:
                    observation = [h, case['Status'], case['Reason'], case['ProductionEvaluation']]
                    if ordinal in cached:
                        exact(observation, cached[ordinal], 'incoherent cached structured evaluation')
                    cached[ordinal] = observation
            require(case['OriginalCoverageStatus'] is None and case['OriginalCoverageReason'] is None, 'unsupported adjudication')
            if h is not None:
                require(supported and (not selected or case['Id'] in selected), 'execution outside selection/profile')
                executed.add(ordinal)
            actual[status] += 1
            counts[status] += 1
        exact(row['Total'], 2585, 'row total')
        exact(row['Counts'], dict(actual), 'row counts')
        validate_summary(row['ReportAcceptance'], cases)
        if overlay is not None:
            require(set(overlay['CaseIds']) <= {c['Id'] for c in cases}, 'overlay unknown IDs')
    require(executed, 'no actual executions')
    exact(report['Executions'], len(executed), 'execution count')
    exact(report['ReservedWork'], len(executed) * 16777216, 'reserved work')
    validate_summary(report['ReportAcceptance'], [c for r in rows for c in r['Results']])
    return dict(counts)


def validate_summary(summary, cases):
    attempted = sum(c['InputSha256'] is not None for c in cases)
    mismatch = sum(c['ExecutionStatus'] == 'mismatch' for c in cases)
    errors = sum(c['Status'] == 'harness-error' or c['CoverageStatus'] == 'harness-error' for c in cases)
    expected = dict(Total=len(cases), Attempted=attempted, Mismatch=mismatch,
                    Unverified=sum(c['Status'] in ('unverified', 'unresolved') or c['ExecutionStatus'] == 'indeterminate' for c in cases),
                    Excluded=sum(c['Status'] == 'policy-excluded' for c in cases),
                    NotRun=sum(c['ExecutionStatus'] == 'not-run' for c in cases), HarnessErrors=errors,
                    CountsOverlap=True, Completeness='unverified', CompleteProfile=False, ExitCodeIsAcceptance=False,
                    CountUnit='recommendation-row-observations-may-share-execution',
                    Acceptance='mismatch-or-harness-error' if errors or mismatch else 'not-run' if not attempted else 'bounded-observations-only')
    for key, value in expected.items():
        exact(summary[key], value, 'acceptance summary ' + key)


def compare(left, right, equivalence='strict', archive=None):
    require(equivalence in ('strict', 'status-location'), 'unknown equivalence')
    structured = equivalence == 'status-location'
    require(not structured or archive is not None, 'status-location requires --archive authentication')
    counts = [validate(left, False, structured), validate(right, True, structured)]
    for key in ('RoutingContract', 'EngineLabelSemantics'):
        exact(left.get(key), right.get(key), 'incompatible routing ' + key)
    exact('ProductionPolicy' in left, 'ProductionPolicy' in right, 'cross production profile')
    exact(left.get('ProductionPolicy'), right.get('ProductionPolicy'), 'incompatible production policy')
    # Everything except the explicit transport and original outcomes must agree.
    keys = ('EngineIdentity', 'Runtime', 'ManifestSha256', 'AppliedOverlay', 'Provenance', 'Baseline',
            'BehaviorSelection', 'SelectedCases', 'SnapshotBytes', 'Executions', 'ReservedWork')
    for key in keys:
        exact(left[key], right[key], 'incompatible ' + key)
    bound = None
    bound_inputs = set()
    if structured:
        # Authenticate only after proving both reports describe the same ordered inputs,
        # and before any observation can earn status/location agreement.
        for a, b in zip(left['Rows'], right['Rows']):
            exact(a['Profile'], b['Profile'], 'profile identity')
            for x, y in zip(a['Results'], b['Results']):
                for key in ('Ordinal', 'Id', 'Attributes', 'InputSha256'):
                    exact(x[key], y[key], 'case identity ' + key)
        bound = index.bind_archive(left, archive)
        bound_inputs = {(profile['Id'], item['Ordinal'], item['Id'], item['Sha256'])
                        for profile in bound['Profiles'] for item in profile['Bindings']}
    differences = []
    raw_reason_differences = []
    outcome_agreements = Counter()
    equal_mismatches = 0
    attempted = 0
    for a, b in zip(left['Rows'], right['Rows']):
        exact(a['Profile'], b['Profile'], 'profile identity')
        for x, y in zip(a['Results'], b['Results']):
            for key in ('Ordinal', 'Id', 'Attributes', 'InputSha256'):
                exact(x[key], y[key], 'case identity ' + key)
            identity = dict(Profile=a['Profile']['Id'], Ordinal=x['Ordinal'], Id=x['Id'])
            changed = {k: {'Ordinary': x[k], 'ShortRead': y[k]} for k in FIELDS if x[k] != y[k]}
            if structured:
                if x['Reason'] != y['Reason']:
                    raw_reason_differences.append(dict(**identity, Ordinary=x['Reason'], ShortRead=y['Reason']))
                p, q = x['ProductionEvaluation'], y['ProductionEvaluation']
                if index.encode(p) != index.encode(q):
                    changed['ProductionEvaluation'] = dict(Ordinary=p, ShortRead=q)
                harness_failure = any(c['Status'] == 'harness-error' or c['CoverageStatus'] == 'harness-error'
                                      for c in (x, y))
                if x['InputSha256'] is not None:
                    attempted += 1
                    # validate proved the exact supported base-less original-byte policies.
                    # A null URI is an actual value, not a URI inferred from archive paths.
                    original_bound = a['Profile']['Id'] in ('XML10-ed5', 'NS10-ed3') and (
                        a['Profile']['Id'], x['Ordinal'], x['Id'], x['InputSha256']) in bound_inputs
                    # Equal missing/unknown evidence cannot earn equivalence, even for equal failures.
                    located = all(e is not None and (e['Outcome'] != 'rejected' or
                                  (type(e['LineNumber']) is int and e['LineNumber'] > 0 and
                                   type(e['LinePosition']) is int and e['LinePosition'] > 0 and
                                   (isinstance(e['SourceUri'], str) or
                                    (e['SourceUri'] is None and original_bound)))) for e in (p, q))
                    if not original_bound or not located or harness_failure:
                        changed['InsufficientEvidence'] = 'Harness/indeterminate outcome, unbound input or rejection without known positive coordinates and an admissible actual SourceUri.'
                    elif all(e['Outcome'] != 'policy-excluded' for e in (p, q)):
                        changed.pop('Reason', None)
                    if not changed:
                        outcome_agreements[p['Outcome']] += 1
                        equal_mismatches += x['Status'] == 'fail'
                elif harness_failure:
                    changed['InsufficientEvidence'] = 'Harness failure without an executed observation.'
            if changed:
                differences.append(dict(**identity, Fields=changed))
    result = dict(SchemaVersion=1, Claim='Agreement is not pass, acceptance, conformance or milestone closure. Input provenance is asserted; on-disk hashes do not authenticate source revision or loaded images.',
                Agreement=not differences, ObservationCount=12 * 2585, DifferenceCount=len(differences),
                OrdinaryCounts=counts[0], ShortReadCounts=counts[1], Differences=differences)
    if structured:
        result.update(SchemaVersion=2, Equivalence='status-location',
                      Claim='Agreement is not pass, acceptance, conformance or milestone closure. The pinned archive authenticates inputs, not reported outcomes, source revision or loaded images.',
                      ExecutedObservationCount=attempted, NotExecutedObservationCount=12 * 2585 - attempted,
                      OutcomeAgreementCounts={name: outcome_agreements[name] for name in
                                              ('accepted-to-eof', 'rejected', 'policy-excluded')},
                      EqualExpectationMismatchCount=equal_mismatches,
                      RawReasonDifferenceCount=len(raw_reason_differences), RawReasonDifferences=raw_reason_differences)
    if archive is not None:
        if bound is None:  # Strict mode retains its existing binding and comparison behavior.
            bound = index.bind_archive(left, archive)
        # Validation/comparison proved both snapshots and ordered input identities equal.
        result['ArchiveBinding'] = dict(ArchiveSha256=bound['ArchiveSha256'],
                                        BoundProfiles={profile['Id']: len(profile['Bindings'])
                                                       for profile in bound['Profiles']})
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument('--ordinary', type=Path, required=True)
    parser.add_argument('--short-read', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--archive', type=Path, action='append', default=[])
    parser.add_argument('--equivalence', choices=('strict', 'status-location'), action='append', default=[],
                        help='strict (default) compares raw reasons; status-location requires structured opt-ins and --archive')
    args = parser.parse_args()
    require(len(args.archive) <= 1, 'duplicate --archive')
    require(len(args.equivalence) <= 1, 'duplicate --equivalence')
    equivalence = args.equivalence[0] if args.equivalence else 'strict'
    require(equivalence != 'status-location' or len(args.archive) == 1,
            'status-location requires --archive authentication')
    require(sys.flags.isolated, 'run with python3 -I')
    left, lh = index.load(args.ordinary)
    right, rh = index.load(args.short_read)
    result = compare(left, right, equivalence, args.archive[0] if args.archive else None)
    result['InputReportSha256'] = dict(Ordinary=lh, ShortRead=rh)
    raw = index.encode(result) + b'\n'
    require(len(raw) <= index.OUTPUT_LIMIT, 'output size limit')
    # Exclusive creation: invalid inputs never create output; existing evidence is never replaced.
    with args.output.open('xb') as output:
        output.write(raw)
    return 0 if result['Agreement'] else 1


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, TypeError, AttributeError, RecursionError, OverflowError) as error:
        print('INVALID: ' + str(error), file=sys.stderr)
        sys.exit(2)
