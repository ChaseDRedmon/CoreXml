using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Cryptography;
using Xunit;

namespace System.Text.Xml.Cryptography.Tests;

public sealed class CanonicalXml11Tests
{
    [Theory]
    [InlineData("no/..", "")]
    [InlineData("no/../", "")]
    [InlineData("no/../a", "a")]
    [InlineData("no/../../a", "../a")]
    [InlineData("no/../..", "../")]
    [InlineData("no/../../", "../")]
    [InlineData("..", "../")]
    [InlineData("../", "../")]
    [InlineData("../..", "../../")]
    [InlineData("../../", "../../")]
    [InlineData("../a", "../a")]
    [InlineData("../a/..", "../")]
    [InlineData("../a/../..", "../../")]
    [InlineData("../a/../b", "../b")]
    [InlineData("../a/../../b", "../../b")]
    [InlineData("a/b/..", "a/")]
    [InlineData("a/b/../", "a/")]
    [InlineData("a/b/../c", "a/c")]
    [InlineData("a/b/../..", "")]
    [InlineData("a/b/../../", "")]
    [InlineData("a/b/../../c", "c")]
    [InlineData("a/b/../../..", "../")]
    [InlineData("a/b/../../../", "../")]
    [InlineData("a/b/../../../c", "../c")]
    [InlineData("/..", "/")]
    [InlineData("/../", "/")]
    [InlineData("/../a", "/a")]
    [InlineData("/a/..", "/")]
    [InlineData("/a/../", "/")]
    [InlineData("/a/../b", "/b")]
    [InlineData("/a/../../b", "/b")]
    [InlineData("/a/b/..", "/a/")]
    [InlineData("/a/b/../../c", "/c")]
    [InlineData("/a/b/../../../c", "/c")]
    [InlineData(".", "")]
    [InlineData("./", "")]
    [InlineData("./a", "a")]
    [InlineData("./../a", "../a")]
    [InlineData("/.", "/")]
    [InlineData("/./", "/")]
    [InlineData("a/.", "a/")]
    [InlineData("a/./", "a/")]
    [InlineData("a/./b", "a/b")]
    [InlineData("a/./../b", "b")]
    [InlineData("a/b/c/./../../g", "a/g")]
    [InlineData("mid/content=5/../6", "mid/6")]
    [InlineData("no/.", "no/")]
    [InlineData("a/../.", "")]
    [InlineData("a/b/../.", "a/")]
    public void RemoveDotSegments_MatchesW3cC14n11AppendixA(string input, string expected)
    {
        byte[] inputBytes = Encoding.UTF8.GetBytes(input);
        byte[] dest = new byte[inputBytes.Length + 4];
        int written = C14n11XmlBaseResolver.RemoveDotSegments(inputBytes, dest);
        Assert.Equal(expected, Encoding.UTF8.GetString(dest, 0, written));
    }

    [Theory]
    [InlineData("http://www.ietf.org/rfc/rfc2396.txt", "rfc3986.txt", "http://www.ietf.org/rfc/rfc3986.txt")]
    [InlineData("http://www.ietf.org", "ietf/rfc/", "http://www.ietf.org/ietf/rfc/")]
    [InlineData("http://example.org/a/b/c", "../d", "http://example.org/a/d")]
    [InlineData("http://example.org/a/b/c/", "../d", "http://example.org/a/b/d")]
    [InlineData("http://example.org/a/b/..", "c", "http://example.org/a/c")]
    [InlineData("..", "bar", "../bar")]
    [InlineData("a/..", "bar", "bar")]
    [InlineData("a/", "../", "")]
    [InlineData("a/", "../../b", "../b")]
    [InlineData("../a/", "../../b", "../../b")]
    [InlineData("http://example.org/a/b?q=1#frag1", "?q=2#frag2", "http://example.org/a/b?q=2")]
    [InlineData("http://example.org/a/b?q=1#frag1", "#frag2", "http://example.org/a/b?q=1")]
    [InlineData("http://example.org/a/b/../c#frag", "", "http://example.org/a/c")]
    [InlineData("a/b/..", "", "a/")]
    [InlineData("a/..", "", "")]
    [InlineData("..", "", "../")]
    [InlineData("http://example.org/a/", "https://other.example/x/../y#f", "https://other.example/y")]
    [InlineData("http://example.org/a/", "//cdn.example/p/../q", "http://cdn.example/q")]
    [InlineData("http://example.org/a/b", "/root/../leaf", "http://example.org/leaf")]
    [InlineData("dir/sub/file.xml", "other.xml", "dir/sub/other.xml")]
    public void JoinUriReferences_MatchesW3cC14n11Section24(string baseUri, string relativeUri, string expected)
    {
        var arena = new Utf8ByteArena(256, 4096);
        try
        {
            ArenaSlice joined = C14n11XmlBaseResolver.JoinUriReferences(
                Encoding.UTF8.GetBytes(baseUri),
                Encoding.UTF8.GetBytes(relativeUri),
                ref arena);
            Assert.Equal(expected, Encoding.UTF8.GetString(arena.GetSpan(joined)));
        }
        finally
        {
            arena.Dispose();
        }
    }

    [Fact]
    public void C14n11Subset_DoesNotInheritXmlIdOrUnknownXmlAttr_WhileC14n10Does()
    {
        const string xml =
            "<Root xmlns:ns=\"urn:example\" xml:id=\"root-id\" xml:lang=\"en-US\" xml:space=\"preserve\" xml:custom=\"keep10\">" +
            "<Child Id=\"c1\">hello</Child>" +
            "</Root>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Child"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Root")]);

        // Inclusive C14N 1.0 inherits ALL ancestor xml:* attributes (including xml:id and xml:custom).
        string c14n10 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(xml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
                TargetSelector = selector,
            }));

        Assert.Equal(
            "<Child xmlns:ns=\"urn:example\" Id=\"c1\" xml:custom=\"keep10\" xml:id=\"root-id\" xml:lang=\"en-US\" xml:space=\"preserve\">hello</Child>",
            c14n10);

        // Canonical XML 1.1 inherits ONLY xml:lang and xml:space (never xml:id or unknown xml:* attributes).
        string c14n11 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(xml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                TargetSelector = selector,
            }));

        Assert.Equal(
            "<Child xmlns:ns=\"urn:example\" Id=\"c1\" xml:lang=\"en-US\" xml:space=\"preserve\">hello</Child>",
            c14n11);
    }

    [Fact]
    public void C14n11Subset_W3cSection38XmlBaseFixup_MultiLevelRelativeAndAbsolute()
    {
        // W3C C14N 1.1 §3.8-style multi-level xml:base chain across omitted ancestors.
        const string xml =
            "<ietf:c14n11doc xmlns:ietf=\"http://www.ietf.org\" xml:base=\"http://www.ietf.org/rfc/rfc2396.txt\">" +
            "<ietf:e1 xml:base=\"../ietf/\">" +
            "<ietf:e11 xml:base=\"sub/file.xml\" xml:id=\"target-e11\"><ietf:e111/></ietf:e11>" +
            "</ietf:e1>" +
            "</ietf:c14n11doc>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("e11", "http://www.ietf.org"),
            XmlIdAttributeRule.XmlId,
            [
                new XmlExpandedName("c14n11doc", "http://www.ietf.org"),
                new XmlExpandedName("e1", "http://www.ietf.org"),
            ]);

        string c14n11 = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(xml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                TargetSelector = selector,
            }));

        // http://www.ietf.org/rfc/rfc2396.txt + ../ietf/ -> http://www.ietf.org/ietf/
        // http://www.ietf.org/ietf/ + sub/file.xml -> http://www.ietf.org/ietf/sub/file.xml
        Assert.Equal(
            "<ietf:e11 xmlns:ietf=\"http://www.ietf.org\" xml:base=\"http://www.ietf.org/ietf/sub/file.xml\" xml:id=\"target-e11\"><ietf:e111></ietf:e111></ietf:e11>",
            c14n11);
    }

    [Fact]
    public void C14n11Subset_XmlBaseCancellationAndLeadingDotDot_OmitsEmptyXmlBase()
    {
        // Omitted ancestor xml:base="a/" joined with target xml:base="../" cancels to "" -> xml:base omitted.
        const string cancelledXml =
            "<Root xml:base=\"a/\"><Target Id=\"t1\" xml:base=\"../\">ok</Target></Root>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Root")]);

        string cancelled = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(cancelledXml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                TargetSelector = selector,
            }));

        Assert.Equal("<Target Id=\"t1\">ok</Target>", cancelled);

        // Omitted ancestor xml:base="a/" joined with omitted child xml:base="../../b/" -> "../b/".
        const string relativeXml =
            "<Root xml:base=\"a/\"><Mid xml:base=\"../../b/\"><Target Id=\"t1\">ok</Target></Mid></Root>";

        var deepSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Root"), new XmlExpandedName("Mid")]);

        string relative = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(relativeXml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                TargetSelector = deepSelector,
            }));

        Assert.Equal("<Target Id=\"t1\" xml:base=\"../b/\">ok</Target>", relative);
    }

    [Fact]
    public void C14n11Subset_TargetOwnXmlBaseUnmodifiedWhenNoOmittedAncestorHasXmlBase_AndSiblingIsolated()
    {
        // Sibling branch has xml:base="http://wrong.example/" and xml:lang="de" which MUST NOT leak into target.
        // Target itself has xml:base="sub/../keep" with NO ancestor xml:base -> must remain untouched verbatim.
        const string xml =
            "<Root>" +
            "<Sibling xml:base=\"http://wrong.example/\" xml:lang=\"de\" xml:space=\"preserve\"/>" +
            "<Target Id=\"t1\" xml:base=\"sub/../keep\">ok</Target>" +
            "</Root>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Root")]);

        string canonical = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(xml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                TargetSelector = selector,
            }));

        Assert.Equal("<Target Id=\"t1\" xml:base=\"sub/../keep\">ok</Target>", canonical);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(11)]
    public void C14n11WithComments_AndFragmentedSequence_ProducesIdenticalBytesAndDigest(int chunkSize)
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!-- leading -->" +
            "<Root xml:base=\"http://example.org/dir/sub/\" xml:id=\"r1\" xml:lang=\"en\">" +
            "<Inner Id=\"i1\" xml:base=\"../leaf#frag\"><!-- kept -->text</Inner>" +
            "</Root>" +
            "<!-- trailing -->";

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        ReadOnlySequence<byte> fragmented = BuildFragmentedSequence(utf8, chunkSize);

        // Whole document with comments
        var wholeOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
        };
        byte[] wholeContiguous = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, wholeOpts);
        byte[] wholeFragmented = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(fragmented, wholeOpts);
        Assert.Equal(wholeContiguous, wholeFragmented);
        Assert.Equal(
            "<!-- leading -->\n<Root xml:base=\"http://example.org/dir/sub/\" xml:id=\"r1\" xml:lang=\"en\"><Inner Id=\"i1\" xml:base=\"../leaf#frag\"><!-- kept -->text</Inner></Root>\n<!-- trailing -->",
            Encoding.UTF8.GetString(wholeContiguous));

        // Subtree with comments + xml:base fixup + xml:id non-inheritance
        var subOpts = new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
            TargetSelector = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Inner"),
                XmlIdAttributeRule.Id,
                [new XmlExpandedName("Root")]),
        };
        byte[] subContiguous = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, subOpts);
        byte[] subFragmented = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(fragmented, subOpts);
        Assert.Equal(subContiguous, subFragmented);
        Assert.Equal(
            "<Inner Id=\"i1\" xml:base=\"http://example.org/dir/leaf\" xml:lang=\"en\"><!-- kept -->text</Inner>",
            Encoding.UTF8.GetString(subContiguous));

        byte[] digest = Utf8Canonicalizer.ComputeDigest(fragmented, XmlDigestAlgorithm.Sha256, subOpts);
        Assert.Equal(SHA256.HashData(subContiguous), digest);
    }

    [Fact]
    public void C14n11_WithInclusiveNamespacePrefixes_FailsClosed()
    {
        byte[] doc = Encoding.UTF8.GetBytes("<Doc/>");
        foreach (XmlCanonicalizationAlgorithm alg in new[]
        {
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
        })
        {
            var opts = new XmlCanonicalizationOptions
            {
                Algorithm = alg,
                InclusiveNamespacePrefixes = ["p"],
            };
            Assert.Equal(
                XmlSecurityFailureKind.ProfileMismatch,
                Assert.Throws<XmlSecurityException>(() => Utf8Canonicalizer.CanonicalizeToUtf8Bytes(doc, opts)).FailureKind);
            Assert.Equal(
                XmlSecurityFailureKind.ProfileMismatch,
                Assert.Throws<XmlSecurityException>(() => Utf8Canonicalizer.ComputeDigest(doc, XmlDigestAlgorithm.Sha256, opts)).FailureKind);
        }
    }

    [Fact]
    public void EnvelopedSignature_OptInC14n11Profile_SignsVerifiesAndRejectsUnderExcC14nDefaultProfile()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-c14n11-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        byte[] xml = Encoding.UTF8.GetBytes(
            "<Envelope xml:id=\"env-1\" xml:base=\"http://example.org/api/v1/\" xml:lang=\"en\">" +
            "<Payload Id=\"p1\" xml:base=\"../v2/order\">data</Payload>" +
            "</Envelope>");

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Payload"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope")]);

        var signOpts = new XmlSigningOptions
        {
            Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        };

        byte[] signed = XmlEnvelopedSignature.Sign(xml, selector, XmlSigningCredentials.FromCertificate(cert), signOpts);
        string signedText = Encoding.UTF8.GetString(signed);
        Assert.Contains(XmlSecurityAlgorithmUris.InclusiveC14n11WithoutComments, signedText, StringComparison.Ordinal);

        var trust = new PinnedCertificateTrustPolicy([cert]);

        // Default Exc-C14N profile MUST reject C14N 1.1 signatures fail-closed.
        Assert.Equal(
            XmlSecurityFailureKind.UnsupportedAlgorithm,
            Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(signed, selector, trust)).FailureKind);

        // Opt-in C14N 1.1 profile verifies cleanly and returns the C14N 1.1 canonicalized selection (with fixed-up xml:base, no xml:id).
        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            selector,
            trust,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1 });

        Assert.Equal(
            "<Payload Id=\"p1\" xml:base=\"http://example.org/api/v2/order\" xml:lang=\"en\">data</Payload>",
            Encoding.UTF8.GetString(verified.ToUtf8Bytes()));
    }

    [Fact]
    public async Task MultiReferenceSignature_OptInC14n11Profile_SignsAndVerifiesAsync()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-c14n11-multi-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        var c14n11MultiProfile = new XmlSignatureProfile(
            name: "stx-xmldsig-multiref-c14n11/v1",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: true,
            allowDetachedReferences: false);

        byte[] doc = Encoding.UTF8.GetBytes(
            "<Envelope xml:id=\"env-root\" xml:base=\"http://example.org/a/b/\">" +
            "<Header/>" +
            "<Item Id=\"item-1\" xml:base=\"../c\">hello</Item>" +
            "</Envelope>");

        var headerSelector = XmlTargetSelector.ForElement(new XmlExpandedName("Header"), [new XmlExpandedName("Envelope")]);
        var itemSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Item"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope")]);

        var signOpts = new XmlSigningOptions
        {
            Profile = c14n11MultiProfile,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        };

        byte[] signed = await XmlStreamingSignature.SignMultiReferenceAsync(
            doc,
            [itemSelector],
            headerSelector,
            XmlSigningCredentials.FromCertificate(cert),
            detachedResources: null,
            options: signOpts);

        var trust = new PinnedCertificateTrustPolicy([cert]);
        using VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            signed,
            [XmlExpectedReference.ForIdentifiedElement(itemSelector)],
            headerSelector,
            trust,
            new XmlVerificationOptions { Profile = c14n11MultiProfile });

        Assert.Single(bundle.References);
        Assert.Equal(
            "<Item Id=\"item-1\" xml:base=\"http://example.org/a/c\">hello</Item>",
            Encoding.UTF8.GetString(bundle.References[0].XmlSelection!.ToUtf8Bytes()));
    }

    [Fact]
    public void AlgorithmUris_RoundTripC14n11WithComments()
    {
        Assert.Equal(
            "http://www.w3.org/2006/12/xml-c14n11#WithComments",
            XmlSecurityAlgorithmUris.GetUri(XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments));
        Assert.Equal(
            "http://www.w3.org/2006/12/xml-c14n11#WithComments",
            XmlSecurityAlgorithmUris.GetUri(XmlTransformAlgorithm.InclusiveC14n11WithComments));

        Assert.True(XmlSecurityAlgorithmUris.TryParseCanonicalizationAlgorithm(
            XmlSecurityAlgorithmUris.InclusiveC14n11WithComments,
            out XmlCanonicalizationAlgorithm c14n));
        Assert.Equal(XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments, c14n);

        Assert.True(XmlSecurityAlgorithmUris.TryParseTransformAlgorithm(
            XmlSecurityAlgorithmUris.InclusiveC14n11WithComments,
            out XmlTransformAlgorithm transform));
        Assert.Equal(XmlTransformAlgorithm.InclusiveC14n11WithComments, transform);
    }

    [Fact]
    public void C14n11Subset_InnermostAncestorWinsForXmlLangAndSpace_AndDoesNotOverwriteTargetOwn()
    {
        const string xml =
            "<Root xml:lang=\"en\" xml:space=\"default\">" +
            "<Mid xml:lang=\"fr\" xml:space=\"preserve\">" +
            "<Target Id=\"t1\" xml:lang=\"es\">hola</Target>" +
            "</Mid>" +
            "</Root>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Target"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Root"), new XmlExpandedName("Mid")]);

        string canonical = Encoding.UTF8.GetString(Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes(xml),
            new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
                TargetSelector = selector,
            }));

        Assert.Equal("<Target Id=\"t1\" xml:lang=\"es\" xml:space=\"preserve\">hola</Target>", canonical);
    }

    [Fact]
    public void C14n11XmlBase_LongOver512ByteUri_UsesPooledBuffersCleanly()
    {
        string longSeg = new('a', 300);
        string longBase = $"http://example.org/{longSeg}/{longSeg}/dir/sub/";
        string longRel = $"../{new string('b', 300)}/leaf#fragment-to-drop";
        string expected = $"http://example.org/{longSeg}/{longSeg}/dir/{new string('b', 300)}/leaf";

        var arena = new Utf8ByteArena(256, 8192);
        try
        {
            ArenaSlice joined = C14n11XmlBaseResolver.JoinUriReferences(
                Encoding.UTF8.GetBytes(longBase),
                Encoding.UTF8.GetBytes(longRel),
                ref arena);
            Assert.Equal(expected, Encoding.UTF8.GetString(arena.GetSpan(joined)));
        }
        finally
        {
            arena.Dispose();
        }
    }

    [Fact]
    public void EnvelopedAndMultiRef_C14n11WithOuterUnusedNamespacesAndXmlAttrs_RoundTripsCleanly()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-c14n11-ns-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert]);

        byte[] xml = Encoding.UTF8.GetBytes(
            "<Envelope xmlns:extra=\"urn:extra\" xml:id=\"env\" xml:lang=\"en\" xml:space=\"preserve\" xml:base=\"http://example.org/a/b/\">" +
            "<Payload Id=\"p1\" xml:base=\"../c/item\">body</Payload>" +
            "</Envelope>");

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Payload"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope")]);

        byte[] signed = XmlEnvelopedSignature.Sign(
            xml,
            selector,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1,
                CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            });

        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signed,
            selector,
            trust,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1 });

        Assert.Equal(
            "<Payload xmlns:extra=\"urn:extra\" Id=\"p1\" xml:base=\"http://example.org/a/c/item\" xml:lang=\"en\" xml:space=\"preserve\">body</Payload>",
            Encoding.UTF8.GetString(verified.ToUtf8Bytes()));
    }

    [Fact]
    public void EnvelopedSignature_C14n11RejectsInclusiveNamespacesParamEvenWhenEmpty()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-c14n11-reject-param", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert]);

        var selector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Doc"), XmlIdAttributeRule.Id);
        var verifyOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1 };

        byte[] badC14nParam = Encoding.UTF8.GetBytes(
            "<Doc Id=\"d1\"><Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<SignedInfo>" +
            "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\">" +
            "<InclusiveNamespaces xmlns=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"\"/>" +
            "</CanonicalizationMethod>" +
            "<SignatureMethod Algorithm=\"http://www.w3.org/2001/04/xmldsig-more#rsa-sha256\"/>" +
            "<Reference URI=\"#d1\"><Transforms>" +
            "<Transform Algorithm=\"http://www.w3.org/2000/09/xmldsig#enveloped-signature\"/>" +
            "<Transform Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\"/>" +
            "</Transforms><DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<DigestValue>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=</DigestValue></Reference>" +
            "</SignedInfo><SignatureValue>" + Convert.ToBase64String(new byte[256]) + "</SignatureValue></Signature></Doc>");

        Assert.Equal(
            XmlSecurityFailureKind.ProfileMismatch,
            Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(badC14nParam, selector, trust, verifyOpts)).FailureKind);

        byte[] badTransformParam = Encoding.UTF8.GetBytes(
            "<Doc Id=\"d1\"><Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\">" +
            "<SignedInfo>" +
            "<CanonicalizationMethod Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\"/>" +
            "<SignatureMethod Algorithm=\"http://www.w3.org/2001/04/xmldsig-more#rsa-sha256\"/>" +
            "<Reference URI=\"#d1\"><Transforms>" +
            "<Transform Algorithm=\"http://www.w3.org/2000/09/xmldsig#enveloped-signature\"/>" +
            "<Transform Algorithm=\"http://www.w3.org/2006/12/xml-c14n11\">" +
            "<InclusiveNamespaces xmlns=\"http://www.w3.org/2001/10/xml-exc-c14n#\" PrefixList=\"p\"/>" +
            "</Transform>" +
            "</Transforms><DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<DigestValue>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=</DigestValue></Reference>" +
            "</SignedInfo><SignatureValue>" + Convert.ToBase64String(new byte[256]) + "</SignatureValue></Signature></Doc>");

        Assert.Equal(
            XmlSecurityFailureKind.ProfileMismatch,
            Assert.Throws<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(badTransformParam, selector, trust, verifyOpts)).FailureKind);
    }

    [Fact]
    public async Task EnvelopingAndDetachedXml_C14n11Profile_RoundTripsAndRejectsInclusivePrefixesAsync()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=stx-c14n11-detached-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var trust = new PinnedCertificateTrustPolicy([cert]);

        var detachedProfile = new XmlSignatureProfile(
            name: "stx-xmldsig-detached-c14n11/v1",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments],
            requiredTransforms: [],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: false,
            allowMultipleReferences: true,
            allowDetachedReferences: true);

        byte[] payload = Encoding.UTF8.GetBytes("<Doc xml:base=\"http://example.org/a/\"><Body/></Doc>");
        var signOpts = new XmlSigningOptions
        {
            Profile = detachedProfile,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        };

        // Detached XML with InclusiveNamespacePrefixes must fail closed under C14N 1.1.
        var badRes = XmlDetachedResource.FromXml("urn:doc:1", payload, ["p"]);
        var badEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.SignDetachedAsync([badRes], XmlSigningCredentials.FromCertificate(cert), signOpts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, badEx.FailureKind);

        // Valid detached XML under C14N 1.1 signs and verifies cleanly.
        var goodRes = XmlDetachedResource.FromXml("urn:doc:1", payload);
        byte[] sig = await XmlStreamingSignature.SignDetachedAsync([goodRes], XmlSigningCredentials.FromCertificate(cert), signOpts);

        using VerifiedXmlSignatureBundle verified = await XmlStreamingSignature.VerifyDetachedAsync(
            sig,
            [XmlDetachedResource.FromXml("urn:doc:1", payload)],
            trust,
            new XmlVerificationOptions { Profile = detachedProfile });
        Assert.Single(verified.References);

        // Enveloping XML under C14N 1.1 signs and verifies cleanly.
        var envelopingProfile = new XmlSignatureProfile(
            name: "stx-xmldsig-enveloping-c14n11/v1",
            allowedSignatureAlgorithms: [XmlSignatureAlgorithm.RsaSha256],
            allowedDigestAlgorithms: [XmlDigestAlgorithm.Sha256],
            allowedCanonicalizationAlgorithms: [XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments],
            requiredTransforms: [XmlTransformAlgorithm.InclusiveC14n11WithoutComments],
            idAttributeRule: XmlIdAttributeRule.Id,
            minimumRsaKeySizeBits: 2048,
            allowWholeDocumentReference: false,
            allowSameDocumentIdReference: true,
            allowMultipleReferences: false,
            allowDetachedReferences: false);

        byte[] envelopingSig = XmlStreamingSignature.SignEnvelopingXml(
            payload,
            "obj-1",
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions
            {
                Profile = envelopingProfile,
                CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            });

        using VerifiedXmlSignatureBundle envVerified = await XmlStreamingSignature.VerifyEnvelopingAsync(
            envelopingSig,
            "obj-1",
            XmlEnvelopingObjectKind.CanonicalizedXml,
            trust,
            new XmlVerificationOptions { Profile = envelopingProfile });
        Assert.Single(envVerified.References);
    }

    private static ReadOnlySequence<byte> BuildFragmentedSequence(byte[] data, int chunkSize)
    {
        Segment? first = null;
        Segment? last = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            var seg = new Segment(data.AsMemory(offset, len));
            if (first is null)
            {
                first = seg;
                last = seg;
            }
            else
            {
                last = last!.Append(seg);
            }
        }

        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public Segment Append(Segment next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
            return next;
        }
    }
}
