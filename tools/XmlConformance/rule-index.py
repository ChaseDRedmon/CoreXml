#!/usr/bin/env python3
"""Bounded offline citation index; never a conformance verdict."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat

LIMIT = 128 * 1024 * 1024
OUTPUT_LIMIT = 32 * 1024 * 1024
FINGERPRINT = '453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77'
ARCHIVE = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
MANIFEST = 'a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52'
TARGETS = {'XML10-ed5': 'https://www.w3.org/TR/2008/REC-xml-20081126/',
           'NS10-ed3': 'https://www.w3.org/TR/2009/REC-xml-names-20091208/'}
HISTORICAL = dict(zip(map(str, range(84, 90)),
                      ('Letter', 'BaseChar', 'Ideographic', 'CombiningChar', 'Digit', 'Extender')))


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def encode(value):
    return json.dumps(value, ensure_ascii=True, sort_keys=True, separators=(',', ':')).encode()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, 'duplicate JSON key')
        result[key] = value
    return result


def load(path):
    # Only explicit CLI inputs are opened. Returned paths and URIs are inert metadata.
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as stream:
        require(stat.S_ISREG(os.fstat(stream.fileno()).st_mode), 'input is not regular')
        raw = stream.read(LIMIT + 1)
    require(len(raw) <= LIMIT, 'input size limit')
    return json.loads(raw, object_pairs_hook=unique), digest(raw)


def references(raw):
    """Accept only whole numeric bracket groups, including comma lists; never ranges."""
    groups = re.findall(r'\[([^\[\]]*)\]', raw)
    remainder = re.sub(r'\[[^\[\]]*\]', '', raw)
    if '[' in remainder or ']' in remainder or any(
            not re.fullmatch(r'[1-9][0-9]*[a-z]?(?:\s*,\s*[1-9][0-9]*[a-z]?)*', g)
            for g in groups):
        return None
    return list(dict.fromkeys(k.strip() for g in groups for k in g.split(',')))


def citation(attrs, profile, productions):
    raw = attrs.get('SECTIONS', '')
    keys = references(raw)
    result = {'RawSections': raw, 'ProductionKeys': keys, 'ExactRuleKeys': []}
    recommendation = attrs.get('RECOMMENDATION', '')
    family = 'NS1.0' if profile == 'NS10-ed3' else 'XML1.0'
    if keys is None:
        status = 'ambiguous'
    elif not keys:
        status = 'section-only' if raw else 'unmapped'
    elif recommendation != family or attrs.get('VERSION', '1.0') != '1.0':
        status = 'historical-or-other-recommendation'
    else:
        # EDITION describes test applicability, not the edition of SECTIONS.
        # No original citation-edition authentication is supplied by this catalog.
        status = 'historical-or-edition-unspecified'
    result['Qualification'] = status
    if profile == 'XML10-ed5' and keys:
        result['OriginalEditionNames'] = {k: HISTORICAL[k] for k in keys if k in HISTORICAL}
    return result


# Finite manual review: original.zip bytes/catalog and CorpusTransportAgreementTests.cs.
# These links are separate from original SECTIONS and assert no behavioral outcome.
CURATED_TRANSPORT = {
    'element00': ('f9563abe795688eee11e9a539c0354d94cfa29cb4c5b8a61472a836d514be7b2', '42',
                  'Incomplete </ro cannot satisfy ETag.'),
    'element01': ('780843fa74b925d3e2acd01a7da7b57280269f59914e9998de820794c6c8ace3', '42',
                  'Incomplete </root lacks the closing > required by ETag.'),
    'encoding01': ('043f475ac7c359f65b90dbb2117137e1fe213e5a8ac5d32c57a785c9a840a20c', '81',
                   'Leading space in encoding name violates EncName.'),
    'hst-lhs-007': ('0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce', '80',
                    'EncodingDecl is the related grammar; BOM/declaration conflict is section 4.3.3 prose, '
                    'not a violation of production 80 syntax. Byte Stream only; decoded text is not evidence.'),
    'o-p01pass1': ('e0bfacb4b8b716ada376d5802561c258da58c56795d3ba1255430f7c8052491d', '1',
                   'Document with no prolog; optional prolog is compatible with document grammar. '
                   'TYPE=invalid is not not-wf; nonvalidating ordered events are the fixture oracle.')
}


def curated(case, target, rules):
    if target != 'XML10-ed5' or case['Id'] not in CURATED_TRANSPORT:
        return []
    sha, key, rationale = CURATED_TRANSPORT[case['Id']]
    require(case['InputSha256'] is None or case['InputSha256'] == sha,
            'curated fixture input hash mismatch: ' + case['Id'])
    require(any(r['Kind'] == 'production' and r['Key'] == key for r in rules),
            'curated fixture rule missing')
    return [{'EvidenceKind': 'curated-fixture-level-not-original-exact-SECTIONS',
             'Profile': target, 'Kind': 'production', 'Key': key, 'PinnedInputSha256': sha,
             'InputHashMatched': case['InputSha256'] == sha, 'Rationale': rationale,
             'SourceTest': 'tests/System.Text.Xml.Tests/CorpusTransportAgreementTests.cs',
             'Claim': 'Reviewed fixture relevance only; not general rule conformance or an execution verdict.'}]


def build(matrix, registry):
    require(matrix['Mode'] == 'edition-matrix' and matrix['Engine'] == 'production' and
            matrix['Transport'] == 'Stream', 'unsupported matrix engine/transport')
    axes = matrix['ProcessingAxes']
    require(all(axes.get(k) == v for k, v in {
        'Xml': 'XML10-ed5', 'Namespaces': 'NS10-ed3', 'Validation': 'nonvalidating',
        'NamespaceProcessing': 'aware', 'Dtd': 'internal-allowed', 'ExternalResolution': 'denied',
        'Source': 'retained-local-snapshot-bytes',
        'Transport': 'original-byte-stream-bom-and-declaration', 'CompleteProfile': False}.items()),
        'unsupported processing semantics')
    provenance = matrix['Provenance']
    require(matrix['ManifestSha256'] == MANIFEST and provenance['ArchiveSha256'] == ARCHIVE and
            provenance['MatchesPinnedArchive'] is True and provenance['SelectedSnapshotVerified'] is True and
            provenance['SelectedSnapshot']['Verified'] is True and
            matrix['Baseline']['IdentityVerified'] is True, 'unverified matrix provenance assertions')
    identity = matrix['EngineIdentity']
    require(identity['Engine'] == 'production' and isinstance(identity['Components'], list), 'engine identity shape')
    for component in [identity['Tool'], *identity['Components']]:
        require(re.fullmatch('[0-9a-f]{64}', component['Sha256']) and
                component['HashStatus'] == 'observed-on-disk-file-not-verified-loaded-image',
                'unsupported component identity')
    historical = matrix['Baseline']['HistoricalIdentity']
    require(all(historical.get(k) is True for k in
                ('IdentityVerified', 'OrderedIdsVerified', 'EffectiveTestAttributesVerified')),
            'historical inventory not verified')
    members = provenance['SelectedSnapshot']['Members']
    require(isinstance(members, list) and len(members) <= 10000, 'snapshot member bound')
    require(len({m['Member'] for m in members}) == len(members), 'duplicate snapshot member')
    for member in members:
        require(isinstance(member['Member'], str) and type(member['Bytes']) is int and
                0 <= member['Bytes'] <= LIMIT and re.fullmatch('[0-9a-f]{64}', member['Sha256']),
                'invalid snapshot member identity')
    snapshot_hashes = {m['Sha256'] for m in members}
    profiles = registry['Profiles']
    require(isinstance(profiles, list) and 1 <= len(profiles) <= 32, 'registry profile bound')
    require(len({p['Id'] for p in profiles}) == len(profiles), 'duplicate registry profile')
    output = []
    for target, uri in TARGETS.items():
        rows = [r for r in matrix['Rows'] if r['Profile']['Id'] == target]
        require(len(rows) == 1, 'missing/duplicate target row')
        row = rows[0]
        require(row['Profile']['ProcessingCombination'] == 'XML10-ed5/NS10-ed3' and
                row['Profile']['RecommendationUri'] == uri, 'target profile drift')
        cases = row['Results']
        require(len(cases) == 2585 and len({c['Id'] for c in cases}) == 2585 and
                digest(encode([[c['Id'], c['Attributes']] for c in cases])) == FINGERPRINT,
                'ordered IDs/full attributes fingerprint drift')
        matches = [p for p in profiles if p['Id'] == target]
        require(len(matches) == 1, 'missing registry target')
        profile = matches[0]
        require(profile['RecommendationUri'] == uri and
                re.fullmatch('[0-9a-f]{64}', profile['SourceSha256']), 'registry provenance shape')
        rules = profile['Rules']
        require(isinstance(rules, list) and 1 <= len(rules) <= 2000, 'rule bound')
        seen = set()
        for rule in rules:
            require(rule['Kind'] in {'production', 'WFC', 'VC', 'NSC'} and
                    all(isinstance(rule[k], str) and 0 < len(rule[k]) <= 512 for k in ('Key', 'Name', 'Anchor')),
                    'invalid rule')
            require((rule['Kind'], rule['Key']) not in seen, 'duplicate rule')
            seen.add((rule['Kind'], rule['Key']))
            require(bool(re.fullmatch(r'[1-9][0-9]*[a-z]?', rule['Key'])) if rule['Kind'] == 'production'
                    else rule['Key'] == rule['Anchor'], 'invalid registry key')
        productions = {r['Key'] for r in rules if r['Kind'] == 'production'}
        indexed = []
        for ordinal, case in enumerate(cases, 1):
            require(case['Ordinal'] == ordinal, 'ordinal drift')
            status, sha = case['Status'], case['InputSha256']
            require(status in {'pass', 'fail', 'policy-excluded', 'not-applicable', 'optional',
                               'unverified', 'unresolved', 'harness-error', 'not-run'}, 'unknown status')
            require(sha is None or (bool(re.fullmatch('[0-9a-f]{64}', sha)) and sha in snapshot_hashes),
                    'input hash absent from verified snapshot assertion')
            execution = 'not-run' if sha is None else {'pass': 'pass', 'fail': 'mismatch',
                        'policy-excluded': 'policy-excluded'}.get(status, 'indeterminate')
            require(case['ExecutionStatus'] == execution, 'execution/status/hash disagreement')
            indexed.append({'Id': case['Id'], 'Attributes': case['Attributes'],
                            'Citation': citation(case['Attributes'], target, productions),
                            'CuratedFixtureEvidence': curated(case, target, rules),
                            'Observation': {k: case[k] for k in ('Status', 'ExecutionStatus', 'InputSha256',
                                                               'CoverageStatus', 'CoverageReason', 'Reason')}})
        output.append({'Id': target, 'RecommendationUri': uri, 'SourceSha256': profile['SourceSha256'],
                       'Rules': [dict(r, ExplicitCitationIds=[c['Id'] for c in indexed
                                  if r['Kind'] == 'production' and r['Key'] in c['Citation']['ExactRuleKeys']],
                                  CuratedFixtureIds=[c['Id'] for c in indexed if any(
                                      e['Kind'] == r['Kind'] and e['Key'] == r['Key']
                                      for e in c['CuratedFixtureEvidence'])])
                                 for r in rules], 'Cases': indexed})
    return {'SchemaVersion': 1, 'Claim': 'Corpus citations and supplied matrix observations only; no conformance claim. '
            'Production citations do not establish WFC/VC/NSC evidence. Provenance flags are input assertions, '
            'not independent source/binary authentication. Shared execution is not independent rule testing.',
            'EngineIdentity': identity, 'ProcessingAxes': axes, 'Profiles': output}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('matrix', 'registry', 'output'):
        parser.add_argument('--' + name, required=True, type=Path)
    args = parser.parse_args()
    matrix, matrix_hash = load(args.matrix)
    registry, registry_hash = load(args.registry)
    report = build(matrix, registry)
    report['Inputs'] = {'MatrixSha256': matrix_hash, 'RegistrySha256': registry_hash}
    raw = encode(report) + b'\n'
    require(len(raw) <= OUTPUT_LIMIT, 'output size limit')
    with args.output.open('xb') as stream:
        stream.write(raw)


if __name__ == '__main__':
    try:
        main()
    except (ValueError, KeyError, TypeError, OSError, RecursionError) as error:
        raise SystemExit('rule-index: ' + str(error)[:300])
