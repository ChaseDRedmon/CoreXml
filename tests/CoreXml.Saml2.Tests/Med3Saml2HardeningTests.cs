using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Saml2;
using Xunit;

namespace CoreXml.Saml2.Tests;

public sealed class Med3Saml2HardeningTests
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] DoubleUtf8Bom = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF];

    private const string SampleAssertionXml = """
        <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="_med3_a1" Version="2.0" IssueInstant="2026-05-01T12:00:00Z">
          <saml:Issuer>https://idp.example.invalid</saml:Issuer>
        </saml:Assertion>
        """;

    private const string SampleEntityXml = """
        <md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="https://idp.example.invalid" ID="_med3_e1">
          <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
            <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp.example.invalid/sso"/>
          </md:IDPSSODescriptor>
        </md:EntityDescriptor>
        """;

    private const string SampleEntitiesXml = """
        <md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="_med3_b1">
          <md:EntityDescriptor entityID="https://idp.example.invalid" ID="_med3_e1">
            <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
              <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp.example.invalid/sso"/>
            </md:IDPSSODescriptor>
          </md:EntityDescriptor>
        </md:EntitiesDescriptor>
        """;

    // -----------------------------------------------------------------------
    // Issue #1306: Double UTF-8 BOM rejection, single UTF-8 BOM still succeeds
    // -----------------------------------------------------------------------

    [Fact]
    public void Issue1306_SingleUtf8Bom_Succeeds_AndDoubleUtf8Bom_IsRejectedAcrossAllSaml2EntryPoints()
    {
        byte[] assertionUtf8 = Encoding.UTF8.GetBytes(SampleAssertionXml);
        byte[] entityUtf8 = Encoding.UTF8.GetBytes(SampleEntityXml);
        byte[] entitiesUtf8 = Encoding.UTF8.GetBytes(SampleEntitiesXml);

        // Single BOM succeeds across scanner, protocol serializer, entity metadata, and streaming bundle reader.
        Saml2Assertion parsedAssertion = Saml2ProtocolSerializer.ReadAssertion([.. Utf8Bom, .. assertionUtf8]);
        Assert.Equal("_med3_a1", parsedAssertion.Id);

        Saml2EntityDescriptor parsedEntity = Saml2MetadataReader.ReadEntityDescriptor([.. Utf8Bom, .. entityUtf8]);
        Assert.Equal("https://idp.example.invalid", parsedEntity.EntityId);

        Saml2EntitiesDescriptor parsedEntities = Saml2MetadataReader.ReadEntitiesDescriptor([.. Utf8Bom, .. entitiesUtf8]);
        Assert.Single(parsedEntities.Entities);

        // Double BOM rejected fail-closed everywhere.
        Saml2Exception exScanner = Assert.Throws<Saml2Exception>(() =>
            Saml2XmlScanner.InspectWireSafety([.. DoubleUtf8Bom, .. assertionUtf8], Saml2Limits.Default));
        Assert.Equal(Saml2FailureKind.InvalidInput, exScanner.FailureKind);
        Assert.Equal("CXML_SAML2_MALFORMED_XML", exScanner.FailureCode);

        Saml2Exception exParseDoc = Assert.Throws<Saml2Exception>(() =>
            Saml2ProtocolSerializer.ParseStrictDocument([.. DoubleUtf8Bom, .. assertionUtf8], Saml2Limits.Default));
        Assert.Equal(Saml2FailureKind.InvalidInput, exParseDoc.FailureKind);
        Assert.Equal("CXML_SAML2_MALFORMED_XML", exParseDoc.FailureCode);

        Saml2Exception exAssertion = Assert.Throws<Saml2Exception>(() =>
            Saml2ProtocolSerializer.ReadAssertion([.. DoubleUtf8Bom, .. assertionUtf8]));
        Assert.Equal(Saml2FailureKind.InvalidInput, exAssertion.FailureKind);

        Saml2Exception exEntity = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntityDescriptor([.. DoubleUtf8Bom, .. entityUtf8]));
        Assert.Equal(Saml2FailureKind.InvalidInput, exEntity.FailureKind);

        Saml2Exception exBundle = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntitiesDescriptor([.. DoubleUtf8Bom, .. entitiesUtf8]));
        Assert.Equal(Saml2FailureKind.InvalidInput, exBundle.FailureKind);
        Assert.Equal("CXML_SAML2_MALFORMED_XML", exBundle.FailureCode);
    }

    // -----------------------------------------------------------------------
    // Issue #1312: SAML 2.0 Metadata duplicate singleton rejection
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("""
        <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
          <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp1.example.invalid/sso"/>
        </md:IDPSSODescriptor>
        <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
          <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp2.example.invalid/sso"/>
        </md:IDPSSODescriptor>
        """)]
    [InlineData("""
        <md:SPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
          <md:AssertionConsumerService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST" Location="https://sp1.example.invalid/acs" index="0"/>
        </md:SPSSODescriptor>
        <md:SPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
          <md:AssertionConsumerService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST" Location="https://sp2.example.invalid/acs" index="1"/>
        </md:SPSSODescriptor>
        """)]
    [InlineData("""
        <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
          <md:KeyDescriptor use="signing">
            <ds:KeyInfo><ds:KeyName>k1</ds:KeyName><ds:KeyName>k2</ds:KeyName></ds:KeyInfo>
          </md:KeyDescriptor>
          <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp.example.invalid/sso"/>
        </md:IDPSSODescriptor>
        """)]
    [InlineData("""
        <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
          <md:KeyDescriptor use="signing">
            <ds:KeyInfo><ds:KeyName>k1</ds:KeyName></ds:KeyInfo>
            <ds:KeyInfo><ds:KeyName>k2</ds:KeyName></ds:KeyInfo>
          </md:KeyDescriptor>
          <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://idp.example.invalid/sso"/>
        </md:IDPSSODescriptor>
        """)]
    public void Issue1312_Metadata_RejectsDuplicateSingletons_InBothDomAndStreamingPaths(string innerRolesXml)
    {
        string entityXml = $"""
            <md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="https://dup.example.invalid" ID="_dup1">
              {innerRolesXml}
            </md:EntityDescriptor>
            """;

        Saml2Exception domEx = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(entityXml)));
        Assert.Equal(Saml2FailureKind.AmbiguousTarget, domEx.FailureKind);
        Assert.Equal("CXML_SAML2_AMBIGUOUS_ELEMENT", domEx.FailureCode);

        string bundleXml = $"""
            <md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="_bundle_dup">
              {entityXml}
            </md:EntitiesDescriptor>
            """;

        Saml2Exception streamEx = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntitiesDescriptor(Encoding.UTF8.GetBytes(bundleXml)));
        Assert.Equal(Saml2FailureKind.AmbiguousTarget, streamEx.FailureKind);
        Assert.Equal("CXML_SAML2_AMBIGUOUS_ELEMENT", streamEx.FailureCode);
    }

    [Fact]
    public void Issue1312_Metadata_AllowsSingleIdpAndSingleSpOnSameEntity()
    {
        using X509Certificate2 cert = Saml2TestCerts.CreateRsaCert();
        string certB64 = Convert.ToBase64String(cert.RawData);
        string entityXml = $"""
            <md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="https://dual.example.invalid" ID="_dual1">
              <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
                <md:KeyDescriptor use="signing"><ds:KeyInfo><ds:KeyName>idp-key</ds:KeyName><ds:X509Data><ds:X509Certificate>{certB64}</ds:X509Certificate></ds:X509Data></ds:KeyInfo></md:KeyDescriptor>
                <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://dual.example.invalid/sso"/>
              </md:IDPSSODescriptor>
              <md:SPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
                <md:KeyDescriptor use="signing"><ds:KeyInfo><ds:KeyName>sp-key</ds:KeyName><ds:X509Data><ds:X509Certificate>{certB64}</ds:X509Certificate></ds:X509Data></ds:KeyInfo></md:KeyDescriptor>
                <md:AssertionConsumerService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST" Location="https://dual.example.invalid/acs" index="0"/>
              </md:SPSSODescriptor>
            </md:EntityDescriptor>
            """;

        Saml2EntityDescriptor dom = Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(entityXml));
        Assert.NotNull(dom.IdpSsoDescriptor);
        Assert.NotNull(dom.SpSsoDescriptor);

        string bundleXml = $"""
            <md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="_bundle_dual">
              {entityXml}
            </md:EntitiesDescriptor>
            """;
        Saml2EntitiesDescriptor stream = Saml2MetadataReader.ReadEntitiesDescriptor(Encoding.UTF8.GetBytes(bundleXml));
        Assert.Single(stream.Entities);
        Assert.NotNull(stream.Entities[0].IdpSsoDescriptor);
        Assert.NotNull(stream.Entities[0].SpSsoDescriptor);
    }

    // -----------------------------------------------------------------------
    // Issue #1315: Canonical Base64 padding bits in SAML 2.0 bindings & metadata
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("AB==")]
    [InlineData("AC==")]
    [InlineData("AAB=")]
    [InlineData("AAC=")]
    [InlineData("AAD=")]
    public void Issue1315_Saml2_Base64Decoders_RejectNonCanonicalPaddingBits(string nonCanonicalB64)
    {
        Saml2Exception redirEx = Assert.Throws<Saml2Exception>(() =>
            Saml2HttpRedirectBinding.DecodeStrictBase64(nonCanonicalB64, 1024));
        Assert.Equal("CXML_SAML2_INVALID_BASE64", redirEx.FailureCode);

        Saml2Exception postEx = Assert.Throws<Saml2Exception>(() =>
            Saml2HttpPostBinding.DecodeMessage(nonCanonicalB64));
        Assert.Equal("CXML_SAML2_INVALID_BASE64", postEx.FailureCode);

        string entityXml = $"""
            <md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" entityID="https://b64.example.invalid" ID="_b64_1">
              <md:IDPSSODescriptor protocolSupportEnumeration="urn:oasis:names:tc:SAML:2.0:protocol">
                <md:KeyDescriptor use="signing">
                  <ds:KeyInfo><ds:X509Data><ds:X509Certificate>{nonCanonicalB64}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>
                </md:KeyDescriptor>
                <md:SingleSignOnService Binding="urn:oasis:names:tc:SAML:2.0:bindings:HTTP-Redirect" Location="https://b64.example.invalid/sso"/>
              </md:IDPSSODescriptor>
            </md:EntityDescriptor>
            """;

        Saml2Exception domMetaEx = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntityDescriptor(Encoding.UTF8.GetBytes(entityXml)));
        Assert.Equal("CXML_SAML2_INVALID_CERTIFICATE_BASE64", domMetaEx.FailureCode);

        string bundleXml = $"""
            <md:EntitiesDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="_b64_bundle">
              {entityXml}
            </md:EntitiesDescriptor>
            """;
        Saml2Exception streamMetaEx = Assert.Throws<Saml2Exception>(() =>
            Saml2MetadataReader.ReadEntitiesDescriptor(Encoding.UTF8.GetBytes(bundleXml)));
        Assert.Equal("CXML_SAML2_INVALID_CERTIFICATE_BASE64", streamMetaEx.FailureCode);
    }

    [Theory]
    [InlineData("AA==", new byte[] { 0 })]
    [InlineData("AQ==", new byte[] { 1 })]
    [InlineData("AAA=", new byte[] { 0, 0 })]
    [InlineData("AAE=", new byte[] { 0, 1 })]
    public void Issue1315_Saml2_Base64Decoders_AcceptCanonicalPaddingBits(string canonicalB64, byte[] expected)
    {
        Assert.Equal(expected, Saml2HttpRedirectBinding.DecodeStrictBase64(canonicalB64, 1024));
        Assert.Equal(expected, Saml2HttpPostBinding.DecodeMessage(canonicalB64));
    }

    [Theory]
    [InlineData("A==")]
    [InlineData("A=")]
    [InlineData("AAAAA==")]
    public void Issue1315_Saml2_HasCanonicalBase64Padding_RejectsShortOrMisalignedInputs(string malformedB64)
    {
        Assert.False(Saml2HttpRedirectBinding.HasCanonicalBase64Padding(malformedB64.AsSpan()));
    }
}
