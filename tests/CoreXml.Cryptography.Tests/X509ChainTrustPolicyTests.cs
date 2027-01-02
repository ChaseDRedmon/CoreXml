using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class X509ChainTrustPolicyTests
{
    private const string DocumentSigningEku = "1.3.6.1.5.5.7.3.3";
    private const string ServerAuthEku = "1.3.6.1.5.5.7.3.1";
    private const string AllowedDns = "signer.health.example.invalid";
    private const string AllowedUri = "urn:org:health:signer-1";

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private static (X509Certificate2 Root, X509Certificate2 Intermediate, X509Certificate2 Leaf) CreateThreeTierRsaChain(
        DateTimeOffset now,
        int leafRsaBits = 2048,
        DateTimeOffset? leafNotBefore = null,
        DateTimeOffset? leafNotAfter = null,
        X509KeyUsageFlags leafKeyUsage = X509KeyUsageFlags.DigitalSignature,
        string? ekuOid = DocumentSigningEku,
        string? sanDns = AllowedDns,
        string? sanUri = AllowedUri,
        string? cdpUrl = null,
        string rootCn = "CN=Test Root CA",
        string intermediateCn = "CN=Test Intermediate CA")
    {
        using RSA rootKey = RSA.Create(3072);
        var rootReq = new CertificateRequest(rootCn, rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
        rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        rootReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootReq.PublicKey, false));
        X509Certificate2 root = rootReq.CreateSelfSigned(now.AddDays(-30), now.AddDays(365));

        using RSA intKey = RSA.Create(2048);
        var intReq = new CertificateRequest(intermediateCn, intKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        intReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        intReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        intReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(intReq.PublicKey, false));
        using X509Certificate2 intPublic = intReq.Create(root, now.AddDays(-20), now.AddDays(180), CreateSerial(1));
        X509Certificate2 intermediate = intPublic.CopyWithPrivateKey(intKey);

        using RSA leafKey = RSA.Create(leafRsaBits);
        var leafReq = new CertificateRequest("CN=signer.health.example.invalid", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        leafReq.CertificateExtensions.Add(new X509KeyUsageExtension(leafKeyUsage, true));
        if (ekuOid is not null)
            leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ekuOid)], false));
        if (sanDns is not null || sanUri is not null)
        {
            var san = new SubjectAlternativeNameBuilder();
            if (sanDns is not null)
                san.AddDnsName(sanDns);
            if (sanUri is not null)
                san.AddUri(new Uri(sanUri));
            leafReq.CertificateExtensions.Add(san.Build());
        }
        if (cdpUrl is not null)
            leafReq.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([cdpUrl]));
        leafReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(leafReq.PublicKey, false));

        using X509Certificate2 leafPublic = leafReq.Create(
            intermediate,
            leafNotBefore ?? now.AddDays(-10),
            leafNotAfter ?? now.AddDays(90),
            CreateSerial(2));
        X509Certificate2 leaf = leafPublic.CopyWithPrivateKey(leafKey);

        return (root, intermediate, leaf);
    }

    private static byte[] CreateSignedCrl(
        X509Certificate2 issuer,
        DateTimeOffset thisUpdate,
        DateTimeOffset nextUpdate,
        params X509Certificate2[] revokedCerts)
    {
        var builder = new CertificateRevocationListBuilder();
        foreach (X509Certificate2 revoked in revokedCerts)
            builder.AddEntry(revoked, thisUpdate.AddHours(-1));
        return builder.Build(
            issuer,
            crlNumber: 1,
            nextUpdate: nextUpdate,
            hashAlgorithm: HashAlgorithmName.SHA256,
            rsaSignaturePadding: RSASignaturePadding.Pkcs1,
            thisUpdate: thisUpdate);
    }

    private static byte[] CreateSerial(byte value) => [0x01, 0x02, 0x03, value];

    private static byte[] SignSampleDocument(X509Certificate2 leaf, XmlSignatureAlgorithm alg = XmlSignatureAlgorithm.RsaSha256)
    {
        byte[] xml = Encoding.UTF8.GetBytes("<doc xmlns=\"urn:sec\" Id=\"d1\"><value>ok</value></doc>");
        return XmlEnvelopedSignature.Sign(
            xml,
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("doc", "urn:sec"), XmlIdAttributeRule.Id),
            XmlSigningCredentials.FromCertificate(leaf),
            new XmlSigningOptions
            {
                SignatureAlgorithm = alg,
                DigestAlgorithm = alg is XmlSignatureAlgorithm.EcdsaSha384 ? XmlDigestAlgorithm.Sha384 : XmlDigestAlgorithm.Sha256,
            });
    }

    [Test]
    public void ThreeTierCustomRootChain_WithValidOfflineCrls_VerifiesEndToEnd_AndPopulatesVerifiedEmptyHintLookup()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        (X509Certificate2 root, X509Certificate2 intermediate, X509Certificate2 leaf) = CreateThreeTierRsaChain(now);
        using (root)
        using (intermediate)
        using (leaf)
        {
            byte[] rootCrl = CreateSignedCrl(root, now.AddHours(-1), now.AddDays(7));
            byte[] intCrl = CreateSignedCrl(intermediate, now.AddHours(-1), now.AddDays(7));
            byte[] signed = SignSampleDocument(leaf);

            using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                RevocationFlag = X509RevocationFlag.ExcludeRoot,
                OfflineCrls = [rootCrl, intCrl],
                RequiredExtendedKeyUsageOids = [DocumentSigningEku],
                RequireDigitalSignatureKeyUsage = true,
                AllowedSubjectNames = [leaf.Subject],
                AllowedDnsNames = [AllowedDns],
                AllowedUriNames = [AllowedUri],
                TimeProvider = new FixedTimeProvider(now),
            });

            // Before verification, empty hint returns no unverified leaves.
            policy.ResolveCandidateCertificates(XmlSignerHint.Empty).ShouldBeEmpty();

            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
                signed,
                XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("doc", "urn:sec"), XmlIdAttributeRule.Id),
                policy);
            verified.Signer.ThumbprintSha256.ShouldBe(leaf.GetCertHashString(HashAlgorithmName.SHA256));

            // After verification, empty hint exposes the verified leaf certificate.
            policy.ResolveCandidateCertificates(XmlSignerHint.Empty)
                .ShouldContain(c => string.Equals(c.GetCertHashString(HashAlgorithmName.SHA256), verified.Signer.ThumbprintSha256, StringComparison.OrdinalIgnoreCase));

            // Caller-owned certs remain usable after policy disposal; policy throws ObjectDisposedException afterwards.
            policy.Dispose();
            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() =>
                policy.ResolveCandidateCertificates(XmlSignerHint.Empty));
            root.RawData.ShouldNotBeEmpty();
            intermediate.RawData.ShouldNotBeEmpty();
        }
    }

    [Test]
    public void UntrustedRoot_RevokedLeaf_RevokedIntermediate_MissingAndStaleCrl_FailClosed()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        (X509Certificate2 root, X509Certificate2 intermediate, X509Certificate2 leaf) = CreateThreeTierRsaChain(now);
        (X509Certificate2 rogueRoot, X509Certificate2 rogueInt, X509Certificate2 rogueLeaf) = CreateThreeTierRsaChain(
            now,
            rootCn: "CN=Rogue Root CA",
            intermediateCn: "CN=Rogue Intermediate CA");
        (X509Certificate2 impostorRoot, X509Certificate2 impostorInt, X509Certificate2 impostorLeaf) = CreateThreeTierRsaChain(now);
        using (root)
        using (intermediate)
        using (leaf)
        using (rogueRoot)
        using (rogueInt)
        using (rogueLeaf)
        using (impostorRoot)
        using (impostorInt)
        using (impostorLeaf)
        {
            var clock = new FixedTimeProvider(now);
            byte[] validRootCrl = CreateSignedCrl(root, now.AddHours(-1), now.AddDays(7));
            byte[] validIntCrl = CreateSignedCrl(intermediate, now.AddHours(-1), now.AddDays(7));
            byte[] leafRevokedCrl = CreateSignedCrl(intermediate, now.AddHours(-1), now.AddDays(7), leaf);
            byte[] intRevokedCrl = CreateSignedCrl(root, now.AddHours(-1), now.AddDays(7), intermediate);
            byte[] staleIntCrl = CreateSignedCrl(intermediate, now.AddDays(-10), now.AddDays(-1));

            // Untrusted root and same-CN impostor rejected at candidate resolution without polluting cache.
            using (var untrustedPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [validRootCrl, validIntCrl],
                TimeProvider = clock,
            }))
            {
                untrustedPolicy.ResolveCandidateCertificates(new XmlSignerHint(rogueLeaf.RawData)).ShouldBeEmpty();
                untrustedPolicy.EvaluateSigner(rogueLeaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CHAIN_UNTRUSTED_ROOT");
                untrustedPolicy.ResolveCandidateCertificates(new XmlSignerHint(impostorLeaf.RawData)).ShouldBeEmpty();
                XmlTrustDecision impostorDecision = untrustedPolicy.EvaluateSigner(impostorLeaf, XmlSignatureAlgorithm.RsaSha256, 2048);
                impostorDecision.IsTrusted.ShouldBeFalse();
                // Linux OpenSSL / Windows CryptoAPI surface NotSignatureValid ("CXML_TRUST_CHAIN_INVALID");
                // macOS Apple Security.framework surfaces UntrustedRoot ("CXML_TRUST_CHAIN_UNTRUSTED_ROOT").
                impostorDecision.DiagnosticCode.ShouldBeOneOf("CXML_TRUST_CHAIN_INVALID", "CXML_TRUST_CHAIN_UNTRUSTED_ROOT");
            }

            // Revoked leaf rejected.
            using (var revokedLeafPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [validRootCrl, leafRevokedCrl],
                TimeProvider = clock,
            }))
            {
                revokedLeafPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CERT_REVOKED");
                revokedLeafPolicy.ResolveCandidateCertificates(XmlSignerHint.Empty).ShouldBeEmpty();
            }

            // Revoked leaf in a LATER CRL from the same issuer must still fail closed (never short-circuit on first valid CRL).
            using (var multiCrlPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [validRootCrl, validIntCrl, leafRevokedCrl],
                TimeProvider = clock,
            }))
            {
                multiCrlPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CERT_REVOKED");
            }

            // Revoked intermediate rejected under ExcludeRoot.
            using (var revokedIntPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                RevocationFlag = X509RevocationFlag.ExcludeRoot,
                OfflineCrls = [intRevokedCrl, validIntCrl],
                TimeProvider = clock,
            }))
            {
                revokedIntPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CERT_REVOKED");
            }

            // Missing covering CRL fails closed (no soft-fail).
            using (var missingCrlPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [validRootCrl],
                TimeProvider = clock,
            }))
            {
                missingCrlPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_REVOCATION_UNKNOWN");
            }

            // Expired/stale CRL fails closed.
            using (var staleCrlPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [validRootCrl, staleIntCrl],
                TimeProvider = clock,
            }))
            {
                staleCrlPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_REVOCATION_STALE");
            }
        }
    }

    [Test]
    public void OnlineRevocation_FailsClosedWhenUnreachable_AndBlocksUntrustedRootBeforeNetwork()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        (X509Certificate2 root, X509Certificate2 intermediate, X509Certificate2 leaf) =
            CreateThreeTierRsaChain(now, cdpUrl: "http://127.0.0.1:1/unreachable.crl");
        (X509Certificate2 rogueRoot, _, X509Certificate2 rogueLeaf) =
            CreateThreeTierRsaChain(
                now,
                cdpUrl: "http://127.0.0.1:1/rogue.crl",
                rootCn: "CN=Rogue Root CA",
                intermediateCn: "CN=Rogue Intermediate CA");
        using (root)
        using (intermediate)
        using (leaf)
        using (rogueRoot)
        using (rogueLeaf)
        {
            using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Online,
                UrlRetrievalTimeout = TimeSpan.FromSeconds(1),
                TimeProvider = new FixedTimeProvider(now),
            });

            // Untrusted root stops at local anchor gate before any network fetch.
            policy.EvaluateSigner(rogueLeaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                .DiagnosticCode.ShouldBe("CXML_TRUST_CHAIN_UNTRUSTED_ROOT");

            // Trusted chain with unreachable CDP fails closed with revocation unknown (never soft-fails).
            policy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                .DiagnosticCode.ShouldBe("CXML_TRUST_REVOCATION_UNKNOWN");
        }
    }

    [Test]
    public void ValidityWindow_ClockSkew_Eku_KeyUsage_SubjectAndSan_AreEnforced()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        (X509Certificate2 root, X509Certificate2 intermediate, X509Certificate2 leaf) = CreateThreeTierRsaChain(
            now,
            leafNotBefore: now.AddMinutes(-10),
            leafNotAfter: now.AddMinutes(-2));
        (X509Certificate2 root2, X509Certificate2 int2, X509Certificate2 badLeaf) = CreateThreeTierRsaChain(
            now,
            leafKeyUsage: X509KeyUsageFlags.KeyEncipherment,
            ekuOid: ServerAuthEku,
            sanDns: "wrong.example.invalid",
            sanUri: "urn:org:other");
        using (root)
        using (intermediate)
        using (leaf)
        using (root2)
        using (int2)
        using (badLeaf)
        {
            byte[] rootCrl = CreateSignedCrl(root, now.AddHours(-1), now.AddDays(1));
            byte[] intCrl = CreateSignedCrl(intermediate, now.AddHours(-1), now.AddDays(1));

            // Expired without skew -> fails; within 5-minute skew -> succeeds.
            using (var strictClockPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                TimeProvider = clock,
                ClockSkew = TimeSpan.Zero,
            }))
            {
                strictClockPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CERT_EXPIRED");
            }

            using (var skewPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                TimeProvider = clock,
                ClockSkew = TimeSpan.FromMinutes(5),
            }))
            {
                skewPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted.ShouldBeTrue();
            }

            // KeyUsage, EKU, Subject, DNS SAN, URI SAN rejections.
            using (var kuPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root2],
                IntermediateCertificates = [int2],
                RevocationMode = X509RevocationMode.NoCheck,
                RequireDigitalSignatureKeyUsage = true,
                TimeProvider = clock,
            }))
            {
                kuPolicy.EvaluateSigner(badLeaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_KEY_USAGE_INVALID");
            }

            using (var subjectPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                AllowedSubjectNames = ["CN=other.health.example.invalid"],
                TimeProvider = new FixedTimeProvider(now.AddMinutes(-5)),
            }))
            {
                subjectPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_SUBJECT_MISMATCH");
            }

            using (var notYetValidPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.NoCheck,
                TimeProvider = new FixedTimeProvider(now.AddHours(-1)),
            }))
            {
                notYetValidPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CERT_NOT_YET_VALID");
            }

            using (var dnsPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                AllowedDnsNames = ["expected.example.invalid"],
                TimeProvider = new FixedTimeProvider(now.AddMinutes(-5)),
            }))
            {
                dnsPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_SUBJECT_MISMATCH");
            }

            using (var ekuMismatchPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                RequiredExtendedKeyUsageOids = [ServerAuthEku],
                TimeProvider = new FixedTimeProvider(now.AddMinutes(-5)),
            }))
            {
                ekuMismatchPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_EKU_MISMATCH");
            }

            using (var uriMismatchPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                AllowedUriNames = ["urn:org:health:wrong"],
                TimeProvider = new FixedTimeProvider(now.AddMinutes(-5)),
            }))
            {
                uriMismatchPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_SUBJECT_MISMATCH");
            }
        }
    }

    [Test]
    public void StrictClassicalKeyConstraints_RejectRsa2048AndP256_AcceptP384WithEcdsaCrl()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        (X509Certificate2 rsaRoot, X509Certificate2 rsaInt, X509Certificate2 rsa2048Leaf) = CreateThreeTierRsaChain(now, leafRsaBits: 2048);
        using (rsaRoot)
        using (rsaInt)
        using (rsa2048Leaf)
        {
            byte[] rootCrl = CreateSignedCrl(rsaRoot, now.AddHours(-1), now.AddDays(1));
            byte[] intCrl = CreateSignedCrl(rsaInt, now.AddHours(-1), now.AddDays(1));
            using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [rsaRoot],
                IntermediateCertificates = [rsaInt],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                TimeProvider = clock,
            });

            var ctx = new XmlSignerEvaluationContext(
                rsa2048Leaf,
                XmlSecurityAlgorithmUris.RsaSha256,
                XmlSignatureAlgorithm.RsaSha256,
                XmlKeyConstraintPolicy.StrictClassical);
            policy.EvaluateSigner(ctx).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_SIZE_TOO_SMALL");
        }

        // ECDSA root + P-256 leaf (rejected under StrictClassical) + P-384 leaf (accepted with ECDSA CRL)
        using ECDsa rootEc = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var rootReq = new CertificateRequest("CN=EC Root CA", rootEc, HashAlgorithmName.SHA384);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using X509Certificate2 ecRoot = rootReq.CreateSelfSigned(now.AddDays(-10), now.AddDays(90));

        using ECDsa p256Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p256Req = new CertificateRequest("CN=p256.example.invalid", p256Key, HashAlgorithmName.SHA384);
        p256Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using X509Certificate2 p256Cert = p256Req.Create(ecRoot, now.AddDays(-1), now.AddDays(30), CreateSerial(10));

        using ECDsa p384Key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var p384Req = new CertificateRequest("CN=p384.example.invalid", p384Key, HashAlgorithmName.SHA384);
        p384Req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using X509Certificate2 p384Public = p384Req.Create(ecRoot, now.AddDays(-1), now.AddDays(30), CreateSerial(11));
        using X509Certificate2 p384Cert = p384Public.CopyWithPrivateKey(p384Key);

        byte[] ecCrl = new CertificateRevocationListBuilder().Build(
            ecRoot,
            crlNumber: 1,
            nextUpdate: now.AddDays(7),
            hashAlgorithm: HashAlgorithmName.SHA384,
            rsaSignaturePadding: RSASignaturePadding.Pkcs1,
            thisUpdate: now.AddHours(-1));

        using var ecPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [ecRoot],
            RevocationMode = X509RevocationMode.Offline,
            OfflineCrls = [ecCrl],
            TimeProvider = clock,
        });

        var p256Ctx = new XmlSignerEvaluationContext(
            p256Cert,
            XmlSecurityAlgorithmUris.EcdsaSha256,
            XmlSignatureAlgorithm.EcdsaSha256,
            XmlKeyConstraintPolicy.StrictClassical);
        ecPolicy.EvaluateSigner(p256Ctx).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_CURVE_MISMATCH");

        var p384Ctx = new XmlSignerEvaluationContext(
            p384Cert,
            XmlSecurityAlgorithmUris.EcdsaSha384,
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlKeyConstraintPolicy.StrictClassical);
        ecPolicy.EvaluateSigner(p384Ctx).IsTrusted.ShouldBeTrue();
    }

    [Test]
    public void LeafCache_EvictsUnverifiedEntriesFirst_WithoutGrowingOrderListUnboundedly()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        using RSA rootKey = RSA.Create(2048);
        var rootReq = new CertificateRequest("CN=Churn Root CA", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        rootReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using X509Certificate2 root = rootReq.CreateSelfSigned(now.AddDays(-10), now.AddDays(90));

        X509Certificate2 IssueLeaf(byte serial, X509KeyUsageFlags ku)
        {
            using RSA k = RSA.Create(2048);
            var req = new CertificateRequest($"CN=leaf-{serial}.invalid", k, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(ku, true));
            return req.Create(root, now.AddDays(-1), now.AddDays(30), CreateSerial(serial));
        }

        using X509Certificate2 verifiedLeaf = IssueLeaf(1, X509KeyUsageFlags.DigitalSignature);
        using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
        {
            TrustedRootCertificates = [root],
            RevocationMode = X509RevocationMode.NoCheck,
            MaxCachedLeafCertificates = 2,
            TimeProvider = clock,
        });

        IReadOnlyList<X509Certificate2> cand = policy.ResolveCandidateCertificates(new XmlSignerHint(verifiedLeaf.RawData));
        cand.ShouldHaveSingleItem();
        policy.EvaluateSigner(cand[0], XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted.ShouldBeTrue();

        for (byte s = 2; s <= 7; s++)
        {
            using X509Certificate2 unverifiedLeaf = IssueLeaf(s, X509KeyUsageFlags.KeyEncipherment);
            policy.ResolveCandidateCertificates(new XmlSignerHint(unverifiedLeaf.RawData)).ShouldHaveSingleItem();
        }

        // Verified leaf must remain intact after unverified churn, with total empty-hint count == 1.
        IReadOnlyList<X509Certificate2> verifiedAfterChurn = policy.ResolveCandidateCertificates(XmlSignerHint.Empty);
        verifiedAfterChurn.ShouldHaveSingleItem();
        verifiedAfterChurn[0].GetCertHashString(HashAlgorithmName.SHA256)
            .ShouldBe(verifiedLeaf.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Test]
    public void PreParsedOfflineCrl_ReEvaluatesFreshnessPerCall_And_ChecksRevokedSerialsAndEkus()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var mutableClock = new MutableTimeProvider(now);
        (X509Certificate2 root, X509Certificate2 intermediate, X509Certificate2 leaf) = CreateThreeTierRsaChain(now);
        (X509Certificate2 otherRoot, X509Certificate2 otherInt, X509Certificate2 otherLeaf) = CreateThreeTierRsaChain(now);
        using (root)
        using (intermediate)
        using (leaf)
        using (otherRoot)
        using (otherInt)
        using (otherLeaf)
        {
            byte[] rootCrl = CreateSignedCrl(root, now.AddHours(-1), now.AddHours(2));
            byte[] intCrl = CreateSignedCrl(intermediate, now.AddHours(-1), now.AddHours(2));
            byte[] unrelatedCrl = CreateSignedCrl(otherInt, now.AddHours(-1), now.AddHours(2));

            using var policy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                KnownSignerCertificates = [leaf],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [unrelatedCrl, rootCrl, intCrl],
                RequiredExtendedKeyUsageOids = [DocumentSigningEku],
                TimeProvider = mutableClock,
                ClockSkew = TimeSpan.Zero,
            });

            // 1. Fresh CRL -> Trusted (caches issuer CRL signature & known signer key info).
            policy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted.ShouldBeTrue();
            policy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted.ShouldBeTrue();

            // 2. Advancing clock past CRL nextUpdate on the SAME policy instance must fail closed as stale.
            mutableClock.UtcNow = now.AddHours(3);
            policy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                .DiagnosticCode.ShouldBe("CXML_TRUST_REVOCATION_STALE");

            // 3. Rewinding clock before CRL thisUpdate (while cert is still valid) must fail closed as stale.
            mutableClock.UtcNow = now.AddHours(-2);
            policy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                .DiagnosticCode.ShouldBe("CXML_TRUST_REVOCATION_STALE");

            // 4. Returning clock to valid window succeeds again.
            mutableClock.UtcNow = now.AddMinutes(30);
            policy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048).IsTrusted.ShouldBeTrue();

            // 5. > 4 required EKUs fallback path still rejects missing OIDs.
            using var manyEkuPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.NoCheck,
                RequiredExtendedKeyUsageOids = [DocumentSigningEku, ServerAuthEku, "1.3.6.1.5.5.7.3.2", "1.3.6.1.5.5.7.3.4", "1.3.6.1.5.5.7.3.8"],
                TimeProvider = mutableClock,
            });
            manyEkuPolicy.EvaluateSigner(leaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                .DiagnosticCode.ShouldBe("CXML_TRUST_EKU_MISMATCH");
        }
    }

    [Test]
    public void Thumbprint256_Equality_HashCode_And_DictionaryLookup_AreConsistent()
    {
        byte[] a = Encoding.UTF8.GetBytes("cert-der-alpha");
        byte[] b = Encoding.UTF8.GetBytes("cert-der-beta");

        Thumbprint256 t1 = Thumbprint256.Compute(a);
        Thumbprint256 t2 = Thumbprint256.Compute(a);
        Thumbprint256 t3 = Thumbprint256.Compute(b);

        t1.Equals(t2).ShouldBeTrue();
        (t1 == t2).ShouldBeTrue();
        (t1 != t2).ShouldBeFalse();
        t1.Equals((object)t2).ShouldBeTrue();
        t1.GetHashCode().ShouldBe(t2.GetHashCode());

        t1.Equals(t3).ShouldBeFalse();
        (t1 == t3).ShouldBeFalse();
        (t1 != t3).ShouldBeTrue();
        t1.Equals((object)t3).ShouldBeFalse();
        t1.Equals("not-a-thumbprint").ShouldBeFalse();

        var dict = new Dictionary<Thumbprint256, string> { [t1] = "alpha" };
        dict.TryGetValue(t2, out string? found).ShouldBeTrue();
        found.ShouldBe("alpha");
        dict.ContainsKey(t3).ShouldBeFalse();
    }

    [Test]
    public void CachedLeafExtensionPolicy_EnforcesRequiredKeyUsage_Eku_Names_And_ReChecksTimeAndCrlPerCall()
    {
        DateTimeOffset now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var mutableClock = new MutableTimeProvider(now);
        (X509Certificate2 root, X509Certificate2 intermediate, X509Certificate2 dualKuLeaf) = CreateThreeTierRsaChain(
            now,
            leafNotBefore: now.AddHours(-2),
            leafNotAfter: now.AddHours(6),
            leafKeyUsage: X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            ekuOid: DocumentSigningEku,
            sanDns: AllowedDns,
            sanUri: AllowedUri);
        using (root)
        using (intermediate)
        using (dualKuLeaf)
        {
            byte[] rootCrl = CreateSignedCrl(root, now.AddHours(-1), now.AddHours(2));
            byte[] intCrl = CreateSignedCrl(intermediate, now.AddHours(-1), now.AddHours(2));

            // 1. KnownSignerCertificates snapshot uses initialized policy fields (KeyUsage, EKU, Subject, DNS, URI).
            using (var knownPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                KnownSignerCertificates = [dualKuLeaf],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                RequiredExtendedKeyUsageOids = [DocumentSigningEku],
                RequireDigitalSignatureKeyUsage = true,
                AllowedSubjectNames = [dualKuLeaf.Subject],
                AllowedDnsNames = [AllowedDns],
                AllowedUriNames = [AllowedUri],
                TimeProvider = mutableClock,
            }))
            {
                XmlSignerEvaluationContext MakeCtx(X509Certificate2 cert, X509KeyUsageFlags ku) =>
                    new(cert, XmlSecurityAlgorithmUris.RsaSha256, XmlSignatureAlgorithm.RsaSha256, XmlKeyConstraintPolicy.Default)
                    {
                        RequiredKeyUsage = ku,
                    };

                knownPolicy.EvaluateSigner(MakeCtx(dualKuLeaf, X509KeyUsageFlags.DigitalSignature)).IsTrusted.ShouldBeTrue();
                knownPolicy.EvaluateSigner(MakeCtx(dualKuLeaf, X509KeyUsageFlags.KeyEncipherment)).IsTrusted.ShouldBeTrue();
                knownPolicy.EvaluateSigner(MakeCtx(dualKuLeaf, X509KeyUsageFlags.CrlSign))
                    .DiagnosticCode.ShouldBe("CXML_TRUST_KEY_USAGE_INVALID");
                ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
                    _ = MakeCtx(dualKuLeaf, X509KeyUsageFlags.None));

                // Time validity & CRL freshness are STILL re-evaluated per call.
                mutableClock.UtcNow = now.AddHours(3); // CRL expired, cert still valid
                knownPolicy.EvaluateSigner(MakeCtx(dualKuLeaf, X509KeyUsageFlags.DigitalSignature))
                    .DiagnosticCode.ShouldBe("CXML_TRUST_REVOCATION_STALE");

                mutableClock.UtcNow = now.AddHours(7); // Cert expired
                knownPolicy.EvaluateSigner(MakeCtx(dualKuLeaf, X509KeyUsageFlags.DigitalSignature))
                    .DiagnosticCode.ShouldBe("CXML_TRUST_CERT_EXPIRED");
            }

            // 2. Constructor initialization ordering: EKU/Subject/SAN mismatches on KnownSignerCertificates fail closed.
            mutableClock.UtcNow = now;
            using (var ekuMismatch = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                KnownSignerCertificates = [dualKuLeaf],
                RevocationMode = X509RevocationMode.NoCheck,
                RequiredExtendedKeyUsageOids = [ServerAuthEku],
                TimeProvider = mutableClock,
            }))
            {
                ekuMismatch.EvaluateSigner(dualKuLeaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_EKU_MISMATCH");
            }

            using (var dnsMismatch = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                KnownSignerCertificates = [dualKuLeaf],
                RevocationMode = X509RevocationMode.NoCheck,
                AllowedDnsNames = ["other.example.invalid"],
                TimeProvider = mutableClock,
            }))
            {
                dnsMismatch.EvaluateSigner(dualKuLeaf, XmlSignatureAlgorithm.RsaSha256, 2048)
                    .DiagnosticCode.ShouldBe("CXML_TRUST_SUBJECT_MISMATCH");
            }

            // 3. Cached untrusted-hint leaf enforces distinct RequiredKeyUsage flags across calls.
            using (var hintPolicy = new X509ChainTrustPolicy(new X509ChainTrustPolicyOptions
            {
                TrustedRootCertificates = [root],
                IntermediateCertificates = [intermediate],
                RevocationMode = X509RevocationMode.Offline,
                OfflineCrls = [rootCrl, intCrl],
                RequireDigitalSignatureKeyUsage = true,
                TimeProvider = mutableClock,
            }))
            {
                IReadOnlyList<X509Certificate2> cands = hintPolicy.ResolveCandidateCertificates(new XmlSignerHint(dualKuLeaf.RawData));
                cands.ShouldHaveSingleItem();

                var dsCtx = new XmlSignerEvaluationContext(cands[0], XmlSecurityAlgorithmUris.RsaSha256, XmlSignatureAlgorithm.RsaSha256, XmlKeyConstraintPolicy.Default)
                {
                    RequiredKeyUsage = X509KeyUsageFlags.DigitalSignature,
                };
                var keCtx = new XmlSignerEvaluationContext(cands[0], XmlSecurityAlgorithmUris.RsaSha256, XmlSignatureAlgorithm.RsaSha256, XmlKeyConstraintPolicy.Default)
                {
                    RequiredKeyUsage = X509KeyUsageFlags.KeyEncipherment,
                };
                var crlCtx = new XmlSignerEvaluationContext(cands[0], XmlSecurityAlgorithmUris.RsaSha256, XmlSignatureAlgorithm.RsaSha256, XmlKeyConstraintPolicy.Default)
                {
                    RequiredKeyUsage = X509KeyUsageFlags.CrlSign,
                };

                hintPolicy.EvaluateSigner(dsCtx).IsTrusted.ShouldBeTrue();
                hintPolicy.EvaluateSigner(keCtx).IsTrusted.ShouldBeTrue();
                hintPolicy.EvaluateSigner(crlCtx).DiagnosticCode.ShouldBe("CXML_TRUST_KEY_USAGE_INVALID");
            }
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
