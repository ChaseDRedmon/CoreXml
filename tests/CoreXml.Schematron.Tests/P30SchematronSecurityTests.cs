using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Schematron.Tests;

public sealed class P30SchematronSecurityTests
{
    [Test]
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
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => schema.Validate(payload1K));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        ex.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STRING_LENGTH");
        (allocated < 10L * 1024 * 1024).ShouldBeTrue($"Doubling <let> bomb allocated {allocated:N0} bytes (expected < 10 MiB)");
    }

    [Test]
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
        XmlXPathException msgEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => bigMsgSchema.Validate(doc1K, tightOpts));
        msgEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        msgEx.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STRING_LENGTH");

        // Cumulative MaxTotalStringChars across multiple findings' <value-of>/<name> expansions
        var totalOpts = new SchematronValidationOptions
        {
            XPathOptions = new XmlXPathOptions
            {
                MaxStringLength = 100_000,
                MaxTotalStringChars = 10_000,
            },
        };
        XmlXPathException totalEx = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => bigMsgSchema.Validate(doc1K, totalOpts));
        totalEx.FailureKind.ShouldBe(XmlXPathFailureKind.LimitExceeded);
        totalEx.FailureCode.ShouldBe("CXML_XPATH_LIMIT_STRING_LENGTH");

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
        report.IsValid.ShouldBeTrue();
        SchematronFinding finding = report.Findings.ShouldHaveSingleItem();
        finding.Message.ShouldBe("Matched r (MMMM).");
    }

    [Test]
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
        SchematronException ex = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(xml));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        ex.FailureCode.ShouldBe("CXML_SCH_LIMIT_EXPANSION");
        (allocated < 20L * 1024 * 1024).ShouldBeTrue($"Parameter expansion bomb allocated {allocated:N0} bytes.");
    }

    [Test]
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

        SchematronException ex = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(root, opts));
        ex.FailureCode.ShouldBe("CXML_SCH_LIMIT_SCHEMA_BYTES");

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => SchematronSchema.Compile(root, new SchematronCompilationOptions { MaxTotalSchemaBytes = 0 }));

        // Root schema alone exceeding MaxTotalSchemaBytes is rejected before parsing.
        SchematronException rootEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(root, new SchematronCompilationOptions { MaxTotalSchemaBytes = 16 }));
        rootEx.FailureCode.ShouldBe("CXML_SCH_LIMIT_SCHEMA_BYTES");
    }

    [Test]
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
        SchematronException ex = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => SchematronSchema.Compile(deepDoc));
        ex.FailureCode.ShouldBe("CXML_SCH_LIMIT_MESSAGE_DEPTH");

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
        report.Findings.ShouldHaveSingleItem().Message.ShouldBe("ok");
    }

    [Test]
    public void CCX10_MaxDepth_And_MaxDocumentBytes_EnforcedOnStringAndUtf8Overloads_WithoutMutatingDocumentOptions()
    {
        const string sch = """
            <schema xmlns="http://purl.oclc.org/dsdl/schematron">
              <pattern id="p-quota">
                <rule context="/*">
                  <assert test="true()">ok</assert>
                </rule>
              </pattern>
            </schema>
            """;
        SchematronSchema schema = SchematronSchema.Compile(sch);

        // Exact depth 3 vs 4
        const string depth3Xml = "<a><b><c/></b></a>";
        const string depth4Xml = "<a><b><c><d/></c></b></a>";
        byte[] depth3Utf8 = Encoding.UTF8.GetBytes(depth3Xml);
        byte[] depth4Utf8 = Encoding.UTF8.GetBytes(depth4Xml);

        var depthOpts = new SchematronValidationOptions { MaxDepth = 3 };
        schema.Validate(depth3Xml, depthOpts).IsValid.ShouldBeTrue();
        schema.Validate(depth3Utf8, depthOpts).IsValid.ShouldBeTrue();

        SchematronException strDepthEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(depth4Xml, depthOpts));
        strDepthEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        strDepthEx.InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        SchematronException utf8DepthEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(depth4Utf8, depthOpts));
        utf8DepthEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        utf8DepthEx.InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // Exact byte size N vs N + 1
        const string exactBytesXml = "<r>1234</r>"; // 11 UTF-8 bytes
        const string overBytesXml = "<r>12345</r>"; // 12 UTF-8 bytes
        byte[] exactUtf8 = Encoding.UTF8.GetBytes(exactBytesXml);
        byte[] overUtf8 = Encoding.UTF8.GetBytes(overBytesXml);
        exactUtf8.Length.ShouldBe(11);

        var bytesOpts = new SchematronValidationOptions { MaxDocumentBytes = 11 };
        schema.Validate(exactBytesXml, bytesOpts).IsValid.ShouldBeTrue();
        schema.Validate(exactUtf8, bytesOpts).IsValid.ShouldBeTrue();

        SchematronException strBytesEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(overBytesXml, bytesOpts));
        strBytesEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        strBytesEx.InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        SchematronException utf8BytesEx = ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(overUtf8, bytesOpts));
        utf8BytesEx.FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");
        utf8BytesEx.InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        // DocumentOptions preserved & overridden without mutating caller's instance
        var callerDocOpts = new XmlDocumentOptions
        {
            BaseUri = "https://example.invalid/doc.xml",
            XmlIdMode = XmlIdProcessingMode.Strict,
            MaxDocumentBytes = 1024,
            ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = 16, MaxAttributes = 8 },
        };
        var combinedOpts = new SchematronValidationOptions
        {
            DocumentOptions = callerDocOpts,
            MaxDepth = 3,
            MaxDocumentBytes = 32,
        };

        // Override MaxDepth (3 < 16) rejects depth 4 (25 bytes <= 32) while allowing depth 3.
        schema.Validate(depth3Xml, combinedOpts).IsValid.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(depth4Xml, combinedOpts))
            .InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // Override MaxDocumentBytes (32 < 1024) rejects 33-byte doc while allowing 31-byte doc.
        const string ok31Bytes = "<r>123456789012345678901234</r>"; // 31 bytes
        const string over33Bytes = "<r>12345678901234567890123456</r>"; // 33 bytes
        schema.Validate(ok31Bytes, combinedOpts).IsValid.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(over33Bytes, combinedOpts))
            .InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        // Caller's XmlDocumentOptions remains completely unchanged after Validate calls.
        callerDocOpts.MaxDocumentBytes.ShouldBe(1024);
        callerDocOpts.ReaderOptions.MaxDepth.ShouldBe(16);
        callerDocOpts.ReaderOptions.MaxAttributes.ShouldBe(8);
        callerDocOpts.BaseUri.ShouldBe("https://example.invalid/doc.xml");
        callerDocOpts.XmlIdMode.ShouldBe(XmlIdProcessingMode.Strict);

        // Duplicate xml:id proves XmlIdMode.Strict from callerDocOpts was preserved.
        const string dupXmlId = """<r xml:id="a"><x xml:id="a"/></r>""";
        ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(dupXmlId, new SchematronValidationOptions { DocumentOptions = callerDocOpts }))
            .FailureCode.ShouldBe("CXML_SCH_XML_SYNTAX");

        // MaxAttributes = 8 from callerDocOpts.ReaderOptions is preserved when MaxDepth overrides only depth.
        const string nineAttrsXml = """<r a1="1" a2="2" a3="3" a4="4" a5="5" a6="6" a7="7" a8="8" a9="9"/>""";
        ShouldlyTestExtensions.ShouldThrowExact<SchematronException>(() => schema.Validate(nineAttrsXml, new SchematronValidationOptions { DocumentOptions = callerDocOpts, MaxDepth = 4 }))
            .InnerException.ShouldBeOfType<XmlProcessingException>().FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Bounds validation on MaxDepth and MaxDocumentBytes
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new SchematronValidationOptions { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new SchematronValidationOptions { MaxDepth = -1 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new SchematronValidationOptions { MaxDepth = 4097 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new SchematronValidationOptions { MaxDocumentBytes = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new SchematronValidationOptions { MaxDocumentBytes = -10 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new SchematronValidationOptions { MaxDocumentBytes = (long)int.MaxValue + 1 });
    }
}
