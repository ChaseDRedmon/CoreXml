"""Render a comparable selection from the 252 HTTP read and 224 write observations."""
import argparse
import csv
from pathlib import Path

HERE = Path(__file__).resolve().parent
LABELS = [('utf-8', 'UTF-8'), ('utf-16', 'UTF-16'), ('utf-16le', 'UTF-16LE'), ('utf-16be', 'UTF-16BE'),
          ('iso-8859-1', 'Latin-1'), ('windows-1252', 'Windows-1252'), ('us-ascii', 'US-ASCII')]
RUNTIMES = ('11.0.1', '10.0.8')


def load(path, count):
    with path.open(newline='') as f:
        rows = list(csv.DictReader(f))
    data = {tuple(r[k] for k in ('runtime', 'operation', 'mode', 'size', 'charset')): r for r in rows}
    assert len(data) == len(rows) == count
    assert {r['charset'] for r in rows} == {k for k, _ in LABELS}
    return data


def pair(r, name, precision):
    return ' → '.join(f"{float(r[prefix + name]):,.{precision}f}" for prefix in ('before_', 'after_'))


def render(inputs):
    reads = load(inputs / 'read.csv', 252)
    writes = load(inputs / 'write.csv', 224)
    lines = [
        '# Allocations by HTTP character encoding', '',
        'These probes isolate XML and transcoding costs in memory. They do not measure network throughput '
        'or how frequently an encoding appears in production. Both compare a specific starting revision '
        'with the combined product at `fc8ac49`. The later SOAP and Task studies use their own inputs.', '',
        'The [read table](results/read.csv) starts at `2700259`. The [write table](results/write.csv) '
        'starts at `b070f45`. Each arrow reads **before → after**. Time is in microseconds per operation. '
        'The write GC counts are total Gen 2 collections across the measured operations. '
        'See the [transport study](../../p15/encoding/README.md) and [segmented text study](../../p15/segments/README.md).', '',
        '## Chunked responses and scalar enumeration', '',
        'Each response uses 1 MiB plus a two-byte BOM for generic UTF-16 only. UTF-16 carries fewer characters in that space. '
        'Compare a row with its own baseline. Decoder bytes cover just the decoder probe. '
        'The generated read includes a returned object and the enumeration column measures '
        'time to the first scalar on a separate input.', ''
    ]
    for runtime in RUNTIMES:
        lines += ['### .NET ' + runtime + ' reads', '',
                  '| Encoding | Decoder B/op after | Generated read B/op | Read µs | First scalar µs |',
                  '| --- | ---: | ---: | ---: | ---: |']
        for charset, display in LABELS:
            decoder, read, sequence = [reads[runtime, operation, mode, '1048576', charset]
                                       for operation, mode in [('decoder', 'raw'), ('read-chunked', 'generated'),
                                                               ('enumerate-chunked', 'scalar')]]
            assert all(int(r['wire_bytes']) == 1048576 + (2 if charset == 'utf-16' else 0) for r in (decoder, read, sequence))
            lines.append(f"| {display} | {float(decoder['after_managed_B_op']):,.0f} | "
                         f"{pair(read, 'managed_B_op', 0)} | {pair(read, 'us_op', 1)} | "
                         f"{pair(sequence, 'first_us', 1)} |")
        lines.append('')
    lines += ['## Sending a 500-entry directory', '',
              'These async writes use the same generated directory contract across charsets. '
              'Wire sizes vary with encoding and BOM use. Generic UTF-16 emits a BOM. '
              'The explicit byte orders omit it. A lower allocation count can come with a longer elapsed time '
              'for incremental transcoding.', '']
    for runtime in RUNTIMES:
        lines += ['### .NET ' + runtime + ' writes', '',
                  '| Encoding | Wire B | Managed B/op | Write µs | Gen 2 per 20 operations |',
                  '| --- | ---: | ---: | ---: | ---: |']
        for charset, display in LABELS:
            r = writes[runtime, 'write-async', 'directory-generated', '500', charset]
            assert r['total_ops'] == '20'
            lines.append(f"| {display} | {int(r['wire_bytes']):,} | {pair(r, 'managed_B_op', 0)} | "
                         f"{pair(r, 'us_op', 1)} | {pair(r, 'gen2', 0)} |")
        lines.append('')
    return '\n'.join(lines).encode()


if __name__ == '__main__':
    if not __debug__:
        raise SystemExit('Assertions required')
    parser = argparse.ArgumentParser()
    parser.add_argument('--create', action='store_true')
    args = parser.parse_args()
    data = render(HERE / 'results')
    path = HERE / 'encodings.md'
    if args.create:
        with path.open('xb') as f:
            f.write(data)
    assert path.read_bytes() == data
    print('PASS 28 encoding rows across two runtimes')
