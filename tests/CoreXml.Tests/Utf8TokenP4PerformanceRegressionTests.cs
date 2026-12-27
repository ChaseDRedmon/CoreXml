using System;
using System.Buffers;
using System.Linq;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8TokenP4PerformanceRegressionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Utf8XmlWriter_handles_large_strings_surrogate_chunk_boundaries_and_split_cdata_end(bool namespaceMode)
    {
        // Exceeds MaxEscapeChunkChars (1024) and MaxOpScratchChars (8192) with surrogate pairs straddling chunk boundary.
        string attrVal = new string('a', 1023) + "😀&<>\"\r\n\t" + new string('b', 9000);
        string textVal = new string('x', 1023) + "😀&<>\r\n" + new string('Ω', 2000) + new string('y', 10000);
        string bigName = "n" + new string('z', 9000);

        var sink = new ArrayBufferWriter<byte>();
        var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 16384, maxAttributes: 8,
            maxDocumentBytes: 1_000_000, namespaceMode: namespaceMode);
        writer.StartElement(bigName);
        writer.Attribute("k", attrVal);
        writer.Text(textVal);
        writer.EndElement();
        writer.Complete();

        byte[] written = sink.WrittenSpan.ToArray();
        var tokens = PullTokenTestHelper.ReadAll(written, resolveNamespaces: namespaceMode, maxNameLength: 16384);
        tokens.Length.ShouldBe(4);
        tokens[0].Name.ShouldBe(bigName);
        tokens[1].Value.ShouldBe(attrVal);
        tokens[2].Value.ShouldBe(textVal);
        tokens[3].Name.ShouldBe(bigName);

        // Split ]]> across Write(ASCII) and Write(non-ASCII + ]]) before ElementContentFragment(">")
        foreach (string prefix in new[] { "a]]", "Ω]]" })
        {
            var rawSink = new ArrayBufferWriter<byte>();
            var rawWriter = new Utf8XmlWriter(rawSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
            rawWriter.StartElement("r");
            rawWriter.Text(prefix);
            Should.Throw<XmlProcessingException>(() => rawWriter.ElementContentFragment(">"));
        }
    }

    [Test]
    public void Xml10Edition_Fourth_and_Fifth_parity_preserved_in_reader_and_writer()
    {
        // Fourth Edition BMP valid name char U+00E9 accepted in both; Fifth-only U+0132 & astral U+10000 rejected in Fourth, accepted in Fifth.
        foreach (string fifthOnly in new[] { "\u0132", "\U00010000" })
        {
            byte[] xml = Encoding.UTF8.GetBytes($"<{fifthOnly}/>");
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(xml, Xml10Edition.Fourth));

            var tokens = PullTokenTestHelper.ReadAll(xml, Xml10Edition.Fifth);
            tokens.Length.ShouldBe(2);
            tokens[0].Name.ShouldBe(fifthOnly);

            var w4 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), Xml10Edition.Fourth, 8, 64, 8, 4096);
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w4.StartElement(fifthOnly));

            var w5Sink = new ArrayBufferWriter<byte>();
            var w5 = new Utf8XmlWriter(w5Sink, Xml10Edition.Fifth, 8, 64, 8, 4096);
            w5.StartElement(fifthOnly);
            w5.EndElement();
            w5.Complete();
            w5Sink.WrittenSpan.ToArray().ShouldBe(xml);
        }

        // Valid Fourth Edition non-ASCII name U+00E9 works in both
        byte[] valid4 = Encoding.UTF8.GetBytes("<é a='1'/>");
        PullTokenTestHelper.ReadAll(valid4, Xml10Edition.Fourth)[0].Name.ShouldBe("é");
    }

    [Test]
    public void Xml10Edition_edge_scalars_and_control_chars_match_spec_in_reader_and_writer()
    {
        var cases = new (int scalar, bool start4, bool char4, bool start5, bool char5)[]
        {
            (0x00B7, false, true,  false, true),
            (0x0131, true,  true,  true,  true),
            (0x0132, false, false, true,  true),
            (0x02D0, false, true,  true,  true),
            (0x037E, false, false, false, false),
            (0x200C, false, false, true,  true),
            (0xFFFE, false, false, false, false),
            (0xFFFF, false, false, false, false),
        };

        foreach (var (scalar, s4, c4, s5, c5) in cases)
        {
            string ch = char.ConvertFromUtf32(scalar);
            foreach (bool fourth in new[] { false, true })
            {
                Xml10Edition ed = fourth ? Xml10Edition.Fourth : Xml10Edition.Fifth;
                bool expectStart = fourth ? s4 : s5;
                bool expectChar = fourth ? c4 : c5;

                byte[] xmlStart = Encoding.UTF8.GetBytes($"<{ch}/>");
                if (expectStart) PullTokenTestHelper.ReadAll(xmlStart, ed)[0].Name.ShouldBe(ch);
                else ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(xmlStart, ed));

                var wStart = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), ed, 8, 64, 8, 4096);
                if (expectStart) { wStart.StartElement(ch); wStart.EndElement(); wStart.Complete(); }
                else ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wStart.StartElement(ch));

                byte[] xmlChar = Encoding.UTF8.GetBytes($"<a{ch}b/>");
                if (expectChar) PullTokenTestHelper.ReadAll(xmlChar, ed)[0].Name.ShouldBe("a" + ch + "b");
                else ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(xmlChar, ed));

                var wChar = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), ed, 8, 64, 8, 4096);
                if (expectChar) { wChar.StartElement("a" + ch + "b"); wChar.EndElement(); wChar.Complete(); }
                else ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => wChar.StartElement("a" + ch + "b"));
            }
        }

        for (int ctrl = 0; ctrl <= 0x1F; ctrl++)
        {
            bool allowed = ctrl is 9 or 10 or 13;
            string s = "a" + (char)ctrl + "b";
            byte[] textXml = Encoding.UTF8.GetBytes("<r>" + s + "</r>");
            if (allowed) PullTokenTestHelper.ReadAll(textXml).Length.ShouldBe(3);
            else ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(textXml));

            var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), 8, 64, 8, 4096);
            w.StartElement("r");
            if (allowed) { w.Text(s); w.EndElement(); w.Complete(); }
            else ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.Text(s));
        }
    }

    [Test]
    public void Utf8XmlWriter_fast_paths_layout_empty_close_opScratch_bracketSuffix_and_Utf8_bounds()
    {
        // _spaceBeforeEmptyClose + _flatChildLayout in both namespaceMode false and true
        foreach (bool nsMode in new[] { false, true })
        foreach (string layout in new[] { "\n  ", "\r\n  " })
        {
            var sink = new ArrayBufferWriter<byte>();
            var w = new Utf8XmlWriter(sink, 8, 64, 8, 4096, nsMode, lexicalMode: false,
                long.MaxValue, spaceBeforeEmptyClose: true, flatChildLayout: layout);
            w.StartElement("root");
            w.StartElement("child");
            w.EndElement();
            w.StartElement("child2");
            w.Attribute("a", "1");
            w.Text("x");
            w.EndElement();
            w.EndElement();
            w.Complete();

            string nl = layout[0] == '\r' ? "\r\n" : "\n";
            string expected = $"<root>{layout}<child />{layout}<child2 a=\"1\">x</child2>{nl}</root>";
            Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(expected);
        }

        // Exact _opScratch boundaries (8192 vs 8193) and surrogate at 1023/1024 in Attribute
        foreach (int valLen in new[] { 1364, 1365 })
        {
            string val = new string('"', valLen);
            var sNoNs = new ArrayBufferWriter<byte>();
            var wNoNs = new Utf8XmlWriter(sNoNs, 8, 64, 8, 100000, namespaceMode: false);
            wNoNs.StartElement("r");
            wNoNs.Attribute("abcd", val);
            wNoNs.EndElement();
            wNoNs.Complete();

            var sNs = new ArrayBufferWriter<byte>();
            var wNs = new Utf8XmlWriter(sNs, 8, 64, 8, 100000, namespaceMode: true);
            wNs.StartElement("r");
            wNs.Attribute("abcd", val);
            wNs.EndElement();
            wNs.Complete();

            sNs.WrittenSpan.ToArray().ShouldBe(sNoNs.WrittenSpan.ToArray());
        }

        // _bracketSuffix across 1024-char chunk, surrogate, non-ASCII, and escaped '>' transitions
        foreach (string s in new[]
        {
            new string('a', 1023) + "]]",
            new string('\u03a9', 1023) + "]]",
            new string('a', 1022) + "\U0001F600]]",
        })
        {
            var sink = new ArrayBufferWriter<byte>();
            var w = new Utf8XmlWriter(sink, 8, 64, 8, 100000, namespaceMode: true, lexicalMode: true);
            w.StartElement("r");
            w.Text(s);
            Should.Throw<XmlProcessingException>(() => w.ElementContentFragment(">"));
        }

        // #426 internal allowCarriageReturn in Comment/CDATA/PI + reader roundtrip
        var lexSink = new ArrayBufferWriter<byte>();
        var lexWriter = new Utf8XmlWriter(lexSink, 8, 64, 8, 4096, lexicalMode: true);
        lexWriter.Comment("c1\r\nc2\rc3", allowCarriageReturn: true);
        lexWriter.StartElement("r");
        lexWriter.CData("d1\r\nd2\rd3", allowCarriageReturn: true);
        lexWriter.ProcessingInstruction("pi", " data\r\nmore\rline", allowCarriageReturn: true, allowLeadingWhitespace: true);
        lexWriter.EndElement();
        lexWriter.Complete();
        var lexTokens = PullTokenTestHelper.ReadAll(lexSink.WrittenSpan, resolveNamespaces: false);
        lexTokens[0].Value.ShouldBe("c1\nc2\nc3");
        lexTokens[2].Value.ShouldBe("d1\nd2\nd3");
        lexTokens[3].Value.ShouldBe("data\nmore\nline");

        // #428 TextUtf8 / AttributeUtf8 multi-byte UTF-8 straddling 1024-byte stackalloc chunk
        byte[] utf8 = Encoding.UTF8.GetBytes(new string('a', 1023) + "\U0001F600" + "&" + new string('\u00e9', 600));
        var utf8Sink = new ArrayBufferWriter<byte>();
        var utf8Writer = new Utf8XmlWriter(utf8Sink, 8, 64, 8, 100000);
        utf8Writer.StartElement("r");
        utf8Writer.AttributeUtf8("k", utf8);
        utf8Writer.TextUtf8(utf8);
        utf8Writer.EndElement();
        utf8Writer.Complete();
        var utf8Tokens = PullTokenTestHelper.ReadAll(utf8Sink.WrittenSpan, resolveNamespaces: false);
        string expectedUtf8 = Encoding.UTF8.GetString(utf8);
        utf8Tokens[1].Value.ShouldBe(expectedUtf8);
        utf8Tokens[2].Value.ShouldBe(expectedUtf8);
    }

    [Test]
    public void ScanReference_resets_pending_CR_skipLf_state()
    {
        // W3C XML 1.0 §2.11: CR not followed by LF normalizes to LF, and must NOT eat a later LF after a reference.
        byte[] contentXml = Encoding.UTF8.GetBytes("<r>\r&amp;\n</r>");
        var contentTokens = PullTokenTestHelper.ReadAll(contentXml, resolveNamespaces: false);
        contentTokens.Single(t => t.Kind == PullTokenKind.Text).Value.ShouldBe("\n&\n");

        byte[] attrXml = Encoding.UTF8.GetBytes("<r a=\"\r&amp;\n\"/>");
        var attrTokens = PullTokenTestHelper.ReadAll(attrXml, resolveNamespaces: false);
        attrTokens.Single(t => t.Kind == PullTokenKind.Attribute).Value.ShouldBe(" & ");

        byte[] badRefXml = Encoding.UTF8.GetBytes("<r>\r&\n;</r>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => PullTokenTestHelper.ReadAll(badRefXml, resolveNamespaces: false));
    }
}
