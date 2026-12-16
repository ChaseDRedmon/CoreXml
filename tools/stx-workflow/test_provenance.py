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

    def run_cmd(self, *args, success=True, cwd=None):
        result = subprocess.run(args, cwd=cwd or self.root, env=self.env, capture_output=True)
        if success:
            self.assertEqual(result.returncode, 0, result.stderr)
        else:
            self.assertNotEqual(result.returncode, 0, result.stdout)
        return result.stdout

    def tool(self, operation='create', profile='checkpoint', *, tag=TAG, directory='bundle',
             principal='fixture', checksum=None, success=True, cwd=None, packages='packages',
             allowed_signers='trusted'):
        args = [sys.executable, '-I', '-B', str(TOOL), operation, profile, tag, str(directory),
                '--allowed-signers', str(allowed_signers), '--principal', principal]
        if operation == 'create' and profile == 'release':
            args.extend(['--packages', str(packages)])
        if checksum is not None:
            args.extend(['--manifest-sha256', checksum])
        return self.run_cmd(*args, success=success, cwd=cwd)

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
        self.assertFalse(self.output.exists())

        # Extra non-package stray file and symlinked --packages directory must fail cleanly.
        symbol.unlink()
        symbol.write_bytes(symbol.name.encode())
        stray = self.packages / 'notes.txt'
        stray.write_bytes(b'stray')
        self.tool(profile='release', success=False)
        self.assertFalse(self.output.exists())
        stray.unlink()
        pkg_link = self.root / 'pkg-link'
        pkg_link.symlink_to(self.packages)
        self.tool(profile='release', packages=pkg_link, success=False)
        self.assertFalse(self.output.exists())

    def test_release_archive_from_subdirectory_matches_repo_root(self):
        sub = self.root / 'nested' / 'dir'
        sub.mkdir(parents=True)
        (sub / 'child.txt').write_bytes(b'child\n')
        self.run_cmd('git', 'add', 'nested/dir/child.txt')
        self.run_cmd('git', 'commit', '-qm', 'add nested file')
        sub_tag = 'v0.1.0-preview.2'
        self.run_cmd('git', '-c', 'gpg.format=ssh', '-c', f'user.signingkey={self.root / "ephemeral"}',
                     'tag', '-s', sub_tag, '-m', 'nested release')
        sub_pkgs = self.root / 'packages-sub'
        sub_pkgs.mkdir()
        for project in PROJECTS:
            for extension in ('nupkg', 'snupkg'):
                if project == 'System.Text.Xml.SourceGeneration' and extension == 'snupkg':
                    continue
                name = f'{project}.{sub_tag[1:]}.{extension}'
                (sub_pkgs / name).write_bytes(name.encode())

        root_bundle = self.root / 'bundle-root'
        sub_bundle = self.root / 'bundle-sub'
        root_out = self.tool('create', 'release', tag=sub_tag, directory=root_bundle, packages=sub_pkgs)
        sub_out = self.tool('create', 'release', tag=sub_tag, directory=sub_bundle, packages=sub_pkgs,
                            allowed_signers=self.root / 'trusted', cwd=sub)
        self.assertEqual(root_out, sub_out)
        self.assertEqual((root_bundle / 'source.tar').read_bytes(), (sub_bundle / 'source.tar').read_bytes())
        checksum = root_out.split()[0].decode()
        self.assertEqual(root_out, self.tool('verify', 'release', tag=sub_tag, directory=root_bundle,
                                             checksum=checksum, allowed_signers=self.root / 'trusted', cwd=sub))

    def test_rejects_trailing_extra_ssh_signature_armor(self):
        crafted_tag = 'v0.1.0-preview.9'
        self.run_cmd('git', '-c', 'gpg.format=ssh', '-c', f'user.signingkey={self.root / "ephemeral"}',
                     'tag', '-s', crafted_tag, '-m', 'valid signed payload')
        raw = self.run_cmd('git', 'cat-file', 'tag', crafted_tag)
        end = b'-----END SSH SIGNATURE-----\n'
        self.assertTrue(raw.endswith(end))
        variants = (
            raw + b'trailing unsigned bytes\n' + end,
            raw[:-1] + b'\r\ntrailing unsigned bytes\n' + end,
        )
        for variant in variants:
            oid = subprocess.run(['git', 'hash-object', '-t', 'tag', '-w', '--stdin'],
                                 cwd=self.root, env=self.env, input=variant,
                                 capture_output=True, check=True).stdout.decode().strip()
            self.run_cmd('git', 'update-ref', f'refs/tags/{crafted_tag}', oid)
            result = subprocess.run(
                [sys.executable, '-I', '-B', str(TOOL), 'create', 'checkpoint', crafted_tag, 'bundle',
                 '--allowed-signers', 'trusted', '--principal', 'fixture'],
                cwd=self.root, env=self.env, capture_output=True)
            self.assertNotEqual(result.returncode, 0, result.stdout)
            self.assertIn(b'expected an SSH-signed tag', result.stderr)
            self.assertFalse(self.output.exists())

    def test_bundle_inventory_is_exact(self):
        self.tool()
        (self.output / 'unexpected.txt').write_bytes(b'not listed')
        self.tool('verify', success=False)


if __name__ == '__main__':
    unittest.main()
