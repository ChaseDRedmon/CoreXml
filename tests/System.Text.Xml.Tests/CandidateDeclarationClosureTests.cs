using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

// Ordinary finite grammar controls against the actual candidate, not backend adoption evidence.
public sealed class CandidateDeclarationClosureTests
{
    [Theory]
    [InlineData("version='1.0'", null, null)]
    [InlineData("version=\"1.0\" encoding='UTF-8'", "UTF-8", null)]
    [InlineData("version='1.0' standalone=\"no\"", null, false)]
    [InlineData("version=\"1.0\" encoding='UTF-8' standalone='yes'", "UTF-8", true)]
    public void Four_field_combinations_preserve_values_quotes_cursor_and_complete_EOF(
        string fields, string? encoding, bool? standalone)
    {
        foreach (string trailing in new[] { "", " \t\r\n" })
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            string declaration = "<?xml \t" + fields + trailing + "?>";
            using var text = new ShortText(declaration + "<r/>", chunk);
            using var stream = new ShortStream(declaration + "<r/>", chunk);
            using var reader = Open(text, stream, bytes);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.Equal("xml", reader.Name);
            Assert.Equal(fields, reader.Value);
            if (chunk == 1)
                Assert.Equal(declaration.Length, bytes ? stream.Position : text.CharactersRead);
            Assert.Equal("1.0", reader.GetAttribute("version"));
            Assert.Equal(encoding, reader.GetAttribute("encoding"));
            Assert.Equal(standalone, reader.Standalone);
            Assert.Equal(standalone is null ? null : standalone.Value ? "yes" : "no", reader.GetAttribute("standalone"));
            Assert.Equal(1 + (encoding is null ? 0 : 1) + (standalone is null ? 0 : 1), reader.AttributeCount);
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                int equals = fields.IndexOf(reader.Name, StringComparison.Ordinal) + reader.Name.Length;
                Assert.Equal(fields[equals + 1], reader.QuoteChar);
                Assert.True(reader.ReadAttributeValue());
                Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
                Assert.False(reader.ReadAttributeValue());
            }
            Assert.True(reader.MoveToElement());
            Assert.False(reader.EOF);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.Element, reader.NodeType);
            Assert.Equal("r", reader.Name);
            Assert.True(reader.IsEmptyElement);
            Assert.False(reader.Read());
            Assert.True(reader.EOF);
            Assert.Equal(CoreXmlReadState.EndOfFile, reader.ReadState);
        }
    }

    [Theory]
    [InlineData("<?xml version='1.0'?>")]
    [InlineData("<?xml version='1.0' encoding='UTF-8'?>")]
    [InlineData("<?xml version='1.0' standalone='no'?>")]
    [InlineData("<?xml version='1.0' encoding='UTF-8' standalone='yes' \t?>")]
    public void Every_viable_declaration_prefix_after_xml_target_is_truncated_before_commit(string declaration)
    {
        for (int length = 5; length < declaration.Length; length++)
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            string prefix = declaration[..length];
            using var text = new ShortText(prefix, chunk);
            using var stream = new ShortStream(prefix, chunk);
            using var reader = Open(text, stream, bytes);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.TruncatedToken, error.Code);
            Assert.Equal(1, error.Location.Line);
            Assert.Equal(length + 1, error.Location.Column);
            Assert.Null(reader.Standalone);
            AssertFailed(reader);
        }
    }

    [Theory]
    [InlineData("<?xml ", "encoding='UTF-8'?>", "Expected 'v'.")]
    [InlineData("<?xml version='1.0'", "encoding='UTF-8'?>", "Whitespace required between declaration attributes.")]
    [InlineData("<?xml version='1.0' ", "version='1.0'?>", "Expected '?'.")]
    [InlineData("<?xml version='1.0' encoding='UTF-8' ", "encoding='UTF-8'?>", "Expected '?'.")]
    [InlineData("<?xml version='1.0' standalone='no' ", "encoding='UTF-8'?>", "Expected '?'.")]
    [InlineData("<?xml version='1.0' encoding='UTF-8' standalone='yes' ", "extra='value'?>", "Expected '?'.")]
    [InlineData("<?xml version=1", ".0?>", "Quoted XML declaration value required.")]
    public void Impossible_fields_and_order_fail_at_the_established_grammar_cursor(
        string consumed, string remainder, string message)
    {
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ShortText(consumed + remainder + "<r/>", chunk);
            using var stream = new ShortStream(consumed + remainder + "<r/>", chunk);
            using var reader = Open(text, stream, bytes);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.MalformedDocument, error.Code);
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
            Assert.Equal(consumed.Length + 1, error.Location.Column);
            Assert.Null(reader.Standalone);
            AssertFailed(reader);
        }
    }

    [Theory]
    [InlineData("\r", "\n", 1)]
    [InlineData("\r\n", "\n", 1)]
    [InlineData("\r\r\n", "\n\n", 2)]
    public void XML_S_around_equals_and_fields_normalizes_Value_but_retains_physical_locations(
        string separator, string normalized, int lines)
    {
        string fields = "version" + separator + "=" + separator + "'1.0'" + separator
            + "encoding" + separator + "=" + separator + "\"UTF-8\"" + separator
            + "standalone" + separator + "=" + separator + "'yes'";
        string expected = "version" + normalized + "=" + normalized + "'1.0'" + normalized
            + "encoding" + normalized + "=" + normalized + "\"UTF-8\"" + normalized
            + "standalone" + normalized + "=" + normalized + "'yes'";
        string xml = "<?xml" + separator + fields + " \t" + separator + "?><r/>";
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ShortText(xml, chunk);
            using var stream = new ShortStream(xml, chunk);
            using var reader = Open(text, stream, bytes);
            Assert.True(reader.Read());
            Assert.Equal(expected, reader.Value);
            Assert.True(reader.Standalone);
            foreach (var (name, line) in new[] { ("version", 1 + lines), ("encoding", 1 + 4 * lines), ("standalone", 1 + 7 * lines) })
            {
                Assert.True(reader.MoveToAttribute(name));
                Assert.Equal(line, reader.LineNumber);
                Assert.Equal(1, reader.LinePosition);
            }
            reader.MoveToElement();
            Assert.Equal(1 + 10 * lines, reader.Input.Location.Line);
            Assert.Equal(3, reader.Input.Location.Column);
            Assert.True(reader.Read());
            Assert.Equal("r", reader.Name);
            Assert.False(reader.Read());
            Assert.True(reader.EOF);
        }
    }

    [Theory]
    [InlineData("SYSTEM 'ordinary.dtd'", true)]
    [InlineData("PUBLIC '-//Example//DTD Ordinary//EN' 'ordinary.dtd'", true)]
    [InlineData("SYSTEM ''", true)]
    [InlineData("PUBLIC '' ''", true)]
    [InlineData("SYSTEM 'ordinary.dtd'", false)]
    [InlineData("PUBLIC 'ordinary' 'ordinary.dtd'", false)]
    public void Complete_external_header_exposes_only_header_fact_and_leaves_delimiter_unconsumed(
        string header, bool close)
    {
        string prefix = "<!DOCTYPE r " + header + " \t";
        string xml = prefix + (close ? "><r/>" : "[ ]><r/>");
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ShortText(xml, chunk);
            using var stream = new ShortStream(xml, chunk);
            using var reader = Open(text, stream, bytes, dtd: true);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(ParserErrorCode.ExternalResource, error.Code);
            Assert.Equal(prefix.Length + 1, error.Location.Column);
            Assert.Equal(error.Location, reader.Input.Location);
            Assert.True(reader.HasExternalSubset);
            Assert.False(reader.CanResolveEntity);
            AssertFailed(reader);
        }
    }

    [Theory]
    [InlineData("PUBLIC", "TruncatedToken")]
    [InlineData("PUBLIC ", "TruncatedToken")]
    [InlineData("PUBLIC 'ordinary'", "TruncatedToken")]
    [InlineData("PUBLIC 'ordinary' ", "TruncatedToken")]
    [InlineData("PUBLIC 'ordinary' >", "MalformedSubset")]
    [InlineData("PUBLIC 'ordinary''ordinary.dtd'>", "MalformedSubset")]
    [InlineData("PUBLIC >", "MalformedSubset")]
    [InlineData("SYSTEM 'ordinary.dtd'", "TruncatedToken")]
    [InlineData("SYSTEM 'ordinary.dtd' extra>", "MalformedSubset")]
    public void Incomplete_or_malformed_external_headers_do_not_establish_external_metadata(
        string header, string code)
    {
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ShortText("<!DOCTYPE r " + header, chunk);
            using var stream = new ShortStream("<!DOCTYPE r " + header, chunk);
            using var reader = Open(text, stream, bytes, dtd: true);
            var error = Assert.Throws<ParserFailure>(() => reader.Read());
            Assert.Equal(Enum.Parse<ParserErrorCode>(code), error.Code);
            Assert.Null(reader.HasExternalSubset);
            AssertFailed(reader);
        }
    }

    private static CandidateXmlReader Open(TextReader text, Stream stream, bool bytes, bool dtd = false) => bytes
        ? new CandidateXmlReader(stream, allowDtd: dtd, bufferSize: 64, historicalExperimentalSemantics: true)
        : new CandidateXmlReader(text, allowDtd: dtd, bufferSize: 64, historicalExperimentalSemantics: true);

    private static void AssertFailed(CandidateXmlReader reader)
    {
        Assert.Null(reader.Dtd);
        Assert.Null(reader.UnresolvedReference);
        Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.Equal(0, reader.AttributeCount);
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.False(reader.EOF); // A fault at source exhaustion is not successful document EOF.
        Assert.False(reader.Read());
    }

    private sealed class ShortText(string xml, int chunk) : StringReader(xml)
    {
        internal long CharactersRead { get; private set; }
        public override int Read(char[] buffer, int index, int count)
        {
            int read = base.Read(buffer, index, Math.Min(chunk, count));
            CharactersRead += read;
            return read;
        }
    }

    private sealed class ShortStream(string xml, int chunk) : MemoryStream(Encoding.UTF8.GetBytes(xml), writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(chunk, count));
    }
}
