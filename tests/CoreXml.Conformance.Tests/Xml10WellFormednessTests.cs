using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using static CoreXml.TestSupport.ShouldlyTestExtensions;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Conformance.Tests;

/// <summary>
/// Spec-derived XML 1.0 well-formedness, character-reference, comment/PI/CDATA,
/// line-ending normalization (§2.11), and attribute-value normalization (§3.3.3)
/// conformance tests executed under both Fourth Edition and Fifth Edition.
/// </summary>
public sealed class Xml10WellFormednessTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    // Valid XML 1.0 documents
    [TestCase("<root />")]
    [TestCase("<root></root>")]
    [TestCase("<?xml version=\"1.0\"?><root />")]
    [TestCase("<?xml version='1.0' encoding='UTF-8' standalone='yes'?><root />")]
    [TestCase("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- prolog comment -->\n<?app-pi ok?>\n<root attr=\"a&amp;b&lt;c&gt;&quot;&apos;\">text<![CDATA[<raw>&'\"--]]>tail</root><!-- epilog -->")]
    [TestCase("<root>A&#65;&#x41;&#x1F600;&#x9;&#xA;&#xD;</root>")]
    [TestCase("<root a=\"1\" b='2'>hello</root>")]
    public void Valid_xml_10_documents_are_accepted_in_both_editions(string xml)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };

            using (var ms = new MemoryStream(utf8))
            using (CoreXmlReader r = options.CreateReader(ms))
            {
                while (r.Read()) { }
            }

            using (var sr = new StringReader(xml))
            using (CoreXmlReader r = options.CreateReader(sr))
            {
                while (r.Read()) { }
            }
        }
    }

    // Empty / prolog / root boundary errors
    [TestCase("")]
    [TestCase("   \t\r\n  ")]
    [TestCase("text before root<root />")]
    [TestCase("<root />text after root")]
    [TestCase("<a /><b />")]
    [TestCase("<root /><b />")]
    [TestCase(" <?xml version=\"1.0\"?><root />")]                         // Leading whitespace before XMLDecl
    [TestCase("<?xml encoding=\"UTF-8\" version=\"1.0\"?><root />")]       // Wrong attribute order in XMLDecl
    [TestCase("<?xml version=\"1.0\" standalone=\"maybe\"?><root />")]     // Invalid standalone value
    [TestCase("<?xml version=\"1.0\"?><?xml version=\"1.0\"?><root />")]   // Duplicate XMLDecl
    [TestCase("<?XML version=\"1.0\"?><root />")]                          // Uppercase XMLDecl
    // Tag / nesting / attribute well-formedness errors
    [TestCase("<root>")]
    [TestCase("<root></other>")]
    [TestCase("<Root></root>")]
    [TestCase("<root></root></root>")]
    [TestCase("<root a=\"1\" a=\"2\" />")]
    [TestCase("<root a=1 />")]
    [TestCase("<root a=\"x<y\" />")]
    [TestCase("<root a=\"x&y\" />")]
    [TestCase("<root>a & b</root>")]
    [TestCase("<root>a < b</root>")]
    [TestCase("<root>abc]]>def</root>")]                                   // ']]>' forbidden in text content (§2.4)
    // Comment, PI, and CDATA syntax errors
    [TestCase("<root><!-- bad -- comment --></root>")]                     // '--' forbidden inside comment (§2.5)
    [TestCase("<root><!-- trailing dash ---></root>")]                     // '--->' forbidden (§2.5)
    [TestCase("<root><!-- unclosed</root>")]
    [TestCase("<root><?pi unclosed</root>")]
    [TestCase("<root><![CDATA[unclosed</root>")]
    [TestCase("<![CDATA[outside]]><root />")]
    // Character reference & entity errors
    [TestCase("<root>&#0;</root>")]                                        // NUL char ref forbidden
    [TestCase("<root>&#x0;</root>")]
    [TestCase("<root>&#x1;</root>")]                                       // C0 control forbidden
    [TestCase("<root>&#x8;</root>")]
    [TestCase("<root>&#xB;</root>")]
    [TestCase("<root>&#xC;</root>")]
    [TestCase("<root>&#x1F;</root>")]
    [TestCase("<root>&#xD800;</root>")]                                    // Lone surrogate forbidden
    [TestCase("<root>&#xDFFF;</root>")]
    [TestCase("<root>&#xFFFE;</root>")]                                    // Non-character forbidden
    [TestCase("<root>&#xFFFF;</root>")]
    [TestCase("<root>&#x110000;</root>")]                                  // Beyond Unicode max
    [TestCase("<root>&#;</root>")]
    [TestCase("<root>&#x;</root>")]
    [TestCase("<root>&unknown;</root>")]
    [TestCase("<root>&lt</root>")]                                         // Missing semicolon
    public async Task Malformed_xml_10_documents_are_rejected_across_all_entry_points(string xml)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };

            // 1. CoreXmlReader (Stream)
            using (var ms = new MemoryStream(utf8))
            using (CoreXmlReader reader = options.CreateReader(ms))
            {
                ShouldThrowExact<XmlProcessingException>(() =>
                {
                    while (reader.Read()) { }
                });
            }

            // 2. CoreXmlReader (TextReader)
            using (var sr = new StringReader(xml))
            using (CoreXmlReader reader = options.CreateReader(sr))
            {
                ShouldThrowExact<XmlProcessingException>(() =>
                {
                    while (reader.Read()) { }
                });
            }

            // 3. Buffered UTF-8 XmlSerializer
            ShouldThrowExact<XmlProcessingException>(() =>
                Serializer.Deserialize<RootPayload>(utf8.AsSpan(), options));

            // 4. Buffered string XmlSerializer
            ShouldThrowExact<XmlProcessingException>(() =>
                Serializer.Deserialize<RootPayload>(xml, options));

            // 5. Streaming PipeReader XmlSerializer
            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(utf8);
            await pipe.Writer.CompleteAsync();
            await ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<RootPayload>(pipe.Reader, options));
            await pipe.Reader.CompleteAsync();
        }
    }

    [Test]
    public async Task Line_ending_normalization_converts_crlf_and_bare_cr_to_lf_in_both_editions()
    {
        // XML 1.0 §2.11: CRLF (#xD #xA) -> #xA, standalone CR (#xD) -> #xA.
        // NEL (#x85) is NOT a line break in XML 1.0 (only XML 1.1).
        const string rawXml = "<root>a\r\nb\rc\r\r\nd\u0085e</root>";
        const string expected = "a\nb\nc\n\nd\u0085e";
        byte[] utf8 = Encoding.UTF8.GetBytes(rawXml);

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };

            var fromSpan = Serializer.Deserialize<RootPayload>(utf8.AsSpan(), options);
            fromSpan.ShouldNotBeNull();
            fromSpan.Text.ShouldBe(expected);

            var fromString = Serializer.Deserialize<RootPayload>(rawXml, options);
            fromString.ShouldNotBeNull();
            fromString.Text.ShouldBe(expected);

            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(utf8);
            await pipe.Writer.CompleteAsync();
            var fromPipe = await Serializer.DeserializeAsync<RootPayload>(pipe.Reader, options);
            await pipe.Reader.CompleteAsync();
            fromPipe.ShouldNotBeNull();
            fromPipe.Text.ShouldBe(expected);
        }
    }

    [Test]
    public void Attribute_value_normalization_converts_literal_whitespace_but_preserves_char_refs()
    {
        // XML 1.0 §3.3.3: literal #x9, #xA, #xD, #xD#xA in attribute values become #x20;
        // character references &#x9;, &#xA;, &#xD; retain literal tab/LF/CR.
        const string xml = "<attrDoc literal=\"a\tb\rc\nd\r\ne\" refs=\"a&#x9;b&#xD;c&#xA;d\" />";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };

            var fromSpan = Serializer.Deserialize<AttrDoc>(utf8.AsSpan(), options);
            fromSpan.ShouldNotBeNull();
            fromSpan.Literal.ShouldBe("a b c d e");
            fromSpan.Refs.ShouldBe("a\tb\rc\nd");

            var fromString = Serializer.Deserialize<AttrDoc>(xml, options);
            fromString.ShouldNotBeNull();
            fromString.Literal.ShouldBe("a b c d e");
            fromString.Refs.ShouldBe("a\tb\rc\nd");
        }
    }

    [Test]
    public void Cdata_section_preserves_literal_markup_and_normalizes_line_endings()
    {
        const string xml = "<root><![CDATA[<tag a=\"1\">&amp;text\r\nline2\rline3]]></root>";
        const string expected = "<tag a=\"1\">&amp;text\nline2\nline3";

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };
            var doc = Serializer.Deserialize<RootPayload>(xml, options);
            doc.ShouldNotBeNull();
            doc.Text.ShouldBe(expected);
        }
    }

    [XmlRoot("root")]
    public sealed class RootPayload
    {
        [XmlText]
        public string? Text { get; set; }
    }

    [XmlRoot("attrDoc")]
    public sealed class AttrDoc
    {
        [XmlAttribute("literal")]
        public string Literal { get; set; } = string.Empty;

        [XmlAttribute("refs")]
        public string Refs { get; set; } = string.Empty;
    }
}
