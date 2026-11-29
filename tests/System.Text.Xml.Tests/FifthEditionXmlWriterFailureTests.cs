using System.Buffers;
using System.Text.Xml;
using System.Text.Xml.Experimental.Writer;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FifthEditionXmlWriterFailureTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Caught_callback_reentry_stops_all_later_sink_calls(bool onAdvance, bool close)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        writer.WriteString("v");
        int bytes = sink.Buffer.WrittenCount;
        sink.Calls = 0;
        sink.Callback = advance =>
        {
            if (advance != onAdvance) return;
            Assert.Throws<InvalidOperationException>(() =>
            {
                if (close) writer.Close(); else writer.Flush();
            });
        };

        Assert.Throws<InvalidOperationException>(() => writer.WriteString(new string('x', 3000)));
        Assert.Equal(onAdvance ? 2 : 1, sink.Calls);
        Assert.Equal(onAdvance ? bytes + 1024 : bytes, sink.Buffer.WrittenCount);
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        AssertTerminal(writer, sink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sink_primary_exception_is_preserved(bool onAdvance)
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        var primary = new IOException("primary sink failure");
        sink.Callback = advance => { if (advance == onAdvance) throw primary; };
        Assert.Same(primary, Xunit.Record.Exception(() => writer.WriteString("v")));
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        AssertTerminal(writer, sink);
    }

    [Fact]
    public void Explicit_short_buffer_faults_without_advancement()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.Buffer.WrittenSpan.ToArray();
        sink.Short = true;
        sink.Calls = 0;
        var error = Assert.Throws<InvalidOperationException>(() => writer.WriteString("v"));
        Assert.Contains("undersized", error.Message);
        Assert.Equal(1, sink.Calls);
        Assert.Equal(before, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
        AssertTerminal(writer, sink);
    }

    [Fact]
    public void Failed_close_is_closed_and_does_not_retry_output()
    {
        var sink = new Sink();
        var writer = new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("unfinished");
        Assert.Throws<InvalidOperationException>(() => writer.Close());
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        AssertTerminal(writer, sink);
    }

    private static void AssertTerminal(FifthEditionXmlWriter writer, Sink sink)
    {
        int calls = sink.Calls;
        byte[] bytes = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.WriteString("late"));
        Assert.Throws<InvalidOperationException>(() => writer.Flush());
        writer.Close();
        writer.Close();
        Assert.Equal(CoreXmlWriteState.Closed, writer.WriteState);
        Assert.Equal(calls, sink.Calls);
        Assert.Equal(bytes, sink.Buffer.WrittenSpan.ToArray());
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
