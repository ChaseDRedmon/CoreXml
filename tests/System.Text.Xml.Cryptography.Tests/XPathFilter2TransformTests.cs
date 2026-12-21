using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Cryptography;
using System.Text.Xml.XPath;
using Xunit;

namespace System.Text.Xml.Cryptography.Tests;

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
        Assert.Equal("STX_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS", excludeEx.FailureCode);

        var targetOpts = new XmlCanonicalizationOptions
        {
            TargetSelector = XmlTargetSelector.ForElement(new XmlExpandedName("A")),
        };
        XmlSecurityException targetEx = Assert.Throws<XmlSecurityException>(() =>
            XmlDsigXPathFilter2Transform.ApplyToUtf8Bytes(simpleXml, filters, targetOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, targetEx.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS", targetEx.FailureCode);

        // Defense-in-depth directly on Utf8Canonicalizer.CanonicalizeFiltered
        XmlSecurityException directEx = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.CanonicalizeFiltered(simpleXml, [0b11UL], includeTopLevelNonElements: false, destination: null, hash: null, excludeSigOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, directEx.FailureKind);
        Assert.Equal("STX_SEC_UNSUPPORTED_FILTERED_C14N_OPTIONS", directEx.FailureCode);
    }
}
