using System.Globalization;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class LegalXmlCharacterCoverageTests
{
    // XML 1.0 Fourth and Fifth Editions, production [2] Char. Independent of
    // the library's classifier and Unicode name/category tables.
    private static readonly (int First, int Last)[] Ranges =
        [(0x9, 0xA), (0xD, 0xD), (0x20, 0xD7FF), (0xE000, 0xFFFD), (0x10000, 0x10FFFF)];

    public static IEnumerable<object[]> Routes()
    {
        foreach (var edition in new[] { Xml10Edition.Fourth, Xml10Edition.Fifth })
            foreach (string transport in new[] { "utf8", "utf16le", "utf16be", "decoded" })
                foreach (bool events in new[] { false, true })
                    yield return [edition, transport, events];
    }

    internal static IEnumerable<string> Blocks()
    {
        var block = new StringBuilder(8192);
        int count = 0;
        foreach (var (first, last) in Ranges)
            for (int scalar = first; scalar <= last; scalar++)
            {
                block.Append(char.ConvertFromUtf32(scalar));
                if (++count == 4096)
                {
                    yield return block.ToString();
                    block.Clear();
                    count = 0;
                }
            }
        if (count != 0) yield return block.ToString();
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public void Every_legal_scalar_is_delivered_in_literal_and_reference_contexts(
        Xml10Edition edition, string transport, bool events)
    {
        var options = new XmlSerializerOptions { XmlEdition = edition, MaxDepth = 2, MaxCharactersInDocument = 128 * 1024 };
        int blocks = 0, scalars = 0, units = 0;
        foreach (string value in Blocks())
        {
            var references = new StringBuilder();
            var literal = new StringBuilder();
            int offset = 0;
            foreach (Rune rune in value.EnumerateRunes())
            {
                references.Append(CultureInfo.InvariantCulture, $"&#x{rune.Value:X};");
                // CharData excludes literal '<' and '&'; CDATA delivers those
                // two characters literally without introducing markup.
                if (rune.Value is '<' or '&')
                    literal.Append("<![CDATA[").Append((char)rune.Value).Append("]]>");
                else
                    literal.Append(value.AsSpan(offset, rune.Utf16SequenceLength));
                offset += rune.Utf16SequenceLength;
                scalars++;
            }
            units += value.Length;
            string attribute = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace("\"", "&quot;");
            string declaration = transport is "utf16le" or "utf16be"
                ? "<?xml version=\"1.0\" encoding=\"UTF-16\"?>"
                : "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";
            // Ascending distinct scalars contain neither CRLF nor the CDATA
            // terminator; a separate small EOL control is in the first block.
            string xml = $"{declaration}<r a=\"{attribute}\" b=\"{references}\" q='\"'><l>{literal}</l><n>{references}</n>" +
                (blocks == 0 ? "<e>\r\n\r&#xD;</e>" : "") + "</r>";
            Assert.True(xml.Length <= options.MaxCharactersInDocument);
            if (string.Equals(transport, "decoded", StringComparison.Ordinal))
            {
                using var input = new StringReader(xml);
                using (CoreXmlReader reader = events ? options.CreateEventReader(input) : options.CreateReader(input))
                    Check(reader, value, blocks == 0);
                Assert.Equal(-1, input.Peek()); // Borrowed decoded input remains open.
            }
            else
            {
                Encoding encoding = transport switch
                {
                    "utf8" => new UTF8Encoding(false, true),
                    "utf16le" => new UnicodeEncoding(false, true, true),
                    "utf16be" => new UnicodeEncoding(true, true, true),
                    _ => throw new ArgumentOutOfRangeException(nameof(transport))
                };
                using var input = new MemoryStream(encoding.GetPreamble().Concat(encoding.GetBytes(xml)).ToArray());
                using (CoreXmlReader reader = events ? options.CreateEventReader(input) : options.CreateReader(input))
                    Check(reader, value, blocks == 0);
                Assert.True(input.CanRead);
            }
            blocks++;
        }
        Assert.Equal(272, blocks);
        Assert.Equal(1_112_033, scalars);
        Assert.Equal(2_160_609, units);
    }

    private static void Check(CoreXmlReader reader, string expected, bool eolControl)
    {
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal("r", reader.Name);
        Assert.Equal(expected.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' '), reader.GetAttribute("a"));
        Assert.Equal(expected, reader.GetAttribute("b"));
        Assert.Equal("\"", reader.GetAttribute("q"));
        Assert.Equal(expected.Replace('\r', '\n'), ReadContent(reader, "l"));
        Assert.Equal(expected, ReadContent(reader, "n"));
        if (eolControl) Assert.Equal("\n\n\r", ReadContent(reader, "e"));
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Equal("r", reader.Name);
        Assert.False(reader.Read());
        Assert.True(reader.EOF);
    }

    private static string ReadContent(CoreXmlReader reader, string name)
    {
        Assert.True(reader.Read());
        Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
        Assert.Equal(name, reader.Name);
        var content = new StringBuilder();
        while (reader.Read() && reader.NodeType != CoreXmlNodeType.EndElement)
        {
            Assert.True(reader.NodeType is CoreXmlNodeType.Text or CoreXmlNodeType.CDATA or
                CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace);
            content.Append(reader.Value);
        }
        Assert.Equal(CoreXmlNodeType.EndElement, reader.NodeType);
        Assert.Equal(name, reader.Name);
        return content.ToString();
    }
}
