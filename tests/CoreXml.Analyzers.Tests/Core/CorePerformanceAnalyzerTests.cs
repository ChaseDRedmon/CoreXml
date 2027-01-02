using CoreXml.Analyzers.Core;
using CoreXml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.Core;

public sealed class CorePerformanceAnalyzerTests
{
    [Test]
    public async Task STX2001_DetectsAndHoistsPerCallXmlSerializerOptions()
    {
        const string Source = """
            using CoreXml;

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
            using CoreXml;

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

    [Test]
    public async Task STX2002_And_STX2003_SuggestAndRewriteToContextOverload()
    {
        const string Source = """
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string ReflectionCall(Order o) => XmlSerializer.Serialize(o);
            }
            """;

        const string Fixed = """
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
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

    [Test]
    public async Task STX2003_DetectsAndFixesTypeInfoResolverWrapper()
    {
        const string Source = """
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public sealed class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run(Order o) => XmlSerializer.Serialize(o, new XmlSerializerOptions { TypeInfoResolver = OrderContext.Default });
            }
            """;

        const string Fixed = """
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            public sealed class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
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

    [Test]
    public async Task STX2004_And_STX2005_RewriteUtf8StringRoundTrips()
    {
        const string SourceSerialize = """
            using System.Text;
            using CoreXml;

            public static class Demo
            {
                public static byte[] Write(string s) => Encoding.UTF8.GetBytes(XmlSerializer.Serialize(s));
            }
            """;

        const string FixedSerialize = """
            using System.Text;
            using CoreXml;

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
            using CoreXml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(Encoding.UTF8.GetString(bytes));
            }
            """;

        const string FixedDeserialize = """
            using System.Text;
            using CoreXml;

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

    [Test]
    public async Task STX2006_RewritesElementViewAndReaderStringEqualsToUtf8Helpers()
    {
        const string Source = """
            using CoreXml.Dom;

            public static class Demo
            {
                public static bool Check(XmlElementView elem) => elem.LocalName == "Order";
            }
            """;

        const string Fixed = """
            using CoreXml.Dom;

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

    [Test]
    public async Task STX2007_And_STX2008_DetectLoopTagAndWriterAllocation()
    {
        const string Source = """
            using System.Buffers;
            using CoreXml;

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
            using CoreXml;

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
            using CoreXml;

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

    [Test]
    public async Task STX2009_DetectsReadOnlyMutableNodeTree_AndAllowsMutatedTree()
    {
        const string Source = """
            using CoreXml.Nodes;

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

    [Test]
    public async Task STX2010_RewritesHttpBodyStreamToPipe()
    {
        const string Source = """
            using System.IO;
            using System.IO.Pipelines;
            using CoreXml;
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
            using CoreXml;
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

    [Test]
    public async Task STX2002_STX2003_STX2005_STX2006_EdgeCasesPreserveValidCSharp()
    {
        // 1. CXML2002 must not overwrite a null value argument with the context
        const string NullValueSrc = """
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run() => XmlSerializer.Serialize<Order>(null);
            }
            """;

        const string NullValueFixed = """
            using CoreXml;
            using CoreXml.Serialization;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public partial class OrderContext : XmlSerializerContext
            {
                public static OrderContext Default { get; } = new();
                public override CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static string Run() => XmlSerializer.Serialize<Order>(null, OrderContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            NullValueSrc, NullValueFixed, [new(DiagnosticIds.PreferSerializerContextOverload, Line: 15, Column: 35)]);

        // 2. CXML2006 instance .Equals("Order", StringComparison.Ordinal) nested inside binary && expression
        const string InstanceEqualsSrc = """
            using System;
            using CoreXml.Dom;

            public static class Demo
            {
                public static bool Check(bool valid, XmlElementView elem) => valid && elem.LocalName.Equals("Order", StringComparison.Ordinal);
            }
            """;

        const string InstanceEqualsFixed = """
            using System;
            using CoreXml.Dom;

            public static class Demo
            {
                public static bool Check(bool valid, XmlElementView elem) => valid && elem.LocalNameEquals("Order"u8);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            InstanceEqualsSrc, InstanceEqualsFixed, [new(DiagnosticIds.UseAllocationFreeUtf8Equals, Line: 6, Column: 75)]);

        // 3. CXML2004 & CXML2005 skip XmlRootOverride overloads (no UTF-8 override overloads exist)
        const string RootOverrideSrc = """
            using System.Text;
            using CoreXml;

            public static class Demo
            {
                public static byte[] Write(string s) => Encoding.UTF8.GetBytes(XmlSerializer.Serialize(s, new XmlRootOverride("Custom")));
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(Encoding.UTF8.GetString(bytes), new XmlRootOverride("Custom"));
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CorePerformanceAnalyzer>(RootOverrideSrc, []);

        // 4. CXML2005 named xml: argument rewrites to utf8Xml:
        const string NamedXmlSrc = """
            using System.Text;
            using CoreXml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(xml: Encoding.UTF8.GetString(bytes));
            }
            """;

        const string NamedXmlFixed = """
            using System.Text;
            using CoreXml;

            public static class Demo
            {
                public static string? Read(byte[] bytes) => XmlSerializer.Deserialize<string>(utf8Xml: bytes);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CorePerformanceAnalyzer, CorePerformanceCodeFixProvider>(
            NamedXmlSrc, NamedXmlFixed, [new(DiagnosticIds.AvoidUtf8StringDecodeBeforeParse, Line: 6, Column: 49)]);
    }

    [Test]
    public async Task STX2007_DetectsXmlZipXmlPartWriterTagsAndUncachedXmlScalarElementInLoop()
    {
        const string Source = """
            using System;
            using CoreXml;
            using CoreXml.Packaging.Zip;

            namespace CoreXml.Packaging.Zip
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
            using CoreXml.Packaging.Zip;

            namespace CoreXml.Packaging.Zip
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
            using CoreXml.Packaging.Zip;

            namespace CoreXml.Packaging.Zip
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

    [Test]
    public async Task CXML2001_OneTimeStaticLazyAndPrivateHelper_Suppressed_WhileSharedOrNonLazyStillReport()
    {
        const string Source = """
            using System;
            using System.Threading;
            using CoreXml;

            public sealed class Demo
            {
                private static readonly XmlSerializerOptions s_direct = new XmlSerializerOptions { WriteIndented = true };
                private static readonly XmlSerializerOptions s_fromHelper = BuildOnlyStatic();
                private static readonly Lazy<XmlSerializerOptions> s_lazyLambda = new(() => new XmlSerializerOptions { WriteIndented = true });
                private static readonly Lazy<XmlSerializerOptions> s_lazyHelperLambda = new(() => BuildOnlyLazy());
                private static readonly Lazy<XmlSerializerOptions> s_lazyMethodGroup = new(BuildOnlyMethodGroup);
                private static XmlSerializerOptions s_ensureTarget = null!;

                static Demo()
                {
                    s_ensureTarget = new XmlSerializerOptions();
                }

                public static XmlSerializerOptions GetEnsured() =>
                    LazyInitializer.EnsureInitialized(ref s_ensureTarget, () => new XmlSerializerOptions());

                public static XmlSerializerOptions GetEnsuredMethodGroup() =>
                    LazyInitializer.EnsureInitialized(ref s_ensureTarget, BuildOnlyEnsureGroup);

                private static readonly Func<XmlSerializerOptions> s_nonLazyFactory = () => new XmlSerializerOptions();

                public XmlSerializerOptions SharedHelperCall() => BuildShared();

                private static readonly XmlSerializerOptions s_sharedField = BuildShared();

                private static XmlSerializerOptions BuildOnlyStatic() => new XmlSerializerOptions { WriteIndented = true };
                private static XmlSerializerOptions BuildOnlyLazy() => new XmlSerializerOptions { WriteIndented = true };
                private static XmlSerializerOptions BuildOnlyMethodGroup() => new XmlSerializerOptions { WriteIndented = true };
                private static XmlSerializerOptions BuildOnlyEnsureGroup() => new XmlSerializerOptions { WriteIndented = true };
                private static XmlSerializerOptions BuildShared() => new XmlSerializerOptions { WriteIndented = true };

                public XmlSerializerOptions PerCall() => new XmlSerializerOptions();
                private static readonly XmlSerializerOptions[] s_loopOpts = BuildLoop();
                private static readonly Func<XmlSerializerOptions> s_helperFactory = BuildFactory();
                private static XmlSerializerOptions[] BuildLoop()
                {
                    var arr = new XmlSerializerOptions[2];
                    for (int i = 0; i < arr.Length; i++)
                        arr[i] = new XmlSerializerOptions();
                    return arr;
                }
                private static Func<XmlSerializerOptions> BuildFactory() => () => new XmlSerializerOptions();
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UncachedXmlSerializerOptions, Line: 25, Severity: DiagnosticSeverity.Warning),
            new(DiagnosticIds.UncachedXmlSerializerOptions, Line: 35, Severity: DiagnosticSeverity.Warning),
            new(DiagnosticIds.UncachedXmlSerializerOptions, Line: 37, Severity: DiagnosticSeverity.Warning),
            new(DiagnosticIds.UncachedXmlSerializerOptions, Line: 44, Severity: DiagnosticSeverity.Warning),
            new(DiagnosticIds.UncachedXmlSerializerOptions, Line: 47, Severity: DiagnosticSeverity.Warning),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CorePerformanceAnalyzer>(Source, expected);
    }
}
