using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Dom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.XAdES.Tests;

public sealed class XadesCveHardeningTests
{
    [Test]
    public void XadesLimits_Clamps_Depth_Namespaces_UnsignedProps_And_CandidateAttempts()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxNamespaceBindings = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxNamespaceBindings = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxUnsignedProperties = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxUnsignedProperties = 257 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxCandidateVerificationAttempts = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XadesLimits { MaxCandidateVerificationAttempts = 257 });

        var limits = new XadesLimits
        {
            MaxDepth = 1024,
            MaxNamespaceBindings = 1024,
            MaxUnsignedProperties = 256,
            MaxCandidateVerificationAttempts = 256,
        };
        limits.MaxDepth.ShouldBe(1024);
        limits.MaxNamespaceBindings.ShouldBe(1024);
        limits.MaxUnsignedProperties.ShouldBe(256);
        limits.MaxCandidateVerificationAttempts.ShouldBe(256);
    }

    [Test]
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
        envRes.VerifiedTargetXmlUtf8.IsEmpty.ShouldBeFalse();
        string envTarget = Encoding.UTF8.GetString(envRes.VerifiedTargetXmlUtf8.Span);
        envTarget.ShouldContain("<Amount>42.00</Amount>",Shouldly.Case.Sensitive);
        envTarget.ShouldNotContain("SignatureValue",Shouldly.Case.Sensitive);

        // Enveloping
        byte[] enveloping = await XadesSigner.SignAsync(payload, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Enveloping,
            EnvelopingObjectId = "obj-target-1",
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        XadesVerificationResult egRes = XadesVerifier.Verify(enveloping, trust);
        egRes.VerifiedTargetXmlUtf8.IsEmpty.ShouldBeFalse();
        string egTarget = Encoding.UTF8.GetString(egRes.VerifiedTargetXmlUtf8.Span);
        egTarget.ShouldContain("Id=\"obj-target-1\"",Shouldly.Case.Sensitive);
        egTarget.ShouldContain("<Amount>42.00</Amount>",Shouldly.Case.Sensitive);

        // Detached
        byte[] detached = await XadesSigner.SignDetachedAsync("doc.bin", payload, XmlDetachedContentKind.BinaryOctets, creds, new XadesSigningOptions
        {
            Packaging = XadesPackaging.Detached,
            SigningTimeUtc = pki.BaseTimeUtc,
        });
        XadesVerificationResult detRes = XadesVerifier.VerifyDetached(detached, "doc.bin", payload, XmlDetachedContentKind.BinaryOctets, trust);
        detRes.VerifiedTargetXmlUtf8.IsEmpty.ShouldBeTrue();
    }

    [Test]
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
        XmlSecurityException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withExtraObj), trust));
        ex1.FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_OBJECT");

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
        XmlSecurityException ex2 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(envWithExtraObj), trust));
        ex2.FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_OBJECT");

        // Extra child inside QualifyingProperties <ds:Object>
        string envWithExtraQpSibling = envelopedXml.Replace(
            "</xades:QualifyingProperties></Object>",
            "</xades:QualifyingProperties><Spoof/></Object>",
            StringComparison.Ordinal);
        XmlSecurityException ex3 = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(envWithExtraQpSibling), trust));
        ex3.FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_OBJECT_CHILD");
    }

    [Test]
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

        XmlSecurityException unknownEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withUnknown), trust, new XadesVerificationOptions
            {
                TimestampTrustPolicy = tsaTrust,
                EvaluationTimeUtc = pki.BaseTimeUtc,
            }));
        unknownEx.FailureCode.ShouldBe("CXML_XADES_UNEXPECTED_UNSIGNED_PROP");

        // Exceed MaxUnsignedProperties = 2 by adding duplicate SignatureTimeStamp copies
        int tsStart = xml.IndexOf("<xades:SignatureTimeStamp", StringComparison.Ordinal);
        int tsEnd = xml.IndexOf("</xades:SignatureTimeStamp>", StringComparison.Ordinal) + "</xades:SignatureTimeStamp>".Length;
        string tsElem = xml[tsStart..tsEnd];
        string withThree = xml.Insert(tsEnd, tsElem + tsElem);

        XmlSecurityException limitEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withThree), trust, new XadesVerificationOptions
            {
                TimestampTrustPolicy = tsaTrust,
                EvaluationTimeUtc = pki.BaseTimeUtc,
                Limits = new XadesLimits { MaxUnsignedProperties = 2 },
            }));
        limitEx.FailureCode.ShouldBe("CXML_XADES_LIMIT_UNSIGNED_PROPS");
    }

    [Test]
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
        XmlSecurityException capEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(signed, rsaListExceedingCap, new XadesVerificationOptions
            {
                Limits = new XadesLimits { MaxCandidateVerificationAttempts = 2 },
            }));
        capEx.FailureCode.ShouldBe("CXML_XADES_CANDIDATE_KEY_LIMIT");

        // 2 ECDSA certs before valid RSA cert, with MaxCandidateVerificationAttempts = 1 -> ECDSA skipped by OID pre-filter, RSA succeeds!
        var mixedPolicy = new PinnedCertificateTrustPolicy(
            [pki.SignerEcdsaP256Cert, pki.SignerEcdsaP256Cert, pki.SignerRsaCert],
            enforceValidityWindow: false);
        XadesVerificationResult ok = XadesVerifier.Verify(signed, mixedPolicy, new XadesVerificationOptions
        {
            Limits = new XadesLimits { MaxCandidateVerificationAttempts = 1 },
        });
        ok.IsValid.ShouldBeTrue();
    }

    [Test]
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
        res.VerifiedLevel.ShouldBe(XadesLevel.BaselineLTA);
        res.VerifiedTargetXmlUtf8.IsEmpty.ShouldBeFalse();
    }

    [Test]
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
        string.Equals(xml, withInclusive, StringComparison.Ordinal).ShouldBeFalse();

        XmlSecurityException sigEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XadesVerifier.Verify(Encoding.UTF8.GetBytes(withInclusive), trust));
        sigEx.FailureCode.ShouldBe("CXML_XADES_SIGNATURE_INVALID");
    }

    [Test]
    public void WrapElementWithAncestorNamespaces_Respects_ExclusiveC14n_And_C14n11_XmlBase_Fixup()
    {
        // 1. Multi-level relative xml:base + xml:lang + xml:id (xml:id must NEVER be inherited; Exclusive C14N must NOT inherit any xml:*)
        byte[] relChainXml = "<Root xml:base=\"a/b/\" xml:lang=\"en\" xml:id=\"r1\"><Mid xml:base=\"c/d/\"><Child xml:base=\"e/f\">ok</Child></Mid></Root>"u8.ToArray();
        using (XmlDocument doc = XmlDocument.Parse(relChainXml))
        {
            XmlElementView child = doc.RootElement.EnumerateElements().Single().EnumerateElements().Single();

            string excWrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                relChainXml, child, XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments));
            excWrapped.ShouldNotContain("xml:lang=",Shouldly.Case.Sensitive);
            excWrapped.ShouldNotContain("xml:id=",Shouldly.Case.Sensitive);
            excWrapped.ShouldContain("xml:base=\"e/f\"",Shouldly.Case.Sensitive);

            string c14n11Wrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                relChainXml, child, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments));
            c14n11Wrapped.ShouldContain("xml:lang=\"en\"",Shouldly.Case.Sensitive);
            c14n11Wrapped.ShouldNotContain("xml:id=",Shouldly.Case.Sensitive);
            c14n11Wrapped.ShouldContain("xml:base=\"a/b/c/d/e/f\"",Shouldly.Case.Sensitive);
            c14n11Wrapped.ShouldNotContain("xml:base=\"e/f\"",Shouldly.Case.Sensitive);
        }

        // 2. Single ancestor xml:base with fragment and dot-segments normalized via XmlBaseUri.JoinC14n11
        byte[] singleFragXml = "<Root xml:base=\"http://example.invalid/a/b/../c#frag\"><Child>ok</Child></Root>"u8.ToArray();
        using (XmlDocument doc = XmlDocument.Parse(singleFragXml))
        {
            XmlElementView child = doc.RootElement.EnumerateElements().Single();
            string wrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                singleFragXml, child, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments));
            wrapped.ShouldContain("xml:base=\"http://example.invalid/a/c\"",Shouldly.Case.Sensitive);
            wrapped.ShouldNotContain("#frag",Shouldly.Case.Sensitive);
        }

        // 3. Collapsed empty relative base (a/ + ..) is omitted completely per C14N 1.1 §2.4
        byte[] collapseXml = "<Root xml:base=\"a/\"><Child xml:base=\"..\">ok</Child></Root>"u8.ToArray();
        using (XmlDocument doc = XmlDocument.Parse(collapseXml))
        {
            XmlElementView child = doc.RootElement.EnumerateElements().Single();
            string wrapped = Encoding.UTF8.GetString(XadesXmlHelpers.WrapElementWithAncestorNamespaces(
                collapseXml, child, XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments));
            wrapped.ShouldNotContain("xml:base=",Shouldly.Case.Sensitive);
        }
    }
}
