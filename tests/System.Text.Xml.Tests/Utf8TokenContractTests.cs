using System;
using System.Buffers;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenContractTests
{
    [Fact]
    public void Writer_literal_bytes_and_callback_reentry()
    {
        var sink = new CallbackSink();
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, lexicalMode: true);
        sink.Callback = () => Assert.Throws<InvalidOperationException>(() => w.StartElement("bad"));
        w.XmlDeclaration(true, false); w.StartElement("r"); w.Attribute("a", "\r\n\t<&\"");
        w.Text("é😀\r<&>"); w.ProcessingInstruction("p", "data"); w.CData("x<y"); w.Comment("ok"); w.EndElement(); w.Complete();
        byte[] expected = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><r a=\"&#xD;&#xA;&#x9;&lt;&amp;&quot;\">é😀&#xD;&lt;&amp;&gt;<?p data?><![CDATA[x<y]]><!--ok--></r>"u8.ToArray();
        Assert.Equal(expected, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal((long)expected.Length, w.BytesWritten);
        Assert.True(sink.Calls > 0);
    }

    [Fact]
    public void Escaping_sink_failure_is_terminal_and_not_retried()
    {
        var sink = new CallbackSink();
        var error = new InvalidOperationException("sink");
        sink.Callback = () => throw error;
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096);
        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => w.StartElement("r")));
        sink.Callback = () => throw new Exception("must not call sink again");
        Assert.Throws<InvalidOperationException>(() => w.StartElement("r"));
        Assert.Empty(sink.Buffer.WrittenSpan.ToArray());
    }

    [Fact]
    public void Namespace_writer_validates_before_current_tag_sink_effects()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Attribute("xmlns:p", "u"); w.Attribute("xmlns:q", "u");
        w.Attribute("p:a", "1"); w.Attribute("q:a", "2");
        Assert.Empty(sink.WrittenSpan.ToArray());
        Assert.Throws<FormatException>(() => w.EndElement());
        Assert.Empty(sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.Complete());
    }

    [Theory]
    [InlineData(" data")]
    [InlineData("\tdata")]
    [InlineData("x?>y")]
    public void Writer_rejects_ambiguous_pi_data(string data)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, lexicalMode: true);
        Assert.Throws<ArgumentException>(() => w.ProcessingInstruction("p", data));
        Assert.Empty(sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.StartElement("r"));
    }

    private sealed class CallbackSink : IBufferWriter<byte>
    {
        public readonly ArrayBufferWriter<byte> Buffer = new();
        public Action Callback = () => { };
        public int Calls;
        public void Advance(int count) { Calls++; Callback(); Buffer.Advance(count); }
        public Memory<byte> GetMemory(int sizeHint = 0) { Callback(); return Buffer.GetMemory(sizeHint); }
        public Span<byte> GetSpan(int sizeHint = 0) { Callback(); return Buffer.GetSpan(sizeHint); }
    }
}
