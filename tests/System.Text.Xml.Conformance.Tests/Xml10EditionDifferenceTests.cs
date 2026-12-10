using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Conformance.Tests;

/// <summary>
/// Spec-derived XML 1.0 Fourth Edition vs. Fifth Edition conformance tests covering
/// normative NameStartChar / NameChar, QName, PI target, XML declaration, writer,
/// and serializer contract enforcement without external corpus dependencies.
/// </summary>
public sealed class Xml10EditionDifferenceTests
{
    private static readonly Xml10Edition[] BothEditions = [Xml10Edition.Fourth, Xml10Edition.Fifth];

    [Theory]
    // Allowed in both XML 1.0 4e and 5e
    [InlineData("Root", true, true)]
    [InlineData("_root-1.2", true, true)]
    [InlineData("Éléments", true, true)]
    [InlineData("A\u0300b", true, true)]        // Combining grave accent allowed as NameChar in both
    [InlineData("A\u00B7b", true, true)]        // Middle dot allowed as NameChar in both
    [InlineData("A\u0387b", true, true)]        // Ano teleia allowed as NameChar in both
    // Allowed ONLY in XML 1.0 Fifth Edition (rejected in Fourth Edition)
    [InlineData("\u0132Item", false, true)]     // LATIN CAPITAL LIGATURE IJ (5e NameStartChar)
    [InlineData("\u0133Item", false, true)]     // LATIN SMALL LIGATURE IJ (5e NameStartChar)
    [InlineData("\u037FItem", false, true)]     // GREEK CAPITAL LETTER YOT (5e NameStartChar)
    [InlineData("\u0387Item", false, true)]     // Ano teleia as NameStartChar (5e only)
    [InlineData("\u2C00Item", false, true)]     // GLAGOLITIC CAPITAL LETTER AZU (5e NameStartChar)
    [InlineData("\U00010000Item", false, true)] // LINEAR B SYLLABLE B008 A (astral 5e NameStartChar)
    [InlineData("\U00020000Item", false, true)] // CJK Extension B (astral 5e NameStartChar)
    [InlineData("Item\U00010000", false, true)] // Astral char as NameChar (5e only)
    [InlineData("\U000EFFF0Item", false, true)] // Upper 5e NameStartChar range (#x10000-#xEFFFF)
    [InlineData("\uFEFFItem", false, true)]     // Within #xFDF0-#xFFFD in XML 1.0 5e (forbidden in 4e)
    // Forbidden in BOTH Fourth Edition and Fifth Edition
    [InlineData("0Item", false, false)]         // Leading ASCII digit
    [InlineData("-Item", false, false)]         // Leading hyphen
    [InlineData(".Item", false, false)]         // Leading period
    [InlineData("\u0300Item", false, false)]    // Combining mark as NameStartChar
    [InlineData("\u037EItem", false, false)]    // Greek question mark (explicitly excluded in 5e)
    [InlineData("\u2000Item", false, false)]    // EN QUAD (excluded)
    [InlineData("\u200EItem", false, false)]    // LRM (excluded)
    [InlineData("\uFDD0Item", false, false)]    // Non-character gap #xFDD0-#xFDEF (excluded)
    [InlineData("\uFDEFItem", false, false)]    // Non-character gap #xFDD0-#xFDEF (excluded)
    [InlineData("Item\u2028", false, false)]    // Line separator
    [InlineData("Item\u2029", false, false)]    // Paragraph separator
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

    [Theory]
    [InlineData("p", "Item", true, true)]
    [InlineData("\u0132", "Item", false, true)]
    [InlineData("p", "\u0132Item", false, true)]
    [InlineData("\U00010000", "Item", false, true)]
    [InlineData("p", "\U00010000Item", false, true)]
    [InlineData("0p", "Item", false, false)]
    [InlineData("p", "0Item", false, false)]
    [InlineData("\u037E", "Item", false, false)]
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

    [Theory]
    [InlineData("target", true, true)]
    [InlineData("\u0132pi", false, true)]
    [InlineData("\U00010000pi", false, true)]
    [InlineData("xml", false, false)]
    [InlineData("XML", false, false)]
    [InlineData("XmL", false, false)]
    [InlineData("0pi", false, false)]
    [InlineData("a:b", false, false)] // Colons in PI targets are forbidden under Namespaces in XML 1.0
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

    [Theory]
    [InlineData("1.0", true, true)]
    [InlineData("1.1", false, true)]  // XML 1.0 5e [26] VersionNum ::= '1.' [0-9]+; rejected in 4e
    [InlineData("1.2", false, true)]
    [InlineData("1.99", false, true)]
    [InlineData("2.0", false, false)]
    [InlineData("0.9", false, false)]
    [InlineData("1.", false, false)]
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

    [Theory]
    [InlineData("ValidName", true, true)]
    [InlineData("\u0132FifthOnly", false, true)]
    [InlineData("\U00010000AstralName", false, true)]
    [InlineData("0BadStart", false, false)]
    [InlineData("\u037EBadChar", false, false)]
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
                Assert.Throws<ArgumentException>(() => writer.StartElement(elementName));
                continue;
            }

            writer.StartElement(elementName);
            writer.Text("ok");
            writer.EndElement();
            writer.Complete();

            string written = Encoding.UTF8.GetString(buffer.WrittenSpan);
            Assert.Equal($"<{elementName}>ok</{elementName}>", written);
        }
    }

    [Fact]
    public void Serializer_rejects_fifth_edition_only_contract_name_under_fourth_edition()
    {
        var dto = new AstralContract { Value = "hello" };

        var fifthOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth };
        string xml = Serializer.Serialize(dto, fifthOptions);
        Assert.Contains("\U00010000Node", xml, StringComparison.Ordinal);

        var roundTripped = Serializer.Deserialize<AstralContract>(xml, fifthOptions);
        Assert.NotNull(roundTripped);
        Assert.Equal("hello", roundTripped.Value);

        var fourthOptions = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        Assert.Throws<XmlProcessingException>(() => Serializer.Serialize(dto, fourthOptions));
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<AstralContract>(xml, fourthOptions));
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
            Assert.Throws<XmlProcessingException>(() =>
            {
                while (byteReader.Read()) { }
            });

            using var textReader = new StringReader(xml);
            using CoreXmlReader charReader = options.CreateReader(textReader);
            Assert.Throws<XmlProcessingException>(() =>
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
                Assert.NotNull(result);
            }
            else
            {
                await Assert.ThrowsAsync<XmlProcessingException>(async () =>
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
