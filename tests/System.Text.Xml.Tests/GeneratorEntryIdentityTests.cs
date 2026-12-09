using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Xunit;

namespace SystemTextXml.Tests;

public class GeneratorEntryIdentityTests
{
    private static readonly MetadataReference Core = MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location,
        MetadataReferenceProperties.Assembly.WithAliases(["global", "core"]));
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(p => !string.Equals(p, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal))
        .Select(p => MetadataReference.CreateFromFile(p)).Append(Core).ToArray();
    private const string Anchor = "System.Text.Xml.XmlSerializer";
    private const string Prefix = "System.Text.Xml.Serialization.";
    private const string Model = "public class Model { public int Value {get;set;} }";
    private const string Registration = "[core::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::System.Text.Xml.Serialization.XmlSerializerContext {}";
    private const string FakeRegistration = """
        namespace System.Text.Xml.Serialization {
            [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
            public sealed class XmlSerializableAttribute(global::System.Type type) : global::System.Attribute { public global::System.Type Type {get;} = type; }
        }
        """;
    private const string FakeSettings = """
        namespace System.Text.Xml.Serialization {
            [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
            public sealed class XmlSourceGenerationOptionsAttribute : global::System.Attribute {
                public int GenerationMode {get;set;} public int MaxDepth {get;set;} public bool WriteIndented {get;set;}
            }
        }
        """;
    private const string FakeBase = """
        namespace System.Text.Xml.Serialization {
            public class XmlSerializerContext {
                protected XmlSerializerContext() {} protected XmlSerializerContext(global::System.Text.Xml.XmlSerializerOptions? options) {}
                public global::System.Text.Xml.XmlSerializerOptions Options => new();
                protected virtual global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => null;
                public virtual global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type) => null;
            }
        }
        """;
    private const string Positive = """
        extern alias core;
        using Base = core::System.Text.Xml.Serialization.XmlSerializerContext;
        using Register = core::System.Text.Xml.Serialization.XmlSerializableAttribute;
        using Settings = core::System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute;
        public class Model { public int Value {get;set;} }
        [Register(typeof(Model), TypeInfoPropertyName="Entry")] public partial class Context : Base {}
        [Settings(WriteIndented=true, MaxDepth=23, PropertyNameCaseInsensitive=true)] public partial class Context {}
        """;

    [Fact]
    public void Entry_contracts_match_the_unique_referenced_Core_symbols() => Check(new XmlSerializerGenerator(), legacy: false);

    // The finite external pre-edit probe invokes this same case matrix with its preserved generator.
    // Foreign fixture PEs are compiler inputs only: never loaded or invoked.
    internal static string Check(IIncrementalGenerator generator, bool legacy)
    {
        var rows = new List<string>();
        foreach (bool metadata in new[] { false, true })
        {
            foreach (string kind in new[] { "registration", "settings", "base", "mixed-settings" })
            {
                string declaration = kind switch { "registration" => FakeRegistration, "base" => FakeBase, _ => FakeSettings };
                string qualifier = metadata ? "foreign::" : "global::";
                string use = kind switch
                {
                    "registration" => "[" + qualifier + Prefix + "XmlSerializable(typeof(Model))] public class Marked {}",
                    "settings" => "[" + qualifier + Prefix + "XmlSourceGenerationOptions(GenerationMode=2,MaxDepth=0)] public class Marked {}",
                    "base" => "[core::" + Prefix + "XmlSerializable(typeof(Model))] public partial class Context : " + qualifier + Prefix + "XmlSerializerContext {}",
                    _ => "[" + qualifier + Prefix + "XmlSourceGenerationOptions(GenerationMode=2,MaxDepth=0)] " + Registration
                };
                var references = metadata ? References.Append(Foreign(declaration)) : References.AsEnumerable();
                var input = Input("extern alias core; " + (metadata ? "extern alias foreign; " : "") + Model + use + (metadata ? "" : declaration), references);
                string contract = kind switch { "registration" => "XmlSerializableAttribute", "base" => "XmlSerializerContext", _ => "XmlSourceGenerationOptionsAttribute" };
                var genuine = ((IAssemblySymbol)input.GetAssemblyOrModuleSymbol(Core)!).GetTypeByMetadataName(Prefix + contract)!;
                var foreign = metadata ? ((IAssemblySymbol)input.GetAssemblyOrModuleSymbol(references.Last())!).GetTypeByMetadataName(Prefix + contract)!
                    : input.Assembly.GetTypeByMetadataName(Prefix + contract)!;
                Assert.Equal(genuine.ToDisplayString(), foreign.ToDisplayString());
                Assert.False(SymbolEqualityComparer.Default.Equals(genuine, foreign));
                string[] expected = string.Equals(kind, "base", StringComparison.Ordinal) ? legacy ? [] : ["STXG001"]
                    : !legacy ? [] : string.Equals(kind, "registration", global::System.StringComparison.Ordinal) ? ["STXG001"] : ["STXG004", "STXG005"];
                int generated = string.Equals(kind, "base", StringComparison.Ordinal) ? legacy ? 1 : 0 : string.Equals(kind, "mixed-settings", StringComparison.Ordinal) && !legacy ? 1 : 0;
                Run((metadata ? "metadata-" : "source-") + kind, input, expected, generated,
                    expectedInputErrors: string.Equals(kind, "mixed-settings", StringComparison.Ordinal) ? ["CS0534"] : [],
                    expectedOutputErrors: string.Equals(kind, "mixed-settings", StringComparison.Ordinal) && legacy ? ["CS0534"] : [], expectedWarnings: metadata ? 0 : 1);
            }
        }
        string positiveSource = Run("genuine-alias-partial", Input(Positive), [], 1, expectedInputErrors: ["CS0534"]);
        Assert.Contains("WriteIndented = true", positiveSource); Assert.Contains("MaxDepth = 23", positiveSource);
        Assert.Contains("PropertyNameCaseInsensitive = true", positiveSource); Assert.Contains(" Entry =>", positiveSource);
        rows.Add("genuine-source-sha256=" + Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(positiveSource))));
        Run("genuine-fqn", Input("extern alias core; " + Model + Registration), [], 1, expectedInputErrors: ["CS0534"]);
        Run("genuine-settings-only-diagnostic", Input("extern alias core; [core::" + Prefix + "XmlSourceGenerationOptions(MaxDepth=0)] public class Plain {}"), ["STXG005"], 0);
        Run("genuine-invalid-direct-base", Input("extern alias core; " + Model + "[core::" + Prefix + "XmlSerializable(typeof(Model))] public partial class Plain {}"), ["STXG001"], 0);

        var modelReference = Foreign("namespace MetadataModels { public class External { public int Value {get;set;} } }")
            .WithAliases(["global", "foreign"]);
        Run("genuine-metadata-model", Input("extern alias core; [core::" + Prefix + "XmlSerializable(typeof(global::MetadataModels.External))] public partial class Context : core::" + Prefix + "XmlSerializerContext {}", References.Append(modelReference)), [], 1, expectedInputErrors: ["CS0534"]);
        if (!legacy)
        {
            var incomplete = Foreign("namespace System.Text.Xml { public static class XmlSerializer {} }");
            Run("ambiguous-anchor", Input(Positive, References.Append(incomplete)), [], 0, expectedInputErrors: ["CS0534"], expectedOutputErrors: ["CS0534"]);
            var complete = Foreign("namespace System.Text.Xml { public static class XmlSerializer {} }" + FakeRegistration + FakeSettings + FakeBase);
            Run("ambiguous-complete-anchor", Input(Positive, References.Append(complete)), [], 0, expectedInputErrors: ["CS0534"], expectedOutputErrors: ["CS0534"]);
            var withoutCore = References.Where(r => r != Core).ToArray();
            string absentCore = FakeRegistration + Model + "[global::" + Prefix + "XmlSerializable(typeof(Model))] public class Marked {}";
            Run("missing-anchor-registration-source", Input(absentCore, withoutCore), [], 0);
            Run("incomplete-anchor", Input(absentCore, withoutCore.Append(incomplete)), [], 0);
            const string minimalBase = "namespace System.Text.Xml.Serialization { public class XmlSerializerContext {} }";
            string[] contracts = ["XmlSerializableAttribute", "XmlSourceGenerationOptionsAttribute", "XmlSerializerContext"];
            string[] definitions = [FakeRegistration, FakeSettings, minimalBase];
            for (int missing = 0; missing < contracts.Length; missing++)
            {
                var reference = Foreign("namespace System.Text.Xml { public static class XmlSerializer {} }" +
                    string.Concat(definitions.Where((_, index) => index != missing)));
                string use = missing == 0 ? FakeRegistration + "[global::" + Prefix + "XmlSerializable(typeof(Model))]" : "[foreign::" + Prefix + "XmlSerializable(typeof(Model))]";
                string declaration = missing == 2 ? "public class Marked {}" : "public partial class Context : foreign::" + Prefix + "XmlSerializerContext {}";
                var input = Input("extern alias foreign; " + Model + use + declaration, withoutCore.Append(reference));
                var assembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
                Assert.NotNull(assembly.GetTypeByMetadataName(Anchor));
                for (int i = 0; i < contracts.Length; i++) Assert.Equal(i != missing, assembly.GetTypeByMetadataName(Prefix + contracts[i]) is not null);
                Run("missing-contract-" + contracts[missing], input, [], 0);
            }
            string sourceCore = "namespace System.Text.Xml { public static class XmlSerializer {} }" + FakeRegistration + FakeSettings + minimalBase;
            Run("source-owned-full-core", Input(sourceCore + Model + "[global::" + Prefix + "XmlSerializable(typeof(Model))] public partial class Context : global::" + Prefix + "XmlSerializerContext {}", withoutCore), [], 0);
            Assert.Equal(positiveSource, Run("source-anchor-does-not-replace-reference", Input(Positive + "namespace System.Text.Xml { public static class XmlSerializer {} }"), [], 1, expectedInputErrors: ["CS0534"]));
            string forwarderSource = "extern alias core; [assembly:global::System.Runtime.CompilerServices.TypeForwardedTo(typeof(core::System.Text.Xml.XmlSerializer))]";
            var forwarder = Foreign(forwarderSource);
            var forwardedInput = Input(Positive, References.Append(forwarder));
            var facade = (IAssemblySymbol)forwardedInput.GetAssemblyOrModuleSymbol(forwarder)!;
            Assert.Null(facade.GetTypeByMetadataName(Anchor)); Assert.NotNull(facade.ResolveForwardedType(Anchor));
            Assert.Equal(positiveSource, Run("forwarder-not-an-anchor", forwardedInput, [], 1, expectedInputErrors: ["CS0534"]));
            Assert.Equal(positiveSource, Run("duplicate-core-alias", Input(Positive, References.Append(Core.WithAliases(["duplicate"]))), [], 1, expectedInputErrors: ["CS0534"]));

            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(Input(Positive), out _, out _);
            Assert.Single(Assert.Single(driver.GetRunResult().Results).GeneratedSources);
            driver = driver.RunGeneratorsAndUpdateCompilation(Input(Positive, References.Append(incomplete)), out _, out _);
            Assert.Empty(driver.GetRunResult().Diagnostics); Assert.Empty(Assert.Single(driver.GetRunResult().Results).GeneratedSources);
            driver = driver.RunGeneratorsAndUpdateCompilation(Input(Positive), out var restored, out _);
            Assert.Empty(driver.GetRunResult().Diagnostics); Assert.Single(Assert.Single(driver.GetRunResult().Results).GeneratedSources);
            using var restoredPe = new MemoryStream(); Assert.True(restored.Emit(restoredPe).Success);
            rows.Add("reference-change=unique/ambiguous/unique");
        }
        string result = string.Join("\n", rows); Console.WriteLine(result); return result;

        string Run(string label, CSharpCompilation input, string[] expected, int generated,
            string[]? expectedInputErrors = null, string[]? expectedOutputErrors = null, int expectedWarnings = 0)
        {
            expectedInputErrors ??= []; expectedOutputErrors ??= [];
            using var inputPe = new MemoryStream(); var before = input.Emit(inputPe);
            Assert.Equal(expectedInputErrors.Order(StringComparer.Ordinal), before.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Equal(expectedInputErrors.Length == 0, before.Success);
            Assert.Equal(expectedWarnings, before.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.All(before.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning), d => Assert.Equal("CS0436", d.Id));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var item = Assert.Single(run.Results); Assert.Null(item.Exception);
            Assert.Equal(expected.Order(StringComparer.Ordinal), run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.Equal(expected.Order(StringComparer.Ordinal), diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal));
            Assert.All(run.Diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
            Assert.Equal(generated, item.GeneratedSources.Length);
            var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            Assert.Equal(expectedWarnings, warnings.Length); Assert.All(warnings, d => Assert.Equal("CS0436", d.Id));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            var errors = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(expectedOutputErrors.Order(StringComparer.Ordinal), errors, StringComparer.Ordinal);
            Assert.Equal(expectedOutputErrors.Length == 0, emitted.Success); Assert.Equal(emitted.Success, pe.Length != 0);
            Assert.Equal(expectedWarnings, emitted.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning));
            Assert.All(emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning), d => Assert.Equal("CS0436", d.Id));
            rows.Add(label + " input=" + before.Success + " input-errors=[" + string.Join(",", expectedInputErrors) + "] generators=[" + string.Join(",", run.Diagnostics.Select(d => d.Id)) + "] output=" + emitted.Success +
                " output-errors=[" + string.Join(",", errors) + "] warnings=" + warnings.Length);
            return string.Join("\n", item.GeneratedSources.Select(s => s.SourceText.ToString()));
        }
    }

    private static CSharpCompilation Input(string source, IEnumerable<MetadataReference>? references = null) =>
        CSharpCompilation.Create("EntryProbe", [CSharpSyntaxTree.ParseText(source)], references ?? References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static PortableExecutableReference Foreign(string source)
    {
        var compilation = CSharpCompilation.Create("ForeignEntry", [CSharpSyntaxTree.ParseText(source)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream(); var emitted = compilation.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics)); Assert.NotEqual(0, pe.Length);
        Assert.Empty(emitted.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
        return MetadataReference.CreateFromImage(ImmutableArray.Create(pe.ToArray()), MetadataReferenceProperties.Assembly.WithAliases(["foreign"]));
    }
}
