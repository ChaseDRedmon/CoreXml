using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.As4;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4CveHardeningTests
{
    [Test]
    public void As4Limits_Clamps_MaxXmlDepth_And_MaxCandidateVerificationAttempts()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new As4Limits { MaxXmlDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new As4Limits { MaxXmlDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new As4Limits { MaxCandidateVerificationAttempts = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new As4Limits { MaxCandidateVerificationAttempts = 257 });

        var limits = new As4Limits
        {
            MaxXmlDepth = 1024,
            MaxCandidateVerificationAttempts = 256,
        };
        limits.MaxXmlDepth.ShouldBe(1024);
        limits.MaxCandidateVerificationAttempts.ShouldBe(256);
    }

    [Test]
    public async Task ReceiptVerification_Caps_CandidateVerificationAttempts_And_Honors_Ancestor_Namespaces_On_SignedInfo()
    {
        DateTimeOffset now = new(2026, 4, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);

        using RSA signerRsa = RSA.Create(3072);
        using X509Certificate2 signerCert = As4TestFixtures.CreateRsaCert("CN=as4-signer.example.invalid", signerRsa, now);
        using RSA wrongRsa1 = RSA.Create(3072);
        using X509Certificate2 wrongCert1 = As4TestFixtures.CreateRsaCert("CN=as4-wrong1.example.invalid", wrongRsa1, now);
        using RSA wrongRsa2 = RSA.Create(3072);
        using X509Certificate2 wrongCert2 = As4TestFixtures.CreateRsaCert("CN=as4-wrong2.example.invalid", wrongRsa2, now);
        using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 ecCert = As4TestFixtures.CreateEcCert("CN=as4-ec.example.invalid", ec, now);

        As4PMode pMode = As4PMode.CreateEDelivery115StrictClassical(limits: new As4Limits { MaxCandidateVerificationAttempts = 2 });
        As4PMode sendPMode = new(
            "as4-receipt-test",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireEncryption = false,
            Limits = new As4Limits { MaxCandidateVerificationAttempts = 2 },
        };

        var creds = XmlSigningCredentials.FromRsa(signerRsa, signerCert);
        EbMs3Messaging userMsg = As4TestFixtures.CreateUserMessaging("msg-cve-1@example.invalid", timestamp: now);
        await using As4ProtectedMessage protectedMsg = await As4MessageProtector.ProtectAsync(new As4ProtectRequest
        {
            PMode = sendPMode,
            Messaging = userMsg,
            SigningCredentials = creds,
            TimeProvider = clock,
            BodyInnerXmlUtf8 = "<Order xmlns=\"urn:example:as4\"><Total>99</Total></Order>"u8.ToArray(),
        });

        using As4ValidatedMessage validatedUser = await As4MessageValidator.ValidateEnvelopeAsync(
            protectedMsg.SoapEnvelopeUtf8,
            new As4ValidationOptions
            {
                PMode = sendPMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([signerCert], enforceValidityWindow: true, timeProvider: clock),
                TimeProvider = clock,
            });
        (validatedUser.Messaging.UserMessage?.MessageInfo.MessageId).ShouldBe("msg-cve-1@example.invalid");
        validatedUser.CreatedUtc.ShouldNotBeNull();
        validatedUser.ExpiresUtc.ShouldNotBeNull();

        byte[] receiptSoap = await As4ReceiptBuilder.BuildReceiptSoapAsync(
            validatedUser,
            "rcpt-cve-1@example.invalid",
            sendPMode,
            creds,
            clock);

        // Move xmlns:ds from <ds:SignedInfo> up to <s:Envelope> (keeping canonical form identical under Exc-C14N!)
        // and drop <ds:KeyInfo> so candidate loop must search trustPolicy candidates.
        string receiptXml = Encoding.UTF8.GetString(receiptSoap);
        string hoistedXml = receiptXml
            .Replace("<s:Envelope ", "<s:Envelope xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\" ", StringComparison.Ordinal)
            .Replace("<ds:SignedInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">", "<ds:SignedInfo>", StringComparison.Ordinal);
        int kiStart = hoistedXml.IndexOf("<ds:KeyInfo>", StringComparison.Ordinal);
        int kiEnd = hoistedXml.IndexOf("</ds:KeyInfo>", StringComparison.Ordinal) + "</ds:KeyInfo>".Length;
        string hoistedWithoutKeyInfo = hoistedXml.Remove(kiStart, kiEnd - kiStart);
        byte[] hoistedBytes = Encoding.UTF8.GetBytes(hoistedWithoutKeyInfo);

        // 1. In-place SignedInfo C14N succeeds even though xmlns:ds was hoisted to <s:Envelope>,
        //    and ECDSA cert is pre-filtered so MaxCandidateVerificationAttempts = 1 still succeeds for signerCert!
        As4PMode tightPMode = new(
            "as4-receipt-tight",
            As4Mep.OneWayPush,
            As4SecurityProfile.EDelivery115StrictClassical,
            XmlSignatureAlgorithm.RsaPssSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlContentEncryptionAlgorithm.Aes256Gcm,
            XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256)
        {
            RequireEncryption = false,
            Limits = new As4Limits { MaxCandidateVerificationAttempts = 1 },
        };

        using As4ValidatedMessage verifiedReceipt = await As4MessageValidator.ValidateEnvelopeAsync(
            hoistedBytes,
            new As4ValidationOptions
            {
                PMode = tightPMode,
                TrustPolicy = new PinnedCertificateTrustPolicy([ecCert, signerCert], enforceValidityWindow: true, timeProvider: clock),
                TimeProvider = clock,
            });
        (verifiedReceipt.Messaging.SignalMessage?.MessageInfo.MessageId).ShouldBe("rcpt-cve-1@example.invalid");
        verifiedReceipt.CreatedUtc.ShouldNotBeNull();
        verifiedReceipt.ExpiresUtc.ShouldNotBeNull();

        // 2. Exceeding MaxCandidateVerificationAttempts = 2 with 2 wrong RSA certs before signer fails closed
        As4Exception capEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(
                hoistedBytes,
                new As4ValidationOptions
                {
                    PMode = pMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([wrongCert1, wrongCert2, signerCert], enforceValidityWindow: true, timeProvider: clock),
                    TimeProvider = clock,
                }));
        capEx.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
        capEx.FailureCode.ShouldBe("AS4_CANDIDATE_KEY_LIMIT");

        // 3. Crafted receipt with invalid PrefixList token fails closed with As4Exception (NOT unhandled ArgumentException)
        string invalidPrefixReceipt = receiptXml.Replace(
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>",
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"123bad\"/></ds:CanonicalizationMethod>",
            StringComparison.Ordinal);
        string.Equals(receiptXml, invalidPrefixReceipt, StringComparison.Ordinal).ShouldBeFalse();
        As4Exception badPrefixEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(
                Encoding.UTF8.GetBytes(invalidPrefixReceipt),
                new As4ValidationOptions
                {
                    PMode = sendPMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([signerCert], enforceValidityWindow: true, timeProvider: clock),
                    TimeProvider = clock,
                }));
        badPrefixEx.FailureKind.ShouldBe(As4FailureKind.InvalidMessage);
        badPrefixEx.FailureCode.ShouldBe("AS4_INVALID_INCLUSIVE_PREFIX_LIST");

        // 4. Tab-separated PrefixList tokens are parsed cleanly as XML whitespace (fails signature digest mismatch, not ArgumentException)
        string tabPrefixReceipt = receiptXml.Replace(
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>",
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"s&#x9;eb\"/></ds:CanonicalizationMethod>",
            StringComparison.Ordinal);
        As4Exception tabEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(
                Encoding.UTF8.GetBytes(tabPrefixReceipt),
                new As4ValidationOptions
                {
                    PMode = sendPMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([signerCert], enforceValidityWindow: true, timeProvider: clock),
                    TimeProvider = clock,
                }));
        tabEx.FailureKind.ShouldBe(As4FailureKind.SignatureFailed);

        // 5. Empty <ec:InclusiveNamespaces PrefixList=""/> on Inclusive C14N is rejected fail-closed
        var inclusiveProfile = new As4SecurityProfile(
            "as4-incl-test",
            As4ProfileVersion.EDelivery115,
            [XmlSignatureAlgorithm.RsaPssSha384],
            [XmlDigestAlgorithm.Sha384],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments],
            [XmlContentEncryptionAlgorithm.Aes256Gcm],
            [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
            minimumRsaKeySizeBits: 3072);
        var inclusivePMode = new As4PMode("as4-incl-pmode", As4Mep.OneWayPush, inclusiveProfile) { RequireEncryption = false };
        string inclWithEmptyEc = receiptXml.Replace(
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>",
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"\"/></ds:CanonicalizationMethod>",
            StringComparison.Ordinal);
        As4Exception inclEcEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4MessageValidator.ValidateEnvelopeAsync(
                Encoding.UTF8.GetBytes(inclWithEmptyEc),
                new As4ValidationOptions
                {
                    PMode = inclusivePMode,
                    TrustPolicy = new PinnedCertificateTrustPolicy([signerCert], enforceValidityWindow: true, timeProvider: clock),
                    TimeProvider = clock,
                }));
        inclEcEx.FailureKind.ShouldBe(As4FailureKind.AlgorithmNotAllowed);
        inclEcEx.FailureCode.ShouldBe("AS4_UNEXPECTED_INCLUSIVE_PREFIXES");
    }
}
