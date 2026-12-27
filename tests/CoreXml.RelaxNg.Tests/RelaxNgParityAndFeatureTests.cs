using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.RelaxNg;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.RelaxNg.Tests;

public sealed class RelaxNgParityAndFeatureTests
{
    private const string OrderRng = """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                 datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                 ns="urn:test:order">
          <start>
            <element name="order">
              <attribute name="id">
                <data type="NCName"/>
              </attribute>
              <optional>
                <attribute name="currency">
                  <choice>
                    <value>USD</value>
                    <value>EUR</value>
                    <value>GBP</value>
                  </choice>
                </attribute>
              </optional>
              <interleave>
                <element name="customer"><text/></element>
                <element name="total">
                  <data type="decimal">
                    <param name="minInclusive">0.00</param>
                    <param name="fractionDigits">2</param>
                  </data>
                </element>
              </interleave>
              <oneOrMore>
                <ref name="item"/>
              </oneOrMore>
              <optional>
                <element name="tags">
                  <list>
                    <oneOrMore>
                      <data type="token"/>
                    </oneOrMore>
                  </list>
                </element>
              </optional>
            </element>
          </start>
          <define name="item">
            <element name="item">
              <attribute name="qty">
                <data type="positiveInteger"/>
              </attribute>
              <mixed>
                <zeroOrMore>
                  <element name="em"><text/></element>
                </zeroOrMore>
              </mixed>
            </element>
          </define>
        </grammar>
        """;

    private const string OrderRnc = """
        default namespace = "urn:test:order"
        datatypes xsd = "http://www.w3.org/2001/XMLSchema-datatypes"

        start =
          element order {
            attribute id { xsd:NCName },
            attribute currency { "USD" | "EUR" | "GBP" }?,
            (element customer { text }
             & element total { xsd:decimal { minInclusive = "0.00" fractionDigits = "2" } }),
            item+,
            element tags { list { xsd:token+ } }?
          }

        item =
          element item {
            attribute qty { xsd:positiveInteger },
            mixed { element em { text }* }
          }
        """;
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-1\" currency=\"USD\"><total>42.50</total><customer>Ada</customer><item qty=\"2\">Book <em>signed</em> copy</item><tags>alpha beta gamma</tags></order>",true)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-2\"><customer>Grace</customer><total>0</total><item qty=\"1\">Pen</item></order>",true)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"bad id\"><customer>Grace</customer><total>10.00</total><item qty=\"1\">Pen</item></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-3\" currency=\"JPY\"><customer>Grace</customer><total>10.00</total><item qty=\"1\">Pen</item></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-4\"><customer>Grace</customer><total>-1.00</total><item qty=\"1\">Pen</item></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-5\"><customer>Grace</customer><total>10.123</total><item qty=\"1\">Pen</item></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-6\"><customer>Grace</customer><total>10.00</total><item qty=\"0\">Pen</item></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-7\"><customer>Grace</customer><total>10.00</total></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-8\"><customer>Grace</customer><total>10.00</total><item qty=\"1\">Pen</item><tags>   </tags></order>",false)]
    [TestCase("<order xmlns=\"urn:test:order\" id=\"ord-9\"><customer>Grace</customer><total>10.00</total><item qty=\"1\">Pen</item><extra/></order>",false)]
    public void XmlAndCompactSyntax_HaveExactValidationParity(string xml, bool expectedValid)
    {
        RelaxNgSchema rng = RelaxNgSchema.Compile(OrderRng, RelaxNgSyntax.Auto);
        RelaxNgSchema rnc = RelaxNgSchema.Compile(OrderRnc, RelaxNgSyntax.Auto);

        RelaxNgValidationResult rngResult = rng.Validate(xml);
        RelaxNgValidationResult rncResult = rnc.Validate(xml);

        rngResult.IsValid.ShouldBe(expectedValid);
        rncResult.IsValid.ShouldBe(expectedValid);
    }

    [Test]
    public void DatatypesAndExcept_WorkInBothSyntaxes()
    {
        const string rng = """
            <element xmlns="http://relaxng.org/ns/structure/1.0"
                     datatypeLibrary="http://www.w3.org/2001/XMLSchema-datatypes"
                     name="v">
              <data type="string">
                <param name="pattern">[A-Z]{2}-[0-9]{3}</param>
                <except>
                  <value type="string">XX-000</value>
                </except>
              </data>
            </element>
            """;

        const string rnc = """
            element v {
              xsd:string { pattern = "[A-Z]{2}-[0-9]{3}" } - xsd:string "XX-000"
            }
            """;

        RelaxNgSchema s1 = RelaxNgSchema.CompileXml(rng);
        RelaxNgSchema s2 = RelaxNgSchema.CompileCompact(rnc);

        s1.Validate("<v>AB-123</v>").IsValid.ShouldBeTrue();
        s2.Validate("<v>AB-123</v>").IsValid.ShouldBeTrue();
        s1.Validate("<v>XX-000</v>").IsValid.ShouldBeFalse();
        s2.Validate("<v>XX-000</v>").IsValid.ShouldBeFalse();
        s1.Validate("<v>ab-123</v>").IsValid.ShouldBeFalse();
        s2.Validate("<v>ab-123</v>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void AdditionalXsdDatatypes_ValidateAccurately()
    {
        const string rnc = """
            element doc {
              element flag { xsd:boolean },
              element when { xsd:dateTime },
              element day { xsd:date },
              element span { xsd:duration },
              element hex { xsd:hexBinary { length = "2" } },
              element b64 { xsd:base64Binary },
              element num { xsd:int { minExclusive = "0" maxExclusive = "10" } },
              element flt { xsd:double },
              element lang { xsd:language },
              element qn { xsd:QName }
            }
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);
        const string ok = """
            <doc xmlns:p="urn:pfx">
              <flag>true</flag>
              <when>2026-12-19T12:30:00Z</when>
              <day>2026-12-19</day>
              <span >P1Y2M3DT4H5M6S</span>
              <hex>0A1B</hex>
              <b64>AQID</b64>
              <num>5</num>
              <flt>INF</flt>
              <lang>en-US</lang>
              <qn>p:local</qn>
            </doc>
            """;
        schema.Validate(ok).IsValid.ShouldBeTrue();

        schema.Validate(ok.Replace("<num>5</num>", "<num>10</num>", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
        schema.Validate(ok.Replace("<b64>AQID</b64>", "<b64>AB==</b64>", StringComparison.Ordinal)).IsValid.ShouldBeFalse(); // non-zero trailing bits
        schema.Validate(ok.Replace("<hex>0A1B</hex>", "<hex>0A</hex>", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
        schema.Validate(ok.Replace("<qn>p:local</qn>", "<qn>unbound:local</qn>", StringComparison.Ordinal)).IsValid.ShouldBeFalse();
    }

    [Test]
    public void DefineCombine_IncludeOverrides_AndExternalRef_Work()
    {
        var resolver = new DictionaryRelaxNgResourceResolver()
            .Add("base.rng", """
                <grammar xmlns="http://relaxng.org/ns/structure/1.0">
                  <start><element name="root"><ref name="body"/></element></start>
                  <define name="body"><element name="old"><empty/></element></define>
                  <define name="extra" combine="choice"><element name="a"><empty/></element></define>
                </grammar>
                """)
            .Add("ext.rng", "<element xmlns=\"http://relaxng.org/ns/structure/1.0\" name=\"ext\"><text/></element>");

        const string mainRng = """
            <grammar xmlns="http://relaxng.org/ns/structure/1.0">
              <include href="base.rng">
                <define name="body">
                  <element name="new">
                    <ref name="extra"/>
                    <externalRef href="ext.rng"/>
                  </element>
                </define>
              </include>
              <define name="extra" combine="choice"><element name="b"><empty/></element></define>
            </grammar>
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileXml(mainRng, new RelaxNgCompilationOptions { ResourceResolver = resolver });
        schema.Validate("<root><new><a/><ext>ok</ext></new></root>").IsValid.ShouldBeTrue();
        schema.Validate("<root><new><b/><ext>ok</ext></new></root>").IsValid.ShouldBeTrue();
        schema.Validate("<root><old/></root>").IsValid.ShouldBeFalse();

        // Compact include override + triple-quoted literal + \x{...} escape
        var rncResolver = new DictionaryRelaxNgResourceResolver()
            .Add("base.rnc", """
                start = element root { body }
                body = element old { empty }
                extra |= element a { empty }
                """)
            .Add("ext.rnc", "element ext { \"\\x{41}B\" | '''CD''' }");

        const string mainRnc = """
            include "base.rnc" {
              body = element new { extra, external "ext.rnc" }
            }
            extra |= element b { empty }
            """;

        RelaxNgSchema rncSchema = RelaxNgSchema.CompileCompact(mainRnc, new RelaxNgCompilationOptions { ResourceResolver = rncResolver });
        rncSchema.Validate("<root><new><a/><ext>AB</ext></new></root>").IsValid.ShouldBeTrue();
        rncSchema.Validate("<root><new><b/><ext>CD</ext></new></root>").IsValid.ShouldBeTrue();
        rncSchema.Validate("<root><old/></root>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void RecursiveGrammar_ValidatesNestedTree()
    {
        const string rnc = """
            start = node
            node = element node {
              attribute name { text },
              node*
            }
            """;

        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(rnc);
        schema.Validate("<node name=\"r\"><node name=\"c1\"><node name=\"gc\"/></node><node name=\"c2\"/></node>").IsValid.ShouldBeTrue();
        schema.Validate("<node name=\"r\"><node/></node>").IsValid.ShouldBeFalse();
    }

    [Test]
    public void DitaDefaultValueInfosetAnnotation_ReportsMissingDefaultsOnlyWhenEnabled()
    {
        const string ditaRnc = """
            namespace a = "http://relaxng.org/ns/compatibility/annotations/1.0"
            start = element topic {
              [ a:defaultValue = "- topic/topic " ] attribute class { text }?,
              [ a:defaultValue = "@props/audience" ] attribute specializations { text }?,
              element p {
                [ a:defaultValue = "- topic/p " ] attribute class { text }?,
                text
              }+
            }
            """;

        const string ditaRng = """
            <grammar xmlns="http://relaxng.org/ns/structure/1.0"
                     xmlns:a="http://relaxng.org/ns/compatibility/annotations/1.0">
              <start>
                <element name="topic">
                  <optional>
                    <attribute name="class" a:defaultValue="- topic/topic "><text/></attribute>
                  </optional>
                  <optional>
                    <attribute name="specializations" a:defaultValue="@props/audience"><text/></attribute>
                  </optional>
                  <oneOrMore>
                    <element name="p">
                      <optional>
                        <attribute name="class" a:defaultValue="- topic/p "><text/></attribute>
                      </optional>
                      <text/>
                    </element>
                  </oneOrMore>
                </element>
              </start>
            </grammar>
            """;

        const string doc = "<topic class=\"- topic/topic concept/concept \"><p>Hello DITA 2.0</p></topic>";

        foreach (RelaxNgSchema schema in new[] { RelaxNgSchema.CompileCompact(ditaRnc), RelaxNgSchema.CompileXml(ditaRng) })
        {
            RelaxNgValidationResult off = schema.Validate(doc);
            off.IsValid.ShouldBeTrue();
            off.DefaultedAttributes.ShouldBeEmpty();

            RelaxNgValidationResult on = schema.Validate(doc, new RelaxNgValidationOptions { CollectInfosetAnnotations = true });
            on.IsValid.ShouldBeTrue();
            on.DefaultedAttributes.Any(d => string.Equals(d.Path, "/topic[1]", StringComparison.Ordinal) && string.Equals(d.LocalName, "class", StringComparison.Ordinal)).ShouldBeFalse();
            on.DefaultedAttributes.Any(d => string.Equals(d.Path, "/topic[1]", StringComparison.Ordinal) && string.Equals(d.LocalName, "specializations", StringComparison.Ordinal) && string.Equals(d.Value, "@props/audience", StringComparison.Ordinal)).ShouldBeTrue();
            on.DefaultedAttributes.Any(d => string.Equals(d.Path, "/topic[1]/p[1]", StringComparison.Ordinal) && string.Equals(d.LocalName, "class", StringComparison.Ordinal) && string.Equals(d.Value, "- topic/p ", StringComparison.Ordinal)).ShouldBeTrue();
        }
    }

    [Test]
    public void AmbiguityDiagnostics_AreEmittedWhenEnabled()
    {
        const string ambiguousRnc = """
            start = element root {
              (element a { text } | element a { xsd:int })
            }
            """;

        RelaxNgSchema withWarn = RelaxNgSchema.CompileCompact(ambiguousRnc, new RelaxNgCompilationOptions { DetectAmbiguity = true });
        withWarn.CompileDiagnostics.Any(d => d.Severity == RelaxNgSeverity.Warning && d.ErrorCode == RelaxNgErrorCode.AmbiguousGrammar).ShouldBeTrue();
        withWarn.Validate("<root><a>hello</a></root>").IsValid.ShouldBeTrue();
        withWarn.Validate("<root><a>42</a></root>").IsValid.ShouldBeTrue();

        RelaxNgSchema withoutWarn = RelaxNgSchema.CompileCompact(ambiguousRnc, new RelaxNgCompilationOptions { DetectAmbiguity = false });
        withoutWarn.CompileDiagnostics.ShouldBeEmpty();
    }

    [Test]
    public async Task Streaming_SyncAndAsync_Stream_Reader_AndOneBytePipeReader_Match()
    {
        RelaxNgSchema schema = RelaxNgSchema.CompileCompact(OrderRnc);
        byte[] utf8 = Encoding.UTF8.GetBytes("<order xmlns=\"urn:test:order\" id=\"stream-1\"><customer>A<![CDATA[ & B]]></customer><total>12.34</total><item qty=\"3\">widget <em>pro</em></item></order>");

        // Span
        schema.Validate(utf8.AsSpan()).IsValid.ShouldBeTrue();

        // ref Utf8XmlReader
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true);
        schema.Validate(ref reader).IsValid.ShouldBeTrue();

        // Sync Stream
        using (var ms = new MemoryStream(utf8))
        {
            schema.Validate(ms).IsValid.ShouldBeTrue();
            ms.CanRead.ShouldBeTrue();
        }

        // Async Stream
        using (var ms = new MemoryStream(utf8))
        {
            RelaxNgValidationResult res = await schema.ValidateAsync(ms);
            res.IsValid.ShouldBeTrue();
            ms.CanRead.ShouldBeTrue();
        }

        // 1-byte chunked async PipeReader
        var pipe = new Pipe();
        Task writerTask = Task.Run(async () =>
        {
            for (int i = 0; i < utf8.Length; i++)
            {
                await pipe.Writer.WriteAsync(utf8.AsMemory(i, 1));
                await Task.Yield();
            }
            await pipe.Writer.CompleteAsync();
        });

        RelaxNgValidationResult pipeResult = await schema.ValidateAsync(pipe.Reader);
        await pipe.Reader.CompleteAsync();
        await writerTask;
        pipeResult.IsValid.ShouldBeTrue();
    }
}
