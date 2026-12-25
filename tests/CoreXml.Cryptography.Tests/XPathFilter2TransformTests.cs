using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.XPath;
using Xunit;

namespace CoreXml.Cryptography.Tests;

public sealed class XPathFilter2TransformTests
{
    [Fact]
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
        Assert.Equal(
            "<ToBeSigned xml:base=\"../c/\"><Data>keep-1</Data><ReallyToBeSigned xml:base=\"leaf\">keep-2</ReallyToBeSigned></ToBeSigned>",
            Encoding.UTF8.GetString(excBytes));

        byte[] excDigest = XmlDsigXPathFilter2Transform.ComputeDigest(utf8, XmlDigestAlgorithm.Sha256, filters);
        Assert.Equal(SHA256.HashData(excBytes), excDigest);

        // Under Canonical XML 1.1: omitted <Document> fixes up <ToBeSigned xml:base> and inherits xml:lang + xmlns:env;
        // omitted <NotToBeSigned xml:base="skip/"> fixes up <ReallyToBeSigned xml:base="skip/leaf"> without re-inheriting <Document>'s base!
        var c14n11Opts = new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments };
        byte[] c14n11Bytes = XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(utf8, filters, c14n11Opts);
        Assert.Equal(
            "<ToBeSigned xmlns:env=\"urn:env\" xml:base=\"http://example.org/a/c/\" xml:lang=\"en\"><Data>keep-1</Data><ReallyToBeSigned xml:base=\"skip/leaf\">keep-2</ReallyToBeSigned></ToBeSigned>",
            Encoding.UTF8.GetString(c14n11Bytes));
    }

    [Fact]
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

        Assert.Equal("<Envelope><Body>signed-payload</Body></Envelope>", Encoding.UTF8.GetString(result));
    }

    [Fact]
    public void LegacyXPath10TransformUri_RemainsFailClosed_AndFilter2UriParses()
    {
        Assert.True(XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(
            XmlSecurityAlgorithmUris.XPathFilter2,
            out XmlTransformAlgorithm parsed));
        Assert.Equal(XmlTransformAlgorithm.XPathFilter2, parsed);
        Assert.Equal("http://www.w3.org/2002/06/xmldsig-filter2", XmlSecurityAlgorithmUris.GetUri(XmlTransformAlgorithm.XPathFilter2));

        // Legacy XMLDSig XPath 1.0 transform MUST remain unsupported (fail-closed).
        Assert.False(XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(
            "http://www.w3.org/TR/1999/REC-xpath-19991116",
            out _));

        // Exceeding XPath step budget fails closed with LimitExceeded.
        byte[] xml = Encoding.UTF8.GetBytes("<Root><A/><B/><C/></Root>");
        XmlDsigXPathFilter[] filters = [new(XmlDsigXPathFilterOperation.Intersect, "//*")];
        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(
                xml,
                filters,
                xpathOptions: new XmlXPathOptions { MaxEvaluationSteps = 2 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);

        // Non-element node selection (e.g., subtract //comment()) must fail closed rather than fail open.
        byte[] xmlWithComment = Encoding.UTF8.GetBytes("<Root><!-- secret --><A/></Root>");
        XmlDsigXPathFilter[] commentSubtract = [new(XmlDsigXPathFilterOperation.Subtract, "//comment()")];
        var nonElemEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(xmlWithComment, commentSubtract));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, nonElemEx.FailureKind);
    }

    [Fact]
    public void XPathFilter2_EnforcesMaxNamespaceBindings_AndRejectsIgnoredC14nOptions()
    {
        byte[] manyNsXml = Encoding.UTF8.GetBytes(
            "<Root xmlns:n1=\"urn:1\" xmlns:n2=\"urn:2\" xmlns:n3=\"urn:3\" xmlns:n4=\"urn:4\"><A/></Root>");
        XmlDsigXPathFilter[] filters = [new(XmlDsigXPathFilterOperation.Intersect, "//A")];

        var nsOpts = new XmlCanonicalizationOptions
        {
            Limits = new XmlSecurityLimits { MaxNamespaceBindings = 2 },
        };
        XmlSecurityException nsEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(manyNsXml, filters, nsOpts));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, nsEx.FailureKind);

        byte[] simpleXml = Encoding.UTF8.GetBytes("<Root><A/></Root>");
        var excludeSigOpts = new XmlCanonicalizationOptions { ExcludeEnvelopedSignature = true };
        XmlSecurityException excludeEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(simpleXml, filters, excludeSigOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, excludeEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS", excludeEx.FailureCode);

        var targetOpts = new XmlCanonicalizationOptions
        {
            TargetSelector = XmlTargetSelector.ForElement(new XmlExpandedName("A")),
        };
        XmlSecurityException targetEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(simpleXml, filters, targetOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, targetEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS", targetEx.FailureCode);

        // Defense-in-depth directly on Utf8Canonicalizer.CanonicalizeFiltered
        XmlSecurityException directEx = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeFiltered(simpleXml, [0b11UL], includeTopLevelNonElements: false, destination: null, hash: null, excludeSigOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, directEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS", directEx.FailureCode);
    }

    [Fact]
    public async Task XPathFilter2_Boundaries_Empty_MaxTransforms_AstDepth_ExprLength_AndWireTransformParam_FailClosed()
    {
        byte[] xml = "<Root Id=\"r1\"><Body Id=\"b1\">hello</Body></Root>"u8.ToArray();

        // 1. 0 filters -> InvalidInput / CXML_SEC_XPATH_FILTER_EMPTY
        XmlSecurityException emptyEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(xml, []));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, emptyEx.FailureKind);
        Assert.Equal("CXML_SEC_XPATH_FILTER_EMPTY", emptyEx.FailureCode);

        // 2. 5 filters (> default MaxTransformsPerReference = 4) -> LimitExceeded / CXML_SEC_LIMIT_TRANSFORMS
        XmlXPathExpression bodyExpr = XmlXPathExpression.Compile("//Body");
        XmlDsigXPathFilter f = new(XmlDsigXPathFilterOperation.Intersect, bodyExpr);
        XmlDsigXPathFilter[] fiveFilters = [f, f, f, f, f];
        XmlSecurityException maxTransformsEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(xml, fiveFilters));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, maxTransformsEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_TRANSFORMS", maxTransformsEx.FailureCode);

        // 3. MaxAstDepth & MaxExpressionLength -> map to XmlSecurityFailureKind.LimitExceeded
        XmlSecurityException astDepthEx = Assert.Throws<XmlSecurityException>(() =>
            new XmlDsigXPathFilter(
                XmlDsigXPathFilterOperation.Intersect,
                "((((((//Body))))))",
                options: new XmlXPathOptions { MaxAstDepth = 3 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, astDepthEx.FailureKind);

        XmlSecurityException exprLenCompileEx = Assert.Throws<XmlSecurityException>(() =>
            new XmlDsigXPathFilter(
                XmlDsigXPathFilterOperation.Intersect,
                "//Body[@Id='b1']",
                options: new XmlXPathOptions { MaxExpressionLength = 4 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, exprLenCompileEx.FailureKind);

        XmlSecurityException exprLenEvalEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(
                xml,
                [f],
                xpathOptions: new XmlXPathOptions { MaxExpressionLength = 3 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, exprLenEvalEx.FailureKind);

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
        Assert.NotEqual(signedEnvXml, envWithFilter2Param, StringComparer.Ordinal);

        XmlSecurityException envVerifyEx = Assert.Throws<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(envWithFilter2Param), rootSel, trust));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, envVerifyEx.FailureKind);
        Assert.Equal("CXML_SEC_UNEXPECTED_TRANSFORM_PARAM", envVerifyEx.FailureCode);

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
        Assert.NotEqual(signedMultiXml, multiWithFilter2Param, StringComparer.Ordinal);

        XmlSecurityException multiVerifyEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                Encoding.UTF8.GetBytes(multiWithFilter2Param),
                [XmlExpectedReference.ForIdentifiedElement(bodyTarget)],
                secParent,
                trust));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, multiVerifyEx.FailureKind);
        Assert.Equal("CXML_SEC_UNEXPECTED_TRANSFORM_PARAM", multiVerifyEx.FailureCode);
    }

    private static string ReplaceExcC14nTransformWithXPathFilter2(string signedXml)
    {
        const string marker = "<Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"";
        int idx = signedXml.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(idx >= 0, "Expected Transform element not found.");
        int endBracket = signedXml.IndexOf('>', idx);
        Assert.True(endBracket > idx && signedXml[endBracket - 1] == '/');
        const string replacement =
            "<Transform Algorithm=\"http://www.w3.org/2002/06/xmldsig-filter2\">" +
            "<dsig-xpath:XPath xmlns:dsig-xpath=\"http://www.w3.org/2002/06/xmldsig-filter2\" Filter=\"intersect\">//Body</dsig-xpath:XPath>" +
            "</Transform>";
        return string.Concat(signedXml.AsSpan(0, idx), replacement, signedXml.AsSpan(endBracket + 1));
    }
}
