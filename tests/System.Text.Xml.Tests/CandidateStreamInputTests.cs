using System.Text;
using System.Text.Xml.Internal.Reader;
using System.Text.Xml;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class CandidateStreamInputTests
{
    [Theory]
    [InlineData("utf-8", false, null)]
    [InlineData("utf-8", true, null)]
    [InlineData("utf-8", true, "UTF-8")]
    [InlineData("utf-16le", true, null)]
    [InlineData("utf-16be", true, null)]
    [InlineData("utf-16le", true, "UTF-16")]
    [InlineData("utf-16be", true, "utf-16")]
    [InlineData("utf-16le", false, "UTF-16LE")]
    [InlineData("utf-16be", false, "UTF-16BE")]
    [InlineData("utf-32le", true, "UTF-32")]
    [InlineData("utf-32be", true, "UTF-32")]
    [InlineData("utf-32le", false, "utf-32le")]
    [InlineData("utf-32be", false, "utf-32be")]
    [InlineData("utf-32le", false, "ISO-10646-UCS-4")]
    [InlineData("utf-32be", false, "iso-10646-ucs-4")]
    public void BOM_and_signature_orders_decode_names_and_supplementary_content(string codec, bool bom, string? label)
    {
        string declaration = label is null ? "" : $"<?xml version='1.0' encoding='{label}'?>";
        string value = "é" + char.ConvertFromUtf32(0x1F600);
        string name = char.ConvertFromUtf32(0x10000);
        string document = declaration + $"<{name}>{value}</{name}>";
        foreach (int chunk in new[] { 1, 2, 3, 7, 4096 })
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingStream(Encode(codec, document, bom), chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.Empty(source.Requests);
            Assert.Null(reader.EncodingName);
            if (label is not null) { Assert.True(reader.Read()); Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType); }
            Assert.True(reader.Read());
            Assert.Equal(name, reader.LocalName);
            Assert.True(reader.Read());
            Assert.Equal(value, reader.Value);
            Assert.True(reader.Read()); Assert.False(reader.Read());
            Assert.Equal(document.Length, reader.Input.Budget.DocumentCharacters); // BOM isn't an XML character.
            Assert.NotNull(reader.EncodingName);
            reader.Close(); reader.Close();
            Assert.False(source.IsDisposed);
            Assert.Equal(0, source.PropertyAccesses);
        }
    }

    [Theory]
    [InlineData("utf-8", true, "iso-8859-1")]
    [InlineData("utf-8", true, "us-ascii")]
    [InlineData("utf-16le", true, "utf-16be")]
    [InlineData("utf-16be", true, "utf-16le")]
    [InlineData("utf-16le", false, "utf-16")]
    [InlineData("utf-16be", false, "utf-16")]
    [InlineData("utf-32le", true, "utf-32be")]
    [InlineData("utf-32be", false, "utf-32le")]
    [InlineData("utf-32le", true, null)]
    [InlineData("utf-32be", false, null)]
    [InlineData("utf-16le", false, "")]
    public void Contradictions_and_missing_required_encoding_declarations_fail(string codec, bool bom, string? label)
    {
        string declaration = label is null ? "" : label.Length == 0 ? "<?xml version='1.0'?>" : $"<?xml version='1.0' encoding='{label}'?>";
        foreach (int chunk in new[] { 1, 2, 7 })
        {
            using var source = new RecordingStream(Encode(codec, declaration + "<r/>", bom), chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            AssertTerminal(reader, source);
        }
    }

    [Theory]
    [InlineData("0000FFFE")]
    [InlineData("FEFF0000")]
    [InlineData("00003C00")]
    [InlineData("003C0000")]
    [InlineData("4C6FA794")]
    public void Unsupported_UCS4_orders_and_EBCDIC_fail_explicitly(string hex)
    {
        using var source = new RecordingStream(Convert.FromHexString(hex), 1);
        using var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.UnsupportedEncoding, Assert.Throws<ParserFailure>(() => reader.Read()).Code);
        AssertTerminal(reader, source);
    }

    [Theory]
    [InlineData("C0AF")]
    [InlineData("EDA080")]
    [InlineData("F4908080")]
    [InlineData("80")]
    [InlineData("C2")]
    [InlineData("E282")]
    [InlineData("F09F92")]
    public void UTF8_illegal_or_truncated_bytes_are_never_replacement_decoded(string hex)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<r>").Concat(Convert.FromHexString(hex)).ToArray();
        foreach (int chunk in new[] { 1, 2, 7, 4096 })
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingStream(bytes, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = Assert.Throws<ParserFailure>(() => Drain(reader));
            Assert.Equal(ParserErrorCode.InvalidEncoding, error.Code);
            Assert.IsType<DecoderFallbackException>(error.InnerException);
            // The existing malformed suffix starts after <r>, independent of byte/character splits.
            Assert.Equal(new SourceLocation("", 1, 4, 0), error.Location);
            AssertTerminal(reader, source);
        }
    }

    [Theory]
    [InlineData("utf-16le", "00D8")]
    [InlineData("utf-16be", "D800")]
    [InlineData("utf-16le", "00")]
    [InlineData("utf-32le", "00001100")]
    [InlineData("utf-32be", "00110000")]
    [InlineData("utf-32le", "00D80000")]
    [InlineData("utf-32be", "0000D800")]
    [InlineData("utf-32le", "0000")]
    public void Unicode_decoder_flush_rejects_unmatched_units_and_invalid_scalars(string codec, string suffix)
    {
        string document = $"<?xml version='1.0' encoding='{codec}'?><r>";
        byte[] bytes = Encode(codec, document, true).Concat(Convert.FromHexString(suffix)).ToArray();
        foreach (int chunk in new[] { 1, 2, 7 })
        {
            using var source = new RecordingStream(bytes, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
            Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
            AssertTerminal(reader, source);
        }
    }

    [Theory]
    [InlineData("EF")]
    [InlineData("EFBB")]
    [InlineData("FF")]
    [InlineData("FE")]
    [InlineData("0000FE")]
    public void Partial_signatures_are_fatal_not_empty_success(string hex)
    {
        using var source = new RecordingStream(Convert.FromHexString(hex), 1);
        using var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
        Assert.Throws<ParserFailure>(() => Drain(reader));
        AssertTerminal(reader, source);
    }

    [Fact]
    public void Declaration_selection_does_not_decode_or_read_payload_before_the_hook()
    {
        foreach (int padding in Enumerable.Range(0, 12))
        foreach (int chunk in new[] { 1, 2, 7, 4096 })
        foreach (int buffer in new[] { 1, 2, 64 })
        {
            string declaration = "<?xml " + new string(' ', padding) + "version='1.0' encoding='iso-8859-1'?>";
            byte[] bytes = Encode("iso-8859-1", declaration + "<é/>", false);
            using var source = new RecordingStream(bytes, chunk);
            using var reader = new CandidateXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            Assert.True(reader.Read());
            Assert.Equal(CoreXmlNodeType.XmlDeclaration, reader.NodeType);
            Assert.Equal(declaration.Length, source.Supplied);
            Assert.Equal(declaration.Length, reader.Input.Budget.DocumentCharacters);
            Assert.Equal("iso-8859-1", reader.EncodingName);
            Assert.True(reader.Read()); Assert.Equal("é", reader.Name);
            Assert.False(reader.Read());
        }
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    [InlineData("utf-32le")]
    [InlineData("utf-32be")]
    public void Encoding_does_not_reset_shared_DTD_and_entity_UTF16_budgets(string codec)
    {
        const string replacement = "<!ENTITY e 'é😀'><!ATTLIST r d CDATA '&e;'>";
        string document = $"<?xml version='1.0' encoding='{codec}'?><!DOCTYPE r [<!ENTITY % p \"{replacement}\">%p;]><r>&e;</r>";
        // Include 1 + "d".Length + "é😀".Length (5) for the materialized DTD default attribute (#417).
        int expanded = replacement.Length + 6 + 5;
        foreach (int buffer in new[] { 1, 2, 64 })
        {
            byte[] bytes = Encode(codec, document, false);
            using var exact = new CandidateXmlReader(new RecordingStream(bytes, 1), true,
                documentLimit: document.Length + expanded, entityLimit: expanded, bufferSize: buffer, historicalExperimentalSemantics: true);
            Drain(exact);
            Assert.Equal(document.Length + expanded, exact.Input.Budget.DocumentCharacters);
            Assert.Equal(expanded, exact.Input.Budget.EntityCharacters);
            Assert.True(exact.Dtd!.Attributes[("r", "d")].Origin.IsFromParameterEntity);
            foreach (bool documentQuota in new[] { false, true })
            {
                using var source = new RecordingStream(bytes, 2);
                using var rejected = new CandidateXmlReader(source, true,
                    documentLimit: document.Length + expanded - (documentQuota ? 1 : 0),
                    entityLimit: expanded - (documentQuota ? 0 : 1), bufferSize: buffer, historicalExperimentalSemantics: true);
                Assert.Equal(documentQuota ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit,
                    Assert.Throws<ParserFailure>(() => Drain(rejected)).Code);
                AssertTerminal(rejected, source);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Swallowed_reentry_at_each_probe_read_causes_no_later_source_IO(int probeRead)
    {
        foreach (int operation in new[] { 0, 1, 2, 3, 4 })
        {
            using var source = new RecordingStream(Encoding.UTF8.GetBytes("<r/>"), 1) { Swallow = true };
            using var reader = new CandidateXmlReader(source, bufferSize: 64, historicalExperimentalSemantics: true);
            source.OnRead = call =>
            {
                if (call != probeRead) return;
                switch (operation)
                {
                    case 0: reader.Read(); break;
                    case 1: reader.Close(); break;
                    case 2: reader.MoveToFirstAttribute(); break;
                    case 3: reader.ResolveEntity(); break;
                    case 4: reader.Input.Dispose(); break;
                }
            };
            Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(() => reader.Read()).Code);
            Assert.Equal(probeRead, source.Requests.Count);
            AssertTerminal(reader, source);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Source_exceptions_even_DecoderFallback_keep_identity(bool decoderException)
    {
        Exception failure = decoderException ? new DecoderFallbackException("source exception") : new IOException("source exception");
        foreach (int read in new[] { 1, 2, 4, 7 })
        {
            using var source = new RecordingStream(Encoding.UTF8.GetBytes("<?xml version='1.0'?><r/>"), 1);
            using var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
            source.OnRead = call => { if (call == read) throw failure; };
            Assert.Same(failure, Xunit.Record.Exception(() => Drain(reader)));
            Assert.Equal(read, source.Requests.Count);
            AssertTerminal(reader, source);
        }
    }

    [Theory]
    [InlineData(0, XmlNodeType.Comment)]
    [InlineData(1, XmlNodeType.DocumentType)]
    [InlineData(2, XmlNodeType.Whitespace)]
    [InlineData(3, XmlNodeType.ProcessingInstruction)]
    public void No_declaration_selects_bulk_decoding_before_the_first_large_node_body(int kind, XmlNodeType expected)
    {
        string content = new('x', 10000);
        string prolog = kind switch
        {
            0 => "<!--" + content + "-->",
            1 => "<!DOCTYPE r [<!--" + content + "-->]>",
            2 => new string(' ', 10000),
            _ => "<?style " + content + "?>"
        };
        using var source = new RecordingStream(Encode("utf-8", prolog + "<r/>", true), 4096);
        using var reader = new CandidateXmlReader(source, true, bufferSize: 64, historicalExperimentalSemantics: true);
        Assert.True(reader.Read()); Assert.Equal(expected, (XmlNodeType)(int)reader.NodeType);
        Assert.Contains(source.Requests, x => x > 4);
        Drain(reader);
        Assert.Equal(prolog.Length + 4, reader.Input.Budget.DocumentCharacters);
    }

    [Fact]
    public void BOM_is_removed_once_and_literal_content_BOM_is_preserved()
    {
        using var literal = new CandidateXmlReader(new MemoryStream(Encode("utf-8", "<r>\uFEFF</r>", true)), bufferSize: 1, historicalExperimentalSemantics: true);
        Assert.True(literal.Read()); Assert.True(literal.Read()); Assert.Equal("\uFEFF", literal.Value);
        using var duplicate = new RecordingStream(Encode("utf-8", "\uFEFF<r/>", true), 1);
        using var bad = new CandidateXmlReader(duplicate, historicalExperimentalSemantics: true);
        Assert.Throws<ParserFailure>(() => Drain(bad));
        AssertTerminal(bad, duplicate);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(233)]
    [InlineData(255)]
    public void Declared_ASCII_rejects_high_bytes_instead_of_replacing_them(int invalid)
    {
        byte[] prefix = Encoding.ASCII.GetBytes("<?xml version='1.0' encoding='us-ascii'?><r>");
        using var source = new RecordingStream(prefix.Append((byte)invalid).ToArray(), 7);
        using var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
        Assert.Equal(ParserErrorCode.InvalidEncoding, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        AssertTerminal(reader, source);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Swallowed_reentry_after_probe_in_header_or_normal_bulk_read_stops_source_IO(int phase)
    {
        string doc = phase == 0 ? "<?xml version='1.0'?><r/>" : "<r>" + new string('x', 100) + "</r>";
        using var source = new RecordingStream(Encoding.UTF8.GetBytes(doc), 1) { Swallow = true };
        using var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
        int at = 0;
        source.OnRead = call =>
        {
            if (phase == 0 ? call == 7 : source.Requests[^1] > 4)
            { at = call; reader.Read(); }
        };
        Assert.Equal(ParserErrorCode.ReentrantOperation, Assert.Throws<ParserFailure>(() => Drain(reader)).Code);
        Assert.True(at > 0); Assert.Equal(at, source.Requests.Count);
        AssertTerminal(reader, source);
    }

    [Fact]
    public void Close_before_read_and_invalid_constructor_arguments_never_touch_source()
    {
        using var source = new RecordingStream(Encoding.UTF8.GetBytes("<r/>"), 1);
        var reader = new CandidateXmlReader(source, historicalExperimentalSemantics: true);
        reader.Close(); reader.Close();
        Assert.Empty(source.Requests);
        Assert.False(source.IsDisposed);
        Assert.Equal(0, source.PropertyAccesses);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CandidateXmlReader(source, documentLimit: 0, historicalExperimentalSemantics: true));
        Assert.Throws<ArgumentNullException>(() => new CandidateXmlReader((Stream)null!, historicalExperimentalSemantics: true));
        Assert.Empty(source.Requests);
    }

    private static byte[] Encode(string codec, string text, bool bom)
    {
        Encoding encoding = codec switch
        {
            "utf-8" => new UTF8Encoding(bom, true),
            "utf-16le" => new UnicodeEncoding(false, bom, true),
            "utf-16be" => new UnicodeEncoding(true, bom, true),
            "utf-32le" => new UTF32Encoding(false, bom, true),
            "utf-32be" => new UTF32Encoding(true, bom, true),
            "iso-8859-1" => Encoding.Latin1,
            _ => throw new ArgumentOutOfRangeException(nameof(codec))
        };
        return encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
    }
    private static void Drain(CoreXmlReader reader) { while (reader.Read()) { } }
    private static void AssertTerminal(CandidateXmlReader reader, RecordingStream source)
    {
        int calls = source.Requests.Count;
        Assert.Equal(CoreXmlReadState.Error, reader.ReadState);
        Assert.Equal(CoreXmlNodeType.None, reader.NodeType);
        Assert.Equal(0, reader.Input.EntityDepth);
        Assert.False(reader.Read()); Assert.False(reader.Read());
        reader.Close(); reader.Close();
        Assert.Equal(calls, source.Requests.Count);
        Assert.False(source.IsDisposed);
    }

    private sealed class RecordingStream(byte[] bytes, int chunk) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        internal List<int> Requests { get; } = [];
        internal int Supplied { get; private set; }
        internal int PropertyAccesses { get; private set; }
        internal bool IsDisposed { get; private set; }
        internal bool Swallow { get; init; }
        internal Action<int>? OnRead { get; set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            Requests.Add(count);
            try { OnRead?.Invoke(Requests.Count); }
            catch when (Swallow) { }
            int read = _inner.Read(buffer, offset, Math.Min(count, chunk));
            Supplied += read;
            return read;
        }
        public override bool CanRead { get { PropertyAccesses++; throw new NotSupportedException(); } }
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { IsDisposed = true; if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }
}
