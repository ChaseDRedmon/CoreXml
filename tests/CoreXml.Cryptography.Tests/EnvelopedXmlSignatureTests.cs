using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Serialization;
using System.Xml;
using StxDomDocument = CoreXml.Dom.XmlDocument;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

[XmlRoot("PurchaseOrder", Namespace = "urn:example:orders")]
public sealed class SignedOrderDto
{
    [XmlAttribute("Id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("Customer")]
    public string Customer { get; set; } = string.Empty;

    [XmlElement("Amount")]
    public decimal Amount { get; set; }

    [XmlElement("Notes")]
    public string Notes { get; set; } = string.Empty;
}

[XmlRoot("Envelope", Namespace = "urn:example:envelope")]
public sealed class OrderEnvelopeDto
{
    [XmlElement("Order", Namespace = "urn:example:orders")]
    public SignedOrderDto? Order { get; set; }

    [XmlElement("UntrustedNote")]
    public string? UntrustedNote { get; set; }
}

[XmlSerializable(typeof(SignedOrderDto))]
[XmlSerializable(typeof(OrderEnvelopeDto))]
public sealed partial class SignedOrderXmlContext : XmlSerializerContext
{
}

public sealed class EnvelopedXmlSignatureTests : IDisposable
{
    private readonly RSA _trustedRsa;
    private readonly X509Certificate2 _trustedCert;
    private readonly RSA _rotatedRsa;
    private readonly X509Certificate2 _rotatedCert;
    private readonly RSA _untrustedRsa;
    private readonly X509Certificate2 _untrustedCert;

    public EnvelopedXmlSignatureTests()
    {
        (_trustedRsa, _trustedCert) = CreateSelfSignedCert("CN=trusted.stx.invalid", 2048, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), X509KeyUsageFlags.DigitalSignature);
        (_rotatedRsa, _rotatedCert) = CreateSelfSignedCert("CN=rotated.stx.invalid", 2048, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), X509KeyUsageFlags.DigitalSignature);
        (_untrustedRsa, _untrustedCert) = CreateSelfSignedCert("CN=untrusted.stx.invalid", 2048, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), X509KeyUsageFlags.DigitalSignature);
    }

    public void Dispose()
    {
        _trustedCert.Dispose();
        _trustedRsa.Dispose();
        _rotatedCert.Dispose();
        _rotatedRsa.Dispose();
        _untrustedCert.Dispose();
        _untrustedRsa.Dispose();
    }

    private static (RSA Key, X509Certificate2 Cert) CreateSelfSignedCert(
        string subject,
        int keySize,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        X509KeyUsageFlags? keyUsage)
    {
        var rsa = RSA.Create(keySize);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (keyUsage.HasValue)
            req.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage.Value, critical: true));
        X509Certificate2 cert = req.CreateSelfSigned(notBefore, notAfter);
        return (rsa, cert);
    }

    private PinnedCertificateTrustPolicy CreateTrustPolicy(params X509Certificate2[] certs) =>
        new(certs.Length == 0 ? [_trustedCert] : certs, requireDigitalSignatureKeyUsage: true);

    [Test]
    public void WholeDocument_DefaultAndPrefixedNamespaces_EmptyElementsAndWhitespace_RoundTrips()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!-- leading comment -->" +
            "<Order xmlns=\"urn:example:orders\" xmlns:ext=\"urn:example:ext\">" +
            "  <Customer>  Alice &amp; Bob \n  Line 2\t </Customer>" +
            "  <EmptySelfClosing/>" +
            "  <EmptyExplicit></EmptyExplicit>" +
            "  <ext:Tag xmlns=\"\">local-reset</ext:Tag>" +
            "  <!-- inner comment -->" +
            "</Order>";

        byte[] input = Encoding.UTF8.GetBytes(xml);
        var credentials = XmlSigningCredentials.FromCertificate(_trustedCert);
        var selector = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("Order", "urn:example:orders"));

        byte[] signed = XmlEnvelopedSignature.Sign(input, selector, credentials);

        // Verify caller certificate was not disposed.
        _trustedCert.Thumbprint.ShouldBe(_trustedCert.Thumbprint);

        using VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(signed, selector, CreateTrustPolicy());

        selection.ProfileName.ShouldBe(XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1.Name);
        selection.TargetName.Name.ShouldBe("Order");
        selection.TargetName.Namespace.ShouldBe("urn:example:orders");
        selection.TargetId.ShouldBeNull();
        selection.Signer.ThumbprintSha256.ShouldBe(_trustedCert.GetCertHashString(HashAlgorithmName.SHA256));

        string verifiedText = Encoding.UTF8.GetString(selection.ToUtf8Bytes());
        verifiedText.ShouldContain("  Alice &amp; Bob \n  Line 2\t ",Shouldly.Case.Sensitive);
        verifiedText.ShouldContain("<EmptySelfClosing></EmptySelfClosing>",Shouldly.Case.Sensitive);
        verifiedText.ShouldContain("<EmptyExplicit></EmptyExplicit>",Shouldly.Case.Sensitive);
        verifiedText.ShouldNotContain("leading comment",Shouldly.Case.Sensitive);
        verifiedText.ShouldNotContain("inner comment",Shouldly.Case.Sensitive);
        verifiedText.ShouldNotContain("SignatureValue",Shouldly.Case.Sensitive);

        using StxDomDocument doc = selection.OpenVerifiedDocument();
        doc.RootElement.LocalName.ShouldBe("Order");
    }

    [Test]
    public void WholeDocument_Utf8AndUtf16SourceEncodings_ProduceIdenticalCanonicalVerifiedBytes()
    {
        const string body =
            "<ns:Envelope xmlns:ns=\"urn:example:enc\" xmlns:unused=\"urn:example:unused\">" +
            "  <ns:Text>Zoë &amp; 李\n  preserved  </ns:Text>" +
            "  <ns:Empty/>" +
            "</ns:Envelope>";

        byte[] utf8NoBom = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + body);
        byte[] utf8Bom = [.. Encoding.UTF8.GetPreamble(), .. utf8NoBom];
        byte[] utf16LeBom = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?>" + body)];
        byte[] utf16BeBom = [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?>" + body)];
        byte[] utf16LeNoBom = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16le\"?>" + body);

        var selector = XmlTargetSelector.WholeDocument;
        var credentials = XmlSigningCredentials.FromCertificate(_trustedCert);
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        byte[]? expectedCanonical = null;
        foreach (byte[] input in new[] { utf8NoBom, utf8Bom, utf16LeBom, utf16BeBom, utf16LeNoBom })
        {
            byte[] signed = XmlEnvelopedSignature.Sign(input, selector, credentials);
            using VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(signed, selector, trust);
            byte[] canonical = selection.ToUtf8Bytes();
            if (expectedCanonical is null)
                expectedCanonical = canonical;
            else
                canonical.ShouldBe(expectedCanonical);
        }

        // Verify UTF-16 output encoding was preserved for UTF-16 LE with BOM input.
        byte[] signedUtf16 = XmlEnvelopedSignature.Sign(utf16LeBom, selector, credentials);
        signedUtf16[0].ShouldBe((byte)0xFF);
        signedUtf16[1].ShouldBe((byte)0xFE);
    }

    [Test]
    public void IdentifiedElement_WithInheritedAndShadowedNamespaces_AuthenticatesOnlyTarget()
    {
        const string xml =
            "<env:Envelope xmlns:env=\"urn:example:env\" xmlns:p=\"urn:example:outer\" xmlns:shared=\"urn:example:shared\" xmlns:unused=\"urn:example:unused\">" +
            "  <env:Header>" +
            "    <shared:Payload Id=\"target-1\" xmlns:p=\"urn:example:inner\">" +
            "      <p:Value>  exact whitespace \n preserved  </p:Value>" +
            "      <shared:Empty/>" +
            "    </shared:Payload>" +
            "  </env:Header>" +
            "  <env:Body><UntrustedSibling>SECRET_OUTER_SIBLING</UntrustedSibling></env:Body>" +
            "</env:Envelope>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Payload", "urn:example:shared"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:env"), new XmlExpandedName("Header", "urn:example:env")]);

        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            selector,
            XmlSigningCredentials.FromCertificate(_trustedCert));

        // Mutating the untrusted outer sibling does NOT invalidate the signature over #target-1,
        // and the untrusted sibling is NEVER exposed through VerifiedXmlSelection.
        string tamperedSibling = Encoding.UTF8.GetString(signed)
            .Replace("SECRET_OUTER_SIBLING", "ATTACKER_MODIFIED_SIBLING", StringComparison.Ordinal);

        using VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(
            Encoding.UTF8.GetBytes(tamperedSibling),
            selector,
            CreateTrustPolicy());

        selection.TargetId.ShouldBe("target-1");
        selection.TargetName.Name.ShouldBe("Payload");
        selection.TargetName.Namespace.ShouldBe("urn:example:shared");
        selection.UnsignedMetadataScope.ShouldContain("Outer document elements",Shouldly.Case.Sensitive);

        string verifiedXml = Encoding.UTF8.GetString(selection.ToUtf8Bytes());
        verifiedXml.ShouldContain("xmlns:shared=\"urn:example:shared\"",Shouldly.Case.Sensitive);
        verifiedXml.ShouldContain("xmlns:p=\"urn:example:inner\"",Shouldly.Case.Sensitive);
        verifiedXml.ShouldNotContain("urn:example:unused",Shouldly.Case.Sensitive);
        verifiedXml.ShouldNotContain("ATTACKER_MODIFIED_SIBLING",Shouldly.Case.Sensitive);
        verifiedXml.ShouldNotContain("UntrustedSibling",Shouldly.Case.Sensitive);
        verifiedXml.ShouldNotContain("SignatureValue",Shouldly.Case.Sensitive);
    }

    [Test]
    public void ReflectionAndSourceGenerated_WholeDocumentAndIdentifiedElement_RoundTrip()
    {
        var order = new SignedOrderDto
        {
            Id = "ord-42",
            Customer = "Dr. Zoë Vance",
            Amount = 199.95m,
            Notes = "  Line 1\n  Line 2  ",
        };
        var envelope = new OrderEnvelopeDto
        {
            Order = order,
            UntrustedNote = "UNTRUSTED_OUTER_NOTE",
        };

        var credentials = XmlSigningCredentials.FromCertificate(_trustedCert);
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        // 1. Whole-document via source-generated context
        var wholeSelector = XmlTargetSelector.ForWholeDocument(new XmlExpandedName("PurchaseOrder", "urn:example:orders"));
        byte[] signedGenWhole = XmlEnvelopedSignature.SerializeAndSign(order, wholeSelector, credentials, SignedOrderXmlContext.Default);
        using (VerifiedXmlSelection verifiedGen = XmlEnvelopedSignature.Verify(signedGenWhole, wholeSelector, trust))
        {
            SignedOrderDto? roundTrippedGen = verifiedGen.Deserialize<SignedOrderDto>(SignedOrderXmlContext.Default);
            SignedOrderDto? roundTrippedRefl = verifiedGen.Deserialize<SignedOrderDto>();
            roundTrippedGen.ShouldNotBeNull();
            roundTrippedRefl.ShouldNotBeNull();
            roundTrippedGen.Id.ShouldBe(order.Id);
            roundTrippedGen.Customer.ShouldBe(order.Customer);
            roundTrippedGen.Amount.ShouldBe(order.Amount);
            roundTrippedGen.Notes.ShouldBe(order.Notes);
            roundTrippedRefl.Customer.ShouldBe(order.Customer);
        }

        // 2. Whole-document via reflection
        byte[] signedReflWhole = XmlEnvelopedSignature.SerializeAndSign(order, wholeSelector, credentials);
        using (VerifiedXmlSelection verifiedRefl = XmlEnvelopedSignature.Verify(signedReflWhole, wholeSelector, trust))
        {
            SignedOrderDto? roundTripped = verifiedRefl.Deserialize<SignedOrderDto>(SignedOrderXmlContext.Default);
            roundTripped.ShouldNotBeNull();
            roundTripped.Amount.ShouldBe(order.Amount);
        }

        // 3. Identified element inside envelope via source-generated context & reflection
        var elemSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Order", "urn:example:orders"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:envelope")]);

        byte[] signedGenElem = XmlEnvelopedSignature.SerializeAndSign(envelope, elemSelector, credentials, SignedOrderXmlContext.Default);
        using (VerifiedXmlSelection verifiedElem = XmlEnvelopedSignature.Verify(signedGenElem, elemSelector, trust))
        {
            verifiedElem.TargetId.ShouldBe("ord-42");
            string verifiedText = Encoding.UTF8.GetString(verifiedElem.ToUtf8Bytes());
            verifiedText.ShouldNotContain("UNTRUSTED_OUTER_NOTE",Shouldly.Case.Sensitive);

            using StxDomDocument dom = verifiedElem.OpenVerifiedDocument();
            dom.RootElement.LocalName.ShouldBe("Order");
            dom.RootElement.NamespaceUri.ShouldBe("urn:example:orders");
        }

        byte[] signedReflElem = XmlEnvelopedSignature.SerializeAndSign(envelope, elemSelector, credentials);
        using (VerifiedXmlSelection verifiedReflElem = XmlEnvelopedSignature.Verify(signedReflElem, elemSelector, trust))
        {
            verifiedReflElem.TargetId.ShouldBe("ord-42");
        }
    }

    [Test]
    public void NonExportingBorrowedRsaKey_SignsWithoutExportingOrDisposing()
    {
        using var nonExportable = new NonExportableRsa(_trustedRsa);
        var credentials = XmlSigningCredentials.FromRsa(nonExportable, _trustedCert);
        byte[] input = Encoding.UTF8.GetBytes("<Doc xmlns=\"urn:example:doc\"><Item>hello</Item></Doc>");

        byte[] signed = XmlEnvelopedSignature.Sign(input, XmlTargetSelector.WholeDocument, credentials);

        nonExportable.WasDisposed.ShouldBeFalse();
        (nonExportable.SignHashCalls > 0).ShouldBeTrue();
        nonExportable.ExportAttempts.ShouldBe(0);

        using VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(signed, XmlTargetSelector.WholeDocument, CreateTrustPolicy());
        selection.TargetName.Name.ShouldBe("Doc");
    }

    [Test]
    public void StreamSigning_OnFailure_WritesZeroBytesToDestination()
    {
        byte[] duplicateIdXml = Encoding.UTF8.GetBytes("<Root><Item Id=\"dup\"/><Item Id=\"dup\"/></Root>");
        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Item", string.Empty),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Root", string.Empty)]);

        using var source = new MemoryStream(duplicateIdXml);
        using var destination = new MemoryStream();

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Sign(source, destination, selector, XmlSigningCredentials.FromCertificate(_trustedCert)));

        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        destination.Length.ShouldBe(0);
    }

    [Test]
    public void StreamSigningAndVerification_RoundTrip()
    {
        byte[] input = Encoding.UTF8.GetBytes("<Root><Value>stream-ok</Value></Root>");
        using var src = new MemoryStream(input);
        using var signedStream = new MemoryStream();

        XmlEnvelopedSignature.Sign(src, signedStream, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert));
        (signedStream.Length > input.Length).ShouldBeTrue();

        signedStream.Position = 0;
        using VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(signedStream, XmlTargetSelector.WholeDocument, CreateTrustPolicy());
        Encoding.UTF8.GetString(selection.ToUtf8Bytes()).ShouldContain("stream-ok",Shouldly.Case.Sensitive);
    }

    [Test]
    public void KeyRotation_TrustsBothOldAndNewCertificates()
    {
        byte[] input = Encoding.UTF8.GetBytes("<Doc><Val>rotated</Val></Doc>");
        byte[] signedOld = XmlEnvelopedSignature.Sign(input, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert));
        byte[] signedNew = XmlEnvelopedSignature.Sign(input, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_rotatedCert));

        PinnedCertificateTrustPolicy policy = CreateTrustPolicy(_trustedCert, _rotatedCert);

        using VerifiedXmlSelection v1 = XmlEnvelopedSignature.Verify(signedOld, XmlTargetSelector.WholeDocument, policy);
        using VerifiedXmlSelection v2 = XmlEnvelopedSignature.Verify(signedNew, XmlTargetSelector.WholeDocument, policy);

        v1.Signer.ThumbprintSha256.ShouldBe(_trustedCert.GetCertHashString(HashAlgorithmName.SHA256));
        v2.Signer.ThumbprintSha256.ShouldBe(_rotatedCert.GetCertHashString(HashAlgorithmName.SHA256));
    }

    [Test]
    public void SignedXuaFixtures_IndependentReceiveControl_AcceptsIntactAndRejectsTamperedUntrustedAndExpiredCert()
    {
        string fixturesDir = ResolveXuaFixturesDirectory();
        using X509Certificate2 xuaTrusted = X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(fixturesDir, "trusted.pem")));

        var soapEnvelope = new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope");
        var soapHeader = new XmlExpandedName("Header", "http://www.w3.org/2003/05/soap-envelope");
        var wsseSecurity = new XmlExpandedName("Security", "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd");
        var samlAssertion = new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion");

        var selector = XmlTargetSelector.ForIdentifiedElement(
            samlAssertion,
            XmlIdAttributeRule.SamlId,
            [soapEnvelope, soapHeader, wsseSecurity]);

        var verifyOptions = new XmlVerificationOptions
        {
            Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1,
        };

        var historicalClock = new FixedTimeProvider(new DateTimeOffset(2026, 4, 1, 12, 5, 0, TimeSpan.Zero));
        var trustPolicy = new PinnedCertificateTrustPolicy([xuaTrusted], timeProvider: historicalClock);

        // 1. intact.xml wrapped in SOAP 1.2 envelope -> succeeds and exposes ONLY the authenticated Assertion.
        byte[] intactSoap = WrapInSoapEnvelope(File.ReadAllText(Path.Combine(fixturesDir, "intact.xml")));
        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(intactSoap, selector, trustPolicy, verifyOptions))
        {
            verified.TargetId.ShouldBe("_example_intact");
            verified.TargetName.Name.ShouldBe("Assertion");
            verified.TargetName.Namespace.ShouldBe("urn:oasis:names:tc:SAML:2.0:assertion");
            verified.Signer.ThumbprintSha256.ShouldBe(xuaTrusted.GetCertHashString(HashAlgorithmName.SHA256));

            string canonicalAssertion = Encoding.UTF8.GetString(verified.ToUtf8Bytes());
            canonicalAssertion.ShouldContain("Zoë &amp; 李",Shouldly.Case.Sensitive);
            canonicalAssertion.ShouldNotContain("UNTRUSTED_SOAP_BODY",Shouldly.Case.Sensitive);
            canonicalAssertion.ShouldNotContain("SignatureValue",Shouldly.Case.Sensitive);
        }

        // 2. changed.xml -> fails closed with AuthenticationFailed.
        byte[] changedSoap = WrapInSoapEnvelope(File.ReadAllText(Path.Combine(fixturesDir, "changed.xml")));
        XmlSecurityException changedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(changedSoap, selector, trustPolicy, verifyOptions));
        changedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

        // 3. untrusted.xml -> fails closed with UntrustedSigner.
        byte[] untrustedSoap = WrapInSoapEnvelope(File.ReadAllText(Path.Combine(fixturesDir, "untrusted.xml")));
        XmlSecurityException untrustedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(untrustedSoap, selector, trustPolicy, verifyOptions));
        untrustedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);

        // 4. intact.xml after certificate NotAfter (2031) -> fails closed with UntrustedSigner.
        var futureClock = new FixedTimeProvider(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var expiredPolicy = new PinnedCertificateTrustPolicy([xuaTrusted], timeProvider: futureClock);
        XmlSecurityException expiredEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(intactSoap, selector, expiredPolicy, verifyOptions));
        expiredEx.FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);
    }

    [Test]
    public void NegativeMatrix_RejectsTamperingUntrustedKeyXswTransformsDuplicateIdsAndMissingOrMultipleSignatures()
    {
        byte[] docBytes = Encoding.UTF8.GetBytes("<Order><Amount>100</Amount></Order>");
        byte[] signed = XmlEnvelopedSignature.Sign(docBytes, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert));
        string signedXml = Encoding.UTF8.GetString(signed);
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        // 1. Modified content
        byte[] modifiedContent = Encoding.UTF8.GetBytes(signedXml.Replace("<Amount>100</Amount>", "<Amount>999</Amount>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(modifiedContent, XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

        // 2. Invalid signature value (flip first Base64 char of SignatureValue)
        int sigValStart = signedXml.IndexOf("<SignatureValue>", StringComparison.Ordinal) + "<SignatureValue>".Length;
        char flipped = signedXml[sigValStart] == 'A' ? 'B' : 'A';
        string badSig = string.Concat(signedXml.AsSpan(0, sigValStart), flipped.ToString(), signedXml.AsSpan(sigValStart + 1));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(badSig), XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

        // 3. Valid signature under untrusted key (with attacker cert embedded in KeyInfo)
        byte[] signedUntrusted = XmlEnvelopedSignature.Sign(docBytes, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_untrustedCert));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(signedUntrusted, XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.UntrustedSigner);

        // 4. Missing signature
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(docBytes, XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.TargetNotFound);

        // 5. Duplicate IDs in document (XSW)
        const string wrappedXml = "<Envelope><Header><Item Id=\"id1\"><V>ok</V></Item></Header><Body/></Envelope>";
        var idSelector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Item", string.Empty),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", string.Empty), new XmlExpandedName("Header", string.Empty)]);
        byte[] signedId = XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(wrappedXml), idSelector, XmlSigningCredentials.FromCertificate(_trustedCert));
        string dupIdXml = Encoding.UTF8.GetString(signedId).Replace("<Body />", "<Body><Fake Id=\"id1\"/></Body>", StringComparison.Ordinal)
            .Replace("<Body/>", "<Body><Fake Id=\"id1\"/></Body>", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupIdXml), idSelector, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);

        // 6. Signed sibling at wrong location (valid signature over <Item Id="id1"> moved under <Body>, fake unsigned <Item Id="id2"> under <Header>)
        var sysDoc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        sysDoc.LoadXml(Encoding.UTF8.GetString(signedId));
        XmlElement signedItem = (XmlElement)sysDoc.GetElementsByTagName("Item")[0]!;
        XmlElement headerNode = (XmlElement)sysDoc.GetElementsByTagName("Header")[0]!;
        XmlElement bodyNode = (XmlElement)sysDoc.GetElementsByTagName("Body")[0]!;
        headerNode.RemoveChild(signedItem);
        bodyNode.AppendChild(signedItem);
        XmlElement unsignedDecoy = sysDoc.CreateElement("Item");
        unsignedDecoy.SetAttribute("Id", "id2");
        unsignedDecoy.InnerText = "decoy";
        headerNode.AppendChild(unsignedDecoy);
        byte[] relocatedBytes = Encoding.UTF8.GetBytes(sysDoc.OuterXml);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(relocatedBytes, idSelector, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 7. Unexpected transform (swapped transform order)
        string swappedTransforms = signedXml.Replace(
            "<Transform Algorithm=\"http://www.w3.org/2000/09/xmldsig#enveloped-signature\"/><Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/>",
            "<Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"/><Transform Algorithm=\"http://www.w3.org/2000/09/xmldsig#enveloped-signature\"/>",
            StringComparison.Ordinal);
        string.Equals(signedXml, swappedTransforms, StringComparison.Ordinal).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(swappedTransforms), XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 8. Unexpected XPath transform
        string xpathTransform = signedXml.Replace(
            "http://www.w3.org/2001/10/xml-exc-c14n#",
            "http://www.w3.org/TR/1999/REC-xpath-19991116",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(xpathTransform), XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 9. Multiple signatures
        int sigStart = signedXml.IndexOf("<Signature ", StringComparison.Ordinal);
        int sigEnd = signedXml.IndexOf("</Signature>", StringComparison.Ordinal) + "</Signature>".Length;
        string sigBlock = signedXml[sigStart..sigEnd];
        string doubleSigned = signedXml.Insert(sigEnd, sigBlock);
        XmlSecurityFailureKind multiKind = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(doubleSigned), XmlTargetSelector.WholeDocument, trust)).FailureKind;
        (multiKind is XmlSecurityFailureKind.AmbiguousTarget or XmlSecurityFailureKind.ProfileMismatch).ShouldBeTrue();

        // 10. SHA-1 digest / signature rejection
        string sha1Tampered = signedXml.Replace(XmlSecurityAlgorithmUris.Sha256, "http://www.w3.org/2000/09/xmldsig#sha1", StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(sha1Tampered), XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 11. Already signed input rejected on Sign
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(signed, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert))).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 12. Weak 1024-bit RSA key rejected on Sign
        using var weakRsa = RSA.Create(1024);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(docBytes, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromRsa(weakRsa))).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 13. DTD rejected on Sign and Verify
        byte[] dtdInput = Encoding.UTF8.GetBytes("<!DOCTYPE a [<!ENTITY x 'y'>]><a>&x;</a>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(dtdInput, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert))).FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(dtdInput, XmlTargetSelector.WholeDocument, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);

        // 14. Whole-document Sign/Verify preflight parity: duplicate and non-NCName profile IDs fail closed on Sign
        byte[] wholeDocDupId = Encoding.UTF8.GetBytes("<Root><A Id=\"dup\"/><B Id=\"dup\"/></Root>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(wholeDocDupId, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert))).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);

        byte[] wholeDocInvalidId = Encoding.UTF8.GetBytes("<Root><A Id=\"123-not-ncname\"/></Root>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Sign(wholeDocInvalidId, XmlTargetSelector.WholeDocument, XmlSigningCredentials.FromCertificate(_trustedCert))).FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    [Test]
    public void InclusiveNamespacePrefixes_PreservedAcrossSignAndVerify()
    {
        const string xml =
            "<env:Envelope xmlns:env=\"urn:example:env\" xmlns:q=\"urn:example:qname\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "  <env:Item Id=\"q1\" xsi:type=\"q:CustomType\">payload</env:Item>" +
            "</env:Envelope>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Item", "urn:example:env"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:env")]);

        var signOptions = new XmlSigningOptions
        {
            InclusiveNamespacePrefixes = ["q"],
        };

        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            selector,
            XmlSigningCredentials.FromCertificate(_trustedCert),
            signOptions);

        Encoding.UTF8.GetString(signed).ShouldContain("PrefixList=\"q\"",Shouldly.Case.Sensitive);

        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, selector, CreateTrustPolicy());
        string canonical = Encoding.UTF8.GetString(verified.ToUtf8Bytes());
        canonical.ShouldContain("xmlns:q=\"urn:example:qname\"",Shouldly.Case.Sensitive);
    }

    [Test]
    public void AdmissionGate_Saturated_FailsClosedOnVerify()
    {
        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes("<Doc/>"),
            XmlTargetSelector.WholeDocument,
            XmlSigningCredentials.FromCertificate(_trustedCert));

        using var gate = new XmlSecurityAdmissionGate(1);
        using XmlSecurityAdmissionLease held = gate.AcquireImmediate();

        var verifyOptions = new XmlVerificationOptions { AdmissionGate = gate };
        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(signed, XmlTargetSelector.WholeDocument, CreateTrustPolicy(), verifyOptions));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.ConcurrencyLimitExceeded);
    }

    private static byte[] WrapInSoapEnvelope(string assertionXml) =>
        Encoding.UTF8.GetBytes(
            "<soap:Envelope xmlns:soap=\"http://www.w3.org/2003/05/soap-envelope\" " +
            "xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\">" +
            "<soap:Header><wsse:Security soap:mustUnderstand=\"1\">" +
            assertionXml +
            "</wsse:Security></soap:Header>" +
            "<soap:Body><Payload>UNTRUSTED_SOAP_BODY</Payload></soap:Body>" +
            "</soap:Envelope>");

    private static string ResolveXuaFixturesDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "tools", "XuaVerification", "fixtures");
            if (Directory.Exists(candidate))
                return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Could not locate tools/XuaVerification/fixtures from test output directory.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class NonExportableRsa(RSA inner) : RSA
    {
        public bool WasDisposed { get; private set; }
        public int SignHashCalls { get; private set; }
        public int ExportAttempts { get; private set; }

        public override int KeySize
        {
            get => inner.KeySize;
            set => throw new NotSupportedException();
        }

        public override KeySizes[] LegalKeySizes => inner.LegalKeySizes;

        public override RSAParameters ExportParameters(bool includePrivateParameters)
        {
            ExportAttempts++;
            throw new CryptographicException("Private/public parameter export is disabled on this non-exportable signer.");
        }

        public override void ImportParameters(RSAParameters parameters) =>
            throw new CryptographicException("Import is disabled.");

        public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
        {
            SignHashCalls++;
            return inner.SignHash(hash, hashAlgorithm, padding);
        }

        public override bool TrySignHash(ReadOnlySpan<byte> hash, Span<byte> destination, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding, out int bytesWritten)
        {
            SignHashCalls++;
            return inner.TrySignHash(hash, destination, hashAlgorithm, padding, out bytesWritten);
        }

        public override bool VerifyHash(byte[] hash, byte[] signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            inner.VerifyHash(hash, signature, hashAlgorithm, padding);

        public override bool VerifyHash(ReadOnlySpan<byte> hash, ReadOnlySpan<byte> signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            inner.VerifyHash(hash, signature, hashAlgorithm, padding);

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }
}
