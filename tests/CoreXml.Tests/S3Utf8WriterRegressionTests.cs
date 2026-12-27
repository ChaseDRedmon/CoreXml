using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class S3Utf8WriterRegressionTests
{
    [TestCase(false,"<?xml version=\"1.0\"?><root a=\"1\">text</root>")]
    [TestCase(true,"<?xml version=\"1.0\"?><root a=\"1\">text</root>")]
    [TestCase(false,"<?xml version='1.0' encoding='UTF-8' standalone='yes'?><root/>")]
    [TestCase(true,"<?xml version='1.0' encoding='iso-8859-1' standalone='no'?><root/>")]
    [TestCase(false,"<?xml version='1.2'?><root/>")]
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
        written.ShouldBe("<root" + (xml.Contains("a=\"1\"") ? " a=\"1\">text</root>" : " />"));
        reader.EOF.ShouldBeTrue();
    }

    [Test]
    public void Issue424_WriteProcessingInstruction_xml_validates_syntax_state_and_case()
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using var writer = options.CreateCandidateWriter(ms);
        writer.WriteState.ShouldBe(CoreXmlWriteState.Start);
        writer.WriteProcessingInstruction("xml", "version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"");
        writer.WriteState.ShouldBe(CoreXmlWriteState.Prolog);
        // Subsequent WriteStartDocument fails because Start state was already consumed.
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteStartDocument());
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);

        // Fourth Edition requires exactly version 1.0 even when OmitXmlDeclaration is true.
        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        using var ms4 = new MemoryStream();
        using var w4 = fourth.CreateCandidateWriter(ms4);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w4.WriteProcessingInstruction("xml", "version='1.2'"));
        w4.WriteState.ShouldBe(CoreXmlWriteState.Error);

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
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.WriteProcessingInstruction("xml", bad));
            w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        }

        // Exact lowercase "xml" only: "XML" and "xMl" must still throw ArgumentException.
        foreach (string cased in new[] { "XML", "xMl" })
        {
            using var s = new MemoryStream();
            using var w = options.CreateCandidateWriter(s);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.WriteProcessingInstruction(cased, "version='1.0'"));
            w.WriteState.ShouldBe(CoreXmlWriteState.Error);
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
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.WriteProcessingInstruction("xml", "version='1.0'"));
            w.WriteState.ShouldBe(CoreXmlWriteState.Error);
        }

        // Direct Utf8XmlWriter and settings-null CoreUtf8XmlWriter stay strict.
        var directSink = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(directSink, 8, 64, 8, 4096, lexicalMode: true);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct.ProcessingInstruction("xml", "version='1.0'"));

        var expSink = new ArrayBufferWriter<byte>();
        using var exp = new CoreUtf8XmlWriter(expSink, documentOperations: true);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => exp.WriteProcessingInstruction("xml", "version='1.0'"));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue425_unbound_attribute_prefix_with_null_namespace_throws_ArgumentException(bool textWriter)
    {
        var options = new XmlSerializerOptions();
        using var ms = new MemoryStream();
        using var sw = new StringWriter(CultureInfo.InvariantCulture);
        using var writer = textWriter ? options.CreateCandidateWriter(sw) : options.CreateCandidateWriter(ms);

        writer.WriteStartElement("root");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.WriteAttributeString("unbound", "attr", null, "1"));
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        ms.Length.ShouldBe(0);
        sw.ToString().ShouldBe("");
    }

    [Test]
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
        actual.ShouldBe("<p:root p:bound=\"1\" explicitEmpty=\"2\" xml:lang=\"en\" xmlns:q=\"urn:q\" xmlns:p=\"urn:p\" />");
    }
    [TestCase(false)]
    [TestCase(true)]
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
        actual.ShouldBe(nativeSw.ToString());
    }

    [Test]
    public void Issue426_direct_Utf8XmlWriter_and_settings_null_FifthEditionXmlWriter_remain_strict()
    {
        var sink = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(sink, 8, 64, 8, 4096, lexicalMode: true);
        direct.StartElement("r");
        direct.Text("");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct.Comment("a\rb"));

        var sink2 = new ArrayBufferWriter<byte>();
        var direct2 = new Utf8XmlWriter(sink2, 8, 64, 8, 4096, lexicalMode: true);
        direct2.StartElement("r");
        direct2.Text("");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct2.CData("a\r\nb"));

        var sink3 = new ArrayBufferWriter<byte>();
        var direct3 = new Utf8XmlWriter(sink3, 8, 64, 8, 4096, lexicalMode: true);
        direct3.StartElement("r");
        direct3.Text("");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct3.ProcessingInstruction("p", " data"));

        var expSink = new ArrayBufferWriter<byte>();
        using var exp = new CoreUtf8XmlWriter(expSink, splitCDataSections: true);
        exp.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => exp.WriteCData("a\r\nb"));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue428_TextUtf8_enforces_maxDocumentBytes_upfront_before_closing_pending_start_tag(bool namespaceMode)
    {
        var sink = new ArrayBufferWriter<byte>();
        // "<r>" = 3 bytes; maxDocumentBytes = 5 leaves only 2 bytes after closing start tag.
        var writer = new Utf8XmlWriter(sink, 8, 64, 8, maxDocumentBytes: 5, namespaceMode: namespaceMode);
        writer.StartElement("r");
        byte[] before = sink.WrittenSpan.ToArray();

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.TextUtf8("abc"u8));
        sink.WrittenSpan.ToArray().ShouldBe(before);
        sink.WrittenSpan.ToArray().ShouldNotContain((byte)'>');
    }

    [Test]
    public void Issue428_TextUtf8_updates_bracketSuffix_so_split_cdata_end_before_Raw_is_rejected()
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = new Utf8XmlWriter(sink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        writer.StartElement("r");
        writer.TextUtf8("a]]"u8);
        Should.Throw<XmlProcessingException>(() => writer.ElementContentFragment(">b"));

        var sink2 = new ArrayBufferWriter<byte>();
        var writer2 = new Utf8XmlWriter(sink2, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        writer2.StartElement("r");
        writer2.TextUtf8("a]"u8);
        writer2.TextUtf8("]"u8);
        Should.Throw<XmlProcessingException>(() => writer2.ElementContentFragment(">b"));
    }
    [TestCase(false)]
    [TestCase(true)]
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

            actualSink.WrittenSpan.ToArray().ShouldBe(expectedSink.WrittenSpan.ToArray());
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
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w1.TextUtf8(bad));

            var s2 = new ArrayBufferWriter<byte>();
            var w2 = new Utf8XmlWriter(s2, 8, 64, 8, 4096, namespaceMode: namespaceMode);
            w2.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w2.AttributeUtf8("a", bad));
        }
    }

    // #429: CoreUtf8XmlWriter TextWriter/attribute staging/WriteChars & Utf8XmlNamespaceScope

    [Test]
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
        sw.ToString().ShouldBe(expected);
        customTw.ToString().ShouldBe(expected);
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe(expected);
    }

    [Test]
    public void Issue429_Utf8XmlNamespaceScope_handles_varied_attribute_counts_and_undo_rollback()
    {
        // Test <= 8 and > 8 lexical/prefixed attributes and nested namespace scopes + rollback.
        foreach (int count in new[] { 1, 2, 8, 12 })
        {
            var sb = new StringBuilder("<r xmlns:p=\"urn:p\" xmlns:q=\"urn:q\"");
            for (int i = 0; i < count; i++)
                sb.Append(CultureInfo.InvariantCulture, $" p:a{i}=\"{i}\"");
            sb.Append("><c xmlns:p=\"urn:p2\" p:x=\"1\"/><d p:y=\"2\"/></r>");

            var sink = new ArrayBufferWriter<byte>();
            var writer = new Utf8XmlWriter(sink, 8, 64, 32, 4096, namespaceMode: true);
            writer.StartElement("r");
            writer.Attribute("xmlns:p", "urn:p");
            writer.Attribute("xmlns:q", "urn:q");
            for (int i = 0; i < count; i++)
                writer.Attribute($"p:a{i}", i.ToString(CultureInfo.InvariantCulture));
            writer.StartElement("c");
            writer.Attribute("xmlns:p", "urn:p2");
            writer.Attribute("p:x", "1");
            writer.EndElement();
            writer.StartElement("d");
            writer.Attribute("p:y", "2");
            writer.EndElement();
            writer.EndElement();
            writer.Complete();

            byte[] utf8 = sink.WrittenSpan.ToArray();
            Encoding.UTF8.GetString(utf8).ShouldBe(sb.ToString());
            var tokens = PullTokenTestHelper.ReadAll(utf8);
            tokens.Count(t => t.Kind is PullTokenKind.Attribute or PullTokenKind.NamespaceDeclaration).ShouldBe(count + 2 + 2 + 1);

            // Duplicate expanded attribute across distinct prefixes must fail cleanly at any count.
            var dupSink = new ArrayBufferWriter<byte>();
            var dupWriter = new Utf8XmlWriter(dupSink, 8, 64, 32, 4096, namespaceMode: true);
            dupWriter.StartElement("r");
            dupWriter.Attribute("xmlns:p", "urn:same");
            dupWriter.Attribute("xmlns:q", "urn:same");
            for (int i = 0; i < count; i++)
                dupWriter.Attribute($"p:a{i}", i.ToString(CultureInfo.InvariantCulture));
            dupWriter.Attribute("q:a0", "dup");
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => dupWriter.EndElement());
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
    [TestCase(false)]
    [TestCase(true)]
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
        actual.ShouldBe(nativeSw.ToString());
    }

    [Test]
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
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.WriteProcessingInstruction("xml", bad));
            w.WriteState.ShouldBe(CoreXmlWriteState.Error);
            ms.Length.ShouldBe(0);
        }

        // Calling WriteProcessingInstruction("xml", ...) twice must reject the second one.
        using var ms2 = new MemoryStream();
        using var w2 = options.CreateCandidateWriter(ms2);
        w2.WriteProcessingInstruction("xml", "  version = '1.0' \t encoding = 'UTF-8'  standalone = 'no'  ");
        w2.WriteState.ShouldBe(CoreXmlWriteState.Prolog);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w2.WriteProcessingInstruction("xml", "version='1.0'"));
        w2.WriteState.ShouldBe(CoreXmlWriteState.Error);
        ms2.Length.ShouldBe(0);

        // WriteNode starting on an XmlDeclaration after a comment must fault.
        using var r = options.CreateReader(new StringReader("<?xml version='1.0'?><r/>"));
        using var ms3 = new MemoryStream();
        using var w3 = options.CreateCandidateWriter(ms3);
        w3.WriteComment("prior");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w3.WriteNode(r, defattr: false));
        w3.WriteState.ShouldBe(CoreXmlWriteState.Error);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue425_WriteStartAttribute_unbound_and_explicit_empty_match_XmlWellFormedWriter(bool textWriter)
    {
        var options = new XmlSerializerOptions();

        // Direct WriteStartAttribute("unbound", "a", null) must throw ArgumentException and fault.
        using var msErr = new MemoryStream();
        using var swErr = new StringWriter(CultureInfo.InvariantCulture);
        using (var wErr = textWriter ? options.CreateCandidateWriter(swErr) : options.CreateCandidateWriter(msErr))
        {
            wErr.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wErr.WriteStartAttribute("unbound", "a", null));
            wErr.WriteState.ShouldBe(CoreXmlWriteState.Error);
        }
        msErr.Length.ShouldBe(0);
        swErr.ToString().ShouldBe("");

        // Invalid prefix with explicit ns = "" must still throw ArgumentException.
        foreach (string badPrefix in new[] { "1bad", "a:b" })
        {
            using var msBad = new MemoryStream();
            using var wBad = options.CreateCandidateWriter(msBad);
            wBad.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wBad.WriteAttributeString(badPrefix, "a", "", "v"));
            wBad.WriteState.ShouldBe(CoreXmlWriteState.Error);
        }

        // xml prefix with empty ns must still throw ArgumentException.
        using (var msXml = new MemoryStream())
        using (var wXml = options.CreateCandidateWriter(msXml))
        {
            wXml.WriteStartElement("root");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wXml.WriteAttributeString("xml", "lang", "", "en"));
            wXml.WriteState.ShouldBe(CoreXmlWriteState.Error);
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
            wOk.XmlSpace.ShouldBe(CoreXmlSpace.Preserve);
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
        actual.ShouldBe(nativeSw.ToString());

        // Settings-null direct CoreUtf8XmlWriter remains strict on ns = "".
        var directSink = new ArrayBufferWriter<byte>();
        using var direct = new CoreUtf8XmlWriter(directSink, namespaceAware: true);
        direct.WriteStartElement("p", "root", "urn:p");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct.WriteAttributeString("p", "a", "", "v"));
    }

    [Test]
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
        actual.ShouldNotContain("&#xD;",Shouldly.Case.Sensitive);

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
        actual.ShouldBe(nativeSw.ToString());

        // -- in comment and ?> in PI still reject on factory writer.
        using (var msBadC = new MemoryStream())
        using (var wBadC = options.CreateCandidateWriter(msBadC))
        {
            wBadC.WriteStartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wBadC.WriteComment("a--b"));
            wBadC.WriteState.ShouldBe(CoreXmlWriteState.Error);
        }
        using (var msBadP = new MemoryStream())
        using (var wBadP = options.CreateCandidateWriter(msBadP))
        {
            wBadP.WriteStartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wBadP.WriteProcessingInstruction("pi", "a?>b"));
            wBadP.WriteState.ShouldBe(CoreXmlWriteState.Error);
        }
        // ]]> in non-splitting direct Utf8XmlWriter.CData still rejects.
        var directSink = new ArrayBufferWriter<byte>();
        var direct = new Utf8XmlWriter(directSink, 8, 64, 8, 4096, lexicalMode: true);
        direct.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => direct.CData("a]]>b"));
    }
    [TestCase(false,true)]
    [TestCase(false,false)]
    [TestCase(true,true)]
    [TestCase(true,false)]
    public void Issue428_TextUtf8_and_AttributeUtf8_exact_maxDocumentBytes_and_escape_expansion(bool namespaceMode, bool startOpen)
    {
        if (startOpen)
        {
            var fitSink = new ArrayBufferWriter<byte>();
            var fit = new Utf8XmlWriter(fitSink, 8, 64, 8, maxDocumentBytes: 6, namespaceMode: namespaceMode);
            fit.StartElement("r");
            fit.TextUtf8("abc"u8);
            fitSink.WrittenSpan.ToArray().ShouldBe("<r>abc"u8.ToArray());

            var overSink = new ArrayBufferWriter<byte>();
            var over = new Utf8XmlWriter(overSink, 8, 64, 8, maxDocumentBytes: 5, namespaceMode: namespaceMode);
            over.StartElement("r");
            byte[] before = overSink.WrittenSpan.ToArray();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => over.TextUtf8("abc"u8));
            overSink.WrittenSpan.ToArray().ShouldBe(before);
            overSink.WrittenSpan.ToArray().ShouldNotContain((byte)'>');
        }
        else
        {
            var fitSink = new ArrayBufferWriter<byte>();
            var fit = new Utf8XmlWriter(fitSink, 8, 64, 8, maxDocumentBytes: 6, namespaceMode: namespaceMode);
            fit.StartElement("r");
            fit.Text("");
            fit.TextUtf8("abc"u8);
            fitSink.WrittenSpan.ToArray().ShouldBe("<r>abc"u8.ToArray());

            var overSink = new ArrayBufferWriter<byte>();
            var over = new Utf8XmlWriter(overSink, 8, 64, 8, maxDocumentBytes: 5, namespaceMode: namespaceMode);
            over.StartElement("r");
            over.Text("");
            byte[] before = overSink.WrittenSpan.ToArray();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => over.TextUtf8("abc"u8));
            overSink.WrittenSpan.ToArray().ShouldBe(before);
        }

        // Escape expansion exceeding remaining quota ("&" -> "&amp;" = 5 bytes, remaining = 4).
        var escTextSink = new ArrayBufferWriter<byte>();
        var escTextWriter = new Utf8XmlWriter(escTextSink, 8, 64, 8, maxDocumentBytes: 7, namespaceMode: namespaceMode);
        escTextWriter.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => escTextWriter.TextUtf8("&"u8));

        // AttributeUtf8 exact quota: "<r a=\"xy\"/>" = 11 bytes.
        var attrFitSink = new ArrayBufferWriter<byte>();
        var attrFit = new Utf8XmlWriter(attrFitSink, 8, 64, 8, maxDocumentBytes: 11, namespaceMode: namespaceMode);
        attrFit.StartElement("r");
        attrFit.AttributeUtf8("a", "xy"u8);
        attrFit.EndElement();
        attrFit.Complete();
        attrFitSink.WrittenSpan.ToArray().ShouldBe("<r a=\"xy\"/>"u8.ToArray());

        var attrOverSink = new ArrayBufferWriter<byte>();
        var attrOver = new Utf8XmlWriter(attrOverSink, 8, 64, 8, maxDocumentBytes: 10, namespaceMode: namespaceMode);
        attrOver.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            attrOver.AttributeUtf8("a", "xy"u8);
            attrOver.EndElement();
        });

        // AttributeUtf8 escape expansion exceeding quota ("&" -> "&amp;").
        var attrEscSink = new ArrayBufferWriter<byte>();
        var attrEsc = new Utf8XmlWriter(attrEscSink, 8, 64, 8, maxDocumentBytes: 11, namespaceMode: namespaceMode);
        attrEsc.StartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => attrEsc.AttributeUtf8("a", "&"u8));
        if (namespaceMode) attrEscSink.WrittenSpan.ToArray().ShouldBeEmpty();
    }

    [Test]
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
        okSink.WrittenSpan.ToArray().ShouldBe("<r>a]]&gt;></r>"u8.ToArray());

        // Split "]]>" straddling 1024-byte stackalloc boundary before ElementContentFragment(">").
        var straddleSink = new ArrayBufferWriter<byte>();
        var straddleWriter = new Utf8XmlWriter(straddleSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        straddleWriter.StartElement("r");
        straddleWriter.TextUtf8(Encoding.UTF8.GetBytes(new string('a', 1023) + "]]"));
        Should.Throw<XmlProcessingException>(() => straddleWriter.ElementContentFragment(">"));

        // Non-']' after "]]" resets _bracketSuffix so ElementContentFragment(">") succeeds.
        var resetSink = new ArrayBufferWriter<byte>();
        var resetWriter = new Utf8XmlWriter(resetSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
        resetWriter.StartElement("r");
        resetWriter.TextUtf8(Encoding.UTF8.GetBytes(new string('a', 1022) + "]]"));
        resetWriter.TextUtf8("b"u8);
        resetWriter.ElementContentFragment(">");
        resetWriter.EndElement();
        resetWriter.Complete();
        resetSink.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>" + new string('a', 1022) + "]]b></r>"));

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

            exactSink.ToArray().ShouldBe(expectedSink.WrittenSpan.ToArray());
            exactSink.RequestedSizes.ShouldContain(1);
        }

        // Undersized sink returning 2 bytes when >2 bytes are written rejects cleanly and faults.
        var badSink = new UndersizedSpanSink(maxSpanLength: 2);
        var badWriter = new Utf8XmlWriter(badSink, 8, 64, 8, 4096);
        badWriter.StartElement("r");
        badWriter.Text("a");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => badWriter.TextUtf8("abcd"u8));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => badWriter.EndElement());
    }

    [Test]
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

        (subSw.StringWrites > 0).ShouldBeTrue();
        string expected = $"<r multi=\"s0x&amp;&lt;😀Ω&quot; &#x9;\" singleAfterMulti=\"plain\" bigMulti=\"head{bigAscii}\" singleAfterBig=\"clean\">{bigCjk}{bigAscii}</r>";
        subSw.ToString().ShouldBe(expected);
        plainTw.ToString().ShouldBe(expected);
    }
    [TestCase(XmlVersion.Xml10)]
    [TestCase(XmlVersion.Xml11)]
    public void WriteCharEntity_InOpenAttribute_ValidatesAndWritesSpanWithoutStringAlloc(XmlVersion version)
    {
        var options = new XmlSerializerOptions { XmlVersion = version };
        using var sw = new PlainTextWriter();
        using (CoreXmlWriter w = options.CreateCandidateWriter(sw))
        {
            w.WriteStartElement("r");
            w.WriteStartAttribute("a");
            w.WriteCharEntity('\u03A9');
            w.WriteSurrogateCharEntity('\uDE00', '\uD83D');
            w.WriteEndAttribute();
            w.WriteEndElement();
            w.Flush();
        }
        sw.ToString().ShouldContain("a=\"Ω😀\"",Shouldly.Case.Sensitive);

        // Illegal NUL and lone surrogate reject cleanly on both XML 1.0 and 1.1.
        foreach (char bad in new[] { '\0', '\uD800' })
        {
            using var badSw = new PlainTextWriter();
            using CoreXmlWriter badWriter = options.CreateCandidateWriter(badSw);
            badWriter.WriteStartElement("r");
            badWriter.WriteStartAttribute("a");
            Should.Throw<ArgumentException>(() => badWriter.WriteCharEntity(bad));
        }
    }

    [Test]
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
        scope.ElementNamespace.ShouldBe("urn:p1");
        scope.AttributeNamespaceValidated("p:a0").ShouldBe("urn:p1");

        // Depth 2: shadow p and default "", verify isolation.
        scope.Push("c", new KeyValuePair<string, string>[]
        {
            new("xmlns", "urn:def"),
            new("xmlns:p", "urn:p2"),
            new("p:x", "1"),
            new("q:y", "2"),
        });
        scope.ElementNamespace.ShouldBe("urn:def");
        scope.AttributeNamespace("p:x").ShouldBe("urn:p2");
        scope.AttributeNamespace("q:y").ShouldBe("urn:q1");

        // Failed Push mid-way after declaring xmlns:temp and rebinding p must roll back completely!
        int countBeforeFailure = scope.RawBindingCount;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push("p:bad", new KeyValuePair<string, string>[]
        {
            new("xmlns:p", "urn:p3"),
            new("xmlns:temp", "urn:temp"),
            new("unbound:z", "3"),
        }));
        scope.RawBindingCount.ShouldBe(countBeforeFailure);
        scope.ElementNamespace.ShouldBe("urn:def");
        scope.AttributeNamespace("p:x").ShouldBe("urn:p2");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.AttributeNamespace("temp:x"));

        // Duplicate expanded attribute at count = 9 (> 8 prefixed threshold) also rolls back cleanly.
        var dupExpanded = new List<KeyValuePair<string, string>>
        {
            new("xmlns:p", "urn:same"),
            new("xmlns:q", "urn:same"),
        };
        for (int i = 0; i < 8; i++) dupExpanded.Add(new($"p:k{i}", $"{i}"));
        dupExpanded.Add(new("q:k0", "dup"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push("d", dupExpanded));
        scope.AttributeNamespace("p:x").ShouldBe("urn:p2");

        // Pop depth 2 -> depth 1 bindings restored.
        scope.Pop();
        scope.ElementNamespace.ShouldBe("urn:p1");
        scope.AttributeNamespace("p:x").ShouldBe("urn:p1");

        // Pop depth 1 -> root empty scope restored.
        scope.Pop();
        scope.RawBindingCount.ShouldBe(2); // "" and "xml"

        // Invalid QNames and reserved element prefix rejected cleanly.
        foreach (string badName in new[] { "", ":a", "a:", "a:b:c", "1a:b", "a:1b", "xmlns:a" })
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push(badName, Array.Empty<KeyValuePair<string, string>>()));
        foreach (string badAttr in new[] { "", ":a", "a:", "a:b:c", "1a:b", "a:1b" })
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => scope.Push("r", [new(badAttr, "v")]));
    }
}
