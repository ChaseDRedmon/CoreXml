using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

public sealed class P30NestedSignatureTests : IDisposable
{
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string Saml2Ns = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string XmlDsigNs = "http://www.w3.org/2000/09/xmldsig#";

    private static readonly XmlExpandedName EnvelopeName = new("Envelope", Soap12Ns);
    private static readonly XmlExpandedName HeaderName = new("Header", Soap12Ns);
    private static readonly XmlExpandedName BodyName = new("Body", Soap12Ns);
    private static readonly XmlExpandedName SecurityName = new("Security", WsseNs);
    private static readonly XmlExpandedName AssertionName = new("Assertion", Saml2Ns);
    private static readonly XmlExpandedName ContainerName = new("Container", "urn:example:nested");

    private static readonly XmlTargetSelector SecurityParentSelector =
        XmlTargetSelector.ForElement(SecurityName, [EnvelopeName, HeaderName]);

    private static readonly XmlTargetSelector AssertionParentSelector =
        XmlTargetSelector.ForElement(AssertionName, [EnvelopeName, HeaderName, SecurityName]);

    private static readonly XmlTargetSelector AssertionTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(AssertionName, XmlIdAttributeRule.SamlId, [EnvelopeName, HeaderName, SecurityName]);

    private static readonly XmlTargetSelector BodyTargetSelector =
        XmlTargetSelector.ForIdentifiedElement(BodyName, XmlIdAttributeRule.WsuId, [EnvelopeName]);

    private static readonly XmlSignatureProfile MultiRefWithSamlIdProfile = new XmlSignatureProfile(
        "stx-p30-multiref-nested/v1",
        [XmlSignatureAlgorithm.RsaSha256],
        [XmlDigestAlgorithm.Sha256],
        [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
        [XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
        XmlIdAttributeRule.WsuId,
        minimumRsaKeySizeBits: 2048,
        allowWholeDocumentReference: false,
        allowSameDocumentIdReference: true,
        allowMultipleReferences: true,
        allowDetachedReferences: false)
        .WithAdditionalIdAttributeRules([XmlIdAttributeRule.SamlId]);

    private readonly RSA _outerRsa;
    private readonly X509Certificate2 _outerCert;
    private readonly RSA _innerRsa;
    private readonly X509Certificate2 _innerCert;

    public P30NestedSignatureTests()
    {
        _outerRsa = RSA.Create(2048);
        _outerCert = CreateCert(_outerRsa, "CN=outer.p30.invalid");
        _innerRsa = RSA.Create(2048);
        _innerCert = CreateCert(_innerRsa, "CN=inner-idp.p30.invalid");
    }

    public void Dispose()
    {
        _outerCert.Dispose();
        _outerRsa.Dispose();
        _innerCert.Dispose();
        _innerRsa.Dispose();
    }

    private static X509Certificate2 CreateCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), password: null);
    }

    private string BuildSignedAssertionXml(string id = "_assert_1", string subjectName = "dr.alice@hospital.invalid")
    {
        string raw = $"""
            <saml:Assertion xmlns:saml="{Saml2Ns}" Version="2.0" ID="{id}" IssueInstant="2026-04-15T12:00:00Z">
              <saml:Issuer>https://idp.p30.invalid</saml:Issuer>
              <saml:Subject>
                <saml:NameID>{subjectName}</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer"/>
              </saml:Subject>
            </saml:Assertion>
            """;

        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(raw),
            XmlTargetSelector.ForIdentifiedElement(AssertionName, XmlIdAttributeRule.SamlId),
            XmlSigningCredentials.FromCertificate(_innerCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });

        return Encoding.UTF8.GetString(signed);
    }

    private static byte[] BuildEnvelopeWithAssertion(string assertionXml, string extraSecurityXml = "", string bodyInnerXml = "<Ping xmlns=\"urn:example:p\">ok</Ping>") =>
        Encoding.UTF8.GetBytes($"""
            <s:Envelope xmlns:s="{Soap12Ns}" xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}">
              <s:Header>
                <wsse:Security>
                  {assertionXml}
                  {extraSecurityXml}
                </wsse:Security>
              </s:Header>
              <s:Body wsu:Id="_body_1">{bodyInnerXml}</s:Body>
            </s:Envelope>
            """);

    [Test]
    public async Task MultiReference_WithAllowedNestedSignatureParent_CoversContainingAndAdjacentTargets_AndCapturesOuterSignerHint()
    {
        string signedAssertion = BuildSignedAssertionXml();

        // Case 1: Signed target IS the element directly containing the nested enveloped signature (<saml:Assertion ID="_assert_1">)
        // plus adjacent <s:Body wsu:Id="_body_1">.
        byte[] unsignedDoc = BuildEnvelopeWithAssertion(signedAssertion);

        byte[] outerSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            unsignedDoc,
            [AssertionTargetSelector, BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = AssertionParentSelector,
            });

        var recordingPolicy = new RecordingTrustPolicy(_outerCert);
        using (VerifiedXmlSignatureBundle bundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            outerSigned,
            [XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector), XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
            SecurityParentSelector,
            recordingPolicy,
            new XmlVerificationOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = AssertionParentSelector,
            }))
        {
            bundle.References.Count.ShouldBe(2);
            bundle.Signer.ThumbprintSha256.ShouldBe(_outerCert.GetCertHashString(HashAlgorithmName.SHA256));
            // Crucial: <saml:Assertion>/<ds:Signature> appears BEFORE <wsse:Security>/<ds:Signature>,
            // so UntrustedSignerHint MUST reflect _outerCert, never _innerCert!
            recordingPolicy.LastHint.ShouldNotBeNull();
            CryptographicOperations.FixedTimeEquals(recordingPolicy.LastHint!.RawCertificateDer.Span, _outerCert.RawData).ShouldBeTrue();
            Encoding.UTF8.GetString(bundle.GetReference("#_assert_1").XmlSelection!.ToUtf8Bytes()).ShouldContain("dr.alice@hospital.invalid",Shouldly.Case.Sensitive);
        }

        // Tampering inside the nested-signed assertion fails the outer signature digest check.
        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(outerSigned).Replace("dr.alice@hospital.invalid", "dr.mallory@hospital.invalid", StringComparison.Ordinal));
        XmlSecurityException tamperEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                tampered,
                [XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector), XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
                SecurityParentSelector,
                new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false),
                new XmlVerificationOptions
                {
                    Profile = MultiRefWithSamlIdProfile,
                    AllowedNestedSignatureParent = AssertionParentSelector,
                }));
        tamperEx.FailureCode.ShouldBe("CXML_SEC_REFERENCE_DIGEST_MISMATCH");

        // Case 2: Outer target is a wrapper <ex:Container wsu:Id="_cont_1"> containing the nested-signed <saml:Assertion>,
        // plus adjacent <s:Body wsu:Id="_body_1">.
        byte[] containerDoc = Encoding.UTF8.GetBytes($"""
            <s:Envelope xmlns:s="{Soap12Ns}" xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}">
              <s:Header>
                <wsse:Security>
                  <ex:Container xmlns:ex="urn:example:nested" wsu:Id="_cont_1">
                    {signedAssertion}
                  </ex:Container>
                </wsse:Security>
              </s:Header>
              <s:Body wsu:Id="_body_1"><Ping xmlns="urn:example:p">ok</Ping></s:Body>
            </s:Envelope>
            """);

        var containerTarget = XmlTargetSelector.ForIdentifiedElement(ContainerName, XmlIdAttributeRule.WsuId, [EnvelopeName, HeaderName, SecurityName]);
        var containerAssertionParent = XmlTargetSelector.ForElement(AssertionName, [EnvelopeName, HeaderName, SecurityName, ContainerName]);

        byte[] containerSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            containerDoc,
            [containerTarget, BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = containerAssertionParent,
            });

        using VerifiedXmlSignatureBundle containerBundle = await XmlStreamingSignature.VerifyMultiReferenceAsync(
            containerSigned,
            [XmlExpectedReference.ForIdentifiedElement(containerTarget), XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
            SecurityParentSelector,
            new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false),
            new XmlVerificationOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = containerAssertionParent,
            });
        containerBundle.References.Count.ShouldBe(2);
    }

    [Test]
    public async Task MultiReference_DefaultNullAllowedNestedSignatureParent_StillRejectsNestedSignature()
    {
        byte[] docWithNested = BuildEnvelopeWithAssertion(BuildSignedAssertionXml());

        XmlSecurityException signEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.SignMultiReferenceAsync(
                docWithNested,
                [AssertionTargetSelector, BodyTargetSelector],
                SecurityParentSelector,
                XmlSigningCredentials.FromCertificate(_outerCert),
                detachedResources: null,
                new XmlSigningOptions { Profile = MultiRefWithSamlIdProfile }));
        signEx.FailureCode.ShouldBe("CXML_SEC_ALREADY_SIGNED");

        // Even if the outer signature was legitimately created with AllowedNestedSignatureParent,
        // verifying without AllowedNestedSignatureParent (default null) MUST fail closed with CXML_SEC_MULTIPLE_SIGNATURES.
        byte[] signed = await XmlStreamingSignature.SignMultiReferenceAsync(
            docWithNested,
            [AssertionTargetSelector, BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = AssertionParentSelector,
            });

        // Also verify default AllowedNestedSignatureParent = null fails specifically with CXML_SEC_MULTIPLE_SIGNATURES
        // when the nested <Signature> appears after the valid outer <ds:Signature> (so outer SignedInfo parses first).
        var bodyAssertionParent = XmlTargetSelector.ForElement(AssertionName, [EnvelopeName, BodyName]);
        byte[] signedWithBodyNested = await XmlStreamingSignature.SignMultiReferenceAsync(
            BuildEnvelopeWithAssertion(
                extraSecurityXml: string.Empty,
                assertionXml: string.Empty,
                bodyInnerXml: BuildSignedAssertionXml()),
            [BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = bodyAssertionParent,
            });

        XmlSecurityException bodyMultiEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                signedWithBodyNested,
                [XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
                SecurityParentSelector,
                new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false),
                new XmlVerificationOptions { Profile = MultiRefWithSamlIdProfile }));
        bodyMultiEx.FailureCode.ShouldBe("CXML_SEC_MULTIPLE_SIGNATURES");

        // When the nested Saml2Enveloped signature precedes the outer signature, default null also fails closed.
        XmlSecurityException verifyEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                signed,
                [XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector), XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
                SecurityParentSelector,
                new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false),
                new XmlVerificationOptions { Profile = MultiRefWithSamlIdProfile }));
        verifyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }

    [Test]
    public async Task MultiReference_ExtraSignaturesOutsideNestedOrSibling_FailClosedWithMultipleSignatures()
    {
        string signedAssertion = BuildSignedAssertionXml("_assert_1");
        byte[] validSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            BuildEnvelopeWithAssertion(signedAssertion),
            [AssertionTargetSelector, BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = AssertionParentSelector,
            });

        var verifyOptions = new XmlVerificationOptions
        {
            Profile = MultiRefWithSamlIdProfile,
            AllowedNestedSignatureParent = AssertionParentSelector,
        };
        var trustPolicy = new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false);
        XmlExpectedReference[] expected =
        [
            XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector),
            XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector),
        ];

        string validXml = Encoding.UTF8.GetString(validSigned);
        const string decoySig = $"<ds:Signature xmlns:ds=\"{XmlDsigNs}\"><ds:SignedInfo/><ds:SignatureValue>AA==</ds:SignatureValue></ds:Signature>";

        // 1. Extra <ds:Signature> outside AllowedNestedSignatureParent (e.g., inside <s:Body>)
        byte[] outsideExtra = Encoding.UTF8.GetBytes(validXml.Replace("<Ping xmlns=\"urn:example:p\">ok</Ping>", decoySig + "<Ping xmlns=\"urn:example:p\">ok</Ping>", StringComparison.Ordinal));
        XmlSecurityException outsideEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(outsideExtra, expected, SecurityParentSelector, trustPolicy, verifyOptions));
        outsideEx.FailureCode.ShouldBe("CXML_SEC_MULTIPLE_SIGNATURES");

        // 2. Extra <ds:Signature> nested inside the nested <Signature> (e.g. inside <ds:Object> of the assertion signature)
        string nestedInNestedXml = validXml.Replace(
            "</Signature></saml:Assertion>",
            $"<ds:Object xmlns:ds=\"{XmlDsigNs}\">{decoySig}</ds:Object></Signature></saml:Assertion>",
            StringComparison.Ordinal);
        string.Equals(validXml, nestedInNestedXml, StringComparison.Ordinal).ShouldBeFalse();
        XmlSecurityException nestedInNestedEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(Encoding.UTF8.GetBytes(nestedInNestedXml), expected, SecurityParentSelector, trustPolicy, verifyOptions));
        nestedInNestedEx.FailureCode.ShouldBe("CXML_SEC_MULTIPLE_SIGNATURES");

        // 3. Second sibling matching AllowedNestedSignatureParent carrying a second nested <Signature>
        //    Use [BodyTargetSelector] so AssertionTargetSelector does not trigger CXML_SEC_AMBIGUOUS_TARGET
        //    before preflight reaches the second sibling's nested <Signature>.
        byte[] validBodyOnlySigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            BuildEnvelopeWithAssertion(signedAssertion),
            [BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = AssertionParentSelector,
            });
        string secondSignedAssertion = BuildSignedAssertionXml("_assert_2", "dr.bob@hospital.invalid");
        string twoSiblingsXml = Encoding.UTF8.GetString(validBodyOnlySigned).Replace(
            "</saml:Assertion>",
            "</saml:Assertion>" + secondSignedAssertion,
            StringComparison.Ordinal);
        XmlSecurityException siblingVerifyEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                Encoding.UTF8.GetBytes(twoSiblingsXml),
                [XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
                SecurityParentSelector,
                trustPolicy,
                verifyOptions));
        siblingVerifyEx.FailureCode.ShouldBe("CXML_SEC_MULTIPLE_SIGNATURES");

        // Also rejected during SignMultiReferenceAsync on two sibling nested-signed assertions
        byte[] unsignedTwoSiblings = BuildEnvelopeWithAssertion(signedAssertion, extraSecurityXml: secondSignedAssertion);
        XmlSecurityException siblingSignEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.SignMultiReferenceAsync(
                unsignedTwoSiblings,
                [BodyTargetSelector],
                SecurityParentSelector,
                XmlSigningCredentials.FromCertificate(_outerCert),
                detachedResources: null,
                new XmlSigningOptions
                {
                    Profile = MultiRefWithSamlIdProfile,
                    AllowedNestedSignatureParent = AssertionParentSelector,
                }));
        siblingSignEx.FailureCode.ShouldBe("CXML_SEC_MULTIPLE_SIGNATURES");
    }

    [Test]
    public async Task MultiReference_RetrievalMethodInsideNestedSignature_FailsClosedWithExternalKeyRef()
    {
        string signedAssertion = BuildSignedAssertionXml();
        byte[] validSigned = await XmlStreamingSignature.SignMultiReferenceAsync(
            BuildEnvelopeWithAssertion(signedAssertion),
            [AssertionTargetSelector, BodyTargetSelector],
            SecurityParentSelector,
            XmlSigningCredentials.FromCertificate(_outerCert),
            detachedResources: null,
            new XmlSigningOptions
            {
                Profile = MultiRefWithSamlIdProfile,
                AllowedNestedSignatureParent = AssertionParentSelector,
            });

        const string retrievalMethod = "<RetrievalMethod URI=\"https://attacker.invalid/key.cer\"/>";

        // Inject <RetrievalMethod> into nested assertion's <KeyInfo> during VerifyMultiReferenceAsync
        string validXml = Encoding.UTF8.GetString(validSigned);
        string verifyAttackXml = validXml.Replace(
            "</KeyInfo></Signature></saml:Assertion>",
            retrievalMethod + "</KeyInfo></Signature></saml:Assertion>",
            StringComparison.Ordinal);
        string.Equals(validXml, verifyAttackXml, StringComparison.Ordinal).ShouldBeFalse();
        XmlSecurityException verifyEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.VerifyMultiReferenceAsync(
                Encoding.UTF8.GetBytes(verifyAttackXml),
                [XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector), XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector)],
                SecurityParentSelector,
                new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false),
                new XmlVerificationOptions
                {
                    Profile = MultiRefWithSamlIdProfile,
                    AllowedNestedSignatureParent = AssertionParentSelector,
                }));
        verifyEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");

        // Also rejected during SignMultiReferenceAsync
        string signAttackAssertion = signedAssertion.Replace(
            "</KeyInfo>",
            retrievalMethod + "</KeyInfo>",
            StringComparison.Ordinal);
        string.Equals(signedAssertion, signAttackAssertion, StringComparison.Ordinal).ShouldBeFalse();
        XmlSecurityException signEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlStreamingSignature.SignMultiReferenceAsync(
                BuildEnvelopeWithAssertion(signAttackAssertion),
                [AssertionTargetSelector, BodyTargetSelector],
                SecurityParentSelector,
                XmlSigningCredentials.FromCertificate(_outerCert),
                detachedResources: null,
                new XmlSigningOptions
                {
                    Profile = MultiRefWithSamlIdProfile,
                    AllowedNestedSignatureParent = AssertionParentSelector,
                }));
        signEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");
    }

    [Test]
    public async Task MultiReference_InvalidAllowedNestedSignatureParent_ThrowsArgumentException()
    {
        byte[] doc = BuildEnvelopeWithAssertion(BuildSignedAssertionXml());
        XmlSigningCredentials creds = XmlSigningCredentials.FromCertificate(_outerCert);
        var trustPolicy = new PinnedCertificateTrustPolicy([_outerCert], enforceValidityWindow: false);
        XmlExpectedReference[] expected =
        [
            XmlExpectedReference.ForIdentifiedElement(AssertionTargetSelector),
            XmlExpectedReference.ForIdentifiedElement(BodyTargetSelector),
        ];

        XmlTargetSelector[] invalidSelectors =
        [
            XmlTargetSelector.ForWholeDocument(AssertionName),
            XmlTargetSelector.ForIdentifiedElement(AssertionName, XmlIdAttributeRule.SamlId, [EnvelopeName, HeaderName, SecurityName]),
            SecurityParentSelector,
        ];

        foreach (XmlTargetSelector invalid in invalidSelectors)
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(async () =>
                await XmlStreamingSignature.SignMultiReferenceAsync(
                    doc,
                    [AssertionTargetSelector, BodyTargetSelector],
                    SecurityParentSelector,
                    creds,
                    detachedResources: null,
                    new XmlSigningOptions
                    {
                        Profile = MultiRefWithSamlIdProfile,
                        AllowedNestedSignatureParent = invalid,
                    }));

            await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(async () =>
                await XmlStreamingSignature.VerifyMultiReferenceAsync(
                    doc,
                    expected,
                    SecurityParentSelector,
                    trustPolicy,
                    new XmlVerificationOptions
                    {
                        Profile = MultiRefWithSamlIdProfile,
                        AllowedNestedSignatureParent = invalid,
                    }));
        }
    }

    private sealed class RecordingTrustPolicy(X509Certificate2 trustedCert) : IXmlSignerTrustPolicy
    {
        private readonly PinnedCertificateTrustPolicy _inner = new([trustedCert], enforceValidityWindow: false);
        public XmlSignerHint? LastHint { get; private set; }

        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint signerHint)
        {
            LastHint = signerHint;
            return _inner.ResolveCandidateCertificates(signerHint);
        }

        public XmlTrustDecision EvaluateSigner(X509Certificate2 certificate, XmlSignatureAlgorithm signatureAlgorithm, int minimumRsaKeySizeBits) =>
            _inner.EvaluateSigner(certificate, signatureAlgorithm, minimumRsaKeySizeBits);
    }
}
