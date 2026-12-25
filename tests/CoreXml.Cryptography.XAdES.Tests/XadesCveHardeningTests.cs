using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Dom;
using Xunit;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class XadesCveHardeningTests
{
    [Fact]
    public void XadesLimits_Clamps_Depth_Namespaces_UnsignedProps_And_CandidateAttempts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxNamespaceBindings = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxNamespaceBindings = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxUnsignedProperties = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxUnsignedProperties = 257 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxCandidateVerificationAttempts = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XadesLimits { MaxCandidateVerificationAttempts = 257 });

        var limits = new XadesLimits
        {
            MaxDepth = 1024,
            MaxNamespaceBindings = 1024,
            MaxUnsignedProperties = 256,
            MaxCandidateVerificationAttempts = 256,
        };
        Assert.Equal(1024, limits.MaxDepth);
        Assert.Equal(1024, limits.MaxNamespaceBindings);
        Assert.Equal(256, limits.MaxUnsignedProperties);
        Assert.Equal(256, limits.MaxCandidateVerificationAttempts);
    }

    [Fact]
    public async Task Verify_Populates_VerifiedTargetXmlUtf8_For_Enveloped_And_Enveloping_And_Empty_For_Detached()
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var trust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] payload = "<Invoice xmlns=\"urn:example:inv\"><Amount>42.00</Amount></Invoice>"u8.ToArray();

        // Enveloped
        byte[] enveloped = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloped,
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        XadesVerificationResult envRes = XadesVerifier.Verify(enveloped, trust);
        Assert.False(envRes.VerifiedTargetXmlUtf8.IsEmpty);
        string envTarget = Encoding.UTF8.GetString(envRes.VerifiedTargetXmlUtf8.Span);
        Assert.Contains("<Amount>42.00</Amount>", envTarget, StringComparison.Ordinal);
        Assert.DoesNotContain("SignatureValue", envTarget, StringComparison.Ordinal);

        // Enveloping
        byte[] enveloping = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloping,
            EnvelopingObjectId = "obj-target-1",
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        XadesVerificationResult egRes = XadesVerifier.Verify(enveloping, trust);
        Assert.False(egRes.VerifiedTargetXmlUtf8.IsEmpty);
        string egTarget = Encoding.UTF8.GetString(egRes.VerifiedTargetXmlUtf8.Span);
        Assert.Contains("Id=\"obj-target-1\"", egTarget, StringComparison.Ordinal);
        Assert.Contains("<Amount>42.00</Amount>", egTarget, StringComparison.Ordinal);

        // Detached
        byte[] detached = await XadesSigner.SignDetachedAsync("doc.bin", payload, XmlDetachedContentKind.BinaryOctets, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Detached,
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        XadesVerificationResult detRes = XadesVerifier.VerifyDetached(detached, "doc.bin", payload, XmlDetachedContentKind.BinaryOctets, trust);
        Assert.True(detRes.VerifiedTargetXmlUtf8.IsEmpty);
    }

    [Fact]
    public async Task Verify_Rejects_Extra_Unsigned_Object_Siblings_And_Extra_QpObject_Children()
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var trust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] payload = "<Document><Item>signed</Item></Document>"u8.ToArray();

        // Enveloping: inject extra unsigned <Object> BEFORE signed target object
        byte[] enveloping = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloping,
            EnvelopingObjectId = "obj-signed",
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        string envelopingXml = Encoding.UTF8.GetString(enveloping);
        string withExtraObj = envelopingXml.Replace(
            "<Object Id=\"obj-signed\">",
            "<Object><Document><Item>spoofed</Item></Document></Object><Object Id=\"obj-signed\">",
            StringComparison.Ordinal);
        XmlSecurityException ex1 = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withExtraObj), trust));
        Assert.Equal("CXML_XADES_UNEXPECTED_OBJECT", ex1.FailureCode);

        // Enveloped: inject extra unsigned <Object>
        byte[] enveloped = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloped,
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        string envelopedXml = Encoding.UTF8.GetString(enveloped);
        string envWithExtraObj = envelopedXml.Replace(
            "</Signature>",
            "<Object><Spoof/></Object></Signature>",
            StringComparison.Ordinal);
        XmlSecurityException ex2 = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(envWithExtraObj), trust));
        Assert.Equal("CXML_XADES_UNEXPECTED_OBJECT", ex2.FailureCode);

        // Extra child inside QualifyingProperties <ds:Object>
        string envWithExtraQpSibling = envelopedXml.Replace(
            "</xades:QualifyingProperties></Object>",
            "</xades:QualifyingProperties><Spoof/></Object>",
            StringComparison.Ordinal);
        XmlSecurityException ex3 = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(envWithExtraQpSibling), trust));
        Assert.Equal("CXML_XADES_UNEXPECTED_OBJECT_CHILD", ex3.FailureCode);
    }

    [Fact]
    public async Task Verify_Rejects_Unknown_And_Excess_UnsignedSignatureProperties()
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var trust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);
        byte[] payload = "<Doc><Value>1</Value></Doc>"u8.ToArray();

        byte[] signedT = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineT,
            Packaging = XadesPackaging.Enveloped,
            SigningTimeUtc = pki.BaseTimeUtc,
            TimestampClient = pki.CreateOfflineTsaClient(),
        });

        string xml = Encoding.UTF8.GetString(signedT);
        string withUnknown = xml.Replace(
            "</xades:UnsignedSignatureProperties>",
            "<xades:UnknownProperty>junk</xades:UnknownProperty></xades:UnsignedSignatureProperties>",
            StringComparison.Ordinal);

        XmlSecurityException unknownEx = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withUnknown), trust, new XadesVerificationOptions
            {
                TimestampTrustPolicy = tsaTrust,
                EvaluationTimeUtc = pki.BaseTimeUtc,
            }));
        Assert.Equal("CXML_XADES_UNEXPECTED_UNSIGNED_PROP", unknownEx.FailureCode);

        // Exceed MaxUnsignedProperties = 2 by adding duplicate SignatureTimeStamp copies
        int tsStart = xml.IndexOf("<xades:SignatureTimeStamp", StringComparison.Ordinal);
        int tsEnd = xml.IndexOf("</xades:SignatureTimeStamp>", StringComparison.Ordinal) + "</xades:SignatureTimeStamp>".Length;
        string tsElem = xml[tsStart..tsEnd];
        string withThree = xml.Insert(tsEnd, tsElem + tsElem);

        XmlSecurityException limitEx = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withThree), trust, new XadesVerificationOptions
            {
                TimestampTrustPolicy = tsaTrust,
                EvaluationTimeUtc = pki.BaseTimeUtc,
                Limits = new XadesLimits { MaxUnsignedProperties = 2 },
            }));
        Assert.Equal("CXML_XADES_LIMIT_UNSIGNED_PROPS", limitEx.FailureCode);
    }

    [Fact]
    public async Task Verify_Caps_CandidateVerificationAttempts_And_PreFilters_Incompatible_KeyTypes()
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        byte[] payload = "<Order><Id>100</Id></Order>"u8.ToArray();

        byte[] signed = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloped,
            IncludeKeyInfoCertificate = false,
            SigningTimeUtc = pki.BaseTimeUtc,
        });

        // 2 wrong RSA certs before valid RSA cert, with MaxCandidateVerificationAttempts = 2 -> fails with limit
        var rsaListExceedingCap = new PinnedCertificateTrustPolicy(
            [pki.OtherRsaCert, pki.TsaCert, pki.SignerRsaCert],
            enforceValidityWindow: false);
        XmlSecurityException capEx = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(signed, rsaListExceedingCap, new XadesVerificationOptions
            {
                Limits = new XadesLimits { MaxCandidateVerificationAttempts = 2 },
            }));
        Assert.Equal("CXML_XADES_CANDIDATE_KEY_LIMIT", capEx.FailureCode);

        // 2 ECDSA certs before valid RSA cert, with MaxCandidateVerificationAttempts = 1 -> ECDSA skipped by OID pre-filter, RSA succeeds!
        var mixedPolicy = new PinnedCertificateTrustPolicy(
            [pki.SignerEcdsaP256Cert, pki.SignerEcdsaP256Cert, pki.SignerRsaCert],
            enforceValidityWindow: false);
        XadesVerificationResult ok = XadesVerifier.Verify(signed, mixedPolicy, new XadesVerificationOptions
        {
            Limits = new XadesLimits { MaxCandidateVerificationAttempts = 1 },
        });
        Assert.True(ok.IsValid);
    }

    [Fact]
    public async Task Verify_BaselineLta_ExclusiveC14n_With_Ancestor_XmlLang_RoundTrips_Cleanly()
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var trust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        var tsaTrust = new PinnedCertificateTrustPolicy([pki.TsaCert], enforceValidityWindow: false);
        var revTrust = new PinnedCertificateTrustPolicy([pki.CaCert], enforceValidityWindow: false);
        byte[] payload = "<Contract xml:lang=\"en\" xml:space=\"preserve\" xml:base=\"https://example.invalid/docs/\"><Body>ok</Body></Contract>"u8.ToArray();

        byte[] lta = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Level = XadesLevel.BaselineLTA,
            Packaging = XadesPackaging.Enveloped,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            SigningTimeUtc = pki.BaseTimeUtc,
            TimestampClient = pki.CreateOfflineTsaClient(),
            RevocationProvider = pki.CreateOfflineRevocationProvider(includeCrl: true, includeOcsp: false),
        });

        XadesVerificationResult res = XadesVerifier.Verify(lta, trust, new XadesVerificationOptions
        {
            MinimumLevel = XadesLevel.BaselineLTA,
            TimestampTrustPolicy = tsaTrust,
            RevocationTrustPolicy = revTrust,
            EvaluationTimeUtc = pki.BaseTimeUtc,
        });
        Assert.Equal(XadesLevel.BaselineLTA, res.VerifiedLevel);
        Assert.False(res.VerifiedTargetXmlUtf8.IsEmpty);
    }

    [Fact]
    public async Task Verify_Enveloped_Rejects_Unexpected_CanonicalizationMethod_Children_And_Honors_InclusiveNamespaces()
    {
        using var pki = new SyntheticPki();
        var creds = XmlSigningCredentials.FromRsa(pki.SignerRsa, pki.SignerRsaCert);
        var trust = new PinnedCertificateTrustPolicy([pki.SignerRsaCert], enforceValidityWindow: false);
        byte[] payload = "<Root xmlns:ext=\"urn:example:ext\"><Data>ok</Data></Root>"u8.ToArray();

        byte[] signed = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloped,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            SigningTimeUtc = pki.BaseTimeUtc,
        });

        string xml = Encoding.UTF8.GetString(signed);
        // Injecting an InclusiveNamespaces PrefixList="ext" onto SignedInfo CanonicalizationMethod changes canonical SignedInfo -> signature mismatch
        string withInclusive = xml.Replace(
            "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\" />",
            "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"ext\" /></CanonicalizationMethod>",
            StringComparison.Ordinal);
        if (string.Equals(withInclusive, xml, StringComparison.Ordinal))
        {
            withInclusive = xml.Replace(
                "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>",
                "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"><ec:InclusiveNamespaces xmlns:ec=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"ext\"/></CanonicalizationMethod>",
                StringComparison.Ordinal);
        }
        Assert.NotEqual(xml, withInclusive, StringComparer.Ordinal);

        XmlSecurityException sigEx = Assert.Throws<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withInclusive), trust));
        Assert.Equal("CXML_XADES_SIGNATURE_INVALID", sigEx.FailureCode);
    }

    [Fact]
    public void WrapElementWithAncestorNamespaces_Respects_ExclusiveC14n_And_C14n11_XmlBase_Fixup()
    {
        // 1. Multi-level relative xml:base + xml:lang + xml:id (xml:id must NEVER be inherited; Exclusive C14N must NOT inherit any xml:*)
        byte[] relChainXml = "<Root xml:base=\"a/b/\" xml:lang=\"en\" xml:id=\"r1\"><Mid xml:base=\"c/d/\"><Child xml:base=\"e/f\">ok</Child></Mid></Root>"u8.ToArray();
        using (XmlDocument doc = XmlDocument.Parse(relChainXml))
        {
            XmlElementView child = doc.RootElement.EnumerateElements().Single().EnumerateElements().Single();

            string excWrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                relChainXml, child, XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments));
            Assert.DoesNotContain("xml:lang=", excWrapped, StringComparison.Ordinal);
            Assert.DoesNotContain("xml:id=", excWrapped, StringComparison.Ordinal);
            Assert.Contains("xml:base=\"e/f\"", excWrapped, StringComparison.Ordinal);

            string c14n11Wrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                relChainXml, child, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments));
            Assert.Contains("xml:lang=\"en\"", c14n11Wrapped, StringComparison.Ordinal);
            Assert.DoesNotContain("xml:id=", c14n11Wrapped, StringComparison.Ordinal);
            Assert.Contains("xml:base=\"a/b/c/d/e/f\"", c14n11Wrapped, StringComparison.Ordinal);
            Assert.DoesNotContain("xml:base=\"e/f\"", c14n11Wrapped, StringComparison.Ordinal);
        }

        // 2. Single ancestor xml:base with fragment and dot-segments normalized via XmlBaseUri.JoinC14n11
        byte[] singleFragXml = "<Root xml:base=\"http://example.invalid/a/b/../c#frag\"><Child>ok</Child></Root>"u8.ToArray();
        using (XmlDocument doc = XmlDocument.Parse(singleFragXml))
        {
            XmlElementView child = doc.RootElement.EnumerateElements().Single();
            string wrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                singleFragXml, child, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments));
            Assert.Contains("xml:base=\"http://example.invalid/a/c\"", wrapped, StringComparison.Ordinal);
            Assert.DoesNotContain("#frag", wrapped, StringComparison.Ordinal);
        }

        // 3. Collapsed empty relative base (a/ + ..) is omitted completely per C14N 1.1 §2.4
        byte[] collapseXml = "<Root xml:base=\"a/\"><Child xml:base=\"..\">ok</Child></Root>"u8.ToArray();
        using (XmlDocument doc = XmlDocument.Parse(collapseXml))
        {
            XmlElementView child = doc.RootElement.EnumerateElements().Single();
            string wrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                collapseXml, child, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments));
            Assert.DoesNotContain("xml:base=", wrapped, StringComparison.Ordinal);
        }
    }
}
