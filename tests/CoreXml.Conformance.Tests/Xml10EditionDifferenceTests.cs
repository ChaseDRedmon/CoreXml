using System.Buffers;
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
/// Spec-derived XML 1.0 Fourth Edition vs. Fifth Edition conformance tests covering
/// normative NameStartChar / NameChar, QName, PI target, XML declaration, writer,
/// and serializer contract enforcement without external corpus dependencies.
/// </summary>
public sealed class Xml10EditionDifferenceTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    [TestCase("Root", true, true)]
    [TestCase("_root-1.2", true, true)]
    [TestCase("Éléments", true, true)]
    [TestCase("A\u0300b", true, true)]        // Combining grave accent allowed as NameChar in both
    [TestCase("A\u00B7b", true, true)]        // Middle dot allowed as NameChar in both
    [TestCase("A\u0387b", true, true)]        // Ano teleia allowed as NameChar in both
    // Allowed ONLY in XML 1.0 Fifth Edition (rejected in Fourth Edition)
    [TestCase("\u0132Item", false, true)]     // LATIN CAPITAL LIGATURE IJ (5e NameStartChar)
    [TestCase("\u0133Item", false, true)]     // LATIN SMALL LIGATURE IJ (5e NameStartChar)
    [TestCase("\u037FItem", false, true)]     // GREEK CAPITAL LETTER YOT (5e NameStartChar)
    [TestCase("\u0387Item", false, true)]     // Ano teleia as NameStartChar (5e only)
    [TestCase("\u2C00Item", false, true)]     // GLAGOLITIC CAPITAL LETTER AZU (5e NameStartChar)
    [TestCase("\U00010000Item", false, true)] // LINEAR B SYLLABLE B008 A (astral 5e NameStartChar)
    [TestCase("\U00020000Item", false, true)] // CJK Extension B (astral 5e NameStartChar)
    [TestCase("Item\U00010000", false, true)] // Astral char as NameChar (5e only)
    [TestCase("\U000EFFF0Item", false, true)] // Upper 5e NameStartChar range (#x10000-#xEFFFF)
    [TestCase("\uFEFFItem", false, true)]     // Within #xFDF0-#xFFFD in XML 1.0 5e (forbidden in 4e)
    // Forbidden in BOTH Fourth Edition and Fifth Edition
    [TestCase("0Item", false, false)]         // Leading ASCII digit
    [TestCase("-Item", false, false)]         // Leading hyphen
    [TestCase(".Item", false, false)]         // Leading period
    [TestCase("\u0300Item", false, false)]    // Combining mark as NameStartChar
    [TestCase("\u037EItem", false, false)]    // Greek question mark (explicitly excluded in 5e)
    [TestCase("\u2000Item", false, false)]    // EN QUAD (excluded)
    [TestCase("\u200EItem", false, false)]    // LRM (excluded)
    [TestCase("\uFDD0Item", false, false)]    // Non-character gap #xFDD0-#xFDEF (excluded)
    [TestCase("\uFDEFItem", false, false)]    // Non-character gap #xFDD0-#xFDEF (excluded)
    [TestCase("Item\u2028", false, false)]    // Line separator
    [TestCase("Item\u2029", false, false)]    // Paragraph separator
    public async Task Element_and_attribute_names_enforce_fourth_vs_fifth_edition_rules(
        string name, bool validInFourth, bool validInFifth)
    {
        string elementXml = $"<{name}>ok</{name}>";
        string attributeXml = $"<doc {name}=\"v\" />";

        foreach (Xml10Edition edition in BothEditions)
        {
            bool expectedValid = edition == Xml10Edition.Fourth ? validInFourth : validInFifth;
            var options = new XmlSerializerOptions { XmlEdition = edition };

            AssertReaderOutcome(elementXml, options, expectedValid);
            AssertReaderOutcome(attributeXml, options, expectedValid);
            await AssertPipeReaderOutcomeAsync(Encoding.UTF8.GetBytes($"<root><{name}>ok</{name}></root>"), options, expectedValid);
            await AssertPipeReaderOutcomeAsync(Encoding.UTF8.GetBytes($"<root {name}=\"v\" />"), options, expectedValid);
        }
    }

    [TestCase("p", "Item", true, true)]
    [TestCase("\u0132", "Item", false, true)]
    [TestCase("p", "\u0132Item", false, true)]
    [TestCase("\U00010000", "Item", false, true)]
    [TestCase("p", "\U00010000Item", false, true)]
    [TestCase("0p", "Item", false, false)]
    [TestCase("p", "0Item", false, false)]
    [TestCase("\u037E", "Item", false, false)]
    public void Namespace_prefixed_QNames_enforce_edition_on_both_prefix_and_local_name(
        string prefix, string local, bool validInFourth, bool validInFifth)
    {
        string xml = $"<{prefix}:{local} xmlns:{prefix}=\"urn:conformance\" {prefix}:a=\"1\">v</{prefix}:{local}>";
        foreach (Xml10Edition edition in BothEditions)
        {
            bool expectedValid = edition == Xml10Edition.Fourth ? validInFourth : validInFifth;
            AssertReaderOutcome(xml, new XmlSerializerOptions { XmlEdition = edition }, expectedValid);
        }
    }

    [TestCase("target", true, true)]
    [TestCase("\u0132pi", false, true)]
    [TestCase("\U00010000pi", false, true)]
    [TestCase("xml", false, false)]
    [TestCase("XML", false, false)]
    [TestCase("XmL", false, false)]
    [TestCase("0pi", false, false)]
    [TestCase("a:b", false, false)] // Colons in PI targets are forbidden under Namespaces in XML 1.0
    public void Processing_instruction_targets_enforce_edition_and_xml_reservation(
        string target, bool validInFourth, bool validInFifth)
    {
        string xml = $"<root><?{target} data?></root>";
        foreach (Xml10Edition edition in BothEditions)
        {
            bool expectedValid = edition == Xml10Edition.Fourth ? validInFourth : validInFifth;
            AssertReaderOutcome(xml, new XmlSerializerOptions { XmlEdition = edition }, expectedValid);
        }
    }

    [TestCase("1.0", true, true)]
    [TestCase("1.1", false, true)]  // XML 1.0 5e [26] VersionNum ::= '1.' [0-9]+; rejected in 4e
    [TestCase("1.2", false, true)]
    [TestCase("1.99", false, true)]
    [TestCase("2.0", false, false)]
    [TestCase("0.9", false, false)]
    [TestCase("1.", false, false)]
    public void Xml_declaration_version_enforces_fourth_vs_fifth_edition_rules(
        string version, bool validInFourth, bool validInFifth)
    {
        string xml = $"<?xml version=\"{version}\" encoding=\"UTF-8\"?><root />";
        foreach (Xml10Edition edition in BothEditions)
        {
            bool expectedValid = edition == Xml10Edition.Fourth ? validInFourth : validInFifth;
            AssertReaderOutcome(xml, new XmlSerializerOptions { XmlEdition = edition }, expectedValid);
        }
    }

    [TestCase("ValidName", true, true)]
    [TestCase("\u0132FifthOnly", false, true)]
    [TestCase("\U00010000AstralName", false, true)]
    [TestCase("0BadStart", false, false)]
    [TestCase("\u037EBadChar", false, false)]
    public void Utf8XmlWriter_enforces_fourth_vs_fifth_edition_names(
        string elementName, bool validInFourth, bool validInFifth)
    {
        foreach (Xml10Edition edition in BothEditions)
        {
            bool expectedValid = edition == Xml10Edition.Fourth ? validInFourth : validInFifth;
            var buffer = new ArrayBufferWriter<byte>();
            var writer = new Utf8XmlWriter(buffer, edition, maxDepth: 64, maxNameLength: 1024, maxAttributes: 64, maxDocumentBytes: 1024 * 1024);

            if (!expectedValid)
            {
                ShouldThrowExact<ArgumentException>(() => writer.StartElement(elementName));
                continue;
            }

            writer.StartElement(elementName);
            writer.Text("ok");
            writer.EndElement();
            writer.Complete();

            string written = Encoding.UTF8.GetString(buffer.WrittenSpan);
            written.ShouldBe($"<{elementName}>ok</{elementName}>");
        }
    }

    [Test]
    public void Serializer_rejects_fifth_edition_only_contract_name_under_fourth_edition()
    {
        var dto = new AstralContract { Value = "hello" };

        var fifthOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth };
        string xml = Serializer.Serialize(dto, fifthOptions);
        xml.ShouldContain("\U00010000Node", Case.Sensitive);

        var roundTripped = Serializer.Deserialize<AstralContract>(xml, fifthOptions);
        roundTripped.ShouldNotBeNull();
        roundTripped.Value.ShouldBe("hello");

        var fourthOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(dto, fourthOptions));
        ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<AstralContract>(xml, fourthOptions));
    }

    private static void AssertReaderOutcome(string xml, XmlSerializerOptions options, bool expectedValid)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        if (expectedValid)
        {
            using var stream = new MemoryStream(utf8);
            using CoreXmlReader byteReader = options.CreateReader(stream);
            while (byteReader.Read()) { }

            using var textReader = new StringReader(xml);
            using CoreXmlReader charReader = options.CreateReader(textReader);
            while (charReader.Read()) { }
        }
        else
        {
            using var stream = new MemoryStream(utf8);
            using CoreXmlReader byteReader = options.CreateReader(stream);
            ShouldThrowExact<XmlProcessingException>(() =>
            {
                while (byteReader.Read()) { }
            });

            using var textReader = new StringReader(xml);
            using CoreXmlReader charReader = options.CreateReader(textReader);
            ShouldThrowExact<XmlProcessingException>(() =>
            {
                while (charReader.Read()) { }
            });
        }
    }

    private static async Task AssertPipeReaderOutcomeAsync(byte[] utf8, XmlSerializerOptions options, bool expectedValid)
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(utf8);
        await pipe.Writer.CompleteAsync();

        try
        {
            if (expectedValid)
            {
                DummyElement? result = await Serializer.DeserializeAsync<DummyElement>(pipe.Reader, options);
                result.ShouldNotBeNull();
            }
            else
            {
                await ShouldThrowExactAsync<XmlProcessingException>(async () =>
                    await Serializer.DeserializeAsync<DummyElement>(pipe.Reader, options));
            }
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
        }
    }

    [XmlRoot("\U00010000Node")]
    public sealed class AstralContract
    {
        [XmlElement("Val")]
        public string Value { get; set; } = string.Empty;
    }

    [XmlRoot("root")]
    public sealed class DummyElement
    {
        [XmlText]
        public string? Text { get; set; }
    }
}
