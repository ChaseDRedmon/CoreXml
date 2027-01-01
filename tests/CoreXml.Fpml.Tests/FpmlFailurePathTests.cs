using CoreXml.Dom;
using CoreXml.Schema;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Fpml.Tests;

[TestFixture]
public sealed class FpmlFailurePathTests
{
    private const string SampleFpml = """
        <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
          <header>
            <messageId messageIdScheme="http://example.com/msg">M1</messageId>
            <sentBy>BANKA</sentBy>
            <creationTimestamp>2025-12-31T12:00:00Z</creationTimestamp>
          </header>
          <trade>
            <tradeHeader>
              <partyTradeIdentifier>
                <partyReference href="#p1"/>
                <tradeId tradeIdScheme="http://example.com/tid">T1</tradeId>
              </partyTradeIdentifier>
              <tradeDate>2025-12-31</tradeDate>
            </tradeHeader>
          </trade>
          <party id="p1"><partyId partyIdScheme="http://example.com/pid">PARTY1</partyId></party>
        </dataDocument>
        """;

    [Test]
    public void RulePack_MalformedOrDivZeroRule_ThrowsScrubbedFpmlException()
    {
        using XmlDocument doc = XmlDocument.Parse(SampleFpml);

        var badCompilePack = new FpmlRulePack(
            "bad-compile",
            FpmlVersion.V513,
            FpmlNamespaces.Confirmation,
            [new FpmlRule("R1", "bad syntax", "/*", "1 + * INVALID_SECRET_TOKEN")]);

        FpmlException compileEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            badCompilePack.Validate(doc));
        compileEx.FailureKind.ShouldBe(FpmlFailureKind.ValidationFailed);
        compileEx.Code.ShouldBe("CXML_FPML_RULE_EVAL");
        compileEx.InnerException.ShouldBeNull();
        compileEx.Message.ShouldNotContain("INVALID_SECRET_TOKEN");

        var divZeroPack = new FpmlRulePack(
            "div-zero",
            FpmlVersion.V513,
            FpmlNamespaces.Confirmation,
            [new FpmlRule("R2", "div zero", "/*", "(1 div 0) eq 0")]);

        FpmlException evalEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            divZeroPack.Validate(doc));
        evalEx.FailureKind.ShouldBe(FpmlFailureKind.ValidationFailed);
        evalEx.Code.ShouldBe("CXML_FPML_RULE_EVAL");
        evalEx.InnerException.ShouldBeNull();
    }

    [Test]
    public void EnvelopeReader_StringPreQuotaAndBoundedXsdPass_FailClosedAndScrubWireValues()
    {
        var tinyLimits = new FpmlLimits { MaxDocumentBytes = 32 };
        string big = new('x', 100);
        FpmlException sizeEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            FpmlEnvelopeReader.Parse(big, tinyLimits));
        sizeEx.FailureKind.ShouldBe(FpmlFailureKind.LimitExceeded);
        sizeEx.Code.ShouldBe("CXML_FPML_DOC_TOO_LARGE");
        sizeEx.InnerException.ShouldBeNull();

        // XSD validation with strict MaxDepth must enforce FpmlLimits.MaxDepth and scrub diagnostics
        var schemaSet = new XmlSchemaSet();
        schemaSet.Add(
            FpmlNamespaces.Confirmation,
            """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       targetNamespace="http://www.fpml.org/FpML-5/confirmation"
                       elementFormDefault="qualified">
              <xs:element name="dataDocument">
                <xs:complexType>
                  <xs:sequence>
                    <xs:element name="requiredOnly" type="xs:string"/>
                  </xs:sequence>
                  <xs:attribute name="fpmlVersion" type="xs:string"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """u8);
        XmlCompiledSchema compiled = schemaSet.Compile();

        FpmlException xsdEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            FpmlEnvelopeReader.Parse(SampleFpml, new FpmlLimits { MaxDepth = 4 }, compiled));
        xsdEx.FailureKind.ShouldBe(FpmlFailureKind.ValidationFailed);
        xsdEx.Code.ShouldBe("CXML_FPML_XSD_INVALID");
        xsdEx.InnerException.ShouldBeNull();
        xsdEx.Message.ShouldNotContain("requiredOnly");

        // Wire value scrubbing on invalid namespace and invalid decimal
        string badNsXml = """<dataDocument xmlns="urn:secret:counterparty:999" fpmlVersion="5-13"/>""";
        FpmlException nsEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            FpmlEnvelopeReader.Parse(badNsXml));
        nsEx.FailureKind.ShouldBe(FpmlFailureKind.InvalidEnvelope);
        nsEx.Message.ShouldNotContain("urn:secret:counterparty:999");

        string badDecimalXml = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
              <trade>
                <fxSingleLeg>
                  <notional><currency>USD</currency><amount>SECRET_NOTIONAL_ABC</amount></notional>
                </fxSingleLeg>
              </trade>
            </dataDocument>
            """;
        FpmlException decEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            FpmlEnvelopeReader.Parse(badDecimalXml));
        decEx.FailureKind.ShouldBe(FpmlFailureKind.InvalidDecimal);
        decEx.Message.ShouldNotContain("SECRET_NOTIONAL_ABC");
    }

    [Test]
    public void ReferenceResolver_ExternalHrefAndUnresolvedHref_ScrubWireValuesAndInnerException()
    {
        using XmlDocument doc = XmlDocument.Parse("""
            <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
              <party id="p1"/>
              <partyReference href="https://secret.internal.host/token123"/>
            </dataDocument>
            """);

        FpmlException extEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            FpmlReferenceGraph.Build(doc));
        extEx.FailureKind.ShouldBe(FpmlFailureKind.ExternalReferenceProhibited);
        extEx.Message.ShouldNotContain("secret.internal.host");
        extEx.Message.ShouldNotContain("token123");
        extEx.InnerException.ShouldBeNull();

        using XmlDocument dupDoc = XmlDocument.Parse("""
            <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
              <party id="SECRET_DUP_ID_888"/>
              <party id="SECRET_DUP_ID_888"/>
            </dataDocument>
            """);
        FpmlException dupEx = ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() =>
            FpmlReferenceGraph.Build(dupDoc));
        dupEx.FailureKind.ShouldBe(FpmlFailureKind.DuplicateId);
        dupEx.Message.ShouldNotContain("SECRET_DUP_ID_888");
        dupEx.InnerException.ShouldBeNull();
    }
}
