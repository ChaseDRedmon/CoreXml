using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Fpml;
using CoreXml.Schema;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Fpml.Tests;

public sealed class FpmlCompanionTests
{
    private const string ValidSwap514 = """
        <requestConfirmation xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-14">
          <extensionMetaBeforeHeader>skip-me</extensionMetaBeforeHeader>
          <header>
            <messageId messageIdScheme="urn:stx:msg">MSG-001</messageId>
            <sentBy>BANKA</sentBy>
            <sendTo>BANKB</sendTo>
            <creationTimestamp>2025-06-01T12:00:00Z</creationTimestamp>
          </header>
          <unknownMiddle>ignored</unknownMiddle>
          <trade id="trd1">
            <tradeHeader>
              <partyTradeIdentifier>
                <partyReference href="#party1"/>
                <tradeId tradeIdScheme="urn:stx:tid">TRD-123</tradeId>
              </partyTradeIdentifier>
              <tradeDate>2025-06-01</tradeDate>
            </tradeHeader>
            <swap>
              <swapStream id="leg1">
                <payerPartyReference href="#party1"/>
                <receiverPartyReference href="#party2"/>
                <calculationPeriodDates id="cpd1">
                  <effectiveDate><unadjustedDate>2025-06-03</unadjustedDate></effectiveDate>
                  <terminationDate><unadjustedDate>2030-06-03</unadjustedDate></terminationDate>
                </calculationPeriodDates>
                <calculationPeriodAmount>
                  <calculation>
                    <notionalSchedule>
                      <notionalStepSchedule>
                        <initialValue>100000000000000000.12345678</initialValue>
                        <currency>USD</currency>
                      </notionalStepSchedule>
                    </notionalSchedule>
                    <fixedRateSchedule>
                      <initialValue>0.0425123456789</initialValue>
                    </fixedRateSchedule>
                  </calculation>
                </calculationPeriodAmount>
              </swapStream>
              <swapStream id="leg2">
                <payerPartyReference href="#party2"/>
                <receiverPartyReference href="#party1"/>
                <calculationPeriodDates id="cpd2">
                  <effectiveDate><unadjustedDate>2025-06-03</unadjustedDate></effectiveDate>
                  <terminationDate><unadjustedDate>2030-06-03</unadjustedDate></terminationDate>
                </calculationPeriodDates>
                <calculationPeriodAmount>
                  <calculation>
                    <notionalSchedule>
                      <notionalStepSchedule>
                        <initialValue>100000000000000000.12345678</initialValue>
                        <currency>USD</currency>
                      </notionalStepSchedule>
                    </notionalSchedule>
                    <floatingRateCalculation>
                      <floatingRateIndex>USD-SOFR</floatingRateIndex>
                    </floatingRateCalculation>
                  </calculation>
                </calculationPeriodAmount>
              </swapStream>
            </swap>
          </trade>
          <party id="party1">
            <partyId partyIdScheme="http://www.fpml.org/coding-scheme/external/iso17442">5493001KJTIIGC8Y1R12</partyId>
            <partyName>Alpha Bank</partyName>
          </party>
          <party id="party2">
            <partyId partyIdScheme="http://www.fpml.org/coding-scheme/external/iso17442">213800WAVVOPS85N2205</partyId>
            <partyName>Beta Bank</partyName>
          </party>
        </requestConfirmation>
        """;

    [Test]
    public void EnvelopeReader_Parses514_WithExactDecimals_And_SkipsUnknownElements()
    {
        FpmlMessage msg = FpmlEnvelopeReader.Parse(ValidSwap514);
        msg.MessageType.ShouldBe("requestConfirmation");
        msg.Version.ShouldBe(FpmlVersion.V514);
        (msg.Header?.MessageId).ShouldBe("MSG-001");
        msg.Parties.Count.ShouldBe(2);
        msg.Trades.ShouldHaveSingleItem();

        FpmlTrade trade = msg.Trades[0];
        trade.ProductType.ShouldBe("swap");
        trade.SwapStreams.Count.ShouldBe(2);
        (trade.Notional?.RawAmount).ShouldBe("100000000000000000.12345678");
        (trade.Notional?.Amount).ShouldBe(100000000000000000.12345678m);
        trade.SwapStreams[0].FixedRate.ShouldBe(0.0425123456789m);
        trade.SwapStreams[1].FloatingRateIndex.ShouldBe("USD-SOFR");
    }

    [Test]
    public void EnvelopeReader_DtdAndDuplicatePolicyElements_Rejected()
    {
        const string dtd = """
            <!DOCTYPE requestConfirmation [ <!ENTITY x "boom"> ]>
            <requestConfirmation xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13"/>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlEnvelopeReader.Parse(dtd)).FailureKind.ShouldBe(FpmlFailureKind.DtdProhibited);

        const string dupHeader = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/recordkeeping" fpmlVersion="5-13">
              <header><messageId>M1</messageId><sentBy>A</sentBy><creationTimestamp>2025-01-01T00:00:00Z</creationTimestamp></header>
              <header><messageId>M2</messageId><sentBy>B</sentBy><creationTimestamp>2025-01-01T00:00:00Z</creationTimestamp></header>
            </dataDocument>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlEnvelopeReader.Parse(dupHeader)).FailureKind.ShouldBe(FpmlFailureKind.DuplicateId);

        const string dupId = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/recordkeeping" fpmlVersion="5-13">
              <party id="p1"><partyId>A</partyId></party>
              <party id="p1"><partyId>B</partyId></party>
            </dataDocument>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlEnvelopeReader.Parse(dupId)).FailureKind.ShouldBe(FpmlFailureKind.DuplicateId);
    }

    [Test]
    public void ReferenceGraph_ValidSharedRefs_And_SecurityGuards()
    {
        using (XmlDocument okDoc = XmlDocument.Parse(ValidSwap514))
        {
            FpmlReferenceGraph graph = FpmlReferenceGraph.Build(okDoc);
            graph.IdCount.ShouldBe(7);
            graph.Resolve("#party1").LocalName.ShouldBe("party");
            graph.Resolve("#party2").LocalName.ShouldBe("party");
        }

        // External SSRF href rejected.
        const string extHref = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
              <party id="p1"><partyId>A</partyId></party>
              <ref href="https://169.254.169.254/latest/meta-data/"/>
            </dataDocument>
            """;
        using (XmlDocument doc = XmlDocument.Parse(extHref))
        {
            ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlReferenceGraph.Build(doc)).FailureKind.ShouldBe(FpmlFailureKind.ExternalReferenceProhibited);
        }

        // Cycle rejected.
        const string cycle = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
              <node id="a"><ref href="#b"/></node>
              <node id="b"><ref href="#a"/></node>
            </dataDocument>
            """;
        using (XmlDocument doc = XmlDocument.Parse(cycle))
        {
            ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlReferenceGraph.Build(doc)).FailureKind.ShouldBe(FpmlFailureKind.ReferenceCycle);
        }

        // Depth cap rejected.
        const string deepChain = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/confirmation" fpmlVersion="5-13">
              <node id="n0"><ref href="#n1"/></node>
              <node id="n1"><ref href="#n2"/></node>
              <node id="n2"><ref href="#n3"/></node>
              <node id="n3"/>
            </dataDocument>
            """;
        using (XmlDocument doc = XmlDocument.Parse(deepChain))
        {
            var limits = new FpmlLimits { MaxReferenceDepth = 2 };
            ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlReferenceGraph.Build(doc, limits)).FailureKind.ShouldBe(FpmlFailureKind.ReferenceDepthExceeded);
        }

        // Diamond DAG expansion limit rejected.
        var sb = new StringBuilder();
        sb.Append("<dataDocument xmlns=\"http://www.fpml.org/FpML-5/confirmation\" fpmlVersion=\"5-13\">");
        for (int i = 0; i < 10; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<node id=\"d{i}\"><ref href=\"#d{i + 1}\"/><ref href=\"#d{i + 1}\"/></node>");
        sb.Append("<node id=\"d10\"/></dataDocument>");
        using (XmlDocument doc = XmlDocument.Parse(sb.ToString()))
        {
            var limits = new FpmlLimits { MaxReferenceDepth = 20, MaxExpandedReferences = 100 };
            ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlReferenceGraph.Build(doc, limits)).FailureKind.ShouldBe(FpmlFailureKind.DiamondDagLimitExceeded);
        }
    }

    [Test]
    public void RulePacks_513And514_ValidateExpectedRulesAndDtd()
    {
        FpmlRulePack pack514 = FpmlRulePack.CreateCore514Pack();
        FpmlRuleValidationResult ok514 = pack514.Validate(Encoding.UTF8.GetBytes(ValidSwap514));
        ok514.IsValid.ShouldBeTrue();
        ok514.Violations.ShouldBeEmpty();

        string swap513 = ValidSwap514.Replace("fpmlVersion=\"5-14\"", "fpmlVersion=\"5-13\"", StringComparison.Ordinal);
        FpmlRulePack pack513 = FpmlRulePack.CreateCore513Pack();
        pack513.Validate(Encoding.UTF8.GetBytes(swap513)).IsValid.ShouldBeTrue();

        // Trigger multiple violations: wrong version, negative notional, bad currency, bad LEI, same payer/receiver, inverted dates.
        string bad514 = ValidSwap514
            .Replace("fpmlVersion=\"5-14\"", "fpmlVersion=\"5-13\"", StringComparison.Ordinal)
            .Replace("100000000000000000.12345678", "-500.00", StringComparison.Ordinal)
            .Replace("<currency>USD</currency>", "<currency>usd1</currency>", StringComparison.Ordinal)
            .Replace("5493001KJTIIGC8Y1R12", "NOT-AN-LEI", StringComparison.Ordinal)
            .Replace("<receiverPartyReference href=\"#party2\"/>", "<receiverPartyReference href=\"#party1\"/>", StringComparison.Ordinal)
            .Replace("<terminationDate><unadjustedDate>2030-06-03</unadjustedDate></terminationDate>", "<terminationDate><unadjustedDate>2020-01-01</unadjustedDate></terminationDate>", StringComparison.Ordinal);

        FpmlRuleValidationResult badRes = pack514.Validate(Encoding.UTF8.GetBytes(bad514));
        badRes.IsValid.ShouldBeFalse();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-VER-1", StringComparison.Ordinal)).ShouldBeTrue();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-NOT-1", StringComparison.Ordinal)).ShouldBeTrue();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-CCY-1", StringComparison.Ordinal)).ShouldBeTrue();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-514-LEI-1", StringComparison.Ordinal)).ShouldBeTrue();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-STR-1", StringComparison.Ordinal)).ShouldBeTrue();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-DT-1", StringComparison.Ordinal)).ShouldBeTrue();

        // DTD refused via RulePack.Validate.
        byte[] dtdBytes = "<!DOCTYPE requestConfirmation><requestConfirmation xmlns=\"http://www.fpml.org/FpML-5/confirmation\"/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => pack514.Validate(dtdBytes)).FailureKind.ShouldBe(FpmlFailureKind.DtdProhibited);
    }

    [Test]
    public void EnvelopeReader_OfflineCompiledSchema_ValidatesWithoutNetwork()
    {
        const string xsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       targetNamespace="http://www.fpml.org/FpML-5/recordkeeping"
                       elementFormDefault="qualified">
              <xs:element name="dataDocument">
                <xs:complexType>
                  <xs:attribute name="fpmlVersion" type="xs:string" use="required"/>
                </xs:complexType>
              </xs:element>
            </xs:schema>
            """;
        XmlCompiledSchema compiled = XmlCompiledSchema.Compile(xsd);
        FpmlMessage ok = FpmlEnvelopeReader.Parse(
            "<dataDocument xmlns=\"http://www.fpml.org/FpML-5/recordkeeping\" fpmlVersion=\"5-14\"/>",
            compiledSchema: compiled);
        ok.Version.ShouldBe(FpmlVersion.V514);
    }

    [Test]
    public void Regression_SubMaxDecimal_NonNumericNotional_LargeSharedPartyPortfolio_And_DupHeaderFields()
    {
        // 1. >28-digit notional below decimal.MaxValue keeps RawAmount with null Amount (no silent rounding).
        string highPrec = ValidSwap514.Replace("100000000000000000.12345678", "1.00000000000000000000000000009", StringComparison.Ordinal);
        FpmlMessage hpMsg = FpmlEnvelopeReader.Parse(highPrec);
        (hpMsg.Trades[0].Notional?.Amount).ShouldBeNull();
        (hpMsg.Trades[0].Notional?.RawAmount).ShouldBe("1.00000000000000000000000000009");

        // 2. Non-numeric notional triggers FPML-NOT-1 violation instead of throwing XPath cast exception.
        string badNotional = ValidSwap514.Replace("100000000000000000.12345678", "NOT-A-NUMBER", StringComparison.Ordinal);
        FpmlRuleValidationResult badRes = FpmlRulePack.CreateCore514Pack().Validate(Encoding.UTF8.GetBytes(badNotional));
        badRes.IsValid.ShouldBeFalse();
        badRes.Violations.Any(v => string.Equals(v.RuleId, "FPML-NOT-1", StringComparison.Ordinal)).ShouldBeTrue();

        // 3. Large non-diamond shared-party portfolio (6,000 trades, 12,000 leaf refs > default MaxExpandedReferences=10,000) succeeds.
        var sb = new StringBuilder(6_000 * 120);
        sb.Append("""<dataDocument xmlns="http://www.fpml.org/FpML-5/recordkeeping" fpmlVersion="5-14">""");
        sb.Append("""<party id="p1"><partyId>A</partyId></party><party id="p2"><partyId>B</partyId></party>""");
        for (int i = 0; i < 6_000; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<trade id=\"t{i}\"><payer href=\"#p1\"/><receiver href=\"#p2\"/></trade>");
        sb.Append("</dataDocument>");
        using (XmlDocument portfolio = XmlDocument.Parse(sb.ToString()))
        {
            FpmlReferenceGraph graph = FpmlReferenceGraph.Build(portfolio);
            graph.IdCount.ShouldBe(6_002);
            graph.Summary.ReferenceCount.ShouldBe(12_000);
        }

        // 4. Duplicate correlationId rejected, malformed XML wrapped in FpmlException.
        const string dupCorr = """
            <dataDocument xmlns="http://www.fpml.org/FpML-5/recordkeeping" fpmlVersion="5-14">
              <header><messageId>M1</messageId><sentBy>A</sentBy><creationTimestamp>2025-01-01T00:00:00Z</creationTimestamp><correlationId>C1</correlationId><correlationId>C2</correlationId></header>
            </dataDocument>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlEnvelopeReader.Parse(dupCorr)).FailureKind.ShouldBe(FpmlFailureKind.DuplicateId);
        ShouldlyTestExtensions.ShouldThrowExact<FpmlException>(() => FpmlRulePack.CreateCore514Pack().Validate("<broken"u8)).FailureKind.ShouldBe(FpmlFailureKind.InvalidEnvelope);
    }
}
