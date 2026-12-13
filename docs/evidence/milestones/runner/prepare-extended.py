"""Prepare independent 96-warmup variants of the two-arm Task experiment."""
from hashlib import sha256
from pathlib import Path

HERE = Path(__file__).resolve().parent


def adapt(source, target, expected, changes):
    data = source.read_bytes()
    if sha256(data).hexdigest() != expected:
        raise ValueError(source)
    code = data.decode()
    for before, after in changes:
        if code.count(before) != 1:
            raise ValueError((source, before))
        code = code.replace(before, after)
    with (Path('helpers') / target).open('xb') as f:
        f.write(code.encode())


adapt(Path('helpers/await-job.sh'), 'long-job.sh',
      '17c6d14bd77f866d36a06463b33c17fefb6c8f5d7e1fc14559a06d2826d8363b',
      [('--warmupCount 24', '--warmupCount 96')])
adapt(Path('helpers/await-capture.py'), 'long-capture.py',
      '06f1f3d618d13dfe819eafb08070c4d354c40e0b10a5608df1af47c45bd22d31', [
          ('WarmupCount=24', 'WarmupCount=96'),
          ('assert rows and (len(rows) == 24 or not fixed)',
           "expected = 96 if which == 'Warmup' else 24\n        assert rows and len(rows) == expected"),
          ('list(range(1, 25))', 'list(range(1, expected + 1))')])
adapt(HERE / 'await-series.sh', 'long-series.sh',
      'd9488172107c2f513e39c02e7639748a272960b65300dfcf7230c0bcfc909ed4',
      [('helpers/await-job.sh', 'helpers/long-job.sh'), ('helpers/await-capture.py', 'helpers/long-capture.py')])
