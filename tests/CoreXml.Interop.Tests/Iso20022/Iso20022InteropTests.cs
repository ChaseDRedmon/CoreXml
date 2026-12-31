using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using CoreXml.Cryptography;
using CoreXml.Iso20022;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using BclXmlAttribute = System.Xml.Serialization.XmlAttributeAttribute;
using BclXmlElement = System.Xml.Serialization.XmlElementAttribute;
using BclXmlRoot = System.Xml.Serialization.XmlRootAttribute;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;

namespace CoreXml.Interop.Tests.Iso20022;

[BclXmlRoot("Amt", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
[XmlRoot("Amt", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
public sealed class IsoAmt
{
    [BclXmlElement("InstdAmt")]
    [XmlElement("InstdAmt", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
    public IsoCurrencyAmount? InstdAmt { get; set; }
}

public sealed class IsoCurrencyAmount
{
    [BclXmlAttribute("Ccy")]
    [XmlAttribute("Ccy")]
    public string Ccy { get; set; } = "EUR";

    [System.Xml.Serialization.XmlText]
    [XmlText]
    public decimal Value { get; set; }
}

public sealed class IsoPartyName
{
    [BclXmlElement("Nm")]
    [XmlElement("Nm", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
    public string Nm { get; set; } = string.Empty;
}

public sealed class IsoPaymentInfo
{
    [BclXmlElement("PmtInfId")]
    [XmlElement("PmtInfId", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
    public string PmtInfId { get; set; } = string.Empty;

    [BclXmlElement("Dbtr")]
    [XmlElement("Dbtr", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
    public IsoPartyName? Dbtr { get; set; }

    [BclXmlElement("Amt")]
    [XmlElement("Amt", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
    public IsoAmt? Amt { get; set; }
}

[BclXmlRoot("CstmrCdtTrfInitn", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
[XmlRoot("CstmrCdtTrfInitn", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
public sealed class IsoPain001Summary
{
    [BclXmlElement("MsgId")]
    [XmlElement("MsgId", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09")]
    public string MsgId { get; set; } = string.Empty;

    [BclXmlElement("PmtInf")]
    [XmlElement("PmtInf", Namespace = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.09", IsUnwrapped = true)]
    public List<IsoPaymentInfo>? Payments { get; set; }
}

[XmlSerializable(typeof(IsoPain001Summary))]
public partial class IsoPain001Context : XmlSerializerContext;

public sealed class Iso20022InteropTests
{
    private const string Pain001Envelope =
        "<BizMsgEnvlp xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.002.001.01\">" +
        "<AppHdr Id=\"hdr-1\" xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.001.001.02\">" +
        "<Fr><FIId><FinInstnId><BICFI>DEUTDEFFXXX</BICFI></FinInstnId></FIId></Fr>" +
        "<To><FIId><FinInstnId><BICFI>CHASUS33XXX</BICFI></FinInstnId></FIId></To>" +
        "<BizMsgIdr>MSG-PAIN001-2026-0001</BizMsgIdr><MsgDefIdr>pain.001.001.09</MsgDefIdr><CreDt>2026-06-15T10:00:00Z</CreDt>" +
        "</AppHdr>" +
        "<Document Id=\"doc-1\" xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.09\">" +
        "<CstmrCdtTrfInitn>" +
        "<GrpHdr><MsgId>PAIN-BATCH-001</MsgId><CreDtTm>2026-06-15T10:00:00Z</CreDtTm><NbOfTxs>2</NbOfTxs><CtrlSum>1250.55</CtrlSum><InitgPty><Nm>Müller &amp; Söhne GmbH</Nm></InitgPty></GrpHdr>" +
        "<PmtInf><PmtInfId>PMT-EUR-1</PmtInfId><PmtMtd>TRF</PmtMtd><ReqdExctnDt><Dt>2026-06-16</Dt></ReqdExctnDt>" +
        "<Dbtr><Nm>Müller &amp; Söhne GmbH</Nm></Dbtr><DbtrAcct><Id><IBAN>DE89370400440532013000</IBAN></Id></DbtrAcct><DbtrAgt><FinInstnId><BICFI>DEUTDEFFXXX</BICFI></FinInstnId></DbtrAgt>" +
        "<CdtTrfTxInf><PmtId><EndToEndId>E2E-EUR-1</EndToEndId></PmtId><Amt><InstdAmt Ccy=\"EUR\">1250.50</InstdAmt></Amt><Cdtr><Nm>Acme Synthetic EU</Nm></Cdtr><CdtrAcct><Id><IBAN>FR7630006000011234567890189</IBAN></Id></CdtrAcct></CdtTrfTxInf>" +
        "<CdtTrfTxInf><PmtId><EndToEndId>E2E-USD-2</EndToEndId></PmtId><Amt><InstdAmt Ccy=\"USD\">0.05</InstdAmt></Amt><Cdtr><Nm>Acme Synthetic US</Nm></Cdtr><CdtrAcct><Id><Othr><Id>000123456789</Id></Othr></Id></CdtrAcct></CdtTrfTxInf>" +
        "</PmtInf></CstmrCdtTrfInitn></Document></BizMsgEnvlp>";

    private const string Camt053Envelope =
        "<BizMsgEnvlp xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.002.001.01\">" +
        "<AppHdr Id=\"hdr-c1\" xmlns=\"urn:iso:std:iso:20022:tech:xsd:head.001.001.02\">" +
        "<Fr><FIId><FinInstnId><BICFI>CHASUS33XXX</BICFI></FinInstnId></FIId></Fr>" +
        "<To><FIId><FinInstnId><BICFI>DEUTDEFFXXX</BICFI></FinInstnId></FIId></To>" +
        "<BizMsgIdr>MSG-CAMT053-2026-0001</BizMsgIdr><MsgDefIdr>camt.053.001.08</MsgDefIdr><CreDt>2026-06-15T23:59:00Z</CreDt>" +
        "</AppHdr>" +
        "<Document Id=\"doc-c1\" xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.08\">" +
        "<BkToCstmrStmt>" +
        "<GrpHdr><MsgId>CAMT-STMT-001</MsgId><CreDtTm>2026-06-15T23:59:00Z</CreDtTm></GrpHdr>" +
        "<Stmt><Id>STMT-2026-06-15</Id><Acct><Id><IBAN>DE89370400440532013000</IBAN></Id></Acct>" +
        "<Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy=\"EUR\">10000.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-06-15</Dt></Dt></Bal>" +
        "<Ntry><Amt Ccy=\"EUR\">1250.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts><Cd>BOOK</Cd></Sts></Ntry>" +
        "<Ntry><Amt Ccy=\"EUR\">0.05</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts><Cd>PDNG</Cd></Sts></Ntry>" +
        "</Stmt></BkToCstmrStmt></Document></BizMsgEnvlp>";

    [TestCase("pain.001.001.09", Pain001Envelope, 2)]
    [TestCase("camt.053.001.08", Camt053Envelope, 2)]
    public async Task Pain001AndCamt053_ValidateSignAndVerifyEnvelope_MatchesXDocument(string msgDef, string xml, int expectedTxs)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        var summaries = new List<Iso20022TransactionSummary>();
        var opts = new Iso20022EnvelopeValidationOptions
        {
            CharacterSet = Iso20022CharacterSet.ExtendedUtf8,
        };
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(utf8, opts, summaries.Add);
        result.IsValid.ShouldBeTrue(string.Join("; ", result.Diagnostics.Select(static d => d.Message)));
        summaries.Count.ShouldBe(expectedTxs);

        XDocument xdoc = XDocument.Parse(xml);
        string xdocMsgDef = xdoc.Descendants().First(static e => string.Equals(e.Name.LocalName, "MsgDefIdr", StringComparison.Ordinal)).Value;
        xdocMsgDef.ShouldBe(msgDef);

        using RSA rsa = RSA.Create(3072);
        var req = new CertificateRequest("CN=iso20022-synthetic.example.invalid", rsa, HashAlgorithmName.SHA384, RSASignaturePadding.Pss);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        byte[] signed = await Iso20022Signer.SignEnvelopeAsync(
            utf8,
            XmlSigningCredentials.FromCertificate(cert),
            new Iso20022SigningOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1, EnvelopeOptions = opts });

        using Iso20022VerifiedEnvelope verified = await Iso20022Verifier.VerifyEnvelopeAsync(
            signed,
            new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: false),
            new Iso20022VerificationOptions { Profile = Iso20022SignatureProfile.StrictClassicalExcC14nV1, EnvelopeOptions = opts });

        string verifiedDoc = Encoding.UTF8.GetString(verified.DocumentSelection.ToUtf8Bytes());
        if (string.Equals(msgDef, "pain.001.001.09", StringComparison.Ordinal))
        {
            verifiedDoc.ShouldContain("1250.50", Case.Sensitive);
            verifiedDoc.ShouldContain("0.05", Case.Sensitive);
            verifiedDoc.ShouldContain("Müller &amp; Söhne GmbH", Case.Sensitive);
        }
        else
        {
            verifiedDoc.ShouldContain("10000.00", Case.Sensitive);
            verifiedDoc.ShouldContain("BOOK", Case.Sensitive);
            verifiedDoc.ShouldContain("PDNG", Case.Sensitive);
        }
    }

    [Test]
    public void Pain001Summary_CoreXmlReflectionAndSourceGen_MatchBclXmlSerializer()
    {
        var model = new IsoPain001Summary
        {
            MsgId = "PAIN-BATCH-001",
            Payments =
            [
                new IsoPaymentInfo
                {
                    PmtInfId = "PMT-EUR-1",
                    Dbtr = new IsoPartyName { Nm = "Müller & Söhne GmbH" },
                    Amt = new IsoAmt { InstdAmt = new IsoCurrencyAmount { Ccy = "EUR", Value = 1250.50m } },
                },
                new IsoPaymentInfo
                {
                    PmtInfId = "PMT-USD-2",
                    Dbtr = new IsoPartyName { Nm = "Müller & Söhne GmbH" },
                    Amt = new IsoAmt { InstdAmt = new IsoCurrencyAmount { Ccy = "USD", Value = 0.05m } },
                },
            ],
        };

        var bcl = new BclXmlSerializer(typeof(IsoPain001Summary));
        using var ms = new MemoryStream();
        bcl.Serialize(ms, model);
        byte[] bclBytes = ms.ToArray();

        byte[] reflBytes = XmlSerializer.SerializeToUtf8Bytes(model);
        byte[] genBytes = XmlSerializer.SerializeToUtf8Bytes(model, IsoPain001Context.Default);

        // Cross-deserialize BCL XML via CoreXml Reflection & SourceGen.
        IsoPain001Summary? rFromBcl = XmlSerializer.Deserialize<IsoPain001Summary>(bclBytes);
        IsoPain001Summary? gFromBcl = XmlSerializer.Deserialize<IsoPain001Summary>(bclBytes, IsoPain001Context.Default);

        // Cross-deserialize CoreXml XML via BCL.
        using var rms = new MemoryStream(reflBytes);
        using var gms = new MemoryStream(genBytes);
        var bclFromRefl = (IsoPain001Summary)bcl.Deserialize(rms)!;
        var bclFromGen = (IsoPain001Summary)bcl.Deserialize(gms)!;

        foreach (IsoPain001Summary s in new[] { rFromBcl!, gFromBcl!, bclFromRefl, bclFromGen })
        {
            s.MsgId.ShouldBe("PAIN-BATCH-001");
            s.Payments!.Count.ShouldBe(2);
            s.Payments[0].Dbtr!.Nm.ShouldBe("Müller & Söhne GmbH");
            s.Payments[0].Amt!.InstdAmt!.Value.ToString(CultureInfo.InvariantCulture).ShouldBe("1250.50");
            s.Payments[1].Amt!.InstdAmt!.Ccy.ShouldBe("USD");
            s.Payments[1].Amt!.InstdAmt!.Value.ToString(CultureInfo.InvariantCulture).ShouldBe("0.05");
        }
    }
}
