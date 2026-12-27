using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.RelaxNg.Tests;

public sealed class ReviewRegressionTests
{
    [Test]
    public void Defect1_UnreachableExponentialDefines_DoNotHang_AndReachableMemoizes()
    {
        var sb = new StringBuilder("start = element ok { empty }\n");
        for (int i = 0; i < 28; i++)
            sb.Append(CultureInfo.InvariantCulture, $"d{i} = d{i + 1}, d{i + 1}\n");
        sb.Append("d28 = empty\n");

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(sb.ToString());
        schema.Validate("<ok/>").IsValid.ShouldBeTrue();

        // Reachable diamond DAG (non-element refs) must compile cleanly in linear time via memoization.
        var reachableSb = new StringBuilder("start = element ok { d0 }\n");
        for (int i = 0; i < 24; i++)
            reachableSb.Append(CultureInfo.InvariantCulture, $"d{i} = d{i + 1} | d{i + 1}\n");
        reachableSb.Append("d24 = text\n");
        RelaxNgSchema reachableSchema = RelaxNgSchema.CompileCompact(reachableSb.ToString(), new RelaxNgCompilationOptions { MaxRecursionDepth = 64 });
        reachableSchema.Validate("<ok>hello</ok>").IsValid.ShouldBeTrue();
    }

    [Test]
    public void Defect2_DeeplyNestedSchemas_ThrowLimitExceeded_NotStackOverflow()
    {
        string deepRnc = new string('(', 80) + "element a { empty }" + new string(')', 80);
        RelaxNgException rncEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact(deepRnc, new RelaxNgCompilationOptions { MaxRecursionDepth = 16 }));
        rncEx.ErrorCode.ShouldBe(RelaxNgErrorCode.LimitExceeded);

        var deepRng = new StringBuilder("<grammar xmlns=\"http://relaxng.org/ns/structure/1.0\"><start>");
        for (int i = 0; i < 40; i++)
            deepRng.Append("<group>");
        deepRng.Append("<element name=\"a\"><empty/></element>");
        for (int i = 0; i < 40; i++)
            deepRng.Append("</group>");
        deepRng.Append("</start></grammar>");
        RelaxNgException rngEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileXml(deepRng.ToString(), new RelaxNgCompilationOptions { MaxRecursionDepth = 16 }));
        rngEx.ErrorCode.ShouldBe(RelaxNgErrorCode.LimitExceeded);
    }

    [Test]
    public void Defect3_ReaderEnforcesMaxDocumentBytes_AndChoiceDagDoesNotBlowUp()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact("start = element r { element item { text }+ }");
        byte[] bytes = Encoding.UTF8.GetBytes("<r><item>abcdefghij</item><item>klmnopqrst</item></r>");
        var reader = new Utf8XmlReader(bytes, isFinalBlock: true);
        RelaxNgValidationResult res = schema.Validate(ref reader, new RelaxNgValidationOptions { MaxDocumentBytes = 10 });
        res.IsValid.ShouldBeFalse();
        res.Diagnostics.Any(d => d.ErrorCode == RelaxNgErrorCode.LimitExceeded).ShouldBeTrue();

        // Build balanced choice DAG sharing refs; Validate must terminate cleanly under step budget.
        var sb = new StringBuilder("start = element r { c0 }\n");
        for (int i = 0; i < 14; i++)
            sb.Append(CultureInfo.InvariantCulture, $"c{i} = c{i + 1} | c{i + 1}\n");
        sb.Append("c14 = element x { empty } | element y { empty }\n");
        RelaxNgSchema dag = RelaxNgSchema.CompileCompact(sb.ToString(), new RelaxNgCompilationOptions { DetectAmbiguity = false });
        dag.Validate("<r><x/></r>", new RelaxNgValidationOptions { MaxDerivativeSteps = 1_000 }).IsValid.ShouldBeTrue();
    }

    [Test]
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
        res.IsValid.ShouldBeTrue(string.Join(" | ", res.Diagnostics));
    }

    [Test]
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
        nested.Validate("<root><ok/></root>").IsValid.ShouldBeTrue();

        const string extEntry = """
            <element xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:inherited" name="box">
              <externalRef href="leaf.rng"/>
            </element>
            """;
        RelaxNgSchema ext = RelaxNgSchema.CompileXml(extEntry, new RelaxNgCompilationOptions { ResourceResolver = resolver });
        ext.Validate("<box xmlns=\"urn:inherited\"><item>v</item></box>").IsValid.ShouldBeTrue();
        ext.Validate("<box xmlns=\"urn:inherited\"><item xmlns=\"\">v</item></box>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void Defect6_AttributeRestriction73_CatchesWildcardOverlapAndMixedChoiceInOneOrMore()
    {
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("start = element r { attribute * { text }, attribute foo { text } }"));

        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            RelaxNgSchema.CompileCompact("start = element r { attribute (foo | *) { text }+ }"));

        RelaxNgSchema allowed = RelaxNgSchema.CompileCompact("start = element r { attribute (* - foo) { text }+ }");
        allowed.Validate("<r bar=\"1\" baz=\"2\"/>").IsValid.ShouldBeTrue();
        allowed.Validate("<r foo=\"1\"/>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void Defect7_XsdDatatypeEdgeCases_Date_DateTime_EnumWhitespace_DecimalBound_AndFacetKeyCollision()
    {
        RelaxNgSchema dtSchema = RelaxNgSchema.CompileCompact("element d { xsd:dateTime }");
        dtSchema.Validate("<d>0001-01-01T00:00:00+14:00</d>").IsValid.ShouldBeTrue();
        dtSchema.Validate("<d>9999-12-31T24:00:00Z</d>").IsValid.ShouldBeTrue();
        dtSchema.Validate("<d>2026-12-19T24:00:00Z</d>").IsValid.ShouldBeTrue();

        RelaxNgSchema dateSchema = RelaxNgSchema.CompileCompact("element d { xsd:date }");
        dateSchema.Validate("<d>0000-01-01</d>").IsValid.ShouldBeFalse();
        dateSchema.Validate("<d>10000-01-01</d>").IsValid.ShouldBeTrue();

        RelaxNgSchema enumSchema = RelaxNgSchema.CompileCompact("element t { xsd:token { enumeration = \"  hello   world  \" } }");
        enumSchema.Validate("<t>hello world</t>").IsValid.ShouldBeTrue();

        RelaxNgSchema decSchema = RelaxNgSchema.CompileCompact("element n { xsd:decimal }");
        decSchema.Validate("<n>" + new string('9', 2_000) + ".1</n>").IsValid.ShouldBeFalse();

        // Parameter values containing delimiters must not collide in datatype interning.
        RelaxNgSchema distinct = RelaxNgSchema.CompileCompact("""
            start = element r {
              element a { xsd:string { pattern = "a\x{1F}b=c" } },
              element b { xsd:string { pattern = "a" pattern = "b=c" } }
            }
            """);
        distinct.Validate("<r><a>a</a><b>b=c</b></r>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void Defect8_CompactAttributeExceptUsesEmptyDefaultNamespace()
    {
        const string rnc = """
            default namespace = "urn:doc"
            start = element root { attribute (* - foo) { text }* }
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);
        schema.Validate("<root xmlns=\"urn:doc\" foo=\"1\"/>").IsValid.ShouldBeFalse();
        schema.Validate("<root xmlns=\"urn:doc\" xmlns:d=\"urn:doc\" d:foo=\"1\"/>").IsValid.ShouldBeTrue();
    }

    [Test]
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
        RelaxNgException quotaEx = ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
            NvdlSchema.Compile(twoSchemas, new NvdlCompilationOptions { ResourceResolver = bigResolver, MaxSchemaBytes = 380 }));
        quotaEx.ErrorCode.ShouldBe(RelaxNgErrorCode.LimitExceeded);

        // application/xslt+xml must NOT map to Schematron.
        ShouldlyTestExtensions.ShouldThrowExact<RelaxNgException>(() =>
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
        inlineNs.Validate("<root xmlns=\"urn:host\"><item xmlns=\"urn:child\"/></root>").IsValid.ShouldBeTrue();
    }

    [Test]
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
        resA.IsValid.ShouldBeTrue();
        resA.DefaultedAttributes.Any(d => string.Equals(d.LocalName, "defA", StringComparison.Ordinal)).ShouldBeTrue();
        resA.DefaultedAttributes.Any(d => string.Equals(d.LocalName, "defB", StringComparison.Ordinal)).ShouldBeFalse();

        // (b) 4 UTF-16 chars encoded as 8 UTF-8 bytes must pass MaxElementTextChars = 4.
        RelaxNgSchema textSchema = RelaxNgSchema.CompileCompact("start = element t { text }");
        RelaxNgValidationResult utf8Res = textSchema.Validate("<t>éééé</t>", new RelaxNgValidationOptions { MaxElementTextChars = 4 });
        utf8Res.IsValid.ShouldBeTrue();

        // (d) Multi-segment ReadOnlySequence<byte> preserves intra-chunk line/column info.
        byte[] part1 = Encoding.UTF8.GetBytes("<r>\n  <ok/>\n");
        byte[] part2 = Encoding.UTF8.GetBytes("  <bad/>\n</r>");
        var first = new BufferSeg(part1);
        BufferSeg last = first.Append(part2);
        var seq = new ReadOnlySequence<byte>(first, 0, last, part2.Length);
        PipeReader reader = PipeReader.Create(seq);
        RelaxNgSchema strict = RelaxNgSchema.CompileCompact("start = element r { element ok { empty } }");
        RelaxNgValidationResult pipeRes = await strict.ValidateAsync(reader);
        pipeRes.IsValid.ShouldBeFalse();
        (pipeRes.Diagnostics[0].Line >= 3).ShouldBeTrue($"Expected line >= 3, got {pipeRes.Diagnostics[0].Line}");
    }

    [Test]
    public void Review2_ManyCombineOverrides_AndManyExceptNames_DoNotOverflowStack()
    {
        var rnc = new StringBuilder("start = element r { item }\n");
        for (int i = 0; i < 5_005; i++)
            rnc.Append(CultureInfo.InvariantCulture, $"item |= element e{i} {{ empty }}\n");

        RelaxNgSchema manyOverrides = RelaxNgSchema.CompileCompact(
            rnc.ToString(),
            new RelaxNgCompilationOptions { MaxPatterns = 65_536, DetectAmbiguity = false });
        RelaxNgValidationResult manyRes = manyOverrides.Validate("<r><e5004/></r>");
        manyRes.IsValid.ShouldBeTrue(string.Join(" | ", manyRes.Diagnostics));
        manyOverrides.Validate("<r><missing/></r>").IsValid.ShouldBeFalse();

        var rng = new StringBuilder("<element xmlns=\"http://relaxng.org/ns/structure/1.0\" name=\"r\"><zeroOrMore><attribute><anyName><except>");
        for (int i = 0; i < 5_005; i++)
            rng.Append(CultureInfo.InvariantCulture, $"<name>x{i}</name>");
        rng.Append("</except></anyName><text/></attribute></zeroOrMore></element>");

        RelaxNgSchema manyExcepts = RelaxNgSchema.CompileXml(rng.ToString());
        manyExcepts.Validate("<r ok=\"1\"/>").IsValid.ShouldBeTrue();
        manyExcepts.Validate("<r x5004=\"1\"/>").IsValid.ShouldBeFalse();
    }
    [TestCase("<validate schema=\"wrap.rng\"/><unwrap/>")]
    [TestCase("<unwrap/><validate schema=\"wrap.rng\"/>")]
    public void Review2_UnwrapPlusValidateDispatchesForeignDescendants_AndSmallMaxDocumentBytesWorks(string wrapActions)
    {
        string nvdlXml = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:h">
                <validate schema="host.rng"/>
              </namespace>
              <namespace ns="urn:wrap">
                {wrapActions}
              </namespace>
              <namespace ns="urn:rejected">
                <reject/>
              </namespace>
              <namespace ns="urn:badattr" match="attributes">
                <reject/>
              </namespace>
            </rules>
            """);

        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("host.rng", "<element xmlns=\"http://relaxng.org/ns/structure/1.0\" ns=\"urn:h\" name=\"div\"><element name=\"p\"><empty/></element></element>")
            .Add("wrap.rng", "<element xmlns=\"http://relaxng.org/ns/structure/1.0\" ns=\"urn:wrap\" name=\"w\"><empty/></element>");

        NvdlSchema nvdl = NvdlSchema.Compile(nvdlXml, new NvdlCompilationOptions { ResourceResolver = resolver });
        NvdlValidationResult res = nvdl.Validate("<div xmlns=\"urn:h\"><w xmlns=\"urn:wrap\"><p xmlns=\"urn:h\" xmlns:ba=\"urn:badattr\" ba:x=\"1\"><bad xmlns=\"urn:rejected\"/></p></w></div>");
        res.IsValid.ShouldBeFalse();
        res.Diagnostics.Any(d => string.Equals(d.NamespaceUri, "urn:rejected", StringComparison.Ordinal) && string.Equals(d.Code, "nvdl-reject", StringComparison.Ordinal)).ShouldBeTrue();
        res.Diagnostics.Any(d => string.Equals(d.NamespaceUri, "urn:badattr", StringComparison.Ordinal) && string.Equals(d.Code, "nvdl-reject-attribute", StringComparison.Ordinal)).ShouldBeTrue();

        // MaxDocumentBytes < 256 must not fail spuriously on ProjectedBufferWriter's default sizeHint.
        NvdlSchema tiny = NvdlSchema.Compile("""
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0">
              <namespace ns="urn:a">
                <validate schemaType="http://relaxng.org/ns/structure/1.0">
                  <schema><element xmlns="http://relaxng.org/ns/structure/1.0" ns="urn:a" name="a"><empty/></element></schema>
                </validate>
              </namespace>
            </rules>
            """);
        NvdlValidationResult tinyRes = tiny.Validate("<a xmlns=\"urn:a\"/>", new NvdlValidationOptions { MaxDocumentBytes = 64 });
        tinyRes.IsValid.ShouldBeTrue(string.Join(" | ", tinyRes.Diagnostics));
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
