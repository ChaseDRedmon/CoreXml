using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Tokens.Saml2;

namespace SystemTextXml.Cryptography.Benchmarks;

internal sealed record StageMetric(
    string Suite,
    string Workload,
    string Stage,
    string EncodingName,
    int WireBytes,
    int Iterations,
    double MeanUs,
    double P50Us,
    double P95Us,
    double P99Us,
    long AllocBytesPerOp,
    double Gen0Per1k,
    double Gen1Per1k,
    double Gen2Per1k,
    double PeakManagedMiB,
    double PeakRssMiB,
    string InputSha256);

internal static class StageBenchmarks
{
    private const string SoapNs = "http://www.w3.org/2003/05/soap-envelope";
    private const string XuaIssuer = "https://issuer.example.invalid/xua";
    private const string XuaAudience = "https://service.example.invalid/xua";
    private static readonly DateTime XuaClock = new(2026, 4, 1, 12, 5, 0, DateTimeKind.Utc);

    internal static List<StageMetric> RunAll(string xuaFixtureDir)
    {
        var results = new List<StageMetric>(72);
        using var rsa2048 = RSA.Create(2048);
        using var rsa3072 = RSA.Create(3072);
        using var ecdsaP256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 cert2048 = CreateSelfSignedRsa(rsa2048, "CN=bench-rsa2048.example.invalid", now);

        string cert2048Pem = cert2048.ExportCertificatePem();
        string rsa2048PubPem = rsa2048.ExportSubjectPublicKeyInfoPem();
        string rsa3072PubPem = rsa3072.ExportSubjectPublicKeyInfoPem();
        string ecPubPem = ecdsaP256.ExportSubjectPublicKeyInfoPem();

        string cert2048PemHash = Sha256Hex(Encoding.UTF8.GetBytes(cert2048Pem));
        string rsa2048PemHash = Sha256Hex(Encoding.UTF8.GetBytes(rsa2048PubPem));
        string rsa3072PemHash = Sha256Hex(Encoding.UTF8.GetBytes(rsa3072PubPem));
        string ecPemHash = Sha256Hex(Encoding.UTF8.GetBytes(ecPubPem));

        // 1. Cold key import vs. warm cached asymmetric operations.
        byte[] sampleSignedInfo = Encoding.UTF8.GetBytes(new string('A', 600));
        string siHash = Sha256Hex(sampleSignedInfo);
        byte[] sig2048 = rsa2048.SignData(sampleSignedInfo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] sig3072 = rsa3072.SignData(sampleSignedInfo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] sigEc = ecdsaP256.SignData(sampleSignedInfo, HashAlgorithmName.SHA256);
        byte[] cek32 = RandomNumberGenerator.GetBytes(32);
        string cekHash = Sha256Hex(cek32);
        byte[] wrappedCek2048 = rsa2048.Encrypt(cek32, RSAEncryptionPadding.OaepSHA256);
        string wrappedCekHash = Sha256Hex(wrappedCek2048);
        byte[] unwrapBuf = new byte[32];

        results.Add(Measure("crypto-key", "rsa-2048", "cold-cert-import-pem", "pem", cert2048Pem.Length, 5, 40, cert2048PemHash, () =>
        {
            using var c = X509Certificate2.CreateFromPem(cert2048Pem);
            _ = c.RawDataMemory.Length;
        }));
        results.Add(Measure("crypto-key", "rsa-2048", "cold-rsa-spki-import", "pem", rsa2048PubPem.Length, 5, 40, rsa2048PemHash, () =>
        {
            using var r = RSA.Create();
            r.ImportFromPem(rsa2048PubPem);
        }));
        results.Add(Measure("crypto-key", "rsa-2048", "warm-sign-pkcs1-sha256", "bin", sampleSignedInfo.Length, 10, 60, siHash, () =>
        {
            _ = rsa2048.SignData(sampleSignedInfo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }));
        results.Add(Measure("crypto-key", "rsa-2048", "warm-verify-pkcs1-sha256", "bin", sampleSignedInfo.Length, 10, 200, siHash, () =>
        {
            if (!rsa2048.VerifyData(sampleSignedInfo, sig2048, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidOperationException("RSA-2048 verify failed.");
        }));
        results.Add(Measure("crypto-key", "rsa-2048", "warm-oaep-sha256-encrypt", "bin", cek32.Length, 10, 100, cekHash, () =>
        {
            _ = rsa2048.Encrypt(cek32, RSAEncryptionPadding.OaepSHA256);
        }));
        results.Add(Measure("crypto-key", "rsa-2048", "warm-oaep-sha256-decrypt", "bin", wrappedCek2048.Length, 10, 60, wrappedCekHash, () =>
        {
            if (!rsa2048.TryDecrypt(wrappedCek2048, unwrapBuf, RSAEncryptionPadding.OaepSHA256, out int written) || written != 32)
                throw new InvalidOperationException("RSA-OAEP decrypt failed.");
        }));

        results.Add(Measure("crypto-key", "rsa-3072", "cold-rsa-spki-import", "pem", rsa3072PubPem.Length, 5, 40, rsa3072PemHash, () =>
        {
            using var r = RSA.Create();
            r.ImportFromPem(rsa3072PubPem);
        }));
        results.Add(Measure("crypto-key", "rsa-3072", "warm-sign-pkcs1-sha256", "bin", sampleSignedInfo.Length, 5, 30, siHash, () =>
        {
            _ = rsa3072.SignData(sampleSignedInfo, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }));
        results.Add(Measure("crypto-key", "rsa-3072", "warm-verify-pkcs1-sha256", "bin", sampleSignedInfo.Length, 10, 150, siHash, () =>
        {
            if (!rsa3072.VerifyData(sampleSignedInfo, sig3072, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidOperationException("RSA-3072 verify failed.");
        }));

        results.Add(Measure("crypto-key", "ecdsa-p256", "cold-ecdsa-spki-import", "pem", ecPubPem.Length, 5, 40, ecPemHash, () =>
        {
            using var e = ECDsa.Create();
            e.ImportFromPem(ecPubPem);
        }));
        results.Add(Measure("crypto-key", "ecdsa-p256", "warm-sign-sha256", "bin", sampleSignedInfo.Length, 10, 100, siHash, () =>
        {
            _ = ecdsaP256.SignData(sampleSignedInfo, HashAlgorithmName.SHA256);
        }));
        results.Add(Measure("crypto-key", "ecdsa-p256", "warm-verify-sha256", "bin", sampleSignedInfo.Length, 10, 100, siHash, () =>
        {
            if (!ecdsaP256.VerifyData(sampleSignedInfo, sigEc, HashAlgorithmName.SHA256))
                throw new InvalidOperationException("ECDSA verify failed.");
        }));

        // 2. Signed XUA SAML 2.0 assertion double-verify breakdown (tools/XuaVerification/fixtures/intact.xml).
        MeasureXuaBreakdown(xuaFixtureDir, results);
        CompactHeap();

        // 3. Construct & measure synthetic signed workloads lazily in ascending size order so large fixtures
        //    never contaminate peak managed memory or RSS of smaller workloads.
        {
            string iti55Body = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
            MeasureSignedWorkload("soap-body-iti55", CreateSignedSoapBody(iti55Body, rsa2048, cert2048), unsignedXml: null, rsa2048, cert2048, cek32, includeUtf16: true, isSoapBody: true, iters: 40, results);
        }
        CompactHeap();

        {
            string unsignedXml = BuildClinicalXml(4 * 1024);
            MeasureSignedWorkload("clinical-4k", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: true, isSoapBody: false, iters: 40, results);
        }
        CompactHeap();

        {
            string unsignedXml = BuildNamespaceWideXml(namespaceCount: 64, attrCount: 48);
            MeasureSignedWorkload("ns-wide-64ns-48attr", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 40, results);
        }
        CompactHeap();

        {
            string unsignedXml = BuildClinicalXml(64 * 1024);
            MeasureSignedWorkload("clinical-64k", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 25, results);
        }
        CompactHeap();

        {
            string unsignedXml = BuildClinicalXml(1 * 1024 * 1024);
            MeasureSignedWorkload("clinical-1mb", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 10, results);
        }
        CompactHeap();

        {
            MeasureSignedWorkload("clinical-16mb", CreateSignedDocument(BuildClinicalXml(16 * 1024 * 1024), rsa2048, cert2048), unsignedXml: null, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 3, results);
        }
        CompactHeap();

        return results;
    }

    private static void MeasureXuaBreakdown(string fixtureDir, List<StageMetric> results)
    {
        string assertionXml = File.ReadAllText(Path.Combine(fixtureDir, "intact.xml"), new UTF8Encoding(false, true));
        using var trustedCert = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(fixtureDir, "trusted.pem")));
        string body = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        string envelopeXml = $"""
            <env:Envelope xmlns:env="{SoapNs}" xmlns:a="http://www.w3.org/2005/08/addressing">
              <env:Header>
                <a:Action env:mustUnderstand="1">urn:example:xua:read</a:Action>
                <a:To env:mustUnderstand="1">http://127.0.0.1/generated</a:To>
                <a:MessageID>urn:uuid:00000000-0000-0000-0000-000000000001</a:MessageID>
                <w:Security xmlns:w="{CarequalityNamespaces.Wsse}" env:mustUnderstand="1">{assertionXml}</w:Security>
              </env:Header>
              <env:Body>{body}</env:Body>
            </env:Envelope>
            """;

        byte[] utf8 = Encoding.UTF8.GetBytes(envelopeXml);
        byte[] utf16 = Encoding.Unicode.GetBytes(envelopeXml);
        string utf8Hash = Sha256Hex(utf8);
        string utf16Hash = Sha256Hex(utf16);

        var xuaSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", CarequalityNamespaces.Saml2),
            XmlIdAttributeRule.SamlId,
            [
                new XmlExpandedName("Envelope", SoapNs),
                new XmlExpandedName("Header", SoapNs),
                new XmlExpandedName("Security", CarequalityNamespaces.Wsse),
            ]);

        var handler = new Saml2SecurityTokenHandler { MaximumTokenSizeInBytes = 256 * 1024 };
        var tokenPolicy = BuildXuaTokenPolicy(trustedCert);

        results.Add(Measure("xua-stages", "xua-saml-envelope", "stx-utf8-preflight", "utf-8", utf8.Length, 10, 100, utf8Hash, () =>
        {
            var r = XmlSecurityPreflight.Analyze(utf8, xuaSelector, XmlSignatureProfile.Saml2EnvelopedRsaSha256V1);
            if (r.TargetId != "_example_intact") throw new InvalidOperationException("Unexpected target ID.");
        }));

        results.Add(Measure("xua-stages", "xua-saml-envelope", "xmldoc-load", "utf-8", utf8.Length, 10, 60, utf8Hash, () =>
        {
            _ = LoadXmlDoc(utf8);
        }));
        results.Add(Measure("xua-stages", "xua-saml-envelope", "xmldoc-load", "utf-16", utf16.Length, 10, 60, utf16Hash, () =>
        {
            _ = LoadXmlDoc(utf16);
        }));

        XmlDocument parsed = LoadXmlDoc(utf8);
        XmlElement assertionElem = (XmlElement)parsed.GetElementsByTagName("Assertion", CarequalityNamespaces.Saml2)[0]!;
        XmlElement signatureElem = (XmlElement)parsed.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!;

        results.Add(Measure("xua-stages", "xua-saml-envelope", "signedxml-check-only", "utf-8", utf8.Length, 10, 60, utf8Hash, () =>
        {
            var sx = new SignedXml(parsed) { Resolver = XmlResolver.ThrowingResolver };
            sx.LoadXml(signatureElem);
            if (!sx.CheckSignature(trustedCert, verifySignatureOnly: true))
                throw new InvalidOperationException("SignedXml failed.");
        }));

        results.Add(Measure("xua-stages", "xua-saml-envelope", "identitymodel-saml2-validate-only", "utf-8", utf8.Length, 10, 60, utf8Hash, () =>
        {
            using var nr = new XmlNodeReader(assertionElem);
            nr.MoveToContent();
            var principal = handler.ValidateToken(nr, tokenPolicy, out _);
            if (principal.Identity?.IsAuthenticated != true)
                throw new InvalidOperationException("SAML2 validation failed.");
        }));

        results.Add(Measure("xua-stages", "xua-saml-envelope", "full-reference-double-verify", "utf-8", utf8.Length, 10, 50, utf8Hash, () =>
        {
            XmlDocument doc = LoadXmlDoc(utf8);
            XmlElement a = (XmlElement)doc.GetElementsByTagName("Assertion", CarequalityNamespaces.Saml2)[0]!;
            XmlElement s = (XmlElement)doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!;
            var sx = new SignedXml(doc) { Resolver = XmlResolver.ThrowingResolver };
            sx.LoadXml(s);
            if (!sx.CheckSignature(trustedCert, verifySignatureOnly: true))
                throw new InvalidOperationException("SignedXml failed.");
            using var nr = new XmlNodeReader(a);
            nr.MoveToContent();
            _ = handler.ValidateToken(nr, tokenPolicy, out _);
        }));

        var xuaTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: false);
        var xuaVerifyOptions = new XmlVerificationOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 };
        results.Add(Measure("xua-stages", "xua-saml-envelope", "stx-enveloped-verify", "utf-8", utf8.Length, 10, 60, utf8Hash, () =>
        {
            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(utf8, xuaSelector, xuaTrustPolicy, xuaVerifyOptions);
            if (verified.TargetId != "_example_intact") throw new InvalidOperationException("Unexpected target ID.");
        }));

        results.Add(Measure("xua-stages", "xua-saml-envelope", "xmldoc-plus-saml2-single-verify", "utf-8", utf8.Length, 10, 50, utf8Hash, () =>
        {
            XmlDocument doc = LoadXmlDoc(utf8);
            XmlElement a = (XmlElement)doc.GetElementsByTagName("Assertion", CarequalityNamespaces.Saml2)[0]!;
            using var nr = new XmlNodeReader(a);
            nr.MoveToContent();
            _ = handler.ValidateToken(nr, tokenPolicy, out _);
        }));
    }

    private static void MeasureSignedWorkload(
        string name,
        string signedXml,
        string? unsignedXml,
        RSA signingRsa,
        X509Certificate2 cert,
        byte[] cek32,
        bool includeUtf16,
        bool isSoapBody,
        int iters,
        List<StageMetric> results)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(signedXml);
        string utf8Hash = Sha256Hex(utf8);
        var limits = new XmlSecurityLimits
        {
            MaxInputBytes = Math.Max(utf8.Length + 4096, 1 * 1024 * 1024),
            MaxDecodedCharacters = Math.Max(utf8.Length + 4096, 1 * 1024 * 1024),
            MaxExpandedCanonicalBytes = Math.Max((utf8.Length * 2) + 65536, 2 * 1024 * 1024),
            MaxAggregateWorkUnits = Math.Max(utf8.Length * 2L, 500_000),
            MaxNamespaceBindings = 128,
            MaxAttributesPerElement = 128,
        };
        XmlTargetSelector selector = isSoapBody
            ? XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Body", SoapNs),
                XmlIdAttributeRule.WsuId,
                [new XmlExpandedName("Envelope", SoapNs)])
            : XmlTargetSelector.WholeDocument;
        XmlSignatureProfile profile = isSoapBody
            ? new XmlSignatureProfile(
                "bench-soap-body/v1",
                [XmlSignatureAlgorithm.RsaSha256],
                [XmlDigestAlgorithm.Sha256],
                [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
                [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
                XmlIdAttributeRule.WsuId)
            : XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;

        int warmup = Math.Min(6, Math.Max(2, iters / 2));

        // 1. STX UTF-8 preflight (contiguous & 4 KiB segmented stream).
        results.Add(Measure("workload", name, "stx-utf8-preflight", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
        {
            _ = XmlSecurityPreflight.Analyze(utf8, selector, profile, limits: limits);
        }));
        results.Add(Measure("workload", name, "stx-utf8-preflight-segmented-4k", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
        {
            using var seg = new SegmentedMemoryStream(utf8, 4096);
            _ = XmlSecurityPreflight.AnalyzeAsync(seg, selector, profile, limits: limits).AsTask().GetAwaiter().GetResult();
        }));

        // 2. Platform XmlDocument.Load (contiguous & 4 KiB segmented).
        results.Add(Measure("workload", name, "xmldoc-load", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
        {
            _ = LoadXmlDoc(utf8);
        }));
        results.Add(Measure("workload", name, "xmldoc-load-segmented-4k", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
        {
            using var seg = new SegmentedMemoryStream(utf8, 4096);
            _ = LoadXmlDoc(seg);
        }));

        // 3. Platform Exc-C14N + SHA-256 digest over a locally scoped XmlDocument so it is released before stage 4.
        {
            XmlDocument loaded = LoadXmlDoc(utf8);
            results.Add(Measure("workload", name, "platform-exc-c14n-sha256", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
            {
                var transform = new XmlDsigExcC14NTransform(includeComments: false);
                transform.LoadInput(loaded);
                using var canon = (Stream)transform.GetOutput(typeof(Stream));
                Span<byte> digest = stackalloc byte[32];
                SHA256.HashData(canon, digest);
            }));
        }
        CompactHeap();

        // 3b. STX #684 streaming UTF-8 Exc-C14N -> IncrementalHash (contiguous & 4 KiB segmented, zero complete-doc buffer).
        {
            var c14nOpts = new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                Limits = limits,
                TargetSelector = isSoapBody ? selector : XmlTargetSelector.WholeDocument,
                ExcludeEnvelopedSignature = !isSoapBody,
            };
            results.Add(Measure("workload", name, "stx-exc-c14n-sha256", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
            {
                Span<byte> digest = stackalloc byte[32];
                _ = Utf8Canonicalizer.ComputeDigest(utf8, XmlDigestAlgorithm.Sha256, digest, c14nOpts);
            }));

            ReadOnlySequence<byte> segmentedSeq = BuildSegmentedSequence(utf8, 4096);
            results.Add(Measure("workload", name, "stx-exc-c14n-sha256-segmented-4k", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
            {
                Span<byte> digest = stackalloc byte[32];
                _ = Utf8Canonicalizer.ComputeDigest(segmentedSeq, XmlDigestAlgorithm.Sha256, digest, c14nOpts);
            }));
        }
        CompactHeap();

        // 4. Full platform SignedXml verification (XmlDocument.Load + SignedXml.CheckSignature).
        results.Add(Measure("workload", name, "platform-xmldoc-plus-signedxml-verify", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
        {
            XmlDocument doc = LoadXmlDoc(utf8);
            XmlElement sig = (XmlElement)doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!;
            SignedXml sx = isSoapBody ? new WsuIdSignedXml(doc) : new SignedXml(doc);
            sx.Resolver = XmlResolver.ThrowingResolver;
            sx.LoadXml(sig);
            if (!sx.CheckSignature(cert, verifySignatureOnly: true))
                throw new InvalidOperationException($"SignedXml verify failed for {name}.");
        }));

        // 4b. STX #684 native streaming UTF-8 Enveloped XMLDSig Verify & Sign (zero SignedXml).
        if (!isSoapBody)
        {
            var stxTrust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
            var stxVerifyOptions = new XmlVerificationOptions { Profile = profile, Limits = limits };
            results.Add(Measure("workload", name, "stx-enveloped-verify", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
            {
                using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(utf8, selector, stxTrust, stxVerifyOptions);
                if (verified.VerifiedUtf8Length <= 0)
                    throw new InvalidOperationException($"Empty verified selection for {name}.");
            }));

            if (unsignedXml is not null)
            {
                byte[] unsignedUtf8 = Encoding.UTF8.GetBytes(unsignedXml);
                string unsignedHash = Sha256Hex(unsignedUtf8);
                var creds = XmlSigningCredentials.FromRsa(signingRsa, cert);
                var stxSignOptions = new XmlSigningOptions { Profile = profile, Limits = limits };
                results.Add(Measure("workload", name, "stx-enveloped-sign", "utf-8", unsignedUtf8.Length, warmup, iters, unsignedHash, () =>
                {
                    byte[] output = XmlEnvelopedSignature.Sign(unsignedUtf8, selector, creds, stxSignOptions);
                    if (output.Length <= unsignedUtf8.Length)
                        throw new InvalidOperationException($"Signed output unexpectedly short for {name}.");
                }));
            }
        }

        // 5. UTF-16 equivalent input comparison where requested.
        if (includeUtf16)
        {
            byte[] utf16 = Encoding.Unicode.GetBytes(signedXml);
            string utf16Hash = Sha256Hex(utf16);
            results.Add(Measure("workload", name, "platform-xmldoc-plus-signedxml-verify", "utf-16", utf16.Length, warmup, iters, utf16Hash, () =>
            {
                XmlDocument doc = LoadXmlDoc(utf16);
                XmlElement sig = (XmlElement)doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!;
                SignedXml sx = isSoapBody ? new WsuIdSignedXml(doc) : new SignedXml(doc);
                sx.Resolver = XmlResolver.ThrowingResolver;
                sx.LoadXml(sig);
                if (!sx.CheckSignature(cert, verifySignatureOnly: true))
                    throw new InvalidOperationException($"UTF-16 SignedXml verify failed for {name}.");
            }));
        }

        CompactHeap();

        // 6. Authenticated AES-256-GCM encrypt & decrypt (XML Encryption 1.1: 12-byte IV || ciphertext || 16-byte tag).
        byte[] encNonce = RandomNumberGenerator.GetBytes(12);
        byte[] encCipher = new byte[utf8.Length];
        byte[] encTag = new byte[16];

        byte[] decNonce = RandomNumberGenerator.GetBytes(12);
        byte[] decCipher = new byte[utf8.Length];
        byte[] decTag = new byte[16];
        byte[] plainOut = new byte[utf8.Length];
        using (var gcm = new AesGcm(cek32, tagSizeInBytes: 16))
        {
            gcm.Encrypt(decNonce, utf8, decCipher, decTag);
            gcm.Decrypt(decNonce, decCipher, decTag, plainOut);
            if (!plainOut.AsSpan().SequenceEqual(utf8))
                throw new InvalidOperationException("AES-GCM round-trip mismatch.");
        }

        results.Add(Measure("workload", name, "aes256-gcm-encrypt", "utf-8", utf8.Length + 28, warmup, iters, utf8Hash, () =>
        {
            using var gcm = new AesGcm(cek32, tagSizeInBytes: 16);
            gcm.Encrypt(encNonce, utf8, encCipher, encTag);
        }));
        results.Add(Measure("workload", name, "aes256-gcm-decrypt", "utf-8", utf8.Length + 28, warmup, iters, utf8Hash, () =>
        {
            using var gcm = new AesGcm(cek32, tagSizeInBytes: 16);
            gcm.Decrypt(decNonce, decCipher, decTag, plainOut);
        }));
    }

    internal static TokenValidationParameters BuildXuaTokenPolicy(X509Certificate2 trustedCert) => new()
    {
        IssuerSigningKey = new X509SecurityKey(trustedCert),
        TryAllIssuerSigningKeys = false,
        ValidateIssuerSigningKey = true,
        IssuerSigningKeyValidator = (signingKey, _, _) => signingKey is X509SecurityKey certificate &&
            certificate.Certificate.RawDataMemory.Span.SequenceEqual(trustedCert.RawDataMemory.Span) &&
            trustedCert.NotBefore.ToUniversalTime() <= XuaClock && XuaClock < trustedCert.NotAfter.ToUniversalTime(),
        RequireSignedTokens = true,
        ValidAlgorithms = [SignedXml.XmlDsigRSASHA256Url],
        ValidateIssuer = true,
        ValidIssuer = XuaIssuer,
        ValidateAudience = true,
        ValidAudience = XuaAudience,
        RequireAudience = true,
        IgnoreTrailingSlashWhenValidatingAudience = false,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.Zero,
        LifetimeValidator = (starts, ends, _, _) => starts <= XuaClock && XuaClock < ends,
        AuthenticationType = "SyntheticXua",
    };

    private static StageMetric Measure(
        string suite,
        string workload,
        string stage,
        string encodingName,
        int wireBytes,
        int warmup,
        int iterations,
        string inputSha256,
        Action action)
    {
        for (int i = 0; i < warmup; i++)
            action();

        CompactHeap();

        double[] samplesUs = new double[iterations];
        int g0Before = GC.CollectionCount(0);
        int g1Before = GC.CollectionCount(1);
        int g2Before = GC.CollectionCount(2);
        long totalAlloc = 0;
        long peakManaged = GC.GetTotalMemory(false);

        for (int i = 0; i < iterations; i++)
        {
            long a0 = GC.GetTotalAllocatedBytes(precise: true);
            long t0 = Stopwatch.GetTimestamp();
            action();
            long dt = Stopwatch.GetTimestamp() - t0;
            long a1 = GC.GetTotalAllocatedBytes(precise: true);

            totalAlloc += a1 - a0;
            samplesUs[i] = dt * 1_000_000.0 / Stopwatch.Frequency;

            long mem = GC.GetTotalMemory(false);
            if (mem > peakManaged) peakManaged = mem;
        }

        int g0 = GC.CollectionCount(0) - g0Before;
        int g1 = GC.CollectionCount(1) - g1Before;
        int g2 = GC.CollectionCount(2) - g2Before;
        // Sample WorkingSet outside allocation and GC measurement windows (reads /proc/self/status on Linux).
        long rss = Environment.WorkingSet;

        Array.Sort(samplesUs);
        double mean = samplesUs.Average();
        double p50 = Percentile(samplesUs, 0.50);
        double p95 = Percentile(samplesUs, 0.95);
        double p99 = Percentile(samplesUs, 0.99);

        return new StageMetric(
            suite,
            workload,
            stage,
            encodingName,
            wireBytes,
            iterations,
            mean,
            p50,
            p95,
            p99,
            totalAlloc / iterations,
            g0 * 1000.0 / iterations,
            g1 * 1000.0 / iterations,
            g2 * 1000.0 / iterations,
            peakManaged / (1024.0 * 1024.0),
            rss / (1024.0 * 1024.0),
            inputSha256);
    }

    internal static void CompactHeap()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    internal static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        double idx = (sorted.Length - 1) * p;
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        return lo == hi ? sorted[lo] : sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }

    internal static XmlDocument LoadXmlDoc(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        return LoadXmlDoc(ms);
    }

    internal static XmlDocument LoadXmlDoc(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.Load(reader);
        return doc;
    }

    private static string CreateSignedDocument(string unsignedXml, RSA rsa, X509Certificate2 cert)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(unsignedXml);
        var sx = new SignedXml(doc) { SigningKey = rsa };
        sx.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        sx.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        var reference = new Reference { Uri = string.Empty, DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        sx.AddReference(reference);
        var ki = new KeyInfo();
        ki.AddClause(new KeyInfoX509Data(cert));
        sx.KeyInfo = ki;
        sx.ComputeSignature();
        doc.DocumentElement!.AppendChild(doc.ImportNode(sx.GetXml(), deep: true));
        return doc.OuterXml;
    }

    private static string CreateSignedSoapBody(string bodyContentXml, RSA rsa, X509Certificate2 cert)
    {
        const string wsu = CarequalityNamespaces.Wsu;
        string unsignedEnvelope = $"""
            <env:Envelope xmlns:env="{SoapNs}" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:w="{CarequalityNamespaces.Wsse}" xmlns:u="{wsu}">
              <env:Header>
                <a:Action env:mustUnderstand="1">urn:example:iti55</a:Action>
                <a:MessageID>urn:uuid:11111111-1111-1111-1111-111111111111</a:MessageID>
                <w:Security env:mustUnderstand="1"/>
              </env:Header>
              <env:Body u:Id="_body_1">{bodyContentXml}</env:Body>
            </env:Envelope>
            """;
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(unsignedEnvelope);
        var sx = new WsuIdSignedXml(doc) { SigningKey = rsa };
        sx.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        sx.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        var reference = new Reference { Uri = "#_body_1", DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigExcC14NTransform());
        sx.AddReference(reference);
        var ki = new KeyInfo();
        ki.AddClause(new KeyInfoX509Data(cert));
        sx.KeyInfo = ki;
        sx.ComputeSignature();
        XmlElement sec = (XmlElement)doc.GetElementsByTagName("Security", CarequalityNamespaces.Wsse)[0]!;
        sec.AppendChild(doc.ImportNode(sx.GetXml(), deep: true));
        return doc.OuterXml;
    }

    private static string BuildNamespaceWideXml(int namespaceCount, int attrCount)
    {
        var sb = new StringBuilder(16 * 1024);
        sb.Append("<ClinicalEnvelope xmlns=\"urn:bench:root\"");
        for (int i = 0; i < namespaceCount; i++)
            sb.Append(CultureInfo.InvariantCulture, $" xmlns:n{i}=\"urn:bench:ns:{i}\"");
        sb.Append('>');
        for (int e = 0; e < 24; e++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<n{e % namespaceCount}:Record");
            for (int a = 0; a < attrCount; a++)
                sb.Append(CultureInfo.InvariantCulture, $" n{a % namespaceCount}:a{a}=\"val-{e}-{a}\"");
            sb.Append(CultureInfo.InvariantCulture, $">Observation &amp; note #{e}</n{e % namespaceCount}:Record>");
        }
        sb.Append("</ClinicalEnvelope>");
        return sb.ToString();
    }

    private static string BuildClinicalXml(int targetBytes)
    {
        var sb = new StringBuilder(targetBytes + 1024);
        sb.Append("<ClinicalDocument xmlns=\"urn:hl7-org:v3\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">");
        sb.Append("<id root=\"2.16.840.1.113883.19.5\" extension=\"SYNTH-DOC-001\"/><title>Synthetic Clinical Summary</title><component><structuredBody>");
        const string entry = "<section><code code=\"11450-4\" codeSystem=\"2.16.840.1.113883.6.1\"/><title>Problems</title><text>Synthetic patient observation &amp; narrative text with UTF-8 Café 日本語 and structured codes.</text></section>";
        while (sb.Length + entry.Length + 64 < targetBytes)
            sb.Append(entry);
        sb.Append("</structuredBody></component></ClinicalDocument>");
        return sb.ToString();
    }

    private static X509Certificate2 CreateSelfSignedRsa(RSA rsa, string subject, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    internal static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class WsuIdSignedXml(XmlDocument doc) : SignedXml(doc)
    {
        public override XmlElement? GetIdElement(XmlDocument? document, string idValue)
        {
            if (document is null || string.IsNullOrEmpty(idValue)) return null;
            try
            {
                XmlConvert.VerifyNCName(idValue);
            }
            catch (XmlException)
            {
                return null;
            }

            XmlElement? match = null;
            XmlNodeList all = document.GetElementsByTagName("*");
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i] is XmlElement elem &&
                    elem.HasAttribute("Id", CarequalityNamespaces.Wsu) &&
                    string.Equals(elem.GetAttribute("Id", CarequalityNamespaces.Wsu), idValue, StringComparison.Ordinal))
                {
                    if (match is not null) return null; // Reject duplicate wsu:Id (fail closed)
                    match = elem;
                }
            }
            return match ?? base.GetIdElement(document, idValue);
        }
    }

    private static ReadOnlySequence<byte> BuildSegmentedSequence(byte[] data, int chunkSize)
    {
        if (data.Length <= chunkSize)
            return new ReadOnlySequence<byte>(data);

        BenchSequenceSegment? first = null;
        BenchSequenceSegment? current = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            var seg = new BenchSequenceSegment(data.AsMemory(offset, len));
            if (first is null) first = seg;
            else current!.SetNext(seg);
            current = seg;
        }
        return new ReadOnlySequence<byte>(first!, 0, current!, current!.Memory.Length);
    }

    private sealed class BenchSequenceSegment : ReadOnlySequenceSegment<byte>
    {
        public BenchSequenceSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public void SetNext(BenchSequenceSegment next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
        }
    }

    private sealed class SegmentedMemoryStream(byte[] data, int maxChunkSize) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int rem = data.Length - _pos;
            if (rem <= 0) return 0;
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunkSize);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(Read(buffer.Span));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
