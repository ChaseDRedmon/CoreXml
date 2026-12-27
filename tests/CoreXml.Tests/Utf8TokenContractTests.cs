using System;
using System.Buffers;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8TokenContractTests
{
    [Test]
    public void Writer_literal_bytes_and_callback_reentry()
    {
        var sink = new CallbackSink();
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, lexicalMode: true);
        sink.Callback = () => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.StartElement("bad"));
        w.XmlDeclaration(true, false); w.StartElement("r"); w.Attribute("a", "\r\n\t<&\"");
        w.Text("é😀\r<&>"); w.ProcessingInstruction("p", "data"); w.CData("x<y"); w.Comment("ok"); w.EndElement(); w.Complete();
        byte[] expected = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><r a=\"&#xD;&#xA;&#x9;&lt;&amp;&quot;\">é😀&#xD;&lt;&amp;&gt;<?p data?><![CDATA[x<y]]><!--ok--></r>"u8.ToArray();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(expected);
        w.BytesWritten.ShouldBe((long)expected.Length);
        (sink.Calls > 0).ShouldBeTrue();
    }

    [Test]
    public void Escaping_sink_failure_is_terminal_and_not_retried()
    {
        var sink = new CallbackSink();
        var error = new InvalidOperationException("sink");
        sink.Callback = () => throw error;
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.StartElement("r")).ShouldBeSameAs(error);
        sink.Callback = () => throw new Exception("must not call sink again");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.StartElement("r"));
        sink.Buffer.WrittenSpan.ToArray().ShouldBeEmpty();
    }

    [Test]
    public void Namespace_writer_validates_before_current_tag_sink_effects()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Attribute("xmlns:p", "u"); w.Attribute("xmlns:q", "u");
        w.Attribute("p:a", "1"); w.Attribute("q:a", "2");
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => w.EndElement());
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Complete());
    }
    [TestCase(" data")]
    [TestCase("\tdata")]
    [TestCase("x?>y")]
    public void Writer_rejects_ambiguous_pi_data(string data)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, lexicalMode: true);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.ProcessingInstruction("p", data));
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.StartElement("r"));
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
