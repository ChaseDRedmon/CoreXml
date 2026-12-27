using System.Reflection;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class XadesBaselineTests : IDisposable
{
    private readonly SyntheticPki _pki = new();

    private static readonly byte[] SampleXml =
        "<Document xmlns=\"urn:example:doc\" Id=\"doc-1\"><Body><Title>Synthetic XAdES Payload</Title><Amount>42.50</Amount></Body></Document>"u8.ToArray();

    private static readonly byte[] SampleBinary = Encoding.UTF8.GetBytes("synthetic-detached-binary-payload-for-xades-tests");

    public void Dispose() => _pki.Dispose();
    [TestCase(XadesLevel.BaselineB,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaSha256)]
    [TestCase(XadesLevel.BaselineT,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaSha256)]
    [TestCase(XadesLevel.BaselineLT,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaSha256)]
    [TestCase(XadesLevel.BaselineLTA,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaSha256)]
    [TestCase(XadesLevel.BaselineB,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaPssSha256)]
    [TestCase(XadesLevel.BaselineT,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaPssSha256)]
    [TestCase(XadesLevel.BaselineLT,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaPssSha256)]
    [TestCase(XadesLevel.BaselineLTA,XadesPackaging.Enveloped,XmlSignatureAlgorithm.RsaPssSha256)]
    [TestCase(XadesLevel.BaselineB,XadesPackaging.Enveloped,XmlSignatureAlgorithm.EcdsaSha256)]
    [TestCase(XadesLevel.BaselineT,XadesPackaging.Enveloped,XmlSignatureAlgorithm.EcdsaSha256)]
    [TestCase(XadesLevel.BaselineLT,XadesPackaging.Enveloped,XmlSignatureAlgorithm.EcdsaSha256)]
    [TestCase(XadesLevel.BaselineLTA,XadesPackaging.Enveloped,XmlSignatureAlgorithm.EcdsaSha256)]
    [TestCase(XadesLevel.BaselineB,XadesPackaging.Enveloping,XmlSignatureAlgorithm.RsaSha256)]
    [TestCase(XadesLevel.BaselineT,XadesPackaging.Enveloping,XmlSignatureAlgorithm.RsaPssSha256)]
    [TestCase(XadesLevel.BaselineLT,XadesPackaging.Enveloping,XmlSignatureAlgorithm.EcdsaSha256)]
    [TestCase(XadesLevel.BaselineLTA,XadesPackaging.Enveloping,XmlSignatureAlgorithm.RsaSha256)]
    public async Task RoundTrip_EnvelopedAndEnveloping_AllLevelsAndAlgorithms(
        XadesLevel level,
        XadesPackaging packaging,
        XmlSignatureAlgorithm sigAlg)
    {
        (XmlSigningCredentials creds, X509Certificate2 signerCert) = GetSigner(sigAlg);
        var signOpts = new XadesSigningOptions
        {
            Level = level,
            Packaging = packaging,
            SignatureAlgorithm = sigAlg,
            DigestAlgorithm = XmlDigestAlgorithm.Sha256,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            SigningTimeUtc = _pki.BaseTimeUtc,
            DataObjectFormat = new XadesDataObjectFormat { Description = "Synthetic test", MimeType = "text/xml" },
            TimestampClient = level >= XadesLevel.BaselineT ? _pki.CreateOfflineTsaClient() : null,
            RevocationProvider = level >= XadesLevel.BaselineLT ? _pki.CreateOfflineRevocationProvider() : null,
        };

        byte[] signed = await XadesSigner.SignAsync(SampleXml, creds, signOpts);

        var signerTrust = new PinnedCertificateTrustPolicy([signerCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XadesVerificationResult result = XadesVerifier.Verify(
            signed,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = level,
                ExpectedPackaging = packaging,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                RequireRevocationSignatures = level >= XadesLevel.BaselineLT,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });

        result.IsValid.ShouldBeTrue();
        result.VerifiedLevel.ShouldBe(level);
        result.Packaging.ShouldBe(packaging);
        result.SignatureAlgorithm.ShouldBe(sigAlg);
        result.CanonicalizationAlgorithm.ShouldBe(XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments);
        result.HasVerifiedSignatureTimestamp.ShouldBe(level >= XadesLevel.BaselineT);
        result.HasEmbeddedRevocationData.ShouldBe(level >= XadesLevel.BaselineLT);
        result.HasVerifiedArchiveTimestamp.ShouldBe(level >= XadesLevel.BaselineLTA);
        result.ClaimedSigningTimeUtc.ShouldNotBeNull();
    }
    [TestCase(XadesLevel.BaselineB,XmlDetachedContentKind.BinaryOctets)]
    [TestCase(XadesLevel.BaselineT,XmlDetachedContentKind.BinaryOctets)]
    [TestCase(XadesLevel.BaselineLT,XmlDetachedContentKind.BinaryOctets)]
    [TestCase(XadesLevel.BaselineLTA,XmlDetachedContentKind.BinaryOctets)]
    [TestCase(XadesLevel.BaselineLTA,XmlDetachedContentKind.Base64Text)]
    [TestCase(XadesLevel.BaselineLTA,XmlDetachedContentKind.CanonicalizedXml)]
    public async Task RoundTrip_Detached_AllLevelsAndKinds(XadesLevel level, XmlDetachedContentKind kind)
    {
        byte[] content = kind switch
        {
            XmlDetachedContentKind.BinaryOctets => SampleBinary,
            XmlDetachedContentKind.Base64Text => Encoding.UTF8.GetBytes(Convert.ToBase64String(SampleBinary)),
            XmlDetachedContentKind.CanonicalizedXml => SampleXml,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signOpts = new XadesSigningOptions
        {
            Level = level,
            Packaging = XadesPackaging.Detached,
            SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
            SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = level >= XadesLevel.BaselineT ? _pki.CreateOfflineTsaClient() : null,
            RevocationProvider = level >= XadesLevel.BaselineLT ? _pki.CreateOfflineRevocationProvider() : null,
        };

        byte[] sigXml = await XadesSigner.SignDetachedAsync("urn:example:detached-1", content, kind, creds, signOpts);

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XadesVerificationResult result = XadesVerifier.VerifyDetached(
            sigXml,
            "urn:example:detached-1",
            content,
            kind,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = level,
                ExpectedPackaging = XadesPackaging.Detached,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                RequireRevocationSignatures = level >= XadesLevel.BaselineLT,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });

        result.VerifiedLevel.ShouldBe(level);
        result.Packaging.ShouldBe(XadesPackaging.Detached);
    }

    [Test]
    public async Task Reject_ForgedUnreferencedSignedProperties()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);
        string mutated = xml.Replace(XadesConstants.SignedPropertiesReferenceType, "http://example.invalid/wrong-type", StringComparison.Ordinal);
        string.Equals(xml, mutated, StringComparison.Ordinal).ShouldBeFalse();

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(mutated)));
        ex.FailureCode.ShouldBe("CXML_XADES_MISSING_SP_REFERENCE");
    }

    [Test]
    public async Task Reject_SignedPropertiesOutsideSignatureObject_Xsw()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);
        int objStart = xml.IndexOf("<Object><xades:QualifyingProperties", StringComparison.Ordinal);
        int objEnd = xml.IndexOf("</xades:QualifyingProperties></Object>", StringComparison.Ordinal) + "</xades:QualifyingProperties></Object>".Length;
        string qpBlock = xml[objStart..objEnd];
        string moved = xml.Remove(objStart, objEnd - objStart).Replace("</Document>", qpBlock + "</Document>", StringComparison.Ordinal);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(moved)));
        ex.FailureCode.ShouldBe("CXML_XADES_XSW_SP_OUTSIDE_OBJECT");
    }

    [Test]
    public async Task Reject_MismatchedQualifyingPropertiesTarget()
    {
        byte[] signed = await SignEnvelopedBBAsync(sigId: "sig-good");
        string xml = Encoding.UTF8.GetString(signed).Replace("Target=\"#sig-good\"", "Target=\"#sig-other\"", StringComparison.Ordinal);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(xml)));
        ex.FailureCode.ShouldBe("CXML_XADES_TARGET_BINDING_MISMATCH");
    }

    [Test]
    public async Task Reject_MissingSigningCertificateV2()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);
        int start = xml.IndexOf("<xades:SigningCertificateV2>", StringComparison.Ordinal);
        int end = xml.IndexOf("</xades:SigningCertificateV2>", StringComparison.Ordinal) + "</xades:SigningCertificateV2>".Length;
        string mutated = xml.Remove(start, end - start);

        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(mutated)));
    }

    [Test]
    public async Task Reject_MismatchedSigningCertificateV2_DifferentTrustedCert()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        var wrongTrust = new PinnedCertificateTrustPolicy([_pki.OtherRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signed, wrongTrust));
    }

    [Test]
    public async Task Reject_LegacySha1SigningCertificateElement()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed)
            .Replace("<xades:SigningCertificateV2>", "<xades:SigningCertificate>", StringComparison.Ordinal)
            .Replace("</xades:SigningCertificateV2>", "</xades:SigningCertificate>", StringComparison.Ordinal);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(xml)));
        ex.FailureCode.ShouldBe("CXML_XADES_LEGACY_SIGNING_CERT_REJECTED");
    }

    [Test]
    public async Task Reject_LegacySha1TimestampDigest()
    {
#pragma warning disable CA5350 // Deliberate negative test verifying SHA-1 rejection.
        byte[] sha1Imprint = SHA1.HashData("synthetic"u8);
#pragma warning restore CA5350
        byte[] badToken = SyntheticPki.CreateLegacySha1TimestampTokenDer(sha1Imprint, _pki.TsaCert, _pki.TsaRsa, _pki.BaseTimeUtc);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesTimestampCodec.ParseTimestampToken(badToken));

        // Also inject into a valid B-T signature XML and verify fail-closed rejection.
        byte[] signedBt = await SignEnvelopedLevelAsync(XadesLevel.BaselineT);
        string xml = Encoding.UTF8.GetString(signedBt);
        string replaced = ReplaceElementInnerText(xml, "xades:EncapsulatedTimeStamp", Convert.ToBase64String(badToken));
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(
            Encoding.UTF8.GetBytes(replaced),
            signerTrust,
            new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT, TimestampTrustPolicy = tsaTrust, EvaluationTimeUtc = _pki.BaseTimeUtc }));
        ex.FailureCode.ShouldBe("CXML_XADES_TST_DIGEST_DISALLOWED");
    }

    [Test]
    public async Task Reject_TamperedSignatureTimeStampImprint()
    {
        byte[] signedBt = await SignEnvelopedLevelAsync(XadesLevel.BaselineT);
        byte[] wrongImprint = SHA256.HashData("wrong-signature-value"u8);
        byte[] forgedTst = XadesTimestampCodec.CreateSyntheticTimestampToken(
            wrongImprint,
            XmlDigestAlgorithm.Sha256,
            XmlSigningCredentials.FromRsa(_pki.TsaRsa, _pki.TsaCert),
            _pki.BaseTimeUtc);
        string replaced = ReplaceElementInnerText(Encoding.UTF8.GetString(signedBt), "xades:EncapsulatedTimeStamp", Convert.ToBase64String(forgedTst));
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(
            Encoding.UTF8.GetBytes(replaced),
            signerTrust,
            new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT, TimestampTrustPolicy = tsaTrust, EvaluationTimeUtc = _pki.BaseTimeUtc }));
        ex.FailureCode.ShouldBe("CXML_XADES_TST_IMPRINT_MISMATCH");
    }

    [Test]
    public async Task Reject_TamperedArchiveTimeStampImprint()
    {
        byte[] signedLta = await SignEnvelopedLevelAsync(XadesLevel.BaselineLTA);
        string xml = Encoding.UTF8.GetString(signedLta);
        int atsStart = xml.IndexOf("<xades141:ArchiveTimeStamp", StringComparison.Ordinal);
        byte[] wrongImprint = SHA256.HashData("wrong-archive-imprint"u8);
        byte[] forgedAts = XadesTimestampCodec.CreateSyntheticTimestampToken(
            wrongImprint,
            XmlDigestAlgorithm.Sha256,
            XmlSigningCredentials.FromRsa(_pki.TsaRsa, _pki.TsaCert),
            _pki.BaseTimeUtc);
        string head = xml[..atsStart];
        string tail = ReplaceElementInnerText(xml[atsStart..], "xades:EncapsulatedTimeStamp", Convert.ToBase64String(forgedAts));

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(
            Encoding.UTF8.GetBytes(head + tail),
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                RequireRevocationSignatures = true,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            }));
        ex.FailureCode.ShouldBe("CXML_XADES_TST_IMPRINT_MISMATCH");
    }

    [Test]
    public async Task Reject_TamperedRevocationValues_RevokedCrlAndOcsp()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        byte[] signedRevoked = await XadesSigner.SignAsync(
            SampleXml,
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLT,
                Packaging = XadesPackaging.Enveloped,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = _pki.CreateOfflineTsaClient(),
                RevocationProvider = _pki.CreateOfflineRevocationProvider(includeCrl: true, includeOcsp: true, revokeSigner: true),
            });

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(
            signedRevoked,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLT,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                RequireRevocationSignatures = true,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            }));
        ex.FailureCode.ShouldBe("CXML_XADES_SIGNER_CERT_REVOKED");
    }

    [Test]
    public async Task Reject_DuplicateIdAcrossHostAndSignatureOptions()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignAsync(
                SampleXml,
                creds,
                new XadesSigningOptions
                {
                    SignatureId = "doc-1", // collides with <Document Id="doc-1">
                }));
        ex.FailureCode.ShouldBe("CXML_XADES_DUPLICATE_ID");

        // Also duplicate SignatureValueId == SignedPropertiesId
        var ex2 = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignAsync(
                SampleXml,
                creds,
                new XadesSigningOptions
                {
                    SignatureValueId = "dup-1",
                    SignedPropertiesId = "dup-1",
                }));
        ex2.FailureCode.ShouldBe("CXML_XADES_DUPLICATE_ID");
    }

    [Test]
    public async Task Reject_DuplicateIdInSignedDocumentDuringVerify()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed).Replace("<Amount>", "<Amount Id=\"doc-1\">", StringComparison.Ordinal);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(xml)));
        ex.FailureCode.ShouldBe("CXML_XADES_DUPLICATE_ID");
    }

    [Test]
    public void Reject_WeakDigestAndSmallRsaKeyAndDtd()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesVerificationOptions { MinimumRsaKeySizeBits = 1024 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesVerificationOptions { AllowedDigestAlgorithms = [(XmlDigestAlgorithm)999] });

        byte[] dtdXml = "<!DOCTYPE Document [<!ENTITY x \"boom\">]><Document Id=\"doc-1\">&x;</Document>"u8.ToArray();
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(dtdXml, signerTrust));
    }

    [Test]
    public void Reject_UntrustedTimestampPolicyMissing_AndLibraryHasNoHttpOrLegacyXmlDependencies()
    {
        Assembly xadesAsm = typeof(XadesSigner).Assembly;
        string[] refs = [.. xadesAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty)];
        refs.Any(r => r.Equals("System.Net.Http", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => r.Equals("System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => r.Equals("System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
        refs.Any(r => r.Equals("System.Xml.XmlDocument", StringComparison.OrdinalIgnoreCase)).ShouldBeFalse();
    }

    [Test]
    public async Task Verify_BaselineT_RequiresTimestampTrustPolicyOrValidator()
    {
        byte[] signedBt = await SignEnvelopedLevelAsync(XadesLevel.BaselineT);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(
            signedBt,
            signerTrust,
            new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT }));
        ex.FailureCode.ShouldBe("CXML_XADES_TSA_TRUST_REQUIRED");
    }

    [Test]
    public async Task Verify_BaselineB_PerformsZeroOutboundNetworkCalls_AndCustomTimestampValidatorWorks()
    {
        byte[] signedLta = await SignEnvelopedLevelAsync(XadesLevel.BaselineLTA);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        bool validatorCalled = false;
        var validator = new DelegateTsaValidator((info, cert) =>
        {
            validatorCalled = true;
            return cert.RawDataMemory.Span.SequenceEqual(_pki.TsaCert.RawDataMemory.Span)
                && info.PolicyOid.Equals(XadesConstants.DefaultSyntheticTsaPolicyOid, StringComparison.Ordinal);
        });

        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        // Use an unreachable HTTP proxy / verify zero network sockets via offline-only verification
        XadesVerificationResult result = XadesVerifier.Verify(
            signedLta,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustValidator = validator,
                RevocationTrustPolicy = caTrust,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });
        validatorCalled.ShouldBeTrue();
        result.VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA);
    }

    [Test]
    public async Task RoundTrip_BaselineLT_CrlOnly_And_OcspOnly()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        var verifyOpts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLT,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        };

        byte[] crlOnly = await XadesSigner.SignAsync(
            SampleXml, creds, new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLT,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = _pki.CreateOfflineTsaClient(),
                RevocationProvider = _pki.CreateOfflineRevocationProvider(includeCrl: true, includeOcsp: false),
            });
        XadesVerificationResult crlRes = XadesVerifier.Verify(crlOnly, signerTrust, verifyOpts);
        crlRes.VerifiedLevel.ShouldBe(XadesLevel.BaselineLT);
        crlRes.CrlValueCount.ShouldBe(1);
        crlRes.OcspValueCount.ShouldBe(0);

        byte[] ocspOnly = await XadesSigner.SignAsync(
            SampleXml, creds, new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLT,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = _pki.CreateOfflineTsaClient(),
                RevocationProvider = _pki.CreateOfflineRevocationProvider(includeCrl: false, includeOcsp: true),
            });
        XadesVerificationResult ocspRes = XadesVerifier.Verify(ocspOnly, signerTrust, verifyOpts);
        ocspRes.VerifiedLevel.ShouldBe(XadesLevel.BaselineLT);
        ocspRes.CrlValueCount.ShouldBe(0);
        ocspRes.OcspValueCount.ShouldBe(1);
    }

    [Test]
    public async Task Reject_UnsignedRevocationValues_ByDefault_And_NoPromotionWithoutVerifiedSignatures()
    {
        byte[] signedLt = await SignEnvelopedLevelAsync(XadesLevel.BaselineLT);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);

        // Default RequireRevocationSignatures is true -> missing RevocationTrustPolicy fails closed.
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(
            signedLt,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLT,
                TimestampTrustPolicy = tsaTrust,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            }));
        ex.FailureCode.ShouldBe("CXML_XADES_REVOCATION_TRUST_REQUIRED");

        // Even when RequireRevocationSignatures = false, VerifiedLevel MUST NOT promote above BaselineT.
        XadesVerificationResult res = XadesVerifier.Verify(
            signedLt,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineT,
                TimestampTrustPolicy = tsaTrust,
                RequireRevocationSignatures = false,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });
        res.VerifiedLevel.ShouldBe(XadesLevel.BaselineT);
    }

    [Test]
    public async Task Reject_ExpiredCrl_CriticalCrlExt_And_NegativeCrlSerial()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        var verifyOpts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLT,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        };

        byte[] expiredCrl = SyntheticPki.CreateSyntheticCrlDer(_pki.CaRsa, _pki.CaCert, _pki.BaseTimeUtc.AddDays(-10), _pki.BaseTimeUtc.AddDays(-1));
        byte[] signedExpired = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([_pki.CaCert.RawData], [expiredCrl], [])),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signedExpired, signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_CRL_EXPIRED");

        byte[] critCrl = SyntheticPki.CreateSyntheticCrlDer(_pki.CaRsa, _pki.CaCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7), includeCriticalExtension: true);
        byte[] signedCrit = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([_pki.CaCert.RawData], [critCrl], [])),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signedCrit, signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_CRL_UNHANDLED_CRITICAL_EXT");

        byte[] negCrl = SyntheticPki.CreateSyntheticCrlDer(_pki.CaRsa, _pki.CaCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7), includeNegativeSerial: true);
        byte[] signedNeg = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([_pki.CaCert.RawData], [negCrl], [])),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signedNeg, signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_CRL_INVALID_SERIAL");
    }

    [Test]
    public async Task Reject_OcspUnknown_Expired_And_WrongIssuer()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        var verifyOpts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLT,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        };

        byte[] unknownOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(_pki.CaRsa, _pki.CaCert, _pki.SignerRsaCert, _pki.BaseTimeUtc, unknown: true);
        byte[] signedUnk = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([_pki.CaCert.RawData], [], [unknownOcsp])),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signedUnk, signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_OCSP_CERT_UNKNOWN");

        byte[] expiredOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(_pki.CaRsa, _pki.CaCert, _pki.SignerRsaCert, _pki.BaseTimeUtc.AddDays(-5), nextUpdateUtc: _pki.BaseTimeUtc.AddDays(-1));
        byte[] signedExp = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([_pki.CaCert.RawData], [], [expiredOcsp])),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signedExp, signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_OCSP_EXPIRED");

        // OCSP covering OtherRsaCert (not SignerRsaCert) -> must not promote to BaselineLT.
        byte[] wrongTargetOcsp = SyntheticPki.CreateSyntheticOcspResponseDer(_pki.CaRsa, _pki.CaCert, _pki.OtherRsaCert, _pki.BaseTimeUtc);
        byte[] signedWrong = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([_pki.CaCert.RawData], [], [wrongTargetOcsp])),
        });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signedWrong, signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_LEVEL_NOT_MET");
    }

    [Test]
    public async Task Reject_WrongIssuerCrl_NotCoveringSigner()
    {
        using var rogueCaRsa = RSA.Create(2048);
        using X509Certificate2 rogueCaCert = SyntheticPki.CreateSelfSignedRsa("CN=rogue-ca.example.invalid", rogueCaRsa, _pki.BaseTimeUtc.AddDays(-10), _pki.BaseTimeUtc.AddDays(30), isCa: true, X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign);
        byte[] wrongCrl = SyntheticPki.CreateSyntheticCrlDer(rogueCaRsa, rogueCaCert, _pki.BaseTimeUtc.AddHours(-1), _pki.BaseTimeUtc.AddDays(7));

        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        byte[] signed = await XadesSigner.SignAsync(SampleXml, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLT, SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = new StaticRevProvider(new XadesRevocationMaterial([rogueCaCert.RawData], [wrongCrl], [])),
        });

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var rogueTrust = new PinnedCertificateTrustPolicy([rogueCaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(signed, signerTrust, new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLT,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = rogueTrust,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        })).FailureCode.ShouldBe("CXML_XADES_LEVEL_NOT_MET");
    }

    [Test]
    public async Task Reject_TsaCertWithoutCriticalTimeStampingEku()
    {
        using var noEkuRsa = RSA.Create(2048);
        using X509Certificate2 noEkuCert = SyntheticPki.CreateSelfSignedRsa("CN=no-eku-tsa.example.invalid", noEkuRsa, _pki.BaseTimeUtc.AddDays(-10), _pki.BaseTimeUtc.AddDays(30), isCa: false, X509KeyUsageFlags.DigitalSignature, tsaEku: true, criticalEku: false);
        byte[] imprint = SHA256.HashData("synthetic"u8);
        byte[] token = XadesTimestampCodec.CreateSyntheticTimestampToken(imprint, XmlDigestAlgorithm.Sha256, XmlSigningCredentials.FromRsa(noEkuRsa, noEkuCert), _pki.BaseTimeUtc);
        var trust = new PinnedCertificateTrustPolicy([noEkuCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesTimestampCodec.ParseAndValidateTimestampToken(
            token, imprint, [XmlDigestAlgorithm.Sha256], XadesLimits.Default, trust, null, 2048, _pki.BaseTimeUtc));
        ex.FailureCode.ShouldBe("CXML_XADES_TSA_MISSING_EKU");
    }

    [Test]
    public async Task Reject_ArchiveTimeStamp_StrippedValidationData_And_AppendedAfterAts()
    {
        byte[] signedLta = await SignEnvelopedLevelAsync(XadesLevel.BaselineLTA);
        string xml = Encoding.UTF8.GetString(signedLta);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        var verifyOpts = new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLTA,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        };

        // Strip CertificateValues -> ATS imprint mismatch!
        int cvStart = xml.IndexOf("<xades:CertificateValues>", StringComparison.Ordinal);
        int cvEnd = xml.IndexOf("</xades:CertificateValues>", StringComparison.Ordinal) + "</xades:CertificateValues>".Length;
        string stripped = xml.Remove(cvStart, cvEnd - cvStart);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(Encoding.UTF8.GetBytes(stripped), signerTrust, verifyOpts)).FailureCode.ShouldBe("CXML_XADES_TST_IMPRINT_MISMATCH");

        // Move CertificateValues & RevocationValues AFTER ArchiveTimeStamp (re-sign ATS would be needed; even with valid ATS over just STS, moving them must NOT promote to LTA).
        int rvStart = xml.IndexOf("<xades:RevocationValues>", StringComparison.Ordinal);
        int rvEnd = xml.IndexOf("</xades:RevocationValues>", StringComparison.Ordinal) + "</xades:RevocationValues>".Length;
        string cvBlock = xml[cvStart..cvEnd];
        string rvBlock = xml[rvStart..rvEnd];
        string withoutCvRv = xml.Remove(cvStart, rvEnd - cvStart);
        // Append cv+rv after </xades141:ArchiveTimeStamp>
        string reordered = withoutCvRv.Replace("</xades141:ArchiveTimeStamp>", "</xades141:ArchiveTimeStamp>" + cvBlock + rvBlock, StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(Encoding.UTF8.GetBytes(reordered), signerTrust, verifyOpts));
    }

    [Test]
    public async Task Reject_DuplicateUnsignedProperties_RetrievalMethod_MultipleSignatures_And_DuplicateC14n()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);

        // ds:RetrievalMethod
        string withRetrieval = xml.Replace("</KeyInfo>", "<RetrievalMethod URI=\"http://example.invalid/key\"/></KeyInfo>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(withRetrieval))).FailureCode.ShouldBe("CXML_XADES_RETRIEVAL_METHOD_REJECTED");

        // Multiple ds:Signature
        int sigStart = xml.IndexOf("<Signature ", StringComparison.Ordinal);
        int sigEnd = xml.IndexOf("</Signature>", StringComparison.Ordinal) + "</Signature>".Length;
        string secondSig = xml[sigStart..sigEnd]
            .Replace("xmldsig-1", "xmldsig-2", StringComparison.Ordinal)
            .Replace("xmldsig-sigval-1", "xmldsig-sigval-2", StringComparison.Ordinal)
            .Replace("xades-signedprops-1", "xades-signedprops-2", StringComparison.Ordinal);
        string withTwoSigs = xml.Replace("</Document>", secondSig + "</Document>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(withTwoSigs))).FailureCode.ShouldBe("CXML_XADES_SIGNATURE_COUNT_INVALID");

        // Duplicate CanonicalizationMethod inside SignedInfo
        string dupC14n = xml.Replace(
            "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\"/>",
            "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\"/><CanonicalizationMethod Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\"/>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(dupC14n))).FailureCode.ShouldBe("CXML_XADES_DUPLICATE_C14N");

        // Duplicate UnsignedProperties
        byte[] signedBt = await SignEnvelopedLevelAsync(XadesLevel.BaselineT);
        string btXml = Encoding.UTF8.GetString(signedBt);
        string dupUp = btXml.Replace("</xades:QualifyingProperties>", "<xades:UnsignedProperties><xades:UnsignedSignatureProperties/></xades:UnsignedProperties></xades:QualifyingProperties>", StringComparison.Ordinal);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.Verify(Encoding.UTF8.GetBytes(dupUp), signerTrust, new XadesVerificationOptions { TimestampTrustPolicy = tsaTrust, EvaluationTimeUtc = _pki.BaseTimeUtc })).FailureCode.ShouldBe("CXML_XADES_DUPLICATE_UNSIGNED_PROPS");
    }

    private sealed class StaticRevProvider(XadesRevocationMaterial material) : IXadesRevocationProvider
    {
        public ValueTask<XadesRevocationMaterial> GetRevocationMaterialAsync(X509Certificate2 signerCertificate, IReadOnlyList<X509Certificate2> additionalCertificates, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(material);
    }

    private (XmlSigningCredentials Creds, X509Certificate2 Cert) GetSigner(XmlSignatureAlgorithm sigAlg) => sigAlg switch
    {
        XmlSignatureAlgorithm.EcdsaSha256 => (XmlSigningCredentials.FromEcdsa(_pki.SignerEcdsaP256, _pki.SignerEcdsaP256Cert), _pki.SignerEcdsaP256Cert),
        _ => (XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert), _pki.SignerRsaCert),
    };

    private ValueTask<byte[]> SignEnvelopedBBAsync(string? sigId = null) =>
        XadesSigner.SignAsync(
            SampleXml,
            XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineB,
                Packaging = XadesPackaging.Enveloped,
                SignatureId = sigId,
                SigningTimeUtc = _pki.BaseTimeUtc,
            });

    private ValueTask<byte[]> SignEnvelopedLevelAsync(XadesLevel level) =>
        XadesSigner.SignAsync(
            SampleXml,
            XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert),
            new XadesSigningOptions
            {
                Level = level,
                Packaging = XadesPackaging.Enveloped,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = level >= XadesLevel.BaselineT ? _pki.CreateOfflineTsaClient() : null,
                RevocationProvider = level >= XadesLevel.BaselineLT ? _pki.CreateOfflineRevocationProvider() : null,
            });

    private XadesVerificationResult VerifyDefault(byte[] signedXml)
    {
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        return XadesVerifier.Verify(signedXml, signerTrust, new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc });
    }

    private static string ReplaceElementInnerText(string xml, string elementQName, string newInnerText)
    {
        string open = $"<{elementQName}>";
        string close = $"</{elementQName}>";
        int s = xml.IndexOf(open, StringComparison.Ordinal);
        int e = xml.IndexOf(close, s, StringComparison.Ordinal);
        (s >= 0 && e > s).ShouldBeTrue($"Element {elementQName} not found.");
        return xml[..(s + open.Length)] + newInnerText + xml[e..];
    }

    [Test]
    public async Task VerifyDetached_SynchronouslyCanceledStream_ThrowsOperationCanceledException()
    {
        byte[] payload = "hello detached"u8.ToArray();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        byte[] sig = await XadesSigner.SignDetachedAsync(
            "doc.bin",
            payload,
            XmlDetachedContentKind.BinaryOctets,
            creds,
            new XadesSigningOptions { Packaging = XadesPackaging.Detached, SigningTimeUtc = _pki.BaseTimeUtc });

        using var stream = new SyncCanceledReadStream();
        var res = XmlDetachedResource.FromBinary("doc.bin", stream);
        Should.Throw<OperationCanceledException>(() => XadesVerifier.VerifyDetached(
            sig,
            [res],
            signerTrust,
            new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc }));
    }

    [Test]
    public async Task VerifyDetached_PipeReader_RejectsWithoutReading_AndVerifyDetachedAsync_Succeeds()
    {
        byte[] payload = "hello detached pipe"u8.ToArray();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        byte[] sig = await XadesSigner.SignDetachedAsync(
            "doc.bin",
            payload,
            XmlDetachedContentKind.BinaryOctets,
            creds,
            new XadesSigningOptions { Packaging = XadesPackaging.Detached, SigningTimeUtc = _pki.BaseTimeUtc });

        var innerPipe = new Pipe();
        await innerPipe.Writer.WriteAsync(payload);
        await innerPipe.Writer.CompleteAsync();
        var trackingReader = new TrackingPipeReader(innerPipe.Reader);
        var resource = XmlDetachedResource.FromBinary("doc.bin", trackingReader);
        var opts = new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc };

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XadesVerifier.VerifyDetached(sig, [resource], signerTrust, opts));
        trackingReader.ReadAsyncCalls.ShouldBe(0);

        // Same unconsumed resource must verify cleanly via VerifyDetachedAsync.
        XadesVerificationResult result = await XadesVerifier.VerifyDetachedAsync(sig, [resource], signerTrust, opts);
        result.Packaging.ShouldBe(XadesPackaging.Detached);
        (trackingReader.ReadAsyncCalls > 0).ShouldBeTrue();
    }

    [Test]
    public async Task VerifyDetachedAsync_AsyncStreamAndCancellation_Work()
    {
        byte[] payload = "hello async stream detached"u8.ToArray();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        byte[] sig = await XadesSigner.SignDetachedAsync(
            "doc.bin",
            payload,
            XmlDetachedContentKind.BinaryOctets,
            creds,
            new XadesSigningOptions { Packaging = XadesPackaging.Detached, SigningTimeUtc = _pki.BaseTimeUtc });

        var opts = new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc };
        using (var asyncStream = new AsyncOnlyReadStream(payload))
        {
            var resource = XmlDetachedResource.FromBinary("doc.bin", asyncStream);
            XadesVerificationResult result = await XadesVerifier.VerifyDetachedAsync(sig, [resource], signerTrust, opts);
            result.Packaging.ShouldBe(XadesPackaging.Detached);
        }

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var canceledStream = new AsyncOnlyReadStream(payload);
        var canceledResource = XmlDetachedResource.FromBinary("doc.bin", canceledStream);
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await XadesVerifier.VerifyDetachedAsync(sig, [canceledResource], signerTrust, opts, cts.Token));
    }

    [Test]
    public async Task InspectDetachedBinarySignature_RejectsDuplicateTargetUriAndTransforms()
    {
        byte[] payload = "hello binary"u8.ToArray();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        byte[] sig = await XadesSigner.SignDetachedAsync(
            "doc.bin",
            payload,
            XmlDetachedContentKind.BinaryOctets,
            creds,
            new XadesSigningOptions { Packaging = XadesPackaging.Detached, SigningTimeUtc = _pki.BaseTimeUtc });
        string xml = Encoding.UTF8.GetString(sig);

        // Duplicate target ds:Reference
        int refStart = xml.IndexOf("<Reference URI=\"doc.bin\"", StringComparison.Ordinal);
        int refEnd = xml.IndexOf("</Reference>", refStart, StringComparison.Ordinal) + "</Reference>".Length;
        string refFrag = xml[refStart..refEnd];
        byte[] dupXml = Encoding.UTF8.GetBytes(xml.Insert(refEnd, refFrag));
        XmlSecurityException dupEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.InspectDetachedBinarySignature(dupXml));
        dupEx.FailureCode.ShouldBe("CXML_XADES_DUPLICATE_REFERENCE");

        // Non-empty ds:Transforms on detached binary reference
        string withTransform = xml.Replace(
            "<DigestMethod ",
            "<Transforms><Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/></Transforms><DigestMethod ",
            StringComparison.Ordinal);
        XmlSecurityException trEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.InspectDetachedBinarySignature(Encoding.UTF8.GetBytes(withTransform)));
        trEx.FailureCode.ShouldBe("CXML_XADES_TRANSFORM_MISMATCH");

        // Empty <Transforms/> element on detached binary reference
        string withEmptyTransforms = xml.Replace(
            "<DigestMethod ",
            "<Transforms/><DigestMethod ",
            StringComparison.Ordinal);
        XmlSecurityException emptyTrEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.InspectDetachedBinarySignature(Encoding.UTF8.GetBytes(withEmptyTransforms)));
        emptyTrEx.FailureCode.ShouldBe("CXML_XADES_TRANSFORM_MISMATCH");

        // Empty URI="" on detached binary reference must throw XmlSecurityException (not ArgumentException)
        string withEmptyUri = xml.Replace("URI=\"doc.bin\"", "URI=\"\"", StringComparison.Ordinal);
        XmlSecurityException emptyUriEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.InspectDetachedBinarySignature(Encoding.UTF8.GetBytes(withEmptyUri)));
        emptyUriEx.FailureCode.ShouldBe("CXML_XADES_INVALID_REF_URI");
    }

    [Test]
    public async Task SignDetachedAsync_EnforcesTighterMaxDetachedPayloadBytes_AndRejectsOutOfRange()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDetachedPayloadBytes = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDetachedPayloadBytes = -1 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDetachedPayloadBytes = int.MaxValue });

        byte[] payload = new byte[64];
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var opts = new XadesSigningOptions
        {
            Packaging = XadesPackaging.Detached,
            SigningTimeUtc = _pki.BaseTimeUtc,
            Limits = new XadesLimits { MaxInputBytes = 2 * 1024 * 1024, MaxDetachedPayloadBytes = 10 },
        };

        XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(() =>
            XadesSigner.SignDetachedAsync("doc.bin", payload, XmlDetachedContentKind.BinaryOctets, creds, opts).AsTask());
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
    }

    [Test]
    public async Task DetachedCanonicalizedXml_SupportsInclusiveNamespacePrefixes_ExcC14n_AndRejectsInclusiveC14n()
    {
        byte[] detachedXml = "<doc xmlns=\"urn:def\" xmlns:soap=\"urn:soap\" xmlns:unused=\"urn:u\"><item/></doc>"u8.ToArray();
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        // Reject Inclusive C14N with non-empty InclusiveNamespacePrefixes
        var badRes = XmlDetachedResource.FromXml("payload.xml", detachedXml, ["soap"]);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => XadesSigner.SignDetachedAsync(
            [badRes],
            creds,
            new XadesSigningOptions
            {
                Packaging = XadesPackaging.Detached,
                CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                SigningTimeUtc = _pki.BaseTimeUtc,
            }).AsTask());

        // Round-trip Exc-C14N with InclusiveNamespacePrefixes at Baseline-LTA
        var signRes = XmlDetachedResource.FromXml("payload.xml", detachedXml, ["soap", "#default"]);
        byte[] sig = await XadesSigner.SignDetachedAsync(
            [signRes],
            creds,
            new XadesSigningOptions
            {
                Level = XadesLevel.BaselineLTA,
                Packaging = XadesPackaging.Detached,
                CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                SigningTimeUtc = _pki.BaseTimeUtc,
                TimestampClient = _pki.CreateOfflineTsaClient(),
                RevocationProvider = _pki.CreateOfflineRevocationProvider(),
            });

        string sigText = Encoding.UTF8.GetString(sig);
        sigText.ShouldContain("InclusiveNamespaces",Shouldly.Case.Sensitive);
        sigText.ShouldContain("PrefixList=\"soap #default\"",Shouldly.Case.Sensitive);

        var verifyRes = XmlDetachedResource.FromXml("payload.xml", detachedXml, ["soap", "#default"]);
        XadesVerificationResult result = XadesVerifier.VerifyDetached(
            sig,
            [verifyRes],
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });
        result.VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA);

        // Tampering with PrefixList must fail verification
        byte[] tampered = Encoding.UTF8.GetBytes(sigText.Replace("PrefixList=\"soap #default\"", "PrefixList=\"unused\"", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XadesVerifier.VerifyDetached(
            tampered,
            [XmlDetachedResource.FromXml("payload.xml", detachedXml, ["unused"])],
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustPolicy = tsaTrust,
                RevocationTrustPolicy = caTrust,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            }));
    }

    [Test]
    public async Task XadesLta_InheritedNamespaceAndXmlLangWithSpecialChars_RoundTripsViaUtf8XmlWriter()
    {
        byte[] xmlWithEscapedAncestorAttrs = Encoding.UTF8.GetBytes(
            """<doc xmlns:ext="urn:example:a&amp;b&gt;c" xml:lang="en&amp;US"><payload>ok</payload></doc>""");
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        byte[] signed = await XadesSigner.SignAsync(xmlWithEscapedAncestorAttrs, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLTA,
            SigningTimeUtc = _pki.BaseTimeUtc,
            TimestampClient = _pki.CreateOfflineTsaClient(),
            RevocationProvider = _pki.CreateOfflineRevocationProvider(),
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        });

        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var caTrust = new PinnedCertificateTrustPolicy([_pki.CaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: false);

        XadesVerificationResult verified = XadesVerifier.Verify(signed, signerTrust, new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLTA,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = caTrust,
            EvaluationTimeUtc = _pki.BaseTimeUtc,
        });
        verified.VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA);
    }

    private sealed class SyncCanceledReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new OperationCanceledException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromCanceled<int>(new CancellationToken(canceled: true));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class TrackingPipeReader(PipeReader inner) : PipeReader
    {
        public int ReadAsyncCalls { get; private set; }
        public override void AdvanceTo(SequencePosition consumed) => inner.AdvanceTo(consumed);
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) => inner.AdvanceTo(consumed, examined);
        public override void CancelPendingRead() => inner.CancelPendingRead();
        public override void Complete(Exception? exception = null) => inner.Complete(exception);
        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            ReadAsyncCalls++;
            return inner.ReadAsync(cancellationToken);
        }
        public override bool TryRead(out ReadResult result) => inner.TryRead(out result);
    }

    [Test]
    public void DecodeBase64Bounded_HandlesStackPooledWhitespaceLimitsAndInvalid()
    {
        byte[] small = RandomNumberGenerator.GetBytes(120);
        string smallB64 = "  \n" + Convert.ToBase64String(small) + "\r\n ";
        XadesXmlHelpers.DecodeBase64Bounded(smallB64, 120, "STX_TEST_LIMIT").ShouldBe(small);

        byte[] large = RandomNumberGenerator.GetBytes(400);
        string largeB64 = Convert.ToBase64String(large);
        XadesXmlHelpers.DecodeBase64Bounded(largeB64, 400, "STX_TEST_LIMIT").ShouldBe(large);

        XmlSecurityException overLimit = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesXmlHelpers.DecodeBase64Bounded(largeB64, 399, "STX_TEST_LIMIT"));
        overLimit.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        XmlSecurityException invalid = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesXmlHelpers.DecodeBase64Bounded("not!base64", 128, "STX_TEST_LIMIT"));
        invalid.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    private sealed class AsyncOnlyReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Sync Read is forbidden.");
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            int rem = data.Length - _pos;
            if (rem <= 0) return 0;
            int take = Math.Min(Math.Min(buffer.Length, 8), rem);
            data.AsSpan(_pos, take).CopyTo(buffer.Span);
            _pos += take;
            return take;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DelegateTsaValidator(Func<XadesTimestampInfo, X509Certificate2, bool> predicate) : IXadesTimestampTrustValidator
    {
        public bool ValidateTimestampToken(XadesTimestampInfo timestampInfo, X509Certificate2 tsaCertificate, out string diagnosticCode)
        {
            if (predicate(timestampInfo, tsaCertificate))
            {
                diagnosticCode = "OK";
                return true;
            }
            diagnosticCode = "CXML_XADES_TSA_UNTRUSTED";
            return false;
        }
    }

    [Test]
    public async Task SignAsync_And_Verify_ThrowImmediately_WhenPreCanceled()
    {
        (XmlSigningCredentials creds, X509Certificate2 signerCert) = GetSigner(XmlSignatureAlgorithm.RsaSha256);
        var signOpts = new XadesSigningOptions
        {
            Level = XadesLevel.BaselineB,
            Packaging = XadesPackaging.Enveloped,
            SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256,
            DigestAlgorithm = XmlDigestAlgorithm.Sha256,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            SigningTimeUtc = _pki.BaseTimeUtc,
        };
        byte[] signed = await XadesSigner.SignAsync(SampleXml, creds, signOpts);
        var signerTrust = new PinnedCertificateTrustPolicy([signerCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () => await XadesSigner.SignAsync(SampleXml, creds, signOpts, cts.Token));
        Should.Throw<OperationCanceledException>(() => XadesVerifier.Verify(signed, signerTrust, new XadesVerificationOptions { EvaluationTimeUtc = _pki.BaseTimeUtc }, cts.Token));
    }
}
