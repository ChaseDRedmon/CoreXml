using System.Text;
using CoreXml.Internal.Reader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Ordinary finite grammar controls against the actual candidate, not backend adoption evidence.
public sealed class CandidateDeclarationClosureTests
{
    [TestCase("version='1.0'",null,null)]
    [TestCase("version=\"1.0\" encoding='UTF-8'","UTF-8",null)]
    [TestCase("version='1.0' standalone=\"no\"",null,false)]
    [TestCase("version=\"1.0\" encoding='UTF-8' standalone='yes'","UTF-8",true)]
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
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            reader.Name.ShouldBe("xml");
            reader.Value.ShouldBe(fields);
            if (chunk == 1)
                (bytes ? stream.Position : text.CharactersRead).ShouldBe(declaration.Length);
            reader.GetAttribute("version").ShouldBe("1.0");
            reader.GetAttribute("encoding").ShouldBe(encoding);
            reader.Standalone.ShouldBe(standalone);
            reader.GetAttribute("standalone").ShouldBe(standalone is null ? null : standalone.Value ? "yes" : "no");
            reader.AttributeCount.ShouldBe(1 + (encoding is null ? 0 : 1) + (standalone is null ? 0 : 1));
            for (int i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                int equals = fields.IndexOf(reader.Name, StringComparison.Ordinal) + reader.Name.Length;
                reader.QuoteChar.ShouldBe(fields[equals + 1]);
                reader.ReadAttributeValue().ShouldBeTrue();
                reader.NodeType.ShouldBe(CoreXmlNodeType.Text);
                reader.ReadAttributeValue().ShouldBeFalse();
            }
            reader.MoveToElement().ShouldBeTrue();
            reader.EOF.ShouldBeFalse();
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.Element);
            reader.Name.ShouldBe("r");
            reader.IsEmptyElement.ShouldBeTrue();
            reader.Read().ShouldBeFalse();
            reader.EOF.ShouldBeTrue();
            reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
        }
    }
    [TestCase("<?xml version='1.0'?>")]
    [TestCase("<?xml version='1.0' encoding='UTF-8'?>")]
    [TestCase("<?xml version='1.0' standalone='no'?>")]
    [TestCase("<?xml version='1.0' encoding='UTF-8' standalone='yes' \t?>")]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.TruncatedToken);
            error.Location.Line.ShouldBe(1);
            error.Location.Column.ShouldBe(length + 1);
            reader.Standalone.ShouldBeNull();
            AssertFailed(reader);
        }
    }
    [TestCase("<?xml ","encoding='UTF-8'?>","Expected 'v'.")]
    [TestCase("<?xml version='1.0'","encoding='UTF-8'?>","Whitespace required between declaration attributes.")]
    [TestCase("<?xml version='1.0' ","version='1.0'?>","Expected '?'.")]
    [TestCase("<?xml version='1.0' encoding='UTF-8' ","encoding='UTF-8'?>","Expected '?'.")]
    [TestCase("<?xml version='1.0' standalone='no' ","encoding='UTF-8'?>","Expected '?'.")]
    [TestCase("<?xml version='1.0' encoding='UTF-8' standalone='yes' ","extra='value'?>","Expected '?'.")]
    [TestCase("<?xml version=1",".0?>","Quoted XML declaration value required.")]
    public void Impossible_fields_and_order_fail_at_the_established_grammar_cursor(
        string consumed, string remainder, string message)
    {
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ShortText(consumed + remainder + "<r/>", chunk);
            using var stream = new ShortStream(consumed + remainder + "<r/>", chunk);
            using var reader = Open(text, stream, bytes);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.MalformedDocument);
            error.Message.ShouldContain(message,Shouldly.Case.Sensitive);
            error.Location.Column.ShouldBe(consumed.Length + 1);
            reader.Standalone.ShouldBeNull();
            AssertFailed(reader);
        }
    }
    [TestCase("\r","\n",1)]
    [TestCase("\r\n","\n",1)]
    [TestCase("\r\r\n","\n\n",2)]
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
            reader.Read().ShouldBeTrue();
            reader.Value.ShouldBe(expected);
            reader.Standalone.ShouldBe(true);
            foreach (var (name, line) in new[] { ("version", 1 + lines), ("encoding", 1 + 4 * lines), ("standalone", 1 + 7 * lines) })
            {
                reader.MoveToAttribute(name).ShouldBeTrue();
                reader.LineNumber.ShouldBe(line);
                reader.LinePosition.ShouldBe(1);
            }
            reader.MoveToElement();
            reader.Input.Location.Line.ShouldBe(1 + 10 * lines);
            reader.Input.Location.Column.ShouldBe(3);
            reader.Read().ShouldBeTrue();
            reader.Name.ShouldBe("r");
            reader.Read().ShouldBeFalse();
            reader.EOF.ShouldBeTrue();
        }
    }
    [TestCase("SYSTEM 'ordinary.dtd'",true)]
    [TestCase("PUBLIC '-//Example//DTD Ordinary//EN' 'ordinary.dtd'",true)]
    [TestCase("SYSTEM ''",true)]
    [TestCase("PUBLIC '' ''",true)]
    [TestCase("SYSTEM 'ordinary.dtd'",false)]
    [TestCase("PUBLIC 'ordinary' 'ordinary.dtd'",false)]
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
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(ParserErrorCode.ExternalResource);
            error.Location.Column.ShouldBe(prefix.Length + 1);
            reader.Input.Location.ShouldBe(error.Location);
            reader.HasExternalSubset.ShouldBe(true);
            reader.CanResolveEntity.ShouldBeFalse();
            AssertFailed(reader);
        }
    }
    [TestCase("PUBLIC","TruncatedToken")]
    [TestCase("PUBLIC ","TruncatedToken")]
    [TestCase("PUBLIC 'ordinary'","TruncatedToken")]
    [TestCase("PUBLIC 'ordinary' ","TruncatedToken")]
    [TestCase("PUBLIC 'ordinary' >","MalformedSubset")]
    [TestCase("PUBLIC 'ordinary''ordinary.dtd'>","MalformedSubset")]
    [TestCase("PUBLIC >","MalformedSubset")]
    [TestCase("SYSTEM 'ordinary.dtd'","TruncatedToken")]
    [TestCase("SYSTEM 'ordinary.dtd' extra>","MalformedSubset")]
    public void Incomplete_or_malformed_external_headers_do_not_establish_external_metadata(
        string header, string code)
    {
        foreach (int chunk in new[] { 1, 7 })
        foreach (bool bytes in new[] { false, true })
        {
            using var text = new ShortText("<!DOCTYPE r " + header, chunk);
            using var stream = new ShortStream("<!DOCTYPE r " + header, chunk);
            using var reader = Open(text, stream, bytes, dtd: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read());
            error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
            reader.HasExternalSubset.ShouldBeNull();
            AssertFailed(reader);
        }
    }

    private static Utf16ConformanceXmlReader Open(TextReader text, Stream stream, bool bytes, bool dtd = false) => bytes
        ? new Utf16ConformanceXmlReader(stream, allowDtd: dtd, bufferSize: 64, historicalExperimentalSemantics: true)
        : new Utf16ConformanceXmlReader(text, allowDtd: dtd, bufferSize: 64, historicalExperimentalSemantics: true);

    private static void AssertFailed(Utf16ConformanceXmlReader reader)
    {
        reader.Dtd.ShouldBeNull();
        reader.UnresolvedReference.ShouldBeNull();
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.AttributeCount.ShouldBe(0);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.EOF.ShouldBeFalse(); // A fault at source exhaustion is not successful document EOF.
        reader.Read().ShouldBeFalse();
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
