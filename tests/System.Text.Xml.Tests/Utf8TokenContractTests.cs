using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenContractTests
{
    private static R.Token T(R.TokenKind kind, string name = "", string value = "", string uri = "") =>
        new(kind, name, value) { NamespaceUri = uri };

    [Fact]
    public void Literal_events_survive_every_split_and_empty_sliced_segments()
    {
        Check("\uFEFF<?xml version='1.0' encoding='UTF-8'?><r a='\t&#xD;&#10;'>é😀\r\n&#13;\uFEFF<?p \t data?><!--ok--><![CDATA[x<y]]></r>",
            new[] { T(R.TokenKind.XmlDeclaration, "xml", "version='1.0' encoding='UTF-8'"),
                T(R.TokenKind.StartElement, "r"), T(R.TokenKind.Attribute, "a", " \r\n"),
                T(R.TokenKind.Text, value: "é😀\n\r\uFEFF"), T(R.TokenKind.ProcessingInstruction, "p", "data"),
                T(R.TokenKind.Comment, value: "ok"), T(R.TokenKind.CData, value: "x<y"), T(R.TokenKind.EndElement, "r") }, lexical: true);
        Check("<r xmlns='u' xmlns:p='v'><p:c a='1'/><c xmlns:p='w'><p:d/></c><p:e/></r>",
            new[] { T(R.TokenKind.StartElement,"r",uri:"u"), T(R.TokenKind.NamespaceDeclaration,"xmlns","u","http://www.w3.org/2000/xmlns/"),
                T(R.TokenKind.NamespaceDeclaration,"xmlns:p","v","http://www.w3.org/2000/xmlns/"),
                T(R.TokenKind.StartElement,"p:c",uri:"v"), T(R.TokenKind.Attribute,"a","1"), T(R.TokenKind.EndElement,"p:c",uri:"v"),
                T(R.TokenKind.StartElement,"c",uri:"u"), T(R.TokenKind.NamespaceDeclaration,"xmlns:p","w","http://www.w3.org/2000/xmlns/"),
                T(R.TokenKind.StartElement,"p:d",uri:"w"), T(R.TokenKind.EndElement,"p:d",uri:"w"), T(R.TokenKind.EndElement,"c",uri:"u"),
                T(R.TokenKind.StartElement,"p:e",uri:"v"), T(R.TokenKind.EndElement,"p:e",uri:"v"), T(R.TokenKind.EndElement,"r",uri:"u") }, ns: true);
        Check("<\uFEFF a='\uFEFF'>&#xFEFF;</\uFEFF>", new[] { T(R.TokenKind.StartElement,"\uFEFF"), T(R.TokenKind.Attribute,"a","\uFEFF"), T(R.TokenKind.Text,value:"\uFEFF"), T(R.TokenKind.EndElement,"\uFEFF") });
    }

    private static void Check(string xml, R.Token[] expected, bool ns = false, bool lexical = false)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(namespaceAware: ns, lexicalMode: lexical);
            var actual = new List<R.Token>(reader.Feed(bytes.AsSpan(0, split), false, out int first));
            Assert.Equal(split, first);
            actual.AddRange(reader.Feed(bytes.AsSpan(split), true, out int second));
            Assert.Equal(bytes.Length - split, second);
            Assert.Equal(expected, actual.ToArray());
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
            reader = new R(namespaceAware: ns, lexicalMode: lexical);
            var sequence = Sequence(bytes, split);
            Assert.Equal(expected, reader.Feed(sequence, true, out var consumed));
            Assert.Equal(sequence.End, consumed);
        }
    }

    [Theory]
    [InlineData("<r></s>", 7, false, false, false)]
    [InlineData("<r a='1' a='2'/>", 11, false, false, false)]
    [InlineData("<p:r/>", 6, true, false, false)]
    [InlineData("<r xmlns:p='u' xmlns:q='u' p:a='1' q:a='2'/>", 44, true, false, false)]
    [InlineData("<r>]]></r>", 6, false, false, false)]
    [InlineData("<r>&#0;</r>", 7, false, false, false)]
    [InlineData("<r>", 3, false, false, true)]
    [InlineData("<r><!--x--x</r>", 11, false, true, false)]
    [InlineData("<?p?x><r/>", 5, false, true, false)]
    [InlineData(" <r/>\uFEFF", 8, false, false, false)]
    public void Failures_have_concrete_offsets(string xml, int offset, bool ns, bool lexical, bool eof)
        => Failure(Encoding.UTF8.GetBytes(xml), offset, ns, lexical, eof: eof);

    [Theory]
    [InlineData("<?xml version='1.1'?><r/>", 21)]
    [InlineData("<!DOCTYPE r><r/>", 10)]
    [InlineData("<?xml version='1.0' encoding='UTF-16'?><r/>", 39)]
    public void Unsupported_lexical_policy_is_structured(string xml, int offset)
    {
        Failure(Encoding.UTF8.GetBytes(xml), offset, lexical: true, kind: R.FailureKind.Unsupported);
        var r = new R(lexicalMode: true);
        var error = Assert.Throws<R.PolicyException>(() => r.Feed(Encoding.UTF8.GetBytes(xml), true, out _));
        Assert.Equal(R.FailureKind.Unsupported, error.Kind);
    }

    [Fact]
    public void Malformed_and_truncated_utf8_offsets()
    {
        Failure(new byte[] { 60,114,62,0xC0 }, 4);
        Failure(new byte[] { 60,114,62,0xE2,0x82 }, 5, eof: true);
        Failure(new byte[] { 60,114,62,0xED,0xA0,0x80 }, 5);
    }

    [Theory]
    [InlineData(0xE0, 0x9F)]
    [InlineData(0xED, 0xA0)]
    [InlineData(0xF0, 0x8F)]
    [InlineData(0xF4, 0x90)]
    public void Invalid_scalar_lead_pairs_fail_before_the_unread_tail(byte lead, byte second)
    {
        byte[] bytes = [60, 114, 62, lead, second, 0x80, 0x80];
        Failure(bytes, 5);
        Failure(bytes, 5, limits: new(MaxDocumentBytes: 4)); // Quota refuses the same physical byte first.
    }

    [Theory]
    [InlineData("\u0800")]
    [InlineData("\uD7FF")]
    [InlineData("\U00010000")]
    [InlineData("\U0010FFFF")]
    public void Valid_scalar_lead_pair_boundaries_survive_all_transports(string scalar) =>
        Check("<r>" + scalar + "</r>", [T(R.TokenKind.StartElement, "r"),
            T(R.TokenKind.Text, value: scalar), T(R.TokenKind.EndElement, "r")]);

    private static void Failure(byte[] bytes, int offset, bool ns = false, bool lexical = false, R.Limits? limits = null, bool eof = false, R.FailureKind? kind = null)
    {
        // Each prefix strictly before detection is admitted; the second call detects at
        // the same absolute byte, including EOF errors and empty final slices.
        kind ??= limits != null ? R.FailureKind.ResourceLimit : null;
        for (int split = 0; split < offset + (eof ? 1 : 0); split++)
        {
            var r = new R(limits, ns, lexical);
            r.Feed(bytes.AsSpan(0, split), false, out int prefix);
            Assert.Equal(split, prefix);
            int consumed = -1;
            var error = Assert.ThrowsAny<FormatException>(() => r.Feed(bytes.AsSpan(split), true, out consumed));
            if (kind.HasValue) Assert.Equal(kind.Value, Assert.IsType<R.PolicyException>(error).Kind);
            else Assert.IsType<FormatException>(error);
            Assert.Equal(offset - split, consumed);
            Assert.Throws<InvalidOperationException>(() => r.Feed(ReadOnlySpan<byte>.Empty, false, out _));
        }
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(limits, ns, lexical);
            var sequence = Sequence(bytes, split);
            SequencePosition consumed = default;
            var error = Assert.ThrowsAny<FormatException>(() => r.Feed(sequence, true, out consumed));
            if (kind.HasValue) Assert.Equal(kind.Value, Assert.IsType<R.PolicyException>(error).Kind);
            else Assert.IsType<FormatException>(error);
            Assert.Equal((long)offset, sequence.Slice(0, consumed).Length);
            Assert.Throws<InvalidOperationException>(() => r.Feed(sequence, false, out _));
        }
    }

    [Fact]
    public void Limits_detect_before_unbounded_growth()
    {
        Failure("<r/>"u8.ToArray(), 4, limits: new(MaxDocumentBytes: 3));
        Failure("<r/>"u8.ToArray(), 4, limits: new(MaxTokens: 1));
        Failure("<rr/>"u8.ToArray(), 3, limits: new(MaxNameCharacters: 1));
        Failure("<r><c/></r>"u8.ToArray(), 6, limits: new(MaxDepth: 1));
        Failure("<r a='1' b='2'/>"u8.ToArray(), 11, limits: new(MaxAttributes: 1));
        Failure("<r/>"u8.ToArray(), 3, limits: new(MaxTokenScalars: 2));
        Failure("<r a='123'/>"u8.ToArray(), 8, ns: true, limits: new(MaxOutputCharacters: 3));
    }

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
        var w = new Utf8XmlWriter(sink,8,64,8,4096);
        Assert.Same(error,Assert.Throws<InvalidOperationException>(() => w.StartElement("r")));
        sink.Callback = () => throw new Exception("must not call sink again");
        Assert.Throws<InvalidOperationException>(() => w.StartElement("r"));
        Assert.Empty(sink.Buffer.WrittenSpan.ToArray());
    }

    [Fact]
    public void Namespace_writer_validates_before_current_tag_sink_effects()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new Utf8XmlWriter(sink,8,64,8,4096,namespaceMode:true);
        w.StartElement("r"); w.Attribute("xmlns:p","u"); w.Attribute("xmlns:q","u");
        w.Attribute("p:a","1"); w.Attribute("q:a","2");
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
        var w = new Utf8XmlWriter(sink,8,64,8,4096,lexicalMode:true);
        Assert.Throws<ArgumentException>(() => w.ProcessingInstruction("p",data));
        Assert.Empty(sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => w.StartElement("r"));
    }

    [Fact]
    public void Memory_manager_reentry_rejects_without_poisoning_outer_feed()
    {
        var r = new R();
        bool armed = false;
        using var memory = new ReentrantMemory(() => { if (armed) Assert.Throws<InvalidOperationException>(() => r.Feed(ReadOnlySpan<byte>.Empty, false, out _)); });
        var sequence = new ReadOnlySequence<byte>(memory.Memory);
        armed = true;
        Assert.Equal(new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.EndElement,"r") }, r.Feed(sequence,true,out var end));
        Assert.Equal(sequence.End,end);
    }

    private sealed class ReentrantMemory(Action callback) : MemoryManager<byte>
    {
        private readonly byte[] bytes = "<r/>"u8.ToArray();
        public override Span<byte> GetSpan() { callback(); return bytes; }
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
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

    private static ReadOnlySequence<byte> Sequence(byte[] bytes, int split)
    {
        var first = new Segment(new byte[] { 99 });
        var last = first.Add(ReadOnlyMemory<byte>.Empty).Add(bytes.AsMemory(0,split)).Add(ReadOnlyMemory<byte>.Empty)
            .Add(bytes.AsMemory(split)).Add(ReadOnlyMemory<byte>.Empty).Add(new byte[] { 99 });
        return new ReadOnlySequence<byte>(first,1,last,0);
    }
    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) { Memory = memory; }
        public Segment Add(ReadOnlyMemory<byte> memory) { var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length }; Next = next; return next; }
    }
}
