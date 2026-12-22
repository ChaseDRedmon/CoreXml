using System.Text.Xml.Analyzers.Core;
using System.Text.Xml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Core;

public sealed class CorePerformanceAnalyzerTests
{
    [Fact]
    public async Task STX2001_DetectsAndHoistsPerCallXmlSerializerOptions()
    {
        const string Source = """
            using System.Text.Xml;

            public sealed class Demo
            {
                private static readonly XmlSerializerOptions s_cached = new XmlSerializerOptions { WriteIndented = true };

                public string Run(string value)
                {
                    return XmlSerializer.Serialize(value, new XmlSerializerOptions { WriteIndented = true });
                }
            }
            """;

        const string Fixed = """
            using System.Text.Xml;

            public sealed class Demo
            {
                private static readonly XmlSerializerOptions s_xmlSerializerOptions = new XmlSerializerOptions { WriteIndented = true };
                private static readonly XmlSerializerOptions s_cached = new XmlSerializerOptions { WriteIndented = true };

                public string Run(string value)
                {
                    return XmlSerializer.Serialize(value, s_xmlSerializerOptions);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UncachedXmlSerializerOptions, Line: 9, Column: 47, Severity: DiagnosticSeverity.Warning),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX2002_And_STX2003_SuggestAndRewriteToContextOverload()
    {
        const string Source = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string ReflectionCall(Order o) => XmlSerializer.Serialize(o);
            }
            """;

        const string Fixed = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string ReflectionCall(Order o) => XmlSerializer.Serialize(o, OrderContext.Default);
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.PreferSerializerContextOverload, Line: 15, Column: 53, MessageContains: "OrderContext.Default"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX2003_DetectsAndFixesTypeInfoResolverWrapper()
    {
        const string Source = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public sealed class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run(Order o) => XmlSerializer.Serialize(o, new XmlSerializerOptions { TypeInfoResolver = OrderContext.Default });
            }
            """;

        const string Fixed = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public sealed class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run(Order o) => XmlSerializer.Serialize(o, OrderContext.Default);
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.PassSerializerContextDirectly, Line: 14, Column: 69, Severity: DiagnosticSeverity.Warning),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX2004_And_STX2005_RewriteUtf8StringRoundTrips()
    {
        const string SourceSerialize = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static byte[] Write(string s) => Encoding.UTF8.GetBytes(XmlSerializer.Serialize(s));
            }
            """;

        const string FixedSerialize = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static byte[] Write(string s) => XmlSerializer.SerializeToUtf8Bytes(s);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            SourceSerialize,
            FixedSerialize,
            [new(DiagnosticIds.UseSerializeToUtf8Bytes, Line: 6, Column: 45)]);

        const string SourceDeserialize = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(Encoding.UTF8.GetString(bytes));
            }
            """;

        const string FixedDeserialize = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(bytes);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            SourceDeserialize,
            FixedDeserialize,
            [new(DiagnosticIds.AvoidUtf8StringDecodeBeforeParse, Line: 6, Column: 49)]);
    }

    [Fact]
    public async Task STX2006_RewritesElementViewAndReaderStringEqualsToUtf8Helpers()
    {
        const string Source = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static bool Check(XmlElementView elem) => elem.LocalName == "Order";
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static bool Check(XmlElementView elem) => elem.LocalNameEquals("Order"u8);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.UseAllocationFreeUtf8Equals, Line: 5, Column: 54, MessageContains: "LocalNameEquals")]);
    }

    [Fact]
    public async Task STX2007_And_STX2008_DetectLoopTagAndWriterAllocation()
    {
        const string Source = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void WriteItems(ArrayBufferWriter<byte> buf, int count)
                {
                    using var w = new Utf8XmlWriter(buf);
                    for (int i = 0; i < count; i++)
                    {
                        w.StartElement("Item");
                        w.EndElement();
                    }
                    w.Complete();
                }

                public static void AllocateInLoop(ArrayBufferWriter<byte> buf, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        using var w = new Utf8XmlWriter(buf);
                        w.Complete();
                    }
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.AvoidUtf16TagInWriterLoop, Line: 11, Column: 13, MessageContains: "Item"),
            new(DiagnosticIds.ReuseUtf8WriterInLoop, Line: 21, Column: 27, MessageContains: "Utf8XmlWriter"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CorePerformanceAnalyzer>(Source, expected);

        const string LoopFixSource = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void WriteItems(ArrayBufferWriter<byte> buf, int count)
                {
                    using var w = new Utf8XmlWriter(buf);
                    for (int i = 0; i < count; i++)
                    {
                        w.StartElement("Item");
                        w.EndElement();
                    }
                    w.Complete();
                }
            }
            """;

        const string LoopFixExpected = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void WriteItems(ArrayBufferWriter<byte> buf, int count)
                {
                    using var w = new Utf8XmlWriter(buf);
                    for (int i = 0; i < count; i++)
                    {
                        w.StartElementUtf8("Item"u8);
                        w.EndElement();
                    }
                    w.Complete();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            LoopFixSource,
            LoopFixExpected,
            [new(DiagnosticIds.AvoidUtf16TagInWriterLoop, Line: 11, Column: 13)]);
    }

    [Fact]
    public async Task STX2009_DetectsReadOnlyMutableNodeTree_AndAllowsMutatedTree()
    {
        const string Source = """
            using System.Text.Xml.Nodes;

            public static class Demo
            {
                public static string ReadOnly(string xml)
                {
                    var node = XmlElementNode.Parse(xml);
                    return node.Value;
                }

                public static string Mutated(string xml)
                {
                    var node = XmlElementNode.Parse(xml);
                    node.SetAttributeValue("a", "1");
                    return node.ToXmlString();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.PreferPooledDomForReadOnlyTree, Line: 7, Column: 13, MessageContains: "node"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CorePerformanceAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX2010_RewritesHttpBodyStreamToPipe()
    {
        const string Source = """
            using System.IO;
            using System.IO.Pipelines;
            using System.Text.Xml;
            using System.Threading.Tasks;

            namespace Microsoft.AspNetCore.Http
            {
                public abstract class HttpRequest
                {
                    public abstract Stream Body { get; }
                    public abstract PipeReader BodyReader { get; }
                }

                public abstract class HttpResponse
                {
                    public abstract Stream Body { get; }
                    public abstract PipeWriter BodyWriter { get; }
                }
            }

            public static class Demo
            {
                public static Task<string?> ReadAsync(Microsoft.AspNetCore.Http.HttpRequest req) =>
                    XmlSerializer.DeserializeAsync<string>(req.Body).AsTask();
            }
            """;

        const string Fixed = """
            using System.IO;
            using System.IO.Pipelines;
            using System.Text.Xml;
            using System.Threading.Tasks;

            namespace Microsoft.AspNetCore.Http
            {
                public abstract class HttpRequest
                {
                    public abstract Stream Body { get; }
                    public abstract PipeReader BodyReader { get; }
                }

                public abstract class HttpResponse
                {
                    public abstract Stream Body { get; }
                    public abstract PipeWriter BodyWriter { get; }
                }
            }

            public static class Demo
            {
                public static Task<string?> ReadAsync(Microsoft.AspNetCore.Http.HttpRequest req) =>
                    XmlSerializer.DeserializeAsync<string>(req.BodyReader).AsTask();
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.PreferHttpPipesOverBodyStreams, Line: 24, Column: 48, MessageContains: "BodyReader")]);
    }

    [Fact]
    public async Task STX2002_STX2003_STX2005_STX2006_EdgeCasesPreserveValidCSharp()
    {
        // 1. STX2002 must not overwrite a null value argument with the context
        const string NullValueSrc = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run() => XmlSerializer.Serialize<Order>(null);
            }
            """;

        const string NullValueFixed = """
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run() => XmlSerializer.Serialize<Order>(null, OrderContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            NullValueSrc, NullValueFixed, [new(DiagnosticIds.PreferSerializerContextOverload, Line: 15, Column: 35)]);

        // 2. STX2006 instance .Equals("Order", StringComparison.Ordinal) nested inside binary && expression
        const string InstanceEqualsSrc = """
            using System;
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static bool Check(bool valid, XmlElementView elem) => valid && elem.LocalName.Equals("Order", StringComparison.Ordinal);
            }
            """;

        const string InstanceEqualsFixed = """
            using System;
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static bool Check(bool valid, XmlElementView elem) => valid && elem.LocalNameEquals("Order"u8);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            InstanceEqualsSrc, InstanceEqualsFixed, [new(DiagnosticIds.UseAllocationFreeUtf8Equals, Line: 6, Column: 75)]);

        // 3. STX2004 & STX2005 skip XmlRootOverride overloads (no UTF-8 override overloads exist)
        const string RootOverrideSrc = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static byte[] Write(string s) => Encoding.UTF8.GetBytes(XmlSerializer.Serialize(s, new XmlRootOverride("Custom")));
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(Encoding.UTF8.GetString(bytes), new XmlRootOverride("Custom"));
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CorePerformanceAnalyzer>(RootOverrideSrc, []);

        // 4. STX2005 named xml: argument rewrites to utf8Xml:
        const string NamedXmlSrc = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(xml: Encoding.UTF8.GetString(bytes));
            }
            """;

        const string NamedXmlFixed = """
            using System.Text;
            using System.Text.Xml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(utf8Xml: bytes);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            NamedXmlSrc, NamedXmlFixed, [new(DiagnosticIds.AvoidUtf8StringDecodeBeforeParse, Line: 6, Column: 49)]);
    }

    [Fact]
    public async Task STX2007_DetectsXmlZipXmlPartWriterTagsAndUncachedXmlScalarElementInLoop()
    {
        const string Source = """
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Packaging.Zip;

            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class XmlZipXmlPartWriter : IDisposable
                {
                    public void StartElement(string name) { }
                    public void StartElementUtf8(ReadOnlySpan<byte> utf8Name) { }
                    public void Attribute(string name, string value) { }
                    public void EndElement() { }
                    public void Dispose() { }
                }
            }

            public sealed class Demo
            {
                private static readonly XmlScalarElement s_cached = new XmlScalarElement("Cached");

                public static void WriteLoop(XmlZipXmlPartWriter writer, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        writer.StartElement("Item");
                        writer.Attribute("id", "1");
                        _ = new XmlScalarElement("Dynamic");
                        writer.EndElement();
                    }
                    _ = s_cached;
                }

                public static void OutsideLoop(XmlZipXmlPartWriter writer)
                {
                    writer.StartElement("Root");
                    _ = new XmlScalarElement("Header");
                    writer.EndElement();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.AvoidUtf16TagInWriterLoop, Line: 25, MessageContains: "Item"),
            new(DiagnosticIds.AvoidUtf16TagInWriterLoop, Line: 26, MessageContains: "id"),
            new(DiagnosticIds.AvoidUtf16TagInWriterLoop, Line: 27, MessageContains: "XmlScalarElement"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CorePerformanceAnalyzer>(Source, expected);

        const string FixSource = """
            using System;
            using System.Text.Xml.Packaging.Zip;

            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class XmlZipXmlPartWriter : IDisposable
                {
                    public void StartElement(string name) { }
                    public void StartElementUtf8(ReadOnlySpan<byte> utf8Name) { }
                    public void EndElement() { }
                    public void Dispose() { }
                }
            }

            public static class Demo
            {
                public static void WriteLoop(XmlZipXmlPartWriter writer, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        writer.StartElement("Item");
                        writer.EndElement();
                    }
                }
            }
            """;

        const string FixExpected = """
            using System;
            using System.Text.Xml.Packaging.Zip;

            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class XmlZipXmlPartWriter : IDisposable
                {
                    public void StartElement(string name) { }
                    public void StartElementUtf8(ReadOnlySpan<byte> utf8Name) { }
                    public void EndElement() { }
                    public void Dispose() { }
                }
            }

            public static class Demo
            {
                public static void WriteLoop(XmlZipXmlPartWriter writer, int count)
                {
                    for (int i = 0; i < count; i++)
                    {
                        writer.StartElementUtf8("Item"u8);
                        writer.EndElement();
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            FixSource,
            FixExpected,
            [new(DiagnosticIds.AvoidUtf16TagInWriterLoop, Line: 21, MessageContains: "Item")]);
    }
}
