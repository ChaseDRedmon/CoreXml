#!/usr/bin/env python3
"""Record up to three completed batches in an existing checkpoint trial.

Single coordinator only: the stale-read check is not a multi-writer lock.
A new criterion (not previously recorded) or --blocker NAME:DETAIL is required
when the preceding two batches drifted. No checkpoint/trial is initialized.
"""

import argparse
import json
import os
from pathlib import Path
import stat
import tempfile


TEXT_FIELDS = ('batch_id', 'criterion', 'before_status', 'after_status', 'evidence_ref')
COUNT_FIELDS = ('accepted_criteria_count', 'elapsed_seconds', 'reviewer_defects',
                'coordinator_redone_assignments')


def validate_record(record):
    if not isinstance(record, dict):
        raise ValueError('record must be an object')
    for key in TEXT_FIELDS:
        if not isinstance(record.get(key), str) or not record[key].strip():
            raise ValueError(f'{key} must be nonempty text')
    for key in COUNT_FIELDS:
        if type(record.get(key)) is not int or record[key] < 0:
            raise ValueError(f'{key} must be a nonnegative integer')
    blocker = record.get('blocker')
    if blocker is not None:
        if not isinstance(blocker, str) or ':' not in blocker or not all(
                part.strip() for part in blocker.split(':', 1)):
            raise ValueError('blocker must name a concrete blocker: NAME:DETAIL')


def drift(record):
    return record['before_status'] == record['after_status']


def needs_replan(records):
    return len(records) >= 2 and all(drift(r) for r in records[-2:])


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f'duplicate JSON key: {key}')
        result[key] = value
    return result


def record_batch(checkpoint, record):
    validate_record(record)
    checkpoint = Path(checkpoint)
    original_stat = checkpoint.lstat()
    if not stat.S_ISREG(original_stat.st_mode):
        raise ValueError('checkpoint must be a regular file, not a symlink')
    original = checkpoint.read_bytes()
    document = json.loads(original, object_pairs_hook=unique_object,
                          parse_constant=lambda value: (_ for _ in ()).throw(
                              ValueError(f'invalid JSON constant: {value}')))
    try:
        trial = document['coordinator_summary']['batch_trial']
    except (KeyError, TypeError):
        raise ValueError('existing coordinator_summary.batch_trial required') from None
    if (not isinstance(trial, dict) or type(trial.get('limit')) is not int
            or trial['limit'] != 3 or not isinstance(trial.get('records'), list)):
        raise ValueError('trial must have records array and limit 3')
    records = trial['records']
    ids = set()
    for index, previous in enumerate(records):
        validate_record(previous)
        if previous['batch_id'] in ids:
            raise ValueError('duplicate batch id in trial')
        ids.add(previous['batch_id'])
        validate_replan(records[:index], previous)
    if len(records) >= 3:
        raise ValueError('trial is full')
    if record['batch_id'] in ids:
        raise ValueError('batch id already recorded')
    validate_replan(records, record)
    records.append(record)
    payload = (json.dumps(document, indent=2, ensure_ascii=True) + '\n').encode('utf-8')
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=checkpoint.parent, prefix='.record-batch-',
                                         delete=False) as output:
            temporary = output.name
            output.write(payload)
            os.fchmod(output.fileno(), stat.S_IMODE(original_stat.st_mode))
            output.flush()
            os.fsync(output.fileno())
        current = checkpoint.lstat()
        identity = lambda s: (s.st_dev, s.st_ino, s.st_mode, s.st_size,
                              s.st_mtime_ns, s.st_ctime_ns)
        if (identity(current) != identity(original_stat)
                or checkpoint.read_bytes() != original):
            raise ValueError('stale checkpoint: changed since read')
        os.replace(temporary, checkpoint)
        temporary = None
    finally:
        if temporary is not None:
            os.unlink(temporary)
    return needs_replan(records)


def validate_replan(records, record):
    if (needs_replan(records) and not record.get('blocker') and
            record['criterion'] in {r['criterion'] for r in records}):
        raise ValueError('replan required: name a blocker or supply a new criterion')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('checkpoint', type=Path)
    for key in TEXT_FIELDS:
        parser.add_argument('--' + key.replace('_', '-'), required=True)
    for key in COUNT_FIELDS:
        parser.add_argument('--' + key.replace('_', '-'), required=True, type=int)
    parser.add_argument('--blocker', help='concrete named blocker, NAME:DETAIL')
    args = vars(parser.parse_args())
    checkpoint = args.pop('checkpoint')
    if args['blocker'] is None:
        del args['blocker']
    try:
        replan = record_batch(checkpoint, args)
    except (OSError, ValueError, TypeError) as error:
        parser.error(str(error))
    print('batch recorded; replan required' if replan else 'batch recorded')


if __name__ == '__main__':
    main()
