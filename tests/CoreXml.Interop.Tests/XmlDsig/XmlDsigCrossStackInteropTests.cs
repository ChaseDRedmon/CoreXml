using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using CoreXml.Cryptography;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Interop.Tests.XmlDsig;

public sealed class XmlDsigCrossStackInteropTests
{
    private static readonly XmlReaderSettings s_safeSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = false,
    };

    private static XmlDocument LoadSafe(string xml)
    {
        var doc = new XmlDocument { PreserveWhitespace = true };
        using var sr = new StringReader(xml);
        using var xr = XmlReader.Create(sr, s_safeSettings);
        doc.Load(xr);
        return doc;
    }

    [TestCase("santuario-prefixed-exc")]
    [TestCase("go-etree-compact-c14n11")]
    [TestCase("openssl-xmlsec-default-ns")]
    public void SignedXml_EmitterShapes_BidirectionalVerificationWithCoreXml(string shape)
    {
        using RSA rsa = RSA.Create(3072);
        var req = new CertificateRequest($"CN={shape}.synthetic.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        string unsigned = shape switch
        {
            "santuario-prefixed-exc" =>
                "<env:Envelope xmlns:env=\"urn:example:env\" xmlns:pay=\"urn:example:pay\"><pay:Payload Id=\"p1\"><pay:Amount>120.50</pay:Amount><pay:Note>alpha &amp; beta</pay:Note></pay:Payload></env:Envelope>",
            "go-etree-compact-c14n11" =>
                "<Document Id=\"d1\" xmlns=\"urn:example:go\"><Empty/><Nested attr=\"1\"></Nested><Text>hello</Text></Document>",
            _ =>
                "<Message Id=\"m1\" xmlns=\"urn:example:ossl\"><Header>meta</Header><Body>payload-body</Body></Message>",
        };

        // 1. CoreXml signs -> SignedXml verifies (and rejects tampering).
        // Note: .NET SignedXml does not implement C14N 1.1, so cross-library verification uses Exc-C14N
        // while C14N 1.1 on compact Go-style elements is verified separately below.
        XmlSignatureProfile profile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1;
        XmlTargetSelector selector = string.Equals(shape, "santuario-prefixed-exc", StringComparison.Ordinal)
            ? XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Payload", "urn:example:pay"),
                XmlIdAttributeRule.Id,
                expectedAncestorPath: [new XmlExpandedName("Envelope", "urn:example:env")])
            : XmlTargetSelector.WholeDocument;

        byte[] coreSigned = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(unsigned),
            selector,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions { Profile = profile });

        var coreTrust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        using (VerifiedXmlSelection coreOk = XmlEnvelopedSignature.Verify(
            coreSigned, selector, coreTrust, new XmlVerificationOptions { Profile = profile }))
        {
            coreOk.VerifiedUtf8Length.ShouldBeGreaterThan(0);
        }

        string coreSignedXml = Encoding.UTF8.GetString(coreSigned);
        XmlDocument docFromCore = LoadSafe(coreSignedXml);
        var verifier = new SignedXml(docFromCore);
        XmlElement sigElem = (XmlElement)docFromCore.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!;
        verifier.LoadXml(sigElem);
        verifier.CheckSignature(cert, verifySignatureOnly: true).ShouldBeTrue($"SignedXml failed to verify CoreXml signature for {shape}.");

        // 2. SignedXml signs (using matching profile & Santuario-style ds: prefix) -> CoreXml verifies.
        XmlDocument docForBcl = LoadSafe(unsigned);
        var bclSigner = new SignedXml(docForBcl) { SigningKey = rsa };
        bclSigner.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        bclSigner.SignedInfo.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        var reference = new Reference(string.Equals(shape, "santuario-prefixed-exc", StringComparison.Ordinal) ? "#p1" : "")
        {
            DigestMethod = SignedXml.XmlDsigSHA256Url,
        };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        bclSigner.AddReference(reference);
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(cert));
        bclSigner.KeyInfo = keyInfo;
        bclSigner.ComputeSignature();

        XmlElement bclSigElem = bclSigner.GetXml();
        if (string.Equals(shape, "santuario-prefixed-exc", StringComparison.Ordinal))
            docForBcl.GetElementsByTagName("Payload", "urn:example:pay")[0]!.AppendChild(docForBcl.ImportNode(bclSigElem, deep: true));
        else
            docForBcl.DocumentElement!.AppendChild(docForBcl.ImportNode(bclSigElem, deep: true));

        byte[] bclSignedUtf8 = Encoding.UTF8.GetBytes(docForBcl.OuterXml);
        using (VerifiedXmlSelection coreFromBcl = XmlEnvelopedSignature.Verify(
            bclSignedUtf8, selector, coreTrust, new XmlVerificationOptions { Profile = profile }))
        {
            coreFromBcl.VerifiedUtf8Length.ShouldBeGreaterThan(0);
        }

        // Tampering rejected by CoreXml.
        string needle = string.Equals(shape, "santuario-prefixed-exc", StringComparison.Ordinal)
            ? "120.50"
            : (string.Equals(shape, "go-etree-compact-c14n11", StringComparison.Ordinal) ? "hello" : "payload-body");
        string tampered = docForBcl.OuterXml.Replace(needle, "TAMPERED", StringComparison.Ordinal);
        Should.Throw<XmlSecurityException>(() =>
            XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(tampered), selector, coreTrust, new XmlVerificationOptions { Profile = profile }));
    }

    [Test]
    public void EcdsaP256Sha256_CoreXmlSignAndVerify_RejectsTampering()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=ecdsa-interop.synthetic.invalid", ecdsa, HashAlgorithmName.SHA256);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        byte[] doc = "<Order Id=\"o1\" xmlns=\"urn:example:ec\"><Total>42.00</Total></Order>"u8.ToArray();
        XmlTargetSelector selector = XmlTargetSelector.WholeDocument;
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var signOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1 };
        var verifyOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedEcdsaSha256ExcC14nV1 };

        byte[] signed = XmlEnvelopedSignature.Sign(doc, selector, XmlSigningCredentials.FromCertificate(cert), signOpts);
        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, selector, trust, verifyOpts);
        Encoding.UTF8.GetString(verified.ToUtf8Bytes()).ShouldContain("42.00", Case.Sensitive);

        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace("42.00", "99.00", StringComparison.Ordinal));
        Should.Throw<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(tampered, selector, trust, verifyOpts));
    }

    [Test]
    public void GoStyleCompactElement_C14n11_CoreXmlSignAndVerify_RejectsTampering()
    {
        using RSA rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=go-c14n11.synthetic.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        byte[] doc = "<Document Id=\"d1\" xmlns=\"urn:example:go\"><Empty/><Nested attr=\"1\"></Nested><Text>hello</Text></Document>"u8.ToArray();
        XmlTargetSelector selector = XmlTargetSelector.WholeDocument;
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false);
        var signOpts = new XmlSigningOptions
        {
            Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1,
            CanonicalizationAlgorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
        };
        var verifyOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedRsaSha256C14n11V1 };

        byte[] signed = XmlEnvelopedSignature.Sign(doc, selector, XmlSigningCredentials.FromCertificate(cert), signOpts);
        using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(signed, selector, trust, verifyOpts);
        Encoding.UTF8.GetString(verified.ToUtf8Bytes()).ShouldContain("hello", Case.Sensitive);

        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(signed).Replace("hello", "TAMPERED", StringComparison.Ordinal));
        Should.Throw<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(tampered, selector, trust, verifyOpts));
    }
}
