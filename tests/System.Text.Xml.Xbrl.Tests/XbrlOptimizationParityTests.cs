using System.Collections.Generic;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Xbrl;
using Xunit;

namespace SystemTextXml.Xbrl.Tests;

public sealed class XbrlOptimizationParityTests
{
    private const string Ns = "urn:stx:opt";

    [Fact]
    public void XdtDimensionValidator_caches_rules_contexts_and_hypercubes_accurately()
    {
        var rev = new XmlExpandedName("Revenue", Ns);
        var excluded = new XmlExpandedName("Excluded", Ns);
        var dimSeg = new XmlExpandedName("GeoAxis", Ns);
        var dimScen = new XmlExpandedName("ScenAxis", Ns);
        var memUs = new XmlExpandedName("US", Ns);
        var memDef = new XmlExpandedName("DefaultScen", Ns);
        var hcOpenSeg = new XdtHypercube(new XmlExpandedName("OpenSegHc", Ns), Closed: false, [dimSeg]);
        var hcClosedEmpty = new XdtHypercube(new XmlExpandedName("ClosedEmptyHc", Ns), Closed: true, []);
        var hcNotAll = new XdtHypercube(new XmlExpandedName("NotAllHc", Ns), Closed: false, [dimScen]);

        var schema = new XdtSchema(
            new Dictionary<XmlExpandedName, XdtDimensionDefinition>
            {
                [dimSeg] = new(dimSeg, IsTyped: false, AllowedMembers: new HashSet<XmlExpandedName> { memUs }),
                [dimScen] = new(dimScen, IsTyped: false, AllowedMembers: new HashSet<XmlExpandedName> { memDef }),
            },
            new Dictionary<XmlExpandedName, XdtHypercube>
            {
                [hcOpenSeg.Name] = hcOpenSeg,
                [hcClosedEmpty.Name] = hcClosedEmpty,
                [hcNotAll.Name] = hcNotAll,
            },
            [
                new XdtPrimaryItemRule(rev, IsAll: true, "segment", hcOpenSeg),
                new XdtPrimaryItemRule(rev, IsAll: false, "scenario", hcNotAll),
                new XdtPrimaryItemRule(excluded, IsAll: true, "segment", hcClosedEmpty),
            ]);

        var period = new XbrlPeriod(XbrlPeriodKind.Instant, Instant: "2026-12-31");
        var ctxOk = new XbrlContext("c_ok", new XbrlEntity("urn:id", "1", [new XbrlDimensionMember(dimSeg, false, memUs)]), period, []);
        var ctxWrongContainer = new XbrlContext("c_wrong", new XbrlEntity("urn:id", "1", []), period, [new XbrlDimensionMember(dimSeg, false, memUs)]);
        var ctxEmpty = new XbrlContext("c_empty", new XbrlEntity("urn:id", "1", []), period, []);
        var ctxExcluded = new XbrlContext("c_excl", new XbrlEntity("urn:id", "1", [new XbrlDimensionMember(dimSeg, false, memUs)]), period, [new XbrlDimensionMember(dimScen, false, memDef)]);

        var facts = new List<XbrlFact>(40);
        for (int i = 0; i < 10; i++)
        {
            facts.Add(new XbrlFact($"f_ok_{i}", rev, XbrlFactKind.Numeric, "c_ok", "u1", "0", null, "100", 100m, false, null, false, []));
            facts.Add(new XbrlFact($"f_bad_{i}", rev, XbrlFactKind.Numeric, "c_wrong", "u1", "0", null, "100", 100m, false, null, false, []));
            facts.Add(new XbrlFact($"f_notall_{i}", rev, XbrlFactKind.Numeric, "c_excl", "u1", "0", null, "100", 100m, false, null, false, []));
            facts.Add(new XbrlFact($"f_empty_{i}", excluded, XbrlFactKind.Numeric, "c_empty", "u1", "0", null, "1", 1m, false, null, false, []));
        }

        var instance = new XbrlInstance(
            [],
            [],
            new Dictionary<string, XbrlContext>(StringComparer.Ordinal)
            {
                [ctxOk.Id] = ctxOk,
                [ctxWrongContainer.Id] = ctxWrongContainer,
                [ctxEmpty.Id] = ctxEmpty,
                [ctxExcluded.Id] = ctxExcluded,
            },
            new Dictionary<string, XbrlUnit>(StringComparer.Ordinal)
            {
                ["u1"] = new("u1", [new XmlExpandedName("USD", XbrlNamespaces.Iso4217)], []),
            },
            facts,
            new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal));

        XdtValidationResult result = XdtDimensionValidator.Validate(instance, schema);
        Assert.False(result.IsValid);
        Assert.Equal(20, result.Findings.Count);
        Assert.Equal(10, CountByCode(result.Findings, "STX_XDT_ALL_HYPERCUBE"));
        Assert.Equal(10, CountByCode(result.Findings, "STX_XDT_NOT_ALL_HYPERCUBE"));
    }

    [Theory]
    [InlineData("ixt:numdotdecimal", " 1,234\u00A0567.89 ", "1234567.89")]
    [InlineData("ixt:numdotdecimal", "1234.56", "1234.56")]
    [InlineData("ixt:numcommadecimal", " 1.234\u00A0567,89 ", "1234567.89")]
    [InlineData("ixt:numdash", "-", "0")]
    [InlineData("ixt:fixed-zero", "anything", "0")]
    [InlineData("ixt:numdotcomma", "1.234,56", "1234.56")]
    [InlineData("ixt:numcommadot", "1,234.56", "1234.56")]
    [InlineData("ixt:numspacedot", "1 234\u00A0567.89", "1234567.89")]
    [InlineData("ixt:numspacecomma", "1 234\u00A0567,89", "1234567.89")]
    public void InlineXbrlExtractor_numeric_format_span_transform_handles_all_formats(string format, string raw, string expected)
    {
        string xhtml = $"""
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
                  xmlns:ixt="http://www.xbrl.org/inlineXBRL/transformation/2020-02-12"
                  xmlns:xbrli="http://www.xbrl.org/2003/instance"
                  xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                  xmlns:eg="{Ns}">
              <head><title>t</title></head>
              <body>
                <ix:header>
                  <ix:resources>
                    <xbrli:context id="c1">
                      <xbrli:entity><xbrli:identifier scheme="urn:id">1</xbrli:identifier></xbrli:entity>
                      <xbrli:period><xbrli:instant>2026-12-31</xbrli:instant></xbrli:period>
                    </xbrli:context>
                    <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
                  </ix:resources>
                </ix:header>
                <ix:nonFraction name="eg:Amt" contextRef="c1" unitRef="u1" decimals="2" format="{format}">{raw}</ix:nonFraction>
              </body>
            </html>
            """;

        XbrlInstance inst = InlineXbrlExtractor.Extract(xhtml);
        Assert.Single(inst.Facts);
        Assert.Equal(expected, inst.Facts[0].RawValue);
    }

    [Fact]
    public void InlineXbrlExtractor_numeric_format_handles_pooled_length_gt_128_and_errors()
    {
        string longRaw = string.Join(',', new string[40].Select(static _ => "123")) + ".45"; // > 150 chars
        string xhtml = $"""
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
                  xmlns:ixt="http://www.xbrl.org/inlineXBRL/transformation/2020-02-12"
                  xmlns:xbrli="http://www.xbrl.org/2003/instance"
                  xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                  xmlns:eg="{Ns}">
              <head><title>t</title></head>
              <body>
                <ix:header>
                  <ix:resources>
                    <xbrli:context id="c1">
                      <xbrli:entity><xbrli:identifier scheme="urn:id">1</xbrli:identifier></xbrli:entity>
                      <xbrli:period><xbrli:instant>2026-12-31</xbrli:instant></xbrli:period>
                    </xbrli:context>
                    <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
                  </ix:resources>
                </ix:header>
                <ix:nonFraction name="eg:Amt" contextRef="c1" unitRef="u1" decimals="2" format="ixt:numdotdecimal">{longRaw}</ix:nonFraction>
              </body>
            </html>
            """;

        XbrlInstance inst = InlineXbrlExtractor.Extract(xhtml);
        Assert.Equal(new string('1', 0) + longRaw.Replace(",", string.Empty, StringComparison.Ordinal), inst.Facts[0].RawValue);

        string badFormat = xhtml.Replace("ixt:numdotdecimal", "ixt:doesnotexist", StringComparison.Ordinal);
        XbrlException ex = Assert.Throws<XbrlException>(() => InlineXbrlExtractor.Extract(badFormat));
        Assert.Equal("STX_IXBRL_UNKNOWN_FORMAT", ex.Code);
    }

    [Fact]
    public void OimConverter_round_trips_single_multi_and_divide_units_and_rejects_bad_qnames()
    {
        var usd = new XmlExpandedName("USD", XbrlNamespaces.Iso4217);
        var shares = new XmlExpandedName("shares", XbrlNamespaces.Xbrli);
        var custom = new XmlExpandedName("custom", "urn:stx:synth");
        var rev = new XmlExpandedName("Revenue", Ns);

        var inst = new XbrlInstance(
            [],
            [],
            new Dictionary<string, XbrlContext>(StringComparer.Ordinal)
            {
                ["c1"] = new("c1", new XbrlEntity("urn:id", "1", []), new XbrlPeriod(XbrlPeriodKind.Instant, Instant: "2026-12-31"), []),
            },
            new Dictionary<string, XbrlUnit>(StringComparer.Ordinal)
            {
                ["u_single"] = new("u_single", [usd], []),
                ["u_multi"] = new("u_multi", [usd, custom], []),
                ["u_div"] = new("u_div", [usd, custom], [shares]),
            },
            [
                new XbrlFact("f1", rev, XbrlFactKind.Numeric, "c1", "u_single", "0", null, "10", 10m, false, null, false, []),
                new XbrlFact("f2", rev, XbrlFactKind.Numeric, "c1", "u_multi", "0", null, "20", 20m, false, null, false, []),
                new XbrlFact("f3", rev, XbrlFactKind.Numeric, "c1", "u_div", "0", null, "30", 30m, false, null, false, []),
            ],
            new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["eg"] = Ns,
                ["iso4217"] = XbrlNamespaces.Iso4217,
                ["xbrli"] = XbrlNamespaces.Xbrli,
            });

        string json = OimConverter.ToJsonString(inst);
        Assert.Contains("iso4217:USD", json, StringComparison.Ordinal);
        XbrlInstance roundTripped = OimConverter.FromJson(json);
        Assert.Equal(3, roundTripped.Units.Count);
        Assert.Equal([usd], roundTripped.Units["u_single"].NumeratorMeasures);
        Assert.Equal([usd, custom], roundTripped.Units["u_multi"].NumeratorMeasures);
        Assert.Equal([usd, custom], roundTripped.Units["u_div"].NumeratorMeasures);
        Assert.Equal([shares], roundTripped.Units["u_div"].DenominatorMeasures);

        string badJson = json.Replace("iso4217:USD", "missing:USD", StringComparison.Ordinal);
        XbrlException ex = Assert.Throws<XbrlException>(() => OimConverter.FromJson(badJson));
        Assert.Equal("STX_XBRL_UNBOUND_PREFIX", ex.Code);
    }

    private static int CountByCode(IReadOnlyList<XdtValidationFinding> findings, string code)
    {
        int count = 0;
        for (int i = 0; i < findings.Count; i++)
        {
            if (string.Equals(findings[i].Code, code, StringComparison.Ordinal))
                count++;
        }
        return count;
    }
}
