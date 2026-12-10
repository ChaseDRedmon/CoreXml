using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Conformance.Tests;

/// <summary>
/// Spec-derived XML 1.0 well-formedness, character-reference, comment/PI/CDATA,
/// line-ending normalization (§2.11), and attribute-value normalization (§3.3.3)
/// conformance tests executed under both Fourth Edition and Fifth Edition.
/// </summary>
public sealed class Xml10WellFormednessTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    [Theory]
    // Valid XML 1.0 documents
    [InlineData("<root />")]
    [InlineData("<root></root>")]
    [InlineData("<?xml version=\"1.0\"?><root />")]
    [InlineData("<?xml version='1.0' encoding='UTF-8' standalone='yes'?><root />")]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!-- prolog comment -->\n<?app-pi ok?>\n<root attr=\"a&amp;b&lt;c&gt;&quot;&apos;\">text<![CDATA[<raw>&'\"--]]>tail</root><!-- epilog -->")]
    [InlineData("<root>A&#65;&#x41;&#x1F600;&#x9;&#xA;&#xD;</root>")]
    [InlineData("<root a=\"1\" b='2'>hello</root>")]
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

    [Theory]
    // Empty / prolog / root boundary errors
    [InlineData("")]
    [InlineData("   \t\r\n  ")]
    [InlineData("text before root<root />")]
    [InlineData("<root />text after root")]
    [InlineData("<a /><b />")]
    [InlineData("<root /><b />")]
    [InlineData(" <?xml version=\"1.0\"?><root />")]                         // Leading whitespace before XMLDecl
    [InlineData("<?xml encoding=\"UTF-8\" version=\"1.0\"?><root />")]       // Wrong attribute order in XMLDecl
    [InlineData("<?xml version=\"1.0\" standalone=\"maybe\"?><root />")]     // Invalid standalone value
    [InlineData("<?xml version=\"1.0\"?><?xml version=\"1.0\"?><root />")]   // Duplicate XMLDecl
    [InlineData("<?XML version=\"1.0\"?><root />")]                          // Uppercase XMLDecl
    // Tag / nesting / attribute well-formedness errors
    [InlineData("<root>")]
    [InlineData("<root></other>")]
    [InlineData("<Root></root>")]
    [InlineData("<root></root></root>")]
    [InlineData("<root a=\"1\" a=\"2\" />")]
    [InlineData("<root a=1 />")]
    [InlineData("<root a=\"x<y\" />")]
    [InlineData("<root a=\"x&y\" />")]
    [InlineData("<root>a & b</root>")]
    [InlineData("<root>a < b</root>")]
    [InlineData("<root>abc]]>def</root>")]                                   // ']]>' forbidden in text content (§2.4)
    // Comment, PI, and CDATA syntax errors
    [InlineData("<root><!-- bad -- comment --></root>")]                     // '--' forbidden inside comment (§2.5)
    [InlineData("<root><!-- trailing dash ---></root>")]                     // '--->' forbidden (§2.5)
    [InlineData("<root><!-- unclosed</root>")]
    [InlineData("<root><?pi unclosed</root>")]
    [InlineData("<root><![CDATA[unclosed</root>")]
    [InlineData("<![CDATA[outside]]><root />")]
    // Character reference & entity errors
    [InlineData("<root>&#0;</root>")]                                        // NUL char ref forbidden
    [InlineData("<root>&#x0;</root>")]
    [InlineData("<root>&#x1;</root>")]                                       // C0 control forbidden
    [InlineData("<root>&#x8;</root>")]
    [InlineData("<root>&#xB;</root>")]
    [InlineData("<root>&#xC;</root>")]
    [InlineData("<root>&#x1F;</root>")]
    [InlineData("<root>&#xD800;</root>")]                                    // Lone surrogate forbidden
    [InlineData("<root>&#xDFFF;</root>")]
    [InlineData("<root>&#xFFFE;</root>")]                                    // Non-character forbidden
    [InlineData("<root>&#xFFFF;</root>")]
    [InlineData("<root>&#x110000;</root>")]                                  // Beyond Unicode max
    [InlineData("<root>&#;</root>")]
    [InlineData("<root>&#x;</root>")]
    [InlineData("<root>&unknown;</root>")]
    [InlineData("<root>&lt</root>")]                                         // Missing semicolon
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
                Assert.Throws<XmlProcessingException>(() =>
                {
                    while (reader.Read()) { }
                });
            }

            // 2. CoreXmlReader (TextReader)
            using (var sr = new StringReader(xml))
            using (CoreXmlReader reader = options.CreateReader(sr))
            {
                Assert.Throws<XmlProcessingException>(() =>
                {
                    while (reader.Read()) { }
                });
            }

            // 3. Buffered UTF-8 XmlSerializer
            Assert.Throws<XmlProcessingException>(() =>
                Serializer.Deserialize<RootPayload>(utf8.AsSpan(), options));

            // 4. Buffered string XmlSerializer
            Assert.Throws<XmlProcessingException>(() =>
                Serializer.Deserialize<RootPayload>(xml, options));

            // 5. Streaming PipeReader XmlSerializer
            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(utf8);
            await pipe.Writer.CompleteAsync();
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<RootPayload>(pipe.Reader, options));
            await pipe.Reader.CompleteAsync();
        }
    }

    [Fact]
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
            Assert.NotNull(fromSpan);
            Assert.Equal(expected, fromSpan.Text);

            var fromString = Serializer.Deserialize<RootPayload>(rawXml, options);
            Assert.NotNull(fromString);
            Assert.Equal(expected, fromString.Text);

            var pipe = new Pipe();
            await pipe.Writer.WriteAsync(utf8);
            await pipe.Writer.CompleteAsync();
            var fromPipe = await Serializer.DeserializeAsync<RootPayload>(pipe.Reader, options);
            await pipe.Reader.CompleteAsync();
            Assert.NotNull(fromPipe);
            Assert.Equal(expected, fromPipe.Text);
        }
    }

    [Fact]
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
            Assert.NotNull(fromSpan);
            Assert.Equal("a b c d e", fromSpan.Literal);
            Assert.Equal("a\tb\rc\nd", fromSpan.Refs);

            var fromString = Serializer.Deserialize<AttrDoc>(xml, options);
            Assert.NotNull(fromString);
            Assert.Equal("a b c d e", fromString.Literal);
            Assert.Equal("a\tb\rc\nd", fromString.Refs);
        }
    }

    [Fact]
    public void Cdata_section_preserves_literal_markup_and_normalizes_line_endings()
    {
        const string xml = "<root><![CDATA[<tag a=\"1\">&amp;text\r\nline2\rline3]]></root>";
        const string expected = "<tag a=\"1\">&amp;text\nline2\nline3";

        foreach (Xml10Edition edition in BothEditions)
        {
            var options = new XmlSerializerOptions { XmlEdition = edition };
            var doc = Serializer.Deserialize<RootPayload>(xml, options);
            Assert.NotNull(doc);
            Assert.Equal(expected, doc.Text);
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
