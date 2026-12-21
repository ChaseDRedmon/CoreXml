using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Iso20022;
using System.Text.Xml.Schema;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private const string IsoSmokeXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:stx:iso:smoke"
                   elementFormDefault="qualified">
          <xs:element name="Ping" type="xs:string"/>
        </xs:schema>
        """;

    private const string IsoCatalogXml = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
          <uri name="http://example.invalid/iso20022/envelope.xsd" uri="schemas/envelope.xsd"/>
          <uri name="http://example.invalid/iso20022/head.001.001.03.xsd" uri="schemas/head.001.001.03.xsd"/>
          <uri name="http://example.invalid/iso20022/pain.001.001.11.xsd" uri="schemas/pain.001.001.11.xsd"/>
          <uri name="http://example.invalid/iso20022/types.xsd" uri="schemas/types.xsd"/>
        </catalog>
        """;

    private const string IsoTypesXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:types.common"
                   elementFormDefault="qualified">
          <xs:simpleType name="BicCodeType">
            <xs:restriction base="xs:string">
              <xs:pattern value="[A-Z0-9]{8,11}"/>
            </xs:restriction>
          </xs:simpleType>
          <xs:complexType name="AmountType">
            <xs:simpleContent>
              <xs:extension base="xs:decimal">
                <xs:attribute name="Ccy" type="xs:string" use="required"/>
              </xs:extension>
            </xs:simpleContent>
          </xs:complexType>
        </xs:schema>
        """;

    private const string IsoHeadXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:h="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns:t="urn:iso:std:iso:20022:tech:xsd:types.common"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   elementFormDefault="qualified">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:types.common"
                     schemaLocation="http://example.invalid/iso20022/types.xsd"/>
          <xs:complexType name="PartyId">
            <xs:sequence>
              <xs:element name="FIId">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="FinInstnId">
                      <xs:complexType>
                        <xs:sequence>
                          <xs:element name="BICFI" type="t:BicCodeType"/>
                        </xs:sequence>
                      </xs:complexType>
                    </xs:element>
                  </xs:sequence>
                </xs:complexType>
              </xs:element>
            </xs:sequence>
          </xs:complexType>
          <xs:element name="AppHdr">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Fr" type="h:PartyId"/>
                <xs:element name="To" type="h:PartyId"/>
                <xs:element name="BizMsgIdr" type="xs:string"/>
                <xs:element name="MsgDefIdr" type="xs:string"/>
                <xs:element name="BizSvc" type="xs:string" minOccurs="0"/>
                <xs:element name="CreDt" type="xs:dateTime"/>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string IsoPainXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:t="urn:iso:std:iso:20022:tech:xsd:types.common"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:types.common"
                     schemaLocation="http://example.invalid/iso20022/types.xsd"/>
          <xs:element name="Document">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="CstmrCdtTrfInitn">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="PmtInf">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="CdtTrfTxInf">
                              <xs:complexType>
                                <xs:sequence>
                                  <xs:element name="EndToEndId" type="xs:string"/>
                                  <xs:element name="InstdAmt" type="t:AmountType"/>
                                </xs:sequence>
                              </xs:complexType>
                            </xs:element>
                          </xs:sequence>
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string IsoEnvelopeXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:h="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns:p="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                     schemaLocation="http://example.invalid/iso20022/head.001.001.03.xsd"/>
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                     schemaLocation="http://example.invalid/iso20022/pain.001.001.11.xsd"/>
          <xs:element name="BusinessMessage">
            <xs:complexType>
              <xs:sequence>
                <xs:element ref="h:AppHdr"/>
                <xs:element ref="p:Document"/>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static readonly XmlCompiledSchema s_isoSmokeSchema = XmlCompiledSchema.Compile(
        IsoSmokeXsd,
        new XmlSchemaCompilationOptions
        {
            Resolver = new DictionaryXmlSchemaResolver().Add("ping.xsd", IsoSmokeXsd, "urn:stx:iso:smoke"),
        });

    private static readonly XmlCompiledSchema s_isoCatalogSchema = Iso20022CatalogSchemaCompiler.CompileFromVirtualCatalog(
        XmlCatalog.Parse(IsoCatalogXml),
        static key => key switch
        {
            "schemas/envelope.xsd" => (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(IsoEnvelopeXsd),
            "schemas/head.001.001.03.xsd" => (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(IsoHeadXsd),
            "schemas/pain.001.001.11.xsd" => (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(IsoPainXsd),
            "schemas/types.xsd" => (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(IsoTypesXsd),
            _ => null,
        },
        "http://example.invalid/iso20022/envelope.xsd");

    private static async Task VerifyIso20022Async()
    {
        // 1. Character sets, exact decimals, timezone UTC normalization, offline code lists
        Require(Iso20022CharsetValidator.Validate("Invoice 2025-01/15 (Ref: A+B)", Iso20022CharacterSet.FinX).IsValid, "ISO 20022 FIN-X valid check failed");
        Require(!Iso20022CharsetValidator.Validate("Bad_Char", Iso20022CharacterSet.FinX).IsValid, "ISO 20022 FIN-X reject check failed");
        Require(Iso20022CharsetValidator.Validate("Müller Zürich €", Iso20022CharacterSet.ExtendedUtf8).IsValid, "ISO 20022 Extended UTF-8 valid check failed");
        Require(!Iso20022CharsetValidator.Validate("Emoji \U0001F600", Iso20022CharacterSet.ExtendedUtf8).IsValid, "ISO 20022 Extended UTF-8 emoji reject failed");

        Require(Iso20022DecimalValidator.Validate("125.50", "EUR").IsValid, "ISO 20022 EUR decimal check failed");
        Require(!Iso20022DecimalValidator.Validate("10.5", "JPY").IsValid, "ISO 20022 JPY scale reject failed");
        Require(Iso20022DecimalValidator.Validate("12.345", "KWD").IsValid, "ISO 20022 KWD scale check failed");

        DateTimeOffset utc = Iso20022DateTimeValidator.ParseUtc("2025-05-01T10:15:30+02:00");
        Require(utc.Offset == TimeSpan.Zero && utc.Hour == 8, "ISO 20022 UTC normalization failed");

        Require(Iso20022CodeListProvider.Default.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "SALA"), "ISO 20022 code list lookup failed");

        // 2. Streaming envelope write + validate
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Iso20022EnvelopeWriter(buffer))
        {
            writer.WriteEnvelopeStart();
            writer.WriteAppHdr(new Iso20022MessageHeader
            {
                NamespaceUri = Iso20022Constants.Head001V03Namespace,
                BizMsgIdr = "AOT-MSG-1",
                MsgDefIdr = "pain.001.001.11",
                BizSvc = "swift.cbprplus.02",
                RawCreationDateTime = "2025-05-01T10:15:30Z",
                FromBic = "BANKDEFFXXX",
                ToBic = "BANKGB2LXXX",
                ElementId = "bah-aot",
            });
            writer.WriteDocumentStart("urn:iso:std:iso:20022:tech:xsd:pain.001.001.11", "doc-aot");
            writer.WriteStartElement("CstmrCdtTrfInitn");
            writer.WriteStartElement("PmtInf");
            writer.WriteStartElement("CdtTrfTxInf");
            writer.WriteSimpleElement("EndToEndId", "E2E-AOT-1");
            writer.WriteAmountElement("InstdAmt", "250.75", "EUR");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteDocumentEnd();
            writer.WriteEnvelopeEnd();
        }

        byte[] envelope = buffer.WrittenSpan.ToArray();
        Iso20022EnvelopeValidationResult val = Iso20022EnvelopeReader.ValidateEnvelope(envelope);
        Require(val.IsValid && val.TransactionCount == 1, "ISO 20022 envelope validation failed under AOT");

        // 3. Offline XSD compilation via IXmlSchemaResolver and Iso20022CatalogSchemaCompiler
        Require(s_isoSmokeSchema.Validate("<Ping xmlns=\"urn:stx:iso:smoke\">ok</Ping>").IsValid, "ISO 20022 offline XSD smoke failed");
        Iso20022EnvelopeValidationResult catVal = Iso20022EnvelopeReader.ValidateEnvelope(
            envelope,
            new Iso20022EnvelopeValidationOptions { CompiledSchema = s_isoCatalogSchema });
        Require(catVal.IsValid && catVal.TransactionCount == 1, "ISO 20022 Catalogs-compiled XSD validation failed under AOT");

        // 4. HMAC LAU round-trip
        byte[] key = RandomNumberGenerator.GetBytes(32);
        byte[] mac = Iso20022LauAuthenticator.ComputeCanonicalMac(envelope, key);
        Require(Iso20022LauAuthenticator.VerifyCanonicalMac(envelope, key, mac), "ISO 20022 LAU verify failed");

        // 5. Dual-reference XMLDSig (ECDSA-SHA384 P-384 Exc-C14N 1.0) sign & verify
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var req = new CertificateRequest("CN=stx-iso20022-aot", ecdsa, HashAlgorithmName.SHA384);
        using X509Certificate2 cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trust = new PinnedCertificateTrustPolicy([cert]);
        var isoStrictProfile = Iso20022SignatureProfile.Create(
            "stx-iso20022-ecdsa-sha384-exc-c14n/v1",
            XmlSignatureAlgorithm.EcdsaSha384,
            XmlDigestAlgorithm.Sha384,
            XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            minimumRsaKeySizeBits: 3072);

        byte[] signed = await Iso20022Signer.SignEnvelopeAsync(
            envelope,
            creds,
            new Iso20022SigningOptions { Profile = isoStrictProfile }).ConfigureAwait(false);

        using Iso20022VerifiedEnvelope verified = await Iso20022Verifier.VerifyEnvelopeAsync(
            signed,
            trust,
            new Iso20022VerificationOptions { Profile = isoStrictProfile }).ConfigureAwait(false);

        Require(string.Equals(verified.Header.BizMsgIdr, "AOT-MSG-1", StringComparison.Ordinal), "ISO 20022 verified header mismatch");
        Require(string.Equals(verified.DocumentMetadata.MessageDefinitionId, "pain.001.001.11", StringComparison.Ordinal), "ISO 20022 verified doc mismatch");
    }
}
