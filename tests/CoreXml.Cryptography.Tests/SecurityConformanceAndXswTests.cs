// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Serialization;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

[XmlRoot("TransferOrder", Namespace = "urn:example:xsw")]
public sealed class XswTransferOrderDto
{
    [XmlAttribute("Id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("Payee", Namespace = "urn:example:xsw")]
    public string Payee { get; set; } = string.Empty;

    [XmlElement("Amount", Namespace = "urn:example:xsw")]
    public int Amount { get; set; }
}

[XmlSerializable(typeof(XswTransferOrderDto))]
public sealed partial class XswTransferOrderXmlContext : XmlSerializerContext
{
}

public sealed class SecurityConformanceAndXswTests : IDisposable
{
    private readonly RSA _rsa;
    private readonly X509Certificate2 _cert;
    private readonly XmlEncryptionRecipient _recipient;
    private readonly StaticRsaDecryptionKeyResolver _decryptionResolver;

    public SecurityConformanceAndXswTests()
    {
        _rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=conformance.stx.invalid", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));
        _cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _recipient = XmlEncryptionRecipient.FromCertificate(_cert, keyName: "conformance-enc-key");
        _decryptionResolver = StaticRsaDecryptionKeyResolver.FromRsa(_rsa, "conformance-enc-key", _cert);
    }

    public void Dispose()
    {
        _cert.Dispose();
        _rsa.Dispose();
    }

    private PinnedCertificateTrustPolicy CreateTrustPolicy() =>
        new([_cert], requireDigitalSignatureKeyUsage: true);

    // =========================================================================
    // 1. Exc-C14N & C14N 1.0/1.1 Idempotency + ReadOnlySequence Parity
    // =========================================================================

    [Test]
    public void Canonicalization_IdempotencyAndFragmentedSequenceParity_AcrossAllSupportedAlgorithms()
    {
        // Rich document exercising shadowed default/prefixed namespaces, xml:space, xml:lang, xml:base,
        // comments, PIs, CDATA, character references, and attribute sorting.
        const string richXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<?pi-top   hello ?>\r\n" +
            "<!-- leading comment -->\r\n" +
            "<outer xmlns=\"urn:outer-def\" xmlns:p=\"urn:p1\" xmlns:q=\"urn:q\" xmlns:unused=\"urn:unused\" " +
            "xml:lang=\"en-US\" xml:space=\"preserve\" xml:base=\"http://example.invalid/a/b/c/\">\r\n" +
            "  <p:mid xmlns=\"\" xmlns:p=\"urn:p2\" xml:base=\"../d/\" z=\"2\" a=\"1 &amp; &#x9;&#xA;&#xD;\">\r\n" +
            "    <inner xml:lang=\"fr-FR\" xml:base=\"sub/file.xml\">\r\n" +
            "      <p:leaf><![CDATA[x<y&z>w\r\n]]></p:leaf>\r\n" +
            "      <empty/>\r\n" +
            "      <!-- inner comment -->\r\n" +
            "    </inner>\r\n" +
            "  </p:mid>\r\n" +
            "  <p:sibling/>\r\n" +
            "</outer>\r\n" +
            "<!-- trailing comment -->\r\n";

        byte[] utf8 = Encoding.UTF8.GetBytes(richXml);

        (string Label, XmlCanonicalizationOptions Options)[] wholeDocCases =
        [
            ("ExcC14n10WithoutComments", new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments }),
            ("ExcC14n10WithComments", new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments }),
            ("ExcC14n10PrefixListDefaultAndExplicit", new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
                InclusiveNamespacePrefixes = ["#default", "q", "p"],
            }),
            ("ExcC14n10WithCommentsPrefixList", new XmlCanonicalizationOptions
            {
                Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
                InclusiveNamespacePrefixes = ["#default", "q"],
            }),
            ("InclusiveC14n10WithoutComments", new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments }),
            ("InclusiveC14n11WithoutComments", new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments }),
            ("InclusiveC14n11WithComments", new XmlCanonicalizationOptions { Algorithm = XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments }),
        ];

        foreach ((string label, XmlCanonicalizationOptions options) in wholeDocCases)
        {
            byte[] pass1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, options);
            byte[] pass2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(pass1, options);
            pass1.AsSpan().SequenceEqual(pass2).ShouldBeTrue(                $"Idempotency failed for {label}:\nPass1: {Encoding.UTF8.GetString(pass1)}\nPass2: {Encoding.UTF8.GetString(pass2)}");

            // 1-byte and multi-segment (3-byte, 7-byte) ReadOnlySequence parity
            foreach (int chunkSize in new[] { 1, 3, 7 })
            {
                ReadOnlySequence<byte> seq = BuildFragmentedSequence(utf8, chunkSize);
                byte[] seqCanon = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(seq, options);
                pass1.AsSpan().SequenceEqual(seqCanon).ShouldBeTrue(                    $"Fragmented sequence parity failed for {label} (chunkSize={chunkSize}).");

                byte[] expectedDigest = Utf8Canonicalizer.ComputeDigest(utf8, XmlDigestAlgorithm.Sha256, options);
                byte[] seqDigest = Utf8Canonicalizer.ComputeDigest(seq, XmlDigestAlgorithm.Sha256, options);
                seqDigest.ShouldBe(expectedDigest);
                seqDigest.ShouldBe(SHA256.HashData(pass1));
            }
        }

        // Subtree C14N 1.1 with xml:base join + xml:space + xml:lang inheritance idempotency
        const string subtreeXml =
            "<env:Envelope xmlns:env=\"urn:env\" xmlns:p=\"urn:p1\" xml:base=\"http://example.invalid/dir1/dir2/\" xml:space=\"preserve\" xml:lang=\"en\">" +
            "  <env:Body xml:base=\"../sub/\">" +
            "    <p:Item Id=\"sub1\" xmlns=\"\" xml:base=\"leaf.xml\" xml:lang=\"de\"><!-- c --><child/></p:Item>" +
            "  </env:Body>" +
            "</env:Envelope>";
        byte[] subtreeBytes = Encoding.UTF8.GetBytes(subtreeXml);
        XmlTargetSelector subtreeSel = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Item", "urn:p1"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:env"), new XmlExpandedName("Body", "urn:env")]);

        foreach (XmlCanonicalizationAlgorithm alg in new[]
        {
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n10WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments,
            XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments,
        })
        {
            var subOpts = new XmlCanonicalizationOptions { Algorithm = alg, TargetSelector = subtreeSel };
            byte[] subPass1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(subtreeBytes, subOpts);

            // Re-canonicalizing the extracted subtree as a whole document MUST be idempotent!
            var wholeOpts = new XmlCanonicalizationOptions { Algorithm = alg };
            byte[] subPass2 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(subPass1, wholeOpts);
            subPass1.AsSpan().SequenceEqual(subPass2).ShouldBeTrue(                $"Subtree idempotency failed for {alg}:\nPass1: {Encoding.UTF8.GetString(subPass1)}\nPass2: {Encoding.UTF8.GetString(subPass2)}");

            // C14N 1.1 resolves relative xml:base onto the subtree root; C14N 1.0/Exc-C14N do not join relative xml:base
            string subText = Encoding.UTF8.GetString(subPass1);
            if (alg is XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments or XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments)
            {
                subText.ShouldContain("xml:base=\"http://example.invalid/dir1/sub/leaf.xml\"",Shouldly.Case.Sensitive);
                subText.ShouldContain("xml:space=\"preserve\"",Shouldly.Case.Sensitive);
            }

            // 1-byte fragmented ReadOnlySequence parity on subtree selection
            ReadOnlySequence<byte> seq1 = BuildFragmentedSequence(subtreeBytes, 1);
            byte[] subSeq1 = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(seq1, subOpts);
            subSeq1.ShouldBe(subPass1);
        }
    }

    // =========================================================================
    // 2. XMLDSig XSW & Parser-to-Consumer Binding
    // =========================================================================

    [Test]
    public void XmlDsigXsw_CloneAndWrapInHeaderWrapperExtensionsAndDsObject_AllFailClosed()
    {
        const string envelopeXml =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:app=\"urn:example:xsw\">" +
            "<s:Header/>" +
            "<s:Body>" +
            "<app:TransferOrder Id=\"ord-100\"><app:Payee>Alice</app:Payee><app:Amount>100</app:Amount></app:TransferOrder>" +
            "</s:Body>" +
            "</s:Envelope>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("TransferOrder", "urn:example:xsw"),
            XmlIdAttributeRule.Id,
            [
                new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope"),
                new XmlExpandedName("Body", "http://www.w3.org/2003/05/soap-envelope"),
            ]);

        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(envelopeXml),
            selector,
            XmlSigningCredentials.FromCertificate(_cert));

        string signedXml = Encoding.UTF8.GetString(signed);
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        // Extract the signed <app:TransferOrder ...>...</app:TransferOrder> element via XmlDocument
        static XmlDocument LoadXml(string xml)
        {
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            doc.LoadXml(xml);
            return doc;
        }

        // Attack A: Clone-and-wrap signed element inside <s:Header><Wrapper>, replace <s:Body> with attacker TransferOrder (same Id or different Id)
        {
            XmlDocument doc = LoadXml(signedXml);
            XmlElement header = (XmlElement)doc.GetElementsByTagName("Header", "http://www.w3.org/2003/05/soap-envelope")[0]!;
            XmlElement body = (XmlElement)doc.GetElementsByTagName("Body", "http://www.w3.org/2003/05/soap-envelope")[0]!;
            XmlElement signedOrder = (XmlElement)body.FirstChild!;
            body.RemoveChild(signedOrder);

            XmlElement wrapper = doc.CreateElement("Wrapper", "urn:example:xsw");
            wrapper.AppendChild(signedOrder);
            header.AppendChild(wrapper);

            // Attacker active body without signature (different Id so it's not caught merely by duplicate ID)
            XmlElement evilOrder = doc.CreateElement("app", "TransferOrder", "urn:example:xsw");
            evilOrder.SetAttribute("Id", "ord-evil");
            evilOrder.InnerXml = "<app:Payee xmlns:app=\"urn:example:xsw\">Mallory</app:Payee><app:Amount xmlns:app=\"urn:example:xsw\">999999</app:Amount>";
            body.AppendChild(evilOrder);

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(doc.OuterXml), selector, trust));
            (ex.FailureKind is XmlSecurityFailureKind.ProfileMismatch or XmlSecurityFailureKind.TargetNotFound or XmlSecurityFailureKind.AmbiguousTarget).ShouldBeTrue(                $"Unexpected failure kind for Header/Wrapper XSW: {ex.FailureKind} ({ex.FailureCode})");
        }

        // Attack B: Clone-and-wrap signed element inside <Extensions> inside <s:Body> while mutating active <app:TransferOrder>
        {
            XmlDocument doc = LoadXml(signedXml);
            XmlElement body = (XmlElement)doc.GetElementsByTagName("Body", "http://www.w3.org/2003/05/soap-envelope")[0]!;
            XmlElement signedOrder = (XmlElement)body.FirstChild!;
            body.RemoveChild(signedOrder);

            XmlElement extensions = doc.CreateElement("Extensions", "urn:example:xsw");
            extensions.AppendChild(signedOrder);
            body.AppendChild(extensions);

            XmlElement evilOrder = doc.CreateElement("app", "TransferOrder", "urn:example:xsw");
            evilOrder.SetAttribute("Id", "ord-evil-ext");
            evilOrder.InnerXml = "<app:Payee xmlns:app=\"urn:example:xsw\">Mallory</app:Payee><app:Amount xmlns:app=\"urn:example:xsw\">50000</app:Amount>";
            body.AppendChild(evilOrder);

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(doc.OuterXml), selector, trust));
            (ex.FailureKind is XmlSecurityFailureKind.ProfileMismatch or XmlSecurityFailureKind.TargetNotFound or XmlSecurityFailureKind.AmbiguousTarget).ShouldBeTrue(                $"Unexpected failure kind for Extensions XSW: {ex.FailureKind} ({ex.FailureCode})");
        }

        // Attack C: Move signed element inside <ds:Object> inside a forged/relocated signature while mutating active body
        {
            XmlDocument doc = LoadXml(signedXml);
            XmlElement body = (XmlElement)doc.GetElementsByTagName("Body", "http://www.w3.org/2003/05/soap-envelope")[0]!;
            XmlElement signedOrder = (XmlElement)body.FirstChild!;
            XmlElement sig = (XmlElement)signedOrder.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;

            XmlElement clonedOrder = (XmlElement)signedOrder.CloneNode(deep: true);
            XmlElement clonedSig = (XmlElement)clonedOrder.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
            clonedOrder.RemoveChild(clonedSig);

            // Mutate active order's amount and hide original inside ds:Object
            signedOrder.GetElementsByTagName("Amount", "urn:example:xsw")[0]!.InnerText = "999999";
            XmlElement dsObj = doc.CreateElement("Object", "http://www.w3.org/2000/09/xmldsig#");
            dsObj.AppendChild(clonedOrder);
            sig.AppendChild(dsObj);

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(doc.OuterXml), selector, trust));
            (ex.FailureKind is XmlSecurityFailureKind.AmbiguousTarget or XmlSecurityFailureKind.ProfileMismatch or XmlSecurityFailureKind.AuthenticationFailed).ShouldBeTrue(                $"Unexpected failure kind for ds:Object XSW: {ex.FailureKind} ({ex.FailureCode})");
        }
    }

    [Test]
    public void XmlDsigXsw_DuplicateIdsBeforeAndAfterTarget_AcrossIdWsuIdAndSamlId_FailClosed()
    {
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        // 1. Standard Id before and after target
        {
            const string xml = "<Env><Target Id=\"id1\">ok</Target></Env>";
            var sel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Target", string.Empty), XmlIdAttributeRule.Id, [new XmlExpandedName("Env", string.Empty)]);
            byte[] signed = XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(xml), sel, XmlSigningCredentials.FromCertificate(_cert));
            string s = Encoding.UTF8.GetString(signed);

            string dupBefore = s.Replace("<Target ", "<Decoy Id=\"id1\"/><Target ", StringComparison.Ordinal);
            string dupAfter = s.Replace("</Env>", "<Decoy Id=\"id1\"/></Env>", StringComparison.Ordinal);

            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupBefore), sel, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupAfter), sel, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        }

        // 2. SAML ID before and after target
        {
            const string xml = "<Env><Assertion xmlns=\"urn:oasis:names:tc:SAML:2.0:assertion\" ID=\"_saml1\">ok</Assertion></Env>";
            var sel = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
                XmlIdAttributeRule.SamlId,
                [new XmlExpandedName("Env", string.Empty)]);
            var signOpts = new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 };
            var verifyOpts = new XmlVerificationOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 };

            byte[] signed = XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(xml), sel, XmlSigningCredentials.FromCertificate(_cert), signOpts);
            string s = Encoding.UTF8.GetString(signed);

            string dupBefore = s.Replace("<Assertion ", "<Decoy ID=\"_saml1\"/><Assertion ", StringComparison.Ordinal);
            string dupAfter = s.Replace("</Env>", "<Decoy ID=\"_saml1\"/></Env>", StringComparison.Ordinal);

            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupBefore), sel, trust, verifyOpts)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupAfter), sel, trust, verifyOpts)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        }

        // 3. wsu:Id before and after target
        {
            const string wsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
            string xml = $"<Env xmlns:wsu=\"{wsuNs}\"><Body wsu:Id=\"_wsu1\">ok</Body></Env>";
            var wsuProfile = new XmlSignatureProfile(
                "stx-test-wsu-enveloped/v1",
                [XmlSignatureAlgorithm.RsaSha256],
                [XmlDigestAlgorithm.Sha256],
                [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
                [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
                XmlIdAttributeRule.WsuId);
            var sel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", string.Empty), XmlIdAttributeRule.WsuId, [new XmlExpandedName("Env", string.Empty)]);

            byte[] signed = XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(xml), sel, XmlSigningCredentials.FromCertificate(_cert), new XmlSigningOptions { Profile = wsuProfile });
            string s = Encoding.UTF8.GetString(signed);

            string dupBefore = s.Replace("<Body ", "<Decoy wsu:Id=\"_wsu1\"/><Body ", StringComparison.Ordinal);
            string dupAfter = s.Replace("</Env>", "<Decoy wsu:Id=\"_wsu1\"/></Env>", StringComparison.Ordinal);

            var vOpts = new XmlVerificationOptions { Profile = wsuProfile };
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupBefore), sel, trust, vOpts)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(dupAfter), sel, trust, vOpts)).FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        }
    }

    [Test]
    public void XmlDsigXsw_CrossIdAttributeCollisions_RejectedUnderMultiRuleAndNeverHijackUnderSingleRule()
    {
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        // 1. Multi-rule profile recognizing BOTH Id and ID rejects cross-attribute collision (Id="x" + ID="x") as AmbiguousTarget
        {
            XmlSignatureProfile dualIdProfile = XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1
                .WithAdditionalIdAttributeRules([XmlIdAttributeRule.SamlId]);
            var sel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Item", string.Empty), XmlIdAttributeRule.Id, [new XmlExpandedName("Root", string.Empty)]);
            byte[] signed = XmlEnvelopedSignature.Sign(
                Encoding.UTF8.GetBytes("<Root><Item Id=\"x\">legit</Item></Root>"),
                sel,
                XmlSigningCredentials.FromCertificate(_cert),
                new XmlSigningOptions { Profile = dualIdProfile });
            string colliding = Encoding.UTF8.GetString(signed).Replace("<Item ", "<Decoy ID=\"x\">evil</Decoy><Item ", StringComparison.Ordinal);

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(colliding), sel, trust, new XmlVerificationOptions { Profile = dualIdProfile }));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        }

        // 2. Multi-rule profile recognizing BOTH wsu:Id and xml:id rejects cross-attribute collision (wsu:Id="x" + xml:id="x") as AmbiguousTarget
        {
            const string wsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
            XmlSignatureProfile wsuAndXmlIdProfile = new XmlSignatureProfile(
                "stx-test-wsu-xmlid/v1",
                [XmlSignatureAlgorithm.RsaSha256],
                [XmlDigestAlgorithm.Sha256],
                [XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments],
                [XmlTransformAlgorithm.EnvelopedSignature, XmlTransformAlgorithm.ExclusiveC14n10WithoutComments],
                XmlIdAttributeRule.WsuId)
                .WithAdditionalIdAttributeRules([XmlIdAttributeRule.XmlId]);

            var sel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Item", string.Empty), XmlIdAttributeRule.WsuId, [new XmlExpandedName("Root", string.Empty)]);
            byte[] signed = XmlEnvelopedSignature.Sign(
                Encoding.UTF8.GetBytes($"<Root xmlns:wsu=\"{wsuNs}\"><Item wsu:Id=\"x\">legit</Item></Root>"),
                sel,
                XmlSigningCredentials.FromCertificate(_cert),
                new XmlSigningOptions { Profile = wsuAndXmlIdProfile });
            string colliding = Encoding.UTF8.GetString(signed).Replace("<Item ", "<Decoy xml:id=\"x\">evil</Decoy><Item ", StringComparison.Ordinal);

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(colliding), sel, trust, new XmlVerificationOptions { Profile = wsuAndXmlIdProfile }));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
        }

        // 3. Single-rule profile (only Id): even if an attacker inserts a foreign ID="x" sibling BEFORE the target,
        //    the verifier strictly resolves only the rule-matched target (or fails closed) and NEVER exposes the decoy.
        {
            var sel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Item", string.Empty), XmlIdAttributeRule.Id, [new XmlExpandedName("Root", string.Empty)]);
            byte[] signed = XmlEnvelopedSignature.Sign(
                Encoding.UTF8.GetBytes("<Root><Item Id=\"x\">legit</Item></Root>"),
                sel,
                XmlSigningCredentials.FromCertificate(_cert));
            string foreignSibling = Encoding.UTF8.GetString(signed).Replace("<Item ", "<Item ID=\"x\">evil</Item><Item ", StringComparison.Ordinal);

            using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(foreignSibling), sel, trust);
            string verifiedXml = Encoding.UTF8.GetString(verified.ToUtf8Bytes());
            verifiedXml.ShouldContain("legit",Shouldly.Case.Sensitive);
            verifiedXml.ShouldNotContain("evil",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void XmlDsigXsw_RelocatedTarget_NamespaceScopeShift_AndPrefixListTampering_AllFailClosed()
    {
        PinnedCertificateTrustPolicy trust = CreateTrustPolicy();

        // 1. Relocated signed element violating ExpectedAncestorPath
        {
            const string xml = "<Env><SlotA><Item Id=\"t1\">val</Item></SlotA><SlotB/></Env>";
            var selA = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Item", string.Empty),
                XmlIdAttributeRule.Id,
                [new XmlExpandedName("Env", string.Empty), new XmlExpandedName("SlotA", string.Empty)]);

            byte[] signed = XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(xml), selA, XmlSigningCredentials.FromCertificate(_cert));
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            doc.LoadXml(Encoding.UTF8.GetString(signed));
            XmlElement item = (XmlElement)doc.GetElementsByTagName("Item")[0]!;
            doc.GetElementsByTagName("SlotA")[0]!.RemoveChild(item);
            doc.GetElementsByTagName("SlotB")[0]!.AppendChild(item);

            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(doc.OuterXml), selA, trust));
            (ex.FailureKind is XmlSecurityFailureKind.ProfileMismatch or XmlSecurityFailureKind.TargetNotFound).ShouldBeTrue();
        }

        // 2. Namespace prefix & default-namespace scope shift around signed target element
        {
            const string xml =
                "<env:Envelope xmlns:env=\"urn:env\" xmlns=\"urn:def-v1\" xmlns:p=\"urn:p-v1\">" +
                "<env:Body><Item Id=\"ns1\"><p:Tag>data</p:Tag><Child>inner</Child></Item></env:Body>" +
                "</env:Envelope>";
            var sel = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Item", "urn:def-v1"),
                XmlIdAttributeRule.Id,
                [new XmlExpandedName("Envelope", "urn:env"), new XmlExpandedName("Body", "urn:env")]);

            byte[] signed = XmlEnvelopedSignature.Sign(Encoding.UTF8.GetBytes(xml), sel, XmlSigningCredentials.FromCertificate(_cert));
            string s = Encoding.UTF8.GetString(signed);

            // Shift outer prefix p -> urn:p-evil: Exc-C14N binds p on <p:Tag>, so digest MUST fail!
            string shiftedPrefix = s.Replace("xmlns:p=\"urn:p-v1\"", "xmlns:p=\"urn:p-evil\"", StringComparison.Ordinal);
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(shiftedPrefix), sel, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

            // Shift outer default namespace -> urn:def-evil: target expanded name changes -> TargetNotFound/ProfileMismatch!
            string shiftedDefault = s.Replace("xmlns=\"urn:def-v1\"", "xmlns=\"urn:def-evil\"", StringComparison.Ordinal);
            XmlSecurityException defEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(shiftedDefault), sel, trust));
            (defEx.FailureKind is XmlSecurityFailureKind.TargetNotFound or XmlSecurityFailureKind.ProfileMismatch or XmlSecurityFailureKind.AuthenticationFailed).ShouldBeTrue();
        }

        // 3. InclusiveNamespaces PrefixList tampering / stripping on signed XML
        {
            const string xml =
                "<env:Envelope xmlns:env=\"urn:env\" xmlns:q=\"urn:qname\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<env:Item Id=\"pl1\" xsi:type=\"q:TypeA\">payload</env:Item>" +
                "</env:Envelope>";
            var sel = XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Item", "urn:env"),
                XmlIdAttributeRule.Id,
                [new XmlExpandedName("Envelope", "urn:env")]);

            byte[] signed = XmlEnvelopedSignature.Sign(
                Encoding.UTF8.GetBytes(xml),
                sel,
                XmlSigningCredentials.FromCertificate(_cert),
                new XmlSigningOptions { InclusiveNamespacePrefixes = ["q"] });
            string s = Encoding.UTF8.GetString(signed);
            s.ShouldContain("PrefixList=\"q\"",Shouldly.Case.Sensitive);

            // Tamper PrefixList value ("q" -> "env")
            string tamperedPl = s.Replace("PrefixList=\"q\"", "PrefixList=\"env\"", StringComparison.Ordinal);
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(tamperedPl), sel, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);

            // Strip InclusiveNamespaces element completely
            int incStart = s.IndexOf("<ec:InclusiveNamespaces", StringComparison.Ordinal);
            if (incStart < 0)
                incStart = s.IndexOf("<InclusiveNamespaces", StringComparison.Ordinal);
            (incStart >= 0).ShouldBeTrue("Expected InclusiveNamespaces element in signed XML.");
            int incEnd = s.IndexOf("/>", incStart, StringComparison.Ordinal) + 2;
            string strippedPl = string.Concat(s.AsSpan(0, incStart), s.AsSpan(incEnd));
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEnvelopedSignature.Verify(Encoding.UTF8.GetBytes(strippedPl), sel, trust)).FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        }
    }

    [Test]
    public void ParserToConsumerBinding_UnsignedDecoySiblingBesideSignedTarget_DeserializeReturnsOnlySignedNode()
    {
        const string envelopeXml =
            "<Envelope xmlns=\"urn:example:env\">" +
            "<TransferOrder xmlns=\"urn:example:xsw\" Id=\"signed-order\"><Payee>TrustedPayee</Payee><Amount>250</Amount></TransferOrder>" +
            "</Envelope>";

        var selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("TransferOrder", "urn:example:xsw"),
            XmlIdAttributeRule.Id,
            [new XmlExpandedName("Envelope", "urn:example:env")]);

        byte[] signed = XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(envelopeXml),
            selector,
            XmlSigningCredentials.FromCertificate(_cert));

        // Inject an unsigned decoy sibling (no Id attribute, different element or same element name without Id) BEFORE the signed node!
        // Note: same-name sibling without Id tests that only the signed #signed-order target is bound and deserialized.
        string withDecoy = Encoding.UTF8.GetString(signed).Replace(
            "<TransferOrder ",
            "<UnsignedDecoy xmlns=\"urn:example:xsw\"><Payee>AttackerPayee</Payee><Amount>999999</Amount></UnsignedDecoy><TransferOrder ",
            StringComparison.Ordinal);

        using VerifiedXmlSelection selection = XmlEnvelopedSignature.Verify(
            Encoding.UTF8.GetBytes(withDecoy),
            selector,
            CreateTrustPolicy());

        XswTransferOrderDto? fromGenerated = selection.Deserialize<XswTransferOrderDto>(XswTransferOrderXmlContext.Default);
        XswTransferOrderDto? fromReflection = selection.Deserialize<XswTransferOrderDto>();

        fromGenerated.ShouldNotBeNull();
        fromReflection.ShouldNotBeNull();
        fromGenerated.Id.ShouldBe("signed-order");
        fromGenerated.Payee.ShouldBe("TrustedPayee");
        fromGenerated.Amount.ShouldBe(250);
        fromReflection.Payee.ShouldBe("TrustedPayee");
        fromReflection.Amount.ShouldBe(250);
        Encoding.UTF8.GetString(selection.ToUtf8Bytes()).ShouldNotContain("AttackerPayee",Shouldly.Case.Sensitive);
    }

    // =========================================================================
    // 3. XML Encryption 1.1 Edge Cases
    // =========================================================================

    [Test]
    public void XmlEncryption11_InvalidUtf8InsideAuthenticatedCiphertext_RejectedCleanly()
    {
        // Validly authenticated AES-256-GCM ciphertext whose decrypted bytes contain illegal UTF-8 sequences (0xFF, 0xFE, lone continuation 0x80)
        byte[] badUtf8Element = [.. Encoding.ASCII.GetBytes("<Bad>"), 0xFF, 0xFE, 0x80, .. Encoding.ASCII.GetBytes("</Bad>")];
        byte[] encryptedElem = CraftAuthenticatedEncryptedData(badUtf8Element, XmlEncryptionMode.Element);

        XmlSecurityException exElem = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encryptedElem, XmlTargetSelector.WholeDocument, _decryptionResolver));
        exElem.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);

        // Also test invalid UTF-8 inside #Content mode
        byte[] badUtf8Content = [0x41, 0xC0, 0xAF, 0xFE, 0xFF]; // overlong + invalid bytes
        byte[] innerEnc = CraftAuthenticatedEncryptedData(badUtf8Content, XmlEncryptionMode.Content);
        byte[] wrappedContent = Encoding.UTF8.GetBytes($"<Wrap Id=\"w1\">{Encoding.UTF8.GetString(innerEnc)}</Wrap>");
        var wrapSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Wrap", string.Empty), XmlIdAttributeRule.Id);

        XmlSecurityException exContent = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(wrappedContent, wrapSel, _decryptionResolver));
        exContent.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    [Test]
    public void XmlEncryption11_EmptyContent28ByteCiphertextRoundTrip_VsEmptyElementRejection()
    {
        // 1. Empty #Content plaintext -> exact 28-byte AES-GCM wire ciphertext (12B IV + 0B CT + 16B tag) round-trips cleanly
        byte[] emptyContentEnc = CraftAuthenticatedEncryptedData(ReadOnlySpan<byte>.Empty, XmlEncryptionMode.Content, out int wireCipherLength);
        wireCipherLength.ShouldBe(28);

        byte[] wrapped = Encoding.UTF8.GetBytes($"<Container Id=\"c1\">{Encoding.UTF8.GetString(emptyContentEnc)}</Container>");
        var containerSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Container", string.Empty), XmlIdAttributeRule.Id);

        using (DecryptedXmlResult decrypted = XmlEncryption.Decrypt(wrapped, containerSel, _decryptionResolver))
        {
            decrypted.Mode.ShouldBe(XmlEncryptionMode.Content);
            decrypted.ToDecryptedUtf8Bytes().ShouldBeEmpty();
            Encoding.UTF8.GetString(decrypted.ToReconstructedDocumentUtf8Bytes()).ShouldBe("<Container Id=\"c1\"></Container>");
        }

        // 2. Empty #Element plaintext (28-byte ciphertext) -> MUST fail closed because #Element requires a single well-formed XML element!
        byte[] emptyElemEnc = CraftAuthenticatedEncryptedData(ReadOnlySpan<byte>.Empty, XmlEncryptionMode.Element, out int elemCipherLen);
        elemCipherLen.ShouldBe(28);

        XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(emptyElemEnc, XmlTargetSelector.WholeDocument, _decryptionResolver));
        ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
    }

    [Test]
    public void XmlEncryption11_OmittedOrUnknownEncryptedDataType_RejectedFailClosed()
    {
        byte[] valid = XmlEncryption.Encrypt(
            Encoding.UTF8.GetBytes("<Secret>hello</Secret>"),
            XmlTargetSelector.WholeDocument,
            XmlEncryptionMode.Element,
            _recipient);
        string validXml = Encoding.UTF8.GetString(valid);

        // 1. Omitted Type attribute
        string omittedType = validXml.Replace(" Type=\"http://www.w3.org/2001/04/xmlenc#Element\"", string.Empty, StringComparison.Ordinal);
        string.Equals(validXml, omittedType, StringComparison.Ordinal).ShouldBeFalse();
        XmlSecurityException omittedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(omittedType), XmlTargetSelector.WholeDocument, _decryptionResolver));
        omittedEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 2. Unknown Type URI
        string unknownType = validXml.Replace(
            "http://www.w3.org/2001/04/xmlenc#Element",
            "http://www.w3.org/2001/04/xmlenc#ArbitraryBinary",
            StringComparison.Ordinal);
        XmlSecurityException unknownEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(unknownType), XmlTargetSelector.WholeDocument, _decryptionResolver));
        unknownEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
    }

    [Test]
    public void XmlEncryption11_MultipleSiblingEncryptedData_TargetedSelectionAndResourceLimits()
    {
        // Build a document with two sibling elements, encrypt both individually with distinct IDs
        byte[] initial = Encoding.UTF8.GetBytes(
            "<Batch xmlns=\"urn:example:batch\">" +
            "<First Id=\"item-1\">FIRST_SECRET</First>" +
            "<Second Id=\"item-2\">SECOND_SECRET</Second>" +
            "</Batch>");

        var batchName = new XmlExpandedName("Batch", "urn:example:batch");
        var firstName = new XmlExpandedName("First", "urn:example:batch");
        var secondName = new XmlExpandedName("Second", "urn:example:batch");
        var itemName = new XmlExpandedName("Item", "urn:example:batch");
        var edName = new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace);

        // Encrypt <First> (#Element) with EncryptedData Id="ed-1"
        byte[] encFirst = XmlEncryption.Encrypt(
            initial,
            XmlTargetSelector.ForIdentifiedElement(firstName, XmlIdAttributeRule.Id, [batchName]),
            XmlEncryptionMode.Element,
            _recipient,
            encryptedDataId: "ed-1");

        // Encrypt sibling <Second> (#Element) with EncryptedData Id="ed-2" -> now <Batch> has two sibling <xenc:EncryptedData> elements!
        byte[] encBoth = XmlEncryption.Encrypt(
            encFirst,
            XmlTargetSelector.ForIdentifiedElement(secondName, XmlIdAttributeRule.Id, [batchName]),
            XmlEncryptionMode.Element,
            _recipient,
            encryptedDataId: "ed-2");

        string bothText = Encoding.UTF8.GetString(encBoth);
        bothText.ShouldNotContain("FIRST_SECRET",Shouldly.Case.Sensitive);
        bothText.ShouldNotContain("SECOND_SECRET",Shouldly.Case.Sensitive);
        bothText.ShouldContain("Id=\"ed-1\"",Shouldly.Case.Sensitive);
        bothText.ShouldContain("Id=\"ed-2\"",Shouldly.Case.Sensitive);

        // Selecting <xenc:EncryptedData> without distinguishing when 2 siblings exist MUST fail closed as AmbiguousTarget!
        var ambiguousSel = XmlTargetSelector.ForIdentifiedElement(edName, XmlIdAttributeRule.Id, [batchName]);
        XmlSecurityException ambigEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encBoth, ambiguousSel, _decryptionResolver));
        ambigEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);

        // Targeted selection via distinct parent wrappers (<SlotA> / <SlotB>) allows decrypting each sibling independently!
        byte[] slotted = Encoding.UTF8.GetBytes(
            "<Batch xmlns=\"urn:example:batch\">" +
            "<SlotA><Item Id=\"s1\">SLOT_A_SECRET</Item></SlotA>" +
            "<SlotB><Item Id=\"s2\">SLOT_B_SECRET</Item></SlotB>" +
            "</Batch>");
        var slotA = new XmlExpandedName("SlotA", "urn:example:batch");
        var slotB = new XmlExpandedName("SlotB", "urn:example:batch");

        byte[] encSlotA = XmlEncryption.Encrypt(slotted, XmlTargetSelector.ForIdentifiedElement(itemName, XmlIdAttributeRule.Id, [batchName, slotA]), XmlEncryptionMode.Element, _recipient, encryptedDataId: "ed-a");
        byte[] encBothSlots = XmlEncryption.Encrypt(encSlotA, XmlTargetSelector.ForIdentifiedElement(itemName, XmlIdAttributeRule.Id, [batchName, slotB]), XmlEncryptionMode.Element, _recipient, encryptedDataId: "ed-b");

        var selSlotA = XmlTargetSelector.ForIdentifiedElement(edName, XmlIdAttributeRule.Id, [batchName, slotA]);
        var selSlotB = XmlTargetSelector.ForIdentifiedElement(edName, XmlIdAttributeRule.Id, [batchName, slotB]);

        using (DecryptedXmlResult decA = XmlEncryption.Decrypt(encBothSlots, selSlotA, _decryptionResolver))
        {
            Encoding.UTF8.GetString(decA.ToDecryptedUtf8Bytes()).ShouldContain("SLOT_A_SECRET",Shouldly.Case.Sensitive);
            Encoding.UTF8.GetString(decA.ToReconstructedDocumentUtf8Bytes()).ShouldNotContain("SLOT_B_SECRET",Shouldly.Case.Sensitive);
            Encoding.UTF8.GetString(decA.ToReconstructedDocumentUtf8Bytes()).ShouldContain("Id=\"ed-b\"",Shouldly.Case.Sensitive);
        }

        using (DecryptedXmlResult decB = XmlEncryption.Decrypt(encBothSlots, selSlotB, _decryptionResolver))
        {
            Encoding.UTF8.GetString(decB.ToDecryptedUtf8Bytes()).ShouldContain("SLOT_B_SECRET",Shouldly.Case.Sensitive);
            Encoding.UTF8.GetString(decB.ToReconstructedDocumentUtf8Bytes()).ShouldNotContain("SLOT_A_SECRET",Shouldly.Case.Sensitive);
            Encoding.UTF8.GetString(decB.ToReconstructedDocumentUtf8Bytes()).ShouldContain("Id=\"ed-a\"",Shouldly.Case.Sensitive);
        }

        // Resource limits: MaxEncryptedNodes (encBothSlots has 2 EncryptedData + 2 EncryptedKey = 4 encrypted nodes)
        XmlSecurityException maxNodesEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encBothSlots, selSlotA, _decryptionResolver, new XmlDecryptionOptions
            {
                Limits = new XmlSecurityLimits { MaxEncryptedNodes = 3 },
            }));
        maxNodesEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        // Resource limits: MaxDecodedBase64Bytes (2048-bit RSA wrapped key alone is 256 bytes + GCM ciphertext)
        XmlSecurityException maxB64Ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encBothSlots, selSlotA, _decryptionResolver, new XmlDecryptionOptions
            {
                Limits = new XmlSecurityLimits { MaxDecodedBase64Bytes = 128 },
            }));
        maxB64Ex.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
    }

    private byte[] CraftAuthenticatedEncryptedData(ReadOnlySpan<byte> rawPlaintext, XmlEncryptionMode mode) =>
        CraftAuthenticatedEncryptedData(rawPlaintext, mode, out _);

    private byte[] CraftAuthenticatedEncryptedData(ReadOnlySpan<byte> rawPlaintext, XmlEncryptionMode mode, out int wireCipherLength)
    {
        byte[] cek = RandomNumberGenerator.GetBytes(32);
        byte[] iv = RandomNumberGenerator.GetBytes(12);
        byte[] ct = new byte[rawPlaintext.Length];
        byte[] tag = new byte[16];
        using (var gcm = new AesGcm(cek, 16))
            gcm.Encrypt(iv, rawPlaintext, ct, tag);

        byte[] wire = new byte[12 + ct.Length + 16];
        iv.CopyTo(wire, 0);
        ct.CopyTo(wire, 12);
        tag.CopyTo(wire, 12 + ct.Length);
        wireCipherLength = wire.Length;

        byte[] wrapped = _rsa.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);
        string typeUri = mode == XmlEncryptionMode.Element
            ? "http://www.w3.org/2001/04/xmlenc#Element"
            : "http://www.w3.org/2001/04/xmlenc#Content";
        return Encoding.UTF8.GetBytes(
            $"<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"{typeUri}\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#rsa-oaep\">" +
            "<ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<xenc11:MGF xmlns:xenc11=\"http://www.w3.org/2009/xmlenc11#\" Algorithm=\"http://www.w3.org/2009/xmlenc11#mgf1sha256\"/>" +
            "</xenc:EncryptionMethod>" +
            "<ds:KeyInfo><ds:KeyName>conformance-enc-key</ds:KeyName></ds:KeyInfo>" +
            $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wrapped)}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedKey></ds:KeyInfo>" +
            $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wire)}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>");
    }

    private static ReadOnlySequence<byte> BuildFragmentedSequence(byte[] data, int chunkSize)
    {
        if (data.Length <= chunkSize)
            return new ReadOnlySequence<byte>(data);

        ChunkSegment? first = null;
        ChunkSegment? current = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            byte[] slice = data.AsSpan(offset, len).ToArray();
            var seg = new ChunkSegment(slice);
            if (first is null)
                first = seg;
            else
                current!.SetNext(seg);
            current = seg;
        }
        return new ReadOnlySequence<byte>(first!, 0, current!, current!.Memory.Length);
    }

    private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
    {
        public ChunkSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public void SetNext(ChunkSegment next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
        }
    }
}
