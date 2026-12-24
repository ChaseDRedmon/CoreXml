using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Serialization;
using CoreXml.XPath;
using Xunit;

namespace CoreXml.Cryptography.Tests;

public sealed class CveHardeningBatch2Tests
{
    private sealed class PermissiveCandidateTrustPolicy(IReadOnlyList<X509Certificate2> certs) : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint untrustedHint) => certs;

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits) =>
            XmlTrustDecision.Trusted(new XmlVerifiedSigner(
                verifiedCertificate.Subject,
                verifiedCertificate.Thumbprint,
                new DateTimeOffset(verifiedCertificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(verifiedCertificate.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
    }

    private sealed class DummyDtdResolver : IXmlExternalResourceResolver
    {
        public XmlExternalResource? Resolve(XmlExternalResourceRequest request) => null;
        public ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default) => default;
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    [Theory]
    [InlineData("<root xmlns=\"relative/ns\"/>")]
    [InlineData("<root xmlns:p=\"../spoof\"><p:child/></root>")]
    [InlineData("<root xmlns=\"/abs/path\"/>")]
    [InlineData("<root xmlns=\":noscheme\"/>")]
    [InlineData("<root xmlns=\"1bad:ns\"/>")]
    [InlineData("<root xmlns=\"http\"/>")]
    [InlineData("<root xmlns=\" http://example.invalid\"/>")]
    public void Issue1272_RelativeNamespaceUri_FailsClosedInPreflightAndAllCanonicalizers(string xml)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        XmlSecurityException preEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(utf8, XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, preEx.FailureKind);
        Assert.Equal("CXML_SEC_RELATIVE_NAMESPACE_URI", preEx.FailureCode);

        foreach (XmlCanonicalizationAlgorithm alg in new[]
        {
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        })
        {
            XmlSecurityException c14nEx = Assert.Throws<XmlSecurityException>(() =>
                Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, new XmlCanonicalizationOptions { Algorithm = alg }));
            Assert.Equal(XmlSecurityFailureKind.InvalidInput, c14nEx.FailureKind);
            Assert.Equal("CXML_SEC_RELATIVE_NAMESPACE_URI", c14nEx.FailureCode);
        }
    }

    [Fact]
    public void Issue1272_EmptyDefaultUnbindingAndValidAbsoluteSchemes_Succeed()
    {
        const string xml = "<root xmlns=\"http://example.invalid/a\" xmlns:u=\"urn:test:1\" xmlns:c=\"custom+scheme-1.0:v\"><child xmlns=\"\"/></root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        _ = XmlSecurityPreflight.Analyze(utf8, XmlTargetSelector.WholeDocument);
        byte[] canon = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
        });
        Assert.Contains("xmlns=\"\"", Encoding.UTF8.GetString(canon), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<?xml version=\"1.1\"?><root/>")]
    [InlineData("<?xml version='1.1' encoding='UTF-8'?><root/>")]
    [InlineData("<?xml version=\"1.2\"?><root/>")]
    public void Issue1284_Non10XmlDeclaration_FailsClosedInPreflightCanonicalizerAndDecryption(string xml)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        XmlSecurityException preEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(utf8, XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, preEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_XML_VERSION", preEx.FailureCode);

        XmlSecurityException c14nEx = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, c14nEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_XML_VERSION", c14nEx.FailureCode);

        // Multi-segment ReadOnlySequence path
        var first = new Segment(utf8.AsMemory(0, 12));
        Segment last = first.Append(utf8.AsMemory(12));
        var seq = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        XmlSecurityException seqEx = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeToUtf8Bytes(seq));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, seqEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_XML_VERSION", seqEx.FailureCode);

        // XML 1.0 declaration remains accepted
        byte[] v10 = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?><root/>");
        _ = XmlSecurityPreflight.Analyze(v10, XmlTargetSelector.WholeDocument);
        Assert.Equal("<root></root>", Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(v10)));

        // Direct Utf8XmlReader entry points: ParseDetachedEncryptedDataDescriptors and XmlKeyInfoMatcher.ParseKeyInfo
        byte[] v11Detached = Encoding.UTF8.GetBytes("""<?xml version="1.1"?><xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#"/>""");
        XmlSecurityException detachedVerEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(v11Detached));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, detachedVerEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_XML_VERSION", detachedVerEx.FailureCode);

        byte[] relNsDetached = Encoding.UTF8.GetBytes("""<xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#" xmlns:bad="relative/ns"/>""");
        XmlSecurityException detachedRelEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.ParseDetachedEncryptedDataDescriptors(relNsDetached));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, detachedRelEx.FailureKind);
        Assert.Equal("CXML_SEC_RELATIVE_NAMESPACE_URI", detachedRelEx.FailureCode);

        byte[] v11KeyInfo = Encoding.UTF8.GetBytes("""<?xml version="1.1"?><ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><ds:KeyName>k</ds:KeyName></ds:KeyInfo>""");
        XmlSecurityException keyInfoVerEx = Assert.Throws<XmlSecurityException>(() =>
            XmlKeyInfoMatcher.ParseKeyInfo(v11KeyInfo));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, keyInfoVerEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_XML_VERSION", keyInfoVerEx.FailureCode);
    }

    [Fact]
    public void Issue1284_EncryptedXml11Plaintext_FailsClosedPostAuth()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateRsaCert(rsa, "CN=enc-v11.invalid");

        // Craft an authentic AES-256-GCM ciphertext containing <?xml version="1.1"?><Secret/> inside a whole-document EncryptedData
        byte[] cek = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plaintext11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><Secret/>");
        byte[] ct = new byte[plaintext11.Length];
        byte[] tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16))
            gcm.Encrypt(nonce, plaintext11, ct, tag);

        byte[] combined = [.. nonce, .. ct, .. tag];
        byte[] wrappedCek = rsa.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);
        string encXml = $"""
            <xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#" Type="http://www.w3.org/2001/04/xmlenc#Element">
              <xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>
              <ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">
                <xenc:EncryptedKey>
                  <xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#rsa-oaep">
                    <ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>
                    <xenc11:MGF xmlns:xenc11="http://www.w3.org/2009/xmlenc11#" Algorithm="http://www.w3.org/2009/xmlenc11#mgf1sha256"/>
                  </xenc:EncryptionMethod>
                  <xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wrappedCek)}</xenc:CipherValue></xenc:CipherData>
                </xenc:EncryptedKey>
              </ds:KeyInfo>
              <xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(combined)}</xenc:CipherValue></xenc:CipherData>
            </xenc:EncryptedData>
            """;

        StaticRsaDecryptionKeyResolver resolver = StaticRsaDecryptionKeyResolver.FromRsa(rsa, "k1", cert);
        XmlSecurityException ex = Assert.Throws<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(encXml), XmlTargetSelector.WholeDocument, resolver));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, ex.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_XML_VERSION", ex.FailureCode);
    }

    [Fact]
    public void Issue1277_LimitsClamps_AndInclusiveC14nShadowingAndBudgetCharging()
    {
        var defaults = new XmlSecurityLimits();
        Assert.Equal(16, defaults.MaxCandidateVerificationAttempts);

        _ = new XmlSecurityLimits { MaxDepth = 1, MaxNamespaceBindings = 1, MaxCandidateVerificationAttempts = 1 };
        _ = new XmlSecurityLimits { MaxDepth = 1024, MaxNamespaceBindings = 1024, MaxCandidateVerificationAttempts = 256 };

        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSecurityLimits { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSecurityLimits { MaxDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSecurityLimits { MaxNamespaceBindings = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSecurityLimits { MaxNamespaceBindings = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSecurityLimits { MaxCandidateVerificationAttempts = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlSecurityLimits { MaxCandidateVerificationAttempts = 257 });

        // Inclusive C14N shadow/unshadow correctness across nested scopes:
        const string shadowXml = "<r xmlns:a=\"urn:1\" xmlns:b=\"urn:b\"><m xmlns:a=\"urn:2\"><leaf/></m><sib/></r>";
        string shadowCanon = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(shadowXml),
            new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments }));
        Assert.Equal("<r xmlns:a=\"urn:1\" xmlns:b=\"urn:b\"><m xmlns:a=\"urn:2\"><leaf></leaf></m><sib></sib></r>", shadowCanon);

        // Inclusive C14N with many inherited namespaces on masked XPathFilter2 subset must charge scan work even when nsToEmit <= 1:
        var sb = new StringBuilder();
        sb.Append("<r");
        for (int i = 0; i < 60; i++)
            sb.Append(CultureInfo.InvariantCulture, $" xmlns:n{i}=\"urn:n{i}\"");
        sb.Append('>');
        for (int i = 0; i < 60; i++)
            sb.Append("<c/>");
        sb.Append("</r>");
        byte[] wideXml = Encoding.UTF8.GetBytes(sb.ToString());

        // Whole-document contiguous Inclusive C14N succeeds rapidly on the contiguous-child fast path:
        byte[] wholeOut = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(wideXml, new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            Limits = new XmlSecurityLimits { MaxNamespaceBindings = 64, MaxAggregateWorkUnits = 10_000 },
        });
        Assert.True(wholeOut.Length > 0);

        // Masked subset selecting only <c> children (omitting <r>) charges per-element namespace scan work and enforces tight work budget:
        var filters = new[] { new XmlDsigXPathFilter(XmlDsigXPathFilterOperation.Intersect, "//c") };
        XmlSecurityException workEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(
                wideXml,
                filters,
                new XmlCanonicalizationOptions
                {
                    Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
                    Limits = new XmlSecurityLimits { MaxNamespaceBindings = 64, MaxAggregateWorkUnits = 4_000 },
                }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, workEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_WORK_UNITS", workEx.FailureCode);
    }

    [Fact]
    public async Task Issue1277_MultiReferenceVerification_EnforcesSharedCumulativeCanonicalBudget()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateRsaCert(rsa, "CN=multi-budget.invalid");
        byte[] part1 = Encoding.UTF8.GetBytes($"<PartA xmlns=\"urn:test:p\">{new string('A', 2000)}</PartA>");
        byte[] part2 = Encoding.UTF8.GetBytes($"<PartB xmlns=\"urn:test:p\">{new string('B', 2000)}</PartB>");
        byte[] part3 = Encoding.UTF8.GetBytes($"<PartC xmlns=\"urn:test:p\">{new string('C', 2000)}</PartC>");

        var multiProfile = new XmlSignatureProfile(
            "stx-detached-multibudget/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [],
            XmlIdAttributeRule.Id,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: false,
            allowMultipleReferences: true,
            allowDetachedReferences: true);

        XmlDetachedResource[] signResources =
        [
            XmlDetachedResource.FromXml("part1.xml", part1),
            XmlDetachedResource.FromXml("part2.xml", part2),
            XmlDetachedResource.FromXml("part3.xml", part3),
        ];

        byte[] signed = await XmlStreamingSignature.SignDetachedAsync(
            signResources,
            XmlSigningCredentials.FromRsa(rsa, cert),
            new XmlSigningOptions { Profile = multiProfile });

        XmlExpectedReference[] expected =
        [
            XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromXml("part1.xml", part1)),
            XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromXml("part2.xml", part2)),
            XmlExpectedReference.ForDetachedResource(XmlDetachedResource.FromXml("part3.xml", part3)),
        ];
        var policy = new PinnedCertificateTrustPolicy([cert]);

        // Generous budget succeeds (SignedInfo ~1200 B + 3 * ~2040 B = ~7320 B).
        using (VerifiedXmlSignatureBundle ok = XmlStreamingSignature.VerifyMultiReference(
            signed,
            expected,
            expectedSignatureParent: null,
            policy,
            new XmlVerificationOptions { Profile = multiProfile, Limits = new XmlSecurityLimits { MaxExpandedCanonicalBytes = 16384 } }))
        {
            Assert.Equal(3, ok.References.Count);
        }

        // Tight cumulative budget: comfortably larger than outer signature (~2700 B) and any single detached part (~2040 B),
        // so outer preflight passes, while cumulative C14N across SignedInfo + all 3 parts (~7320 B > 5000 B) fails closed!
        var tightOpts = new XmlVerificationOptions
        {
            Profile = multiProfile,
            Limits = new XmlSecurityLimits { MaxExpandedCanonicalBytes = 5000 },
        };

        XmlSecurityException syncEx = Assert.Throws<XmlSecurityException>(() =>
            XmlStreamingSignature.VerifyMultiReference(signed, expected, expectedSignatureParent: null, policy, tightOpts));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, syncEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_CANONICAL_BYTES", syncEx.FailureCode);

        XmlSecurityException asyncEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(signed, expected, expectedSignatureParent: null, policy, tightOpts));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, asyncEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_CANONICAL_BYTES", asyncEx.FailureCode);
    }

    [Fact]
    public void Issue1270_CandidateVerificationAttemptsCap_AndAlgorithmPreFiltering()
    {
        var disposables = new List<IDisposable>();
        try
        {
            // 5 trusted RSA certs + 1 untrusted RSA signer
            var trustedRsaCerts = new List<X509Certificate2>();
            for (int i = 0; i < 5; i++)
            {
                RSA r = RSA.Create(2048);
                X509Certificate2 c = CreateRsaCert(r, $"CN=rsa-{i}.invalid");
                disposables.Add(r);
                disposables.Add(c);
                trustedRsaCerts.Add(c);
            }

            RSA untrustedRsa = RSA.Create(2048);
            X509Certificate2 untrustedCert = CreateRsaCert(untrustedRsa, "CN=attacker.invalid");
            disposables.Add(untrustedRsa);
            disposables.Add(untrustedCert);

            byte[] forgedEnveloped = XmlEnvelopedSignature.Sign(
                "<Doc xmlns=\"urn:test:d\"><Val>1</Val></Doc>"u8,
                XmlTargetSelector.WholeDocument,
                XmlSigningCredentials.FromRsa(untrustedRsa, untrustedCert),
                new XmlSigningOptions { IncludeKeyInfoCertificate = false });

            var fiveRsaPolicy = new PinnedCertificateTrustPolicy(trustedRsaCerts);
            XmlSecurityException capEx = Assert.Throws<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(
                    forgedEnveloped,
                    XmlTargetSelector.WholeDocument,
                    fiveRsaPolicy,
                    new XmlVerificationOptions
                    {
                        Limits = new XmlSecurityLimits { MaxCandidateVerificationAttempts = 3 },
                    }));
            Assert.Equal(XmlSecurityFailureKind.LimitExceeded, capEx.FailureKind);
            Assert.Equal("CXML_SEC_CANDIDATE_KEY_LIMIT", capEx.FailureCode);

            // Algorithm pre-filtering: 4 ECDSA certs before 1 matching RSA cert succeeds with MaxCandidateVerificationAttempts = 1.
            var mixedCerts = new List<X509Certificate2>();
            for (int i = 0; i < 4; i++)
            {
                ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                X509Certificate2 ecCert = CreateEcdsaCert(ec, $"CN=ec-{i}.invalid");
                disposables.Add(ec);
                disposables.Add(ecCert);
                mixedCerts.Add(ecCert);
            }
            RSA goodRsa = RSA.Create(2048);
            X509Certificate2 goodCert = CreateRsaCert(goodRsa, "CN=good-rsa.invalid");
            disposables.Add(goodRsa);
            disposables.Add(goodCert);
            mixedCerts.Add(goodCert);

            byte[] validEnveloped = XmlEnvelopedSignature.Sign(
                "<Doc xmlns=\"urn:test:d\"><Val>2</Val></Doc>"u8,
                XmlTargetSelector.WholeDocument,
                XmlSigningCredentials.FromRsa(goodRsa, goodCert),
                new XmlSigningOptions { IncludeKeyInfoCertificate = false });

            var mixedPolicy = new PinnedCertificateTrustPolicy(mixedCerts);
            using (VerifiedXmlSelection sel = XmlEnvelopedSignature.Verify(
                validEnveloped,
                XmlTargetSelector.WholeDocument,
                mixedPolicy,
                new XmlVerificationOptions
                {
                    Limits = new XmlSecurityLimits { MaxCandidateVerificationAttempts = 1 },
                }))
            {
                Assert.Contains("good-rsa.invalid", sel.Signer.Subject, StringComparison.Ordinal);
            }

            // Permissive custom policy returns all 5 certs as trusted; IsCertificateKeyCompatibleWithBuiltInAlgorithm still skips the 4 ECDSA certs before spending the 1 RSA attempt.
            var permissiveMixedPolicy = new PermissiveCandidateTrustPolicy(mixedCerts);
            using (VerifiedXmlSelection selPermissive = XmlEnvelopedSignature.Verify(
                validEnveloped,
                XmlTargetSelector.WholeDocument,
                permissiveMixedPolicy,
                new XmlVerificationOptions
                {
                    Limits = new XmlSecurityLimits { MaxCandidateVerificationAttempts = 1 },
                }))
            {
                Assert.Contains("good-rsa.invalid", selPermissive.Signer.Subject, StringComparison.Ordinal);
            }
        }
        finally
        {
            foreach (IDisposable d in disposables)
                d.Dispose();
        }
    }

    [Fact]
    public void Issue1279_VerifiedAndDecryptedDeserialize_ProhibitAllowDtdAndExternalDtdResolver()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateRsaCert(rsa, "CN=dtd-guard.invalid");
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(
            new SignedOrderDto { Id = "o1", Customer = "Alice", Amount = 10.50m, Notes = "ok" },
            SignedOrderXmlContext.Default);

        byte[] signed = XmlEnvelopedSignature.Sign(xml, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromRsa(rsa, cert));
        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, XmlTargetSelector.WholeDocument, new PinnedCertificateTrustPolicy([cert]));

        var allowDtdOpts = new XmlSerializerOptions { AllowDtd = true };
        var extResolverOpts = new XmlSerializerOptions { ExternalDtdResolver = new DummyDtdResolver() };
        var allowDtdCtx = new SignedOrderXmlContext(new XmlSerializerOptions { AllowDtd = true });
        var extResolverCtx = new SignedOrderXmlContext(new XmlSerializerOptions { ExternalDtdResolver = new DummyDtdResolver() });

        Assert.Throws<NotSupportedException>(() => verified.Deserialize<SignedOrderDto>(allowDtdOpts));
        Assert.Throws<NotSupportedException>(() => verified.Deserialize<SignedOrderDto>(extResolverOpts));
        Assert.Throws<NotSupportedException>(() => verified.Deserialize<SignedOrderDto>(SignedOrderXmlContext.Default.SignedOrderDto, allowDtdOpts));
        Assert.Throws<NotSupportedException>(() => verified.Deserialize<SignedOrderDto>(SignedOrderXmlContext.Default.SignedOrderDto, extResolverOpts));
        Assert.Throws<NotSupportedException>(() => verified.Deserialize<SignedOrderDto>(allowDtdCtx));
        Assert.Throws<NotSupportedException>(() => verified.Deserialize<SignedOrderDto>(extResolverCtx));

        SignedOrderDto? okSigned = verified.Deserialize<SignedOrderDto>(new SignedOrderXmlContext());
        Assert.NotNull(okSigned);
        Assert.Equal("Alice", okSigned.Customer);

        byte[] encrypted = XmlEncryption.Encrypt(xml, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, XmlEncryptionRecipient.FromCertificate(cert));
        using DecryptedXmlResult decrypted = XmlEncryption.Decrypt(encrypted, XmlTargetSelector.WholeDocument, StaticRsaDecryptionKeyResolver.FromRsa(rsa, "k1", cert));

        Assert.Throws<NotSupportedException>(() => decrypted.DeserializeDecrypted<SignedOrderDto>(allowDtdOpts));
        Assert.Throws<NotSupportedException>(() => decrypted.DeserializeDecrypted<SignedOrderDto>(extResolverOpts));
        Assert.Throws<NotSupportedException>(() => decrypted.DeserializeDecrypted<SignedOrderDto>(allowDtdCtx));
        Assert.Throws<NotSupportedException>(() => decrypted.DeserializeDecrypted<SignedOrderDto>(extResolverCtx));

        SignedOrderDto? okDecrypted = decrypted.DeserializeDecrypted<SignedOrderDto>(new SignedOrderXmlContext());
        Assert.NotNull(okDecrypted);
        Assert.Equal("Alice", okDecrypted.Customer);
    }

    [Fact]
    public void Issue1287_DetachedBinaryResults_ThrowObjectDisposedAfterDispose()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateRsaCert(rsa, "CN=detached-dispose.invalid");
        byte[] payload = "secret-detached-binary"u8.ToArray();

        DetachedEncryptedBinaryResult enc = XmlEncryption.EncryptDetachedBinary(
            payload,
            "cid:part1",
            "http://www.w3.org/2001/04/xmlenc#Content",
            XmlEncryptionRecipient.FromCertificate(cert));
        byte[] descriptorXml = enc.ToEncryptedDataXmlUtf8Bytes();
        byte[] cipherBytes = enc.ToCipherPayloadBytes();
        enc.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = enc.EncryptedDataXmlUtf8);
        Assert.Throws<ObjectDisposedException>(() => _ = enc.CipherPayload);

        IReadOnlyList<DetachedEncryptedDataDescriptor> descs = XmlEncryption.ParseDetachedEncryptedDataDescriptors(descriptorXml);
        DetachedEncryptedDataDescriptor desc = Assert.Single(descs);
        DetachedDecryptedBinaryResult dec = XmlEncryption.DecryptDetachedBinary(
            cipherBytes,
            desc,
            StaticRsaDecryptionKeyResolver.FromRsa(rsa, "k1", cert));
        Assert.Equal(payload, dec.ToArray());
        dec.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = dec.Plaintext);
        Assert.Throws<ObjectDisposedException>(() => _ = dec.Length);
        Assert.Throws<ObjectDisposedException>(() => _ = dec.ToArray());
    }

    private static X509Certificate2 CreateRsaCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static X509Certificate2 CreateEcdsaCert(ECDsa ecdsa, string subject)
    {
        var req = new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }
}
