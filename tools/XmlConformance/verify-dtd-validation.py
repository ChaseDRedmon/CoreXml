#!/usr/bin/env python3
"""Opt-in finite compiled-CLI regression; standard library only.

Run with Python isolation (no SDK/build/download is performed):
  python3 -I verify-dtd-validation.py --host /absolute/dotnet \
    --dll /absolute/XmlConformance.dll --zip /absolute/original.zip \
    --evidence /absolute/new-evidence-directory

Only run against a trusted, previously compiled CLI. The synthetic HTTPS URIs
in its reports are resolver identities, not permission to access the network.
This is a finite tool regression, not XML certification or a production test.
"""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import zipfile

ARCHIVE_HASH = 'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb'
PINS = (
    ('valid-sa-078', 'xmlconf/xmltest/valid/sa/078.xml', 100,
     '7c3d10a81827dd1b76f1b03b0b0fcbcfc6a3127bd1786ad0471f76d9db8202d3'),
    ('o-p08fail1', 'xmlconf/oasis/p08fail1.xml', 187,
     '1109ee86b5a0766b850842566d6714b72fc72bd785526fe45440c4cbfb8c3244'),
    ('valid-ext-sa-001', 'xmlconf/xmltest/valid/ext-sa/001.xml', 93,
     '4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f'),
    ('valid-ext-sa-001', 'xmlconf/xmltest/valid/ext-sa/001.ent', 6,
     '88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142'),
)


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def result(row, identity, expected, errors=0, classification='schema-validity'):
    for key, value in dict(Id=identity, Expected=expected, Status='pass',
                           Stage='complete', Classification=classification,
                           Eof=True, ValidityErrors=errors, Detail='').items():
        require(type(row[key]) is type(value) and row[key] == value,
                f'{identity}: {key}: {row[key]!r} != {value!r}')
    diagnostics = row['Diagnostics']
    require(len(diagnostics) == errors, f'{identity}: diagnostic count')
    for diagnostic in diagnostics:
        require(diagnostic['Severity'] == 'Error' and diagnostic['Message']
                and diagnostic['Line'] > 0 and diagnostic['Position'] > 0,
                f'{identity}: validity error diagnostic')


def main():
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in ('host', 'dll', 'zip', 'evidence'):
        parser.add_argument('--' + name, required=True, type=Path)
    args = parser.parse_args()
    require(sys.flags.isolated, 'Run with python3 -I (isolated mode).')
    for name in ('host', 'dll', 'zip'):
        path = getattr(args, name)
        require(path.is_absolute() and path.is_file(), f'--{name}: absolute existing file required')
    require(args.evidence.is_absolute(), '--evidence must be absolute')
    # Refuse stale evidence before any CLI invocation; never reuse or overwrite it.
    args.evidence.mkdir(parents=False, exist_ok=False)
    evidence = args.evidence
    require(args.zip.stat().st_size == 1574648, 'Pinned archive length mismatch')
    archive = args.zip.read_bytes()
    require(digest(archive) == ARCHIVE_HASH, 'Pinned archive SHA-256 mismatch')
    authentication = []
    with zipfile.ZipFile(args.zip) as source:
        for identity, member, length, sha in PINS:
            require(source.namelist().count(member) == 1, f'Duplicate/missing {member}')
            require(source.getinfo(member).file_size == length, f'Length: {member}')
            data = source.read(member)
            require(len(data) == length and digest(data) == sha, f'Pin: {member}')
            authentication.append(dict(Case=identity, Member=member, Bytes=length, Sha256=sha))
            if identity == 'o-p08fail1':
                require(data.count(b'att=""') == 1, 'Repair target not unique')
                repaired_hash = digest(data.replace(b'att=""', b'att="token"'))

    def run(label, zip_path, report, expected_exit, parse_report=True):
        command = [str(args.host), str(args.dll), '--validate-dtd', str(zip_path), str(report)]
        receipt = dict(Command=command, TimeoutSeconds=60)
        try:
            with (evidence / (label + '.stdout')).open('xb') as out, \
                    (evidence / (label + '.stderr')).open('xb') as err:
                completed = subprocess.run(command, cwd=evidence, stdin=subprocess.DEVNULL,
                                           stdout=out, stderr=err, timeout=60, check=False)
            receipt['ExitCode'] = completed.returncode
        except subprocess.TimeoutExpired:
            receipt['TimedOut'] = True
            raise
        finally:
            (evidence / (label + '.command.json')).write_text(json.dumps(receipt, indent=2) + '\n')
        require(completed.returncode == expected_exit, f'{label}: exit {completed.returncode}')
        require(report.stat().st_size <= 4 * 1024 * 1024, f'{label}: oversized report')
        return json.loads(report.read_bytes()) if parse_report else None

    report_path = evidence / 'validation.json'
    report = run('validation', args.zip, report_path, 0)
    for key, value in dict(Mode='finite-pinned-dtd-validation', Stage='complete',
                           Failure=None, FailureClassification=None, Authenticated=True,
                           ArchiveSha256=ARCHIVE_HASH, Authentication=authentication).items():
        require(report[key] == value, f'report: {key}')
    rows = report['Results']
    require([r['Id'] for r in rows] == [p[0] for p in PINS[:3]], 'Exact ordered three-case set')
    for row, expected in zip(rows, ('valid', 'invalid', 'valid')):
        result(row, row['Id'], expected, int(expected == 'invalid'))
    require(rows[0]['Controls'] is None and rows[2]['Controls'] is None, 'Unexpected controls')
    controls = rows[1]['Controls']
    require(controls['Repair'] == 'Only att="" -> att="token"; derived bytes, not a corpus member'
            and controls['RepairedSha256'] == repaired_hash, 'Exact single-rule repair')
    result(controls['Syntax'], 'o-p08fail1', 'valid', classification='nonvalidating-syntax')
    result(controls['Repaired'], 'o-p08fail1', 'valid')
    require(controls['Syntax']['Controls'] is None and controls['Repaired']['Controls'] is None,
            'Unexpected nested controls')
    for row in (rows[0], rows[1], controls['Syntax'], controls['Repaired']):
        require(row['Requests'] == [], f"{row['Id']}: unexpected resolver requests")
    require(rows[2]['Requests'] == [dict(
        Uri='https://dtd-fixture-2.invalid/xmlconf/xmltest/valid/ext-sa/001.ent',
        Status='served-authenticated-bytes', Bytes=6, Sha256=PINS[3][3])],
        'Exact six-byte dependency request/digest; no other requests')

    # Independent literals, not historical OUTPUT3 or renderer-generated expectations.
    for row, expected, sha in (
        (rows[0], b'<doc a="v"></doc>',
         '7c3555c6e03c044543f3edef4db41e5e322b18ff1b13dcf6037e751cd38ca7f5'),
        (rows[2], b'<doc>Data&#10;</doc>',
         '592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c'),
    ):
        require(digest(expected) == sha, 'Independent Third Form literal hash')
        require(row['ThirdForm'] == dict(
            Classification='actual-third-form-utf8',
            Detail='Bounded finite subset only; not compared to OUTPUT3.',
            Utf8Base64=base64.b64encode(expected).decode('ascii'),
            Sha256=sha, Bytes=len(expected)), f"{row['Id']}: exact Third Form bytes/hash")
    for row in (rows[1], controls['Syntax'], controls['Repaired']):
        require(row['ThirdForm'] == dict(
            Classification='excluded',
            Detail='Finite authenticated valid originals only; no OUTPUT3 comparison or validity effect.',
            Utf8Base64=None, Sha256=None, Bytes=None),
            f"{row['Id']}: invalid/derived Third Form must be excluded")

    # A one-byte archive drift must fail authentication, before any XML validation.
    drift_path = evidence / 'drift.zip'
    drift_path.write_bytes(archive[:-1] + bytes([archive[-1] ^ 1]))
    drift = run('drift', drift_path, evidence / 'drift.json', 1)
    for key, value in dict(Mode='finite-pinned-dtd-validation', Stage='archive-authentication',
                           Failure='Archive SHA-256 mismatch.', FailureClassification='harness',
                           Authenticated=False, Authentication=[], Results=[]).items():
        require(drift[key] == value, f'drift: {key} (no validation permitted)')

    existing = evidence / 'existing-report.json'
    before = b'Existing report sentinel: must not be overwritten.\n'
    existing.write_bytes(before)
    run('existing-report', args.zip, existing, 2, parse_report=False)
    require(existing.read_bytes() == before, 'Existing report was overwritten')
    print('PASS: finite compiled --validate-dtd regression; evidence: ' + str(evidence))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, RuntimeError,
            subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        sys.exit(1)
