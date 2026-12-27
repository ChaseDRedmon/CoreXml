using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

/// <summary>
/// Release qualification suite for P16.11 (#691): deterministic W3C C14N/XMLDSig/XMLEnc
/// vectors, explicit unsupported-case fail-closed separation, and bounded deterministic
/// fuzzing across preflight, canonicalization, enveloped/streaming signatures, and encryption.
/// </summary>
public sealed class SecurityQualificationTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly PinnedCertificateTrustPolicy _trustPolicy;
    private readonly XmlEncryptionRecipient _recipient;
    private readonly StaticRsaDecryptionKeyResolver _decryptionResolver;

    public SecurityQualificationTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=p16-qual.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _trustPolicy = new PinnedCertificateTrustPolicy([_cert], requireDigitalSignatureKeyUsage: true);
        _recipient = XmlEncryptionRecipient.FromCertificate(_cert, keyName: "qual-key-1");
        _decryptionResolver = StaticRsaDecryptionKeyResolver.FromRsa(_rsa, "qual-key-1", _cert);
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    [Test]
    public void W3cExcC14n_SpecVectors_MatchCanonicalBytesAndSha256()
    {
        // W3C Exc-C14N 1.0 §2.2: only visibly utilized namespace declarations are emitted on subtree root
        // unless listed in InclusiveNamespaces PrefixList; attributes sorted by (namespaceUri, localName);
        // empty elements expanded; CRLF inside subtree text normalized to LF.
        const string xml =
            "<n0:Root xmlns:n0=\"http://a.example\" xmlns:n1=\"http://b.example\" xmlns:unused=\"http://unused.example\">\r\n" +
            "  <n1:Sub Id=\"target-1\" b:attr=\"2\" a:attr=\"1\" z=\"0\" xmlns:b=\"http://z.example\" xmlns:a=\"http://m.example\">line1\r\n<Empty/></n1:Sub>\r\n" +
            "</n0:Root>";

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        XmlTargetSelector targetSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Sub", "http://b.example"),
            XmlIdAttributeRule.Id,
            expectedAncestorPath: [new XmlExpandedName("Root", "http://a.example")]);

        byte[] canonical = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            utf8,
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = targetSelector,
            });

        const string expected =
            "<n1:Sub xmlns:a=\"http://m.example\" xmlns:b=\"http://z.example\" xmlns:n1=\"http://b.example\" Id=\"target-1\" z=\"0\" a:attr=\"1\" b:attr=\"2\">line1\n<Empty></Empty></n1:Sub>";

        Encoding.UTF8.GetString(canonical).ShouldBe(expected);

        byte[] streamedDigest = Utf8Canonicalizer.ComputeDigest(
            utf8,
            XmlDigestAlgorithm.Sha256,
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = targetSelector,
            });

        streamedDigest.ShouldBe(SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

        // InclusiveNamespaces PrefixList with unused prefix forces its declaration onto subtree root.
        byte[] withPrefixList = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            utf8,
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                TargetSelector = targetSelector,
                InclusiveNamespacePrefixes = ["unused"],
            });

        Encoding.UTF8.GetString(withPrefixList).ShouldContain("xmlns:unused=\"http://unused.example\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void UnsupportedCases_RemainDistinctFromPassedCases_AndFailClosed()
    {
        // 1. Canonical XML 1.1 with Exclusive C14N PrefixList fails closed (profile mismatch)
        var c14n11Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            Utf8Canonicalizer.ComputeDigest("<Doc/>"u8, XmlDigestAlgorithm.Sha256, new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                InclusiveNamespacePrefixes = ["p"],
            }));
        c14n11Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        XmlTargetSelector docSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Doc"),
            XmlIdAttributeRule.Id);

        // 2. Legacy RSA-SHA1 signature algorithm rejected in preflight & verify
        byte[] sha1Sig = Encoding.UTF8.GetBytes(
            "<Doc Id=\"d1\"><ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:SignedInfo>" +
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>" +
            "<ds:SignatureMethod Algorithm=\"http://www.w3.org/2000/09/xmldsig#rsa-sha1\"/>" +
            "<ds:Reference URI=\"#d1\"><ds:Transforms>" +
            "<ds:Transform Algorithm=\"http://www.w3.org/2000/09/xmldsig#enveloped-signature\"/>" +
            "<ds:Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>" +
            "</ds:Transforms><ds:DigestMethod Algorithm=\"http://www.w3.org/2000/09/xmldsig#sha1\"/>" +
            "<ds:DigestValue>AAAAAAAAAAAAAAAAAAAAAAAAAAA=</ds:DigestValue></ds:Reference>" +
            "</ds:SignedInfo><ds:SignatureValue>AAAA</ds:SignatureValue></ds:Signature></Doc>");

        var sigEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(sha1Sig, docSelector, _trustPolicy));
        sigEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 3. Forbidden XSLT transform rejected
        byte[] xsltSig = Encoding.UTF8.GetBytes(
            "<Doc Id=\"d1\"><ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:SignedInfo>" +
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>" +
            "<ds:SignatureMethod Algorithm=\"http://www.w3.org/2001/04/xmldsig-more#rsa-sha256\"/>" +
            "<ds:Reference URI=\"#d1\"><ds:Transforms>" +
            "<ds:Transform Algorithm=\"http://www.w3.org/TR/1999/REC-xslt-19991116\"/>" +
            "</ds:Transforms><ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<ds:DigestValue>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=</ds:DigestValue></ds:Reference>" +
            "</ds:SignedInfo><ds:SignatureValue>AAAA</ds:SignatureValue></ds:Signature></Doc>");

        var xsltEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(xsltSig, docSelector, _trustPolicy));
        (xsltEx.FailureKind is XmlSecurityFailureKind.UnsupportedAlgorithm or XmlSecurityFailureKind.ProfileMismatch).ShouldBeTrue();

        // 4a. Legacy AES-128-CBC content encryption rejected independently
        byte[] cbcEnc = Encoding.UTF8.GetBytes(
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"http://www.w3.org/2001/04/xmlenc#Element\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#aes128-cbc\"/>" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#rsa-oaep\">" +
            "<ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<xenc11:MGF xmlns:xenc11=\"http://www.w3.org/2009/xmlenc11#\" Algorithm=\"http://www.w3.org/2009/xmlenc11#mgf1sha256\"/>" +
            "</xenc:EncryptionMethod>" +
            "<xenc:CipherData><xenc:CipherValue>AAAA</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedKey></ds:KeyInfo>" +
            "<xenc:CipherData><xenc:CipherValue>AAAA</xenc:CipherValue></xenc:CipherData></xenc:EncryptedData>");

        var cbcEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(cbcEnc, XmlTargetSelector.WholeDocument, _decryptionResolver));
        cbcEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 4b. Legacy RSAES-PKCS1-v1_5 key transport rejected independently
        byte[] rsa15Enc = Encoding.UTF8.GetBytes(
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"http://www.w3.org/2001/04/xmlenc#Element\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#rsa-1_5\"/>" +
            "<xenc:CipherData><xenc:CipherValue>AAAA</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedKey></ds:KeyInfo>" +
            "<xenc:CipherData><xenc:CipherValue>AAAA</xenc:CipherValue></xenc:CipherData></xenc:EncryptedData>");

        var rsa15Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(rsa15Enc, XmlTargetSelector.WholeDocument, _decryptionResolver));
        rsa15Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 5. External http:// Reference URI rejected (no network access ever attempted)
        byte[] externalRef = Encoding.UTF8.GetBytes(
            "<Doc><ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:SignedInfo>" +
            "<ds:CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>" +
            "<ds:SignatureMethod Algorithm=\"http://www.w3.org/2001/04/xmldsig-more#rsa-sha256\"/>" +
            "<ds:Reference URI=\"http://127.0.0.1:1/forbidden.xml\">" +
            "<ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<ds:DigestValue>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=</ds:DigestValue></ds:Reference>" +
            "</ds:SignedInfo><ds:SignatureValue>AAAA</ds:SignatureValue></ds:Signature></Doc>");

        var extEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(externalRef, XmlTargetSelector.WholeDocument, XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1));
        extEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 6. DTD / entity expansion rejected immediately
        byte[] dtdXml = Encoding.UTF8.GetBytes(
            "<!DOCTYPE doc [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><doc>&xxe;</doc>");
        var dtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(dtdXml, XmlTargetSelector.WholeDocument));
        dtdEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    [Test]
    public async Task BoundedDeterministicFuzzing_AllEntryPoints_TerminateSafelyWithNoLeaksOrCrashes()
    {
        const string secretSentinel = "P16-SECRET-CLINICAL-SENTINEL-987654321";
        byte[] basePlaintext = Encoding.UTF8.GetBytes(
            $"<Record xmlns=\"urn:example:qual\" Id=\"rec-1\"><Data>{secretSentinel}</Data><Item code=\"A\">value</Item></Record>");

        XmlTargetSelector recordSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Record", "urn:example:qual"),
            XmlIdAttributeRule.Id);

        XmlSigningCredentials signingCreds = XmlSigningCredentials.FromRsa(_rsa, _cert);
        byte[] validSigned = XmlEnvelopedSignature.Sign(
            basePlaintext,
            recordSelector,
            signingCreds);

        byte[] expectedEnvelopedCanonical;
        using (VerifiedXmlSelection baselineVerified = XmlEnvelopedSignature.Verify(validSigned, recordSelector, _trustPolicy))
        {
            expectedEnvelopedCanonical = baselineVerified.ToUtf8Bytes();
        }

        byte[] validEncrypted = XmlEncryption.Encrypt(
            basePlaintext,
            XmlTargetSelector.WholeDocument,
            XmlEncryptionMode.Element,
            _recipient);

        byte[] validEnveloping = XmlStreamingSignature.SignEnvelopingXml(
            basePlaintext,
            "obj-1",
            signingCreds);

        byte[] expectedEnvelopingCanonical;
        using (VerifiedXmlSignatureBundle baselineBundle = await XmlStreamingSignature.VerifyEnvelopingAsync(
                   validEnveloping,
                   "obj-1",
                   XmlEnvelopingObjectKind.CanonicalizedXml,
                   _trustPolicy))
        {
            expectedEnvelopingCanonical = baselineBundle.References[0].XmlSelection!.ToUtf8Bytes();
        }

        var rng = new Random(20261216);
        var limits = new XmlSecurityLimits
        {
            MaxInputBytes = 64 * 1024,
            MaxDepth = 32,
            MaxAttributesPerElement = 32,
            MaxReferences = 4,
            MaxDecodedBase64Bytes = 32 * 1024,
        };
        var verifyOptions = new XmlVerificationOptions { Limits = limits };
        var decOptions = new XmlDecryptionOptions { Limits = limits };
        var c14nOptions = new XmlCanonicalizationOptions { Limits = limits };

        long heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        int mutatedSigAccepted = 0;
        int mutatedDecAccepted = 0;
        int mutatedEnvelopingAccepted = 0;

        // 1. Mutated enveloped signatures (120 deterministic cases: bit flips, truncations, splices, injections)
        for (int i = 0; i < 120; i++)
        {
            byte[] mutated = MutateDeterministically(validSigned, rng, i);
            byte[] snapshot = (byte[])mutated.Clone();

            try
            {
                using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
                    mutated,
                    recordSelector,
                    _trustPolicy,
                    verifyOptions);
                // Any mutation that still verifies MUST yield the exact byte-for-byte original canonical payload.
                verified.ToUtf8Bytes().ShouldBe(expectedEnvelopedCanonical);
                mutatedSigAccepted++;
            }
            catch (XmlSecurityException)
            {
                // Expected fail-closed outcome.
            }

            mutated.ShouldBe(snapshot);
        }

        // Under Exc-C14N without comments, a few random comment injections or unsigned <KeyInfo> byte mutations
        // can legally verify while producing the exact byte-for-byte original canonical payload asserted above.
        (mutatedSigAccepted <= 10).ShouldBeTrue($"Expected nearly all mutated enveloped signatures to fail, but {mutatedSigAccepted} succeeded.");

        // 2. Mutated encrypted XML (120 deterministic cases: exact plaintext equality or zero leakage)
        for (int i = 0; i < 120; i++)
        {
            byte[] mutated = MutateDeterministically(validEncrypted, rng, i);
            byte[] snapshot = (byte[])mutated.Clone();

            try
            {
                using DecryptedXmlResult dec = XmlEncryption.Decrypt(
                    mutated,
                    XmlTargetSelector.WholeDocument,
                    _decryptionResolver,
                    decOptions);
                dec.ToDecryptedUtf8Bytes().ShouldBe(basePlaintext);
                mutatedDecAccepted++;
            }
            catch (XmlSecurityException ex)
            {
                // Full exception string (type, message, inner details) must never leak plaintext.
                ex.ToString().ShouldNotContain(secretSentinel,Shouldly.Case.Sensitive);
            }

            mutated.ShouldBe(snapshot);
        }

        // Whole-document mutations may hit unauthenticated KeyInfo/X509Certificate hint bytes;
        // every accepted case above already proved exact byte-for-byte basePlaintext equality.
        (mutatedDecAccepted < 30).ShouldBeTrue($"Expected most mutated encrypted payloads to fail, but {mutatedDecAccepted} succeeded.");

        // 2b. Targeted ciphertext/wrapped-key mutations inside <xenc:CipherValue> MUST fail closed 100% of the time (0 accepted).
        string encXmlText = Encoding.UTF8.GetString(validEncrypted);
        int cvStart = encXmlText.LastIndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + "<xenc:CipherValue>".Length;
        int cvEnd = encXmlText.LastIndexOf("</xenc:CipherValue>", StringComparison.Ordinal);
        (cvStart > 0 && cvEnd > cvStart).ShouldBeTrue();
        for (int i = 0; i < 40; i++)
        {
            byte[] copy = (byte[])validEncrypted.Clone();
            int pos = cvStart + rng.Next(cvEnd - cvStart);
            copy[pos] = copy[pos] == (byte)'A' ? (byte)'B' : (byte)'A';
            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(copy, XmlTargetSelector.WholeDocument, _decryptionResolver, decOptions));
            ex.ToString().ShouldNotContain(secretSentinel,Shouldly.Case.Sensitive);
        }

        // 3. Mutated enveloping signatures through async verification path (60 deterministic cases)
        for (int i = 0; i < 60; i++)
        {
            byte[] mutated = MutateDeterministically(validEnveloping, rng, i);
            byte[] snapshot = (byte[])mutated.Clone();

            try
            {
                using VerifiedXmlSignatureBundle verified = await XmlStreamingSignature.VerifyEnvelopingAsync(
                    mutated,
                    "obj-1",
                    XmlEnvelopingObjectKind.CanonicalizedXml,
                    _trustPolicy,
                    verifyOptions);
                verified.References.ShouldHaveSingleItem();
                verified.References[0].XmlSelection!.ToUtf8Bytes().ShouldBe(expectedEnvelopingCanonical);
                mutatedEnvelopingAccepted++;
            }
            catch (XmlSecurityException)
            {
                // Expected fail-closed outcome.
            }

            mutated.ShouldBe(snapshot);
        }

        (mutatedEnvelopingAccepted <= 5).ShouldBeTrue($"Expected nearly all mutated enveloping signatures to fail, but {mutatedEnvelopingAccepted} succeeded.");

        // 4. Deterministic limit/UTF-8 violations MUST throw; random hostile bytes must terminate cleanly
        for (int i = 0; i < 100; i++)
        {
            byte[] junk = GenerateHostileBytes(rng, i);
            if (i % 4 is 0 or 1 or 2)
            {
                // Depth > 32, attributes > 32, and invalid UTF-8 sequences MUST fail closed deterministically.
                ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                    XmlSecurityPreflight.Analyze(junk, XmlTargetSelector.WholeDocument, limits: limits));
                ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                    Utf8Canonicalizer.ComputeDigest(junk, XmlDigestAlgorithm.Sha256, c14nOptions));
            }
            else
            {
                try
                {
                    _ = XmlSecurityPreflight.Analyze(junk, XmlTargetSelector.WholeDocument, limits: limits);
                }
                catch (XmlSecurityException)
                {
                    // Expected.
                }

                try
                {
                    _ = Utf8Canonicalizer.ComputeDigest(junk, XmlDigestAlgorithm.Sha256, c14nOptions);
                }
                catch (XmlSecurityException)
                {
                    // Expected.
                }
            }
        }

        long heapAfter = GC.GetTotalMemory(forceFullCollection: true);
        long heapGrowthBytes = Math.Max(0, heapAfter - heapBefore);
        // Bounded memory check: 400 adversarial fuzz iterations must not retain > 16 MiB on the managed heap.
        (heapGrowthBytes < 16L * 1024 * 1024).ShouldBeTrue($"Unexpected heap retention after bounded fuzzing: {heapGrowthBytes} B");
    }

    private static byte[] MutateDeterministically(byte[] source, Random rng, int iteration)
    {
        int mode = iteration % 5;
        switch (mode)
        {
            case 0: // Single-byte bit flip
            {
                byte[] copy = (byte[])source.Clone();
                int idx = rng.Next(copy.Length);
                copy[idx] ^= (byte)(1 << rng.Next(8));
                return copy;
            }
            case 1: // Prefix truncation (EOF mid-document / mid-tag / mid-base64)
            {
                int cut = rng.Next(0, source.Length);
                byte[] copy = new byte[cut];
                Buffer.BlockCopy(source, 0, copy, 0, cut);
                return copy;
            }
            case 2: // Random byte overwrite slice
            {
                byte[] copy = (byte[])source.Clone();
                int start = rng.Next(copy.Length);
                int len = Math.Min(rng.Next(1, 24), copy.Length - start);
                rng.NextBytes(copy.AsSpan(start, len));
                return copy;
            }
            case 3: // XML structural injection (<!DOCTYPE, duplicate attribute, comment, or extra closing tag)
            {
                ReadOnlySpan<byte> payload = (iteration % 4) switch
                {
                    0 => "<!DOCTYPE x []>"u8,
                    1 => " Id=\"dup\""u8,
                    2 => "<!--injected-->"u8,
                    _ => "</Bogus>"u8,
                };
                int pos = rng.Next(0, source.Length);
                byte[] result = new byte[source.Length + payload.Length];
                Buffer.BlockCopy(source, 0, result, 0, pos);
                payload.CopyTo(result.AsSpan(pos));
                Buffer.BlockCopy(source, pos, result, pos + payload.Length, source.Length - pos);
                return result;
            }
            default: // Trailing garbage bytes
            {
                int extra = rng.Next(1, 32);
                byte[] result = new byte[source.Length + extra];
                Buffer.BlockCopy(source, 0, result, 0, source.Length);
                rng.NextBytes(result.AsSpan(source.Length, extra));
                return result;
            }
        }
    }

    private static byte[] GenerateHostileBytes(Random rng, int iteration)
    {
        if (iteration % 4 == 0)
        {
            // Deeply nested open tags exceeding MaxDepth=32
            var sb = new StringBuilder(512);
            for (int d = 0; d < 45; d++) sb.Append("<a").Append(d).Append('>');
            for (int d = 44; d >= 0; d--) sb.Append("</a").Append(d).Append('>');
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        if (iteration % 4 == 1)
        {
            // Attribute flood exceeding MaxAttributesPerElement=32
            var sb = new StringBuilder(512);
            sb.Append("<Root");
            for (int a = 0; a < 45; a++) sb.Append(" a").Append(a).Append("=\"v\"");
            sb.Append("/>");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        if (iteration % 4 == 2)
        {
            // Invalid UTF-8 sequences inside element text/names
            return [0x3C, (byte)'R', 0x3E, 0xFF, 0xFE, 0xC0, 0xAF, 0x3C, (byte)'/', (byte)'R', 0x3E];
        }

        int length = rng.Next(0, 512);
        byte[] randomBytes = new byte[length];
        rng.NextBytes(randomBytes);
        return randomBytes;
    }

    [Test]
    public void EnvelopedAndStreamingSignatures_ThrowImmediately_WhenPreCanceled()
    {
        byte[] payload = "<Record xmlns=\"urn:example:qual\" Id=\"rec-1\"><Data>ok</Data></Record>"u8.ToArray();
        XmlTargetSelector recordSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Record", "urn:example:qual"),
            XmlIdAttributeRule.Id);
        XmlSigningCredentials signingCreds = XmlSigningCredentials.FromRsa(_rsa, _cert);
        byte[] validSigned = XmlEnvelopedSignature.Sign(payload, recordSelector, signingCreds);
        byte[] validEnveloping = XmlStreamingSignature.SignEnvelopingXml(payload, "obj-1", signingCreds);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CancellationToken ct = cts.Token;

        Should.Throw<OperationCanceledException>(() => XmlEnvelopedSignature.Sign(payload, recordSelector, signingCreds, cancellationToken: ct));
        Should.Throw<OperationCanceledException>(() => XmlEnvelopedSignature.Verify(validSigned, recordSelector, _trustPolicy, cancellationToken: ct));
        Should.Throw<OperationCanceledException>(() => XmlStreamingSignature.SignEnvelopingXml(payload, "obj-1", signingCreds, cancellationToken: ct));
        Should.Throw<OperationCanceledException>(() => XmlStreamingSignature.VerifyMultiReference(
            validEnveloping,
            [XmlExpectedReference.ForEnvelopingXmlObject("obj-1")],
            expectedSignatureParent: null,
            _trustPolicy,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopingRsaSha256ExcC14nV1 },
            ct));
        Should.Throw<OperationCanceledException>(() => XmlStreamingSignature.VerifyDetached(
            validEnveloping,
            [XmlDetachedResource.FromBinary("urn:example:bin", payload)],
            _trustPolicy,
            cancellationToken: ct));
    }
}
