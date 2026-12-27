using CoreXml.Analyzers.Json;
using CoreXml.CodeFixes.Json;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.Json;

public sealed class XmlJsonAnalyzerTests
{
    private static readonly MetadataReference[] s_jsonRefs =
    [
        AnalyzerTestHarness.JsonXmlReference,
        AnalyzerTestHarness.JsonAspNetCoreXmlReference,
    ];

    [Test]
    public async Task STX4040_UncachedFhirDirectoryBridge_HoistsToStaticReadonlyField()
    {
        const string source = """
            using Microsoft.AspNetCore.Http;
            using CoreXml.Json.AspNetCore;
            using System.Threading.Tasks;

            public sealed class Endpoint
            {
                public Task HandleAsync(HttpContext ctx)
                {
                    var bridge = new FhirDirectoryBridge();
                    return bridge.TranscodeAsync(ctx);
                }
            }
            """;

        const string expected = """
            using Microsoft.AspNetCore.Http;
            using CoreXml.Json.AspNetCore;
            using System.Threading.Tasks;

            public sealed class Endpoint
            {
                private static readonly FhirDirectoryBridge s_fhirBridge = new FhirDirectoryBridge();
                public Task HandleAsync(HttpContext ctx)
                {
                    var bridge = s_fhirBridge;
                    return bridge.TranscodeAsync(ctx);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlJsonAnalyzer, XmlJsonCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML4040", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_jsonRefs);
    }

    [Test]
    public async Task STX4041_InvalidOptionsAndFhirConstraints_ReportWarnings()
    {
        const string source = """
            using System.Text.Json;
            using CoreXml.Json;

            public static class Demo
            {
                private static readonly XmlJsonTranscoder s_conv = new XmlJsonTranscoder(new XmlJsonTranscodeOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    AttributePrefix = "a",
                    MaxDepth = 5000,
                });

                private static readonly XmlJsonTranscoder s_fhir = XmlJsonTranscoder.ForFhirR4Directory(new XmlJsonTranscodeOptions
                {
                    AttributePrefix = "$",
                    MaxDepth = 200,
                });
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlJsonAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML4041", Severity: DiagnosticSeverity.Warning, MessageContains: "PropertyNamingPolicy"),
                new ExpectedDiagnostic("CXML4041", Severity: DiagnosticSeverity.Warning, MessageContains: "AttributePrefix"),
                new ExpectedDiagnostic("CXML4041", Severity: DiagnosticSeverity.Warning, MessageContains: "MaxDepth"),
                new ExpectedDiagnostic("CXML4041", Severity: DiagnosticSeverity.Warning, MessageContains: "FHIR"),
                new ExpectedDiagnostic("CXML4041", Severity: DiagnosticSeverity.Warning, MessageContains: "128"),
            ],
            additionalReferences: s_jsonRefs);
    }

    [Test]
    public async Task STX4042_FromOptionsWhenContextExists_RewritesToFromContext()
    {
        const string source = """
            using CoreXml;
            using CoreXml.Json;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                private static readonly XmlJsonTranscoder s_t = XmlJsonTranscoder.FromOptions<Order>(XmlSerializerOptions.Default);
            }
            """;

        const string expected = """
            using CoreXml;
            using CoreXml.Json;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                private static readonly XmlJsonTranscoder s_t = XmlJsonTranscoder.FromContext<Order>(AppXmlContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlJsonAnalyzer, XmlJsonCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML4042", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_jsonRefs,
            globalOptions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["build_property.PublishAot"] = "true" });
    }

    [Test]
    public async Task STX4043_FromMetadataWithoutResolver_And_DictionaryModel_ReportWarnings()
    {
        const string source = """
            using System.Collections.Generic;
            using CoreXml;
            using CoreXml.Json;
            using CoreXml.Serialization.Metadata;

            public sealed class Child { public int X { get; set; } }
            public sealed class Parent { public Child? Child { get; set; } }
            public sealed class WithDict { public Dictionary<string, string>? Map { get; set; } }

            public static class Demo
            {
                private static readonly XmlJsonTranscoder s_a = XmlJsonTranscoder.FromMetadata((XmlTypeInfo<Parent>)XmlSerializerOptions.Default.GetTypeInfo(typeof(Parent)));
                private static readonly XmlJsonTranscoder s_b = XmlJsonTranscoder.FromOptions<WithDict>(XmlSerializerOptions.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlJsonAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML4043", Severity: DiagnosticSeverity.Warning, MessageContains: "nested complex"),
                new ExpectedDiagnostic("CXML4043", Severity: DiagnosticSeverity.Warning, MessageContains: "dictionary"),
            ],
            additionalReferences: s_jsonRefs);
    }

    [Test]
    public async Task STX4044_And_STX4045_PocoRoundTrip_And_NewtonsoftMigration_ReportInfo()
    {
        const string source = """
            using System.Text.Json;
            using CoreXml;

            namespace Newtonsoft.Json
            {
                public static class JsonConvert
                {
                    public static string SerializeXmlNode(object node) => "";
                }
            }

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static string Convert(string xml, object node)
                {
                    var order = XmlSerializer.Deserialize<Order>(xml);
                    var json = JsonSerializer.Serialize(order);
                    _ = Newtonsoft.Json.JsonConvert.SerializeXmlNode(node);
                    return json;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlJsonAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML4044", Severity: DiagnosticSeverity.Info, MessageContains: "Order"),
                new ExpectedDiagnostic("CXML4045", Severity: DiagnosticSeverity.Info, MessageContains: "SerializeXmlNode"),
            ],
            additionalReferences: s_jsonRefs);
    }
}
