using System.Buffers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.Iso20022;
using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Iso20022.Tests;

public sealed class Iso20022SecurityAndEnvelopeTests
{
    private const string SyntheticBahXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   elementFormDefault="qualified">
          <xs:element name="AppHdr">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Fr" minOccurs="0">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="FIId">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="FinInstnId">
                              <xs:complexType>
                                <xs:sequence>
                                  <xs:element name="BICFI" type="xs:string"/>
                                </xs:sequence>
                              </xs:complexType>
                            </xs:element>
                          </xs:sequence>
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                  </xs:complexType>
                </xs:element>
                <xs:element name="To" minOccurs="0">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="FIId">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="FinInstnId">
                              <xs:complexType>
                                <xs:sequence>
                                  <xs:element name="BICFI" type="xs:string"/>
                                </xs:sequence>
                              </xs:complexType>
                            </xs:element>
                          </xs:sequence>
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                  </xs:complexType>
                </xs:element>
                <xs:element name="BizMsgIdr" type="xs:string"/>
                <xs:element name="MsgDefIdr" type="xs:string"/>
                <xs:element name="BizSvc" type="xs:string" minOccurs="0"/>
                <xs:element name="CreDt" type="xs:string"/>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string SyntheticPainXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   xmlns="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11"
                   elementFormDefault="qualified">
          <xs:element name="Document">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="CstmrCdtTrfInitn">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="GrpHdr">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="MsgId" type="xs:string"/>
                            <xs:element name="CreDtTm" type="xs:string"/>
                            <xs:element name="NbOfTxs" type="xs:string"/>
                          </xs:sequence>
                        </xs:complexType>
                      </xs:element>
                      <xs:element name="PmtInf">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="CdtTrfTxInf" maxOccurs="unbounded">
                              <xs:complexType>
                                <xs:sequence>
                                  <xs:element name="EndToEndId" type="xs:string"/>
                                  <xs:element name="InstdAmt">
                                    <xs:complexType>
                                      <xs:simpleContent>
                                        <xs:extension base="xs:string">
                                          <xs:attribute name="Ccy" type="xs:string" use="required"/>
                                        </xs:extension>
                                      </xs:simpleContent>
                                    </xs:complexType>
                                  </xs:element>
                                  <xs:element name="Purp" minOccurs="0">
                                    <xs:complexType>
                                      <xs:sequence>
                                        <xs:element name="Cd" type="xs:string"/>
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
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
              <xs:attribute name="Id" type="xs:string" use="optional"/>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string SyntheticEnvelopeXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:bah="urn:iso:std:iso:20022:tech:xsd:head.001.001.03"
                   xmlns:doc="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11">
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:head.001.001.03" schemaLocation="bah.xsd"/>
          <xs:import namespace="urn:iso:std:iso:20022:tech:xsd:pain.001.001.11" schemaLocation="pain.xsd"/>
          <xs:element name="BusinessMessage">
            <xs:complexType>
              <xs:sequence>
                <xs:element ref="bah:AppHdr"/>
                <xs:element ref="doc:Document"/>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static byte[] BuildSyntheticEnvelope(
        string appHdrNs = Iso20022Constants.Head001V03Namespace,
        string docNs = "urn:iso:std:iso:20022:tech:xsd:pain.001.001.11",
        string msgDefIdr = "pain.001.001.11",
        int txCount = 2,
        string currency = "EUR",
        string amount = "125.50",
        string purposeCode = "SALA",
        string creDt = "2025-05-01T10:15:30+02:00",
        string appHdrId = "bah-1",
        string docId = "doc-1")
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using var writer = new Iso20022EnvelopeWriter(buffer);
        writer.WriteEnvelopeStart();
        writer.WriteAppHdr(new Iso20022MessageHeader
        {
            NamespaceUri = appHdrNs,
            BizMsgIdr = "MSG-2025-0001",
            MsgDefIdr = msgDefIdr,
            BizSvc = "swift.cbprplus.02",
            RawCreationDateTime = creDt,
            FromBic = "BANKDEFFXXX",
            ToBic = "BANKGB2LXXX",
            ElementId = appHdrId,
        });
        writer.WriteDocumentStart(docNs, docId);
        writer.WriteStartElement("CstmrCdtTrfInitn");
        writer.WriteStartElement("GrpHdr");
        writer.WriteSimpleElement("MsgId", "GRP-001");
        writer.WriteDateTimeElement("CreDtTm", new DateTimeOffset(2025, 5, 1, 8, 15, 30, TimeSpan.Zero));
        writer.WriteSimpleElement("NbOfTxs", txCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteEndElement();
        writer.WriteStartElement("PmtInf");
        for (int i = 0; i < txCount; i++)
        {
            writer.WriteStartElement("CdtTrfTxInf");
            writer.WriteSimpleElement("EndToEndId", $"E2E-{i + 1}");
            writer.WriteAmountElement("InstdAmt", amount, currency);
            writer.WriteStartElement("Purp");
            writer.WriteSimpleElement("Cd", purposeCode);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteDocumentEnd();
        writer.WriteEnvelopeEnd();
        return buffer.WrittenSpan.ToArray();
    }
    [TestCase(Iso20022Constants.Head001V02Namespace,"urn:iso:std:iso:20022:tech:xsd:pacs.008.001.10","pacs.008.001.10",Iso20022MessageFamily.Pacs)]
    [TestCase(Iso20022Constants.Head001V03Namespace,"urn:iso:std:iso:20022:tech:xsd:pain.001.001.11","pain.001.001.11",Iso20022MessageFamily.Pain)]
    [TestCase(Iso20022Constants.Head001V04Namespace,"urn:iso:std:iso:20022:tech:xsd:camt.053.001.10","camt.053.001.10",Iso20022MessageFamily.Camt)]
    [TestCase(Iso20022Constants.Head001V03Namespace,"urn:iso:std:iso:20022:tech:xsd:sese.023.001.10","sese.023.001.10",Iso20022MessageFamily.Sese)]
    [TestCase(Iso20022Constants.Head001V03Namespace,"urn:iso:std:iso:20022:tech:xsd:seev.031.001.12","seev.031.001.12",Iso20022MessageFamily.Seev)]
    public void EnvelopeReader_validates_all_supported_bah_versions_and_document_families(
        string appHdrNs,
        string docNs,
        string msgDef,
        Iso20022MessageFamily expectedFamily)
    {
        byte[] xml = BuildSyntheticEnvelope(appHdrNs, docNs, msgDef);
        long observedTx = 0;
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(
            xml,
            onTransaction: _ => observedTx++);

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Diagnostics));
        result.Header!.NamespaceUri.ShouldBe(appHdrNs);
        result.Document!.Family.ShouldBe(expectedFamily);
        result.Document.MessageDefinitionId.ShouldBe(msgDef);
        result.Header.FromBic.ShouldBe("BANKDEFFXXX");
        result.Header.ToBic.ShouldBe("BANKGB2LXXX");
        result.TransactionCount.ShouldBe(2);
        observedTx.ShouldBe(2);
    }

    [Test]
    public void EnvelopeReader_rejects_utf8_bom_utf16_bom_and_non_utf8_encoding()
    {
        byte[] clean = BuildSyntheticEnvelope();

        // UTF-8 BOM EF BB BF
        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. clean];
        Iso20022EnvelopeValidationResult r1 = Iso20022EnvelopeReader.ValidateEnvelope(utf8Bom);
        r1.IsValid.ShouldBeFalse();
        r1.Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.BomNotAllowed);

        // UTF-16 LE BOM FF FE
        byte[] utf16Bom = [0xFF, 0xFE, .. clean];
        Iso20022EnvelopeValidationResult r2 = Iso20022EnvelopeReader.ValidateEnvelope(utf16Bom);
        r2.IsValid.ShouldBeFalse();
        r2.Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.BomNotAllowed);

        // Non-UTF-8 encoding declaration
        string latin1 = Encoding.UTF8.GetString(clean).Replace("encoding=\"UTF-8\"", "encoding=\"ISO-8859-1\"", StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult r3 = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(latin1));
        r3.IsValid.ShouldBeFalse();
        r3.Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.InvalidEncoding);
    }

    [Test]
    public void EnvelopeReader_streams_multi_megabyte_batch_in_bounded_memory()
    {
        const int txCount = 20_000;
        byte[] xml = BuildSyntheticEnvelope(txCount: txCount);
        (xml.Length > 2 * 1024 * 1024).ShouldBeTrue();

        using var ms = new MemoryStream(xml, writable: false);
        long observed = 0;
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(
            ms,
            onTransaction: _ => observed++);

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Diagnostics));
        result.TransactionCount.ShouldBe(txCount);
        observed.ShouldBe(txCount);
    }

    [Test]
    public void EnvelopeReader_compiles_and_validates_offline_xsd_via_IXmlSchemaResolver()
    {
        var resolver = new DictionaryXmlSchemaResolver()
            .Add("bah.xsd", SyntheticBahXsd, Iso20022Constants.Head001V03Namespace)
            .Add("pain.xsd", SyntheticPainXsd, "urn:iso:std:iso:20022:tech:xsd:pain.001.001.11");

        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(
            SyntheticEnvelopeXsd,
            new XmlSchemaCompilationOptions { Resolver = resolver });

        byte[] xml = BuildSyntheticEnvelope();
        var options = new Iso20022EnvelopeValidationOptions { CompiledSchema = compiled };

        Iso20022EnvelopeValidationResult validResult = Iso20022EnvelopeReader.ValidateEnvelope(xml, options);
        validResult.IsValid.ShouldBeTrue(string.Join("; ", validResult.Diagnostics));

        // Corrupt XML with unexpected element to prove XSD runs
        string broken = Encoding.UTF8.GetString(xml).Replace("<EndToEndId>", "<UnexpectedTag>x</UnexpectedTag><EndToEndId>", StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult invalidResult = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(broken), options);
        invalidResult.IsValid.ShouldBeFalse();
        invalidResult.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.SchemaValidationFailed).ShouldBeTrue();
    }
    [TestCase("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>","<InstdAmt Ccy=\"EUR\">125<!--x-->.50</InstdAmt>")]
    [TestCase("<BICFI>BANKDEFFXXX</BICFI>","<BICFI>BANK<!--x-->DEFFXXX</BICFI>")]
    [TestCase("<BizMsgIdr>MSG-2025-0001</BizMsgIdr>","<BizMsgIdr>MSG<?pi data?>-2025-0001</BizMsgIdr>")]
    public void EnvelopeReader_rejects_comments_and_pis_in_critical_elements(string target, string replacement)
    {
        string xml = Encoding.UTF8.GetString(BuildSyntheticEnvelope()).Replace(target, replacement, StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult result = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(xml));
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.ForbiddenNodeInCriticalElement).ShouldBeTrue();
    }

    [Test]
    public void LauAuthenticator_round_trips_exact_and_canonical_and_rejects_weak_algorithms_and_tampering()
    {
        byte[] envelope = BuildSyntheticEnvelope();
        byte[] key = RandomNumberGenerator.GetBytes(32);

        byte[] mac = Iso20022LauAuthenticator.ComputeExactMac(envelope, key);
        mac.Length.ShouldBe(32);
        Iso20022LauAuthenticator.VerifyExactMac(envelope, key, mac).ShouldBeTrue();
        Iso20022LauAuthenticator.VerifyExactMac(envelope, key, mac, "http://www.w3.org/2001/04/xmldsig-more#hmac-sha256").ShouldBeTrue();

        // Truncated & mutated tag fail
        Iso20022LauAuthenticator.VerifyExactMac(envelope, key, mac.AsSpan(0, 16)).ShouldBeFalse();
        byte[] mutated = [.. mac];
        mutated[0] ^= 0xFF;
        Iso20022LauAuthenticator.VerifyExactMac(envelope, key, mutated).ShouldBeFalse();

        // Canonical round-trip
        byte[] cMac = Iso20022LauAuthenticator.ComputeCanonicalMac(envelope, key);
        Iso20022LauAuthenticator.VerifyCanonicalMac(envelope, key, cMac).ShouldBeTrue();

        // Base64 convenience
        string b64 = Iso20022LauAuthenticator.ComputeCanonicalMacBase64(envelope, key);
        Iso20022LauAuthenticator.VerifyCanonicalMacBase64(envelope, key, b64).ShouldBeTrue();

        // Short key rejected
        byte[] shortKey = new byte[16];
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => Iso20022LauAuthenticator.ComputeExactMac(envelope, shortKey));

        // Legacy HMAC-SHA1 and MD5 URIs rejected fail-closed
        ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
            Iso20022LauAuthenticator.VerifyExactMac(envelope, key, mac, "http://www.w3.org/2000/09/xmldsig#hmac-sha1"));
        ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
            Iso20022LauAuthenticator.VerifyCanonicalMac(envelope, key, cMac, "http://www.w3.org/2001/04/xmldsig-more#hmac-md5"));
    }

    [Test]
    public async Task DualReference_signing_and_verification_round_trips_for_rsa_rsapss_ecdsa_and_both_c14n_profiles()
    {
        byte[] unsignedEnvelope = BuildSyntheticEnvelope();

        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 rsaCert = CreateSelfSignedRsaCert(rsa);
        var rsaCreds = XmlSigningCredentials.FromCertificate(rsaCert);
        var rsaTrust = new PinnedCertificateTrustPolicy([rsaCert]);

        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 ecCert = CreateSelfSignedEcCert(ecdsa);
        var ecCreds = XmlSigningCredentials.FromCertificate(ecCert);
        var ecTrust = new PinnedCertificateTrustPolicy([ecCert]);

        (Iso20022SignatureProfile Profile, XmlSigningCredentials Creds, IXmlSignerTrustPolicy Trust)[] cases =
        [
            (Iso20022SignatureProfile.RsaSha256ExcC14nV1, rsaCreds, rsaTrust),
            (Iso20022SignatureProfile.RsaSha256C14n11V1, rsaCreds, rsaTrust),
            (Iso20022SignatureProfile.RsaPssSha256ExcC14nV1, rsaCreds, rsaTrust),
            (Iso20022SignatureProfile.RsaPssSha256C14n11V1, rsaCreds, rsaTrust),
            (Iso20022SignatureProfile.EcdsaSha256ExcC14nV1, ecCreds, ecTrust),
            (Iso20022SignatureProfile.EcdsaSha256C14n11V1, ecCreds, ecTrust),
        ];

        foreach (var (profile, creds, trust) in cases)
        {
            byte[] signed = await Iso20022Signer.SignEnvelopeAsync(
                unsignedEnvelope,
                creds,
                new Iso20022SigningOptions { Profile = profile });

            using Iso20022VerifiedEnvelope verified = await Iso20022Verifier.VerifyEnvelopeAsync(
                signed,
                trust,
                new Iso20022VerificationOptions { Profile = profile });

            verified.Header.BizMsgIdr.ShouldBe("MSG-2025-0001");
            verified.DocumentMetadata.MessageDefinitionId.ShouldBe("pain.001.001.11");
            verified.AppHdrSelection.TargetId.ShouldBe("bah-1");
            verified.DocumentSelection.TargetId.ShouldBe("doc-1");
        }
    }

    [Test]
    public async Task Verifier_rejects_bah_document_swap_unsigned_document_injection_missing_ref_duplicate_id_and_weak_alg()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateSelfSignedRsaCert(rsa);
        var creds = XmlSigningCredentials.FromCertificate(cert);
        var trust = new PinnedCertificateTrustPolicy([cert]);

        byte[] envA = BuildSyntheticEnvelope(appHdrId: "bah-a", docId: "doc-a", amount: "10.00");
        byte[] signedA = await Iso20022Signer.SignEnvelopeAsync(envA, creds);
        string signedAXml = Encoding.UTF8.GetString(signedA);

        // 1. BAH-Document swap (XSW): replace signed Document with a different Document from another message
        byte[] envB = BuildSyntheticEnvelope(appHdrId: "bah-b", docId: "doc-a", amount: "99999.00");
        string envBXml = Encoding.UTF8.GetString(envB);
        int docStartA = signedAXml.IndexOf("<Document ", StringComparison.Ordinal);
        int docEndA = signedAXml.IndexOf("</Document>", StringComparison.Ordinal) + "</Document>".Length;
        int docStartB = envBXml.IndexOf("<Document ", StringComparison.Ordinal);
        int docEndB = envBXml.IndexOf("</Document>", StringComparison.Ordinal) + "</Document>".Length;
        string swapped = string.Concat(signedAXml.AsSpan(0, docStartA), envBXml.AsSpan(docStartB, docEndB - docStartB), signedAXml.AsSpan(docEndA));
        await Should.ThrowAsync<Exception>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(Encoding.UTF8.GetBytes(swapped), trust));

        // 2. Unsigned <Document> injection
        string injectedDoc = signedAXml.Replace(
            "</BusinessMessage>",
            "<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.11\" Id=\"evil-doc\"><CstmrCdtTrfInitn/></Document></BusinessMessage>",
            StringComparison.Ordinal);
        Iso20022ValidationException injectEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(Encoding.UTF8.GetBytes(injectedDoc), trust));
        injectEx.ErrorCode.ShouldBe(Iso20022ErrorCode.UnsignedDocumentInjection);

        // 3. Missing <AppHdr> reference (drop first <ds:Reference> or <Reference>)
        string refTag = signedAXml.Contains("<ds:Reference ", StringComparison.Ordinal) ? "<ds:Reference " : "<Reference ";
        string refEndTag = refTag.StartsWith("<ds:", StringComparison.Ordinal) ? "</ds:Reference>" : "</Reference>";
        int ref1Start = signedAXml.IndexOf(refTag, StringComparison.Ordinal);
        (ref1Start >= 0).ShouldBeTrue("Expected first XMLDSig Reference element.");
        int ref1End = signedAXml.IndexOf(refEndTag, ref1Start, StringComparison.Ordinal) + refEndTag.Length;
        string missingAppHdrRef = string.Concat(signedAXml.AsSpan(0, ref1Start), signedAXml.AsSpan(ref1End));
        await Should.ThrowAsync<Exception>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(Encoding.UTF8.GetBytes(missingAppHdrRef), trust));

        // 4. Duplicate Id between AppHdr and Document
        byte[] dupIdEnv = BuildSyntheticEnvelope(appHdrId: "same-id", docId: "same-id");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Signer.SignEnvelopeAsync(dupIdEnv, creds));

        // 5. Weak RSA key size / algorithm rejected
        ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
            Iso20022SignatureProfile.Create("weak", XmlSignatureAlgorithm.RsaSha256, XmlDigestAlgorithm.Sha256, XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments, minimumRsaKeySizeBits: 1024));
        ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
            Iso20022SignatureProfile.Create("bad-c14n", XmlSignatureAlgorithm.RsaSha256, XmlDigestAlgorithm.Sha256, XmlCanonicalizationAlgorithm.ExclusiveC14n10WithComments));

        // 6. Comment injection inside critical element on signed message fails
        string commented = signedAXml.Replace("<InstdAmt Ccy=\"EUR\">10.00</InstdAmt>", "<InstdAmt Ccy=\"EUR\">10<!--x-->.00</InstdAmt>", StringComparison.Ordinal);
        Iso20022ValidationException commentEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(Encoding.UTF8.GetBytes(commented), trust));
        commentEx.ErrorCode.ShouldBe(Iso20022ErrorCode.ForbiddenNodeInCriticalElement);

        // 7. Structural slot relocation XSW (signed <Document> wrapped in unexpected element; digest stays intact!)
        string relocated = $"{signedAXml[..docStartA]}<Wrapper>{signedAXml[docStartA..docEndA]}</Wrapper>{signedAXml[docEndA..]}";
        await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Verifier.VerifyEnvelopeAsync(Encoding.UTF8.GetBytes(relocated), trust));

        // 8. Invalid digest algorithm rejected in profile factory
        ShouldlyTestExtensions.ShouldThrowExact<Iso20022ValidationException>(() =>
            Iso20022SignatureProfile.Create("bad-digest", XmlSignatureAlgorithm.RsaSha256, (XmlDigestAlgorithm)999, XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments));
    }

    [Test]
    public async Task EnvelopeReader_fails_closed_on_non_seekable_stream_with_compiled_schema()
    {
        var resolver = new DictionaryXmlSchemaResolver()
            .Add("bah.xsd", SyntheticBahXsd, Iso20022Constants.Head001V03Namespace)
            .Add("pain.xsd", SyntheticPainXsd, "urn:iso:std:iso:20022:tech:xsd:pain.001.001.11");
        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(
            SyntheticEnvelopeXsd,
            new XmlSchemaCompilationOptions { Resolver = resolver });

        byte[] xml = BuildSyntheticEnvelope();
        var options = new Iso20022EnvelopeValidationOptions { CompiledSchema = compiled };

        using var s1 = new NonSeekableOneByteStream(xml);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Iso20022EnvelopeReader.ValidateEnvelope(s1, options));

        using var s2 = new NonSeekableOneByteStream(xml);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
            await Iso20022EnvelopeReader.ValidateEnvelopeAsync(s2, options));
    }

    [Test]
    public void EnvelopeReader_rejects_omitted_empty_and_duplicate_header_ids_and_empty_or_mixed_leaves()
    {
        string clean = Encoding.UTF8.GetString(BuildSyntheticEnvelope());

        // Omitted <MsgDefIdr>
        string omittedMsgDef = clean.Replace("<MsgDefIdr>pain.001.001.11</MsgDefIdr>", "", StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult rOmitted = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(omittedMsgDef));
        rOmitted.IsValid.ShouldBeFalse();
        rOmitted.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.EnvelopeSwapDetected).ShouldBeTrue();

        // Empty <MsgDefIdr/>
        string emptyMsgDef = clean.Replace("<MsgDefIdr>pain.001.001.11</MsgDefIdr>", "<MsgDefIdr/>", StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult rEmptyMsgDef = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(emptyMsgDef));
        rEmptyMsgDef.IsValid.ShouldBeFalse();
        rEmptyMsgDef.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.EnvelopeSwapDetected).ShouldBeTrue();

        // Duplicate <MsgDefIdr>
        string dupMsgDef = clean.Replace("<MsgDefIdr>pain.001.001.11</MsgDefIdr>", "<MsgDefIdr>pain.001.001.11</MsgDefIdr><MsgDefIdr>pain.001.001.11</MsgDefIdr>", StringComparison.Ordinal);
        Iso20022EnvelopeValidationResult rDupMsgDef = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(dupMsgDef));
        rDupMsgDef.IsValid.ShouldBeFalse();
        rDupMsgDef.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.DuplicateEnvelopeSection).ShouldBeTrue();

        // Duplicate <BizMsgIdr> and <CreDt>
        string dupBizMsg = clean.Replace("<BizMsgIdr>MSG-2025-0001</BizMsgIdr>", "<BizMsgIdr>MSG-2025-0001</BizMsgIdr><BizMsgIdr>MSG-2025-0002</BizMsgIdr>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(dupBizMsg)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.DuplicateEnvelopeSection).ShouldBeTrue();

        // Empty <InstdAmt Ccy="EUR"/>
        string emptyAmt = clean.Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<InstdAmt Ccy=\"EUR\"/>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(emptyAmt)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.DecimalFormatViolation).ShouldBeTrue();

        // Empty <Amt Ccy="USD"/>
        string emptyBareAmt = clean.Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<Amt Ccy=\"USD\"/>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(emptyBareAmt)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.DecimalFormatViolation).ShouldBeTrue();

        // Empty <CreDt/>
        string emptyCreDt = clean.Replace("<CreDt>2025-05-01T08:15:30Z</CreDt>", "<CreDt/>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(emptyCreDt)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.DateTimeFormatViolation).ShouldBeTrue();

        // Empty <Purp><Cd/></Purp>
        string emptyCd = clean.Replace("<Cd>SALA</Cd>", "<Cd/>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(emptyCd)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.UnknownExternalCode).ShouldBeTrue();

        // Mixed content inside amount element
        string mixedAmt = clean.Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<InstdAmt Ccy=\"EUR\">10.00<X/>99</InstdAmt>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(mixedAmt)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.MalformedEnvelope).ShouldBeTrue();

        // Container <Amt><InstdAmt Ccy="EUR">10.00</InstdAmt></Amt> remains valid
        string containerAmt = clean.Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<Amt><InstdAmt Ccy=\"EUR\">10.00</InstdAmt></Amt>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(containerAmt)).IsValid.ShouldBeTrue();

        // Container <EqvtAmt><Amt Ccy="EUR">10.00</Amt><CcyOfTrf>USD</CcyOfTrf></EqvtAmt> remains valid while empty <EqvtAmt/> fails closed
        string containerEqvtAmt = clean.Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<EqvtAmt><Amt Ccy=\"EUR\">10.00</Amt><CcyOfTrf>USD</CcyOfTrf></EqvtAmt>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(containerEqvtAmt)).IsValid.ShouldBeTrue();
        string emptyEqvtAmt = clean.Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<EqvtAmt/>", StringComparison.Ordinal);
        Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(emptyEqvtAmt)).Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.DecimalFormatViolation).ShouldBeTrue();
    }

    [Test]
    public void EnvelopeReader_halts_immediately_on_dtd_and_handles_split_bom_and_encoding_and_utf32()
    {
        byte[] clean = BuildSyntheticEnvelope();

        // DTD on stream terminates with exactly 1 DtdProhibited diagnostic
        string withDtd = "<!DOCTYPE BusinessMessage []>" + Encoding.UTF8.GetString(clean).Replace("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "", StringComparison.Ordinal);
        using var dtdStream = new MemoryStream(Encoding.UTF8.GetBytes(withDtd), writable: false);
        Iso20022EnvelopeValidationResult dtdResult = Iso20022EnvelopeReader.ValidateEnvelope(dtdStream);
        dtdResult.IsValid.ShouldBeFalse();
        dtdResult.Diagnostics.ShouldHaveSingleItem();
        dtdResult.Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.DtdProhibited);

        // Split UTF-8 BOM delivered 1 byte per Read call
        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. clean];
        using var splitBomStream = new NonSeekableOneByteStream(utf8Bom);
        Iso20022EnvelopeValidationResult splitBomRes = Iso20022EnvelopeReader.ValidateEnvelope(splitBomStream);
        splitBomRes.IsValid.ShouldBeFalse();
        splitBomRes.Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.BomNotAllowed);

        // Split non-UTF-8 encoding declaration delivered 1 byte per Read call
        string latin1 = Encoding.UTF8.GetString(clean).Replace("encoding=\"UTF-8\"", "encoding=\"ISO-8859-1\"", StringComparison.Ordinal);
        using var splitDeclStream = new NonSeekableOneByteStream(Encoding.UTF8.GetBytes(latin1));
        Iso20022EnvelopeValidationResult splitDeclRes = Iso20022EnvelopeReader.ValidateEnvelope(splitDeclStream);
        splitDeclRes.IsValid.ShouldBeFalse();
        splitDeclRes.Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.InvalidEncoding);

        // BOM-less UTF-32 LE and BE
        byte[] utf32Le = [0x3C, 0x00, 0x00, 0x00, 0x3F, 0x00, 0x00, 0x00];
        byte[] utf32Be = [0x00, 0x00, 0x00, 0x3C, 0x00, 0x00, 0x00, 0x3F];
        Iso20022EnvelopeReader.ValidateEnvelope(utf32Le).Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.InvalidEncoding);
        Iso20022EnvelopeReader.ValidateEnvelope(utf32Be).Diagnostics[0].ErrorCode.ShouldBe(Iso20022ErrorCode.InvalidEncoding);
    }

    [Test]
    public async Task SignEnvelopeAsync_validates_envelope_options_before_signing()
    {
        using RSA rsa = RSA.Create(2048);
        using X509Certificate2 cert = CreateSelfSignedRsaCert(rsa);
        var creds = XmlSigningCredentials.FromCertificate(cert);

        // Invalid JPY decimal scale in document
        string badAmount = Encoding.UTF8.GetString(BuildSyntheticEnvelope())
            .Replace("<InstdAmt Ccy=\"EUR\">125.50</InstdAmt>", "<InstdAmt Ccy=\"JPY\">10.5</InstdAmt>", StringComparison.Ordinal);
        Iso20022ValidationException ex1 = await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Signer.SignEnvelopeAsync(Encoding.UTF8.GetBytes(badAmount), creds));
        ex1.ErrorCode.ShouldBe(Iso20022ErrorCode.CurrencyScaleMismatch);

        // Invalid FIN-X character when FinX profile requested
        string badChar = Encoding.UTF8.GetString(BuildSyntheticEnvelope())
            .Replace("E2E-1", "E2E_1", StringComparison.Ordinal);
        Iso20022ValidationException ex2 = await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Signer.SignEnvelopeAsync(
                Encoding.UTF8.GetBytes(badChar),
                creds,
                new Iso20022SigningOptions
                {
                    EnvelopeOptions = new Iso20022EnvelopeValidationOptions { CharacterSet = Iso20022CharacterSet.FinX },
                }));
        ex2.ErrorCode.ShouldBe(Iso20022ErrorCode.CharacterSetViolation);

        // Naive timestamp rejected prior to signing
        string naiveCreDt = Encoding.UTF8.GetString(BuildSyntheticEnvelope())
            .Replace("2025-05-01T08:15:30Z", "2025-05-01T08:15:30", StringComparison.Ordinal);
        Iso20022ValidationException ex3 = await ShouldlyTestExtensions.ShouldThrowExactAsync<Iso20022ValidationException>(async () =>
            await Iso20022Signer.SignEnvelopeAsync(Encoding.UTF8.GetBytes(naiveCreDt), creds));
        ex3.ErrorCode.ShouldBe(Iso20022ErrorCode.TimezoneRequired);
    }
    [TestCase("xmlns:p=\"\"")]
    [TestCase("xmlns:xml=\"http://wrong.invalid\"")]
    [TestCase("xmlns:xmlns=\"http://www.w3.org/2000/xmlns/\"")]
    public void EnvelopeReader_rejects_invalid_namespace_declarations(string badDecl)
    {
        string xml = Encoding.UTF8.GetString(BuildSyntheticEnvelope())
            .Replace("<BusinessMessage>", $"<BusinessMessage xmlns:p=\"urn:p\" {badDecl}>", StringComparison.Ordinal);
        if (string.Equals(badDecl, "xmlns:p=\"\"", StringComparison.Ordinal))
        {
            xml = Encoding.UTF8.GetString(BuildSyntheticEnvelope())
                .Replace("<BusinessMessage>", "<BusinessMessage xmlns:p=\"urn:p\">", StringComparison.Ordinal)
                .Replace("<AppHdr ", "<AppHdr xmlns:p=\"\" ", StringComparison.Ordinal);
        }

        Iso20022EnvelopeValidationResult res = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(xml));
        res.IsValid.ShouldBeFalse();
        res.Diagnostics.Any(d => d.ErrorCode == Iso20022ErrorCode.MalformedEnvelope).ShouldBeTrue();
    }

    [Test]
    public void EnvelopeReader_resolves_prefixed_sections_and_builtin_xml_prefix()
    {
        const string prefixed =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
            "<BusinessMessage xmlns:h=\"urn:iso:std:iso:20022:tech:xsd:head.001.001.03\" xmlns:p=\"urn:iso:std:iso:20022:tech:xsd:pain.001.001.11\">" +
            "<h:AppHdr xml:lang=\"en\"><h:BizMsgIdr>BIZ-1</h:BizMsgIdr><h:MsgDefIdr>pain.001.001.11</h:MsgDefIdr><h:CreDt>2025-05-01T08:15:30Z</h:CreDt></h:AppHdr>" +
            "<p:Document><p:CstmrCdtTrfInitn><p:GrpHdr><p:MsgId>MSG-1</p:MsgId><p:CreDtTm>2025-05-01T08:15:30Z</p:CreDtTm></p:GrpHdr>" +
            "<p:PmtInf><p:CdtTrfTxInf><p:EndToEndId>E2E-1</p:EndToEndId><p:InstdAmt Ccy=\"EUR\">10.00</p:InstdAmt></p:CdtTrfTxInf></p:PmtInf>" +
            "</p:CstmrCdtTrfInitn></p:Document></BusinessMessage>";

        Iso20022EnvelopeValidationResult res = Iso20022EnvelopeReader.ValidateEnvelope(Encoding.UTF8.GetBytes(prefixed));
        res.IsValid.ShouldBeTrue(string.Join("; ", res.Diagnostics));
        res.TransactionCount.ShouldBe(1);
    }

    private sealed class NonSeekableOneByteStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length || count <= 0)
                return 0;
            buffer[offset] = data[_pos++];
            return 1;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos >= data.Length || buffer.Length <= 0)
                return ValueTask.FromResult(0);
            buffer.Span[0] = data[_pos++];
            return ValueTask.FromResult(1);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static X509Certificate2 CreateSelfSignedRsaCert(RSA rsa)
    {
        var req = new CertificateRequest("CN=stx-iso20022-rsa", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }

    private static X509Certificate2 CreateSelfSignedEcCert(ECDsa ecdsa)
    {
        var req = new CertificateRequest("CN=stx-iso20022-ec", ecdsa, HashAlgorithmName.SHA256);
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }
}
