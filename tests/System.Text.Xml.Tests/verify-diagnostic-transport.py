#!/usr/bin/env python3
"""Opt-in compiled CLI regression. No build/download is performed.

python3 -I verify-diagnostic-transport.py --host /absolute/dotnet \
  --dll /absolute/XmlConformance.dll --corpus /absolute/xmlconf \
  --zip /absolute/original.zip --overlay /absolute/w3c-20130923-paths.json \
  --evidence /absolute/new-directory

Run only at the coordinator-authorized gate against a trusted compiled CLI.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

PINS = {
    'not-wf-sa-102': ('xmltest/not-wf/sa/102.xml', 38, 'fb4b62a170914a0971cc71cb7a75a25d26880705fe07002472c77610b4222d72'),
    'o-p26fail1': ('oasis/p26fail1.xml', 32, 'bc7d5972546842d7af7b2690b120111dd05acd2fb6e735c79c21769d496bf48b'),
    'o-p26fail2': ('oasis/p26fail2.xml', 32, '26d605e9456b1a5cd9b76e0348c9b00a30489b8754564f33fbf4e32bde220097'),
    'rmt-ns-e1.0-13c': ('eduni/namespaces/errata-1e/NE13c.xml', 131, '16569bc38e866ff0c49d7c8534efac7193ff5f85dc7b0b4fde7663db8d73bcaa'),
}
FIELDS = {'Engine', 'Outcome', 'Category', 'ExceptionType', 'Code', 'HResult',
          'Message', 'Line', 'Column', 'SourceUri', 'EntityId'}
MATCH = ('Outcome', 'Category', 'Code', 'ExceptionType', 'Line', 'Column')
ENGINES = {'production-secure', 'decoded-experimental'}


def require(value, message):
    if not value:
        raise RuntimeError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def check_parity(baseline, report):
    require(len(report['Results']) == len(baseline['Results']), 'Selected result count')
    # Only the opt-in per-case TransportParity property may change the baseline.
    stripped = dict(report, Results=[{k: v for k, v in row.items() if k != 'TransportParity'}
                                     for row in report['Results']])
    require(stripped == baseline, 'Opt-in changed baseline report')
    for row in report['Results']:
        identity = row['Oracle']['Id']
        observations = {o['Engine']: o for o in row['Observations']}
        require(set(observations) == ENGINES and len(row['Observations']) == 2,
                identity + ': baseline engines')
        for observation in observations.values():
            require(set(observation) == FIELDS, identity + ': observation fields')
            require(observation['Outcome'] == 'normative-rejection-corroborated',
                    identity + ': normative rejection')
        parity = row['TransportParity']
        require(len(parity) == 4, identity + ': four extra rows')
        require({(p['Engine'], p['MaxReadSize']) for p in parity} ==
                {(e, size) for e in ENGINES for size in (1, 7)}, identity + ': exact transports')
        for p in parity:
            require(set(p) == {'Engine', 'MaxReadSize', 'BytesDelivered', 'ReadCalls',
                               'Observation', 'MatchesBaseline'}, identity + ': parity fields')
            require(type(p['BytesDelivered']) is int and
                    0 < p['BytesDelivered'] <= PINS[identity][1], identity + ': delivered bytes')
            require(type(p['ReadCalls']) is int and p['ReadCalls'] > 0, identity + ': read calls')
            require(p['ReadCalls'] * p['MaxReadSize'] >= p['BytesDelivered'],
                    identity + ': physical read bound')
            if p['MaxReadSize'] == 1:
                require(p['BytesDelivered'] > 1 and p['ReadCalls'] >= p['BytesDelivered'],
                        identity + ': physical one-byte evidence')
            actual = p['Observation']
            expected = observations[p['Engine']]
            require(set(actual) == FIELDS and actual['Engine'] == p['Engine'],
                    identity + ': same observation schema/engine')
            matches = all(actual[k] == expected[k] for k in MATCH)
            require(type(p['MatchesBaseline']) is bool and p['MatchesBaseline'] == matches
                    and matches, identity + ': outcome/category/code/type/line/column parity')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('host', 'dll', 'corpus', 'zip', 'overlay', 'evidence'):
        parser.add_argument('--' + name, required=True, type=Path)
    args = parser.parse_args()
    require(sys.flags.isolated, 'Use python3 -I')
    for name in ('host', 'dll', 'zip', 'overlay'):
        path = getattr(args, name)
        require(path.is_absolute() and path.is_file(), name + ': absolute existing file required')
    require(args.corpus.is_absolute() and args.corpus.is_dir(), 'Absolute corpus required')
    require(args.evidence.is_absolute(), 'Absolute evidence required')
    args.evidence.mkdir(exist_ok=False)
    evidence = args.evidence
    require(digest(args.zip.read_bytes()) ==
            'f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb', 'Archive hash')
    with zipfile.ZipFile(args.zip) as archive:
        for identity, (relative, length, sha) in PINS.items():
            member = 'xmlconf/' + relative
            require(archive.namelist().count(member) == 1, identity + ': archive member')
            original = (args.corpus / relative).read_bytes()
            require(original == archive.read(member) and len(original) == length
                    and digest(original) == sha, identity + ': original bytes')
    # Negative controls operate only on this private copy, never the original corpus.
    corpus = evidence / 'xmlconf'
    shutil.copytree(args.corpus, corpus)
    manifest = corpus / 'xmlconf.xml'
    local_overlay = corpus / 'diagnostic-overlay.json'
    with local_overlay.open('xb') as output:
        output.write(args.overlay.read_bytes())
    overlay = ['--overlay', str(local_overlay)]

    def run(label, options, expected=0, target=None, source=manifest):
        target = target or evidence / (label + '.json')
        command = [str(args.host), str(args.dll), '--diagnostics', str(source), str(target), *options]
        receipt = {'Command': command, 'TimeoutSeconds': 60}
        try:
            with (evidence / (label + '.stdout')).open('xb') as out, \
                    (evidence / (label + '.stderr')).open('xb') as err:
                result = subprocess.run(command, cwd=evidence, stdin=subprocess.DEVNULL,
                                        stdout=out, stderr=err, timeout=60, check=False)
            receipt['ExitCode'] = result.returncode
        except subprocess.TimeoutExpired:
            receipt['TimedOut'] = True
            raise
        finally:
            with (evidence / (label + '.command.json')).open('x') as output:
                json.dump(receipt, output, indent=2)
        require(result.returncode == expected, label + ': exit ' + str(result.returncode))
        if expected == 2:
            if target.name != 'existing.json':
                require(not target.exists(), label + ': error created report')
            return None
        require(target.stat().st_size <= 4 * 1024 * 1024, label + ': bounded report')
        return json.loads(target.read_bytes())

    for index, identity in enumerate(PINS):
        selection = ['--case', identity]
        for suffix, extra in (('plain', []), ('overlay', overlay)):
            label = str(index) + '-' + suffix
            baseline = run(label + '-baseline', [*extra, *selection])
            require([r['Oracle']['Id'] for r in baseline['Results']] == [identity], 'Exact selected ID')
            require(all('TransportParity' not in r for r in baseline['Results']), 'Baseline schema changed')
            check_parity(baseline, run(label + '-parity', [*extra, '--transport-parity', *selection]))
    all_cases = [arg for identity in PINS for arg in ('--case', identity)]
    baseline = run('all-baseline', all_cases)
    require([r['Oracle']['Id'] for r in baseline['Results']] == sorted(PINS), 'Exact all-case selection')
    check_parity(baseline, run('all-parity', [*all_cases, '--transport-parity']))
    one = ['--case', next(iter(PINS))]
    run('repeated-option', [*one, '--transport-parity', '--transport-parity'], 2)
    for flag in ([], ['--transport-parity']):
        suffix = 'parity' if flag else 'baseline'
        options = [*one, *flag]
        run('missing-manifest-' + suffix, options, 2, source=corpus / 'missing.xml')
        run('missing-overlay-' + suffix,
            [*options, '--overlay', str(corpus / 'missing-overlay.json')], 2)
        corrupt_overlay = corpus / ('corrupt-overlay-' + suffix + '.json')
        corrupt_overlay.write_bytes(b'{broken json')
        run('corrupt-overlay-' + suffix,
            [*options, '--overlay', str(corrupt_overlay)], 2)
        before = manifest.read_bytes()
        manifest.write_bytes(before + b'corrupt')
        run('corrupt-manifest-' + suffix, options, 2)
        manifest.write_bytes(before)
        fixture = corpus / PINS[next(iter(PINS))][0]
        original = fixture.read_bytes()
        fixture.rename(fixture.with_suffix('.' + suffix + '.saved'))
        run('missing-input-' + suffix, options, 2)
        fixture.write_bytes(original[:-1] + bytes([original[-1] ^ 1]))
        run('corrupt-input-' + suffix, options, 2)
        fixture.write_bytes(original)
        target = evidence / 'existing.json'
        if not target.exists():
            target.write_bytes(b'Existing report sentinel\n')
        sentinel = target.read_bytes()
        run('overwrite-' + suffix, options, 2, target=target)
        require(target.read_bytes() == sentinel, 'Existing report overwritten')
    print('PASS: finite compiled diagnostic transport regression; evidence: ' + str(evidence))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, KeyError, TypeError, RuntimeError,
            subprocess.SubprocessError, zipfile.BadZipFile) as error:
        print('FAIL: ' + str(error), file=sys.stderr)
        sys.exit(1)
