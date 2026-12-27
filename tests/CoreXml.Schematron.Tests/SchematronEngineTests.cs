using CoreXml.Dom;
using CoreXml.Schematron;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schematron.Tests;

public sealed class SchematronEngineTests
{
    [Test]
    public void Ccda_R21_Conformance_With_Current_Let_Diagnostics_And_ValueOf()
    {
        const string ccdaSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xslt">
              <title>Synthetic C-CDA R2.1 Continuity of Care Document Rules</title>
              <ns prefix="hl7" uri="urn:hl7-org:v3"/>
              <let name="ccdTemplateOid" value="'2.16.840.1.113883.10.20.22.1.2'"/>

              <pattern id="p-header">
                <rule id="r-doc" context="hl7:ClinicalDocument">
                  <let name="docId" value="string(hl7:id/@root)"/>
                  <assert id="CONF-CCD-1" role="error" test="hl7:templateId[@root = $ccdTemplateOid]" diagnostics="d-template">
                    Document <name/> MUST contain CCD templateId <value-of select="$ccdTemplateOid"/>.
                  </assert>
                  <assert id="CONF-CCD-2" role="error" test="count(hl7:recordTarget/hl7:patientRole/hl7:id[@root]) &gt;= 1">
                    Document <value-of select="$docId"/> MUST contain at least one patientRole/id with @root.
                  </assert>
                  <report id="INFO-CCD-1" role="info" test="count(hl7:component/hl7:structuredBody/hl7:component/hl7:section) &gt; 0">
                    Found <value-of select="count(hl7:component/hl7:structuredBody/hl7:component/hl7:section)"/> structured sections.
                  </report>
                </rule>
              </pattern>

              <pattern id="p-sections">
                <rule id="r-section-code" context="hl7:section[hl7:templateId/@root='2.16.840.1.113883.10.20.22.2.6.1']">
                  <assert id="CONF-ALLERGY-1" role="error" test="hl7:code[@code='48765-2' and @codeSystem='2.16.840.1.113883.6.1']">
                    Allergies section MUST have LOINC code 48765-2 (found <value-of select="hl7:code/@code"/>).
                  </assert>
                  <assert id="CONF-ALLERGY-2" role="warning" test="count(hl7:entry[hl7:act/hl7:id/@root = current()/ancestor::hl7:ClinicalDocument/hl7:id/@root]) &gt;= 1">
                    At least one allergy entry should share the document root OID.
                  </assert>
                </rule>
              </pattern>

              <diagnostics>
                <diagnostic id="d-template">Missing template root <value-of select="$ccdTemplateOid"/> on <name/>.</diagnostic>
              </diagnostics>
            </schema>
            """;

        SchematronSchema schema = SchematronSchema.Compile(ccdaSch);
        schema.Title.ShouldBe("Synthetic C-CDA R2.1 Continuity of Care Document Rules");
        schema.PatternCount.ShouldBe(2);

        const string validCcda = """
            <ClinicalDocument xmlns="urn:hl7-org:v3">
              <templateId root="2.16.840.1.113883.10.20.22.1.2"/>
              <id root="2.16.840.1.113883.19.5"/>
              <recordTarget>
                <patientRole><id root="2.16.840.1.113883.19.5" extension="PAT-1"/></patientRole>
              </recordTarget>
              <component>
                <structuredBody>
                  <component>
                    <section>
                      <templateId root="2.16.840.1.113883.10.20.22.2.6.1"/>
                      <code code="48765-2" codeSystem="2.16.840.1.113883.6.1"/>
                      <entry><act><id root="2.16.840.1.113883.19.5"/></act></entry>
                    </section>
                  </component>
                </structuredBody>
              </component>
            </ClinicalDocument>
            """;

        SchematronReport validReport = schema.Validate(validCcda);
        validReport.IsValid.ShouldBeTrue();
        validReport.Findings.ShouldHaveSingleItem(); // INFO-CCD-1 report only
        validReport.Findings[0].Kind.ShouldBe(SchematronFindingKind.SuccessfulReport);
        validReport.Findings[0].Severity.ShouldBe(SchematronSeverity.Information);
        validReport.Findings[0].Message.ShouldContain("Found 1 structured sections.",Shouldly.Case.Sensitive);

        // Break templateId and LOINC code -> 2 errors with rendered <value-of>, <name>, and <diagnostic>
        string invalidCcda = validCcda
            .Replace("2.16.840.1.113883.10.20.22.1.2", "9.9.9", StringComparison.Ordinal)
            .Replace("48765-2", "00000-0", StringComparison.Ordinal);

        SchematronReport invalidReport = schema.Validate(invalidCcda);
        invalidReport.IsValid.ShouldBeFalse();
        SchematronFinding[] errors = invalidReport.Findings.Where(static f => f.Severity == SchematronSeverity.Error).ToArray();
        errors.Length.ShouldBe(2);
        errors[0].AssertionId.ShouldBe("CONF-CCD-1");
        errors[0].Message.ShouldContain("Missing template root 2.16.840.1.113883.10.20.22.1.2",Shouldly.Case.Sensitive);
        errors[1].AssertionId.ShouldBe("CONF-ALLERGY-1");
        errors[1].Message.ShouldContain("found 00000-0",Shouldly.Case.Sensitive);
    }

    [Test]
    public void AbstractPatterns_AbstractRules_Phases_And_RuleFiringPrecedence_Work_Correctly()
    {
        const string fhirSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" defaultPhase="core">
              <ns prefix="f" uri="http://hl7.org/fhir"/>

              <phase id="core">
                <let name="minLen" value="2"/>
                <active pattern="p-fhir-patient"/>
                <active pattern="p-precedence"/>
              </phase>

              <phase id="strict">
                <let name="minLen" value="4"/>
                <active pattern="p-fhir-patient"/>
                <active pattern="p-strict-only"/>
              </phase>

              <pattern abstract="true" id="abs-non-empty-attr">
                <rule context="$elem">
                  <assert id="abs-1" test="string-length(@$attr) &gt;= $minLen">
                    Element <name/> requires @$attr of length &gt;= <value-of select="$minLen"/> (target '$elem').
                  </assert>
                </rule>
              </pattern>

              <pattern id="p-fhir-patient" is-a="abs-non-empty-attr">
                <param name="elem" value="f:Patient/f:id"/>
                <param name="attr" value="value"/>
              </pattern>

              <pattern id="p-precedence">
                <rule abstract="true" id="r-base-name">
                  <assert id="base-1" test="f:family/@value">Name must include family.</assert>
                </rule>
                <rule id="r-official" context="f:name[f:use/@value='official']">
                  <extends rule="r-base-name"/>
                  <assert id="off-1" test="f:given/@value">Official name must include given.</assert>
                </rule>
                <rule id="r-fallback" context="f:name">
                  <assert id="fall-1" test="false()">Fallback MUST NOT fire on official name!</assert>
                </rule>
              </pattern>

              <pattern id="p-strict-only">
                <rule context="f:Patient">
                  <assert id="strict-1" test="f:birthDate/@value">Strict phase requires birthDate.</assert>
                </rule>
              </pattern>
            </schema>
            """;

        SchematronSchema schema = SchematronSchema.Compile(fhirSch);
        schema.DefaultPhase.ShouldBe("core");
        schema.Phases.ShouldBe(["core", "strict"]);

        const string fhirXml = """
            <Patient xmlns="http://hl7.org/fhir">
              <id value="P1"/>
              <name>
                <use value="official"/>
                <family value="Lovelace"/>
                <given value="Ada"/>
              </name>
            </Patient>
            """;

        // Default phase "core": minLen=2, official name matches r-official so r-fallback MUST NOT fire!
        SchematronReport coreReport = schema.Validate(fhirXml);
        coreReport.IsValid.ShouldBeTrue();
        coreReport.Findings.ShouldBeEmpty();

        // Explicit phase "strict": minLen=4 fails P1, and p-strict-only requires birthDate!
        SchematronReport strictReport = schema.Validate(fhirXml, new SchematronValidationOptions { Phase = "strict" });
        strictReport.IsValid.ShouldBeFalse();
        strictReport.Phase.ShouldBe("strict");
        strictReport.Findings.Count.ShouldBe(2);
        strictReport.Findings[0].Message.ShouldContain("target 'f:Patient/f:id'",Shouldly.Case.Sensitive);
        strictReport.Findings[1].AssertionId.ShouldBe("strict-1");
    }

    [Test]
    public void Security_FailClosed_Include_QueryBinding_Cycles_And_Budgets()
    {
        // 1. Unsupported XPath 2 / XSLT 2 queryBinding fails closed
        const string xslt2Sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xslt2">
              <pattern><rule context="/"><assert test="true()">ok</assert></rule></pattern>
            </schema>
            """;
        SchematronException qbEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(xslt2Sch));
        qbEx.FailureCode.ShouldBe("CXML_SCH_UNSUPPORTED_QUERY_BINDING");

        // 2. <include> fails closed by default (zero filesystem/network I/O)
        const string includeSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <include href="rules.sch"/>
            </schema>
            """;
        SchematronException incEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(includeSch));
        incEx.FailureCode.ShouldBe("CXML_SCH_INCLUDE_DISABLED");

        // 3. Explicit DictionarySchematronIncludeResolver works cleanly
        var resolver = new DictionarySchematronIncludeResolver()
            .Add("rules.sch", """
                <pattern xmlns="http://purl.oclc.org/dsdl/schematron" id="inc-p">
                  <rule context="Root"><assert id="inc-1" test="@ok='1'">Missing @ok='1'</assert></rule>
                </pattern>
                """);
        SchematronSchema included = SchematronSchema.Compile(includeSch, new SchematronCompilationOptions { IncludeResolver = resolver });
        included.Validate("<Root ok=\"1\"/>").IsValid.ShouldBeTrue();
        included.Validate("<Root ok=\"0\"/>").IsValid.ShouldBeFalse();

        // 4. Abstract rule cycle fails closed at compile time
        const string cycleSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern>
                <rule abstract="true" id="a"><extends rule="b"/></rule>
                <rule abstract="true" id="b"><extends rule="a"/></rule>
                <rule context="/"><extends rule="a"/><assert test="true()">x</assert></rule>
              </pattern>
            </schema>
            """;
        SchematronException cycEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(cycleSch));
        cycEx.FailureCode.ShouldBe("CXML_SCH_ABSTRACT_RULE_CYCLE");

        // 5. Runtime budgets (MaxFindings + MaxXPathSteps + CancellationToken)
        const string multiFailSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern>
                <rule context="Item">
                  <assert test="false()">Always fails</assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema multiSchema = SchematronSchema.Compile(multiFailSch);
        SchematronReport capped = multiSchema.Validate("<Root><Item/><Item/><Item/><Item/></Root>", new SchematronValidationOptions { MaxFindings = 2 });
        capped.IsValid.ShouldBeFalse();
        capped.Truncated.ShouldBeTrue();
        capped.Findings.Count.ShouldBe(2);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() =>
            multiSchema.Validate("<Root><Item/></Root>", new SchematronValidationOptions { CancellationToken = cts.Token }));

        // Tight XPath step budget throws XmlXPathException(LimitExceeded)
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            multiSchema.Validate("<Root><Item/><Item/><Item/></Root>", new SchematronValidationOptions { MaxXPathSteps = 1 }));

        // 6. Exponential <extends> DAG DoS fails fast inside FlattenRule
        const string dagSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern>
                <rule abstract="true" id="r0"><assert test="true()">leaf</assert></rule>
                <rule abstract="true" id="r1"><extends rule="r0"/><extends rule="r0"/><extends rule="r0"/><extends rule="r0"/></rule>
                <rule abstract="true" id="r2"><extends rule="r1"/><extends rule="r1"/><extends rule="r1"/><extends rule="r1"/></rule>
                <rule abstract="true" id="r3"><extends rule="r2"/><extends rule="r2"/><extends rule="r2"/><extends rule="r2"/></rule>
                <rule abstract="true" id="r4"><extends rule="r3"/><extends rule="r3"/><extends rule="r3"/><extends rule="r3"/></rule>
                <rule context="/"><extends rule="r4"/></rule>
              </pattern>
            </schema>
            """;
        SchematronException dagEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            SchematronSchema.Compile(dagSch, new SchematronCompilationOptions { MaxAssertions = 32 }));
        dagEx.FailureCode.ShouldBe("CXML_SCH_LIMIT_ASSERTIONS");

        // 7. <include> inside <rule> fails closed when IncludeResolver is null, and MaxEvaluatedRules does not overshoot
        const string ruleIncludeSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern><rule context="/"><include href="a.sch"/></rule></pattern>
            </schema>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(ruleIncludeSch)).FailureCode.ShouldBe("CXML_SCH_INCLUDE_DISABLED");

        SchematronReport ruleCapped = multiSchema.Validate("<Root><Item/><Item/><Item/></Root>", new SchematronValidationOptions { MaxEvaluatedRules = 2 });
        ruleCapped.Truncated.ShouldBeTrue();
        ruleCapped.RulesEvaluated.ShouldBe(2);
    }

    [Test]
    public void Compiled_Schema_Is_ThreadSafe_Across_Concurrent_Validations()
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern id="p1">
                <rule context="Record">
                  <let name="v" value="number(@val)"/>
                  <assert test="$v &gt; 0">val must be positive: <value-of select="$v"/></assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema compiled = SchematronSchema.Compile(sch);

        Parallel.For(0, 32, i =>
        {
            string xml = i % 2 == 0 ? "<Record val=\"10\"/>" : "<Record val=\"-5\"/>";
            using XmlDocument doc = XmlDocument.Parse(xml);
            SchematronReport report = compiled.Validate(doc);
            report.IsValid.ShouldBe(i % 2 == 0);
        });
    }

    [Test]
    public void DictionarySchematronIncludeResolver_ReturnsNullForMissingHref_AndFailsClosedOnCompile()
    {
        var resolver = new DictionarySchematronIncludeResolver()
            .Add("present.sch", "<pattern xmlns=\"http://purl.oclc.org/dsdl/schematron\"/>");

        ReadOnlyMemory<byte>? missing = resolver.ResolveInclude("missing.sch");
        missing.HasValue.ShouldBeFalse();
        missing.ShouldBeNull();

        ReadOnlyMemory<byte>? present = resolver.ResolveInclude("present.sch");
        present.HasValue.ShouldBeTrue();
        (present.Value.Length > 0).ShouldBeTrue();

        const string includeMissingSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <include href="missing.sch"/>
            </schema>
            """;
        SchematronException ex = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() =>
            SchematronSchema.Compile(includeMissingSch, new SchematronCompilationOptions { IncludeResolver = resolver }));
        ex.FailureCode.ShouldBe("CXML_SCH_INCLUDE_NOT_FOUND");
    }
}
