using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

[NonParallelizable]
public sealed class XmlSecurityAuditAndScrubbingTests : IDisposable
{
    private const string SentinelPhi = "PHI-SSN-999-88-7777";
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly PinnedCertificateTrustPolicy _trustPolicy;
    private readonly XmlSigningCredentials _credentials;

    public XmlSecurityAuditAndScrubbingTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=audit.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _trustPolicy = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        _credentials = XmlSigningCredentials.FromCertificate(_cert);
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    [Test]
    public void XmlEnvelopedSignature_Verify_EmitsPrivacySafeAuditAndTelemetry()
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<Patient xmlns=\"urn:example:phi\" Id=\"p1\"><Secret>{SentinelPhi}</Secret></Patient>");
        var selector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Patient", "urn:example:phi"), XmlIdAttributeRule.Id);
        byte[] signed = XmlEnvelopedSignature.Sign(xml, selector, _credentials);

        var events = new List<XmlSecurityAuditEvent>();
        var metricOutcomes = new List<(string Component, string Operation, string Outcome)>();
        var activities = new List<Activity>();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = src => string.Equals(src.Name, XmlSecurityTelemetry.ActivitySourceName, StringComparison.Ordinal),
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add,
        };
        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (inst, listener) =>
        {
            if (string.Equals(inst.Meter.Name, XmlSecurityTelemetry.MeterName, StringComparison.Ordinal) &&
                string.Equals(inst.Name, "corexml.security.decisions", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(inst);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string? comp = null, op = null, outcome = null;
            foreach (KeyValuePair<string, object?> kv in tags)
            {
                if (string.Equals(kv.Key, "corexml.component", StringComparison.Ordinal)) comp = kv.Value?.ToString();
                else if (string.Equals(kv.Key, "corexml.operation", StringComparison.Ordinal)) op = kv.Value?.ToString();
                else if (string.Equals(kv.Key, "corexml.outcome", StringComparison.Ordinal)) outcome = kv.Value?.ToString();
            }
            if (comp is not null && op is not null && outcome is not null)
                metricOutcomes.Add((comp, op, outcome));
        });
        meterListener.Start();

        var opts = new XmlVerificationOptions { AuditCallback = events.Add };
        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, selector, _trustPolicy, opts))
        {
            verified.Signer.ThumbprintSha256.ShouldNotBeNullOrWhiteSpace();
        }

        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace(SentinelPhi, "PHI-TAMPERED", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(tampered, selector, _trustPolicy, opts));

        events.Count.ShouldBe(2);
        events[0].Component.ShouldBe("xmldsig");
        events[0].Operation.ShouldBe("verify-enveloped");
        events[0].Succeeded.ShouldBeTrue();
        events[0].Stage.ShouldBe("accepted");
        events[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);
        events[0].SecurityTier.ShouldNotBeNull();
        events[0].SignerThumbprintSha256.ShouldNotBeNullOrWhiteSpace();

        events[1].Succeeded.ShouldBeFalse();
        events[1].Stage.ShouldBe("verify");
        events[1].FailureCode.ShouldNotBeNullOrWhiteSpace();
        events[1].SignerThumbprintSha256.ShouldBeNull();

        foreach (XmlSecurityAuditEvent ev in events)
        {
            (ev.FailureCode ?? string.Empty).ShouldNotContain(SentinelPhi);
            (ev.ProfileName ?? string.Empty).ShouldNotContain(SentinelPhi);
            (ev.AlgorithmUri ?? string.Empty).ShouldNotContain(SentinelPhi);
        }

        metricOutcomes.ShouldContain(("xmldsig", "verify-enveloped", "succeeded"));
        metricOutcomes.ShouldContain(("xmldsig", "verify-enveloped", "failed"));
        activities.Count.ShouldBeGreaterThanOrEqualTo(2);
        foreach (Activity act in activities)
        {
            foreach (KeyValuePair<string, object?> tag in act.TagObjects)
            {
                (tag.Value?.ToString() ?? string.Empty).ShouldNotContain(SentinelPhi);
                string.Equals(tag.Key, "signer.thumbprint", StringComparison.Ordinal).ShouldBeFalse();
            }
        }
    }

    [Test]
    public async Task XmlStreamingSignature_VerifyMultiReference_And_XmlEncryption_Decrypt_EmitAudit()
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<Doc xmlns=\"urn:example:s\" Id=\"d1\"><Secret>{SentinelPhi}</Secret></Doc>");
        byte[] signedEnveloping = XmlStreamingSignature.SignEnvelopingXml(xml, "obj-1", _credentials);

        var sigEvents = new List<XmlSecurityAuditEvent>();
        var sigOpts = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.EnvelopingRsaSha256ExcC14nV1,
            AuditCallback = sigEvents.Add,
        };
        using (VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
                   signedEnveloping, "obj-1", XmlEnvelopingObjectKind.CanonicalizedXml, _trustPolicy, sigOpts))
        {
            bundle.References.ShouldHaveSingleItem();
        }
        sigEvents.ShouldHaveSingleItem();
        sigEvents[0].Component.ShouldBe("xmldsig");
        sigEvents[0].Operation.ShouldBe("verify-enveloping");
        sigEvents[0].Succeeded.ShouldBeTrue();
        sigEvents[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.RsaSha256);

        byte[] encrypted = XmlEncryption.Encrypt(
            xml,
            XmlTargetSelector.WholeDocument,
            XmlEncryptionMode.Element,
            XmlEncryptionRecipient.FromCertificate(_cert, "rx-1"));

        var encEvents = new List<XmlSecurityAuditEvent>();
        var decOpts = new XmlDecryptionOptions { AuditCallback = encEvents.Add };
        using (DecryptedXmlResult decrypted = XmlEncryption.Decrypt(
                   encrypted,
                   XmlTargetSelector.WholeDocument,
                   StaticRsaDecryptionKeyResolver.FromCertificate(_cert, "rx-1"),
                   decOpts))
        {
            decrypted.DecryptedUtf8Length.ShouldBeGreaterThan(0);
        }

        using var wrongRsa = RSA.Create(2048);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(
                encrypted,
                XmlTargetSelector.WholeDocument,
                StaticRsaDecryptionKeyResolver.FromRsa(wrongRsa, "wrong"),
                decOpts));

        encEvents.Count.ShouldBe(2);
        encEvents[0].Component.ShouldBe("xmlenc");
        encEvents[0].Operation.ShouldBe("decrypt");
        encEvents[0].Succeeded.ShouldBeTrue();
        encEvents[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.Aes256Gcm);
        encEvents[1].Succeeded.ShouldBeFalse();
        encEvents[1].FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
        (encEvents[1].FailureCode ?? string.Empty).ShouldNotContain(SentinelPhi);
    }

    [Test]
    public void XmlEncodingTranscoder_MismatchedUtf16Declaration_DoesNotLeakWireEncodingName()
    {
        string xmlText = $"<?xml version=\"1.0\" encoding=\"{SentinelPhi}\"?><root/>";
        byte[] utf16LeWithBom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(xmlText)).ToArray();

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncodingTranscoder.TranscodeUtf16ToPreflightUtf8(
                utf16LeWithBom,
                XmlDetectedEncoding.Utf16LittleEndianWithBom,
                XmlSecurityLimits.Default,
                out _));

        ex.Message.ShouldNotContain(SentinelPhi);
        (ex.InnerException?.Message ?? string.Empty).ShouldNotContain(SentinelPhi);
    }

    [Test]
    public void DecryptDetachedBinary_AllThreeOverloads_EmitAuditEvents_And_FormatSecurityTier_ReturnsConstants()
    {
        XmlSecurityTelemetry.FormatSecurityTier(XmlAlgorithmSecurityTier.PostQuantum).ShouldBe("PostQuantum");
        XmlSecurityTelemetry.FormatSecurityTier(XmlAlgorithmSecurityTier.Hybrid).ShouldBe("Hybrid");
        XmlSecurityTelemetry.FormatSecurityTier(XmlAlgorithmSecurityTier.ClassicalStrong).ShouldBe("ClassicalStrong");
        XmlSecurityTelemetry.FormatSecurityTier(XmlAlgorithmSecurityTier.LegacyCompat).ShouldBe("LegacyCompat");

        byte[] plaintext = Encoding.UTF8.GetBytes("DETACHED-BINARY-AUDIT-PAYLOAD");

        // 1. RSA-OAEP overload (IXmlDecryptionKeyResolver)
        using DetachedEncryptedBinaryResult rsaEnc = XmlEncryption.EncryptDetachedBinary(
            plaintext,
            "cid:rsa-att@example.invalid",
            "urn:example:binary",
            XmlEncryptionRecipient.FromCertificate(_cert, "rx-rsa"));
        DetachedEncryptedDataDescriptor rsaDesc = XmlEncryption.ParseDetachedEncryptedDataDescriptors(rsaEnc.EncryptedDataXmlUtf8.Span)[0];

        var rsaEvents = new List<XmlSecurityAuditEvent>();
        var rsaOpts = new XmlDecryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1,
            AuditCallback = rsaEvents.Add,
        };
        using (DetachedDecryptedBinaryResult dec = XmlEncryption.DecryptDetachedBinary(
                   rsaEnc.CipherPayload.Span,
                   rsaDesc,
                   StaticRsaDecryptionKeyResolver.FromCertificate(_cert, "rx-rsa"),
                   rsaOpts))
        {
            dec.Plaintext.ToArray().ShouldBe(plaintext);
        }

        using (RSA wrongRsa = RSA.Create(2048))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.DecryptDetachedBinary(
                    rsaEnc.CipherPayload.Span,
                    rsaDesc,
                    StaticRsaDecryptionKeyResolver.FromRsa(wrongRsa, "wrong"),
                    rsaOpts));
        }

        rsaEvents.Count.ShouldBe(2);
        rsaEvents[0].Component.ShouldBe("xmlenc");
        rsaEvents[0].Operation.ShouldBe("decrypt-detached-binary");
        rsaEvents[0].Succeeded.ShouldBeTrue();
        rsaEvents[0].AlgorithmUri.ShouldBe(XmlSecurityAlgorithmUris.Aes256Gcm);
        rsaEvents[1].Succeeded.ShouldBeFalse();
        rsaEvents[1].FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // 2. ECDH-ES overload (IXmlKeyAgreementDecryptionKeyResolver)
        using ECDiffieHellman rxEc = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using DetachedEncryptedBinaryResult ecEnc = XmlEncryption.EncryptDetachedBinary(
            plaintext,
            "cid:ec-att@example.invalid",
            "urn:example:binary",
            XmlEncryptionRecipient.FromEcdhPublicKey(rxEc, "rx-ec"),
            new XmlEncryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 });
        DetachedEncryptedDataDescriptor ecDesc = XmlEncryption.ParseDetachedEncryptedDataDescriptors(
            ecEnc.EncryptedDataXmlUtf8.Span,
            options: new XmlDecryptionOptions { Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1 })[0];

        var ecEvents = new List<XmlSecurityAuditEvent>();
        var ecOpts = new XmlDecryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmEcdhEsHkdfV1,
            AuditCallback = ecEvents.Add,
        };
        using (DetachedDecryptedBinaryResult dec = XmlEncryption.DecryptDetachedBinary(
                   ecEnc.CipherPayload.Span,
                   ecDesc,
                   StaticEcdhDecryptionKeyResolver.FromEcdh(rxEc, "rx-ec"),
                   ecOpts))
        {
            dec.Plaintext.ToArray().ShouldBe(plaintext);
        }

        using (ECDiffieHellman wrongEc = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.DecryptDetachedBinary(
                    ecEnc.CipherPayload.Span,
                    ecDesc,
                    StaticEcdhDecryptionKeyResolver.FromEcdh(wrongEc, "wrong"),
                    ecOpts));
        }

        ecEvents.Count.ShouldBe(2);
        ecEvents[0].Component.ShouldBe("xmlenc");
        ecEvents[0].Operation.ShouldBe("decrypt-detached-binary");
        ecEvents[0].Succeeded.ShouldBeTrue();
        ecEvents[1].Succeeded.ShouldBeFalse();

        // 3. KeyMaterial overload (IXmlKeyMaterialResolver)
        var kmEvents = new List<XmlSecurityAuditEvent>();
        var kmOpts = new XmlDecryptionOptions
        {
            Profile = XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1,
            AuditCallback = kmEvents.Add,
        };
        var kmResolver = new SingleRsaKeyMaterialResolver(_rsa);
        using (DetachedDecryptedBinaryResult dec = XmlEncryption.DecryptDetachedBinary(
                   rsaEnc.CipherPayload.Span,
                   rsaDesc,
                   kmResolver,
                   kmOpts))
        {
            dec.Plaintext.ToArray().ShouldBe(plaintext);
        }

        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.DecryptDetachedBinary(
                rsaEnc.CipherPayload.Span,
                rsaDesc,
                kmResolver,
                new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1, AuditCallback = kmEvents.Add }));

        kmEvents.Count.ShouldBe(2);
        kmEvents[0].Component.ShouldBe("xmlenc");
        kmEvents[0].Operation.ShouldBe("decrypt-detached-binary");
        kmEvents[0].Succeeded.ShouldBeTrue();
        kmEvents[1].Succeeded.ShouldBeFalse();
        kmEvents[1].FailureCode.ShouldBe("CXML_SEC_CIPHER_REFERENCE_DISALLOWED");
    }

    private sealed class SingleRsaKeyMaterialResolver(RSA key) : IXmlKeyMaterialResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint untrustedHint, string algorithmUri, out XmlResolvedKeyMaterial resolvedKey)
        {
            resolvedKey = new XmlResolvedKeyMaterial(algorithmUri, key, "rx-rsa", ownsKey: false);
            return true;
        }
    }
}
