using System.Collections.Immutable;
using CoreXml.Analyzers.TrustAndRegulated;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Analyzers.Tests.TrustAndRegulated;

public sealed class TrustAndRegulatedAnalyzerTests
{
    private const string XadesAndAsicStubs = """
        namespace CoreXml.Cryptography
        {
            public enum XmlDigestAlgorithm { Sha256 = 0, Sha384 = 1, Sha512 = 2 }
            public enum XmlSignatureAlgorithm { RsaSha256 = 0, RsaPssSha384 = 1 }
            public enum XmlCanonicalizationAlgorithm { InclusiveC14n11WithoutComments = 0 }
            public interface IXmlSignerTrustPolicy { }
            public sealed class XmlSigningCredentials { }
            public sealed class PinnedCertificateTrustPolicy : IXmlSignerTrustPolicy { }
        }
        namespace CoreXml.Cryptography.XAdES
        {
            using System;
            using CoreXml.Cryptography;
            using System.Threading;
            using System.Threading.Tasks;

            public enum XadesLevel { BaselineB = 0, BaselineT = 1, BaselineLT = 2, BaselineLTA = 3 }
            public interface IXadesTimestampClient { }
            public interface IXadesTimestampTrustValidator { }
            public interface IXadesRevocationProvider { }

            public static class XadesConstants
            {
                public const string DefaultSyntheticTsaPolicyOid = "1.3.6.1.4.1.55555.1.1";
            }

            public static class XadesTimestampCodec
            {
                public static byte[] CreateSyntheticTimestampToken(
                    ReadOnlySpan<byte> messageImprint,
                    XmlDigestAlgorithm digestAlgorithm,
                    XmlSigningCredentials tsaCredentials,
                    DateTimeOffset genTimeUtc,
                    ReadOnlySpan<byte> serialNumber = default,
                    string policyOid = "1.3.6.1.4.1.55555.1.1",
                    ReadOnlySpan<byte> nonce = default,
                    XmlSignatureAlgorithm? tsaSignatureAlgorithm = null) => [];
            }

            public sealed class XadesSigningOptions
            {
                public XadesLevel Level { get; init; } = XadesLevel.BaselineB;
                public IXadesTimestampClient? TimestampClient { get; init; }
                public IXadesRevocationProvider? RevocationProvider { get; init; }
            }

            public sealed class XadesVerificationOptions
            {
                public XadesLevel MinimumLevel { get; init; } = XadesLevel.BaselineB;
                public IXmlSignerTrustPolicy? TimestampTrustPolicy { get; init; }
                public IXadesTimestampTrustValidator? TimestampTrustValidator { get; init; }
                public IXmlSignerTrustPolicy? RevocationTrustPolicy { get; init; }
                public bool RequireRevocationSignatures { get; init; } = true;
            }

            public sealed class XadesVerificationResult
            {
                public bool IsValid { get; } = true;
                public XadesLevel VerifiedLevel { get; }
                public object? Signer { get; }
            }

            public static class XadesVerifier
            {
                public static XadesVerificationResult Verify(
                    ReadOnlySpan<byte> signedXmlUtf8,
                    IXmlSignerTrustPolicy trustPolicy,
                    XadesVerificationOptions? options = null,
                    CancellationToken cancellationToken = default) => new();

                public static ValueTask<XadesVerificationResult> VerifyDetachedAsync(
                    ReadOnlyMemory<byte> detachedSignatureXmlUtf8,
                    object resources,
                    IXmlSignerTrustPolicy trustPolicy,
                    XadesVerificationOptions? options = null,
                    CancellationToken cancellationToken = default) => ValueTask.FromResult(new XadesVerificationResult());
            }
        }
        namespace CoreXml.Packaging.Asic
        {
            using System.IO;
            using CoreXml.Cryptography;
            using CoreXml.Cryptography.XAdES;
            using System.Threading;

            public sealed record AsicLimits
            {
                public static AsicLimits Default { get; } = new();
                public bool AllowNestedArchives { get; init; }
            }

            public sealed class AsicSigningOptions
            {
                public XadesLevel XadesLevel { get; init; } = XadesLevel.BaselineB;
                public IXadesTimestampClient? TimestampClient { get; init; }
                public IXadesRevocationProvider? RevocationProvider { get; init; }
                public AsicLimits Limits { get; init; } = AsicLimits.Default;
            }

            public sealed class AsicVerificationOptions
            {
                public XadesLevel MinimumLevel { get; init; } = XadesLevel.BaselineB;
                public IXmlSignerTrustPolicy? TimestampTrustPolicy { get; init; }
                public IXadesTimestampTrustValidator? TimestampTrustValidator { get; init; }
                public IXmlSignerTrustPolicy? RevocationTrustPolicy { get; init; }
                public bool RequireRevocationSignatures { get; init; } = true;
                public AsicLimits Limits { get; init; } = AsicLimits.Default;
            }

            public sealed class AsicVerificationResult { }

            public sealed class AsicContainerReader : System.IDisposable
            {
                public static AsicContainerReader Open(Stream stream, AsicVerificationOptions? options = null, bool leaveOpen = false) => new();
                public static AsicVerificationResult Verify(Stream stream, IXmlSignerTrustPolicy trustPolicy, AsicVerificationOptions? options = null, bool leaveOpen = false, CancellationToken cancellationToken = default) => new();
                public AsicVerificationResult Verify(IXmlSignerTrustPolicy trustPolicy, CancellationToken cancellationToken = default) => new();
                public Stream OpenVerifiedEntryStream(string path) => Stream.Null;
                public byte[] ReadVerifiedEntryBytes(string path) => [];
                public void Dispose() { }
            }
        }
        """;

    private const string Saml2Stubs = """
        namespace CoreXml.Cryptography
        {
            public interface IXmlSignerTrustPolicy { }
            public sealed class PinnedCertificateTrustPolicy : IXmlSignerTrustPolicy { }
            public interface IXmlAsyncReplayCache { }
            public sealed class BoundedXmlReplayCache : IXmlAsyncReplayCache
            {
                public BoundedXmlReplayCache(int maxEntries = 65536) { }
            }
        }
        namespace CoreXml.Saml2
        {
            using System;
            using CoreXml.Cryptography;

            public sealed record Saml2Limits
            {
                public static Saml2Limits Default { get; } = new();
                public static Saml2Limits FederationMetadata { get; } = new();
            }

            public sealed class Saml2VerificationOptions
            {
                public bool ValidateLifetime { get; init; } = true;
                public string? ExpectedAudience { get; init; }
                public string? ExpectedRecipient { get; init; }
                public IXmlAsyncReplayCache? ReplayCache { get; init; } = new BoundedXmlReplayCache();
                public Saml2Limits Limits { get; init; } = Saml2Limits.Default;
            }

            public sealed class Saml2EntityDescriptor { }
            public sealed class Saml2EntitiesDescriptor { }
            public sealed class Saml2VerifiedMetadata<T> { }
            public sealed class Saml2HttpRedirectMessage { }
            public sealed class Saml2VerifiedResponse { }

            public sealed class Saml2TrustedEntity : IDisposable
            {
                public PinnedCertificateTrustPolicy CreateSigningTrustPolicy(
                    TimeProvider? timeProvider = null,
                    TimeSpan? clockSkew = null,
                    bool enforceValidityWindow = true,
                    bool requireDigitalSignatureKeyUsage = false) => new();
                public void Dispose() { }
            }

            public static class Saml2HttpRedirectBinding
            {
                public static Saml2HttpRedirectMessage DecodeAndVerify(
                    string queryString,
                    IXmlSignerTrustPolicy? trustPolicy = null,
                    bool requireSignature = true,
                    Saml2Limits? limits = null) => new();
            }

            public static class Saml2HttpPostBinding
            {
                public static Saml2VerifiedResponse DecodeAndVerifyResponse(
                    string base64Response,
                    IXmlSignerTrustPolicy trustPolicy,
                    Saml2VerificationOptions? options = null) => new();
            }

            public static class Saml2MetadataReader
            {
                public static Saml2EntityDescriptor ReadEntityDescriptor(
                    ReadOnlySpan<byte> utf8Xml,
                    Saml2Limits? limits = null,
                    TimeProvider? timeProvider = null,
                    TimeSpan? clockSkew = null,
                    bool validateValidity = false) => new();

                public static Saml2EntitiesDescriptor ReadEntitiesDescriptor(
                    ReadOnlySpan<byte> utf8Xml,
                    Saml2Limits? limits = null,
                    TimeProvider? timeProvider = null,
                    TimeSpan? clockSkew = null,
                    bool validateValidity = false) => new();
            }

            public static class Saml2MetadataVerifier
            {
                public static Saml2VerifiedMetadata<Saml2EntityDescriptor> VerifyEntityDescriptor(
                    ReadOnlySpan<byte> metadataXml,
                    IXmlSignerTrustPolicy trustPolicy,
                    Saml2VerificationOptions? options = null) => new();

                public static Saml2VerifiedMetadata<Saml2EntitiesDescriptor> VerifyEntitiesDescriptor(
                    ReadOnlySpan<byte> metadataXml,
                    IXmlSignerTrustPolicy trustPolicy,
                    Saml2VerificationOptions? options = null) => new();
            }
        }
        """;

    private const string As4Stubs = """
        namespace CoreXml.As4
        {
            using System;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;

            public enum As4Mep { OneWayPush = 1, OneWayPull = 2 }
            public sealed class As4SecurityProfile
            {
                public static As4SecurityProfile EDelivery20StrictClassical { get; } = new();
            }

            public interface IAs4ReplayCache
            {
                bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc);
            }

            public sealed class BoundedAs4ReplayCache : IAs4ReplayCache
            {
                public BoundedAs4ReplayCache(int maxEntries = 10000, TimeProvider? timeProvider = null) { }
                public bool TryAccept(string messageId, DateTimeOffset timestampUtc, DateTimeOffset expiresAtUtc) => true;
            }

            public sealed class As4Limits
            {
                public static As4Limits Default { get; } = new();
                public long MaxUncompressedBytes { get; init; } = 64L * 1024 * 1024;
                public double MaxCompressionRatio { get; init; } = 100.0;
            }

            public sealed class As4PMode
            {
                public As4PMode(string id, As4Mep mep, As4SecurityProfile securityProfile) { }
                public bool RequireSignature { get; init; } = true;
                public bool RequireEncryption { get; init; } = true;
                public bool RequireTimestamp { get; init; } = true;
                public As4Limits Limits { get; init; } = As4Limits.Default;
            }

            public sealed class As4ValidationOptions
            {
                public required As4PMode PMode { get; init; }
                public IAs4ReplayCache? ReplayCache { get; init; }
            }

            public static class As4GzipCodec
            {
                public static byte[] Decompress(ReadOnlySpan<byte> compressed, long maxUncompressedBytes, double maxCompressionRatio) => [];
                public static ValueTask<long> DecompressAsync(
                    Stream compressedInput,
                    Stream output,
                    long maxUncompressedBytes,
                    double maxCompressionRatio,
                    CancellationToken cancellationToken = default) => ValueTask.FromResult(0L);
            }
        }
        """;

    private const string Iso20022Stubs = """
        namespace CoreXml.Cryptography
        {
            public enum XmlHmacAlgorithm { HmacSha256 = 0, HmacSha384 = 1 }
            public enum XmlCanonicalizationAlgorithm { ExclusiveC14n10WithoutComments = 0 }
        }
        namespace CoreXml.Iso20022
        {
            using System;
            using System.IO;
            using CoreXml.Cryptography;
            using System.Threading;
            using System.Threading.Tasks;

            public enum Iso20022CharacterSet { FinX = 1, ExtendedUtf8 = 2 }

            public static class Iso20022LauAuthenticator
            {
                public static bool VerifyExactMac(ReadOnlySpan<byte> utf8Envelope, ReadOnlySpan<byte> key, ReadOnlySpan<byte> expectedMac, XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256) => true;
                public static bool VerifyExactMacBase64(ReadOnlySpan<byte> utf8Envelope, ReadOnlySpan<byte> key, ReadOnlySpan<char> expectedMacBase64, XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256) => true;
                public static bool VerifyCanonicalMac(ReadOnlySpan<byte> utf8Envelope, ReadOnlySpan<byte> key, ReadOnlySpan<byte> expectedMac, XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256, XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments, CancellationToken cancellationToken = default) => true;
                public static bool VerifyCanonicalMacBase64(ReadOnlySpan<byte> utf8Envelope, ReadOnlySpan<byte> key, ReadOnlySpan<char> expectedMacBase64, XmlHmacAlgorithm algorithm = XmlHmacAlgorithm.HmacSha256, XmlCanonicalizationAlgorithm canonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments, CancellationToken cancellationToken = default) => true;
            }

            public sealed class Iso20022EnvelopeValidationOptions
            {
                public static Iso20022EnvelopeValidationOptions Default { get; } = new();
                public bool RequireMsgDefIdrMatch { get; init; } = true;
                public bool ValidateCharacterSet { get; init; } = true;
                public bool ValidateDecimals { get; init; } = true;
                public bool ValidateDateTimeTimezone { get; init; } = true;
                public bool ValidateCodeLists { get; init; } = true;
            }

            public sealed class Iso20022EnvelopeValidationResult
            {
                public bool IsValid { get; }
                public object? Header { get; }
            }

            public readonly struct Iso20022DecimalValidationResult
            {
                public bool IsValid { get; }
                public int TotalDigits { get; }
            }

            public readonly struct Iso20022CharsetValidationResult
            {
                public static Iso20022CharsetValidationResult Valid { get; }
                public bool IsValid { get; }
                public int Position { get; }
                public static bool operator ==(Iso20022CharsetValidationResult left, Iso20022CharsetValidationResult right) => left.IsValid == right.IsValid;
                public static bool operator !=(Iso20022CharsetValidationResult left, Iso20022CharsetValidationResult right) => left.IsValid != right.IsValid;
                public override bool Equals(object? obj) => obj is Iso20022CharsetValidationResult other && Equals(other);
                public bool Equals(Iso20022CharsetValidationResult other) => IsValid == other.IsValid;
                public override int GetHashCode() => IsValid.GetHashCode();
            }

            public static class Iso20022EnvelopeReader
            {
                public static Iso20022EnvelopeValidationResult ValidateEnvelope(ReadOnlySpan<byte> utf8Xml, Iso20022EnvelopeValidationOptions? options = null) => new();
                public static ValueTask<Iso20022EnvelopeValidationResult> ValidateEnvelopeAsync(Stream utf8Stream, Iso20022EnvelopeValidationOptions? options = null, CancellationToken cancellationToken = default) => ValueTask.FromResult(new Iso20022EnvelopeValidationResult());
            }

            public static class Iso20022DecimalValidator
            {
                public static Iso20022DecimalValidationResult Validate(ReadOnlySpan<char> lexicalValue) => default;
            }

            public static class Iso20022CharsetValidator
            {
                public static Iso20022CharsetValidationResult Validate(ReadOnlySpan<char> value, Iso20022CharacterSet characterSet) => default;
            }
        }
        """;

    private const string MigrationStubs = """
        namespace System.Security.Cryptography.Xml
        {
            public sealed class SignedXml
            {
                public SignedXml() { }
            }
        }
        namespace Microsoft.IdentityModel.Tokens.Saml2
        {
            public sealed class Saml2SecurityTokenHandler { }
            public sealed class Saml2Serializer { }
            public sealed class Saml2Assertion { }
            public sealed class Saml2SecurityToken { }
        }
        """;

    [Test]
    public async Task NoTargetPackagesReferenced_ProducesZeroDiagnostics()
    {
        const string source = """
            public sealed class PlainApp
            {
                public int Add(int a, int b) => a + b;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8100_ReportsInProduction_AndZeroDiagnosticsInTestProjects()
    {
        string source = """
            using System;
            using CoreXml.Cryptography;
            using CoreXml.Cryptography.XAdES;

            public sealed class ProdTimestamp
            {
                public byte[] Create(byte[] imprint, XmlSigningCredentials creds) =>
                    XadesTimestampCodec.CreateSyntheticTimestampToken(
                        imprint,
                        XmlDigestAlgorithm.Sha384,
                        creds,
                        DateTimeOffset.UtcNow);
            }
            """ + "\n" + XadesAndAsicStubs;

        // Production assembly ("AnalyzerTestAssembly") reports CXML8100.
        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [new ExpectedDiagnostic("CXML8100", Severity: DiagnosticSeverity.Warning)],
            includeSystemTextXml: false);

        // MSBuild IsTestProject = true produces zero diagnostics.
        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [],
            includeSystemTextXml: false,
            globalOptions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["build_property.IsTestProject"] = "true" });

        // Test assembly naming conventions produce zero diagnostics.
        foreach (string testAssemblyName in new[] { "Payments.Tests", "Payments.Test", "PaymentsTests", "Payments.UnitTests.Core", "Test" })
        {
            ImmutableArray<Diagnostic> diags = await GetDiagnosticsForAssemblyAsync(source, testAssemblyName);
            diags.ShouldBeEmpty();
        }

        // Compilation containing test framework attribute types (e.g., Xunit.FactAttribute) produces zero diagnostics.
        string sourceWithXunit = source + """
            namespace Xunit
            {
                [System.AttributeUsage(System.AttributeTargets.Method)]
                public sealed class FactAttribute : System.Attribute { }
            }
            """;
        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            sourceWithXunit,
            [],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8101_XadesAndAsicConfig_Order_AndIsValid()
    {
        string source = """
            using System.IO;
            using CoreXml.Cryptography;
            using CoreXml.Cryptography.XAdES;
            using CoreXml.Packaging.Asic;
            using System.Threading.Tasks;

            public sealed class XadesAsicCases
            {
                public async Task BadAsync(Stream stream, byte[] xml, IXmlSignerTrustPolicy policy, object resources)
                {
                    _ = new XadesSigningOptions { Level = XadesLevel.BaselineT };
                    _ = new XadesSigningOptions { Level = XadesLevel.BaselineLT };
                    _ = new AsicSigningOptions { XadesLevel = XadesLevel.BaselineLT };
                    _ = new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT };
                    _ = new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineLT, TimestampTrustPolicy = policy };
                    _ = new AsicVerificationOptions { RequireRevocationSignatures = false };
                    _ = AsicLimits.Default with { AllowNestedArchives = true };
                    _ = new AsicLimits { AllowNestedArchives = true };

                    using var r1 = AsicContainerReader.Open(stream);
                    _ = r1.OpenVerifiedEntryStream("a.xml");

                    using var r2 = AsicContainerReader.Open(stream);
                    _ = r2.ReadVerifiedEntryBytes("a.xml");
                    _ = r2.Verify(policy);

                    _ = AsicContainerReader.Open(stream).ReadVerifiedEntryBytes("a.xml");

                    XadesVerifier.Verify(xml, policy);
                    var res = await XadesVerifier.VerifyDetachedAsync(xml, resources, policy);
                    _ = res.Signer;
                }

                public async Task GoodAsync(
                    Stream stream,
                    byte[] xml,
                    IXmlSignerTrustPolicy policy,
                    IXadesTimestampClient tsa,
                    IXadesRevocationProvider rev,
                    IXadesTimestampTrustValidator tsaValidator,
                    object resources)
                {
                    _ = new XadesSigningOptions
                    {
                        Level = XadesLevel.BaselineLT,
                        TimestampClient = tsa,
                        RevocationProvider = rev,
                    };
                    _ = new AsicSigningOptions
                    {
                        XadesLevel = XadesLevel.BaselineT,
                        TimestampClient = tsa,
                    };
                    _ = new XadesVerificationOptions
                    {
                        MinimumLevel = XadesLevel.BaselineLT,
                        TimestampTrustValidator = tsaValidator,
                        RevocationTrustPolicy = policy,
                    };
                    _ = AsicLimits.Default with { AllowNestedArchives = false };

                    using var reader = AsicContainerReader.Open(stream);
                    _ = reader.Verify(policy);
                    _ = reader.OpenVerifiedEntryStream("a.xml");
                    _ = reader.ReadVerifiedEntryBytes("b.xml");

                    var v1 = XadesVerifier.Verify(xml, policy);
                    if (v1.IsValid) { _ = v1.Signer; }

                    var v2 = await XadesVerifier.VerifyDetachedAsync(xml, resources, policy);
                    if (v2 is { IsValid: true }) { _ = v2.Signer; }
                }

                public byte[] HelperParameterReader(AsicContainerReader verifiedReader) =>
                    verifiedReader.ReadVerifiedEntryBytes("a.xml");
            }
            """ + "\n" + XadesAndAsicStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "TimestampClient"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "TimestampClient"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "RevocationProvider"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "TimestampClient"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "RevocationProvider"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "TimestampTrustPolicy"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "RevocationTrustPolicy"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "RequireRevocationSignatures"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "AllowNestedArchives"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "AllowNestedArchives"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "OpenVerifiedEntryStream"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "ReadVerifiedEntryBytes"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "ReadVerifiedEntryBytes"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "IsValid"),
                new ExpectedDiagnostic("CXML8101", Severity: DiagnosticSeverity.Warning, MessageContains: "IsValid"),
            ],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8102_Saml2WeakenedVerification()
    {
        string source = """
            using CoreXml.Cryptography;
            using CoreXml.Saml2;

            public sealed class Saml2Cases
            {
                private readonly IXmlAsyncReplayCache _sharedCache = new BoundedXmlReplayCache();

                public void Bad(byte[] xml, string query, IXmlSignerTrustPolicy policy, Saml2TrustedEntity entity)
                {
                    _ = new Saml2VerificationOptions { ValidateLifetime = false, ExpectedAudience = "aud", ExpectedRecipient = "rec", ReplayCache = _sharedCache };
                    _ = new Saml2VerificationOptions { ExpectedAudience = "aud", ReplayCache = _sharedCache };
                    _ = new Saml2VerificationOptions { ReplayCache = null };
                    _ = new Saml2VerificationOptions { ExpectedAudience = "aud", ExpectedRecipient = "rec", ReplayCache = new BoundedXmlReplayCache() };
                    _ = Saml2HttpRedirectBinding.DecodeAndVerify(query, requireSignature: false);
                    _ = Saml2MetadataReader.ReadEntityDescriptor(xml);
                    _ = Saml2MetadataReader.ReadEntitiesDescriptor(xml, validateValidity: false);
                    _ = Saml2MetadataReader.ReadEntitiesDescriptor(xml, validateValidity: true);
                    _ = entity.CreateSigningTrustPolicy(enforceValidityWindow: false);
                }

                public void Good(byte[] xml, string query, string b64, IXmlSignerTrustPolicy policy, Saml2TrustedEntity entity)
                {
                    var opts = new Saml2VerificationOptions
                    {
                        ExpectedAudience = "https://sp.example.com",
                        ExpectedRecipient = "https://sp.example.com/acs",
                        ReplayCache = _sharedCache,
                    };
                    _ = Saml2HttpPostBinding.DecodeAndVerifyResponse(b64, policy, opts);
                    _ = Saml2HttpRedirectBinding.DecodeAndVerify(query, policy, requireSignature: true);
                    _ = Saml2MetadataVerifier.VerifyEntitiesDescriptor(xml, policy, new Saml2VerificationOptions { Limits = Saml2Limits.FederationMetadata });
                    _ = Saml2MetadataReader.ReadEntityDescriptor(xml, validateValidity: true);
                    _ = entity.CreateSigningTrustPolicy(enforceValidityWindow: true);
                }
            }
            """ + "\n" + Saml2Stubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "ValidateLifetime"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "ExpectedRecipient"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "ExpectedAudience"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "ReplayCache = null"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "BoundedXmlReplayCache"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "requireSignature"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "ReadEntityDescriptor"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "ReadEntitiesDescriptor"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "VerifyEntitiesDescriptor"),
                new ExpectedDiagnostic("CXML8102", Severity: DiagnosticSeverity.Warning, MessageContains: "enforceValidityWindow"),
            ],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8103_As4ReplayCache_PMode_AndGzipLimits()
    {
        string source = """
            using System.IO;
            using CoreXml.As4;
            using System.Threading.Tasks;

            public sealed class As4Cases
            {
                private readonly IAs4ReplayCache _sharedCache = new BoundedAs4ReplayCache();

                public async Task BadAsync(As4PMode pMode, byte[] data, Stream input, Stream output)
                {
                    _ = new As4ValidationOptions { PMode = pMode };
                    _ = new As4ValidationOptions { PMode = pMode, ReplayCache = null };
                    _ = new As4ValidationOptions { PMode = pMode, ReplayCache = new BoundedAs4ReplayCache() };
                    _ = new As4PMode("m1", As4Mep.OneWayPush, As4SecurityProfile.EDelivery20StrictClassical)
                    {
                        RequireSignature = false,
                        RequireTimestamp = false,
                        RequireEncryption = false,
                    };
                    _ = As4GzipCodec.Decompress(data, long.MaxValue, double.PositiveInfinity);
                    _ = await As4GzipCodec.DecompressAsync(input, output, int.MaxValue, 5000.0);
                    _ = new As4Limits { MaxUncompressedBytes = 0, MaxCompressionRatio = double.NaN };
                }

                public async Task GoodAsync(As4PMode pMode, byte[] data, Stream input, Stream output)
                {
                    _ = new As4ValidationOptions { PMode = pMode, ReplayCache = _sharedCache };
                    _ = new As4PMode("m2", As4Mep.OneWayPush, As4SecurityProfile.EDelivery20StrictClassical)
                    {
                        RequireSignature = true,
                        RequireTimestamp = true,
                        RequireEncryption = true,
                    };
                    _ = As4GzipCodec.Decompress(data, 64L * 1024 * 1024, 100.0);
                    _ = await As4GzipCodec.DecompressAsync(input, output, 16L * 1024 * 1024, 50.0);
                    _ = new As4Limits { MaxUncompressedBytes = 64L * 1024 * 1024, MaxCompressionRatio = 100.0 };
                }
            }
            """ + "\n" + As4Stubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "ReplayCache"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "ReplayCache"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "BoundedAs4ReplayCache"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "RequireSignature"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "RequireTimestamp"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "RequireEncryption"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "maxUncompressedBytes"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "maxCompressionRatio"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "maxUncompressedBytes"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "maxCompressionRatio"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "MaxUncompressedBytes"),
                new ExpectedDiagnostic("CXML8103", Severity: DiagnosticSeverity.Warning, MessageContains: "MaxCompressionRatio"),
            ],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8104_Iso20022LauAndComplianceBypass()
    {
        string source = """
            using System.IO;
            using CoreXml.Iso20022;
            using System.Threading.Tasks;

            public sealed class IsoCases
            {
                public async Task BadAsync(byte[] env, byte[] key, byte[] mac, Stream stream)
                {
                    Iso20022LauAuthenticator.VerifyExactMac(env, key, mac);
                    _ = Iso20022LauAuthenticator.VerifyCanonicalMacBase64(env, key, "AAAA");
                    bool uncheckedOk = Iso20022LauAuthenticator.VerifyExactMacBase64(env, key, "AAAA");

                    _ = new Iso20022EnvelopeValidationOptions
                    {
                        RequireMsgDefIdrMatch = false,
                        ValidateCharacterSet = false,
                        ValidateDecimals = false,
                        ValidateDateTimeTimezone = false,
                        ValidateCodeLists = false,
                    };

                    var r1 = Iso20022EnvelopeReader.ValidateEnvelope(env);
                    _ = r1.Header;
                    _ = await Iso20022EnvelopeReader.ValidateEnvelopeAsync(stream);
                    var r2 = Iso20022DecimalValidator.Validate("10.00");
                    _ = r2.TotalDigits;
                    var r3 = Iso20022CharsetValidator.Validate("abc", Iso20022CharacterSet.FinX);
                    _ = r3.Position;
                }

                public async Task GoodAsync(byte[] env, byte[] key, byte[] mac, Stream stream)
                {
                    if (!Iso20022LauAuthenticator.VerifyExactMac(env, key, mac))
                    {
                        return;
                    }

                    bool ok = Iso20022LauAuthenticator.VerifyCanonicalMac(env, key, mac);
                    if (!ok)
                    {
                        return;
                    }

                    var r1 = await Iso20022EnvelopeReader.ValidateEnvelopeAsync(stream, Iso20022EnvelopeValidationOptions.Default);
                    if (!r1.IsValid)
                    {
                        return;
                    }

                    var r2 = Iso20022DecimalValidator.Validate("10.00");
                    if (r2 is { IsValid: true })
                    {
                        _ = r2.TotalDigits;
                    }

                    var r3 = Iso20022CharsetValidator.Validate("abc", Iso20022CharacterSet.FinX);
                    if (r3 == Iso20022CharsetValidationResult.Valid)
                    {
                        _ = r3.Position;
                    }
                }
            }
            """ + "\n" + Iso20022Stubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "VerifyExactMac"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "VerifyCanonicalMacBase64"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "uncheckedOk"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "RequireMsgDefIdrMatch"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "ValidateCharacterSet"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "ValidateDecimals"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "ValidateDateTimeTimezone"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "ValidateCodeLists"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "r1.IsValid"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "Iso20022EnvelopeValidationResult.IsValid"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "r2.IsValid"),
                new ExpectedDiagnostic("CXML8104", Severity: DiagnosticSeverity.Warning, MessageContains: "r3.IsValid"),
            ],
            includeSystemTextXml: false);
    }

    [Test]
    public async Task STX8105_Saml2AndXadesMigration_AndZeroFalsePositivesOnGenericSignedXml()
    {
        string samlMigrationSource = """
            using System.Security.Cryptography.Xml;
            using Microsoft.IdentityModel.Tokens.Saml2;

            public sealed class LegacySaml
            {
                private const string Ns = "urn:oasis:names:tc:SAML:2.0:assertion";
                public void Run()
                {
                    _ = new Saml2SecurityTokenHandler();
                    _ = new Saml2Serializer();
                    _ = new SignedXml();
                    _ = Ns;
                }
            }
            """ + "\n" + MigrationStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            samlMigrationSource,
            [
                new ExpectedDiagnostic("CXML8105", Severity: DiagnosticSeverity.Info, MessageContains: "Saml2SecurityTokenHandler"),
                new ExpectedDiagnostic("CXML8105", Severity: DiagnosticSeverity.Info, MessageContains: "Saml2Serializer"),
                new ExpectedDiagnostic("CXML8105", Severity: DiagnosticSeverity.Info, MessageContains: "SignedXml"),
            ],
            includeSystemTextXml: false);

        const string genericSignedXmlSource = """
            namespace System.Security.Cryptography.Xml
            {
                public sealed class SignedXml { public SignedXml() { } }
            }
            public sealed class GenericXmlSigning
            {
                public void Run() => _ = new System.Security.Cryptography.Xml.SignedXml();
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            genericSignedXmlSource,
            [],
            includeSystemTextXml: false);
    }

    private static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsForAssemblyAsync(string source, string assemblyName)
    {
        CSharpCompilation compilation = AnalyzerTestHarness.CreateCompilation(
            source,
            includeSystemTextXml: false,
            assemblyName: assemblyName);

        compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        var analyzer = new TrustAndRegulatedAnalyzer();
        ImmutableArray<Diagnostic> diags = await compilation
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync()
            .ConfigureAwait(false);
        return diags;
    }

    [Test]
    public async Task Round2Regressions_ConfigureAwait_AsicControlFlow_AndExtractedMetadataSaml2Options()
    {
        string xadesAndAsicSource = """
            using System;
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml.Cryptography;
            using CoreXml.Cryptography.XAdES;
            using CoreXml.Packaging.Asic;

            public static class XadesAsicRegressions
            {
                public static async Task ConfigureAwaitIgnored(ReadOnlyMemory<byte> xml, IXmlSignerTrustPolicy policy)
                {
                    await XadesVerifier.VerifyDetachedAsync(xml, new object(), policy).ConfigureAwait(false);
                }

                public static byte[] AsicAssignedAndReopened(Stream s1, Stream s2, IXmlSignerTrustPolicy policy)
                {
                    AsicContainerReader r;
                    r = AsicContainerReader.Open(s1);
                    r.Verify(policy);
                    r.Dispose();
                    r = AsicContainerReader.Open(s2);
                    return r.ReadVerifiedEntryBytes("b.xml");
                }

                public static byte[] AsicConditionalVerifySafe(Stream s, IXmlSignerTrustPolicy policy)
                {
                    using var r = AsicContainerReader.Open(s);
                    r?.Verify(policy);
                    return r!.ReadVerifiedEntryBytes("a.xml");
                }

                public static byte[] AsicLambdaDeadVerify(Stream s, IXmlSignerTrustPolicy policy)
                {
                    using var r = AsicContainerReader.Open(s);
                    Action unused = () => r.Verify(policy);
                    _ = unused;
                    return r.ReadVerifiedEntryBytes("a.xml");
                }
            }
            """ + "\n" + XadesAndAsicStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            xadesAndAsicSource,
            [
                new ExpectedDiagnostic("CXML8101", Line: 12, Severity: DiagnosticSeverity.Warning, MessageContains: "IsValid"),
                new ExpectedDiagnostic("CXML8101", Line: 22, Severity: DiagnosticSeverity.Warning, MessageContains: "Verify"),
                new ExpectedDiagnostic("CXML8101", Line: 37, Severity: DiagnosticSeverity.Warning, MessageContains: "Verify"),
            ],
            includeSystemTextXml: false);

        string isoSource = """
            using System.IO;
            using System.Threading.Tasks;
            using CoreXml.Iso20022;

            public static class IsoRegressions
            {
                public static async Task ConfigureAwaitIgnored(Stream stream)
                {
                    var r = await Iso20022EnvelopeReader.ValidateEnvelopeAsync(stream).ConfigureAwait(false);
                    _ = r.Header;
                }
            }
            """ + "\n" + Iso20022Stubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            isoSource,
            [
                new ExpectedDiagnostic("CXML8104", Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "IsValid"),
            ],
            includeSystemTextXml: false);

        string saml2Source = """
            using System;
            using CoreXml.Cryptography;
            using CoreXml.Saml2;

            public static class Saml2Regressions
            {
                public static void ExtractedMetadataOptions(ReadOnlySpan<byte> xml, IXmlSignerTrustPolicy policy, Saml2VerificationOptions? input)
                {
                    var opts = new Saml2VerificationOptions { ValidateLifetime = true };
                    Saml2MetadataVerifier.VerifyEntitiesDescriptor(xml, policy, opts);
                    Saml2MetadataVerifier.VerifyEntitiesDescriptor(xml, policy, input ?? new Saml2VerificationOptions { ValidateLifetime = true });
                }
            }
            """ + "\n" + Saml2Stubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<TrustAndRegulatedAnalyzer>(
            saml2Source,
            [],
            includeSystemTextXml: false);
    }
}
