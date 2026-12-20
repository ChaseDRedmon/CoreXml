using System.Text;
using System.Text.Xml;
using System.Text.Xml.Xbrl;
using System.Text.Xml.XPath;
using Xunit;

namespace SystemTextXml.Xbrl.Tests;

public sealed class XbrlInstanceOimAndFormulaTests
{
    private const string EgNs = "urn:stx:eg";
    private const string Iso4217 = XbrlNamespaces.Iso4217;

    private const string RichInstanceXml = """
        <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                    xmlns:link="http://www.xbrl.org/2003/linkbase"
                    xmlns:xlink="http://www.w3.org/1999/xlink"
                    xmlns:xbrldi="http://xbrl.org/2006/xbrldi"
                    xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                    xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                    xmlns:eg="urn:stx:eg">
          <link:schemaRef xlink:type="simple" xlink:href="http://example.invalid/tax/2025/entry.xsd"/>
          <link:unknownHeaderMeta>ignored safely</link:unknownHeaderMeta>
          <xbrli:context id="c1">
            <eg:extMeta>skipped</eg:extMeta>
            <xbrli:entity>
              <eg:entityExt>skipped</eg:entityExt>
              <xbrli:identifier scheme="http://standards.iso.org/iso/17442">5493001KJTIIGC8Y1R12</xbrli:identifier>
              <xbrli:segment>
                <xbrldi:explicitMember dimension="eg:GeoAxis">eg:EMEA</xbrldi:explicitMember>
              </xbrli:segment>
            </xbrli:entity>
            <xbrli:period>
              <xbrli:startDate>2025-01-01</xbrli:startDate>
              <xbrli:endDate>2025-12-31</xbrli:endDate>
            </xbrli:period>
            <xbrli:scenario>
              <xbrldi:typedMember dimension="eg:LotAxis"><eg:lot>LOT-42</eg:lot></xbrldi:typedMember>
            </xbrli:scenario>
          </xbrli:context>
          <xbrli:unit id="u_usd">
            <xbrli:measure>iso4217:USD</xbrli:measure>
          </xbrli:unit>
          <xbrli:unit id="u_eps">
            <xbrli:divide>
              <xbrli:unitNumerator><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unitNumerator>
              <xbrli:unitDenominator><xbrli:measure>xbrli:shares</xbrli:measure></xbrli:unitDenominator>
            </xbrli:divide>
          </xbrli:unit>
          <eg:Revenue id="f_exact" contextRef="c1" unitRef="u_usd" decimals="8">12345678901234567890.12345678</eg:Revenue>
          <eg:HighPrec id="f_35" contextRef="c1" unitRef="u_usd" decimals="6">99999999999999999999999999999.123456</eg:HighPrec>
          <eg:Eps id="f_eps" contextRef="c1" unitRef="u_eps" decimals="4">1.2345</eg:Eps>
          <eg:NilFact id="f_nil" contextRef="c1" unitRef="u_usd" xsi:nil="true"/>
          <eg:Note id="f_note" contextRef="c1" xml:lang="en">Alpha, "Beta"
        Gamma</eg:Note>
          <link:footnoteLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
            <link:loc xlink:type="locator" xlink:href="#f_exact" xlink:label="loc_rev"/>
            <link:footnote xlink:type="resource" xlink:label="fn_keep" id="fn1" xml:lang="en" xlink:role="http://www.xbrl.org/2003/role/footnote">Audited total.</link:footnote>
            <link:footnote xlink:type="resource" xlink:label="fn_drop" id="fn2" xml:lang="en">Suppressed note.</link:footnote>
            <link:footnoteArc xlink:type="arc" xlink:from="loc_rev" xlink:to="fn_keep" priority="1"/>
            <link:footnoteArc xlink:type="arc" xlink:from="loc_rev" xlink:to="fn_drop" priority="1"/>
            <link:footnoteArc xlink:type="arc" xlink:from="loc_rev" xlink:to="fn_drop" priority="5" use="prohibited"/>
          </link:footnoteLink>
        </xbrli:xbrl>
        """;

    [Fact]
    public void InstanceReader_PreservesExactDecimals_DivideUnits_Dimensions_And_ProhibitedFootnotes()
    {
        XbrlInstance inst = XbrlInstanceReader.Parse(RichInstanceXml);
        Assert.Single(inst.Contexts);
        Assert.Equal(2, inst.Units.Count);
        Assert.Equal(5, inst.Facts.Count);

        XbrlFact exact = inst.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal));
        Assert.Equal("12345678901234567890.12345678", exact.RawValue);
        Assert.Equal(12345678901234567890.12345678m, exact.DecimalValue);
        Assert.Equal(["fn1"], exact.FootnoteRefs);

        XbrlFact big = inst.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal));
        Assert.Equal("99999999999999999999999999999.123456", big.RawValue);
        Assert.Null(big.DecimalValue);

        XbrlUnit epsUnit = inst.Units["u_eps"];
        Assert.True(epsUnit.IsDivide);
        Assert.Equal(new XmlExpandedName("USD", Iso4217), epsUnit.NumeratorMeasures[0]);

        byte[] xmlRoundTrip = XbrlInstanceWriter.ToUtf8Bytes(inst);
        XbrlInstance reRead = XbrlInstanceReader.Parse(xmlRoundTrip);
        Assert.Equal("12345678901234567890.12345678", reRead.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).RawValue);
        Assert.Equal("99999999999999999999999999999.123456", reRead.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal)).RawValue);
        Assert.True(reRead.Facts.Single(f => string.Equals(f.Id, "f_nil", StringComparison.Ordinal)).IsNil);
    }

    [Fact]
    public void InstanceReader_DtdPayload_Rejected()
    {
        const string dtdXml = """
            <!DOCTYPE xbrl [ <!ENTITY e "boom"> ]>
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"/>
            """;

        XbrlException ex = Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(dtdXml));
        Assert.Equal(XbrlFailureKind.DtdProhibited, ex.FailureKind);
    }

    [Fact]
    public void InstanceReader_InvalidFactsAndDuplicates_Rejected()
    {
        const string bothDecAndPrec = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>eg:USD</xbrli:measure></xbrli:unit>
              <eg:Amt contextRef="c1" unitRef="u1" decimals="2" precision="4">1.00</eg:Amt>
            </xbrli:xbrl>
            """;
        Assert.Equal(XbrlFailureKind.InvalidInstance, Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(bothDecAndPrec)).FailureKind);

        const string dupCtx = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">2</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
            </xbrli:xbrl>
            """;
        Assert.Equal(XbrlFailureKind.DuplicateDefinition, Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(dupCtx)).FailureKind);
    }

    [Fact]
    public void OimConverter_JsonAndCsv_LosslessRoundTrip()
    {
        XbrlInstance original = XbrlInstanceReader.Parse(RichInstanceXml);

        string json = OimConverter.ToJsonString(original);
        Assert.Contains("12345678901234567890.12345678", json, StringComparison.Ordinal);
        Assert.Contains("99999999999999999999999999999.123456", json, StringComparison.Ordinal);

        XbrlInstance fromJson = OimConverter.FromJson(json);
        Assert.Equal(original.Facts.Count, fromJson.Facts.Count);
        Assert.Equal(12345678901234567890.12345678m, fromJson.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).DecimalValue);
        Assert.Equal("99999999999999999999999999999.123456", fromJson.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal)).RawValue);
        Assert.Equal(["fn1"], fromJson.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).FootnoteRefs);
        Assert.Equal("Audited total.", fromJson.Footnotes["fn1"].Text);
        Assert.True(fromJson.Facts.Single(f => string.Equals(f.Id, "f_nil", StringComparison.Ordinal)).IsNil);

        XbrlCsvPackage csvPkg = OimConverter.ToCsv(original);
        XbrlInstance fromCsv = OimConverter.FromCsv(csvPkg);
        Assert.Equal(original.Facts.Count, fromCsv.Facts.Count);
        Assert.Equal("12345678901234567890.12345678", fromCsv.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).RawValue);
        Assert.Equal("99999999999999999999999999999.123456", fromCsv.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal)).RawValue);
        Assert.Contains("\"Beta\"", fromCsv.Facts.Single(f => string.Equals(f.Id, "f_note", StringComparison.Ordinal)).RawValue, StringComparison.Ordinal);
        Assert.Equal(["fn1"], fromCsv.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).FootnoteRefs);

        // Bad CSV quote rejected.
        var badCsv = new XbrlCsvPackage(
            csvPkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes("a,b\n\"unterminated") });
        Assert.Equal(XbrlFailureKind.OimError, Assert.Throws<XbrlException>(() => OimConverter.FromCsv(badCsv)).FailureKind);
    }

    [Fact]
    public void XdtDimensionValidator_ValidatesExplicitTypedAllAndNotAllHypercubes()
    {
        var geoDim = new XmlExpandedName("GeoAxis", EgNs);
        var lotDim = new XmlExpandedName("LotAxis", EgNs);
        var emea = new XmlExpandedName("EMEA", EgNs);
        var apac = new XmlExpandedName("APAC", EgNs);
        var revConcept = new XmlExpandedName("Revenue", EgNs);
        var hcSeg = new XdtHypercube(new XmlExpandedName("GeoTable", EgNs), Closed: true, [geoDim]);
        var hcScen = new XdtHypercube(new XmlExpandedName("LotTable", EgNs), Closed: true, [lotDim]);

        var schema = new XdtSchema(
            new Dictionary<XmlExpandedName, XdtDimensionDefinition>
            {
                [geoDim] = new(geoDim, IsTyped: false, new HashSet<XmlExpandedName> { emea, apac }),
                [lotDim] = new(lotDim, IsTyped: true, TypedDomainElement: new XmlExpandedName("lot", EgNs)),
            },
            new Dictionary<XmlExpandedName, XdtHypercube> { [hcSeg.Name] = hcSeg, [hcScen.Name] = hcScen },
            [
                new XdtPrimaryItemRule(revConcept, IsAll: true, "segment", hcSeg),
                new XdtPrimaryItemRule(revConcept, IsAll: true, "scenario", hcScen),
            ]);

        XbrlInstance validInst = XbrlInstanceReader.Parse(RichInstanceXml);
        Assert.True(XdtDimensionValidator.Validate(validInst, schema).IsValid);

        // Wrong contextElement (LotAxis lives in scenario, rule demands segment) must fail.
        var wrongContainerSchema = new XdtSchema(
            schema.Dimensions,
            new Dictionary<XmlExpandedName, XdtHypercube> { [hcScen.Name] = hcScen },
            [new XdtPrimaryItemRule(revConcept, IsAll: true, "segment", hcScen)]);
        Assert.False(XdtDimensionValidator.Validate(validInst, wrongContainerSchema).IsValid);

        // Disallowed explicit member fails.
        string badMemXml = RichInstanceXml.Replace("eg:EMEA", "eg:UNKNOWN", StringComparison.Ordinal);
        XdtValidationResult badMem = XdtDimensionValidator.Validate(XbrlInstanceReader.Parse(badMemXml), schema);
        Assert.False(badMem.IsValid);
        Assert.Contains(badMem.Findings, f => string.Equals(f.Code, "STX_XDT_INVALID_MEMBER", StringComparison.Ordinal));

        // notAll exclusion fails.
        var notAllSchema = new XdtSchema(
            schema.Dimensions,
            schema.Hypercubes,
            [new XdtPrimaryItemRule(revConcept, IsAll: false, "segment", hcSeg)]);
        XdtValidationResult notAllRes = XdtDimensionValidator.Validate(validInst, notAllSchema);
        Assert.False(notAllRes.IsValid);
        Assert.Contains(notAllRes.Findings, f => string.Equals(f.Code, "STX_XDT_NOT_ALL_HYPERCUBE", StringComparison.Ordinal));
    }

    [Fact]
    public void FormulaAndTableLinkbase_EvaluateExactDecimalXPath2()
    {
        const string balXml = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                        xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="urn:lei">DEMO</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              <eg:Assets id="f1" contextRef="c1" unitRef="u1" decimals="2">0.3</eg:Assets>
              <eg:Liabilities id="f2" contextRef="c1" unitRef="u1" decimals="2">0.1</eg:Liabilities>
              <eg:Equity id="f3" contextRef="c1" unitRef="u1" decimals="2">0.2</eg:Equity>
            </xbrli:xbrl>
            """;

        XbrlInstance inst = XbrlInstanceReader.Parse(balXml);
        var assets = new XmlExpandedName("Assets", EgNs);
        var liab = new XmlExpandedName("Liabilities", EgNs);
        var eq = new XmlExpandedName("Equity", EgNs);

        var assertions = new List<XbrlFormulaAssertion>
        {
            new(
                "va-balance",
                XbrlAssertionKind.Value,
                "$a eq ($l + $e)",
                "Assets must equal Liabilities + Equity.",
                new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal) { ["a"] = assets, ["l"] = liab, ["e"] = eq }),
            new(
                "ea-exists",
                XbrlAssertionKind.Existence,
                "$count eq 3",
                "Expected 3 balance facts.",
                new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal) { ["a"] = assets, ["l"] = liab, ["e"] = eq }),
            new(
                "ca-total",
                XbrlAssertionKind.Consistency,
                "$l + $e",
                "Calculated Assets must match reported Assets.",
                new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal) { ["l"] = liab, ["e"] = eq },
                ConsistencyTargetConcept: assets),
        };

        IReadOnlyList<XbrlFormulaResult> results = XbrlFormulaEvaluator.Evaluate(inst, assertions);
        Assert.All(results, r => Assert.True(r.Passed));

        XbrlTableResult table = XbrlTableRenderer.Render(
            "t-bs",
            inst,
            [new XbrlTableRuleNode("r1", "Assets", Concept: assets)],
            [new XbrlTableRuleNode("c1", "2025-12-31", PeriodFilter: "2025-12-31", ValueXPath2Expression: "$value * 100")]);
        Assert.Single(table.Cells);
        Assert.Equal(30m, table.Cells[0].DecimalValue);

        // Runtime XPath 2.0 error wraps cleanly in XbrlException(FormulaError).
        Assert.Equal(XbrlFailureKind.FormulaError, Assert.Throws<XbrlException>(() =>
            XbrlFormulaEvaluator.Evaluate(inst, [new XbrlFormulaAssertion("va-bad", XbrlAssertionKind.Value, "$a div 0 eq 1", "Div0", new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal) { ["a"] = assets })])).FailureKind);
    }

    [Fact]
    public void Regression_SubMaxOver28Digits_OimScenarioAndCollisions_CsvQuote_And_DuplicatePeriod()
    {
        // 1. >28-digit values below decimal.MaxValue must NOT silently round.
        const string precXml = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier>
                  <xbrli:segment><xbrldi:explicitMember xmlns:xbrldi="http://xbrl.org/2006/xbrldi" dimension="eg:SegDim">eg:M1</xbrldi:explicitMember></xbrli:segment>
                </xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
                <xbrli:scenario><xbrldi:explicitMember xmlns:xbrldi="http://xbrl.org/2006/xbrldi" dimension="eg:ScenDim">eg:M2</xbrldi:explicitMember></xbrli:scenario>
              </xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>eg:USD</xbrli:measure></xbrli:unit>
              <eg:A contextRef="c1" unitRef="u1" decimals="29">1.00000000000000000000000000009</eg:A>
              <eg:B id="f2" contextRef="c1" unitRef="u1" decimals="6">1234567890123456789012345678.123456</eg:B>
            </xbrli:xbrl>
            """;
        XbrlInstance inst = XbrlInstanceReader.Parse(precXml);
        Assert.Null(inst.Facts[0].DecimalValue);
        Assert.Equal("1.00000000000000000000000000009", inst.Facts[0].RawValue);
        Assert.Null(inst.Facts[1].DecimalValue);
        Assert.Equal("1234567890123456789012345678.123456", inst.Facts[1].RawValue);

        // 2. Explicit scenario dimension stays in scenario on OIM JSON round-trip, and fallback key avoids colliding with id="f2".
        string json = OimConverter.ToJsonString(inst);
        XbrlInstance fromJson = OimConverter.FromJson(json);
        XbrlContext ctx = fromJson.Contexts.Values.First();
        Assert.Single(ctx.Entity.SegmentDimensions);
        Assert.Single(ctx.ScenarioDimensions);
        Assert.Equal("ScenDim", ctx.ScenarioDimensions[0].Dimension.Name);

        // 3. Wrong JSON value types & trailing CSV quote characters fail with OimError.
        string badTypeJson = """{"documentInfo":{"documentType":"https://xbrl.org/2021/xbrl-json"},"facts":{"f1":{"value":"1","decimals":[],"dimensions":{"concept":"eg:A"}}}}""";
        Assert.Equal(XbrlFailureKind.OimError, Assert.Throws<XbrlException>(() => OimConverter.FromJson(badTypeJson)).FailureKind);

        XbrlCsvPackage okCsv = OimConverter.ToCsv(inst);
        var trailingQuoteCsv = new XbrlCsvPackage(
            okCsv.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes("a,b\n\"foo\"bar,baz\n") });
        Assert.Equal(XbrlFailureKind.OimError, Assert.Throws<XbrlException>(() => OimConverter.FromCsv(trailingQuoteCsv)).FailureKind);

        var badEnumCsv = new XbrlCsvPackage(
            okCsv.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes("id,concept,kind,es,ei,pk,ps,pe,u,d,p,l,n,e,v,dims,fn\n1,eg:A,Bogus,s,1,Instant,2025-01-01,,,,,,,false,false,1,,\n") });
        Assert.Equal(XbrlFailureKind.OimError, Assert.Throws<XbrlException>(() => OimConverter.FromCsv(badEnumCsv)).FailureKind);

        // 4. Duplicate entity/period/mixed forever+instant/bad decimals rejected.
        const string mixedPeriod = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
            </xbrli:xbrl>
            """;
        Assert.Equal(XbrlFailureKind.InvalidInstance, Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(mixedPeriod)).FailureKind);

        const string dupEntity = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:entity><xbrli:identifier scheme="s">2</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/></xbrli:period></xbrli:context>
            </xbrli:xbrl>
            """;
        Assert.Equal(XbrlFailureKind.DuplicateDefinition, Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(dupEntity)).FailureKind);

        const string badDecimals = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/></xbrli:period></xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>eg:USD</xbrli:measure></xbrli:unit>
              <eg:A contextRef="c1" unitRef="u1" decimals="abc">1</eg:A>
            </xbrli:xbrl>
            """;
        Assert.Equal(XbrlFailureKind.InvalidFormat, Assert.Throws<XbrlException>(() => XbrlInstanceReader.Parse(badDecimals)).FailureKind);
    }
}
