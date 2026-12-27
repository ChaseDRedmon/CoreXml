using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Serialization;
using StxDomDocument = CoreXml.Dom.XmlDocument;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Cryptography.Tests;

[XmlRoot("EncryptedPatient", Namespace = "urn:example:clinical")]
public sealed class EncryptedPatientDto
{
    [XmlElement("Mrn")]
    public string Mrn { get; set; } = string.Empty;

    [XmlElement("Name")]
    public string Name { get; set; } = string.Empty;

    [XmlElement("Notes")]
    public string Notes { get; set; } = string.Empty;
}

[XmlSerializable(typeof(EncryptedPatientDto))]
public sealed partial class EncryptedPatientXmlContext : XmlSerializerContext
{
}

public sealed class XmlEncryptionTests : IDisposable
{
    private readonly RSA _rsa1;
    private readonly X509Certificate2 _cert1;
    private readonly RSA _rsa2;
    private readonly X509Certificate2 _cert2;
    private readonly XmlEncryptionRecipient _recipient1;
    private readonly StaticRsaDecryptionKeyResolver _resolver1;

    public XmlEncryptionTests()
    {
        _rsa1 = RSA.Create(2048);
        _cert1 = CreateSelfSigned(_rsa1, "CN=recipient-v1.stx.invalid");
        _rsa2 = RSA.Create(2048);
        _cert2 = CreateSelfSigned(_rsa2, "CN=recipient-v2.stx.invalid");
        _recipient1 = XmlEncryptionRecipient.FromCertificate(_cert1, keyName: "recipient-v1");
        _resolver1 = StaticRsaDecryptionKeyResolver.FromRsa(_rsa1, "recipient-v1", _cert1);
    }

    public void Dispose()
    {
        _cert1.Dispose();
        _rsa1.Dispose();
        _cert2.Dispose();
        _rsa2.Dispose();
    }

    [Test]
    public void RootElementEncryption_ReflectionSourceGenAndUtf16_RoundTripsWithUniqueIvAndCek()
    {
        var dto = new EncryptedPatientDto { Mrn = "MRN-9001", Name = "Zoë & 李", Notes = "sensitive-record" };

        byte[] encGen1 = XmlEncryption.SerializeAndEncrypt(dto, _recipient1, EncryptedPatientXmlContext.Default);
        byte[] encGen2 = XmlEncryption.SerializeAndEncrypt(dto, _recipient1, EncryptedPatientXmlContext.Default);
        byte[] encRefl = XmlEncryption.SerializeAndEncrypt(dto, _recipient1);

        // Fresh CEK and fresh 96-bit IV ensure identical plaintexts never yield identical ciphertexts.
        encGen1.AsSpan().SequenceEqual(encGen2).ShouldBeFalse();
        Encoding.UTF8.GetString(encGen1).ShouldNotContain("sensitive-record",Shouldly.Case.Sensitive);

        foreach (byte[] encrypted in new[] { encGen1, encGen2, encRefl })
        {
            using DecryptedXmlResult dec = XmlEncryption.Decrypt(encrypted, XmlTargetSelector.WholeDocument, _resolver1);
            dec.Mode.ShouldBe(XmlEncryptionMode.Element);
            dec.ProfileName.ShouldBe(XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1.Name);
            dec.ContentEncryptionAlgorithm.ShouldBe(XmlContentEncryptionAlgorithm.Aes256Gcm);
            dec.KeyManagementAlgorithm.ShouldBe(XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256);
            dec.RecipientKeyId.ShouldBe("recipient-v1");
            dec.UnauthenticatedScope.ShouldContain("NOT authenticated",Shouldly.Case.Sensitive);

            EncryptedPatientDto? roundTripped = dec.DeserializeDecrypted<EncryptedPatientDto>(EncryptedPatientXmlContext.Default);
            roundTripped.ShouldNotBeNull();
            roundTripped!.Mrn.ShouldBe("MRN-9001");
            roundTripped.Name.ShouldBe("Zoë & 李");
            roundTripped.Notes.ShouldBe("sensitive-record");

            StxDomDocument dom = dec.OpenDecryptedDocument();
            dom.RootElement.LocalName.ShouldBe("EncryptedPatient");
        }

        // UTF-16LE with BOM input + XML prolog outside encrypted root
        byte[] utf16Doc = Encoding.Unicode.GetPreamble().Concat(
            Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><!--prolog--><Payload xmlns=\"urn:example:p\"><Val>42</Val></Payload>")).ToArray();
        byte[] encUtf16 = XmlEncryption.Encrypt(utf16Doc, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1);
        string encUtf16Str = Encoding.UTF8.GetString(encUtf16);
        encUtf16Str.ShouldContain("<!--prolog-->",Shouldly.Case.Sensitive);
        encUtf16Str.ShouldNotContain("<Val>42</Val>",Shouldly.Case.Sensitive);

        using DecryptedXmlResult decUtf16 = XmlEncryption.Decrypt(encUtf16, XmlTargetSelector.WholeDocument, _resolver1);
        Encoding.UTF8.GetString(decUtf16.ToDecryptedUtf8Bytes()).ShouldBe("<Payload xmlns=\"urn:example:p\"><Val>42</Val></Payload>");
        Encoding.UTF8.GetString(decUtf16.ToReconstructedDocumentUtf8Bytes()).ShouldContain("<!--prolog-->",Shouldly.Case.Sensitive);

        // Disposed result rejects subsequent access
        decUtf16.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => decUtf16.ToDecryptedUtf8Bytes());
    }

    [Test]
    public void TargetedElementAndContentModes_PreserveNamespacesMixedContentSiblingsAndSelfClosing()
    {
        const string envelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<env:Envelope xmlns:env=\"urn:example:env\" xmlns:med=\"urn:example:med\" xmlns=\"urn:example:def\">" +
            "<env:PublicHeader>VISIBLE_OUTER</env:PublicHeader>" +
            "<Secret Id=\"sec-1\"><med:Drug>Aspirin</med:Drug><Note>Zoë &amp; 李</Note></Secret>" +
            "<Mixed Id=\"mix-1\">Hello <b>Zoë</b> and <med:Code>RX-1</med:Code>!</Mixed>" +
            "<Empty Id=\"emp-1\"/>" +
            "</env:Envelope>";
        byte[] wire = Encoding.UTF8.GetBytes(envelope);
        var envName = new XmlExpandedName("Envelope", "urn:example:env");

        // 1. Targeted Element mode (#Element) injects inherited ancestor namespaces so decrypted element is standalone valid XML
        var secSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Secret", "urn:example:def"), XmlIdAttributeRule.Id, [envName]);
        byte[] encElem = XmlEncryption.Encrypt(wire, secSelector, XmlEncryptionMode.Element, _recipient1, encryptedDataId: "ed-sec-1");
        string encElemText = Encoding.UTF8.GetString(encElem);
        encElemText.ShouldContain("VISIBLE_OUTER",Shouldly.Case.Sensitive);
        encElemText.ShouldNotContain("Aspirin",Shouldly.Case.Sensitive);
        encElemText.ShouldContain("Type=\"http://www.w3.org/2001/04/xmlenc#Element\"",Shouldly.Case.Sensitive);

        var edSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), XmlIdAttributeRule.Id, [envName]);
        using (DecryptedXmlResult decElem = XmlEncryption.Decrypt(encElem, edSelector, _resolver1))
        {
            decElem.Mode.ShouldBe(XmlEncryptionMode.Element);
            string decrypted = Encoding.UTF8.GetString(decElem.ToDecryptedUtf8Bytes());
            decrypted.ShouldContain("Aspirin",Shouldly.Case.Sensitive);
            decrypted.ShouldContain("xmlns:med=\"urn:example:med\"",Shouldly.Case.Sensitive);
            decrypted.ShouldContain("xmlns=\"urn:example:def\"",Shouldly.Case.Sensitive);
            StxDomDocument standalone = decElem.OpenDecryptedDocument();
            standalone.RootElement.LocalName.ShouldBe("Secret");

            string reconstructed = Encoding.UTF8.GetString(decElem.ToReconstructedDocumentUtf8Bytes());
            reconstructed.ShouldContain("VISIBLE_OUTER",Shouldly.Case.Sensitive);
            reconstructed.ShouldContain("Aspirin",Shouldly.Case.Sensitive);
        }

        // 2. Content mode (#Content) over mixed content (text + elements + inherited namespace)
        var mixSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Mixed", "urn:example:def"), XmlIdAttributeRule.Id, [envName]);
        byte[] encMix = XmlEncryption.Encrypt(wire, mixSelector, XmlEncryptionMode.Content, _recipient1);
        string encMixText = Encoding.UTF8.GetString(encMix);
        encMixText.ShouldContain("<Mixed Id=\"mix-1\"><xenc:EncryptedData",Shouldly.Case.Sensitive);
        encMixText.ShouldNotContain("RX-1",Shouldly.Case.Sensitive);

        using (DecryptedXmlResult decMix = XmlEncryption.Decrypt(encMix, mixSelector, _resolver1))
        {
            decMix.Mode.ShouldBe(XmlEncryptionMode.Content);
            Encoding.UTF8.GetString(decMix.ToDecryptedUtf8Bytes()).ShouldBe("Hello <b>Zoë</b> and <med:Code>RX-1</med:Code>!");
            Encoding.UTF8.GetString(decMix.ToReconstructedDocumentUtf8Bytes()).ShouldContain("<Mixed Id=\"mix-1\">Hello <b>Zoë</b> and <med:Code>RX-1</med:Code>!</Mixed>",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => decMix.OpenDecryptedDocument());
        }

        // 3. Content mode (#Content) over self-closing empty element (<Empty Id="emp-1"/>)
        var empSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Empty", "urn:example:def"), XmlIdAttributeRule.Id, [envName]);
        byte[] encEmp = XmlEncryption.Encrypt(wire, empSelector, XmlEncryptionMode.Content, _recipient1);
        Encoding.UTF8.GetString(encEmp).ShouldContain("<Empty Id=\"emp-1\"><xenc:EncryptedData",Shouldly.Case.Sensitive);

        using (DecryptedXmlResult decEmp = XmlEncryption.Decrypt(encEmp, empSelector, _resolver1))
        {
            decEmp.Mode.ShouldBe(XmlEncryptionMode.Content);
            decEmp.ToDecryptedUtf8Bytes().ShouldBeEmpty();
            Encoding.UTF8.GetString(decEmp.ToReconstructedDocumentUtf8Bytes()).ShouldContain("<Empty Id=\"emp-1\"></Empty>",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void KeyRotationAndSafeDisposal_DecryptsActiveAndRetiredKeysAndFailsAfterRetirement()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<Record xmlns=\"urn:example:rot\"><Data>rotated</Data></Record>");
        var recV1 = XmlEncryptionRecipient.FromCertificate(_cert1, keyName: "kid-v1");
        var recV2 = XmlEncryptionRecipient.FromRsaPublicKey(_rsa2, keyName: "kid-v2");

        byte[] encV1 = XmlEncryption.Encrypt(payload, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recV1);
        byte[] encV2 = XmlEncryption.Encrypt(payload, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, recV2);

        // Rotation window: both v1 (matched by cert thumbprint / KeyName) and v2 (matched by KeyName) succeed
        var ringBoth = StaticRsaDecryptionKeyResolver.FromKeyRing([
            ("kid-v1", _rsa1, _cert1),
            ("kid-v2", _rsa2, null),
        ]);

        using (DecryptedXmlResult d1 = XmlEncryption.Decrypt(encV1, XmlTargetSelector.WholeDocument, ringBoth))
        {
            d1.RecipientKeyId.ShouldBe("kid-v1");
            Encoding.UTF8.GetString(d1.ToDecryptedUtf8Bytes()).ShouldContain("rotated",Shouldly.Case.Sensitive);
        }
        using (DecryptedXmlResult d2 = XmlEncryption.Decrypt(encV2, XmlTargetSelector.WholeDocument, ringBoth))
        {
            d2.RecipientKeyId.ShouldBe("kid-v2");
            Encoding.UTF8.GetString(d2.ToDecryptedUtf8Bytes()).ShouldContain("rotated",Shouldly.Case.Sensitive);
        }

        // After v1 retirement: v2 succeeds, v1 fails uniformly with AuthenticationFailed
        var ringV2Only = StaticRsaDecryptionKeyResolver.FromKeyRing([("kid-v2", _rsa2, null)]);
        using (DecryptedXmlResult d2After = XmlEncryption.Decrypt(encV2, XmlTargetSelector.WholeDocument, ringV2Only))
        {
            d2After.RecipientKeyId.ShouldBe("kid-v2");
        }

        XmlSecurityException retiredEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(encV1, XmlTargetSelector.WholeDocument, ringV2Only));
        retiredEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        retiredEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // Borrowed RSA keys were never disposed by encryption/decryption
        _rsa1.KeySize.ShouldBe(2048);
        _rsa2.KeySize.ShouldBe(2048);
    }

    [Test]
    public void CryptographicTampering_AllFailureModesProduceUniformIndistinguishableError()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<Secret xmlns=\"urn:example:s\"><Token>top-secret</Token></Secret>");
        byte[] encrypted = XmlEncryption.Encrypt(payload, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1);
        string encXml = Encoding.UTF8.GetString(encrypted);

        // Extract the content CipherValue (second CipherValue in document)
        int firstCv = encXml.IndexOf("<xenc:CipherValue>", StringComparison.Ordinal);
        int secondCvStart = encXml.IndexOf("<xenc:CipherValue>", firstCv + 18, StringComparison.Ordinal) + 18;
        int secondCvEnd = encXml.IndexOf("</xenc:CipherValue>", secondCvStart, StringComparison.Ordinal);
        byte[] wireCipher = Convert.FromBase64String(encXml[secondCvStart..secondCvEnd]);

        byte[] FlipByte(byte[] src, int idx)
        {
            byte[] copy = src.ToArray();
            copy[idx] ^= 0x01;
            return Encoding.UTF8.GetBytes(string.Concat(encXml.AsSpan(0, secondCvStart), Convert.ToBase64String(copy), encXml.AsSpan(secondCvEnd)));
        }

        byte[] badIv = FlipByte(wireCipher, 0);
        byte[] badCt = FlipByte(wireCipher, 15);
        byte[] badTag = FlipByte(wireCipher, wireCipher.Length - 1);
        byte[] truncated = Encoding.UTF8.GetBytes(string.Concat(encXml.AsSpan(0, secondCvStart), Convert.ToBase64String(wireCipher[..27]), encXml.AsSpan(secondCvEnd)));

        var wrongResolver = StaticRsaDecryptionKeyResolver.FromRsa(_rsa2, "wrong-key");
        var unknownRing = StaticRsaDecryptionKeyResolver.FromKeyRing([("other-kid", _rsa2, null)]);

        XmlSecurityException[] failures =
        [
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(badIv, XmlTargetSelector.WholeDocument, _resolver1)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(badCt, XmlTargetSelector.WholeDocument, _resolver1)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(badTag, XmlTargetSelector.WholeDocument, _resolver1)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(truncated, XmlTargetSelector.WholeDocument, _resolver1)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(encrypted, XmlTargetSelector.WholeDocument, wrongResolver)),
            ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(encrypted, XmlTargetSelector.WholeDocument, unknownRing)),
        ];

        string expectedMsg = failures[0].Message;
        foreach (XmlSecurityException ex in failures)
        {
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
            ex.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            ex.Message.ShouldBe(expectedMsg);
        }
    }

    [Test]
    public void AdversarialDowngradeCve202650527Cve202650648AndMalformedDecryptedXml_AllFailClosed()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<Item xmlns=\"urn:example:i\">ok</Item>");
        byte[] validEnc = XmlEncryption.Encrypt(payload, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1);
        string validXml = Encoding.UTF8.GetString(validEnc);

        // 1. Unauthenticated AES-256-CBC rejected
        byte[] cbc = Encoding.UTF8.GetBytes(validXml.Replace(XmlSecurityAlgorithmUris.Aes256Gcm, "http://www.w3.org/2001/04/xmlenc#aes256-cbc", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(cbc, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 2. RSA v1.5 key transport rejected
        byte[] rsa15 = Encoding.UTF8.GetBytes(validXml.Replace(XmlSecurityAlgorithmUris.RsaOaep11, "http://www.w3.org/2001/04/xmlenc#rsa-1_5", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(rsa15, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 3. RSA-OAEP 1.0 SHA-1 rejected
        byte[] oaep10 = Encoding.UTF8.GetBytes(validXml.Replace(XmlSecurityAlgorithmUris.RsaOaep11, "http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(oaep10, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 4. Mismatched MGF1-SHA1 rejected
        byte[] mgfSha1 = Encoding.UTF8.GetBytes(validXml.Replace(XmlSecurityAlgorithmUris.Mgf1Sha256, "http://www.w3.org/2009/xmlenc11#mgf1sha1", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(mgfSha1, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 5. Explicit xenc:OAEPparams rejected
        byte[] oaepParams = Encoding.UTF8.GetBytes(validXml.Replace("</xenc:EncryptionMethod>", "<xenc:OAEPparams>AAAA</xenc:OAEPparams></xenc:EncryptionMethod>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(oaepParams, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);

        // 6. CVE-2026-50527: external xenc:CipherReference rejected before any fetch/transform chain
        byte[] cipherRef = Encoding.UTF8.GetBytes(
            "<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"http://www.w3.org/2001/04/xmlenc#Element\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<xenc:CipherData><xenc:CipherReference URI=\"file:///etc/passwd\"/></xenc:CipherData></xenc:EncryptedData>");
        XmlSecurityException crefEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(cipherRef, XmlTargetSelector.WholeDocument, _resolver1));
        crefEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);
        crefEx.FailureCode.ShouldBe("CXML_SEC_EXTERNAL_CIPHER_REF");

        // 7. ds:RetrievalMethod and recursive xenc:EncryptedKey rejected
        byte[] retrieval = Encoding.UTF8.GetBytes(validXml.Replace("<ds:KeyName>", "<ds:RetrievalMethod URI=\"http://127.0.0.1/key\"/><ds:KeyName>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(retrieval, XmlTargetSelector.WholeDocument, _resolver1)).FailureCode.ShouldBe("CXML_SEC_EXTERNAL_KEY_REF");

        byte[] recursiveEk = Encoding.UTF8.GetBytes(validXml.Replace("<ds:KeyName>", "<xenc:EncryptedKey/><ds:KeyName>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(recursiveEk, XmlTargetSelector.WholeDocument, _resolver1)).FailureCode.ShouldBe("CXML_SEC_RECURSIVE_ENCRYPTED_KEY");

        // 8. CVE-2026-50527 / CVE-2026-50648: depth bomb & over-budget MaxEncryptedNodes rejected
        var tightLimits = new XmlDecryptionOptions { Limits = new XmlSecurityLimits { MaxEncryptedNodes = 1 } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(validEnc, XmlTargetSelector.WholeDocument, _resolver1, tightLimits)).FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        string deep = new string('<', 0) + string.Concat(Enumerable.Repeat("<a>", 40)) + "x" + string.Concat(Enumerable.Repeat("</a>", 40));
        var tightDepth = new XmlDecryptionOptions { Limits = new XmlSecurityLimits { MaxDepth = 16 } };
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(deep), XmlTargetSelector.WholeDocument, _resolver1, tightDepth)).FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);

        // 9. Post-decryption malformed XML & DTD inside validly authenticated AES-256-GCM ciphertext fail closed before exposure!
        byte[] authenticatedMalformed = CraftAuthenticatedEncryptedData("<?xml version=\"1.0\"?><!DOCTYPE evil [<!ENTITY x \"boom\">]><Evil/>"u8, XmlEncryptionMode.Element);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(authenticatedMalformed, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);

        byte[] authenticatedUnclosed = CraftAuthenticatedEncryptedData("<Unclosed><Child>"u8, XmlEncryptionMode.Element);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(authenticatedUnclosed, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);

        // 10. AES-128-GCM rejected under default AES-256-GCM profile, accepted when explicitly opted in
        var aes128Profile = new XmlEncryptionProfile(
            "stx-aes128-gcm/v1",
            [XmlContentEncryptionAlgorithm.Aes128Gcm],
            [XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256]);
        byte[] enc128 = XmlEncryption.Encrypt(payload, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1,
            new XmlEncryptionOptions { Profile = aes128Profile, ContentEncryptionAlgorithm = XmlContentEncryptionAlgorithm.Aes128Gcm });
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(enc128, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.UnsupportedAlgorithm);
        using DecryptedXmlResult dec128 = XmlEncryption.Decrypt(enc128, XmlTargetSelector.WholeDocument, _resolver1, new XmlDecryptionOptions { Profile = aes128Profile });
        dec128.ContentEncryptionAlgorithm.ShouldBe(XmlContentEncryptionAlgorithm.Aes128Gcm);
    }

    [Test]
    public async Task StreamingEncryptDecrypt_PipeBackpressureAndAtomicZeroByteFailure()
    {
        var sb = new StringBuilder(40 * 1024);
        sb.Append("<ClinicalBatch xmlns=\"urn:example:batch\">");
        for (int i = 0; i < 400; i++)
            sb.Append("<Entry>Zoë &amp; 李 — clinical record 0123456789abcdef</Entry>");
        sb.Append("</ClinicalBatch>");
        byte[] largeXml = Encoding.UTF8.GetBytes(sb.ToString());

        // 1. Slow-consumer Pipe backpressure (pauseWriterThreshold=1024)
        var inPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        inPipe.Writer.Write(largeXml);
        await inPipe.Writer.CompleteAsync();

        var outPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 1024, resumeWriterThreshold: 512));
        Task producer = Task.Run(async () =>
        {
            await XmlEncryption.EncryptAsync(inPipe.Reader, outPipe.Writer, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1);
            await outPipe.Writer.CompleteAsync();
        });

        var collected = new MemoryStream();
        while (true)
        {
            ReadResult rr = await outPipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in rr.Buffer)
                collected.Write(seg.Span);
            outPipe.Reader.AdvanceTo(rr.Buffer.End);
            if (rr.IsCompleted)
                break;
            await Task.Delay(1);
        }
        await producer;
        await outPipe.Reader.CompleteAsync();

        // Decrypt back via Stream
        using var decStream = new MemoryStream(collected.ToArray());
        using (DecryptedXmlResult dec = await XmlEncryption.DecryptAsync(decStream, XmlTargetSelector.WholeDocument, _resolver1))
        {
            dec.ToDecryptedUtf8Bytes().ShouldBe(largeXml);
        }

        // 2. Atomic failure: malformed input writes 0 bytes to non-seekable destination
        using var badSrc = new MemoryStream(Encoding.UTF8.GetBytes("<Broken><Unclosed"));
        using var nonSeekDst = new MemoryStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await XmlEncryption.EncryptAsync(badSrc, nonSeekDst, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1));
        nonSeekDst.ToArray().ShouldBeEmpty();
    }

    [XmlEncPythonInteropFact]
    public void IndependentPythonCryptographyOracle_BidirectionalXmlEnc11Interop()
    {
        string python = TryProbePythonCryptography(out _)
            ?? throw new FileNotFoundException("Python cryptography/lxml runtime not found.");

        string privKeyPem = _rsa1.ExportPkcs8PrivateKeyPem();
        string pubKeyPem = _rsa1.ExportSubjectPublicKeyInfoPem();

        // 1. STX encrypts root Element + child Element + mixed Content -> Python cryptography decrypts all 3 independently
        byte[] rootXml = Encoding.UTF8.GetBytes("<Order xmlns=\"urn:example:ord\"><Item>Zoë &amp; 李</Item></Order>");
        byte[] encRoot = XmlEncryption.Encrypt(rootXml, XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1);

        byte[] contentDoc = Encoding.UTF8.GetBytes("<Box xmlns=\"urn:example:box\"><Secret Id=\"s1\">Hi <b>world</b>!</Secret></Box>");
        var secSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Secret", "urn:example:box"), XmlIdAttributeRule.Id, [new XmlExpandedName("Box", "urn:example:box")]);
        byte[] encContent = XmlEncryption.Encrypt(contentDoc, secSel, XmlEncryptionMode.Content, _recipient1);

        const string script = """
import base64, os, sys
from lxml import etree
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

NS = {
    "xenc": "http://www.w3.org/2001/04/xmlenc#",
    "xenc11": "http://www.w3.org/2009/xmlenc11#",
    "ds": "http://www.w3.org/2000/09/xmldsig#",
}

enc_root = base64.b64decode(sys.stdin.readline().strip())
enc_content = base64.b64decode(sys.stdin.readline().strip())
priv_pem = base64.b64decode(sys.stdin.readline().strip())
pub_pem = base64.b64decode(sys.stdin.readline().strip())

priv = serialization.load_pem_private_key(priv_pem, password=None)
pub = serialization.load_pem_public_key(pub_pem)

def py_decrypt_xenc11(ed_elem):
    assert ed_elem.find("xenc:EncryptionMethod", NS).get("Algorithm") == "http://www.w3.org/2009/xmlenc11#aes256-gcm"
    ek = ed_elem.find("ds:KeyInfo/xenc:EncryptedKey", NS)
    em = ek.find("xenc:EncryptionMethod", NS)
    assert em.get("Algorithm") == "http://www.w3.org/2009/xmlenc11#rsa-oaep"
    assert em.find("ds:DigestMethod", NS).get("Algorithm") == "http://www.w3.org/2001/04/xmlenc#sha256"
    assert em.find("xenc11:MGF", NS).get("Algorithm") == "http://www.w3.org/2009/xmlenc11#mgf1sha256"
    wrapped = base64.b64decode(ek.findtext("xenc:CipherData/xenc:CipherValue", namespaces=NS))
    cek = priv.decrypt(wrapped, padding.OAEP(mgf=padding.MGF1(hashes.SHA256()), algorithm=hashes.SHA256(), label=None))
    assert len(cek) == 32
    wire = base64.b64decode(ed_elem.findtext("xenc:CipherData/xenc:CipherValue", namespaces=NS))
    iv, ct_tag = wire[:12], wire[12:]
    return AESGCM(cek).decrypt(iv, ct_tag, None)

# Verify STX -> Python decryption
p1 = py_decrypt_xenc11(etree.fromstring(enc_root))
assert p1 == b'<Order xmlns="urn:example:ord"><Item>Zo\xc3\xab &amp; \xe6\x9d\x8e</Item></Order>', f"p1 mismatch: {p1!r}"

box = etree.fromstring(enc_content)
ed2 = box.find(".//xenc:EncryptedData", NS)
assert ed2.get("Type") == "http://www.w3.org/2001/04/xmlenc#Content"
p2 = py_decrypt_xenc11(ed2)
assert p2 == b'Hi <b>world</b>!', f"p2 mismatch: {p2!r}"

# Produce Python -> STX W3C XML Encryption 1.1 EncryptedData (#Element and #Content)
def py_encrypt_xenc11(plaintext_bytes, type_uri):
    cek = os.urandom(32)
    iv = os.urandom(12)
    ct_tag = AESGCM(cek).encrypt(iv, plaintext_bytes, None)
    wrapped = pub.encrypt(cek, padding.OAEP(mgf=padding.MGF1(hashes.SHA256()), algorithm=hashes.SHA256(), label=None))
    xml = (
        f'<xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#" Type="{type_uri}">'
        '<xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>'
        '<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><xenc:EncryptedKey>'
        '<xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#rsa-oaep">'
        '<ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>'
        '<xenc11:MGF xmlns:xenc11="http://www.w3.org/2009/xmlenc11#" Algorithm="http://www.w3.org/2009/xmlenc11#mgf1sha256"/>'
        '</xenc:EncryptionMethod>'
        '<ds:KeyInfo><ds:KeyName>recipient-v1</ds:KeyName></ds:KeyInfo>'
        f'<xenc:CipherData><xenc:CipherValue>{base64.b64encode(wrapped).decode("ascii")}</xenc:CipherValue></xenc:CipherData>'
        '</xenc:EncryptedKey></ds:KeyInfo>'
        f'<xenc:CipherData><xenc:CipherValue>{base64.b64encode(iv + ct_tag).decode("ascii")}</xenc:CipherValue></xenc:CipherData>'
        '</xenc:EncryptedData>'
    )
    return xml.encode("utf-8")

py_elem = py_encrypt_xenc11(b'<PyNote xmlns="urn:example:py"><Msg>from-python-xmlenc11</Msg></PyNote>', "http://www.w3.org/2001/04/xmlenc#Element")
py_inner = py_encrypt_xenc11(b'alpha <tag>beta</tag> gamma', "http://www.w3.org/2001/04/xmlenc#Content")
py_cont = b'<Wrapper xmlns="urn:example:w" Id="w1">' + py_inner + b'</Wrapper>'

sys.stdout.write(base64.b64encode(py_elem).decode("ascii") + "\n")
sys.stdout.write(base64.b64encode(py_cont).decode("ascii") + "\n")
""";

        string stdin = string.Join('\n',
            Convert.ToBase64String(encRoot),
            Convert.ToBase64String(encContent),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(privKeyPem)),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(pubKeyPem))) + "\n";

        var psi = new ProcessStartInfo
        {
            FileName = python,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);
        using Process proc = Process.Start(psi)!;
        proc.StandardInput.Write(stdin);
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30_000);
        (proc.ExitCode == 0).ShouldBeTrue($"Python XML Encryption 1.1 interop failed: {stderr}");

        string[] lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines.Length.ShouldBe(2);

        byte[] pyElemBytes = Convert.FromBase64String(lines[0]);
        byte[] pyContBytes = Convert.FromBase64String(lines[1]);

        using (DecryptedXmlResult dElem = XmlEncryption.Decrypt(pyElemBytes, XmlTargetSelector.WholeDocument, _resolver1))
        {
            dElem.Mode.ShouldBe(XmlEncryptionMode.Element);
            Encoding.UTF8.GetString(dElem.ToDecryptedUtf8Bytes()).ShouldContain("from-python-xmlenc11",Shouldly.Case.Sensitive);
        }

        var wrapSel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Wrapper", "urn:example:w"), XmlIdAttributeRule.Id);
        using (DecryptedXmlResult dCont = XmlEncryption.Decrypt(pyContBytes, wrapSel, _resolver1))
        {
            dCont.Mode.ShouldBe(XmlEncryptionMode.Content);
            Encoding.UTF8.GetString(dCont.ToDecryptedUtf8Bytes()).ShouldBe("alpha <tag>beta</tag> gamma");
        }
    }

    [Test]
    public async Task ReviewHardening_PrefixedIdBeforeXmlns_StructuralSmuggling_RootContent_WrongCekLen_AndConcurrentDispose()
    {
        // 1. Prefixed ID attribute declared BEFORE its xmlns:* declaration on the same start tag
        const string wsuSoap =
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\">" +
            "<s:Body wsu:Id=\"b1\" xmlns:wsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\">" +
            "<Item xmlns=\"urn:example:i\">before-xmlns</Item></s:Body></s:Envelope>";
        var bodySel = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Body", "http://www.w3.org/2003/05/soap-envelope"),
            XmlIdAttributeRule.WsuId,
            [new XmlExpandedName("Envelope", "http://www.w3.org/2003/05/soap-envelope")]);
        byte[] encBody = XmlEncryption.Encrypt(Encoding.UTF8.GetBytes(wsuSoap), bodySel, XmlEncryptionMode.Content, _recipient1);
        using (DecryptedXmlResult decBody = XmlEncryption.Decrypt(encBody, bodySel, _resolver1))
        {
            Encoding.UTF8.GetString(decBody.ToDecryptedUtf8Bytes()).ShouldContain("before-xmlns",Shouldly.Case.Sensitive);
        }

        // 2. Structural smuggling inside <xenc:EncryptedData> / <ds:KeyInfo> / duplicate <ds:KeyInfo> fails closed
        byte[] validEnc = XmlEncryption.Encrypt(Encoding.UTF8.GetBytes("<Item xmlns=\"urn:example:i\">ok</Item>"), XmlTargetSelector.WholeDocument, XmlEncryptionMode.Element, _recipient1);
        string validXml = Encoding.UTF8.GetString(validEnc);

        // 2a. <xenc:EncryptedKey> smuggled inside <evil:Wrap> outside <ds:KeyInfo>
        byte[] smuggledEk = Encoding.UTF8.GetBytes(validXml
            .Replace("<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">", "<evil:Wrap xmlns:evil=\"urn:evil\">", StringComparison.Ordinal)
            .Replace("</xenc:EncryptedKey></ds:KeyInfo>", "</xenc:EncryptedKey></evil:Wrap>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(smuggledEk, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 2b. Extra <evil:Wrap> inside <ds:KeyInfo>
        byte[] evilInKeyInfo = Encoding.UTF8.GetBytes(validXml.Replace("<xenc:EncryptedKey>", "<evil:Wrap xmlns:evil=\"urn:evil\"/><xenc:EncryptedKey>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(evilInKeyInfo, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 2c. Duplicate <ds:KeyInfo> inside <xenc:EncryptedData>
        byte[] dupKeyInfo = Encoding.UTF8.GetBytes(validXml.Replace("</xenc:EncryptedKey></ds:KeyInfo>", "</xenc:EncryptedKey></ds:KeyInfo><ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:KeyName>dup</ds:KeyName></ds:KeyInfo>", StringComparison.Ordinal));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(dupKeyInfo, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 3. Root-level <xenc:EncryptedData Type="...#Content"> fails closed
        byte[] rootContent = CraftAuthenticatedEncryptedData("bare text <a/>"u8, XmlEncryptionMode.Content);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(rootContent, XmlTargetSelector.WholeDocument, _resolver1)).FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 4. Valid RSA-OAEP wrapping a wrong-length CEK (16 bytes for AES-256-GCM) collapses to uniform AuthenticationFailed
        byte[] wrongLenCek = RandomNumberGenerator.GetBytes(16);
        byte[] wrappedWrongLen = _rsa1.Encrypt(wrongLenCek, RSAEncryptionPadding.OaepSHA256);
        int firstCvStart = validXml.IndexOf("<xenc:CipherValue>", StringComparison.Ordinal) + 18;
        int firstCvEnd = validXml.IndexOf("</xenc:CipherValue>", firstCvStart, StringComparison.Ordinal);
        byte[] wrongLenCekDoc = Encoding.UTF8.GetBytes(string.Concat(validXml.AsSpan(0, firstCvStart), Convert.ToBase64String(wrappedWrongLen), validXml.AsSpan(firstCvEnd)));
        XmlSecurityException wrongLenEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(wrongLenCekDoc, XmlTargetSelector.WholeDocument, _resolver1));
        wrongLenEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        wrongLenEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // 5. Custom resolver returning default(XmlResolvedDecryptionKey) fails closed uniformly (no NullReferenceException)
        var nullKeyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => XmlEncryption.Decrypt(validEnc, XmlTargetSelector.WholeDocument, new NullKeyResolver()));
        nullKeyEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AuthenticationFailed);
        nullKeyEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");

        // 6. DecryptedXmlResult.DecryptedUtf8Length throws after Dispose and concurrent read + Dispose never throws ArgumentOutOfRangeException
        DecryptedXmlResult res = XmlEncryption.Decrypt(validEnc, XmlTargetSelector.WholeDocument, _resolver1);
        Task readerTask = Task.Run(() =>
        {
            for (int i = 0; i < 200; i++)
            {
                try
                {
                    _ = res.ToDecryptedUtf8Bytes();
                    _ = res.ToReconstructedDocumentUtf8Bytes();
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        });
        res.Dispose();
        await readerTask;
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = res.DecryptedUtf8Length);
    }

    private sealed class NullKeyResolver : IXmlDecryptionKeyResolver
    {
        public bool TryResolveKey(XmlEncryptedKeyHint hint, out XmlResolvedDecryptionKey resolvedKey)
        {
            resolvedKey = default;
            return true;
        }
    }

    private byte[] CraftAuthenticatedEncryptedData(ReadOnlySpan<byte> rawPlaintext, XmlEncryptionMode mode)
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

        byte[] wrapped = _rsa1.Encrypt(cek, RSAEncryptionPadding.OaepSHA256);
        string typeUri = mode == XmlEncryptionMode.Element ? "http://www.w3.org/2001/04/xmlenc#Element" : "http://www.w3.org/2001/04/xmlenc#Content";
        return Encoding.UTF8.GetBytes(
            $"<xenc:EncryptedData xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\" Type=\"{typeUri}\">" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#aes256-gcm\"/>" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><xenc:EncryptedKey>" +
            "<xenc:EncryptionMethod Algorithm=\"http://www.w3.org/2009/xmlenc11#rsa-oaep\">" +
            "<ds:DigestMethod Algorithm=\"http://www.w3.org/2001/04/xmlenc#sha256\"/>" +
            "<xenc11:MGF xmlns:xenc11=\"http://www.w3.org/2009/xmlenc11#\" Algorithm=\"http://www.w3.org/2009/xmlenc11#mgf1sha256\"/>" +
            "</xenc:EncryptionMethod>" +
            $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wrapped)}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedKey></ds:KeyInfo>" +
            $"<xenc:CipherData><xenc:CipherValue>{Convert.ToBase64String(wire)}</xenc:CipherValue></xenc:CipherData>" +
            "</xenc:EncryptedData>");
    }

    [Test]
    public void EncryptElement_AncestorNamespaceWithSpecialXmlChars_RoundTripsViaUtf8XmlWriter()
    {
        const string envelope =
            """<env:Envelope xmlns:env="urn:example:env" xmlns:ext="urn:example:a&amp;b&gt;c"><Secret Id="s1"><ext:Val>42</ext:Val></Secret></env:Envelope>""";
        byte[] wire = Encoding.UTF8.GetBytes(envelope);
        var envName = new XmlExpandedName("Envelope", "urn:example:env");
        var secSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Secret", string.Empty), XmlIdAttributeRule.Id, [envName]);

        byte[] enc = XmlEncryption.Encrypt(wire, secSelector, XmlEncryptionMode.Element, _recipient1, encryptedDataId: "ed-s1");
        var edSelector = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace), XmlIdAttributeRule.Id, [envName]);
        using DecryptedXmlResult dec = XmlEncryption.Decrypt(enc, edSelector, _resolver1);

        string decrypted = Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes());
        decrypted.ShouldContain("xmlns:ext=\"urn:example:a&amp;b&gt;c\"",Shouldly.Case.Sensitive);
        using StxDomDocument dom = dec.OpenDecryptedDocument();
        dom.RootElement.LocalName.ShouldBe("Secret");
        CoreXml.Dom.XmlElementView valElem = dom.RootElement.EnumerateElements().ShouldHaveSingleItem();
        valElem.NamespaceUri.ShouldBe("urn:example:a&b>c");
        valElem.Value.ShouldBe("42");
    }

    [Test]
    public void L01_SignThenEncrypt_AllowsSignatureKeyInfoChildren_WhileBlockingEncKeyInfoAndRetrievalMethod()
    {
        byte[] payload = "<Envelope><Header><ds:Signature xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\">"u8.ToArray()
            .Concat("<ds:SignedInfo/><ds:SignatureValue>AAAA</ds:SignatureValue>"u8.ToArray())
            .Concat("<ds:KeyInfo><wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"/>"u8.ToArray())
            .Concat("<ds:KeyValue/><ds:X509Data><ds:X509IssuerSerial/></ds:X509Data></ds:KeyInfo></ds:Signature></Header>"u8.ToArray())
            .Concat("<Body><Secret>top-secret</Secret></Body></Envelope>"u8.ToArray())
            .ToArray();

        XmlTargetSelector bodySelector = XmlTargetSelector.ForElement(new XmlExpandedName("Body"), [new XmlExpandedName("Envelope")]);
        byte[] enc = XmlEncryption.Encrypt(
            payload,
            bodySelector,
            XmlEncryptionMode.Content,
            _recipient1);

        using (DecryptedXmlResult dec = XmlEncryption.Decrypt(enc, bodySelector, _resolver1))
        {
            Encoding.UTF8.GetString(dec.ToDecryptedUtf8Bytes()).ShouldContain("top-secret",Shouldly.Case.Sensitive);
        }

        // Unexpected ds:* child under <xenc:EncryptedData>/<ds:KeyInfo> must remain rejected.
        string encXml = Encoding.UTF8.GetString(enc);
        string badEncDataKeyInfo = encXml.Replace(
            "<xenc:EncryptedKey",
            "<ds:KeyName>bad</ds:KeyName><xenc:EncryptedKey",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(badEncDataKeyInfo), bodySelector, _resolver1)).FailureCode.ShouldBe(            "CXML_SEC_UNEXPECTED_DS_STRUCTURE");

        // Unexpected non-ds child under <xenc:EncryptedData>/<ds:KeyInfo> must remain rejected.
        string badEncDataKeyInfoOther = encXml.Replace(
            "<xenc:EncryptedKey",
            "<wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"/><xenc:EncryptedKey",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(badEncDataKeyInfoOther), bodySelector, _resolver1)).FailureCode.ShouldBe(            "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        // Unexpected child under <xenc:EncryptedKey>/<ds:KeyInfo> must remain rejected.
        string badEncKeyKeyInfo = encXml.Replace(
            "<ds:KeyName>",
            "<wsse:SecurityTokenReference xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"/><ds:KeyName>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(badEncKeyKeyInfo), bodySelector, _resolver1)).FailureCode.ShouldBe(            "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");

        // ds:RetrievalMethod inside <ds:Signature>/<ds:KeyInfo> must remain rejected even in SignThenEncrypt!
        string sigRetrieval = encXml.Replace(
            "<ds:KeyValue/>",
            "<ds:RetrievalMethod URI=\"http://127.0.0.1/key\"/>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(sigRetrieval), bodySelector, _resolver1)).FailureCode.ShouldBe(            "CXML_SEC_EXTERNAL_KEY_REF");

        // Nested <xenc:EncryptedKey> inside <ds:Signature>/<ds:KeyInfo> must be rejected.
        string nestedEkInSig = encXml.Replace(
            "<ds:KeyValue/>",
            "<xenc:EncryptedKey xmlns:xenc=\"http://www.w3.org/2001/04/xmlenc#\"/>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(Encoding.UTF8.GetBytes(nestedEkInSig), bodySelector, _resolver1)).FailureCode.ShouldBe(            "CXML_SEC_UNEXPECTED_ENC_STRUCTURE");
    }

    [Test]
    public void Issue1260_PostAeadMaxDepth_NulByte_CombinedOuterInnerDepth_AndNonRootBomXmlDecl_AllFailClosed()
    {
        var depth10Opts = new XmlDecryptionOptions
        {
            Limits = new XmlSecurityLimits { MaxDepth = 10 },
        };

        // 1. Valid AES-256-GCM root #Element ciphertext containing > MaxDepth (11 > 10) nested tags -> LimitExceeded / CXML_SEC_LIMIT_DEPTH
        byte[] deepRootPlain = Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("<n>", 11)) + "x" + string.Concat(Enumerable.Repeat("</n>", 11)));
        byte[] deepRootEnc = CraftAuthenticatedEncryptedData(deepRootPlain, XmlEncryptionMode.Element);
        XmlSecurityException deepRootEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(deepRootEnc, XmlTargetSelector.WholeDocument, _resolver1, depth10Opts));
        deepRootEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        deepRootEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_DEPTH");

        // 2. Valid AES-256-GCM ciphertext containing NUL (0x00) bytes in #Element and #Content -> InvalidInput / CXML_SEC_MALFORMED_XML
        byte[] nulElemEnc = CraftAuthenticatedEncryptedData("<Item>before\0after</Item>"u8, XmlEncryptionMode.Element);
        XmlSecurityException nulElemEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(nulElemEnc, XmlTargetSelector.WholeDocument, _resolver1));
        nulElemEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        nulElemEx.FailureCode.ShouldBe("CXML_SEC_MALFORMED_XML");

        byte[] nulContentInner = CraftAuthenticatedEncryptedData("before\0after"u8, XmlEncryptionMode.Content);
        byte[] nulContentDoc = Encoding.UTF8.GetBytes($"<Box>{Encoding.UTF8.GetString(nulContentInner)}</Box>");
        var boxSel = XmlTargetSelector.ForElement(new XmlExpandedName("Box"));
        XmlSecurityException nulContentEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(nulContentDoc, boxSel, _resolver1));
        nulContentEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
        nulContentEx.FailureCode.ShouldBe("CXML_SEC_MALFORMED_XML");

        // 3. Combined outerDepth + innerDepth > MaxDepth in BOTH #Element and #Content modes:
        //    Outer path <L1><L2><L3> has baseDepth = 3 (EncryptedData at depth 4; EncryptedKey subtree reaches depth 9 <= 10).
        //    Inner depth 7 (3 + 7 == 10 <= MaxDepth) succeeds; inner depth 8 (3 + 8 == 11 > MaxDepth) fails closed!
        var outerAncestors = new[]
        {
            new XmlExpandedName("L1"),
            new XmlExpandedName("L2"),
            new XmlExpandedName("L3"),
        };
        var nestedEdSel = XmlTargetSelector.ForElement(
            new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace),
            outerAncestors);
        var l3ContainerSel = XmlTargetSelector.ForElement(
            new XmlExpandedName("L3"),
            [new XmlExpandedName("L1"), new XmlExpandedName("L2")]);

        byte[] innerDepth7 = Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("<a>", 7)) + "ok" + string.Concat(Enumerable.Repeat("</a>", 7)));
        byte[] innerDepth8 = Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("<a>", 8)) + "too-deep" + string.Concat(Enumerable.Repeat("</a>", 8)));

        // 3a. #Element mode at depth 4
        byte[] okNestedElemDoc = Encoding.UTF8.GetBytes(
            $"<L1><L2><L3>{Encoding.UTF8.GetString(CraftAuthenticatedEncryptedData(innerDepth7, XmlEncryptionMode.Element))}</L3></L2></L1>");
        using (DecryptedXmlResult okElemRes = XmlEncryption.Decrypt(okNestedElemDoc, nestedEdSel, _resolver1, depth10Opts))
        {
            byte[] reconstructed = okElemRes.ToReconstructedDocumentUtf8Bytes();
            using StxDomDocument dom = StxDomDocument.Parse(reconstructed, new Utf8XmlReaderOptions { MaxDepth = 10 });
            dom.RootElement.LocalName.ShouldBe("L1");
        }

        byte[] overNestedElemDoc = Encoding.UTF8.GetBytes(
            $"<L1><L2><L3>{Encoding.UTF8.GetString(CraftAuthenticatedEncryptedData(innerDepth8, XmlEncryptionMode.Element))}</L3></L2></L1>");
        XmlSecurityException overElemEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(overNestedElemDoc, nestedEdSel, _resolver1, depth10Opts));
        overElemEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        overElemEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_DEPTH");

        // 3b. #Content mode inside <L3> (container depth 3, EncryptedData depth 4)
        byte[] okNestedContentDoc = Encoding.UTF8.GetBytes(
            $"<L1><L2><L3>{Encoding.UTF8.GetString(CraftAuthenticatedEncryptedData(innerDepth7, XmlEncryptionMode.Content))}</L3></L2></L1>");
        using (DecryptedXmlResult okContentRes = XmlEncryption.Decrypt(okNestedContentDoc, l3ContainerSel, _resolver1, depth10Opts))
        {
            byte[] reconstructed = okContentRes.ToReconstructedDocumentUtf8Bytes();
            using StxDomDocument dom = StxDomDocument.Parse(reconstructed, new Utf8XmlReaderOptions { MaxDepth = 10 });
            dom.RootElement.LocalName.ShouldBe("L1");
        }

        byte[] overNestedContentDoc = Encoding.UTF8.GetBytes(
            $"<L1><L2><L3>{Encoding.UTF8.GetString(CraftAuthenticatedEncryptedData(innerDepth8, XmlEncryptionMode.Content))}</L3></L2></L1>");
        XmlSecurityException overContentEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            XmlEncryption.Decrypt(overNestedContentDoc, l3ContainerSel, _resolver1, depth10Opts));
        overContentEx.FailureKind.ShouldBe(XmlSecurityFailureKind.LimitExceeded);
        overContentEx.FailureCode.ShouldBe("CXML_SEC_LIMIT_DEPTH");

        // 4. Non-root #Element starting with UTF-8 BOM, XML declaration, or prolog/epilog comments/PIs -> InvalidInput / CXML_SEC_MALFORMED_DECRYPTED_XML
        var childEdSel = XmlTargetSelector.ForElement(
            new XmlExpandedName("EncryptedData", XmlSecurityAlgorithmUris.XmlEncNamespace),
            [new XmlExpandedName("Outer")]);

        byte[][] badNonRootElementPayloads =
        [
            [0xEF, 0xBB, 0xBF, .. "<Child>bom</Child>"u8],
            "<?xml version=\"1.0\"?><Child>decl</Child>"u8.ToArray(),
            "  <?xml version=\"1.0\" encoding=\"utf-8\"?><Child>ws-decl</Child>"u8.ToArray(),
            "<!--prolog--><Child>comment</Child>"u8.ToArray(),
            "<?pi target?><Child>pi</Child>"u8.ToArray(),
            "<Child>epilog</Child><!--trailing-->"u8.ToArray(),
        ];

        foreach (byte[] badPayload in badNonRootElementPayloads)
        {
            byte[] nonRootDoc = Encoding.UTF8.GetBytes(
                $"<Outer>{Encoding.UTF8.GetString(CraftAuthenticatedEncryptedData(badPayload, XmlEncryptionMode.Element))}</Outer>");
            XmlSecurityException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
                XmlEncryption.Decrypt(nonRootDoc, childEdSel, _resolver1));
            ex.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
            ex.FailureCode.ShouldBe("CXML_SEC_MALFORMED_DECRYPTED_XML");
        }
    }

    private static X509Certificate2 CreateSelfSigned(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static readonly ConcurrentDictionary<string, bool> s_cryptoModuleCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (string? Python, bool ExplicitEnv)> s_cryptoProbeCache = new(StringComparer.Ordinal);

    internal static string? TryProbePythonCryptography(out bool explicitEnv)
    {
        string configured = Environment.GetEnvironmentVariable("STX_SIGNXML_PYTHON") ?? string.Empty;
        (string? python, bool isExplicit) = s_cryptoProbeCache.GetOrAdd(configured, static env =>
        {
            bool isExplicitEnv = !string.IsNullOrWhiteSpace(env);
            string[] candidates = isExplicitEnv ? [env] : ["/tmp/stx-p16-venv/bin/python", "python3"];

            foreach (string candidate in candidates)
            {
                if (candidate.Contains('/', StringComparison.Ordinal) && !File.Exists(candidate))
                    continue;
                if (HasCryptographyAndLxml(candidate))
                    return (candidate, isExplicitEnv);
            }
            return (null, isExplicitEnv);
        });
        explicitEnv = isExplicit;
        return python;
    }

    private static bool HasCryptographyAndLxml(string candidate) =>
        s_cryptoModuleCache.GetOrAdd(candidate, static executable =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = executable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("import cryptography, lxml");
                using Process? p = Process.Start(psi);
                if (p is null)
                    return false;
                if (!p.WaitForExit(10_000))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    return false;
                }
                return p.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        });

    private sealed class XmlEncPythonInteropFactAttribute : TestAttribute, IApplyToTest
    {
        public new void ApplyToTest(Test test)
        {
            base.ApplyToTest(test);
            string? py = TryProbePythonCryptography(out bool explicitEnv);
            if (!explicitEnv && py is null)
            {
                test.RunState = RunState.Ignored;
                test.Properties.Set(PropertyNames.SkipReason, "Python cryptography/lxml interop runtime not provisioned (set STX_SIGNXML_PYTHON to require).");
            }
        }
    }
}
