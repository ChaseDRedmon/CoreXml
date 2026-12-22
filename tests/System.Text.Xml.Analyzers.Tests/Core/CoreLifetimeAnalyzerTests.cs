using System.Text.Xml.Analyzers.Core;
using System.Text.Xml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Core;

public sealed class CoreLifetimeAnalyzerTests
{
    [Fact]
    public async Task STX1007_DetectsAndFixesUndisposedDomXmlDocument()
    {
        const string Source = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static string ReadRoot(string xml)
                {
                    var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.LocalName;
                }
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static string ReadRoot(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.LocalName;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UndisposedXmlResource, Line: 7, Column: 13, MessageContains: "doc"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1008_DetectsAndFixesEscapingXmlElementView()
    {
        const string Source = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static object Escape(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement;
                }
            }
            """;

        const string Fixed = """
            using System.Text.Xml.Dom;

            public static class Demo
            {
                public static object Escape(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc.RootElement.ToElementNode();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.EscapingDomView, Line: 8, Column: 16, MessageContains: "XmlElementView"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1009_DetectsAndFixesMissingUtf8XmlWriterComplete()
    {
        const string Source = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                }
            }
            """;

        const string Fixed = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                    writer.Complete();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MissingWriterCompletion, Line: 8, Column: 19, MessageContains: "Complete()"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1011_DetectsMultipleAsyncEnumerableEnumeration()
    {
        const string Source = """
            using System.IO;
            using System.Text.Xml;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task ReadTwiceAsync(Stream s)
                {
                    var items = XmlSerializer.DeserializeAsyncEnumerable<string>(s);
                    await foreach (string _ in items) { }
                    await foreach (string _ in items) { }
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MultipleAsyncEnumerableEnumeration, Line: 11, Column: 36, MessageContains: "items"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX1007_And_STX1011_NoFalsePositivesForUsingStatementOrExclusiveBranches()
    {
        const string Source = """
            using System.IO;
            using System.Text.Xml;
            using System.Text.Xml.Dom;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static string UsingStatement(string xml)
                {
                    var doc = XmlDocument.Parse(xml);
                    using (doc)
                    {
                        return doc.RootElement.LocalName;
                    }
                }

                public static async Task ExclusiveBranchesAsync(Stream s, bool fast)
                {
                    var items = XmlSerializer.DeserializeAsyncEnumerable<string>(s);
                    if (fast)
                    {
                        await foreach (string _ in items) { }
                    }
                    else
                    {
                        await foreach (string _ in items) { }
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(Source, []);
    }

    [Fact]
    public async Task STX1009_InsertsCompleteBeforeExplicitDispose()
    {
        const string Source = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                    writer.Dispose();
                }
            }
            """;

        const string Fixed = """
            using System.Buffers;
            using System.Text.Xml;

            public static class Demo
            {
                public static void Write(ArrayBufferWriter<byte> buffer)
                {
                    var writer = new Utf8XmlWriter(buffer);
                    writer.StartElement("Root");
                    writer.EndElement();
                    writer.Complete();
                    writer.Dispose();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.MissingWriterCompletion, Line: 8, Column: 13, MessageContains: "Complete()"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(Source, Fixed, expected);
    }

    [Fact]
    public async Task STX1007_DetectsCorePrimitives_AndUsesAwaitUsingForAsyncDisposables()
    {
        const string Source = """
            using System;
            using System.IO;
            using System.Text.Xml;
            using System.Text.Xml.Mtom;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task LeakAllAsync(Stream stream, XmlSerializerOptions opts, ReadOnlyMemory<byte> body)
                {
                    var pooled = new XmlPooledBufferWriter();
                    var streamBuf = new XmlStreamBufferWriter(stream);
                    var readBuf = new Utf8XmlStreamBuffer(stream);
                    var startTag = new Utf8XmlStartTag();
                    var reader = opts.CreateReader(stream);
                    var writer = CreateWriter();
                    var multipart = new XmlMultipartReader(stream, "boundary");
                    _ = (pooled, streamBuf, readBuf, startTag, reader, writer, multipart, body);
                    await Task.CompletedTask;
                }

                private static CoreXmlWriter CreateWriter() => throw new NotSupportedException();
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UndisposedXmlResource, Line: 11, Column: 13, MessageContains: "pooled"),
            new(DiagnosticIds.UndisposedXmlResource, Line: 12, Column: 13, MessageContains: "streamBuf"),
            new(DiagnosticIds.UndisposedXmlResource, Line: 13, Column: 13, MessageContains: "readBuf"),
            new(DiagnosticIds.UndisposedXmlResource, Line: 14, Column: 13, MessageContains: "startTag"),
            new(DiagnosticIds.UndisposedXmlResource, Line: 15, Column: 13, MessageContains: "reader"),
            new(DiagnosticIds.UndisposedXmlResource, Line: 16, Column: 13, MessageContains: "writer"),
            new(DiagnosticIds.UndisposedXmlResource, Line: 17, Column: 13, MessageContains: "multipart"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(Source, expected);

        const string AsyncFixSource = """
            using System.IO;
            using System.Text.Xml;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task WriteAsync(Stream stream)
                {
                    var streamBuf = new XmlStreamBufferWriter(stream);
                    _ = streamBuf;
                    await Task.CompletedTask;
                }
            }
            """;

        const string AsyncFixExpected = """
            using System.IO;
            using System.Text.Xml;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task WriteAsync(Stream stream)
                {
                    await using var streamBuf = new XmlStreamBufferWriter(stream);
                    _ = streamBuf;
                    await Task.CompletedTask;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(
            AsyncFixSource,
            AsyncFixExpected,
            [new(DiagnosticIds.UndisposedXmlResource, Line: 9, Column: 13, MessageContains: "streamBuf")],
            equivalenceKey: "AddAwaitUsing");
    }

    [Fact]
    public async Task STX1007_DetectsCompanionDisposables_AndSkipsBorrowedPropertiesAndUnrelatedNamespaces()
    {
        const string CompanionStubs = """
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using System.Text.Xml.Dom;

            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class OpcPackageReader : IDisposable
                {
                    public static OpcPackageReader Open(Stream s) => new();
                    public XmlZipPackageReader PackageReader => new();
                    public XmlZipXmlPartReader OpenPartXmlReader(string p) => new();
                    public void Dispose() { }
                }
                public sealed class OpcPackageWriter : IDisposable
                {
                    public static OpcPackageWriter Create(Stream s) => new();
                    public XmlZipXmlPartWriter OpenPartXmlWriter(string p) => new();
                    public void Dispose() { }
                }
                public sealed class XmlZipPackageReader : IDisposable
                {
                    public static XmlZipPackageReader Open(Stream s) => new();
                    public XmlZipXmlPartReader OpenXmlReader(string p) => new();
                    public void Dispose() { }
                }
                public sealed class XmlZipPackageWriter : IDisposable
                {
                    public static XmlZipPackageWriter Create(Stream s) => new();
                    public XmlZipXmlPartWriter OpenXmlWriter(string p) => new();
                    public void Dispose() { }
                }
                public sealed class XmlZipXmlPartReader : IDisposable { public void Dispose() { } }
                public sealed class XmlZipXmlPartWriter : IDisposable, IAsyncDisposable
                {
                    public void Dispose() { }
                    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
                }
            }
            namespace System.Text.Xml.DtdInfoset
            {
                public sealed class DtdInfosetDocument : IDisposable
                {
                    public XmlDocument Document => throw new NotSupportedException();
                    public void Dispose() { }
                }
                public static class DtdInfosetReader
                {
                    public static DtdInfosetDocument Parse(string xml) => new();
                }
            }
            namespace System.Text.Xml.Linking
            {
                public sealed class XmlLinkResource : IDisposable { public void Dispose() { } }
                public sealed class AllowlistedLinkResolverPolicy : IDisposable
                {
                    public ValueTask<XmlLinkResource> ResolveAsync(string uri) => ValueTask.FromResult(new XmlLinkResource());
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Epub
            {
                public sealed class EpubPackage : IDisposable
                {
                    public static EpubPackage Open(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Publishing
            {
                public sealed class OnixFeedReader : IDisposable
                {
                    public static OnixFeedReader Open(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.S1000D
            {
                public sealed class CsdbDtdDocumentResult : IDisposable { public void Dispose() { } }
                public sealed class CsdbPackageReader : IDisposable
                {
                    public static CsdbPackageReader OpenZip(Stream s) => new();
                    public CsdbDtdDocumentResult ReadWithDtdInfoset(string p) => new();
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Manufacturing
            {
                public sealed class StepXmlIndex : IDisposable { public void Dispose() { } }
                public static class StepXmlReader
                {
                    public static StepXmlIndex ReadStpx(Stream s) => new();
                }
            }
            namespace System.Text.Xml.Geospatial.Gpx
            {
                public sealed class GpxReader : IDisposable { public GpxReader(Stream s) { } public void Dispose() { } }
                public sealed class GpxWriter : IDisposable { public GpxWriter(Stream s) { } public void Dispose() { } }
            }
            namespace System.Text.Xml.Geospatial.Kml
            {
                public sealed class KmlReader : IDisposable { public KmlReader(Stream s) { } public void Dispose() { } }
                public sealed class KmlWriter : IDisposable { public KmlWriter(Stream s) { } public void Dispose() { } }
                public sealed class KmzPackageReader : IDisposable
                {
                    public static KmzPackageReader Open(Stream s) => new();
                    public KmlReader OpenMainKmlReader() => new(Stream.Null);
                    public void Dispose() { }
                }
                public sealed class KmzPackageWriter : IDisposable
                {
                    public static KmzPackageWriter Create(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Geospatial.Gml
            {
                public sealed class GmlCoordinateStreamReader : IDisposable { public void Dispose() { } }
            }
            namespace System.Text.Xml.Xbrl
            {
                public sealed class XbrlTaxonomyPackageReader : IDisposable
                {
                    public static XbrlTaxonomyPackageReader Open(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace Unrelated
            {
                public sealed class GpxReader : IDisposable { public void Dispose() { } }
            }

            public static class Demo
            {
                public static async Task RunAsync(Stream s)
                {
                    var opcR = System.Text.Xml.Packaging.Zip.OpcPackageReader.Open(s);
                    var opcW = System.Text.Xml.Packaging.Zip.OpcPackageWriter.Create(s);
                    var zipR = System.Text.Xml.Packaging.Zip.XmlZipPackageReader.Open(s);
                    var zipW = System.Text.Xml.Packaging.Zip.XmlZipPackageWriter.Create(s);
                    var partR = zipR.OpenXmlReader("a.xml");
                    var partW = zipW.OpenXmlWriter("a.xml");
                    var dtd = System.Text.Xml.DtdInfoset.DtdInfosetReader.Parse("<a/>");
                    var policy = new System.Text.Xml.Linking.AllowlistedLinkResolverPolicy();
                    var linkRes = await policy.ResolveAsync("https://example.invalid");
                    var epub = System.Text.Xml.Epub.EpubPackage.Open(s);
                    var onix = System.Text.Xml.Publishing.OnixFeedReader.Open(s);
                    var csdb = System.Text.Xml.S1000D.CsdbPackageReader.OpenZip(s);
                    var csdbDtd = csdb.ReadWithDtdInfoset("a.xml");
                    var step = System.Text.Xml.Manufacturing.StepXmlReader.ReadStpx(s);
                    var gpxR = new System.Text.Xml.Geospatial.Gpx.GpxReader(s);
                    var gpxW = new System.Text.Xml.Geospatial.Gpx.GpxWriter(s);
                    var kmlR = new System.Text.Xml.Geospatial.Kml.KmlReader(s);
                    var kmlW = new System.Text.Xml.Geospatial.Kml.KmlWriter(s);
                    var kmzR = System.Text.Xml.Geospatial.Kml.KmzPackageReader.Open(s);
                    var kmzW = System.Text.Xml.Geospatial.Kml.KmzPackageWriter.Create(s);
                    var gmlR = new System.Text.Xml.Geospatial.Gml.GmlCoordinateStreamReader();
                    var xbrl = System.Text.Xml.Xbrl.XbrlTaxonomyPackageReader.Open(s);

                    // Borrowed property getters and unrelated namespaces must NOT trigger STX1007.
                    var borrowedZip = opcR.PackageReader;
                    var borrowedDoc = dtd.Document;
                    var unrelated = new Unrelated.GpxReader();
                    _ = (opcW, partR, partW, linkRes, epub, onix, csdbDtd, step, gpxR, gpxW, kmlR, kmlW, kmzR, kmzW, gmlR, xbrl, borrowedZip, borrowedDoc, unrelated);
                }

                public static async Task SafeAsync(Stream s)
                {
                    using var zipW = System.Text.Xml.Packaging.Zip.XmlZipPackageWriter.Create(s);
                    await using var partW = zipW.OpenXmlWriter("a.xml");
                    using var kmzR = System.Text.Xml.Geospatial.Kml.KmzPackageReader.Open(s);
                    using var kmlR = kmzR.OpenMainKmlReader();
                    _ = (partW, kmlR);
                    await Task.CompletedTask;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "opcR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "opcW"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "zipR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "zipW"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "partR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "partW"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "dtd"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "policy"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "linkRes"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "epub"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "onix"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "csdb"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "csdbDtd"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "step"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "gpxR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "gpxW"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "kmlR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "kmlW"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "kmzR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "kmzW"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "gmlR"),
            new(DiagnosticIds.UndisposedXmlResource, MessageContains: "xbrl"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(CompanionStubs, expected);
    }

    [Fact]
    public async Task STX1008_DetectsEscapingFragmentResolver_DtdInfosetDocument_AndGmlIdIndex()
    {
        const string Source = """
            using System;
            using System.Text.Xml.Dom;
            using System.Text.Xml.DtdInfoset;
            using System.Text.Xml.Linking;
            using System.Text.Xml.Geospatial.Gml;

            namespace System.Text.Xml.DtdInfoset
            {
                public sealed class DtdInfosetDocument : IDisposable
                {
                    public XmlDocument Document => throw new NotSupportedException();
                    public void Dispose() { }
                }
                public static class DtdInfosetReader
                {
                    public static DtdInfosetDocument Parse(string xml) => new();
                }
            }
            namespace System.Text.Xml.Linking
            {
                public sealed class XmlFragmentResolver
                {
                    public static XmlFragmentResolver BuildIdIndex(XmlDocument doc) => new();
                    public XmlElementView Resolve(string id) => default;
                    public bool TryResolve(string id, out XmlElementView element) { element = default; return false; }
                }
            }
            namespace System.Text.Xml.Geospatial.Gml
            {
                public sealed class GmlIdIndex
                {
                    public static GmlIdIndex Build(XmlDocument doc) => new();
                    public XmlElementView Resolve(string id) => default;
                }
            }

            public static class Demo
            {
                public static XmlFragmentResolver EscapeResolver(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return XmlFragmentResolver.BuildIdIndex(doc);
                }

                public static XmlElementView EscapeResolvedOut(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    var resolver = XmlFragmentResolver.BuildIdIndex(doc);
                    resolver.TryResolve("#a", out var el);
                    return el;
                }

                public static XmlElementView EscapeOutToOuterLocal(string xml)
                {
                    XmlElementView outer = default;
                    using (var doc = XmlDocument.Parse(xml))
                    {
                        var resolver = XmlFragmentResolver.BuildIdIndex(doc);
                        resolver.TryResolve("#a", out outer);
                    }
                    return outer;
                }

                public static XmlDocument EscapeDtdDocument(string xml)
                {
                    using var dtd = DtdInfosetReader.Parse(xml);
                    return dtd.Document;
                }

                public static XmlElementView EscapeDtdRoot(string xml)
                {
                    using var dtd = DtdInfosetReader.Parse(xml);
                    var doc = dtd.Document;
                    return doc.RootElement;
                }

                public static GmlIdIndex EscapeGmlIndex(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return GmlIdIndex.Build(doc);
                }

                public static XmlDocument SafeReturnOwnedDoc(string xml)
                {
                    using var doc = XmlDocument.Parse(xml);
                    return doc;
                }

                public static string SafeMaterialized(string xml)
                {
                    using var dtd = DtdInfosetReader.Parse(xml);
                    var idx = GmlIdIndex.Build(dtd.Document);
                    return idx.Resolve("#id").LocalName;
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.EscapingDomView, Line: 42, MessageContains: "XmlFragmentResolver"),
            new(DiagnosticIds.EscapingDomView, Line: 50, MessageContains: "XmlElementView"),
            new(DiagnosticIds.EscapingDomView, Line: 59, MessageContains: "XmlElementView"),
            new(DiagnosticIds.EscapingDomView, Line: 61, MessageContains: "XmlElementView"),
            new(DiagnosticIds.EscapingDomView, Line: 67, MessageContains: "XmlDocument"),
            new(DiagnosticIds.EscapingDomView, Line: 74, MessageContains: "XmlElementView"),
            new(DiagnosticIds.EscapingDomView, Line: 80, MessageContains: "GmlIdIndex"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreLifetimeAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX1009_DetectsAndFixesIso20022EnvelopeWriter_AndSkipsAutoCompletingZipPartWriter()
    {
        const string Source = """
            using System.Buffers;
            using System.IO;
            using System.Text.Xml.Iso20022;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            namespace System.Text.Xml.Iso20022
            {
                public sealed class Iso20022EnvelopeWriter : System.IDisposable
                {
                    public Iso20022EnvelopeWriter(IBufferWriter<byte> destination) { }
                    public void WriteEnvelopeStart() { }
                    public void WriteEnvelopeEnd() { }
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class XmlZipXmlPartWriter : System.IDisposable, System.IAsyncDisposable
                {
                    public void StartElement(string name) { }
                    public ValueTask StartElementAsync(string name) => ValueTask.CompletedTask;
                    public void EndElement() { }
                    public ValueTask EndElementAsync() => ValueTask.CompletedTask;
                    public void Complete() { }
                    public ValueTask CompleteAsync() => ValueTask.CompletedTask;
                    public void Dispose() { }
                    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
                }
            }

            public static class Demo
            {
                public static void WriteMissingEnd(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Iso20022EnvelopeWriter(buffer);
                    writer.WriteEnvelopeStart();
                }

                public static void WriteComplete(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Iso20022EnvelopeWriter(buffer);
                    writer.WriteEnvelopeStart();
                    writer.WriteEnvelopeEnd();
                }

                public static async Task ZipPartAutoCompletesAsync(XmlZipXmlPartWriter syncWriter, XmlZipXmlPartWriter asyncWriter)
                {
                    using (syncWriter)
                    {
                        syncWriter.StartElement("Root");
                        syncWriter.EndElement();
                    }
                    await using (asyncWriter)
                    {
                        await asyncWriter.StartElementAsync("Root");
                        await asyncWriter.EndElementAsync();
                    }
                }
            }
            """;

        const string Fixed = """
            using System.Buffers;
            using System.IO;
            using System.Text.Xml.Iso20022;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            namespace System.Text.Xml.Iso20022
            {
                public sealed class Iso20022EnvelopeWriter : System.IDisposable
                {
                    public Iso20022EnvelopeWriter(IBufferWriter<byte> destination) { }
                    public void WriteEnvelopeStart() { }
                    public void WriteEnvelopeEnd() { }
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class XmlZipXmlPartWriter : System.IDisposable, System.IAsyncDisposable
                {
                    public void StartElement(string name) { }
                    public ValueTask StartElementAsync(string name) => ValueTask.CompletedTask;
                    public void EndElement() { }
                    public ValueTask EndElementAsync() => ValueTask.CompletedTask;
                    public void Complete() { }
                    public ValueTask CompleteAsync() => ValueTask.CompletedTask;
                    public void Dispose() { }
                    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
                }
            }

            public static class Demo
            {
                public static void WriteMissingEnd(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Iso20022EnvelopeWriter(buffer);
                    writer.WriteEnvelopeStart();
                    writer.WriteEnvelopeEnd();
                }

                public static void WriteComplete(ArrayBufferWriter<byte> buffer)
                {
                    using var writer = new Iso20022EnvelopeWriter(buffer);
                    writer.WriteEnvelopeStart();
                    writer.WriteEnvelopeEnd();
                }

                public static async Task ZipPartAutoCompletesAsync(XmlZipXmlPartWriter syncWriter, XmlZipXmlPartWriter asyncWriter)
                {
                    using (syncWriter)
                    {
                        syncWriter.StartElement("Root");
                        syncWriter.EndElement();
                    }
                    await using (asyncWriter)
                    {
                        await asyncWriter.StartElementAsync("Root");
                        await asyncWriter.EndElementAsync();
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<CoreLifetimeAnalyzer, CoreLifetimeCodeFixProvider>(
            Source,
            Fixed,
            [new(DiagnosticIds.MissingWriterCompletion, Line: 36, MessageContains: "WriteEnvelopeEnd()")]);
    }
}
