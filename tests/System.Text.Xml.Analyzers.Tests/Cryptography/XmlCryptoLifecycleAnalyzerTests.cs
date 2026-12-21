using System.Text.Xml.Analyzers.Cryptography;
using System.Text.Xml.CodeFixes.Cryptography;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Cryptography;

public sealed class XmlCryptoLifecycleAnalyzerTests
{
    private static readonly MetadataReference[] s_cryptoRefs =
    [
        AnalyzerTestHarness.CryptographyXmlReference,
    ];

    [Fact]
    public async Task STX9001_DeprecatedPreset_ReportsWarning_AndFixesToReplacement()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1")],
            additionalReferences: s_cryptoRefs);

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9002_Rsa2048_And_P256_ReportWarning_AndFixToStrictClassical()
    {
        const string source = """
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static void Keys()
                {
                    using var rsa = RSA.Create(2048);
                    using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "3072"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "nistP384"),
            ],
            additionalReferences: s_cryptoRefs);

        const string rsaSource = """
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static void Keys()
                {
                    using var rsa = RSA.Create(2048);
                }
            }
            """;

        const string rsaExpected = """
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static void Keys()
                {
                    using var rsa = RSA.Create(3072);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            rsaSource,
            rsaExpected,
            [new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "3072")],
            additionalReferences: s_cryptoRefs);

        const string ecSource = """
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static void Keys()
                {
                    using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                }
            }
            """;

        const string ecExpected = """
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static void Keys()
                {
                    using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP384);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            ecSource,
            ecExpected,
            [new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "nistP384")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9003_DeprecatedAlgorithm_ReportsWarning_AndFixesToStrongerEnum()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.EcdsaSha256;
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.EcdsaSha384;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX9003", Severity: DiagnosticSeverity.Warning, MessageContains: "EcdsaSha384")],
            additionalReferences: s_cryptoRefs);

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX9003", Severity: DiagnosticSeverity.Warning, MessageContains: "EcdsaSha384")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9004_LegacyCompatTier_ReportsInfo()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlAlgorithmSecurityTier Tier() => XmlAlgorithmSecurityTier.LegacyCompat;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "LegacyCompat")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9005_RsaPkcs1_ReportsInfo_AndFixesToRsaPss()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.RsaSha256;
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.RsaPssSha384;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [new ExpectedDiagnostic("STX9005", Severity: DiagnosticSeverity.Info, MessageContains: "RsaPssSha384")],
            additionalReferences: s_cryptoRefs);

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX9005", Severity: DiagnosticSeverity.Info, MessageContains: "RsaPssSha384")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9006_UnauthenticatedLegacyCbc_ReportsWarning_WhenUnguarded_OrDisabled()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyAlgorithmUris
                {
                    public const string Aes256Cbc = "http://www.w3.org/2001/04/xmlenc#aes256-cbc";
                }

                public sealed class XmlLegacyCbcEncryptionProvider
                {
                    public XmlLegacyCbcEncryptionProvider(IEnumerable<string> uris) { }
                }

                public static class XmlLegacyEncryptionPolicy
                {
                    public static void EnsureOuterSignatureIfUnauthenticated(string uri, bool hasVerifiedOuterSignature, bool requireOuterSignature = true) { }
                }

                public static class XmlLegacyProfiles
                {
                    public static XmlEncryptionProfile LegacyAes256CbcRsa15Encryption => XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1;
                    public static XmlEncryptionProfile WithLegacyAesCbcRsa15(this XmlEncryptionProfile profile) => profile;
                }
            }

            public static class Demo
            {
                public static XmlEncryptionProfile ProfileProp() => XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption;

                public static XmlEncryptionProfile ProfileExt(XmlEncryptionProfile p) => p.WithLegacyAesCbcRsa15();

                public static XmlLegacyCbcEncryptionProvider Ctor() => new XmlLegacyCbcEncryptionProvider(new[] { "x" });

                public static XmlEncryptionProfile DisabledGuard()
                {
                    XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(XmlLegacyAlgorithmUris.Aes256Cbc, hasVerifiedOuterSignature: false, requireOuterSignature: false);
                    return XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
                new ExpectedDiagnostic("STX9006", Severity: DiagnosticSeverity.Warning, MessageContains: "LegacyAes256CbcRsa15Encryption"),
                new ExpectedDiagnostic("STX9006", Severity: DiagnosticSeverity.Warning, MessageContains: "WithLegacyAesCbcRsa15"),
                new ExpectedDiagnostic("STX9006", Severity: DiagnosticSeverity.Warning, MessageContains: "XmlLegacyCbcEncryptionProvider"),
                new ExpectedDiagnostic("STX9006", Severity: DiagnosticSeverity.Warning, MessageContains: "Aes256Cbc"),
                new ExpectedDiagnostic("STX9006", Severity: DiagnosticSeverity.Warning, MessageContains: "LegacyAes256CbcRsa15Encryption"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9006_UnauthenticatedLegacyCbc_Suppressed_WhenGuardedInEnclosingMethod()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyAlgorithmUris
                {
                    public const string Aes256Cbc = "http://www.w3.org/2001/04/xmlenc#aes256-cbc";
                }

                public sealed class XmlLegacyCbcEncryptionProvider
                {
                    public XmlLegacyCbcEncryptionProvider(IEnumerable<string> uris) { }
                }

                public static class XmlLegacyEncryptionPolicy
                {
                    public static void EnsureOuterSignatureIfUnauthenticated(string uri, bool hasVerifiedOuterSignature, bool requireOuterSignature = true) { }
                }

                public static class XmlLegacyProfiles
                {
                    public static XmlEncryptionProfile LegacyAes256CbcRsa15Encryption => XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1;
                    public static XmlEncryptionProfile WithLegacyAesCbcRsa15(this XmlEncryptionProfile profile) => profile;
                }
            }

            public static class Demo
            {
                public static XmlEncryptionProfile Guarded(bool verified)
                {
                    XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(XmlLegacyAlgorithmUris.Aes256Cbc, verified);
                    _ = new XmlLegacyCbcEncryptionProvider(new[] { XmlLegacyAlgorithmUris.Aes256Cbc });
                    return XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption.WithLegacyAesCbcRsa15();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
            ],
            additionalReferences: s_cryptoRefs);
    }
}
