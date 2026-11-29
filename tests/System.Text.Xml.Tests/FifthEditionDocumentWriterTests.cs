using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Writer;
using System.Xml;
using System.Xml.Serialization;
using Xunit;
using FrameworkSerializer = System.Xml.Serialization.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class FifthEditionDocumentWriterTests
{
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";
    private const string Body = "<flat code=\"a&amp;&quot;b\"><text>é &lt; &amp;</text><count>42</count><enabled>true</enabled><amount>12.5</amount></flat>";

    [XmlRoot("flat")]
    public sealed class FlatModel
    {
        [XmlAttribute("code")]
        public string Code { get; set; } = string.Empty;
        [XmlElement("text", Order = 0)]
        public string Text { get; set; } = string.Empty;
        [XmlElement("count", Order = 1)]
        public int Count { get; set; }
        [XmlElement("enabled", Order = 2)]
        public bool Enabled { get; set; }
        [XmlElement("amount", Order = 3)]
        public decimal Amount { get; set; }
    }

    [Fact]
    public void Framework_serializer_writes_literal_document_and_round_trips_typed_values()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true, scalarRawText: true);
        var serializer = new FrameworkSerializer(typeof(FlatModel));
        serializer.Serialize(new CoreXmlFrameworkWriter(writer), CreateModel(), EmptyNamespaces());
        Assert.Equal(CoreXmlWriteState.Content, writer.WriteState);
        // The framework serializer closes the root, not the document. End it explicitly.
        writer.WriteEndDocument();
        Assert.Equal(Encoding.UTF8.GetBytes(Declaration + Body), sink.Buffer.WrittenSpan.ToArray());
        using var input = new MemoryStream(sink.Buffer.WrittenSpan.ToArray());
        var value = Assert.IsType<FlatModel>(serializer.Deserialize(input));
        Assert.Equal("a&\"b", value.Code);
        Assert.Equal("é < &", value.Text);
        Assert.Equal(42, value.Count);
        Assert.True(value.Enabled);
        Assert.Equal(12.5m, value.Amount);
        AssertCompleted(writer, sink);

        // A separate native oracle pins its own lowercase encoding spelling, not ours.
        using var nativeBytes = new MemoryStream();
        using (var native = XmlWriter.Create(nativeBytes, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false
        }))
            serializer.Serialize(native, CreateModel(), EmptyNamespaces());
        Assert.Equal(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + Body), nativeBytes.ToArray());
    }

    [Theory]
    [InlineData(true, "yes")]
    [InlineData(false, "no")]
    public void Explicit_standalone_declaration_survives_real_serialization(bool standalone, string literal)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true, scalarRawText: true);
        writer.WriteStartDocument(standalone);
        new FrameworkSerializer(typeof(FlatModel)).Serialize(new CoreXmlFrameworkWriter(writer), CreateModel(), EmptyNamespaces());
        writer.WriteEndDocument();
        Assert.Equal(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"" + literal + "\"?>" + Body),
            sink.Buffer.WrittenSpan.ToArray());
        AssertCompleted(writer, sink);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Legacy_default_rejects_document_operations(int operation)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink);
        Assert.Throws<NotSupportedException>(() =>
        {
            if (operation == 0) writer.WriteStartDocument();
            else if (operation == 1) writer.WriteStartDocument(true);
            else writer.WriteEndDocument();
        });
        Assert.Empty(sink.Buffer.WrittenSpan.ToArray());
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Duplicate_or_late_declaration_faults_without_more_output(bool late)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true);
        if (late) writer.WriteComment("before"); else writer.WriteStartDocument();
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartDocument(false));
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void End_document_does_not_auto_close_element_or_attribute(bool attribute)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true);
        writer.WriteStartDocument();
        writer.WriteStartElement("root");
        if (attribute) writer.WriteStartAttribute("open"); else writer.WriteString("unfinished");
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDocument());
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Declaration_sink_failure_preserves_primary_exception_and_borrowed_sink(bool advance)
    {
        var sink = new Sink { FailOnAdvance = advance, Failure = new IOException("declaration sink") };
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true);
        Assert.Same(sink.Failure, Xunit.Record.Exception(() => writer.WriteStartDocument()));
        AssertFaulted(writer, sink);
        Assert.False(sink.Disposed);
    }

    [Fact]
    public void Declaration_itself_cannot_exceed_document_quota()
    {
        int budget = Encoding.UTF8.GetByteCount(Declaration) - 1;
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, maxDocumentBytes: budget, documentOperations: true);
        Assert.Throws<InvalidOperationException>(() => writer.WriteStartDocument());
        Assert.True(sink.Buffer.WrittenCount <= budget);
        AssertFaulted(writer, sink);
    }

    [Fact]
    public void Declaration_bytes_count_toward_document_quota()
    {
        int budget = Encoding.UTF8.GetByteCount(Declaration + "<r/>");
        var exact = new Sink();
        var writer = new FifthEditionXmlWriter(exact, maxDocumentBytes: budget, documentOperations: true);
        writer.WriteStartDocument();
        writer.WriteStartElement("r");
        writer.WriteEndElement();
        writer.WriteEndDocument();
        Assert.Equal(Encoding.UTF8.GetBytes(Declaration + "<r/>"), exact.Buffer.WrittenSpan.ToArray());
        AssertCompleted(writer, exact);

        var shortSink = new Sink();
        var shortWriter = new FifthEditionXmlWriter(shortSink, maxDocumentBytes: budget - 1, documentOperations: true);
        shortWriter.WriteStartDocument();
        shortWriter.WriteStartElement("r");
        Assert.Throws<InvalidOperationException>(() => shortWriter.WriteEndElement());
        Assert.True(shortSink.Buffer.WrittenCount <= budget - 1);
        AssertFaulted(shortWriter, shortSink);
    }

    [Fact]
    public void Scalar_option_requires_document_operations_before_sink_access()
    {
        var sink = new Sink();
        Assert.Throws<ArgumentException>(() => new FifthEditionXmlWriter(sink, scalarRawText: true));
        Assert.Equal(0, sink.Calls);
    }

    [Fact]
    public void Framework_model_without_scalar_option_fails_terminally()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true);
        var error = Assert.Throws<InvalidOperationException>(() =>
            new FrameworkSerializer(typeof(FlatModel)).Serialize(new CoreXmlFrameworkWriter(writer), CreateModel(), EmptyNamespaces()));
        Assert.IsType<NotSupportedException>(error.InnerException);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("001")]
    [InlineData("-12.50")]
    [InlineData("0.0")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901234")]
    public void Scalar_tokens_are_literal_element_text(string token)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        writer.WriteRaw(token);
        writer.WriteEndElement();
        writer.WriteEndDocument();
        Assert.Equal(Encoding.UTF8.GetBytes("<r>" + token + "</r>"), sink.Buffer.WrittenSpan.ToArray());
        AssertCompleted(writer, sink);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<escape/>")]
    [InlineData("&amp;")]
    [InlineData("1 2")]
    [InlineData(" 1")]
    [InlineData("1\n")]
    [InlineData("١")]
    [InlineData("＋1")]
    [InlineData("+1")]
    [InlineData("-")]
    [InlineData(".1")]
    [InlineData("1.")]
    [InlineData("1e2")]
    [InlineData("1E-2")]
    [InlineData("True")]
    [InlineData("NaN")]
    [InlineData("INF")]
    [InlineData("1.2.3")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public void Invalid_scalar_tokens_reject_before_sink(string? token)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<ArgumentException>(() => writer.WriteRaw(token!));
        Assert.Equal(calls, sink.Calls);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(0)] // Before any document event.
    [InlineData(1)] // Prolog.
    [InlineData(2)] // Open attribute, even for a valid token.
    [InlineData(3)] // Closed root, before completion.
    [InlineData(4)] // Completed document.
    [InlineData(5)] // Markup in an attribute.
    public void Scalar_text_rejects_outside_element_text(int position)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        if (position == 1) writer.WriteStartDocument();
        if (position >= 2)
        {
            writer.WriteStartElement("r");
            if (position is 2 or 5) writer.WriteStartAttribute("a");
            else writer.WriteEndElement();
            if (position == 4) writer.WriteEndDocument();
        }
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteRaw(position == 5 ? "<escape/>" : "42"));
        Assert.Equal(calls, sink.Calls);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scalar_raw_text_defaults_off_and_explicit_false_stays_off(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse
            ? new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: false)
            : new FifthEditionXmlWriter(sink, documentOperations: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        Assert.Throws<NotSupportedException>(() => writer.WriteRaw("42"));
        Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Fact]
    public void Raw_character_array_remains_unsupported_with_both_options()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        // Keep the original char-array fixture: the bounded scalar slice is now admitted.
        writer.WriteRaw(new[] { '4', '2' }, 0, 2);
        writer.WriteEndElement();
        writer.WriteEndDocument();
        Assert.Equal(Encoding.UTF8.GetBytes("<r>42</r>"), sink.Buffer.WrittenSpan.ToArray());
        AssertCompleted(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Raw_character_array_defaults_off_and_explicit_false_stays_off(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse
            ? new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: false)
            : new FifthEditionXmlWriter(sink, documentOperations: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        Assert.Throws<NotSupportedException>(() => writer.WriteRaw(new[] { '4', '2' }, 0, 2));
        Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData("x-12.5y", 1, 5, "-12.5")]
    [InlineData("xtruey", 1, 4, "true")]
    [InlineData("42", 0, 2, "42")]
    public void Raw_character_array_validates_only_the_selected_complete_scalar(string source, int index, int count, string expected)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        writer.WriteRaw(source.ToCharArray(), index, count);
        writer.WriteEndElement();
        writer.WriteEndDocument();
        Assert.Equal(Encoding.UTF8.GetBytes("<r>" + expected + "</r>"), sink.Buffer.WrittenSpan.ToArray());
        AssertCompleted(writer, sink);
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void Raw_character_array_has_the_same_bounded_scalar_ceiling(int count, bool fits)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        char[] value = new string('1', count).ToCharArray();
        if (fits)
        {
            writer.WriteRaw(value, 0, count);
            writer.WriteEndElement();
            writer.WriteEndDocument();
            Assert.Equal(Encoding.UTF8.GetBytes("<r>" + new string(value) + "</r>"), sink.Buffer.WrittenSpan.ToArray());
        }
        else
        {
            byte[] before = sink.Buffer.WrittenSpan.ToArray();
            Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteRaw(value, 0, count));
            Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
            AssertFaulted(writer, sink);
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    [InlineData(int.MaxValue, 1)]
    [InlineData(1, int.MaxValue)]
    [InlineData(3, 0)]
    public void Raw_character_array_invalid_ranges_reject_before_sink(int index, int count)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.WriteRaw(new[] { '4', '2' }, index, count));
        Assert.Equal(calls, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData("1.7", null)]
    [InlineData("1.00", true)]
    [InlineData("1.1", false)]
    public void Explicit_xml10_version_keeps_literal_spelling_and_standalone(string version, bool? standalone)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true);
        writer.WriteXml10StartDocument(version, standalone);
        writer.WriteStartElement("r"); writer.WriteEndElement(); writer.WriteEndDocument();
        string suffix = standalone.HasValue ? " standalone=\"" + (standalone.Value ? "yes" : "no") + "\"" : "";
        Assert.Equal(Encoding.UTF8.GetBytes("<?xml version=\"" + version + "\" encoding=\"UTF-8\"" + suffix + "?><r/>"),
            sink.Buffer.WrittenSpan.ToArray());
        AssertCompleted(writer, sink);
    }

    [Theory]
    [InlineData("1.")]
    [InlineData("2.0")]
    [InlineData("1.７")]
    public void Explicit_xml10_version_rejects_bad_spelling_before_output(string version)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true);
        Assert.Throws<ArgumentException>(() => writer.WriteXml10StartDocument(version));
        Assert.Empty(sink.Buffer.WrittenSpan.ToArray()); Assert.Equal(0, sink.Calls);
        AssertFaulted(writer, sink);
    }

    [Fact]
    public void Scalar_text_preserves_primary_sink_failure()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        sink.Failure = new IOException("scalar sink");
        Assert.Same(sink.Failure, Xunit.Record.Exception(() => writer.WriteRaw("42")));
        AssertFaulted(writer, sink);
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(8, false)]
    public void Scalar_text_consumes_document_byte_quota(int budget, bool fits)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink, maxDocumentBytes: budget,
            documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        writer.WriteRaw("42");
        if (fits)
        {
            writer.WriteEndElement();
            writer.WriteEndDocument();
            Assert.Equal(Encoding.UTF8.GetBytes("<r>42</r>"), sink.Buffer.WrittenSpan.ToArray());
            AssertCompleted(writer, sink);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => writer.WriteEndElement());
            Assert.True(sink.Buffer.WrittenCount <= budget);
            AssertFaulted(writer, sink);
        }
    }

    private static FlatModel CreateModel() => new()
    {
        Code = "a&\"b", Text = "é < &", Count = 42, Enabled = true, Amount = 12.5m
    };

    private static XmlSerializerNamespaces EmptyNamespaces()
    {
        var namespaces = new XmlSerializerNamespaces();
        namespaces.Add("", "");
        return namespaces;
    }

    private static void AssertCompleted(FifthEditionXmlWriter writer, Sink sink)
    {
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        writer.Flush();
        writer.Flush();
        writer.Close();
        writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
        sink.GetSpan(1)[0] = (byte)'!';
        sink.Advance(1);
        Assert.Equal(before.Length + 1, sink.Buffer.WrittenCount);
    }

    private static void AssertFaulted(FifthEditionXmlWriter writer, Sink sink)
    {
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDocument());
        writer.Close();
        writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
    }

    private sealed class Sink : IBufferWriter<byte>, IDisposable
    {
        internal readonly ArrayBufferWriter<byte> Buffer = new();
        internal IOException? Failure;
        internal bool FailOnAdvance, Disposed;
        internal int Calls;
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Calls++;
            if (!FailOnAdvance && Failure is not null) throw Failure;
            return Buffer.GetSpan(sizeHint);
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Calls++;
            if (!FailOnAdvance && Failure is not null) throw Failure;
            return Buffer.GetMemory(sizeHint);
        }
        public void Advance(int count)
        {
            Calls++;
            if (FailOnAdvance && Failure is not null) throw Failure;
            Buffer.Advance(count);
        }
        public void Dispose() => Disposed = true;
    }
}
