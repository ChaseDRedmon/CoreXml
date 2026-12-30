using System.Buffers;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlReaderTokenStartAndUnescapeTests
{
    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private static ReadOnlySequence<byte> SplitIntoSequence(byte[] data, int chunkSize)
    {
        if (data.Length == 0) return ReadOnlySequence<byte>.Empty;
        int firstLen = Math.Min(chunkSize, data.Length);
        var first = new ByteSegment(data.AsMemory(0, firstLen));
        ByteSegment last = first;
        for (int offset = firstLen; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            last = last.Append(data.AsMemory(offset, len));
        }
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed record TokenSpanRecord(XmlTokenType Type, long Start, long End, bool IsEmpty, string Name, string Value);

    private static List<TokenSpanRecord> ReadAll(byte[] data, int? chunkSize = null, Utf8XmlReaderOptions options = default)
    {
        var list = new List<TokenSpanRecord>();
        Utf8XmlReader reader = chunkSize is null
            ? new Utf8XmlReader(data, isFinalBlock: true, new Utf8XmlReaderState(options))
            : new Utf8XmlReader(SplitIntoSequence(data, chunkSize.Value), isFinalBlock: true, new Utf8XmlReaderState(options));

        reader.TokenStartIndex.ShouldBe(0L);
        while (reader.Read())
        {
            reader.TokenStartIndex.ShouldBeInRange(0L,reader.BytesConsumed);
            list.Add(new TokenSpanRecord(
                reader.TokenType,
                reader.TokenStartIndex,
                reader.BytesConsumed,
                reader.IsEmptyElement,
                reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction
                    ? reader.GetName()
                    : string.Empty,
                reader.TokenType is XmlTokenType.Attribute or XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Comment or XmlTokenType.Whitespace or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration
                    ? reader.GetString()
                    : string.Empty));
        }

        reader.TokenType.ShouldBe(XmlTokenType.None);
        reader.TokenStartIndex.ShouldBe(0L);
        return list;
    }

    [Test]
    public void TokenStartIndex_AllTokenTypes_MatchesExactByteSlices_SingleAndMultiSegment()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<!--lead-->\n" +
            "<?pi data?>\n" +
            "<p:Root xmlns:p=\"urn:test\" a=\"1\"  b='2'>\n" +
            "  hello &amp; world<![CDATA[raw<data>]]><Empty/><EmptyAttr x=\"y\"/>\n" +
            "</p:Root>";

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        List<TokenSpanRecord> single = ReadAll(utf8);

        // Multi-segment sequences split at 1, 2, 3, 7, and 19 byte boundaries must yield identical offsets & tokens.
        foreach (int chunkSize in new[] { 1, 2, 3, 7, 19 })
        {
            List<TokenSpanRecord> multi = ReadAll(utf8, chunkSize);
            multi.ShouldBe(single);
        }

        // Verify exact byte slices for every token kind directly against the raw UTF-8 buffer.
        Slice(utf8, single[0]).ShouldBe("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        single[0].Type.ShouldBe(XmlTokenType.XmlDeclaration);

        TokenSpanRecord comment = single.Single(t => t.Type == XmlTokenType.Comment);
        Slice(utf8, comment).ShouldBe("<!--lead-->");

        TokenSpanRecord pi = single.Single(t => t.Type == XmlTokenType.ProcessingInstruction);
        Slice(utf8, pi).ShouldBe("<?pi data?>");

        TokenSpanRecord rootStart = single.First(t => t.Type == XmlTokenType.StartElement && string.Equals(t.Name, "p:Root", StringComparison.Ordinal));
        utf8[rootStart.Start].ShouldBe((byte)'<');
        Slice(utf8, rootStart).ShouldBe("<p:Root");

        TokenSpanRecord attrA = single.Single(t => t.Type == XmlTokenType.Attribute && string.Equals(t.Name, "a", StringComparison.Ordinal));
        Slice(utf8, attrA).ShouldBe("a=\"1\"");

        TokenSpanRecord attrB = single.Single(t => t.Type == XmlTokenType.Attribute && string.Equals(t.Name, "b", StringComparison.Ordinal));
        Slice(utf8, attrB).ShouldBe("b='2'");

        TokenSpanRecord text = single.First(t => t.Type == XmlTokenType.Text);
        Slice(utf8, text).ShouldBe("\n  hello &amp; world");

        TokenSpanRecord cdata = single.Single(t => t.Type == XmlTokenType.CData);
        Slice(utf8, cdata).ShouldBe("<![CDATA[raw<data>]]>");

        // Empty element without attributes (<Empty/>)
        TokenSpanRecord emptyStart = single.Single(t => t.Type == XmlTokenType.StartElement && string.Equals(t.Name, "Empty", StringComparison.Ordinal));
        TokenSpanRecord emptyEnd = single.Single(t => t.Type == XmlTokenType.EndElement && string.Equals(t.Name, "Empty", StringComparison.Ordinal));
        Slice(utf8, emptyStart).ShouldBe("<Empty/>");
        emptyEnd.IsEmpty.ShouldBeTrue();
        emptyEnd.Start.ShouldBe(emptyStart.End);
        emptyEnd.End.ShouldBe(emptyStart.End);

        // Empty element with attributes (<EmptyAttr x="y"/>)
        TokenSpanRecord emptyAttrStart = single.Single(t => t.Type == XmlTokenType.StartElement && string.Equals(t.Name, "EmptyAttr", StringComparison.Ordinal));
        TokenSpanRecord emptyAttrX = single.Single(t => t.Type == XmlTokenType.Attribute && string.Equals(t.Name, "x", StringComparison.Ordinal));
        TokenSpanRecord emptyAttrEnd = single.Single(t => t.Type == XmlTokenType.EndElement && string.Equals(t.Name, "EmptyAttr", StringComparison.Ordinal));
        Slice(utf8, emptyAttrStart).ShouldBe("<EmptyAttr");
        Slice(utf8, emptyAttrX).ShouldBe("x=\"y\"");
        emptyAttrEnd.IsEmpty.ShouldBeTrue();
        Slice(utf8, emptyAttrEnd).ShouldBe("/>");

        // Closing root tag
        TokenSpanRecord rootEnd = single.Single(t => t.Type == XmlTokenType.EndElement && string.Equals(t.Name, "p:Root", StringComparison.Ordinal));
        Slice(utf8, rootEnd).ShouldBe("</p:Root>");
    }

    [Test]
    public void TokenStartIndex_WithUtf8Bom_AccountsForThreeBytePreamble()
    {
        byte[] body = "<Root><Child/></Root>"u8.ToArray();
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. body];

        List<TokenSpanRecord> single = ReadAll(withBom);
        List<TokenSpanRecord> multi = ReadAll(withBom, chunkSize: 2);
        multi.ShouldBe(single);

        single[0].Start.ShouldBe(3L);
        Slice(withBom, single[0]).ShouldBe("<Root>");
        single[1].Start.ShouldBe(9L);
        Slice(withBom, single[1]).ShouldBe("<Child/>");
    }

    [Test]
    public void TokenStartIndex_ResumedAcrossChunkBoundaries_MatchesCurrentBufferSlice()
    {
        byte[] full = "<Root a=\"1\"><Empty/>text</Root>"u8.ToArray();
        var state = new Utf8XmlReaderState();
        int globalOffset = 0;
        var observed = new List<(XmlTokenType Type, long GlobalStart, long GlobalEnd, string Slice)>();

        while (globalOffset < full.Length)
        {
            int windowLen = Math.Min(6, full.Length - globalOffset);
            bool isFinal = globalOffset + windowLen == full.Length;
            ReadOnlySpan<byte> window = full.AsSpan(globalOffset, windowLen);

            var reader = new Utf8XmlReader(window, isFinal, state);
            while (reader.Read())
            {
                long localStart = reader.TokenStartIndex;
                long localEnd = reader.BytesConsumed;
                localStart.ShouldBeInRange(0L,localEnd);
                observed.Add((
                    reader.TokenType,
                    globalOffset + localStart,
                    globalOffset + localEnd,
                    Encoding.UTF8.GetString(window.Slice((int)localStart, (int)(localEnd - localStart)))));
            }

            state = reader.CurrentState;
            int consumed = (int)reader.BytesConsumed;
            if (consumed == 0 && !isFinal)
            {
                // Expand window until token fits (standard PipeReader/Stream refill pattern).
                windowLen = full.Length - globalOffset;
                isFinal = true;
                window = full.AsSpan(globalOffset, windowLen);
                reader = new Utf8XmlReader(window, isFinal, state);
                while (reader.Read())
                {
                    long localStart = reader.TokenStartIndex;
                    long localEnd = reader.BytesConsumed;
                    localStart.ShouldBeInRange(0L,localEnd);
                    observed.Add((
                        reader.TokenType,
                        globalOffset + localStart,
                        globalOffset + localEnd,
                        Encoding.UTF8.GetString(window.Slice((int)localStart, (int)(localEnd - localStart)))));
                }
                consumed = (int)reader.BytesConsumed;
                state = reader.CurrentState;
            }
            globalOffset += consumed;
        }

        observed.Any(t => t.Type == XmlTokenType.StartElement && string.Equals(t.Slice, "<Root", StringComparison.Ordinal)).ShouldBeTrue();
        observed.Any(t => t.Type == XmlTokenType.Attribute && string.Equals(t.Slice, "a=\"1\"", StringComparison.Ordinal)).ShouldBeTrue();
        observed.Any(t => t.Type == XmlTokenType.StartElement && string.Equals(t.Slice, "<Empty/>", StringComparison.Ordinal)).ShouldBeTrue();
        observed.Any(t => t.Type == XmlTokenType.EndElement && string.Equals(t.Slice, "</Root>", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void TryUnescapeUtf8_EntitiesCharRefsAstralAndNormalization_MatchesGetString()
    {
        const string xml =
            "<Root a=\"A&amp;B\tC\r\nD&#x1F600;&#65;&lt;&gt;&quot;&apos;\">Line1\r\nLine2\r&lt;tag&gt; &amp; &#x1F600; &#x4E2D;</Root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        foreach (int? chunkSize in new int?[] { null, 3, 11 })
        {
            Utf8XmlReader reader = chunkSize is null
                ? new Utf8XmlReader(utf8)
                : new Utf8XmlReader(SplitIntoSequence(utf8, chunkSize.Value));

            while (reader.Read())
            {
                if (reader.TokenType is not (XmlTokenType.Attribute or XmlTokenType.Text))
                    continue;

                string expected = reader.GetString();
                byte[] expectedUtf8 = Encoding.UTF8.GetBytes(expected);

                // 1. Reader.TryCopyValueTo exact-fit and generous buffers
                byte[] dest = new byte[expectedUtf8.Length + 16];
                reader.TryCopyValueTo(dest, out int written).ShouldBeTrue();
                dest.AsSpan(0, written).ToArray().ShouldBe(expectedUtf8);

                byte[] exactDest = new byte[expectedUtf8.Length];
                reader.TryCopyValueTo(exactDest, out int exactWritten).ShouldBeTrue();
                exactDest.AsSpan(0, exactWritten).ToArray().ShouldBe(expectedUtf8);

                // 2. Destination too small must return false without corrupting caller buffer
                if (expectedUtf8.Length > 0)
                {
                    byte[] tooSmall = new byte[expectedUtf8.Length - 1];
                    tooSmall.AsSpan().Fill(0x5A);
                    reader.TryCopyValueTo(tooSmall, out int smallWritten).ShouldBeFalse();
                    smallWritten.ShouldBe(0);
                    tooSmall.ShouldAllMatch(b => b.ShouldBe((byte)0x5A));
                }

                // 3. Static TryUnescapeUtf8 matches GetString() on single-segment ValueSpan
                if (!reader.HasValueSequence)
                {
                    byte[] staticBuf = new byte[reader.ValueSpan.Length];
                    Utf8XmlReader.TryUnescapeUtf8(reader.ValueSpan, reader.TokenType, staticBuf, out int staticWritten).ShouldBeTrue();
                    staticBuf.AsSpan(0, staticWritten).ToArray().ShouldBe(expectedUtf8);
                }
            }
        }
    }

    [Test]
    [NonParallelizable]
    public void TryUnescapeUtf8_LargeEscapedPayload_DirectZeroAllocAndTightBufferPaths()
    {
        // > 512 bytes exercises the large-payload path both with generous destination (direct zero-alloc)
        // and tighter-than-raw-but-fits-unescaped destination (pooled fallback).
        string repeated = string.Concat(Enumerable.Repeat("hello &amp; &lt;world&gt; &#x1F600;\r\n", 40));
        byte[] raw = Encoding.UTF8.GetBytes(repeated);
        string expectedStr = repeated
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal)
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&#x1F600;", "\U0001F600", StringComparison.Ordinal);
        byte[] expected = Encoding.UTF8.GetBytes(expectedStr);

        // Generous destination: zero-allocation direct unescape
        byte[] largeDest = new byte[raw.Length];
        long minAllocated = long.MaxValue;
        bool ok = false;
        int written = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            for (int i = 0; i < 40; i++)
                _ = Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, largeDest, out _);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            ok = Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, largeDest, out written);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0L)
                break;
        }
        ok.ShouldBeTrue();
        largeDest.AsSpan(0, written).ToArray().ShouldBe(expected);
        minAllocated.ShouldBe(0L);

        // Tighter-than-raw destination that still fits unescaped bytes
        byte[] exactDest = new byte[expected.Length];
        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, exactDest, out int exactWritten).ShouldBeTrue();
        exactDest.AsSpan(0, exactWritten).ToArray().ShouldBe(expected);

        // Too small destination fails cleanly
        byte[] shortDest = new byte[expected.Length - 1];
        Utf8XmlReader.TryUnescapeUtf8(raw, XmlTokenType.Text, shortDest, out int shortWritten).ShouldBeFalse();
        shortWritten.ShouldBe(0);
    }

    [Test]
    public void TryUnescapeUtf8_InvalidTokenType_ThrowsArgumentOutOfRange()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8("abc"u8, XmlTokenType.None, new byte[8], out _));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8("abc"u8, XmlTokenType.StartElement, new byte[8], out _));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
            Utf8XmlReader.TryUnescapeUtf8("abc"u8, XmlTokenType.EndElement, new byte[8], out _));
    }
    [TestCase("&")]
    [TestCase("a&b")]
    [TestCase("&;")]
    [TestCase("a&bogus;b")]
    [TestCase("&#0;")]
    [TestCase("&#xD800;")]
    [TestCase("&#x110000;")]
    [TestCase("&#xFFFE;")]
    public void TryUnescapeUtf8_MalformedOrIllegalReferences_ThrowsFormatException(string rawInput)
    {
        byte[] raw = Encoding.UTF8.GetBytes(rawInput);

        foreach (XmlTokenType tokenType in new[] { XmlTokenType.Text, XmlTokenType.Attribute })
        {
            // Generous buffer (direct path)
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
                Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, new byte[raw.Length + 8], out _));

            // Tight/empty buffer (scratch path must still fail closed with FormatException, not return false)
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
                Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, Span<byte>.Empty, out _));
        }
    }
    [TestCase(XmlTokenType.CData)]
    [TestCase(XmlTokenType.Comment)]
    [TestCase(XmlTokenType.ProcessingInstruction)]
    [TestCase(XmlTokenType.XmlDeclaration)]
    [TestCase(XmlTokenType.Whitespace)]
    public void TryUnescapeUtf8_NonEntityExpandingTokens_PreservesEntitiesAndNormalizesLineEndings(XmlTokenType tokenType)
    {
        byte[] raw = Encoding.UTF8.GetBytes("a&amp;&bogus;\t\r\nline2\r\n\tline3\rend");
        byte[] expected = Encoding.UTF8.GetBytes("a&amp;&bogus;\t\nline2\n\tline3\nend");

        byte[] dest = new byte[raw.Length];
        Utf8XmlReader.TryUnescapeUtf8(raw, tokenType, dest, out int written).ShouldBeTrue();
        dest.AsSpan(0, written).ToArray().ShouldBe(expected);
    }

    [Test]
    public void TryUnescapeUtf8_EmptyAndOverlappingSpans_ProducesExactOutput()
    {
        // Empty input with empty destination succeeds cleanly
        Utf8XmlReader.TryUnescapeUtf8(ReadOnlySpan<byte>.Empty, XmlTokenType.Text, Span<byte>.Empty, out int emptyWritten).ShouldBeTrue();
        emptyWritten.ShouldBe(0);

        byte[] input = Encoding.UTF8.GetBytes("alpha&amp;beta\r\ngamma&#65;delta");
        byte[] expected = Encoding.UTF8.GetBytes("alpha&beta\ngammaAdelta");

        // Exact in-place (overlapOffset == 0)
        byte[] inPlace = (byte[])input.Clone();
        Utf8XmlReader.TryUnescapeUtf8(inPlace, XmlTokenType.Text, inPlace, out int inPlaceWritten).ShouldBeTrue();
        inPlace.AsSpan(0, inPlaceWritten).ToArray().ShouldBe(expected);

        // Backward-overlapping (destination starts before rawUtf8: overlapOffset < 0)
        byte[] backBuf = new byte[input.Length + 4];
        input.CopyTo(backBuf, 4);
        Utf8XmlReader.TryUnescapeUtf8(backBuf.AsSpan(4, input.Length), XmlTokenType.Text, backBuf.AsSpan(0, input.Length + 4), out int backWritten).ShouldBeTrue();
        backBuf.AsSpan(0, backWritten).ToArray().ShouldBe(expected);

        // Forward-overlapping small (destination starts inside rawUtf8: overlapOffset > 0)
        byte[] fwdBuf = new byte[input.Length + 8];
        input.CopyTo(fwdBuf, 0);
        Utf8XmlReader.TryUnescapeUtf8(fwdBuf.AsSpan(0, input.Length), XmlTokenType.Text, fwdBuf.AsSpan(3, input.Length), out int fwdWritten).ShouldBeTrue();
        fwdBuf.AsSpan(3, fwdWritten).ToArray().ShouldBe(expected);

        // Forward-overlapping large (> 512 bytes, exercises pooled path)
        byte[] largeInput = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("x&amp;y\r\n", 80)));
        byte[] largeExpected = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("x&y\n", 80)));
        byte[] largeFwd = new byte[largeInput.Length + 16];
        largeInput.CopyTo(largeFwd, 0);
        Utf8XmlReader.TryUnescapeUtf8(largeFwd.AsSpan(0, largeInput.Length), XmlTokenType.Text, largeFwd.AsSpan(5, largeInput.Length), out int largeFwdWritten).ShouldBeTrue();
        largeFwd.AsSpan(5, largeFwdWritten).ToArray().ShouldBe(largeExpected);
    }

    [Test]
    public void TokenStartIndex_TrySkipSkipOptionsEmptyPiWhitespaceAndPendingEmptyResume()
    {
        // 1. TrySkip success + next sibling offset, plus incomplete rollback
        byte[] skipDoc = Encoding.UTF8.GetBytes("<R><A><B x=\"1\">hi</B></A><C/></R>");
        var r = new Utf8XmlReader(skipDoc);
        r.Read().ShouldBeTrue(); // <R>
        r.Read().ShouldBeTrue(); // <A>
        Encoding.UTF8.GetString(skipDoc.AsSpan((int)r.TokenStartIndex, (int)(r.BytesConsumed - r.TokenStartIndex))).ShouldBe("<A>");
        r.TrySkip().ShouldBeTrue();
        r.TokenType.ShouldBe(XmlTokenType.EndElement);
        Encoding.UTF8.GetString(skipDoc.AsSpan((int)r.TokenStartIndex, (int)(r.BytesConsumed - r.TokenStartIndex))).ShouldBe("</A>");
        r.Read().ShouldBeTrue(); // <C/>
        Encoding.UTF8.GetString(skipDoc.AsSpan((int)r.TokenStartIndex, (int)(r.BytesConsumed - r.TokenStartIndex))).ShouldBe("<C/>");

        // Incomplete TrySkip rolls back cleanly without corrupting TokenStartIndex
        var partial = new Utf8XmlReader(skipDoc.AsSpan(0, 12), isFinalBlock: false);
        partial.Read().ShouldBeTrue(); // <R>
        partial.Read().ShouldBeTrue(); // <A>
        long startBeforeSkip = partial.TokenStartIndex;
        partial.TrySkip().ShouldBeFalse();
        partial.TokenType.ShouldBe(XmlTokenType.StartElement);
        partial.TokenStartIndex.ShouldBe(startBeforeSkip);

        // 2. SkipComments / SkipProcessingInstructions / SkipWhitespace + empty PI + prolog/epilog whitespace
        byte[] wsDoc = Encoding.UTF8.GetBytes("  <?pi?><!--c--><R/>  ");
        var rawReader = new Utf8XmlReader(wsDoc);
        var rawSlices = new List<(XmlTokenType Type, string Slice)>();
        while (rawReader.Read())
        {
            rawSlices.Add((rawReader.TokenType, Encoding.UTF8.GetString(wsDoc.AsSpan((int)rawReader.TokenStartIndex, (int)(rawReader.BytesConsumed - rawReader.TokenStartIndex)))));
        }
        rawSlices.Any(t => t.Type == XmlTokenType.Whitespace && string.Equals(t.Slice, "  ", StringComparison.Ordinal)).ShouldBeTrue();
        rawSlices.Any(t => t.Type == XmlTokenType.ProcessingInstruction && string.Equals(t.Slice, "<?pi?>", StringComparison.Ordinal)).ShouldBeTrue();
        rawSlices.Any(t => t.Type == XmlTokenType.Comment && string.Equals(t.Slice, "<!--c-->", StringComparison.Ordinal)).ShouldBeTrue();

        var filteredReader = new Utf8XmlReader(wsDoc, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions
        {
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true,
        }));
        filteredReader.Read().ShouldBeTrue();
        filteredReader.TokenType.ShouldBe(XmlTokenType.StartElement);
        Encoding.UTF8.GetString(wsDoc.AsSpan((int)filteredReader.TokenStartIndex, (int)(filteredReader.BytesConsumed - filteredReader.TokenStartIndex))).ShouldBe("<R/>");

        // 3. Resuming across <Empty/> boundary when _phase == PendingEmptyEndElement
        byte[] splitDoc = Encoding.UTF8.GetBytes("<R><Empty/></R>");
        int splitAt = "<R><Empty/>".Length;
        var part1 = new Utf8XmlReader(splitDoc.AsSpan(0, splitAt), isFinalBlock: false);
        part1.Read().ShouldBeTrue(); // <R>
        part1.Read().ShouldBeTrue(); // <Empty/> StartElement
        Encoding.UTF8.GetString(splitDoc.AsSpan((int)part1.TokenStartIndex, (int)(part1.BytesConsumed - part1.TokenStartIndex))).ShouldBe("<Empty/>");
        Utf8XmlReaderState pendingState = part1.CurrentState;

        var part2 = new Utf8XmlReader(splitDoc.AsSpan(splitAt), isFinalBlock: true, pendingState);
        part2.Read().ShouldBeTrue(); // Synthetic EndElement for Empty
        part2.TokenType.ShouldBe(XmlTokenType.EndElement);
        part2.IsEmptyElement.ShouldBeTrue();
        part2.TokenStartIndex.ShouldBe(0L);
        part2.BytesConsumed.ShouldBe(0L);
        part2.Read().ShouldBeTrue(); // </R>
        Encoding.UTF8.GetString(splitDoc.AsSpan(splitAt + (int)part2.TokenStartIndex, (int)(part2.BytesConsumed - part2.TokenStartIndex))).ShouldBe("</R>");
    }

    private static string Slice(byte[] utf8, TokenSpanRecord rec) =>
        Encoding.UTF8.GetString(utf8.AsSpan((int)rec.Start, (int)(rec.End - rec.Start)));
}
