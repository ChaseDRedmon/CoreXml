#!/usr/bin/env python3
"""Offline rule-tool boundary check, not a successful rule-index generation.

verify-ci.py deliberately emits unauthenticated local observations. rule-index.py
requires authenticated snapshot/historical assertions and a narrower status set.
Do not promote those flags or translate statuses to manufacture a positive index.
Positive citation/curation and negative input checks live in test_rule_index.py;
this check runs the real CLI on the unchanged selected-production smoke output
and requires its provenance rejection. No corpus, build, SDK or network is used.
"""
import hashlib
import json
import os
from pathlib import Path
import resource
import signal
import stat
import subprocess
import sys

LIMIT = 128 * 1024 * 1024
LOG_LIMIT = 64 * 1024
TIMEOUT = 30


def verify(matrix, output):
    matrix = Path(matrix)
    fd = os.open(matrix, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as stream:
        if not stat.S_ISREG(os.fstat(stream.fileno()).st_mode):
            raise RuntimeError('input is not regular')
        raw = stream.read(LIMIT + 1)
    if len(raw) > LIMIT:
        raise RuntimeError('input size limit')
    report = json.loads(raw)
    if (report['Baseline']['IdentityVerified'] is not False or
            report['Provenance']['SelectedSnapshotVerified'] is not False):
        raise RuntimeError('Expected the unauthenticated offline smoke matrix')
    output = Path(output)
    output.mkdir(parents=True, exist_ok=False)
    snapshot = output / 'matrix.json'
    snapshot.write_bytes(raw)
    tool = Path(__file__).with_name('rule-index.py')
    command = [sys.executable, str(tool), '--matrix', str(snapshot),
               '--registry', str(tool.parent / 'rules/registry.json'),
               '--output', str(output / 'index.json')]
    def limits():
        resource.setrlimit(resource.RLIMIT_FSIZE, (LOG_LIMIT, LOG_LIMIT))

    timed_out = False
    with (output / 'stdout.log').open('xb') as stdout, \
            (output / 'stderr.log').open('xb') as stderr:
        process = subprocess.Popen(command, stdout=stdout, stderr=stderr,
                                   start_new_session=True, preexec_fn=limits)
        try:
            process.wait(timeout=TIMEOUT)
        except subprocess.TimeoutExpired:
            timed_out = True
        finally:
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            process.wait()
    (output / 'scope.json').write_text(json.dumps({
        'command': command, 'exitCode': process.returncode, 'timedOut': timed_out,
        'matrixSource': str(matrix), 'matrixSha256': hashlib.sha256(raw).hexdigest(),
        'scope': 'Expected provenance rejection of unchanged local smoke input; no positive index or authenticated corpus claim.'
    }, indent=2) + '\n')
    if (timed_out or process.returncode != 1 or
            (output / 'stdout.log').read_bytes() or
            (output / 'stderr.log').read_bytes().strip() != b'rule-index: unverified matrix provenance assertions' or
            (output / 'index.json').exists()):
        raise RuntimeError('Unexpected rule-index result; inspect retained logs')
    print('Rule CLI rejected unauthenticated smoke provenance as required; no index generated.')


if __name__ == '__main__':
    if len(sys.argv) != 3:
        raise SystemExit('usage: verify-rule-ci.py SELECTED_PRODUCTION_JSON NEW_OUTPUT_DIRECTORY')
    verify(*sys.argv[1:])
