using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.Cryptography;
using CoreXml.Iso20022;
using CoreXml.Json;
using CoreXml.Saml2;
using CoreXml.Serialization;

namespace CoreXml.CryptoAndVerticals.Sample;

[XmlRoot("Invoice", Namespace = "urn:corexml:samples:billing")]
public sealed class SampleInvoice
{
    [XmlAttribute("Id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("Total", Namespace = "urn:corexml:samples:billing")]
    public decimal Total { get; set; }
}

[XmlSerializable(typeof(SampleInvoice))]
public sealed partial class SampleInvoiceContext : XmlSerializerContext;

public static class Program
{
    private static readonly XmlJsonTranscoder s_fhirTranscoder = XmlJsonTranscoder.ForFhirR4Directory();
    private static readonly BoundedXmlReplayCache s_replayCache = new(maxEntries: 1024);

    public static async Task<int> Main()
    {
        using RSA rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=corexml-sample.example.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var trustPolicy = new PinnedCertificateTrustPolicy([cert], requireDigitalSignatureKeyUsage: true);
        XmlSigningCredentials creds = XmlSigningCredentials.FromCertificate(cert);

        // 1. XMLDSig 1.1 enveloped sign + XSW-safe VerifiedXmlSelection verify & typed deserialize
        byte[] signedInvoice = XmlEnvelopedSignature.SerializeAndSign(
            new SampleInvoice { Id = "inv-1", Total = 149.95m },
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Invoice", "urn:corexml:samples:billing"), XmlIdAttributeRule.Id),
            creds,
            SampleInvoiceContext.Default,
            new XmlSigningOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 });

        using (VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
            signedInvoice,
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Invoice", "urn:corexml:samples:billing"), XmlIdAttributeRule.Id),
            trustPolicy,
            new XmlVerificationOptions { Profile = XmlSignatureProfile.EnvelopedStrictClassicalExcC14nV1 }))
        {
            SampleInvoice? invoice = verified.Deserialize<SampleInvoice>(SampleInvoiceContext.Default);
            if (invoice is null || !string.Equals(invoice.Id, "inv-1", StringComparison.Ordinal) || invoice.Total != 149.95m)
            {
                throw new InvalidOperationException("XMLDSig verified invoice mismatch.");
            }
        }

        // 2. SAML 2.0 sign, verify with replay cache, and confirm replay is rejected
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string assertionXml =
            $"<Assertion ID=\"_sample-assert-1\" IssueInstant=\"{now:yyyy-MM-dd'T'HH:mm:ss'Z'}\" Version=\"2.0\" xmlns=\"urn:oasis:names:tc:SAML:2.0:assertion\">" +
            "<Issuer>https://idp.example.invalid</Issuer>" +
            "<Subject><NameID>clinician@example.invalid</NameID>" +
            "<SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\">" +
            $"<SubjectConfirmationData NotOnOrAfter=\"{now.AddMinutes(5):yyyy-MM-dd'T'HH:mm:ss'Z'}\" Recipient=\"https://sp.example.invalid/acs\"/>" +
            "</SubjectConfirmation></Subject>" +
            $"<Conditions NotBefore=\"{now.AddMinutes(-1):yyyy-MM-dd'T'HH:mm:ss'Z'}\" NotOnOrAfter=\"{now.AddMinutes(5):yyyy-MM-dd'T'HH:mm:ss'Z'}\">" +
            "<AudienceRestriction><Audience>https://sp.example.invalid</Audience></AudienceRestriction></Conditions>" +
            $"<AuthnStatement AuthnInstant=\"{now:yyyy-MM-dd'T'HH:mm:ss'Z'}\">" +
            "<AuthnContext><AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</AuthnContextClassRef></AuthnContext>" +
            "</AuthnStatement></Assertion>";

        byte[] signedAssertion = Saml2ProtocolVerifier.SignAssertion(
            Encoding.UTF8.GetBytes(assertionXml),
            creds,
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1 });

        var samlOptions = new Saml2VerificationOptions
        {
            SignatureProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1,
            ExpectedAudience = "https://sp.example.invalid",
            ExpectedRecipient = "https://sp.example.invalid/acs",
            ReplayCache = s_replayCache,
        };
        Saml2VerifiedAssertion verifiedSaml = await Saml2ProtocolVerifier.VerifyAssertionAsync(signedAssertion, trustPolicy, samlOptions);
        if (!string.Equals(verifiedSaml.Assertion.Issuer.Value, "https://idp.example.invalid", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SAML 2.0 issuer mismatch.");
        }

        bool replayRejected = false;
        try
        {
            _ = await Saml2ProtocolVerifier.VerifyAssertionAsync(signedAssertion, trustPolicy, samlOptions);
        }
        catch (Saml2Exception ex) when (ex.FailureKind == Saml2FailureKind.ReplayDetected)
        {
            replayRejected = true;
        }

        if (!replayRejected)
        {
            throw new InvalidOperationException("Expected replayed SAML 2.0 assertion to be rejected.");
        }

        // 3. FHIR R4 XML <-> JSON transcoding via XmlJsonTranscoder.ForFhirR4Directory()
        const string fhirOrgXml =
            "<Organization xmlns=\"http://hl7.org/fhir\">" +
            "<id value=\"org-sample-1\"/>" +
            "<active value=\"true\"/>" +
            "<name value=\"Synthetic Health Clinic\"/>" +
            "<telecom><system value=\"phone\"/><value value=\"555-0100\"/></telecom>" +
            "</Organization>";

        var jsonOut = new ArrayBufferWriter<byte>();
        s_fhirTranscoder.XmlToJson(Encoding.UTF8.GetBytes(fhirOrgXml), jsonOut);
        string jsonText = Encoding.UTF8.GetString(jsonOut.WrittenSpan);
        if (!jsonText.Contains("\"resourceType\":\"Organization\"", StringComparison.Ordinal)
            || !jsonText.Contains("Synthetic Health Clinic", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unexpected FHIR JSON output: {jsonText}");
        }

        var xmlOut = new ArrayBufferWriter<byte>();
        s_fhirTranscoder.JsonToXml(jsonOut.WrittenSpan, xmlOut);
        string xmlBack = Encoding.UTF8.GetString(xmlOut.WrittenSpan);
        if (!xmlBack.Contains("org-sample-1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unexpected FHIR XML round-trip output: {xmlBack}");
        }

        // 4. ISO 20022 pain.001.001.09 validate, dual-reference sign, and verify
        const string pain001 =
            "<BizMsgEnvlp xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.002.001.01\">" +
            "<AppHdr Id=\"hdr-1\" xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.001.001.02\">" +
            "<Fr><FIId><FinInstnId><BICFI>DEUTDEFFXXX</BICFI></FinInstnId></FIId></Fr>" +
            "<To><FIId><FinInstnId><BICFI>CHASUS33XXX</BICFI></FinInstnId></FIId></To>" +
            "<BizMsgIdr>MSG-SAMPLE-001</BizMsgIdr><MsgDefIdr>pain.001.001.09</MsgDefIdr><CreDt>2026-06-15T10:00:00Z</CreDt>" +
            "</AppHdr>" +
            "<Document Id=\"doc-1\" xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.09\">" +
            "<CstmrCdtTrfInitn>" +
            "<GrpHdr><MsgId>BATCH-1</MsgId><CreDtTm>2026-06-15T10:00:00Z</CreDtTm><NbOfTxs>1</NbOfTxs><CtrlSum>10.00</CtrlSum><InitgPty><Nm>Synthetic GmbH</Nm></InitgPty></GrpHdr>" +
            "<PmtInf><PmtInfId>PMT-1</PmtInfId><PmtMtd>TRF</PmtMtd><ReqdExctnDt><Dt>2026-06-16</Dt></ReqdExctnDt>" +
            "<Dbtr><Nm>Synthetic GmbH</Nm></Dbtr><DbtrAcct><Id><IBAN>DE89370400440532013000</IBAN></Id></DbtrAcct><DbtrAgt><FinInstnId><BICFI>DEUTDEFFXXX</BICFI></FinInstnId></DbtrAgt>" +
            "<CdtTrfTxInf><PmtId><EndToEndId>E2E-1</EndToEndId></PmtId><Amt><InstdAmt Ccy=\"EUR\">10.00</InstdAmt></Amt><Cdtr><Nm>Synthetic Recipient</Nm></Cdtr><CdtrAcct><Id><IBAN>FR7630006000011234567890189</IBAN></Id></CdtrAcct></CdtTrfTxInf>" +
            "</PmtInf></CstmrCdtTrfInitn></Document></BizMsgEnvlp>";

        Iso20022EnvelopeValidationResult envCheck = Iso20022EnvelopeReader.ValidateEnvelope(
            Encoding.UTF8.GetBytes(pain001),
            new Iso20022EnvelopeValidationOptions { CharacterSet = Iso20022CharacterSet.ExtendedUtf8 });
        if (!envCheck.IsValid)
        {
            throw new InvalidOperationException("ISO 20022 envelope failed validation.");
        }

        byte[] signedIso = await Iso20022Signer.SignEnvelopeAsync(
            Encoding.UTF8.GetBytes(pain001),
            creds,
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1 });

        using Iso20022VerifiedEnvelope verifiedIso = await Iso20022Verifier.VerifyEnvelopeAsync(
            signedIso,
            trustPolicy,
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1 });
        if (verifiedIso.DocumentSelection.VerifiedUtf8Length == 0)
        {
            throw new InvalidOperationException("ISO 20022 verified document was empty.");
        }

        Console.WriteLine("PASS CoreXml.CryptoAndVerticals.Sample");
        return 0;
    }
}
