using System.Buffers;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FifthEditionXmlWriterFailureTests
{
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public void Caught_callback_reentry_stops_all_later_sink_calls(bool onAdvance, bool close)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("r");
        writer.WriteString("v");
        int bytes = sink.Buffer.WrittenCount;
        sink.Calls = 0;
        sink.Callback = advance =>
        {
            if (advance != onAdvance) return;
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            {
                if (close) writer.Close(); else writer.Flush();
            });
        };

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString(new string('x', 3000)));
        sink.Calls.ShouldBe(onAdvance ? 2 : 1);
        sink.Buffer.WrittenCount.ShouldBe(onAdvance ? bytes + 1024 : bytes);
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        AssertTerminal(writer, sink);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Sink_primary_exception_is_preserved(bool onAdvance)
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("r");
        var primary = new IOException("primary sink failure");
        sink.Callback = advance => { if (advance == onAdvance) throw primary; };
        TestRecord.Exception(() => writer.WriteString("v")).ShouldBeSameAs(primary);
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        AssertTerminal(writer, sink);
    }

    [Test]
    public void Explicit_short_buffer_faults_without_advancement()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        sink.Short = true;
        sink.Calls = 0;
        var error = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString("v"));
        error.Message.ShouldContain("undersized",Shouldly.Case.Sensitive);
        sink.Calls.ShouldBe(1);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(before);
        writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
        AssertTerminal(writer, sink);
    }

    [Test]
    public void Failed_close_is_closed_and_does_not_retry_output()
    {
        var sink = new Sink();
        var writer = new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("unfinished");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Close());
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        AssertTerminal(writer, sink);
    }

    private static void AssertTerminal(CoreUtf8XmlWriter writer, Sink sink)
    {
        int calls = sink.Calls;
        byte[] bytes = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString("late"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Flush());
        writer.Close();
        writer.Close();
        writer.WriteState.ShouldBe(CoreXmlWriteState.Closed);
        sink.Calls.ShouldBe(calls);
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(bytes);
    }

    private sealed class Sink : IBufferWriter<byte>
    {
        internal readonly ArrayBufferWriter<byte> Buffer = new();
        internal Action<bool>? Callback;
        internal bool Short;
        internal int Calls;
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            Calls++;
            Callback?.Invoke(false);
            return Short ? Span<byte>.Empty : Buffer.GetSpan(sizeHint);
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            Calls++;
            Callback?.Invoke(false);
            return Short ? Memory<byte>.Empty : Buffer.GetMemory(sizeHint);
        }
        public void Advance(int count)
        {
            Calls++;
            Buffer.Advance(count);
            Callback?.Invoke(true);
        }
    }
}
