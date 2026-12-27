using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class XPathFilter2TransformTests
{
    [Test]
    public void W3cExample1_IntersectSubtractUnion_ProducesExactCanonicalSubsetAndDigest()
    {
        // Classic W3C REC-xmldsig-filter2-20021108 §4 subset composition:
        // intersect //ToBeSigned -> subtract //NotToBeSigned -> union //ReallyToBeSigned
        const string xml =
            "<Document xmlns:env=\"urn:env\" xml:lang=\"en\" xml:base=\"http://example.org/a/b/\">" +
            "<Header>ignored</Header>" +
            "<ToBeSigned xml:base=\"../c/\">" +
            "<Data>keep-1</Data>" +
            "<NotToBeSigned xml:base=\"skip/\">" +
            "<Secret>omitted</Secret>" +
            "<ReallyToBeSigned xml:base=\"leaf\">keep-2</ReallyToBeSigned>" +
            "</NotToBeSigned>" +
            "</ToBeSigned>" +
            "</Document>";

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        XmlDsigXPathFilter[] filters =
        [
            new(XmlDsigXPathFilterOperation.Intersect, "//ToBeSigned"),
            new(XmlDsigXPathFilterOperation.Subtract, "//NotToBeSigned"),
            new(XmlDsigXPathFilterOperation.Union, "//ReallyToBeSigned"),
        ];

        // Under Exclusive C14N 1.0: no unused xmlns:env or xml:* inheritance.
        byte[] excBytes = XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(utf8, filters);
        Encoding.UTF8.GetString(excBytes).ShouldBe(            "<ToBeSigned xml:base=\"../c/\"><Data>keep-1</Data><ReallyToBeSigned xml:base=\"leaf\">keep-2</ReallyToBeSigned></ToBeSigned>");

        byte[] excDigest = XmlDsigXPathFilter2Transform.ComputeDigest(utf8, XmlDigestAlgorithm.Sha256, filters);
        excDigest.ShouldBe(SHA256.HashData(excBytes));

        // Under Canonical XML 1.1: omitted <Document> fixes up <ToBeSigned xml:base> and inherits xml:lang + xmlns:env;
        // omitted <NotToBeSigned xml:base="skip/"> fixes up <ReallyToBeSigned xml:base="skip/leaf"> without re-inheriting <Document>'s base!
        var c14n11Opts = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments };
        byte[] c14n11Bytes = XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(utf8, filters, c14n11Opts);
        Encoding.UTF8.GetString(c14n11Bytes).ShouldBe(            "<ToBeSigned xmlns:env=\"urn:env\" xml:base=\"http://example.org/a/c/\" xml:lang=\"en\"><Data>keep-1</Data><ReallyToBeSigned xml:base=\"skip/leaf\">keep-2</ReallyToBeSigned></ToBeSigned>");
    }

    [Test]
    public void HereFunction_ExcludesEnclosingSignatureSubtree()
    {
        const string xml =
            "<Envelope>" +
            "<Body>signed-payload</Body>" +
            "<ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<ds:SignedInfo><ds:Reference><ds:Transforms><ds:Transform>" +
            "<dsig-xpath:XPath xmlns:dsig-xpath=\"http://www.w3.org/2002/06/xmldsig-filter2\" Filter=\"subtract\">here()/ancestor::ds:Signature[1]</dsig-xpath:XPath>" +
            "</ds:Transform></ds:Transforms></ds:Reference></ds:SignedInfo>" +
            "</ds:Signature>" +
            "</Envelope>";

        var ns = new XmlNamespaceContext()
            .AddNamespace("ds", XmlSecurityAlgorithmUris.XmlDsigNamespace)
            .AddNamespace("xf", XmlSecurityAlgorithmUris.XPathFilter2);

        XmlDsigXPathFilter[] filters =
        [
            new(XmlDsigXPathFilterOperation.Subtract, "here()/ancestor::ds:Signature[1]", ns),
        ];

        byte[] result = XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(
            Encoding.UTF8.GetBytes(xml),
            filters,
            hereNodeResolver: doc => XmlXPathExpression.Compile("//xf:XPath", ns).EvaluateNodeSet(doc.RootNode)[0]);

        Encoding.UTF8.GetString(result).ShouldBe("<Envelope><Body>signed-payload</Body></Envelope>");
    }

    [Test]
    public void LegacyXPath10TransformUri_RemainsFailClosed_AndFilter2UriParses()
    {
        XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(
            XmlSecurityAlgorithmUris.XPathFilter2,
            out XmlTransformAlgorithm parsed).ShouldBeTrue();
        parsed.ShouldBe(XmlTransformAlgorithm.XPathFilter2);
        XmlSecurityAlgorithmUris.GetUri(XmlTransformAlgorithm.XPathFilter2).ShouldBe("http://www.w3.org/2002/06/xmldsig-filter2");

        // Legacy XMLDSig XPath 1.0 transform MUST remain unsupported (fail-closed).
        XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(
            "http://www.w3.org/TR/1999/REC-xpath-19991116",
            out _).ShouldBeFalse();

        // Exceeding XPath step budget fails closed with LimitExceeded.
        byte[] xml = Encoding.UTF8.GetBytes("<Root><A/><B/><C/></Root>");
        XmlDsigXPathFilter[] filters = [new(XmlDsigXPathFilterOperation.Intersect, "//*")];
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(
                xml,
                filters,
                xpathOptions: new XmlXPathOptions { MaxEvaluationSteps = 2 }));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        // Non-element node selection (e.g., subtract //comment()) must fail closed rather than fail open.
        byte[] xmlWithComment = Encoding.UTF8.GetBytes("<Root><!-- secret --><A/></Root>");
        XmlDsigXPathFilter[] commentSubtract = [new(XmlDsigXPathFilterOperation.Subtract, "//comment()")];
        var nonElemEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(xmlWithComment, commentSubtract));
        nonElemEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
    }

    [Test]
    public void XPathFilter2_EnforcesMaxNamespaceBindings_AndRejectsIgnoredC14nOptions()
    {
        byte[] manyNsXml = Encoding.UTF8.GetBytes(
            "<Root xmlns:n1=\"urn:1\" xmlns:n2=\"urn:2\" xmlns:n3=\"urn:3\" xmlns:n4=\"urn:4\"><A/></Root>");
        XmlDsigXPathFilter[] filters = [new(XmlDsigXPathFilterOperation.Intersect, "//A")];

        var nsOpts = new XmlCanonicalizationOptions
        {
            Limits = new XmlSecurityLimits { MaxNamespaceBindings = 2 },
        };
        XmlSecurityException nsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(manyNsXml, filters, nsOpts));
        nsEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        byte[] simpleXml = Encoding.UTF8.GetBytes("<Root><A/></Root>");
        var excludeSigOpts = new XmlCanonicalizationOptions { ExcludeEnvelopedSignature = true };
        XmlSecurityException excludeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(simpleXml, filters, excludeSigOpts));
        excludeEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        excludeEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS");

        var targetOpts = new XmlCanonicalizationOptions
        {
            TargetSelector = XmlTargetSelector.ForElement(new XmlExpandedName("A")),
        };
        XmlSecurityException targetEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(simpleXml, filters, targetOpts));
        targetEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        targetEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS");

        // Defense-in-depth directly on Utf8Canonicalizer.CanonicalizeFiltered
        XmlSecurityException directEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeFiltered(simpleXml, [0b11UL], includeTopLevelNonElements: false, destination: null, hash: null, excludeSigOpts));
        directEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        directEx.FailureCode.ShouldBe("CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS");
    }

    [Test]
    public async Task XPathFilter2_Boundaries_Empty_MaxTransforms_AstDepth_ExprLength_AndWireTransformParam_FailClosed()
    {
        byte[] xml = "<Root Id=\"r1\"><Body Id=\"b1\">hello</Body></Root>"u8.ToArray();

        // 1. 0 filters -> InvalidInput / CXML_SEC_XPATH_FILTER_EMPTY
        XmlSecurityException emptyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(xml, []));
        emptyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        emptyEx.FailureCode.ShouldBe("CXML_SEC_XPATH_FILTER_EMPTY");

        // 2. 5 filters (> default MaxTransformsPerReference = 4) -> LimitExceeded / CXML_SEC_LIMIT_TRANSFORMS
        XmlXPathExpression bodyExpr = XmlXPathExpression.Compile("//Body");
        XmlDsigXPathFilter f = new(XmlDsigXPathFilterOperation.Intersect, bodyExpr);
        XmlDsigXPathFilter[] fiveFilters = [f, f, f, f, f];
        XmlSecurityException maxTransformsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(xml, fiveFilters));
        maxTransformsEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        maxTransformsEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_TRANSFORMS");

        // 3. MaxAstDepth & MaxExpressionLength -> map to XmlSecurityFailureKind.LimitExceeded
        XmlSecurityException astDepthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            new XmlDsigXPathFilter(
                XmlDsigXPathFilterOperation.Intersect,
                "((((((//Body))))))",
                options: new XmlXPathOptions { MaxAstDepth = 3 }));
        astDepthEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        XmlSecurityException exprLenCompileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            new XmlDsigXPathFilter(
                XmlDsigXPathFilterOperation.Intersect,
                "//Body[@Id='b1']",
                options: new XmlXPathOptions { MaxExpressionLength = 4 }));
        exprLenCompileEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        XmlSecurityException exprLenEvalEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(
                xml,
                [f],
                xpathOptions: new XmlXPathOptions { MaxExpressionLength = 3 }));
        exprLenEvalEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        // 4. Wire <ds:Signature> containing <ds:Transform Algorithm="http://www.w3.org/2002/06/xmldsig-filter2"><dsig-xpath:XPath>...</dsig-xpath:XPath></ds:Transform>
        //    must fail closed with CXML_SEC_UNEXPECTED_TRANSFORM_PARAM in BOTH XmlEnvelopedSignature.Verify and XmlStreamingSignature.VerifyMultiReferenceAsync!
        using RSA rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=xpath-filter2-wire.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 cert = req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);

        var rootSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Root"), XmlIdAttributeRule.Id);
        byte[] signedEnveloped = XmlEnvelopedSignature.Sign(xml, rootSel, XmlSigningCredentials.FromCertificate(cert));
        string signedEnvXml = Encoding.UTF8.GetString(signedEnveloped);
        string envWithFilter2Param = ReplaceExcC14nTransformWithXPathFilter2(signedEnvXml);
        string.Equals(signedEnvXml, envWithFilter2Param, StringComparison.Ordinal).ShouldBeFalse();

        XmlSecurityException envVerifyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(envWithFilter2Param), rootSel, trust));
        envVerifyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        envVerifyEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_TRANSFORM_PARAM");

        const string multiDoc =
            "<Envelope>" +
            "<Security/>" +
            "<Body Id=\"body-1\"><Item>ok</Item></Body>" +
            "</Envelope>";
        var bodyTarget = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Body"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope")]);
        var secParent = XmlTargetSelector.ForElement(
            new XmlExpandedName("Security"),
            [new XmlExpandedName("Envelope")]);

        byte[] signedMulti = await XmlStreamingSignature.SignMultiReferenceAsync(
            Encoding.UTF8.GetBytes(multiDoc),
            [bodyTarget],
            secParent,
            XmlSigningCredentials.FromCertificate(cert));
        string signedMultiXml = Encoding.UTF8.GetString(signedMulti);
        string multiWithFilter2Param = ReplaceExcC14nTransformWithXPathFilter2(signedMultiXml);
        string.Equals(signedMultiXml, multiWithFilter2Param, StringComparison.Ordinal).ShouldBeFalse();

        XmlSecurityException multiVerifyEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                Encoding.UTF8.GetBytes(multiWithFilter2Param),
                [XmlExpectedReference.ForIdentifiedElement(bodyTarget)],
                secParent,
                trust));
        multiVerifyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        multiVerifyEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_TRANSFORM_PARAM");
    }

    private static string ReplaceExcC14nTransformWithXPathFilter2(string signedXml)
    {
        const string marker = "<Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"";
        int idx = signedXml.IndexOf(marker, StringComparison.Ordinal);
        (idx >= 0).ShouldBeTrue("Expected Transform element not found.");
        int endBracket = signedXml.IndexOf('>', idx);
        (endBracket > idx && signedXml[endBracket - 1] == '/').ShouldBeTrue();
        const string replacement =
            "<Transform Algorithm=\"http://www.w3.org/2002/06/xmldsig-filter2\">" +
            "<dsig-xpath:XPath xmlns:dsig-xpath=\"http://www.w3.org/2002/06/xmldsig-filter2\" Filter=\"intersect\">//Body</dsig-xpath:XPath>" +
            "</Transform>";
        return string.Concat(signedXml.AsSpan(0, idx), replacement, signedXml.AsSpan(endBracket + 1));
    }
}
