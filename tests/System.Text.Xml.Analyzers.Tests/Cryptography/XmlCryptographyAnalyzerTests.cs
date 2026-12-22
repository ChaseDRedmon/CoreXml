using System.Text.Xml.Analyzers.Cryptography;
using System.Text.Xml.CodeFixes.Cryptography;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Cryptography;

public sealed class XmlCryptographyAnalyzerTests
{
    private static readonly MetadataReference[] s_cryptoRefs =
    [
        AnalyzerTestHarness.CryptographyXmlReference,
        AnalyzerTestHarness.XPathXmlReference,
    ];

    [Fact]
    public async Task STX6001_And_STX6002_UndisposedSelectionAndUntrustedInputReuse_ReportWarnings()
    {
        const string source = """
            using System;
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static Order? Process(byte[] rawXml, IXmlSignerTrustPolicy trust)
                {
                    var verified = XmlEnvelopedSignature.Verify(rawXml, XmlTargetSelector.ForWholeDocument(XmlExpandedName.Get("Order")), trust);
                    return XmlSerializer.Deserialize<Order>(rawXml);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "VerifiedXmlSelection"),
                new ExpectedDiagnostic("STX6002", Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6003_And_STX6004_WeakenedTrustAndInvalidIdRule_ReportAndFixWsuId()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlIdAttributeRule GetRule() => new XmlIdAttributeRule("wsu:Id");
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlIdAttributeRule GetRule() => XmlIdAttributeRule.WsuId;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX6004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6005_VerifiedSelectionDeserialize_SwitchesToContextOverload()
    {
        const string source = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static Order? Read(VerifiedXmlSelection verified) => verified.Deserialize<Order>();
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { public int Id { get; set; } }

            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static Order? Read(VerifiedXmlSelection verified) => verified.Deserialize<Order>(AppXmlContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX6005", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_cryptoRefs,
            globalOptions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["build_property.PublishAot"] = "true" });
    }

    [Fact]
    public async Task STX6006_HashDataOverCanonicalizeToUtf8Bytes_RewritesToComputeDigest()
    {
        const string source = """
            using System;
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static byte[] Digest(ReadOnlySpan<byte> xml)
                {
                    return SHA256.HashData(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(xml));
                }
            }
            """;

        const string expected = """
            using System;
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static byte[] Digest(ReadOnlySpan<byte> xml)
                {
                    return Utf8Canonicalizer.ComputeDigest(xml, XmlDigestAlgorithm.Sha256);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX6006", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6007_SyncSignStreamInAsyncMethod_RewritesToXmlStreamingSignature()
    {
        const string source = """
            using System.IO;
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task SignAsync(Stream src, Stream dst, XmlSigningCredentials creds)
                {
                    await Task.Yield();
                    XmlEnvelopedSignature.Sign(src, dst, XmlTargetSelector.ForWholeDocument(XmlExpandedName.Get("Root")), creds);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;
            using System.Threading.Tasks;

            public static class Demo
            {
                public static async Task SignAsync(Stream src, Stream dst, XmlSigningCredentials creds)
                {
                    await Task.Yield();
                    await XmlStreamingSignature.SignEnvelopedAsync(src, dst, XmlTargetSelector.ForWholeDocument(XmlExpandedName.Get("Root")), creds);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX6007", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6008_And_STX6009_LegacySignedXmlAndC14nMigration_ReportAndFixUri()
    {
        const string source = """
            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml
                {
                    public const string XmlDsigRSASHA256Url = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
                }
                public sealed class EncryptedXml { }
                public sealed class XmlDsigExcC14NTransform { }
            }

            public static class Legacy
            {
                public static string GetAlg() => System.Security.Cryptography.Xml.SignedXml.XmlDsigRSASHA256Url;

                public static void UseLegacy()
                {
                    _ = new System.Security.Cryptography.Xml.SignedXml();
                    _ = new System.Security.Cryptography.Xml.EncryptedXml();
                    _ = new System.Security.Cryptography.Xml.XmlDsigExcC14NTransform();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX6008", Severity: DiagnosticSeverity.Info, MessageContains: "XmlSecurityAlgorithmUris.RsaSha256"),
                new ExpectedDiagnostic("STX6009", Severity: DiagnosticSeverity.Info, MessageContains: "SignedXml"),
                new ExpectedDiagnostic("STX6009", Severity: DiagnosticSeverity.Info, MessageContains: "EncryptedXml"),
                new ExpectedDiagnostic("STX6008", Severity: DiagnosticSeverity.Info, MessageContains: "Utf8Canonicalizer"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6005_VerifiedSelectionDeserializeWithXmlTypeInfo_DoesNotReport()
    {
        const string source = """
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { }

            public static class Demo
            {
                public static Order? Read(VerifiedXmlSelection verified, XmlTypeInfo<Order> typeInfo)
                    => verified.Deserialize(typeInfo);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6005_NamedRequiredArgsBeforeOptions_InsertsContextAtOptionsSlot()
    {
        const string source = """
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { }
            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static byte[] Sign(Order order, XmlTargetSelector sel, XmlSigningCredentials creds)
                    => XmlEnvelopedSignature.SerializeAndSign(order, targetSelector: sel, credentials: creds);
            }
            """;

        const string expected = """
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Serialization;
            using System.Text.Xml.Serialization.Metadata;

            public sealed class Order { }
            [XmlSerializable(typeof(Order))]
            public sealed class AppXmlContext : XmlSerializerContext
            {
                public static AppXmlContext Default { get; } = new();
                public override XmlTypeInfo? GetTypeInfo(System.Type type) => null;
            }

            public static class Demo
            {
                public static byte[] Sign(Order order, XmlTargetSelector sel, XmlSigningCredentials creds)
                    => XmlEnvelopedSignature.SerializeAndSign(order, targetSelector: sel, credentials: creds, AppXmlContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX6005", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6008_SignedXmlAlgorithmUri_PositionalArgumentAndUsingStaticMemberAccess_RewritesCleanly()
    {
        const string sourceArg = """
            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml
                {
                    public const string XmlDsigRSASHA256Url = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
                }
            }

            public static class Legacy
            {
                public static int Measure() => Use(System.Security.Cryptography.Xml.SignedXml.XmlDsigRSASHA256Url);
                private static int Use(string uri) => uri.Length;
            }
            """;

        const string expectedArg = """
            using System.Text.Xml.Cryptography;

            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml
                {
                    public const string XmlDsigRSASHA256Url = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
                }
            }

            public static class Legacy
            {
                public static int Measure() => Use(XmlSecurityAlgorithmUris.RsaSha256);
                private static int Use(string uri) => uri.Length;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            sourceArg,
            expectedArg,
            [new ExpectedDiagnostic("STX6008", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);

        const string sourceUsingStatic = """
            using static System.Security.Cryptography.Xml.SignedXml;

            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml
                {
                    public const string XmlDsigRSASHA256Url = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
                }
            }

            public static class Legacy
            {
                public static int Measure() => XmlDsigRSASHA256Url.Length;
            }
            """;

        const string expectedUsingStatic = """
            using static System.Security.Cryptography.Xml.SignedXml;
            using System.Text.Xml.Cryptography;

            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml
                {
                    public const string XmlDsigRSASHA256Url = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
                }
            }

            public static class Legacy
            {
                public static int Measure() => XmlSecurityAlgorithmUris.RsaSha256.Length;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            sourceUsingStatic,
            expectedUsingStatic,
            [new ExpectedDiagnostic("STX6008", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6002_DetectsAdditionalUntrustedParseAndWrappedInputs()
    {
        const string source = """
            using System;
            using System.Buffers;
            using System.IO;
            using System.Text;
            using System.Text.Xml;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Dom;
            using System.Text.Xml.Json;
            using System.Threading.Tasks;
            using System.Xml.Linq;

            public sealed class Order { public int Id { get; set; } }

            public static class Demo
            {
                public static async Task ProcessAsync(byte[] rawXml, IXmlSignerTrustPolicy trust)
                {
                    using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
                        rawXml.AsSpan(),
                        XmlTargetSelector.ForWholeDocument(XmlExpandedName.Get("Order")),
                        trust);

                    _ = await XmlDocument.ParseAsync(new MemoryStream(rawXml));
                    _ = XmlSerializer.DeserializeAsyncEnumerable<Order>(new MemoryStream(rawXml));
                    var reader = new Utf8XmlReader(rawXml.AsSpan());
                    _ = reader;
                    var transcoder = new XmlJsonTranscoder();
                    transcoder.XmlToJson(rawXml, new ArrayBufferWriter<byte>());
                    var bclDoc = new System.Xml.XmlDocument();
                    bclDoc.LoadXml(Encoding.UTF8.GetString(rawXml));
                    bclDoc.Load(new MemoryStream(rawXml));
                    _ = XDocument.Parse(Encoding.UTF8.GetString(rawXml));
                    _ = XElement.Load(new MemoryStream(rawXml));
                    using var bclReader = System.Xml.XmlReader.Create(new MemoryStream(rawXml));
                }
            }
            """;

        MetadataReference[] refs =
        [
            AnalyzerTestHarness.CryptographyXmlReference,
            AnalyzerTestHarness.XPathXmlReference,
            AnalyzerTestHarness.JsonXmlReference,
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX6002", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 24, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 25, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 28, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 30, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 31, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 32, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 33, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("STX6002", Line: 34, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
            ],
            additionalReferences: refs);
    }

    [Fact]
    public async Task STX6001_DetectsCompanionDisposablesIncludingGenericImfVerifiedDocument()
    {
        const string source = """
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using System.Text.Xml.Packaging.Asic;
            using System.Text.Xml.Iso20022;
            using System.Text.Xml.As4;
            using System.Text.Xml.Saml2;
            using System.Text.Xml.Media.Imf;

            namespace System.Text.Xml.Packaging.Asic
            {
                public sealed class AsicContainerReader : IDisposable
                {
                    public static AsicContainerReader Open(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Iso20022
            {
                public sealed class Iso20022VerifiedEnvelope : IDisposable { public void Dispose() { } }
            }
            namespace System.Text.Xml.As4
            {
                public sealed class As4ProtectedMessage : IDisposable, IAsyncDisposable
                {
                    public void Dispose() { }
                    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
                }
                public sealed class As4ValidatedMessage : IDisposable, IAsyncDisposable
                {
                    public void Dispose() { }
                    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
                }
                public sealed class As4VerifiedAttachment : IDisposable, IAsyncDisposable
                {
                    public void Dispose() { }
                    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
                }
            }
            namespace System.Text.Xml.Saml2
            {
                public sealed class Saml2TrustedEntity : IDisposable { public void Dispose() { } }
            }
            namespace System.Text.Xml.Media.Imf
            {
                public sealed class ImfCompositionPlaylist { }
                public sealed class ImfVerifiedDocument<T> : IDisposable { public void Dispose() { } }
            }
            namespace Unrelated
            {
                public sealed class AsicContainerReader : IDisposable { public void Dispose() { } }
            }

            public static class Demo
            {
                public static void Leak(Stream s)
                {
                    var asic = AsicContainerReader.Open(s);
                    var iso = new Iso20022VerifiedEnvelope();
                    var prot = new As4ProtectedMessage();
                    var val = new As4ValidatedMessage();
                    var att = new As4VerifiedAttachment();
                    var saml = new Saml2TrustedEntity();
                    var imf = new ImfVerifiedDocument<ImfCompositionPlaylist>();
                    var unrelated = new Unrelated.AsicContainerReader();
                    _ = (asic, iso, prot, val, att, saml, imf, unrelated);
                }

                public static void Disposed(Stream s)
                {
                    using var asic = AsicContainerReader.Open(s);
                    using var imf = new ImfVerifiedDocument<ImfCompositionPlaylist>();
                    _ = (asic, imf);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "AsicContainerReader"),
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "Iso20022VerifiedEnvelope"),
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "As4ProtectedMessage"),
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "As4ValidatedMessage"),
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "As4VerifiedAttachment"),
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2TrustedEntity"),
                new ExpectedDiagnostic("STX6001", Severity: DiagnosticSeverity.Warning, MessageContains: "ImfVerifiedDocument"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX6002_DetectsAsicRawZipBypassAndIso20022EnvelopeReparse()
    {
        const string source = """
            using System;
            using System.IO;
            using System.IO.Compression;
            using System.Threading.Tasks;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Dom;
            using System.Text.Xml.Iso20022;
            using System.Text.Xml.Packaging.Asic;
            using System.Text.Xml.Packaging.Zip;

            namespace System.Text.Xml.Packaging.Zip
            {
                public sealed class XmlZipPackageReader : IDisposable
                {
                    public static XmlZipPackageReader Open(Stream s) => new();
                    public void Dispose() { }
                }
                public sealed class OpcPackageReader : IDisposable
                {
                    public static OpcPackageReader Open(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Packaging.Asic
            {
                public sealed class AsicContainerReader : IDisposable
                {
                    public static AsicContainerReader Open(Stream s) => new();
                    public static void Verify(Stream s, IXmlSignerTrustPolicy trust) { }
                    public Stream OpenVerifiedEntryStream(string path) => Stream.Null;
                    public byte[] ReadVerifiedEntryBytes(string path) => [];
                    public void Dispose() { }
                }
            }
            namespace System.Text.Xml.Iso20022
            {
                public sealed class Iso20022VerifiedEnvelope : IDisposable
                {
                    public VerifiedXmlSelection AppHdrSelection => throw new NotSupportedException();
                    public VerifiedXmlSelection DocumentSelection => throw new NotSupportedException();
                    public void Dispose() { }
                }
                public static class Iso20022Verifier
                {
                    public static ValueTask<Iso20022VerifiedEnvelope> VerifyEnvelopeAsync(ReadOnlyMemory<byte> envelope, IXmlSignerTrustPolicy trust)
                        => ValueTask.FromResult(new Iso20022VerifiedEnvelope());
                }
            }

            public static class Demo
            {
                public static void AsicBypass(Stream zipStream, IXmlSignerTrustPolicy trust)
                {
                    using var asic = AsicContainerReader.Open(zipStream);
                    using var rawZip = XmlZipPackageReader.Open(zipStream);
                    using var rawOpc = OpcPackageReader.Open(zipStream);
                    using var rawArc = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
                    _ = (asic, rawZip, rawOpc, rawArc, trust);
                }

                public static void AsicSafe(Stream zipStream)
                {
                    using var asic = AsicContainerReader.Open(zipStream);
                    using var verifiedStream = asic.OpenVerifiedEntryStream("doc.xml");
                    using var parsed = XmlDocument.Parse(verifiedStream);
                    _ = asic.ReadVerifiedEntryBytes("doc.xml");
                    _ = parsed;
                }

                public static async Task IsoBypassAsync(ReadOnlyMemory<byte> signedEnvelope, IXmlSignerTrustPolicy trust)
                {
                    using var verified = await Iso20022Verifier.VerifyEnvelopeAsync(signedEnvelope, trust);
                    using var reparsed = XmlDocument.Parse(signedEnvelope.Span);
                    _ = (verified, reparsed);
                }

                public static async Task IsoSafeAsync(ReadOnlyMemory<byte> signedEnvelope, IXmlSignerTrustPolicy trust)
                {
                    using var verified = await Iso20022Verifier.VerifyEnvelopeAsync(signedEnvelope, trust);
                    using var doc = verified.DocumentSelection.OpenVerifiedDocument();
                    using var hdr = verified.AppHdrSelection.OpenVerifiedDocument();
                    _ = (doc, hdr);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX6002", Line: 55, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("STX6002", Line: 56, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("STX6002", Line: 57, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("STX6002", Line: 73, Severity: DiagnosticSeverity.Warning, MessageContains: "signedEnvelope"),
            ],
            additionalReferences: s_cryptoRefs);
    }
}
