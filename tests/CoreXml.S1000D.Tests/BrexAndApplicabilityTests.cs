using System.Text;
using CoreXml.Dom;
using CoreXml.S1000D;
using CoreXml.Schematron;
using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.S1000D.Tests;

public sealed class BrexAndApplicabilityTests
{
    private const string BaseBrexDmc = "DMC-AEROX-A-00-00-00-00A-022A-D";
    private const string ChildBrexDmc = "DMC-AEROX-A-29-00-00-00A-022A-D";

    private static byte[] MakeBrexXml(string selfDmc, string? parentDmc, string rulesXml, string? queryBinding = null)
    {
        DmcCode self = DmcParser.Parse(selfDmc);
        string parentBlock = parentDmc is null ? string.Empty : MakeBrexRefXml(DmcParser.Parse(parentDmc));
        string qbAttr = queryBinding is null ? string.Empty : $" queryBinding=\"{queryBinding}\"";
        string xml = $"""
            <dmodule{qbAttr}>
              <identAndStatusSection>
                <dmAddress>
                  <dmIdent>{MakeDmCodeXml(self)}</dmIdent>
                </dmAddress>
                <dmStatus>{parentBlock}</dmStatus>
              </identAndStatusSection>
              <content>
                <brex>
                  <contextRules>
                    <structureObjectRuleGroup>
                      {rulesXml}
                    </structureObjectRuleGroup>
                  </contextRules>
                </brex>
              </content>
            </dmodule>
            """;
        return Encoding.UTF8.GetBytes(xml);
    }

    private static string MakeBrexRefXml(DmcCode dmc, string? xlinkHref = null)
    {
        string hrefAttr = xlinkHref is null ? string.Empty : $" xmlns:xlink=\"http://www.w3.org/1999/xlink\" xlink:href=\"{xlinkHref}\"";
        return $"<brexDmRef><dmRef{hrefAttr}><dmRefIdent>{MakeDmCodeXml(dmc)}</dmRefIdent></dmRef></brexDmRef>";
    }

    private static string MakeDmCodeXml(DmcCode d) =>
        $"<dmCode modelIdentCode=\"{d.ModelIdentCode}\" systemDiffCode=\"{d.SystemDiffCode}\" systemCode=\"{d.SystemCode}\" " +
        $"subSystemCode=\"{d.SubSystemCode}\" subSubSystemCode=\"{d.SubSubSystemCode}\" assyCode=\"{d.AssyCode}\" " +
        $"disassyCode=\"{d.DisassyCode}\" disassyCodeVariant=\"{d.DisassyCodeVariant}\" infoCode=\"{d.InfoCode}\" " +
        $"infoCodeVariant=\"{d.InfoCodeVariant}\" itemLocationCode=\"{d.ItemLocationCode}\"/>";

    private static byte[] MakeDataModule(string brexDmc, string contentXml, string? extraStatusXml = null)
    {
        DmcCode b = DmcParser.Parse(brexDmc);
        return Encoding.UTF8.GetBytes($"""
            <dmodule>
              <identAndStatusSection>
                <dmStatus>
                  {MakeBrexRefXml(b)}
                  {extraStatusXml}
                </dmStatus>
              </identAndStatusSection>
              <content>{contentXml}</content>
            </dmodule>
            """);
    }

    [Test]
    public void BrexValidator_evaluates_layered_xpath1_and_xpath2_chains()
    {
        byte[] baseBrex = MakeBrexXml(
            BaseBrexDmc,
            parentDmc: null,
            """
            <structureObjectRule>
              <objectPath allowedObjectFlag="0">//classifiedSecret</objectPath>
              <objectUse>Disallow secret marker</objectUse>
            </structureObjectRule>
            <structureObjectRule>
              <objectPath allowedObjectFlag="2" queryBinding="xpath1">//description</objectPath>
              <objectUse>Require description via XPath 1.0</objectUse>
            </structureObjectRule>
            """,
            queryBinding: "xpath1");

        byte[] childBrex = MakeBrexXml(
            ChildBrexDmc,
            BaseBrexDmc,
            """
            <structureObjectRule>
              <objectPath allowedObjectFlag="1" queryBinding="xpath2">//step[@weight castable as xs:decimal and xs:decimal(@weight) gt 0]/@weight</objectPath>
              <objectValue valueAllowed="1~100" valueForm="range"/>
            </structureObjectRule>
            <structureObjectRule>
              <objectPath allowedObjectFlag="1">//part/@code</objectPath>
              <objectValue valueAllowed="^PN-[0-9]{4}$" valueForm="pattern"/>
            </structureObjectRule>
            """,
            queryBinding: "xpath2");

        var store = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [BaseBrexDmc] = baseBrex,
            [ChildBrexDmc] = childBrex,
        };

        byte[] validDm = MakeDataModule(
            ChildBrexDmc,
            "<description><step weight=\"25\">ok</step><part code=\"PN-1234\"/></description>");

        BrexValidationResult ok = BrexValidator.Validate(validDm, dmc => store.TryGetValue(dmc.ToCanonicalBaseCode(), out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null);
        ok.IsValid.ShouldBeTrue();
        ok.LayersEvaluated.ShouldBe(2);
        ok.RulesEvaluated.ShouldBe(4);

        const string secretSnippet = "ULTRA_SECRET_SNIPPET_9981";
        byte[] badDm = MakeDataModule(
            ChildBrexDmc,
            $"<description><classifiedSecret>{secretSnippet}</classifiedSecret><step weight=\"250\">bad</step><part code=\"BAD\"/></description>");

        BrexValidationResult fail = BrexValidator.Validate(badDm, dmc => store.TryGetValue(dmc.ToCanonicalBaseCode(), out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null);
        fail.IsValid.ShouldBeFalse();
        (fail.Diagnostics.Count >= 2).ShouldBeTrue();
        foreach (S1000DDiagnostic d in fail.Diagnostics)
        {
            d.Message.ShouldNotContain(secretSnippet,Shouldly.Case.Sensitive);
            d.Message.ShouldNotContain("250",Shouldly.Case.Sensitive);
            d.Message.ShouldNotContain("BAD",Shouldly.Case.Sensitive);
        }
    }

    [Test]
    public void BrexValidator_reuses_parsed_document_for_companion_schematron()
    {
        byte[] baseBrex = MakeBrexXml(BaseBrexDmc, null, "<structureObjectRule><objectPath allowedObjectFlag=\"2\">//item</objectPath></structureObjectRule>");
        const string schXml = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern id="p-qty">
                <rule context="item">
                  <assert id="a-qty" test="xs:decimal(@qty) gt 0">Positive qty required.</assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema sch = SchematronSchema.Compile(schXml, new SchematronCompilationOptions().UseXPath2());
        using XmlDocument dm = XmlDocument.Parse(MakeDataModule(BaseBrexDmc, "<item qty=\"0\"/>"));
        BrexValidationResult result = BrexValidator.Validate(
            dm,
            _ => baseBrex,
            new BrexValidationOptions { CompanionSchematron = sch });

        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => string.Equals(d.Code, "S1000D_BREX_SCHEMATRON_FAIL", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void BrexValidator_fails_closed_on_cycle_depth_cap_missing_external_duplicate_and_xslt()
    {
        // Cycle: A -> B -> A
        byte[] cycleA = MakeBrexXml(ChildBrexDmc, BaseBrexDmc, "<structureObjectRule><objectPath allowedObjectFlag=\"2\">//description</objectPath></structureObjectRule>");
        byte[] cycleB = MakeBrexXml(BaseBrexDmc, ChildBrexDmc, "<structureObjectRule><objectPath allowedObjectFlag=\"2\">//description</objectPath></structureObjectRule>");
        var cycleStore = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [ChildBrexDmc] = cycleA, [BaseBrexDmc] = cycleB };
        byte[] dm = MakeDataModule(ChildBrexDmc, "<description/>");
        S1000DException cycleEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            BrexValidator.Validate(dm, dmc => cycleStore.TryGetValue(dmc.ToCanonicalBaseCode(), out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null));
        cycleEx.FailureKind.ShouldBe(S1000DFailureKind.BrexCycleDetected);

        // Depth cap
        S1000DException depthEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            BrexValidator.Validate(dm, dmc => cycleStore.TryGetValue(dmc.ToCanonicalBaseCode(), out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null, new BrexValidationOptions { MaxBrexDepth = 1 }));
        depthEx.FailureKind.ShouldBe(S1000DFailureKind.BrexDepthExceeded);

        // Missing ref
        S1000DException missingEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexValidator.Validate(dm, _ => null));
        missingEx.FailureKind.ShouldBe(S1000DFailureKind.BrexReferenceNotFound);

        // External URL on brexDmRef
        const string evilUrl = "https://attacker.example.invalid/brex.xml";
        byte[] extDm = Encoding.UTF8.GetBytes($"<dmodule><identAndStatusSection><dmStatus>{MakeBrexRefXml(DmcParser.Parse(BaseBrexDmc), evilUrl)}</dmStatus></identAndStatusSection><content/></dmodule>");
        S1000DException extEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexValidator.Validate(extDm, _ => cycleA));
        extEx.FailureKind.ShouldBe(S1000DFailureKind.ExternalReferenceProhibited);
        extEx.Message.ShouldNotContain(evilUrl,Shouldly.Case.Sensitive);
        extEx.InnerException.ShouldBeNull();

        // Duplicate brexDmRef
        byte[] dupDm = MakeDataModule(BaseBrexDmc, "<description/>", extraStatusXml: MakeBrexRefXml(DmcParser.Parse(ChildBrexDmc)));
        S1000DException dupEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexValidator.Validate(dupDm, _ => cycleA));
        dupEx.FailureKind.ShouldBe(S1000DFailureKind.DuplicateElement);

        // Duplicate objectPath inside single structureObjectRule
        byte[] dupPathBrex = MakeBrexXml(BaseBrexDmc, null, "<structureObjectRule><objectPath allowedObjectFlag=\"2\">//a</objectPath><objectPath allowedObjectFlag=\"2\">//b</objectPath></structureObjectRule>");
        S1000DException dupPathEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexDocument.Parse(dupPathBrex));
        dupPathEx.FailureKind.ShouldBe(S1000DFailureKind.DuplicateElement);

        // XSLT prohibited
        byte[] xsltBrex = MakeBrexXml(BaseBrexDmc, null, "<structureObjectRule><objectPath allowedObjectFlag=\"2\">//a</objectPath></structureObjectRule>", queryBinding: "xslt2");
        S1000DException xsltEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexDocument.Parse(xsltBrex));
        xsltEx.FailureKind.ShouldBe(S1000DFailureKind.XsltProhibited);
    }

    [Test]
    public void ApplicabilityEvaluator_evaluates_pct_act_cct_boolean_trees_and_enforces_bounds()
    {
        ActTable act = ActTable.Parse("""
            <applicCrossRefTable>
              <productAttributeList>
                <productAttribute id="model"><enumeration applicPropertyValues="MK1|MK2|MK3"/></productAttribute>
                <productAttribute id="serial"/>
              </productAttributeList>
            </applicCrossRefTable>
            """u8);

        CctTable cct = CctTable.Parse("""
            <condCrossRefTable>
              <condTypeList>
                <condType id="envType"><enumeration applicPropertyValues="ARCTIC|TROPICAL|DESERT"/></condType>
              </condTypeList>
              <condList>
                <cond id="env" condTypeRefId="envType"/>
              </condList>
            </condCrossRefTable>
            """u8);

        PctTable pct = PctTable.Parse("""
            <productCrossRefTable>
              <product id="tail-105">
                <assign applicPropertyIdent="model" applicPropertyType="prodattr" applicPropertyValue="MK2"/>
                <assign applicPropertyIdent="serial" applicPropertyType="prodattr" applicPropertyValue="105"/>
                <assign applicPropertyIdent="env" applicPropertyType="condition" applicPropertyValue="ARCTIC"/>
              </product>
              <product id="tail-900">
                <assign applicPropertyIdent="model" applicPropertyType="prodattr" applicPropertyValue="MK3"/>
                <assign applicPropertyIdent="serial" applicPropertyType="prodattr" applicPropertyValue="900"/>
                <assign applicPropertyIdent="env" applicPropertyType="condition" applicPropertyValue="DESERT"/>
              </product>
            </productCrossRefTable>
            """u8);

        const string applicXml = """
            <applic>
              <evaluate andOr="and">
                <assert applicPropertyIdent="model" applicPropertyType="prodattr" applicPropertyValues="MK1|MK2"/>
                <assert applicPropertyIdent="serial" applicPropertyType="prodattr" applicPropertyValues="100~200"/>
                <not>
                  <assert applicPropertyIdent="env" applicPropertyType="condition" applicPropertyValues="DESERT"/>
                </not>
              </evaluate>
            </applic>
            """;

        var opts = new ApplicabilityEvaluationOptions { Act = act, Cct = cct };
        using XmlDocument doc = XmlDocument.Parse(applicXml);
        ApplicabilityNode tree = ApplicabilityEvaluator.ParseApplicElement(doc.RootElement, opts);

        ApplicabilityEvaluator.Evaluate(tree, pct.Products["tail-105"], opts).IsApplicable.ShouldBeTrue();
        ApplicabilityEvaluator.Evaluate(tree, pct.Products["tail-900"], opts).IsApplicable.ShouldBeFalse();

        // Out-of-domain ACT value rejected
        using XmlDocument badDoc = XmlDocument.Parse("<applic><assert applicPropertyIdent=\"model\" applicPropertyType=\"prodattr\" applicPropertyValues=\"MK99\"/></applic>");
        S1000DException domainEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => ApplicabilityEvaluator.ParseApplicElement(badDoc.RootElement, opts));
        domainEx.FailureKind.ShouldBe(S1000DFailureKind.InvalidApplicability);

        // Node / depth limit enforced
        S1000DException limitEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            ApplicabilityEvaluator.Evaluate(tree, pct.Products["tail-105"], new ApplicabilityEvaluationOptions { Act = act, Cct = cct, MaxDepth = 1 }));
        limitEx.FailureKind.ShouldBe(S1000DFailureKind.LimitExceeded);

        // Decimal range and >28-digit guard exercised through public API without silent rounding/overflow or ordinal fallback!
        var decRange = new ApplicabilityAssert("serial", ApplicabilityPropertyType.ProductAttribute, "100~200");
        ApplicabilityEvaluator.Evaluate(decRange, new Dictionary<(ApplicabilityPropertyType, string), string>
        {
            [(ApplicabilityPropertyType.ProductAttribute, "serial")] = "100.5",
        }).IsApplicable.ShouldBeTrue();
        var hugeRange = new ApplicabilityAssert("serial", ApplicabilityPropertyType.ProductAttribute, "12345678901234567890123456789~99999999999999999999999999999");
        foreach (string probe in new[] { "1", "2" })
        {
            S1000DException rangeEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
                ApplicabilityEvaluator.Evaluate(hugeRange, new Dictionary<(ApplicabilityPropertyType, string), string>
                {
                    [(ApplicabilityPropertyType.ProductAttribute, "serial")] = probe,
                }));
            rangeEx.FailureKind.ShouldBe(S1000DFailureKind.InvalidApplicability);
        }

        // ValidateSpecAgainstDomain rejects malformed/over-precision ranges in assertions checked against ACT/CCT
        var badDomainAct = ActTable.Parse("""
            <applicCrossRefTable>
              <productAttributeList>
                <productAttribute id="serial"><enumeration applicPropertyValues="1~1000"/></productAttribute>
              </productAttributeList>
            </applicCrossRefTable>
            """u8);
        var badRangeOpts = new ApplicabilityEvaluationOptions { Act = badDomainAct };
        ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            ApplicabilityEvaluator.Evaluate(
                new ApplicabilityAssert("serial", ApplicabilityPropertyType.ProductAttribute, "200~100"),
                new Dictionary<(ApplicabilityPropertyType, string), string> { [(ApplicabilityPropertyType.ProductAttribute, "serial")] = "150" },
                badRangeOpts));
        ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            ApplicabilityEvaluator.Evaluate(
                new ApplicabilityAssert("serial", ApplicabilityPropertyType.ProductAttribute, "12345678901234567890123456789~99999999999999999999999999999"),
                new Dictionary<(ApplicabilityPropertyType, string), string> { [(ApplicabilityPropertyType.ProductAttribute, "serial")] = "2" },
                badRangeOpts));

        // Duplicate <dmRef> inside <brexDmRef> rejected
        byte[] dupDmRef = Encoding.UTF8.GetBytes($"""
            <dmodule>
              <identAndStatusSection><dmStatus>
                <brexDmRef>
                  <dmRef><dmRefIdent>{MakeDmCodeXml(DmcParser.Parse(BaseBrexDmc))}</dmRefIdent></dmRef>
                  <dmRef><dmRefIdent>{MakeDmCodeXml(DmcParser.Parse(ChildBrexDmc))}</dmRefIdent></dmRef>
                </brexDmRef>
              </dmStatus></identAndStatusSection>
              <content/>
            </dmodule>
            """);
        S1000DException dupDmRefEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexValidator.Validate(dupDmRef, _ => null));
        dupDmRefEx.FailureKind.ShouldBe(S1000DFailureKind.DuplicateElement);

        // Unprefixed href checked even when xlink:href is also present
        byte[] dualHref = Encoding.UTF8.GetBytes($"""
            <dmodule xmlns:xlink="http://www.w3.org/1999/xlink">
              <identAndStatusSection><dmStatus>
                <brexDmRef>
                  <dmRef xlink:href="local.xml" href="https://evil.example.invalid/x.xml"><dmRefIdent>{MakeDmCodeXml(DmcParser.Parse(BaseBrexDmc))}</dmRefIdent></dmRef>
                </brexDmRef>
              </dmStatus></identAndStatusSection>
              <content/>
            </dmodule>
            """);
        S1000DException dualHrefEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => BrexValidator.Validate(dualHref, _ => null));
        dualHrefEx.FailureKind.ShouldBe(S1000DFailureKind.ExternalReferenceProhibited);
        dualHrefEx.Message.ShouldNotContain("evil.example",Shouldly.Case.Sensitive);

        // MaxValueAlternates enforced even when no ACT/CCT domain is configured, and ordinal ranges match on span path.
        var maxAltOpts = new ApplicabilityEvaluationOptions { MaxValueAlternates = 2 };
        ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            ApplicabilityEvaluator.Evaluate(
                new ApplicabilityAssert("model", ApplicabilityPropertyType.ProductAttribute, "A|B|C"),
                new Dictionary<(ApplicabilityPropertyType, string), string> { [(ApplicabilityPropertyType.ProductAttribute, "model")] = "A" },
                maxAltOpts));
        ApplicabilityEvaluator.Evaluate(
            new ApplicabilityAssert("model", ApplicabilityPropertyType.ProductAttribute, "MK1~MK3"),
            new Dictionary<(ApplicabilityPropertyType, string), string> { [(ApplicabilityPropertyType.ProductAttribute, "model")] = "MK2" },
            maxAltOpts).IsApplicable.ShouldBeTrue();
    }
}
