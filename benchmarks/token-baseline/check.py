#!/usr/bin/env python3
"""SDK-free identity/binding check; writes nothing and runs no target code."""
import hashlib
import stage

assert stage.git('rev-parse', stage.COMMIT + '^{tree}').decode().strip() == stage.TREE
for name, expected in stage.BLOBS.items():
    assert stage.git('rev-parse', stage.COMMIT + ':' + stage.PREFIX + name).decode().strip() == expected
    data = stage.git('cat-file', 'blob', expected)
    assert hashlib.sha1(b'blob ' + str(len(data)).encode() + b'\0' + data).hexdigest() == expected
source = (stage.ROOT / 'benchmarks/System.Text.Xml.Benchmarks/TokenBenchmarks.cs').read_bytes()
adapted = stage.adapt(source)
# The bodies, including every operation/oracle/calibration loop, must be byte-identical.
assert adapted[adapted.index(b'internal static class TokenBenchmarks'):] == source[source.index(b'internal static class TokenBenchmarks'):]
assert b'using System.Text.Xml;' not in adapted
assert b'using Utf8XmlWriter = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlWriter;' in adapted
assert b'using Utf8XmlReader = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlTokenReader;' in adapted
try:
    stage.adapt(source.replace(b'using System.Text.Xml;', b'// changed import'))
except ValueError:
    pass
else:
    raise AssertionError('Missing binding did not fail closed')
print('PASS: exact historical tree + 7 blobs; unchanged benchmark bodies; missing-binding rejection')
print('fixture SHA-256:', stage.sha(source))
