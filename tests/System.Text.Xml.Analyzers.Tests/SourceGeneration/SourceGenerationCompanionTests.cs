using System.Text.Xml.Analyzers.Core;
using System.Text.Xml.Analyzers.SourceGeneration;
using System.Text.Xml.CodeFixes.SourceGeneration;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.SourceGeneration;

public sealed class SourceGenerationCompanionTests
{
    [Fact]
    public async Task STX2050_DetectsAndFixesUnregisteredTypePassedToContext()
    {
        const string Source = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Number { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run(Invoice inv) => XmlSerializer.Serialize(inv, AppContext.Default);
            }
            """;

        const string Fixed = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Number { get; set; } }

            [XmlSerializable(typeof(Order))]
            [XmlSerializable(typeof(Invoice))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run(Invoice inv) => XmlSerializer.Serialize(inv, AppContext.Default);
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UnregisteredContextType, Line: 16, Column: 46, MessageContains: "Invoice"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<SourceGenerationCompanionAnalyzer, SourceGenerationCodeFixProvider>(
            Source, Fixed, expected);
    }

    [Fact]
    public async Task STX2051_STX2052_STX2053_STX2054_STX2055_DetectCompanionIssues()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata, PreserveObjectReferences = true)]
            [XmlSerializable(typeof(Order))]
            public partial class MissingGenContext : XmlSerializerContext
            {
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            [XmlSourceGenerationOptions(WriteIndented = true)]
            public partial class EmptyOptionsContext : XmlSerializerContext
            {
                public static EmptyOptionsContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            namespace System.Globalization
            {
                public sealed class CultureInfo { }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MetadataModeDisablesFastHandlers, Line: 5, Column: 2),
            new(DiagnosticIds.PreserveObjectReferencesRequiresDataContract, Line: 5, Column: 2),
            new(DiagnosticIds.MissingSourceGeneratorReference, Line: 7, Column: 22),
            new(DiagnosticIds.OptionsWithoutSerializableTypes, Line: 12, Column: 2),
            new(DiagnosticIds.ShadowedCultureInfoDisablesFastWriters, Line: 21, Column: 25),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SourceGenerationCompanionAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX2051_And_STX2053_CodeFixesRewriteOptionsAttribute()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(Order))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Default)]
            [XmlSerializable(typeof(Order))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<SourceGenerationCompanionAnalyzer, SourceGenerationCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.MetadataModeDisablesFastHandlers, Line: 5, Column: 2)]);
    }

    [Fact]
    public async Task STXG001_GeneratorCodeFix_MakesContextPublicPartial()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            internal class BadContext : XmlSerializerContext
            {
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class BadContext : XmlSerializerContext
            {
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        await AnalyzerTestHarness.VerifyGeneratorCodeFixAsync<SourceGenerationCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.InvalidSerializerContext, Line: 6, Column: 16)]);
    }

    [Fact]
    public async Task STXG004_GeneratorCodeFix_ReplacesUnsupportedSerializationMode()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Serialization)]
            [XmlSerializable(typeof(Order))]
            public partial class BadModeContext : XmlSerializerContext { }
            """;

        const string Fixed = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Default)]
            [XmlSerializable(typeof(Order))]
            public partial class BadModeContext : XmlSerializerContext { }
            """;

        await AnalyzerTestHarness.VerifyGeneratorCodeFixAsync<SourceGenerationCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.InvalidGenerationMode, Line: 5, Column: 2)]);
    }

    [Fact]
    public async Task STX2050_And_STX2054_NoFalsePositivesForCanSerialize_Scalars_OrNonPartialContext()
    {
        const string Source = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }
            public sealed class Invoice { public int Number { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            [XmlSerializable(typeof(Order))]
            public class NonPartialContext : XmlSerializerContext
            {
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static bool Probe() => XmlSerializer.CanSerialize(typeof(Invoice), AppContext.Default);
                public static string BuiltInScalar() => XmlSerializer.Serialize("hello", AppContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<SourceGenerationCompanionAnalyzer>(Source, []);
    }

    [Fact]
    public async Task STX2053_UpdatesExistingFalseUseDataContractAttributesInPlace()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(PreserveObjectReferences = true, UseDataContractAttributes = false)]
            [XmlSerializable(typeof(Order))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(PreserveObjectReferences = true, UseDataContractAttributes = true)]
            [XmlSerializable(typeof(Order))]
            public partial class AppContext : XmlSerializerContext
            {
                public static AppContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<SourceGenerationCompanionAnalyzer, SourceGenerationCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.PreserveObjectReferencesRequiresDataContract, Line: 5, Column: 2)]);
    }

    [Fact]
    public async Task STXG005_GeneratorCodeFix_RemovesConflictingIgnoreNullValues()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(IgnoreNullValues = true, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull)]
            [XmlSerializable(typeof(Order))]
            public partial class ConflictContext : XmlSerializerContext { }
            """;

        const string Fixed = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull)]
            [XmlSerializable(typeof(Order))]
            public partial class ConflictContext : XmlSerializerContext { }
            """;

        await AnalyzerTestHarness.VerifyGeneratorCodeFixAsync<SourceGenerationCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.InvalidGeneratedRuntimeSetting, Line: 5, Column: 2)]);
    }

    [Fact]
    public async Task STX1004_DetectsAllowDtdOnXmlSourceGenerationOptions()
    {
        const string Source = """
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSourceGenerationOptions(AllowDtd = true)]
            [XmlSerializable(typeof(Order))]
            public partial class DtdGenContext : XmlSerializerContext
            {
                public static DtdGenContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreOptionsAnalyzer>(
            Source,
            [new(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn, Line: 5, Column: 2, MessageContains: "AllowDtd")]);
    }
}
