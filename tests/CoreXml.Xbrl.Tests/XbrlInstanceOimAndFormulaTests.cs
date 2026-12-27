using System.Text;
using CoreXml;
using CoreXml.Xbrl;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Xbrl.Tests;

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

    [Test]
    public void InstanceReader_PreservesExactDecimals_DivideUnits_Dimensions_And_ProhibitedFootnotes()
    {
        XbrlInstance inst = XbrlInstanceReader.Parse(RichInstanceXml);
        inst.Contexts.ShouldHaveSingleItem();
        inst.Units.Count.ShouldBe(2);
        inst.Facts.Count.ShouldBe(5);

        XbrlFact exact = inst.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal));
        exact.RawValue.ShouldBe("12345678901234567890.12345678");
        exact.DecimalValue.ShouldBe(12345678901234567890.12345678m);
        exact.FootnoteRefs.ShouldBe(["fn1"]);

        XbrlFact big = inst.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal));
        big.RawValue.ShouldBe("99999999999999999999999999999.123456");
        big.DecimalValue.ShouldBeNull();

        XbrlUnit epsUnit = inst.Units["u_eps"];
        epsUnit.IsDivide.ShouldBeTrue();
        epsUnit.NumeratorMeasures[0].ShouldBe(new XmlExpandedName("USD", Iso4217));

        byte[] xmlRoundTrip = XbrlInstanceWriter.ToUtf8Bytes(inst);
        XbrlInstance reRead = XbrlInstanceReader.Parse(xmlRoundTrip);
        reRead.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).RawValue.ShouldBe("12345678901234567890.12345678");
        reRead.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal)).RawValue.ShouldBe("99999999999999999999999999999.123456");
        reRead.Facts.Single(f => string.Equals(f.Id, "f_nil", StringComparison.Ordinal)).IsNil.ShouldBeTrue();
    }

    [Test]
    public void InstanceReader_DtdPayload_Rejected()
    {
        const string dtdXml = """
            <!DOCTYPE xbrl [ <!ENTITY e "boom"> ]>
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"/>
            """;

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse(dtdXml));
        ex.FailureKind.ShouldBe(XbrlFailureKind.DtdProhibited);
    }

    [Test]
    public void InstanceReader_InvalidFactsAndDuplicates_Rejected()
    {
        const string bothDecAndPrec = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>eg:USD</xbrli:measure></xbrli:unit>
              <eg:Amt contextRef="c1" unitRef="u1" decimals="2" precision="4">1.00</eg:Amt>
            </xbrli:xbrl>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse(bothDecAndPrec)).FailureKind.ShouldBe(XbrlFailureKind.InvalidInstance);

        const string dupCtx = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">2</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
            </xbrli:xbrl>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse(dupCtx)).FailureKind.ShouldBe(XbrlFailureKind.DuplicateDefinition);
    }

    [Test]
    public void OimConverter_JsonAndCsv_LosslessRoundTrip()
    {
        XbrlInstance original = XbrlInstanceReader.Parse(RichInstanceXml);

        string json = OimConverter.ToJsonString(original);
        json.ShouldContain("12345678901234567890.12345678",Shouldly.Case.Sensitive);
        json.ShouldContain("99999999999999999999999999999.123456",Shouldly.Case.Sensitive);

        XbrlInstance fromJson = OimConverter.FromJson(json);
        fromJson.Facts.Count.ShouldBe(original.Facts.Count);
        fromJson.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).DecimalValue.ShouldBe(12345678901234567890.12345678m);
        fromJson.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal)).RawValue.ShouldBe("99999999999999999999999999999.123456");
        fromJson.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).FootnoteRefs.ShouldBe(["fn1"]);
        fromJson.Footnotes["fn1"].Text.ShouldBe("Audited total.");
        fromJson.Facts.Single(f => string.Equals(f.Id, "f_nil", StringComparison.Ordinal)).IsNil.ShouldBeTrue();

        XbrlCsvPackage csvPkg = OimConverter.ToCsv(original);
        XbrlInstance fromCsv = OimConverter.FromCsv(csvPkg);
        fromCsv.Facts.Count.ShouldBe(original.Facts.Count);
        fromCsv.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).RawValue.ShouldBe("12345678901234567890.12345678");
        fromCsv.Facts.Single(f => string.Equals(f.Id, "f_35", StringComparison.Ordinal)).RawValue.ShouldBe("99999999999999999999999999999.123456");
        fromCsv.Facts.Single(f => string.Equals(f.Id, "f_note", StringComparison.Ordinal)).RawValue.ShouldContain("\"Beta\"",Shouldly.Case.Sensitive);
        fromCsv.Facts.Single(f => string.Equals(f.Id, "f_exact", StringComparison.Ordinal)).FootnoteRefs.ShouldBe(["fn1"]);

        // Bad CSV quote rejected.
        var badCsv = new XbrlCsvPackage(
            csvPkg.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes("a,b\n\"unterminated") });
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(badCsv)).FailureKind.ShouldBe(XbrlFailureKind.OimError);
    }

    [Test]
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
        XdtDimensionValidator.Validate(validInst, schema).IsValid.ShouldBeTrue();

        // Wrong contextElement (LotAxis lives in scenario, rule demands segment) must fail.
        var wrongContainerSchema = new XdtSchema(
            schema.Dimensions,
            new Dictionary<XmlExpandedName, XdtHypercube> { [hcScen.Name] = hcScen },
            [new XdtPrimaryItemRule(revConcept, IsAll: true, "segment", hcScen)]);
        XdtDimensionValidator.Validate(validInst, wrongContainerSchema).IsValid.ShouldBeFalse();

        // Disallowed explicit member fails.
        string badMemXml = RichInstanceXml.Replace("eg:EMEA", "eg:UNKNOWN", StringComparison.Ordinal);
        XdtValidationResult badMem = XdtDimensionValidator.Validate(XbrlInstanceReader.Parse(badMemXml), schema);
        badMem.IsValid.ShouldBeFalse();
        badMem.Findings.Any(f => string.Equals(f.Code, "CXML_XDT_INVALID_MEMBER", StringComparison.Ordinal)).ShouldBeTrue();

        // notAll exclusion fails.
        var notAllSchema = new XdtSchema(
            schema.Dimensions,
            schema.Hypercubes,
            [new XdtPrimaryItemRule(revConcept, IsAll: false, "segment", hcSeg)]);
        XdtValidationResult notAllRes = XdtDimensionValidator.Validate(validInst, notAllSchema);
        notAllRes.IsValid.ShouldBeFalse();
        notAllRes.Findings.Any(f => string.Equals(f.Code, "CXML_XDT_NOT_ALL_HYPERCUBE", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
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
        results.ShouldAllMatch(r => r.Passed.ShouldBeTrue());

        XbrlTableResult table = XbrlTableRenderer.Render(
            "t-bs",
            inst,
            [new XbrlTableRuleNode("r1", "Assets", Concept: assets)],
            [new XbrlTableRuleNode("c1", "2025-12-31", PeriodFilter: "2025-12-31", ValueXPath2Expression: "$value * 100")]);
        table.Cells.ShouldHaveSingleItem();
        table.Cells[0].DecimalValue.ShouldBe(30m);

        // Runtime XPath 2.0 error wraps cleanly in XbrlException(FormulaError).
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlFormulaEvaluator.Evaluate(inst, [new XbrlFormulaAssertion("va-bad", XbrlAssertionKind.Value, "$a div 0 eq 1", "Div0", new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal) { ["a"] = assets })])).FailureKind.ShouldBe(XbrlFailureKind.FormulaError);
    }

    [Test]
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
        inst.Facts[0].DecimalValue.ShouldBeNull();
        inst.Facts[0].RawValue.ShouldBe("1.00000000000000000000000000009");
        inst.Facts[1].DecimalValue.ShouldBeNull();
        inst.Facts[1].RawValue.ShouldBe("1234567890123456789012345678.123456");

        // 2. Explicit scenario dimension stays in scenario on OIM JSON round-trip, and fallback key avoids colliding with id="f2".
        string json = OimConverter.ToJsonString(inst);
        XbrlInstance fromJson = OimConverter.FromJson(json);
        XbrlContext ctx = fromJson.Contexts.Values.First();
        ctx.Entity.SegmentDimensions.ShouldHaveSingleItem();
        ctx.ScenarioDimensions.ShouldHaveSingleItem();
        ctx.ScenarioDimensions[0].Dimension.Name.ShouldBe("ScenDim");

        // 3. Wrong JSON value types & trailing CSV quote characters fail with OimError.
        string badTypeJson = """{"documentInfo":{"documentType":"https://xbrl.org/2021/xbrl-json"},"facts":{"f1":{"value":"1","decimals":[],"dimensions":{"concept":"eg:A"}}}}""";
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromJson(badTypeJson)).FailureKind.ShouldBe(XbrlFailureKind.OimError);

        XbrlCsvPackage okCsv = OimConverter.ToCsv(inst);
        var trailingQuoteCsv = new XbrlCsvPackage(
            okCsv.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes("a,b\n\"foo\"bar,baz\n") });
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(trailingQuoteCsv)).FailureKind.ShouldBe(XbrlFailureKind.OimError);

        var badEnumCsv = new XbrlCsvPackage(
            okCsv.MetadataJson,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["facts.csv"] = Encoding.UTF8.GetBytes("id,concept,kind,es,ei,pk,ps,pe,u,d,p,l,n,e,v,dims,fn\n1,eg:A,Bogus,s,1,Instant,2025-01-01,,,,,,,false,false,1,,\n") });
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.FromCsv(badEnumCsv)).FailureKind.ShouldBe(XbrlFailureKind.OimError);

        // 4. Duplicate entity/period/mixed forever+instant/bad decimals rejected.
        const string mixedPeriod = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/><xbrli:instant>2025-01-01</xbrli:instant></xbrli:period></xbrli:context>
            </xbrli:xbrl>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse(mixedPeriod)).FailureKind.ShouldBe(XbrlFailureKind.InvalidInstance);

        const string dupEntity = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:entity><xbrli:identifier scheme="s">2</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/></xbrli:period></xbrli:context>
            </xbrli:xbrl>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse(dupEntity)).FailureKind.ShouldBe(XbrlFailureKind.DuplicateDefinition);

        const string badDecimals = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance" xmlns:eg="urn:stx:eg">
              <xbrli:context id="c1"><xbrli:entity><xbrli:identifier scheme="s">1</xbrli:identifier></xbrli:entity><xbrli:period><xbrli:forever/></xbrli:period></xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>eg:USD</xbrli:measure></xbrli:unit>
              <eg:A contextRef="c1" unitRef="u1" decimals="abc">1</eg:A>
            </xbrli:xbrl>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlInstanceReader.Parse(badDecimals)).FailureKind.ShouldBe(XbrlFailureKind.InvalidFormat);
    }
}
