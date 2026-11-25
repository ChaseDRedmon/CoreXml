#!/usr/bin/env python3
"""Source-only runner. Execution requires separate coordinator approval/custody gate."""
import argparse
import datetime
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import xml.etree.ElementTree as ET


def utc():
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def main():
    p = argparse.ArgumentParser()
    p.add_argument('--root', type=Path, required=True)
    p.add_argument('--support', type=Path, required=True)
    p.add_argument('--approval', type=Path, required=True)
    p.add_argument('--rid', choices=['linux-x64'], required=True)
    a = p.parse_args()
    source = Path(__file__).resolve().parent
    repo = source.parents[1]
    # Reject aliases, nonexistent parents, repository roots and any reused cell.
    root = a.root.absolute()
    support = a.support.absolute()
    if (root != root.resolve() or not root.parent.is_dir() or root.exists()
            or root.is_relative_to(repo) or repo.is_relative_to(root)
            or support != support.resolve() or not support.is_dir()
            or root.is_relative_to(support) or support.is_relative_to(root)):
        raise SystemExit('Require fresh external root with canonical existing parent and separate support closure')
    approval = json.loads(a.approval.read_text())
    files = approval['files']
    actual = {}
    for path in support.rglob('*'):
        if path.is_symlink():
            raise SystemExit('Symlinks forbidden in approved support closure')
        if path.is_file():
            actual[str(path.relative_to(support))] = digest(path)
    if actual != files:
        raise SystemExit('Support closure differs from approved complete SHA256 inventory')

    def selected(key):
        relative = Path(approval[key])
        path = support / relative
        if relative.is_absolute() or '..' in relative.parts or not path.exists():
            raise SystemExit('Invalid approved selection: ' + key)
        return path

    dotnet = selected('dotnet')
    sdk = selected('sdk')
    compiler = selected('compiler')
    runtime = selected('runtime')
    feed = selected('feed')
    native_bin = selected('nativeBin')
    if not dotnet.is_file() or not compiler.is_file() or not all(x.is_dir() for x in (sdk, runtime, feed, native_bin)):
        raise SystemExit('Invalid support file/directory selection')
    if sdk != dotnet.parent / 'sdk' / approval['sdkVersion'] or runtime != dotnet.parent / 'shared' / 'Microsoft.NETCore.App' / '10.0.8' or compiler != sdk / 'Roslyn' / 'bincore' / 'csc.dll':
        raise SystemExit('Selected SDK/compiler/runtime layout mismatch')
    root.mkdir()
    (root / 'start.utc').write_text(utc())
    (root / 'approval.json').write_text(json.dumps(approval, indent=2))
    (root / 'selected-inputs.json').write_text(json.dumps({str(x): actual.get(str(x.relative_to(support))) for x in (dotnet, compiler)}, indent=2))
    project = 'P2StreamingDeployment.csproj'
    names = ['runtime-policy-input']
    for generation in ('default', 'metadata'):
        names += [generation + '/' + name for name in (
            'nested-enum-list-dictionary-array', 'explicit-positive', 'missing-no-fallback',
            'async-scalar-read', 'async-enumeration', 'async-write', 'options-ownership')]
    names += ['implicit-discovery', 'direct-reflection', 'interface-reflection',
              'composed-reflection', 'freeze-populate-controls', 'latched-policy']
    expected = [f'PASS {i:02d} {name}' for i, name in enumerate(names, 1)]

    def command(argv, cell, stem, env):
        receipt = {'argv': argv, 'start': utc(), 'environment': env}
        (cell / (stem + '.json')).write_text(json.dumps(receipt, indent=2))
        try:
            with (cell / (stem + '.stdout')).open('wb') as out, (cell / (stem + '.stderr')).open('wb') as err:
                result = subprocess.run(argv, cwd=cell, env=env, stdout=out, stderr=err, timeout=600)
            receipt['exit'] = result.returncode
            if result.returncode:
                raise RuntimeError(f'{stem} failed: {cell}')
        except BaseException as exc:
            receipt['failure'] = type(exc).__name__ + ': ' + str(exc)
            raise
        finally:
            receipt['end'] = utc()
            (cell / (stem + '.json')).write_text(json.dumps(receipt, indent=2))

    try:
        for mode in ('jit', 'fulltrim', 'aot'):
            for policy in ('absent', 'true', 'false'):
                cell = root / (mode + '-' + policy)
                cell.mkdir()
                for file in (project, 'Program.cs'):
                    shutil.copyfile(source / file, cell / file)
                for directory in ('home', 'cli', 'tmp', 'packages', 'http-cache', 'plugins-cache'):
                    (cell / directory).mkdir()
                env = {'PATH': str(native_bin), 'HOME': str(cell / 'home'),
                       'DOTNET_CLI_HOME': str(cell / 'cli'), 'TMPDIR': str(cell / 'tmp'),
                       'DOTNET_ROOT': str(dotnet.parent), 'DOTNET_MULTILEVEL_LOOKUP': '0',
                       'DOTNET_ROLL_FORWARD': 'Disable', 'DOTNET_CLI_TELEMETRY_OPTOUT': '1',
                       'DOTNET_SKIP_FIRST_TIME_EXPERIENCE': '1', 'DOTNET_NOLOGO': '1',
                       'DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE': 'true',
                       'NUGET_PACKAGES': str(cell / 'packages'), 'NUGET_HTTP_CACHE_PATH': str(cell / 'http-cache'),
                       'NUGET_PLUGINS_CACHE_PATH': str(cell / 'plugins-cache'), 'LANG': 'C.UTF-8'}
                (cell / 'global.json').write_text(json.dumps({'sdk': {'version': approval['sdkVersion'], 'rollForward': 'disable', 'allowPrerelease': False}}))
                config = cell / 'NuGet.Config'
                xml = ET.Element('configuration')
                for section in ('packageSources', 'fallbackPackageFolders', 'disabledPackageSources'):
                    node = ET.SubElement(xml, section)
                    ET.SubElement(node, 'clear')
                    if section == 'packageSources':
                        ET.SubElement(node, 'add', key='approved-offline', value=str(feed))
                ET.ElementTree(xml).write(config, encoding='utf-8', xml_declaration=True)
                argv = [str(dotnet), 'publish', project, '-c', 'Release', '-r', a.rid,
                        '--self-contained', 'true', '--configfile', str(config),
                        '-p:NuGetAudit=false', '-p:RestoreFallbackFolders=', '-p:RestoreAdditionalProjectFallbackFolders=',
                        '-p:RestoreSources=' + str(feed), '-p:RestorePackagesPath=' + str(cell / 'packages'),
                        '-p:UseSharedCompilation=false', '-p:BuildInParallel=false',
                        '-p:PublishTrimmed=' + ('false' if mode == 'jit' else 'true'),
                        '-p:TrimMode=full', '-p:PublishAot=' + ('true' if mode == 'aot' else 'false'),
                        '-o', str(cell / 'published')]
                if policy != 'absent':
                    argv += ['-p:ReflectionDiscovery=' + policy]
                command(argv, cell, 'publish', env)
                logs = b'\n'.join((cell / ('publish.' + s)).read_bytes() for s in ('stdout', 'stderr'))
                codes = sorted(set(re.findall(rb'\b(?:IL|SYSLIB|CS|STX)\d+\b', logs)))
                (cell / 'warning-identities.json').write_text(json.dumps([c.decode() for c in codes]))
                runtime_path = cell / 'bin' / 'Release' / 'net10.0' / a.rid / 'P2StreamingDeployment.runtimeconfig.json'
                config_data = json.loads(runtime_path.read_text())
                shutil.copyfile(runtime_path, cell / 'runtimeconfig.input.json')
                properties = config_data['runtimeOptions'].get('configProperties', {})
                switch = 'System.Text.Xml.Serialization.EnableReflectionContractDiscovery'
                assert (switch not in properties) if policy == 'absent' else (properties.get(switch) is (policy == 'true'))
                command([str(cell / 'published' / 'P2StreamingDeployment'), mode], cell, 'run', env)
                lines = (cell / 'run.stdout').read_text().splitlines()
                assert lines[1:-1] == expected and lines[-1] == 'P2STREAMING PASS markers=21', cell
                assert f'mode={mode} switch={policy} ' in lines[0], cell
                assert not (cell / 'run.stderr').read_bytes(), cell
        (root / 'result.json').write_text(json.dumps({'status': 'complete'}))
    except BaseException as exc:
        (root / 'result.json').write_text(json.dumps({'status': 'failed', 'error': type(exc).__name__ + ': ' + str(exc)}))
        raise
    finally:
        (root / 'end.utc').write_text(utc())
    print('9 fresh processes; 189 ordered PASS markers; independent custody/warning review still required')


if __name__ == '__main__':
    main()
