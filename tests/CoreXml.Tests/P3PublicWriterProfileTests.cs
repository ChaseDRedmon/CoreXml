using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P3PublicWriterProfileTests
{
    // Historical helper name: both synchronous and asynchronous output are now owned.
    // This unrelated converter must never execute.
    internal static XmlSerializerOptions NativeOptions(XmlSerializerOptions? options = null)
    {
        options ??= new();
        options.Converters.Add(new UnrelatedConverter());
        return options;
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Healthy_writer_closes_after_model_failure_but_terminal_transport_has_no_cleanup(bool native)
    {
        var primary = new InvalidOperationException("ordinary getter failure");
        var info = new XmlTypeInfo<Payload>("root", null, [
            new XmlPropertyInfo("first", typeof(string), _ => "buffered", null),
            new XmlPropertyInfo("bad", typeof(string), _ => throw primary, null)]);
        var options = native ? NativeOptions() : new XmlSerializerOptions();
        using var healthy = new Sink();
        TestRecord.Exception(() => S.Serialize(healthy, new Payload(), options, info)).ShouldBeSameAs(primary);
        healthy.Text.ShouldBe("<root><first>buffered</first></root>");
        healthy.Flushes.ShouldBe(1);
        healthy.Closed.ShouldBeFalse();
        healthy.CanWrite.ShouldBeTrue();

        var transport = new IOException("ordinary transport failure");
        using var terminal = new Sink { Failure = transport };
        var valid = new XmlTypeInfo<Payload>("root", null, [new XmlPropertyInfo("value", typeof(int), _ => 4, null)]);
        TestRecord.Exception(() => S.Serialize(terminal, new Payload(), options, valid)).ShouldBeSameAs(transport);
        terminal.Writes.ShouldBe(1);
        terminal.Flushes.ShouldBe(0);
        terminal.Text.ShouldBeEmpty();
        terminal.Closed.ShouldBeFalse();
        terminal.CanWrite.ShouldBeTrue();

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
            TestRecord.Exception((Action)(() =>
            {
                using var writer = XmlWriter.Create(nativeHealthy, settings);
                writer.WriteStartElement("root");
                writer.WriteElementString("first", "buffered");
                throw primary;
            })).ShouldBeSameAs(primary);
            nativeHealthy.Text.ShouldBe("<root><first>buffered</first></root>");
            nativeHealthy.Flushes.ShouldBe(2);
            nativeHealthy.Closed.ShouldBeFalse(); nativeHealthy.CanWrite.ShouldBeTrue();

            using var nativeTerminal = new Sink { Failure = transport };
            TestRecord.Exception(() =>
            {
                using var writer = XmlWriter.Create(nativeTerminal, settings);
                writer.WriteStartElement("root");
                writer.WriteElementString("value", "4");
                writer.WriteEndElement();
            }).ShouldBeSameAs(transport);
            nativeTerminal.Writes.ShouldBe(1);
            nativeTerminal.Flushes.ShouldBe(1);
            nativeTerminal.Text.ShouldBeEmpty();
            nativeTerminal.Closed.ShouldBeFalse(); nativeTerminal.CanWrite.ShouldBeTrue();
        }
    }

    [Test]
    public void Candidate_final_flush_failure_is_terminal_and_borrowed()
    {
        var fault = new IOException("final flush");
        using var sink = new Sink { FlushFailure = fault };
        var info = new XmlTypeInfo<Payload>("root", null, [new XmlPropertyInfo("value", typeof(int), _ => 4, null)]);
        TestRecord.Exception(() => S.Serialize(sink, new Payload(), new(), info)).ShouldBeSameAs(fault);
        sink.Text.ShouldBe("<root><value>4</value></root>");
        sink.Flushes.ShouldBe(1);
        sink.Closed.ShouldBeFalse();
        sink.CanWrite.ShouldBeTrue();
    }

    private sealed class Payload;
    private sealed class UnrelatedConverter : XmlConverter<Guid>
    {
        public override Guid Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) => throw new InvalidOperationException("Unrelated converter called.");
        public override void Write(global::CoreXml.CoreXmlWriter writer, Guid value, XmlSerializerOptions options) => throw new InvalidOperationException("Unrelated converter called.");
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
