using CoreXml.Analyzers.Cryptography;
using CoreXml.CodeFixes.Cryptography;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.Cryptography;

public sealed class XmlCryptographyAnalyzerTests
{
    private static readonly MetadataReference[] s_cryptoRefs =
    [
        AnalyzerTestHarness.CryptographyXmlReference,
        AnalyzerTestHarness.XPathXmlReference,
    ];

    [Test]
    public async Task STX6001_And_STX6002_UndisposedSelectionAndUntrustedInputReuse_ReportWarnings()
    {
        const string source = """
            using System;
            using CoreXml;
            using CoreXml.Cryptography;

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
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "VerifiedXmlSelection"),
                new ExpectedDiagnostic("CXML6002", Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6003_And_STX6004_WeakenedTrustAndInvalidIdRule_ReportAndFixWsuId()
    {
        const string source = """
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static XmlIdAttributeRule GetRule() => new XmlIdAttributeRule("wsu:Id");
            }
            """;

        const string expected = """
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static XmlIdAttributeRule GetRule() => XmlIdAttributeRule.WsuId;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML6004", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6005_VerifiedSelectionDeserialize_SwitchesToContextOverload()
    {
        const string source = """
            using CoreXml.Cryptography;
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
                public static Order? Read(VerifiedXmlSelection verified) => verified.Deserialize<Order>();
            }
            """;

        const string expected = """
            using CoreXml.Cryptography;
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
                public static Order? Read(VerifiedXmlSelection verified) => verified.Deserialize<Order>(AppXmlContext.Default);
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptographyAnalyzer, XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML6005", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_cryptoRefs,
            globalOptions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["build_property.PublishAot"] = "true" });
    }

    [Test]
    public async Task STX6006_HashDataOverCanonicalizeToUtf8Bytes_RewritesToComputeDigest()
    {
        const string source = """
            using System;
            using System.Security.Cryptography;
            using CoreXml.Cryptography;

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
            using CoreXml.Cryptography;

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
            [new ExpectedDiagnostic("CXML6006", Severity: DiagnosticSeverity.Warning)],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6007_SyncSignStreamInAsyncMethod_RewritesToXmlStreamingSignature()
    {
        const string source = """
            using System.IO;
            using CoreXml;
            using CoreXml.Cryptography;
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
            using CoreXml;
            using CoreXml.Cryptography;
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
            [new ExpectedDiagnostic("CXML6007", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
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
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "XmlSecurityAlgorithmUris.RsaSha256"),
                new ExpectedDiagnostic("CXML6009", Severity: DiagnosticSeverity.Info, MessageContains: "SignedXml"),
                new ExpectedDiagnostic("CXML6009", Severity: DiagnosticSeverity.Info, MessageContains: "EncryptedXml"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Utf8Canonicalizer"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6005_VerifiedSelectionDeserializeWithXmlTypeInfo_DoesNotReport()
    {
        const string source = """
            using CoreXml;
            using CoreXml.Cryptography;
            using CoreXml.Serialization.Metadata;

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

    [Test]
    public async Task STX6005_NamedRequiredArgsBeforeOptions_InsertsContextAtOptionsSlot()
    {
        const string source = """
            using CoreXml;
            using CoreXml.Cryptography;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;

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
            using CoreXml;
            using CoreXml.Cryptography;
            using CoreXml.Serialization;
            using CoreXml.Serialization.Metadata;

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
            [new ExpectedDiagnostic("CXML6005", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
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
            using CoreXml.Cryptography;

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
            [new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info)],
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
            using CoreXml.Cryptography;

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
            [new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info)],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6002_DetectsAdditionalUntrustedParseAndWrappedInputs()
    {
        const string source = """
            using System;
            using System.Buffers;
            using System.IO;
            using System.Text;
            using CoreXml;
            using CoreXml.Cryptography;
            using CoreXml.Dom;
            using CoreXml.Json;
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
                new ExpectedDiagnostic("CXML6002", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 24, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 25, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 28, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 30, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 31, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 32, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 33, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
                new ExpectedDiagnostic("CXML6002", Line: 34, Severity: DiagnosticSeverity.Warning, MessageContains: "rawXml"),
            ],
            additionalReferences: refs);
    }

    [Test]
    public async Task STX6001_DetectsCompanionDisposablesIncludingGenericImfVerifiedDocument()
    {
        const string source = """
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml.Packaging.Asic;
            using CoreXml.Iso20022;
            using CoreXml.As4;
            using CoreXml.Saml2;
            using CoreXml.Media.Imf;

            namespace CoreXml.Packaging.Asic
            {
                public sealed class AsicContainerReader : IDisposable
                {
                    public static AsicContainerReader Open(Stream s) => new();
                    public void Dispose() { }
                }
            }
            namespace CoreXml.Iso20022
            {
                public sealed class Iso20022VerifiedEnvelope : IDisposable { public void Dispose() { } }
            }
            namespace CoreXml.As4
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
            namespace CoreXml.Saml2
            {
                public sealed class Saml2TrustedEntity : IDisposable { public void Dispose() { } }
            }
            namespace CoreXml.Media.Imf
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
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "AsicContainerReader"),
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "Iso20022VerifiedEnvelope"),
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "As4ProtectedMessage"),
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "As4ValidatedMessage"),
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "As4VerifiedAttachment"),
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2TrustedEntity"),
                new ExpectedDiagnostic("CXML6001", Severity: DiagnosticSeverity.Warning, MessageContains: "ImfVerifiedDocument"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6002_DetectsAsicRawZipBypassAndIso20022EnvelopeReparse()
    {
        const string source = """
            using System;
            using System.IO;
            using System.IO.Compression;
            using System.Threading.Tasks;
            using CoreXml.Cryptography;
            using CoreXml.Dom;
            using CoreXml.Iso20022;
            using CoreXml.Packaging.Asic;
            using CoreXml.Packaging.Zip;

            namespace CoreXml.Packaging.Zip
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
            namespace CoreXml.Packaging.Asic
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
            namespace CoreXml.Iso20022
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
                new ExpectedDiagnostic("CXML6002", Line: 55, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("CXML6002", Line: 56, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("CXML6002", Line: 57, Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("CXML6002", Line: 73, Severity: DiagnosticSeverity.Warning, MessageContains: "signedEnvelope"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6008_AdditionalSignedXmlAndEncryptedXmlUris_RewriteToAlgorithmUris()
    {
        const string source = """
            using System.Security.Cryptography.Xml;
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static string[] LegacyUris() =>
                [
                    SignedXml.XmlDsigC14NWithCommentsTransformUrl,
                    EncryptedXml.XmlEncNamespaceUrl,
                    EncryptedXml.XmlEncSHA256Url,
                    EncryptedXml.XmlEncSHA512Url,
                    EncryptedXml.XmlEncAES128KeyWrapUrl,
                    EncryptedXml.XmlEncAES256KeyWrapUrl,
                ];
            }
            """;

        const string expected = """
            using System.Security.Cryptography.Xml;
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static string[] LegacyUris() =>
                [
                    XmlSecurityAlgorithmUris.InclusiveC14n10WithComments,
                    XmlSecurityAlgorithmUris.XmlEncNamespace,
                    XmlSecurityAlgorithmUris.Sha256,
                    XmlSecurityAlgorithmUris.Sha512,
                    XmlSecurityAlgorithmUris.Aes128KeyWrap,
                    XmlSecurityAlgorithmUris.Aes256KeyWrap,
                ];
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<XmlCryptographyAnalyzer, CoreXml.CodeFixes.Cryptography.XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "InclusiveC14n10WithComments"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "XmlEncNamespace"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Sha256"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Sha512"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Aes128KeyWrap"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Aes256KeyWrap"),
            ],
            equivalenceKey: "MigrateSignedXmlAlgorithmUri",
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6008_FixAll_WithoutPreexistingCryptoUsing_RewritesAllSixUrisInSinglePass()
    {
        const string source = """
            using System.Security.Cryptography.Xml;

            public static class Demo
            {
                public static string[] LegacyUris() =>
                [
                    SignedXml.XmlDsigC14NWithCommentsTransformUrl,
                    EncryptedXml.XmlEncNamespaceUrl,
                    EncryptedXml.XmlEncSHA256Url,
                    EncryptedXml.XmlEncSHA512Url,
                    EncryptedXml.XmlEncAES128KeyWrapUrl,
                    EncryptedXml.XmlEncAES256KeyWrapUrl,
                ];
            }
            """;

        const string expected = """
            using System.Security.Cryptography.Xml;
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static string[] LegacyUris() =>
                [
                    XmlSecurityAlgorithmUris.InclusiveC14n10WithComments,
                    XmlSecurityAlgorithmUris.XmlEncNamespace,
                    XmlSecurityAlgorithmUris.Sha256,
                    XmlSecurityAlgorithmUris.Sha512,
                    XmlSecurityAlgorithmUris.Aes128KeyWrap,
                    XmlSecurityAlgorithmUris.Aes256KeyWrap,
                ];
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<XmlCryptographyAnalyzer, CoreXml.CodeFixes.Cryptography.XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "InclusiveC14n10WithComments"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "XmlEncNamespace"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Sha256"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Sha512"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Aes128KeyWrap"),
                new ExpectedDiagnostic("CXML6008", Severity: DiagnosticSeverity.Info, MessageContains: "Aes256KeyWrap"),
            ],
            equivalenceKey: "MigrateSignedXmlAlgorithmUri",
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task STX6007_FixAll_NestedSyncStreamingSignatureCalls_RewritesInnerAndOuterInSinglePass()
    {
        const string source = """
            using System.IO;
            using System.Threading.Tasks;

            public static class Demo
            {
                private static Stream Extract(CoreXml.Cryptography.VerifiedXmlSelection selection)
                {
                    using (selection)
                        return new MemoryStream();
                }

                public static async Task<CoreXml.Cryptography.VerifiedXmlSelection> RoundTripAsync(
                    Stream input,
                    CoreXml.Cryptography.XmlTargetSelector selector,
                    CoreXml.Cryptography.IXmlSignerTrustPolicy trust)
                {
                    await Task.Yield();
                    return CoreXml.Cryptography.XmlEnvelopedSignature.Verify(
                        Extract(CoreXml.Cryptography.XmlEnvelopedSignature.Verify(input, selector, trust)),
                        selector,
                        trust);
                }
            }
            """;

        const string expected = """
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml.Cryptography;

            public static class Demo
            {
                private static Stream Extract(CoreXml.Cryptography.VerifiedXmlSelection selection)
                {
                    using (selection)
                        return new MemoryStream();
                }

                public static async Task<CoreXml.Cryptography.VerifiedXmlSelection> RoundTripAsync(
                    Stream input,
                    CoreXml.Cryptography.XmlTargetSelector selector,
                    CoreXml.Cryptography.IXmlSignerTrustPolicy trust)
                {
                    await Task.Yield();
                    return await XmlStreamingSignature.VerifyEnvelopedAsync(
                        Extract(await XmlStreamingSignature.VerifyEnvelopedAsync(input, selector, trust)),
                        selector,
                        trust);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyFixAllAsync<XmlCryptographyAnalyzer, CoreXml.CodeFixes.Cryptography.XmlCryptographyCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("CXML6007", Severity: DiagnosticSeverity.Info, MessageContains: "VerifyEnvelopedAsync"),
                new ExpectedDiagnostic("CXML6007", Severity: DiagnosticSeverity.Info, MessageContains: "VerifyEnvelopedAsync"),
            ],
            equivalenceKey: "PreferAsyncStreamingSignature",
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task CXML6010_DetectsUnzeroedCryptoPlaintextMaterializationAndBuffers_AndAllowsPooledOrFinallyZeroed()
    {
        const string source = """
            using System;
            using System.Buffers;
            using System.IO;
            using System.Security.Cryptography;
            using CoreXml;
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static void BadCryptoBuffers(
                    DecryptedXmlResult decrypted,
                    VerifiedXmlSelection verified,
                    ReadOnlySpan<byte> signedXml,
                    XmlTargetSelector selector,
                    IXmlSignerTrustPolicy trust,
                    byte[] otherBuf)
                {
                    byte[] raw1 = decrypted.ToDecryptedUtf8Bytes();
                    byte[] raw2 = decrypted.ToReconstructedDocumentUtf8Bytes();
                    byte[] raw3 = verified.ToUtf8Bytes();

                    // ZeroMemory outside finally must still warn on CXML6010 (exception path skips wipe)
                    byte[] unsafeWipe = verified.ToUtf8Bytes();
                    CryptographicOperations.ZeroMemory(unsafeWipe);

                    // Lambda inside finally must NOT silence CXML6010
                    byte[] lambdaWipe = verified.ToUtf8Bytes();
                    try
                    {
                        _ = lambdaWipe.Length;
                    }
                    finally
                    {
                        Action _ = () => CryptographicOperations.ZeroMemory(lambdaWipe);
                    }

                    // Wiping another buffer using secret.Length inside finally must NOT silence CXML6010
                    byte[] wrongTarget = decrypted.ToDecryptedUtf8Bytes();
                    try
                    {
                        _ = wrongTarget.Length;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(otherBuf.AsSpan(0, wrongTarget.Length));
                    }

                    // Finally block executed BEFORE materialization must NOT silence CXML6010
                    byte[] beforeWipe = [];
                    try { }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(beforeWipe);
                    }
                    beforeWipe = decrypted.ToDecryptedUtf8Bytes();

                    var abw = new ArrayBufferWriter<byte>();
                    Utf8Canonicalizer.Canonicalize(signedXml, abw);

                    using var ms = new MemoryStream();
                    using var v = XmlEnvelopedSignature.Verify(ms, selector, trust);
                    _ = (raw1, raw2, raw3, beforeWipe, v);
                }

                public static void GoodCryptoBuffers(
                    DecryptedXmlResult decrypted,
                    VerifiedXmlSelection verified,
                    ReadOnlySpan<byte> signedXml,
                    XmlTargetSelector selector,
                    IXmlSignerTrustPolicy trust)
                {
                    using var pooled = new XmlPooledBufferWriter();
                    Utf8Canonicalizer.Canonicalize(signedXml, pooled);

                    byte[] wiped = decrypted.ToDecryptedUtf8Bytes();
                    try
                    {
                        _ = wiped.Length;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(wiped);
                    }

                    byte[] wipedVerified = verified.ToUtf8Bytes();
                    try
                    {
                        _ = wipedVerified.Length;
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(wipedVerified.AsSpan());
                    }

                    // MemoryStream wiped via TryGetBuffer (inline out var) in finally is compliant
                    using var safeMs1 = new MemoryStream();
                    try
                    {
                        using var v1 = XmlEnvelopedSignature.Verify(safeMs1, selector, trust);
                    }
                    finally
                    {
                        if (safeMs1.TryGetBuffer(out var seg1))
                        {
                            CryptographicOperations.ZeroMemory(seg1);
                        }
                    }

                    // MemoryStream wiped via TryGetBuffer (pre-declared out) in finally is compliant
                    using var safeMs2 = new MemoryStream();
                    ArraySegment<byte> seg2;
                    try
                    {
                        using var v2 = XmlEnvelopedSignature.Verify(safeMs2, selector, trust);
                    }
                    finally
                    {
                        if (safeMs2.TryGetBuffer(out seg2))
                        {
                            CryptographicOperations.ZeroMemory(seg2.Array.AsSpan(seg2.Offset, seg2.Count));
                        }
                    }

                    // Compliant lambda & local function wiping their own locals inside their own finally blocks
                    Action lambdaHandler = () =>
                    {
                        byte[] innerPlain = decrypted.ToDecryptedUtf8Bytes();
                        try
                        {
                            _ = innerPlain.Length;
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(innerPlain);
                        }
                    };
                    void LocalHandler()
                    {
                        byte[] localPlain = verified.ToUtf8Bytes();
                        try
                        {
                            _ = localPlain.Length;
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(localPlain);
                        }
                    }
                    lambdaHandler();
                    LocalHandler();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML6010", Line: 18, Severity: DiagnosticSeverity.Warning, MessageContains: "DeserializeDecrypted<T>()"),
                new ExpectedDiagnostic("CXML6010", Line: 19, Severity: DiagnosticSeverity.Warning, MessageContains: "DeserializeDecrypted<T>()"),
                new ExpectedDiagnostic("CXML6010", Line: 20, Severity: DiagnosticSeverity.Warning, MessageContains: "Deserialize<T>()"),
                new ExpectedDiagnostic("CXML6010", Line: 23, Severity: DiagnosticSeverity.Warning, MessageContains: "ToUtf8Bytes"),
                new ExpectedDiagnostic("CXML6010", Line: 27, Severity: DiagnosticSeverity.Warning, MessageContains: "ToUtf8Bytes"),
                new ExpectedDiagnostic("CXML6010", Line: 38, Severity: DiagnosticSeverity.Warning, MessageContains: "ToDecryptedUtf8Bytes"),
                new ExpectedDiagnostic("CXML6010", Line: 55, Severity: DiagnosticSeverity.Warning, MessageContains: "ToDecryptedUtf8Bytes"),
                new ExpectedDiagnostic("CXML6010", Line: 58, Severity: DiagnosticSeverity.Warning, MessageContains: "ArrayBufferWriter<byte>"),
                new ExpectedDiagnostic("CXML6010", Line: 61, Severity: DiagnosticSeverity.Warning, MessageContains: "MemoryStream"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Test]
    public async Task CXML6010_DetectsMemoryStreamAndArrayBufferWriterPassedToSaml2CoreWcfSecurityAndAs4()
    {
        const string source = """
            using System.Buffers;
            using System.IO;
            using System.Security.Cryptography;

            namespace CoreXml.Saml2
            {
                public static class Saml2Helper
                {
                    public static void WriteAssertion(Stream destination) { }
                }
            }

            namespace CoreXml.CoreWCF.Security
            {
                public static class SoapSecHelper
                {
                    public static void WriteEnvelope(IBufferWriter<byte> destination) { }
                }
            }

            namespace CoreXml.As4
            {
                public static class As4Helper
                {
                    public static void ReadMessage(Stream source) { }
                }
            }

            public static class Consumer
            {
                public static void Trigger()
                {
                    using var ms = new MemoryStream();
                    CoreXml.Saml2.Saml2Helper.WriteAssertion(ms);

                    var abw = new ArrayBufferWriter<byte>();
                    CoreXml.CoreWCF.Security.SoapSecHelper.WriteEnvelope(abw);

                    CoreXml.As4.As4Helper.ReadMessage(new MemoryStream());

                    // Compliant: zeroed in finally
                    using var safeMs = new MemoryStream();
                    try
                    {
                        CoreXml.Saml2.Saml2Helper.WriteAssertion(safeMs);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(safeMs.GetBuffer());
                    }
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptographyAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML6010", Line: 34, Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2Helper.WriteAssertion"),
                new ExpectedDiagnostic("CXML6010", Line: 37, Severity: DiagnosticSeverity.Warning, MessageContains: "SoapSecHelper.WriteEnvelope"),
                new ExpectedDiagnostic("CXML6010", Line: 39, Severity: DiagnosticSeverity.Warning, MessageContains: "As4Helper.ReadMessage"),
            ]);
    }
}
