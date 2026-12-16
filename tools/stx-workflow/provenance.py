#!/usr/bin/env python3
"""Create or verify an offline checkpoint or release bundle. Never signs or publishes."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


# The five projects packed by release.yml, not all projects in the solution.
RUNTIME_PROJECTS = ('System.Text.Xml', 'System.Text.Xml.AspNetCore',
                    'System.Net.Http.Xml', 'System.Text.Xml.CoreWCF')
SUMS = 'SHA256SUMS.txt'


def git(*args):
    return subprocess.run(['git', '--no-replace-objects', *args], check=True,
                          stdout=subprocess.PIPE).stdout


def signed_source(tag, allowed_signers, principal):
    ref = f'refs/tags/{tag}'
    git('check-ref-format', ref)
    oid = git('show-ref', '--verify', '--hash', ref).decode('ascii').strip()
    if git('cat-file', '-t', oid) != b'tag\n':
        raise ValueError('expected an annotated tag')
    raw = git('cat-file', 'tag', oid)
    header = raw.partition(b'\n\n')[0].splitlines()
    if (len(header) < 3 or header[1] != b'type commit'
            or header[2] != b'tag ' + tag.encode('utf-8')
            or not re.fullmatch(rb'object (?:[a-f0-9]{40}|[a-f0-9]{64})', header[0])):
        raise ValueError('expected this exact tag name and a direct commit target')

    # Check the signed bytes and an explicit identity, not a key shipped in the bundle.
    begin = b'-----BEGIN SSH SIGNATURE-----\n'
    end = b'-----END SSH SIGNATURE-----\n'
    message, marker, signature = raw.partition(begin)
    if (not marker or not message.endswith(b'\n')
            or not signature.endswith(end)
            or not re.fullmatch(rb'(?:[A-Za-z0-9+/=]+\n)+', signature[:-len(end)])):
        raise ValueError('expected an SSH-signed tag')
    with tempfile.TemporaryDirectory() as scratch:
        path = Path(scratch) / 'signature'
        path.write_bytes(marker + signature)
        subprocess.run(['ssh-keygen', '-Y', 'verify', '-n', 'git', '-f', str(allowed_signers),
                        '-I', principal, '-s', str(path)], input=message, check=True,
                       stdout=subprocess.DEVNULL)

    commit = header[0][7:].decode('ascii')
    if git('cat-file', '-t', commit) != b'commit\n':
        raise ValueError('tag does not directly target a commit')
    commit_bytes = git('cat-file', 'commit', commit)
    license_bytes = git('cat-file', 'blob', f'{commit}:LICENSE')
    metadata = {
        'commit': commit,
        'license_sha256': hashlib.sha256(license_bytes).hexdigest(),
        'tag': tag,
        'tag_object': oid,
        'tree': git('rev-parse', f'{commit}^{{tree}}').decode('ascii').strip(),
    }
    return metadata, {'tag.txt': raw, 'commit.txt': commit_bytes, 'LICENSE': license_bytes}


def release_files(tag, directory, *, allow_bundle_files=False):
    if not re.fullmatch(r'v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?', tag):
        raise ValueError('expected a v-prefixed release version')
    names = {f'{package}.{tag[1:]}.{extension}' for package in RUNTIME_PROJECTS
             for extension in ('nupkg', 'snupkg')}
    # The analyzer ships a DLL explicitly and does not pack a symbols project.
    names.add(f'System.Text.Xml.SourceGeneration.{tag[1:]}.nupkg')
    if allow_bundle_files:
        actual = {p.name for p in directory.iterdir() if p.suffix.lower() in ('.nupkg', '.snupkg')}
    else:
        actual = {p.name for p in directory.iterdir()}
    if names != actual:
        raise ValueError(f'package inventory mismatch: missing {sorted(names - actual)}, '
                         f'unexpected {sorted(actual - names)}')
    return names


def digest(path):
    if path.is_symlink() or not path.is_file():
        raise ValueError(f'expected regular file: {path.name}')
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def bundle(args):
    create = args.operation == 'create'
    release = args.profile == 'release'
    directory = args.directory
    if bool(args.packages) != (create and release):
        raise ValueError('--packages is required only for create release')
    if args.packages is not None and (args.packages.is_symlink() or not args.packages.is_dir()):
        raise ValueError('expected a regular packages directory')
    if create and (directory.exists() or directory.is_symlink()):
        raise ValueError('output must be a new directory')
    if create and (directory.parent.is_symlink() or not directory.parent.is_dir()):
        raise ValueError('output parent must be an existing directory')
    if not create and (directory.is_symlink() or not directory.is_dir()):
        raise ValueError('expected a bundle directory')
    if args.manifest_sha256 is not None:
        if create or not re.fullmatch('[a-fA-F0-9]{64}', args.manifest_sha256):
            raise ValueError('expected a SHA-256 digest for verification only')
    elif release and not create:
        raise ValueError('verify release requires an independently trusted --manifest-sha256')

    metadata, files = signed_source(args.tag, args.allowed_signers, args.principal)
    metadata['profile'] = args.profile
    files['provenance.json'] = (json.dumps(metadata, sort_keys=True, indent=2) + '\n').encode()
    packages = (release_files(args.tag, args.packages or directory, allow_bundle_files=not create)
                if release else set())
    toplevel = git('rev-parse', '--show-toplevel').decode('utf-8').strip() if release else None

    with tempfile.TemporaryDirectory(
            dir=directory.parent if create else None,
            prefix='.stx-provenance-' if create else None) as scratch:
        target = Path(scratch) / 'bundle' if create else directory
        if create:
            target.mkdir()
        if release:
            # Archive the full signed commit tree from repo root, independent of cwd/attributes.
            archive = Path(scratch) / 'source.tar'
            git('-C', toplevel, '-c', 'core.attributesFile=/dev/null', '-c', 'tar.umask=0022',
                'archive', '--format=tar', f'--output={archive}', metadata['commit'])
            files[archive.name] = archive
        expected = {}
        for name, value in files.items():
            if isinstance(value, Path):
                expected[name] = digest(value)
                if create:
                    shutil.copyfile(value, target / name)
            else:
                expected[name] = hashlib.sha256(value).hexdigest()
                if create:
                    (target / name).write_bytes(value)
        for name in packages:
            source = (args.packages or directory) / name
            expected[name] = digest(source)
            if create:
                shutil.copyfile(source, target / name)

        for name, sha in expected.items():
            if digest(target / name) != sha:
                raise ValueError(f'content mismatch: {name}')
        manifest = ''.join(f'{expected[name]}  {name}\n' for name in sorted(expected)).encode('ascii')
        if create:
            (target / SUMS).write_bytes(manifest)
        if {p.name for p in target.iterdir()} != set(expected) | {SUMS}:
            raise ValueError('unexpected bundle inventory')
        checksum = hashlib.sha256(manifest).hexdigest()
        if digest(target / SUMS) != checksum:
            raise ValueError('manifest does not match the signed source and bundle contents')
        if args.manifest_sha256 is not None and checksum != args.manifest_sha256.lower():
            raise ValueError('manifest does not match the independent digest')
        if create:
            target.rename(directory)
    return checksum


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=('create', 'verify'))
    parser.add_argument('profile', choices=('checkpoint', 'release'))
    parser.add_argument('tag')
    parser.add_argument('directory', type=Path)
    parser.add_argument('--allowed-signers', type=Path, required=True)
    parser.add_argument('--principal', required=True)
    parser.add_argument('--packages', type=Path, help='input directory for create release')
    parser.add_argument('--manifest-sha256', help='trusted checksum of SHA256SUMS.txt')
    try:
        checksum = bundle(parser.parse_args())
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f'provenance: {error}\n')
    print(f'{checksum}  {SUMS}')


if __name__ == '__main__':
    main()
