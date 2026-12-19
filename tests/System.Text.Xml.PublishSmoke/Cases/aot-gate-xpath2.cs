using System.Text.Xml.Dom;
using System.Text.Xml.Schematron;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private const string CatalogSchematronXPath2 = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
          <ns prefix="d" uri="urn:stx:cat"/>
          <pattern id="p-total">
            <rule context="d:catalog">
              <let name="tot" value="round-half-to-even(sum(d:item/xs:decimal(@price)), 2)"/>
              <assert id="a-total-ok" test="$tot gt 0 and matches(string($tot), '^[0-9]+(\.[0-9]+)?$')">Total must be positive decimal.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private static readonly XmlXPath2Expression s_xpath2SumExpr = XmlXPath2Expression.Compile("round-half-to-even(sum(//d:item/xs:decimal(@price)), 2)", new XmlNamespaceContext().AddNamespace("d", "urn:stx:cat"));
    private static readonly SchematronSchema s_compiledSchematronXPath2 = SchematronSchema.Compile(CatalogSchematronXPath2, new SchematronCompilationOptions().UseXPath2());

    private static void VerifyXPath2AndSchematron()
    {
        const string catalogXml = "<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"3\">pen</d:item><d:item price=\"12\">book</d:item><d:item price=\"25\">lamp</d:item></d:catalog>";
        using XmlDocument doc = XmlDocument.Parse(catalogXml);
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);
        decimal x2Sum = s_xpath2SumExpr.EvaluateDecimal(xdoc.RootNode);
        Require(x2Sum == 40m, $"XPath2 decimal sum mismatch: {x2Sum}");
        Require(s_compiledSchematronXPath2.Validate(doc).IsValid, "Schematron xpath2 valid document rejected");
        SchematronReport badSch2 = s_compiledSchematronXPath2.Validate("<d:catalog xmlns:d=\"urn:stx:cat\"><d:item price=\"0\">free</d:item></d:catalog>");
        Require(!badSch2.IsValid && badSch2.Findings.Count == 1 && string.Equals(badSch2.Findings[0].AssertionId, "a-total-ok", StringComparison.Ordinal), "Schematron xpath2 failed assert mismatch");

        Console.WriteLine("  OK System.Text.Xml.XPath2 + Schematron xpath2");
    }
}
