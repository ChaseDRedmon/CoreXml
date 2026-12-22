using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Packaging;
using System.Text.Xml.CodeFixes.Packaging;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Packaging;

public sealed class XmlPackagingZipAnalyzerTests
{
    private static readonly MetadataReference[] s_packagingRefs =
    [
        MetadataReference.CreateFromFile(typeof(System.Text.Xml.Packaging.Zip.XmlZipPackageReader).Assembly.Location),
    ];

    [Fact]
    public async Task Gating_NoPackagingZipReference_AndPlainZipArchive_ReportsNoDiagnostics()
    {
        const string source = """
            using System.IO;
            using System.IO.Compression;

            public static class PlainZip
            {
                public static void Read(Stream stream)
                {
                    using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                    using Stream? entry = archive.GetEntry("readme.txt")?.Open();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX8001_DangerousOptInsAndUnboundedLimits_ReportsWarnings()
    {
        const string source = """
            using System.Text.Xml.Packaging.Zip;

            public static class UnsafeConfig
            {
                public static OpcPackageOptions Build()
                {
                    var options = new OpcPackageOptions
                    {
                        AllowExternalRelationships = true,
                        AllowInterleavedPieceParts = true,
                        Limits = new XmlZipPackageLimits
                        {
                            AllowNestedArchives = true,
                            MaxCompressionRatio = double.PositiveInfinity,
                            MaxEntryBytes = long.MaxValue,
                            MaxTotalBytes = 0,
                            MaxEntries = int.MaxValue,
                        },
                    };
                    options.Limits.MaxCompressionRatio = double.NaN;
                    options.Limits.MaxEntryBytes = -1;
                    options.Limits.MaxTotalBytes = long.MaxValue;
                    options.Limits.MaxEntries = 0;
                    options.Limits.MaxCompressionRatio = 0;
                    return options;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8001", Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "AllowExternalRelationships"),
                new ExpectedDiagnostic("STX8001", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "AllowInterleavedPieceParts"),
                new ExpectedDiagnostic("STX8001", Line: 13, Severity: DiagnosticSeverity.Warning, MessageContains: "AllowNestedArchives"),
                new ExpectedDiagnostic("STX8001", Line: 14, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxCompressionRatio"),
                new ExpectedDiagnostic("STX8001", Line: 15, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxEntryBytes"),
                new ExpectedDiagnostic("STX8001", Line: 16, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxTotalBytes"),
                new ExpectedDiagnostic("STX8001", Line: 17, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxEntries"),
                new ExpectedDiagnostic("STX8001", Line: 20, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxCompressionRatio"),
                new ExpectedDiagnostic("STX8001", Line: 21, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxEntryBytes"),
                new ExpectedDiagnostic("STX8001", Line: 22, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxTotalBytes"),
                new ExpectedDiagnostic("STX8001", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxEntries"),
                new ExpectedDiagnostic("STX8001", Line: 24, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxCompressionRatio"),
            ],
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8001_SafeBoundedOptions_ReportsNoDiagnostics()
    {
        const string source = """
            using System.Text.Xml.Packaging.Zip;

            public static class SafeConfig
            {
                public static OpcPackageOptions Build() => new()
                {
                    AllowExternalRelationships = false,
                    AllowInterleavedPieceParts = false,
                    Limits = new XmlZipPackageLimits
                    {
                        AllowNestedArchives = false,
                        MaxCompressionRatio = 50.0,
                        MaxEntryBytes = 32L * 1024 * 1024,
                        MaxTotalBytes = 128L * 1024 * 1024,
                        MaxEntries = 5_000,
                    },
                };
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [],
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8002_WriteStoredFirstAfterOtherEntry_AndOverlappingPartWriters_ReportWarnings()
    {
        const string source = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;

            public static class BadOrdering
            {
                public static void ZipStoredFirstLate(Stream output, byte[] payload)
                {
                    using var zip = XmlZipPackageWriter.Create(output);
                    zip.AddEntry("META-INF/container.xml", payload);
                    zip.WriteStoredFirstEntry("application/epub+zip");
                    zip.Finish();
                }

                public static void DuplicateStoredFirst(Stream output)
                {
                    using var zip = XmlZipPackageWriter.Create(output);
                    zip.WriteStoredFirstEntry("application/epub+zip");
                    zip.WriteStoredFirstEntry("application/epub+zip");
                    zip.Finish();
                }

                public static void ZipStoredFirstAfterOpenStream(Stream output)
                {
                    using var zip = XmlZipPackageWriter.Create(output);
                    using (Stream s = zip.OpenEntryStream("a.xml"))
                    {
                    }
                    zip.WriteStoredFirstEntry("application/epub+zip");
                    zip.Finish();
                }

                public static void ZipStoredFirstAfterOpenWriter(Stream output)
                {
                    using var zip = XmlZipPackageWriter.Create(output);
                    using (XmlZipXmlPartWriter w = zip.OpenXmlWriter("a.xml"))
                    {
                        w.Complete();
                    }
                    zip.WriteStoredFirstEntry("application/epub+zip");
                    zip.Finish();
                }

                public static void OverlappingOpcStreams(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    using Stream first = opc.OpenPartStream("a.xml", "application/xml");
                    using Stream second = opc.OpenPartStream("b.xml", "application/xml");
                    opc.Finish();
                }

                public static void OverlappingOpcWriterAndAddPart(Stream output, byte[] payload)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    using (XmlZipXmlPartWriter w = opc.OpenPartXmlWriter("a.xml", "application/xml"))
                    {
                        opc.AddPart("b.xml", "application/xml", payload);
                    }
                    opc.Finish();
                }

                public static void OverlappingZipStreamAndWriter(Stream output)
                {
                    using var zip = XmlZipPackageWriter.Create(output);
                    using Stream first = zip.OpenEntryStream("a.xml");
                    using XmlZipXmlPartWriter second = zip.OpenXmlWriter("b.xml");
                    zip.Finish();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8002", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "WriteStoredFirstEntry"),
                new ExpectedDiagnostic("STX8002", Line: 18, Severity: DiagnosticSeverity.Warning, MessageContains: "only be called once"),
                new ExpectedDiagnostic("STX8002", Line: 28, Severity: DiagnosticSeverity.Warning, MessageContains: "WriteStoredFirstEntry"),
                new ExpectedDiagnostic("STX8002", Line: 39, Severity: DiagnosticSeverity.Warning, MessageContains: "WriteStoredFirstEntry"),
                new ExpectedDiagnostic("STX8002", Line: 47, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenPartStream"),
                new ExpectedDiagnostic("STX8002", Line: 56, Severity: DiagnosticSeverity.Warning, MessageContains: "AddPart"),
                new ExpectedDiagnostic("STX8002", Line: 65, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenXmlWriter"),
            ],
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8002_ValidOrderingAndDisposedStreams_ReportsNoDiagnostics()
    {
        const string source = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;

            public static class ValidOrdering
            {
                public static void WriteEpub(Stream output, byte[] payload, bool storedFirst)
                {
                    using var zip = XmlZipPackageWriter.Create(output);
                    if (storedFirst)
                    {
                        zip.WriteStoredFirstEntry("application/epub+zip");
                    }
                    else
                    {
                        zip.AddEntry("first.xml", payload);
                    }
                    zip.Finish();
                }

                public static void SequentialStreamsAndExplicitDispose(Stream output, byte[] payload)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    using (Stream s1 = opc.OpenPartStream("a.xml", "application/xml"))
                    {
                        s1.Write(payload);
                    }
                    Stream s2 = opc.OpenPartStream("b.xml", "application/xml");
                    s2.Write(payload);
                    s2.Dispose();
                    Stream s3 = opc.OpenPartStream("c.xml", "application/xml");
                    try
                    {
                        s3.Write(payload);
                    }
                    finally
                    {
                        s3.Dispose();
                    }
                    opc.AddPart("d.xml", "application/xml", payload);
                    opc.Finish();
                }

                public static void ReassignedWriter(Stream output1, Stream output2, byte[] payload)
                {
                    var zip = XmlZipPackageWriter.Create(output1);
                    zip.AddEntry("a.xml", payload);
                    zip.Finish();
                    zip.Dispose();

                    zip = XmlZipPackageWriter.Create(output2);
                    zip.WriteStoredFirstEntry("application/epub+zip");
                    zip.Finish();
                    zip.Dispose();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [],
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8003_MissingFinish_ReportsWarning_InsertsFinish_AndSupportsFixAll()
    {
        const string source = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;

            public static class MissingFinish
            {
                public static void WriteBoth(Stream s1, Stream s2, byte[] payload)
                {
                    using var opc = OpcPackageWriter.Create(s1);
                    opc.AddPart("a.xml", "application/xml", payload);
                    using var zip = XmlZipPackageWriter.Create(s2);
                    zip.AddEntry("b.xml", payload);
                }
            }
            """;

        const string fixedAll = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;

            public static class MissingFinish
            {
                public static void WriteBoth(Stream s1, Stream s2, byte[] payload)
                {
                    using var opc = OpcPackageWriter.Create(s1);
                    opc.AddPart("a.xml", "application/xml", payload);
                    opc.Finish();
                    using var zip = XmlZipPackageWriter.Create(s2);
                    zip.AddEntry("b.xml", payload);
                    zip.Finish();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new ExpectedDiagnostic("STX8003", Line: 8, Severity: DiagnosticSeverity.Warning, MessageContains: "opc.Finish()"),
            new ExpectedDiagnostic("STX8003", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "zip.Finish()"),
        ];

        await AnalyzerTestHarness.VerifyFixAllAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            source,
            fixedAll,
            expected,
            equivalenceKey: "STX8003_Finish",
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8003_AsyncPartWriter_ConvertsToAwaitUsing_AndInsertsCompleteAsync()
    {
        const string source = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriter
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    using var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    opc.Finish();
                }
            }
            """;

        const string fixedAwaitUsing = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriter
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    opc.Finish();
                }
            }
            """;

        const string fixedBoth = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriter
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    await part.CompleteAsync();
                    opc.Finish();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new ExpectedDiagnostic("STX8003", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "await using"),
            new ExpectedDiagnostic("STX8003", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "CompleteAsync()"),
        ];

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            source,
            fixedAwaitUsing,
            expected,
            equivalenceKey: "STX8003_AwaitUsing",
            additionalReferences: s_packagingRefs);

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            fixedAwaitUsing,
            fixedBoth,
            [new ExpectedDiagnostic("STX8003", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "CompleteAsync()")],
            equivalenceKey: "STX8003_CompleteAsync",
            additionalReferences: s_packagingRefs);

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            fixedBoth,
            [],
            additionalReferences: s_packagingRefs);

        // Using statement form converts to `await using (...)`
        const string usingStmtSource = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriterStmt
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    using (var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml"))
                    {
                        await part.StartElementAsync("root");
                        await part.EndElementAsync();
                        await part.CompleteAsync();
                    }
                    opc.Finish();
                }
            }
            """;

        const string usingStmtFixed = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriterStmt
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using (var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml"))
                    {
                        await part.StartElementAsync("root");
                        await part.EndElementAsync();
                        await part.CompleteAsync();
                    }
                    opc.Finish();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            usingStmtSource,
            usingStmtFixed,
            [new ExpectedDiagnostic("STX8003", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "await using")],
            equivalenceKey: "STX8003_AwaitUsing",
            additionalReferences: s_packagingRefs);

        // Missing using declaration entirely adds `await using`
        const string noUsingSource = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriterNoUsing
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    await part.CompleteAsync();
                    opc.Finish();
                }
            }
            """;

        const string noUsingFixed = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class AsyncWriterNoUsing
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    await part.CompleteAsync();
                    opc.Finish();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            noUsingSource,
            noUsingFixed,
            [new ExpectedDiagnostic("STX8003", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "await using")],
            equivalenceKey: "STX8003_AwaitUsing",
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8003_AsyncPartWriter_WithSyncComplete_AndCompliantCases()
    {
        const string badSource = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class SyncCompleteAfterAsync
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    part.Complete();
                    opc.Finish();
                }
            }
            """;

        const string fixedSource = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class SyncCompleteAfterAsync
            {
                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using var part = opc.OpenPartXmlWriter("word/document.xml", "application/xml");
                    await part.StartElementAsync("root");
                    await part.EndElementAsync();
                    await part.CompleteAsync();
                    opc.Finish();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            badSource,
            fixedSource,
            [new ExpectedDiagnostic("STX8003", Line: 13, Severity: DiagnosticSeverity.Warning, MessageContains: "CompleteAsync()")],
            equivalenceKey: "STX8003_ReplaceCompleteWithAsync",
            additionalReferences: s_packagingRefs);

        const string compliantSource = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class CompliantWriters
            {
                public static OpcPackageWriter CreateFactory(Stream output)
                {
                    var opc = OpcPackageWriter.Create(output);
                    return opc;
                }

                public static void WriteSync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    using (var part = opc.OpenPartXmlWriter("a.xml", "application/xml"))
                    {
                        part.StartElement("root");
                        part.EndElement();
                        part.Complete();
                    }
                    opc.Finish();
                }

                public static async Task WriteAsync(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    await using (var part = opc.OpenPartXmlWriter("a.xml", "application/xml"))
                    {
                        await part.StartElementAsync("root");
                        await part.EndElementAsync();
                        await part.CompleteAsync();
                    }
                    opc.Finish();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            compliantSource,
            [],
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8003_UsingStatementInsideLambda_AndSeparateUsingLocal_DoNotEmitUnsafeInsertFix()
    {
        const string source = """
            using System;
            using System.IO;
            using System.Text.Xml.Packaging.Zip;
            using System.Threading.Tasks;

            public static class UsingBoundaries
            {
                public static void InLambda(Stream output)
                {
                    Action write = () =>
                    {
                        using (var opc = OpcPackageWriter.Create(output))
                        {
                            opc.AddPart("a.xml", "application/xml", []);
                        }
                    };
                    write();
                }

                public static void SeparateUsing(Stream output)
                {
                    var opc = OpcPackageWriter.Create(output);
                    using (opc)
                    {
                        opc.AddPart("a.xml", "application/xml", []);
                    }
                }

                public static async Task AsyncPartInLambda(Stream output)
                {
                    using var opc = OpcPackageWriter.Create(output);
                    Func<Task> write = async () =>
                    {
                        await using (var part = opc.OpenPartXmlWriter("a.xml", "application/xml"))
                        {
                            await part.StartElementAsync("root");
                            await part.EndElementAsync();
                        }
                    };
                    await write();
                    opc.Finish();
                }
            }
            """;

        await VerifyNoCodeActionsAsync(
            source,
            [
                new ExpectedDiagnostic("STX8003", Line: 12, Severity: DiagnosticSeverity.Warning, MessageContains: "Finish()"),
                new ExpectedDiagnostic("STX8003", Line: 22, Severity: DiagnosticSeverity.Warning, MessageContains: "Finish()"),
                new ExpectedDiagnostic("STX8003", Line: 34, Severity: DiagnosticSeverity.Warning, MessageContains: "CompleteAsync()"),
            ],
            equivalenceKey: null);
    }

    [Fact]
    public async Task STX8004_StreamingSuggestions_AndSafeCodeFixes()
    {
        const string source = """
            using System.IO;
            using System.Text;
            using System.Text.Xml.Dom;
            using System.Text.Xml.Packaging.Zip;

            public static class Buffering
            {
                public static void ReadPatterns(Stream opcStream, Stream zipStream)
                {
                    using var opc = OpcPackageReader.Open(opcStream);
                    string s1 = Encoding.UTF8.GetString(opc.ReadPartBytes("word/document.xml"));
                    using var d1 = opc.ReadPartXmlDocument("word/settings.xml");
                    _ = d1.RootElement;

                    using var zip = XmlZipPackageReader.Open(zipStream);
                    byte[] raw = zip.ReadEntryBytes("content.xml");
                    string s2 = Encoding.UTF8.GetString(raw);
                    _ = s1.Length + s2.Length;
                    using var d2 = XmlDocument.Parse(Encoding.UTF8.GetString(opc.ReadPartBytes("word/a.xml")), new XmlDocumentOptions());
                    using var d3 = XmlDocument.Parse(Encoding.UTF8.GetString(opc.ReadPartBytes("word/b.xml")), default, 1024);
                    _ = d2.RowCount + d3.RowCount;
                }

                public static void WritePatterns(Stream opcStream, Stream zipStream, string xml)
                {
                    using var opc = OpcPackageWriter.Create(opcStream);
                    opc.AddPart("word/document.xml", "application/xml", Encoding.UTF8.GetBytes(xml));
                    opc.AddPart("notes.txt", "text/plain", Encoding.UTF8.GetBytes(xml));
                    opc.Finish();

                    using var zip = XmlZipPackageWriter.Create(zipStream);
                    zip.AddEntry("doc.xml", Encoding.UTF8.GetBytes(xml));
                    zip.AddEntry("notes.txt", Encoding.UTF8.GetBytes(xml));
                    zip.Finish();
                }

                public static XmlDocument ReturnedDomIsAllowed(Stream opcStream)
                {
                    using var opc = OpcPackageReader.Open(opcStream);
                    return opc.ReadPartXmlDocument("word/document.xml");
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8004", Line: 11, Severity: DiagnosticSeverity.Info, MessageContains: "OpenPartXmlReader"),
                new ExpectedDiagnostic("STX8004", Line: 12, Severity: DiagnosticSeverity.Info, MessageContains: "OpenPartXmlReader"),
                new ExpectedDiagnostic("STX8004", Line: 17, Severity: DiagnosticSeverity.Info, MessageContains: "OpenXmlReader"),
                new ExpectedDiagnostic("STX8004", Line: 19, Severity: DiagnosticSeverity.Info, MessageContains: "ReadPartXmlDocument"),
                new ExpectedDiagnostic("STX8004", Line: 20, Severity: DiagnosticSeverity.Info, MessageContains: "ReadPartXmlDocument"),
                new ExpectedDiagnostic("STX8004", Line: 27, Severity: DiagnosticSeverity.Info, MessageContains: "OpenPartXmlWriter"),
                new ExpectedDiagnostic("STX8004", Line: 32, Severity: DiagnosticSeverity.Info, MessageContains: "OpenXmlWriter"),
            ],
            additionalReferences: s_packagingRefs);

        const string readDocNoFixSource = """
            using System.IO;
            using System.Text.Xml.Packaging.Zip;

            public static class ReadDocNoAutoFix
            {
                public static void Read(Stream opcStream, Stream zipStream)
                {
                    using var opc = OpcPackageReader.Open(opcStream);
                    using var doc = opc.ReadPartXmlDocument("word/settings.xml");
                    _ = doc;
                    using var zip = XmlZipPackageReader.Open(zipStream);
                    using var zdoc = zip.ReadXmlDocument("content.xml");
                    _ = zdoc;
                }
            }
            """;

        await VerifyNoCodeActionsAsync(
            readDocNoFixSource,
            [
                new ExpectedDiagnostic("STX8004", Line: 9, Severity: DiagnosticSeverity.Info, MessageContains: "OpenPartXmlReader"),
                new ExpectedDiagnostic("STX8004", Line: 12, Severity: DiagnosticSeverity.Info, MessageContains: "OpenXmlReader"),
            ],
            equivalenceKey: "STX8004_UseStreamingReader");

        const string fixDomParseSource = """
            using System.IO;
            using System.Text;
            using System.Text.Xml;
            using System.Text.Xml.Dom;
            using System.Text.Xml.Packaging.Zip;

            public static class FixDomParse
            {
                public static void Read(Stream opcStream, Stream zipStream)
                {
                    using var opc = OpcPackageReader.Open(opcStream);
                    using XmlDocument doc = XmlDocument.Parse(Encoding.UTF8.GetString(opc.ReadPartBytes("word/styles.xml")));
                    _ = doc.RootElement;
                    using var zip = XmlZipPackageReader.Open(zipStream);
                    using XmlDocument zdoc = XmlDocument.Parse(Encoding.UTF8.GetString(zip.ReadEntryBytes("content.xml")), new Utf8XmlReaderOptions());
                    _ = zdoc.RootElement;
                }
            }
            """;

        const string fixDomParseExpected = """
            using System.IO;
            using System.Text;
            using System.Text.Xml;
            using System.Text.Xml.Dom;
            using System.Text.Xml.Packaging.Zip;

            public static class FixDomParse
            {
                public static void Read(Stream opcStream, Stream zipStream)
                {
                    using var opc = OpcPackageReader.Open(opcStream);
                    using XmlDocument doc = opc.ReadPartXmlDocument("word/styles.xml");
                    _ = doc.RootElement;
                    using var zip = XmlZipPackageReader.Open(zipStream);
                    using XmlDocument zdoc = zip.ReadXmlDocument("content.xml", new Utf8XmlReaderOptions());
                    _ = zdoc.RootElement;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<XmlPackagingZipAnalyzer, XmlPackagingZipCodeFixProvider>(
            fixDomParseSource,
            fixDomParseExpected,
            [
                new ExpectedDiagnostic("STX8004", Line: 12, Severity: DiagnosticSeverity.Info, MessageContains: "ReadPartXmlDocument"),
                new ExpectedDiagnostic("STX8004", Line: 15, Severity: DiagnosticSeverity.Info, MessageContains: "ReadXmlDocument"),
            ],
            equivalenceKey: "STX8004_UseReadPartXmlDocument",
            additionalReferences: s_packagingRefs);
    }

    [Fact]
    public async Task STX8005_BclPackageAndZipArchiveWithXml_ReportsMigrationInfo()
    {
        const string source = """
            using System;
            using System.IO;
            using System.IO.Compression;
            using System.IO.Packaging;
            using System.Xml;
            using System.Xml.Linq;

            namespace System.IO.Packaging
            {
                public sealed class Package : IDisposable
                {
                    public static Package Open(Stream stream) => new();
                    public void Dispose() { }
                }
            }

            public static class LegacyContainers
            {
                public static void ReadOpc(Stream stream)
                {
                    using var pkg = Package.Open(stream);
                }

                public static void ReadZipXmlReader(Stream stream)
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    using Stream entry = zip.GetEntry("content.xml")!.Open();
                    using var reader = XmlReader.Create(entry);
                }

                public static void WriteZipXmlWriter(Stream stream)
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                    using Stream entry = zip.CreateEntry("content.xml").Open();
                    using var writer = XmlWriter.Create(entry);
                }

                public static void ReadZipXDocument(Stream stream)
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    using Stream entry = zip.GetEntry("content.xml")!.Open();
                    _ = XDocument.Load(entry);
                }

                public static void BinaryZipOnly(Stream stream)
                {
                    using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                    _ = zip.Entries.Count;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlPackagingZipAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX8005", Line: 21, Severity: DiagnosticSeverity.Info, MessageContains: "OpcPackageReader"),
                new ExpectedDiagnostic("STX8005", Line: 26, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZipPackageReader"),
                new ExpectedDiagnostic("STX8005", Line: 33, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZipPackageReader"),
                new ExpectedDiagnostic("STX8005", Line: 40, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZipPackageReader"),
            ],
            includeSystemTextXml: false);
    }

    private static async Task VerifyNoCodeActionsAsync(
        string source,
        ExpectedDiagnostic[] expected,
        string? equivalenceKey)
    {
        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable);
        Solution solution = workspace.CurrentSolution
            .AddProject(projectId, "AnalyzerTestProject", "AnalyzerTestAssembly", LanguageNames.CSharp)
            .WithProjectParseOptions(projectId, parseOptions)
            .WithProjectCompilationOptions(projectId, compilationOptions)
            .AddMetadataReferences(projectId, AnalyzerTestHarness.GetReferences(includeSystemTextXml: true, s_packagingRefs));
        var docId = DocumentId.CreateNewId(projectId);
        solution = solution.AddDocument(docId, "Test0.cs", SourceText.From(source));
        Document document = solution.GetDocument(docId)!;

        Compilation compilation = (await document.Project.GetCompilationAsync().ConfigureAwait(false))!;
        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        ImmutableArray<Diagnostic> diagnostics = await compilation
            .WithAnalyzers([new XmlPackagingZipAnalyzer()])
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);
        diagnostics = [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start).ThenBy(static d => d.Id, StringComparer.Ordinal)];
        Assert.Equal(expected.Length, diagnostics.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Id, diagnostics[i].Id);
            if (expected[i].Line.HasValue)
            {
                Assert.Equal(expected[i].Line!.Value, diagnostics[i].Location.GetLineSpan().StartLinePosition.Line + 1);
            }

            if (expected[i].MessageContains is not null)
            {
                Assert.Contains(expected[i].MessageContains!, diagnostics[i].GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }
        }

        var provider = new XmlPackagingZipCodeFixProvider();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            var actions = new List<CodeAction>();
            var ctx = new CodeFixContext(document, diagnostic, (a, _) => actions.Add(a), CancellationToken.None);
            await provider.RegisterCodeFixesAsync(ctx).ConfigureAwait(false);
            if (equivalenceKey is null)
            {
                Assert.Empty(actions);
            }
            else
            {
                Assert.DoesNotContain(actions, a => string.Equals(a.EquivalenceKey, equivalenceKey, StringComparison.Ordinal));
            }
        }
    }
}
