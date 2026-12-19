using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.RelaxNg;
using System.Text.Xml.RelaxNg.Nvdl;
using Xunit;

namespace SystemTextXml.RelaxNg.Tests;

public sealed class ReviewRegressionTests
{
    [Fact]
    public void Defect1_UnreachableExponentialDefines_DoNotHang_AndReachableMemoizes()
    {
        var sb = new StringBuilder("start = element ok { empty }\n");
        for (int i = 0; i < 28; i++)
            sb.Append(CultureInfo.InvariantCulture, $"d{i} = d{i + 1}, d{i + 1}\n");
        sb.Append("d28 = empty\n");

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(sb.ToString());
        Assert.True(schema.Validate("<ok/>").IsValid);

        // Reachable diamond DAG (non-element refs) must compile cleanly in linear time via memoization.
        var reachableSb = new StringBuilder("start = element ok { d0 }\n");
        for (int i = 0; i < 24; i++)
            reachableSb.Append(CultureInfo.InvariantCulture, $"d{i} = d{i + 1} | d{i + 1}\n");
        reachableSb.Append("d24 = text\n");
        RelaxNgSchema reachableSchema = RelaxNgSchema.CompileCompact(reachableSb.ToString(), new RelaxNgCompilationOptions { MaxRecursionDepth = 64 });
        Assert.True(reachableSchema.Validate("<ok>hello</ok>").IsValid);
    }

    [Fact]
    public void Defect2_DeeplyNestedSchemas_ThrowLimitExceeded_NotStackOverflow()
    {
        string deepRnc = new string('(', 80) + "element a { empty }" + new string(')', 80);
        RelaxNgException rncEx = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact(deepRnc, new RelaxNgCompilationOptions { MaxRecursionDepth = 16 }));
        Assert.Equal(RelaxNgErrorCode.LimitExceeded, rncEx.ErrorCode);

        var deepRng = new StringBuilder("<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><start>");
        for (int i = 0; i < 40; i++)
            deepRng.Append("<group>");
        deepRng.Append("<element name=\"a\"><empty/></element>");
        for (int i = 0; i < 40; i++)
            deepRng.Append("</group>");
        deepRng.Append("</start></grammar>");
        RelaxNgException rngEx = Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml(deepRng.ToString(), new RelaxNgCompilationOptions { MaxRecursionDepth = 16 }));
        Assert.Equal(RelaxNgErrorCode.LimitExceeded, rngEx.ErrorCode);
    }

    [Fact]
    public void Defect3_ReaderEnforcesMaxDocumentBytes_AndChoiceDagDoesNotBlowUp()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact("start = element r { element item { text }+ }");
        byte[] bytes = Encoding.UTF8.GetBytes("<r><item>abcdefghij</item><item>klmnopqrst</item></r>");
        var reader = new Utf8XmlReader(bytes, isFinalBlock: true);
        RelaxNgValidationResult res = schema.Validate(ref reader, new RelaxNgValidationOptions { MaxDocumentBytes = 10 });
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded);

        // Build balanced choice DAG sharing refs; Validate must terminate cleanly under step budget.
        var sb = new StringBuilder("start = element r { c0 }\n");
        for (int i = 0; i < 14; i++)
            sb.Append(CultureInfo.InvariantCulture, $"c{i} = c{i + 1} | c{i + 1}\n");
        sb.Append("c14 = element x { empty } | element y { empty }\n");
        RelaxNgSchema dag = RelaxNgSchema.CompileCompact(sb.ToString(), new RelaxNgCompilationOptions { DetectAmbiguity = false });
        Assert.True(dag.Validate("<r><x/></r>", new RelaxNgValidationOptions { MaxDerivativeSteps = 1_000 }).IsValid);
    }

    [Fact]
    public void Defect4_NvdlNamespaceScoping_AttachedDescendantPrefix_AndUnwrapWithValidate()
    {
        // (b) Prefixed parent <h:div xmlns:h="urn:h"> containing unprefixed <p xmlns="urn:h"> must keep urn:h.
        // (c) Attached foreign attribute m:tag declared on child element must emit xmlns:m on that child.
        // (d) <unwrap/> combined with <validate/> must not double-validate unwrapped children.
        const string hostRng = """
            <element xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:h" name="div">
              <oneOrMore>
                <element name="p">
                  <optional><attribute name="tag" ns="urn:m"><text/></attribute></optional>
                  <text/>
                </element>
              </oneOrMore>
            </element>
            """;

        const string nvdlXml = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:h">
                <validate schema="host.rng"/>
              </namespace>
              <namespace ns="urn:m" match="attributes">
                <attach/>
              </namespace>
              <namespace ns="urn:wrap">
                <unwrap/>
                <validate schema="wrap.rng"/>
              </namespace>
            </rules>
            """;

        const string wrapRng = """
            <element xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:wrap" name="w">
              <empty/>
            </element>
            """;

        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("host.rng", hostRng)
            .Add("wrap.rng", wrapRng);
        NvdlSchema nvdl = NvdlSchema.Compile(nvdlXml, new NvdlCompilationOptions { ResourceResolver = resolver });

        const string doc = """
            <h:div xmlns:h="urn:h">
              <p xmlns="urn:h" xmlns:m="urn:m" m:tag="ok">First</p>
              <w xmlns="urn:wrap"><p xmlns="urn:h">Second</p><p xmlns="urn:h">Third</p></w>
            </h:div>
            """;

        NvdlValidationResult res = nvdl.Validate(doc);
        Assert.True(res.IsValid, string.Join(" | ", res.Diagnostics));
    }

    [Fact]
    public void Defect5_NestedIncludeUsesDeclaringBaseUri_AndExternalRefInheritsNs()
    {
        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("dir/b.rng", """
                <grammar xmlns="http://relaxng.org/ns/structure/1.0">
                  <include href="c.rng"/>
                </grammar>
                """)
            .Add("dir/c.rng", """
                <grammar xmlns="http://relaxng.org/ns/structure/1.0">
                  <start><element name="root"><ref name="leaf"/></element></start>
                  <define name="leaf"><element name="ok"><empty/></element></define>
                </grammar>
                """)
            .Add("leaf.rng", "<element xmlns=\"http://relaxng.org/ns/structure/1.0\" name=\"item\"><text/></element>");

        const string entry = """
            <grammar xmlns="http://relaxng.org/ns/structure/1.0">
              <include href="dir/b.rng"/>
            </grammar>
            """;

        RelaxNgSchema nested = RelaxNgSchema.CompileXml(entry, new RelaxNgCompilationOptions { BaseUri = "a.rng", ResourceResolver = resolver });
        Assert.True(nested.Validate("<root><ok/></root>").IsValid);

        const string extEntry = """
            <element xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:inherited" name="box">
              <externalRef href="leaf.rng"/>
            </element>
            """;
        RelaxNgSchema ext = RelaxNgSchema.CompileXml(extEntry, new RelaxNgCompilationOptions { ResourceResolver = resolver });
        Assert.True(ext.Validate("<box xmlns=\"urn:inherited\"><item>v</item></box>").IsValid);
        Assert.False(ext.Validate("<box xmlns=\"urn:inherited\"><item xmlns=\"\">v</item></box>").IsValid);
    }

    [Fact]
    public void Defect6_AttributeRestriction73_CatchesWildcardOverlapAndMixedChoiceInOneOrMore()
    {
        Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("start = element r { attribute * { text }, attribute foo { text } }"));

        Assert.Throws<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("start = element r { attribute (foo | *) { text }+ }"));

        RelaxNgSchema allowed = RelaxNgSchema.CompileCompact("start = element r { attribute (* - foo) { text }+ }");
        Assert.True(allowed.Validate("<r bar=\"1\" baz=\"2\"/>").IsValid);
        Assert.False(allowed.Validate("<r foo=\"1\"/>").IsValid);
    }

    [Fact]
    public void Defect7_XsdDatatypeEdgeCases_Date_DateTime_EnumWhitespace_DecimalBound_AndFacetKeyCollision()
    {
        RelaxNgSchema dtSchema = RelaxNgSchema.CompileCompact("element d { xsd:dateTime }");
        Assert.False(dtSchema.Validate("<d>0001-01-01T00:00:00+14:00</d>").IsValid);
        Assert.False(dtSchema.Validate("<d>9999-12-31T24:00:00Z</d>").IsValid);
        Assert.True(dtSchema.Validate("<d>2026-12-19T24:00:00Z</d>").IsValid);

        RelaxNgSchema dateSchema = RelaxNgSchema.CompileCompact("element d { xsd:date }");
        Assert.False(dateSchema.Validate("<d>0000-01-01</d>").IsValid);
        Assert.False(dateSchema.Validate("<d>10000-01-01</d>").IsValid);

        RelaxNgSchema enumSchema = RelaxNgSchema.CompileCompact("element t { xsd:token { enumeration = \"  hello   world  \" } }");
        Assert.True(enumSchema.Validate("<t>hello world</t>").IsValid);

        RelaxNgSchema decSchema = RelaxNgSchema.CompileCompact("element n { xsd:decimal }");
        Assert.False(decSchema.Validate("<n>" + new string('9', 2_000) + ".1</n>").IsValid);

        // Parameter values containing delimiters must not collide in datatype interning.
        RelaxNgSchema distinct = RelaxNgSchema.CompileCompact("""
            start = element r {
              element a { xsd:string { pattern = "a\x{1F}b=c" } },
              element b { xsd:string { pattern = "a" pattern = "b=c" } }
            }
            """);
        Assert.False(distinct.Validate("<r><a>a</a><b>b=c</b></r>").IsValid);
    }

    [Fact]
    public void Defect8_CompactAttributeExceptUsesEmptyDefaultNamespace()
    {
        const string rnc = """
            default namespace = "urn:doc"
            start = element root { attribute (* - foo) { text }* }
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);
        Assert.False(schema.Validate("<root xmlns=\"urn:doc\" foo=\"1\"/>").IsValid);
        Assert.True(schema.Validate("<root xmlns=\"urn:doc\" xmlns:d=\"urn:doc\" d:foo=\"1\"/>").IsValid);
    }

    [Fact]
    public void Defect9_NvdlCumulativeMaxSchemaBytes_RejectXslt_AndInlineChildNamespace()
    {
        var bigResolver = new DictionaryRelaxNgResourceResolver()
            .Add("a.rnc", "start = element a { text } # " + new string('x', 80))
            .Add("b.rnc", "start = element b { text } # " + new string('y', 80));

        const string twoSchemas = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a"><validate schema="a.rnc"/></namespace>
              <namespace ns="urn:b"><validate schema="b.rnc"/></namespace>
            </rules>
            """;
        // Entry NVDL is ~210B; adding a.rnc (~107B) + b.rnc (~107B) exceeds 380B cumulatively.
        RelaxNgException quotaEx = Assert.Throws<RelaxNgException>(() =>
            NvdlSchema.Compile(twoSchemas, new NvdlCompilationOptions { ResourceResolver = bigResolver, MaxSchemaBytes = 380 }));
        Assert.Equal(RelaxNgErrorCode.LimitExceeded, quotaEx.ErrorCode);

        // application/xslt+xml must NOT map to Schematron.
        Assert.Throws<RelaxNgException>(() =>
            NvdlSchema.Compile("""
                <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
                  <namespace ns="urn:a"><validate schema="a.rnc" schemaType="application/xslt+xml"/></namespace>
                </rules>
                """, new NvdlCompilationOptions { ResourceResolver = bigResolver }));

        // Inline <schema> declaring xmlns prefix on a non-root child element.
        NvdlSchema inlineNs = NvdlSchema.Compile("""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:host">
                <validate schemaType="http://relaxng.org/ns/structure/1.0">
                  <schema>
                    <element xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:host" name="root">
                      <element xmlns:p="urn:child" name="p:item"><empty/></element>
                    </element>
                  </schema>
                </validate>
              </namespace>
              <namespace ns="urn:child"><attach/></namespace>
            </rules>
            """);
        Assert.True(inlineNs.Validate("<root xmlns=\"urn:host\"><item xmlns=\"urn:child\"/></root>").IsValid);
    }

    [Fact]
    public async Task Defect10_DefaultValueBranchDiscrimination_Utf16TextLimit_AndMultiSegmentLineInfo()
    {
        // (a) Default value must only emit from the surviving attribute choice branch.
        const string branchRnc = """
            namespace a = "http://relaxng.org/ns/compatibility/annotations/1.0"
            start = element item {
              (attribute kind { "A" }, [ a:defaultValue = "for-A" ] attribute defA { text }?)
              | (attribute kind { "B" }, [ a:defaultValue = "for-B" ] attribute defB { text }?)
            }
            """;
        RelaxNgSchema branchSchema = RelaxNgSchema.CompileCompact(branchRnc);
        RelaxNgValidationResult resA = branchSchema.Validate("<item kind=\"A\"/>", new RelaxNgValidationOptions { CollectInfosetAnnotations = true });
        Assert.True(resA.IsValid);
        Assert.Contains(resA.DefaultedAttributes, d => string.Equals(d.LocalName, "defA", StringComparison.Ordinal));
        Assert.DoesNotContain(resA.DefaultedAttributes, d => string.Equals(d.LocalName, "defB", StringComparison.Ordinal));

        // (b) 4 UTF-16 chars encoded as 8 UTF-8 bytes must pass MaxElementTextChars = 4.
        RelaxNgSchema textSchema = RelaxNgSchema.CompileCompact("start = element t { text }");
        RelaxNgValidationResult utf8Res = textSchema.Validate("<t>éééé</t>", new RelaxNgValidationOptions { MaxElementTextChars = 4 });
        Assert.True(utf8Res.IsValid);

        // (d) Multi-segment ReadOnlySequence<byte> preserves intra-chunk line/column info.
        byte[] part1 = Encoding.UTF8.GetBytes("<r>\n  <ok/>\n");
        byte[] part2 = Encoding.UTF8.GetBytes("  <bad/>\n</r>");
        var first = new BufferSeg(part1);
        BufferSeg last = first.Append(part2);
        var seq = new ReadOnlySequence<byte>(first, 0, last, part2.Length);
        PipeReader reader = PipeReader.Create(seq);
        RelaxNgSchema strict = RelaxNgSchema.CompileCompact("start = element r { element ok { empty } }");
        RelaxNgValidationResult pipeRes = await strict.ValidateAsync(reader);
        Assert.False(pipeRes.IsValid);
        Assert.True(pipeRes.Diagnostics[0].Line >= 3, $"Expected line >= 3, got {pipeRes.Diagnostics[0].Line}");
    }

    private sealed class BufferSeg : ReadOnlySequenceSegment<byte>
    {
        public BufferSeg(ReadOnlyMemory<byte> memory) => Memory = memory;

        public BufferSeg Append(ReadOnlyMemory<byte> memory)
        {
            var next = new BufferSeg(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
