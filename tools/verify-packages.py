#!/usr/bin/env python3
"""Verify local packages on the pinned SDK; retain all outputs, publish nothing."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
VERSION = "0.0.0-local"
RUNTIME = "System.Text.Xml"
GENERATOR = "System.Text.Xml.SourceGeneration"

CONSUMER = r'''
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Serializer = System.Text.Xml.XmlSerializer;

public static class Program
{
    public static void Main()
    {
        const string wire = "<record id=\"11\"><name>tea &amp; coffee 😀</name><later>17</later></record>";
        var supplied = new XmlSerializerOptions { MaxDepth = 8 };
        var context = new PackageContext(supplied);
        var info = context.RecordInfo;
        Check(ReferenceEquals(supplied, context.Options) && supplied.IsReadOnly, "options identity/freeze");
        Check(ReferenceEquals(context.Options.TypeInfoResolver, context) &&
              ReferenceEquals(context.GetTypeInfo(typeof(Record)), info), "context resolver binding");
        Check(ReferenceEquals(info, new PackageContext().RecordInfo), "shared definitions");
        Check(info.UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow, "declared policy");
        Check(context.Options.UnmappedMemberHandling == XmlUnmappedMemberHandling.Skip, "global fallback control");
        Check(info.OnSerializing is not null && info.OnSerialized is not null &&
              info.OnDeserializing is not null && info.OnDeserialized is not null, "lifecycle discovery");
        Check(PackageContext.Default.Options.MaxDepth == 8, "generated defaults");
        var value = new Record { Id = 11, Name = "tea & coffee 😀", Later = 17 };
        Check(Serializer.Serialize(value, context) == wire, "generated exact wire/order");
        Trace("serializing:11:17", "serialized:11:17");
        Check(Serializer.Serialize(value, new XmlSerializerOptions()) == wire, "reflection equivalence");
        Trace("serializing:11:17", "serialized:11:17");
        Check(Serializer.Serialize((object)value, context.Options, (XmlTypeInfo)info) == wire, "untyped metadata write");
        Trace("serializing:11:17", "serialized:11:17");
        byte[] bytes = Serializer.SerializeToUtf8Bytes(value, context);
        Check(Encoding.UTF8.GetString(bytes) == wire, "UTF8 output");
        Trace("serializing:11:17", "serialized:11:17");
        using var output = new MemoryStream();
        Serializer.Serialize(output, value, context.Options, info);
        Check(output.CanWrite && output.ToArray().SequenceEqual(bytes), "borrowed write stream");
        Trace("serializing:11:17", "serialized:11:17");
        int before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(wire, context.Options, info));
        Check(Record.Constructed == before + 1, "factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Values(Serializer.Deserialize(wire, context.Options, (XmlTypeInfo)info));
        Trace("deserializing:0:0", "deserialized:11:17");
        Values(Serializer.Deserialize<Record>(bytes.AsSpan(), context.Options, info));
        Trace("deserializing:0:0", "deserialized:11:17");
        using var input = new MemoryStream(bytes);
        Values(Serializer.Deserialize<Record>(input, context));
        Check(input.CanRead, "borrowed read stream");
        Trace("deserializing:0:0", "deserialized:11:17");
        Reject(() => Serializer.Deserialize<Record>(wire.Replace("<later>", "<extra/><later>"), context), "Unmapped XML member '{}extra'.");
        Reject(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'x'>]>" + wire, context), "DTD is prohibited");
        var dtd = new PackageContext(new XmlSerializerOptions { AllowDtd = true });
        Record.Events.Clear();
        Values(Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'tea &amp; coffee 😀'>]>" +
            wire.Replace("tea &amp; coffee 😀", "&e;"), dtd));
        Trace("deserializing:0:0", "deserialized:11:17");
        Reject(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e SYSTEM 'urn:stx:blocked'>]>" +
            wire.Replace("tea &amp; coffee 😀", "&e;"), dtd), "External XML entities and DTDs are not permitted.");
        // The failed external read above may leave its before-read callback; start a new phase.
        Record.Events.Clear();
        Check(Environment.Version.ToString() == "10.0.8", "application runtime");
        var generated = PackageContext.Default;
        Check(generated.Options.PropertyNameCaseInsensitive && generated.Options.IsReadOnly &&
              ReferenceEquals(generated.Options, generated.Options) && ReferenceEquals(generated, generated.Options.TypeInfoResolver),
              "generated case default identity/freeze");
        Check(ReferenceEquals(info, generated.RecordInfo) && !supplied.PropertyNameCaseInsensitive &&
              ReferenceEquals(supplied, context.Options), "shared definition without supplied-options overlay");
        const string alias = "<record iD=\"11\"><nAMe>tea &amp; coffee 😀</nAMe><lATER>17</lATER></record>";
        byte[] aliasBytes = Encoding.UTF8.GetBytes(alias);
        using var aliasInput = new MemoryStream(aliasBytes);
        Func<Record?>[] reads = [
            () => Serializer.Deserialize<Record>(alias, generated),
            () => (Record?)Serializer.Deserialize(alias, typeof(Record), generated),
            () => Serializer.Deserialize<Record>(aliasBytes.AsSpan(), generated),
            () => Serializer.Deserialize<Record>(aliasInput, generated)
        ];
        foreach (var read in reads)
        {
            before = Record.Constructed;
            Values(read()); Check(Record.Constructed == before + 1, "generated alias factory once");
            Trace("deserializing:0:0", "deserialized:11:17");
        }
        Check(aliasInput.CanRead, "borrowed alias stream");
        Reject(() => Serializer.Deserialize<Record>(alias, context), "Unmapped XML member '{}iD'.");
        Trace("deserializing:0:0");
        Reject(() => Serializer.Deserialize<Record>(alias, context.Options, info), "Unmapped XML member '{}iD'.");
        Trace("deserializing:0:0");
        before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(alias, new XmlSerializerOptions { PropertyNameCaseInsensitive = true }, info));
        Check(Record.Constructed == before + 1, "explicit enabled metadata factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Check(Serializer.Serialize(value, generated) == wire, "case setting leaves write names/order unchanged");
        Trace("serializing:11:17", "serialized:11:17");
        Reject(() => Serializer.Deserialize<Record>("<!DOCTYPE record [<!ENTITY e 'x'>]>" + wire, generated), "DTD is prohibited");
        Check(Record.Events.Count == 0, "generated DTD denial precedes model hooks");
        Console.WriteLine("PACKAGE_GENERATED_CASE_SETTING_OK contextReads=4 explicitRead=1 suppliedFalse=2");
        var populated = new XmlSerializerOptions();
        before = Record.Constructed;
        populated.MakeReadOnly(populateMissingResolver: true);
        Check(populated.IsReadOnly && ReferenceEquals(populated.TypeInfoResolver, ReflectionXmlTypeInfoResolver.Instance),
              "explicit reflection population/freeze");
        var reflectionInfo = populated.GetTypeInfo(typeof(Record));
        Check(ReferenceEquals(reflectionInfo, populated.GetTypeInfo(typeof(Record))) &&
              Record.Constructed == before && Record.Events.Count == 0, "freeze/query without model effects");
        populated.MakeReadOnly(false); populated.MakeReadOnly(true);
        Values(Serializer.Deserialize<Record>(wire, populated));
        Check(Record.Constructed == before + 1, "explicit reflection factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        var frozen = new XmlSerializerOptions();
        frozen.MakeReadOnly(false);
        try { frozen.MakeReadOnly(true); throw new InvalidOperationException("Expected frozen resolver rejection"); }
        catch (InvalidOperationException error)
        { Check(error.Message == "Options are read-only after their first use.", "frozen resolver rejection"); }
        Check(frozen.IsReadOnly && frozen.TypeInfoResolver is null, "no frozen resolver retrofit");
        var retained = new XmlSerializerOptions { TypeInfoResolver = context };
        retained.MakeReadOnly(true);
        Check(ReferenceEquals(retained.TypeInfoResolver, context) && ReferenceEquals(retained.GetTypeInfo(typeof(Record)), info) &&
              ReferenceEquals(supplied, context.Options) && Record.Events.Count == 0, "configured resolver/owner preserved");
        Console.WriteLine("PACKAGE_EXPLICIT_REFLECTION_FREEZE_OK");
        Check(Serializer.SerializeToUtf8Bytes((object)value, typeof(Record), context.Options).SequenceEqual(bytes),
              "runtime Type bytes with actual context options");
        Trace("serializing:11:17", "serialized:11:17");
        Check(Serializer.SerializeToUtf8Bytes((object)value, typeof(Record), new XmlSerializerOptions()).SequenceEqual(bytes),
              "runtime Type bytes reflection");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_BYTES_OK");
        using var runtimeStream = new MemoryStream();
        Serializer.Serialize(runtimeStream, (object)value, typeof(Record), context.Options);
        Check(runtimeStream.CanWrite && runtimeStream.ToArray().SequenceEqual(bytes), "runtime Type stream actual context options");
        Trace("serializing:11:17", "serialized:11:17");
        using var reflectionStream = new MemoryStream();
        Serializer.Serialize(reflectionStream, (object)value, typeof(Record), new XmlSerializerOptions());
        Check(reflectionStream.CanWrite && reflectionStream.ToArray().SequenceEqual(bytes), "runtime Type stream reflection");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_STREAM_OK");
        using var runtimeInput = new MemoryStream(bytes, writable: false);
        before = Record.Constructed;
        Values(Serializer.Deserialize(runtimeInput, typeof(Record), context.Options));
        Check(runtimeInput.CanRead && Record.Constructed == before + 1, "runtime Type read actual context options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        using var reflectionInput = new MemoryStream(bytes, writable: false);
        before = Record.Constructed;
        Values(Serializer.Deserialize(reflectionInput, typeof(Record), new XmlSerializerOptions()));
        Check(reflectionInput.CanRead && Record.Constructed == before + 1, "runtime Type read reflection/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_READ_STREAM_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(bytes.AsSpan(), typeof(Record), context.Options));
        Check(Record.Constructed == before + 1, "runtime Type span actual context options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        before = Record.Constructed;
        Values(Serializer.Deserialize(bytes.AsSpan(), typeof(Record), new XmlSerializerOptions()));
        Check(Record.Constructed == before + 1, "runtime Type span reflection/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_READ_SPAN_OK");
        Check(Serializer.SerializeToUtf8Bytes((object)value, typeof(Record), context).SequenceEqual(bytes),
              "runtime Type context bytes");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_BYTES_OK");
        using var runtimeContextStream = new MemoryStream();
        Serializer.Serialize(runtimeContextStream, (object)value, typeof(Record), context);
        Check(runtimeContextStream.CanWrite && runtimeContextStream.ToArray().SequenceEqual(bytes), "runtime Type context stream");
        Trace("serializing:11:17", "serialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_STREAM_OK");
        using var runtimeContextInput = new MemoryStream(bytes, writable: false);
        before = Record.Constructed;
        Values(Serializer.Deserialize(runtimeContextInput, typeof(Record), context));
        Check(runtimeContextInput.CanRead && Record.Constructed == before + 1, "runtime Type context input/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_READ_STREAM_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(bytes.AsSpan(), typeof(Record), context));
        Check(Record.Constructed == before + 1, "runtime Type context span/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_READ_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(wire.AsSpan(), typeof(Record), context.Options));
        Check(Record.Constructed == before + 1, "runtime Type character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CHAR_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(wire.AsSpan(), typeof(Record), context));
        Check(Record.Constructed == before + 1, "runtime Type context character span/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_RUNTIME_TYPE_CONTEXT_CHAR_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize<Record>(wire.AsSpan(), context.Options));
        Check(Record.Constructed == before + 1, "generic character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_GENERIC_CHAR_SPAN_OK");
        before = Record.Constructed;
        Values(Serializer.Deserialize(wire.AsSpan(), context.Options, (XmlTypeInfo)info));
        Check(Record.Constructed == before + 1, "base metadata character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_UNTYPED_METADATA_CHAR_SPAN_OK");
        before = Record.Constructed;
        Record? typedCharacterRecord = Serializer.Deserialize<Record>(wire.AsSpan(), context.Options, info);
        Values(typedCharacterRecord); Check(Record.Constructed == before + 1, "typed metadata character span actual options/factory once");
        Trace("deserializing:0:0", "deserialized:11:17");
        Console.WriteLine("PACKAGE_TYPED_METADATA_CHAR_SPAN_OK");
        var keyPolicy = new PackageKeyPolicy();
        var keyOptions = new XmlSerializerOptions { DictionaryKeyPolicy = keyPolicy };
        var keyContext = new PackageContext(keyOptions);
        string keyWire = Serializer.Serialize(new Dictionary<string, int> { ["a<&😀"] = 17 }, keyContext);
        var keyRead = Serializer.Deserialize<Dictionary<string, int>>(keyWire, keyContext)!;
        Check(keyRead.Count == 1 && keyRead["key:a<&😀"] == 17 && keyPolicy.Calls == 1, "write-only dictionary key values");
        Check(ReferenceEquals(keyOptions, keyContext.Options) && ReferenceEquals(keyPolicy, new XmlSerializerOptions(keyOptions).DictionaryKeyPolicy), "actual policy options/shallow copy");
        Console.WriteLine("PACKAGE_DICTIONARY_KEY_POLICY_OK");
        var camelOptions = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        var camelContext = new PackageContext(camelOptions);
        string camelWire = Serializer.Serialize(new Dictionary<string, int> { ["URLValue<&😀"] = 17 }, camelContext);
        Check(camelWire.Contains("key=\"urlValue&lt;&amp;😀\"", StringComparison.Ordinal) &&
              Serializer.Deserialize<Dictionary<string, int>>(camelWire, camelContext)!["urlValue<&😀"] == 17, "camel key values/literal read");
        Check(ReferenceEquals(XmlNamingPolicy.CamelCase, new XmlSerializerOptions(camelOptions).DictionaryKeyPolicy) &&
              XmlNamingPolicy.CamelCase.ConvertName("ABC DEF") == "abc DEF", "camel singleton/casing");
        try { XmlNamingPolicy.CamelCase.ConvertName(null!); throw new InvalidOperationException("Expected null rejection"); }
        catch (ArgumentNullException error) { Check(error.ParamName == "name", "camel null parameter"); }
        Console.WriteLine("PACKAGE_CAMEL_CASE_POLICY_OK");
        foreach (var policy in new[] { XmlNamingPolicy.KebabCaseLower, XmlNamingPolicy.KebabCaseUpper,
                     XmlNamingPolicy.SnakeCaseLower, XmlNamingPolicy.SnakeCaseUpper })
        {
            var options = new XmlSerializerOptions { DictionaryKeyPolicy = policy };
            var key = "URLValue<&😀";
            var record = new Record { Id = 11, Name = "unchanged & value", Later = 17 };
            string wireValue = Serializer.Serialize(new Dictionary<string, int> { [key] = 17 }, options);
            string transformed = policy.ConvertName(key);
            Check(wireValue.Contains("key=\"" + System.Security.SecurityElement.Escape(transformed) + "\"", StringComparison.Ordinal),
                  "separator key escaping");
            Check(Serializer.Deserialize<Dictionary<string, int>>(wireValue, options)![transformed] == 17,
                  "separator literal key read");
            string recordWire = Serializer.Serialize(record, options);
            Check(recordWire.Contains("<name>unchanged &amp; value</name>", StringComparison.Ordinal) &&
                  recordWire.Contains("<later>17</later>", StringComparison.Ordinal), "separator leaves members unchanged");
            Check(ReferenceEquals(policy, new XmlSerializerOptions(options).DictionaryKeyPolicy) &&
                  ReferenceEquals(policy, policy == XmlNamingPolicy.KebabCaseLower ? XmlNamingPolicy.KebabCaseLower :
                      policy == XmlNamingPolicy.KebabCaseUpper ? XmlNamingPolicy.KebabCaseUpper :
                      policy == XmlNamingPolicy.SnakeCaseLower ? XmlNamingPolicy.SnakeCaseLower : XmlNamingPolicy.SnakeCaseUpper),
                  "separator singleton/shallow copy");
            try { policy.ConvertName(null!); throw new InvalidOperationException("Expected separator null rejection"); }
            catch (ArgumentNullException error) { Check(error.ParamName == "name", "separator null parameter"); }
        }
        Console.WriteLine("PACKAGE_SEPARATOR_CASE_POLICIES_OK");
        Console.WriteLine("PACKAGE_CONSUMER_OK");
    }
    private sealed class PackageKeyPolicy : XmlNamingPolicy
    { public int Calls; public override string ConvertName(string name) { Calls++; return "key:" + name; } }
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static void Values(object? value) => Check(value is Record { Id: 11, Later: 17, Name: "tea & coffee 😀" }, "actual read values");
    private static void Trace(params string[] expected)
    { Check(Record.Events.SequenceEqual(expected), "callback order/values"); Record.Events.Clear(); }
    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (XmlException error)
        { Check(error.ToString().Contains(reason, StringComparison.Ordinal), "Wrong XML rejection: " + error); return; }
        throw new InvalidOperationException("Expected XML rejection: " + reason);
    }
}

[XmlRoot("record")]
[XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
public class Record : IXmlOnSerializing, IXmlOnSerialized, IXmlOnDeserializing, IXmlOnDeserialized
{
    public static List<string> Events { get; } = [];
    public static int Constructed { get; private set; }
    public Record() => Constructed++;
    [XmlElement("later")] [XmlPropertyOrder(1)] public int Later { get; set; }
    [XmlAttribute("id")] public int Id { get; set; }
    [XmlElement("name")] [XmlPropertyOrder(-1)] public string Name { get; set; } = "";
    public void OnSerializing() => Events.Add($"serializing:{Id}:{Later}");
    public void OnSerialized() => Events.Add($"serialized:{Id}:{Later}");
    public void OnDeserializing() => Events.Add($"deserializing:{Id}:{Later}");
    public void OnDeserialized() => Events.Add($"deserialized:{Id}:{Later}");
}
[XmlSourceGenerationOptions(MaxDepth = 8, PropertyNameCaseInsensitive = true)]
[XmlSerializable(typeof(Record), TypeInfoPropertyName = "RecordInfo")]
public partial class PackageContext : XmlSerializerContext;
'''
INVALID = '''
using System.Text.Xml.Serialization;
public static class Program { public static void Main() { } }
public class Model { public int Value { get; set; } }
[XmlSourceGenerationOptions(MaxDepth = 0)]
[XmlSerializable(typeof(Model))]
public partial class BadContext : XmlSerializerContext;
'''


def require(value, message):
    if not value:
        raise RuntimeError(message)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="New evidence directory (must not exist)")
    parser.add_argument("--configuration", choices=("Release", "Debug"), default="Release",
                        help="Existing package DLL configuration")
    parser.add_argument("--consumer-configuration", choices=("Release", "Debug"), default="Release",
                        help="External consumer build and run configuration")
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    work = Path(tempfile.mkdtemp(prefix="stx-package-consumer-")).resolve()
    (output / "work-directory.txt").write_text(str(work) + "\n")
    require(not work.is_relative_to(ROOT), "Temporary consumer directory must be outside the repository")
    feed = output / "feed"
    feed.mkdir()
    env = {**os.environ, "NUGET_PACKAGES": str(work / "packages"),
           "NUGET_HTTP_CACHE_PATH": str(work / "http-cache"), "MSBUILDDISABLENODEREUSE": "1",
           "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true"}
    commands = []

    def run(name, arguments, diagnostic=None):
        command = ["dotnet", *arguments]
        attempt = {"name": name, "arguments": arguments, "command": command, "cwd": str(ROOT), "timeout_seconds": 180,
                   "exit_code": None, "expected_diagnostic": diagnostic}
        commands.append(attempt)
        with (output / f"{name}-attempt.json").open("x") as stream:
            json.dump(attempt, stream, indent=2)
        (output / "commands.json").write_text(json.dumps(commands, indent=2) + "\n")
        started = time.monotonic()

        def retain(stdout, stderr, **metadata):
            for label, value in (("stdout", stdout), ("stderr", stderr)):
                metadata[label + "_kind"] = type(value).__name__
                if value is None or isinstance(value, bytes):
                    with (output / f"{name}-{label}.bin").open("xb") as stream:
                        stream.write(value or b"")
            with (output / f"{name}-exit.json").open("x") as stream:
                json.dump(metadata, stream, indent=2)
            attempt.update(metadata)
            (output / "commands.json").write_text(json.dumps(commands, indent=2) + "\n")
            if any(value is not None and not isinstance(value, bytes) for value in (stdout, stderr)):
                raise TypeError(f"{name} output was not bytes; raw stream unavailable")

        try:
            result = subprocess.run(command, cwd=ROOT, env=env, capture_output=True, timeout=180)
        except subprocess.TimeoutExpired as error:
            retain(error.stdout, error.stderr, exit_code=None, timed_out=True,
                   exception={"type": type(error).__name__, "message": str(error)}, duration_seconds=time.monotonic() - started)
            # The log is a derived view; raw partial bytes and their kinds are canonical.
            log = b"".join(p or b"" for p in (error.stdout, error.stderr)).decode("utf-8", errors="replace")
            (output / f"{name}.log").write_text(log)
            raise RuntimeError(f"{name} timed out; retained partial output in {output}") from error
        except OSError as error:
            retain(None, None, exit_code=None, timed_out=False,
                   exception={"type": type(error).__name__, "message": str(error)}, duration_seconds=time.monotonic() - started)
            raise

        retain(result.stdout, result.stderr, exit_code=result.returncode, timed_out=False, duration_seconds=time.monotonic() - started)
        log = result.stdout.decode("utf-8", errors="strict") + result.stderr.decode("utf-8", errors="strict")
        (output / f"{name}.log").write_text(log)
        require((result.returncode != 0 and f"error {diagnostic}:" in log) if diagnostic else result.returncode == 0,
                f"{name} failed acceptance; see {output / (name + '.log')}")
        return log

    packages = []
    for name in (RUNTIME, GENERATOR):
        run("pack-" + name, ["pack", str(ROOT / "src" / name / (name + ".csproj")), "-c", args.configuration,
                            "--no-build", "--no-restore", "-o", str(feed), f"-p:PackageVersion={VERSION}"])
        package = feed / f"{name}.{VERSION}.nupkg"
        with zipfile.ZipFile(package) as archive:
            names = archive.namelist()
            dll = f"analyzers/dotnet/cs/{name}.dll" if name == GENERATOR else f"lib/net10.0/{name}.dll"
            require([n for n in names if n.endswith(".dll")] == [dll], f"Unexpected DLL payload: {names}")
            nuspec = ET.fromstring(archive.read(name + ".nuspec"))
            require(not nuspec.findall(".//{*}dependency"), f"Unexpected package dependency: {name}")
            readmes = nuspec.findall("{*}metadata/{*}readme")
            require(len(readmes) == 1 and readmes[0].text == "README.md",
                    f"Package readme metadata must name README.md: {name}")
            require(names.count("README.md") == 1, f"Package must contain exactly one root README.md: {name}")
            readme = archive.read("README.md")
            require(readme == (ROOT / "README.md").read_bytes(),
                    f"Package readme differs from repository README.md: {name}")
            repositories = nuspec.findall("{*}metadata/{*}repository")
            require(len(repositories) == 1 and repositories[0].get("type") == "git" and
                    repositories[0].get("url") == "https://github.com/ChaseDRedmon/System.Text.Xml",
                    f"Unexpected package repository metadata: {name}")
            description = ("Source generator for System.Text.Xml contracts." if name == GENERATOR else
                           "XML-first serialization with cached and generated contracts.")
            descriptions = nuspec.findall("{*}metadata/{*}description")
            require(len(descriptions) == 1 and descriptions[0].text == description,
                    f"Unexpected package description: {name}")
            if name == GENERATOR:
                require(not any(n.startswith(("lib/", "ref/", "build/", "buildTransitive/", "contentFiles/")) for n in names),
                        "Generator must have analyzer assets only")
            built = ROOT / "src" / name / "bin" / args.configuration / "net10.0" / (name + ".dll")
            require(archive.read(dll) == built.read_bytes(), "Package payload differs from built DLL")
            packages.append({"id": name, "version": VERSION, "sha256": hashlib.sha256(package.read_bytes()).hexdigest(),
                             "files": names, "dll": dll, "readme_sha256": hashlib.sha256(readme).hexdigest(),
                             "repository": dict(repositories[0].attrib), "description": description})

    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="local", value=str(feed))
    ET.SubElement(ET.SubElement(config, "fallbackPackageFolders"), "clear")
    config_path = work / "NuGet.Config"
    ET.ElementTree(config).write(config_path, encoding="utf-8", xml_declaration=True)
    properties = ["-p:NuGetAudit=false", "-p:UseSharedCompilation=false",
                  "-p:DisableImplicitLibraryPacksFolder=true", "-p:DisableImplicitNuGetFallbackFolder=true",
                  "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false"]
    for name, source, analyzer, diagnostic in [("consumer", CONSUMER, True, None),
            ("missing-analyzer", CONSUMER, False, "CS0534"), ("invalid-setting", INVALID, True, "STXG005")]:
        directory = work / name
        directory.mkdir()
        project = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
        group = ET.SubElement(project, "PropertyGroup")
        for key, value in {"OutputType": "Exe", "TargetFramework": "net10.0", "Nullable": "enable",
                           "ImplicitUsings": "enable", "LangVersion": "14", "TreatWarningsAsErrors": "true",
                           "RuntimeFrameworkVersion": "10.0.8", "RollForward": "Disable",
                           "EmitCompilerGeneratedFiles": "true", "CompilerGeneratedFilesOutputPath": "obj/generated"}.items():
            ET.SubElement(group, key).text = value
        references = ET.SubElement(project, "ItemGroup")
        ET.SubElement(references, "PackageReference", Include=RUNTIME, Version=VERSION)
        if analyzer:
            ET.SubElement(references, "PackageReference", Include=GENERATOR, Version=VERSION, PrivateAssets="all")
        project_path = directory / "Consumer.csproj"
        ET.ElementTree(project).write(project_path, encoding="utf-8", xml_declaration=True)
        (directory / "Program.cs").write_text(source)
        run(name + "-restore", ["restore", str(project_path), "--configfile", str(config_path), *properties])
        assets = json.loads((directory / "obj/project.assets.json").read_text())
        expected = {f"{RUNTIME}/{VERSION}"} | ({f"{GENERATOR}/{VERSION}"} if analyzer else set())
        require(set(assets["libraries"]) == expected, "Unexpected restored dependency closure")
        require(set(assets["project"]["restore"]["sources"]) == {str(feed)}, "Nonlocal package source")
        require(all(not f.get("projectReferences") for f in assets["project"]["restore"]["frameworks"].values()),
                "Consumer must not resolve project references")
        run(name + "-build", ["build", str(project_path), "-c", args.consumer_configuration, "--no-restore", *properties], diagnostic)
        binary = directory / "bin" / args.consumer_configuration / "net10.0"
        if diagnostic:
            require(not (binary / "Consumer.dll").exists(), f"Rejected consumer produced a DLL: {name}")
        else:
            runtime = json.loads((binary / "Consumer.runtimeconfig.json").read_text())
            require(isinstance(runtime, dict) and isinstance(runtime.get("runtimeOptions"), dict) and
                    runtime["runtimeOptions"].get("framework") == {"name": "Microsoft.NETCore.App", "version": "10.0.8"} and
                    runtime["runtimeOptions"].get("rollForward") == "Disable" and
                    "frameworks" not in runtime["runtimeOptions"], "Unexpected consumer runtime configuration")
            generated = list((directory / "obj/generated").rglob("*.XmlSerializer.g.cs"))
            require(len(generated) == 1 and "RecordInfo" in generated[0].read_text(), "Missing generated context")
            require(not (binary / (GENERATOR + ".dll")).exists(), "Analyzer leaked to runtime output")
            log = run(name + "-run", [str(binary / "Consumer.dll")])
            require("PACKAGE_CONSUMER_OK" in log, "Consumer did not finish")
    (output / "result.json").write_text(json.dumps({"packages": packages, "commands": commands,
        "work_directory": str(work), "package_configuration": args.configuration, "consumer_configuration": args.consumer_configuration,
        "consumer": "passed", "negative_controls": ["CS0534", "STXG005"],
        "scope": "Local SDK10.0.300/net10.0 package consumption only; no publication, host matrix, trim or AOT acceptance"}, indent=2) + "\n")
    print(f"Package verification passed; retained evidence: {output}; external consumer/cache: {work}")


if __name__ == "__main__":
    main()
