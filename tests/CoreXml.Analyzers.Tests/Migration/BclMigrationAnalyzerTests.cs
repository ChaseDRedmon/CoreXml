using System.Collections.Immutable;
using CoreXml.Analyzers.Migration;
using CoreXml.CodeFixes.Core;
using CoreXml.CodeFixes.Migration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Analyzers.Tests.Migration;

public sealed class BclMigrationAnalyzerTests
{
    [Test]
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
                    CoreXml.XmlSerializer.Serialize<Order>(stream, order);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
                    CoreXml.XmlSerializer.Serialize(stream, order, typeof(Order));
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
                    return (Order?)CoreXml.XmlSerializer.Deserialize<Order>(stream);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)],
            includeSystemTextXml: false);
    }

    [Test]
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

            [CoreXml.Serialization.XmlRoot("order")]
            public sealed class Order
            {
                [CoreXml.Serialization.XmlElement("id"), CoreXml.Serialization.XmlPropertyOrder(1)]
                public int Id { get; set; }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<BclSerializationMigrationAnalyzer, CoreAttributeNamespaceCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML3002", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("CXML3002", Severity: DiagnosticSeverity.Info),
            ]);
    }

    [Test]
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
                public static string Run(StxManagedDto dto) => CoreXml.XmlSerializer.Serialize(dto);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclSerializationMigrationAnalyzer>(
            source,
            []);
    }

    [Test]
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

        Diagnostic diag = diags.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXML3002");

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
        actions.ShouldBeEmpty();
    }

    [Test]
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
            [new ExpectedDiagnostic("CXML3003", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
                    CoreXml.XmlSerializer.Serialize<Order>(stream, order, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions());
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3004", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
                    return (Order?)CoreXml.XmlSerializer.Deserialize<Order>(stream, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions());
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3004", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
            [new ExpectedDiagnostic("CXML3005", Severity: DiagnosticSeverity.Info, MessageContains: "CustomPayload")]);
    }

    [Test]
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
                    var ns = new CoreXml.Serialization.XmlSerializerNamespaces();
                    ns.Add("p", "urn:example");
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3006", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
        Diagnostic diag = diags.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXML3006");
        diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty).ShouldBeFalse();
    }

    [Test]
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
                    var el = CoreXml.Nodes.XmlElementNode.Parse(xml);
                    return el.Value;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclDomAndReaderMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlElementNode.Parse")]);
    }

    [Test]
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
                    var doc = CoreXml.Nodes.XmlDocumentNode.Parse(xml);
                    var ns = CoreXml.XmlNamespace.Get("urn:example");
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
                new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlDocumentNode.Parse"),
                new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlNamespace.Get"),
            ],
            equivalenceKey: "MigrateXmlLinq");
    }

    [Test]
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
        diags.Length.ShouldBe(6);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe("CXML3010");
            d.Properties.ContainsKey(BclDomAndReaderMigrationAnalyzer.ReplacementTargetProperty).ShouldBeFalse();
        });
    }

    [Test]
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
                    CoreXml.XmlSerializer.Serialize(stream, order, typeof(Order));
                }

                public static bool ReadPointNullCheck(Stream stream)
                {
                    var obj = CoreXml.XmlSerializer.Deserialize(stream, typeof(Point));
                    return obj == null;
                }
            }
            """;

        string intermediate = expected.Replace(
            "var obj = CoreXml.XmlSerializer.Deserialize(stream, typeof(Point));",
            "var obj = new XmlSerializer(typeof(Point)).Deserialize(stream);",
            StringComparison.Ordinal);

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            intermediate,
            [
                new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info),
            ]);

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            intermediate,
            expected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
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
        Diagnostic diag = diags.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXML3001");
        diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty).ShouldBeFalse();
    }

    [Test]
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
        diags.Length.ShouldBe(6);
        diags.ShouldAllMatch(static d => d.Id.ShouldBe("CXML3002"));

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
            actions.ShouldBeEmpty();
        }
    }

    [Test]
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
            new ExpectedDiagnostic("CXML3014", Severity: DiagnosticSeverity.Info),
            new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlExpandedName"),
            new ExpectedDiagnostic("CXML3011", Severity: DiagnosticSeverity.Info),
            new ExpectedDiagnostic("CXML3012", Severity: DiagnosticSeverity.Info),
            new ExpectedDiagnostic("CXML3013", Severity: DiagnosticSeverity.Info),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclDomAndReaderMigrationAnalyzer>(source, expected, includeSystemTextXml: true);
        await AnalyzerTestHarness.VerifyAnalyzerAsync<BclDomAndReaderMigrationAnalyzer>(source, expected, includeSystemTextXml: false);
    }

    [Test]
    public async Task STX3001_InlineDeserializeStringReader_RewritesToStaticDeserialize()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? ReadGeneric(string xml)
                {
                    return (Order?)new XmlSerializer(typeof(Order)).Deserialize(new StringReader(xml));
                }

                public static object? ReadObject(string xml)
                {
                    return new XmlSerializer(typeof(Order)).Deserialize(new StringReader(xml));
                }
            }
            """;

        const string intermediate = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? ReadGeneric(string xml)
                {
                    return (Order?)CoreXml.XmlSerializer.Deserialize<Order>(xml);
                }

                public static object? ReadObject(string xml)
                {
                    return new XmlSerializer(typeof(Order)).Deserialize(new StringReader(xml));
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? ReadGeneric(string xml)
                {
                    return (Order?)CoreXml.XmlSerializer.Deserialize<Order>(xml);
                }

                public static object? ReadObject(string xml)
                {
                    return CoreXml.XmlSerializer.Deserialize(xml, typeof(Order));
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            intermediate,
            [
                new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info),
                new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info),
            ]);

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            intermediate,
            expected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
    public async Task STX3001_LocalSerializer_RewritesAllCallsAndRemovesLocal()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? RoundTrip(Stream stream, Order order, string xml)
                {
                    var ser = new XmlSerializer(typeof(Order));
                    ser.Serialize(stream, order);
                    var raw = ser.Deserialize(stream);
                    _ = raw;
                    return (Order?)ser.Deserialize(new StringReader(xml));
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? RoundTrip(Stream stream, Order order, string xml)
                {
                    CoreXml.XmlSerializer.Serialize<Order>(stream, order);
                    var raw = CoreXml.XmlSerializer.Deserialize(stream, typeof(Order));
                    _ = raw;
                    return (Order?)CoreXml.XmlSerializer.Deserialize<Order>(xml);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
    public async Task STX3001_UnsafeLocalSerializer_ReportsWithoutFix()
    {
        const string source = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Use(XmlSerializer s) { }

                public static void Run(Stream stream, Order order)
                {
                    var ser = new XmlSerializer(typeof(Order));
                    ser.Serialize(stream, order);
                    Use(ser);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(source);
        Diagnostic diag = diags.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXML3001");
        diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty).ShouldBeFalse();
    }

    [Test]
    public async Task STX3004_LocalDataContractSerializer_RewritesCallsAndRemovesLocal()
    {
        const string source = """
            using System.IO;
            using System.Runtime.Serialization;

            [DataContract]
            public sealed class Order { [DataMember] public int Id { get; set; } }

            public static class Demo
            {
                public static Order? RoundTrip(Stream stream, Order order)
                {
                    var dcs = new DataContractSerializer(typeof(Order));
                    dcs.WriteObject(stream, order);
                    return (Order?)dcs.ReadObject(stream);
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
                public static Order? RoundTrip(Stream stream, Order order)
                {
                    CoreXml.XmlSerializer.Serialize<Order>(stream, order, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions());
                    return (Order?)CoreXml.XmlSerializer.Deserialize<Order>(stream, CoreXml.Serialization.DataContractXmlTypeInfoResolver.CreateOptions());
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3004", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
    public async Task STX3004_UnsafeLocalDataContractSerializer_ReportsWithoutFix()
    {
        const string source = """
            using System.IO;
            using System.Runtime.Serialization;

            [DataContract]
            public sealed class Order { [DataMember] public int Id { get; set; } }

            public static class Demo
            {
                public static void Keep(DataContractSerializer s) { }

                public static void Run(Stream stream, Order order)
                {
                    var dcs = new DataContractSerializer(typeof(Order));
                    dcs.WriteObject(stream, order);
                    Keep(dcs);
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(source);
        Diagnostic diag = diags.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXML3004");
        diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty).ShouldBeFalse();
    }

    [Test]
    public async Task STX3010_LoadStreamAndXNameGet_RewriteCleanly()
    {
        const string source = """
            using System.IO;
            using System.Xml.Linq;

            public static class Demo
            {
                public static void Run(Stream stream)
                {
                    var el = XElement.Load(stream);
                    var doc = XDocument.Load(stream);
                    var n1 = XName.Get("item");
                    var n2 = XName.Get("item", "urn:ns");
                    _ = el;
                    _ = doc;
                    _ = n1.ToString();
                    _ = n2.GetHashCode();
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml.Linq;

            public static class Demo
            {
                public static void Run(Stream stream)
                {
                    var el = CoreXml.Nodes.XmlElementNode.Parse(stream);
                    var doc = CoreXml.Nodes.XmlDocumentNode.Parse(stream);
                    var n1 = CoreXml.XmlExpandedName.Get("item");
                    var n2 = CoreXml.XmlExpandedName.Get("item", "urn:ns");
                    _ = el;
                    _ = doc;
                    _ = n1.ToString();
                    _ = n2.GetHashCode();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<BclDomAndReaderMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlElementNode.Parse"),
                new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlDocumentNode.Parse"),
                new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlExpandedName"),
                new ExpectedDiagnostic("CXML3010", Severity: DiagnosticSeverity.Info, MessageContains: "XmlExpandedName"),
            ],
            equivalenceKey: "MigrateXmlLinq");
    }

    [Test]
    public async Task STX3011_XmlDocumentLoadXml_RewritesToPooledDomAndRootElement()
    {
        const string source = """
            using System.Xml;

            public static class Demo
            {
                public static string? Inspect(string xml)
                {
                    var doc = new XmlDocument();
                    doc.LoadXml(xml);
                    string? id = doc.DocumentElement?.GetAttribute("id");
                    string? local = doc.DocumentElement?.LocalName;
                    string? ns = doc.DocumentElement?.NamespaceURI;
                    string? text = doc.DocumentElement?.InnerText;
                    _ = (local, ns, text);
                    return id;
                }
            }
            """;

        const string expected = """
            using System.Xml;

            public static class Demo
            {
                public static string? Inspect(string xml)
                {
                    using var doc = CoreXml.Dom.XmlDocument.Parse(xml);
                    string? id = doc.RootElement.GetAttribute("id");
                    string? local = doc.RootElement.LocalName;
                    string? ns = doc.RootElement.NamespaceUri;
                    string? text = doc.RootElement.GetInnerText();
                    _ = (local, ns, text);
                    return id;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclDomAndReaderMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3011", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
    public async Task STX3011_XmlDocumentLoadStream_RewritesToPooledDom()
    {
        const string source = """
            using System.IO;
            using System.Xml;

            public static class Demo
            {
                public static string? Inspect(Stream stream)
                {
                    var doc = new XmlDocument();
                    doc.Load(stream);
                    return doc.DocumentElement!.GetAttribute("id");
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Xml;

            public static class Demo
            {
                public static string? Inspect(Stream stream)
                {
                    using var doc = CoreXml.Dom.XmlDocument.Parse(stream);
                    return doc.RootElement.GetAttribute("id");
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclDomAndReaderMigrationAnalyzer, BclMigrationCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML3011", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
    public async Task STX3011_MutatedOrXPathXmlDocument_ReportsWithoutFix()
    {
        const string source = """
            using System.Xml;

            public static class Demo
            {
                public static void Mutate(string xml)
                {
                    var doc1 = new XmlDocument();
                    doc1.LoadXml(xml);
                    _ = doc1.CreateElement("child");

                    var doc2 = new XmlDocument();
                    doc2.LoadXml(xml);
                    _ = doc2.SelectNodes("//item");
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclDomAndReaderMigrationAnalyzer>(source);
        diags.Length.ShouldBe(2);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe("CXML3011");
            d.Properties.ContainsKey(BclDomAndReaderMigrationAnalyzer.FixKindProperty).ShouldBeFalse();
        });
    }

    [Test]
    public async Task STX3001_NestedSelfReference_ReportsWithoutFix_AndTargetTypedNewFixes()
    {
        const string nestedSource = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Nested(Stream stream)
                {
                    var ser = new XmlSerializer(typeof(Order));
                    ser.Serialize(stream, (Order?)ser.Deserialize(stream));
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclSerializationMigrationAnalyzer>(nestedSource);
        Diagnostic diag = diags.ShouldHaveSingleItem();
        diag.Id.ShouldBe("CXML3001");
        diag.Properties.ContainsKey(BclSerializationMigrationAnalyzer.FixKindProperty).ShouldBeFalse();

        const string targetTypedSource = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    XmlSerializer ser = new(typeof(Order));
                    ser.Serialize(stream, order);
                }
            }
            """;

        const string targetTypedExpected = """
            using System.IO;
            using System.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static void Write(Stream stream, Order order)
                {
                    CoreXml.XmlSerializer.Serialize<Order>(stream, order);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<BclSerializationMigrationAnalyzer, BclMigrationCodeFixProvider>(
            targetTypedSource,
            targetTypedExpected,
            [new ExpectedDiagnostic("CXML3001", Severity: DiagnosticSeverity.Info)]);
    }

    [Test]
    public async Task STX3011_NestedSelfReferenceAndCapturingLambda_ReportWithoutFix()
    {
        const string source = """
            using System;
            using System.Xml;

            public static class Demo
            {
                public static void EdgeCases(string xml)
                {
                    var doc1 = new XmlDocument();
                    doc1.LoadXml(xml);
                    _ = doc1.DocumentElement?.GetAttribute(doc1.DocumentElement.LocalName);

                    var doc2 = new XmlDocument();
                    doc2.LoadXml(xml);
                    Func<string?> fn = () => doc2.DocumentElement?.LocalName;
                    _ = fn;
                }
            }
            """;

        ImmutableArray<Diagnostic> diags = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<BclDomAndReaderMigrationAnalyzer>(source);
        diags.Length.ShouldBe(2);
        diags.ShouldAllMatch(static d =>
        {
            d.Id.ShouldBe("CXML3011");
            d.Properties.ContainsKey(BclDomAndReaderMigrationAnalyzer.FixKindProperty).ShouldBeFalse();
        });
    }
}
