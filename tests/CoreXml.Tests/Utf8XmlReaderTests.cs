using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using Xunit;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class Utf8XmlReaderTests
{
    private static readonly UTF8Encoding s_utf8 = new(false, true);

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

    private static ReadOnlySequence<byte> SplitIntoSequence(byte[] data, int chunkSize)
    {
        if (data.Length <= chunkSize) return new ReadOnlySequence<byte>(data);
        var first = new Segment(data.AsMemory(0, chunkSize));
        var last = first;
        for (int i = chunkSize; i < data.Length; i += chunkSize)
        {
            last = last.Append(data.AsMemory(i, Math.Min(chunkSize, data.Length - i)));
        }
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private readonly record struct CapturedToken(XmlTokenType Kind, string Name, string Value, int Depth, bool Empty);

    private static List<CapturedToken> ReadAllContiguous(byte[] bytes, Utf8XmlReaderOptions options = default)
    {
        var list = new List<CapturedToken>();
        var reader = new Utf8XmlReader(bytes, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read())
            Capture(ref reader, list);
        Assert.Equal(bytes.Length, reader.BytesConsumed);
        return list;
    }

    private static List<CapturedToken> ReadAllSequence(ReadOnlySequence<byte> sequence, Utf8XmlReaderOptions options = default)
    {
        var list = new List<CapturedToken>();
        var reader = new Utf8XmlReader(sequence, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read())
            Capture(ref reader, list);
        Assert.Equal(sequence.Length, reader.BytesConsumed);
        return list;
    }

    private static List<CapturedToken> ReadAllStreamingChunks(byte[] bytes, int chunkSize, Utf8XmlReaderOptions options = default)
    {
        var list = new List<CapturedToken>();
        var state = new Utf8XmlReaderState(options);
        int offset = 0;
        int available = 0;
        while (true)
        {
            available = Math.Min(bytes.Length, available + chunkSize);
            bool isFinal = available == bytes.Length;
            ReadOnlySpan<byte> window = bytes.AsSpan(offset, available - offset);
            var reader = new Utf8XmlReader(window, isFinalBlock: isFinal, state);
            while (reader.Read())
                Capture(ref reader, list);
            offset += (int)reader.BytesConsumed;
            state = reader.CurrentState;
            if (isFinal) break;
        }
        Assert.Equal(bytes.Length, offset);
        return list;
    }

    private static async Task<List<CapturedToken>> ReadAllViaPipeReaderAsync(byte[] bytes, int chunkSize, Utf8XmlReaderOptions options = default)
    {
        var pipe = new Pipe();
        Task writerTask = Task.Run(async () =>
        {
            for (int i = 0; i < bytes.Length; i += chunkSize)
            {
                int len = Math.Min(chunkSize, bytes.Length - i);
                await pipe.Writer.WriteAsync(bytes.AsMemory(i, len));
            }
            await pipe.Writer.CompleteAsync();
        });

        var list = new List<CapturedToken>();
        var state = new Utf8XmlReaderState(options);
        while (true)
        {
            ReadResult result = await pipe.Reader.ReadAsync();
            ReadOnlySequence<byte> buffer = result.Buffer;
            SequencePosition consumed = ParseBuffer(buffer, result.IsCompleted, ref state, list);
            pipe.Reader.AdvanceTo(consumed, buffer.End);
            if (result.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writerTask;
        return list;

        static SequencePosition ParseBuffer(ReadOnlySequence<byte> buffer, bool isFinal, ref Utf8XmlReaderState state, List<CapturedToken> list)
        {
            var reader = new Utf8XmlReader(buffer, isFinalBlock: isFinal, state);
            while (reader.Read())
                Capture(ref reader, list);
            state = reader.CurrentState;
            return reader.Position;
        }
    }

    private static void Capture(ref Utf8XmlReader reader, List<CapturedToken> list)
    {
        string value = reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement ? "" : reader.GetString();
        string name = reader.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction or XmlTokenType.XmlDeclaration
            ? reader.GetName()
            : "";
        if (reader.TokenType == XmlTokenType.Text && list.Count > 0 && list[^1].Kind == XmlTokenType.Text && list[^1].Depth == reader.CurrentDepth)
        {
            var prev = list[^1];
            list[^1] = prev with { Value = prev.Value + value };
            return;
        }
        list.Add(new CapturedToken(reader.TokenType, name, value, reader.CurrentDepth, reader.IsEmptyElement));
    }

    [Fact]
    public void Scans_contiguous_and_multi_segment_with_zero_allocations_per_token()
    {
        const string xml =
            "<p:root xmlns:p=\"urn:token\">" +
            "<p:item p:a=\"Ω😀 &amp;&lt;&quot;&#xD;&#xA;&#x9;\">ASCII Ω😀 &amp;&lt;&#xD;\n</p:item>" +
            "<p:empty/>" +
            "<p:nums><i>-42</i><l>9876543210123</l><b>true</b><d>3.5</d><m>123.45</m><g>01234567-89ab-cdef-0123-456789abcdef</g><dt>2026-04-05T12:30:45Z</dt></p:nums>" +
            "</p:root>";
        byte[] bytes = s_utf8.GetBytes(xml);

        // Warm up JIT once (contiguous + multi-segment).
        int warmCount = ScanZeroAlloc(bytes);
        Assert.Equal(32, warmCount);
        ReadOnlySequence<byte> multiSeq = SplitIntoSequence(bytes, chunkSize: 7);
        int warmMultiCount = ScanZeroAllocSequence(multiSeq);
        Assert.Equal(32, warmMultiCount);
        for (int i = 0; i < 40; i++)
        {
            _ = ScanZeroAlloc(bytes);
            _ = ScanZeroAllocSequence(multiSeq);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = 0;
        for (int i = 0; i < 100; i++)
            sum += ScanZeroAlloc(bytes);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(3200, sum);
        Assert.Equal(0L, allocated);

        long beforeMulti = GC.GetAllocatedBytesForCurrentThread();
        int sumMulti = 0;
        for (int i = 0; i < 100; i++)
            sumMulti += ScanZeroAllocSequence(multiSeq);
        long allocatedMulti = GC.GetAllocatedBytesForCurrentThread() - beforeMulti;
        Assert.Equal(3200, sumMulti);
        Assert.Equal(0L, allocatedMulti);

        static int ScanZeroAlloc(ReadOnlySpan<byte> data)
        {
            var reader = new Utf8XmlReader(data);
            return DrainReader(ref reader);
        }

        static int ScanZeroAllocSequence(ReadOnlySequence<byte> data)
        {
            var reader = new Utf8XmlReader(data);
            return DrainReader(ref reader);
        }

        static int DrainReader(ref Utf8XmlReader reader)
        {
            int count = 0;
            while (reader.Read())
            {
                count++;
                if (reader.TokenType == XmlTokenType.StartElement)
                {
                    _ = reader.LocalNameEquals("item"u8);
                    _ = reader.PrefixEquals("p"u8);
                }
                else if (reader.TokenType == XmlTokenType.Attribute && reader.LocalNameEquals("a"u8))
                {
                    if (!reader.ValueTextEquals("Ω😀 &<\"\r\n\t"u8)) return -1;
                }
                else if (reader.TokenType == XmlTokenType.Text && reader.CurrentDepth == 3)
                {
                    _ = reader.TryGetInt32(out _);
                    _ = reader.TryGetInt64(out _);
                    _ = reader.TryGetBoolean(out _);
                    _ = reader.TryGetDouble(out _);
                    _ = reader.TryGetDecimal(out _);
                    _ = reader.TryGetGuid(out _);
                    _ = reader.TryGetDateTime(out _);
                    _ = reader.TryGetDateTimeOffset(out _);
                    _ = reader.TryGetTimeSpan(out _);
                }
            }
            return count;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(13)]
    [InlineData(31)]
    [InlineData(64)]
    [InlineData(4096)]
    public async Task Arbitrary_chunk_splits_produce_identical_tokens_across_span_sequence_and_pipereader(int chunkSize)
    {
        const string xml =
            "\uFEFF<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" +
            "<!-- lead &amp; comment \r\n line2 -->" +
            "<?pi data &lt; raw \r\n?>" +
            "<p:root xmlns:p=\"urn:token\">\r\n" +
            "  <p:item p:a=\"Ω😀 &amp;&lt;&quot;&#xD;&#xA;&#x9;\t\r\n\">ASCII Ω😀 &amp;&lt;&#xD;\r\n<![CDATA[raw &amp; \r\n text]]></p:item>\n" +
            "  <p:empty attr='single &apos; quote'/>" +
            "  <p:chars>&#65;&#x1F600;</p:chars>" +
            "</p:root>\r\n<!-- tail -->";
        byte[] bytes = s_utf8.GetBytes(xml);

        var expected = ReadAllContiguous(bytes);
        var fromSequence = ReadAllSequence(SplitIntoSequence(bytes, chunkSize));
        var fromChunks = ReadAllStreamingChunks(bytes, chunkSize);
        var fromPipe = await ReadAllViaPipeReaderAsync(bytes, chunkSize);

        Assert.Equal(expected, fromSequence);
        Assert.Equal(expected, fromChunks);
        Assert.Equal(expected, fromPipe);

        // Verify exact normalized values on key tokens.
        Assert.Equal(" lead &amp; comment \n line2 ", expected.Single(t => t.Kind == XmlTokenType.Comment && t.Value.Contains("lead", StringComparison.Ordinal)).Value);
        Assert.Equal("data &lt; raw \n", expected.Single(t => t.Kind == XmlTokenType.ProcessingInstruction).Value);
        Assert.Equal("raw &amp; \n text", expected.Single(t => t.Kind == XmlTokenType.CData).Value);
        Assert.Equal("Ω😀 &<\"\r\n\t  ", expected.Single(t => t.Kind == XmlTokenType.Attribute && string.Equals(t.Name, "p:a", StringComparison.Ordinal)).Value);
        Assert.Equal("A😀", expected.Last(t => t.Kind == XmlTokenType.Text).Value);
    }

    [Fact]
    public void Typed_scalar_accessors_and_TrySkip_work_across_single_and_multi_segment()
    {
        const string xml =
            "<root>" +
            "<skip><nested a=\"1\">text</nested><empty/></skip>" +
            "<i>-12345</i><l>9223372036854775807</l><b1>true</b1><b0>0</b0>" +
            "<d1>INF</d1><d2>-INF</d2><d3>NaN</d3><d4>-0.5</d4>" +
            "<m>123456.789</m>" +
            "<g>01234567-89ab-cdef-0123-456789abcdef</g>" +
            "<dt>2026-04-05T12:30:45Z</dt>" +
            "<dto>2026-04-05T12:30:45-05:00</dto>" +
            "<ts>PT1H30M</ts>" +
            "</root>";
        byte[] bytes = s_utf8.GetBytes(xml);

        foreach (bool multi in new[] { false, true })
        {
            var reader = multi
                ? new Utf8XmlReader(SplitIntoSequence(bytes, 4))
                : new Utf8XmlReader(bytes);

            Assert.True(reader.Read());
            Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
            Assert.True(reader.NameEquals("root"u8));

            Assert.True(reader.Read());
            Assert.True(reader.LocalNameEquals("skip"u8));
            Assert.True(reader.TrySkip());
            Assert.Equal(XmlTokenType.EndElement, reader.TokenType);
            Assert.True(reader.NameEquals("skip"u8));

            Assert.Equal(-12345, ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetInt32()));
            Assert.Equal(long.MaxValue, ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetInt64()));
            Assert.True(ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetBoolean()));
            Assert.False(ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetBoolean()));
            Assert.Equal(double.PositiveInfinity, ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble()));
            Assert.Equal(double.NegativeInfinity, ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble()));
            Assert.True(double.IsNaN(ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble())));
            Assert.Equal(-0.5, ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble()));
            Assert.Equal(123456.789m, ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDecimal()));
            Assert.Equal(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef", CultureInfo.InvariantCulture),
                ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetGuid()));
            Assert.Equal(new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc),
                ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDateTime()).ToUniversalTime());
            Assert.Equal(new DateTimeOffset(2026, 4, 5, 12, 30, 45, TimeSpan.FromHours(-5)),
                ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDateTimeOffset()));
            Assert.Equal(new TimeSpan(1, 30, 0),
                ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetTimeSpan()));

            Assert.True(reader.Read());
            Assert.Equal(XmlTokenType.EndElement, reader.TokenType);
            Assert.False(reader.Read());
        }

        static T ReadElementValue<T>(ref Utf8XmlReader r, ReadFunc<T> parse)
        {
            Assert.True(r.Read());
            Assert.Equal(XmlTokenType.StartElement, r.TokenType);
            Assert.True(r.Read());
            Assert.Equal(XmlTokenType.Text, r.TokenType);
            T val = parse(ref r);
            Assert.True(r.Read());
            Assert.Equal(XmlTokenType.EndElement, r.TokenType);
            return val;
        }
    }

    private delegate T ReadFunc<out T>(ref Utf8XmlReader reader);

    [Fact]
    public void Enforces_xml10_editions_quotas_dtd_and_well_formedness()
    {
        // Fifth vs Fourth edition NCName (\u037F)
        byte[] fifthNameDoc = s_utf8.GetBytes("<\u037F/>");
        Assert.Equal(2, ReadAllContiguous(fifthNameDoc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth }).Count);
        Assert.Throws<FormatException>(() => ReadAllContiguous(fifthNameDoc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));

        // Fifth vs Fourth edition XML declaration version 1.1
        byte[] ver11Doc = s_utf8.GetBytes("<?xml version=\"1.1\"?><r/>");
        Assert.Equal(3, ReadAllContiguous(ver11Doc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth }).Count);
        Assert.Throws<FormatException>(() => ReadAllContiguous(ver11Doc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));

        // DTD rejected with typed XmlProcessingException (XmlProcessingFailureKind.DtdProhibited)
        Assert.Equal(XmlProcessingFailureKind.DtdProhibited,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<!DOCTYPE r><r/>"))).FailureKind);
        // Non-UTF-8 encoding declaration rejected with NotSupportedException (distinct from DTD prohibition)
        Assert.Throws<NotSupportedException>(() => ReadAllContiguous(s_utf8.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><r/>")));

        // Quotas (typed XmlProcessingException with machine-readable XmlProcessingFailureKind)
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<a><b/></a>"), new Utf8XmlReaderOptions { MaxDepth = 1 })).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<toolong/>"), new Utf8XmlReaderOptions { MaxNameLength = 3 })).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\" b=\"2\"/>"), new Utf8XmlReaderOptions { MaxAttributes = 1 })).FailureKind);
        // MaxAttributes accepts int.MaxValue without overflow
        Assert.Equal(int.MaxValue, new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue }.MaxAttributes);
        Assert.Equal(XmlProcessingFailureKind.Unspecified, new XmlProcessingException("generic").FailureKind);

        // Well-formedness rejections
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></b>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\" a=\"2\"/>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\"b=\"2\"/>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>]]></r>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<!-- a--b --><r/>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a/><b/>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>unclosed")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>&unknown;</r>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>&#x0;</r>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>\u0001</r>")));
        Assert.Throws<FormatException>(() => ReadAllContiguous(new byte[] { (byte)'<', (byte)'r', (byte)'>', 0xFF, (byte)'<', (byte)'/', (byte)'r', (byte)'>' }));
    }

    [Fact]
    public void Skip_options_filter_comments_pis_and_whitespace()
    {
        byte[] bytes = s_utf8.GetBytes("  <!-- c --> <?p x?> <r/> \n ");
        var tokens = ReadAllContiguous(bytes, new Utf8XmlReaderOptions
        {
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true
        });
        Assert.Equal(2, tokens.Count);
        Assert.Equal(XmlTokenType.StartElement, tokens[0].Kind);
        Assert.Equal(XmlTokenType.EndElement, tokens[1].Kind);
    }

    [Fact]
    public void TrySkip_rolls_back_cleanly_when_streaming_chunk_is_incomplete()
    {
        byte[] full = s_utf8.GetBytes("<root><skip><a>1</a><b>2</b></skip><keep>ok</keep></root>");

        // Feed only up to the middle of <skip>.
        int split = full.AsSpan().IndexOf("<b>"u8);
        var state = new Utf8XmlReaderState();
        var reader = new Utf8XmlReader(full.AsSpan(0, split), isFinalBlock: false, state);

        Assert.True(reader.Read());
        Assert.True(reader.LocalNameEquals("root"u8));
        Assert.True(reader.Read());
        Assert.True(reader.LocalNameEquals("skip"u8));

        long consumedBeforeSkip = reader.BytesConsumed;
        Assert.False(reader.TrySkip());
        Assert.Equal(consumedBeforeSkip, reader.BytesConsumed);
        Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
        Assert.Equal(2, reader.CurrentDepth);

        // Provide remaining bytes starting at consumedBeforeSkip (with CurrentState captured right after <skip>).
        // Note: StartElement("skip") was already consumed, so resume from consumedBeforeSkip with full remaining data.
        var resumed = new Utf8XmlReader(full.AsSpan((int)consumedBeforeSkip), isFinalBlock: true, reader.CurrentState);
        // After rollback, caller can skip via depth or buffer-and-retry from before <skip>; verify remaining tokens parse cleanly.
        int depth = resumed.CurrentDepth;
        Assert.Equal(2, depth);
        while (resumed.Read())
        {
            if (resumed.TokenType == XmlTokenType.EndElement && resumed.CurrentDepth == depth - 1)
                break;
        }
        Assert.Equal(XmlTokenType.EndElement, resumed.TokenType);
        Assert.True(resumed.LocalNameEquals("skip"u8));

        Assert.True(resumed.Read());
        Assert.True(resumed.LocalNameEquals("keep"u8));
        Assert.True(resumed.Read());
        Assert.Equal("ok", resumed.GetString());
        Assert.True(resumed.Read());
        Assert.Equal(XmlTokenType.EndElement, resumed.TokenType);
        Assert.True(resumed.Read());
        Assert.Equal(XmlTokenType.EndElement, resumed.TokenType);
        Assert.False(resumed.Read());
    }

    [Fact]
    public void Rejects_leading_whitespace_before_xml_decl_and_utf16_boms_and_handles_deep_nesting_and_long_names()
    {
        // Leading whitespace before <?xml is forbidden even with SkipWhitespace = true
        byte[] wsBeforeDecl = s_utf8.GetBytes("  <?xml version=\"1.0\"?><r/>");
        Assert.Throws<FormatException>(() => ReadAllContiguous(wsBeforeDecl));
        Assert.Throws<FormatException>(() => ReadAllContiguous(wsBeforeDecl, new Utf8XmlReaderOptions { SkipWhitespace = true }));

        // UTF-16 BOMs rejected with NotSupportedException
        Assert.Throws<NotSupportedException>(() => ReadAllContiguous([0xFF, 0xFE, (byte)'<', 0, (byte)'r', 0, (byte)'/', 0, (byte)'>', 0]));
        Assert.Throws<NotSupportedException>(() => ReadAllContiguous([0xFE, 0xFF, 0, (byte)'<', 0, (byte)'r', 0, (byte)'/', 0, (byte)'>']));

        // Empty / whitespace-only documents fail
        Assert.Throws<FormatException>(() => ReadAllContiguous([]));
        Assert.Throws<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("   \n\t ")));

        // MaxAttributes = 0 allows attribute-free elements and rejects any attribute (including xmlns declarations)
        Assert.Equal(2, ReadAllContiguous(s_utf8.GetBytes("<r/>"), new Utf8XmlReaderOptions { MaxAttributes = 0 }).Count);
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\"/>"), new Utf8XmlReaderOptions { MaxAttributes = 0 })).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<r xmlns=\"urn:x\"/>"), new Utf8XmlReaderOptions { MaxAttributes = 0 })).FailureKind);

        // Numeric character reference with many leading zeros
        var refTokens = ReadAllContiguous(s_utf8.GetBytes("<r>&#00000000000000000065;</r>"));
        Assert.Equal("A", refTokens[1].Value);

        // Deep nesting (> 16 inline stack capacity) + long self-closing name (> 128 inline bytes)
        string longName = new('a', 160);
        var sb = new StringBuilder();
        for (int i = 0; i < 24; i++) sb.Append("<n").Append(i).Append('>');
        sb.Append('<').Append(longName).Append("/>");
        for (int i = 23; i >= 0; i--) sb.Append("</n").Append(i).Append('>');
        byte[] deepBytes = s_utf8.GetBytes(sb.ToString());
        var deepContiguous = ReadAllContiguous(deepBytes);
        var deepMulti = ReadAllSequence(SplitIntoSequence(deepBytes, chunkSize: 17));
        Assert.Equal(24 * 2 + 2, deepContiguous.Count);
        Assert.Equal(deepContiguous, deepMulti);
        Assert.Equal(longName, deepContiguous[24].Name);
        Assert.Equal(longName, deepContiguous[25].Name);
    }

    [Fact]
    public void Review_regressions_empty_pipe_position_state_immutability_streaming_quotas_and_scalar_parity()
    {
        // 1. Empty ReadOnlySequence<byte> preserves non-default SequencePosition from segment
        var emptySeg = new Segment(Array.Empty<byte>());
        var emptySeq = new ReadOnlySequence<byte>(emptySeg, 0, emptySeg, 0);
        Assert.NotEqual(default, emptySeq.Start);
        var emptyReader = new Utf8XmlReader(emptySeq, isFinalBlock: false);
        Assert.False(emptyReader.Read());
        Assert.Equal(emptySeq.Start, emptyReader.Position);

        // 2. Reusing captured Utf8XmlReaderState with overflowed element stack (> 16 levels) is immutable
        var sb = new StringBuilder();
        for (int i = 0; i < 20; i++) sb.Append("<d").Append(i).Append('>');
        string prefix = sb.ToString();
        var tailSb = new StringBuilder();
        for (int i = 19; i >= 0; i--) tailSb.Append("</d").Append(i).Append('>');
        byte[] prefixBytes = s_utf8.GetBytes(prefix);
        byte[] tailBytes = s_utf8.GetBytes(tailSb.ToString());

        var r1 = new Utf8XmlReader(prefixBytes, isFinalBlock: false);
        int openCount = 0;
        while (r1.Read()) openCount++;
        Assert.Equal(20, openCount);
        Utf8XmlReaderState savedOverflowState = r1.CurrentState;

        // First consumer drains to completion (mutating its own copy of _overflow)
        var r2 = new Utf8XmlReader(tailBytes, isFinalBlock: true, savedOverflowState);
        int closeCount1 = 0;
        while (r2.Read()) closeCount1++;
        Assert.Equal(20, closeCount1);

        // Reusing savedOverflowState must succeed identically
        var r3 = new Utf8XmlReader(tailBytes, isFinalBlock: true, savedOverflowState);
        int closeCount2 = 0;
        while (r3.Read()) closeCount2++;
        Assert.Equal(20, closeCount2);

        // 3. Streaming quota enforcement without waiting for terminator (isFinalBlock: false)
        var tinyQuota = new Utf8XmlReaderOptions { MaxNameLength = 4, MaxAttributes = 0 };
        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, Assert.Throws<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<abcdef"u8, isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, Assert.Throws<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader(SplitIntoSequence("<abcdef"u8.ToArray(), 2), isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, Assert.Throws<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<?abcdef"u8, isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, Assert.Throws<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<?abcdef?><r/>"u8, isFinalBlock: true, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded, Assert.Throws<XmlProcessingException>(() =>
        {
            // MaxAttributes = 0 fails immediately on attribute start even when value is unterminated
            var r = new Utf8XmlReader("<a x=\"unterminated"u8, isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            Assert.True(r.Read()); // StartElement("a")
            r.Read(); // throws XmlProcessingException(MaxAttributesExceeded)
        }).FailureKind);

        // 4. Long reference (> 64 bytes) rejected consistently in single- and multi-segment modes
        byte[] longRef = s_utf8.GetBytes("<r>&#" + new string('0', 70) + "65;</r>");
        Assert.Throws<FormatException>(() => ReadAllContiguous(longRef));
        Assert.Throws<FormatException>(() => ReadAllSequence(SplitIntoSequence(longRef, 5)));

        // 5. Heavily whitespace-padded escaped/multi-segment scalar parses identically to single-segment
        string padded = "<r>" + new string(' ', 200) + "\r\n42" + new string(' ', 200) + "</r>";
        byte[] paddedBytes = s_utf8.GetBytes(padded);
        var paddedSingle = new Utf8XmlReader(paddedBytes);
        Assert.True(paddedSingle.Read());
        Assert.True(paddedSingle.Read());
        Assert.Equal(42, paddedSingle.GetInt32());

        var paddedMulti = new Utf8XmlReader(SplitIntoSequence(paddedBytes, 11));
        Assert.True(paddedMulti.Read());
        Assert.True(paddedMulti.Read());
        Assert.Equal(42, paddedMulti.GetInt32());

        // 6. Consistent IsEmptyElement across <a/>, <a />, and <a x="1"/>
        foreach (string tag in new[] { "<a/>", "<a />", "<a x=\"1\"/>" })
        {
            var tokens = ReadAllContiguous(s_utf8.GetBytes(tag));
            Assert.False(tokens[0].Empty);
            Assert.Equal(XmlTokenType.StartElement, tokens[0].Kind);
            Assert.True(tokens[^1].Empty);
            Assert.Equal(XmlTokenType.EndElement, tokens[^1].Kind);
        }

        // 7. Strict XSD double/decimal lexical rules
        var badDouble = new Utf8XmlReader("<r>Infinity</r>"u8);
        Assert.True(badDouble.Read());
        Assert.True(badDouble.Read());
        Assert.False(badDouble.TryGetDouble(out _));

        var badDec = new Utf8XmlReader("<r>1e5</r>"u8);
        Assert.True(badDec.Read());
        Assert.True(badDec.Read());
        Assert.False(badDec.TryGetDecimal(out _));
    }

    [Fact]
    public void DeepCcdaStyleNameStack_Over128Bytes_ZeroAllocatesAcrossMultiSegmentSimd()
    {
        // Cumulative element name bytes = 136 B (> 128 B legacy stack limit, <= 256 B upgraded stack).
        const string xml =
            "<ClinicalDocument><component><structuredBody><component><section><entry>" +
            "<substanceAdministration><consumable><manufacturedProduct><manufacturedMaterial>" +
            "<code code=\"12345\" displayName=\"Synthetic &amp; Med\"/>" +
            "</manufacturedMaterial></manufacturedProduct></consumable></substanceAdministration>" +
            "</entry></section></component></structuredBody></component></ClinicalDocument>";
        byte[] bytes = s_utf8.GetBytes(xml);
        ReadOnlySequence<byte> multiSeq = SplitIntoSequence(bytes, chunkSize: 17);

        // Verify parity against single-segment scan across multiple chunk sizes.
        var expected = ReadAllContiguous(bytes);
        foreach (int chunk in new[] { 1, 2, 3, 5, 7, 13, 17, 64 })
            Assert.Equal(expected, ReadAllSequence(SplitIntoSequence(bytes, chunk)));

        // Verify 0 bytes allocated when scanning the deep C-CDA-style multi-segment sequence.
        int warm = ScanDeep(multiSeq);
        Assert.True(warm > 20);
        for (int i = 0; i < 40; i++)
            _ = ScanDeep(multiSeq);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int total = 0;
        for (int i = 0; i < 50; i++)
            total += ScanDeep(multiSeq);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(warm * 50, total);
        Assert.Equal(0L, allocated);

        static int ScanDeep(ReadOnlySequence<byte> seq)
        {
            var r = new Utf8XmlReader(seq);
            int n = 0;
            while (r.Read()) n++;
            return n;
        }
    }

    [Fact]
    public void XmlProcessingException_And_Utf8XmlReaderOptions_MaxAttributes_Contracts()
    {
        var inner = new InvalidOperationException("inner");
        var typed = new XmlProcessingException(
            "quota exceeded",
            XmlProcessingFailureKind.MaxNameLengthExceeded,
            inner,
            lineNumber: 7,
            linePosition: 19,
            sourceUri: "urn:test");

        Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, typed.FailureKind);
        Assert.Equal(7, typed.LineNumber);
        Assert.Equal(19, typed.LinePosition);
        Assert.Equal("urn:test", typed.SourceUri);
        Assert.Same(inner, typed.InnerException);
        Assert.Equal(unchecked((int)0x80131940), typed.HResult);
        Assert.Contains("Line 7, position 19.", typed.Message, StringComparison.Ordinal);

        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { MaxAttributes = -1 });

        Utf8XmlReaderOptions defaultOpts = default;
        var explicitDefault = new Utf8XmlReaderOptions { MaxAttributes = 256 };
        Assert.Equal(defaultOpts, explicitDefault);
        Assert.Equal(defaultOpts.GetHashCode(), explicitDefault.GetHashCode());

        var maxAttrsOpts = new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue };
        Assert.Equal(int.MaxValue, maxAttrsOpts.MaxAttributes);
        Assert.Equal(maxAttrsOpts, new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue });
        Assert.Equal(maxAttrsOpts.GetHashCode(), new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue }.GetHashCode());
        Assert.Equal(4, ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\" b=\"2\"/>"), maxAttrsOpts).Count);
    }

    [Fact]
    public void Utf8XmlReader_IndependentMaxNamespaceDeclarations_And_DtdFailureKind()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { MaxNamespaceDeclarations = -1 });

        var defaultOpts = new Utf8XmlReaderOptions { MaxAttributes = 2 };
        var separateOpts = new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 3 };
        Assert.Null(defaultOpts.MaxNamespaceDeclarations);
        Assert.Equal(3, separateOpts.MaxNamespaceDeclarations);
        Assert.NotEqual(defaultOpts, separateOpts);
        Assert.Equal(separateOpts, new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 3 });
        Assert.Equal(separateOpts.GetHashCode(), new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 3 }.GetHashCode());
        Assert.Equal(int.MaxValue, new Utf8XmlReaderOptions { MaxNamespaceDeclarations = int.MaxValue }.MaxNamespaceDeclarations);

        byte[] xml = s_utf8.GetBytes("<r xmlns=\"urn:d\" xmlns:a=\"urn:a\" xmlns:b=\"urn:b\" x=\"1\" y=\"2\"/>");

        // Default (MaxNamespaceDeclarations == null): xmlns declarations share MaxAttributes quota.
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(xml, defaultOpts)).FailureKind);

        // Separate quotas: 3 xmlns + 2 ordinary attributes succeed in contiguous and 1-byte chunked sequence paths.
        Assert.Equal(7, ReadAllContiguous(xml, separateOpts).Count);
        Assert.Equal(7, ReadAllChunkedSequence(xml, chunkSize: 1, separateOpts).Count);
        Assert.Equal(7, ReadAllResumedChunks(xml, chunkSize: 3, separateOpts).Count);

        // Exceeding MaxNamespaceDeclarations (3 xmlns with cap 2) throws MaxNamespaceDeclarationsExceeded.
        var tightNs = new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 2 };
        Assert.Equal(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(xml, tightNs)).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllChunkedSequence(xml, chunkSize: 1, tightNs)).FailureKind);

        // Exceeding MaxAttributes (3 ordinary attributes with cap 2) throws MaxAttributesExceeded even with spare ns quota.
        byte[] extraAttrXml = s_utf8.GetBytes("<r xmlns=\"urn:d\" xmlns:a=\"urn:a\" x=\"1\" y=\"2\" z=\"3\"/>");
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllContiguous(extraAttrXml, separateOpts)).FailureKind);
        Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded,
            Assert.Throws<XmlProcessingException>(() => ReadAllChunkedSequence(extraAttrXml, chunkSize: 1, separateOpts)).FailureKind);

        // Quota resets on child start element.
        byte[] nestedXml = s_utf8.GetBytes("<r xmlns:a=\"urn:a\" x=\"1\"><c xmlns:b=\"urn:b\" y=\"2\"/></r>");
        var perElementOpts = new Utf8XmlReaderOptions { MaxAttributes = 1, MaxNamespaceDeclarations = 1 };
        Assert.Equal(8, ReadAllContiguous(nestedXml, perElementOpts).Count);
        Assert.Equal(8, ReadAllChunkedSequence(nestedXml, chunkSize: 2, perElementOpts).Count);
    }

    private static List<XmlTokenType> ReadAllChunkedSequence(byte[] data, int chunkSize, Utf8XmlReaderOptions options)
    {
        var sequence = SplitIntoSequence(data, chunkSize);
        var reader = new Utf8XmlReader(sequence, isFinalBlock: true, new Utf8XmlReaderState(options));
        var tokens = new List<XmlTokenType>();
        while (reader.Read())
            tokens.Add(reader.TokenType);
        return tokens;
    }

    private static List<XmlTokenType> ReadAllResumedChunks(byte[] data, int chunkSize, Utf8XmlReaderOptions options)
    {
        var state = new Utf8XmlReaderState(options);
        var tokens = new List<XmlTokenType>();
        int offset = 0;
        int end = 0;
        while (true)
        {
            end = Math.Min(data.Length, end + chunkSize);
            bool isFinal = end == data.Length;
            var reader = new Utf8XmlReader(data.AsSpan(offset, end - offset), isFinalBlock: isFinal, state);
            while (reader.Read())
                tokens.Add(reader.TokenType);
            offset += (int)reader.BytesConsumed;
            state = reader.CurrentState;
            if (isFinal)
                break;
        }
        return tokens;
    }
}
