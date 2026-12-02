using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class P3PublicWriterProfileTests
{
    // Historical helper name: registration selects native async residual output only.
    // Synchronous output is owned; this unrelated converter must never execute.
    internal static XmlSerializerOptions NativeOptions(XmlSerializerOptions? options = null)
    {
        options ??= new();
        options.Converters.Add(new UnrelatedConverter());
        return options;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Healthy_writer_closes_after_model_failure_but_terminal_transport_has_no_cleanup(bool native)
    {
        var primary = new InvalidOperationException("ordinary getter failure");
        var info = new XmlTypeInfo<Payload>("root", null, [
            new XmlPropertyInfo("first", typeof(string), _ => "buffered", null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw primary, null)]);
        var options = native ? NativeOptions() : new XmlSerializerOptions();
        using var healthy = new Sink();
        Assert.Same(primary, Xunit.Record.Exception(() => S.Serialize(healthy, new Payload(), options, info)));
        Assert.Equal("<root><first>buffered</first></root>", healthy.Text);
        Assert.Equal(1, healthy.Flushes);
        Assert.False(healthy.Closed);
        Assert.True(healthy.CanWrite);

        var transport = new IOException("ordinary transport failure");
        using var terminal = new Sink { Failure = transport };
        var valid = new XmlTypeInfo<Payload>("root", null, [new XmlPropertyInfo("value", typeof(int), _ => 4, null)]);
        Assert.Same(transport, Xunit.Record.Exception(() => S.Serialize(terminal, new Payload(), options, valid)));
        Assert.Equal(1, terminal.Writes);
        Assert.Equal(0, terminal.Flushes);
        Assert.Empty(terminal.Text);
        Assert.False(terminal.Closed);
        Assert.True(terminal.CanWrite);

        if (native)
        {
            // Preserve the old two/one native flush observations through direct framework I/O,
            // not a reconstructed serializer or a registration-selected owned route.
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true,
                CloseOutput = false, NewLineHandling = NewLineHandling.Entitize
            };
            using var nativeHealthy = new Sink();
            Assert.Same(primary, Xunit.Record.Exception((Action)(() =>
            {
                using var writer = XmlWriter.Create(nativeHealthy, settings);
                writer.WriteStartElement("root");
                writer.WriteElementString("first", "buffered");
                throw primary;
            })));
            Assert.Equal("<root><first>buffered</first></root>", nativeHealthy.Text);
            Assert.Equal(2, nativeHealthy.Flushes);
            Assert.False(nativeHealthy.Closed); Assert.True(nativeHealthy.CanWrite);

            using var nativeTerminal = new Sink { Failure = transport };
            Assert.Same(transport, Xunit.Record.Exception(() =>
            {
                using var writer = XmlWriter.Create(nativeTerminal, settings);
                writer.WriteStartElement("root");
                writer.WriteElementString("value", "4");
                writer.WriteEndElement();
            }));
            Assert.Equal(1, nativeTerminal.Writes);
            Assert.Equal(1, nativeTerminal.Flushes);
            Assert.Empty(nativeTerminal.Text);
            Assert.False(nativeTerminal.Closed); Assert.True(nativeTerminal.CanWrite);
        }
    }

    [Fact]
    public void Candidate_final_flush_failure_is_terminal_and_borrowed()
    {
        var fault = new IOException("final flush");
        using var sink = new Sink { FlushFailure = fault };
        var info = new XmlTypeInfo<Payload>("root", null, [new XmlPropertyInfo("value", typeof(int), _ => 4, null)]);
        Assert.Same(fault, Xunit.Record.Exception(() => S.Serialize(sink, new Payload(), new(), info)));
        Assert.Equal("<root><value>4</value></root>", sink.Text);
        Assert.Equal(1, sink.Flushes);
        Assert.False(sink.Closed);
        Assert.True(sink.CanWrite);
    }

    private sealed class Payload;
    private sealed class UnrelatedConverter : XmlConverter<Guid>
    {
        public override Guid Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => throw new InvalidOperationException("Unrelated converter called.");
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Guid value, XmlSerializerOptions options) => throw new InvalidOperationException("Unrelated converter called.");
    }

    private sealed class Sink : Stream
    {
        private readonly MemoryStream output = new();
        internal int Writes, Flushes;
        internal bool Closed;
        internal Exception? Failure, FlushFailure;
        internal string Text => Encoding.UTF8.GetString(output.ToArray());
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => !Closed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Writes++;
            if (Failure is not null) throw Failure;
            output.Write(buffer);
        }
        public override void Flush() { Flushes++; if (FlushFailure is not null) throw FlushFailure; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }
}
