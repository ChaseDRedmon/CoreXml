using System.Buffers;
using System.Text;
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
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true);
        var serializer = new FrameworkSerializer(typeof(FlatModel));
        serializer.Serialize(writer, CreateModel(), EmptyNamespaces());
        Assert.Equal(WriteState.Content, writer.WriteState);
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
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, documentOperations: true);
        writer.WriteStartDocument(standalone);
        new FrameworkSerializer(typeof(FlatModel)).Serialize(writer, CreateModel(), EmptyNamespaces());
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
        Assert.Equal(WriteState.Closed, writer.WriteState);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(calls, sink.Calls);
        Assert.False(sink.Disposed);
        sink.GetSpan(1)[0] = (byte)'!';
        sink.Advance(1);
        Assert.Equal(before.Length + 1, sink.Buffer.WrittenCount);
    }

    private static void AssertFaulted(FifthEditionXmlWriter writer, Sink sink)
    {
        Assert.Equal(WriteState.Error, writer.WriteState);
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        Assert.Throws<InvalidOperationException>(() => writer.WriteEndDocument());
        writer.Close();
        writer.Close();
        Assert.Equal(WriteState.Closed, writer.WriteState);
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
