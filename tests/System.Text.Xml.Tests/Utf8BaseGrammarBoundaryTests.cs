using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

public sealed class Utf8BaseGrammarBoundaryTests
{
    // XML 1.0 Fifth Edition productions [4], [4a], [2], transcribed independently.
    // Colon is deliberately absent: this profile uses NCNames, not Names.
    private static readonly (int Low, int High)[] Starts =
    {
        (0x41,0x5A), (0x5F,0x5F), (0x61,0x7A), (0xC0,0xD6), (0xD8,0xF6),
        (0xF8,0x2FF), (0x370,0x37D), (0x37F,0x1FFF), (0x200C,0x200D),
        (0x2070,0x218F), (0x2C00,0x2FEF), (0x3001,0xD7FF), (0xF900,0xFDCF),
        (0xFDF0,0xFFFD), (0x10000,0xEFFFF)
    };
    private static readonly (int Low, int High)[] Continuations =
    { (0x2D,0x2E), (0x30,0x39), (0xB7,0xB7), (0x300,0x36F), (0x203F,0x2040) };
    private static readonly (int Low, int High)[] Characters =
    { (9,10), (13,13), (0x20,0xD7FF), (0xE000,0xFFFD), (0x10000,0x10FFFF) };

    private static bool In(int scalar, (int Low, int High)[] ranges) =>
        ranges.Any(r => scalar >= r.Low && scalar <= r.High);

    private static IEnumerable<int> Edges(params (int Low, int High)[][] tables) =>
        tables.SelectMany(t => t).SelectMany(r => new[] { r.Low - 1, r.Low, r.High, r.High + 1 })
            .Where(s => s >= 0 && s <= 0x10FFFF).Distinct().OrderBy(s => s);

    [Fact]
    public void Name_start_and_continuation_endpoints_and_neighboring_holes()
    {
        foreach (int scalar in Edges(Starts, Continuations))
        {
            if (scalar is >= 0xD800 and <= 0xDFFF) continue;
            string character = char.ConvertFromUtf32(scalar);
            foreach (bool initial in new[] { true, false })
            {
                string name = initial ? character : "a" + character;
                bool legal = In(scalar, Starts) || (!initial && In(scalar, Continuations));
                byte[] xml = Join("<", initial ? Raw(scalar) : Join("a", Raw(scalar), ""), "/>");
                if (legal)
                {
                    Check(xml, new[] { T(R.TokenKind.StartElement, name), T(R.TokenKind.EndElement, name) });
                    var sink = new ArrayBufferWriter<byte>();
                    var writer = Writer(sink);
                    writer.StartElement(name); writer.EndElement(); writer.Complete();
                    Assert.Equal(xml, sink.WrittenSpan.ToArray());
                }
                else
                {
                    Reject(xml);
                    WriterReject<ArgumentException>(w => w.StartElement(name));
                }
                byte[] attributeXml = Join("<r ", initial ? Raw(scalar) : Join("a", Raw(scalar), ""), "=\"v\"/>");
                if (legal)
                {
                    Check(attributeXml, new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.Attribute,name,"v"), T(R.TokenKind.EndElement,"r") });
                    var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink);
                    writer.StartElement("r"); writer.Attribute(name,"v"); writer.EndElement(); writer.Complete();
                    Assert.Equal(attributeXml,sink.WrittenSpan.ToArray());
                }
                else
                {
                    Reject(attributeXml);
                    WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Attribute(name,"v"); });
                }
            }
        }
    }

    [Fact]
    public void Char_endpoints_and_holes_have_independent_raw_and_reference_oracles()
    {
        foreach (int scalar in Edges(Characters))
        {
            bool legal = In(scalar, Characters);
            byte[] raw = Join("<r>", Raw(scalar), "</r>");
            byte[] reference = Encoding.ASCII.GetBytes($"<r>&#x{scalar:X};</r>");
            if (!legal)
            {
                Reject(raw); Reject(reference);
                string invalid = scalar <= 0xFFFF ? new string((char)scalar,1) : char.ConvertFromUtf32(scalar);
                WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Text(invalid); });
                WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Attribute("a",invalid); });
                continue;
            }
            string value = char.ConvertFromUtf32(scalar);
            Check(raw, Events(scalar == 13 ? "\n" : value));
            Check(reference, Events(value));
            var sink = new ArrayBufferWriter<byte>();
            var writer = Writer(sink);
            writer.StartElement("r"); writer.Text(value); writer.EndElement(); writer.Complete();
            byte[] expected = scalar == 13 ? "<r>&#xD;</r>"u8.ToArray() : raw;
            Assert.Equal(expected, sink.WrittenSpan.ToArray());
            Check(expected, Events(value));
            byte[] attributeRaw = Join("<r a=\"",Raw(scalar),"\"/>");
            string normalized = scalar is 9 or 10 or 13 ? " " : value;
            Check(attributeRaw,new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.Attribute,"a",normalized), T(R.TokenKind.EndElement,"r") });
            sink = new ArrayBufferWriter<byte>(); writer = Writer(sink);
            writer.StartElement("r"); writer.Attribute("a",value); writer.EndElement(); writer.Complete();
            byte[] attributeExpected = scalar switch
            {
                9 => "<r a=\"&#x9;\"/>"u8.ToArray(),
                10 => "<r a=\"&#xA;\"/>"u8.ToArray(),
                13 => "<r a=\"&#xD;\"/>"u8.ToArray(),
                _ => attributeRaw
            };
            Assert.Equal(attributeExpected,sink.WrittenSpan.ToArray());
            Check(attributeExpected,new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.Attribute,"a",value), T(R.TokenKind.EndElement,"r") });
        }
    }

    [Fact]
    public void Invalid_utf16_is_not_replaced_and_malformed_utf8_is_terminal_at_every_split()
    {
        foreach (string value in new[] { "\uD800", "\uDC00", "\uD800x", "x\uDC00", "\uDC00\uD800", "\0", "\uFFFE", "\uFFFF" })
        {
            WriterReject<ArgumentException>(w => w.StartElement(value));
            WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Text(value); });
            WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Attribute("a", value); });
            WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Attribute(value, "v"); });
        }
        foreach (byte[] bytes in new[]
        {
            new byte[] { 0x80 }, new byte[] { 0xC0,0xAF }, new byte[] { 0xE0,0x80,0xAF },
            new byte[] { 0xF0,0x80,0x80,0xAF }, new byte[] { 0xED,0xA0,0x80 },
            new byte[] { 0xED,0xBF,0xBF }, new byte[] { 0xF4,0x90,0x80,0x80 },
            new byte[] { 0xF5,0x80,0x80,0x80 }, new byte[] { 0xE2,0x28,0xA1 },
            new byte[] { 0xC2 }, new byte[] { 0xE2,0x82 }, new byte[] { 0xF0,0x90,0x80 }
        })
        {
            Reject(Join("<r>", bytes, "</r>"));
            Reject(Join("<r>", bytes, ""));
        }
    }

    [Fact]
    public void Literal_pairing_and_shared_SystemXml_grammar()
    {
        var sink = new OwnedSink();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Attribute("a", "\t\n\r<&>\"é😀");
        writer.Text("<&>\r\n\té😀"); writer.StartElement("c"); writer.EndElement();
        writer.EndElement(); writer.Complete();
        byte[] expected = "<r a=\"&#x9;&#xA;&#xD;&lt;&amp;&gt;&quot;é😀\">&lt;&amp;&gt;&#xD;\n\té😀<c/></r>"u8.ToArray();
        Assert.Equal(expected, sink.Buffer.WrittenSpan.ToArray());
        Assert.Equal((long)expected.Length, writer.BytesWritten);
        var events = new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.Attribute,"a","\t\n\r<&>\"é😀"),
            T(R.TokenKind.Text,value:"<&>\r\n\té😀"), T(R.TokenKind.StartElement,"c"),
            T(R.TokenKind.EndElement,"c"), T(R.TokenKind.EndElement,"r") };
        Check(expected, events);
        var native = new List<R.Token>();
        using (var input = new MemoryStream(expected))
        using (var xml = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            while (xml.Read())
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        string name = xml.Name; bool empty = xml.IsEmptyElement;
                        native.Add(T(R.TokenKind.StartElement,name));
                        if (xml.MoveToFirstAttribute())
                        { do { native.Add(T(R.TokenKind.Attribute,xml.Name,xml.Value)); } while (xml.MoveToNextAttribute()); xml.MoveToElement(); }
                        if (empty) native.Add(T(R.TokenKind.EndElement,name));
                        break;
                    case XmlNodeType.EndElement: native.Add(T(R.TokenKind.EndElement,xml.Name)); break;
                    case XmlNodeType.Text: native.Add(T(R.TokenKind.Text,value:xml.Value)); break;
                    default: throw new Xunit.Sdk.XunitException($"Unexpected shared-grammar node {xml.NodeType}");
                }
        Assert.Equal(events, native.ToArray());
        Assert.False(sink.Disposed);
        Assert.Throws<InvalidOperationException>(() => writer.Text("late"));
        Assert.False(sink.Disposed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("text<r/>")]
    [InlineData("<r/>text")]
    [InlineData("<r/><s/>")]
    [InlineData("<r></s>")]
    [InlineData("<r a='1' a='2'/>")]
    [InlineData("<r a='1'b='2'/>")]
    [InlineData("<r a=unquoted/>")]
    [InlineData("<r><c></r></c>")]
    [InlineData("<r>]]></r>")]
    [InlineData("<p:r/>")]
    [InlineData("<r xmlns='u'/>")]
    [InlineData("<r xmlns:p='u'/>")]
    [InlineData("<?xml version='1.0'?><r/>")]
    [InlineData("<!--x--><r/>")]
    [InlineData("<?p x?><r/>")]
    [InlineData("<r><![CDATA[x]]></r>")]
    [InlineData("<!DOCTYPE r [<!ENTITY x 'y'>]><r>&x;</r>")]
    [InlineData("<r>&unknown;</r>")]
    // These exercise the base profile's grammar exclusions (exact FormatException),
    // not lexical-mode Unsupported policy. The policy rows are tested separately below.
    public void Base_reader_does_not_leak_namespace_or_lexical_features(string xml) => Reject(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void Writer_transitions_and_feature_switches_are_terminal()
    {
        foreach (Action<W> operation in new Action<W>[]
        {
            w => w.Complete(), w => w.EndElement(), w => w.Text("x"), w => w.Attribute("a","v"),
            w => { w.StartElement("r"); w.Complete(); },
            w => { w.StartElement("r"); w.EndElement(); w.StartElement("s"); },
            w => { w.StartElement("r"); w.Text(""); w.Attribute("a","v"); },
            w => w.Comment("x"), w => w.ProcessingInstruction("p","x"), w => w.CData("x"), w => w.XmlDeclaration(true,null)
        }) WriterReject<InvalidOperationException>(operation);
        foreach (Action<W> operation in new Action<W>[]
        {
            w => { w.StartElement("r"); w.Attribute("a","1"); w.Attribute("a","2"); },
            w => w.StartElement("p:r"), w => { w.StartElement("r"); w.Attribute("xmlns","u"); },
            w => { w.StartElement("r"); w.Attribute("xmlns:p","u"); }
        }) WriterReject<ArgumentException>(operation);
    }

    [Fact]
    public void Exact_and_one_over_limits_distinguish_utf16_names_bytes_depth_and_attributes()
    {
        // U+10000: two UTF-16 units, four UTF-8 bytes, one scalar.
        byte[] xml = "<𐀀 a=\"é\"/>"u8.ToArray();
        var expected = new[] { T(R.TokenKind.StartElement,"𐀀"), T(R.TokenKind.Attribute,"a","é"), T(R.TokenKind.EndElement,"𐀀") };
        Check(xml, expected, new(MaxNameCharacters:2, MaxAttributes:1, MaxDepth:1, MaxDocumentBytes:xml.Length, MaxOutputCharacters:6, MaxTokens:3));
        foreach (var limits in new R.Limits[] { new(MaxNameCharacters:1), new(MaxDocumentBytes:xml.Length-1), new(MaxOutputCharacters:5), new(MaxTokens:2) })
            Reject(xml, limits);
        Check("<r><c/></r>"u8.ToArray(), new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.StartElement,"c"), T(R.TokenKind.EndElement,"c"), T(R.TokenKind.EndElement,"r") }, new(MaxDepth:2));
        Reject("<r><c/></r>"u8.ToArray(), new(MaxDepth:1));
        Check("<r a='1' b='2'/>"u8.ToArray(), new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.Attribute,"a","1"), T(R.TokenKind.Attribute,"b","2"), T(R.TokenKind.EndElement,"r") }, new(MaxAttributes:2));
        Reject("<r a='1' b='2'/>"u8.ToArray(), new(MaxAttributes:1));
        Check("<r/>"u8.ToArray(), new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.EndElement,"r") }, new(MaxTokenScalars:3));
        Reject("<r/>"u8.ToArray(), new(MaxTokenScalars:2));
        Check("<𐀀/>"u8.ToArray(),new[] { T(R.TokenKind.StartElement,"𐀀"), T(R.TokenKind.EndElement,"𐀀") },new(MaxTokenScalars:3));
        Reject("<𐀀/>"u8.ToArray(),new(MaxTokenScalars:2));
        Check("\uFEFF<r/>"u8.ToArray(),new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.EndElement,"r") },new(MaxDocumentBytes:7));
        Reject("\uFEFF<r/>"u8.ToArray(),new(MaxDocumentBytes:6));
        var escapedSink = new ArrayBufferWriter<byte>();
        var escapedWriter = new W(escapedSink,1,1,0,12);
        escapedWriter.StartElement("r"); escapedWriter.Text("&"); escapedWriter.EndElement(); escapedWriter.Complete();
        Assert.Equal("<r>&amp;</r>"u8.ToArray(),escapedSink.WrittenSpan.ToArray());
        WriterReject<InvalidOperationException>(w => { w.StartElement("r"); w.Text("&"); w.EndElement(); },bytes:11);
        var sink = new ArrayBufferWriter<byte>();
        var writer = new W(sink,1,2,1,xml.Length);
        writer.StartElement("𐀀"); writer.Attribute("a","é"); writer.EndElement(); writer.Complete();
        Assert.Equal(xml,sink.WrittenSpan.ToArray());
        WriterReject<ArgumentException>(w => w.StartElement("𐀀"), name:1);
        WriterReject<InvalidOperationException>(w => { w.StartElement("𐀀"); w.Attribute("a","é"); w.EndElement(); }, bytes:xml.Length-1);
        WriterReject<InvalidOperationException>(w => { w.StartElement("r"); w.StartElement("c"); }, depth:1);
        WriterReject<InvalidOperationException>(w => { w.StartElement("r"); w.Attribute("a","1"); }, attributes:0);
        WriterReject<InvalidOperationException>(w => { w.StartElement("r"); w.Attribute("a","1"); w.Attribute("b","2"); }, attributes:1);
        sink = new ArrayBufferWriter<byte>(); writer = new W(sink,2,1,0,100);
        writer.StartElement("r"); writer.StartElement("c"); writer.EndElement(); writer.EndElement(); writer.Complete();
        Assert.Equal("<r><c/></r>"u8.ToArray(),sink.WrittenSpan.ToArray());
    }

    [Fact]
    public void Supplementary_closing_names_and_malformed_attribute_names()
    {
        Check("<𐀀></𐀀>"u8.ToArray(), new[] { T(R.TokenKind.StartElement,"𐀀"), T(R.TokenKind.EndElement,"𐀀") });
        Reject("<𐀀></𐀁>"u8.ToArray());
        Reject("<r 1bad='v'/>"u8.ToArray());
        Reject(Join("<r ", new byte[] { 0xED, 0xA0, 0x80 }, "='v'/>"));
    }

    [Theory]
    [InlineData("<r>&#x10000;</r>", "𐀀", 9, 4)]
    [InlineData("<r>𐀀𐀀𐀀𐀀𐀀</r>", "𐀀𐀀𐀀𐀀𐀀", 5, 12)]
    [InlineData("<r>\r\n\r\n\r\n</r>", "\n\n\n", 6, 5)]
    public void Physical_token_scalars_are_not_decoded_utf16_output(string xml, string value, int scalars, int output)
    {
        // Reference spelling counts nine physical scalars but decodes to two UTF-16 units;
        // each physical CRLF counts twice, although normalization emits one unit.
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        Check(bytes, Events(value), new(MaxTokenScalars:scalars, MaxOutputCharacters:output));
        Reject(bytes, new(MaxTokenScalars:scalars-1, MaxOutputCharacters:output));
        Reject(bytes, new(MaxTokenScalars:scalars, MaxOutputCharacters:output-1));
    }

    [Theory]
    [InlineData("<!DOCTYPE r><r/>")]
    [InlineData("<?xml version='1.1'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='UTF-16'?><r/>")]
    public void Intentional_unsupported_lexical_policies_are_not_malformed(string xml) =>
        Reject(Encoding.UTF8.GetBytes(xml), kind:R.FailureKind.Unsupported, lexicalMode:true);

    [Fact]
    public void Sink_failure_identity_is_preserved_and_sink_is_never_retried_or_disposed()
    {
        var sink = new FaultSink(); var writer = Writer(sink);
        Assert.Same(sink.Error, Assert.Throws<IOException>(() => writer.StartElement("r")));
        int calls = sink.Calls;
        Assert.Throws<InvalidOperationException>(() => writer.StartElement("r"));
        Assert.Throws<InvalidOperationException>(() => writer.Complete());
        Assert.Equal(calls,sink.Calls); Assert.False(sink.Disposed);
    }
    private sealed class FaultSink : IBufferWriter<byte>, IDisposable
    {
        public readonly IOException Error = new("deliberate sink failure");
        public int Calls; public bool Disposed;
        public void Advance(int count) { Calls++; throw Error; }
        public Memory<byte> GetMemory(int sizeHint = 0) { Calls++; throw Error; }
        public Span<byte> GetSpan(int sizeHint = 0) { Calls++; throw Error; }
        public void Dispose() => Disposed = true;
    }

    private static R.Token T(R.TokenKind kind, string name = "", string value = "") => new(kind,name,value);
    private static R.Token[] Events(string value) => new[] { T(R.TokenKind.StartElement,"r"), T(R.TokenKind.Text,value:value), T(R.TokenKind.EndElement,"r") };
    private static W Writer(IBufferWriter<byte> sink) => new(sink,8,16,4,4096);
    private static void WriterReject<TException>(Action<W> operation, int depth = 8, int name = 16, int attributes = 4, long bytes = 4096)
        where TException : Exception
    {
        var sink = new OwnedSink(); var writer = new W(sink,depth,name,attributes,bytes);
        Assert.Throws<TException>(() => operation(writer));
        byte[] prefix = sink.Buffer.WrittenSpan.ToArray();
        Assert.Throws<InvalidOperationException>(() => writer.StartElement("r"));
        Assert.Throws<InvalidOperationException>(() => writer.Complete());
        Assert.Equal(prefix,sink.Buffer.WrittenSpan.ToArray()); Assert.False(sink.Disposed);
    }
    private static void Check(byte[] bytes, R.Token[] expected, R.Limits? limits = null)
    {
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(limits); var events = new List<R.Token>(reader.Feed(bytes.AsSpan(0,split),false,out int first));
            events.AddRange(reader.Feed(bytes.AsSpan(split),true,out int second));
            Assert.Equal(split,first); Assert.Equal(bytes.Length-split,second); Assert.Equal(expected,events.ToArray());
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty,true,out _));
        }
        var incremental = new R(limits); var all = new List<R.Token>();
        foreach (byte b in bytes) all.AddRange(incremental.Feed(new[] { b },false,out _));
        all.AddRange(incremental.Feed(ReadOnlySpan<byte>.Empty,true,out _)); Assert.Equal(expected,all.ToArray());
    }
    private static void Reject(byte[] bytes, R.Limits? limits = null, R.FailureKind? kind = null, bool lexicalMode = false)
    {
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(limits, lexicalMode: lexicalMode);
            Action feed = () => { reader.Feed(bytes.AsSpan(0,split),false,out _); reader.Feed(bytes.AsSpan(split),true,out _); };
            // PolicyException derives from FormatException: exact type is essential here.
            kind ??= limits is null ? null : R.FailureKind.ResourceLimit;
            if (kind is { } expected)
                Assert.Equal(expected, Assert.Throws<R.PolicyException>(feed).Kind);
            else
                Assert.Throws<FormatException>(feed);
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty,true,out _));
        }
    }
    private static byte[] Join(string before, byte[] middle, string after) =>
        Encoding.ASCII.GetBytes(before).Concat(middle).Concat(Encoding.ASCII.GetBytes(after)).ToArray();
    // Deliberately encode even forbidden surrogate scalars, without replacement fallback.
    private static byte[] Raw(int s) => s <= 0x7F ? new[] { (byte)s } : s <= 0x7FF ?
        new[] { (byte)(0xC0 | s >> 6), (byte)(0x80 | s & 63) } : s <= 0xFFFF ?
        new[] { (byte)(0xE0 | s >> 12), (byte)(0x80 | s >> 6 & 63), (byte)(0x80 | s & 63) } :
        new[] { (byte)(0xF0 | s >> 18), (byte)(0x80 | s >> 12 & 63), (byte)(0x80 | s >> 6 & 63), (byte)(0x80 | s & 63) };
    private sealed class OwnedSink : IBufferWriter<byte>, IDisposable
    {
        public readonly ArrayBufferWriter<byte> Buffer = new();
        public bool Disposed;
        public void Advance(int count) => Buffer.Advance(count);
        public Memory<byte> GetMemory(int sizeHint = 0) => Buffer.GetMemory(sizeHint);
        public Span<byte> GetSpan(int sizeHint = 0) => Buffer.GetSpan(sizeHint);
        public void Dispose() => Disposed = true;
    }
}
