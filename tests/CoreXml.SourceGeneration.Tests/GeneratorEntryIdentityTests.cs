using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public class GeneratorEntryIdentityTests
{
    private static readonly PortableExecutableReference Core = ((PortableExecutableReference)CoreXml.TestSupport.RoslynTestReferences.GetCachedFileReference(typeof(XmlSerializerContext).Assembly.Location))
        .WithAliases(["global", "core"]);
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.WithCore(Core);
    private const string Anchor = "CoreXml.XmlSerializer";
    private const string Prefix = "CoreXml.Serialization.";
    private const string Model = "public class Model { public int Value {get;set;} }";
    private const string Registration = "[core::CoreXml.Serialization.XmlSerializable(typeof(Model))] public partial class Context : core::CoreXml.Serialization.XmlSerializerContext {}";
    private const string FakeRegistration = """
        namespace CoreXml.Serialization {
            [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
            public sealed class XmlSerializableAttribute(global::System.Type type) : global::System.Attribute { public global::System.Type Type {get;} = type; }
        }
        """;
    private const string FakeSettings = """
        namespace CoreXml.Serialization {
            [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
            public sealed class XmlSourceGenerationOptionsAttribute : global::System.Attribute {
                public int GenerationMode {get;set;} public int MaxDepth {get;set;} public bool WriteIndented {get;set;}
            }
        }
        """;
    private const string FakeBase = """
        namespace CoreXml.Serialization {
            public class XmlSerializerContext {
                protected XmlSerializerContext() {} protected XmlSerializerContext(global::CoreXml.XmlSerializerOptions? options) {}
                public global::CoreXml.XmlSerializerOptions Options => new();
                protected virtual global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => null;
                public virtual global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type) => null;
            }
        }
        """;
    private const string Positive = """
        extern alias core;
        using Base = core::CoreXml.Serialization.XmlSerializerContext;
        using Register = core::CoreXml.Serialization.XmlSerializableAttribute;
        using Settings = core::CoreXml.Serialization.XmlSourceGenerationOptionsAttribute;
        public class Model { public int Value {get;set;} }
        [Register(typeof(Model), TypeInfoPropertyName="Entry")] public partial class Context : Base {}
        [Settings(WriteIndented=true, MaxDepth=23, PropertyNameCaseInsensitive=true)] public partial class Context {}
        """;

    [Test]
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
                foreign.ToDisplayString().ShouldBe(genuine.ToDisplayString());
                SymbolEqualityComparer.Default.Equals(genuine, foreign).ShouldBeFalse();
                string[] expected = string.Equals(kind, "base", StringComparison.Ordinal) ? legacy ? [] : ["CXMLG001"]
                    : !legacy ? [] : string.Equals(kind, "registration", global::System.StringComparison.Ordinal) ? ["CXMLG001"] : ["CXMLG004", "CXMLG005"];
                int generated = string.Equals(kind, "base", StringComparison.Ordinal) ? legacy ? 1 : 0 : string.Equals(kind, "mixed-settings", StringComparison.Ordinal) && !legacy ? 1 : 0;
                Run((metadata ? "metadata-" : "source-") + kind, input, expected, generated,
                    expectedInputErrors: string.Equals(kind, "mixed-settings", StringComparison.Ordinal) ? ["CS0534"] : [],
                    expectedOutputErrors: string.Equals(kind, "mixed-settings", StringComparison.Ordinal) && legacy ? ["CS0534"] : [], expectedWarnings: metadata ? 0 : 1);
            }
        }
        string positiveSource = Run("genuine-alias-partial", Input(Positive), [], 1, expectedInputErrors: ["CS0534"]);
        positiveSource.ShouldContain("WriteIndented = true",Shouldly.Case.Sensitive); positiveSource.ShouldContain("MaxDepth = 23",Shouldly.Case.Sensitive);
        positiveSource.ShouldContain("PropertyNameCaseInsensitive = true",Shouldly.Case.Sensitive); positiveSource.ShouldContain(" Entry =>",Shouldly.Case.Sensitive);
        rows.Add("genuine-source-sha256=" + Convert.ToHexString(global::System.Security.Cryptography.SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(positiveSource))));
        Run("genuine-fqn", Input("extern alias core; " + Model + Registration), [], 1, expectedInputErrors: ["CS0534"]);
        Run("genuine-settings-only-diagnostic", Input("extern alias core; [core::" + Prefix + "XmlSourceGenerationOptions(MaxDepth=0)] public class Plain {}"), ["CXMLG005"], 0);
        Run("genuine-invalid-direct-base", Input("extern alias core; " + Model + "[core::" + Prefix + "XmlSerializable(typeof(Model))] public partial class Plain {}"), ["CXMLG001"], 0);

        var modelReference = Foreign("namespace MetadataModels { public class External { public int Value {get;set;} } }")
            .WithAliases(["global", "foreign"]);
        Run("genuine-metadata-model", Input("extern alias core; [core::" + Prefix + "XmlSerializable(typeof(global::MetadataModels.External))] public partial class Context : core::" + Prefix + "XmlSerializerContext {}", References.Append(modelReference)), [], 1, expectedInputErrors: ["CS0534"]);
        if (!legacy)
        {
            var incomplete = Foreign("namespace CoreXml { public static class XmlSerializer {} }");
            Run("ambiguous-anchor", Input(Positive, References.Append(incomplete)), [], 0, expectedInputErrors: ["CS0534"], expectedOutputErrors: ["CS0534"]);
            var complete = Foreign("namespace CoreXml { public static class XmlSerializer {} }" + FakeRegistration + FakeSettings + FakeBase);
            Run("ambiguous-complete-anchor", Input(Positive, References.Append(complete)), [], 0, expectedInputErrors: ["CS0534"], expectedOutputErrors: ["CS0534"]);
            var withoutCore = References.Where(r => r != Core).ToArray();
            string absentCore = FakeRegistration + Model + "[global::" + Prefix + "XmlSerializable(typeof(Model))] public class Marked {}";
            Run("missing-anchor-registration-source", Input(absentCore, withoutCore), [], 0);
            Run("incomplete-anchor", Input(absentCore, withoutCore.Append(incomplete)), [], 0);
            const string minimalBase = "namespace CoreXml.Serialization { public class XmlSerializerContext {} }";
            string[] contracts = ["XmlSerializableAttribute", "XmlSourceGenerationOptionsAttribute", "XmlSerializerContext"];
            string[] definitions = [FakeRegistration, FakeSettings, minimalBase];
            for (int missing = 0; missing < contracts.Length; missing++)
            {
                var reference = Foreign("namespace CoreXml { public static class XmlSerializer {} }" +
                    string.Concat(definitions.Where((_, index) => index != missing)));
                string use = missing == 0 ? FakeRegistration + "[global::" + Prefix + "XmlSerializable(typeof(Model))]" : "[foreign::" + Prefix + "XmlSerializable(typeof(Model))]";
                string declaration = missing == 2 ? "public class Marked {}" : "public partial class Context : foreign::" + Prefix + "XmlSerializerContext {}";
                var input = Input("extern alias foreign; " + Model + use + declaration, withoutCore.Append(reference));
                var assembly = (IAssemblySymbol)input.GetAssemblyOrModuleSymbol(reference)!;
                assembly.GetTypeByMetadataName(Anchor).ShouldNotBeNull();
                for (int i = 0; i < contracts.Length; i++) (assembly.GetTypeByMetadataName(Prefix + contracts[i]) is not null).ShouldBe(i != missing);
                Run("missing-contract-" + contracts[missing], input, [], 0);
            }
            string sourceCore = "namespace CoreXml { public static class XmlSerializer {} }" + FakeRegistration + FakeSettings + minimalBase;
            Run("source-owned-full-core", Input(sourceCore + Model + "[global::" + Prefix + "XmlSerializable(typeof(Model))] public partial class Context : global::" + Prefix + "XmlSerializerContext {}", withoutCore), [], 0);
            Run("source-anchor-does-not-replace-reference", Input(Positive + "namespace CoreXml { public static class XmlSerializer {} }"), [], 1, expectedInputErrors: ["CS0534"]).ShouldBe(positiveSource);
            string forwarderSource = "extern alias core; [assembly:global::System.Runtime.CompilerServices.TypeForwardedTo(typeof(core::CoreXml.XmlSerializer))]";
            var forwarder = Foreign(forwarderSource);
            var forwardedInput = Input(Positive, References.Append(forwarder));
            var facade = (IAssemblySymbol)forwardedInput.GetAssemblyOrModuleSymbol(forwarder)!;
            facade.GetTypeByMetadataName(Anchor).ShouldBeNull(); facade.ResolveForwardedType(Anchor).ShouldNotBeNull();
            Run("forwarder-not-an-anchor", forwardedInput, [], 1, expectedInputErrors: ["CS0534"]).ShouldBe(positiveSource);
            Run("duplicate-core-alias", Input(Positive, References.Append(Core.WithAliases(["duplicate"]))), [], 1, expectedInputErrors: ["CS0534"]).ShouldBe(positiveSource);

            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(Input(Positive), out _, out _);
            driver.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            driver = driver.RunGeneratorsAndUpdateCompilation(Input(Positive, References.Append(incomplete)), out _, out _);
            driver.GetRunResult().Diagnostics.ShouldBeEmpty(); driver.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
            driver = driver.RunGeneratorsAndUpdateCompilation(Input(Positive), out var restored, out _);
            driver.GetRunResult().Diagnostics.ShouldBeEmpty(); driver.GetRunResult().Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem();
            using var restoredPe = new MemoryStream(); restored.Emit(restoredPe).Success.ShouldBeTrue();
            rows.Add("reference-change=unique/ambiguous/unique");
        }
        string result = string.Join("\n", rows); Console.WriteLine(result); return result;

        string Run(string label, CSharpCompilation input, string[] expected, int generated,
            string[]? expectedInputErrors = null, string[]? expectedOutputErrors = null, int expectedWarnings = 0)
        {
            expectedInputErrors ??= []; expectedOutputErrors ??= [];
            using var inputPe = new MemoryStream(); var before = input.Emit(inputPe);
            before.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expectedInputErrors.Order(StringComparer.Ordinal));
            before.Success.ShouldBe(expectedInputErrors.Length == 0);
            before.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning).ShouldBe(expectedWarnings);
            before.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldAllMatch(d => d.Id.ShouldBe("CS0436"));
            GeneratorDriver driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()]);
            driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
            var run = driver.GetRunResult(); var item = run.Results.ShouldHaveSingleItem(); item.Exception.ShouldBeNull();
            run.Diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal));
            diagnostics.Select(d => d.Id).Order(StringComparer.Ordinal).ShouldBe(expected.Order(StringComparer.Ordinal));
            run.Diagnostics.ShouldAllMatch(d => d.Severity.ShouldBe(DiagnosticSeverity.Error));
            item.GeneratedSources.Length.ShouldBe(generated);
            var warnings = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Warning).ToArray();
            warnings.Length.ShouldBe(expectedWarnings); warnings.ShouldAllMatch(d => d.Id.ShouldBe("CS0436"));
            using var pe = new MemoryStream(); var emitted = output.Emit(pe);
            var errors = emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order(StringComparer.Ordinal).ToArray();
            NUnit.Framework.Assert.That(errors, Is.EqualTo(expectedOutputErrors.Order(StringComparer.Ordinal)).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            emitted.Success.ShouldBe(expectedOutputErrors.Length == 0); (pe.Length != 0).ShouldBe(emitted.Success);
            emitted.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning).ShouldBe(expectedWarnings);
            emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ShouldAllMatch(d => d.Id.ShouldBe("CS0436"));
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
        emitted.Success.ShouldBeTrue(string.Join("\n", emitted.Diagnostics)); pe.Length.ShouldNotBe(0);
        emitted.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
        return MetadataReference.CreateFromImage(ImmutableArray.Create(pe.ToArray()), MetadataReferenceProperties.Assembly.WithAliases(["foreign"]));
    }
}
