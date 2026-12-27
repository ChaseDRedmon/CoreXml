using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateStreamEncodingTests
{
    public static IEnumerable<object[]> ValidCases()
    {
        string[] names = ["utf-8", "utf-16", "utf-16le", "utf-16be", "utf-32", "utf-32le", "utf-32be", "iso-10646-ucs-4", "iso-8859-1", "iso_8859-1", "latin1", "l1", "ibm819", "cp819", "csisolatin1", "us-ascii", "ascii"];
        foreach (string name in names)
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        foreach (int chunk in new[] { 1, 2, 7, 64 })
        {
            if (name is "utf-16" or "utf-32" or "iso-10646-ucs-4") continue; // Generic forms need their specified declaration/BOM rules.
            string declaration = $"<?xml version='1.0' encoding='{name}'?>";
            string document = declaration + "<r>ascii</r>";
            yield return [name, document, buffer, chunk];
        }
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        foreach (string document in new[] { "<?xml version='1.0' encoding='utf-16'?><r/>", "<?xml version='1.0' encoding='utf-32'?><r/>" })
            yield return [document, "InvalidEncoding", 1];
        foreach (string name in new[] { "utf8", "windows-1252", "shift_jis" })
            yield return [$"<?xml version='1.0' encoding='{name}'?><r/>", "UnsupportedEncoding", 7];
    }
    [TestCaseSource(nameof(ValidCases))]
    public void Declared_fixed_allowlist_decodes_across_byte_and_character_chunks(string name, string document, int buffer, int chunk)
    {
        byte[] bytes = Encode(name, document, preamble: false);
        using var stream = new ChunkStream(bytes, chunk);
        using var reader = new Utf16ConformanceXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true);
        Trace(reader).ShouldBe($"XmlDeclaration|xml|version='1.0' encoding='{name}'\nElement|r|\nText||ascii\nEndElement|r|");
        stream.CanRead.ShouldBeTrue();
    }
    [TestCaseSource(nameof(InvalidCases))]
    public void Missing_declaration_or_non_allowlisted_name_fails_closed(string document, string code, int buffer)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document));
        using var reader = new Utf16ConformanceXmlReader(stream, bufferSize: buffer, historicalExperimentalSemantics: true);
        ParserFailure error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => { while (reader.Read()) { } });
        error.Code.ShouldBe(Enum.Parse<ParserErrorCode>(code));
    }
    [TestCase("latin1")]
    [TestCase("ascii")]
    public void Previously_unsupported_alias_empty_document_is_accepted(string name)
    {
        string document = $"<?xml version='1.0' encoding='{name}'?><r/>";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(document));
        using var reader = new Utf16ConformanceXmlReader(stream, bufferSize: 7, historicalExperimentalSemantics: true);
        Trace(reader).ShouldBe($"XmlDeclaration|xml|version='1.0' encoding='{name}'\nElement|r|");
        reader.EOF.ShouldBeTrue();
    }
    [TestCase("utf-8","utf-8")]
    [TestCase("utf-16le","utf-16le")]
    [TestCase("utf-16be","utf-16be")]
    [TestCase("utf-32le","utf-32le")]
    [TestCase("utf-32be","utf-32be")]
    [TestCase("iso-8859-1","iso-8859-1")]
    [TestCase("us-ascii","us-ascii")]
    public void Canonical_supported_encodings_match_native_ascii_event_trace(string name, string declarationName)
    {
        string document = $"<?xml version='1.0' encoding='{declarationName}'?><r a='v'>text</r>";
        byte[] bytes = Encode(name, document, preamble: false);
        using var candidate = new Utf16ConformanceXmlReader(new MemoryStream(bytes), bufferSize: 2, historicalExperimentalSemantics: true);
        using var native = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        Trace(candidate).ShouldBe(Trace(native));
    }

    [Test]
    public void Latin1_payload_immediately_after_declaration_is_not_decoded_as_utf8()
    {
        string declaration = "<?xml version='1.0' encoding='iso-8859-1'?>";
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        foreach (int chunk in new[] { 1, 2, 7, 64 })
        {
            byte[] prefix = Encoding.ASCII.GetBytes(declaration + "<r>");
            using var bytes = new MemoryStream();
            bytes.Write(prefix);
            bytes.WriteByte(0xE9);
            bytes.Write(Encoding.ASCII.GetBytes("</r>"));
            bytes.Position = 0;
            using var source = new ChunkStream(bytes.ToArray(), chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            ReadText(reader).ShouldBe("é");
        }
    }
    [TestCase("iso-8859-1")]
    [TestCase("iso_8859-1")]
    [TestCase("latin1")]
    [TestCase("l1")]
    [TestCase("ibm819")]
    [TestCase("cp819")]
    [TestCase("csisolatin1")]
    [TestCase("us-ascii")]
    [TestCase("ascii")]
    public void Alias_selection_is_case_insensitive_and_ASCII_remains_strict(string name)
    {
        foreach (string alias in new[] { name, name.ToUpperInvariant() })
        foreach (int buffer in new[] { 1, 7, 64 })
        {
            byte[] prefix = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{alias}'?><r>");
            byte[] bytes = [.. prefix, 0x80, .. Encoding.ASCII.GetBytes("</r>")];
            using var source = new ChunkStream(bytes, 1);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            if (name is "ascii" or "us-ascii")
            {
                var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Trace(reader));
                error.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
                error.InnerException.ShouldBeOfType<DecoderFallbackException>();
                reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
            }
            else
            {
                ReadText(reader).ShouldBe("\u0080");
                while (reader.Read()) { }
                reader.ReadState.ShouldBe(CoreXmlReadState.EndOfFile);
            }
        }
    }

    [Test]
    public void Unknown_long_EncName_remains_unsupported_with_a_bounded_label()
    {
        string name = new('x', 80);
        using var source = new ChunkStream(Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{name}'?><r/>"), 1);
        using var reader = new Utf16ConformanceXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Trace(reader));
        error.Code.ShouldBe(ParserErrorCode.UnsupportedEncoding);
        error.Message.ShouldContain(new string('x', 64) + "...",Shouldly.Case.Sensitive);
        error.Message.ShouldNotContain(name,Shouldly.Case.Sensitive);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error); reader.Read().ShouldBeFalse();
    }

    private static byte[] Encode(string name, string value, bool preamble)
    {
        Encoding encoding = name switch
        {
            "utf-8" => new UTF8Encoding(false, true),
            "utf-16le" or "utf-16" => new UnicodeEncoding(false, preamble, true),
            "utf-16be" => new UnicodeEncoding(true, preamble, true),
            "utf-32le" or "utf-32" or "iso-10646-ucs-4" => new UTF32Encoding(false, preamble, true),
            "utf-32be" => new UTF32Encoding(true, preamble, true),
            "iso-8859-1" or "iso_8859-1" or "latin1" or "l1" or "ibm819" or "cp819" or "csisolatin1" => Encoding.Latin1,
            "us-ascii" or "ascii" => Encoding.ASCII,
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
        byte[] body = encoding.GetBytes(value);
        if (!preamble) return body;
        byte[] mark = encoding.GetPreamble();
        return mark.Concat(body).ToArray();
    }

    private static string ReadText(CoreXmlReader reader)
    {
        while (reader.Read()) if (reader.NodeType == CoreXmlNodeType.Text) return reader.Value;
        throw new ShouldAssertException("Expected text node.");
    }

    private static string Trace(CoreXmlReader reader)
    {
        var nodes = new List<string>();
        while (reader.Read()) nodes.Add($"{reader.NodeType}|{reader.Name}|{reader.Value}");
        return string.Join("\n", nodes);
    }

    private static string Trace(XmlReader reader)
    {
        var nodes = new List<string>();
        while (reader.Read()) nodes.Add($"{reader.NodeType}|{reader.Name}|{reader.Value}");
        return string.Join("\n", nodes);
    }

    private sealed class ChunkStream(byte[] bytes, int chunkSize) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, chunkSize));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunkSize)]);
    }
}
