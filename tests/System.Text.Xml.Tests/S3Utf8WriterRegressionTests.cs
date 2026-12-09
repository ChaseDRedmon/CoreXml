using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Writer;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class S3Utf8WriterRegressionTests
{
    // #424: CoreXmlWriter.WriteNode and WriteProcessingInstruction("xml", ...)

    [Theory]
    [InlineData(false, "<?xml version=\"1.0\"?><root a=\"1\">text</root>")]
    [InlineData(true, "<?xml version=\"1.0\"?><root a=\"1\">text</root>")]
    [InlineData(false, "<?xml version='1.0' encoding='UTF-8' standalone='yes'?><root/>")]
    [InlineData(true, "<?xml version='1.0' encoding='iso-8859-1' standalone='no'?><root/>")]
    [InlineData(false, "<?xml version='1.2'?><root/>")]
    public void Issue424_WriteNode_accepts_xml_declaration_across_stream_and_text_writers(bool textWriter, string xml)
    {
        var options = new XmlSerializerOptions();
        using var reader = options.CreateReader(new StringReader(xml));
        using var ms = new MemoryStream();
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using var writer = textWriter ? options.CreateCandidateWriter(sw) : options.CreateCandidateWriter(ms);

        writer.WriteNode(reader, defattr: false);
        writer.Flush();

        string written = textWriter ? sw.ToString() : Encoding.UTF8.GetString(ms.ToArray());
        Assert.Equal("<root" + (xml.Contains("a=\"1\"") ? " a=\"1\">text</root>" : " />"), written);
        Assert.True(reader.EOF);
    }

    [Fact]
    public void Issue424_WriteProcessingInstruction_xml_validates_syntax_state_and_case()
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using var writer = options.CreateCandidateWriter(ms);
        Assert.Equal(CoreXmlWriteState.Start, writer.WriteState);
        writer.WriteProcessingInstruction("xml", "version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"");
        Assert.Equal(CoreXmlWriteState.Prolog, writer.WriteState);
        // Subsequent WriteStartDocument fails because Start state was already consumed.
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartDocument());
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);

        // Fourth Edition requires exactly version 1.0 even when OmitXmlDeclaration is true.
        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        using var ms4 = new MemoryStream();
        using var w4 = fourth.CreateCandidateWriter(ms4);
        Assert.Throws<ArgumentException>(() => w4.WriteProcessingInstruction("xml", "version='1.2'"));
        Assert.Equal(CoreXmlWriteState.Error, w4.WriteState);

        // Invalid syntax fails even when OmitXmlDeclaration is true.
        foreach (string? bad in new[]
        {
            null, "", "bad", "version='2.0'", "version='1.0'encoding='utf-8'",
            "version='1.0' encoding='8bad'", "version='1.0' standalone='maybe'",
            "version='1.0' extra='x'", "version='1.0"
        })
        {
            using var s = new MemoryStream();
            using var w = options.CreateCandidateWriter(s);
            Assert.Throws<ArgumentException>(() => w.WriteProcessingInstruction("xml", bad));
            Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        }

        // Exact lowercase "xml" only: "XML" and "xMl" must still throw ArgumentException.
        foreach (string cased in new[] { "XML", "xMl" })
        {
            using var s = new MemoryStream();
            using var w = options.CreateCandidateWriter(s);
            Assert.Throws<ArgumentException>(() => w.WriteProcessingInstruction(cased, "version='1.0'"));
            Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        }

        // Calling WriteProcessingInstruction("xml", ...) after Start state must fail and fault.
        foreach (Action<CoreXmlWriter> advance in new Action<CoreXmlWriter>[]
        {
            w => w.WriteStartDocument(),
            w => w.WriteComment("c"),
            w => w.WriteWhitespace(""),
            w => w.WriteStartElement("r"),
            w => { w.WriteStartElement("r"); w.WriteEndElement(); }
        })
        {
            using var s = new MemoryStream();
            using var w = options.CreateCandidateWriter(s);
            advance(w);
            Assert.Throws<ArgumentException>(() => w.WriteProcessingInstruction("xml", "version='1.0'"));
            Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
        }

        // Direct Utf8XmlWriter and settings-null FifthEditionXmlWriter stay strict.
        var directSink = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(directSink, 8, 64, 8, 4096, lexicalMode: true);
        Assert.Throws<ArgumentException>(() => direct.ProcessingInstruction("xml", "version='1.0'"));

        var expSink = new ArrayBufferWriter<byte>();
        using var exp = new FifthEditionXmlWriter(expSink, documentOperations: true);
        Assert.Throws<ArgumentException>(() => exp.WriteProcessingInstruction("xml", "version='1.0'"));
    }

    // #425: FifthEditionXmlWriter.StartAttributeCore unbound prefix when ns is null

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue425_unbound_attribute_prefix_with_null_namespace_throws_ArgumentException(bool textWriter)
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using var writer = textWriter ? options.CreateCandidateWriter(sw) : options.CreateCandidateWriter(ms);

        writer.WriteStartElement("root");
        Assert.Throws<ArgumentException>(() => writer.WriteAttributeString("unbound", "attr", null, "1"));
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        Assert.Equal(0, ms.Length);
        Assert.Equal("", sw.ToString());
    }

    [Fact]
    public void Issue425_bound_or_explicit_empty_or_special_attribute_namespaces_work()
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using (var writer = options.CreateCandidateWriter(ms))
        {
            writer.WriteStartElement("p", "root", "urn:p");
            writer.WriteAttributeString("p", "bound", null, "1");
            writer.WriteAttributeString("p", "explicitEmpty", "", "2");
            writer.WriteAttributeString("xml", "lang", null, "en");
            writer.WriteAttributeString("xmlns", "q", null, "urn:q");
            writer.WriteEndElement();
        }
        string actual = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Equal("<p:root p:bound=\"1\" explicitEmpty=\"2\" xml:lang=\"en\" xmlns:q=\"urn:q\" xmlns:p=\"urn:p\" />", actual);
    }

    // #426: Legal XML 1.0 \r/\r\n in comments, CDATA, PIs and leading whitespace in PIs

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue426_factory_writer_permits_CR_CRLF_in_lexical_nodes_and_leading_PI_whitespace(bool textWriter)
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = textWriter ? options.CreateCandidateWriter(sw) : options.CreateCandidateWriter(ms))
        {
            writer.WriteComment("c1\r\nc2\rc3");
            writer.WriteStartElement("root");
            writer.WriteCData("d1\r\nd2\rd3");
            writer.WriteCData("split]]>after\r\nline");
            writer.WriteProcessingInstruction("pi", " data\r\nmore\rline");
            writer.WriteProcessingInstruction("pi2", "\tindented");
            writer.WriteEndElement();
        }
        string actual = textWriter ? sw.ToString() : Encoding.UTF8.GetString(ms.ToArray());

        // Compare byte-for-byte with native XmlWriter using Entitize + OmitXmlDeclaration.
        using var nativeSw = new StringWriter(CultureInfo.InvariantCulture);
        using (var native = XmlWriter.Create(nativeSw, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        }))
        {
            native.WriteComment("c1\r\nc2\rc3");
            native.WriteStartElement("root");
            native.WriteCData("d1\r\nd2\rd3");
            native.WriteCData("split]]>after\r\nline");
            native.WriteProcessingInstruction("pi", " data\r\nmore\rline");
            native.WriteProcessingInstruction("pi2", "\tindented");
            native.WriteEndElement();
        }
        Assert.Equal(nativeSw.ToString(), actual);
    }

    [Fact]
    public void Issue426_direct_Utf8XmlWriter_and_settings_null_FifthEditionXmlWriter_remain_strict()
    {
        var sink = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(sink, 8, 64, 8, 4096, lexicalMode: true);
        direct.StartElement("r");
        direct.Text("");
        Assert.Throws<ArgumentException>(() => direct.Comment("a\rb"));

        var sink2 = new ArrayBufferWriter<byte>();
        var direct2 = new Utf8XmlWriter(sink2, 8, 64, 8, 4096, lexicalMode: true);
        direct2.StartElement("r");
        direct2.Text("");
        Assert.Throws<ArgumentException>(() => direct2.CData("a\r\nb"));

        var sink3 = new ArrayBufferWriter<byte>();
        var direct3 = new Utf8XmlWriter(sink3, 8, 64, 8, 4096, lexicalMode: true);
        direct3.StartElement("r");
        direct3.Text("");
        Assert.Throws<ArgumentException>(() => direct3.ProcessingInstruction("p", " data"));

        var expSink = new ArrayBufferWriter<byte>();
        using var exp = new FifthEditionXmlWriter(expSink, splitCDataSections: true);
        exp.WriteStartElement("r");
        Assert.Throws<ArgumentException>(() => exp.WriteCData("a\r\nb"));
    }

    // #427: Utf8XmlReader.Append quota pre-growth check includes output

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Issue427_Utf8XmlReader_enforces_MaxOutputCharacters_before_growth_across_tokens(bool namespaceAware, bool singleByteFeeds)
    {
        var limits = new Utf8XmlReader.Limits(MaxOutputCharacters: 1000, MaxTokenScalars: 10000, MaxDocumentBytes: 10000);
        var reader = new Utf8XmlReader(limits, namespaceAware: namespaceAware);
        byte[] payload = Encoding.UTF8.GetBytes("<r>" + new string('a', 990) + "<b>" + new string('b', 999) + "</b></r>");

        var ex = Assert.Throws<Utf8XmlReader.PolicyException>(() =>
        {
            if (singleByteFeeds)
            {
                for (int i = 0; i < payload.Length; i++)
                    reader.Feed(payload.AsSpan(i, 1), i == payload.Length - 1, out _);
            }
            else
            {
                reader.Feed(payload, finalBlock: true, out _);
            }
        });
        Assert.Equal(Utf8XmlReader.FailureKind.ResourceLimit, ex.Kind);
    }

    [Fact]
    public void Issue427_Utf8XmlReader_surrogate_pair_and_lexical_tokens_respect_remaining_output_quota()
    {
        // "<r>a</r>" -> output = 3 ("r" + "a" + "r"). With MaxOutputCharacters = 4, only 1 char remains before "</b>".
        var limits = new Utf8XmlReader.Limits(MaxOutputCharacters: 4);
        var reader = new Utf8XmlReader(limits);
        // After "<r>aa</r>" -> wait: "<r>a<b>😀</b></r>" -> "r" (1) + "a" (1) + "b" (1) = 3; remaining = 1; "😀" needs 2 UTF-16 chars!
        byte[] payload = Encoding.UTF8.GetBytes("<r>a<b>😀</b></r>");
        var ex = Assert.Throws<Utf8XmlReader.PolicyException>(() => reader.Feed(payload, finalBlock: true, out _));
        Assert.Equal(Utf8XmlReader.FailureKind.ResourceLimit, ex.Kind);

        // Lexical comment token after prior text must also stop before exceeding MaxOutputCharacters.
        var lexLimits = new Utf8XmlReader.Limits(MaxOutputCharacters: 10);
        var lexReader = new Utf8XmlReader(lexLimits, lexicalMode: true);
        byte[] lexPayload = Encoding.UTF8.GetBytes("<r>" + new string('a', 7) + "<!--" + new string('c', 5) + "--></r>");
        var lexEx = Assert.Throws<Utf8XmlReader.PolicyException>(() => lexReader.Feed(lexPayload, finalBlock: true, out _));
        Assert.Equal(Utf8XmlReader.FailureKind.ResourceLimit, lexEx.Kind);
    }

    // #428: Utf8XmlWriter.TextUtf8 & AttributeUtf8 single-pass UTF-8

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue428_TextUtf8_enforces_maxDocumentBytes_upfront_before_closing_pending_start_tag(bool namespaceMode)
    {
        var sink = new ArrayBufferWriter<byte>();
        // "<r>" = 3 bytes; maxDocumentBytes = 5 leaves only 2 bytes after closing start tag.
        var writer = new Utf8XmlWriter(sink, 8, 64, 8, maxDocumentBytes: 5, namespaceMode: namespaceMode);
        writer.StartElement("r");
        byte[] before = sink.WrittenSpan.ToArray();

        Assert.Throws<InvalidOperationException>(() => writer.TextUtf8("abc"u8));
        Assert.Equal(before, sink.WrittenSpan.ToArray());
        Assert.DoesNotContain((byte)'>', sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Issue428_TextUtf8_updates_bracketSuffix_so_split_cdata_end_before_Raw_is_rejected()
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = new Utf8XmlWriter(sink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        writer.StartElement("r");
        writer.TextUtf8("a]]"u8);
        Assert.ThrowsAny<XmlProcessingException>(() => writer.ElementContentFragment(">b"));

        var sink2 = new ArrayBufferWriter<byte>();
        var writer2 = new Utf8XmlWriter(sink2, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        writer2.StartElement("r");
        writer2.TextUtf8("a]"u8);
        writer2.TextUtf8("]"u8);
        Assert.ThrowsAny<XmlProcessingException>(() => writer2.ElementContentFragment(">b"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue428_TextUtf8_and_AttributeUtf8_handle_scalar_boundaries_DEL_and_invalid_utf8(bool namespaceMode)
    {
        foreach (int prefixLen in new[] { 1020, 1021, 1022, 1023, 1024, 1025 })
        {
            string value = new string('x', prefixLen) + "😀\x7f&<>\"'\r\n\t";
            byte[] utf8 = Encoding.UTF8.GetBytes(value);

            var expectedSink = new ArrayBufferWriter<byte>();
            var expectedWriter = new Utf8XmlWriter(expectedSink, 8, 64, 8, 65536, namespaceMode: namespaceMode);
            expectedWriter.StartElement("r");
            expectedWriter.Attribute("a", value);
            expectedWriter.Text(value);
            expectedWriter.EndElement();
            expectedWriter.Complete();

            var actualSink = new ArrayBufferWriter<byte>();
            var actualWriter = new Utf8XmlWriter(actualSink, 8, 64, 8, 65536, namespaceMode: namespaceMode);
            actualWriter.StartElement("r");
            actualWriter.AttributeUtf8("a", utf8);
            actualWriter.TextUtf8(utf8);
            actualWriter.EndElement();
            actualWriter.Complete();

            Assert.Equal(expectedSink.WrittenSpan.ToArray(), actualSink.WrittenSpan.ToArray());
        }

        // Reject literal U+FFFE, U+FFFF, C0 controls, and surrogate UTF-8 in both TextUtf8 and AttributeUtf8.
        foreach (byte[] bad in new byte[][]
        {
            [0xEF, 0xBF, 0xBE],
            [0xEF, 0xBF, 0xBF],
            [0xED, 0xA0, 0x80],
            [0x00],
            [0x0B],
            [0xC2],
        })
        {
            var s1 = new ArrayBufferWriter<byte>();
            var w1 = new Utf8XmlWriter(s1, 8, 64, 8, 4096, namespaceMode: namespaceMode);
            w1.StartElement("r");
            Assert.Throws<ArgumentException>(() => w1.TextUtf8(bad));

            var s2 = new ArrayBufferWriter<byte>();
            var w2 = new Utf8XmlWriter(s2, 8, 64, 8, 4096, namespaceMode: namespaceMode);
            w2.StartElement("r");
            Assert.Throws<ArgumentException>(() => w2.AttributeUtf8("a", bad));
        }
    }

    // #429: FifthEditionXmlWriter TextWriter/attribute staging/WriteChars & Utf8XmlNamespaceScope

    [Fact]
    public void Issue429_FifthEditionXmlWriter_attribute_staging_WriteChars_and_TextWriter_sinks_match()
    {
        var options = new XmlSerializerOptions();
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using var customTw = new PlainTextWriter();
        using var ms = new MemoryStream();

        void Drive(CoreXmlWriter writer)
        {
            writer.WriteStartElement("r");
            writer.WriteStartAttribute("empty");
            writer.WriteEndAttribute();
            writer.WriteStartAttribute("single");
            writer.WriteString("");
            writer.WriteString("one");
            writer.WriteString("");
            writer.WriteEndAttribute();
            writer.WriteStartAttribute("multi");
            writer.WriteString("a&");
            writer.WriteChars(['x', 'b', '<', 'c', 'y'], 1, 3);
            writer.WriteString("d");
            writer.WriteEndAttribute();
            writer.WriteStartAttribute("big");
            writer.WriteString(new string('z', 5000));
            writer.WriteEndAttribute();
            writer.WriteStartAttribute("afterBig");
            writer.WriteString("ok");
            writer.WriteEndAttribute();
            writer.WriteChars("_é&😀_".ToCharArray(), 1, 4);
            writer.WriteEndElement();
            writer.Flush();
        }

        using (var w1 = options.CreateCandidateWriter(sw)) Drive(w1);
        using (var w2 = options.CreateCandidateWriter(customTw)) Drive(w2);
        using (var w3 = options.CreateCandidateWriter(ms)) Drive(w3);

        string expected = $"<r empty=\"\" single=\"one\" multi=\"a&amp;b&lt;cd\" big=\"{new string('z', 5000)}\" afterBig=\"ok\">é&amp;😀</r>";
        Assert.Equal(expected, sw.ToString());
        Assert.Equal(expected, customTw.ToString());
        Assert.Equal(expected, Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public void Issue429_Utf8XmlNamespaceScope_handles_varied_attribute_counts_and_undo_rollback()
    {
        // Test <= 8 and > 8 lexical/prefixed attributes and nested namespace scopes + rollback.
        foreach (int count in new[] { 1, 2, 8, 12 })
        {
            var sb = new StringBuilder("<r xmlns:p=\"urn:p\" xmlns:q=\"urn:q\"");
            for (int i = 0; i < count; i++)
                sb.Append(CultureInfo.InvariantCulture, $" p:a{i}=\"{i}\"");
            sb.Append("><c xmlns:p=\"urn:p2\" p:x=\"1\"/><d p:y=\"2\"/></r>");

            byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
            var reader = new Utf8XmlReader(namespaceAware: true);
            var tokens = reader.Feed(utf8, finalBlock: true, out int consumed);
            Assert.Equal(utf8.Length, consumed);
            Assert.Equal(count + 2 + 2 + 1, tokens.Count(t => t.Kind is Utf8XmlReader.TokenKind.Attribute or Utf8XmlReader.TokenKind.NamespaceDeclaration));

            // Duplicate expanded attribute across distinct prefixes must fail cleanly at any count.
            var dup = new StringBuilder("<r xmlns:p=\"urn:same\" xmlns:q=\"urn:same\"");
            for (int i = 0; i < count; i++)
                dup.Append(CultureInfo.InvariantCulture, $" p:a{i}=\"{i}\"");
            dup.Append(" q:a0=\"dup\"/>");
            var rDup = new Utf8XmlReader(namespaceAware: true);
            Assert.Throws<FormatException>(() => rDup.Feed(Encoding.UTF8.GetBytes(dup.ToString()), true, out _));
        }
    }

    private sealed class PlainTextWriter : TextWriter
    {
        private readonly StringBuilder _sb = new();
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => _sb.Append(value);
        public override void Write(char[] buffer, int index, int count) => _sb.Append(buffer, index, count);
        public override void Write(ReadOnlySpan<char> buffer) => _sb.Append(buffer);
        public override void Write(string? value) => _sb.Append(value);
        public override string ToString() => _sb.ToString();
    }

    private sealed class SubclassedStringWriter : StringWriter
    {
        public int StringWrites { get; private set; }
        public SubclassedStringWriter() : base(CultureInfo.InvariantCulture) { }
        public override void Write(string? value)
        {
            StringWrites++;
            base.Write(value);
        }
    }

    private sealed class ExactSizeHintSink : IBufferWriter<byte>
    {
        private readonly List<byte> _bytes = new();
        private byte[] _scratch = Array.Empty<byte>();
        private int _pending;
        public readonly List<int> RequestedSizes = new();
        public byte[] ToArray() => _bytes.ToArray();

        public void Advance(int count)
        {
            if (count < 0 || count > _pending) throw new ArgumentOutOfRangeException(nameof(count));
            for (int i = 0; i < count; i++) _bytes.Add(_scratch[i]);
            _pending = 0;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            int size = Math.Max(1, sizeHint);
            RequestedSizes.Add(size);
            if (_scratch.Length < size) _scratch = new byte[size];
            _pending = size;
            return _scratch.AsMemory(0, size);
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
    }

    private sealed class UndersizedSpanSink(int maxSpanLength) : IBufferWriter<byte>
    {
        private readonly byte[] _scratch = new byte[maxSpanLength];
        public int Advances { get; private set; }
        public void Advance(int count) => Advances++;
        public Memory<byte> GetMemory(int sizeHint = 0) => _scratch;
        public Span<byte> GetSpan(int sizeHint = 0) => _scratch;
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
        public Segment Add(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    // Adversarial Gate 2 Challenge Tests (#424-#429)

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue424_WriteNode_matches_native_XmlWriter_with_OmitXmlDeclaration_and_prolog_nodes(bool textWriter)
    {
        const string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><!--pre--><?pi before?><root a=\"1\"><child /></root><!--post-->";
        var options = new XmlSerializerOptions();
        using var reader = options.CreateReader(new StringReader(xml));
        using var ms = new MemoryStream();
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = textWriter ? options.CreateCandidateWriter(sw) : options.CreateCandidateWriter(ms))
        {
            writer.WriteNode(reader, defattr: false);
            writer.Flush();
        }
        string actual = textWriter ? sw.ToString() : Encoding.UTF8.GetString(ms.ToArray());

        using var nativeReader = XmlReader.Create(new StringReader(xml));
        using var nativeSw = new StringWriter(CultureInfo.InvariantCulture);
        using (var nativeWriter = XmlWriter.Create(nativeSw, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            ConformanceLevel = ConformanceLevel.Document
        }))
        {
            nativeWriter.WriteNode(nativeReader, defattr: false);
        }
        Assert.Equal(nativeSw.ToString(), actual);
    }

    [Fact]
    public void Issue424_WriteProcessingInstruction_xml_rejects_duplicates_order_control_chars_and_double_decl()
    {
        var options = new XmlSerializerOptions();
        foreach (string bad in new[]
        {
            "version='1.0' standalone='yes' encoding='utf-8'",
            "version='1.0' encoding='utf-8' encoding='utf-8'",
            "version='1.0' standalone='yes' standalone='no'",
            "version='1.0' standalone='YES'",
            "version='1.0' e='x'",
            "version='1.0' s='yes'",
            "version='1.0'\u0000",
            "version='1.0'\uD800",
            "version='1.0'\uFFFE",
        })
        {
            using var ms = new MemoryStream();
            using var w = options.CreateCandidateWriter(ms);
            Assert.Throws<ArgumentException>(() => w.WriteProcessingInstruction("xml", bad));
            Assert.Equal(CoreXmlWriteState.Error, w.WriteState);
            Assert.Equal(0, ms.Length);
        }

        // Calling WriteProcessingInstruction("xml", ...) twice must reject the second one.
        using var ms2 = new MemoryStream();
        using var w2 = options.CreateCandidateWriter(ms2);
        w2.WriteProcessingInstruction("xml", "  version = '1.0' \t encoding = 'UTF-8'  standalone = 'no'  ");
        Assert.Equal(CoreXmlWriteState.Prolog, w2.WriteState);
        Assert.Throws<ArgumentException>(() => w2.WriteProcessingInstruction("xml", "version='1.0'"));
        Assert.Equal(CoreXmlWriteState.Error, w2.WriteState);
        Assert.Equal(0, ms2.Length);

        // WriteNode starting on an XmlDeclaration after a comment must fault.
        using var r = options.CreateReader(new StringReader("<?xml version='1.0'?><r/>"));
        using var ms3 = new MemoryStream();
        using var w3 = options.CreateCandidateWriter(ms3);
        w3.WriteComment("prior");
        Assert.Throws<ArgumentException>(() => w3.WriteNode(r, defattr: false));
        Assert.Equal(CoreXmlWriteState.Error, w3.WriteState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue425_WriteStartAttribute_unbound_and_explicit_empty_match_XmlWellFormedWriter(bool textWriter)
    {
        var options = new XmlSerializerOptions();

        // Direct WriteStartAttribute("unbound", "a", null) must throw ArgumentException and fault.
        using var msErr = new MemoryStream();
        using var swErr = new StringWriter(CultureInfo.InvariantCulture);
        using (var wErr = textWriter ? options.CreateCandidateWriter(swErr) : options.CreateCandidateWriter(msErr))
        {
            wErr.WriteStartElement("root");
            Assert.Throws<ArgumentException>(() => wErr.WriteStartAttribute("unbound", "a", null));
            Assert.Equal(CoreXmlWriteState.Error, wErr.WriteState);
        }
        Assert.Equal(0, msErr.Length);
        Assert.Equal("", swErr.ToString());

        // Invalid prefix with explicit ns = "" must still throw ArgumentException.
        foreach (string badPrefix in new[] { "1bad", "a:b" })
        {
            using var msBad = new MemoryStream();
            using var wBad = options.CreateCandidateWriter(msBad);
            wBad.WriteStartElement("root");
            Assert.Throws<ArgumentException>(() => wBad.WriteAttributeString(badPrefix, "a", "", "v"));
            Assert.Equal(CoreXmlWriteState.Error, wBad.WriteState);
        }

        // xml prefix with empty ns must still throw ArgumentException.
        using (var msXml = new MemoryStream())
        using (var wXml = options.CreateCandidateWriter(msXml))
        {
            wXml.WriteStartElement("root");
            Assert.Throws<ArgumentException>(() => wXml.WriteAttributeString("xml", "lang", "", "en"));
            Assert.Equal(CoreXmlWriteState.Error, wXml.WriteState);
        }

        // Explicit ns = "" drops both bound and unbound prefixes, matching XmlWriter.
        using var msOk = new MemoryStream();
        using var swOk = new StringWriter(CultureInfo.InvariantCulture);
        using (var wOk = textWriter ? options.CreateCandidateWriter(swOk) : options.CreateCandidateWriter(msOk))
        {
            wOk.WriteStartElement("p", "root", "urn:p");
            wOk.WriteStartAttribute("p", "droppedBound", "");
            wOk.WriteString("1");
            wOk.WriteEndAttribute();
            wOk.WriteAttributeString("unbound", "droppedUnbound", "", "2");
            wOk.WriteAttributeString("xml", "space", null, "preserve");
            Assert.Equal(CoreXmlSpace.Preserve, wOk.XmlSpace);
            wOk.WriteAttributeString("xmlns", "q", "", "urn:q");
            wOk.WriteEndElement();
        }
        string actual = textWriter ? swOk.ToString() : Encoding.UTF8.GetString(msOk.ToArray());

        using var nativeSw = new StringWriter(CultureInfo.InvariantCulture);
        using (var native = XmlWriter.Create(nativeSw, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            native.WriteStartElement("p", "root", "urn:p");
            native.WriteStartAttribute("p", "droppedBound", "");
            native.WriteString("1");
            native.WriteEndAttribute();
            native.WriteAttributeString("unbound", "droppedUnbound", "", "2");
            native.WriteAttributeString("xml", "space", null, "preserve");
            native.WriteAttributeString("xmlns", "q", "", "urn:q");
            native.WriteEndElement();
        }
        Assert.Equal(nativeSw.ToString(), actual);

        // Settings-null direct FifthEditionXmlWriter remains strict on ns = "".
        var directSink = new ArrayBufferWriter<byte>();
        using var direct = new FifthEditionXmlWriter(directSink, namespaceAware: true);
        direct.WriteStartElement("p", "root", "urn:p");
        Assert.Throws<ArgumentException>(() => direct.WriteAttributeString("p", "a", "", "v"));
    }

    [Fact]
    public void Issue426_literal_CR_never_entitized_and_validation_enforced()
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using (var writer = options.CreateCandidateWriter(ms))
        {
            writer.WriteComment("\r\n\r\n");
            writer.WriteStartElement("r");
            writer.WriteCData("\r\n\r\n");
            writer.WriteProcessingInstruction("p1", " ");
            writer.WriteProcessingInstruction("p2", "\t");
            writer.WriteProcessingInstruction("p3", "\r\n");
            writer.WriteProcessingInstruction("p4", "");
            writer.WriteProcessingInstruction("p5", null);
            writer.WriteEndElement();
        }
        string actual = Encoding.UTF8.GetString(ms.ToArray());
        Assert.DoesNotContain("&#xD;", actual, StringComparison.Ordinal);

        using var nativeSw = new StringWriter(CultureInfo.InvariantCulture);
        using (var native = XmlWriter.Create(nativeSw, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        }))
        {
            native.WriteComment("\r\n\r\n");
            native.WriteStartElement("r");
            native.WriteCData("\r\n\r\n");
            native.WriteProcessingInstruction("p1", " ");
            native.WriteProcessingInstruction("p2", "\t");
            native.WriteProcessingInstruction("p3", "\r\n");
            native.WriteProcessingInstruction("p4", "");
            native.WriteProcessingInstruction("p5", null);
            native.WriteEndElement();
        }
        Assert.Equal(nativeSw.ToString(), actual);

        // -- in comment and ?> in PI still reject on factory writer.
        using (var msBadC = new MemoryStream())
        using (var wBadC = options.CreateCandidateWriter(msBadC))
        {
            wBadC.WriteStartElement("r");
            Assert.Throws<ArgumentException>(() => wBadC.WriteComment("a--b"));
            Assert.Equal(CoreXmlWriteState.Error, wBadC.WriteState);
        }
        using (var msBadP = new MemoryStream())
        using (var wBadP = options.CreateCandidateWriter(msBadP))
        {
            wBadP.WriteStartElement("r");
            Assert.Throws<ArgumentException>(() => wBadP.WriteProcessingInstruction("pi", "a?>b"));
            Assert.Equal(CoreXmlWriteState.Error, wBadP.WriteState);
        }
        // ]]> in non-splitting direct Utf8XmlWriter.CData still rejects.
        var directSink = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(directSink, 8, 64, 8, 4096, lexicalMode: true);
        direct.StartElement("r");
        Assert.Throws<ArgumentException>(() => direct.CData("a]]>b"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue427_Utf8XmlReader_stops_at_exact_overflowing_scalar_and_astral_boundary(bool namespaceAware)
    {
        // Verify consumed stops at the exact 9th 'b' byte (consumed = 3 + 990 + 3 + 9 = 1005),
        // proving buffer never grows past remaining MaxOutputCharacters (1000 - 992 = 8).
        var limits = new Utf8XmlReader.Limits(MaxOutputCharacters: 1000, MaxTokenScalars: 10000, MaxDocumentBytes: 20000);
        byte[] payload = Encoding.UTF8.GetBytes("<r>" + new string('a', 990) + "<b>" + new string('b', 999) + "</b></r>");

        var r1 = new Utf8XmlReader(limits, namespaceAware: namespaceAware);
        int consumed1 = 0;
        Assert.Throws<Utf8XmlReader.PolicyException>(() => r1.Feed(payload, finalBlock: true, out consumed1));
        Assert.Equal(3 + 990 + 3 + 9, consumed1);

        // Multi-segment ReadOnlySequence<byte> with 1-byte segments stops at the exact same offset.
        var rSeq = new Utf8XmlReader(limits, namespaceAware: namespaceAware);
        var head = new Segment(payload.AsMemory(0, 1));
        var tail = head;
        for (int i = 1; i < payload.Length; i++)
            tail = tail.Add(payload.AsMemory(i, 1));
        var seq = new ReadOnlySequence<byte>(head, 0, tail, tail.Memory.Length);
        SequencePosition seqConsumed = default;
        Assert.Throws<Utf8XmlReader.PolicyException>(() => rSeq.Feed(seq, finalBlock: true, out seqConsumed));
        Assert.Equal(3 + 990 + 3 + 9, seq.Slice(0, seqConsumed).Length);

        // Exact boundary with astral surrogate pair (n = 2) in text and element name:
        byte[] astralPass = Encoding.UTF8.GetBytes("<r>aa😀</r>");
        Assert.Equal(3, new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 6), namespaceAware: namespaceAware).Feed(astralPass, true, out _).Length);
        byte[] astralNamePass = Encoding.UTF8.GetBytes("<\U00010000/>");
        Assert.Equal(2, new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 4), namespaceAware: namespaceAware).Feed(astralNamePass, true, out _).Length);
        Assert.Throws<Utf8XmlReader.PolicyException>(() =>
            new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 3), namespaceAware: namespaceAware).Feed(astralNamePass, true, out _));

        // "<r>a<b>" = 7 bytes -> output = 3; MaxOutputCharacters = 4 leaves 1 char, "😀" needs 2 -> fails at offset 11.
        byte[] astralText = Encoding.UTF8.GetBytes("<r>a<b>😀</b></r>");
        var rAstral = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 4), namespaceAware: namespaceAware);
        int astralConsumed = 0;
        Assert.Throws<Utf8XmlReader.PolicyException>(() => rAstral.Feed(astralText, true, out astralConsumed));
        Assert.Equal(11, astralConsumed);

        // Attribute, CDATA, PI, and comment with astral pair at MaxOutputCharacters - 1.
        foreach (string xml in new[]
        {
            "<r a='x' b='😀'/>",
            "<r>x<!--😀--></r>",
            "<r>x<![CDATA[😀]]></r>",
            "<r>x<?p 😀?></r>"
        })
        {
            int tightLimit = xml.Contains("a='x'") ? 5 : xml.Contains("<?p") ? 4 : 3;
            var rl = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: tightLimit), namespaceAware: namespaceAware, lexicalMode: true);
            byte[] bytes = Encoding.UTF8.GetBytes(xml);
            var ex = Assert.Throws<Utf8XmlReader.PolicyException>(() => rl.Feed(bytes, true, out _));
            Assert.Equal(Utf8XmlReader.FailureKind.ResourceLimit, ex.Kind);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Issue428_TextUtf8_and_AttributeUtf8_exact_maxDocumentBytes_and_escape_expansion(bool namespaceMode, bool startOpen)
    {
        if (startOpen)
        {
            var fitSink = new ArrayBufferWriter<byte>();
            var fit = new Utf8XmlWriter(fitSink, 8, 64, 8, maxDocumentBytes: 6, namespaceMode: namespaceMode);
            fit.StartElement("r");
            fit.TextUtf8("abc"u8);
            Assert.Equal("<r>abc"u8.ToArray(), fitSink.WrittenSpan.ToArray());

            var overSink = new ArrayBufferWriter<byte>();
            var over = new Utf8XmlWriter(overSink, 8, 64, 8, maxDocumentBytes: 5, namespaceMode: namespaceMode);
            over.StartElement("r");
            byte[] before = overSink.WrittenSpan.ToArray();
            Assert.Throws<InvalidOperationException>(() => over.TextUtf8("abc"u8));
            Assert.Equal(before, overSink.WrittenSpan.ToArray());
            Assert.DoesNotContain((byte)'>', overSink.WrittenSpan.ToArray());
        }
        else
        {
            var fitSink = new ArrayBufferWriter<byte>();
            var fit = new Utf8XmlWriter(fitSink, 8, 64, 8, maxDocumentBytes: 6, namespaceMode: namespaceMode);
            fit.StartElement("r");
            fit.Text("");
            fit.TextUtf8("abc"u8);
            Assert.Equal("<r>abc"u8.ToArray(), fitSink.WrittenSpan.ToArray());

            var overSink = new ArrayBufferWriter<byte>();
            var over = new Utf8XmlWriter(overSink, 8, 64, 8, maxDocumentBytes: 5, namespaceMode: namespaceMode);
            over.StartElement("r");
            over.Text("");
            byte[] before = overSink.WrittenSpan.ToArray();
            Assert.Throws<InvalidOperationException>(() => over.TextUtf8("abc"u8));
            Assert.Equal(before, overSink.WrittenSpan.ToArray());
        }

        // Escape expansion exceeding remaining quota ("&" -> "&amp;" = 5 bytes, remaining = 4).
        var escTextSink = new ArrayBufferWriter<byte>();
        var escTextWriter = new Utf8XmlWriter(escTextSink, 8, 64, 8, maxDocumentBytes: 7, namespaceMode: namespaceMode);
        escTextWriter.StartElement("r");
        Assert.Throws<InvalidOperationException>(() => escTextWriter.TextUtf8("&"u8));

        // AttributeUtf8 exact quota: "<r a=\"xy\"/>" = 11 bytes.
        var attrFitSink = new ArrayBufferWriter<byte>();
        var attrFit = new Utf8XmlWriter(attrFitSink, 8, 64, 8, maxDocumentBytes: 11, namespaceMode: namespaceMode);
        attrFit.StartElement("r");
        attrFit.AttributeUtf8("a", "xy"u8);
        attrFit.EndElement();
        attrFit.Complete();
        Assert.Equal("<r a=\"xy\"/>"u8.ToArray(), attrFitSink.WrittenSpan.ToArray());

        var attrOverSink = new ArrayBufferWriter<byte>();
        var attrOver = new Utf8XmlWriter(attrOverSink, 8, 64, 8, maxDocumentBytes: 10, namespaceMode: namespaceMode);
        attrOver.StartElement("r");
        Assert.Throws<InvalidOperationException>(() =>
        {
            attrOver.AttributeUtf8("a", "xy"u8);
            attrOver.EndElement();
        });

        // AttributeUtf8 escape expansion exceeding quota ("&" -> "&amp;").
        var attrEscSink = new ArrayBufferWriter<byte>();
        var attrEsc = new Utf8XmlWriter(attrEscSink, 8, 64, 8, maxDocumentBytes: 11, namespaceMode: namespaceMode);
        attrEsc.StartElement("r");
        Assert.Throws<InvalidOperationException>(() => attrEsc.AttributeUtf8("a", "&"u8));
        if (namespaceMode) Assert.Empty(attrEscSink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Issue428_TextUtf8_chunk_boundaries_bracketSuffix_and_small_span_sinks()
    {
        // Split "]]>" across TextUtf8("a]") + TextUtf8("]>") escapes '>' cleanly.
        var okSink = new ArrayBufferWriter<byte>();
        var okWriter = new Utf8XmlWriter(okSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        okWriter.StartElement("r");
        okWriter.TextUtf8("a]"u8);
        okWriter.TextUtf8("]>"u8);
        okWriter.ElementContentFragment(">");
        okWriter.EndElement();
        okWriter.Complete();
        Assert.Equal("<r>a]]&gt;></r>"u8.ToArray(), okSink.WrittenSpan.ToArray());

        // Split "]]>" straddling 1024-byte stackalloc boundary before ElementContentFragment(">").
        var straddleSink = new ArrayBufferWriter<byte>();
        var straddleWriter = new Utf8XmlWriter(straddleSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        straddleWriter.StartElement("r");
        straddleWriter.TextUtf8(Encoding.UTF8.GetBytes(new string('a', 1023) + "]]"));
        Assert.ThrowsAny<XmlProcessingException>(() => straddleWriter.ElementContentFragment(">"));

        // Non-']' after "]]" resets _bracketSuffix so ElementContentFragment(">") succeeds.
        var resetSink = new ArrayBufferWriter<byte>();
        var resetWriter = new Utf8XmlWriter(resetSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        resetWriter.StartElement("r");
        resetWriter.TextUtf8(Encoding.UTF8.GetBytes(new string('a', 1022) + "]]"));
        resetWriter.TextUtf8("b"u8);
        resetWriter.ElementContentFragment(">");
        resetWriter.EndElement();
        resetWriter.Complete();
        Assert.Equal(Encoding.UTF8.GetBytes("<r>" + new string('a', 1022) + "]]b></r>"), resetSink.WrittenSpan.ToArray());

        // Multi-byte UTF-8 (Omega, CJK, emoji) + escapes straddling 1024-byte chunks with ExactSizeHintSink (including 1-3 byte spans).
        foreach (int prefixLen in new[] { 1020, 1021, 1022, 1023, 1024, 1025 })
        {
            string payload = new string('a', prefixLen) + "Ω漢😀<>&\"\r\n\t" + new string('漢', 400);
            byte[] utf8 = Encoding.UTF8.GetBytes(payload);

            var expectedSink = new ArrayBufferWriter<byte>();
            var expectedWriter = new Utf8XmlWriter(expectedSink, 8, 64, 8, 65536, namespaceMode: true);
            expectedWriter.StartElement("r");
            expectedWriter.Attribute("a", payload);
            expectedWriter.Text(payload);
            expectedWriter.EndElement();
            expectedWriter.Complete();

            var exactSink = new ExactSizeHintSink();
            var actualWriter = new Utf8XmlWriter(exactSink, 8, 64, 8, 65536, namespaceMode: true);
            actualWriter.StartElement("r");
            actualWriter.AttributeUtf8("a", utf8);
            actualWriter.TextUtf8(utf8);
            actualWriter.EndElement();
            actualWriter.Complete();

            Assert.Equal(expectedSink.WrittenSpan.ToArray(), exactSink.ToArray());
            Assert.Contains(1, exactSink.RequestedSizes);
        }

        // Undersized sink returning 2 bytes when >2 bytes are written rejects cleanly and faults.
        var badSink = new UndersizedSpanSink(maxSpanLength: 2);
        var badWriter = new Utf8XmlWriter(badSink, 8, 64, 8, 4096);
        badWriter.StartElement("r");
        badWriter.Text("a");
        Assert.Throws<InvalidOperationException>(() => badWriter.TextUtf8("abcd"u8));
        Assert.Throws<InvalidOperationException>(() => badWriter.EndElement());
    }

    [Fact]
    public void Issue429_BorrowedSink_large_chunks_SubclassedStringWriter_and_attribute_staging_resets()
    {
        var options = new XmlSerializerOptions();
        using var subSw = new SubclassedStringWriter();
        using var plainTw = new PlainTextWriter();

        string bigCjk = new string('漢', 3000);
        string bigAscii = new string('a', 5000);

        void Drive(CoreXmlWriter w)
        {
            w.WriteStartElement("r");
            w.WriteStartAttribute("multi");
            w.WriteString("s0");
            w.WriteChars(['_', 'x', '&', '<', '_'], 1, 3);
            w.WriteSurrogateCharEntity('\uDE00', '\uD83D');
            w.WriteCharEntity('\u03A9');
            w.WriteEntityRef("quot");
            w.WriteWhitespace(" \t");
            w.WriteEndAttribute();
            w.WriteAttributeString("singleAfterMulti", "plain");
            w.WriteStartAttribute("bigMulti");
            w.WriteString("head");
            w.WriteString(bigAscii);
            w.WriteEndAttribute();
            w.WriteAttributeString("singleAfterBig", "clean");
            w.WriteString(bigCjk);
            w.WriteChars(bigAscii.ToCharArray(), 0, bigAscii.Length);
            w.WriteEndElement();
            w.Flush();
        }

        using (var w1 = options.CreateCandidateWriter(subSw)) Drive(w1);
        using (var w2 = options.CreateCandidateWriter(plainTw)) Drive(w2);

        Assert.True(subSw.StringWrites > 0);
        string expected = $"<r multi=\"s0x&amp;&lt;😀Ω&quot; &#x9;\" singleAfterMulti=\"plain\" bigMulti=\"head{bigAscii}\" singleAfterBig=\"clean\">{bigCjk}{bigAscii}</r>";
        Assert.Equal(expected, subSw.ToString());
        Assert.Equal(expected, plainTw.ToString());
    }

    [Fact]
    public void Issue429_Utf8XmlNamespaceScope_nesting_large_counts_rollback_and_invalid_QNames()
    {
        var scope = new Utf8XmlNamespaceScope();

        // Depth 1: > 64 attributes to exercise lexicalScratch & expandedScratch reset thresholds.
        var wideAttrs = new List<KeyValuePair<string, string>>
        {
            new("xmlns:p", "urn:p1"),
            new("xmlns:q", "urn:q1"),
        };
        for (int i = 0; i < 66; i++)
            wideAttrs.Add(new($"p:a{i}", $"{i}"));
        scope.Push("p:r", wideAttrs);
        Assert.Equal("urn:p1", scope.ElementNamespace);
        Assert.Equal("urn:p1", scope.AttributeNamespaceValidated("p:a0"));

        // Depth 2: shadow p and default "", verify isolation.
        scope.Push("c", new KeyValuePair<string, string>[]
        {
            new("xmlns", "urn:def"),
            new("xmlns:p", "urn:p2"),
            new("p:x", "1"),
            new("q:y", "2"),
        });
        Assert.Equal("urn:def", scope.ElementNamespace);
        Assert.Equal("urn:p2", scope.AttributeNamespace("p:x"));
        Assert.Equal("urn:q1", scope.AttributeNamespace("q:y"));

        // Failed Push mid-way after declaring xmlns:temp and rebinding p must roll back completely!
        int countBeforeFailure = scope.RawBindingCount;
        Assert.Throws<FormatException>(() => scope.Push("p:bad", new KeyValuePair<string, string>[]
        {
            new("xmlns:p", "urn:p3"),
            new("xmlns:temp", "urn:temp"),
            new("unbound:z", "3"),
        }));
        Assert.Equal(countBeforeFailure, scope.RawBindingCount);
        Assert.Equal("urn:def", scope.ElementNamespace);
        Assert.Equal("urn:p2", scope.AttributeNamespace("p:x"));
        Assert.Throws<FormatException>(() => scope.AttributeNamespace("temp:x"));

        // Duplicate expanded attribute at count = 9 (> 8 prefixed threshold) also rolls back cleanly.
        var dupExpanded = new List<KeyValuePair<string, string>>
        {
            new("xmlns:p", "urn:same"),
            new("xmlns:q", "urn:same"),
        };
        for (int i = 0; i < 8; i++) dupExpanded.Add(new($"p:k{i}", $"{i}"));
        dupExpanded.Add(new("q:k0", "dup"));
        Assert.Throws<FormatException>(() => scope.Push("d", dupExpanded));
        Assert.Equal("urn:p2", scope.AttributeNamespace("p:x"));

        // Pop depth 2 -> depth 1 bindings restored.
        scope.Pop();
        Assert.Equal("urn:p1", scope.ElementNamespace);
        Assert.Equal("urn:p1", scope.AttributeNamespace("p:x"));

        // Pop depth 1 -> root empty scope restored.
        scope.Pop();
        Assert.Equal(2, scope.RawBindingCount); // "" and "xml"

        // Invalid QNames and reserved element prefix rejected cleanly.
        foreach (string badName in new[] { "", ":a", "a:", "a:b:c", "1a:b", "a:1b", "xmlns:a" })
            Assert.Throws<FormatException>(() => scope.Push(badName, Array.Empty<KeyValuePair<string, string>>()));
        foreach (string badAttr in new[] { "", ":a", "a:", "a:b:c", "1a:b", "a:1b" })
            Assert.Throws<FormatException>(() => scope.Push("r", [new(badAttr, "v")]));
    }
}
