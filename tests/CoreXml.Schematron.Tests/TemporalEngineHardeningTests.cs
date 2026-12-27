using CoreXml.Schematron;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schematron.Tests;

public sealed class TemporalEngineHardeningTests
{
    [Test]
    public void Schematron_XPath1_TemporalDateRules_ValidateDeterministically()
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern id="p-dates">
                <rule context="period">
                  <assert id="D-ORDER" test="translate(@end, '-', '') >= translate(@start, '-', '')">
                    End date must not precede start date.
                  </assert>
                </rule>
              </pattern>
            </schema>
            """;

        SchematronSchema schema = SchematronSchema.Compile(sch);
        schema.Validate("<period start=\"2026-01-01\" end=\"2026-12-31\"/>").IsValid.ShouldBeTrue();

        SchematronReport bad = schema.Validate("<period start=\"2026-12-31\" end=\"2026-01-01\"/>");
        bad.IsValid.ShouldBeFalse();
        bad.Findings.ShouldHaveSingleItem();
        bad.Findings[0].AssertionId.ShouldBe("D-ORDER");
    }
}
