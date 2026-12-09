using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenP4PerformanceRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NameCache_reuses_repeated_ascii_and_non_ascii_names_across_splits(bool namespaceAware)
    {
        string xml = namespaceAware
            ? "<p:root xmlns:p='urn:test'>" +
              "<p:item p:attr='1' p:é='2' p:\U00010000='3'>a</p:item>" +
              "<p:item p:attr='4' p:é='5' p:\U00010000='6'>b</p:item>" +
              "</p:root>"
            : "<root>" +
              "<item attr='1' é='2' \U00010000='3'>a</item>" +
              "<item attr='4' é='5' \U00010000='6'>b</item>" +
              "</root>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        foreach (int chunkSize in new[] { bytes.Length, 7, 1 })
        {
            var reader = new Utf8XmlReader(namespaceAware: namespaceAware);
            var tokens = new List<Utf8XmlReader.Token>();
            for (int offset = 0; offset < bytes.Length; offset += chunkSize)
            {
                int len = Math.Min(chunkSize, bytes.Length - offset);
                bool final = offset + len == bytes.Length;
                tokens.AddRange(reader.Feed(bytes.AsSpan(offset, len), final, out int consumed));
                Assert.Equal(len, consumed);
            }
            Assert.Equal(bytes.Length, reader.BytesProcessed);

            var items = tokens.Where(t => t.Kind == Utf8XmlReader.TokenKind.StartElement && t.Name.EndsWith("item", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, items.Length);
            Assert.True(ReferenceEquals(items[0].Name, items[1].Name));

            foreach (string suffix in new[] { "attr", "é", "\U00010000" })
            {
                var attrs = tokens.Where(t => t.Kind == Utf8XmlReader.TokenKind.Attribute && t.Name.EndsWith(suffix, StringComparison.Ordinal)).ToArray();
                Assert.Equal(2, attrs.Length);
                Assert.True(ReferenceEquals(attrs[0].Name, attrs[1].Name));
            }
        }
    }

    [Fact]
    public void NameCache_remains_bounded_above_cache_capacity()
    {
        var sb = new StringBuilder("<root>");
        for (int i = 0; i < 4500; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<n{i}/>");
        sb.Append("</root>");
        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());

        var reader = new Utf8XmlReader();
        var tokens = reader.Feed(bytes, finalBlock: true, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(2 + 4500 * 2, tokens.Length);
        Assert.Equal("n4499", tokens[^3].Name);
    }

    [Fact]
    public void LexicalState_gates_bulk_text_and_reference_scans_for_comments_pis_and_cdata()
    {
        string longAscii = new string('a', 300) + "&amp;" + new string('b', 300);
        string xml = $"<root><!--{longAscii}--><?pi {longAscii}?><![CDATA[{longAscii}]]>{longAscii}</root>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        void AssertTokens(Utf8XmlReader.Token[] tokens)
        {
            Assert.Equal(6, tokens.Length);
            Assert.Equal(Utf8XmlReader.TokenKind.StartElement, tokens[0].Kind);
            Assert.Equal(Utf8XmlReader.TokenKind.Comment, tokens[1].Kind);
            Assert.Equal(longAscii, tokens[1].Value);
            Assert.Equal(Utf8XmlReader.TokenKind.ProcessingInstruction, tokens[2].Kind);
            Assert.Equal("pi", tokens[2].Name);
            Assert.Equal(longAscii, tokens[2].Value);
            Assert.Equal(Utf8XmlReader.TokenKind.CData, tokens[3].Kind);
            Assert.Equal(longAscii, tokens[3].Value);
            Assert.Equal(Utf8XmlReader.TokenKind.Text, tokens[4].Kind);
            Assert.Equal(new string('a', 300) + "&" + new string('b', 300), tokens[4].Value);
            Assert.Equal(Utf8XmlReader.TokenKind.EndElement, tokens[5].Kind);
        }

        // Single span
        var r1 = new Utf8XmlReader(lexicalMode: true);
        AssertTokens(r1.Feed(bytes, finalBlock: true, out int consumed1));
        Assert.Equal(bytes.Length, consumed1);
        Assert.Equal(bytes.Length, r1.BytesProcessed);

        // Multi-segment sequence
        var r2 = new Utf8XmlReader(lexicalMode: true);
        var seq = BuildSequence(bytes, 13);
        AssertTokens(r2.Feed(seq, finalBlock: true, out SequencePosition consumed2));
        Assert.Equal(seq.End, consumed2);
        Assert.Equal(bytes.Length, r2.BytesProcessed);

        // 1-byte incremental feeds
        var r3 = new Utf8XmlReader(lexicalMode: true);
        var list = new List<Utf8XmlReader.Token>();
        for (int i = 0; i < bytes.Length; i++)
            list.AddRange(r3.Feed(bytes.AsSpan(i, 1), i == bytes.Length - 1, out _));
        AssertTokens(list.ToArray());

        // Forbidden character inside comment must still fail at exact byte offset.
        byte[] badComment = Encoding.UTF8.GetBytes("<root><!--" + new string('c', 50) + "\0--></root>");
        var rBad = new Utf8XmlReader(lexicalMode: true);
        int badConsumed = 0;
        Assert.Throws<FormatException>(() => rBad.Feed(badComment, finalBlock: true, out badConsumed));
        Assert.Equal(61, badConsumed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScanText_and_ScanName_enforce_MaxDocumentBytes_and_BytesProcessed(bool namespaceAware)
    {
        // ScanText hitting MaxDocumentBytes mid-run
        byte[] textPayload = Encoding.UTF8.GetBytes("<r>" + new string('x', 100) + "</r>");
        var rText = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxDocumentBytes: 25), namespaceAware: namespaceAware);
        int cText = 0;
        var exText = Assert.Throws<Utf8XmlReader.PolicyException>(() => rText.Feed(textPayload, finalBlock: true, out cText));
        Assert.Equal(Utf8XmlReader.FailureKind.ResourceLimit, exText.Kind);
        Assert.Equal("Document byte limit.", exText.Message);
        Assert.Equal(25, rText.BytesProcessed);
        Assert.Equal(26, cText);

        // MaxDocumentBytes wins over forbidden character at the exact limit byte inside ScanText.
        byte[] tiePayload = Encoding.UTF8.GetBytes("<r>abcd\0ef</r>");
        var rTie = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxDocumentBytes: 7), namespaceAware: namespaceAware);
        int cTie = 0;
        var exTie = Assert.Throws<Utf8XmlReader.PolicyException>(() => rTie.Feed(tiePayload, finalBlock: true, out cTie));
        Assert.Equal("Document byte limit.", exTie.Message);
        Assert.Equal(7, rTie.BytesProcessed);
        Assert.Equal(8, cTie);

        // Forbidden character before MaxDocumentBytes stops at exact byte and includes detecting byte in BytesProcessed.
        var rForb = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxDocumentBytes: 100), namespaceAware: namespaceAware);
        int cForb = 0;
        Assert.Throws<FormatException>(() => rForb.Feed(tiePayload, finalBlock: true, out cForb));
        Assert.Equal(8, cForb);
        Assert.Equal(8, rForb.BytesProcessed);

        // ScanName hitting MaxDocumentBytes mid-run
        byte[] namePayload = Encoding.UTF8.GetBytes("<abcdefghij/>");
        var rName = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxDocumentBytes: 5), namespaceAware: namespaceAware);
        int cName = 0;
        var exName = Assert.Throws<Utf8XmlReader.PolicyException>(() => rName.Feed(namePayload, finalBlock: true, out cName));
        Assert.Equal("Document byte limit.", exName.Message);
        Assert.Equal(5, rName.BytesProcessed);
        Assert.Equal(6, cName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScanText_and_ScanName_enforce_MaxOutputCharacters_with_nonzero_output_and_stagedCharacters(bool namespaceAware)
    {
        // First element emits output = 2 ("r") + 5 ("hello") = 7 (or in ns mode staged/emitted).
        // Next element "<abcdefgh>" adds stagedCharacters / output, pushing ScanName past MaxOutputCharacters = 12.
        byte[] nameOverflow = Encoding.UTF8.GetBytes("<r>hello<abcdefgh/></r>");
        var rName = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 12), namespaceAware: namespaceAware);
        int cName = 0;
        var exName = Assert.Throws<Utf8XmlReader.PolicyException>(() => rName.Feed(nameOverflow, finalBlock: true, out cName));
        Assert.Equal(Utf8XmlReader.FailureKind.ResourceLimit, exName.Kind);
        Assert.Equal("Value limit.", exName.Message);
        // "<r>" (3) -> output=1; "hello" (5) -> output=6; "<" (1); "abcdefg" would reach 6+7=13 > 12 at 'g' (offset 3+5+1+7 = 16).
        Assert.Equal(16, cName);
        Assert.Equal(16, rName.BytesProcessed);

        // Attribute name + stagedCharacters in namespace mode overflowing MaxOutputCharacters during ScanName
        byte[] attrOverflow = Encoding.UTF8.GetBytes("<root a='1234' bbbbbbb='1'/>");
        var rAttr = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 15), namespaceAware: true);
        int cAttr = 0;
        var exAttr = Assert.Throws<Utf8XmlReader.PolicyException>(() => rAttr.Feed(attrOverflow, finalBlock: true, out cAttr));
        Assert.Equal("Value limit.", exAttr.Message);
        // stagedCharacters after root (4) + a (1) + 1234 (4) = 9; "bbbbbbb" hits 9+7=16 > 15 at 7th 'b'.
        Assert.Equal(22, cAttr);
        Assert.Equal(22, rAttr.BytesProcessed);

        // ScanText CRLF normalization across feed boundaries respects MaxOutputCharacters exact byte offset
        byte[] crlfPart1 = Encoding.UTF8.GetBytes("<r>abc\r");
        byte[] crlfPart2 = Encoding.UTF8.GetBytes("\ndef</r>");
        var rCrlf = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxOutputCharacters: 7), namespaceAware: namespaceAware);
        rCrlf.Feed(crlfPart1, finalBlock: false, out int c1);
        Assert.Equal(crlfPart1.Length, c1);
        int c2 = 0;
        var exCrlf = Assert.Throws<Utf8XmlReader.PolicyException>(() => rCrlf.Feed(crlfPart2, finalBlock: true, out c2));
        Assert.Equal("Value limit.", exCrlf.Message);
        // output=1 ("r"), buffer="abc\n" (4) -> 5; leading '\n' dropped; 'd'->6, 'e'->7, 'f'->8 > 7 at byte index 4 ('f' is 4th byte of part2).
        Assert.Equal(4, c2);
        Assert.Equal(crlfPart1.Length + 4, rCrlf.BytesProcessed);
    }

    [Fact]
    public void ScanReference_preserves_exact_offsets_for_non_ascii_control_and_quotas()
    {
        // Non-ASCII inside reference must fail at the non-ASCII byte, not at ';'.
        byte[] nonAsciiRef = Encoding.UTF8.GetBytes("<r>&é;</r>");
        var r1 = new Utf8XmlReader();
        int c1 = 0;
        Assert.Throws<FormatException>(() => r1.Feed(nonAsciiRef, finalBlock: true, out c1));

        var r1Slow = new Utf8XmlReader();
        int c1Slow = 0;
        for (int i = 0; i < nonAsciiRef.Length; i++)
        {
            try { r1Slow.Feed(nonAsciiRef.AsSpan(i, 1), i == nonAsciiRef.Length - 1, out _); }
            catch (FormatException) { c1Slow = i + 1; break; }
        }
        Assert.Equal(c1Slow, r1.BytesProcessed);
        Assert.Equal(c1Slow, c1);

        // Control char inside reference fails at exact byte.
        byte[] ctrlRef = Encoding.UTF8.GetBytes("<r>&a\0b;</r>");
        var r2 = new Utf8XmlReader();
        int c2 = 0;
        Assert.Throws<FormatException>(() => r2.Feed(ctrlRef, finalBlock: true, out c2));
        Assert.Equal(6, c2);
        Assert.Equal(6, r2.BytesProcessed);

        // MaxDocumentBytes mid-reference excludes the exceeding byte from BytesProcessed.
        byte[] refDoc = Encoding.UTF8.GetBytes("<r>&amp;</r>");
        var r3 = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxDocumentBytes: 5));
        int c3 = 0;
        var ex3 = Assert.Throws<Utf8XmlReader.PolicyException>(() => r3.Feed(refDoc, finalBlock: true, out c3));
        Assert.Equal("Document byte limit.", ex3.Message);
        Assert.Equal(5, r3.BytesProcessed);
        Assert.Equal(6, c3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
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
        var reader = new Utf8XmlReader(new Utf8XmlReader.Limits(MaxNameCharacters: 16384, MaxOutputCharacters: 1_000_000),
            namespaceAware: namespaceMode);
        var tokens = reader.Feed(written, finalBlock: true, out int consumed);
        Assert.Equal(written.Length, consumed);
        Assert.Equal(4, tokens.Length);
        Assert.Equal(bigName, tokens[0].Name);
        Assert.Equal(attrVal, tokens[1].Value);
        Assert.Equal(textVal, tokens[2].Value);
        Assert.Equal(bigName, tokens[3].Name);

        // Split ]]> across Write(ASCII) and Write(non-ASCII + ]]) before ElementContentFragment(">")
        foreach (string prefix in new[] { "a]]", "Ω]]" })
        {
            var rawSink = new ArrayBufferWriter<byte>();
            var rawWriter = new Utf8XmlWriter(rawSink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
            rawWriter.StartElement("r");
            rawWriter.Text(prefix);
            Assert.ThrowsAny<XmlProcessingException>(() => rawWriter.ElementContentFragment(">"));
        }
    }

    [Fact]
    public void Xml10Edition_Fourth_and_Fifth_parity_preserved_in_reader_and_writer()
    {
        // Fourth Edition BMP valid name char U+00E9 accepted in both; Fifth-only U+0132 & astral U+10000 rejected in Fourth, accepted in Fifth.
        foreach (string fifthOnly in new[] { "\u0132", "\U00010000" })
        {
            byte[] xml = Encoding.UTF8.GetBytes($"<{fifthOnly}/>");
            var r4 = new Utf8XmlReader(Xml10Edition.Fourth, limits: null);
            Assert.Throws<FormatException>(() => r4.Feed(xml, finalBlock: true, out _));

            var r5 = new Utf8XmlReader(Xml10Edition.Fifth, limits: null);
            var tokens = r5.Feed(xml, finalBlock: true, out _);
            Assert.Equal(2, tokens.Length);
            Assert.Equal(fifthOnly, tokens[0].Name);

            var w4 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), Xml10Edition.Fourth, 8, 64, 8, 4096);
            Assert.Throws<ArgumentException>(() => w4.StartElement(fifthOnly));

            var w5Sink = new ArrayBufferWriter<byte>();
            var w5 = new Utf8XmlWriter(w5Sink, Xml10Edition.Fifth, 8, 64, 8, 4096);
            w5.StartElement(fifthOnly);
            w5.EndElement();
            w5.Complete();
            Assert.Equal(xml, w5Sink.WrittenSpan.ToArray());
        }

        // Valid Fourth Edition non-ASCII name U+00E9 works in both
        byte[] valid4 = Encoding.UTF8.GetBytes("<é a='1'/>");
        var r4Ok = new Utf8XmlReader(Xml10Edition.Fourth, limits: null);
        Assert.Equal("é", r4Ok.Feed(valid4, finalBlock: true, out _)[0].Name);
    }

    [Fact]
    public void ReadOnlySequence_fast_path_boundaries_preserve_parity_with_empty_and_single_byte_segments()
    {
        string xml = "<p:r\u00e9 xmlns:p='urn:1' p:a='1&amp;\U0001F600'>" +
                     "lead<!--c1-->mid<?pi d1?>post<![CDATA[cd1]]>tail" +
                     "&amp;&#x1F600;]]&gt;" +
                     "</p:r\u00e9>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var rSpan = new Utf8XmlReader(namespaceAware: true, lexicalMode: true);
        var expected = rSpan.Feed(bytes, finalBlock: true, out int cSpan);
        Assert.Equal(bytes.Length, cSpan);

        foreach (int[] pattern in new[] { new[] { 1 }, new[] { 0, 1, 0, 2, 3, 0, 1 } })
        {
            var rSeq = new Utf8XmlReader(namespaceAware: true, lexicalMode: true);
            var seq = BuildSequencePattern(bytes, pattern);
            var actual = rSeq.Feed(seq, finalBlock: true, out SequencePosition cSeq);
            Assert.Equal(seq.End, cSeq);
            Assert.Equal(bytes.Length, rSeq.BytesProcessed);
            Assert.Equal(expected, actual);
        }

        // Split ]]> across fast-path ScanText and ] / > boundaries in ReadOnlySequence
        byte[] badCdata = Encoding.UTF8.GetBytes("<r>abc\r\n]]></r>");
        var badSeq = BuildSequencePattern(badCdata, new[] { 0, 1, 0, 2, 1 });
        var rBad = new Utf8XmlReader();
        SequencePosition badPos = badSeq.Start;
        Assert.Throws<FormatException>(() => rBad.Feed(badSeq, finalBlock: true, out badPos));
        Assert.Equal(11, rBad.BytesProcessed);
        Assert.Equal(11, badSeq.Slice(badSeq.Start, badPos).Length);
    }

    [Fact]
    public void NameCache_handles_hash_collisions_and_caps_at_4096()
    {
        // "Aa" and "BB" have identical _nameHash (65*31+97 == 66*31+66 == 2112).
        var sb = new StringBuilder("<root>");
        for (int i = 0; i < 4096; i++)
        {
            sb.Append('<');
            for (int b = 0; b < 12; b++)
                sb.Append(((i >> b) & 1) == 0 ? "Aa" : "BB");
            sb.Append("/>");
        }
        for (int i = 0; i < 64; i++)
        {
            sb.Append('<');
            for (int b = 0; b < 14; b++)
                sb.Append(((i >> b) & 1) == 0 ? "Aa" : "BB");
            sb.Append("/>");
        }
        sb.Append("<AaAaAaAaAaAaAaAaAaAaAaAa/>");
        sb.Append("</root>");

        byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
        var reader = new Utf8XmlReader();
        var tokens = reader.Feed(bytes, finalBlock: true, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal("AaAaAaAaAaAaAaAaAaAaAaAa", tokens[1].Name);
        Assert.Equal("BBAaAaAaAaAaAaAaAaAaAaAa", tokens[3].Name);
        Assert.True(ReferenceEquals(tokens[1].Name, tokens[^3].Name));
    }

    [Fact]
    public void Quotas_at_max_limits_and_TextScratch_above_4096_chars_and_tie_precedence()
    {
        var maxLimits = new Utf8XmlReader.Limits(
            MaxDepth: int.MaxValue,
            MaxAttributes: int.MaxValue,
            MaxNameCharacters: int.MaxValue,
            MaxTokenScalars: int.MaxValue,
            MaxOutputCharacters: int.MaxValue,
            MaxTokens: int.MaxValue,
            MaxDocumentBytes: long.MaxValue);

        string bigName = "n" + new string('a', 9000);
        string bigText = new string('t', 9000);
        byte[] bytes = Encoding.UTF8.GetBytes($"<{bigName}>{bigText}&amp;\r\n{bigText}</{bigName}>");

        var rMax = new Utf8XmlReader(maxLimits);
        var tokens = rMax.Feed(bytes, finalBlock: true, out int consumed);
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(3, tokens.Length);
        Assert.Equal(bigName, tokens[0].Name);
        Assert.Equal(bigText + "&\n" + bigText, tokens[1].Value);

        // ScanName quota tie precedence: DocumentByte > TokenScalar > Name > Value.
        byte[] nameBytes = Encoding.UTF8.GetBytes("<abcdefgh/>");
        int c1 = 0;
        var exDoc = Assert.Throws<Utf8XmlReader.PolicyException>(() =>
            new Utf8XmlReader(new Utf8XmlReader.Limits(MaxNameCharacters: 3, MaxTokenScalars: 4, MaxOutputCharacters: 3, MaxDocumentBytes: 4))
                .Feed(nameBytes, true, out c1));
        Assert.Equal("Document byte limit.", exDoc.Message);
        Assert.Equal(5, c1);

        int c2 = 0;
        var exTok = Assert.Throws<Utf8XmlReader.PolicyException>(() =>
            new Utf8XmlReader(new Utf8XmlReader.Limits(MaxNameCharacters: 3, MaxTokenScalars: 4, MaxOutputCharacters: 3, MaxDocumentBytes: 100))
                .Feed(nameBytes, true, out c2));
        Assert.Equal("Token scalar limit.", exTok.Message);
        Assert.Equal(5, c2);

        int c3 = 0;
        var exName = Assert.Throws<Utf8XmlReader.PolicyException>(() =>
            new Utf8XmlReader(new Utf8XmlReader.Limits(MaxNameCharacters: 3, MaxTokenScalars: 100, MaxOutputCharacters: 3, MaxDocumentBytes: 100))
                .Feed(nameBytes, true, out c3));
        Assert.Equal("Name limit.", exName.Message);
        Assert.Equal(5, c3);

        int c4 = 0;
        var exVal = Assert.Throws<Utf8XmlReader.PolicyException>(() =>
            new Utf8XmlReader(new Utf8XmlReader.Limits(MaxNameCharacters: 100, MaxTokenScalars: 100, MaxOutputCharacters: 3, MaxDocumentBytes: 100))
                .Feed(nameBytes, true, out c4));
        Assert.Equal("Value limit.", exVal.Message);
        Assert.Equal(5, c4);
    }

    [Fact]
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
                var rStart = new Utf8XmlReader(ed, limits: null);
                if (expectStart) Assert.Equal(ch, rStart.Feed(xmlStart, true, out _)[0].Name);
                else Assert.Throws<FormatException>(() => rStart.Feed(xmlStart, true, out _));

                var wStart = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), ed, 8, 64, 8, 4096);
                if (expectStart) { wStart.StartElement(ch); wStart.EndElement(); wStart.Complete(); }
                else Assert.Throws<ArgumentException>(() => wStart.StartElement(ch));

                byte[] xmlChar = Encoding.UTF8.GetBytes($"<a{ch}b/>");
                var rChar = new Utf8XmlReader(ed, limits: null);
                if (expectChar) Assert.Equal("a" + ch + "b", rChar.Feed(xmlChar, true, out _)[0].Name);
                else Assert.Throws<FormatException>(() => rChar.Feed(xmlChar, true, out _));

                var wChar = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), ed, 8, 64, 8, 4096);
                if (expectChar) { wChar.StartElement("a" + ch + "b"); wChar.EndElement(); wChar.Complete(); }
                else Assert.Throws<ArgumentException>(() => wChar.StartElement("a" + ch + "b"));
            }
        }

        for (int ctrl = 0; ctrl <= 0x1F; ctrl++)
        {
            bool allowed = ctrl is 9 or 10 or 13;
            string s = "a" + (char)ctrl + "b";
            byte[] textXml = Encoding.UTF8.GetBytes("<r>" + s + "</r>");
            var r = new Utf8XmlReader();
            if (allowed) Assert.Equal(3, r.Feed(textXml, true, out _).Length);
            else Assert.Throws<FormatException>(() => r.Feed(textXml, true, out _));

            var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), 8, 64, 8, 4096);
            w.StartElement("r");
            if (allowed) { w.Text(s); w.EndElement(); w.Complete(); }
            else Assert.Throws<ArgumentException>(() => w.Text(s));
        }
    }

    [Fact]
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
            Assert.Equal(expected, Encoding.UTF8.GetString(sink.WrittenSpan));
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

            Assert.Equal(sNoNs.WrittenSpan.ToArray(), sNs.WrittenSpan.ToArray());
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
            Assert.ThrowsAny<XmlProcessingException>(() => w.ElementContentFragment(">"));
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
        var lexReader = new Utf8XmlReader(lexicalMode: true);
        var lexTokens = lexReader.Feed(lexSink.WrittenSpan, finalBlock: true, out _);
        Assert.Equal("c1\nc2\nc3", lexTokens[0].Value);
        Assert.Equal("d1\nd2\nd3", lexTokens[2].Value);
        Assert.Equal("data\nmore\nline", lexTokens[3].Value);

        // #428 TextUtf8 / AttributeUtf8 multi-byte UTF-8 straddling 1024-byte stackalloc chunk
        byte[] utf8 = Encoding.UTF8.GetBytes(new string('a', 1023) + "\U0001F600" + "&" + new string('\u00e9', 600));
        var utf8Sink = new ArrayBufferWriter<byte>();
        var utf8Writer = new Utf8XmlWriter(utf8Sink, 8, 64, 8, 100000);
        utf8Writer.StartElement("r");
        utf8Writer.AttributeUtf8("k", utf8);
        utf8Writer.TextUtf8(utf8);
        utf8Writer.EndElement();
        utf8Writer.Complete();
        var utf8Tokens = new Utf8XmlReader().Feed(utf8Sink.WrittenSpan, finalBlock: true, out _);
        string expectedUtf8 = Encoding.UTF8.GetString(utf8);
        Assert.Equal(expectedUtf8, utf8Tokens[1].Value);
        Assert.Equal(expectedUtf8, utf8Tokens[2].Value);
    }

    [Fact]
    public void ScanReference_resets_pending_CR_skipLf_state()
    {
        // W3C XML 1.0 §2.11: CR not followed by LF normalizes to LF, and must NOT eat a later LF after a reference.
        byte[] contentXml = Encoding.UTF8.GetBytes("<r>\r&amp;\n</r>");
        var rContent = new Utf8XmlReader();
        var contentTokens = rContent.Feed(contentXml, finalBlock: true, out _);
        Assert.Equal("\n&\n", contentTokens.Single(t => t.Kind == Utf8XmlReader.TokenKind.Text).Value);

        byte[] attrXml = Encoding.UTF8.GetBytes("<r a=\"\r&amp;\n\"/>");
        var rAttr = new Utf8XmlReader();
        var attrTokens = rAttr.Feed(attrXml, finalBlock: true, out _);
        Assert.Equal(" & ", attrTokens.Single(t => t.Kind == Utf8XmlReader.TokenKind.Attribute).Value);

        byte[] badRefXml = Encoding.UTF8.GetBytes("<r>\r&\n;</r>");
        var rBad = new Utf8XmlReader();
        int consumed = 0;
        var ex = Assert.Throws<FormatException>(() => rBad.Feed(badRefXml, finalBlock: true, out consumed));
        Assert.Equal("Invalid reference.", ex.Message);
        Assert.Equal(6, consumed);
        Assert.Equal(6, rBad.BytesProcessed);
    }

    private static ReadOnlySequence<byte> BuildSequencePattern(byte[] bytes, int[] pattern)
    {
        var first = new Segment(ReadOnlyMemory<byte>.Empty);
        var last = first;
        int offset = 0;
        int p = 0;
        while (offset < bytes.Length)
        {
            int sz = Math.Min(pattern[p++ % pattern.Length], bytes.Length - offset);
            last = last.Append(bytes.AsMemory(offset, sz));
            offset += sz;
        }
        last = last.Append(ReadOnlyMemory<byte>.Empty);
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private static ReadOnlySequence<byte> BuildSequence(byte[] bytes, int segmentSize)
    {
        var first = new Segment(bytes.AsMemory(0, Math.Min(segmentSize, bytes.Length)));
        var last = first;
        for (int i = first.Memory.Length; i < bytes.Length; i += segmentSize)
            last = last.Append(bytes.AsMemory(i, Math.Min(segmentSize, bytes.Length - i)));
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
