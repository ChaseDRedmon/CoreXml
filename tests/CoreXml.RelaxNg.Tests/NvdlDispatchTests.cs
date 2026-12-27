using System.IO.Pipelines;
using System.Text;
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.RelaxNg.Tests;

public sealed class NvdlDispatchTests
{
    private const string XhtmlRng = """
        <grammar xmlns="http://relaxng.org/ns/structure/1.0" ns="http://www.w3.org/1999/xhtml">
          <start>
            <element name="html">
              <element name="head"><element name="title"><text/></element></element>
              <element name="body">
                <oneOrMore>
                  <choice>
                    <element name="p"><text/></element>
                    <element name="section">
                      <optional><attribute name="role"><text/></attribute></optional>
                      <zeroOrMore><element name="p"><text/></element></zeroOrMore>
                    </element>
                  </choice>
                </oneOrMore>
              </element>
            </element>
          </start>
        </grammar>
        """;

    private const string MathMlRnc = """
        default namespace = "http://www.w3.org/1998/Math/MathML"
        start = element math {
          element mi { text }+,
          element mo { text }*,
          element mn { xsd:int }*
        }
        """;

    private const string SvgXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   targetNamespace="http://www.w3.org/2000/svg"
                   xmlns:s="http://www.w3.org/2000/svg"
                   elementFormDefault="qualified">
          <xs:element name="svg">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="circle">
                  <xs:complexType>
                    <xs:attribute name="r" type="xs:positiveInteger" use="required"/>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string XliffSchematron = """
        <schema xmlns="http://purl.oclc.org/dsdl/schematron">
          <ns prefix="x" uri="urn:oasis:names:tc:xliff:document:2.0"/>
          <pattern id="p-xliff">
            <rule context="x:unit">
              <assert id="a-id-nonempty" test="string-length(@id) > 0">XLIFF unit @id must not be empty.</assert>
            </rule>
          </pattern>
        </schema>
        """;

    private const string EpubAttrRng = """
        <element xmlns="http://relaxng.org/ns/structure/1.0"
                 xmlns:nvdl="http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0"
                 ns="http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0"
                 name="attributes">
          <attribute name="type" ns="http://www.idpf.org/2007/ops">
            <choice>
              <value>chapter</value>
              <value>appendix</value>
            </choice>
          </attribute>
        </element>
        """;

    private const string CompoundNvdl = """
        <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0" startMode="root">
          <mode name="root">
            <namespace ns="http://www.w3.org/1999/xhtml">
              <validate schema="xhtml.rng" schemaType="http://relaxng.org/ns/structure/1.0" useMode="root"/>
            </namespace>
            <namespace ns="http://www.w3.org/1998/Math/MathML">
              <validate schema="mathml.rnc" schemaType="application/relax-ng-compact-syntax"/>
            </namespace>
            <namespace ns="http://www.w3.org/2000/svg">
              <validate schema="svg.xsd" schemaType="http://www.w3.org/2001/XMLSchema"/>
            </namespace>
            <namespace ns="urn:oasis:names:tc:xliff:document:2.0">
              <validate schema="xliff.sch" schemaType="http://purl.oclc.org/dsdl/schematron"/>
            </namespace>
            <namespace ns="http://www.idpf.org/2007/ops" match="attributes">
              <validate schema="epub-attrs.rng" schemaType="http://relaxng.org/ns/structure/1.0"/>
            </namespace>
            <namespace ns="urn:forbidden">
              <reject><message>Forbidden namespace encountered.</message></reject>
            </namespace>
            <namespace ns="urn:ignored">
              <allow/>
            </namespace>
            <namespace ns="urn:wrap">
              <unwrap/>
            </namespace>
          </mode>
        </rules>
        """;

    private static DictionaryRelaxNgResourceResolver CreateResolver() =>
        new DictionaryRelaxNgResourceResolver()
            .Add("xhtml.rng", XhtmlRng)
            .Add("mathml.rnc", MathMlRnc)
            .Add("svg.xsd", SvgXsd)
            .Add("xliff.sch", XliffSchematron)
            .Add("epub-attrs.rng", EpubAttrRng);

    [Test]
    public void CompoundDocument_DispatchesToRngRncXsdSchematron_Simultaneously()
    {
        NvdlSchema nvdl = NvdlSchema.Compile(CompoundNvdl, new NvdlCompilationOptions { ResourceResolver = CreateResolver() });
        const string doc = """
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:epub="http://www.idpf.org/2007/ops"
                  xmlns:m="http://www.w3.org/1998/Math/MathML"
                  xmlns:svg="http://www.w3.org/2000/svg"
                  xmlns:x="urn:oasis:names:tc:xliff:document:2.0">
              <head><title>Spec</title></head>
              <body>
                <section epub:type="chapter">
                  <p>Hello compound world</p>
                  <m:math><m:mi>x</m:mi><m:mo>=</m:mo><m:mn>42</m:mn></m:math>
                  <svg:svg><svg:circle r="10"/></svg:svg>
                  <x:unit id="u1"/>
                </section>
                <wrap xmlns="urn:wrap"><p xmlns="http://www.w3.org/1999/xhtml">Unwrapped paragraph</p></wrap>
                <note xmlns="urn:ignored">Allowed metadata</note>
              </body>
            </html>
            """;

        NvdlValidationResult result = NvdlDispatcher.Validate(nvdl, doc);
        result.IsValid.ShouldBeTrue(string.Join(" | ", result.Diagnostics));
        (result.SectionsValidated >= 6).ShouldBeTrue();
    }

    [Test]
    public void CompoundDocument_LocalizesErrorsAcrossAllFourValidatorsAndReject()
    {
        NvdlSchema nvdl = NvdlSchema.Compile(CompoundNvdl, new NvdlCompilationOptions { ResourceResolver = CreateResolver() });
        const string invalidDoc = """
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:epub="http://www.idpf.org/2007/ops"
                  xmlns:m="http://www.w3.org/1998/Math/MathML"
                  xmlns:svg="http://www.w3.org/2000/svg"
                  xmlns:x="urn:oasis:names:tc:xliff:document:2.0">
              <head><title>Bad</title></head>
              <body>
                <section epub:type="invalid-type">
                  <p>Text</p>
                  <m:math><m:mi>x</m:mi><m:mn>not-an-int</m:mn></m:math>
                  <svg:svg><svg:circle r="0"/></svg:svg>
                  <x:unit id=""/>
                  <bad xmlns="urn:forbidden"/>
                </section>
              </body>
            </html>
            """;

        NvdlValidationResult result = nvdl.Validate(invalidDoc);
        result.IsValid.ShouldBeFalse();
        result.Diagnostics.Any(d => d.ValidatorKind == NvdlValidatorKind.RelaxNgXml && string.Equals(d.NamespaceUri, "http://www.idpf.org/2007/ops", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => d.ValidatorKind == NvdlValidatorKind.RelaxNgCompact && string.Equals(d.NamespaceUri, "http://www.w3.org/1998/Math/MathML", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => d.ValidatorKind == NvdlValidatorKind.XmlSchema && string.Equals(d.NamespaceUri, "http://www.w3.org/2000/svg", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => d.ValidatorKind == NvdlValidatorKind.Schematron && string.Equals(d.NamespaceUri, "urn:oasis:names:tc:xliff:document:2.0", StringComparison.Ordinal)).ShouldBeTrue();
        result.Diagnostics.Any(d => d.ValidatorKind == NvdlValidatorKind.Builtin && string.Equals(d.NamespaceUri, "urn:forbidden", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Attach_AttachPlaceholder_AndContextUseMode_Work()
    {
        const string nvdlXml = """
            <rules xmlns="http://purl.oclc.org/dsdl/nvdl/ns/structure/1.0" startMode="mRoot">
              <mode name="mRoot">
                <namespace ns="urn:host">
                  <validate schemaType="http://relaxng.org/ns/structure/1.0">
                    <schema>
                      <element xmlns="http://relaxng.org/ns/structure/1.0"
                               xmlns:nvdl="http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0"
                               ns="urn:host"
                               name="root">
                        <element name="attached" ns="urn:att"><empty/></element>
                        <element name="placeholder" ns="http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0">
                          <attribute name="ns"><text/></attribute>
                          <attribute name="localName"><text/></attribute>
                        </element>
                        <element name="slot">
                          <element name="placeholder" ns="http://purl.oclc.org/dsdl/nvdl/ns/instance/1.0">
                            <attribute name="ns"><text/></attribute>
                            <attribute name="localName"><text/></attribute>
                          </element>
                        </element>
                      </element>
                    </schema>
                    <context path="root/slot" useMode="mStrict"/>
                  </validate>
                </namespace>
                <namespace ns="urn:att"><attach/></namespace>
                <namespace ns="urn:ext"><attachPlaceholder/></namespace>
              </mode>
              <mode name="mStrict">
                <namespace ns="urn:ext">
                  <attachPlaceholder/>
                  <reject/>
                </namespace>
              </mode>
            </rules>
            """;

        NvdlSchema nvdl = NvdlSchema.Compile(nvdlXml);
        const string okDoc = "<root xmlns=\"urn:host\"><attached xmlns=\"urn:att\"/><ext xmlns=\"urn:ext\"/><slot><ext xmlns=\"urn:ext\"/></slot></root>";
        NvdlValidationResult res = nvdl.Validate(okDoc);
        // ext under root/slot hits mStrict which rejects urn:ext
        res.IsValid.ShouldBeFalse();
        res.Diagnostics.Any(d => string.Equals(d.NamespaceUri, "urn:ext", StringComparison.Ordinal) && string.Equals(d.Code, "nvdl-reject", StringComparison.Ordinal) && d.Path.Contains("slot", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public async Task AsyncStreamAndPipeReader_ValidateCompoundDocument()
    {
        NvdlSchema nvdl = NvdlSchema.Compile(CompoundNvdl, new NvdlCompilationOptions { ResourceResolver = CreateResolver() });
        byte[] bytes = Encoding.UTF8.GetBytes("<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Async</title></head><body><p>ok</p><m:math xmlns:m=\"http://www.w3.org/1998/Math/MathML\"><m:mi>y</m:mi></m:math></body></html>");

        using (var ms = new MemoryStream(bytes))
        {
            NvdlValidationResult streamRes = await nvdl.ValidateAsync(ms);
            streamRes.IsValid.ShouldBeTrue();
        }

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes);
        await pipe.Writer.CompleteAsync();
        NvdlValidationResult pipeRes = await nvdl.ValidateAsync(pipe.Reader);
        await pipe.Reader.CompleteAsync();
        pipeRes.IsValid.ShouldBeTrue();
    }
}
