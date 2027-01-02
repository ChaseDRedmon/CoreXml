using System.Collections.Immutable;
using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

[TestFixture]
public sealed class Issue1571RsaPssKeySeparationTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 19, 4, 0, 0, TimeSpan.Zero);

    [Test]
    public void RsaPssSpkiCertificate_HasExpectedOid_AndEnforcesRfc4055SeparationAcrossCryptoAndTrustPolicies()
    {
        using RSA key = RSA.Create(2048);
        using RSA caKey = RSA.Create(2048);
        using X509Certificate2 caCert = CreateStandardCaCert("CN=issue1571-ca.example.invalid", caKey);

        using X509Certificate2 pssUnrestrictedCert = CreateRsaPssSpkiCert(
            "CN=issue1571-pss-unrestricted.example.invalid",
            key,
            BaseTime.AddDays(-1),
            BaseTime.AddDays(30),
            issuerCert: caCert,
            issuerKey: caKey,
            serial: [0x15, 0x71, 0x01],
            includeSha256PssParams: false);

        using X509Certificate2 pssSha256RestrictedCert = CreateRsaPssSpkiCert(
            "CN=issue1571-pss-sha256.example.invalid",
            key,
            BaseTime.AddDays(-1),
            BaseTime.AddDays(30),
            issuerCert: caCert,
            issuerKey: caKey,
            serial: [0x15, 0x71, 0x02],
            includeSha256PssParams: true);

        pssUnrestrictedCert.PublicKey.Oid.Value.ShouldBe("1.2.840.113549.1.1.10");
        pssSha256RestrictedCert.PublicKey.Oid.Value.ShouldBe("1.2.840.113549.1.1.10");

        // 1. Public & internal compatibility checks reject PKCS#1 v1.5 and ECDSA, accept compatible PSS.
        foreach (XmlSignatureAlgorithm pkcs1Alg in new[] { XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.RsaSha384, XmlSignatureAlgorithm.RsaSha512 })
        {
            XmlSignatureCrypto.IsCertificateKeyCompatible(pssUnrestrictedCert, pkcs1Alg).ShouldBeFalse();
            XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(pssUnrestrictedCert, pkcs1Alg).ShouldBeFalse();
            XmlSignatureCrypto.IsCertificateKeyCompatible(pssSha256RestrictedCert, pkcs1Alg).ShouldBeFalse();
            XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(pssSha256RestrictedCert, pkcs1Alg).ShouldBeFalse();
        }

        XmlSignatureCrypto.IsCertificateKeyCompatible(pssUnrestrictedCert, XmlSignatureAlgorithm.EcdsaSha256).ShouldBeFalse();
        XmlSignatureCrypto.IsCertificateKeyCompatible(pssUnrestrictedCert, XmlSignatureAlgorithm.RsaPssSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsCertificateKeyCompatible(pssUnrestrictedCert, XmlSignatureAlgorithm.RsaPssSha384).ShouldBeTrue();
        XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(pssUnrestrictedCert, XmlSignatureAlgorithm.RsaPssSha256).ShouldBeTrue();

        XmlSignatureCrypto.IsCertificateKeyCompatible(pssSha256RestrictedCert, XmlSignatureAlgorithm.RsaPssSha256).ShouldBeTrue();
        XmlSignatureCrypto.IsCertificateKeyCompatible(pssSha256RestrictedCert, XmlSignatureAlgorithm.RsaPssSha384).ShouldBeFalse();
        XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(pssSha256RestrictedCert, XmlSignatureAlgorithm.RsaPssSha384).ShouldBeFalse();

        // 2. VerifyData and VerifyByUri reject valid PKCS#1 v1.5 signatures under id-RSASSA-PSS SPKI certs, while accepting valid PSS signatures.
        byte[] payload = "rfc4055-key-separation-payload"u8.ToArray();
        byte[] pkcs1Sig = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] pssSig = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        XmlSignatureCrypto.VerifyData(payload, pkcs1Sig, XmlSignatureAlgorithm.RsaSha256, pssUnrestrictedCert).ShouldBeFalse();
        XmlSignatureCrypto.VerifyData(payload, pkcs1Sig, XmlSignatureAlgorithm.RsaSha256, pssSha256RestrictedCert).ShouldBeFalse();
        XmlSignatureCrypto.VerifyData(payload, pssSig, XmlSignatureAlgorithm.RsaPssSha256, pssUnrestrictedCert).ShouldBeTrue();
        XmlSignatureCrypto.VerifyData(payload, pssSig, XmlSignatureAlgorithm.RsaPssSha256, pssSha256RestrictedCert).ShouldBeTrue();

        byte[] pss384Sig = key.SignData(payload, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        XmlSignatureCrypto.VerifyData(payload, pss384Sig, XmlSignatureAlgorithm.RsaPssSha384, pssUnrestrictedCert).ShouldBeTrue();
        XmlSignatureCrypto.VerifyData(payload, pss384Sig, XmlSignatureAlgorithm.RsaPssSha384, pssSha256RestrictedCert).ShouldBeFalse();

        XmlSignatureProfile dualProfile = CreateEnvelopedDualRsaProfile();
        XmlSignatureCrypto.VerifyByUri(payload, pkcs1Sig, XmlSecurityAlgorithmUris.RsaSha256, pssUnrestrictedCert, dualProfile, customProvider: null).ShouldBeFalse();
        XmlSignatureCrypto.VerifyByUri(payload, pssSig, XmlSecurityAlgorithmUris.RsaPssSha256, pssUnrestrictedCert, dualProfile, customProvider: null).ShouldBeTrue();
        XmlSignatureCrypto.VerifyByUri(payload, pssSig, XmlSecurityAlgorithmUris.RsaPssSha256, pssSha256RestrictedCert, dualProfile, customProvider: null).ShouldBeTrue();

        // 3. PinnedCertificateTrustPolicy (both EvaluateSigner overloads).
        var clock = new FixedClock(BaseTime);
        var pinnedPolicy = new PinnedCertificateTrustPolicy([pssUnrestrictedCert, pssSha256RestrictedCert], clock, requireDigitalSignatureKeyUsage: true);

        foreach (X509Certificate2 pssCert in new[] { pssUnrestrictedCert, pssSha256RestrictedCert })
        {
            XmlTrustDecision legacyPkcs1 = pinnedPolicy.EvaluateSigner(pssCert, XmlSignatureAlgorithm.RsaSha256, 2048);
            legacyPkcs1.IsTrusted.ShouldBeFalse();
            legacyPkcs1.DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");

            XmlTrustDecision ctxPkcs1 = pinnedPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
                pssCert,
                XmlSecurityAlgorithmUris.RsaSha256,
                XmlSignatureAlgorithm.RsaSha256,
                XmlKeyConstraintPolicy.Default,
                XmlCryptoProviderSet.Empty));
            ctxPkcs1.IsTrusted.ShouldBeFalse();
            ctxPkcs1.DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");

            XmlTrustDecision legacyPss = pinnedPolicy.EvaluateSigner(pssCert, XmlSignatureAlgorithm.RsaPssSha256, 2048);
            legacyPss.IsTrusted.ShouldBeTrue();

            XmlTrustDecision ctxPss = pinnedPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
                pssCert,
                XmlSecurityAlgorithmUris.RsaPssSha256,
                XmlSignatureAlgorithm.RsaPssSha256,
                XmlKeyConstraintPolicy.Default,
                XmlCryptoProviderSet.Empty));
            ctxPss.IsTrusted.ShouldBeTrue();
        }

        // SHA-256-restricted PSS cert rejected for RsaPssSha384.
        pinnedPolicy.EvaluateSigner(pssSha256RestrictedCert, XmlSignatureAlgorithm.RsaPssSha384, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        pinnedPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
            pssSha256RestrictedCert,
            XmlSecurityAlgorithmUris.RsaPssSha384,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlKeyConstraintPolicy.Default,
            XmlCryptoProviderSet.Empty)).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");

        // 4. X509ChainTrustPolicy (both EvaluateSigner overloads, known-signer AND hint-cached paths).
        using var chainPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [caCert],
            KnownSignerCertificates = [pssUnrestrictedCert],
            RevocationMode = X509RevocationMode.NoCheck,
            TimeProvider = clock,
            RequireDigitalSignatureKeyUsage = true,
        });

        // Known signer entry
        chainPolicy.EvaluateSigner(pssUnrestrictedCert, XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        chainPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
            pssUnrestrictedCert,
            XmlSecurityAlgorithmUris.RsaSha256,
            XmlSignatureAlgorithm.RsaSha256,
            XmlKeyConstraintPolicy.Default,
            XmlCryptoProviderSet.Empty)).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        chainPolicy.EvaluateSigner(pssUnrestrictedCert, XmlSignatureAlgorithm.RsaPssSha256, 2048).IsTrusted.ShouldBeTrue();
        chainPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
            pssUnrestrictedCert,
            XmlSecurityAlgorithmUris.RsaPssSha256,
            XmlSignatureAlgorithm.RsaPssSha256,
            XmlKeyConstraintPolicy.Default,
            XmlCryptoProviderSet.Empty)).IsTrusted.ShouldBeTrue();

        // Hint-cached leaf entry
        IReadOnlyList<X509Certificate2> resolvedLeaves = chainPolicy.ResolveCandidateCertificates(new XmlSignerHint(pssSha256RestrictedCert.RawDataMemory));
        resolvedLeaves.Count.ShouldBe(1);
        chainPolicy.EvaluateSigner(resolvedLeaves[0], XmlSignatureAlgorithm.RsaSha256, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        chainPolicy.EvaluateSigner(new XmlSignerEvaluationContext(
            resolvedLeaves[0],
            XmlSecurityAlgorithmUris.RsaSha256,
            XmlSignatureAlgorithm.RsaSha256,
            XmlKeyConstraintPolicy.Default,
            XmlCryptoProviderSet.Empty)).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
        chainPolicy.EvaluateSigner(resolvedLeaves[0], XmlSignatureAlgorithm.RsaPssSha256, 2048).IsTrusted.ShouldBeTrue();
        chainPolicy.EvaluateSigner(resolvedLeaves[0], XmlSignatureAlgorithm.RsaPssSha384, 2048).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");
    }

    [Test]
    public async Task EnvelopedAndMultiReferenceVerify_RejectPkcs1WithRsaPssSpkiCert_AndAcceptRsaPss()
    {
        using RSA key = RSA.Create(2048);
        using X509Certificate2 pssSpkiCert = CreateRsaPssSpkiCert(
            "CN=issue1571-xml.example.invalid",
            key,
            BaseTime.AddDays(-1),
            BaseTime.AddDays(30),
            issuerCert: null,
            issuerKey: null,
            serial: [0x15, 0x71, 0x03],
            includeSha256PssParams: true);

        var clock = new FixedClock(BaseTime);
        var pssTrust = new PinnedCertificateTrustPolicy([pssSpkiCert], clock, requireDigitalSignatureKeyUsage: true);
        XmlSigningCredentials creds = XmlSigningCredentials.FromRsa(key, pssSpkiCert);

        // Enveloped XMLDSig
        byte[] envelopedXml = "<Doc xmlns=\"urn:issue1571\" Id=\"doc1\"><Value>hello</Value></Doc>"u8.ToArray();
        XmlTargetSelector docTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc", "urn:issue1571"), XmlIdAttributeRule.Id);
        XmlSignatureProfile envProfile = CreateEnvelopedDualRsaProfile();

        byte[] pkcs1EnvSigned = XmlEnvelopedSignature.Sign(
            envelopedXml,
            docTarget,
            creds,
            new XmlSigningOptions { Profile = envProfile, SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256 });

        XmlSecurityException envEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(pkcs1EnvSigned, docTarget, pssTrust, new XmlVerificationOptions { Profile = envProfile }));
        envEx.FailureCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");

        byte[] pssEnvSigned = XmlEnvelopedSignature.Sign(
            envelopedXml,
            docTarget,
            creds,
            new XmlSigningOptions { Profile = envProfile, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256 });

        using (VerifiedXmlSelection envVerified = XmlEnvelopedSignature.Verify(pssEnvSigned, docTarget, pssTrust, new XmlVerificationOptions { Profile = envProfile }))
        {
            envVerified.AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaPssSha256);
            Encoding.UTF8.GetString(envVerified.ToUtf8Bytes()).ShouldContain("hello", Shouldly.Case.Sensitive);
        }

        // Multi-reference XMLDSig (XmlStreamingSignature.VerifyMultiReference)
        byte[] multiXml = "<Envelope xmlns=\"urn:issue1571\"><Header/><Body Id=\"b1\">multi</Body></Envelope>"u8.ToArray();
        XmlTargetSelector headerSel = XmlTargetSelector.ForElement(new XmlExpandedName("Header", "urn:issue1571"), [new XmlExpandedName("Envelope", "urn:issue1571")]);
        XmlTargetSelector bodySel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", "urn:issue1571"), XmlIdAttributeRule.Id, [new XmlExpandedName("Envelope", "urn:issue1571")]);
        XmlSignatureProfile multiProfile = new(
            name: "issue1571-multi-dual-rsa",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.RsaPssSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false);

        byte[] pkcs1MultiSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            multiXml,
            [bodySel],
            headerSel,
            creds,
            detachedResources: null,
            new XmlSigningOptions { Profile = multiProfile, SignatureAlgorithm = XmlSignatureAlgorithm.RsaSha256 });

        XmlSecurityException multiEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlStreamingSignature.VerifyMultiReference(
                pkcs1MultiSigned,
                [XmlExpectedReference.ForIdentifiedElement(bodySel)],
                headerSel,
                pssTrust,
                new XmlVerificationOptions { Profile = multiProfile }));
        multiEx.FailureCode.ShouldBe("CXML_TRUST_KEY_TYPE_MISMATCH");

        byte[] pssMultiSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            multiXml,
            [bodySel],
            headerSel,
            creds,
            detachedResources: null,
            new XmlSigningOptions { Profile = multiProfile, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256 });

        using VerifiedXmlSignatureBundle multiVerified = XmlStreamingSignature.VerifyMultiReference(
            pssMultiSigned,
            [XmlExpectedReference.ForIdentifiedElement(bodySel)],
            headerSel,
            pssTrust,
            new XmlVerificationOptions { Profile = multiProfile });
        multiVerified.AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaPssSha256);
    }

    [Test]
    public void X509OfflineCrlValidator_RejectsPkcs1CrlSignedByRsaPssSpkiCa_AndAcceptsPssCrl()
    {
        using RSA pssCaKey = RSA.Create(2048);
        using X509Certificate2 pssCaCert = CreateRsaPssSpkiCert(
            "CN=issue1571-pss-ca.example.invalid",
            pssCaKey,
            BaseTime.AddDays(-10),
            BaseTime.AddDays(365),
            issuerCert: null,
            issuerKey: null,
            serial: [0x15, 0x71, 0x10],
            includeSha256PssParams: true,
            isCa: true,
            keyUsage: X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature);

        using RSA leafKey = RSA.Create(2048);
        using X509Certificate2 leafCert = CreateRsaPssSpkiCert(
            "CN=issue1571-leaf.example.invalid",
            leafKey,
            BaseTime.AddDays(-1),
            BaseTime.AddDays(30),
            issuerCert: pssCaCert,
            issuerKey: pssCaKey,
            serial: [0x15, 0x71, 0x11],
            includeSha256PssParams: false,
            signWithPss: true);

        byte[] pkcs1CrlDer = CreateCrlDer(pssCaKey, pssCaCert, BaseTime.AddHours(-1), BaseTime.AddDays(7), usePss: false);
        ImmutableArray<X509OfflineCrlValidator.ParsedOfflineCrl> parsedPkcs1 = X509OfflineCrlValidator.ParseCrls([pkcs1CrlDer]);
        X509OfflineCrlValidator.ValidateCertificateAgainstCrls(leafCert, pssCaCert, parsedPkcs1, BaseTime, TimeSpan.Zero, out string pkcs1Failure).ShouldBeFalse();
        pkcs1Failure.ShouldBe("CXML_TRUST_REVOCATION_UNKNOWN");

        byte[] pssCrlDer = CreateCrlDer(pssCaKey, pssCaCert, BaseTime.AddHours(-1), BaseTime.AddDays(7), usePss: true);
        ImmutableArray<X509OfflineCrlValidator.ParsedOfflineCrl> parsedPss = X509OfflineCrlValidator.ParseCrls([pssCrlDer]);
        X509OfflineCrlValidator.ValidateCertificateAgainstCrls(leafCert, pssCaCert, parsedPss, BaseTime, TimeSpan.Zero, out string pssFailure).ShouldBeTrue();
        pssFailure.ShouldBe(string.Empty);
    }

    private static XmlSignatureProfile CreateEnvelopedDualRsaProfile() =>
        new(
            name: "issue1571-enveloped-dual-rsa",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256, XmlSignatureAlgorithm.RsaPssSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false,
            allowDetachedReferences: false);

    private static X509Certificate2 CreateStandardCaCert(string subject, RSA caKey)
    {
        var req = new CertificateRequest(subject, caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        return req.CreateSelfSigned(BaseTime.AddDays(-10), BaseTime.AddDays(365));
    }

    [Test]
    public void RsaPssSpkiCertificate_MalformedOrWeakParameters_AreRejectedFailClosed()
    {
        using RSA key = RSA.Create(2048);
        using RSA caKey = RSA.Create(2048);
        using X509Certificate2 caCert = CreateStandardCaCert("CN=issue1571-badparams-ca.example.invalid", caKey);

        byte[] emptySeq = [0x30, 0x00]; // SEQUENCE {} -> defaults to SHA-1 per RFC 4055
        byte[] asnNull = [0x05, 0x00]; // NULL instead of RSASSA-PSS-params SEQUENCE
        byte[] sha1Params = BuildCustomPssParams("1.3.14.3.2.26", "1.3.14.3.2.26", 20, trailerField: null);
        byte[] mgfMismatchParams = BuildCustomPssParams("2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.2", 32, trailerField: null);
        byte[] oversizeSaltParams = BuildCustomPssParams("2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.1", 33, trailerField: null);
        byte[] badTrailerParams = BuildCustomPssParams("2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.1", 32, trailerField: 2);

        byte[][] badCases = [emptySeq, asnNull, sha1Params, mgfMismatchParams, oversizeSaltParams, badTrailerParams];
        byte[] payload = "rfc4055-bad-params"u8.ToArray();
        byte[] pssSig = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

        for (int i = 0; i < badCases.Length; i++)
        {
            using X509Certificate2 badCert = CreateRsaPssSpkiCert(
                $"CN=issue1571-bad-{i}.example.invalid",
                key,
                BaseTime.AddDays(-1),
                BaseTime.AddDays(30),
                issuerCert: caCert,
                issuerKey: caKey,
                serial: [0x15, 0x71, (byte)(0x50 + i)],
                includeSha256PssParams: false,
                customPssParamsDer: badCases[i]);

            XmlSignatureCrypto.IsCertificateKeyCompatible(badCert, XmlSignatureAlgorithm.RsaPssSha256).ShouldBeFalse();
            XmlSignatureCrypto.IsCertificateKeyCompatibleWithBuiltInAlgorithm(badCert, XmlSignatureAlgorithm.RsaPssSha256).ShouldBeFalse();
            XmlSignatureCrypto.VerifyData(payload, pssSig, XmlSignatureAlgorithm.RsaPssSha256, badCert).ShouldBeFalse();
        }
    }

    private static byte[] BuildCustomPssParams(string hashOid, string mgfHashOid, int saltLen, int? trailerField)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        var c0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var c1 = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);
        var c2 = new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true);
        var c3 = new Asn1Tag(TagClass.ContextSpecific, 3, isConstructed: true);
        using (writer.PushSequence())
        {
            using (writer.PushSequence(c0))
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(hashOid);
                writer.WriteNull();
            }
            using (writer.PushSequence(c1))
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.8");
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(mgfHashOid);
                    writer.WriteNull();
                }
            }
            using (writer.PushSequence(c2))
                writer.WriteInteger(saltLen);
            if (trailerField.HasValue)
            {
                using (writer.PushSequence(c3))
                    writer.WriteInteger(trailerField.Value);
            }
        }
        return writer.Encode();
    }

    private static X509Certificate2 CreateRsaPssSpkiCert(
        string subject,
        RSA key,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        X509Certificate2? issuerCert,
        RSA? issuerKey,
        byte[] serial,
        bool includeSha256PssParams,
        bool isCa = false,
        X509KeyUsageFlags keyUsage = X509KeyUsageFlags.DigitalSignature,
        bool signWithPss = false,
        byte[]? customPssParamsDer = null)
    {
        var ctx0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var ctx3 = new Asn1Tag(TagClass.ContextSpecific, 3, isConstructed: true);
        bool usePssCertSig = signWithPss || issuerKey is null;
        X500DistinguishedName subjectDn = new(subject);
        X500DistinguishedName issuerDn = issuerCert?.SubjectName ?? subjectDn;
        byte[] rsaPubKeyDer = key.ExportRSAPublicKey();

        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            using (tbsWriter.PushSequence(ctx0))
                tbsWriter.WriteInteger(2); // v3
            tbsWriter.WriteInteger(new BigInteger(serial, isUnsigned: true, isBigEndian: true));
            WriteCertSigAlgId(tbsWriter, usePssCertSig);
            tbsWriter.WriteEncodedValue(issuerDn.RawData);
            using (tbsWriter.PushSequence())
            {
                tbsWriter.WriteUtcTime(notBefore.ToUniversalTime());
                tbsWriter.WriteUtcTime(notAfter.ToUniversalTime());
            }
            tbsWriter.WriteEncodedValue(subjectDn.RawData);
            using (tbsWriter.PushSequence()) // SubjectPublicKeyInfo
            {
                using (tbsWriter.PushSequence())
                {
                    tbsWriter.WriteObjectIdentifier("1.2.840.113549.1.1.10"); // id-RSASSA-PSS
                    if (customPssParamsDer is not null)
                        tbsWriter.WriteEncodedValue(customPssParamsDer);
                    else if (includeSha256PssParams)
                        WriteRsaPssSha256Params(tbsWriter);
                }
                tbsWriter.WriteBitString(rsaPubKeyDer, unusedBitCount: 0);
            }
            using (tbsWriter.PushSequence(ctx3))
            using (tbsWriter.PushSequence())
            {
                var bcExt = new X509BasicConstraintsExtension(isCa, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true);
                using (tbsWriter.PushSequence())
                {
                    tbsWriter.WriteObjectIdentifier(bcExt.Oid!.Value!);
                    tbsWriter.WriteBoolean(true);
                    tbsWriter.WriteOctetString(bcExt.RawData);
                }
                var kuExt = new X509KeyUsageExtension(keyUsage, critical: true);
                using (tbsWriter.PushSequence())
                {
                    tbsWriter.WriteObjectIdentifier(kuExt.Oid!.Value!);
                    tbsWriter.WriteBoolean(true);
                    tbsWriter.WriteOctetString(kuExt.RawData);
                }
            }
        }

        byte[] tbsDer = tbsWriter.Encode();
        RSA signerKey = issuerKey ?? key;
        byte[] sig = signerKey.SignData(tbsDer, HashAlgorithmName.SHA256, usePssCertSig ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);

        var certWriter = new AsnWriter(AsnEncodingRules.DER);
        using (certWriter.PushSequence())
        {
            certWriter.WriteEncodedValue(tbsDer);
            WriteCertSigAlgId(certWriter, usePssCertSig);
            certWriter.WriteBitString(sig, unusedBitCount: 0);
        }
        return X509CertificateLoader.LoadCertificate(certWriter.Encode());
    }

    private static byte[] CreateCrlDer(RSA caKey, X509Certificate2 caCert, DateTimeOffset thisUpdateUtc, DateTimeOffset nextUpdateUtc, bool usePss)
    {
        var tbsWriter = new AsnWriter(AsnEncodingRules.DER);
        using (tbsWriter.PushSequence())
        {
            tbsWriter.WriteInteger(1); // v2
            WriteCertSigAlgId(tbsWriter, usePss);
            tbsWriter.WriteEncodedValue(caCert.SubjectName.RawData);
            tbsWriter.WriteGeneralizedTime(thisUpdateUtc.ToUniversalTime(), omitFractionalSeconds: true);
            tbsWriter.WriteGeneralizedTime(nextUpdateUtc.ToUniversalTime(), omitFractionalSeconds: true);
        }

        byte[] tbsDer = tbsWriter.Encode();
        byte[] sig = caKey.SignData(tbsDer, HashAlgorithmName.SHA256, usePss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);

        var crlWriter = new AsnWriter(AsnEncodingRules.DER);
        using (crlWriter.PushSequence())
        {
            crlWriter.WriteEncodedValue(tbsDer);
            WriteCertSigAlgId(crlWriter, usePss);
            crlWriter.WriteBitString(sig, unusedBitCount: 0);
        }
        return crlWriter.Encode();
    }

    private static void WriteCertSigAlgId(AsnWriter writer, bool usePss)
    {
        using (writer.PushSequence())
        {
            if (usePss)
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.10");
                WriteRsaPssSha256Params(writer);
            }
            else
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.11");
                writer.WriteNull();
            }
        }
    }

    private static void WriteRsaPssSha256Params(AsnWriter writer)
    {
        var c0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        var c1 = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);
        var c2 = new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true);
        using (writer.PushSequence())
        {
            using (writer.PushSequence(c0))
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                writer.WriteNull();
            }
            using (writer.PushSequence(c1))
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.2.840.113549.1.1.8");
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    writer.WriteNull();
                }
            }
            using (writer.PushSequence(c2))
            {
                writer.WriteInteger(32);
            }
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
