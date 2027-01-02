using CoreXml.Dom;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schematron.Tests;

[TestFixture]
public sealed class SchematronSvrlLocationSecurityTests
{
    private const string FailingItemSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <pattern>
            <rule context="*[local-name()='Item']">
              <assert test="false()">Item assertion failed.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    [Test]
    public void FormatSvrlLocation_NormalNamespace_PreservesSingleQuotedFormat()
    {
        SchematronSchema schema = SchematronSchema.Compile(FailingItemSchematron);
        using XmlDocument doc = XmlDocument.Parse("<Root xmlns=\"urn:example:ns\"><Item>val</Item></Root>");

        SchematronReport report = schema.Validate(doc);
        report.IsValid.ShouldBeFalse();
        report.Findings.ShouldHaveSingleItem();
        report.Findings[0].Location.ShouldBe(
            "/*[local-name()='Root' and namespace-uri()='urn:example:ns'][1]/*[local-name()='Item' and namespace-uri()='urn:example:ns'][1]");
    }

    [Test]
    public void FormatSvrlLocation_SingleQuoteNamespace_UsesDoubleQuotesAndRoundTrips()
    {
        const string ns = "urn:o'reilly";
        SchematronSchema schema = SchematronSchema.Compile(FailingItemSchematron);
        using XmlDocument doc = XmlDocument.Parse($"<Root xmlns=\"urn:outer\"><Item xmlns=\"{ns}\">target</Item></Root>");

        SchematronReport report = schema.Validate(doc);
        report.IsValid.ShouldBeFalse();
        report.Findings.ShouldHaveSingleItem();

        string location = report.Findings[0].Location;
        location.ShouldContain("namespace-uri()=\"urn:o'reilly\"", Case.Sensitive);

        IReadOnlyList<XmlXPathNode> selected = XmlXPathExpression.Compile(location).EvaluateNodeSet(doc);
        selected.ShouldHaveSingleItem();
        selected[0].LocalName.ShouldBe("Item");
        selected[0].NamespaceUri.ShouldBe(ns);
        selected[0].StringValue.ShouldBe("target");
    }

    [Test]
    public void FormatSvrlLocation_DoubleQuoteNamespace_UsesSingleQuotesAndRoundTrips()
    {
        const string ns = "urn:quoted\"ns";
        SchematronSchema schema = SchematronSchema.Compile(FailingItemSchematron);
        using XmlDocument doc = XmlDocument.Parse("<Root xmlns=\"urn:outer\"><Item xmlns='urn:quoted\"ns'>target</Item></Root>");

        SchematronReport report = schema.Validate(doc);
        report.IsValid.ShouldBeFalse();
        report.Findings.ShouldHaveSingleItem();

        string location = report.Findings[0].Location;
        location.ShouldContain("namespace-uri()='urn:quoted\"ns'", Case.Sensitive);

        IReadOnlyList<XmlXPathNode> selected = XmlXPathExpression.Compile(location).EvaluateNodeSet(doc);
        selected.ShouldHaveSingleItem();
        selected[0].LocalName.ShouldBe("Item");
        selected[0].NamespaceUri.ShouldBe(ns);
        selected[0].StringValue.ShouldBe("target");
    }

    [TestCase("urn:a'b\"c", "concat('urn:a', \"'\", 'b\"c')")]
    [TestCase("'\"'", "concat(\"'\", '\"', \"'\")")]
    [TestCase("''\"'", "concat(\"''\", '\"', \"'\")")]
    public void FormatSvrlLocation_MixedQuotesNamespace_UsesConcatAndRoundTrips(string ns, string expectedLiteral)
    {
        SchematronSchema schema = SchematronSchema.Compile(FailingItemSchematron);
        string escapedNs = ns
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
        using XmlDocument doc = XmlDocument.Parse(
            $"<Root xmlns=\"urn:outer\"><Other>decoy</Other><Item xmlns=\"{escapedNs}\">target</Item></Root>");

        SchematronReport report = schema.Validate(doc);
        report.IsValid.ShouldBeFalse();
        report.Findings.ShouldHaveSingleItem();

        string location = report.Findings[0].Location;
        location.ShouldContain($"namespace-uri()={expectedLiteral}", Case.Sensitive);

        IReadOnlyList<XmlXPathNode> selected = XmlXPathExpression.Compile(location).EvaluateNodeSet(doc);
        selected.ShouldHaveSingleItem();
        selected[0].LocalName.ShouldBe("Item");
        selected[0].NamespaceUri.ShouldBe(ns);
        selected[0].StringValue.ShouldBe("target");
    }

    [TestCase("urn:a' or '1'='1")]
    [TestCase("urn:a' or \"1\"=\"1")]
    public void FormatSvrlLocation_XPathInjectionPayloadInNamespace_IsNeutralizedAndSelectsOnlyTargetNode(string payloadNs)
    {
        SchematronSchema schema = SchematronSchema.Compile(FailingItemSchematron);
        string escapedNs = payloadNs
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
        using XmlDocument doc = XmlDocument.Parse(
            $"<Root xmlns=\"urn:outer\"><Secret>do-not-select</Secret><Item xmlns=\"{escapedNs}\">only-target</Item></Root>");

        SchematronReport report = schema.Validate(doc);
        report.IsValid.ShouldBeFalse();
        report.Findings.ShouldHaveSingleItem();

        string location = report.Findings[0].Location;
        IReadOnlyList<XmlXPathNode> selected = XmlXPathExpression.Compile(location).EvaluateNodeSet(doc);
        selected.ShouldHaveSingleItem();
        selected[0].LocalName.ShouldBe("Item");
        selected[0].NamespaceUri.ShouldBe(payloadNs);
        selected[0].StringValue.ShouldBe("only-target");
    }
}
