using System.Text;
using System.Text.Xml;
using Xunit;
using static SystemTextXml.Tests.P3InternalDtdValidationTests;

namespace SystemTextXml.Tests;

public sealed class ProcessorDeliveryTests
{
    // Only actual recognized PIs are delivered. Stored, unused EntityValue text is not a PI event.
    private const string Subset = "\r\n<?first   one\r\n two\rthree  ?>\n<?empty?>\n" +
        "<!ENTITY % p '<?included p-data?>'>\n%p;\n%p;\n" +
        "<!ENTITY unused '<?not-an-event ignored?>'>\n<!ELEMENT r (#PCDATA)>\n<?last tail?>\n";
    private const string PiDocument = "<?before top?>\r\n<!DOCTYPE r [" + Subset + "]>" +
        "<r><?inside data?>ordinary</r><?after end?>";
    private static readonly XmlDtdProcessingInstruction[] ExpectedInstructions =
    [
        new("first", "one\n two\nthree  ", "", 3, 1),
        new("empty", "", "", 6, 1),
        new("included", "p-data", "", 7, 15),
        new("included", "p-data", "", 7, 15),
        new("last", "tail", "", 12, 1)
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Readers_deliver_DTD_instructions_once_in_scan_order_and_keep_document_PIs_as_events(bool asynchronous)
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(PiDocument), cap);
            using var text = new BorrowedText(PiDocument, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = Open(options, stream, text, bytes, events);
            Task<bool> Read() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
            Assert.Null(reader.DtdMetadata);
            XmlDtdMetadata? metadata = null;
            var instructions = new List<(string, string)>();
            while (await Read())
            {
                if (reader.NodeType == CoreXmlNodeType.ProcessingInstruction)
                    instructions.Add((reader.Name, reader.Value));
                if (reader.NodeType != CoreXmlNodeType.DocumentType) continue;
                Assert.Null(metadata);
                Assert.Equal(Subset.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), reader.Value);
                int reads = stream.Reads + text.Reads;
                metadata = Assert.IsType<XmlDtdMetadata>(reader.DtdMetadata);
                Assert.Equal(ExpectedInstructions, metadata.ProcessingInstructions);
                Assert.Same(metadata, reader.DtdMetadata);
                Assert.Equal(reads, stream.Reads + text.Reads);
                Assert.Throws<NotSupportedException>(() => ((IList<XmlDtdProcessingInstruction>)metadata.ProcessingInstructions).Clear());
            }
            Assert.Equal(new[] { ("before", "top"), ("inside", "data"), ("after", "end") }, instructions);
            Assert.True(reader.EOF); Assert.Same(metadata, reader.DtdMetadata);
            reader.Close(); Assert.Null(reader.DtdMetadata);
            Assert.Equal(ExpectedInstructions, metadata!.ProcessingInstructions);
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    [Fact]
    public void Validator_returns_the_same_actual_DTD_instructions_without_adding_reader_events()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(PiDocument), cap);
            using var text = new BorrowedText(PiDocument, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            var result = bytes ? options.ValidateInternalDtd(stream) : options.ValidateInternalDtd(text);
            AssertVerdict(result, null);
            Assert.Equal(ExpectedInstructions, Assert.IsType<XmlDtdMetadata>(result.DtdMetadata).ProcessingInstructions);
            Assert.True(result.IsEntityUseComplete); Assert.True(result.IsElementContentWhitespaceComplete);
            Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    // §§2.11, 3.3.3 and 4.5: physical EOLs, direct character references and
    // characters in an actual internal replacement are distinct normalization roles.
    private const string NormalizationDocument = "<!DOCTYPE r [<!ELEMENT r (#PCDATA)>" +
        "<!ENTITY word 'one&#x9;two'>" +
        "<!ATTLIST r literal CDATA #IMPLIED escaped CDATA #IMPLIED expanded CDATA #IMPLIED " +
        "tokens NMTOKENS #IMPLIED supplied CDATA 'A&#xD;B'>]>" +
        "<r literal='A\tB\r\nC\rD' escaped='A&#x9;B&#xA;C&#xD;D' expanded='A&word;B' tokens=' one\t two\r\n three '>" +
        "A\r\nB\rC&#xD;D&word;E<![CDATA[U\r\nV&#xD;]]><?note data\r\n&#xD;?><!-- comment\r&#xD; --></r>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Public_reader_normalizes_by_context_without_rescanning_reference_text(bool asynchronous)
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        foreach (int cap in new[] { int.MaxValue, 1 })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(NormalizationDocument), cap);
            using var text = new BorrowedText(NormalizationDocument, cap);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = Open(options, stream, text, bytes, events);
            Task<bool> Read() => asynchronous ? reader.ReadAsync() : Task.FromResult(reader.Read());
            Assert.True(await Read()); Assert.Equal(CoreXmlNodeType.DocumentType, reader.NodeType);
            Assert.Empty(Assert.IsType<XmlDtdMetadata>(reader.DtdMetadata).ProcessingInstructions);
            Assert.True(await Read()); Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal(5, reader.AttributeCount);
            Assert.Equal("A B C D", reader.GetAttribute("literal"));
            Assert.Equal("A\tB\nC\rD", reader.GetAttribute("escaped"));
            Assert.Equal("Aone twoB", reader.GetAttribute("expanded"));
            Assert.Equal("one two three", reader.GetAttribute("tokens"));
            Assert.True(reader.MoveToAttribute("supplied")); Assert.True(reader.IsDefault);
            Assert.Equal("A\rB", reader.Value); Assert.True(reader.MoveToElement());
            var actual = new List<(CoreXmlNodeType, string, string)>();
            while (await Read()) actual.Add((reader.NodeType, reader.Name, reader.Value));
            Assert.Equal(new[]
            {
                (CoreXmlNodeType.Text, "", "A\nB\nC\rDone\ttwoE"),
                (CoreXmlNodeType.CDATA, "", "U\nV&#xD;"),
                (CoreXmlNodeType.ProcessingInstruction, "note", "data\n&#xD;"),
                (CoreXmlNodeType.Comment, "", " comment\n&#xD; "),
                (CoreXmlNodeType.EndElement, "r", "")
            }, actual);
            Assert.True(reader.EOF); reader.Close(); Assert.Equal(0, stream.Disposals); Assert.Equal(0, text.Disposals);
        }
    }

    // XML 1.0 Fourth/Fifth §§2.12, 3.3.2: supplied defaults participate in
    // language scope; the empty value cancels inheritance, not attribute identity.
    [Theory]
    [InlineData(Xml10Edition.Fourth)]
    [InlineData(Xml10Edition.Fifth)]
    public void Defaulted_empty_language_cancels_inheritance_and_restores_parent_scope(Xml10Edition edition)
    {
        const string document = "<!DOCTYPE r [<!ELEMENT r (c,c,after)>" +
            "<!ELEMENT c (leaf)><!ELEMENT leaf EMPTY><!ELEMENT after EMPTY>" +
            "<!ATTLIST r xml:lang CDATA 'en'><!ATTLIST c xml:lang CDATA ''>]>" +
            "<r><c><leaf/></c><c xml:lang='fr'><leaf/></c><after/></r>";
        const string xmlNamespace = "http://www.w3.org/XML/1998/namespace";
        foreach (bool bytes in new[] { false, true })
        foreach (bool events in new[] { false, true })
        {
            using var stream = new BorrowedStream(Encoding.UTF8.GetBytes(document), 1);
            using var text = new BorrowedText(document, 1);
            var options = new XmlSerializerOptions { AllowDtd = true, XmlEdition = edition };
            using var reader = Open(options, stream, text, bytes, events);
            Advance(CoreXmlNodeType.DocumentType, "r", 0, "");
            Advance(CoreXmlNodeType.Element, "r", 0, "en");
            LanguageAttribute("en", true);
            Advance(CoreXmlNodeType.Element, "c", 1, "");
            LanguageAttribute("", true);
            Advance(CoreXmlNodeType.Element, "leaf", 2, "");
            NoLanguageAttribute();
            Advance(CoreXmlNodeType.EndElement, "c", 1, "");
            Advance(CoreXmlNodeType.Element, "c", 1, "fr");
            LanguageAttribute("fr", false);
            Advance(CoreXmlNodeType.Element, "leaf", 2, "fr");
            NoLanguageAttribute();
            Advance(CoreXmlNodeType.EndElement, "c", 1, "fr");
            Advance(CoreXmlNodeType.Element, "after", 1, "en");
            NoLanguageAttribute();
            Advance(CoreXmlNodeType.EndElement, "r", 0, "en");
            Assert.False(reader.Read());
            Assert.True(reader.EOF);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
            reader.Close();
            Assert.Equal(0, stream.Disposals);
            Assert.Equal(0, text.Disposals);

            void Advance(CoreXmlNodeType type, string name, int depth, string language)
            {
                Assert.True(reader.Read());
                Assert.Equal(type, reader.NodeType);
                Assert.Equal(name, reader.Name);
                Assert.Equal(depth, reader.Depth);
                Assert.Equal(language, reader.XmlLang);
            }

            void LanguageAttribute(string value, bool isDefault)
            {
                Assert.Equal(1, reader.AttributeCount);
                Assert.Equal(value, reader.GetAttribute("xml:lang"));
                Assert.Equal(value, reader.GetAttribute("lang", xmlNamespace));
                Assert.True(reader.MoveToAttribute("xml:lang"));
                Assert.Equal("lang", reader.LocalName);
                Assert.Equal("xml", reader.Prefix);
                Assert.Equal(xmlNamespace, reader.NamespaceURI);
                Assert.Equal(value, reader.Value);
                Assert.Equal(isDefault, reader.IsDefault);
                Assert.True(reader.MoveToElement());
                Assert.Equal(value, reader.XmlLang);
            }

            void NoLanguageAttribute()
            {
                Assert.Equal(0, reader.AttributeCount);
                Assert.Null(reader.GetAttribute("xml:lang"));
                Assert.Null(reader.GetAttribute("lang", xmlNamespace));
            }
        }
    }

    private static CoreXmlReader Open(XmlSerializerOptions options, Stream stream, TextReader text, bool bytes, bool events) =>
        bytes ? (events ? options.CreateEventReader(stream) : options.CreateReader(stream))
            : (events ? options.CreateEventReader(text) : options.CreateReader(text));
}
