using System.Text.Xml.Dom;
using System.Text.Xml.Schematron;
using System.Text.Xml.XPath;
using System.Text.Xml.XPath2;
using Xunit;

namespace SystemTextXml.XPath2.Tests;

public sealed class SchematronXPath2Tests
{
    [Fact]
    public void En16931SyntheticInvoice_XPath2DecimalAndRegexRules()
    {
        const string schematron = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <title>EN 16931 Synthetic Rules</title>
              <ns prefix="cac" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"/>
              <ns prefix="cbc" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"/>
              <ns prefix="inv" uri="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"/>
              <pattern id="p-br-totals">
                <rule context="inv:Invoice">
                  <let name="lineSum" value="round-half-to-even(sum(cac:InvoiceLine/xs:decimal(cbc:LineExtensionAmount)), 2)"/>
                  <let name="taxAmt" value="xs:decimal(cac:TaxTotal/cbc:TaxAmount)"/>
                  <let name="payable" value="xs:decimal(cac:LegalMonetaryTotal/cbc:PayableAmount)"/>
                  <assert id="BR-CO-15" test="$payable eq round-half-to-even($lineSum + $taxAmt, 2)" diagnostics="d-total">
                    Payable <value-of select="$payable"/> must equal <value-of select="$lineSum + $taxAmt"/> on <name/>.
                  </assert>
                  <assert id="BR-DE-15" test="matches(normalize-space(cbc:BuyerReference), '^[A-Z0-9]{2,}-[0-9]{3,}$')">
                    Invalid BuyerReference format.
                  </assert>
                  <assert id="BR-DATE" test="xs:date(cbc:DueDate) ge xs:date(cbc:IssueDate)">
                    DueDate must not precede IssueDate.
                  </assert>
                </rule>
              </pattern>
              <diagnostics>
                <diagnostic id="d-total">Calculated line sum=<value-of select="$lineSum"/></diagnostic>
              </diagnostics>
            </schema>
            """;

        const string validInvoice = """
            <inv:Invoice xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                         xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                         xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:IssueDate>2025-05-01</cbc:IssueDate>
              <cbc:DueDate>2025-05-31</cbc:DueDate>
              <cbc:BuyerReference>DE12-0042</cbc:BuyerReference>
              <cac:InvoiceLine><cbc:LineExtensionAmount>0.10</cbc:LineExtensionAmount></cac:InvoiceLine>
              <cac:InvoiceLine><cbc:LineExtensionAmount>0.20</cbc:LineExtensionAmount></cac:InvoiceLine>
              <cac:TaxTotal><cbc:TaxAmount>0.06</cbc:TaxAmount></cac:TaxTotal>
              <cac:LegalMonetaryTotal><cbc:PayableAmount>0.36</cbc:PayableAmount></cac:LegalMonetaryTotal>
            </inv:Invoice>
            """;

        const string badInvoice = """
            <inv:Invoice xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                         xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                         xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:IssueDate>2025-05-10</cbc:IssueDate>
              <cbc:DueDate>2025-05-01</cbc:DueDate>
              <cbc:BuyerReference>bad!</cbc:BuyerReference>
              <cac:InvoiceLine><cbc:LineExtensionAmount>10.00</cbc:LineExtensionAmount></cac:InvoiceLine>
              <cac:TaxTotal><cbc:TaxAmount>1.90</cbc:TaxAmount></cac:TaxTotal>
              <cac:LegalMonetaryTotal><cbc:PayableAmount>12.00</cbc:PayableAmount></cac:LegalMonetaryTotal>
            </inv:Invoice>
            """;

        SchematronCompilationOptions opts = new SchematronCompilationOptions().UseXPath2();
        SchematronSchema schema = SchematronSchema.Compile(schematron, opts);

        SchematronReport ok = schema.Validate(validInvoice);
        Assert.True(ok.IsValid);
        Assert.Empty(ok.Findings);
        Assert.True(ok.XPathStepsEvaluated > 0);

        SchematronReport bad = schema.Validate(badInvoice);
        Assert.False(bad.IsValid);
        Assert.Equal(3, bad.Findings.Count);
        Assert.Equal("BR-CO-15", bad.Findings[0].AssertionId);
        Assert.Contains("Calculated line sum=10", bad.Findings[0].Message, StringComparison.Ordinal);
        Assert.Equal("BR-DE-15", bad.Findings[1].AssertionId);
        Assert.Equal("BR-DATE", bad.Findings[2].AssertionId);
    }

    [Fact]
    public void S1000dBrex_XPath3LayeredRulePrecedence()
    {
        const string brex = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath3">
              <pattern id="p-brex">
                <rule context="step[@critical eq 'true']">
                  <assert id="BREX-CRIT" test="let $w := warning return exists($w) and (every $x in $w satisfies (string-length(normalize-space($x)) >= 5))">
                    Critical step requires non-empty warning text.
                  </assert>
                </rule>
                <rule context="step">
                  <assert id="BREX-GEN" test="string-length(normalize-space(para => string-join(' '))) > 0">
                    Generic step needs para text.
                  </assert>
                </rule>
              </pattern>
            </schema>
            """;

        const string xml = """
            <dmodule>
              <step critical="true"><warning>High voltage</warning></step>
              <step critical="true"><warning>no</warning></step>
              <step><para>Install cover.</para></step>
            </dmodule>
            """;

        SchematronSchema schema = SchematronSchema.Compile(brex, new SchematronCompilationOptions().UseXPath2());
        SchematronReport report = schema.Validate(xml);
        Assert.False(report.IsValid);
        Assert.Single(report.Findings);
        Assert.Equal("BREX-CRIT", report.Findings[0].AssertionId);
        Assert.Equal(3, report.RulesEvaluated);
    }

    [Fact]
    public void Iso19115Metadata_XPath2EQNameAndDistinctValues()
    {
        const string isoRules = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2.0">
              <ns prefix="mdb" uri="http://standards.iso.org/iso/19115/-3/mdb/2.0"/>
              <pattern id="p-iso">
                <rule context="Q{http://standards.iso.org/iso/19115/-3/mdb/2.0}MD_Metadata">
                  <assert id="ISO-UNIQ" test="count(mdb:keyword) eq count(distinct-values(mdb:keyword))">
                    Duplicate keywords are forbidden.
                  </assert>
                  <report id="ISO-NOTE" role="info" test="exists(mdb:dateInfo) and xs:dateTime(mdb:dateInfo) lt xs:dateTime('2020-01-01T00:00:00Z')">
                    Metadata record predates 2020.
                  </report>
                </rule>
              </pattern>
            </schema>
            """;

        const string xml = """
            <mdb:MD_Metadata xmlns:mdb="http://standards.iso.org/iso/19115/-3/mdb/2.0">
              <mdb:keyword>ocean</mdb:keyword>
              <mdb:keyword>ocean</mdb:keyword>
              <mdb:dateInfo>2019-06-15T08:00:00Z</mdb:dateInfo>
            </mdb:MD_Metadata>
            """;

        SchematronSchema schema = SchematronSchema.Compile(isoRules, new SchematronCompilationOptions().UseXPath2());
        SchematronReport report = schema.Validate(xml);
        Assert.False(report.IsValid);
        Assert.Equal(2, report.Findings.Count);
        Assert.Equal("ISO-UNIQ", report.Findings[0].AssertionId);
        Assert.Equal("ISO-NOTE", report.Findings[1].AssertionId);
        Assert.Equal(SchematronSeverity.Information, report.Findings[1].Severity);
    }

    [Theory]
    [InlineData("xslt2")]
    [InlineData("XSLT2")]
    [InlineData("xslt3")]
    [InlineData("xslt3.0")]
    public void Xslt2AndXslt3_AlwaysFailClosed(string binding)
    {
        string sch = $$"""
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="{{binding}}">
              <pattern><rule context="*"><assert test="true()">ok</assert></rule></pattern>
            </schema>
            """;

        SchematronException ex1 = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(sch, new SchematronCompilationOptions().UseXPath2()));
        Assert.Equal("STX_SCH_UNSUPPORTED_QUERY_BINDING", ex1.FailureCode);

        var permissive = new SchematronCompilationOptions { QueryBinding = new AlwaysYesBinding() };
        SchematronException ex2 = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(sch, permissive));
        Assert.Equal("STX_SCH_UNSUPPORTED_QUERY_BINDING", ex2.FailureCode);
    }

    [Fact]
    public void XPath2WithoutOptInFailsClosed_AndXPath1Unchanged()
    {
        const string xpath2Sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern><rule context="a"><assert test="true()">ok</assert></rule></pattern>
            </schema>
            """;
        SchematronException ex = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(xpath2Sch));
        Assert.Equal("STX_SCH_UNSUPPORTED_QUERY_BINDING", ex.FailureCode);

        const string xpath1Sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern><rule context="a"><assert test="number(.) > 0">must be positive</assert></rule></pattern>
            </schema>
            """;
        SchematronSchema s1 = SchematronSchema.Compile(xpath1Sch);
        Assert.True(s1.Validate("<a>5</a>").IsValid);
        Assert.False(s1.Validate("<a>-1</a>").IsValid);
    }

    [Fact]
    public void SchematronXPath2_RespectsMaxFindingsAndExternalDocumentResolver()
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern>
                <rule context="item">
                  <assert id="OK-CODE" test=". = doc('urn:allow')/codes/c">Invalid code</assert>
                </rule>
              </pattern>
            </schema>
            """;

        var resolver = new DictionaryXmlXPath2DocumentResolver().Add("urn:allow", "<codes><c>A</c></codes>");
        SchematronSchema schema = SchematronSchema.Compile(sch, new SchematronCompilationOptions().UseXPath2(documentResolver: resolver));

        SchematronReport report = schema.Validate("<root><item>B</item><item>C</item><item>D</item></root>", new SchematronValidationOptions { MaxFindings = 2 });
        Assert.False(report.IsValid);
        Assert.True(report.Truncated);
        Assert.Equal(2, report.Findings.Count);
    }

    [Fact]
    public void SchematronXPath2_ClampsStrictXPath2Quotas_AndBindsCurrentWithoutLets()
    {
        // Stricter XmlXPath2Options.MaxStringLength / MaxTotalStringChars must NOT be raised by non-default XPathOptions.
        const string joinSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern>
                <rule context="item">
                  <assert id="a-msg" test="false()">Bad <value-of select="('aaaa', 'bbbb', 'cccc', 'dddd')"/></assert>
                </rule>
              </pattern>
            </schema>
            """;

        var strictOpts = new XmlXPath2Options { MaxStringLength = 12, MaxTotalStringChars = 12 };
        var compOpts = new SchematronCompilationOptions { XPathOptions = new XmlXPathOptions { MaxStringLength = 10_000, MaxTotalStringChars = 100_000 } }
            .UseXPath2(strictOpts);
        SchematronSchema schema = SchematronSchema.Compile(joinSch, compOpts);
        var valOpts = new SchematronValidationOptions { XPathOptions = new XmlXPathOptions { MaxStringLength = 10_000, MaxTotalStringChars = 100_000 } };
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => schema.Validate("<root><item/></root>", valOpts));
        Assert.Equal("STX_XPATH2_LIMIT_STRING_LENGTH", ex.FailureCode);

        // current() works inside a rule with zero <let> bindings.
        const string currentSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern>
                <rule context="ref">
                  <assert id="a-cur" test="exists(/root/target[@code eq current()/@to])">Missing target.</assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema curSchema = SchematronSchema.Compile(currentSch, new SchematronCompilationOptions().UseXPath2());
        Assert.True(curSchema.Validate("<root><target code='OK'/><ref to='OK'/></root>").IsValid);
        Assert.False(curSchema.Validate("<root><target code='OK'/><ref to='NO'/></root>").IsValid);

        // Singleton value-of select="concat(...)" must NOT double-charge SharedStringBudget when MaxTotalStringChars == MaxStringLength.
        const string singleConcatSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron" queryBinding="xpath2">
              <pattern>
                <rule context="item">
                  <assert id="a-single" test="false()">Bad <value-of select="concat('0123456789', '0123456789')"/></assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema singleConcatSchema = SchematronSchema.Compile(
            singleConcatSch,
            new SchematronCompilationOptions().UseXPath2(new XmlXPath2Options { MaxStringLength = 25, MaxTotalStringChars = 25 }));
        SchematronReport singleRep = singleConcatSchema.Validate("<root><item/></root>");
        Assert.False(singleRep.IsValid);
        Assert.Contains("01234567890123456789", singleRep.Findings[0].Message, StringComparison.Ordinal);
    }

    private sealed class AlwaysYesBinding : ISchematronQueryBinding
    {
        public bool SupportsQueryBinding(string queryBinding) => true;
        public ISchematronCompiledExpression Compile(string expression, XmlNamespaceContext namespaces, XmlXPathOptions options, string site) => throw new NotSupportedException();
        public ISchematronCompiledExpression CompileContextPattern(string contextPattern, XmlNamespaceContext namespaces, XmlXPathOptions options) => throw new NotSupportedException();
        public ISchematronQueryScope CreateRootScope(XmlXPathDocument document, SchematronValidationOptions options, XmlXPathExecutionBudget budget) => throw new NotSupportedException();
    }
}
