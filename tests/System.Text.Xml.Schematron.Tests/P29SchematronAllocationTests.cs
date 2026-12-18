using System.Globalization;
using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Schematron;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.Schematron.Tests;

public sealed class P29SchematronAllocationTests(ITestOutputHelper output)
{
    private const string BenchSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <ns prefix="t" uri="urn:p29:sch"/>
          <diagnostics>
            <diagnostic id="d1">   Diagnostic   for   <name/>   </diagnostic>
          </diagnostics>
          <pattern id="p1">
            <rule context="t:Order">
              <assert test="count(t:Item) &gt;= 1">Order must have items.</assert>
            </rule>
            <rule context="t:Item">
              <assert test="number(@qty) &gt; 0" diagnostics="d1">
                Item   <value-of select="@sku"/>   has invalid qty   <value-of select="@qty"/>.
              </assert>
            </rule>
            <rule context="t:Note">
              <assert test="string-length(normalize-space(.)) &gt; 0">Note must not be blank.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static string BuildXml(int itemCount)
    {
        var sb = new StringBuilder();
        sb.Append("<Order xmlns=\"urn:p29:sch\">");
        for (int i = 0; i < itemCount; i++)
        {
            int qty = i == 0 ? 0 : i; // 1 failing assertion to exercise message rendering
            sb.Append(CultureInfo.InvariantCulture, $"<Item sku=\"SKU-{i}\" qty=\"{qty}\"><Note>note {i}</Note></Item>");
        }
        sb.Append("</Order>");
        return sb.ToString();
    }

    [Fact]
    public void SchematronValidation_Allocations_AreBounded()
    {
        SchematronSchema schema = SchematronSchema.Compile(BenchSchematron);
        using XmlDocument doc = XmlDocument.Parse(BuildXml(25));

        // Warmup
        SchematronReport warm = schema.Validate(doc);
        Assert.False(warm.IsValid);
        Assert.Single(warm.Findings);

        long before = GC.GetAllocatedBytesForCurrentThread();
        SchematronReport report = schema.Validate(doc);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(report.IsValid);
        Assert.Single(report.Findings);
        Assert.Equal("Item SKU-0 has invalid qty 0. | Diagnostic for Item", report.Findings[0].Message);
        Assert.Equal("/*[local-name()='Order' and namespace-uri()='urn:p29:sch'][1]/*[local-name()='Item' and namespace-uri()='urn:p29:sch'][1]", report.Findings[0].Location);

        output.WriteLine($"Schematron Validate (25 items, 1 finding) allocated: {allocated} bytes (baseline: 87896)");
        // Baseline: 87,896 bytes
        Assert.True(allocated < 60_000, $"Schematron Validate allocated {allocated} bytes (expected < 60,000).");
    }

    [Fact]
    public void Schematron_PositionalContext_And_Current_WorkWithoutChildScopeAllocations()
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern>
                <rule context="Item[1]">
                  <assert test="@first = 'true'">First Item in each parent must have @first='true' on <name/> (self=<value-of select="current()/@id"/>).</assert>
                </rule>
              </pattern>
            </schema>
            """;

        SchematronSchema compiled = SchematronSchema.Compile(sch);
        const string xml = "<Root><Group><Item id=\"1\" first=\"true\"/><Item id=\"2\"/></Group><Group><Item id=\"3\" first=\"false\"/><Item id=\"4\"/></Group></Root>";
        SchematronReport report = compiled.Validate(xml);
        Assert.False(report.IsValid);
        Assert.Single(report.Findings);
        Assert.Contains("self=3", report.Findings[0].Message, StringComparison.Ordinal);
        Assert.Equal("/Root[1]/Group[2]/Item[1]", report.Findings[0].Location);
    }
}
