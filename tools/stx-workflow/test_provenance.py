"""CLI checks with disposable local Git objects. No owner identity, service or release."""

import hashlib
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


TOOL = Path(__file__).resolve().with_name('provenance.py')
TAG = 'v0.1.0-preview.1'
PROJECTS = ('System.Text.Xml', 'System.Text.Xml.SourceGeneration', 'System.Text.Xml.AspNetCore',
            'System.Net.Http.Xml', 'System.Text.Xml.CoreWCF')


class ProvenanceTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.env = {'HOME': temp.name, 'PATH': os.environ['PATH'], 'GIT_CONFIG_NOSYSTEM': '1',
                    'GIT_CONFIG_GLOBAL': os.devnull}
        self.run_cmd('git', 'init', '-q', '-b', 'main')
        self.run_cmd('git', 'config', 'user.name', 'Test fixture')
        self.run_cmd('git', 'config', 'user.email', 'fixture@example.invalid')
        (self.root / 'LICENSE').write_bytes(b'fixture license\n')
        self.run_cmd('git', 'add', 'LICENSE')
        self.run_cmd('git', 'commit', '-qm', 'fixture')
        self.run_cmd('ssh-keygen', '-q', '-t', 'ed25519', '-N', '', '-f', 'ephemeral')
        (self.root / 'trusted').write_bytes(b'fixture ' + (self.root / 'ephemeral.pub').read_bytes())
        self.run_cmd('git', '-c', 'gpg.format=ssh', '-c', f'user.signingkey={self.root / "ephemeral"}',
                     'tag', '-s', TAG, '-m', 'fixture checkpoint')
        self.packages = self.root / 'packages'
        self.packages.mkdir()
        for project in PROJECTS:
            for extension in ('nupkg', 'snupkg'):
                if project == 'System.Text.Xml.SourceGeneration' and extension == 'snupkg':
                    continue
                name = f'{project}.{TAG[1:]}.{extension}'
                (self.packages / name).write_bytes(name.encode())
        self.output = self.root / 'bundle'

    def run_cmd(self, *args, success=True):
        result = subprocess.run(args, cwd=self.root, env=self.env, capture_output=True)
        if success:
            self.assertEqual(result.returncode, 0, result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, result.stdout)
        return result.stdout

    def tool(self, operation='create', profile='checkpoint', *, tag=TAG, directory='bundle',
             principal='fixture', checksum=None, success=True):
        args = [sys.executable, '-I', '-B', str(TOOL), operation, profile, tag, directory,
                '--allowed-signers', 'trusted', '--principal', principal]
        if operation == 'create' and profile == 'release':
            args.extend(['--packages', 'packages'])
        if checksum is not None:
            args.extend(['--manifest-sha256', checksum])
        return self.run_cmd(*args, success=success)

    def test_checkpoint_is_reproducible_and_independent_of_the_working_tree(self):
        first = self.tool()
        (self.root / 'LICENSE').write_bytes(b'different\n')
        self.run_cmd('git', 'commit', '-qam', 'later change')
        self.assertEqual(first, self.tool(directory='again'))
        self.assertEqual(first, self.tool('verify'))
        self.assertEqual((self.output / 'LICENSE').read_bytes(), b'fixture license\n')
        self.assertEqual((self.output / 'tag.txt').read_bytes(), self.run_cmd('git', 'cat-file', 'tag', TAG))
        self.assertEqual((self.output / 'commit.txt').read_bytes(), self.run_cmd('git', 'cat-file', 'commit', f'{TAG}^{{}}'))
        self.assertFalse((self.output / 'source.tar').exists())
        self.tool(success=False)  # Do not reuse a completed evidence directory.

    def test_requires_correct_principal_and_exact_signed_tag(self):
        self.tool(principal='other', success=False)
        self.run_cmd('git', 'tag', 'lightweight')
        self.run_cmd('git', 'tag', '-a', 'unsigned', '-m', 'unsigned')
        self.run_cmd('git', 'update-ref', 'refs/tags/alias', self.run_cmd('git', 'rev-parse', TAG).strip())
        for tag in ('lightweight', 'unsigned', 'alias', 'missing'):
            with self.subTest(tag=tag):
                self.tool(tag=tag, success=False)
        self.assertFalse(self.output.exists())

    def test_signed_source_must_match_even_if_bundle_checksums_are_replaced(self):
        self.tool()
        (self.output / 'LICENSE').write_bytes(b'not the signed license')
        self.rehash()
        self.tool('verify', success=False)

    def rehash(self):
        path = self.output / 'SHA256SUMS.txt'
        rows = [f'{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.name}\n'
                for p in sorted(self.output.iterdir()) if p != path]
        path.write_bytes(''.join(rows).encode())
        return hashlib.sha256(path.read_bytes()).hexdigest()

    def test_release_covers_exactly_five_packages_and_symbols_and_recreates_source_archive(self):
        output = self.tool(profile='release')
        self.assertEqual(len(list(self.output.glob('*.nupkg'))), 5)
        self.assertEqual(len(list(self.output.glob('*.snupkg'))), 4)
        self.assertEqual(len((self.output / 'SHA256SUMS.txt').read_bytes().splitlines()), 14)
        checksum = self.rehash()
        self.assertEqual(output, f'{checksum}  SHA256SUMS.txt\n'.encode())
        self.assertEqual(output, self.tool('verify', 'release', checksum=checksum))
        self.tool('verify', 'release', success=False)
        (self.output / 'source.tar').write_bytes(b'other archive')
        self.tool('verify', 'release', checksum=self.rehash(), success=False)

    def test_tampered_package_and_rewritten_manifest_fail(self):
        checksum = self.tool(profile='release').split()[0].decode()
        next(self.output.glob('*.nupkg')).write_bytes(b'changed')
        self.tool('verify', 'release', checksum=checksum, success=False)
        self.rehash()
        self.tool('verify', 'release', checksum=checksum, success=False)

    def test_missing_extra_or_symlinked_packages_fail(self):
        extra = self.packages / 'extra.nupkg'
        extra.write_bytes(b'other package')
        self.tool(profile='release', success=False)
        extra.unlink()
        symbol = next(self.packages.glob('*.snupkg'))
        symbol.unlink()
        self.tool(profile='release', success=False)
        symbol.symlink_to(self.root / 'LICENSE')
        self.tool(profile='release', success=False)

    def test_bundle_inventory_is_exact(self):
        self.tool()
        (self.output / 'unexpected.txt').write_bytes(b'not listed')
        self.tool('verify', success=False)


if __name__ == '__main__':
    unittest.main()
