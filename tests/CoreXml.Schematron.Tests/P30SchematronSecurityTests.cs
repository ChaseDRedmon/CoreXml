using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Schematron;
using CoreXml.XPath;
using Xunit;

namespace CoreXml.Schematron.Tests;

public sealed class P30SchematronSecurityTests
{
    [Fact]
    public void H11_Schematron_25ChainedDoublingLets_RejectsCleanlyWithoutOom()
    {
        var sb = new StringBuilder(4_096);
        sb.Append("""
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern id="p-bomb">
                <rule context="/r">
                  <let name="v0" value="string(.)"/>
            """);
        for (int i = 1; i <= 25; i++)
            sb.Append(CultureInfo.InvariantCulture, $"      <let name=\"v{i}\" value=\"concat($v{i - 1}, $v{i - 1})\"/>\n");
        sb.Append("""
                  <assert id="a1" test="string-length($v25) &gt; 0">empty</assert>
                </rule>
              </pattern>
            </schema>
            """);

        SchematronSchema schema = SchematronSchema.Compile(sb.ToString());
        string payload1K = $"<r>{new string('X', 1_024)}</r>";

        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        XmlXPathException ex = Assert.Throws<XmlXPathException>(() => schema.Validate(payload1K));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        Assert.Equal(XmlXPathFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("CXML_XPATH_LIMIT_STRING_LENGTH", ex.FailureCode);
        Assert.True(allocated < 10L * 1024 * 1024, $"Doubling <let> bomb allocated {allocated:N0} bytes (expected < 10 MiB)");
    }

    [Fact]
    public void H11_Schematron_RepeatedValueOfInAssertAndReport_EnforcesMaxStringLengthAndAllowsNormalMessages()
    {
        // 40 <value-of select="$chunk"/> parts each 1 KB -> 40 KB message.
        // With MaxStringLength = 8_192, AppendParts must reject cleanly with CXML_XPATH_LIMIT_STRING_LENGTH.
        var schSb = new StringBuilder(4_096);
        schSb.Append("""
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern id="p-msg">
                <rule context="/r">
                  <let name="chunk" value="string(.)"/>
                  <assert id="a-big" test="false()">
            """);
        for (int i = 0; i < 40; i++)
            schSb.Append("<value-of select=\"$chunk\"/>");
        schSb.Append("""
                  </assert>
                </rule>
              </pattern>
            </schema>
            """);

        SchematronSchema bigMsgSchema = SchematronSchema.Compile(schSb.ToString());
        string doc1K = $"<r>{new string('M', 1_024)}</r>";

        var tightOpts = new SchematronValidationOptions
        {
            XPathOptions = new XmlXPathOptions
            {
                MaxStringLength = 8_192,
                MaxTotalStringChars = 16 * 1024 * 1024,
            },
        };
        XmlXPathException msgEx = Assert.Throws<XmlXPathException>(() => bigMsgSchema.Validate(doc1K, tightOpts));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, msgEx.FailureKind);
        Assert.Equal("CXML_XPATH_LIMIT_STRING_LENGTH", msgEx.FailureCode);

        // Cumulative MaxTotalStringChars across multiple findings' <value-of>/<name> expansions
        var totalOpts = new SchematronValidationOptions
        {
            XPathOptions = new XmlXPathOptions
            {
                MaxStringLength = 100_000,
                MaxTotalStringChars = 10_000,
            },
        };
        XmlXPathException totalEx = Assert.Throws<XmlXPathException>(() => bigMsgSchema.Validate(doc1K, totalOpts));
        Assert.Equal(XmlXPathFailureKind.LimitExceeded, totalEx.FailureKind);
        Assert.Equal("CXML_XPATH_LIMIT_STRING_LENGTH", totalEx.FailureCode);

        // Normal rules and messages within budget pass cleanly
        const string normalSch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern id="p-ok">
                <rule context="/r">
                  <let name="v" value="string(.)"/>
                  <assert id="a-ok" test="string-length($v) = 1024">Unexpected length on <name/>.</assert>
                  <report id="r-ok" test="string-length($v) = 1024">Matched <name/> (<value-of select="substring($v, 1, 4)"/>).</report>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema normalSchema = SchematronSchema.Compile(normalSch);
        SchematronReport report = normalSchema.Validate(doc1K);
        Assert.True(report.IsValid);
        SchematronFinding finding = Assert.Single(report.Findings);
        Assert.Equal("Matched r (MMMM).", finding.Message);
    }

    [Fact]
    public void M08_Schematron_ParameterExpansionBombInAssertMessage_RejectsCleanlyWithSTX_SCH_LIMIT_EXPANSION()
    {
        var sb = new StringBuilder(4_096);
        string bigParam = new('P', 64 * 1024);
        sb.Append("""
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern abstract="true" id="abs-bomb">
                <rule context="/r">
                  <assert test="true()">
            """);
        for (int i = 0; i < 1_000; i++)
            sb.Append("$p ");
        sb.Append("""
                  </assert>
                </rule>
              </pattern>
              <pattern id="inst" is-a="abs-bomb">
                <param name="p" value="
            """);
        sb.Append(bigParam);
        sb.Append("""
            "/>
              </pattern>
            </schema>
            """);

        string xml = sb.ToString();
        long beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        SchematronException ex = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(xml));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        Assert.Equal("CXML_SCH_LIMIT_EXPANSION", ex.FailureCode);
        Assert.True(allocated < 20L * 1024 * 1024, $"Parameter expansion bomb allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void M08_Schematron_CumulativeIncludeBytes_RejectsWithSTX_SCH_LIMIT_SCHEMA_BYTES()
    {
        string bodyPad = new('x', 600);
        string incDoc = $"""<pattern xmlns="http://purl.oclc.org/dsdl/schematron" id="p1"><title>{bodyPad}</title><rule context="/r"><assert test="true()">ok</assert></rule></pattern>""";
        string incDoc2 = $"""<pattern xmlns="http://purl.oclc.org/dsdl/schematron" id="p2"><title>{bodyPad}</title><rule context="/r"><assert test="true()">ok</assert></rule></pattern>""";
        string incDoc3 = $"""<pattern xmlns="http://purl.oclc.org/dsdl/schematron" id="p3"><title>{bodyPad}</title><rule context="/r"><assert test="true()">ok</assert></rule></pattern>""";

        var resolver = new DictionarySchematronIncludeResolver()
            .Add("a.sch", incDoc)
            .Add("b.sch", incDoc2)
            .Add("c.sch", incDoc3);

        const string root = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <include href="a.sch"/>
              <include href="b.sch"/>
              <include href="c.sch"/>
            </schema>
            """;

        int singleSize = Encoding.UTF8.GetByteCount(incDoc);
        var opts = new SchematronCompilationOptions
        {
            IncludeResolver = resolver,
            // Allows root + 1 include, rejects cumulative total across 3 includes.
            MaxTotalSchemaBytes = singleSize * 2,
        };

        SchematronException ex = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(root, opts));
        Assert.Equal("CXML_SCH_LIMIT_SCHEMA_BYTES", ex.FailureCode);

        Assert.Throws<InvalidOperationException>(() => SchematronSchema.Compile(root, new SchematronCompilationOptions { MaxTotalSchemaBytes = 0 }));

        // Root schema alone exceeding MaxTotalSchemaBytes is rejected before parsing.
        SchematronException rootEx = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(root, new SchematronCompilationOptions { MaxTotalSchemaBytes = 16 }));
        Assert.Equal("CXML_SCH_LIMIT_SCHEMA_BYTES", rootEx.FailureCode);
    }

    [Fact]
    public void ParseMessageNodes_ExceedingDepth64_FailsClosedWithMessageDepthLimit()
    {
        var sb = new StringBuilder(2048);
        sb.Append("""<schema xmlns="http://purl.oclc.org/dsdl/schematron"><pattern id="p"><rule context="/r"><assert test="false()">""");
        for (int i = 0; i < 66; i++)
            sb.Append("<emph>");
        sb.Append("deep");
        for (int i = 0; i < 66; i++)
            sb.Append("</emph>");
        sb.Append("</assert></rule></pattern></schema>");

        using XmlDocument deepDoc = XmlDocument.Parse(sb.ToString(), new XmlDocumentOptions { ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = 128 } });
        SchematronException ex = Assert.Throws<SchematronException>(() => SchematronSchema.Compile(deepDoc));
        Assert.Equal("CXML_SCH_LIMIT_MESSAGE_DEPTH", ex.FailureCode);

        // Depth 64 succeeds cleanly.
        var okSb = new StringBuilder(2048);
        okSb.Append("""<schema xmlns="http://purl.oclc.org/dsdl/schematron"><pattern id="p"><rule context="/r"><assert test="false()">""");
        for (int i = 0; i < 64; i++)
            okSb.Append("<emph>");
        okSb.Append("ok");
        for (int i = 0; i < 64; i++)
            okSb.Append("</emph>");
        okSb.Append("</assert></rule></pattern></schema>");

        using XmlDocument okDoc = XmlDocument.Parse(okSb.ToString(), new XmlDocumentOptions { ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = 128 } });
        SchematronSchema compiled = SchematronSchema.Compile(okDoc);
        SchematronReport report = compiled.Validate("<r/>");
        Assert.Equal("ok", Assert.Single(report.Findings).Message);
    }
}
