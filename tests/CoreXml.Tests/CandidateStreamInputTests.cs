using System.Text;
using CoreXml.Internal.Reader;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CandidateStreamInputTests
{
    [TestCase("utf-8",false,null)]
    [TestCase("utf-8",true,null)]
    [TestCase("utf-8",true,"UTF-8")]
    [TestCase("utf-16le",true,null)]
    [TestCase("utf-16be",true,null)]
    [TestCase("utf-16le",true,"UTF-16")]
    [TestCase("utf-16be",true,"utf-16")]
    [TestCase("utf-16le",false,"UTF-16LE")]
    [TestCase("utf-16be",false,"UTF-16BE")]
    [TestCase("utf-32le",true,"UTF-32")]
    [TestCase("utf-32be",true,"UTF-32")]
    [TestCase("utf-32le",false,"utf-32le")]
    [TestCase("utf-32be",false,"utf-32be")]
    [TestCase("utf-32le",false,"ISO-10646-UCS-4")]
    [TestCase("utf-32be",false,"iso-10646-ucs-4")]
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
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            source.Requests.ShouldBeEmpty();
            reader.EncodingName.ShouldBeNull();
            if (label is not null) { reader.Read().ShouldBeTrue(); reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration); }
            reader.Read().ShouldBeTrue();
            reader.LocalName.ShouldBe(name);
            reader.Read().ShouldBeTrue();
            reader.Value.ShouldBe(value);
            reader.Read().ShouldBeTrue(); reader.Read().ShouldBeFalse();
            reader.Input.Budget.DocumentCharacters.ShouldBe(document.Length); // BOM isn't an XML character.
            reader.EncodingName.ShouldNotBeNull();
            reader.Close(); reader.Close();
            source.IsDisposed.ShouldBeFalse();
            source.PropertyAccesses.ShouldBe(0);
        }
    }
    [TestCase("utf-8",true,"iso-8859-1")]
    [TestCase("utf-8",true,"us-ascii")]
    [TestCase("utf-16le",true,"utf-16be")]
    [TestCase("utf-16be",true,"utf-16le")]
    [TestCase("utf-16le",false,"utf-16")]
    [TestCase("utf-16be",false,"utf-16")]
    [TestCase("utf-32le",true,"utf-32be")]
    [TestCase("utf-32be",false,"utf-32le")]
    [TestCase("utf-32le",true,null)]
    [TestCase("utf-32be",false,null)]
    [TestCase("utf-16le",false,"")]
    public void Contradictions_and_missing_required_encoding_declarations_fail(string codec, bool bom, string? label)
    {
        string declaration = label is null ? "" : label.Length == 0 ? "<?xml version='1.0'?>" : $"<?xml version='1.0' encoding='{label}'?>";
        foreach (int chunk in new[] { 1, 2, 7 })
        {
            using var source = new RecordingStream(Encode(codec, declaration + "<r/>", bom), chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            AssertTerminal(reader, source);
        }
    }
    [TestCase("0000FFFE")]
    [TestCase("FEFF0000")]
    [TestCase("00003C00")]
    [TestCase("003C0000")]
    [TestCase("4C6FA794")]
    public void Unsupported_UCS4_orders_and_EBCDIC_fail_explicitly(string hex)
    {
        using var source = new RecordingStream(Convert.FromHexString(hex), 1);
        using var reader = new Utf16ConformanceXmlReader(source, historicalExperimentalSemantics: true);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()).Code.ShouldBe(ParserErrorCode.UnsupportedEncoding);
        AssertTerminal(reader, source);
    }
    [TestCase("C0AF")]
    [TestCase("EDA080")]
    [TestCase("F4908080")]
    [TestCase("80")]
    [TestCase("C2")]
    [TestCase("E282")]
    [TestCase("F09F92")]
    public void UTF8_illegal_or_truncated_bytes_are_never_replacement_decoded(string hex)
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<r>").Concat(Convert.FromHexString(hex)).ToArray();
        foreach (int chunk in new[] { 1, 2, 7, 4096 })
        foreach (int buffer in new[] { 1, 2, 7, 64 })
        {
            using var source = new RecordingStream(bytes, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            var error = ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
            error.Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            error.InnerException.ShouldBeOfType<DecoderFallbackException>();
            // The existing malformed suffix starts after <r>, independent of byte/character splits.
            error.Location.ShouldBe(new SourceLocation("", 1, 4, 0));
            AssertTerminal(reader, source);
        }
    }
    [TestCase("utf-16le","00D8")]
    [TestCase("utf-16be","D800")]
    [TestCase("utf-16le","00")]
    [TestCase("utf-32le","00001100")]
    [TestCase("utf-32be","00110000")]
    [TestCase("utf-32le","00D80000")]
    [TestCase("utf-32be","0000D800")]
    [TestCase("utf-32le","0000")]
    public void Unicode_decoder_flush_rejects_unmatched_units_and_invalid_scalars(string codec, string suffix)
    {
        string document = $"<?xml version='1.0' encoding='{codec}'?><r>";
        byte[] bytes = Encode(codec, document, true).Concat(Convert.FromHexString(suffix)).ToArray();
        foreach (int chunk in new[] { 1, 2, 7 })
        {
            using var source = new RecordingStream(bytes, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: 1, historicalExperimentalSemantics: true);
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.InvalidEncoding);
            AssertTerminal(reader, source);
        }
    }
    [TestCase("EF")]
    [TestCase("EFBB")]
    [TestCase("FF")]
    [TestCase("FE")]
    [TestCase("0000FE")]
    public void Partial_signatures_are_fatal_not_empty_success(string hex)
    {
        using var source = new RecordingStream(Convert.FromHexString(hex), 1);
        using var reader = new Utf16ConformanceXmlReader(source, historicalExperimentalSemantics: true);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader));
        AssertTerminal(reader, source);
    }

    [Test]
    public void Declaration_selection_does_not_decode_or_read_payload_before_the_hook()
    {
        foreach (int padding in Enumerable.Range(0, 12))
        foreach (int chunk in new[] { 1, 2, 7, 4096 })
        foreach (int buffer in new[] { 1, 2, 64 })
        {
            string declaration = "<?xml " + new string(' ', padding) + "version='1.0' encoding='iso-8859-1'?>";
            byte[] bytes = Encode("iso-8859-1", declaration + "<é/>", false);
            using var source = new RecordingStream(bytes, chunk);
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: buffer, historicalExperimentalSemantics: true);
            reader.Read().ShouldBeTrue();
            reader.NodeType.ShouldBe(CoreXmlNodeType.XmlDeclaration);
            source.Supplied.ShouldBe(declaration.Length);
            reader.Input.Budget.DocumentCharacters.ShouldBe(declaration.Length);
            reader.EncodingName.ShouldBe("iso-8859-1");
            reader.Read().ShouldBeTrue(); reader.Name.ShouldBe("é");
            reader.Read().ShouldBeFalse();
        }
    }
    [TestCase("utf-8")]
    [TestCase("utf-16le")]
    [TestCase("utf-16be")]
    [TestCase("utf-32le")]
    [TestCase("utf-32be")]
    public void Encoding_does_not_reset_shared_DTD_and_entity_UTF16_budgets(string codec)
    {
        const string replacement = "<!ENTITY e 'é😀'><!ATTLIST r d CDATA '&e;'>";
        string document = $"<?xml version='1.0' encoding='{codec}'?><!DOCTYPE r [<!ENTITY % p \"{replacement}\">%p;]><r>&e;</r>";
        // Include 1 + "d".Length + "é😀".Length (5) for the materialized DTD default attribute (#417).
        int expanded = replacement.Length + 6 + 5;
        foreach (int buffer in new[] { 1, 2, 64 })
        {
            byte[] bytes = Encode(codec, document, false);
            using var exact = new Utf16ConformanceXmlReader(new RecordingStream(bytes, 1), true,
                documentLimit: document.Length + expanded, entityLimit: expanded, bufferSize: buffer, historicalExperimentalSemantics: true);
            Drain(exact);
            exact.Input.Budget.DocumentCharacters.ShouldBe(document.Length + expanded);
            exact.Input.Budget.EntityCharacters.ShouldBe(expanded);
            exact.Dtd!.Attributes[("r", "d")].Origin.IsFromParameterEntity.ShouldBeTrue();
            foreach (bool documentQuota in new[] { false, true })
            {
                using var source = new RecordingStream(bytes, 2);
                using var rejected = new Utf16ConformanceXmlReader(source, true,
                    documentLimit: document.Length + expanded - (documentQuota ? 1 : 0),
                    entityLimit: expanded - (documentQuota ? 0 : 1), bufferSize: buffer, historicalExperimentalSemantics: true);
                ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(rejected)).Code.ShouldBe(documentQuota ? ParserErrorCode.DocumentLimit : ParserErrorCode.EntityLimit);
                AssertTerminal(rejected, source);
            }
        }
    }
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public void Swallowed_reentry_at_each_probe_read_causes_no_later_source_IO(int probeRead)
    {
        foreach (int operation in new[] { 0, 1, 2, 3, 4 })
        {
            using var source = new RecordingStream(Encoding.UTF8.GetBytes("<r/>"), 1) { Swallow = true };
            using var reader = new Utf16ConformanceXmlReader(source, bufferSize: 64, historicalExperimentalSemantics: true);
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
            ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => reader.Read()).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
            source.Requests.Count.ShouldBe(probeRead);
            AssertTerminal(reader, source);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Source_exceptions_even_DecoderFallback_keep_identity(bool decoderException)
    {
        Exception failure = decoderException ? new DecoderFallbackException("source exception") : new IOException("source exception");
        foreach (int read in new[] { 1, 2, 4, 7 })
        {
            using var source = new RecordingStream(Encoding.UTF8.GetBytes("<?xml version='1.0'?><r/>"), 1);
            using var reader = new Utf16ConformanceXmlReader(source, historicalExperimentalSemantics: true);
            source.OnRead = call => { if (call == read) throw failure; };
            TestRecord.Exception(() => Drain(reader)).ShouldBeSameAs(failure);
            source.Requests.Count.ShouldBe(read);
            AssertTerminal(reader, source);
        }
    }
    [TestCase(0,XmlNodeType.Comment)]
    [TestCase(1,XmlNodeType.DocumentType)]
    [TestCase(2,XmlNodeType.Whitespace)]
    [TestCase(3,XmlNodeType.ProcessingInstruction)]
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
        using var reader = new Utf16ConformanceXmlReader(source, true, bufferSize: 64, historicalExperimentalSemantics: true);
        reader.Read().ShouldBeTrue(); ((XmlNodeType)(int)reader.NodeType).ShouldBe(expected);
        source.Requests.Any(x => x > 4).ShouldBeTrue();
        Drain(reader);
        reader.Input.Budget.DocumentCharacters.ShouldBe(prolog.Length + 4);
    }

    [Test]
    public void BOM_is_removed_once_and_literal_content_BOM_is_preserved()
    {
        using var literal = new Utf16ConformanceXmlReader(new MemoryStream(Encode("utf-8", "<r>\uFEFF</r>", true)), bufferSize: 1, historicalExperimentalSemantics: true);
        literal.Read().ShouldBeTrue(); literal.Read().ShouldBeTrue(); literal.Value.ShouldBe("\uFEFF");
        using var duplicate = new RecordingStream(Encode("utf-8", "\uFEFF<r/>", true), 1);
        using var bad = new Utf16ConformanceXmlReader(duplicate, historicalExperimentalSemantics: true);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(bad));
        AssertTerminal(bad, duplicate);
    }
    [TestCase(128)]
    [TestCase(233)]
    [TestCase(255)]
    public void Declared_ASCII_rejects_high_bytes_instead_of_replacing_them(int invalid)
    {
        byte[] prefix = Encoding.ASCII.GetBytes("<?xml version='1.0' encoding='us-ascii'?><r>");
        using var source = new RecordingStream(prefix.Append((byte)invalid).ToArray(), 7);
        using var reader = new Utf16ConformanceXmlReader(source, historicalExperimentalSemantics: true);
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.InvalidEncoding);
        AssertTerminal(reader, source);
    }
    [TestCase(0)]
    [TestCase(1)]
    public void Swallowed_reentry_after_probe_in_header_or_normal_bulk_read_stops_source_IO(int phase)
    {
        string doc = phase == 0 ? "<?xml version='1.0'?><r/>" : "<r>" + new string('x', 100) + "</r>";
        using var source = new RecordingStream(Encoding.UTF8.GetBytes(doc), 1) { Swallow = true };
        using var reader = new Utf16ConformanceXmlReader(source, historicalExperimentalSemantics: true);
        int at = 0;
        source.OnRead = call =>
        {
            if (phase == 0 ? call == 7 : source.Requests[^1] > 4)
            { at = call; reader.Read(); }
        };
        ShouldlyTestExtensions.ShouldThrowExact<ParserFailure>(() => Drain(reader)).Code.ShouldBe(ParserErrorCode.ReentrantOperation);
        (at > 0).ShouldBeTrue(); source.Requests.Count.ShouldBe(at);
        AssertTerminal(reader, source);
    }

    [Test]
    public void Close_before_read_and_invalid_constructor_arguments_never_touch_source()
    {
        using var source = new RecordingStream(Encoding.UTF8.GetBytes("<r/>"), 1);
        var reader = new Utf16ConformanceXmlReader(source, historicalExperimentalSemantics: true);
        reader.Close(); reader.Close();
        source.Requests.ShouldBeEmpty();
        source.IsDisposed.ShouldBeFalse();
        source.PropertyAccesses.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf16ConformanceXmlReader(source, documentLimit: 0, historicalExperimentalSemantics: true));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new Utf16ConformanceXmlReader((Stream)null!, historicalExperimentalSemantics: true));
        source.Requests.ShouldBeEmpty();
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
    private static void AssertTerminal(Utf16ConformanceXmlReader reader, RecordingStream source)
    {
        int calls = source.Requests.Count;
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        reader.NodeType.ShouldBe(CoreXmlNodeType.None);
        reader.Input.EntityDepth.ShouldBe(0);
        reader.Read().ShouldBeFalse(); reader.Read().ShouldBeFalse();
        reader.Close(); reader.Close();
        source.Requests.Count.ShouldBe(calls);
        source.IsDisposed.ShouldBeFalse();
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
