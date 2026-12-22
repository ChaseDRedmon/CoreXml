using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.CodeLists;
using System.Text.Xml.Dom;
using System.Text.Xml.ReliableMessaging;
using System.Text.Xml.Wsdl;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static readonly WsRmSequenceManager s_wsRmManager = new();

    private static void VerifyS4_3EnterpriseB2B()
    {
        // 1. System.Text.Xml.CodeLists (genericode 1.0 + CVA 1.0 XPath 1.0 & 2.0)
        const string gcXml = """
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <Identification><ShortName>Currency</ShortName></Identification>
              <ColumnSet>
                <Column Id="code" Use="required"><ShortName>Code</ShortName></Column>
                <Key Id="pk"><ColumnRef Ref="code"/></Key>
              </ColumnSet>
              <SimpleCodeList>
                <Row><Value ColumnRef="code"><SimpleValue>EUR</SimpleValue></Value></Row>
                <Row><Value ColumnRef="code"><SimpleValue>USD</SimpleValue></Value></Row>
              </SimpleCodeList>
            </gc:CodeList>
            """;

        CodeListTable currencies = GenericodeReader.Read(Encoding.UTF8.GetBytes(gcXml));
        Require(currencies.ContainsCode("EUR"u8) && currencies.ContainsCode("USD".AsSpan()), "CodeLists span lookup failed");

        var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal) { ["cur.gc"] = currencies };
        const string cva1Xml = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" xmlns:cbc="urn:ubl:cbc">
              <ValueLists><ValueList xml:id="cur" uri="cur.gc"/></ValueLists>
              <Contexts><Context item="cbc:CurrencyCode" values="cur"/></Contexts>
            </cva:ContextValueAssociation>
            """;
        const string cva2Xml = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" xmlns:cbc="urn:ubl:cbc" queryBinding="xpath2">
              <ValueLists><ValueList xml:id="cur" uri="cur.gc"/></ValueLists>
              <Contexts><Context item="cbc:CurrencyCode[matches(., '^[A-Z]{3}$')]" values="cur"/></Contexts>
            </cva:ContextValueAssociation>
            """;

        CvaValidator v1 = new(CvaCompiler.Compile(cva1Xml, tables));
        CvaValidator v2 = new(CvaCompiler.Compile(cva2Xml, tables));
        using XmlDocument invoiceDoc = XmlDocument.Parse("<inv xmlns:cbc=\"urn:ubl:cbc\"><cbc:CurrencyCode>EUR</cbc:CurrencyCode></inv>");
        Require(v1.Validate(invoiceDoc).IsValid && v2.Validate(invoiceDoc).IsValid, "CodeLists CVA validation failed");

        // 2. System.Text.Xml.Wsdl (offline catalog-backed WSDL 1.1 + WSDL 2.0 + codegen)
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/types.xsd" uri="types.xsd"/>
            </catalog>
            """;
        const string typesXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:aot:wsdl" xmlns:t="urn:aot:wsdl" elementFormDefault="qualified">
              <xs:element name="Ping">
                <xs:complexType><xs:sequence><xs:element name="msg" type="xs:string"/></xs:sequence></xs:complexType>
              </xs:element>
            </xs:schema>
            """;
        const string wsdl11 = """
            <wsdl:definitions xmlns:wsdl="http://schemas.xmlsoap.org/wsdl/"
                              xmlns:soap="http://schemas.xmlsoap.org/wsdl/soap/"
                              xmlns:xs="http://www.w3.org/2001/XMLSchema"
                              xmlns:tns="urn:aot:wsdl"
                              name="PingSvc"
                              targetNamespace="urn:aot:wsdl">
              <wsdl:types>
                <xs:schema targetNamespace="urn:aot:wsdl:w">
                  <xs:import namespace="urn:aot:wsdl" schemaLocation="http://example.invalid/types.xsd"/>
                </xs:schema>
              </wsdl:types>
              <wsdl:message name="PingIn"><wsdl:part name="p" element="tns:Ping"/></wsdl:message>
              <wsdl:message name="PingOut"><wsdl:part name="p" element="tns:Ping"/></wsdl:message>
              <wsdl:portType name="PingPT">
                <wsdl:operation name="Echo"><wsdl:input message="tns:PingIn"/><wsdl:output message="tns:PingOut"/></wsdl:operation>
              </wsdl:portType>
              <wsdl:binding name="PingSoap" type="tns:PingPT">
                <soap:binding style="document" transport="http://schemas.xmlsoap.org/soap/http"/>
                <wsdl:operation name="Echo">
                  <soap:operation soapAction="urn:aot:wsdl/Echo"/>
                  <wsdl:input><soap:body use="literal"/></wsdl:input>
                  <wsdl:output><soap:body use="literal"/></wsdl:output>
                </wsdl:operation>
              </wsdl:binding>
            </wsdl:definitions>
            """;

        byte[] xsdBytes = Encoding.UTF8.GetBytes(typesXsd);
        var resolver = new CatalogRestrictedResolver(XmlCatalog.Parse(catalogXml), key => string.Equals(key, "types.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)xsdBytes : null);
        Wsdl11Document parsedWsdl = Wsdl11Document.Parse(wsdl11, new WsdlParseOptions { Resolver = resolver });
        WsdlGeneratedSource generated = WsdlCodeGenerator.Generate(parsedWsdl);
        Require(generated.SourceCode.Contains("XmlSerializerContext", StringComparison.Ordinal), "WSDL codegen missing XmlSerializerContext");

        // 3. System.Text.Xml.ReliableMessaging (WS-RM 1.1/1.2 codec + sequence manager)
        WsRmCreateSequenceResponse seqResp = s_wsRmManager.CreateSequence("urn:uuid:aot-rm-1");
        Require(s_wsRmManager.RecordInboundMessage(seqResp.Identifier, 2).Status == WsRmDeliveryStatus.Buffered, "WS-RM expected buffered");
        WsRmDeliveryResult delivered = s_wsRmManager.RecordInboundMessage(seqResp.Identifier, 1);
        Require(delivered.DeliveredMessages.Count == 2, "WS-RM expected 2 in-order deliveries");
        WsRmSequenceAcknowledgement ack = s_wsRmManager.BuildAcknowledgement(seqResp.Identifier);
        byte[] ackWire = WsRmHeaderCodec.SerializeSequenceAcknowledgement(ack);
        WsRmHeaderSet parsedAck = WsRmHeaderCodec.Parse(ackWire);
        Require(parsedAck.SequenceAcknowledgements is { Count: 1 } && parsedAck.SequenceAcknowledgements[0].AcknowledgementRanges.Count == 1, "WS-RM ack round-trip failed");

        Console.WriteLine("  OK System.Text.Xml.CodeLists + Wsdl + ReliableMessaging (S4.3)");
    }
}
