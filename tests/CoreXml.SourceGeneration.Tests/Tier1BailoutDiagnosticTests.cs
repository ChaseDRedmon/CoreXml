using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class Tier1BailoutDiagnosticTests
{
    private static readonly ImmutableArray<MetadataReference> s_references = CoreXml.TestSupport.RoslynTestReferences.Full;

    private static (Compilation Output, GeneratorDriverRunResult Run) RunGenerator(
        string source,
        ImmutableDictionary<string, ReportDiagnostic>? specificDiagnosticOptions = null,
        ReportDiagnostic generalDiagnosticOption = ReportDiagnostic.Default,
        AnalyzerConfigOptionsProvider? configOptionsProvider = null,
        SyntaxTreeOptionsProvider? syntaxTreeOptionsProvider = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "TestModels.cs");
        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            generalDiagnosticOption: generalDiagnosticOption,
            specificDiagnosticOptions: specificDiagnosticOptions,
            nullableContextOptions: NullableContextOptions.Enable);
        if (syntaxTreeOptionsProvider is not null)
        {
            compilationOptions = compilationOptions.WithSyntaxTreeOptionsProvider(syntaxTreeOptionsProvider);
        }

        var compilation = CSharpCompilation.Create("Cxmlg012Probe", [tree], s_references, compilationOptions);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new XmlSerializerGenerator().AsSourceGenerator()],
            optionsProvider: configOptionsProvider,
            parseOptions: parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out _);
        return (output, driver.GetRunResult());
    }

    [Test]
    public void Cxmlg012_IsDisabledByDefault_AndDoesNotBreakTreatWarningsAsErrors()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class CallbackModel : IXmlOnSerializing
            {
                public int Id { get; set; }
                public void OnSerializing() { }
            }

            [XmlSerializable(typeof(CallbackModel))]
            public partial class CallbackContext : XmlSerializerContext;
            """;

        var (output, run) = RunGenerator(source, generalDiagnosticOption: ReportDiagnostic.Error);
        run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Where(d => string.Equals(d.Id, "CXMLG012", StringComparison.Ordinal) || d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }

    [Test]
    public void Cxmlg012_WhenEnabled_ReportsDirectCallbackBailout_AtSerializableAttribute()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class CallbackModel : IXmlOnSerializing
            {
                public int Id { get; set; }
                public void OnSerializing() { }
            }

            [XmlSerializable(typeof(CallbackModel))]
            public partial class CallbackContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Info);
        var (output, run) = RunGenerator(source, specificDiagnosticOptions: options);

        Diagnostic diag = run.Diagnostics.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXMLG012");
        diag.Severity.ShouldBe(DiagnosticSeverity.Info);
        string msg = diag.GetMessage(CultureInfo.InvariantCulture);
        msg.ShouldContain("CallbackModel");
        msg.ShouldContain("read & write");
        msg.ShouldContain("IXmlOn");
        diag.Location.SourceTree.ShouldNotBeNull();
        diag.Location.SourceTree!.GetText().ToString(diag.Location.SourceSpan).ShouldContain("XmlSerializable");
        output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
    }

    [Test]
    public void Cxmlg012_WhenEnabled_ReportsReadOnlyPropertyBailoutForReadOnly()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class ReadOnlyPropModel
            {
                public int ReadOnlyCode => 42;
            }

            [XmlSerializable(typeof(ReadOnlyPropModel))]
            public partial class ReadOnlyPropContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Warn);
        var (_, run) = RunGenerator(source, specificDiagnosticOptions: options);

        Diagnostic diag = run.Diagnostics.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXMLG012");
        diag.Severity.ShouldBe(DiagnosticSeverity.Warning);
        string msg = diag.GetMessage(CultureInfo.InvariantCulture);
        msg.ShouldContain("ReadOnlyPropModel");
        msg.ShouldContain("read:");
        msg.ShouldContain("ReadOnlyCode");
        msg.ShouldContain("has no setter");
        msg.ShouldNotContain("write:");
    }

    [Test]
    public void Cxmlg012_WhenEnabled_ReportsCascadedChildDisqualifierReason()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class DisqualifiedChild : IXmlOnDeserialized
            {
                public string Tag { get; set; } = string.Empty;
                public void OnDeserialized() { }
            }

            public sealed class CleanParent
            {
                public int Id { get; set; }
                public DisqualifiedChild? Child { get; set; }
            }

            [XmlSerializable(typeof(CleanParent))]
            public partial class ParentContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Info);
        var (_, run) = RunGenerator(source, specificDiagnosticOptions: options);

        Diagnostic diag = run.Diagnostics.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXMLG012");
        string msg = diag.GetMessage(CultureInfo.InvariantCulture);
        msg.ShouldContain("CleanParent");
        msg.ShouldContain("DisqualifiedChild");
        msg.ShouldContain("IXmlOn");
    }

    [Test]
    public void Cxmlg012_WhenEnabledAtError_ProducesZeroDiagnosticsForTier1EligibleModelAndMetadataMode()
    {
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using CoreXml.Serialization;

            public sealed class FastItem
            {
                [XmlAttribute("id")]
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
            }

            public sealed class FastEnvelope
            {
                public List<FastItem> Items { get; set; } = [];
            }

            public sealed class ExplicitMetadataModel : IXmlOnSerializing
            {
                public int Code { get; set; }
                public void OnSerializing() { }
            }

            [XmlSerializable(typeof(FastEnvelope))]
            [XmlSerializable(typeof(ExplicitMetadataModel), GenerationMode = XmlSourceGenerationMode.Metadata)]
            public partial class MixedContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Error);
        var (output, run) = RunGenerator(source, specificDiagnosticOptions: options);

        run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Where(d => string.Equals(d.Id, "CXMLG012", StringComparison.Ordinal) || d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }

    [Test]
    public void Cxmlg012_WhenEnabledViaEditorConfigOptions_RespectsSuggestionWarningAndNone()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class CallbackModel : IXmlOnSerializing
            {
                public int Id { get; set; }
                public void OnSerializing() { }
            }

            [XmlSerializable(typeof(CallbackModel))]
            public partial class CallbackContext : XmlSerializerContext;
            """;

        var warnProvider = new DictionaryAnalyzerConfigOptionsProvider(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dotnet_diagnostic.cxmlg012.severity"] = "warning",
            });
        var warnTreeProvider = new SingleRuleSyntaxTreeOptionsProvider("CXMLG012", ReportDiagnostic.Warn);
        var (_, warnRun) = RunGenerator(source, configOptionsProvider: warnProvider, syntaxTreeOptionsProvider: warnTreeProvider);
        Diagnostic warnDiag = warnRun.Diagnostics.ShouldHaveSingleItem();
        warnDiag.Id.ShouldBe("CXMLG012");
        warnDiag.Severity.ShouldBe(DiagnosticSeverity.Warning);

        var noneProvider = new DictionaryAnalyzerConfigOptionsProvider(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dotnet_diagnostic.cxmlg012.severity"] = "none",
            });
        var (_, noneRun) = RunGenerator(
            source,
            specificDiagnosticOptions: ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Warn),
            configOptionsProvider: noneProvider);
        noneRun.Diagnostics.ShouldBeEmpty();

        var defaultProvider = new DictionaryAnalyzerConfigOptionsProvider(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dotnet_diagnostic.cxmlg012.severity"] = "default",
                ["dotnet_analyzer_diagnostic.severity"] = "warning",
            });
        var (_, defaultRun) = RunGenerator(
            source,
            specificDiagnosticOptions: ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Warn),
            configOptionsProvider: defaultProvider);
        defaultRun.Diagnostics.ShouldBeEmpty();
    }

    [Test]
    public void Cxmlg012_WhenEnabledAtError_ProducesZeroDiagnosticsForNullableStructRoot()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            public struct FastStruct
            {
                public int Code { get; set; }
                public string Label { get; set; }
            }

            [XmlSerializable(typeof(FastStruct?))]
            public partial class NullableStructContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Error);
        var (output, run) = RunGenerator(source, specificDiagnosticOptions: options);

        run.Diagnostics.ShouldBeEmpty();
        output.GetDiagnostics().Where(d => string.Equals(d.Id, "CXMLG012", StringComparison.Ordinal) || d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning).ShouldBeEmpty();
    }

    [Test]
    public void Cxmlg012_WhenEnabled_ReportsDataContractGenericBaseExclusion()
    {
        const string source = """
            #nullable enable
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            [DataContract]
            public class GenericDcBase<T>
            {
                [DataMember]
                public T? Value { get; set; }
            }

            [DataContract]
            public sealed class DerivedDcModel : GenericDcBase<int>
            {
                [DataMember]
                public string Name { get; set; } = string.Empty;
            }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(DerivedDcModel))]
            public partial class GenericDcContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Info);
        var (_, run) = RunGenerator(source, specificDiagnosticOptions: options);

        Diagnostic diag = run.Diagnostics.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXMLG012");
        string msg = diag.GetMessage(CultureInfo.InvariantCulture);
        msg.ShouldContain("DerivedDcModel");
        msg.ShouldContain("generic base type");
    }

    [Test]
    public void Cxmlg012_WhenDisabled_PreservesIncrementalCachingForContextsWithBailoutModels()
    {
        const string contextSource = """
            #nullable enable
            using CoreXml.Serialization;

            public sealed class CallbackModel : IXmlOnSerializing
            {
                public int Id { get; set; }
                public void OnSerializing() { }
            }

            [XmlSerializable(typeof(CallbackModel))]
            public partial class CallbackContext : XmlSerializerContext;
            """;

        var modelTree = CSharpSyntaxTree.ParseText(contextSource, path: "Models.cs");
        var helperV1 = CSharpSyntaxTree.ParseText("public static class Helper { public static int V() => 1; }", path: "Helper.cs");
        var helperV2 = CSharpSyntaxTree.ParseText("public static class Helper { public static int V() => 2; }", path: "Helper.cs");

        var comp1 = CSharpCompilation.Create("IncBailoutCache", [modelTree, helperV1], s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driverOpts = new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], driverOptions: driverOpts);

        driver = driver.RunGenerators(comp1);
        driver.GetRunResult().Diagnostics.ShouldBeEmpty();

        var comp2 = comp1.ReplaceSyntaxTree(helperV1, helperV2);
        driver = driver.RunGenerators(comp2);
        GeneratorRunResult run2 = driver.GetRunResult().Results.ShouldHaveSingleItem();
        run2.Diagnostics.ShouldBeEmpty();
        run2.TrackedOutputSteps.TryGetValue("SourceOutput", out var outputSteps).ShouldBeTrue();
        foreach (var step in outputSteps)
        {
            foreach (var output in step.Outputs)
            {
                (output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)
                    .ShouldBeTrue($"Expected Cached/Unchanged when CXMLG012 is disabled, got {output.Reason}.");
            }
        }
    }

    [Test]
    public void Cxmlg012_WhenEnabled_ReportsDataContractBailoutReasons()
    {
        const string source = """
            #nullable enable
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            [DataContract]
            public sealed class ExtensibleDcModel : IExtensibleDataObject
            {
                [DataMember]
                public int Id { get; set; }
                public ExtensionDataObject? ExtensionData { get; set; }
            }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(ExtensibleDcModel))]
            public partial class DcContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Info);
        var (_, run) = RunGenerator(source, specificDiagnosticOptions: options);

        Diagnostic diag = run.Diagnostics.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXMLG012");
        string msg = diag.GetMessage(CultureInfo.InvariantCulture);
        msg.ShouldContain("ExtensibleDcModel");
        msg.ShouldContain("IExtensibleDataObject");
    }

    [Test]
    public void Cxmlg012_WhenEnabled_ReportsCultureInfoShadowingForFastWriteOnly()
    {
        const string source = """
            #nullable enable
            using CoreXml.Serialization;

            namespace System.Globalization
            {
                public sealed class CultureInfo { }
            }

            public sealed class SimpleDto
            {
                public int Value { get; set; }
            }

            [XmlSerializable(typeof(SimpleDto))]
            public partial class ShadowedContext : XmlSerializerContext;
            """;

        var options = ImmutableDictionary<string, ReportDiagnostic>.Empty.Add("CXMLG012", ReportDiagnostic.Info);
        var (_, run) = RunGenerator(source, specificDiagnosticOptions: options);

        Diagnostic diag = run.Diagnostics.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXMLG012");
        string msg = diag.GetMessage(CultureInfo.InvariantCulture);
        msg.ShouldContain("SimpleDto");
        msg.ShouldContain("write:");
        msg.ShouldContain("CultureInfo");
        msg.ShouldNotContain("read:");
    }

    private sealed class DictionaryAnalyzerConfigOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private readonly DictionaryAnalyzerConfigOptions _options;

        public DictionaryAnalyzerConfigOptionsProvider(Dictionary<string, string> values) =>
            _options = new DictionaryAnalyzerConfigOptions(values);

        public override AnalyzerConfigOptions GlobalOptions => _options;
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _options;
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _options;
    }

    private sealed class DictionaryAnalyzerConfigOptions : AnalyzerConfigOptions
    {
        private readonly Dictionary<string, string> _values;

        public DictionaryAnalyzerConfigOptions(Dictionary<string, string> values) => _values = values;

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            _values.TryGetValue(key, out value);
    }

    private sealed class SingleRuleSyntaxTreeOptionsProvider : SyntaxTreeOptionsProvider
    {
        private readonly string _id;
        private readonly ReportDiagnostic _report;

        public SingleRuleSyntaxTreeOptionsProvider(string id, ReportDiagnostic report)
        {
            _id = id;
            _report = report;
        }

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            if (string.Equals(diagnosticId, _id, StringComparison.Ordinal))
            {
                severity = _report;
                return true;
            }
            severity = ReportDiagnostic.Default;
            return false;
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken, out ReportDiagnostic severity)
        {
            if (string.Equals(diagnosticId, _id, StringComparison.Ordinal))
            {
                severity = _report;
                return true;
            }
            severity = ReportDiagnostic.Default;
            return false;
        }

        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken) => GeneratedKind.NotGenerated;
    }
}
