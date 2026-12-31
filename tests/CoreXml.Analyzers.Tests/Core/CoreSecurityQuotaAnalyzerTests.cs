using CoreXml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.Core;

public sealed class CoreSecurityQuotaAnalyzerTests
{
    [Test]
    public async Task CXML1013_DetectsExcessiveSerializerOptionsQuotas_AndAllowsBoundedOrOutOfRangeForCxml1001()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static void Configure(int dynamicDepth)
                {
                    var bad = new XmlSerializerOptions
                    {
                        MaxDepth = 512,
                        MaxCharactersFromEntities = long.MaxValue,
                        MaxCharactersInDocument = 512L * 1024 * 1024,
                    };

                    var standalone = new XmlSerializerOptions();
                    standalone.MaxDepth = 1024;
                    standalone.MaxCharactersFromEntities = 128L * 1024 * 1024;
                    standalone.MaxCharactersInDocument = long.MaxValue;

                    // Safe / at ceiling / dynamic
                    var safe = new XmlSerializerOptions
                    {
                        MaxDepth = 256,
                        MaxCharactersFromEntities = 64L * 1024 * 1024,
                        MaxCharactersInDocument = 256L * 1024 * 1024,
                    };

                    // Copy constructor + initializer
                    var copiedBad = new XmlSerializerOptions(safe) { MaxDepth = 512 };

                    // Handled by CXML1001 (> 1024) — must not double-report under CXML1013
                    var outOfRange = new XmlSerializerOptions { MaxDepth = 2048 };

                    var dyn = new XmlSerializerOptions { MaxDepth = dynamicDepth };
                    _ = (bad, standalone, copiedBad, outOfRange, safe, dyn);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlSerializerOptions.MaxDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "long.MaxValue"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlSerializerOptions.MaxCharactersInDocument"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 15, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlSerializerOptions.MaxDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 16, Severity: DiagnosticSeverity.Warning, MessageContains: "characters"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 17, Severity: DiagnosticSeverity.Warning, MessageContains: "long.MaxValue"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 28, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlSerializerOptions.MaxDepth"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1013_DetectsExcessiveSourceGenOptionsQuotas_AndAllowsSafeOrOutOfRangeForCxmlg005()
    {
        const string Source = """
            using System;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;

            [XmlSourceGenerationOptions(
                MaxDepth = 512,
                MaxCharactersFromEntities = long.MaxValue,
                MaxCharactersInDocument = 512L * 1024 * 1024)]
            public sealed partial class UnsafeContext : XmlSerializerContext
            {
                public override XmlTypeInfo? GetTypeInfo(Type type) => null;
            }

            [XmlSourceGenerationOptions(
                MaxDepth = 256,
                MaxCharactersFromEntities = 64L * 1024 * 1024,
                MaxCharactersInDocument = 256L * 1024 * 1024)]
            public sealed partial class SafeContext : XmlSerializerContext
            {
                public override XmlTypeInfo? GetTypeInfo(Type type) => null;
            }

            // MaxDepth > 1024 is diagnosed by CXMLG005; do not double-report under CXML1013
            [XmlSourceGenerationOptions(MaxDepth = 2048)]
            public sealed partial class InvalidDepthContext : XmlSerializerContext
            {
                public override XmlTypeInfo? GetTypeInfo(Type type) => null;
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 6, MessageContains: "XmlSourceGenerationOptionsAttribute.MaxDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 7, MessageContains: "long.MaxValue"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 8, MessageContains: "XmlSourceGenerationOptionsAttribute.MaxCharactersInDocument"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1013_DetectsExcessiveReaderAndWriterOptions_IncludingWithExpressions()
    {
        const string Source = """
            using CoreXml;

            public static class Demo
            {
                public static void Configure()
                {
                    var badReader = new Utf8XmlReaderOptions
                    {
                        MaxDepth = int.MaxValue,
                        MaxNameLength = 100_000,
                        MaxAttributes = 10_000,
                        MaxNamespaceDeclarations = 2_000,
                    };

                    var badWith = badReader with { MaxDepth = 512 };

                    var safeReader = new Utf8XmlReaderOptions
                    {
                        MaxDepth = 256,
                        MaxNameLength = 65_536,
                        MaxAttributes = 4_096,
                        MaxNamespaceDeclarations = 1_024,
                    };
                    var safeNullNs = new Utf8XmlReaderOptions { MaxNamespaceDeclarations = null };
                    // Explicit narrowing lifted conversions must not unwrap to pre-truncation long constants
                    var narrowLifted1 = new Utf8XmlReaderOptions { MaxNamespaceDeclarations = unchecked((int?)0x1_0000_0010L) };
                    var narrowLifted2 = new Utf8XmlReaderOptions { MaxNamespaceDeclarations = unchecked((int?)long.MaxValue) };

                    var badWriter = new XmlWriterOptions
                    {
                        MaxDepth = 512,
                        MaxNameLength = 100_000,
                        MaxAttributes = 5_000,
                        MaxNamespaceDeclarations = 2_000,
                        MaxDocumentBytes = long.MaxValue,
                    };

                    var safeWriter = new XmlWriterOptions
                    {
                        MaxDepth = 64,
                        MaxDocumentBytes = 512L * 1024 * 1024,
                    };
                    var badWriterWith = safeWriter with { MaxDepth = 512, MaxDocumentBytes = long.MaxValue };

                    _ = (badWith, safeReader, safeNullNs, narrowLifted1, narrowLifted2, badWriter, badWriterWith);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 9, MessageContains: "int.MaxValue"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 10, MessageContains: "Utf8XmlReaderOptions.MaxNameLength"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 11, MessageContains: "Utf8XmlReaderOptions.MaxAttributes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 12, MessageContains: "Utf8XmlReaderOptions.MaxNamespaceDeclarations"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 15, MessageContains: "Utf8XmlReaderOptions.MaxDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 31, MessageContains: "XmlWriterOptions.MaxDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 32, MessageContains: "XmlWriterOptions.MaxNameLength"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 33, MessageContains: "XmlWriterOptions.MaxAttributes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 34, MessageContains: "XmlWriterOptions.MaxNamespaceDeclarations"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 35, MessageContains: "long.MaxValue"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 43, MessageContains: "XmlWriterOptions.MaxDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 43, MessageContains: "long.MaxValue"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1013_DetectsExcessiveDomDtdIncludeAndMtomLimits()
    {
        const string Source = """
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml;
            using CoreXml.Dom;
            using CoreXml.Mtom;
            using CoreXml.XInclude;

            public static class Demo
            {
                public static async Task RunAsync(string xml, Stream stream)
                {
                    var badDocOpts = new XmlDocumentOptions { MaxDocumentBytes = int.MaxValue };
                    using XmlDocument badDoc = XmlDocument.Parse(xml, maxDocumentBytes: int.MaxValue);
                    using XmlDocument badDocAsync = await XmlDocument.ParseAsync(stream, maxDocumentBytes: 300 * 1024 * 1024);
                    _ = badDoc.RootElement.ToElementNode(maxDepth: 512, maxCharacters: long.MaxValue);

                    var badDtdLimits = new XmlExternalDtdLimits
                    {
                        MaxExternalResources = 500,
                        MaxExternalBytesPerResource = long.MaxValue,
                        MaxTotalExternalBytes = 128L * 1024 * 1024,
                        MaxConditionalSectionDepth = 512,
                    };

                    var badInclude = new XmlIncludeOptions
                    {
                        MaxElementDepth = 512,
                        MaxIncludedDocuments = 1_000,
                        MaxResourceBytes = 128L * 1024 * 1024,
                        MaxTotalInputBytes = long.MaxValue,
                        MaxOutputBytes = long.MaxValue,
                    };

                    var badXop = new XmlXopLimits
                    {
                        MaxParts = 10_000,
                        MaxHeaderBytes = 2 * 1024 * 1024,
                        MaxRootXmlBytes = int.MaxValue,
                        MaxInMemoryPartBytes = 128 * 1024 * 1024,
                        MaxPartBytes = long.MaxValue,
                        MaxTotalAttachmentBytes = long.MaxValue,
                        MaxTotalResolvedBytes = long.MaxValue,
                    };

                    var badMultipart = new XmlMultipartReaderOptions
                    {
                        MaxParts = int.MaxValue,
                        MaxHeaderBytes = 2 * 1024 * 1024,
                        MaxHeadersPerPart = 2_048,
                        MaxPreambleBytes = 8 * 1024 * 1024,
                        MaxPartBodyBytes = long.MaxValue,
                    };

                    // Compliant defaults and bounded finite large attachment limits
                    using XmlDocument safeDoc = XmlDocument.Parse(xml);
                    _ = safeDoc.RootElement.ToElementNode();
                    var safeXop = new XmlXopLimits { MaxPartBytes = 1024L * 1024 * 1024, MaxTotalAttachmentBytes = 2L * 1024 * 1024 * 1024 };
                    var safeMultipart = new XmlMultipartReaderOptions { MaxPartBodyBytes = 1024L * 1024 * 1024 };
                    _ = (badDocOpts, badDocAsync, badDtdLimits, badInclude, badXop, badMultipart, safeXop, safeMultipart);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 12, MessageContains: "XmlDocumentOptions.MaxDocumentBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 13, MessageContains: "XmlDocument.Parse(maxDocumentBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 14, MessageContains: "XmlDocument.ParseAsync(maxDocumentBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 15, MessageContains: "XmlElementView.ToElementNode(maxDepth)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 15, MessageContains: "XmlElementView.ToElementNode(maxCharacters)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 19, MessageContains: "XmlExternalDtdLimits.MaxExternalResources"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 20, MessageContains: "XmlExternalDtdLimits.MaxExternalBytesPerResource"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 21, MessageContains: "XmlExternalDtdLimits.MaxTotalExternalBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 22, MessageContains: "XmlExternalDtdLimits.MaxConditionalSectionDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 27, MessageContains: "XmlIncludeOptions.MaxElementDepth"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 28, MessageContains: "XmlIncludeOptions.MaxIncludedDocuments"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 29, MessageContains: "XmlIncludeOptions.MaxResourceBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 30, MessageContains: "XmlIncludeOptions.MaxTotalInputBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 31, MessageContains: "XmlIncludeOptions.MaxOutputBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 36, MessageContains: "XmlXopLimits.MaxParts"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 37, MessageContains: "XmlXopLimits.MaxHeaderBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 38, MessageContains: "XmlXopLimits.MaxRootXmlBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 39, MessageContains: "XmlXopLimits.MaxInMemoryPartBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 40, MessageContains: "XmlXopLimits.MaxPartBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 41, MessageContains: "XmlXopLimits.MaxTotalAttachmentBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 42, MessageContains: "XmlXopLimits.MaxTotalResolvedBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 47, MessageContains: "XmlMultipartReaderOptions.MaxParts"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 48, MessageContains: "XmlMultipartReaderOptions.MaxHeaderBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 49, MessageContains: "XmlMultipartReaderOptions.MaxHeadersPerPart"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 50, MessageContains: "XmlMultipartReaderOptions.MaxPreambleBytes"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 51, MessageContains: "XmlMultipartReaderOptions.MaxPartBodyBytes"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1013_DetectsExplicitUnboundedConstructorAndResetArguments_AndIgnoresOmittedDefaults()
    {
        const string Source = """
            using System.Buffers;
            using System.IO;
            using CoreXml;

            public static class Demo
            {
                public static void Construct(Stream stream, IBufferWriter<byte> sink)
                {
                    using var badBuf = new Utf8XmlStreamBuffer(stream, maxBufferBytes: int.MaxValue);
                    using var badPooled = new XmlPooledBufferWriter(256, true, int.MaxValue);
                    using var badStreamWriterBuf = new XmlStreamBufferWriter(stream, maxBytes: long.MaxValue);
                    using var badStartTag = new Utf8XmlStartTag(maxBytes: int.MaxValue);
                    using var badBase64 = new Utf8XmlBase64Decoder(maxDecodedBytes: long.MaxValue);
                    badBase64.Reset(long.MaxValue);
                    var badNs = new Utf8XmlNamespaceResolver(int.MaxValue);
                    var badBase = new XmlBaseScope(maxDepth: 512);
                    using var badWriter = new Utf8XmlWriter(sink, maxDepth: 512, maxNameLength: 100_000, maxAttributes: 5_000, maxDocumentBytes: long.MaxValue);
                    using var badStreamXmlWriter = new Utf8XmlStreamWriter(stream, maxDepth: 512, maxNameLength: 1024, maxAttributes: 256, maxDocumentBytes: long.MaxValue, stagingBudget: 4096);

                    // Omitted defaults and bounded values must not warn
                    using var okBuf = new Utf8XmlStreamBuffer(stream);
                    using var okPooled = new XmlPooledBufferWriter(256, true, 1024 * 1024);
                    using var okStreamWriterBuf = new XmlStreamBufferWriter(stream);
                    using var okStartTag = new Utf8XmlStartTag();
                    using var okBase64 = new Utf8XmlBase64Decoder();
                    okBase64.Reset();
                    okBase64.Reset(null);
                    okBase64.Reset(1024 * 1024);
                    var okNs = new Utf8XmlNamespaceResolver();
                    var okBase = new XmlBaseScope();
                    _ = (badNs, badBase, okNs, okBase);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 9, MessageContains: "Utf8XmlStreamBuffer(maxBufferBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 10, MessageContains: "XmlPooledBufferWriter(maxBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 11, MessageContains: "XmlStreamBufferWriter(maxBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 12, MessageContains: "Utf8XmlStartTag(maxBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 13, MessageContains: "Utf8XmlBase64Decoder(maxDecodedBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 14, MessageContains: "Utf8XmlBase64Decoder.Reset(maxDecodedBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 15, MessageContains: "Utf8XmlNamespaceResolver(maxBindings)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 16, MessageContains: "XmlBaseScope(maxDepth)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 17, MessageContains: "Utf8XmlWriter(maxDepth)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 17, MessageContains: "Utf8XmlWriter(maxNameLength)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 17, MessageContains: "Utf8XmlWriter(maxAttributes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 17, MessageContains: "Utf8XmlWriter(maxDocumentBytes)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 18, MessageContains: "Utf8XmlStreamWriter(maxDepth)"),
            new(DiagnosticIds.ExcessiveCoreResourceQuota, Line: 18, MessageContains: "Utf8XmlStreamWriter(maxDocumentBytes)"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1014_DetectsDisabledBufferZeroingOptOuts_AndAllowsDefaultsTrueOrRuntimeValues()
    {
        const string Source = """
            using System.IO;
            using CoreXml;
            using CoreXml.Mtom;

            public readonly struct BoolWrapper
            {
                public static implicit operator bool(BoolWrapper _) => true;
            }

            public static class Demo
            {
                private const bool ZeroDisabled = false;

                public static void Construct(Stream stream, bool zeroFlag, BoolWrapper wrapper)
                {
                    using var badStreamBuf = new Utf8XmlStreamBuffer(stream, zeroBuffersOnDispose: false);
                    using var badPooled = new XmlPooledBufferWriter(256, false);
                    using var badStreamWriter = new XmlStreamBufferWriter(stream, zeroBuffersOnDispose: default);
                    using var badStartTag = new Utf8XmlStartTag(zeroBuffersOnDispose: !true);
                    using var badBase64 = new Utf8XmlBase64Decoder(zeroBuffersOnDispose: new bool());
                    var badMpInit = new XmlMultipartReaderOptions { ZeroBuffersOnDispose = ZeroDisabled };
                    var badMpAssign = new XmlMultipartReaderOptions();
                    badMpAssign.ZeroBuffersOnDispose = default(bool);

                    // Compliant: omitted defaults (true in 0.2.0), explicit true, runtime bool, user-defined conversion
                    using var okStreamBuf = new Utf8XmlStreamBuffer(stream);
                    using var okPooled = new XmlPooledBufferWriter(256);
                    using var okPooledTrue = new XmlPooledBufferWriter(256, true);
                    using var okPooledDyn = new XmlPooledBufferWriter(256, zeroFlag);
                    using var okPooledWrap = new XmlPooledBufferWriter(256, wrapper);
                    using var okStreamWriter = new XmlStreamBufferWriter(stream);
                    using var okStartTag = new Utf8XmlStartTag();
                    using var okBase64 = new Utf8XmlBase64Decoder();
                    var okMpDefault = new XmlMultipartReaderOptions();
                    var okMpTrue = new XmlMultipartReaderOptions { ZeroBuffersOnDispose = true };
                    var okMpDyn = new XmlMultipartReaderOptions { ZeroBuffersOnDispose = zeroFlag };
                    _ = (badMpInit, okMpDefault, okMpTrue, okMpDyn);
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 16, Severity: DiagnosticSeverity.Warning, MessageContains: "Utf8XmlStreamBuffer"),
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 17, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlPooledBufferWriter"),
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 18, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlStreamBufferWriter"),
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 19, Severity: DiagnosticSeverity.Warning, MessageContains: "Utf8XmlStartTag"),
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 20, Severity: DiagnosticSeverity.Warning, MessageContains: "Utf8XmlBase64Decoder"),
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 21, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlMultipartReaderOptions"),
            new(DiagnosticIds.DisabledBufferZeroingOptOut, Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "XmlMultipartReaderOptions"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CXML1015_DetectsUnzeroedCallerOwnedBuffersPipesAndMaterializations_AndAllowsZeroingAlternatives()
    {
        const string Source = """
            using System;
            using System.Buffers;
            using System.IO;
            using System.IO.Pipelines;
            using System.Runtime.InteropServices;
            using System.Security.Cryptography;
            using System.Threading.Tasks;
            using CoreXml;
            using CoreXml.Dom;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task BadUsagesAsync(Order order, Stream rawStream, byte[] unrelated)
                {
                    using var ms = new MemoryStream();
                    XmlSerializer.Serialize(ms, order);

                    var abw = new ArrayBufferWriter<byte>();
                    using var writer = new Utf8XmlWriter(abw);

                    using var sw = new Utf8XmlStreamWriter(new MemoryStream());

                    var defaultPipe = new Pipe();
                    await XmlSerializer.SerializeAsync(defaultPipe.Writer, order);
                    using var dom = await XmlDocument.ParseAsync(defaultPipe.Reader);

                    var sharedPoolPipe = new Pipe(new PipeOptions(pool: MemoryPool<byte>.Shared));
                    _ = await XmlSerializer.DeserializeAsync<Order>(sharedPoolPipe.Reader);

                    PipeReader defaultReader = PipeReader.Create(rawStream);
                    _ = await XmlSerializer.DeserializeAsync<Order>(defaultReader);

                    PipeWriter defaultWriter = PipeWriter.Create(rawStream, new StreamPipeWriterOptions(leaveOpen: true));
                    await XmlSerializer.SerializeAsync(defaultWriter, order);

                    using var pooled = new XmlPooledBufferWriter();
                    await pooled.WriteToAsync(new MemoryStream());
                    byte[] materialized = pooled.ToArray();
                    // Wrong-local wipe using materialized.Length must NOT silence CXML1015
                    CryptographicOperations.ZeroMemory(unrelated.AsSpan(0, materialized.Length));

                    ReadOnlyMemory<byte> memCopy = pooled.WrittenMemory;
                    // Lambda calling ZeroMemory on captured outer local must NOT silence CXML1015
                    Action neverCalled = () => CryptographicOperations.ZeroMemory(materialized);
                    _ = (dom, memCopy, neverCalled);
                }

                public static async Task GoodUsagesAsync(Order order, Stream rawStream, ReadOnlySequence<byte> seq)
                {
                    // 1. XmlPooledBufferWriter + LeaseWrittenMemory / WriteToAsync(non-MemoryStream)
                    using var pooled = new XmlPooledBufferWriter();
                    XmlSerializer.Serialize(pooled, order);
                    using (var lease = pooled.LeaseWrittenMemory())
                    {
                        _ = lease.Memory.Length;
                    }
                    await pooled.WriteToAsync(rawStream);

                    // 2. Pipe / PipeReader / PipeWriter with XmlZeroingMemoryPool.Shared & PipeReader.Create(ReadOnlySequence<byte>)
                    var zeroPipe = new Pipe(new PipeOptions(pool: XmlZeroingMemoryPool.Shared));
                    await XmlSerializer.SerializeAsync(zeroPipe.Writer, order);
                    _ = await XmlSerializer.DeserializeAsync<Order>(zeroPipe.Reader);

                    PipeReader zeroReader = PipeReader.Create(rawStream, new StreamPipeReaderOptions(pool: XmlZeroingMemoryPool.Shared));
                    _ = await XmlSerializer.DeserializeAsync<Order>(zeroReader);

                    PipeWriter zeroWriter = PipeWriter.Create(rawStream, new StreamPipeWriterOptions(pool: XmlZeroingMemoryPool.Shared));
                    await XmlSerializer.SerializeAsync(zeroWriter, order);

                    PipeReader seqReader = PipeReader.Create(seq);
                    _ = await XmlSerializer.DeserializeAsync<Order>(seqReader);

                    // 3. Caller explicitly zeroes MemoryStream (via GetBuffer or TryGetBuffer) / materialized byte[] / WrittenMemory
                    using var wipedMs = new MemoryStream();
                    XmlSerializer.Serialize(wipedMs, order);
                    CryptographicOperations.ZeroMemory(wipedMs.GetBuffer());

                    using var tryBufMs = new MemoryStream();
                    XmlSerializer.Serialize(tryBufMs, order);
                    if (tryBufMs.TryGetBuffer(out ArraySegment<byte> seg))
                    {
                        CryptographicOperations.ZeroMemory(seg);
                    }

                    byte[] wipedCopy = pooled.ToArray();
                    try
                    {
                        _ = wipedCopy.Length;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(wipedCopy);
                    }

                    ReadOnlyMemory<byte> wipedMem = pooled.WrittenMemory;
                    if (MemoryMarshal.TryGetArray(wipedMem, out ArraySegment<byte> memSeg))
                    {
                        CryptographicOperations.ZeroMemory(memSeg);
                    }

                    // 4. Compliant lambda & local function wiping their own locals must NOT false-positive
                    Action innerLambda = () =>
                    {
                        byte[] innerCopy = pooled.ToArray();
                        try
                        {
                            _ = innerCopy.Length;
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(innerCopy);
                        }
                    };
                    void InnerLocal()
                    {
                        using var innerMs = new MemoryStream();
                        XmlSerializer.Serialize(innerMs, order);
                        if (innerMs.TryGetBuffer(out var innerSeg))
                        {
                            CryptographicOperations.ZeroMemory(innerSeg);
                        }
                    }
                    innerLambda();
                    InnerLocal();
                }
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 18, Severity: DiagnosticSeverity.Info, MessageContains: "MemoryStream"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 21, Severity: DiagnosticSeverity.Info, MessageContains: "ArrayBufferWriter<byte>"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 23, Severity: DiagnosticSeverity.Info, MessageContains: "MemoryStream"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 26, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZeroingMemoryPool.Shared"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 27, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZeroingMemoryPool.Shared"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 30, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZeroingMemoryPool.Shared"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 33, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZeroingMemoryPool.Shared"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 36, Severity: DiagnosticSeverity.Info, MessageContains: "XmlZeroingMemoryPool.Shared"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 39, Severity: DiagnosticSeverity.Info, MessageContains: "MemoryStream"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 40, Severity: DiagnosticSeverity.Info, MessageContains: "ToArray"),
            new(DiagnosticIds.CallerOwnedBufferNotZeroed, Line: 44, Severity: DiagnosticSeverity.Info, MessageContains: "WrittenMemory"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, expected);
    }

    [Test]
    public async Task CoreSecurityQuotaAnalyzer_DoesNothingWhenCoreXmlNotReferenced()
    {
        const string Source = """
            public sealed class FakeOptions
            {
                public int MaxDepth { get; set; }
                public bool ZeroBuffersOnDispose { get; set; }
            }

            public static class Demo
            {
                public static FakeOptions Create() => new FakeOptions
                {
                    MaxDepth = int.MaxValue,
                    ZeroBuffersOnDispose = false,
                };
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreSecurityQuotaAnalyzer>(Source, [], includeSystemTextXml: false);
    }
}
