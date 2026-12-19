using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF.Security;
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

    internal static async Task<List<StageMetric>> RunAllAsync(string xuaFixtureDir)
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
            await MeasureSignedWorkloadAsync("soap-body-iti55", CreateSignedSoapBody(iti55Body, rsa2048, cert2048), unsignedXml: null, rsa2048, cert2048, cek32, includeUtf16: true, isSoapBody: true, iters: 40, results).ConfigureAwait(false);
        }
        CompactHeap();

        {
            string unsignedXml = BuildClinicalXml(4 * 1024);
            await MeasureSignedWorkloadAsync("clinical-4k", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: true, isSoapBody: false, iters: 40, results).ConfigureAwait(false);
        }
        CompactHeap();

        {
            string unsignedXml = BuildNamespaceWideXml(namespaceCount: 64, attrCount: 48);
            await MeasureSignedWorkloadAsync("ns-wide-64ns-48attr", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 40, results).ConfigureAwait(false);
        }
        CompactHeap();

        {
            string unsignedXml = BuildClinicalXml(64 * 1024);
            await MeasureSignedWorkloadAsync("clinical-64k", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 25, results).ConfigureAwait(false);
        }
        CompactHeap();

        // 4. Streaming, enveloping ds:Object, detached, and multi-reference layouts (#685).
        //    Measured BEFORE clinical-16mb so XmlDocument's 1.2 GiB native allocation does not contaminate RSS.
        await MeasureStreamingSmallWorkloadsAsync(cert2048, results).ConfigureAwait(false);
        CompactHeap();

        {
            string unsignedXml = BuildClinicalXml(1 * 1024 * 1024);
            await MeasureSignedWorkloadAsync("clinical-1mb", CreateSignedDocument(unsignedXml, rsa2048, cert2048), unsignedXml, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 10, results).ConfigureAwait(false);
        }
        CompactHeap();

        await MeasureStreamingLargeWorkloadsAsync(cert2048, results).ConfigureAwait(false);
        CompactHeap();

        // 5. XML Encryption 1.1 authenticated AES-256-GCM + RSA-OAEP-SHA256 workloads (#686).
        MeasureXmlEncryptionWorkloads(cert2048, rsa2048, results);
        CompactHeap();

        // 6. WS-Security 1.1.1 SOAP 1.2 + WS-Addressing 1.0 message protection workloads (#688).
        await MeasureWsSecuritySoapWorkloadsAsync(cert2048, rsa2048, results).ConfigureAwait(false);
        CompactHeap();

        // 7. Signed & encrypted SOAP attachment workloads: SwA & MTOM/XOP binary-optimized (#689).
        await MeasureSoapAttachmentWorkloadsAsync(cert2048, rsa2048, results).ConfigureAwait(false);
        CompactHeap();

        // 8. Modern algorithms (#955): ECDSA-SHA256/384/512, RSA-PSS, HMAC-SHA256 LAU, ECDH-ES+HKDF, InclusiveC14n10WithComments.
        MeasureModernAlgorithmWorkloads(cert2048, rsa2048, results);
        CompactHeap();

        {
            await MeasureSignedWorkloadAsync("clinical-16mb", CreateSignedDocument(BuildClinicalXml(16 * 1024 * 1024), rsa2048, cert2048), unsignedXml: null, rsa2048, cert2048, cek32, includeUtf16: false, isSoapBody: false, iters: 3, results).ConfigureAwait(false);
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
            if (!string.Equals(r.TargetId, "_example_intact", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected target ID.");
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
            if (!string.Equals(verified.TargetId, "_example_intact", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected target ID.");
        }));

        results.Add(Measure("xua-stages", "xua-saml-envelope", "xmldoc-plus-saml2-single-verify", "utf-8", utf8.Length, 10, 50, utf8Hash, () =>
        {
            XmlDocument doc = LoadXmlDoc(utf8);
            XmlElement a = (XmlElement)doc.GetElementsByTagName("Assertion", CarequalityNamespaces.Saml2)[0]!;
            using var nr = new XmlNodeReader(a);
            nr.MoveToContent();
            _ = handler.ValidateToken(nr, tokenPolicy, out _);
        }));

        var xuaClock = new BenchFixedTimeProvider(new DateTimeOffset(XuaClock, TimeSpan.Zero));
        var xuaSingleValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: true, timeProvider: xuaClock),
            ValidIssuers = [XuaIssuer],
            ValidAudiences = [XuaAudience],
            ReplayCache = new BenchNoOpReplayCache(),
            TimeProvider = xuaClock,
            VerificationMode = XuaVerificationMode.SingleVerify,
        });
        var xuaDualValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: true, timeProvider: xuaClock),
            ValidIssuers = [XuaIssuer],
            ValidAudiences = [XuaAudience],
            ReplayCache = new BenchNoOpReplayCache(),
            TimeProvider = xuaClock,
            VerificationMode = XuaVerificationMode.DualVerify,
        });

        results.Add(Measure("xua-stages", "xua-saml-envelope", "stx-xua-single-verify", "utf-8", utf8.Length, 35, 60, utf8Hash, () =>
        {
            AuthenticatedXuaContext ctx = xuaSingleValidator.Validate(utf8);
            if (!string.Equals(ctx.AssertionId, "_example_intact", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected assertion ID.");
        }));
        results.Add(Measure("xua-stages", "xua-saml-envelope", "stx-xua-dual-verify", "utf-8", utf8.Length, 35, 60, utf8Hash, () =>
        {
            AuthenticatedXuaContext ctx = xuaDualValidator.Validate(utf8);
            if (!string.Equals(ctx.AssertionId, "_example_intact", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected assertion ID.");
        }));
    }

    private sealed class BenchFixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class BenchNoOpReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) => XmlReplayCheckResult.Accepted;
    }

    private static async Task MeasureSignedWorkloadAsync(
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
        using (var seg = new SegmentedMemoryStream(utf8, 4096))
        {
            results.Add(await MeasureAsync(
                "workload", name, "stx-utf8-preflight-segmented-4k", "utf-8", utf8.Length, warmup, iters, utf8Hash,
                async () => { _ = await XmlSecurityPreflight.AnalyzeAsync(seg, selector, profile, limits: limits).ConfigureAwait(false); },
                beforeEach: seg.Reset).ConfigureAwait(false));
        }

        // 2. Platform XmlDocument.Load (contiguous & 4 KiB segmented).
        results.Add(Measure("workload", name, "xmldoc-load", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
        {
            _ = LoadXmlDoc(utf8);
        }));
        using (var seg = new SegmentedMemoryStream(utf8, 4096))
        {
            results.Add(Measure("workload", name, "xmldoc-load-segmented-4k", "utf-8", utf8.Length, warmup, iters, utf8Hash, () =>
            {
                _ = LoadXmlDoc(seg);
            }, beforeEach: seg.Reset));
        }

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
        using var gcm = new AesGcm(cek32, tagSizeInBytes: 16);
        gcm.Encrypt(decNonce, utf8, decCipher, decTag);
        gcm.Decrypt(decNonce, decCipher, decTag, plainOut);
        if (!plainOut.AsSpan().SequenceEqual(utf8))
            throw new InvalidOperationException("AES-GCM round-trip mismatch.");

        results.Add(Measure("workload", name, "aes256-gcm-encrypt", "utf-8", utf8.Length + 28, warmup, iters, utf8Hash, () =>
        {
            gcm.Encrypt(encNonce, utf8, encCipher, encTag);
        }));
        results.Add(Measure("workload", name, "aes256-gcm-decrypt", "utf-8", utf8.Length + 28, warmup, iters, utf8Hash, () =>
        {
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
        Action action,
        Action? beforeEach = null,
        Action? afterEach = null)
    {
        for (int i = 0; i < warmup; i++)
        {
            beforeEach?.Invoke();
            try
            {
                action();
            }
            finally
            {
                afterEach?.Invoke();
            }
        }

        CompactHeap();

        double[] samplesUs = new double[iterations];
        int g0Before = GC.CollectionCount(0);
        int g1Before = GC.CollectionCount(1);
        int g2Before = GC.CollectionCount(2);
        long totalAlloc = 0;
        long peakManaged = GC.GetTotalMemory(false);

        for (int i = 0; i < iterations; i++)
        {
            beforeEach?.Invoke();
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                action();
            }
            finally
            {
                long dt = Stopwatch.GetTimestamp() - t0;
                long a1 = GC.GetAllocatedBytesForCurrentThread();
                afterEach?.Invoke();

                totalAlloc += a1 - a0;
                samplesUs[i] = dt * 1_000_000.0 / Stopwatch.Frequency;
            }

            long mem = GC.GetTotalMemory(false);
            if (mem > peakManaged) peakManaged = mem;
        }

        return FinalizeMetric(suite, workload, stage, encodingName, wireBytes, iterations, inputSha256,
            samplesUs, g0Before, g1Before, g2Before, totalAlloc, peakManaged);
    }

    private static async Task<StageMetric> MeasureAsync(
        string suite,
        string workload,
        string stage,
        string encodingName,
        int wireBytes,
        int warmup,
        int iterations,
        string inputSha256,
        Func<ValueTask> action,
        Action? beforeEach = null,
        Action? afterEach = null)
    {
        for (int i = 0; i < warmup; i++)
        {
            beforeEach?.Invoke();
            try
            {
                await action().ConfigureAwait(false);
            }
            finally
            {
                afterEach?.Invoke();
            }
        }

        CompactHeap();

        double[] samplesUs = new double[iterations];
        int g0Before = GC.CollectionCount(0);
        int g1Before = GC.CollectionCount(1);
        int g2Before = GC.CollectionCount(2);
        long totalAlloc = 0;
        long peakManaged = GC.GetTotalMemory(false);

        for (int i = 0; i < iterations; i++)
        {
            beforeEach?.Invoke();
            int tid = Environment.CurrentManagedThreadId;
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            long total0 = GC.GetTotalAllocatedBytes(precise: false);
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                await action().ConfigureAwait(false);
            }
            finally
            {
                long dt = Stopwatch.GetTimestamp() - t0;
                long a1 = GC.GetAllocatedBytesForCurrentThread();
                afterEach?.Invoke();

                totalAlloc += Environment.CurrentManagedThreadId == tid
                    ? a1 - a0
                    : Math.Max(0L, GC.GetTotalAllocatedBytes(precise: false) - total0);
                samplesUs[i] = dt * 1_000_000.0 / Stopwatch.Frequency;
            }

            long mem = GC.GetTotalMemory(false);
            if (mem > peakManaged) peakManaged = mem;
        }

        return FinalizeMetric(suite, workload, stage, encodingName, wireBytes, iterations, inputSha256,
            samplesUs, g0Before, g1Before, g2Before, totalAlloc, peakManaged);
    }

    private static StageMetric FinalizeMetric(
        string suite,
        string workload,
        string stage,
        string encodingName,
        int wireBytes,
        int iterations,
        string inputSha256,
        double[] samplesUs,
        int g0Before,
        int g1Before,
        int g2Before,
        long totalAlloc,
        long peakManaged)
    {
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

    private static async Task MeasureStreamingSmallWorkloadsAsync(X509Certificate2 cert, List<StageMetric> results)
    {
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);

        // A. Enveloping XML ds:Object (4 KiB clinical payload) + platform SignedXml digest parity
        string envPayloadStr = BuildClinicalXml(4 * 1024);
        byte[] envPayload = Encoding.UTF8.GetBytes(envPayloadStr);
        byte[] stxEnveloping = XmlStreamingSignature.SignEnvelopingXml(envPayload, "obj-4k", creds);
        string envHash = Sha256Hex(stxEnveloping);

        // Verify byte-for-byte digest equivalence against platform SignedXml
        byte[] platformEnveloping = CreatePlatformEnvelopingSignature(envPayloadStr, "obj-4k", cert);
        if (!ExtractDigestValues(stxEnveloping).SequenceEqual(ExtractDigestValues(platformEnveloping), StringComparer.Ordinal))
            throw new InvalidOperationException("Enveloping XML DigestValue mismatch against platform SignedXml.");

        results.Add(Measure("streaming-685", "enveloping-xml-4k", "stx-enveloping-sign", "utf-8", stxEnveloping.Length, 35, 40, envHash, () =>
        {
            _ = XmlStreamingSignature.SignEnvelopingXml(envPayload, "obj-4k", creds);
        }));
        results.Add(Measure("streaming-685", "enveloping-xml-4k", "signedxml-enveloping-sign", "utf-8", platformEnveloping.Length, 35, 40, envHash, () =>
        {
            _ = CreatePlatformEnvelopingSignature(envPayloadStr, "obj-4k", cert);
        }));
        results.Add(await MeasureAsync("streaming-685", "enveloping-xml-4k", "stx-enveloping-verify", "utf-8", stxEnveloping.Length, 35, 40, envHash, async () =>
        {
            using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyEnvelopingAsync(
                stxEnveloping, "obj-4k", XmlEnvelopingObjectKind.CanonicalizedXml, trustPolicy).ConfigureAwait(false);
            if (b.References.Count != 1) throw new InvalidOperationException("Unexpected enveloping reference count.");
        }).ConfigureAwait(false));
        results.Add(Measure("streaming-685", "enveloping-xml-4k", "signedxml-enveloping-verify", "utf-8", platformEnveloping.Length, 35, 40, envHash, () =>
        {
            XmlDocument doc = LoadXmlDoc(platformEnveloping);
            var sx = new SignedXml(doc) { Resolver = XmlResolver.ThrowingResolver };
            sx.LoadXml(doc.DocumentElement!);
            if (!sx.CheckSignature(cert, verifySignatureOnly: true))
                throw new InvalidOperationException("Platform enveloping verify failed.");
        }));

        // B. Multi-Reference 3-target SOAP-style signature (Timestamp + Action + Body) + platform SignedXml digest parity
        string soapBodyXml = BuildClinicalXml(4 * 1024);
        string soapUnsigned =
            $"<s:Envelope xmlns:s=\"{SoapNs}\" " +
            "xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\" " +
            "xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\" " +
            "xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            "<a:Action wsu:Id=\"act-1\">urn:ihe:iti:2007:CrossGatewayQuery</a:Action>" +
            "<wsse:Security wsu:Id=\"sec-1\">" +
            "<wsu:Timestamp wsu:Id=\"ts-1\"><wsu:Created>2026-04-01T12:00:00Z</wsu:Created></wsu:Timestamp>" +
            "</wsse:Security>" +
            "</s:Header>" +
            $"<s:Body wsu:Id=\"body-1\">{soapBodyXml}</s:Body>" +
            "</s:Envelope>";
        byte[] soapUnsignedUtf8 = Encoding.UTF8.GetBytes(soapUnsigned);

        var envName = new XmlExpandedName("Envelope", SoapNs);
        var hdrName = new XmlExpandedName("Header", SoapNs);
        var secName = new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd");
        var secParent = XmlTargetSelector.ForIdentifiedElement(secName, XmlIdAttributeRule.WsuId, [envName, hdrName]);
        var tsTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Timestamp", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"), XmlIdAttributeRule.WsuId, [envName, hdrName, secName]);
        var actTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Action", "http://www.w3.org/2005/08/addressing"), XmlIdAttributeRule.WsuId, [envName, hdrName]);
        var bodyTarget = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", SoapNs), XmlIdAttributeRule.WsuId, [envName]);

        var wsuMultiProfile = new XmlSignatureProfile(
            "bench-wsse-multiref/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [],
            XmlIdAttributeRule.WsuId,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false);
        var multiSignOpts = new XmlSigningOptions { Profile = wsuMultiProfile };
        var multiVerOpts = new XmlVerificationOptions { Profile = wsuMultiProfile };

        XmlTargetSelector[] multiTargets = [tsTarget, actTarget, bodyTarget];
        XmlExpectedReference[] multiExpected =
        [
            XmlExpectedReference.ForIdentifiedElement(tsTarget),
            XmlExpectedReference.ForIdentifiedElement(actTarget),
            XmlExpectedReference.ForIdentifiedElement(bodyTarget),
        ];

        byte[] stxMulti = await XmlStreamingSignature.SignMultiReferenceAsync(soapUnsignedUtf8, multiTargets, secParent, creds, null, multiSignOpts).ConfigureAwait(false);
        byte[] platformMulti = CreatePlatformMultiRefSoapSignature(soapUnsigned, cert);
        if (!ExtractDigestValues(stxMulti).SequenceEqual(ExtractDigestValues(platformMulti), StringComparer.Ordinal))
            throw new InvalidOperationException("Multi-reference SOAP DigestValue mismatch against platform SignedXml.");

        string multiHash = Sha256Hex(stxMulti);
        results.Add(await MeasureAsync("streaming-685", "multiref-soap-3ref", "stx-multiref-sign", "utf-8", stxMulti.Length, 35, 40, multiHash, async () =>
        {
            _ = await XmlStreamingSignature.SignMultiReferenceAsync(soapUnsignedUtf8, multiTargets, secParent, creds, null, multiSignOpts).ConfigureAwait(false);
        }).ConfigureAwait(false));
        results.Add(Measure("streaming-685", "multiref-soap-3ref", "signedxml-multiref-sign", "utf-8", platformMulti.Length, 35, 40, multiHash, () =>
        {
            _ = CreatePlatformMultiRefSoapSignature(soapUnsigned, cert);
        }));
        results.Add(await MeasureAsync("streaming-685", "multiref-soap-3ref", "stx-multiref-verify", "utf-8", stxMulti.Length, 35, 40, multiHash, async () =>
        {
            using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyMultiReferenceAsync(stxMulti, multiExpected, secParent, trustPolicy, multiVerOpts).ConfigureAwait(false);
            if (b.References.Count != 3) throw new InvalidOperationException("Unexpected multi-ref count.");
        }).ConfigureAwait(false));
        results.Add(Measure("streaming-685", "multiref-soap-3ref", "signedxml-multiref-verify", "utf-8", platformMulti.Length, 35, 40, multiHash, () =>
        {
            XmlDocument doc = LoadXmlDoc(platformMulti);
            var sx = new WsuIdSignedXml(doc) { Resolver = XmlResolver.ThrowingResolver };
            sx.LoadXml((XmlElement)doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!);
            if (!sx.CheckSignature(cert, verifySignatureOnly: true))
                throw new InvalidOperationException("Platform multi-ref verify failed.");
        }));
    }

    private static async Task MeasureStreamingLargeWorkloadsAsync(X509Certificate2 cert, List<StageMetric> results)
    {
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);

        // C. Detached 1-pass streaming binary (1 MiB, 0 B payload staged)
        byte[] bin1m = new byte[1 * 1024 * 1024];
        new Random(42).NextBytes(bin1m);
        string bin1mHash = Sha256Hex(bin1m);
        byte[] detBin1mSig = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromBinary("urn:bench:bin-1m", bin1m)], creds).ConfigureAwait(false);

        using (var seg1m = new SegmentedMemoryStream(bin1m, 16 * 1024))
        {
            XmlDetachedResource[]? bin1mRes = null;
            results.Add(await MeasureAsync("streaming-685", "detached-binary-1mb", "stx-detached-stream-sign", "bin", bin1m.Length, 3, 10, bin1mHash, async () =>
            {
                _ = await XmlStreamingSignature.SignDetachedAsync(bin1mRes!, creds).ConfigureAwait(false);
            },
            beforeEach: () =>
            {
                seg1m.Reset();
                bin1mRes = [XmlDetachedResource.FromBinary("urn:bench:bin-1m", seg1m)];
            },
            afterEach: () => bin1mRes = null).ConfigureAwait(false));
            results.Add(await MeasureAsync("streaming-685", "detached-binary-1mb", "stx-detached-stream-verify", "bin", bin1m.Length, 3, 10, bin1mHash, async () =>
            {
                using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyDetachedAsync(
                    detBin1mSig, bin1mRes!, trustPolicy).ConfigureAwait(false);
                if (b.References[0].ConsumedBytes != bin1m.Length) throw new InvalidOperationException("Length mismatch.");
            },
            beforeEach: () =>
            {
                seg1m.Reset();
                bin1mRes = [XmlDetachedResource.FromBinary("urn:bench:bin-1m", seg1m)];
            },
            afterEach: () => bin1mRes = null).ConfigureAwait(false));
        }

        // D. Detached 1-pass streaming Base64 (1 MiB decoded, 0 B decoded payload staged)
        byte[] b64_1m = Encoding.ASCII.GetBytes(Convert.ToBase64String(bin1m, Base64FormattingOptions.InsertLineBreaks));
        string b64_1mHash = Sha256Hex(b64_1m);
        var b64Limits = new XmlSecurityLimits { MaxInputBytes = b64_1m.Length + 4096, MaxDecodedBase64Bytes = bin1m.Length + 4096 };
        var b64SignOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1, Limits = b64Limits };
        var b64VerOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1, Limits = b64Limits };
        byte[] detB64Sig = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromBase64("urn:bench:b64-1m", b64_1m)], creds, b64SignOpts).ConfigureAwait(false);

        using (var segB64 = new SegmentedMemoryStream(b64_1m, 16 * 1024))
        {
            XmlDetachedResource[]? b64Res = null;
            results.Add(await MeasureAsync("streaming-685", "detached-base64-1mb", "stx-detached-stream-verify", "ascii-b64", b64_1m.Length, 3, 10, b64_1mHash, async () =>
            {
                using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyDetachedAsync(
                    detB64Sig, b64Res!, trustPolicy, b64VerOpts).ConfigureAwait(false);
                if (b.References.Count != 1) throw new InvalidOperationException("Base64 verify mismatch.");
            },
            beforeEach: () =>
            {
                segB64.Reset();
                b64Res = [XmlDetachedResource.FromBase64("urn:bench:b64-1m", segB64)];
            },
            afterEach: () => b64Res = null).ConfigureAwait(false));
        }

        // E. Detached segmented ReadOnlySequence<byte> XML (1 MiB, 1-pass Utf8Canonicalizer into IncrementalHash)
        byte[] xml1m = Encoding.UTF8.GetBytes(BuildClinicalXml(1 * 1024 * 1024));
        ReadOnlySequence<byte> xml1mSeq = BuildSegmentedSequence(xml1m, 16 * 1024);
        string xml1mHash = Sha256Hex(xml1m);
        var detXmlLimits = new XmlSecurityLimits
        {
            MaxInputBytes = xml1m.Length + 65536,
            MaxDecodedCharacters = xml1m.Length + 65536,
            MaxExpandedCanonicalBytes = (xml1m.Length * 2) + 65536,
            MaxAggregateWorkUnits = xml1m.Length * 2L,
        };
        var detXmlSignOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1, Limits = detXmlLimits };
        var detXmlVerOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1, Limits = detXmlLimits };
        byte[] detXml1mSig = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromXml("urn:bench:xml-1m", xml1mSeq)], creds, detXmlSignOpts).ConfigureAwait(false);

        XmlDetachedResource[] xml1mRes = [XmlDetachedResource.FromXml("urn:bench:xml-1m", xml1mSeq)];
        results.Add(await MeasureAsync("streaming-685", "detached-xml-1mb", "stx-detached-seq-verify", "utf-8", xml1m.Length, 3, 10, xml1mHash, async () =>
        {
            using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyDetachedAsync(
                detXml1mSig, xml1mRes, trustPolicy, detXmlVerOpts).ConfigureAwait(false);
            if (b.References.Count != 1) throw new InvalidOperationException("XML verify mismatch.");
        }).ConfigureAwait(false));

        // F. Detached 1-pass streaming binary (16 MiB, Stream & PipeReader, O(1) staging!)
        byte[] bin16m = new byte[16 * 1024 * 1024];
        new Random(1337).NextBytes(bin16m);
        string bin16mHash = Sha256Hex(bin16m);
        var limits16m = new XmlSecurityLimits { MaxInputBytes = bin16m.Length + 65536 };
        var signOpts16m = new XmlSigningOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1, Limits = limits16m };
        var verOpts16m = new XmlVerificationOptions { Profile = XmlSignatureProfile.DetachedRsaSha256V1, Limits = limits16m };
        byte[] detBin16mSig = await XmlStreamingSignature.SignDetachedAsync(
            [XmlDetachedResource.FromBinary("urn:bench:bin-16m", bin16m)], creds, signOpts16m).ConfigureAwait(false);

        using (var seg16m = new SegmentedMemoryStream(bin16m, 64 * 1024))
        {
            XmlDetachedResource[]? bin16mRes = null;
            results.Add(await MeasureAsync("streaming-685", "detached-binary-16mb", "stx-detached-stream-sign", "bin", bin16m.Length, 1, 5, bin16mHash, async () =>
            {
                _ = await XmlStreamingSignature.SignDetachedAsync(bin16mRes!, creds, signOpts16m).ConfigureAwait(false);
            },
            beforeEach: () =>
            {
                seg16m.Reset();
                bin16mRes = [XmlDetachedResource.FromBinary("urn:bench:bin-16m", seg16m)];
            },
            afterEach: () => bin16mRes = null).ConfigureAwait(false));
            results.Add(await MeasureAsync("streaming-685", "detached-binary-16mb", "stx-detached-stream-verify", "bin", bin16m.Length, 1, 5, bin16mHash, async () =>
            {
                using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyDetachedAsync(
                    detBin16mSig, bin16mRes!, trustPolicy, verOpts16m).ConfigureAwait(false);
                if (b.References[0].ConsumedBytes != bin16m.Length) throw new InvalidOperationException("16 MiB length mismatch.");
            },
            beforeEach: () =>
            {
                seg16m.Reset();
                bin16mRes = [XmlDetachedResource.FromBinary("urn:bench:bin-16m", seg16m)];
            },
            afterEach: () => bin16mRes = null).ConfigureAwait(false));

            var pipeOpts = new StreamPipeReaderOptions(bufferSize: 64 * 1024, leaveOpen: true);
            PipeReader? pr = null;
            XmlDetachedResource[]? pipeRes = null;
            results.Add(await MeasureAsync(
                "streaming-685", "detached-binary-16mb", "stx-detached-pipe-verify", "bin", bin16m.Length, 1, 5, bin16mHash,
                async () =>
                {
                    using VerifiedXmlSignatureBundle b = await XmlStreamingSignature.VerifyDetachedAsync(
                        detBin16mSig, pipeRes!, trustPolicy, verOpts16m).ConfigureAwait(false);
                    if (b.References[0].ConsumedBytes != bin16m.Length) throw new InvalidOperationException("16 MiB pipe length mismatch.");
                },
                beforeEach: () =>
                {
                    seg16m.Reset();
                    pr = PipeReader.Create(seg16m, pipeOpts);
                    pipeRes = [XmlDetachedResource.FromBinary("urn:bench:bin-16m", pr)];
                },
                afterEach: () =>
                {
                    pr?.Complete();
                    pr = null;
                    pipeRes = null;
                }).ConfigureAwait(false));
        }
    }

    private static byte[] CreatePlatformEnvelopingSignature(string payloadXml, string objectId, X509Certificate2 cert)
    {
        var payloadDoc = new XmlDocument { PreserveWhitespace = true };
        payloadDoc.LoadXml(payloadXml);
        using RSA? signingKey = cert.GetRSAPrivateKey();
        var sx = new SignedXml
        {
            SigningKey = signingKey,
            Resolver = XmlResolver.ThrowingResolver,
        };
        sx.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        sx.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        var dataObj = new DataObject { Id = objectId, Data = payloadDoc.ChildNodes };
        sx.AddObject(dataObj);
        var reference = new Reference { Uri = "#" + objectId, DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigExcC14NTransform());
        sx.AddReference(reference);
        var ki = new KeyInfo();
        ki.AddClause(new KeyInfoX509Data(cert));
        sx.KeyInfo = ki;
        sx.ComputeSignature();
        return Encoding.UTF8.GetBytes(sx.GetXml().OuterXml);
    }

    private static byte[] CreatePlatformMultiRefSoapSignature(string unsignedSoap, X509Certificate2 cert)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(unsignedSoap);
        using RSA? signingKey = cert.GetRSAPrivateKey();
        var sx = new WsuIdSignedXml(doc)
        {
            SigningKey = signingKey,
            Resolver = XmlResolver.ThrowingResolver,
        };
        sx.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        sx.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        foreach (string uri in new[] { "#ts-1", "#act-1", "#body-1" })
        {
            var r = new Reference { Uri = uri, DigestMethod = SignedXml.XmlDsigSHA256Url };
            r.AddTransform(new XmlDsigExcC14NTransform());
            sx.AddReference(r);
        }
        var ki = new KeyInfo();
        ki.AddClause(new KeyInfoX509Data(cert));
        sx.KeyInfo = ki;
        sx.ComputeSignature();
        XmlElement sec = (XmlElement)doc.GetElementsByTagName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd")[0]!;
        sec.AppendChild(doc.ImportNode(sx.GetXml(), deep: true));
        return Encoding.UTF8.GetBytes(doc.OuterXml);
    }

    private static List<string> ExtractDigestValues(byte[] signedXmlUtf8)
    {
        XmlDocument doc = LoadXmlDoc(signedXmlUtf8);
        XmlNodeList nodes = doc.GetElementsByTagName("DigestValue", SignedXml.XmlDsigNamespaceUrl);
        var list = new List<string>(nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
            list.Add(nodes[i]!.InnerText.Trim());
        return list;
    }

    private static void MeasureXmlEncryptionWorkloads(X509Certificate2 cert, RSA rsa, List<StageMetric> results)
    {
        var recipient = XmlEncryptionRecipient.FromCertificate(cert, keyName: "bench-v1");
        var resolver = StaticRsaDecryptionKeyResolver.FromRsa(rsa, "bench-v1", cert);

        // 1. 4 KiB root Element mode (#Element)
        byte[] xml4k = Encoding.UTF8.GetBytes(BuildClinicalXml(4 * 1024));
        byte[] enc4k = XmlEncryption.Encrypt(xml4k, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient);
        string hash4k = Sha256Hex(enc4k);

        results.Add(Measure("xmlenc-686", "xmlenc-element-4k", "stx-xmlenc11-encrypt", "utf-8", enc4k.Length, 35, 40, hash4k, () =>
        {
            _ = XmlEncryption.Encrypt(xml4k, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient);
        }));
        results.Add(Measure("xmlenc-686", "xmlenc-element-4k", "stx-xmlenc11-decrypt", "utf-8", enc4k.Length, 35, 40, hash4k, () =>
        {
            using DecryptedXmlResult dec = XmlEncryption.Decrypt(enc4k, XmlTargetSelector.WholeDocument, resolver);
            if (dec.DecryptedUtf8Length != xml4k.Length) throw new InvalidOperationException("4k decrypt length mismatch.");
        }));

        // 2. 4 KiB targeted Content mode (#Content inside envelope)
        string wrapped4k = $"<Envelope xmlns=\"urn:example:env\"><Header>pub</Header><Secret Id=\"s1\">{BuildClinicalXml(4 * 1024)}</Secret></Envelope>";
        byte[] contentDoc4k = Encoding.UTF8.GetBytes(wrapped4k);
        var secSel = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Secret", "urn:example:env"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:env")]);
        byte[] encContent4k = XmlEncryption.Encrypt(contentDoc4k, secSel, XmlEncryptionMode.Content, recipient);
        string hashContent4k = Sha256Hex(encContent4k);

        results.Add(Measure("xmlenc-686", "xmlenc-content-4k", "stx-xmlenc11-content-encrypt", "utf-8", encContent4k.Length, 35, 40, hashContent4k, () =>
        {
            _ = XmlEncryption.Encrypt(contentDoc4k, secSel, XmlEncryptionMode.Content, recipient);
        }));
        results.Add(Measure("xmlenc-686", "xmlenc-content-4k", "stx-xmlenc11-content-decrypt", "utf-8", encContent4k.Length, 35, 40, hashContent4k, () =>
        {
            using DecryptedXmlResult dec = XmlEncryption.Decrypt(encContent4k, secSel, resolver);
            if (dec.Mode != XmlEncryptionMode.Content) throw new InvalidOperationException("Content mode mismatch.");
        }));

        // 3. 64 KiB root Element mode
        byte[] xml64k = Encoding.UTF8.GetBytes(BuildClinicalXml(64 * 1024));
        byte[] enc64k = XmlEncryption.Encrypt(xml64k, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient);
        string hash64k = Sha256Hex(enc64k);

        results.Add(Measure("xmlenc-686", "xmlenc-element-64k", "stx-xmlenc11-encrypt", "utf-8", enc64k.Length, 10, 25, hash64k, () =>
        {
            _ = XmlEncryption.Encrypt(xml64k, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient);
        }));
        results.Add(Measure("xmlenc-686", "xmlenc-element-64k", "stx-xmlenc11-decrypt", "utf-8", enc64k.Length, 10, 25, hash64k, () =>
        {
            using DecryptedXmlResult dec = XmlEncryption.Decrypt(enc64k, XmlTargetSelector.WholeDocument, resolver);
            if (dec.DecryptedUtf8Length != xml64k.Length) throw new InvalidOperationException("64k decrypt length mismatch.");
        }));

        // 4. 1 MiB root Element mode (largest practical bounded one-shot AEAD unit; explicit 2 MiB limits for Base64 expansion)
        byte[] xml1m = Encoding.UTF8.GetBytes(BuildClinicalXml(1 * 1024 * 1024));
        var limits1m = new XmlSecurityLimits
        {
            MaxInputBytes = 2 * 1024 * 1024,
            MaxDecodedCharacters = 2 * 1024 * 1024,
            MaxDecodedBase64Bytes = 2 * 1024 * 1024,
            MaxExpandedCanonicalBytes = 4 * 1024 * 1024,
            MaxAggregateWorkUnits = xml1m.Length * 2L,
        };
        var encOpts1m = new XmlEncryptionOptions { Limits = limits1m };
        var decOpts1m = new XmlDecryptionOptions { Limits = limits1m };
        byte[] enc1m = XmlEncryption.Encrypt(xml1m, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient, encOpts1m);
        string hash1m = Sha256Hex(enc1m);

        results.Add(Measure("xmlenc-686", "xmlenc-element-1mb", "stx-xmlenc11-encrypt", "utf-8", enc1m.Length, 3, 10, hash1m, () =>
        {
            _ = XmlEncryption.Encrypt(xml1m, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recipient, encOpts1m);
        }));
        results.Add(Measure("xmlenc-686", "xmlenc-element-1mb", "stx-xmlenc11-decrypt", "utf-8", enc1m.Length, 3, 10, hash1m, () =>
        {
            using DecryptedXmlResult dec = XmlEncryption.Decrypt(enc1m, XmlTargetSelector.WholeDocument, resolver, decOpts1m);
            if (dec.DecryptedUtf8Length != xml1m.Length) throw new InvalidOperationException("1mb decrypt length mismatch.");
        }));
    }

    private static async Task MeasureWsSecuritySoapWorkloadsAsync(X509Certificate2 cert, RSA rsa, List<StageMetric> results)
    {
        DateTimeOffset now = new(2026, 6, 15, 14, 0, 0, TimeSpan.Zero);
        var clock = new BenchFixedTimeProvider(now);
        string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        byte[] plainEnvelope = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<env:Header>" +
            "<a:Action env:mustUnderstand=\"1\">urn:example:wssec:service/Echo</a:Action>" +
            "<a:To env:mustUnderstand=\"1\">https://service.example.invalid/wssec</a:To>" +
            "<a:MessageID>urn:uuid:bench-wssec-688</a:MessageID>" +
            "</env:Header>" +
            "<env:Body>" + bodyXml + "</env:Body></env:Envelope>");

        var signedProtectOpts = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(cert),
            TimeProvider = clock,
        };
        var signedValOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            ReplayCache = new BenchNoOpReplayCache(),
            TimeProvider = clock,
        };

        var encProtectOpts = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(cert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(cert, "bench-wssec-key"),
            TimeProvider = clock,
        };
        var encValOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromKeyRing([("bench-wssec-key", rsa, cert)], allowFallbackToFirstKey: true),
            ReplayCache = new BenchNoOpReplayCache(),
            TimeProvider = clock,
        };

        byte[] signedEnv = await WsSecuritySoapProtector.ProtectAsync(plainEnvelope, signedProtectOpts).ConfigureAwait(false);
        byte[] encEnv = await WsSecuritySoapProtector.ProtectAsync(plainEnvelope, encProtectOpts).ConfigureAwait(false);
        string signedHash = Sha256Hex(signedEnv);
        string encHash = Sha256Hex(encEnv);

        results.Add(await MeasureAsync("wssec-688", "soap12-iti55-signed-only", "stx-wssec-protect", "utf-8", signedEnv.Length, 20, 40, signedHash, async () =>
        {
            _ = await WsSecuritySoapProtector.ProtectAsync(plainEnvelope, signedProtectOpts).ConfigureAwait(false);
        }).ConfigureAwait(false));
        results.Add(await MeasureAsync("wssec-688", "soap12-iti55-signed-only", "stx-wssec-validate", "utf-8", signedEnv.Length, 20, 50, signedHash, async () =>
        {
            using ValidatedSoapEnvelope val = await WsSecuritySoapProtector.ValidateAsync(signedEnv, signedValOpts).ConfigureAwait(false);
            if (!val.Context.SoapBodyIsProtected) throw new InvalidOperationException("Expected protected body.");
        }).ConfigureAwait(false));
        results.Add(await MeasureAsync("wssec-688", "soap12-iti55-sign-then-encrypt", "stx-wssec-protect", "utf-8", encEnv.Length, 20, 40, encHash, async () =>
        {
            _ = await WsSecuritySoapProtector.ProtectAsync(plainEnvelope, encProtectOpts).ConfigureAwait(false);
        }).ConfigureAwait(false));
        results.Add(await MeasureAsync("wssec-688", "soap12-iti55-sign-then-encrypt", "stx-wssec-validate", "utf-8", encEnv.Length, 20, 50, encHash, async () =>
        {
            using ValidatedSoapEnvelope val = await WsSecuritySoapProtector.ValidateAsync(encEnv, encValOpts).ConfigureAwait(false);
            if (!val.Context.WasEncrypted) throw new InvalidOperationException("Expected encrypted body.");
        }).ConfigureAwait(false));
    }

    private static async Task MeasureSoapAttachmentWorkloadsAsync(X509Certificate2 cert, RSA rsa, List<StageMetric> results)
    {
        DateTimeOffset now = new(2026, 6, 15, 14, 0, 0, TimeSpan.Zero);
        var clock = new BenchFixedTimeProvider(now);
        byte[] plainXopSoap = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header><a:Action s:mustUnderstand=\"1\">urn:ihe:iti:2007:ProvideAndRegisterDocumentSet-b</a:Action>" +
            "<a:To s:mustUnderstand=\"1\">https://gateway.example.invalid/documents</a:To>" +
            "<a:MessageID>urn:uuid:bench-att-689</a:MessageID></s:Header>" +
            "<s:Body><xdsb:ProvideAndRegisterDocumentSetRequest xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
            "<xdsb:Document id=\"urn:uuid:doc-1\"><xop:Include href=\"cid:doc-1@example.invalid\"/></xdsb:Document>" +
            "<xdsb:Document id=\"urn:uuid:doc-2\"><xop:Include href=\"cid:doc-2@example.invalid\"/></xdsb:Document>" +
            "</xdsb:ProvideAndRegisterDocumentSetRequest></s:Body></s:Envelope>");

        async Task BenchPairAsync(string workload, byte[] d1, byte[] d2, SoapAttachmentSecurityProfile profile, int warmup, int iters, int inMemThreshold)
        {
            var limits = new SoapAttachmentLimits
            {
                MaxInMemoryPartBytes = inMemThreshold,
                MaxRetainedMemoryBytes = Math.Max(inMemThreshold * 4L, 4L * 1024 * 1024),
                MaxDecodedBytesPerPart = 16L * 1024 * 1024,
                MaxAggregateDecodedBytes = 32L * 1024 * 1024,
                MaxTotalStagingBytes = 32L * 1024 * 1024,
            };
            var protectOpts = new SoapAttachmentProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(cert),
                EncryptionRecipient = profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                    ? XmlEncryptionRecipient.FromCertificate(cert, "bench-att-key")
                    : null,
                Limits = limits,
                TimeProvider = clock,
                ReverseAttachmentOrder = true,
            };
            var valOpts = new SoapAttachmentValidationOptions
            {
                Profile = profile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
                DecryptionKeyResolver = profile.ProtectionMode == WsSecurityProtectionMode.SignThenEncrypt
                    ? StaticRsaDecryptionKeyResolver.FromKeyRing([("bench-att-key", rsa, cert)], allowFallbackToFirstKey: true)
                    : null,
                ReplayCache = new BenchNoOpReplayCache(),
                TimeProvider = clock,
                Limits = limits,
            };

            SoapAttachmentInput[] inputs =
            [
                new SoapAttachmentInput { ContentId = "doc-1@example.invalid", DocumentId = "urn:uuid:doc-1", PayloadBytes = d1 },
                new SoapAttachmentInput { ContentId = "doc-2@example.invalid", DocumentId = "urn:uuid:doc-2", PayloadBytes = d2 },
            ];

            using var wireMs = new MemoryStream();
            string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(plainXopSoap, inputs, wireMs, protectOpts).ConfigureAwait(false);
            byte[] wireBytes = wireMs.ToArray();
            string hash = Sha256Hex(wireBytes);

            using (var dest = new MemoryStream(wireBytes.Length + 512))
            {
                results.Add(await MeasureAsync("att-689", workload, "stx-att-protect", "multipart-bin", wireBytes.Length, warmup, iters, hash, async () =>
                {
                    _ = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(plainXopSoap, inputs, dest, protectOpts).ConfigureAwait(false);
                }, beforeEach: () =>
                {
                    dest.Position = 0;
                    dest.SetLength(0);
                }).ConfigureAwait(false));
            }

            using (var src = new MemoryStream(wireBytes, writable: false))
            {
                results.Add(await MeasureAsync("att-689", workload, "stx-att-validate", "multipart-bin", wireBytes.Length, warmup, iters, hash, async () =>
                {
                    using ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(src, ct, valOpts).ConfigureAwait(false);
                    if (pkg.Attachments.Count != 2) throw new InvalidOperationException("Expected 2 attachments.");
                }, beforeEach: () => src.Position = 0).ConfigureAwait(false));
            }
        }

        // Small 2-document MTOM/XOP (4 KiB + 8 KiB, in-memory)
        byte[] small1 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096);
        byte[] small2 = TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192);
        await BenchPairAsync("mtom-2doc-12k-signed", small1, small2, SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, 15, 35, 256 * 1024).ConfigureAwait(false);
        await BenchPairAsync("mtom-2doc-12k-sign-then-encrypt", small1, small2, SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1, 15, 35, 256 * 1024).ConfigureAwait(false);

        // Large 2-document MTOM/XOP (1 MiB + 1 MiB = 2 MiB binary payload, zero Base64 round-trip!)
        byte[] large1 = new byte[1024 * 1024];
        byte[] large2 = new byte[1024 * 1024];
        RandomNumberGenerator.Fill(large1);
        RandomNumberGenerator.Fill(large2);
        await BenchPairAsync("mtom-2doc-2mb-signed-inmem", large1, large2, SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, 3, 10, 2 * 1024 * 1024).ConfigureAwait(false);
        await BenchPairAsync("mtom-2doc-2mb-sign-then-encrypt-inmem", large1, large2, SoapAttachmentSecurityProfile.MtomXopBinarySignThenEncryptV1, 3, 10, 2 * 1024 * 1024).ConfigureAwait(false);
        await BenchPairAsync("mtom-2doc-2mb-signed-diskspill", large1, large2, SoapAttachmentSecurityProfile.MtomXopBinarySignedV1, 2, 8, 256 * 1024).ConfigureAwait(false);
    }

    internal static void VerifyModernAlgorithms()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        byte[] sample = Encoding.UTF8.GetBytes("<!--bench-comment-->" + BuildClinicalXml(4096));
        var target = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("ClinicalDocument", "urn:hl7-org:v3"));

        foreach ((ECCurve curve, XmlSignatureAlgorithm sigAlg, XmlDigestAlgorithm digestAlg, HashAlgorithmName hashName) in new[]
        {
            (ECCurve.NamedCurves.nistP256, XmlSignatureAlgorithm.EcdsaSha256, XmlDigestAlgorithm.Sha256, HashAlgorithmName.SHA256),
            (ECCurve.NamedCurves.nistP384, XmlSignatureAlgorithm.EcdsaSha384, XmlDigestAlgorithm.Sha384, HashAlgorithmName.SHA384),
            (ECCurve.NamedCurves.nistP521, XmlSignatureAlgorithm.EcdsaSha512, XmlDigestAlgorithm.Sha512, HashAlgorithmName.SHA512),
        })
        {
            using ECDsa ec = ECDsa.Create(curve);
            var req = new CertificateRequest($"CN=verify-{sigAlg}.example.invalid", ec, hashName);
            using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
            var profile = new XmlSignatureProfile(
                $"verify-{sigAlg}", [sigAlg], [digestAlg],
                [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
                [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
                XmlIdAttributeRule.Id);
            byte[] signed = XmlEnvelopedSignature.Sign(sample, target, XmlSigningCredentials.FromEcdsa(ec, cert),
                new XmlSigningOptions { Profile = profile, SignatureAlgorithm = sigAlg, DigestAlgorithm = digestAlg });
            using VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(signed, target, new PinnedCertificateTrustPolicy([cert]),
                new XmlVerificationOptions { Profile = profile });
            if (ver.VerifiedUtf8Length == 0)
                throw new InvalidOperationException($"ECDSA verify failed for {sigAlg}.");
        }

        using (RSA rsa = RSA.Create(2048))
        {
            var req = new CertificateRequest("CN=verify-pss.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            using X509Certificate2 cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
            byte[] signed = XmlEnvelopedSignature.Sign(sample, target, XmlSigningCredentials.FromCertificate(cert),
                new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256 });
            using VerifiedXmlSelection ver = XmlEnvelopedSignature.Verify(signed, target, new PinnedCertificateTrustPolicy([cert]),
                new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1 });
            if (ver.VerifiedUtf8Length == 0)
                throw new InvalidOperationException("RSA-PSS verify failed.");
        }

        byte[] lauKey = RandomNumberGenerator.GetBytes(32);
        var c14nWithComments = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments };
        byte[] mac = XmlHmacLauAuthenticator.ComputeCanonicalMac(sample, lauKey, XmlHmacAlgorithm.HmacSha256, c14nWithComments);
        if (!XmlHmacLauAuthenticator.VerifyCanonicalMac(sample, lauKey, mac, XmlHmacAlgorithm.HmacSha256, c14nWithComments))
            throw new InvalidOperationException("HMAC-SHA256 LAU verify failed.");

        using (ECDiffieHellman ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256))
        {
            var encOpts = new XmlEncryptionOptions
            {
                Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
            };
            var decOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1 };
            byte[] enc = XmlEncryption.Encrypt(sample, target, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromEcdhPublicKey(ecdh, "k1"), encOpts);
            using DecryptedXmlResult dec = XmlEncryption.Decrypt(enc, XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace)),
                StaticEcdhDecryptionKeyResolver.FromEcdh(ecdh, "k1"), decOpts);
            if (dec.DecryptedUtf8Length == 0)
                throw new InvalidOperationException("ECDH-ES decrypt failed.");
        }
    }

    private static void MeasureModernAlgorithmWorkloads(X509Certificate2 rsaCert, RSA rsaKey, List<StageMetric> results)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using ECDsa p521 = ECDsa.Create(ECCurve.NamedCurves.nistP521);
        using X509Certificate2 ec256Cert = new CertificateRequest("CN=bench-p256.example.invalid", p256, HashAlgorithmName.SHA256).CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        using X509Certificate2 ec384Cert = new CertificateRequest("CN=bench-p384.example.invalid", p384, HashAlgorithmName.SHA384).CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        using X509Certificate2 ec521Cert = new CertificateRequest("CN=bench-p521.example.invalid", p521, HashAlgorithmName.SHA512).CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        using ECDiffieHellman ecdhP256 = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] lauKey = RandomNumberGenerator.GetBytes(32);

        var rsaTrust = new PinnedCertificateTrustPolicy([rsaCert]);
        var ec256Trust = new PinnedCertificateTrustPolicy([ec256Cert]);
        var ec384Trust = new PinnedCertificateTrustPolicy([ec384Cert]);
        var ec521Trust = new PinnedCertificateTrustPolicy([ec521Cert]);
        var ecdhResolver = StaticEcdhDecryptionKeyResolver.FromEcdh(ecdhP256, "bench-ecdh");
        var ecdhRecipient = XmlEncryptionRecipient.FromEcdhPublicKey(ecdhP256, "bench-ecdh");

        var ec384Profile = new XmlSignatureProfile("bench-ec384", [XmlSignatureAlgorithm.EcdsaSha384], [XmlDigestAlgorithm.Sha384],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments], XmlIdAttributeRule.Id);
        var ec521Profile = new XmlSignatureProfile("bench-ec521", [XmlSignatureAlgorithm.EcdsaSha512], [XmlDigestAlgorithm.Sha512],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments], XmlIdAttributeRule.Id);
        var encDataRootTarget = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace));
        var docRootTarget = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("ClinicalDocument", "urn:hl7-org:v3"));
        var rsaCreds = XmlSigningCredentials.FromRsa(rsaKey, rsaCert);
        var p256Creds = XmlSigningCredentials.FromEcdsa(p256, ec256Cert);
        var p384Creds = XmlSigningCredentials.FromEcdsa(p384, ec384Cert);
        var p521Creds = XmlSigningCredentials.FromEcdsa(p521, ec521Cert);
        var c14nCommentsOpts = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments };

        foreach ((string label, int size, int warmup, int iters) in new[]
        {
            ("4k", 4 * 1024, 5, 25),
            ("64k", 64 * 1024, 3, 15),
            ("1mb", 1 * 1024 * 1024, 2, 6),
            ("16mb", 16 * 1024 * 1024, 1, 2),
        })
        {
            string xmlText = "<!--hdr-->" + BuildClinicalXml(size);
            byte[] utf8 = Encoding.UTF8.GetBytes(xmlText);
            string hash = Sha256Hex(utf8);
            var limits = new XmlSecurityLimits { MaxInputBytes = Math.Max(utf8.Length * 2, 64 * 1024 * 1024), MaxExpandedCanonicalBytes = Math.Max(utf8.Length * 2, 64 * 1024 * 1024), MaxDecodedCharacters = Math.Max(utf8.Length * 2, 64 * 1024 * 1024), MaxDecodedBase64Bytes = Math.Max(utf8.Length * 2, 64 * 1024 * 1024), MaxAggregateWorkUnits = Math.Max((long)utf8.Length * 4, 200_000_000L) };
            var c14nLimOpts = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithComments, Limits = limits };

            // InclusiveC14n10WithComments (STX vs SignedXml transform for <= 1 MiB)
            results.Add(Measure("modern-955", $"c14n10-comments-{label}", "stx-c14n10-comments-sha256", "utf-8", utf8.Length, warmup, iters, hash, () =>
            {
                _ = Utf8Canonicalizer.ComputeDigest(utf8, XmlDigestAlgorithm.Sha256, c14nLimOpts);
            }));
            if (size <= 1 * 1024 * 1024)
            {
                results.Add(Measure("modern-955", $"c14n10-comments-{label}", "bcl-c14n10-comments-sha256", "utf-8", utf8.Length, warmup, iters, hash, () =>
                {
                    var doc = new XmlDocument { PreserveWhitespace = true };
                    using var ms = new MemoryStream(utf8, writable: false);
                    doc.Load(ms);
                    var tx = new XmlDsigC14NWithCommentsTransform();
                    tx.LoadInput(doc);
                    using var sha = SHA256.Create();
                    _ = tx.GetDigestedOutput(sha);
                }));
            }

            // HMAC-SHA256 LAU (streaming canonical MAC)
            byte[] mac = XmlHmacLauAuthenticator.ComputeCanonicalMac(utf8, lauKey, XmlHmacAlgorithm.HmacSha256, c14nLimOpts);
            results.Add(Measure("modern-955", $"hmac-lau-{label}", "stx-hmac-sha256-lau-verify", "utf-8", utf8.Length, warmup, iters, hash, () =>
            {
                if (!XmlHmacLauAuthenticator.VerifyCanonicalMac(utf8, lauKey, mac, XmlHmacAlgorithm.HmacSha256, c14nLimOpts))
                    throw new InvalidOperationException("HMAC LAU verify failed.");
            }));

            // ECDSA P-256 / P-384 / P-521
            var ec256SignOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha256, Limits = limits };
            var ec256VerOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1, Limits = limits };
            byte[] ec256Signed = XmlEnvelopedSignature.Sign(utf8, docRootTarget, p256Creds, ec256SignOpts);
            results.Add(Measure("modern-955", $"ecdsa-p256-{label}", "stx-ecdsa-sha256-sign", "utf-8", ec256Signed.Length, warmup, iters, hash, () =>
            {
                _ = XmlEnvelopedSignature.Sign(utf8, docRootTarget, p256Creds, ec256SignOpts);
            }));
            results.Add(Measure("modern-955", $"ecdsa-p256-{label}", "stx-ecdsa-sha256-verify", "utf-8", ec256Signed.Length, warmup, iters, hash, () =>
            {
                using VerifiedXmlSelection v = XmlEnvelopedSignature.Verify(ec256Signed, docRootTarget, ec256Trust, ec256VerOpts);
            }));

            if (size <= 1 * 1024 * 1024)
            {
                var ec384SignOpts = new XmlSigningOptions { Profile = ec384Profile, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha384, DigestAlgorithm = XmlDigestAlgorithm.Sha384, Limits = limits };
                var ec384VerOpts = new XmlVerificationOptions { Profile = ec384Profile, Limits = limits };
                byte[] ec384Signed = XmlEnvelopedSignature.Sign(utf8, docRootTarget, p384Creds, ec384SignOpts);
                results.Add(Measure("modern-955", $"ecdsa-p384-{label}", "stx-ecdsa-sha384-verify", "utf-8", ec384Signed.Length, warmup, iters, hash, () =>
                {
                    using VerifiedXmlSelection v = XmlEnvelopedSignature.Verify(ec384Signed, docRootTarget, ec384Trust, ec384VerOpts);
                }));

                var ec521SignOpts = new XmlSigningOptions { Profile = ec521Profile, SignatureAlgorithm = XmlSignatureAlgorithm.EcdsaSha512, DigestAlgorithm = XmlDigestAlgorithm.Sha512, Limits = limits };
                var ec521VerOpts = new XmlVerificationOptions { Profile = ec521Profile, Limits = limits };
                byte[] ec521Signed = XmlEnvelopedSignature.Sign(utf8, docRootTarget, p521Creds, ec521SignOpts);
                results.Add(Measure("modern-955", $"ecdsa-p521-{label}", "stx-ecdsa-sha512-verify", "utf-8", ec521Signed.Length, warmup, iters, hash, () =>
                {
                    using VerifiedXmlSelection v = XmlEnvelopedSignature.Verify(ec521Signed, docRootTarget, ec521Trust, ec521VerOpts);
                }));
            }

            // RSA-PSS-SHA256
            var pssSignOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1, SignatureAlgorithm = XmlSignatureAlgorithm.RsaPssSha256, Limits = limits };
            var pssVerOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaPssSha256ExcC14nV1, Limits = limits };
            byte[] pssSigned = XmlEnvelopedSignature.Sign(utf8, docRootTarget, rsaCreds, pssSignOpts);
            results.Add(Measure("modern-955", $"rsa-pss-{label}", "stx-rsa-pss-sha256-sign", "utf-8", pssSigned.Length, warmup, iters, hash, () =>
            {
                _ = XmlEnvelopedSignature.Sign(utf8, docRootTarget, rsaCreds, pssSignOpts);
            }));
            results.Add(Measure("modern-955", $"rsa-pss-{label}", "stx-rsa-pss-sha256-verify", "utf-8", pssSigned.Length, warmup, iters, hash, () =>
            {
                using VerifiedXmlSelection v = XmlEnvelopedSignature.Verify(pssSigned, docRootTarget, rsaTrust, pssVerOpts);
            }));

            // ECDH-ES + HKDF-SHA256 + AES-256-KW + AES-256-GCM
            var ecdhEncOpts = new XmlEncryptionOptions
            {
                Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1,
                ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes256Gcm,
                KeyManagementAlgorithm = XmlKeyManagementAlgorithm.EcdhEsHkdfSha256Aes256KeyWrap,
                Limits = limits,
            };
            var ecdhDecOpts = new XmlDecryptionOptions { Profile = XmlEncryptionProfile.Aes256GcmEcdhEsHkdfV1, Limits = limits };
            byte[] ecdhEnc = XmlEncryption.Encrypt(utf8, docRootTarget, XmlEncryptionMode.Element, ecdhRecipient, ecdhEncOpts);
            results.Add(Measure("modern-955", $"ecdh-es-hkdf-{label}", "stx-ecdh-es-hkdf-encrypt", "utf-8", ecdhEnc.Length, warmup, iters, hash, () =>
            {
                _ = XmlEncryption.Encrypt(utf8, docRootTarget, XmlEncryptionMode.Element, ecdhRecipient, ecdhEncOpts);
            }));
            results.Add(Measure("modern-955", $"ecdh-es-hkdf-{label}", "stx-ecdh-es-hkdf-decrypt", "utf-8", ecdhEnc.Length, warmup, iters, hash, () =>
            {
                using DecryptedXmlResult d = XmlEncryption.Decrypt(ecdhEnc, encDataRootTarget, ecdhResolver, ecdhDecOpts);
            }));

            // Keep c14nCommentsOpts referenced only in debug-free path
            _ = c14nCommentsOpts;
            CompactHeap();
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
        internal void Reset() => _pos = 0;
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
