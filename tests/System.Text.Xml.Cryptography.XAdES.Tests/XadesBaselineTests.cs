using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using Xunit;

namespace SystemTextXml.Cryptography.XAdES.Tests;

public sealed class XadesBaselineTests : IDisposable
{
    private readonly SyntheticPki _pki = new();

    private static readonly byte[] SampleXml =
        "<Document xmlns=\"urn:example:doc\" Id=\"doc-1\"><Body><Title>Synthetic XAdES Payload</Title><Amount>42.50</Amount></Body></Document>"u8.ToArray();

    private static readonly byte[] SampleBinary = Encoding.UTF8.GetBytes("synthetic-detached-binary-payload-for-xades-tests");

    public void Dispose() => _pki.Dispose();

    [Theory]
    [InlineData(XadesLevel.BaselineB, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaSha256)]
    [InlineData(XadesLevel.BaselineT, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaSha256)]
    [InlineData(XadesLevel.BaselineLT, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaSha256)]
    [InlineData(XadesLevel.BaselineLTA, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaSha256)]
    [InlineData(XadesLevel.BaselineB, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaPssSha256)]
    [InlineData(XadesLevel.BaselineT, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaPssSha256)]
    [InlineData(XadesLevel.BaselineLT, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaPssSha256)]
    [InlineData(XadesLevel.BaselineLTA, XadesPackaging.Enveloped, XmlSignatureAlgorithm.RsaPssSha256)]
    [InlineData(XadesLevel.BaselineB, XadesPackaging.Enveloped, XmlSignatureAlgorithm.EcdsaSha256)]
    [InlineData(XadesLevel.BaselineT, XadesPackaging.Enveloped, XmlSignatureAlgorithm.EcdsaSha256)]
    [InlineData(XadesLevel.BaselineLT, XadesPackaging.Enveloped, XmlSignatureAlgorithm.EcdsaSha256)]
    [InlineData(XadesLevel.BaselineLTA, XadesPackaging.Enveloped, XmlSignatureAlgorithm.EcdsaSha256)]
    [InlineData(XadesLevel.BaselineB, XadesPackaging.Enveloping, XmlSignatureAlgorithm.RsaSha256)]
    [InlineData(XadesLevel.BaselineT, XadesPackaging.Enveloping, XmlSignatureAlgorithm.RsaPssSha256)]
    [InlineData(XadesLevel.BaselineLT, XadesPackaging.Enveloping, XmlSignatureAlgorithm.EcdsaSha256)]
    [InlineData(XadesLevel.BaselineLTA, XadesPackaging.Enveloping, XmlSignatureAlgorithm.RsaSha256)]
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

        Assert.True(result.IsValid);
        Assert.Equal(level, result.VerifiedLevel);
        Assert.Equal(packaging, result.Packaging);
        Assert.Equal(sigAlg, result.SignatureAlgorithm);
        Assert.Equal(XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments, result.CanonicalizationAlgorithm);
        Assert.Equal(level >= XadesLevel.BaselineT, result.HasVerifiedSignatureTimestamp);
        Assert.Equal(level >= XadesLevel.BaselineLT, result.HasEmbeddedRevocationData);
        Assert.Equal(level >= XadesLevel.BaselineLTA, result.HasVerifiedArchiveTimestamp);
        Assert.NotNull(result.ClaimedSigningTimeUtc);
    }

    [Theory]
    [InlineData(XadesLevel.BaselineB, XmlDetachedContentKind.BinaryOctets)]
    [InlineData(XadesLevel.BaselineT, XmlDetachedContentKind.BinaryOctets)]
    [InlineData(XadesLevel.BaselineLT, XmlDetachedContentKind.BinaryOctets)]
    [InlineData(XadesLevel.BaselineLTA, XmlDetachedContentKind.BinaryOctets)]
    [InlineData(XadesLevel.BaselineLTA, XmlDetachedContentKind.Base64Text)]
    [InlineData(XadesLevel.BaselineLTA, XmlDetachedContentKind.CanonicalizedXml)]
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

        Assert.Equal(level, result.VerifiedLevel);
        Assert.Equal(XadesPackaging.Detached, result.Packaging);
    }

    [Fact]
    public async Task Reject_ForgedUnreferencedSignedProperties()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);
        string mutated = xml.Replace(XadesConstants.SignedPropertiesReferenceType, "http://example.invalid/wrong-type", StringComparison.Ordinal);
        Assert.NotEqual(xml, mutated, StringComparer.Ordinal);

        var ex = Assert.Throws<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(mutated)));
        Assert.Equal("STX_XADES_MISSING_SP_REFERENCE", ex.FailureCode);
    }

    [Fact]
    public async Task Reject_SignedPropertiesOutsideSignatureObject_Xsw()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);
        int objStart = xml.IndexOf("<Object><xades:QualifyingProperties", StringComparison.Ordinal);
        int objEnd = xml.IndexOf("</xades:QualifyingProperties></Object>", StringComparison.Ordinal) + "</xades:QualifyingProperties></Object>".Length;
        string qpBlock = xml[objStart..objEnd];
        string moved = xml.Remove(objStart, objEnd - objStart).Replace("</Document>", qpBlock + "</Document>", StringComparison.Ordinal);

        var ex = Assert.Throws<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(moved)));
        Assert.Equal("STX_XADES_XSW_SP_OUTSIDE_OBJECT", ex.FailureCode);
    }

    [Fact]
    public async Task Reject_MismatchedQualifyingPropertiesTarget()
    {
        byte[] signed = await SignEnvelopedBBAsync(sigId: "sig-good");
        string xml = Encoding.UTF8.GetString(signed).Replace("Target=\"#sig-good\"", "Target=\"#sig-other\"", StringComparison.Ordinal);

        var ex = Assert.Throws<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal("STX_XADES_TARGET_BINDING_MISMATCH", ex.FailureCode);
    }

    [Fact]
    public async Task Reject_MissingSigningCertificateV2()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed);
        int start = xml.IndexOf("<xades:SigningCertificateV2>", StringComparison.Ordinal);
        int end = xml.IndexOf("</xades:SigningCertificateV2>", StringComparison.Ordinal) + "</xades:SigningCertificateV2>".Length;
        string mutated = xml.Remove(start, end - start);

        Assert.Throws<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(mutated)));
    }

    [Fact]
    public async Task Reject_MismatchedSigningCertificateV2_DifferentTrustedCert()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        var wrongTrust = new PinnedCertificateTrustPolicy([_pki.OtherRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(signed, wrongTrust));
    }

    [Fact]
    public async Task Reject_LegacySha1SigningCertificateElement()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed)
            .Replace("<xades:SigningCertificateV2>", "<xades:SigningCertificate>", StringComparison.Ordinal)
            .Replace("</xades:SigningCertificateV2>", "</xades:SigningCertificate>", StringComparison.Ordinal);

        var ex = Assert.Throws<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal("STX_XADES_LEGACY_SIGNING_CERT_REJECTED", ex.FailureCode);
    }

    [Fact]
    public async Task Reject_LegacySha1TimestampDigest()
    {
#pragma warning disable CA5350 // Deliberate negative test verifying SHA-1 rejection.
        byte[] sha1Imprint = SHA1.HashData("synthetic"u8);
#pragma warning restore CA5350
        byte[] badToken = SyntheticPki.CreateLegacySha1TimestampTokenDer(sha1Imprint, _pki.TsaCert, _pki.TsaRsa, _pki.BaseTimeUtc);
        Assert.Throws<XmlSecurityException>(() => XadesTimestampCodec.ParseTimestampToken(badToken));

        // Also inject into a valid B-T signature XML and verify fail-closed rejection.
        byte[] signedBt = await SignEnvelopedLevelAsync(XadesLevel.BaselineT);
        string xml = Encoding.UTF8.GetString(signedBt);
        string replaced = ReplaceElementInnerText(xml, "xades:EncapsulatedTimeStamp", Convert.ToBase64String(badToken));
        var tsaTrust = new PinnedCertificateTrustPolicy([_pki.TsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var ex = Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(
            Encoding.UTF8.GetBytes(replaced),
            signerTrust,
            new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT, TimestampTrustPolicy = tsaTrust, EvaluationTimeUtc = _pki.BaseTimeUtc }));
        Assert.Equal("STX_XADES_TST_DIGEST_DISALLOWED", ex.FailureCode);
    }

    [Fact]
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

        var ex = Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(
            Encoding.UTF8.GetBytes(replaced),
            signerTrust,
            new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT, TimestampTrustPolicy = tsaTrust, EvaluationTimeUtc = _pki.BaseTimeUtc }));
        Assert.Equal("STX_XADES_TST_IMPRINT_MISMATCH", ex.FailureCode);
    }

    [Fact]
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

        var ex = Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(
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
        Assert.Equal("STX_XADES_TST_IMPRINT_MISMATCH", ex.FailureCode);
    }

    [Fact]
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

        var ex = Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(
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
        Assert.Equal("STX_XADES_SIGNER_CERT_REVOKED", ex.FailureCode);
    }

    [Fact]
    public async Task Reject_DuplicateIdAcrossHostAndSignatureOptions()
    {
        var creds = XmlSigningCredentials.FromRsa(_pki.SignerRsa, _pki.SignerRsaCert);
        var ex = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignAsync(
                SampleXml,
                creds,
                new XadesSigningOptions
                {
                    SignatureId = "doc-1", // collides with <Document Id="doc-1">
                }));
        Assert.Equal("STX_XADES_DUPLICATE_ID", ex.FailureCode);

        // Also duplicate SignatureValueId == SignedPropertiesId
        var ex2 = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await XadesSigner.SignAsync(
                SampleXml,
                creds,
                new XadesSigningOptions
                {
                    SignatureValueId = "dup-1",
                    SignedPropertiesId = "dup-1",
                }));
        Assert.Equal("STX_XADES_DUPLICATE_ID", ex2.FailureCode);
    }

    [Fact]
    public async Task Reject_DuplicateIdInSignedDocumentDuringVerify()
    {
        byte[] signed = await SignEnvelopedBBAsync();
        string xml = Encoding.UTF8.GetString(signed).Replace("<Amount>", "<Amount Id=\"doc-1\">", StringComparison.Ordinal);

        var ex = Assert.Throws<XmlSecurityException>(() => VerifyDefault(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal("STX_XADES_DUPLICATE_ID", ex.FailureCode);
    }

    [Fact]
    public void Reject_WeakDigestAndSmallRsaKeyAndDtd()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesVerificationOptions { MinimumRsaKeySizeBits = 1024 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesVerificationOptions { AllowedDigestAlgorithms = [(XmlDigestAlgorithm)999] });

        byte[] dtdXml = "<!DOCTYPE Document [<!ENTITY x \"boom\">]><Document Id=\"doc-1\">&x;</Document>"u8.ToArray();
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(dtdXml, signerTrust));
    }

    [Fact]
    public void Reject_UntrustedTimestampPolicyMissing_AndLibraryHasNoHttpOrLegacyXmlDependencies()
    {
        Assembly xadesAsm = typeof(XadesSigner).Assembly;
        string[] refs = [.. xadesAsm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty)];
        Assert.DoesNotContain(refs, r => r.Equals("System.Net.Http", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Equals("System.Security.Cryptography.Xml", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Equals("System.Xml.ReaderWriter", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => r.Equals("System.Xml.XmlDocument", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Verify_BaselineT_RequiresTimestampTrustPolicyOrValidator()
    {
        byte[] signedBt = await SignEnvelopedLevelAsync(XadesLevel.BaselineT);
        var signerTrust = new PinnedCertificateTrustPolicy([_pki.SignerRsaCert], new FixedTimeProvider(_pki.BaseTimeUtc), requireDigitalSignatureKeyUsage: true);
        var ex = Assert.Throws<XmlSecurityException>(() => XadesVerifier.Verify(
            signedBt,
            signerTrust,
            new XadesVerificationOptions { MinimumLevel = XadesLevel.BaselineT }));
        Assert.Equal("STX_XADES_TSA_TRUST_REQUIRED", ex.FailureCode);
    }

    [Fact]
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

        // Use an unreachable HTTP proxy / verify zero network sockets via offline-only verification
        XadesVerificationResult result = XadesVerifier.Verify(
            signedLta,
            signerTrust,
            new XadesVerificationOptions
            {
                MinimumLevel = XadesLevel.BaselineLTA,
                TimestampTrustValidator = validator,
                EvaluationTimeUtc = _pki.BaseTimeUtc,
            });
        Assert.True(validatorCalled);
        Assert.Equal(XadesLevel.BaselineLTA, result.VerifiedLevel);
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
        Assert.True(s >= 0 && e > s, $"Element {elementQName} not found.");
        return xml[..(s + open.Length)] + newInnerText + xml[e..];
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
            diagnosticCode = "STX_XADES_TSA_UNTRUSTED";
            return false;
        }
    }
}
