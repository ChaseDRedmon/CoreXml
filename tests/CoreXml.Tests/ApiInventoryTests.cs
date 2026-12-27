using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using XmlParserAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ApiInventoryTests
{
    private static string ReferenceDirectory => Path.Combine(Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../..")),
        "packs", "Microsoft.NETCore.App.Ref", Auditor.ReferencePack.Version, "ref", "net10.0");
    private static readonly Lazy<MetadataReference[]> References = new(() => Auditor.LoadReferences(ReferenceDirectory));

    private const string Fixture = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        namespace Probe {
        public interface IContract { void Touch(); }
        public class Base { public void Parent() {} }
        public class Surface<T> : Base, IContract where T : class {
            public Surface() {} protected Surface(int x) {}
            public int Field;
            public const string? Nil = null; public const string Empty = ""; public const double Number = 1.5;
            public static readonly string Readonly = "";
            public string? Property { get; private set; }
            public IReadOnlyList<string?>? Items { get; set; }
            public int this[int i] { get => 0; protected set {} }
            public event Action? Changed { add {} remove {} }
            public T M<U>(ref U input, out int count) where U : struct { count = 0; return default!; }
            public static Surface<T> operator +(Surface<T> left, int right) => left;
            public static implicit operator int(Surface<T> value) => 0;
            protected void Protected() {} protected internal void Either() {}
            private protected void Hidden() {} internal void Internal() {}
            void IContract.Touch() {}
            public class Nested {} protected class ProtectedNested {}
            internal class HiddenNested { public void PublicInHidden() {} }
        }
        internal class Hidden { public void AlsoHidden() {} }
        }
        """;

    [Test]
    public void Emitted_metadata_has_the_independently_specified_declared_surface()
    {
        var result = ApiInventory.Describe(Import(Emit("Fixture", Fixture)));
        string[] expected = [
            "T:Probe.IContract", "M:Probe.IContract.Touch", "T:Probe.Base", "M:Probe.Base.#ctor", "M:Probe.Base.Parent",
            "T:Probe.Surface`1", "M:Probe.Surface`1.#ctor", "M:Probe.Surface`1.#ctor(System.Int32)",
            "F:Probe.Surface`1.Field", "F:Probe.Surface`1.Nil", "F:Probe.Surface`1.Empty", "F:Probe.Surface`1.Number", "F:Probe.Surface`1.Readonly",
            "P:Probe.Surface`1.Property", "P:Probe.Surface`1.Items", "P:Probe.Surface`1.Item(System.Int32)", "E:Probe.Surface`1.Changed",
            "M:Probe.Surface`1.M``1(``0@,System.Int32@)", "M:Probe.Surface`1.Protected", "M:Probe.Surface`1.Either",
            "M:Probe.Surface`1.op_Addition(Probe.Surface{`0},System.Int32)", "M:Probe.Surface`1.op_Implicit(Probe.Surface{`0})~System.Int32",
            "T:Probe.Surface`1.Nested", "M:Probe.Surface`1.Nested.#ctor", "T:Probe.Surface`1.ProtectedNested", "M:Probe.Surface`1.ProtectedNested.#ctor"
        ];
        NUnit.Framework.Assert.That(result.Entries.Select(e => e.Id), Is.EqualTo(expected.Order(StringComparer.Ordinal)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        result.ForwardedTypes.ShouldBeEmpty(); result.Entries.ShouldAllMatch(e => e.ParityAssessment.ShouldBe("NotAssessed"));
        Entry(result, "P:Probe.Surface`1.Property").Accessors.Contains("PropertySet:Private", StringComparer.Ordinal).ShouldBeTrue();
        Entry(result, "P:Probe.Surface`1.Item(System.Int32)").Accessors.Contains("PropertySet:Protected", StringComparer.Ordinal).ShouldBeTrue();
        Entry(result, "M:Probe.Surface`1.Protected").Accessibility.ShouldBe("Protected");
        Entry(result, "M:Probe.Surface`1.Either").Accessibility.ShouldBe("ProtectedOrInternal");
        Entry(result, "T:Probe.Surface`1").BaseType!.ShouldContain("Probe.Base",Shouldly.Case.Sensitive);
        Entry(result, "T:Probe.Surface`1").Interfaces.Any(i => i.Contains("Probe.IContract", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Nullable_generic_constraints_ref_forms_and_constant_values_are_descriptive_not_parity()
    {
        var result = ApiInventory.Describe(Import(Emit("Details", Fixture)));
        Entry(result, "T:Probe.Surface`1").Signature.ShouldContain("where T : class",Shouldly.Case.Sensitive);
        string generic = Entry(result, "M:Probe.Surface`1.M``1(``0@,System.Int32@)").Signature;
        generic.ShouldContain("ref U",Shouldly.Case.Sensitive); generic.ShouldContain("out int",Shouldly.Case.Sensitive); generic.ShouldContain("where U : struct",Shouldly.Case.Sensitive);
        Entry(result, "P:Probe.Surface`1.Property").Signature.ShouldContain("string?",Shouldly.Case.Sensitive);
        Entry(result, "P:Probe.Surface`1.Items").Signature.ShouldContain("IReadOnlyList<string?>?",Shouldly.Case.Sensitive);
        var nil = Entry(result, "F:Probe.Surface`1.Nil"); nil.HasConstantValue.ShouldBeTrue(); nil.ConstantValue.ShouldBeNull();
        var empty = Entry(result, "F:Probe.Surface`1.Empty"); empty.HasConstantValue.ShouldBeTrue(); empty.ConstantValue.ShouldBe("");
        var field = Entry(result, "F:Probe.Surface`1.Readonly"); field.HasConstantValue.ShouldBeFalse(); field.ConstantValue.ShouldBeNull();
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var localized = ApiInventory.Describe(Import(Emit("Culture", Fixture)));
            Entry(localized, "F:Probe.Surface`1.Number").ConstantValue.ShouldBe("1.5");
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Test]
    public void Delegate_enum_and_ref_readonly_members_are_not_blanket_filtered_as_implicit()
    {
        const string source = "#nullable enable\nnamespace Probe { public delegate string? Factory(string? value); public enum Mode { Zero, One = 2 } public class Ref { private static int value; public ref readonly int Read() => ref value; } }";
        var result = ApiInventory.Describe(Import(Emit("Kinds", source)));
        Entry(result, "F:Probe.Mode.Zero").ConstantValue.ShouldBe("0");
        Entry(result, "F:Probe.Mode.One").ConstantValue.ShouldBe("2");
        Entry(result, "M:Probe.Factory.Invoke(System.String)").Signature.ShouldContain("string?",Shouldly.Case.Sensitive);
        Entry(result, "M:Probe.Ref.Read").Signature.ShouldContain("ref readonly",Shouldly.Case.Sensitive);
        result.Entries.Any(e => string.Equals(e.Id, "M:Probe.Ref.#ctor", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Forwarded_types_are_separate_and_resolve_to_the_destination_or_fail_closed()
    {
        var target = Emit("Destination", "namespace Probe { public class Forwarded {} }");
        var facade = Emit("Facade", "[assembly:System.Runtime.CompilerServices.TypeForwardedTo(typeof(Probe.Forwarded))]", target);
        var result = ApiInventory.Describe(Import(facade, target));
        result.Entries.ShouldBeEmpty();
        var forwarded = result.ForwardedTypes.ShouldHaveSingleItem();
        forwarded.Id.ShouldBe("T:Probe.Forwarded"); forwarded.DestinationAssembly.ShouldStartWith("Destination,",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => ApiInventory.Describe(Import(facade)));
    }

    [Test]
    public void Pinned_Json_inventory_matches_independent_visible_metadata_type_ids_and_known_APIs()
    {
        var report = ApiInventory.Run(ReferenceDirectory);
        report.References.ShouldBe(Auditor.ReferencePack); report.TargetReference.Path.ShouldBe("System.Text.Json.dll");
        report.CompilerAssemblies.Length.ShouldBe(2);
        AssertCompilerPin(report.CompilerAssemblies[0], typeof(CSharpCompilation).Assembly.Location);
        AssertCompilerPin(report.CompilerAssemblies[1], typeof(Compilation).Assembly.Location);
        report.Surface.AssemblyIdentity.ShouldStartWith("System.Text.Json, Version=10.0.0.0",Shouldly.Case.Sensitive);
        report.Surface.Entries.ShouldAllMatch(e => e.ParityAssessment.ShouldBe("NotAssessed"));
        foreach (string id in new[] { "T:System.Text.Json.JsonSerializer", "T:System.Text.Json.Utf8JsonReader", "T:System.Text.Json.Utf8JsonWriter",
            "T:System.Text.Json.Serialization.JsonSerializerContext", "T:System.Text.Json.Serialization.Metadata.JsonTypeInfo`1",
            "M:System.Text.Json.JsonSerializer.Serialize``1(``0,System.Text.Json.JsonSerializerOptions)",
            "M:System.Text.Json.JsonSerializer.Deserialize``1(System.String,System.Text.Json.JsonSerializerOptions)",
            "P:System.Text.Json.Serialization.Metadata.JsonPropertyInfo.IsRequired" }) Entry(report.Surface, id);
        NUnit.Framework.Assert.That(report.Surface.Entries.Select(e => e.Id), Is.EqualTo(report.Surface.Entries.Select(e => e.Id).Order(StringComparer.Ordinal)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        report.Surface.Entries.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count().ShouldBe(report.Surface.Entries.Length);
        using var input = File.OpenRead(Path.Combine(ReferenceDirectory, report.TargetReference.Path)); using var pe = new PEReader(input);
        var metadata = pe.GetMetadataReader();
        var expected = metadata.TypeDefinitions.Where(Visible).Select(h => "T:" + Name(h)).Order(StringComparer.Ordinal);
        NUnit.Framework.Assert.That(report.Surface.Entries.Where(e => string.Equals(e.Kind, "NamedType", StringComparison.Ordinal)).Select(e => e.Id), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        static void AssertCompilerPin(SourcePin pin, string path)
        {
            using var stream = File.OpenRead(path);
            pin.Path.ShouldBe(Path.GetFileName(path));
            pin.Sha256.ShouldBe(Convert.ToHexString(SHA256.HashData(stream)));
        }
        bool Visible(TypeDefinitionHandle h)
        {
            var t = metadata.GetTypeDefinition(h); var access = t.Attributes & TypeAttributes.VisibilityMask;
            return t.GetDeclaringType().IsNil ? access == TypeAttributes.Public :
                (access is TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem) && Visible(t.GetDeclaringType());
        }
        string Name(TypeDefinitionHandle h)
        {
            var t = metadata.GetTypeDefinition(h);
            return t.GetDeclaringType().IsNil ? metadata.GetString(t.Namespace) + "." + metadata.GetString(t.Name) : Name(t.GetDeclaringType()) + "." + metadata.GetString(t.Name);
        }
    }
    [TestCase("report.json")] [TestCase("data/report.json")] [TestCase("ref/report.json")] [TestCase("ref/net10.0/report.json")]
    public void Reports_are_rejected_anywhere_in_the_entire_input_pack(string relative)
    {
        string root = Path.Combine(Path.GetTempPath(), "api-pack");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => ApiInventory.CheckOutputPath(Path.Combine(root, "ref", "net10.0"), Path.Combine(root, relative)));
        ApiInventory.CheckOutputPath(Path.Combine(root, "ref", "net10.0"), root + "-sibling.json").ShouldBe(root + "-sibling.json");
    }

    [Test]
    public void Fresh_reports_are_deterministic_and_existing_outputs_are_never_overwritten()
    {
        using var files = new OutputFiles();
        ApiInventory.Write(ReferenceDirectory, files.First); ApiInventory.Write(ReferenceDirectory, files.Second);
        byte[] first = File.ReadAllBytes(files.First); File.ReadAllBytes(files.Second).ShouldBe(first);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => ApiInventory.Write(ReferenceDirectory, files.First)); File.ReadAllBytes(files.First).ShouldBe(first);
        Directory.CreateDirectory(files.Blocked);
        var error = TestRecord.Exception(() => ApiInventory.Write(ReferenceDirectory, files.Blocked));
        (error is IOException or UnauthorizedAccessException).ShouldBeTrue();
    }

    [Test]
    public void Invalid_references_do_not_create_output_directories_and_SDK_roots_are_rejected()
    {
        using var files = new OutputFiles();
        ShouldlyTestExtensions.ShouldThrowExact<DirectoryNotFoundException>(() => ApiInventory.Write(Path.Combine(files.Root, "missing", "ref", "net10.0"), files.NeverCreated));
        Directory.Exists(Path.GetDirectoryName(files.NeverCreated)).ShouldBeFalse();
        string sdk = Path.Combine(Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../..")), "sdk", "10.0.405");
        Directory.Exists(sdk).ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Auditor.LoadReferences(sdk));
    }
    [TestCase("invalid-input")] [TestCase("malformed-fetch")] [TestCase("existing-output")]
    public async Task CLI_validation_failures_return_two_without_writes_or_fetch(string failure)
    {
        using var files = new OutputFiles();
        File.WriteAllText(files.First, "sentinel");
        string assembly = typeof(ApiInventoryTests).Assembly.Location;
        string root = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));
        var start = new ProcessStartInfo(Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"))
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "exec", "--runtimeconfig", Path.ChangeExtension(assembly, ".runtimeconfig.json"),
            "--depsfile", Path.ChangeExtension(assembly, ".deps.json"), typeof(Auditor).Assembly.Location, "--api-inventory",
string.Equals(failure, "invalid-input", StringComparison.Ordinal) ? RuntimeEnvironment.GetRuntimeDirectory() : ReferenceDirectory,
string.Equals(failure, "invalid-input", StringComparison.Ordinal) ? files.NeverCreated : files.First }) start.ArgumentList.Add(arg);
        if (string.Equals(failure, "malformed-fetch", StringComparison.Ordinal)) start.ArgumentList.Add("--fetch");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            string error = await stderr; process.ExitCode.ShouldBe(2); (await stdout).ShouldBeEmpty();
            error.ShouldNotContain("Unhandled exception",Shouldly.Case.Sensitive);
            error.ShouldContain(string.Equals(failure, "invalid-input", StringComparison.Ordinal) ? "Reference DLL inventory" : string.Equals(failure, "malformed-fetch", StringComparison.Ordinal) ? "Usage:" : "already exists",Shouldly.Case.Sensitive);
            File.ReadAllText(files.First).ShouldBe("sentinel"); Directory.Exists(Path.GetDirectoryName(files.NeverCreated)).ShouldBeFalse();
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    private static ApiEntry Entry(ApiSurface surface, string id) => surface.Entries.Where(e => string.Equals(e.Id, id, StringComparison.Ordinal)).ShouldHaveSingleItem();
    private static PortableExecutableReference Emit(string name, string source, params MetadataReference[] extra)
    {
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14))],
            References.Value.Concat(extra), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var bytes = new MemoryStream(); var result = compilation.Emit(bytes);
        result.Success.ShouldBeTrue(string.Join('\n', result.Diagnostics));
        return MetadataReference.CreateFromImage(bytes.ToArray());
    }
    private static IAssemblySymbol Import(PortableExecutableReference target, params MetadataReference[] extra)
    {
        var compilation = CSharpCompilation.Create("Reader", references: References.Value.Concat(extra).Append(target),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
        return compilation.GetAssemblyOrModuleSymbol(target).ShouldBeAssignableTo<IAssemblySymbol>()!;
    }
    private sealed class OutputFiles : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "stx-api-" + Guid.NewGuid().ToString("N"));
        internal string First => Path.Combine(Root, "first.json");
        internal string Second => Path.Combine(Root, "second.json");
        internal string Blocked => Path.Combine(Root, "blocked.json");
        internal string NeverCreated => Path.Combine(Root, "never", "report.json");
        internal OutputFiles() => Directory.CreateDirectory(Root);
        public void Dispose()
        {
            File.Delete(First); File.Delete(Second);
            if (Directory.Exists(Blocked)) Directory.Delete(Blocked);
            Directory.Delete(Root);
        }
    }
}
