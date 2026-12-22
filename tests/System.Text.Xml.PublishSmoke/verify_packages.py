"""Pack and verify all 51 System.Text.Xml packages as external, local-feed-only net10 and net11 consumers."""

import argparse
import hashlib
import json
import re
import shutil
import subprocess
from pathlib import Path
from xml.etree import ElementTree as ET
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
ALL_TFM_RUNTIME = (
    "System.Text.Xml",
    "System.Net.Http.Xml",
    "System.Text.Xml.AspNetCore",
    "System.Text.Xml.CoreWCF",
    "System.Text.Xml.CoreWCF.Security",
    "System.Text.Xml.Cryptography",
    "System.Text.Xml.Cryptography.Legacy",
    "System.Text.Xml.XPath",
    "System.Text.Xml.Schema",
    "System.Text.Xml.Schematron",
    "System.Text.Xml.Json",
    "System.Text.Xml.Json.AspNetCore",
    "System.Text.Xml.Trivia",
    "System.Text.Xml.Svg.Sanitizer",
    "System.Text.Xml.Packaging.Zip",
    "System.Text.Xml.Catalogs",
    "System.Text.Xml.Linking",
    "System.Text.Xml.Cryptography.XAdES",
    "System.Text.Xml.Packaging.Asic",
    "System.Text.Xml.Saml2",
    "System.Text.Xml.As4",
    "System.Text.Xml.Iso20022",
    "System.Text.Xml.XPath2",
    "System.Text.Xml.RelaxNg",
    "System.Text.Xml.DtdInfoset",
    "System.Text.Xml.Xbrl",
    "System.Text.Xml.Fpml",
    "System.Text.Xml.EInvoicing",
    "System.Text.Xml.TaxFiling",
    "System.Text.Xml.LegalDocML",
    "System.Text.Xml.Niem",
    "System.Text.Xml.CodeLists",
    "System.Text.Xml.Wsdl",
    "System.Text.Xml.ReliableMessaging",
    "System.Text.Xml.Epub",
    "System.Text.Xml.Publishing",
    "System.Text.Xml.S1000D",
    "System.Text.Xml.Manufacturing",
    "System.Text.Xml.Geospatial.Gpx",
    "System.Text.Xml.Geospatial.Kml",
    "System.Text.Xml.Geospatial.Gml",
    "System.Text.Xml.Geospatial.Metadata",
    "System.Text.Xml.Media.TimedText",
    "System.Text.Xml.Media.Dash",
    "System.Text.Xml.Media.Imf",
    "System.Text.Xml.Media.Broadcast",
    "System.Text.Xml.BuildTools",
    "System.Text.Xml.Localization",
)
NET11_ONLY_RUNTIME = ("System.Text.Xml.Compression",)
GENERATOR = "System.Text.Xml.SourceGeneration"
ANALYZERS = "System.Text.Xml.Analyzers"
DEV_PACKAGES = frozenset({GENERATOR, ANALYZERS})
PROJECT_DIR_OVERRIDES = {ANALYZERS: "System.Text.Xml.CodeFixes"}
BUNDLED_ANALYZER_DLLS = (
    "System.Text.Xml.Analyzers.dll",
    "System.Text.Xml.CodeFixes.dll",
)
PACKAGES = (*ALL_TFM_RUNTIME, *NET11_ONLY_RUNTIME, GENERATOR, ANALYZERS)
DOTNET_LICENSE_PACKAGES = frozenset({"System.Text.Xml", "System.Text.Xml.CoreWCF"})
VERSION = "0.1.0-localverify"
HOSTS = (("net10.0", "10.0.405", "10.0.16"), ("net11.0", "11.0.101", "11.0.1"))
MARKDOWN_LINK_RE = re.compile(r"\]\(([^)]+)\)")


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


def runtime_packages_for_tfm(tfm):
    if tfm == "net11.0":
        return (*ALL_TFM_RUNTIME, *NET11_ONLY_RUNTIME)
    return ALL_TFM_RUNTIME


def packages_for_tfm(tfm):
    return (*runtime_packages_for_tfm(tfm), GENERATOR)


def check_readme_and_metadata(name, package, manifest):
    icon_entry = manifest.findtext("./{*}metadata/{*}icon")
    if icon_entry != "icon.png":
        raise ValueError(f"{name}.nuspec missing <icon>icon.png</icon>: got {icon_entry!r}")
    readme_entry = manifest.findtext("./{*}metadata/{*}readme")
    if readme_entry != "README.md":
        raise ValueError(f"{name}.nuspec missing <readme>README.md</readme>: got {readme_entry!r}")
    names = set(package.namelist())
    if "icon.png" not in names:
        raise ValueError(f"{name} package is missing icon.png")
    if "README.md" not in names:
        raise ValueError(f"{name} package is missing README.md")
    readme_text = re.sub(r"```.*?```", "", package.read("README.md").decode("utf-8"), flags=re.DOTALL)
    for target in MARKDOWN_LINK_RE.findall(readme_text):
        cleaned = target.strip()
        if cleaned.startswith(("http://", "https://", "#", "mailto:")):
            continue
        raise ValueError(f"{name} packed README.md contains relative link: {cleaned!r}")
    if name in DEV_PACKAGES:
        dev_dep = manifest.findtext("./{*}metadata/{*}developmentDependency")
        if dev_dep != "true":
            raise ValueError(f"{name}.nuspec must set <developmentDependency>true</developmentDependency>, got {dev_dep!r}")
    if name in DOTNET_LICENSE_PACKAGES and "DOTNET-LICENSE.txt" not in names:
        raise ValueError(f"{name} package is missing DOTNET-LICENSE.txt")


def pack(feed, configuration):
    hashes = {}
    for name in PACKAGES:
        project_name = PROJECT_DIR_OVERRIDES.get(name, name)
        project = ROOT / "src" / project_name
        # Use the checkout's SDK selection for packing, even when the output is external.
        log = feed / (name + ".log")
        with log.open("x") as output:
            subprocess.run(["dotnet", "pack", project / (project_name + ".csproj"), "--no-build",
                            "--no-restore", "-c", configuration, "-o", feed, "-p:Version=" + VERSION],
                           cwd=ROOT, stdout=output, stderr=subprocess.STDOUT, check=True, timeout=300)
        nupkg = feed / f"{name}.{VERSION}.nupkg"
        if name not in DEV_PACKAGES:
            snupkg = feed / f"{name}.{VERSION}.snupkg"
            if not snupkg.is_file():
                raise ValueError(f"Missing symbol package for {name}: {snupkg}")
        with ZipFile(nupkg) as package:
            manifest = ET.fromstring(package.read(f"{name}.nuspec"))
            check_readme_and_metadata(name, package, manifest)
            if name == "System.Text.Xml.CoreWCF":
                check_adapter_groups(manifest)
            elif name == "System.Text.Xml.CoreWCF.Security":
                check_corewcf_security_groups(manifest)
            codefixes_bin = ROOT / "src" / "System.Text.Xml.CodeFixes" / "bin" / configuration / "netstandard2.0"
            if name == GENERATOR:
                expected_assets = {
                    f"analyzers/dotnet/cs/{name}.dll": project / "bin" / configuration / "net10.0" / f"{name}.dll",
                }
            elif name == ANALYZERS:
                expected_assets = {
                    f"analyzers/dotnet/cs/{dll}": codefixes_bin / dll
                    for dll in BUNDLED_ANALYZER_DLLS
                }
            elif name in NET11_ONLY_RUNTIME:
                expected_assets = {
                    f"lib/net11.0/{name}.dll": project / "bin" / configuration / "net11.0" / f"{name}.dll",
                }
            else:
                expected_assets = {
                    f"lib/{tfm}/{name}.dll": project / "bin" / configuration / tfm / f"{name}.dll"
                    for tfm, _, _ in HOSTS
                }
                if name == "System.Text.Xml":
                    for dll in BUNDLED_ANALYZER_DLLS:
                        expected_assets[f"analyzers/dotnet/cs/{dll}"] = codefixes_bin / dll
            dlls = [item for item in package.namelist() if item.lower().endswith(".dll")]
            if sorted(dlls) != sorted(expected_assets):
                raise ValueError(f"Unexpected DLLs in {name}: {dlls} (expected {sorted(expected_assets)})")
            for asset, binary_path in expected_assets.items():
                sha = digest(binary_path)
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
    active_runtime = runtime_packages_for_tfm(tfm)
    active_packages = packages_for_tfm(tfm)
    refs = "\n".join(f'    <PackageReference Include="{name}" Version="[{VERSION}]" />' for name in active_packages)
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
    for extra in sorted((HERE / "Cases").glob("aot-gate-*.cs")):
        shutil.copyfile(extra, work / extra.name)
    (work / "Binding.cs").write_text("""using System;
using System.Runtime.CompilerServices;
using System.Text.Xml.CoreWCF.Security;

internal static class Binding
{
    [ModuleInitializer]
    internal static void Check()
    {
        _ = new System.Text.Xml.CoreWCF.UseSystemTextXmlAttribute();
        var cache = new BoundedMemoryReplayCache(maxEntries: 64);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (cache.CheckAndRecord("pkg-smoke-key", now.AddMinutes(5), now) != XmlReplayCheckResult.Accepted)
            throw new InvalidOperationException("BoundedMemoryReplayCache first check did not accept.");
        if (cache.CheckAndRecord("pkg-smoke-key", now.AddMinutes(5), now) != XmlReplayCheckResult.Replayed)
            throw new InvalidOperationException("BoundedMemoryReplayCache duplicate check did not detect replay.");
        byte[] rst = WsTrustSerializer.SerializeRst(new WsTrustRequestSecurityToken
        {
            RequestType = WsTrustConstants.IssueRequestType,
        });
        if (rst.Length == 0)
            throw new InvalidOperationException("WsTrustSerializer produced empty RST.");
    }
}
""")
    cache = feed.parent / (tfm + "-cache")
    run(work, "restore", "restore", "--configfile", "NuGet.Config", "--packages", cache,
        "-p:NuGetAudit=false", "-p:DisableImplicitNuGetFallbackFolder=true")
    assets = json.loads((work / "obj/project.assets.json").read_text())
    for name in active_packages:
        key = f"{name}/{VERSION}"
        item = assets["libraries"][key]
        if item["type"] != "package":
            raise ValueError(f"Expected a package reference to {key}")
        package = cache / item["path"]
        path = f"analyzers/dotnet/cs/{name}.dll" if name == GENERATOR else f"lib/{tfm}/{name}.dll"
        if digest(package / path) != hashes[path]:
            raise ValueError(f"Wrong restored binary for {name}")
        if name == "System.Text.Xml":
            for dll in BUNDLED_ANALYZER_DLLS:
                bundled_path = f"analyzers/dotnet/cs/{dll}"
                if digest(package / bundled_path) != hashes[bundled_path]:
                    raise ValueError(f"Wrong restored bundled analyzer for {name}: {bundled_path}")
    run(work, "build", "build", "-c", configuration, "--no-restore")
    binaries = work / "bin" / configuration / tfm
    for name in active_runtime:
        if digest(binaries / (name + ".dll")) != hashes[f"lib/{tfm}/{name}.dll"]:
            raise ValueError(f"Wrong consumer asset for {name}")
    if (binaries / (GENERATOR + ".dll")).exists():
        raise ValueError("Generator must only be an analyzer")
    for dll in BUNDLED_ANALYZER_DLLS:
        if (binaries / dll).exists():
            raise ValueError(f"Bundled analyzer must not copy to consumer output: {dll}")
    stdout = run(work, "execute", "--fx-version", runtime, "--roll-forward", "Disable",
                 binaries / "Consumer.dll", "jit")
    if f"RUNTIME {runtime} jit" not in stdout.splitlines() or not stdout.endswith("PASS aot-gate"):
        raise ValueError(f"Missing runtime or completion marker for {tfm}")
    print(f"PASS {tfm} ({len(active_packages)} packages) SDK {sdk} runtime {runtime} {configuration}", flush=True)


def serviced_versions(tfm):
    return {
        "Microsoft.AspNetCore.WebUtilities": "2.3.15",
        "Microsoft.Bcl.Cryptography": {"net10.0": "10.0.16", "net11.0": "11.0.1"}[tfm],
    }


def check_adapter_groups(manifest):
    groups = manifest.findall("./{*}metadata/{*}dependencies/{*}group")
    if sorted(g.get("targetFramework") for g in groups) != sorted(tfm for tfm, _, _ in HOSTS):
        raise ValueError("Unexpected CoreWCF package target groups")
    for group in groups:
        tfm = group.get("targetFramework")
        for name, version in serviced_versions(tfm).items():
            selected = [dep.get("version") for dep in group if dep.get("id") == name]
            if selected != [version]:
                raise ValueError(f"Expected {name} {version} in the {tfm} group, got {selected}")


def check_corewcf_security_groups(manifest):
    groups = manifest.findall("./{*}metadata/{*}dependencies/{*}group")
    if sorted(g.get("targetFramework") for g in groups) != sorted(tfm for tfm, _, _ in HOSTS):
        raise ValueError("Unexpected CoreWCF.Security package target groups")
    for group in groups:
        tfm = group.get("targetFramework")
        expected = {"net10.0": "10.0.16", "net11.0": "11.0.1"}[tfm]
        selected = [dep.get("version") for dep in group if dep.get("id") == "Microsoft.Bcl.Cryptography"]
        if selected != [expected]:
            raise ValueError(f"Expected Microsoft.Bcl.Cryptography {expected} in CoreWCF.Security {tfm} group, got {selected}")


def consume_adapter(feed, configuration, hashes, tfm, sdk, runtime, web):
    """Restore the packed adapter without a direct reference to the core or either serviced package."""
    label = "soap" if web else "plain"
    work = feed.parent / f"{tfm}-{label}"
    work.mkdir()
    for file in ("global.json", "NuGet.Config"):
        shutil.copyfile(feed.parent / tfm / file, work / file)
    if run(work, "host", "--version") != sdk:
        raise ValueError(f"Wrong SDK for {tfm} {label}")
    sample = ROOT / "samples/System.Text.Xml.CoreWCF.Sample"
    if web:
        # Run the real server and stock ServiceModel client against packages only.
        project = ET.parse(sample / "System.Text.Xml.CoreWCF.Sample.csproj").getroot()
        cpm_versions = {
            elem.get("Include"): elem.get("Version")
            for elem in ET.parse(ROOT / "Directory.Packages.props").getroot().findall(".//PackageVersion")
            if elem.get("Include") and elem.get("Version")
        }
        for item_group in project.findall("./ItemGroup"):
            for pref in list(item_group.findall("ProjectReference")):
                item_group.remove(pref)
            for pkg_ref in item_group.findall("PackageReference"):
                pkg_id = pkg_ref.get("Include")
                if not pkg_ref.get("Version") and pkg_id in cpm_versions:
                    pkg_ref.set("Version", cpm_versions[pkg_id])
        group = project.find("./ItemGroup")
        shutil.copyfile(sample / "Program.cs", work / "Program.cs")
    else:
        project = ET.fromstring("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup />
</Project>""")
        group = project.find("ItemGroup")
        (work / "Program.cs").write_text("""using System;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;

_ = new UseSystemTextXmlAttribute();
var bytes = XmlSerializer.SerializeToUtf8Bytes(new Envelope { Value = "plain" });
if (XmlSerializer.Deserialize<Envelope>(bytes)?.Value != "plain")
    throw new InvalidOperationException("XML round trip failed.");
Console.WriteLine("PASS");

public class Envelope { public string Value { get; set; } }
""")
    ET.SubElement(group, "PackageReference", Include="System.Text.Xml.CoreWCF", Version=f"[{VERSION}]")
    props = project.find("PropertyGroup")
    for element in props.findall("TargetFrameworks"):
        props.remove(element)
    for key, value in (("TargetFramework", tfm), ("RuntimeFrameworkVersion", runtime),
                       ("RollForward", "Disable"), ("TreatWarningsAsErrors", "true")):
        ET.SubElement(props, key).text = value
    forbidden = set(serviced_versions(tfm)) | {"System.Text.Xml"}
    if project.findall(".//ProjectReference") or any(dep.get("Include") in forbidden
                                                     for dep in project.findall(".//PackageReference")):
        raise ValueError("A direct consumer reference would mask the package dependencies")
    ET.ElementTree(project).write(work / "Consumer.csproj", encoding="utf-8")

    cache = feed.parent / f"{tfm}-{label}-cache"
    run(work, "restore", "restore", "--configfile", "NuGet.Config", "--packages", cache,
        "-p:NuGetAudit=false", "-p:DisableImplicitNuGetFallbackFolder=true")
    assets = json.loads((work / "obj/project.assets.json").read_text())
    target = assets["targets"][tfm]
    run(work, "build", "build", "-c", configuration, "--no-restore")
    binaries = work / "bin" / configuration / tfm
    for name in ("System.Text.Xml", "System.Text.Xml.CoreWCF"):
        key = f"{name}/{VERSION}"
        if target[key]["type"] != "package" or digest(binaries / (name + ".dll")) != hashes[f"lib/{tfm}/{name}.dll"]:
            raise ValueError(f"Wrong {name} asset for {tfm} {label}")
    for name, version in serviced_versions(tfm).items():
        selected = [key for key in target if key.startswith(name + "/")]
        binary = binaries / (name + ".dll")
        if web and name == "Microsoft.AspNetCore.WebUtilities":
            if selected or binary.exists():
                raise ValueError(f"Expected the shared framework to supply {name} on {tfm}")
            continue
        key = f"{name}/{version}"
        if selected != [key] or target[key]["type"] != "package":
            raise ValueError(f"Unexpected {name} dependency on {tfm} in {label}: {selected}")
        [asset] = [file for file in target[key]["runtime"] if file.endswith("/" + binary.name)]
        if digest(binary) != digest(cache / assets["libraries"][key]["path"] / asset):
            raise ValueError(f"Runtime copy of {name} differs from {key}")
    entry = project.findtext("PropertyGroup/AssemblyName", default="Consumer") + ".dll"
    stdout = run(work, "execute", "--fx-version", runtime, "--roll-forward", "Disable", binaries / entry)
    if "PASS" not in stdout.splitlines():
        raise ValueError(f"Missing CoreWCF {label} completion marker for {tfm}")
    print(f"PASS CoreWCF {label} {tfm} SDK {sdk} runtime {runtime} {configuration}", flush=True)


def verify_bundled_analyzers(feed, configuration, tfm, sdk, runtime):
    """Verify packed System.Text.Xml.nupkg transitively activates core and companion analyzers in real dotnet build."""
    work = feed.parent / f"{tfm}-bundled-analyzers"
    work.mkdir()
    for file in ("global.json", "NuGet.Config"):
        shutil.copyfile(feed.parent / tfm / file, work / file)
    if run(work, "host", "--version") != sdk:
        raise ValueError(f"Wrong SDK for {tfm} bundled-analyzers")
    (work / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <RuntimeFrameworkVersion>{runtime}</RuntimeFrameworkVersion>
    <RollForward>Disable</RollForward>
    <OutputType>Library</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="System.Text.Xml.XPath" Version="[{VERSION}]" />
    <PackageReference Include="System.Text.Xml.Packaging.Zip" Version="[{VERSION}]" />
    <PackageReference Include="System.Text.Xml.Svg.Sanitizer" Version="[{VERSION}]" />
    <PackageReference Include="System.Text.Xml.Catalogs" Version="[{VERSION}]" />
    <PackageReference Include="System.Text.Xml.XPath2" Version="[{VERSION}]" />
    <PackageReference Include="System.Text.Xml.EInvoicing" Version="[{VERSION}]" />
  </ItemGroup>
</Project>
""")
    (work / "Probe.cs").write_text("""using System.Text.Xml;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Dom;
using System.Text.Xml.EInvoicing;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.Svg.Sanitizer;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;

public static class Probe
{
    public sealed class Item { public int Id { get; set; } }

    public static string Serialize(Item item)
    {
        var opts = new XmlSerializerOptions { WriteIndented = true };
        return XmlSerializer.Serialize(item, opts);
    }

    public static string Query(XmlDocument doc)
    {
        var expr = XmlXPathExpression.Compile("string(/root/id)");
        return expr.EvaluateString(doc);
    }

    public static int QueryXPath2(XmlDocument doc)
    {
        var expr = XmlXPath2Expression.Compile("//item");
        return expr.EvaluateNodes(doc).Count;
    }

    public static OpcPackageOptions UnsafeOpc() => new() { AllowExternalRelationships = true };

    public static SvgSanitizerOptions UnsafeSvg() => new() { AllowExternalLinks = true };

    public static XmlCatalogOptions UnsafeCatalog() => new() { PrivacySafeDiagnostics = false };

    public static void UncheckedInvoice()
    {
        var result = En16931Validator.Validate("<Invoice/>"u8);
        _ = result.ToString();
    }
}
""")
    cache = feed.parent / f"{tfm}-bundled-analyzers-cache"
    run(work, "restore", "restore", "--configfile", "NuGet.Config", "--packages", cache,
        "-p:NuGetAudit=false", "-p:DisableImplicitNuGetFallbackFolder=true")
    build_out = run(work, "build", "build", "-c", configuration, "--no-restore", "-p:TreatWarningsAsErrors=false")
    expected_ids = ("STX2001", "STX7004", "STX7020", "STX8001", "STX8010", "STX8030", "STX8200")
    for expected_id in expected_ids:
        if f"warning {expected_id}:" not in build_out:
            raise ValueError(
                f"Expected bundled analyzer diagnostic {expected_id} in {tfm} build output:\n{build_out}")
    binaries = work / "bin" / configuration / tfm
    for dll in BUNDLED_ANALYZER_DLLS:
        if (binaries / dll).exists():
            raise ValueError(f"Bundled analyzer must not copy to consumer output: {dll}")
    print(f"PASS bundled-analyzers {tfm} ({', '.join(expected_ids)}) SDK {sdk} {configuration}", flush=True)


def verify_core_only_analyzers_clean(feed, configuration, tfm, sdk, runtime):
    """Verify core-only consumers build with zero warnings when companion packages are not referenced."""
    work = feed.parent / f"{tfm}-core-only-analyzers"
    work.mkdir()
    for file in ("global.json", "NuGet.Config"):
        shutil.copyfile(feed.parent / tfm / file, work / file)
    if run(work, "host", "--version") != sdk:
        raise ValueError(f"Wrong SDK for {tfm} core-only-analyzers")
    (work / "CoreConsumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <RuntimeFrameworkVersion>{runtime}</RuntimeFrameworkVersion>
    <RollForward>Disable</RollForward>
    <OutputType>Library</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="System.Text.Xml" Version="[{VERSION}]" />
  </ItemGroup>
</Project>
""")
    (work / "CleanProbe.cs").write_text("""using System.Text.Xml;

public static class CleanProbe
{
    private static readonly XmlSerializerOptions s_options = new() { WriteIndented = true };

    public sealed class Item { public int Id { get; set; } }

    public static string Serialize(Item item) => XmlSerializer.Serialize(item, s_options);
}
""")
    cache = feed.parent / f"{tfm}-core-only-analyzers-cache"
    run(work, "restore", "restore", "--configfile", "NuGet.Config", "--packages", cache,
        "-p:NuGetAudit=false", "-p:DisableImplicitNuGetFallbackFolder=true")
    build_out = run(work, "build", "build", "-c", configuration, "--no-restore", "-p:TreatWarningsAsErrors=true")
    if "warning STX" in build_out:
        raise ValueError(f"Unexpected STX warning in core-only {tfm} build:\n{build_out}")
    binaries = work / "bin" / configuration / tfm
    for dll in BUNDLED_ANALYZER_DLLS:
        if (binaries / dll).exists():
            raise ValueError(f"Bundled analyzer must not copy to consumer output: {dll}")
    print(f"PASS core-only-analyzers {tfm} (0 warnings) SDK {sdk} {configuration}", flush=True)


def verify_standalone_analyzers(feed, configuration, tfm, sdk, runtime):
    """Verify standalone System.Text.Xml.Analyzers.nupkg fires STX3001 and STX8005 with zero STX runtime dep."""
    work = feed.parent / f"{tfm}-standalone-analyzers"
    work.mkdir()
    for file in ("global.json", "NuGet.Config"):
        shutil.copyfile(feed.parent / tfm / file, work / file)
    if run(work, "host", "--version") != sdk:
        raise ValueError(f"Wrong SDK for {tfm} standalone-analyzers")
    (work / ".editorconfig").write_text("""root = true

[*.cs]
dotnet_analyzer_diagnostic.category-System.Text.Xml.Migration.severity = warning
""")
    (work / "LegacyConsumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>{tfm}</TargetFramework>
    <RuntimeFrameworkVersion>{runtime}</RuntimeFrameworkVersion>
    <RollForward>Disable</RollForward>
    <OutputType>Library</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="{ANALYZERS}" Version="[{VERSION}]" PrivateAssets="all" />
  </ItemGroup>
</Project>
""")
    (work / "Legacy.cs").write_text("""using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Serialization;

public static class Legacy
{
    public sealed class Order { public int Id { get; set; } }

    public static XmlSerializer Create() => new XmlSerializer(typeof(Order));

    public static void ReadArchive(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        using Stream entry = archive.GetEntry("content.xml")!.Open();
        using var reader = XmlReader.Create(entry);
    }
}
""")
    cache = feed.parent / f"{tfm}-standalone-analyzers-cache"
    run(work, "restore", "restore", "--configfile", "NuGet.Config", "--packages", cache,
        "-p:NuGetAudit=false", "-p:DisableImplicitNuGetFallbackFolder=true")
    assets = json.loads((work / "obj/project.assets.json").read_text())
    if f"System.Text.Xml/{VERSION}" in assets["libraries"]:
        raise ValueError("Standalone System.Text.Xml.Analyzers must not pull in System.Text.Xml runtime package")
    build_out = run(work, "build", "build", "-c", configuration, "--no-restore", "-p:TreatWarningsAsErrors=false")
    for expected_id in ("STX3001", "STX8005"):
        if f"warning {expected_id}:" not in build_out:
            raise ValueError(
                f"Expected standalone migration diagnostic {expected_id} in {tfm} build output:\n{build_out}")
    binaries = work / "bin" / configuration / tfm
    for dll in BUNDLED_ANALYZER_DLLS:
        if (binaries / dll).exists():
            raise ValueError(f"Standalone analyzer must not copy to consumer output: {dll}")
    print(f"PASS standalone-analyzers {tfm} (STX3001, STX8005, zero runtime dep) SDK {sdk} {configuration}", flush=True)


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
        for web in (False, True):
            consume_adapter(feed, args.configuration, hashes, *host, web)
        verify_bundled_analyzers(feed, args.configuration, *host)
        verify_core_only_analyzers_clean(feed, args.configuration, *host)
        verify_standalone_analyzers(feed, args.configuration, *host)


if __name__ == "__main__":
    main()
