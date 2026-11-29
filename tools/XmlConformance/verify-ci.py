#!/usr/bin/env python3
"""Offline bounded CI smoke; reuse the existing Release solution build."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

# Independently computed from retained historical raw/overlay reports, not CI output.
HISTORICAL_METADATA_SHA256 = '378392b2f3210b545c266c0f45321b945713aaaa721fd8d4f94573b805979da8'
SELECTED = ['valid-sa-001', 'not-wf-sa-001',
            'rmt-ns-e1.0-13a', 'rmt-ns-e1.0-13b', 'rmt-ns-e1.0-13c',
            'not-wf-sa-140', 'not-wf-sa-081']
PROFILES = ['XML10-ed1', 'XML10-ed2', 'XML10-ed3', 'XML10-ed4', 'XML10-ed5',
            'XML11-ed1', 'XML11-ed2', 'NS10-ed1', 'NS10-ed2', 'NS10-ed3', 'NS11-ed1', 'NS11-ed2']
RECOMMENDATIONS = [
    '1998/REC-xml-19980210', '2000/REC-xml-20001006', '2004/REC-xml-20040204/',
    '2006/REC-xml-20060816/', '2008/REC-xml-20081126/',
    '2004/REC-xml11-20040204/', '2006/REC-xml11-20060816/',
    '1999/REC-xml-names-19990114/', '2006/REC-xml-names-20060816/',
    '2009/REC-xml-names-20091208/', '2004/REC-xml-names11-20040204/',
    '2006/REC-xml-names11-20060816/']


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def metadata_fingerprint(results):
    return hashlib.sha256(json.dumps(
        [{'Id': c['Id'], 'Attributes': c['Attributes']} for c in results],
        sort_keys=True, separators=(',', ':')).encode()).hexdigest()


def expected_coverage(profile, case):
    namespace = profile.startswith('NS')
    if case in SELECTED[2:5]:
        return 'applicable' if namespace else 'not-applicable'
    if namespace:
        return 'not-applicable'
    return {'not-wf-sa-140': 'unresolved', 'not-wf-sa-081': 'policy-excluded'}.get(case, 'applicable')


def main():
    require(len(sys.argv) == 2, 'usage: python3 tools/XmlConformance/verify-ci.py NEW_OUTPUT_DIRECTORY')
    output = Path(sys.argv[1])
    output.mkdir(parents=True, exist_ok=False)
    manifest = Path('corpus/w3c-20130923/xmlconf/xmlconf.xml').resolve()
    overlay = Path('tools/XmlConformance/overlays/w3c-20130923-paths.json')
    tool = Path('tools/XmlConformance/bin/Release/net10.0/XmlConformance.dll')
    require(tool.is_file(), 'Build the Release solution first; this check never builds or fetches')
    require(manifest.is_file() and overlay.is_file(), 'Missing local corpus manifest/overlay')

    def run(name, execute=False):
        path = output / (name + '.json')
        command = ['dotnet', str(tool), '--edition-matrix', str(manifest), str(path),
                   '--overlay', str(overlay)]
        if execute:
            # Preserve the historical native-control provenance-rejection smoke;
            # normative candidate evidence has its own pinned-archive gate.
            command += ['--engine', 'production', '--production-native-reader',
                        *[arg for case in SELECTED for arg in ('--case', case)]]
        print(subprocess.list2cmdline(command), flush=True)
        result = subprocess.run(command, timeout=120, capture_output=True, text=True)
        (output / (name + '.log')).write_text(result.stdout + result.stderr)
        require(result.returncode in (0, 1), f'{name}: input/process failure {result.returncode}')
        report = json.loads(path.read_text())
        # This smoke runs the current binary, not an archived unmarked report.
        identity = report['EngineIdentity']
        require(identity['OwnedExceptionType'] == 'System.Text.Xml.XmlProcessingException',
                'Exact owned exception marker')
        require(identity['Engine'] == ('production' if execute else 'none-inventory-only'),
                'Exact smoke engine role')
        require([c['Role'] for c in [identity['Tool'], *identity['Components']]] ==
                (['XmlConformance', 'production-secure-wrapper', 'System.Xml-parser'] if execute else
                 ['XmlConformance']), 'Exact smoke component roles')
        require([r['Profile']['Id'] for r in report['Rows']] == PROFILES, 'Exact profile registry')
        require([r['Profile']['RecommendationUri'] for r in report['Rows']] ==
                ['https://www.w3.org/TR/' + uri for uri in RECOMMENDATIONS], 'Exact dated recommendations')
        require(not report['Baseline']['IdentityVerified'], 'CLI has no historical report supplied')
        require(not report['Provenance']['SelectedSnapshotVerified'], 'No archive supplied')
        executions = 0
        for row in report['Rows']:
            profile = row['Profile']['Id']
            results = row['Results']
            unsupported = profile.startswith(('XML11', 'NS11'))
            supported = profile in ('XML10-ed5', 'NS10-ed3')
            require(row['Profile']['Status'] == ('unsupported' if unsupported else 'unverified'), 'Profile status')
            require(row['Profile']['Availability'] == ('unsupported-deferred' if unsupported else
                    'supported-processing-combination' if supported else 'historical-no-selectable-mode'), 'Availability')
            require(len(results) == row['Total'] == 2585, 'Row size')
            require(metadata_fingerprint(results) == HISTORICAL_METADATA_SHA256,
                    f'{profile}: historical ordered ID/effective-attributes fingerprint drift')
            require([c['Ordinal'] for c in results] == list(range(1, 2586)), 'Ordered ordinals')
            require({c['Id'] for c in results}.issuperset(SELECTED), 'Missing fixed controls')
            for case in results:
                require(case['Status'] not in {'harness-error', 'fail', 'unverified'}, 'Error/mismatch/unverified')
                require(case['CoverageStatus'] in {'applicable', 'not-applicable', 'policy-excluded', 'optional', 'unresolved'}, 'Coverage')
                require(bool(case['Reason']) and bool(case['CoverageReason']), 'Missing attribution')
                selected = case['Id'] in SELECTED
                if selected:
                    require(case['CoverageStatus'] == expected_coverage(profile, case['Id']), 'Fixed coverage disposition drift')
                # Expected outcomes are fixed, never selected or inferred from actual coverage.
                should_execute = execute and ((profile == 'XML10-ed5' and case['Id'] in SELECTED[:2])
                                             or (profile == 'NS10-ed3' and case['Id'] in SELECTED[2:5]))
                if should_execute:
                    digest = case['InputSha256']
                    require(case['ExecutionStatus'] == case['Status'] == 'pass'
                            and isinstance(digest, str) and len(digest) == 64
                            and all(c in '0123456789abcdef' for c in digest), 'Fixed representative did not pass')
                    executions += 1
                else:
                    require(case['InputSha256'] is None and case['ExecutionStatus'] == 'not-run', 'Unexpected execution')
                    if selected:
                        coverage = expected_coverage(profile, case['Id'])
                        expected_status = 'not-evaluated' if execute and coverage == 'applicable' else coverage
                        require(case['Status'] == expected_status, 'Fixed non-execution disposition drift')
            require(row['Profile']['CompleteConformance'] == 'unverified', 'Certification overclaim')
        require(executions == (5 if execute else 0), 'Exact representative execution count')
        require(result.returncode == 0, f'{name}: nonzero exit')
        return executions

    run('inventory')
    executions = run('selected-production', execute=True)
    (output / 'scope.json').write_text(json.dumps({
        'historicalOrderedMetadataSha256': HISTORICAL_METADATA_SHA256,
        'scope': 'Historical native-control smoke: every row matches independently pinned historical ordered IDs/effective attributes; input hashes describe local consumed bytes, not archive-authenticated bytes. CLI historical/archive verification remains false.',
        'selectedIds': SELECTED, 'executedRowResults': executions}, indent=2) + '\n')
    print('Historical ordered metadata pin and bounded local native-control execution verified; archive authentication unverified.')


if __name__ == '__main__':
    main()
