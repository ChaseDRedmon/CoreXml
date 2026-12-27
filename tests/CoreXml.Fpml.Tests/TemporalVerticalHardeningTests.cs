using CoreXml.Dom;
using CoreXml.Fpml;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Fpml.Tests;

public sealed class TemporalVerticalHardeningTests
{
    private static string BuildFpml(string creationTimestamp, string tradeDate, string effectiveDate, string terminationDate) =>
        $"""
        <dataDocument xmlns="{FpmlNamespaces.Confirmation}" fpmlVersion="5-13">
          <header>
            <messageId>MSG-1</messageId>
            <sentBy>BANKA</sentBy>
            <creationTimestamp>{creationTimestamp}</creationTimestamp>
          </header>
          <trade>
            <tradeHeader>
              <partyTradeIdentifier><tradeId>T-1</tradeId></partyTradeIdentifier>
              <tradeDate>{tradeDate}</tradeDate>
            </tradeHeader>
            <swap>
              <swapStream>
                <payerPartyReference href="#p1"/>
                <receiverPartyReference href="#p2"/>
                <calculationPeriodDates>
                  <effectiveDate><unadjustedDate>{effectiveDate}</unadjustedDate></effectiveDate>
                  <terminationDate><unadjustedDate>{terminationDate}</unadjustedDate></terminationDate>
                </calculationPeriodDates>
              </swapStream>
            </swap>
          </trade>
          <party id="p1"><partyId>PARTY1</partyId></party>
          <party id="p2"><partyId>PARTY2</partyId></party>
        </dataDocument>
        """;

    [Test]
    public void RulePack_AcceptsValidCalendarDatesAndTimestamps()
    {
        using XmlDocument doc = XmlDocument.Parse(BuildFpml("2026-02-28T12:00:00Z", "2024-02-29", "2026-01-01", "2026-01-01"));
        FpmlRuleValidationResult result = FpmlRulePack.CreateCore513Pack().Validate(doc);
        result.IsValid.ShouldBeTrue(string.Join("; ", result.Violations));
    }

    [Test]
    public void RulePack_RejectsImpossibleCalendarDatesAndReversedRanges()
    {
        using XmlDocument doc = XmlDocument.Parse(BuildFpml("2025-02-29T12:00:00Z", "2025-02-30", "2026-05-01", "2026-04-30"));
        FpmlRuleValidationResult result = FpmlRulePack.CreateCore513Pack().Validate(doc);
        result.IsValid.ShouldBeFalse();
        result.Violations.Any(v => string.Equals(v.RuleId, "FPML-HDR-2", StringComparison.Ordinal)).ShouldBeTrue();
        result.Violations.Any(v => string.Equals(v.RuleId, "FPML-TRD-1", StringComparison.Ordinal)).ShouldBeTrue();
        result.Violations.Any(v => string.Equals(v.RuleId, "FPML-DT-1", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void RulePack_RejectsInvalidDatesInCalculationPeriodDates()
    {
        using XmlDocument doc = XmlDocument.Parse(BuildFpml("2026-01-01T12:00:00Z", "2026-01-01", "2025-02-29", "2026-04-30"));
        FpmlRuleValidationResult result = FpmlRulePack.CreateCore513Pack().Validate(doc);
        result.IsValid.ShouldBeFalse();
        result.Violations.Any(v => string.Equals(v.RuleId, "FPML-DT-1", StringComparison.Ordinal)).ShouldBeTrue();
    }
}
