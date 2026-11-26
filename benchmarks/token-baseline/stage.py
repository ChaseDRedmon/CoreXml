#!/usr/bin/env python3
"""Stage an exclusive, SDK-free historical token benchmark source closure."""
import argparse
import difflib
import hashlib
import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[2]
OWNED = Path(__file__).resolve().parent
COMMIT = '9429a937b37d82389e94e58e0e46cb966dbdf46f'
TREE = 'be05bb3c04325baf3cee40b9c16777536755753d'
PREFIX = 'experiments/System.Text.Xml.Reader/'
BLOBS = {
    'CandidateUtf8XmlTokenReader.cs': '1e8a4fcd2a8553c241065601e0256625d44d172e',
    'CandidateUtf8XmlTokenReader.Lexical.cs': '2b1a101f2de31ced41f1fe41c02b317905df6952',
    'CandidateUtf8XmlWriter.cs': '63a8da0585d93538ea3dc4fc97bc603c9abf3dd0',
    'CandidateXmlNamespaceScope.cs': 'a791ade20dfa54ec7a847b1f4d58accb731251b7',
    'XmlNameCharacters.cs': '2d084c91c7e5fbc8a49df9e2a7d0394a97f2e9a6',
    'DOTNET-LICENSE.txt': '984713a49622a96da110443c15477613bc12656b',
    'PROVENANCE.md': '1955c06a14e073a70d2fe4df910259bfbdffaed8',
}


def git(*args):
    return subprocess.check_output(['git', '-C', str(ROOT), *args])


def sha(data):
    return hashlib.sha256(data).hexdigest()


def adapt(data):
    # Only binding directives change. All fixtures, operations and oracles stay intact.
    changes = {
        'using System.Text.Xml;': (
            'using Utf8XmlReader = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlTokenReader;\n'
            'using Utf8XmlWriter = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlWriter;'),
        'using Token = System.Text.Xml.Utf8XmlReader.Token;':
            'using Token = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlTokenReader.Token;',
        'using Kind = System.Text.Xml.Utf8XmlReader.TokenKind;':
            'using Kind = System.Text.Xml.Experimental.Tokens.CandidateUtf8XmlTokenReader.TokenKind;',
    }
    text = data.decode('utf-8')
    for old, new in changes.items():
        if text.splitlines().count(old) != 1:
            raise ValueError('Unsupported benchmark binding: ' + old)
        text = text.replace(old, new, 1)
    return text.encode('utf-8')


def stage(name, fixture_sha):
    if not name or Path(name).name != name or name in ('.', '..'):
        raise ValueError('Stage must be a new direct child directory name')
    if git('rev-parse', COMMIT + '^{commit}').decode().strip() != COMMIT:
        raise ValueError('Commit mismatch')
    if git('rev-parse', COMMIT + '^{tree}').decode().strip() != TREE:
        raise ValueError('Tree mismatch')
    files = {}
    for name_in_tree, blob in BLOBS.items():
        path = PREFIX + name_in_tree
        if git('rev-parse', COMMIT + ':' + path).decode().strip() != blob:
            raise ValueError('Blob identity mismatch: ' + path)
        data = git('cat-file', 'blob', blob)
        actual = hashlib.sha1(b'blob ' + str(len(data)).encode() + b'\0' + data).hexdigest()
        if actual != blob:
            raise ValueError('Blob content mismatch: ' + path)
        files['historical/' + name_in_tree] = data
    fixture = (ROOT / 'benchmarks/System.Text.Xml.Benchmarks/TokenBenchmarks.cs').read_bytes()
    if sha(fixture) != fixture_sha:
        raise ValueError('Benchmark SHA-256 mismatch')
    files['TokenBenchmarks.original.cs.txt'] = fixture
    files['TokenBenchmarks.cs'] = adapt(fixture)
    files['bindings.diff'] = ''.join(difflib.unified_diff(
        fixture.decode().splitlines(True), files['TokenBenchmarks.cs'].decode().splitlines(True),
        fromfile='candidate/TokenBenchmarks.cs', tofile='baseline/TokenBenchmarks.cs')).encode()
    files['Program.cs'] = b'''if (args.Length == 0 || args[0] != "--tokens")
    throw new ArgumentException("Use --tokens followed by the same candidate token-mode arguments.");
TokenBenchmarks.Run(args[1..]);
'''
    files['Directory.Build.props'] = b'<Project />\n'
    files['Directory.Build.targets'] = b'<Project />\n'
    compile_files = ['Program.cs', 'TokenBenchmarks.cs'] + [p for p in files if p.startswith('historical/') and p.endswith('.cs')]
    files['TokenBaseline.csproj'] = ('''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>latest</LangVersion>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
  </PropertyGroup>
  <ItemGroup>
''' + ''.join('    <Compile Include="' + p + '" />\n' for p in compile_files) + '''  </ItemGroup>
</Project>
''').encode()
    manifest = dict(commit=COMMIT, tree=TREE, blobs=BLOBS, fixture_sha256=sha(fixture),
                    candidate_head=git('rev-parse', 'HEAD').decode().strip(),
                    candidate_diff_sha256=sha(git('diff', 'HEAD', '--', 'benchmarks/System.Text.Xml.Benchmarks/TokenBenchmarks.cs')),
                    files={p: sha(data) for p, data in files.items()})
    # Exclusive creation: failed or completed stages are never overwritten or cleaned.
    target = OWNED / name
    target.mkdir()
    for path, data in files.items():
        dest = target / path
        dest.parent.mkdir(parents=True, exist_ok=True)
        with dest.open('xb') as output:
            output.write(data)
    with (target / 'identity.json').open('x') as output:
        json.dump(manifest, output, indent=2)
    print(target)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('stage', help='New directory name under benchmarks/token-baseline')
    parser.add_argument('--fixture-sha256', required=True, help='Explicitly approved candidate fixture SHA-256')
    args = parser.parse_args()
    stage(args.stage, args.fixture_sha256)
