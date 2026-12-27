using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using System.Xml.Serialization;
using FrameworkSerializer = System.Xml.Serialization.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
    public void Framework_serializer_writes_literal_document_and_round_trips_typed_values()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, namespaceAware: true, documentOperations: true, scalarRawText: true);
        var serializer = new FrameworkSerializer(typeof(FlatModel));
        serializer.Serialize(new CoreXmlFrameworkWriter(writer), CreateModel(), EmptyNamespaces());
        writer.WriteState.ShouldBe(CoreXmlWriteState.Content);
        // The framework serializer closes the root, not the document. End it explicitly.
        writer.WriteEndDocument();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(Declaration + Body));
        using var input = new MemoryStream(sink.Buffer.WrittenSpan.ToArray());
        var value = serializer.Deserialize(input).ShouldBeOfType<FlatModel>();
        value.Code.ShouldBe("a&\"b");
        value.Text.ShouldBe("é < &");
        value.Count.ShouldBe(42);
        value.Enabled.ShouldBeTrue();
        value.Amount.ShouldBe(12.5m);
        AssertCompleted(writer, sink);

        // A separate native oracle pins its own lowercase encoding spelling, not ours.
        using var nativeBytes = new MemoryStream();
        using (var native = XmlWriter.Create(nativeBytes, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false
        }))
            serializer.Serialize(native, CreateModel(), EmptyNamespaces());
        nativeBytes.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>" + Body));
    }
    [TestCase(true,"yes")]
    [TestCase(false,"no")]
    public void Explicit_standalone_declaration_survives_real_serialization(bool standalone, string literal)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, namespaceAware: true, documentOperations: true, scalarRawText: true);
        writer.WriteStartDocument(standalone);
        new FrameworkSerializer(typeof(FlatModel)).Serialize(new CoreXmlFrameworkWriter(writer), CreateModel(), EmptyNamespaces());
        writer.WriteEndDocument();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"" + literal + "\"?>" + Body));
        AssertCompleted(writer, sink);
    }
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Legacy_default_rejects_document_operations(int operation)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
        {
            if (operation == 0) writer.WriteStartDocument();
            else if (operation == 1) writer.WriteStartDocument(true);
            else writer.WriteEndDocument();
        });
        sink.Buffer.WrittenSpan.ToArray().ShouldBeEmpty();
        AssertFaulted(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Duplicate_or_late_declaration_faults_without_more_output(bool late)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true);
        if (late) writer.WriteComment("before"); else writer.WriteStartDocument();
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteStartDocument(false));
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        AssertFaulted(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void End_document_does_not_auto_close_element_or_attribute(bool attribute)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true);
        writer.WriteStartDocument();
        writer.WriteStartElement("root");
        if (attribute) writer.WriteStartAttribute("open"); else writer.WriteString("unfinished");
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteEndDocument());
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        AssertFaulted(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Declaration_sink_failure_preserves_primary_exception_and_borrowed_sink(bool advance)
    {
        var sink = new Sink { FailOnAdvance = advance, Failure = new IOException("declaration sink") };
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true);
        TestRecord.Exception(() => writer.WriteStartDocument()).ShouldBeSameAs(sink.Failure);
        AssertFaulted(writer, sink);
        sink.Disposed.ShouldBeFalse();
    }

    [Test]
    public void Declaration_itself_cannot_exceed_document_quota()
    {
        int budget = Encoding.UTF8.GetByteCount(Declaration) - 1;
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, maxDocumentBytes: budget, documentOperations: true);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.WriteStartDocument());
        (sink.Buffer.WrittenCount <= budget).ShouldBeTrue();
        AssertFaulted(writer, sink);
    }

    [Test]
    public void Declaration_bytes_count_toward_document_quota()
    {
        int budget = Encoding.UTF8.GetByteCount(Declaration + "<r/>");
        var exact = new Sink();
        var writer = new CoreUtf8XmlWriter(exact, maxDocumentBytes: budget, documentOperations: true);
        writer.WriteStartDocument();
        writer.WriteStartElement("r");
        writer.WriteEndElement();
        writer.WriteEndDocument();
        exact.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes(Declaration + "<r/>"));
        AssertCompleted(writer, exact);

        var shortSink = new Sink();
        var shortWriter = new CoreUtf8XmlWriter(shortSink, maxDocumentBytes: budget - 1, documentOperations: true);
        shortWriter.WriteStartDocument();
        shortWriter.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => shortWriter.WriteEndElement());
        (shortSink.Buffer.WrittenCount <= budget - 1).ShouldBeTrue();
        AssertFaulted(shortWriter, shortSink);
    }

    [Test]
    public void Scalar_option_requires_document_operations_before_sink_access()
    {
        var sink = new Sink();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new CoreUtf8XmlWriter(sink, scalarRawText: true));
        sink.Calls.ShouldBe(0);
    }

    [Test]
    public void Framework_model_without_scalar_option_fails_terminally()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, namespaceAware: true, documentOperations: true);
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            new FrameworkSerializer(typeof(FlatModel)).Serialize(new CoreXmlFrameworkWriter(writer), CreateModel(), EmptyNamespaces()));
        error.InnerException.ShouldBeOfType<NotSupportedException>();
        AssertFaulted(writer, sink);
    }
    [TestCase("true")]
    [TestCase("false")]
    [TestCase("0")]
    [TestCase("-0")]
    [TestCase("001")]
    [TestCase("-12.50")]
    [TestCase("0.0")]
    [TestCase("1234567890123456789012345678901234567890123456789012345678901234")]
    public void Scalar_tokens_are_literal_element_text(string token)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        writer.WriteRaw(token);
        writer.WriteEndElement();
        writer.WriteEndDocument();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>" + token + "</r>"));
        AssertCompleted(writer, sink);
    }
    [TestCase(null)]
    [TestCase("")]
    [TestCase("<escape/>")]
    [TestCase("&amp;")]
    [TestCase("1 2")]
    [TestCase(" 1")]
    [TestCase("1\n")]
    [TestCase("١")]
    [TestCase("＋1")]
    [TestCase("+1")]
    [TestCase("-")]
    [TestCase(".1")]
    [TestCase("1.")]
    [TestCase("1e2")]
    [TestCase("1E-2")]
    [TestCase("True")]
    [TestCase("NaN")]
    [TestCase("INF")]
    [TestCase("1.2.3")]
    [TestCase("12345678901234567890123456789012345678901234567890123456789012345")]
    public void Invalid_scalar_tokens_reject_before_sink(string? token)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.WriteRaw(token!));
        sink.Calls.ShouldBe(calls);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        AssertFaulted(writer, sink);
    }
    [TestCase(0)] // Before any document event.
    [TestCase(1)] // Prolog.
    [TestCase(2)] // Open attribute, even for a valid token.
    [TestCase(3)] // Closed root, before completion.
    [TestCase(4)] // Completed document.
    [TestCase(5)] // Markup in an attribute.
    public void Scalar_text_rejects_outside_element_text(int position)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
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
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteRaw(position == 5 ? "<escape/>" : "42"));
        sink.Calls.ShouldBe(calls);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        AssertFaulted(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Scalar_raw_text_defaults_off_and_explicit_false_stays_off(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse
            ? new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: false)
            : new CoreUtf8XmlWriter(sink, documentOperations: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => writer.WriteRaw("42"));
        sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }

    [Test]
    public void Raw_character_array_remains_unsupported_with_both_options()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        // Keep the original char-array fixture: the bounded scalar slice is now admitted.
        writer.WriteRaw(new[] { '4', '2' }, 0, 2);
        writer.WriteEndElement();
        writer.WriteEndDocument();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>42</r>"));
        AssertCompleted(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Raw_character_array_defaults_off_and_explicit_false_stays_off(bool explicitFalse)
    {
        var sink = new Sink();
        var writer = explicitFalse
            ? new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: false)
            : new CoreUtf8XmlWriter(sink, documentOperations: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => writer.WriteRaw(new[] { '4', '2' }, 0, 2));
        sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }
    [TestCase("x-12.5y",1,5,"-12.5")]
    [TestCase("xtruey",1,4,"true")]
    [TestCase("42",0,2,"42")]
    public void Raw_character_array_validates_only_the_selected_complete_scalar(string source, int index, int count, string expected)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        writer.WriteRaw(source.ToCharArray(), index, count);
        writer.WriteEndElement();
        writer.WriteEndDocument();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>" + expected + "</r>"));
        AssertCompleted(writer, sink);
    }
    [TestCase(64,true)]
    [TestCase(65,false)]
    public void Raw_character_array_has_the_same_bounded_scalar_ceiling(int count, bool fits)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        char[] value = new string('1', count).ToCharArray();
        if (fits)
        {
            writer.WriteRaw(value, 0, count);
            writer.WriteEndElement();
            writer.WriteEndDocument();
            sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>" + new string(value) + "</r>"));
        }
        else
        {
            byte[] before = sink.Buffer.WrittenSpan.ToArray();
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.WriteRaw(value, 0, count));
            sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
            AssertFaulted(writer, sink);
        }
    }
    [TestCase(-1,1)]
    [TestCase(0,-1)]
    [TestCase(int.MaxValue,1)]
    [TestCase(1,int.MaxValue)]
    [TestCase(3,0)]
    public void Raw_character_array_invalid_ranges_reject_before_sink(int index, int count)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.WriteRaw(new[] { '4', '2' }, index, count));
        sink.Calls.ShouldBe(calls);
        AssertFaulted(writer, sink);
    }
    [TestCase("1.7",null)]
    [TestCase("1.00",true)]
    [TestCase("1.1",false)]
    public void Explicit_xml10_version_keeps_literal_spelling_and_standalone(string version, bool? standalone)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true);
        writer.WriteXml10StartDocument(version, standalone);
        writer.WriteStartElement("r"); writer.WriteEndElement(); writer.WriteEndDocument();
        string suffix = standalone.HasValue ? " standalone=\"" + (standalone.Value ? "yes" : "no") + "\"" : "";
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<?xml version=\"" + version + "\" encoding=\"UTF-8\"" + suffix + "?><r/>"));
        AssertCompleted(writer, sink);
    }
    [TestCase("1.")]
    [TestCase("2.0")]
    [TestCase("1.７")]
    public void Explicit_xml10_version_rejects_bad_spelling_before_output(string version)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.WriteXml10StartDocument(version));
        sink.Buffer.WrittenSpan.ToArray().ShouldBeEmpty(); sink.Calls.ShouldBe(0);
        AssertFaulted(writer, sink);
    }

    [Test]
    public void Scalar_text_preserves_primary_sink_failure()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        sink.Failure = new IOException("scalar sink");
        TestRecord.Exception(() => writer.WriteRaw("42")).ShouldBeSameAs(sink.Failure);
        AssertFaulted(writer, sink);
    }
    [TestCase(9,true)]
    [TestCase(8,false)]
    public void Scalar_text_consumes_document_byte_quota(int budget, bool fits)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink, maxDocumentBytes: budget,
            documentOperations: true, scalarRawText: true);
        writer.WriteStartElement("r");
        writer.WriteRaw("42");
        if (fits)
        {
            writer.WriteEndElement();
            writer.WriteEndDocument();
            sink.Buffer.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>42</r>"));
            AssertCompleted(writer, sink);
        }
        else
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.WriteEndElement());
            (sink.Buffer.WrittenCount <= budget).ShouldBeTrue();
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

    private static void AssertCompleted(CoreUtf8XmlWriter writer, Sink sink)
    {
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        writer.Flush();
        writer.Flush();
        writer.Close();
        writer.Close();
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        sink.Calls.ShouldBe(calls);
        sink.Disposed.ShouldBeFalse();
        sink.GetSpan(1)[0] = (byte)'!';
        sink.Advance(1);
        sink.Buffer.WrittenCount.ShouldBe(before.Length + 1);
    }

    private static void AssertFaulted(CoreUtf8XmlWriter writer, Sink sink)
    {
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Flush());
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteEndDocument());
        writer.Close();
        writer.Close();
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        sink.Calls.ShouldBe(calls);
        sink.Disposed.ShouldBeFalse();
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
