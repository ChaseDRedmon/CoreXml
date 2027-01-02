using CoreXml.Analyzers.Cryptography;
using CoreXml.CodeFixes.Cryptography;
using Microsoft.CodeAnalysis;
using NUnit.Framework;

namespace CoreXml.Analyzers.Tests.Cryptography;

public sealed class ImplicitStage2ProfileAnalyzerTests
{
    private const string OptionStubs = """
        namespace CoreXml.Cryptography
        {
            public sealed class XmlSignatureProfile
            {
                public static XmlSignatureProfile Saml2EnvelopedRsaSha256V1 { get; } = new();
                public static XmlSignatureProfile Saml2EnvelopedStrictClassicalV1 { get; } = new();
            }
        }

        namespace CoreXml.Saml2
        {
            using CoreXml.Cryptography;

            public static class Saml2SignatureProfiles
            {
                public static XmlSignatureProfile ModernV1 { get; } = new();
                public static XmlSignatureProfile StrictClassicalV1 { get; } = new();
            }

            public sealed class Saml2VerificationOptions
            {
                public XmlSignatureProfile SignatureProfile { get; init; } = Saml2SignatureProfiles.ModernV1;
            }
        }

        namespace CoreXml.CoreWCF.Security
        {
            using CoreXml.Cryptography;

            public sealed class WsSecuritySoapProfile
            {
                public static WsSecuritySoapProfile Soap12SignedBodyAndTimestampV1 { get; } = new();
                public static WsSecuritySoapProfile Soap12SignedBodyAndTimestampStrictClassicalV1 { get; } = new();
            }

            public sealed class SoapAttachmentSecurityProfile
            {
                public static SoapAttachmentSecurityProfile MtomXopBinarySignedV1 { get; } = new();
                public static SoapAttachmentSecurityProfile MtomXopBinarySignedStrictClassicalV1 { get; } = new();
            }

            public sealed class XuaSamlValidationOptions
            {
                public XmlSignatureProfile? SignatureProfile { get; init; }
            }

            public sealed class WsSecuritySoapValidationOptions
            {
                public WsSecuritySoapProfile Profile { get; init; } = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1;
            }

            public sealed class SoapAttachmentValidationOptions
            {
                public SoapAttachmentSecurityProfile Profile { get; init; } = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1;
            }
        }
        """;

    [Test]
    public async Task STX9001_OmittedOrNullStage2ProfileDefaults_ReportWarningsAcrossAllFourOptionTypes()
    {
        string source = """
            using CoreXml.Cryptography;
            using CoreXml.Saml2;
            using CoreXml.CoreWCF.Security;

            public static class Demo
            {
                public static void Check()
                {
                    var xuaOmitted = new XuaSamlValidationOptions();
                    var xuaNull = new XuaSamlValidationOptions { SignatureProfile = null };
                    var samlOmitted = new Saml2VerificationOptions();
                    var wsOmitted = new WsSecuritySoapValidationOptions();
                    var attOmitted = new SoapAttachmentValidationOptions();

                    var xuaSafe = new XuaSamlValidationOptions { SignatureProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1 };
                    var samlSafe = new Saml2VerificationOptions { SignatureProfile = Saml2SignatureProfiles.StrictClassicalV1 };
                    var wsSafe = new WsSecuritySoapValidationOptions { Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1 };
                    var attSafe = new SoapAttachmentValidationOptions { Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedStrictClassicalV1 };
                    _ = (xuaOmitted, xuaNull, samlOmitted, wsOmitted, attOmitted, xuaSafe, samlSafe, wsSafe, attSafe);
                }
            }
            """ + "\n" + OptionStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML9001", Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2EnvelopedRsaSha256V1"),
                new ExpectedDiagnostic("CXML9001", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2EnvelopedRsaSha256V1"),
                new ExpectedDiagnostic("CXML9001", Line: 12, Severity: DiagnosticSeverity.Warning, MessageContains: "Soap12SignedBodyAndTimestampV1"),
                new ExpectedDiagnostic("CXML9001", Line: 13, Severity: DiagnosticSeverity.Warning, MessageContains: "MtomXopBinarySignedV1"),
            ]);

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [
                new ExpectedDiagnostic("CXML9001", Line: 9, Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2EnvelopedRsaSha256V1"),
                new ExpectedDiagnostic("CXML9001", Line: 10, Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2EnvelopedRsaSha256V1"),
                new ExpectedDiagnostic("CXML9008", Line: 11, Severity: DiagnosticSeverity.Info, MessageContains: "ModernV1"),
                new ExpectedDiagnostic("CXML9001", Line: 12, Severity: DiagnosticSeverity.Warning, MessageContains: "Soap12SignedBodyAndTimestampV1"),
                new ExpectedDiagnostic("CXML9001", Line: 13, Severity: DiagnosticSeverity.Warning, MessageContains: "MtomXopBinarySignedV1"),
            ],
            specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal)
            {
                ["CXML9008"] = ReportDiagnostic.Info,
            });
    }

    [Test]
    public async Task STX9001_OmittedSaml2Profile_UsesModernV1_ZeroDefaultWarning_AndReportsCXML9008WhenEnabled()
    {
        string source = """
            using CoreXml.Saml2;

            public static class Demo
            {
                public static Saml2VerificationOptions Create() => new Saml2VerificationOptions();
            }
            """ + "\n" + OptionStubs;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(source, []);

        await AnalyzerTestHarness.VerifyAnalyzerAsync<XmlCryptoLifecycleAnalyzer>(
            source,
            [new ExpectedDiagnostic("CXML9008", Line: 5, Severity: DiagnosticSeverity.Info, MessageContains: "StrictClassicalV1")],
            specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>(StringComparer.Ordinal)
            {
                ["CXML9008"] = ReportDiagnostic.Info,
            });
    }

    [Test]
    public async Task STX9001_OmittedWsSecurityProfile_CodeFixAddsStrictClassicalInitializer()
    {
        string source = """
            using CoreXml.CoreWCF.Security;

            public static class Demo
            {
                public static WsSecuritySoapValidationOptions Create() => new WsSecuritySoapValidationOptions();
            }
            """ + "\n" + OptionStubs;

        string expected = """
            using CoreXml.CoreWCF.Security;

            public static class Demo
            {
                public static WsSecuritySoapValidationOptions Create() => new WsSecuritySoapValidationOptions { Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1 };
            }
            """ + "\n" + OptionStubs;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML9001", Line: 5, Severity: DiagnosticSeverity.Warning, MessageContains: "StrictClassicalV1")]);
    }

    [Test]
    public async Task STX9001_ExplicitNullXuaProfile_CodeFixReplacesNullWithStrictClassical()
    {
        string source = """
            using CoreXml.CoreWCF.Security;

            public static class Demo
            {
                public static XuaSamlValidationOptions Create() => new XuaSamlValidationOptions { SignatureProfile = null };
            }
            """ + "\n" + OptionStubs;

        string expected = """
            using CoreXml.CoreWCF.Security;
            using CoreXml.Cryptography;

            public static class Demo
            {
                public static XuaSamlValidationOptions Create() => new XuaSamlValidationOptions { SignatureProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1 };
            }
            """ + "\n" + OptionStubs;

        await AnalyzerTestHarness.VerifyCodeFixAsync<XmlCryptoLifecycleAnalyzer, XmlCryptoLifecycleCodeFixProvider>(
            source,
            expected,
            [new ExpectedDiagnostic("CXML9001", Line: 5, Severity: DiagnosticSeverity.Warning, MessageContains: "Saml2EnvelopedStrictClassicalV1")]);
    }
}
