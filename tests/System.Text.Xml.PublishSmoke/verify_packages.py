"""Run the shared smoke cases as external, local-feed-only net10 and net11 consumers."""

import argparse
import hashlib
import json
import shutil
import subprocess
from pathlib import Path
from xml.etree import ElementTree as ET
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
RUNTIME = ("System.Text.Xml", "System.Net.Http.Xml", "System.Text.Xml.AspNetCore", "System.Text.Xml.CoreWCF")
GENERATOR = "System.Text.Xml.SourceGeneration"
PACKAGES = (*RUNTIME, GENERATOR)
VERSION = "0.1.0-localverify"
HOSTS = (("net10.0", "10.0.300", "10.0.8"), ("net11.0", "11.0.101", "11.0.1"))


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def run(directory, name, *arguments):
    log = directory / (name + ".log")
    with log.open("x") as output:
        result = subprocess.run(["dotnet", *arguments], cwd=directory, stdout=output,
                                stderr=subprocess.STDOUT, timeout=300, check=False)
    if result.returncode:
        raise RuntimeError(f"dotnet {name} failed, see {log}")
    return log.read_text().strip()


def pack(feed, configuration):
    hashes = {}
    for name in PACKAGES:
        project = ROOT / "src" / name
        # Use the checkout's SDK selection for packing, even when the output is external.
        log = feed / (name + ".log")
        with log.open("x") as output:
            subprocess.run(["dotnet", "pack", project / (name + ".csproj"), "--no-build",
                            "--no-restore", "-c", configuration, "-o", feed, "-p:Version=" + VERSION],
                           cwd=ROOT, stdout=output, stderr=subprocess.STDOUT, check=True, timeout=300)
        with ZipFile(feed / f"{name}.{VERSION}.nupkg") as package:
            if name == GENERATOR:
                assets = {"analyzers/dotnet/cs": "net10.0"}
            else:
                assets = {f"lib/{tfm}": tfm for tfm, _, _ in HOSTS}
            expected = {f"{folder}/{name}.dll" for folder in assets}
            dlls = [item for item in package.namelist() if item.lower().endswith(".dll")]
            if sorted(dlls) != sorted(expected):
                raise ValueError(f"Unexpected DLLs in {name}: {dlls}")
            for folder, tfm in assets.items():
                asset = f"{folder}/{name}.dll"
                sha = digest(project / "bin" / configuration / tfm / (name + ".dll"))
                if hashlib.sha256(package.read(asset)).hexdigest() != sha:
                    raise ValueError(f"Packaged binary differs from selected build: {asset}")
                hashes[asset] = sha
    return hashes


def consume(feed, dependencies, configuration, hashes, tfm, sdk, runtime):
    work = feed.parent / tfm
    work.mkdir()
    (work / "global.json").write_text(json.dumps({"sdk": {"version": sdk, "rollForward": "disable"}}))
    if run(work, "host", "--version") != sdk:
        raise ValueError(f"Expected SDK {sdk}")
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    mapping = ET.SubElement(config, "packageSourceMapping")
    ET.SubElement(mapping, "clear")
    for key, location, patterns in (("local", feed, PACKAGES), ("dependencies", dependencies, ("*",))):
        ET.SubElement(sources, "add", key=key, value=str(location))
        source = ET.SubElement(mapping, "packageSource", key=key)
        for pattern in patterns:
            ET.SubElement(source, "package", pattern=pattern)
    ET.ElementTree(config).write(work / "NuGet.Config", encoding="utf-8")
    refs = "\n".join(f'    <PackageReference Include="{name}" Version="[{VERSION}]" />' for name in PACKAGES)
    (work / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <RuntimeFrameworkVersion>{runtime}</RuntimeFrameworkVersion>
    <RollForward>Disable</RollForward>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
{refs}
  </ItemGroup>
</Project>
""")
    shutil.copyfile(HERE / "Cases/aot-gate.cs", work / "Program.cs")
    (work / "Binding.cs").write_text("""using System.Runtime.CompilerServices;
internal static class Binding
{
    [ModuleInitializer]
    internal static void Check() => _ = new System.Text.Xml.CoreWCF.UseSystemTextXmlAttribute();
}
""")
    cache = feed.parent / (tfm + "-cache")
    run(work, "restore", "restore", "--configfile", "NuGet.Config", "--packages", cache,
        "-p:NuGetAudit=false", "-p:DisableImplicitNuGetFallbackFolder=true")
    assets = json.loads((work / "obj/project.assets.json").read_text())
    for name in PACKAGES:
        key = f"{name}/{VERSION}"
        item = assets["libraries"][key]
        if item["type"] != "package":
            raise ValueError(f"Expected a package reference to {key}")
        package = cache / item["path"]
        path = f"analyzers/dotnet/cs/{name}.dll" if name == GENERATOR else f"lib/{tfm}/{name}.dll"
        if digest(package / path) != hashes[path]:
            raise ValueError(f"Wrong restored binary for {name}")
    run(work, "build", "build", "-c", configuration, "--no-restore")
    binaries = work / "bin" / configuration / tfm
    for name in RUNTIME:
        if digest(binaries / (name + ".dll")) != hashes[f"lib/{tfm}/{name}.dll"]:
            raise ValueError(f"Wrong consumer asset for {name}")
    if (binaries / (GENERATOR + ".dll")).exists():
        raise ValueError("Generator must only be an analyzer")
    stdout = run(work, "execute", "--fx-version", runtime, "--roll-forward", "Disable",
                 binaries / "Consumer.dll", "jit")
    if f"RUNTIME {runtime} jit" not in stdout.splitlines() or not stdout.endswith("PASS aot-gate"):
        raise ValueError(f"Missing runtime or completion marker for {tfm}")
    print(f"PASS {tfm} SDK {sdk} runtime {runtime} {configuration}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="fresh directory outside this checkout")
    parser.add_argument("dependencies", type=Path, help="local NuGet source for the CoreWCF dependency graph")
    parser.add_argument("-c", "--configuration", choices=("Release", "Debug"), default="Release")
    args = parser.parse_args()
    out = args.output.resolve()
    deps = args.dependencies.resolve()
    if out.is_relative_to(ROOT) or not deps.is_dir() or out.is_relative_to(deps):
        parser.error("Use a separate external output directory and an existing local dependency source")
    out.mkdir()
    feed = out / "feed"
    feed.mkdir()
    hashes = pack(feed, args.configuration)
    (out / "assets.json").write_text(json.dumps(hashes, indent=2) + "\n")
    for host in HOSTS:
        consume(feed, deps, args.configuration, hashes, *host)


if __name__ == "__main__":
    main()
