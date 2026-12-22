using System.Collections.Generic;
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

    private static readonly IReadOnlyDictionary<string, ReportDiagnostic> s_enableStx9008 =
        new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal)
        {
            ["STX9008"] = ReportDiagnostic.Info,
        };

    [Fact]
    public async Task STX9001_DeprecatedPreset_ReportsWarning_WithTargetEviction_AndFixesToReplacement()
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
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "target eviction: 2.0")],
            additionalReferences: s_cryptoRefs);

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1")],
            equivalenceKey: "STX9_Replace_STX9001_EnvelopedStrictClassicalExcC14nV1",
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9001_TwoPathLegacyMirror_OfferedOnlyWhenLegacyReferenced_AndAddsUsingIfMissing()
    {
        const string sourceWithoutLegacy = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
            }
            """;

        // Without Legacy assembly/type in compilation, only the single primary fix exists (equivalenceKey: null asserts Assert.Single).
        const string primaryExpected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            sourceWithoutLegacy,
            primaryExpected,
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1")],
            additionalReferences: s_cryptoRefs);

        const string legacyStub = """
            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static System.Text.Xml.Cryptography.XmlSignatureProfile Stage2ClassicalMirrorSignature =>
                        System.Text.Xml.Cryptography.XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                }
            }
            """;

        const string sourceWithLegacyNoUsing = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
            }
            """ + "\n" + legacyStub;

        const string mirrorExpectedAddedUsing = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlLegacyProfiles.Stage2ClassicalMirrorSignature;
            }
            """ + "\n" + legacyStub;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            sourceWithLegacyNoUsing,
            mirrorExpectedAddedUsing,
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1")],
            equivalenceKey: "STX9_LegacyMirror_Stage2ClassicalMirrorSignature",
            additionalReferences: s_cryptoRefs);

        const string sourceWithLegacyExistingUsing = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
            }
            """ + "\n" + legacyStub;

        const string mirrorExpectedExistingUsing = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            public static class Demo
            {
                public static XmlSignatureProfile Get() => XmlLegacyProfiles.Stage2ClassicalMirrorSignature;
            }
            """ + "\n" + legacyStub;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            sourceWithLegacyExistingUsing,
            mirrorExpectedExistingUsing,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1"),
            ],
            equivalenceKey: "STX9_LegacyMirror_Stage2ClassicalMirrorSignature",
            additionalReferences: s_cryptoRefs);

        // Wait: verify Fix-All batches cleanly using the primary equivalence key.
        const string fixAllSource = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile A() => XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
                public static XmlSignatureProfile B() => XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
            }
            """ + "\n" + legacyStub;

        const string fixAllExpected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile A() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                public static XmlSignatureProfile B() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }
            """ + "\n" + legacyStub;

        await AnalyzerTestHarness.VerifyFixAllAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            fixAllSource,
            fixAllExpected,
            [
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "EnvelopedStrictClassicalExcC14nV1"),
            ],
            equivalenceKey: "STX9_Replace_STX9001_EnvelopedStrictClassicalExcC14nV1",
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9001_MethodSymbol_And_AllFiveLifecycleStages_WorkWithoutDoubleReports()
    {
        const string source = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.As4
            {
                public sealed class As4PMode
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(CreateEDelivery115StrictClassical), TargetEvictionVersion = "2.0")]
                    public static As4PMode CreateEDelivery115() => new();

                    public static As4PMode CreateEDelivery115StrictClassical() => new();
                }
            }

            namespace Synthetic.Future
            {
                public static class FutureProfiles
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Preview, XmlAlgorithmSecurityTier.PostQuantum)]
                    public static string Stage0Preview => "p";

                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Active, XmlAlgorithmSecurityTier.ClassicalStrong)]
                    public static string Stage1Active => "a";

                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = "PqDefault", TargetEvictionVersion = "3.0")]
                    public static string Stage2Rsa3072 => "r";

                    public static string PqDefault => "pq";
                }

                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = "NewProfile", TargetEvictionVersion = "2.0")]
                public sealed class DeprecatedType { }

                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat)]
                public static class EvictedContainer
                {
                    public static string EvictedMember() => "e";

                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(ReplacementMember), TargetEvictionVersion = "4.0")]
                    public static string DeprecatedInEvictedContainer() => "d";

                    public static string ReplacementMember() => "r";
                }
            }

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class LegacyApis
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewMirror), TargetEvictionVersion = "3.0")]
                    public static string OldMirror => "old";

                    public static string NewMirror => "new";
                }
            }

            public static class Demo
            {
                public static object UseAll()
                {
                    _ = System.Text.Xml.As4.As4PMode.CreateEDelivery115();
                    _ = Synthetic.Future.FutureProfiles.Stage0Preview;
                    _ = Synthetic.Future.FutureProfiles.Stage1Active;
                    _ = Synthetic.Future.FutureProfiles.Stage2Rsa3072;
                    _ = new Synthetic.Future.DeprecatedType();
                    Synthetic.Future.DeprecatedType? typed = null;
                    _ = typeof(Synthetic.Future.DeprecatedType);
                    _ = Synthetic.Future.EvictedContainer.EvictedMember();
                    _ = Synthetic.Future.EvictedContainer.DeprecatedInEvictedContainer();
                    _ = LegacyApis.OldMirror;
                    return typed!;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "CreateEDelivery115StrictClassical"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "target eviction: 3.0"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "DeprecatedType"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "DeprecatedType"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "DeprecatedType"),
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "EvictedContainer.EvictedMember"),
                new ExpectedDiagnostic("STX9007", Severity: DiagnosticSeverity.Warning, MessageContains: "ReplacementMember"),
                new ExpectedDiagnostic("STX9007", Severity: DiagnosticSeverity.Warning, MessageContains: "NewMirror"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9001_MethodInvocation_CodeFix_And_STX9007_CodeFix()
    {
        const string methodSource = """
            using System.Text.Xml.Cryptography;

            namespace System.Text.Xml.As4
            {
                public sealed class As4PMode
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(CreateEDelivery115StrictClassical), TargetEvictionVersion = "2.0")]
                    public static As4PMode CreateEDelivery115() => new();

                    public static As4PMode CreateEDelivery115StrictClassical() => new();
                }
            }

            public static class Demo
            {
                public static System.Text.Xml.As4.As4PMode Create() => System.Text.Xml.As4.As4PMode.CreateEDelivery115();
            }
            """;

        const string methodExpected = """
            using System.Text.Xml.Cryptography;

            namespace System.Text.Xml.As4
            {
                public sealed class As4PMode
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(CreateEDelivery115StrictClassical), TargetEvictionVersion = "2.0")]
                    public static As4PMode CreateEDelivery115() => new();

                    public static As4PMode CreateEDelivery115StrictClassical() => new();
                }
            }

            public static class Demo
            {
                public static System.Text.Xml.As4.As4PMode Create() => System.Text.Xml.As4.As4PMode.CreateEDelivery115StrictClassical();
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            methodSource,
            methodExpected,
            [new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "target eviction: 2.0")],
            additionalReferences: s_cryptoRefs);

        const string legacySource = """
            using System.Text.Xml.Cryptography;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class LegacyApis
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewMirror), TargetEvictionVersion = "3.0")]
                    public static string OldMirror => "old";

                    public static string NewMirror => "new";
                }
            }

            public static class Demo
            {
                public static string Get() => System.Text.Xml.Cryptography.Legacy.LegacyApis.OldMirror;
            }
            """;

        const string legacyExpected = """
            using System.Text.Xml.Cryptography;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class LegacyApis
                {
                    [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewMirror), TargetEvictionVersion = "3.0")]
                    public static string OldMirror => "old";

                    public static string NewMirror => "new";
                }
            }

            public static class Demo
            {
                public static string Get() => System.Text.Xml.Cryptography.Legacy.LegacyApis.NewMirror;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            legacySource,
            legacyExpected,
            [new ExpectedDiagnostic("STX9007", Severity: DiagnosticSeverity.Warning, MessageContains: "target eviction: 3.0")],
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
    public async Task STX9002_ImplicitObjectCreation_ObjectInitializer_Factories_And_AsicEpubUsings()
    {
        const string source = """
            using System.Security.Cryptography;
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.XAdES;
            using System.Text.Xml.Iso20022;
            using System.Text.Xml.Media.Imf;
            using System.Text.Xml.Packaging.Asic;

            namespace System.Text.Xml.Cryptography.XAdES
            {
                public sealed class XadesSigningOptions
                {
                    public int MinimumRsaKeySizeBits { get; init; } = 3072;
                }

                public static class XadesTimestampCodec
                {
                    public static void ParseAndValidateTimestampToken(int minimumRsaKeySizeBits = 2048) { }
                }
            }

            namespace System.Text.Xml.Iso20022
            {
                public sealed class Iso20022SignatureProfile
                {
                    public static Iso20022SignatureProfile Create(int minimumRsaKeySizeBits = 2048) => new();
                }
            }

            namespace System.Text.Xml.Media.Imf
            {
                public sealed class SmpteSt4302TrustPolicy
                {
                    public static SmpteSt4302TrustPolicy CreateStrictClassical(int minimumRsaKeySizeBits = 3072) => new();
                }
            }

            namespace System.Text.Xml.Packaging.Asic
            {
                public sealed class AsicSigningOptions
                {
                    public int MinimumRsaKeySizeBits { get; init; } = 3072;
                }
            }

            public static class Demo
            {
                public static void Test()
                {
                    XmlKeyConstraintPolicy p = new(minimumRsaKeySizeBits: 2048);
                    _ = new XadesSigningOptions { MinimumRsaKeySizeBits = 2048 };
                    _ = new AsicSigningOptions { MinimumRsaKeySizeBits = 2048 };
                    XadesTimestampCodec.ParseAndValidateTimestampToken(minimumRsaKeySizeBits: 2048);
                    _ = Iso20022SignatureProfile.Create(minimumRsaKeySizeBits: 2048);
                    _ = SmpteSt4302TrustPolicy.CreateStrictClassical(minimumRsaKeySizeBits: 2048);
                    using var rsa = RSA.Create(2048);
                    _ = p;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "2048"),
            ],
            additionalReferences: s_cryptoRefs);

        const string initSource = """
            using System.Text.Xml.Cryptography.XAdES;

            namespace System.Text.Xml.Cryptography.XAdES
            {
                public sealed class XadesSigningOptions
                {
                    public int MinimumRsaKeySizeBits { get; init; } = 3072;
                }
            }

            public static class Demo
            {
                public static XadesSigningOptions Make() => new XadesSigningOptions { MinimumRsaKeySizeBits = 2048 };
            }
            """;

        const string initExpected = """
            using System.Text.Xml.Cryptography.XAdES;

            namespace System.Text.Xml.Cryptography.XAdES
            {
                public sealed class XadesSigningOptions
                {
                    public int MinimumRsaKeySizeBits { get; init; } = 3072;
                }
            }

            public static class Demo
            {
                public static XadesSigningOptions Make() => new XadesSigningOptions { MinimumRsaKeySizeBits = 3072 };
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            initSource,
            initExpected,
            [new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "MinimumRsaKeySizeBits")],
            additionalReferences: s_cryptoRefs);

        const string epubSource = """
            using System.Security.Cryptography;
            using System.Text.Xml.Epub;

            namespace System.Text.Xml.Epub { public static class EpubStub { } }

            public static class Demo
            {
                public static void Keys()
                {
                    using var rsa = RSA.Create(2048);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            epubSource,
            [new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "3072")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9003_MetadataDrivenEnum_And_XmlEcCurveReportsSTX9002Only()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public enum SyntheticAlg
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(StrongAlg))]
                WeakAlg = 1,
                StrongAlg = 2,
            }

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.EcdsaSha256;
                public static XmlEcCurve Curve() => XmlEcCurve.NistP256;
                public static SyntheticAlg Custom() => SyntheticAlg.WeakAlg;
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9003", Severity: DiagnosticSeverity.Warning, MessageContains: "EcdsaSha384"),
                new ExpectedDiagnostic("STX9002", Severity: DiagnosticSeverity.Warning, MessageContains: "NistP384"),
                new ExpectedDiagnostic("STX9003", Severity: DiagnosticSeverity.Warning, MessageContains: "StrongAlg"),
            ],
            additionalReferences: s_cryptoRefs);

        const string fixSource = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.EcdsaSha256;
            }
            """;

        const string fixExpected = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureAlgorithm Alg() => XmlSignatureAlgorithm.EcdsaSha384;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            fixSource,
            fixExpected,
            [new ExpectedDiagnostic("STX9003", Severity: DiagnosticSeverity.Warning, MessageContains: "EcdsaSha384")],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9004_LegacyCompatTier_And_EvictedSymbols_ReportInfo_WithoutDoubleReport()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat)]
            public sealed class EvictedType { }

            public static class EvictedHolder
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat)]
                public static string EvictedProp => "p";

                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat)]
                public static readonly string EvictedField = "f";

                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat)]
                public static string EvictedMethod() => "m";
            }

            public static class Demo
            {
                public static XmlAlgorithmSecurityTier Tier() => XmlAlgorithmSecurityTier.LegacyCompat;
                public static void UseEvicted()
                {
                    _ = EvictedHolder.EvictedProp;
                    _ = EvictedHolder.EvictedField;
                    _ = EvictedHolder.EvictedMethod();
                    _ = new EvictedType();
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "LegacyCompat"),
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "EvictedProp"),
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "EvictedField"),
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "EvictedMethod"),
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "EvictedType"),
            ],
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

    [Fact]
    public async Task STX9008_DisabledByDefault_And_ReportsWhenEnabled()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile ActiveClassical() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            #pragma warning disable STXPQC001
                public static XmlSignatureProfile TransitionPreset() => XmlSignatureProfile.TransitionPostQuantumStrictClassicalV1;
                public static XmlSignatureProfile PqPreset() => XmlSignatureProfile.PostQuantumV1;
            #pragma warning restore STXPQC001
            }
            """;

        // Disabled by default: zero diagnostics.
        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [],
            additionalReferences: s_cryptoRefs);

        // Enabled via specificDiagnosticOptions: reports only on active classical preset, not PQ/transition presets.
        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9008", Severity: DiagnosticSeverity.Info, MessageContains: "TransitionPostQuantumStrictClassicalV1"),
            ],
            additionalReferences: s_cryptoRefs,
            specificDiagnosticOptions: s_enableStx9008);
    }

    [Fact]
    public async Task STX9009_EvictedAlgorithmUri_FlaggedOutsideLegacy_AndSuppressedInsideLegacy()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                private const string RsaSha1 = "http://www.w3.org/2000/09/xmldsig#rsa-sha1";

                public static XmlSignatureProfile BadWithCryptoProviders() =>
                    XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.WithCryptoProviders(
                        XmlCryptoProviderSet.Empty,
                        outboundSignatureAlgorithmUri: RsaSha1,
                        allowedSignatureAlgorithmUris: ["http://www.w3.org/2000/09/xmldsig#sha1"]);

                public static XmlEncryptionProfile BadArrayInit() =>
                    XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1.WithCryptoProviders(
                        XmlCryptoProviderSet.Empty,
                        allowedContentEncryptionAlgorithmUris: new[] { "http://www.w3.org/2001/04/xmlenc#aes256-cbc" },
                        allowedKeyManagementAlgorithmUris: ["http://www.w3.org/2001/04/xmlenc#rsa-1_5", "http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p"]);
            }

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class AllowedInsideLegacy
                {
                    public static XmlEncryptionProfile Ok() =>
                        XmlEncryptionProfile.Aes256GcmRsaOaepSha256StrictClassicalV1.WithCryptoProviders(
                            XmlCryptoProviderSet.Empty,
                            allowedContentEncryptionAlgorithmUris: ["http://www.w3.org/2001/04/xmlenc#aes128-cbc"]);
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "rsa-sha1"),
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "#sha1"),
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "aes256-cbc"),
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "rsa-1_5"),
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "rsa-oaep-mgf1p"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task ZeroOverheadGating_NoCryptoReferences_EmitsZeroDiagnostics()
    {
        const string source = """
            using System.Security.Cryptography;

            public static class PlainApp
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
            [],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX9001_ImplicitObjectCreation_ReportsOnceOnTypeDeclaration_NotDoubleReportOnNew()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewOptions), TargetEvictionVersion = "2.0")]
                public sealed class OldOptions { }
                public sealed class NewOptions { }

                public static void Build()
                {
                    OldOptions opts = new();
                    _ = opts;
                }

                public static OldOptions ReturnImplicit() => new();
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9001", Line: 11, Severity: DiagnosticSeverity.Warning, MessageContains: "OldOptions"),
                new ExpectedDiagnostic("STX9001", Line: 15, Severity: DiagnosticSeverity.Warning, MessageContains: "OldOptions"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9009_ObjectInitializer_And_SpreadElement_Detected()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Text.Xml.Cryptography;

            public static class Demo
            {
                public static XmlSignatureProfile BadSpreadAndList() =>
                    XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1.WithCryptoProviders(
                        XmlCryptoProviderSet.Empty,
                        allowedSignatureAlgorithmUris: new List<string> { "http://www.w3.org/2000/09/xmldsig#rsa-sha1" },
                        allowedDigestAlgorithmUris: [.. new[] { "http://www.w3.org/2000/09/xmldsig#sha1" }]);
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "rsa-sha1"),
                new ExpectedDiagnostic("STX9009", Severity: DiagnosticSeverity.Warning, MessageContains: "#sha1"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9004_EvictedProperty_InObjectInitializer_ReportsInfo()
    {
        const string source = """
            using System.Text.Xml.Cryptography;

            public sealed class FakeImfOptions
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Evicted, XmlAlgorithmSecurityTier.LegacyCompat, Reason = "Non-cryptographic bit-rot only.")]
                public bool AllowLegacySha1BitRotCheck { get; init; }
            }

            public static class Demo
            {
                public static FakeImfOptions Create() => new FakeImfOptions { AllowLegacySha1BitRotCheck = true };
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9004", Line: 11, Severity: DiagnosticSeverity.Info, MessageContains: "AllowLegacySha1BitRotCheck"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9001_LegacyMirror_CodeFix_RejectsNonLegacyProfilesPrefix_AndNonCallableMethodMirror()
    {
        const string source = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                }
            }

            public static class OtherHost
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewMethod), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2Mirror")]
                public static XmlSignatureProfile OldMethod() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;

                public static XmlSignatureProfile NewMethod() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class Demo
            {
                public static XmlSignatureProfile Run() => OtherHost.OldMethod();
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                }
            }

            public static class OtherHost
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewMethod), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Stage2Mirror")]
                public static XmlSignatureProfile OldMethod() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;

                public static XmlSignatureProfile NewMethod() => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class Demo
            {
                public static XmlSignatureProfile Run() => OtherHost.NewMethod();
            }
            """;

        // Because equivalenceKey is null, VerifyCodeFixAsync asserts Assert.Single(actions) — proving Stage2Mirror (property) is NOT offered on OldMethod().
        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "OldMethod"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9001_DeprecatedCtor_OnActiveType_TargetTypedNew_ReportsWarning()
    {
        const string source = """
            using System;
            using System.Text.Xml.Cryptography;

            namespace System.Text.Xml.Cryptography
            {
                public enum XmlCryptoLifecycleStage { Active = 1, Deprecated = 2, Evicted = 3 }
                public enum XmlAlgorithmSecurityTier { LegacyCompat = 0, ClassicalStrong = 1, PostQuantum = 2 }

                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Constructor, Inherited = false)]
                public sealed class XmlAlgorithmLifecycleAttribute : Attribute
                {
                    public XmlAlgorithmLifecycleAttribute(XmlCryptoLifecycleStage stage, XmlAlgorithmSecurityTier securityTier)
                    {
                        Stage = stage;
                        SecurityTier = securityTier;
                    }

                    public XmlCryptoLifecycleStage Stage { get; }
                    public XmlAlgorithmSecurityTier SecurityTier { get; }
                    public string? Replacement { get; set; }
                    public string? TargetEvictionVersion { get; set; }
                }
            }

            public sealed class ActiveType
            {
                public ActiveType() { }

                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = "ActiveType()")]
                public ActiveType(int legacyFlag) { }
            }

            public static class Demo
            {
                public static ActiveType Create()
                {
                    ActiveType x = new(1);
                    return x;
                }
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("STX9001", Line: 37, Severity: DiagnosticSeverity.Warning, MessageContains: "ActiveType"),
            ],
            includeSystemTextXml: false);
    }

    [Fact]
    public async Task STX9001_LegacyMirror_CodeFix_RejectsNonLegacyProfilesPrefix()
    {
        const string source = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                }
            }

            public static class FakeProfiles
            {
                public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class OtherHost
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewProp), LegacyMirror = "FakeProfiles.Stage2Mirror")]
                public static XmlSignatureProfile OldProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;

                public static XmlSignatureProfile NewProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class Demo
            {
                public static XmlSignatureProfile Run() => OtherHost.OldProp;
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                }
            }

            public static class FakeProfiles
            {
                public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class OtherHost
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewProp), LegacyMirror = "FakeProfiles.Stage2Mirror")]
                public static XmlSignatureProfile OldProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;

                public static XmlSignatureProfile NewProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class Demo
            {
                public static XmlSignatureProfile Run() => OtherHost.NewProp;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "OldProp"),
            ],
            additionalReferences: s_cryptoRefs);
    }

    [Fact]
    public async Task STX9001_LegacyMirror_CodeFix_RejectsMultiSegmentSuffix()
    {
        const string source = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static class Nested
                    {
                        public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                    }
                }
            }

            public static class OtherHost
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewProp), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Nested.Stage2Mirror")]
                public static XmlSignatureProfile OldProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;

                public static XmlSignatureProfile NewProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class Demo
            {
                public static XmlSignatureProfile Run() => OtherHost.OldProp;
            }
            """;

        const string expected = """
            using System.Text.Xml.Cryptography;
            using System.Text.Xml.Cryptography.Legacy;

            namespace System.Text.Xml.Cryptography.Legacy
            {
                public static class XmlLegacyProfiles
                {
                    public static class Nested
                    {
                        public static XmlSignatureProfile Stage2Mirror { get; } = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
                    }
                }
            }

            public static class OtherHost
            {
                [XmlAlgorithmLifecycle(XmlCryptoLifecycleStage.Deprecated, XmlAlgorithmSecurityTier.LegacyCompat, Replacement = nameof(NewProp), LegacyMirror = "System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles.Nested.Stage2Mirror")]
                public static XmlSignatureProfile OldProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;

                public static XmlSignatureProfile NewProp => XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1;
            }

            public static class Demo
            {
                public static XmlSignatureProfile Run() => OtherHost.NewProp;
            }
            """;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [
                new ExpectedDiagnostic("STX9004", Severity: DiagnosticSeverity.Info, MessageContains: "System.Text.Xml.Cryptography.Legacy"),
                new ExpectedDiagnostic("STX9001", Severity: DiagnosticSeverity.Warning, MessageContains: "OldProp"),
            ],
            additionalReferences: s_cryptoRefs);
    }
}
