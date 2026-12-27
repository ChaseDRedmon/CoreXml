using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CoreXml;
using System.Xml;
using W = CoreXml.Utf8XmlWriter;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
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
                    Check(xml, new[] { T(PullTokenKind.StartElement, name), T(PullTokenKind.EndElement, name) });
                    var sink = new ArrayBufferWriter<byte>();
                    var writer = Writer(sink);
                    writer.StartElement(name); writer.EndElement(); writer.Complete();
                    sink.WrittenSpan.ToArray().ShouldBe(xml);
                }
                else
                {
                    if (scalar != ':') Reject(xml);
                    WriterReject<ArgumentException>(w => w.StartElement(name));
                }
                byte[] attributeXml = Join("<r ", initial ? Raw(scalar) : Join("a", Raw(scalar), ""), "=\"v\"/>");
                if (legal)
                {
                    Check(attributeXml, new[] { T(PullTokenKind.StartElement, "r"), T(PullTokenKind.Attribute, name, "v"), T(PullTokenKind.EndElement, "r") });
                    var sink = new ArrayBufferWriter<byte>(); var writer = Writer(sink);
                    writer.StartElement("r"); writer.Attribute(name, "v"); writer.EndElement(); writer.Complete();
                    sink.WrittenSpan.ToArray().ShouldBe(attributeXml);
                }
                else
                {
                    if (scalar != ':') Reject(attributeXml);
                    WriterReject<ArgumentException>(w => { w.StartElement("r"); w.Attribute(name, "v"); });
                }
            }
        }
    }

    [Test]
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
            sink.WrittenSpan.ToArray().ShouldBe(expected);
            Check(expected, Events(value));
            byte[] attributeRaw = Join("<r a=\"", Raw(scalar), "\"/>");
            string normalized = scalar is 9 or 10 or 13 ? " " : value;
            Check(attributeRaw, new[] { T(PullTokenKind.StartElement, "r"), T(PullTokenKind.Attribute, "a", normalized), T(PullTokenKind.EndElement, "r") });
            sink = new ArrayBufferWriter<byte>(); writer = Writer(sink);
            writer.StartElement("r"); writer.Attribute("a", value); writer.EndElement(); writer.Complete();
            byte[] attributeExpected = scalar switch
            {
                9 => "<r a=\"&#x9;\"/>"u8.ToArray(),
                10 => "<r a=\"&#xA;\"/>"u8.ToArray(),
                13 => "<r a=\"&#xD;\"/>"u8.ToArray(),
                _ => attributeRaw
            };
            sink.WrittenSpan.ToArray().ShouldBe(attributeExpected);
            Check(attributeExpected, new[] { T(PullTokenKind.StartElement, "r"), T(PullTokenKind.Attribute, "a", value), T(PullTokenKind.EndElement, "r") });
        }
    }

    [Test]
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

    [Test]
    public void Literal_pairing_and_shared_SystemXml_grammar()
    {
        var sink = new OwnedSink();
        var writer = Writer(sink);
        writer.StartElement("r"); writer.Attribute("a", "\t\n\r<&>\"é😀");
        writer.Text("<&>\r\n\té😀"); writer.StartElement("c"); writer.EndElement();
        writer.EndElement(); writer.Complete();
        byte[] expected = "<r a=\"&#x9;&#xA;&#xD;&lt;&amp;&gt;&quot;é😀\">&lt;&amp;&gt;&#xD;\n\té😀<c/></r>"u8.ToArray();
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(expected);
        writer.BytesWritten.ShouldBe((long)expected.Length);
        var events = new[] { T(PullTokenKind.StartElement, "r"), T(PullTokenKind.Attribute, "a", "\t\n\r<&>\"é😀"),
            T(PullTokenKind.Text, value: "<&>\r\n\té😀"), T(PullTokenKind.StartElement, "c"),
            T(PullTokenKind.EndElement, "c"), T(PullTokenKind.EndElement, "r") };
        Check(expected, events);
        var native = new List<PullToken>();
        using (var input = new MemoryStream(expected))
        using (var xml = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
            while (xml.Read())
                switch (xml.NodeType)
                {
                    case XmlNodeType.Element:
                        string name = xml.Name; bool empty = xml.IsEmptyElement;
                        native.Add(T(PullTokenKind.StartElement, name));
                        if (xml.MoveToFirstAttribute())
                        { do { native.Add(T(PullTokenKind.Attribute, xml.Name, xml.Value)); } while (xml.MoveToNextAttribute()); xml.MoveToElement(); }
                        if (empty) native.Add(T(PullTokenKind.EndElement, name));
                        break;
                    case XmlNodeType.EndElement: native.Add(T(PullTokenKind.EndElement, xml.Name)); break;
                    case XmlNodeType.Text: native.Add(T(PullTokenKind.Text, value: xml.Value)); break;
                    default: throw new ShouldAssertException($"Unexpected shared-grammar node {xml.NodeType}");
                }
        native.ToArray().ShouldBe(events);
        sink.Disposed.ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Text("late"));
        sink.Disposed.ShouldBeFalse();
    }

    [Test]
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

    [Test]
    public void Exact_and_one_over_limits_distinguish_utf16_names_bytes_depth_and_attributes()
    {
        // U+10000: two UTF-16 units, four UTF-8 bytes, one scalar.
        byte[] xml = "<𐀀 a=\"é\"/>"u8.ToArray();
        var escapedSink = new ArrayBufferWriter<byte>();
        var escapedWriter = new W(escapedSink, 1, 1, 0, 12);
        escapedWriter.StartElement("r"); escapedWriter.Text("&"); escapedWriter.EndElement(); escapedWriter.Complete();
        escapedSink.WrittenSpan.ToArray().ShouldBe("<r>&amp;</r>"u8.ToArray());
        WriterReject<XmlProcessingException>(w => { w.StartElement("r"); w.Text("&"); w.EndElement(); }, bytes: 11);
        var sink = new ArrayBufferWriter<byte>();
        var writer = new W(sink, 1, 2, 1, xml.Length);
        writer.StartElement("𐀀"); writer.Attribute("a", "é"); writer.EndElement(); writer.Complete();
        sink.WrittenSpan.ToArray().ShouldBe(xml);
        WriterReject<XmlProcessingException>(w => w.StartElement("𐀀"), name: 1);
        WriterReject<XmlProcessingException>(w => { w.StartElement("𐀀"); w.Attribute("a", "é"); w.EndElement(); }, bytes: xml.Length - 1);
        WriterReject<XmlProcessingException>(w => { w.StartElement("r"); w.StartElement("c"); }, depth: 1);
        WriterReject<XmlProcessingException>(w => { w.StartElement("r"); w.Attribute("a", "1"); }, attributes: 0);
        WriterReject<XmlProcessingException>(w => { w.StartElement("r"); w.Attribute("a", "1"); w.Attribute("b", "2"); }, attributes: 1);
        sink = new ArrayBufferWriter<byte>(); writer = new W(sink, 2, 1, 0, 100);
        writer.StartElement("r"); writer.StartElement("c"); writer.EndElement(); writer.EndElement(); writer.Complete();
        sink.WrittenSpan.ToArray().ShouldBe("<r><c/></r>"u8.ToArray());
    }

    [Test]
    public void Supplementary_closing_names_and_malformed_attribute_names()
    {
        Check("<𐀀></𐀀>"u8.ToArray(), new[] { T(PullTokenKind.StartElement, "𐀀"), T(PullTokenKind.EndElement, "𐀀") });
        Reject("<𐀀></𐀁>"u8.ToArray());
        Reject("<r 1bad='v'/>"u8.ToArray());
        Reject(Join("<r ", new byte[] { 0xED, 0xA0, 0x80 }, "='v'/>"));
    }

    [Test]
    public void Sink_failure_identity_is_preserved_and_sink_is_never_retried_or_disposed()
    {
        var sink = new FaultSink(); var writer = Writer(sink);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => writer.StartElement("r")).ShouldBeSameAs(sink.Error);
        int calls = sink.Calls;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.StartElement("r"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Complete());
        sink.Calls.ShouldBe(calls); sink.Disposed.ShouldBeFalse();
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

    private static PullToken T(PullTokenKind kind, string name = "", string value = "") => new(kind, name, value);
    private static PullToken[] Events(string value) => new[] { T(PullTokenKind.StartElement, "r"), T(PullTokenKind.Text, value: value), T(PullTokenKind.EndElement, "r") };
    private static W Writer(IBufferWriter<byte> sink) => new(sink, 8, 16, 4, 4096);
    private static void WriterReject<TException>(Action<W> operation, int depth = 8, int name = 16, int attributes = 4, long bytes = 4096)
        where TException : Exception
    {
        var sink = new OwnedSink(); var writer = new W(sink, depth, name, attributes, bytes);
        ShouldlyTestExtensions.ShouldThrowExact<TException>(() => operation(writer));
        byte[] prefix = sink.Buffer.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.StartElement("r"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.Complete());
        sink.Buffer.WrittenSpan.ToArray().ShouldBe(prefix); sink.Disposed.ShouldBeFalse();
    }
    private static void Check(byte[] bytes, PullToken[] expected)
    {
        PullTokenTestHelper.ReadAll(bytes, resolveNamespaces: false).ShouldBe(expected);
        PullTokenTestHelper.ReadSplit(bytes, bytes.Length / 2, resolveNamespaces: false).ShouldBe(expected);
    }
    private static void Reject(byte[] bytes)
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(bytes, resolveNamespaces: false));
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
