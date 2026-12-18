using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Migration;
using System.Text.Xml.CodeFixes.Core;
using System.Text.Xml.CodeFixes.Migration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Migration;

public sealed class BclMigrationAnalyzerTests
{
    [Fact]
    public async Task STX3001_InlineSerialize_RewritesToStaticStxSerialize()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    new XmlSerializer(typeof(Order)).Serialize(stream, order);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    System.Text.Xml.XmlSerializer.Serialize<Order>(stream, order);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3001_InlineSerializeObjectValue_UsesNonGenericOverload()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, object order)
                {
                    new XmlSerializer(typeof(Order)).Serialize(stream, order);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, object order)
                {
                    System.Text.Xml.XmlSerializer.Serialize(stream, order, typeof(Order));
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3001_InlineDeserialize_RewritesToStaticStxDeserialize()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? Read(Stream stream)
                {
                    return (Order?)new XmlSerializer(typeof(Order)).Deserialize(stream);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? Read(Stream stream)
                {
                    return (Order?)System.Text.Xml.XmlSerializer.Deserialize<Order>(stream);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3001_StandaloneWithoutSystemTextXml_ReportsDiagnosticOnly()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    new XmlSerializer(typeof(Order)).Serialize(stream, order);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclSerializationMigrationAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info)],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX3002_LegacyAttributes_ReportsAndFixesWhenStxReferenced()
    {
        const string source = """
            using System.Xml.Serialization;

            [XmlRoot(ElementName = "order")]
            public sealed class Order
            {
                [XmlElement(ElementName = "id", Order = 1)]
                public int Id { get; set; }
            }
            """;

        const string expected = """
            using System.Xml.Serialization;

            [System.Text.Xml.Serialization.XmlRoot("order")]
            public sealed class Order
            {
                [System.Text.Xml.Serialization.XmlElement("id"), System.Text.Xml.Serialization.XmlPropertyOrder(1)]
                public int Id { get; set; }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<BclSerializationMigrationAnalyzer, CoreAttributeNamespaceCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("STX3002", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX3002", Severity: DiagnosticSeverity.Info),
            ]);
    }

    [Fact]
    public async Task STX3002_SkipsTypesAlreadySerializedByStx_AndCoreWcfXmlSerializerFormatDtos()
    {
        const string source = """
            using System.Xml.Serialization;

            namespace CoreWCF
            {
                [System.AttributeUsage(System.AttributeTargets.Interface | System.AttributeTargets.Method)]
                public sealed class XmlSerializerFormatAttribute : System.Attribute { }
            }

            [CoreWCF.XmlSerializerFormat]
            public interface ISoapService
            {
                SoapDto Echo(SoapDto dto);
            }

            public interface IOpService
            {
                [CoreWCF.XmlSerializerFormat]
                OpSoapDto Echo(OpSoapDto dto);
            }

            [XmlRoot("soap")]
            public sealed class SoapDto { }

            [XmlRoot("opSoap")]
            public sealed class OpSoapDto { }

            [XmlRoot("stx")]
            public sealed class StxManagedDto { }

            public static class Demo
            {
                public static string Run(StxManagedDto dto) => System.Text.Xml.XmlSerializer.Serialize(dto);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclSerializationMigrationAnalyzer>(
            source,
            []);
    }

    [Fact]
    public async Task STX3002_StandaloneWithoutSystemTextXml_ReportsDiagnosticAndOffersNoCodeFix()
    {
        const string source = """
            using System.Xml.Serialization;

            [XmlRoot("order")]
            public sealed class Order { }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(
            source,
            includeSystemTextXml: false);

        Diagnostic diag = Assert.Single(diags);
        Assert.Equal("STX3002", diag.Id);

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        workspace.AddProject(ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "TestProj",
            "TestAsm",
            LanguageNames.CSharp,
            metadataReferences: AnalyzerTestHarness.GetReferences(includeSystemTextXml: false)));
        Document doc = workspace.AddDocument(projectId, "Test0.cs", Microsoft.CodeAnalysis.Text.SourceText.From(source));

        var actions = new List<CodeAction>();
        var provider = new CoreAttributeNamespaceCodeFixProvider();
        await provider.RegisterCodeFixesAsync(new CodeFixContext(doc, diag, (a, _) => actions.Add(a), CancellationToken.None));
        Assert.Empty(actions);
    }

    [Fact]
    public async Task STX3003_XmlAttributeOverrides_ReportsMigrationDiagnostic()
    {
        const string source = """
            using System.Xml.Serialization;

            public static class Demo
            {
                public static object Create() => new XmlAttributeOverrides();
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclSerializationMigrationAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX3003", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3004_DataContractSerializerInlineWriteAndRead_FixesToDataContractResolver()
    {
        const string source = """
            using System.IO;
            using System.Runtime.Serialization;

            [DataContract]
            public sealed class Order { [DataMember] public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    new DataContractSerializer(typeof(Order)).WriteObject(stream, order);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Runtime.Serialization;

            [DataContract]
            public sealed class Order { [DataMember] public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    System.Text.Xml.XmlSerializer.Serialize<Order>(stream, order, System.Text.Xml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions());
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3004", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3004_DataContractSerializerInlineRead_FixesToDeserialize()
    {
        const string source = """
            using System.IO;
            using System.Runtime.Serialization;

            [DataContract]
            public sealed class Order { [DataMember] public int Id { get; set; } }

            public static class Demo
            {
                public static Order? Read(Stream stream)
                {
                    return (Order?)new DataContractSerializer(typeof(Order)).ReadObject(stream);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Runtime.Serialization;

            [DataContract]
            public sealed class Order { [DataMember] public int Id { get; set; } }

            public static class Demo
            {
                public static Order? Read(Stream stream)
                {
                    return (Order?)System.Text.Xml.XmlSerializer.Deserialize<Order>(stream, System.Text.Xml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions());
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3004", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3005_IXmlSerializableImplementation_ReportsGuidance()
    {
        const string source = """
            using System.Xml;
            using System.Xml.Schema;
            using System.Xml.Serialization;

            public sealed class CustomPayload : IXmlSerializable
            {
                public XmlSchema? GetSchema() => null;
                public void ReadXml(XmlReader reader) { }
                public void WriteXml(XmlWriter writer) { }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclSerializationMigrationAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX3005", Severity: DiagnosticSeverity.Info, MessageContains: "CustomPayload")]);
    }

    [Fact]
    public async Task STX3006_XmlSerializerNamespaces_RewritesWhenSafeVarLocal()
    {
        const string source = """
            using System.Xml.Serialization;

            public static class Demo
            {
                public static void Build()
                {
                    var ns = new XmlSerializerNamespaces();
                    ns.Add("p", "urn:example");
                }
            }
            """;

        const string expected = """
            using System.Xml.Serialization;

            public static class Demo
            {
                public static void Build()
                {
                    var ns = new System.Text.Xml.Serialization.XmlSerializerNamespaces();
                    ns.Add("p", "urn:example");
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3006", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3006_XmlSerializerNamespacesPassedToBclMethod_ReportsWithoutUnsafeFix()
    {
        const string source = """
            using System.Xml.Serialization;

            public static class Demo
            {
                public static void Use(XmlSerializerNamespaces ns) { }

                public static void Build()
                {
                    var ns = new XmlSerializerNamespaces();
                    Use(ns);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(source);
        Diagnostic diag = Assert.Single(diags);
        Assert.Equal("STX3006", diag.Id);
        Assert.False(diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty));
    }

    [Fact]
    public async Task STX3010_XElementParse_RewritesWhenSafeVarLocal_AndStripsNamedArg()
    {
        const string source = """
            using System.Xml.Linq;

            public static class Demo
            {
                public static string Run(string xml)
                {
                    var el = XElement.Parse(text: xml);
                    return el.Value;
                }
            }
            """;

        const string expected = """
            using System.Xml.Linq;

            public static class Demo
            {
                public static string Run(string xml)
                {
                    var el = System.Text.Xml.Nodes.XmlElementNode.Parse(xml);
                    return el.Value;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclDomAndReaderMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlElementNode.Parse")]);
    }

    [Fact]
    public async Task STX3010_XDocumentParseAndXNamespaceGet_RewriteCleanly()
    {
        const string source = """
            using System.Xml.Linq;

            public static class Demo
            {
                public static void Run(string xml)
                {
                    var doc = XDocument.Parse(xml);
                    var ns = XNamespace.Get("urn:example");
                    _ = doc;
                    _ = ns.NamespaceName;
                    _ = ns.ToString();
                }
            }
            """;

        const string expected = """
            using System.Xml.Linq;

            public static class Demo
            {
                public static void Run(string xml)
                {
                    var doc = System.Text.Xml.Nodes.XmlDocumentNode.Parse(xml);
                    var ns = System.Text.Xml.XmlNamespace.Get("urn:example");
                    _ = doc;
                    _ = ns.NamespaceName;
                    _ = ns.ToString();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<BclDomAndReaderMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("STX3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlDocumentNode.Parse"),
                new ExpectedDiagnostic("STX3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlNamespace.Get"),
            ],
            equivalenceKey: "MigrateXmlLinq");
    }

    [Fact]
    public async Task STX3010_UnsafeLinqUsages_ReportWithoutUnsafeFix()
    {
        const string source = """
            using System.Xml.Linq;

            public static class Demo
            {
                public static void ConsumeNode(XNode n) { }

                public static void Run(string xml)
                {
                    var el1 = XElement.Parse(xml);
                    _ = el1.ToString();

                    var el2 = XElement.Parse(xml);
                    ConsumeNode(el2);

                    var doc = XDocument.Parse(xml);
                    _ = doc.ToString(SaveOptions.DisableFormatting);

                    var ns = XNamespace.Get("urn:example");
                    XName name = ns + "item";
                    _ = name;

                    var elNull = XElement.Parse(null!);
                    _ = elNull;

                    var docDef = XDocument.Parse(default!);
                    _ = docDef;
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclDomAndReaderMigrationAnalyzer>(source);
        Assert.Equal(6, diags.Length);
        Assert.All(diags, static d =>
        {
            Assert.Equal("STX3010", d.Id);
            Assert.False(d.Properties.ContainsKey(BclDomAndReaderMigrationAnalyzer.ReplacementTargetProperty));
        });
    }

    [Fact]
    public async Task STX3001_NullableArgAndValueTypeDeserialize_UsesSafeNonGenericOverloads()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }
            public struct Point { public int X { get; set; } }

            public static class Demo
            {
                public static void WriteNullable(Stream stream, Order? order)
                {
                    new XmlSerializer(typeof(Order)).Serialize(stream, order);
                }

                public static bool ReadPointNullCheck(Stream stream)
                {
                    var obj = new XmlSerializer(typeof(Point)).Deserialize(stream);
                    return obj == null;
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }
            public struct Point { public int X { get; set; } }

            public static class Demo
            {
                public static void WriteNullable(Stream stream, Order? order)
                {
                    System.Text.Xml.XmlSerializer.Serialize(stream, order, typeof(Order));
                }

                public static bool ReadPointNullCheck(Stream stream)
                {
                    var obj = System.Text.Xml.XmlSerializer.Deserialize(stream, typeof(Point));
                    return obj == null;
                }
            }
            """;

        string intermediate = expected.Replace(
            "var obj = System.Text.Xml.XmlSerializer.Deserialize(stream, typeof(Point));",
            "var obj = new XmlSerializer(typeof(Point)).Deserialize(stream);",
            StringComparison.Ordinal);

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            intermediate,
            [
                new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info),
            ]);

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            intermediate,
            expected,
            [new ExpectedDiagnostic("STX3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Fact]
    public async Task STX3001_InvalidGenericTypeOf_ReportsWithoutUnsafeFix()
    {
        const string source = """
            using System.Collections.Generic;
            using System.IO;
            using System.Xml.Serialization;

            public static class Demo
            {
                public static void Write(Stream stream, object o)
                {
                    new XmlSerializer(typeof(List<>)).Serialize(stream, o);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(source);
        Diagnostic diag = Assert.Single(diags);
        Assert.Equal("STX3001", diag.Id);
        Assert.False(diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty));
    }

    [Fact]
    public async Task STX3002_IncompatibleTargetOrFormAttribute_SkipsUnsafeCodeFix()
    {
        const string source = """
            using System.Xml.Schema;
            using System.Xml.Serialization;

            [XmlRoot("status")]
            public enum Status { Active }

            public sealed class LegacyDto
            {
                [XmlAttribute]
                public int FieldAttr;

                [XmlElement("x", Form = XmlSchemaForm.Unqualified)]
                public string? Name { get; set; }

                [XmlAnyElement(Namespace = "urn:extra")]
                public object[]? Extra { get; set; }

                [field: XmlAttribute]
                public int BackingFieldAttr { get; set; }

                [XmlElement(elementName: "namedCtor")]
                public string? NamedCtorProp { get; set; }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(source);
        Assert.Equal(6, diags.Length);
        Assert.All(diags, static d => Assert.Equal("STX3002", d.Id));

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        workspace.AddProject(ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "TestProj",
            "TestAsm",
            LanguageNames.CSharp,
            metadataReferences: AnalyzerTestHarness.GetReferences(includeSystemTextXml: true)));
        Document doc = workspace.AddDocument(projectId, "Test0.cs", Microsoft.CodeAnalysis.Text.SourceText.From(source));

        var provider = new CoreAttributeNamespaceCodeFixProvider();
        foreach (Diagnostic diag in diags)
        {
            var actions = new List<CodeAction>();
            await provider.RegisterCodeFixesAsync(new CodeFixContext(doc, diag, (a, _) => actions.Add(a), CancellationToken.None));
            Assert.Empty(actions);
        }
    }

    [Fact]
    public async Task STX3011_To_STX3014_DomReaderWriterAndSgen_ReportInBothStxAndStandaloneModes()
    {
        const string source = """
            using System.IO;
            using System.Xml;
            using System.Xml.Linq;
            using System.Xml.Serialization;

            [XmlSerializerAssembly]
            public sealed class LegacyService
            {
                public static void Run(Stream stream)
                {
                    _ = XName.Get("item");
                    _ = new XmlDocument();
                    using var r = XmlReader.Create(stream);
                    using var w = XmlWriter.Create(stream);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new ExpectedDiagnostic("STX3014", Severity: DiagnosticSeverity.Info),
            new ExpectedDiagnostic("STX3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlExpandedName"),
            new ExpectedDiagnostic("STX3011", Severity: DiagnosticSeverity.Info),
            new ExpectedDiagnostic("STX3012", Severity: DiagnosticSeverity.Info),
            new ExpectedDiagnostic("STX3013", Severity: DiagnosticSeverity.Info),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclDomAndReaderMigrationAnalyzer>(source, expected, includeSystemTextXml: true);
        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclDomAndReaderMigrationAnalyzer>(source, expected, includeSystemTextXml: false);
    }
}
