#if NET11_0_OR_GREATER
using System.Text.Xml.Analyzers.Compression;
using System.Text.Xml.CodeFixes.Compression;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Compression;

public sealed class XmlCompressionAnalyzerTests
{
    private static readonly MetadataReference[] s_compRefs = [AnalyzerTestHarness.CompressionXmlReference];

    [Fact]
    public async Task STX4060_UnboundedZstandardPipeReader_AddsFiniteMaxDecompressedBytes()
    {
        const string source = """
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;

            public static class Demo
            {
                public static void Read(PipeReader source)
                {
                    using var reader = new ZstandardPipeReader(source);
                }
            }
            """;

        const string expected = """
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;

            public static class Demo
            {
                public static void Read(PipeReader source)
                {
                    using var reader = new ZstandardPipeReader(source, maxDecompressedBytes: 64L * 1024 * 1024);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCompressionAnalyzer, XmlCompressionCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4060", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_compRefs);
    }

    [Fact]
    public async Task STX4061_SyncUsingOnZstandardPipeWriterInAsyncMethod_UpgradesToAwaitUsing()
    {
        const string source = """
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task WriteAsync(PipeWriter dest, Order order)
                {
                    using var writer = new ZstandardPipeWriter(dest);
                    await writer.SerializeAsync(order);
                }
            }
            """;

        const string expected = """
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task WriteAsync(PipeWriter dest, Order order)
                {
                    await using var writer = new ZstandardPipeWriter(dest);
                    await writer.SerializeAsync(order);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCompressionAnalyzer, XmlCompressionCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4061", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_compRefs);
    }

    [Fact]
    public async Task STX4062_DirectSerializeAsyncWithoutCompleteAsync_InsertsCompleteAsync()
    {
        const string source = """
            using System.IO.Pipelines;
            using System.Text.Xml;
            using System.Text.Xml.Compression;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task WriteAsync(PipeWriter dest, Order order)
                {
                    await using var writer = new ZstandardPipeWriter(dest);
                    await XmlSerializer.SerializeAsync(writer, order);
                }
            }
            """;

        const string expected = """
            using System.IO.Pipelines;
            using System.Text.Xml;
            using System.Text.Xml.Compression;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task WriteAsync(PipeWriter dest, Order order)
                {
                    await using var writer = new ZstandardPipeWriter(dest);
                    await XmlSerializer.SerializeAsync(writer, order);
                    await writer.CompleteAsync();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCompressionAnalyzer, XmlCompressionCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4062", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_compRefs);
    }

    [Fact]
    public async Task STX4063_ZstandardPipeWriterSerializeAsync_SwitchesToContextOverload()
    {
        const string source = """
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static async Task WriteAsync(PipeWriter dest, Order order)
                {
                    await using var writer = new ZstandardPipeWriter(dest);
                    await writer.SerializeAsync(order);
                }
            }
            """;

        const string expected = """
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;
            using System.Threading.Tasks;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static async Task WriteAsync(PipeWriter dest, Order order)
                {
                    await using var writer = new ZstandardPipeWriter(dest);
                    await writer.SerializeAsync(order, AppXmlContext.Default);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCompressionAnalyzer, XmlCompressionCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX4063", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_compRefs,
            globalOptions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["build_property.PublishAot"] = "true" });
    }

    [Fact]
    public async Task STX4064_STX4065_STX4066_DirectoryStoreAndRequestPathChecks_ReportWarnings()
    {
        const string source = """
            using Microsoft.AspNetCore.Http;
            using System;
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;
            using System.Threading.Tasks;

            public static class Endpoints
            {
                public static async Task HandleAsync(HttpContext ctx, PipeWriter output, byte[] samples, int[] sizes)
                {
                    var dict = ZstdXmlDictionary.Train("v1", samples, sizes);
                    using var builder = new ZstdXmlDirectoryBuilder<int>("<r>"u8, "</r>"u8, dict);
                    using var store = builder.Build(1);
                    await store.TryWriteHttpAsync(output, "zstd", null, allowDictionary: true, static (_, _) => { }).ConfigureAwait(false);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCompressionAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX4066", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("STX4064", Severity: DiagnosticSeverity.Warning),
                new ExpectedDiagnostic("STX4065", Severity: DiagnosticSeverity.Warning, MessageContains: "ZstdXmlDictionary.Train"),
            ],
            additionalReferences: s_compRefs);
    }

    [Fact]
    public async Task STX4060_MaxWindowLog2Bounds_ReportsWithoutPipeReaderCodeFix()
    {
        const string source = """
            using System.IO.Compression;
            using System.IO.Pipelines;
            using System.Text.Xml.Compression;

            public static class Demo
            {
                public static void Read(PipeReader source)
                {
                    var tooBig = new ZstandardDecompressionOptions { MaxWindowLog2 = 28 };
                    var opts = new ZstandardDecompressionOptions();
                    opts.MaxWindowLog2 = 30;
                    var safe = new ZstandardDecompressionOptions { MaxWindowLog2 = 20 };
                    using var unboundedInline = new ZstandardPipeReader(source, new ZstandardDecompressionOptions(), maxDecompressedBytes: 1024);
                    using var safeReader = new ZstandardPipeReader(source, safe, maxDecompressedBytes: 1024);
                    _ = tooBig;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCompressionAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX4060", Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxWindowLog2"),
                new ExpectedDiagnostic("STX4060", Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxWindowLog2"),
                new ExpectedDiagnostic("STX4060", Line: 13, Severity: DiagnosticSeverity.Warning, MessageContains: "MaxWindowLog2"),
            ],
            additionalReferences: s_compRefs);

        // Ensure the PipeReader maxDecompressedBytes code fix is NOT offered on ZstandardDecompressionOptions
        var diagnostics = await AnalyzerTestHarness.GetAnalyzerDiagnosticsAsync<XmlCompressionAnalyzer>(
            source,
            additionalReferences: s_compRefs);
        Assert.All(diagnostics, d =>
        {
            Assert.True(d.Properties.TryGetValue(XmlCompressionAnalyzer.TargetKindProperty, out string? kind));
            Assert.Equal(XmlCompressionAnalyzer.TargetKindMaxWindowLog2, kind);
        });
    }
}
#endif
