using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.Cryptography.Tests;

public sealed class SecurityPreflightBoundaryTests
{
    private const string Ds = XmlSecurityAlgorithmUris.XmlDsigNamespace;
    private const string Xenc = XmlSecurityAlgorithmUris.XmlEncNamespace;
    private const string Xenc11 = XmlSecurityAlgorithmUris.XmlEnc11Namespace;

    private static byte[] Utf8(string xml) => Encoding.UTF8.GetBytes(xml);

    [Fact]
    public async Task MaxInputBytes_passes_at_boundary_and_rejects_at_boundary_plus_one()
    {
        byte[] payload = Utf8("<root>hello</root>");
        var atLimit = new XmlSecurityLimits { MaxInputBytes = payload.Length };
        var overLimit = new XmlSecurityLimits { MaxInputBytes = payload.Length - 1 };

        XmlSecurityPreflightResult ok = XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: atLimit);
        Assert.Equal(payload.Length, ok.TargetLength);

        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: overLimit));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_INPUT_BYTES", ex.FailureCode);

        using var msOk = new MemoryStream(payload, writable: false);
        XmlSecurityPreflightResult streamOk = await XmlSecurityPreflight.AnalyzeAsync(msOk, XmlTargetSelector.WholeDocument, limits: atLimit);
        Assert.Equal(payload.Length, streamOk.TargetLength);

        using var msOver = new MemoryStream(payload, writable: false);
        var streamEx = await Assert.ThrowsAsync<XmlSecurityException>(() =>
            XmlSecurityPreflight.AnalyzeAsync(msOver, XmlTargetSelector.WholeDocument, limits: overLimit).AsTask());
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, streamEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_INPUT_BYTES", streamEx.FailureCode);
    }

    [Fact]
    public void MaxDecodedCharacters_passes_at_boundary_and_rejects_at_boundary_plus_one()
    {
        byte[] payload = Utf8("<root a=\"12\">345</root>");
        var ok = XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxDecodedCharacters = 5 });
        Assert.Equal(5, ok.DecodedCharacterCount);

        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxDecodedCharacters = 4 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_DECODED_CHARS", ex.FailureCode);
    }

    [Fact]
    public void MaxDepth_passes_at_boundary_and_rejects_at_boundary_plus_one()
    {
        byte[] payload = Utf8("<a><b><c/></b></a>");
        _ = XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxDepth = 3 });

        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxDepth = 2 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_DEPTH", ex.FailureCode);
    }

    [Fact]
    public void MaxAttributesPerElement_passes_at_boundary_and_rejects_at_boundary_plus_one()
    {
        byte[] payload = Utf8("<root a=\"1\" b=\"2\" c=\"3\"/>");
        _ = XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxAttributesPerElement = 3 });

        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxAttributesPerElement = 2 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_ATTRIBUTES", ex.FailureCode);
    }

    [Fact]
    public void MaxNamespaceBindings_passes_at_boundary_and_rejects_at_boundary_plus_one()
    {
        byte[] payload = Utf8("<root xmlns=\"urn:a\" xmlns:b=\"urn:b\"><b:child xmlns:c=\"urn:c\"/></root>");
        _ = XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxNamespaceBindings = 3 });

        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxNamespaceBindings = 2 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_NAMESPACES", ex.FailureCode);
    }

    [Fact]
    public void MaxIdsInDocument_passes_at_boundary_and_rejects_at_boundary_plus_one()
    {
        byte[] payload = Utf8("<root><item Id=\"i1\"/><item Id=\"i2\"/><item Id=\"i3\"/></root>");
        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("item"), XmlIdAttributeRule.Id, [new XmlExpandedName("root")]);
        // Multiple items match selector; narrow target to a distinct element name so ID count is isolated.
        byte[] uniqueTarget = Utf8("<root><target Id=\"t1\"/><other Id=\"i2\"/><other Id=\"i3\"/></root>");
        var uniqueSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("target"), XmlIdAttributeRule.Id, [new XmlExpandedName("root")]);

        var ok = XmlSecurityPreflight.Analyze(uniqueTarget, uniqueSelector, limits: new XmlSecurityLimits { MaxIdsInDocument = 3 });
        Assert.Equal(3, ok.IdCount);
        Assert.Equal("t1", ok.TargetId);

        var ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(uniqueTarget, uniqueSelector, limits: new XmlSecurityLimits { MaxIdsInDocument = 2 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_IDS", ex.FailureCode);

        // And verify multiple target matches fail with AmbiguousTarget.
        var ambig = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, selector));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, ambig.FailureKind);
        Assert.Equal("CXML_SEC_AMBIGUOUS_TARGET", ambig.FailureCode);
    }

    [Fact]
    public void MaxReferences_and_MaxTransformsPerReference_pass_at_boundary_and_reject_at_boundary_plus_one()
    {
        string xml = $"""
            <doc Id="d1">
              <ds:Signature xmlns:ds="{Ds}">
                <ds:SignedInfo>
                  <ds:CanonicalizationMethod Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
                  <ds:SignatureMethod Algorithm="{XmlSecurityAlgorithmUris.RsaSha256}"/>
                  <ds:Reference URI="#d1">
                    <ds:Transforms>
                      <ds:Transform Algorithm="{XmlSecurityAlgorithmUris.EnvelopedSignature}"/>
                      <ds:Transform Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
                    </ds:Transforms>
                    <ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/>
                    <ds:DigestValue>AAAA</ds:DigestValue>
                  </ds:Reference>
                  <ds:Reference URI="#d2">
                    <ds:Transforms>
                      <ds:Transform Algorithm="{XmlSecurityAlgorithmUris.EnvelopedSignature}"/>
                      <ds:Transform Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
                    </ds:Transforms>
                    <ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/>
                    <ds:DigestValue>BBBB</ds:DigestValue>
                  </ds:Reference>
                </ds:SignedInfo>
                <ds:SignatureValue>CCCC</ds:SignatureValue>
              </ds:Signature>
              <part Id="d2"/>
            </doc>
            """;
        byte[] payload = Utf8(xml);
        var multiProfile = new XmlSignatureProfile(
            "test-multi/v1",
            [XmlSignatureAlgorithm.RsaSha256],
            [XmlDigestAlgorithm.Sha256],
            [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
            [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
            XmlIdAttributeRule.Id,
            allowMultipleReferences: true);
        var selector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("doc"), XmlIdAttributeRule.Id);

        var ok = XmlSecurityPreflight.Analyze(payload, selector, multiProfile, limits: new XmlSecurityLimits { MaxReferences = 2, MaxTransformsPerReference = 2 });
        Assert.Equal(2, ok.ReferenceCount);

        var refEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, selector, multiProfile, limits: new XmlSecurityLimits { MaxReferences = 1, MaxTransformsPerReference = 2 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, refEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_REFERENCES", refEx.FailureCode);

        var txEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(payload, selector, multiProfile, limits: new XmlSecurityLimits { MaxReferences = 2, MaxTransformsPerReference = 1 }));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, txEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_TRANSFORMS", txEx.FailureCode);
    }

    [Fact]
    public void MaxCertificates_Base64_EncryptedNodes_ExpandedCanonical_and_WorkUnits_enforce_exact_boundaries()
    {
        byte[] certPayload = Utf8($"""
            <doc>
              <ds:KeyInfo xmlns:ds="{Ds}">
                <ds:X509Data>
                  <ds:X509Certificate>AQID</ds:X509Certificate>
                  <ds:X509Certificate>BAUG</ds:X509Certificate>
                </ds:X509Data>
              </ds:KeyInfo>
            </doc>
            """);

        var certOk = XmlSecurityPreflight.Analyze(certPayload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxCertificatesInKeyInfo = 2, MaxDecodedBase64Bytes = 6 });
        Assert.Equal(2, certOk.CertificateCount);
        Assert.Equal(6, certOk.DecodedBase64ByteCount);

        var certEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(certPayload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxCertificatesInKeyInfo = 1 }));
        Assert.Equal("CXML_SEC_LIMIT_CERTIFICATES", certEx.FailureCode);

        var b64Ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(certPayload, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxDecodedBase64Bytes = 5 }));
        Assert.Equal("CXML_SEC_LIMIT_BASE64", b64Ex.FailureCode);

        byte[] encPayload = Utf8($"""
            <xenc:EncryptedData xmlns:xenc="{Xenc}" xmlns:ds="{Ds}" xmlns:xenc11="{Xenc11}">
              <xenc:EncryptionMethod Algorithm="{XmlSecurityAlgorithmUris.Aes256Gcm}"/>
              <ds:KeyInfo>
                <xenc:EncryptedKey>
                  <xenc:EncryptionMethod Algorithm="{XmlSecurityAlgorithmUris.RsaOaep11}">
                    <ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/>
                    <xenc11:MGF Algorithm="{XmlSecurityAlgorithmUris.Mgf1Sha256}"/>
                  </xenc:EncryptionMethod>
                  <xenc:CipherData><xenc:CipherValue>AQID</xenc:CipherValue></xenc:CipherData>
                </xenc:EncryptedKey>
              </ds:KeyInfo>
              <xenc:CipherData><xenc:CipherValue>BAUG</xenc:CipherValue></xenc:CipherData>
            </xenc:EncryptedData>
            """);

        var encOk = XmlSecurityPreflight.Analyze(encPayload, XmlTargetSelector.WholeDocument,
            encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1,
            limits: new XmlSecurityLimits { MaxEncryptedNodes = 2 });
        Assert.Equal(2, encOk.EncryptedNodeCount);

        var encEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(encPayload, XmlTargetSelector.WholeDocument,
                encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1,
                limits: new XmlSecurityLimits { MaxEncryptedNodes = 1 }));
        Assert.Equal("CXML_SEC_LIMIT_ENCRYPTED_NODES", encEx.FailureCode);

        // Canonical expansion bypass test: raw payload is small, but '"' -> '&quot;' (6x) expands beyond limit.
        byte[] quoteBomb = Utf8("<doc a='\"\"\"\"\"\"\"\"\"\"'/>");
        var expEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(quoteBomb, XmlTargetSelector.WholeDocument,
                limits: new XmlSecurityLimits { MaxInputBytes = 1024, MaxExpandedCanonicalBytes = quoteBomb.Length + 10 }));
        Assert.Equal("CXML_SEC_LIMIT_EXPANDED_CANONICAL", expEx.FailureCode);

        // CDATA '&' -> '&amp;' (5x) expansion test.
        byte[] cdataBomb = Utf8("<doc><![CDATA[&&&&&&&&&&]]></doc>");
        var cdataEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(cdataBomb, XmlTargetSelector.WholeDocument,
                limits: new XmlSecurityLimits { MaxInputBytes = 1024, MaxExpandedCanonicalBytes = cdataBomb.Length + 5 }));
        Assert.Equal("CXML_SEC_LIMIT_EXPANDED_CANONICAL", cdataEx.FailureCode);

        var workEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(encPayload, XmlTargetSelector.WholeDocument,
                encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1,
                limits: new XmlSecurityLimits { MaxAggregateWorkUnits = encOk.AggregateWorkUnits - 1 }));
        Assert.Equal("CXML_SEC_LIMIT_WORK", workEx.FailureCode);
    }

    [Fact]
    public void Preflight_blocks_nested_structural_spoofing_leaf_injection_omitted_URI_and_namespace_malformations()
    {
        // 1. Nested <ds:SignedInfo/> spoof attempting to bypass rsa-sha1 / external URI checks
        byte[] nestedSignedInfo = Utf8($"""
            <doc Id="d1">
              <ds:Signature xmlns:ds="{Ds}">
                <ds:SignedInfo>
                  <ds:SignedInfo/>
                  <ds:CanonicalizationMethod Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
                  <ds:SignatureMethod Algorithm="http://www.w3.org/2000/09/xmldsig#rsa-sha1"/>
                  <ds:Reference URI="https://evil.example/x">
                    <ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/>
                    <ds:DigestValue>AAAA</ds:DigestValue>
                  </ds:Reference>
                </ds:SignedInfo>
                <ds:SignatureValue>BBBB</ds:SignatureValue>
              </ds:Signature>
            </doc>
            """);
        var nestSigEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(nestedSignedInfo, XmlTargetSelector.WholeDocument, XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, nestSigEx.FailureKind);
        Assert.Equal("CXML_SEC_UNEXPECTED_DS_STRUCTURE", nestSigEx.FailureCode);

        // 2. Nested <xenc:EncryptionMethod> inside rsa-1_5 attempting to spoof rsa-oaep
        byte[] nestedEncMethod = Utf8($"""
            <xenc:EncryptedKey xmlns:xenc="{Xenc}" xmlns:ds="{Ds}" xmlns:xenc11="{Xenc11}">
              <xenc:EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#rsa-1_5">
                <xenc:EncryptionMethod Algorithm="{XmlSecurityAlgorithmUris.RsaOaep11}">
                  <ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/>
                  <xenc11:MGF Algorithm="{XmlSecurityAlgorithmUris.Mgf1Sha256}"/>
                </xenc:EncryptionMethod>
              </xenc:EncryptionMethod>
              <xenc:CipherData><xenc:CipherValue>AQID</xenc:CipherValue></xenc:CipherData>
            </xenc:EncryptedKey>
            """);
        var nestEncEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(nestedEncMethod, XmlTargetSelector.WholeDocument, encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, nestEncEx.FailureKind);
        Assert.Equal("CXML_SEC_UNEXPECTED_ENC_STRUCTURE", nestEncEx.FailureCode);

        // 3. Child element <dummy/> injected inside Base64 leaf <ds:X509Certificate>
        byte[] leafChild = Utf8($"""<doc><ds:KeyInfo xmlns:ds="{Ds}"><ds:X509Data><ds:X509Certificate><dummy/>AQID</ds:X509Certificate></ds:X509Data></ds:KeyInfo></doc>""");
        var leafEx = Assert.Throws<XmlSecurityException>(() => XmlSecurityPreflight.Analyze(leafChild, XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, leafEx.FailureKind);
        Assert.Equal("CXML_SEC_UNEXPECTED_CHILD_IN_LEAF", leafEx.FailureCode);

        // 4. Omitted URI attribute on <ds:Reference> must NOT be treated as URI=""
        byte[] missingUri = Utf8($"""
            <doc><ds:Signature xmlns:ds="{Ds}"><ds:SignedInfo>
              <ds:CanonicalizationMethod Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
              <ds:SignatureMethod Algorithm="{XmlSecurityAlgorithmUris.RsaSha256}"/>
              <ds:Reference><ds:Transforms>
                <ds:Transform Algorithm="{XmlSecurityAlgorithmUris.EnvelopedSignature}"/>
                <ds:Transform Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
              </ds:Transforms><ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/><ds:DigestValue>AAAA</ds:DigestValue></ds:Reference>
            </ds:SignedInfo><ds:SignatureValue>BBBB</ds:SignatureValue></ds:Signature></doc>
            """);
        var uriEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(missingUri, XmlTargetSelector.WholeDocument, XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, uriEx.FailureKind);
        Assert.Equal("CXML_SEC_MISSING_REFERENCE_URI", uriEx.FailureCode);

        // 5. Non-NCName ID value & non-NCName #fragment rejected
        var badIdEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(Utf8("<doc Id=\"bad id\"/>"),
                XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("doc"), XmlIdAttributeRule.Id)));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, badIdEx.FailureKind);
        Assert.Equal("CXML_SEC_INVALID_ID", badIdEx.FailureCode);

        // 6. Duplicate namespace-expanded attribute (a:Id + b:Id bound to same URI)
        byte[] dupExpandedAttr = Utf8("<target xmlns:a=\"urn:wsu\" xmlns:b=\"urn:wsu\" a:Id=\"id1\" b:Id=\"id2\"/>");
        var dupAttrEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(dupExpandedAttr, XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, dupAttrEx.FailureKind);
        Assert.Equal("CXML_SEC_DUPLICATE_ATTRIBUTE", dupAttrEx.FailureCode);

        // 7. Illegal XML Namespaces 1.0 prefix undeclaration (xmlns:p="")
        var undeclEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(Utf8("<doc xmlns:p=\"\"/>"), XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, undeclEx.FailureKind);
        Assert.Equal("CXML_SEC_INVALID_NAMESPACE_DECL", undeclEx.FailureCode);

        // 8. Conflicting IdAttributeRule between targetSelector and signatureProfile fails closed
        var ruleEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(Utf8("<Assertion ID=\"a1\"/>"),
                XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Assertion"), XmlIdAttributeRule.Id),
                XmlSignatureProfile.Saml2EnvelopedRsaSha256V1));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, ruleEx.FailureKind);
        Assert.Equal("CXML_SEC_ID_RULE_MISMATCH", ruleEx.FailureCode);

        // 9. XmlEncryptionProfile replacement mode (#Element vs #Content) enforced
        var contentOnlyProfile = new XmlEncryptionProfile(
            "test-content-only/v1",
            [XmlContentEncryptionAlgorithm.Aes256Gcm],
            [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256],
            allowElementReplacement: false,
            allowContentReplacement: true);
        byte[] elemEnc = Utf8($"""
            <xenc:EncryptedData xmlns:xenc="{Xenc}" Type="http://www.w3.org/2001/04/xmlenc#Element">
              <xenc:EncryptionMethod Algorithm="{XmlSecurityAlgorithmUris.Aes256Gcm}"/>
              <xenc:CipherData><xenc:CipherValue>AQID</xenc:CipherValue></xenc:CipherData>
            </xenc:EncryptedData>
            """);
        var encTypeEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(elemEnc, XmlTargetSelector.WholeDocument, encryptionProfile: contentOnlyProfile));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, encTypeEx.FailureKind);
        Assert.Equal("CXML_SEC_ENC_TYPE_DISALLOWED", encTypeEx.FailureCode);

        // 10. Exact padded Base64 ("AA==" == 1 byte) passes at limit 1; invalid/empty Base64 fails
        byte[] oneByteB64 = Utf8($"""<doc><ds:KeyInfo xmlns:ds="{Ds}"><ds:X509Data><ds:X509Certificate>AA==</ds:X509Certificate></ds:X509Data></ds:KeyInfo></doc>""");
        var b64OneOk = XmlSecurityPreflight.Analyze(oneByteB64, XmlTargetSelector.WholeDocument, limits: new XmlSecurityLimits { MaxDecodedBase64Bytes = 1 });
        Assert.Equal(1, b64OneOk.DecodedBase64ByteCount);

        byte[] emptyCert = Utf8($"""<doc><ds:KeyInfo xmlns:ds="{Ds}"><ds:X509Data><ds:X509Certificate/></ds:X509Data></ds:KeyInfo></doc>""");
        var emptyCertEx = Assert.Throws<XmlSecurityException>(() => XmlSecurityPreflight.Analyze(emptyCert, XmlTargetSelector.WholeDocument));
        Assert.Equal("CXML_SEC_INVALID_BASE64", emptyCertEx.FailureCode);

        // 11. Comment containing "<!DOCTYPE" before later syntax error must NOT misreport CXML_SEC_DTD_PROHIBITED
        var commentSyntaxEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(Utf8("<root><!-- <!DOCTYPE --><unclosed>"), XmlTargetSelector.WholeDocument));
        Assert.Equal("CXML_SEC_MALFORMED_XML", commentSyntaxEx.FailureCode);

        // 12. MaxAttributesPerElement = int.MaxValue must not crash Utf8XmlReaderOptions
        _ = XmlSecurityPreflight.Analyze(Utf8("<root a=\"1\"/>"), XmlTargetSelector.WholeDocument,
            limits: new XmlSecurityLimits { MaxAttributesPerElement = int.MaxValue });

        // 13. MaxNameLengthExceeded (>4096-byte element name) maps cleanly to CXML_SEC_LIMIT_READER
        byte[] overlongName = Utf8("<" + new string('a', 4100) + "/>");
        var preflightNameEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(overlongName, XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, preflightNameEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_READER", preflightNameEx.FailureCode);

        var c14nNameEx = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.ComputeDigest(overlongName, XmlDigestAlgorithm.Sha256));
        Assert.Equal(XmlSecurityFailureKind.LimitExceeded, c14nNameEx.FailureKind);
        Assert.Equal("CXML_SEC_LIMIT_READER", c14nNameEx.FailureCode);
    }

    [Fact]
    public void Preflight_rejects_DTD_duplicate_IDs_wrong_location_external_resources_and_disallowed_algorithms()
    {
        // DTD prohibited
        var dtd = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(Utf8("<!DOCTYPE root [<!ENTITY a 'b'>]><root/>"), XmlTargetSelector.WholeDocument));
        Assert.Equal(XmlSecurityFailureKind.InvalidInput, dtd.FailureKind);
        Assert.Equal("CXML_SEC_DTD_PROHIBITED", dtd.FailureCode);
        Assert.DoesNotContain("DOCTYPE", dtd.Message, StringComparison.Ordinal);

        // Duplicate ID anywhere in document (even decoy outside target path)
        byte[] dupId = Utf8("<env><hdr><target Id=\"x1\"/></hdr><decoy Id=\"x1\"/></env>");
        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("target"), XmlIdAttributeRule.Id, [new XmlExpandedName("env"), new XmlExpandedName("hdr")]);
        var dupEx = Assert.Throws<XmlSecurityException>(() => XmlSecurityPreflight.Analyze(dupId, selector));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, dupEx.FailureKind);
        Assert.Equal("CXML_SEC_DUPLICATE_ID", dupEx.FailureCode);

        // Unexpected target location (target placed under <body/> instead of <hdr/>)
        byte[] wrongLoc = Utf8("<env><body><target Id=\"x1\"/></body></env>");
        var locEx = Assert.Throws<XmlSecurityException>(() => XmlSecurityPreflight.Analyze(wrongLoc, selector));
        Assert.Equal(XmlSecurityFailureKind.TargetNotFound, locEx.FailureKind);
        Assert.Equal("CXML_SEC_TARGET_NOT_FOUND", locEx.FailureCode);

        // External URI reference rejected
        byte[] extRef = Utf8($"""
            <doc Id="d1"><ds:Signature xmlns:ds="{Ds}"><ds:SignedInfo>
              <ds:CanonicalizationMethod Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
              <ds:SignatureMethod Algorithm="{XmlSecurityAlgorithmUris.RsaSha256}"/>
              <ds:Reference URI="https://evil.example/payload.xml"><ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/><ds:DigestValue>AAAA</ds:DigestValue></ds:Reference>
            </ds:SignedInfo></ds:Signature></doc>
            """);
        var extEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(extRef, XmlTargetSelector.WholeDocument, XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, extEx.FailureKind);
        Assert.Equal("CXML_SEC_EXTERNAL_REFERENCE", extEx.FailureCode);

        // Disallowed transform (XSLT) rejected before unsafe work
        byte[] xslt = Utf8($"""
            <doc Id="d1"><ds:Signature xmlns:ds="{Ds}"><ds:SignedInfo>
              <ds:CanonicalizationMethod Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
              <ds:SignatureMethod Algorithm="{XmlSecurityAlgorithmUris.RsaSha256}"/>
              <ds:Reference URI="#d1"><ds:Transforms><ds:Transform Algorithm="http://www.w3.org/TR/1999/REC-xslt-19991116"/></ds:Transforms>
              <ds:DigestMethod Algorithm="{XmlSecurityAlgorithmUris.Sha256}"/><ds:DigestValue>AAAA</ds:DigestValue></ds:Reference>
            </ds:SignedInfo></ds:Signature></doc>
            """);
        var xsltEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(xslt, XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("doc"), XmlIdAttributeRule.Id),
                XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, xsltEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_TRANSFORM", xsltEx.FailureCode);

        // Disallowed SHA-1 signature algorithm rejected
        byte[] sha1 = Utf8($"""
            <doc Id="d1"><ds:Signature xmlns:ds="{Ds}"><ds:SignedInfo>
              <ds:CanonicalizationMethod Algorithm="{XmlSecurityAlgorithmUris.ExclusiveC14n10WithoutComments}"/>
              <ds:SignatureMethod Algorithm="http://www.w3.org/2000/09/xmldsig#rsa-sha1"/>
            </ds:SignedInfo></ds:Signature></doc>
            """);
        var sha1Ex = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(sha1, XmlTargetSelector.WholeDocument, XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, sha1Ex.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_SIGNATURE_ALG", sha1Ex.FailureCode);

        // External CipherReference and unauthenticated AES-CBC rejected
        byte[] cipherRef = Utf8($"""<xenc:EncryptedData xmlns:xenc="{Xenc}"><xenc:CipherData><xenc:CipherReference URI="https://evil.example/c"/></xenc:CipherData></xenc:EncryptedData>""");
        var crEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(cipherRef, XmlTargetSelector.WholeDocument, encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, crEx.FailureKind);
        Assert.Equal("CXML_SEC_EXTERNAL_CIPHER_REF", crEx.FailureCode);

        byte[] aesCbc = Utf8($"""<xenc:EncryptedData xmlns:xenc="{Xenc}"><xenc:EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes256-cbc"/></xenc:EncryptedData>""");
        var cbcEx = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(aesCbc, XmlTargetSelector.WholeDocument, encryptionProfile: XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1));
        Assert.Equal(XmlSecurityFailureKind.UnsupportedAlgorithm, cbcEx.FailureKind);
        Assert.Equal("CXML_SEC_UNSUPPORTED_ENC_ALG", cbcEx.FailureCode);
    }

    [Fact]
    public async Task Cancellation_and_admission_gate_cleanup_leave_no_leaked_slots()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            XmlSecurityPreflight.Analyze(Utf8("<root/>"), XmlTargetSelector.WholeDocument, cancellationToken: cts.Token));

        using var gate = new XmlSecurityAdmissionGate(maxConcurrency: 2);
        Assert.Equal(2, gate.AvailableSlots);

        using (XmlSecurityAdmissionLease lease1 = gate.AcquireImmediate())
        {
            Assert.Equal(1, gate.AvailableSlots);
            using (XmlSecurityAdmissionLease lease2 = await gate.AcquireAsync(TimeSpan.FromMilliseconds(50)))
            {
                Assert.Equal(0, gate.AvailableSlots);
                var ex = Assert.Throws<XmlSecurityException>(() => gate.AcquireImmediate());
                Assert.Equal(XmlSecurityFailureKind.ConcurrencyLimitExceeded, ex.FailureKind);
                Assert.Equal("CXML_SEC_CONCURRENCY_LIMIT", ex.FailureCode);

                var asyncEx = await Assert.ThrowsAsync<XmlSecurityException>(() =>
                    gate.AcquireAsync(TimeSpan.FromMilliseconds(10)).AsTask());
                Assert.Equal(XmlSecurityFailureKind.ConcurrencyLimitExceeded, asyncEx.FailureKind);
            }
            Assert.Equal(1, gate.AvailableSlots);
        }
        // Concurrent Dispose() while AcquireAsync is waiting must fail cleanly with ObjectDisposedException (no deadlock).
        var disposedGate = new XmlSecurityAdmissionGate(maxConcurrency: 1);
        XmlSecurityAdmissionLease held = disposedGate.AcquireImmediate();
        Task<XmlSecurityAdmissionLease> waiter = disposedGate.AcquireAsync(Timeout.InfiniteTimeSpan).AsTask();
        disposedGate.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiter.WaitAsync(TimeSpan.FromSeconds(5)));
        held.Dispose(); // Must safely release & finalize resources without throwing.

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            disposedGate.AcquireAsync(TimeSpan.MaxValue).GetAwaiter().GetResult());
    }

    [Fact]
    public void Preflight_And_Canonicalizer_Distinguish_DtdProhibited_From_UnsupportedEncodingOrBom()
    {
        byte[] dtdXml = Utf8("<!DOCTYPE root><root/>");
        byte[] isoXml = Utf8("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><root/>");
        byte[] utf16BomXml = [0xFF, 0xFE, (byte)'<', 0, (byte)'r', 0, (byte)'/', 0, (byte)'>', 0];

        // DTD must map to CXML_SEC_DTD_PROHIBITED via typed XmlProcessingFailureKind.DtdProhibited.
        var preflightDtd = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(dtdXml, XmlTargetSelector.WholeDocument));
        Assert.Equal("CXML_SEC_DTD_PROHIBITED", preflightDtd.FailureCode);

        var c14nDtd = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.ComputeDigest(dtdXml, XmlDigestAlgorithm.Sha256));
        Assert.Equal("CXML_SEC_DTD_PROHIBITED", c14nDtd.FailureCode);

        // Unsupported encoding declaration and UTF-16 BOM must NOT be misclassified as CXML_SEC_DTD_PROHIBITED.
        var preflightIso = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(isoXml, XmlTargetSelector.WholeDocument));
        Assert.Equal("CXML_SEC_MALFORMED_XML", preflightIso.FailureCode);

        var c14nIso = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.ComputeDigest(isoXml, XmlDigestAlgorithm.Sha256));
        Assert.Equal("CXML_SEC_MALFORMED_XML", c14nIso.FailureCode);

        var preflightBom = Assert.Throws<XmlSecurityException>(() =>
            XmlSecurityPreflight.Analyze(utf16BomXml, XmlTargetSelector.WholeDocument));
        Assert.Equal("CXML_SEC_MALFORMED_XML", preflightBom.FailureCode);

        var c14nBom = Assert.Throws<XmlSecurityException>(() =>
            Utf8Canonicalizer.ComputeDigest(utf16BomXml, XmlDigestAlgorithm.Sha256));
        Assert.Equal("CXML_SEC_MALFORMED_XML", c14nBom.FailureCode);
    }
}
