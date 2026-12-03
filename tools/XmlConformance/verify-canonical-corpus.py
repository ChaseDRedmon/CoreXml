#!/usr/bin/env python3
"""Offline opt-in original Second Form coverage. Never builds or extracts."""
import argparse
import importlib.util
from collections import Counter
import hashlib
import io
import json
from pathlib import Path
import subprocess
import os
import resource
import signal
import sys
from urllib.parse import urljoin
import xml.parsers.expat as expat
import zipfile

# Load only the trusted repository helper, including under Python -I -S -B.
_routing_spec = importlib.util.spec_from_file_location('reader_routing', Path(__file__).resolve().with_name('reader-routing.py'))
routing = importlib.util.module_from_spec(_routing_spec)
_routing_spec.loader.exec_module(routing)

ARCHIVE = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
LIMIT = 64 * 1024 * 1024
OUTPUT_LIMIT = 256 * 1024 * 1024
ELIGIBLE_DIGEST = '3ab9ed015507911a0f8af59635dbfcfa3a154ed30ba562227f5f7829d295d310'
PROFILE = 'Experimental decoded Stream XML1.0 internal-DTD Second Canonical Form subset; finite notation identifiers, no parameter references/external IO; not certification'
OVERLAY_BASELINE = '0054ebf2fd13167a980611c8646d4b26a88a611d5b1d4ca0c9247d0f37953beb'


def validate_selection(inventory, selected):
    require(sum(r['Attributes'].get('TYPE') == 'valid' and bool(r['Attributes'].get('OUTPUT'))
                for r in inventory) == 366, 'original OUTPUT population drift')
    ids = [r['Id'] for r in selected]
    require(len(ids) == 227 and digest(('\n'.join(ids) + '\n').encode()) == ELIGIBLE_DIGEST,
            'eligible ordered selection drift')


def validate_comparison(result):
    expected, actual = result['Expected'], result['Actual']
    difference = result['FirstDifferingByte']
    if result['Status'] == 'pass':
        require(actual == expected and actual is not None and difference is None,
                'forged pass metadata')
    elif result['Status'] == 'mismatch':
        require(isinstance(actual, dict) and set(actual) == {'Length', 'Sha256'} and actual != expected and
                type(actual.get('Length')) is int and actual['Length'] >= 0 and
                isinstance(actual.get('Sha256'), str) and len(actual['Sha256']) == 64 and
                all(c in '0123456789abcdef' for c in actual['Sha256']) and
                type(difference) is int and 0 <= difference <= min(actual['Length'], expected['Length']) and
                (difference < min(actual['Length'], expected['Length']) or actual['Length'] != expected['Length']),
                'inconsistent mismatch metadata')
    else:
        require(actual is None and difference is None, 'unexpected comparison metadata')


def require(value, message):
    if not value:
        raise RuntimeError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read(path):
    with open(path, 'rb') as stream:
        data = stream.read(LIMIT + 1)
    require(len(data) <= LIMIT, 'file exceeds 64 MiB')
    return data


def identity(data):
    return {'Length': len(data), 'Sha256': digest(data)}


def catalog(archive):
    # Only the authenticated, fixed archive reaches Expat. No filesystem/network resolver.
    records, bases = [], ['file:///xmlconf/xmlconf.xml']

    def start(name, attrs):
        bases.append(urljoin(bases[-1], attrs.get('xml:base', '')))
        if name == 'TEST':
            records.append({'Id': attrs['ID'], 'Attributes': dict(attrs),
                            'InputMember': member(bases[-1], attrs.get('URI', '')),
                            'ExpectedMember': member(bases[-1], attrs.get('OUTPUT', ''))})

    def member(base, relative):
        if not relative:
            return None
        uri = urljoin(base, relative)
        require(uri.startswith('file:///xmlconf/') and '?' not in uri and '#' not in uri,
                'nonlocal original catalog URI')
        return uri[len('file:///'):]

    def configure(parser, source):
        parser.SetBase('file:///' + source)
        parser.StartElementHandler = start
        parser.EndElementHandler = lambda name: bases.pop()
        parser.SetParamEntityParsing(expat.XML_PARAM_ENTITY_PARSING_ALWAYS)

        def external(context, base, system, public):
            path = member(base, system)
            child = parser.ExternalEntityParserCreate(context)
            configure(child, path)
            child.Parse(archive.read(path), True)
            return 1
        parser.ExternalEntityRefHandler = external

    parser = expat.ParserCreate()
    configure(parser, 'xmlconf/xmlconf.xml')
    parser.Parse(archive.read('xmlconf/xmlconf.xml'), True)
    require(len(records) == 2585 and len({r['Id'] for r in records}) == 2585,
            'original ordered inventory drift')
    return records


def main():
    p = argparse.ArgumentParser(description=__doc__)
    for name in ('archive', 'baseline-report', 'overlay', 'manifest', 'tool', 'output'):
        p.add_argument('--' + name, required=True, type=Path)
    p.add_argument('--batch-size', type=int, default=32)
    p.add_argument('--timeout', type=int, default=120)
    args = p.parse_args()
    require(1 <= args.batch_size <= 32 and 1 <= args.timeout <= 600, 'invalid bounds')
    require(sys.platform == 'linux', 'bounded execution requires Linux process groups and RLIMIT_FSIZE')
    raw = read(args.archive)
    require(digest(raw) == ARCHIVE, 'archive pin mismatch')
    baseline_bytes = read(args.baseline_report)
    require(digest(baseline_bytes) == OVERLAY_BASELINE, 'overlay historical report pin mismatch')
    archive = zipfile.ZipFile(io.BytesIO(raw))
    require(len(archive.infolist()) == 3697, 'archive layout drift')
    inventory = catalog(archive)
    args.output.mkdir(parents=True, exist_ok=False)
    manifest = args.manifest.resolve()
    tool = args.tool.resolve()
    overlay = args.overlay.resolve()

    manifest_identity = identity(read(manifest))
    require(manifest_identity == identity(archive.read('xmlconf/xmlconf.xml')), 'manifest archive mismatch')
    overlay_bytes = read(overlay)
    require(digest(overlay_bytes) == 'c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f',
            'unapproved overlay')
    overlay_correction = json.loads(overlay_bytes)
    applied_overlay = {'Correction': overlay_correction,
                       'CaseIds': ['hst-bh-%03d' % i for i in range(1, 7)] +
                                  ['hst-lhs-%03d' % i for i in range(7, 10)]}
    consumed = 0

    def run(name, options):
        nonlocal consumed
        cap = min(LIMIT, (OUTPUT_LIMIT - consumed) // 3)
        require(cap > 0, 'cumulative child output limit exceeded')

        def limits():
            resource.setrlimit(resource.RLIMIT_FSIZE, (cap, cap))
        report = args.output / (name + '.json')
        command = ['dotnet', str(tool), *options[:1], str(manifest), str(report),
                   '--overlay', str(overlay), *options[1:]]
        (args.output / (name + '.argv.json')).write_text(json.dumps(command))
        with (args.output / (name + '.stdout')).open('xb') as stdout, \
                (args.output / (name + '.stderr')).open('xb') as stderr:
            process = subprocess.Popen(command, stdout=stdout, stderr=stderr,
                                       start_new_session=True, preexec_fn=limits)
            try:
                code = process.wait(timeout=args.timeout)
            finally:
                # Kill remaining descendants even when the direct child exited successfully.
                try:
                    os.killpg(process.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                process.wait()
        (args.output / (name + '.exit.json')).write_text(json.dumps(code))
        files = [report, args.output / (name + '.stdout'), args.output / (name + '.stderr')]
        consumed += sum(f.stat().st_size for f in files if f.exists())
        require(consumed <= OUTPUT_LIMIT, 'cumulative child output limit exceeded')
        require(code in (0, 1), name + ': process/input error (no retry)')
        data = json.loads(read(report))
        require(data['Manifest'] == str(manifest) and data['AppliedOverlay'] == applied_overlay,
                'report manifest/overlay mismatch')
        if options[0] == '--canonical-dtd':
            require(data['Profile'] == PROFILE and data['ManifestIdentity'] == manifest_identity,
                    'canonical report profile/manifest mismatch')
        else:
            if routing.matrix(data, 'inventory'):
                require(data['Engine'] == 'none-inventory-only' and data['Transport'] == 'none' and
                        data['BehaviorSelection'] == 'inventory' and data['SelectedCases'] == [] and
                        type(data['Executions']) is int and data['Executions'] == 0 and
                        data['ProcessingAxes']['Dtd'] == 'not-run' and
                        data['ProcessingAxes']['Transport'] == 'none', 'reference must be inventory without execution')
                require(all(data.get(key) is None for key in ('OptionalEncodingProbe', 'InternalDtdValidityProbe')),
                        'reference inventory contains supplementary execution evidence')
                for matrix in data['Rows']:
                    for row in matrix['Results']:
                        require(row['InputSha256'] is None and row['ExecutionStatus'] == 'not-run' and
                                row.get('ProductionEvaluation') is None and row.get('EventEvaluation') is None,
                                'reference inventory contains execution evidence')
            require(data['Mode'] == 'edition-matrix' and data['ManifestSha256'] == manifest_identity['Sha256'] and
                    data['Baseline']['HistoricalIdentity']['ReportSha256'] == OVERLAY_BASELINE,
                    'reference scenario mismatch')
        return data, code

    reference, _ = run('reference', ['--edition-matrix', '--archive', str(args.archive.resolve()),
                                   '--baseline-report', str(args.baseline_report.resolve())])
    require(reference['Baseline']['IdentityVerified'] is True and
            reference['Provenance']['SelectedSnapshotVerified'] is True and
            reference['Provenance']['ArchiveSha256'] == ARCHIVE, 'unverified reference')
    rows = [r for r in reference['Rows'] if r['Profile']['Id'] == 'XML10-ed5']
    require(len(rows) == 1 and rows[0]['Profile']['ProcessingCombination'] == 'XML10-ed5/NS10-ed3',
            'reference profile mismatch')
    cases = rows[0]['Results']
    require([r['Id'] for r in cases] == [r['Id'] for r in inventory], 'reference IDs drift')
    selected = []
    for original, case in zip(inventory, cases):
        attrs = original['Attributes']
        require(case['Attributes'] == attrs, original['Id'] + ': original effective attributes drift')
        reasons = []
        if attrs.get('TYPE') != 'valid':
            reasons.append('noneligible-type')
        if not attrs.get('OUTPUT'):
            reasons.append('missing-output')
        if attrs.get('OUTPUT3'):
            reasons.append('output3-not-evaluated')
        require(case['CoverageStatus'] in {'applicable', 'not-applicable', 'optional', 'policy-excluded', 'unresolved'},
                'unknown coverage status')
        if case['CoverageStatus'] != 'applicable':
            reasons.append(case['CoverageStatus'] + ': ' + case['CoverageReason'])
        eligible = attrs.get('TYPE') == 'valid' and bool(attrs.get('OUTPUT')) and case['CoverageStatus'] == 'applicable'
        original.update(Eligible=eligible, Reasons=reasons, Status='not-evaluated')
        if eligible:
            selected.append(original)
    validate_selection(inventory, selected)
    # Persist selection before any canonical execution, including every excluded original.
    (args.output / 'inventory.json').write_text(json.dumps(inventory, indent=2))
    for offset in range(0, len(selected), args.batch_size):
        batch = selected[offset:offset + args.batch_size]
        options = ['--canonical-dtd']
        for row in batch:
            options += ['--case', row['Id'], 'OUTPUT']
        report, code = run('batch-%04d' % (offset // args.batch_size), options)
        results = report['Results']
        require([(r['Id'], r['Attribute']) for r in results] == [(r['Id'], 'OUTPUT') for r in batch], 'returned selections differ')
        require(code == (0 if all(r['Status'] == 'pass' for r in results) else 1), 'exit/status disagreement')
        for original, result in zip(batch, results):
            # Golden member names originate only in the original catalog, NEVER returned paths.
            for field, key in [('Input', 'InputMember'), ('Expected', 'ExpectedMember')]:
                golden = original[key]
                require(golden in archive.namelist(), 'missing original archive member: ' + str(golden))
                require(result[field] == identity(archive.read(golden)), original['Id'] + ': ' + field + ' archive identity mismatch')
            require(result['Attributes'] == original['Attributes'], 'returned effective attributes differ')
            for returned, key in [('InputPath', 'InputMember'), ('ExpectedPath', 'ExpectedMember')]:
                expected_path = manifest.parent / original[key].removeprefix('xmlconf/')
                require(result[returned] == str(expected_path), 'returned physical path differs from original catalog')
            status = result['Status']
            require(status in {'pass', 'mismatch', 'unsupported', 'resource-limit', 'parse-error', 'invalid-input', 'invalid-selection'}, 'unknown result status')
            validate_comparison(result)
            original.update(Status=status, Detail=result['Detail'])
    counts = dict(Counter(r['Status'] for r in inventory))
    summary = {'ArchiveSha256': ARCHIVE, 'Targets': len(selected), 'Counts': counts,
               'Scope': 'Original Second Form OUTPUT only; unsupported/errors/mismatches are not passes; no certification.',
               'Errors': sum(counts.get(s, 0) for s in ('parse-error', 'invalid-input', 'invalid-selection')),
               'Mismatches': counts.get('mismatch', 0),
               'NonEvaluated': sum(counts.get(s, 0) for s in ('not-evaluated', 'unsupported', 'resource-limit')),
               'Inventory': inventory}
    (args.output / 'summary.json').write_text(json.dumps(summary, indent=2))
    return 0 if all(r['Status'] == 'pass' for r in selected) else 1


if __name__ == '__main__':
    raise SystemExit(main())
