#!/usr/bin/env python3
"""Project one qualified historical validity witness, never execute its XML."""
import argparse
from collections import Counter, defaultdict
import hashlib
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
HEAD = '453d668a43e9bfb4a02110a83d2447814c0f5a92'
REPORT_SHA = '19b081f48357547f493216f3358d40a98517bdd25af4b1aa68a8161bb49298df'
RECEIPT_SHA = '5874d6be0f9501a26f66cffc8522d4d8a6ea3462e1b57e184c13b58e6002f5eb'
PROFILES = {
    'Fourth': ('XML10-ed4', '1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace'),
    'Fifth': ('XML10-ed5', '2f155711b3a5bd3a06bbc5350740ec852f8bd71c5ae8bbc7ddd99c1735da0a77'),
}
# Literal first diagnostics, not a mapping from accompanying citations.
DIRECT = {
    'vc-roottype': ('RootElementType', 8),
    'vc-check-rmd': ('StandaloneDocumentDeclaration', 24),
    'elementvalid': ('ElementValid', 40),
    'ValueType': ('AttributeValueType', 28),
    'EDUnique': ('UniqueElementTypeDeclaration', 4),
    'vc-MixedChildrenUnique': ('NoDuplicateTypes', 4),
    'id': ('ID', 4),
    'one-id-per-el': ('OneIDperElementType', 4),
    'id-default': ('IDAttributeDefault', 4),
    'idref': ('IDREF', 12),
    'entname': ('EntityName', 20),
    'notatn': ('NotationAttributes', 8),
    'OneNotationPer': ('OneNotationPerElementType', 4),
    'NoNotationEmpty': ('NoNotationonEmptyElement', 4),
    'NoDuplicateTokens': ('NoDuplicateTokens', 4),
    'enum': ('Enumeration', 4),
    'RequiredAttr': ('RequiredAttribute', 4),
    'FixedAttr': ('FixedAttributeDefault', 8),
    'not-declared': ('NotationDeclared', 16),
    'UniqueNotationName': ('UniqueNotationName', 4),
}
# The shared diagnostic requires fixture-specific attribution. These links
# overlap ValueType; never sum per-rule row counts as independent observations.
SHARED = {
    'id': {'attribute.id.lexical'},
    'nmtok': {'attribute.nmtoken.invalid', 'attribute.nmtokens.empty'},
    'defattrvalid': {'unused.entity.lexical-invalid', 'unused.idref.lexical-invalid', 'unused.nmtoken.invalid'},
}
OTHER = {
    'vc-PEinMarkupDecl': 'bounded-structural-positive',
    'vc-PEinGroup': 'structural-prior-decision-no-package-row',
    'condsec-nesting': 'excluded-conditional-sections',
    'vc-entdeclared': 'separate-E13-incomplete-invalid-no-package-row',
}
DECISIONS = {
    'ProcessorClosure': '1a308b22a06edc4158356278382f4189d1794703b9edcc455f78b5eb8f3ad942',
    'PENesting': 'c3d1f5b5b7c624f73e47349e01953f7f9bca894089ad8d178aa5d2491ca8eaa2',
    'E13ProcessorObligations': 'e7157cb1ad7f51b1b7c83c43292deded462af5a37321bc22614070072b9421c2',
}
AXES = {(edition, transport, cap) for edition in PROFILES
        for transport in ('TextReader', 'UTF8Stream') for cap in (None, 1)}
TOTALS = {'Valid': 264, 'Invalid': 212, 'Incomplete': 12, 'XmlProcessingException': 4}


def require(test, message):
    if not test:
        raise ValueError(message)


def pinned(path, digest):
    data = path.read_bytes()
    require(hashlib.sha256(data).hexdigest() == digest, f'{path.name}: unexpected digest')
    return json.loads(data)


def project(report, receipt, registry):
    for source in (report, receipt):
        require(source['qualifiedRevision'] == HEAD and source['fixtureCount'] == 123
                and source['observationCount'] == 984 and source['completeNormativeMatches'] == 952
                and source['nonNormativeMatches'] == 32, 'unexpected witness identity/counts')
    require(report['schema'] == 'stx-finite-dual-edition-internal-dtd-v1'
            and report['mismatches'] == 0 and report['contractMatched'] is True,
            'unexpected witness schema or mismatches')
    rows = []
    axes = defaultdict(set)
    for index, row in enumerate(report['observations']):
        fixture = row['fixtureId']
        axis = (row['edition'], row['transport'], row['readCap'])
        require(axis in AXES and axis not in axes[fixture], 'unexpected or duplicate axis')
        axes[fixture].add(axis)
        expected, actual, exception = row['expected'], row['actual'], row['exception']
        outcome = expected['Outcome']
        complete = outcome in ('Valid', 'Invalid')
        require(row['matched'] is True and not row['differences'], 'unmatched observation')
        require(row['classification'] == ('FiniteCompleteLiteralMatch' if complete else
                                          'ContractOnly_NotNormativePass'), 'unexpected classification')
        if outcome == 'XmlProcessingException':
            require(actual is None and exception['type'] == 'System.Text.Xml.XmlProcessingException'
                    and all(expected[k] is None for k in ('Rule', 'ReachedEndOfFile', 'IsComplete')),
                    'unexpected syntax control')
            observed = {'Outcome': outcome, 'ExceptionType': exception['type'],
                        'Line': exception['line'], 'Column': exception['column']}
        else:
            require(outcome in TOTALS and exception is None and actual['Validity'] == outcome
                    and actual['ReachedEndOfFile'] is True and actual['IsComplete'] is complete,
                    'unexpected validity/EOF/completeness')
            for key in ('ReachedEndOfFile', 'IsComplete', 'DocumentTypeName', 'Standalone', 'Rule'):
                require(actual[key] == expected[key], f'expected/actual mismatch: {key}')
            for key, field in (('Line', 'LineNumber'), ('Column', 'LinePosition')):
                require(expected[key] is None or expected[key] == actual[field], 'coordinate mismatch')
            require((outcome == 'Invalid' and isinstance(actual['Rule'], str)
                     and actual['LineNumber'] > 0 and actual['LinePosition'] > 0)
                    or (outcome != 'Invalid' and actual['Rule'] is None), 'unexpected diagnostic')
            observed = dict(Outcome=actual['Validity'], ReachedEndOfFile=actual['ReachedEndOfFile'],
                            IsComplete=actual['IsComplete'], Rule=actual['Rule'],
                            Line=actual['LineNumber'], Column=actual['LinePosition'])
        # Explicit allowlist: never copy XML, diagnostic messages, metadata values or paths.
        rows.append(dict(Row=index, Fixture=fixture, Edition=axis[0], Transport=axis[1],
                         ReadCap=axis[2], Expected={k: expected[k] for k in ('Outcome', 'ReachedEndOfFile',
                         'IsComplete', 'Rule', 'Line', 'Column')}, Actual=observed,
                         Classification=row['classification'], Citations=row['citations']))
    require(len(rows) == 984 and len(axes) == 123 and all(a == AXES for a in axes.values()),
            'missing fixture or axis')
    profiles = []
    for edition, (profile_id, digest) in PROFILES.items():
        profile, = (p for p in registry['Profiles'] if p['Id'] == profile_id)
        require(hashlib.sha256(json.dumps(profile, sort_keys=True, separators=(',', ':')).encode()).hexdigest()
                == digest, 'unexpected dated registry profile')
        subset = [r for r in rows if r['Edition'] == edition]
        require(Counter(r['Actual']['Outcome'] for r in subset) == TOTALS, 'unexpected edition totals')
        uri = profile['RecommendationUri'].rstrip('/')
        require(all(c.split('#')[0].rstrip('/') == uri for r in subset for c in r['Citations']),
                'citation edition mismatch')
        invalid = [r for r in subset if r['Actual']['Outcome'] == 'Invalid']
        counts = Counter(r['Actual']['Rule'] for r in invalid)
        require(counts == dict([*DIRECT.values(), ('DeterministicContentModel', 4)]),
                'unexpected first diagnostic counts')
        rules = []
        for rule in profile['Rules']:
            if rule['Kind'] != 'VC':
                continue
            key = rule['Key']
            selected = [r for r in invalid if key in DIRECT and r['Actual']['Rule'] == DIRECT[key][0]
                        or r['Actual']['Rule'] == 'AttributeValueType' and r['Fixture'] in SHARED.get(key, ())]
            if key in OTHER:
                disposition = OTHER[key]
                if key == 'vc-PEinMarkupDecl':
                    selected = [r for r in subset if r['Fixture'] == 'pe.one-level.no'
                                and r['Actual']['Outcome'] == 'Valid']
                    require(len(selected) == 4, 'missing structural positive')
            else:
                disposition = 'representative-complete-invalid'
                require(len(selected) == (DIRECT[key][1] if key in DIRECT else 0) + 4 * len(SHARED.get(key, ())),
                        'unexpected fixture-specific attribution')
            require(all(any(c.endswith('#' + key) for c in r['Citations']) for r in selected),
                    'missing attributed citation')
            rules.append(dict(**rule, Disposition=disposition, Rows=[r['Row'] for r in selected]))
        require(len(rules) == 26 and {r['Key'] for r in rules} == DIRECT.keys() | SHARED.keys() | OTHER.keys(),
                'unexpected named VC inventory')
        profiles.append(dict(Id=profile_id, RecommendationUri=profile['RecommendationUri'],
                             SourceSha256=profile['SourceSha256'], Counts=TOTALS, Rules=rules,
                             Determinism=dict(Anchor='sec-element-content', Rows=[r['Row'] for r in invalid
                                             if r['Actual']['Rule'] == 'DeterministicContentModel'])))
    return dict(Schema='stx-sealed-validity-index-v1', QualifiedRevision=HEAD,
                ReportSha256=REPORT_SHA, ReceiptSha256=RECEIPT_SHA, PriorDecisionSha256=DECISIONS,
                Scope='Historical finite literal matches; no unrestricted validity or current runtime qualification. '
                      'Row offsets are zero-based. Shared rule links overlap. TextReader is decoded input, not byte evidence.',
                Profiles=profiles, Observations=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('report', type=Path)
    parser.add_argument('receipt', type=Path)
    parser.add_argument('--output', type=Path, help='create new projection; default checks tracked artifact')
    args = parser.parse_args()
    try:
        projection = project(pinned(args.report, REPORT_SHA), pinned(args.receipt, RECEIPT_SHA),
                             json.loads((HERE / 'rules/registry.json').read_bytes()))
        if args.output:
            with args.output.open('x', encoding='utf-8') as file:
                # Preserve readable rule metadata and one compact record per source row.
                rows = projection.pop('Observations')
                file.write(json.dumps(projection, indent=2)[:-2] + ',\n  "Observations": [\n')
                file.write(',\n'.join('    ' + json.dumps(row, separators=(',', ':')) for row in rows))
                file.write('\n  ]\n}\n')
        else:
            require(projection == json.loads((HERE / 'rules/sealed-validity-453d668.json').read_bytes()),
                    'tracked projection differs from sealed witness')
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.exit(2, f'{error}\n')
    print('Verified 984 historical observations; 26 named VC dispositions per edition.')


if __name__ == '__main__':
    main()
