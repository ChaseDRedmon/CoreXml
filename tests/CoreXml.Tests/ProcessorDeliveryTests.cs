using System.Text;
using CoreXml;
using static CoreXml.Tests.DtdVerdictAssertions;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false)]
    [TestCase(true)]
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
            reader.DtdMetadata.ShouldBeNull();
            XmlDtdMetadata? metadata = null;
            var instructions = new List<(string, string)>();
            while (await Read())
            {
                if (reader.NodeType == CoreXmlNodeType.ProcessingInstruction)
                    instructions.Add((reader.Name, reader.Value));
                if (reader.NodeType != CoreXmlNodeType.DocumentType) continue;
                metadata.ShouldBeNull();
                reader.Value.ShouldBe(Subset.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
                int reads = stream.Reads + text.Reads;
                metadata = reader.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>();
                metadata.ProcessingInstructions.ShouldBe(ExpectedInstructions);
                reader.DtdMetadata.ShouldBeSameAs(metadata);
                (stream.Reads + text.Reads).ShouldBe(reads);
                ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<XmlDtdProcessingInstruction>)metadata.ProcessingInstructions).Clear());
            }
            instructions.ShouldBe(new[] { ("before", "top"), ("inside", "data"), ("after", "end") });
            reader.EOF.ShouldBeTrue(); reader.DtdMetadata.ShouldBeSameAs(metadata);
            reader.Close(); reader.DtdMetadata.ShouldBeNull();
            metadata!.ProcessingInstructions.ShouldBe(ExpectedInstructions);
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
        }
    }

    [Test]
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
            result.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>().ProcessingInstructions.ShouldBe(ExpectedInstructions);
            result.IsEntityUseComplete.ShouldBeTrue(); result.IsElementContentWhitespaceComplete.ShouldBeTrue();
            stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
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
    [TestCase(false)]
    [TestCase(true)]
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
            (await Read()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.DocumentType);
            reader.DtdMetadata.ShouldBeOfType<XmlDtdMetadata>().ProcessingInstructions.ShouldBeEmpty();
            (await Read()).ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.AttributeCount.ShouldBe(5);
            reader.GetAttribute("literal").ShouldBe("A B C D");
            reader.GetAttribute("escaped").ShouldBe("A\tB\nC\rD");
            reader.GetAttribute("expanded").ShouldBe("Aone twoB");
            reader.GetAttribute("tokens").ShouldBe("one two three");
            reader.MoveToAttribute("supplied").ShouldBeTrue(); reader.IsDefault.ShouldBeTrue();
            reader.Value.ShouldBe("A\rB"); reader.MoveToElement().ShouldBeTrue();
            var actual = new List<(CoreXmlNodeType, string, string)>();
            while (await Read()) actual.Add((reader.NodeType, reader.Name, reader.Value));
            actual.ShouldBe(new[]
            {
                (CoreXmlNodeType.Text, "", "A\nB\nC\rDone\ttwoE"),
                (CoreXmlNodeType.CDATA, "", "U\nV&#xD;"),
                (CoreXmlNodeType.ProcessingInstruction, "note", "data\n&#xD;"),
                (CoreXmlNodeType.Comment, "", " comment\n&#xD; "),
                (CoreXmlNodeType.EndElement, "r", "")
            });
            reader.EOF.ShouldBeTrue(); reader.Close(); stream.Disposals.ShouldBe(0); text.Disposals.ShouldBe(0);
        }
    }
    [TestCase(Xml10Edition.Fourth)]
    [TestCase(Xml10Edition.Fifth)]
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
            reader.Read().ShouldBeFalse();
            reader.EOF.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            reader.Close();
            stream.Disposals.ShouldBe(0);
            text.Disposals.ShouldBe(0);

            void Advance(CoreXmlNodeType type, string name, int depth, string language)
            {
                reader.Read().ShouldBeTrue();
                reader.NodeType.ShouldBe(type);
                reader.Name.ShouldBe(name);
                reader.Depth.ShouldBe(depth);
                reader.XmlLang.ShouldBe(language);
            }

            void LanguageAttribute(string value, bool isDefault)
            {
                reader.AttributeCount.ShouldBe(1);
                reader.GetAttribute("xml:lang").ShouldBe(value);
                reader.GetAttribute("lang", xmlNamespace).ShouldBe(value);
                reader.MoveToAttribute("xml:lang").ShouldBeTrue();
                reader.LocalName.ShouldBe("lang");
                reader.Prefix.ShouldBe("xml");
                reader.NamespaceURI.ShouldBe(xmlNamespace);
                reader.Value.ShouldBe(value);
                reader.IsDefault.ShouldBe(isDefault);
                reader.MoveToElement().ShouldBeTrue();
                reader.XmlLang.ShouldBe(value);
            }

            void NoLanguageAttribute()
            {
                reader.AttributeCount.ShouldBe(0);
                reader.GetAttribute("xml:lang").ShouldBeNull();
                reader.GetAttribute("lang", xmlNamespace).ShouldBeNull();
            }
        }
    }

    private static CoreXmlReader Open(XmlSerializerOptions options, Stream stream, TextReader text, bool bytes, bool events) =>
        bytes ? (events ? options.CreateEventReader(stream) : options.CreateReader(stream))
            : (events ? options.CreateEventReader(text) : options.CreateReader(text));
}
