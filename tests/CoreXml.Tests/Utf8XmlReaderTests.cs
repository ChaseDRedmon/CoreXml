using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
        reader.BytesConsumed.ShouldBe(bytes.Length);
        return list;
    }

    private static List<CapturedToken> ReadAllSequence(ReadOnlySequence<byte> sequence, Utf8XmlReaderOptions options = default)
    {
        var list = new List<CapturedToken>();
        var reader = new Utf8XmlReader(sequence, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read())
            Capture(ref reader, list);
        reader.BytesConsumed.ShouldBe(sequence.Length);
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
        offset.ShouldBe(bytes.Length);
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

    [Test]
    public void Scans_contiguous_and_multi_segment_with_zero_allocations_per_token()
    {
        const string xml =
            "<p:root xmlns:p=\"urn:token\">" +
            "<p:item p:a=\"Ω😀 &amp;&lt;&quot;&#xD;&#xA;&#x9;\">ASCII Ω😀 &amp;&lt;&#xD;\n</p:item>" +
            "<p:empty/>" +
            "<p:nums><i>-42</i><l>9876543210123</l><b>true</b><d>3.5</d><m>123.45</m><g>01234567-89ab-cdef-0123-456789abcdef</g><dt>2026-04-05T12:30:45Z</dt></p:nums>" +
            "</p:root>";
        byte[] bytes = s_utf8.GetBytes(xml);

        // Warm up JIT (contiguous + multi-segment) and verify steady-state 0 B allocations
        // across 100 scans (retrying up to 5 windows in case background TieredPGO tier-up fires
        // mid-window on slower CI runners; any real per-token allocation fails every window).
        int warmCount = ScanZeroAlloc(bytes);
        warmCount.ShouldBe(32);
        ReadOnlySequence<byte> multiSeq = SplitIntoSequence(bytes, chunkSize: 7);
        int warmMultiCount = ScanZeroAllocSequence(multiSeq);
        warmMultiCount.ShouldBe(32);

        long allocated = -1;
        int sum = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            for (int i = 0; i < 64; i++)
                _ = ScanZeroAlloc(bytes);

            long before = GC.GetAllocatedBytesForCurrentThread();
            sum = 0;
            for (int i = 0; i < 100; i++)
                sum += ScanZeroAlloc(bytes);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated == 0L)
                break;
        }
        sum.ShouldBe(3200);
        allocated.ShouldBe(0L);

        long allocatedMulti = -1;
        int sumMulti = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            for (int i = 0; i < 64; i++)
                _ = ScanZeroAllocSequence(multiSeq);

            long beforeMulti = GC.GetAllocatedBytesForCurrentThread();
            sumMulti = 0;
            for (int i = 0; i < 100; i++)
                sumMulti += ScanZeroAllocSequence(multiSeq);
            allocatedMulti = GC.GetAllocatedBytesForCurrentThread() - beforeMulti;
            if (allocatedMulti == 0L)
                break;
        }
        sumMulti.ShouldBe(3200);
        allocatedMulti.ShouldBe(0L);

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
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(5)]
    [TestCase(13)]
    [TestCase(31)]
    [TestCase(64)]
    [TestCase(4096)]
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

        fromSequence.ShouldBe(expected);
        fromChunks.ShouldBe(expected);
        fromPipe.ShouldBe(expected);

        // Verify exact normalized values on key tokens.
        expected.Single(t => t.Kind == XmlTokenType.Comment && t.Value.Contains("lead", StringComparison.Ordinal)).Value.ShouldBe(" lead &amp; comment \n line2 ");
        expected.Single(t => t.Kind == XmlTokenType.ProcessingInstruction).Value.ShouldBe("data &lt; raw \n");
        expected.Single(t => t.Kind == XmlTokenType.CData).Value.ShouldBe("raw &amp; \n text");
        expected.Single(t => t.Kind == XmlTokenType.Attribute && string.Equals(t.Name, "p:a", StringComparison.Ordinal)).Value.ShouldBe("Ω😀 &<\"\r\n\t  ");
        expected.Last(t => t.Kind == XmlTokenType.Text).Value.ShouldBe("A😀");
    }

    [Test]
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

            reader.Read().ShouldBeTrue();
            reader.TokenType.ShouldBe(XmlTokenType.StartElement);
            reader.NameEquals("root"u8).ShouldBeTrue();

            reader.Read().ShouldBeTrue();
            reader.LocalNameEquals("skip"u8).ShouldBeTrue();
            reader.TrySkip().ShouldBeTrue();
            reader.TokenType.ShouldBe(XmlTokenType.EndElement);
            reader.NameEquals("skip"u8).ShouldBeTrue();

            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetInt32()).ShouldBe(-12345);
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetInt64()).ShouldBe(long.MaxValue);
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetBoolean()).ShouldBeTrue();
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetBoolean()).ShouldBeFalse();
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble()).ShouldBe(double.PositiveInfinity);
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble()).ShouldBe(double.NegativeInfinity);
            double.IsNaN(ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble())).ShouldBeTrue();
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDouble()).ShouldBe(-0.5);
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDecimal()).ShouldBe(123456.789m);
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetGuid()).ShouldBe(Guid.Parse("01234567-89ab-cdef-0123-456789abcdef", CultureInfo.InvariantCulture));
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDateTime()).ToUniversalTime().ShouldBe(new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc));
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetDateTimeOffset()).ShouldBe(new DateTimeOffset(2026, 4, 5, 12, 30, 45, TimeSpan.FromHours(-5)));
            ReadElementValue(ref reader, (ref Utf8XmlReader r) => r.GetTimeSpan()).ShouldBe(new TimeSpan(1, 30, 0));

            reader.Read().ShouldBeTrue();
            reader.TokenType.ShouldBe(XmlTokenType.EndElement);
            reader.Read().ShouldBeFalse();
        }

        static T ReadElementValue<T>(ref Utf8XmlReader r, ReadFunc<T> parse)
        {
            r.Read().ShouldBeTrue();
            r.TokenType.ShouldBe(XmlTokenType.StartElement);
            r.Read().ShouldBeTrue();
            r.TokenType.ShouldBe(XmlTokenType.Text);
            T val = parse(ref r);
            r.Read().ShouldBeTrue();
            r.TokenType.ShouldBe(XmlTokenType.EndElement);
            return val;
        }
    }

    private delegate T ReadFunc<out T>(ref Utf8XmlReader reader);

    [Test]
    public void Enforces_xml10_editions_quotas_dtd_and_well_formedness()
    {
        // Fifth vs Fourth edition NCName (\u037F)
        byte[] fifthNameDoc = s_utf8.GetBytes("<\u037F/>");
        ReadAllContiguous(fifthNameDoc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth }).Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(fifthNameDoc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));

        // Fifth vs Fourth edition XML declaration version 1.1
        byte[] ver11Doc = s_utf8.GetBytes("<?xml version=\"1.1\"?><r/>");
        ReadAllContiguous(ver11Doc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fifth }).Count.ShouldBe(3);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(ver11Doc, new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth }));

        // DTD rejected with typed XmlProcessingException (XmlProcessingFailureKind.DtdProhibited)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<!DOCTYPE r><r/>"))).FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
        // Non-UTF-8 encoding declaration rejected with NotSupportedException (distinct from DTD prohibition)
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReadAllContiguous(s_utf8.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><r/>")));

        // Quotas (typed XmlProcessingException with machine-readable XmlProcessingFailureKind)
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<a><b/></a>"), new Utf8XmlReaderOptions { MaxDepth = 1 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<toolong/>"), new Utf8XmlReaderOptions { MaxNameLength = 3 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\" b=\"2\"/>"), new Utf8XmlReaderOptions { MaxAttributes = 1 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        // MaxAttributes accepts int.MaxValue without overflow
        new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue }.MaxAttributes.ShouldBe(int.MaxValue);
        new XmlProcessingException("generic").FailureKind.ShouldBe(XmlProcessingFailureKind.Unspecified);

        // Well-formedness rejections
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></b>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\" a=\"2\"/>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\"b=\"2\"/>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>]]></r>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<!-- a--b --><r/>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a/><b/>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>unclosed")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>&unknown;</r>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>&#x0;</r>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<r>\u0001</r>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(new byte[] { (byte)'<', (byte)'r', (byte)'>', 0xFF, (byte)'<', (byte)'/', (byte)'r', (byte)'>' }));
    }

    [Test]
    public void Skip_options_filter_comments_pis_and_whitespace()
    {
        byte[] bytes = s_utf8.GetBytes("  <!-- c --> <?p x?> <r/> \n ");
        var tokens = ReadAllContiguous(bytes, new Utf8XmlReaderOptions
        {
            SkipComments = true,
            SkipProcessingInstructions = true,
            SkipWhitespace = true
        });
        tokens.Count.ShouldBe(2);
        tokens[0].Kind.ShouldBe(XmlTokenType.StartElement);
        tokens[1].Kind.ShouldBe(XmlTokenType.EndElement);
    }

    [Test]
    public void TrySkip_rolls_back_cleanly_when_streaming_chunk_is_incomplete()
    {
        byte[] full = s_utf8.GetBytes("<root><skip><a>1</a><b>2</b></skip><keep>ok</keep></root>");

        // Feed only up to the middle of <skip>.
        int split = full.AsSpan().IndexOf("<b>"u8);
        var state = new Utf8XmlReaderState();
        var reader = new Utf8XmlReader(full.AsSpan(0, split), isFinalBlock: false, state);

        reader.Read().ShouldBeTrue();
        reader.LocalNameEquals("root"u8).ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.LocalNameEquals("skip"u8).ShouldBeTrue();

        long consumedBeforeSkip = reader.BytesConsumed;
        reader.TrySkip().ShouldBeFalse();
        reader.BytesConsumed.ShouldBe(consumedBeforeSkip);
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);
        reader.CurrentDepth.ShouldBe(2);

        // Provide remaining bytes starting at consumedBeforeSkip (with CurrentState captured right after <skip>).
        // Note: StartElement("skip") was already consumed, so resume from consumedBeforeSkip with full remaining data.
        var resumed = new Utf8XmlReader(full.AsSpan((int)consumedBeforeSkip), isFinalBlock: true, reader.CurrentState);
        // After rollback, caller can skip via depth or buffer-and-retry from before <skip>; verify remaining tokens parse cleanly.
        int depth = resumed.CurrentDepth;
        depth.ShouldBe(2);
        while (resumed.Read())
        {
            if (resumed.TokenType == XmlTokenType.EndElement && resumed.CurrentDepth == depth - 1)
                break;
        }
        resumed.TokenType.ShouldBe(XmlTokenType.EndElement);
        resumed.LocalNameEquals("skip"u8).ShouldBeTrue();

        resumed.Read().ShouldBeTrue();
        resumed.LocalNameEquals("keep"u8).ShouldBeTrue();
        resumed.Read().ShouldBeTrue();
        resumed.GetString().ShouldBe("ok");
        resumed.Read().ShouldBeTrue();
        resumed.TokenType.ShouldBe(XmlTokenType.EndElement);
        resumed.Read().ShouldBeTrue();
        resumed.TokenType.ShouldBe(XmlTokenType.EndElement);
        resumed.Read().ShouldBeFalse();
    }

    [Test]
    public void Rejects_leading_whitespace_before_xml_decl_and_utf16_boms_and_handles_deep_nesting_and_long_names()
    {
        // Leading whitespace before <?xml is forbidden even with SkipWhitespace = true
        byte[] wsBeforeDecl = s_utf8.GetBytes("  <?xml version=\"1.0\"?><r/>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(wsBeforeDecl));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(wsBeforeDecl, new Utf8XmlReaderOptions { SkipWhitespace = true }));

        // UTF-16 BOMs rejected with NotSupportedException
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReadAllContiguous([0xFF, 0xFE, (byte)'<', 0, (byte)'r', 0, (byte)'/', 0, (byte)'>', 0]));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ReadAllContiguous([0xFE, 0xFF, 0, (byte)'<', 0, (byte)'r', 0, (byte)'/', 0, (byte)'>']));

        // Empty / whitespace-only documents fail
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous([]));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("   \n\t ")));

        // MaxAttributes = 0 allows attribute-free elements and rejects any attribute (including xmlns declarations)
        ReadAllContiguous(s_utf8.GetBytes("<r/>"), new Utf8XmlReaderOptions { MaxAttributes = 0 }).Count.ShouldBe(2);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\"/>"), new Utf8XmlReaderOptions { MaxAttributes = 0 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(s_utf8.GetBytes("<r xmlns=\"urn:x\"/>"), new Utf8XmlReaderOptions { MaxAttributes = 0 })).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Numeric character reference with many leading zeros
        var refTokens = ReadAllContiguous(s_utf8.GetBytes("<r>&#00000000000000000065;</r>"));
        refTokens[1].Value.ShouldBe("A");

        // Deep nesting (> 16 inline stack capacity) + long self-closing name (> 128 inline bytes)
        string longName = new('a', 160);
        var sb = new StringBuilder();
        for (int i = 0; i < 24; i++) sb.Append("<n").Append(i).Append('>');
        sb.Append('<').Append(longName).Append("/>");
        for (int i = 23; i >= 0; i--) sb.Append("</n").Append(i).Append('>');
        byte[] deepBytes = s_utf8.GetBytes(sb.ToString());
        var deepContiguous = ReadAllContiguous(deepBytes);
        var deepMulti = ReadAllSequence(SplitIntoSequence(deepBytes, chunkSize: 17));
        deepContiguous.Count.ShouldBe(24 * 2 + 2);
        deepMulti.ShouldBe(deepContiguous);
        deepContiguous[24].Name.ShouldBe(longName);
        deepContiguous[25].Name.ShouldBe(longName);
    }

    [Test]
    public void Review_regressions_empty_pipe_position_state_immutability_streaming_quotas_and_scalar_parity()
    {
        // 1. Empty ReadOnlySequence<byte> preserves non-default SequencePosition from segment
        var emptySeg = new Segment(Array.Empty<byte>());
        var emptySeq = new ReadOnlySequence<byte>(emptySeg, 0, emptySeg, 0);
        emptySeq.Start.ShouldNotBe(default);
        var emptyReader = new Utf8XmlReader(emptySeq, isFinalBlock: false);
        emptyReader.Read().ShouldBeFalse();
        emptyReader.Position.ShouldBe(emptySeq.Start);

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
        openCount.ShouldBe(20);
        Utf8XmlReaderState savedOverflowState = r1.CurrentState;

        // First consumer drains to completion (mutating its own copy of _overflow)
        var r2 = new Utf8XmlReader(tailBytes, isFinalBlock: true, savedOverflowState);
        int closeCount1 = 0;
        while (r2.Read()) closeCount1++;
        closeCount1.ShouldBe(20);

        // Reusing savedOverflowState must succeed identically
        var r3 = new Utf8XmlReader(tailBytes, isFinalBlock: true, savedOverflowState);
        int closeCount2 = 0;
        while (r3.Read()) closeCount2++;
        closeCount2.ShouldBe(20);

        // 3. Streaming quota enforcement without waiting for terminator (isFinalBlock: false)
        var tinyQuota = new Utf8XmlReaderOptions { MaxNameLength = 4, MaxAttributes = 0 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<abcdef"u8, isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader(SplitIntoSequence("<abcdef"u8.ToArray(), 2), isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<?abcdef"u8, isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<?abcdef?><r/>"u8, isFinalBlock: true, new Utf8XmlReaderState(tinyQuota));
            r.Read();
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            // MaxAttributes = 0 fails immediately on attribute start even when value is unterminated
            var r = new Utf8XmlReader("<a x=\"unterminated"u8, isFinalBlock: false, new Utf8XmlReaderState(tinyQuota));
            r.Read().ShouldBeTrue(); // StartElement("a")
            r.Read(); // throws XmlProcessingException(MaxAttributesExceeded)
        }).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // 4. Leading-zero NCRs decode cleanly (W3C XML 1.0 parity across span/sequence, including past 512 B & 2 KiB chunks),
        //    while MaxCharactersInDocument still caps oversized inputs and >64-byte named entities still fail with FormatException.
        foreach (int zeroCount in new[] { 70, 256, 2500 })
        {
            byte[] paddedNcr = s_utf8.GetBytes("<r>&#" + new string('0', zeroCount) + "65;</r>");
            var spanR = new Utf8XmlReader(paddedNcr);
            spanR.Read().ShouldBeTrue();
            spanR.Read().ShouldBeTrue();
            spanR.GetString().ShouldBe("A");
            byte[] boundedDest = new byte[16];
            spanR.TryCopyValueBoundedTo(boundedDest, out int bw).ShouldBeTrue();
            s_utf8.GetString(boundedDest, 0, bw).ShouldBe("A");

            var seqR = new Utf8XmlReader(SplitIntoSequence(paddedNcr, 5));
            seqR.Read().ShouldBeTrue();
            seqR.Read().ShouldBeTrue();
            seqR.GetString().ShouldBe("A");
            seqR.TryCopyValueBoundedTo(boundedDest, out int seqBw).ShouldBeTrue();
            s_utf8.GetString(boundedDest, 0, seqBw).ShouldBe("A");
        }

        byte[] longNamedEntity = s_utf8.GetBytes("<r>&" + new string('a', 70) + ";</r>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(longNamedEntity));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllSequence(SplitIntoSequence(longNamedEntity, 5)));

        // 5. Heavily whitespace-padded escaped/multi-segment scalar parses identically to single-segment
        string padded = "<r>" + new string(' ', 200) + "\r\n42" + new string(' ', 200) + "</r>";
        byte[] paddedBytes = s_utf8.GetBytes(padded);
        var paddedSingle = new Utf8XmlReader(paddedBytes);
        paddedSingle.Read().ShouldBeTrue();
        paddedSingle.Read().ShouldBeTrue();
        paddedSingle.GetInt32().ShouldBe(42);

        var paddedMulti = new Utf8XmlReader(SplitIntoSequence(paddedBytes, 11));
        paddedMulti.Read().ShouldBeTrue();
        paddedMulti.Read().ShouldBeTrue();
        paddedMulti.GetInt32().ShouldBe(42);

        // 6. Consistent IsEmptyElement across <a/>, <a />, and <a x="1"/>
        foreach (string tag in new[] { "<a/>", "<a />", "<a x=\"1\"/>" })
        {
            var tokens = ReadAllContiguous(s_utf8.GetBytes(tag));
            tokens[0].Empty.ShouldBeFalse();
            tokens[0].Kind.ShouldBe(XmlTokenType.StartElement);
            tokens[^1].Empty.ShouldBeTrue();
            tokens[^1].Kind.ShouldBe(XmlTokenType.EndElement);
        }

        // 7. Strict XSD double/decimal lexical rules
        var badDouble = new Utf8XmlReader("<r>Infinity</r>"u8);
        badDouble.Read().ShouldBeTrue();
        badDouble.Read().ShouldBeTrue();
        badDouble.TryGetDouble(out _).ShouldBeFalse();

        var badDec = new Utf8XmlReader("<r>1e5</r>"u8);
        badDec.Read().ShouldBeTrue();
        badDec.Read().ShouldBeTrue();
        badDec.TryGetDecimal(out _).ShouldBeFalse();
    }

    [Test]
    [NonParallelizable]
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
            ReadAllSequence(SplitIntoSequence(bytes, chunk)).ShouldBe(expected);

        // Verify 0 bytes allocated when scanning the deep C-CDA-style multi-segment sequence.
        int warm = ScanDeep(multiSeq);
        (warm > 20).ShouldBeTrue();
        long minAllocated = long.MaxValue;
        int total = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            for (int i = 0; i < 40; i++)
                _ = ScanDeep(multiSeq);
            long before = GC.GetAllocatedBytesForCurrentThread();
            total = 0;
            for (int i = 0; i < 50; i++)
                total += ScanDeep(multiSeq);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0L)
                break;
        }
        total.ShouldBe(warm * 50);
        minAllocated.ShouldBe(0L);

        static int ScanDeep(ReadOnlySequence<byte> seq)
        {
            var r = new Utf8XmlReader(seq);
            int n = 0;
            while (r.Read()) n++;
            return n;
        }
    }

    [Test]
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

        typed.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        typed.LineNumber.ShouldBe(7);
        typed.LinePosition.ShouldBe(19);
        typed.SourceUri.ShouldBe("urn:test");
        typed.InnerException.ShouldBeSameAs(inner);
        typed.HResult.ShouldBe(unchecked((int)0x80131940));
        typed.Message.ShouldContain("Line 7, position 19.",Shouldly.Case.Sensitive);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { MaxAttributes = -1 });

        Utf8XmlReaderOptions defaultOpts = default;
        var explicitDefault = new Utf8XmlReaderOptions { MaxAttributes = 256 };
        explicitDefault.ShouldBe(defaultOpts);
        explicitDefault.GetHashCode().ShouldBe(defaultOpts.GetHashCode());

        var maxAttrsOpts = new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue };
        maxAttrsOpts.MaxAttributes.ShouldBe(int.MaxValue);
        new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue }.ShouldBe(maxAttrsOpts);
        new Utf8XmlReaderOptions { MaxAttributes = int.MaxValue }.GetHashCode().ShouldBe(maxAttrsOpts.GetHashCode());
        ReadAllContiguous(s_utf8.GetBytes("<r a=\"1\" b=\"2\"/>"), maxAttrsOpts).Count.ShouldBe(4);
    }

    [Test]
    public void Utf8XmlReader_IndependentMaxNamespaceDeclarations_And_DtdFailureKind()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlReaderOptions { MaxNamespaceDeclarations = -1 });

        var defaultOpts = new Utf8XmlReaderOptions { MaxAttributes = 2 };
        var separateOpts = new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 3 };
        defaultOpts.MaxNamespaceDeclarations.ShouldBeNull();
        separateOpts.MaxNamespaceDeclarations.ShouldBe(3);
        separateOpts.ShouldNotBe(defaultOpts);
        new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 3 }.ShouldBe(separateOpts);
        new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 3 }.GetHashCode().ShouldBe(separateOpts.GetHashCode());
        new Utf8XmlReaderOptions { MaxNamespaceDeclarations = int.MaxValue }.MaxNamespaceDeclarations.ShouldBe(int.MaxValue);

        byte[] xml = s_utf8.GetBytes("<r xmlns=\"urn:d\" xmlns:a=\"urn:a\" xmlns:b=\"urn:b\" x=\"1\" y=\"2\"/>");

        // Default (MaxNamespaceDeclarations == null): xmlns declarations share MaxAttributes quota.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(xml, defaultOpts)).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Separate quotas: 3 xmlns + 2 ordinary attributes succeed in contiguous and 1-byte chunked sequence paths.
        ReadAllContiguous(xml, separateOpts).Count.ShouldBe(7);
        ReadAllChunkedSequence(xml, chunkSize: 1, separateOpts).Count.ShouldBe(7);
        ReadAllResumedChunks(xml, chunkSize: 3, separateOpts).Count.ShouldBe(7);

        // Exceeding MaxNamespaceDeclarations (3 xmlns with cap 2) throws MaxNamespaceDeclarationsExceeded.
        var tightNs = new Utf8XmlReaderOptions { MaxAttributes = 2, MaxNamespaceDeclarations = 2 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(xml, tightNs)).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllChunkedSequence(xml, chunkSize: 1, tightNs)).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);

        // Exceeding MaxAttributes (3 ordinary attributes with cap 2) throws MaxAttributesExceeded even with spare ns quota.
        byte[] extraAttrXml = s_utf8.GetBytes("<r xmlns=\"urn:d\" xmlns:a=\"urn:a\" x=\"1\" y=\"2\" z=\"3\"/>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllContiguous(extraAttrXml, separateOpts)).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllChunkedSequence(extraAttrXml, chunkSize: 1, separateOpts)).FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);

        // Quota resets on child start element.
        byte[] nestedXml = s_utf8.GetBytes("<r xmlns:a=\"urn:a\" x=\"1\"><c xmlns:b=\"urn:b\" y=\"2\"/></r>");
        var perElementOpts = new Utf8XmlReaderOptions { MaxAttributes = 1, MaxNamespaceDeclarations = 1 };
        ReadAllContiguous(nestedXml, perElementOpts).Count.ShouldBe(8);
        ReadAllChunkedSequence(nestedXml, chunkSize: 2, perElementOpts).Count.ShouldBe(8);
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

    [Test]
    public void ReadEndElement_FastPathAndFallbacks_PreserveSemanticsAndSpanLifetime()
    {
        // Fast path: exact </tag> and prefixed </p:tag>
        byte[] exact = s_utf8.GetBytes("<root><p:child xmlns:p=\"urn:p\">ok</p:child></root>");
        List<CapturedToken> exactTokens = ReadAllContiguous(exact);
        exactTokens.Count.ShouldBe(6);
        exactTokens[4].Kind.ShouldBe(XmlTokenType.EndElement);
        exactTokens[4].Name.ShouldBe("p:child");
        exactTokens[5].Kind.ShouldBe(XmlTokenType.EndElement);
        exactTokens[5].Name.ShouldBe("root");

        // Fallback: trailing XML 1.0 whitespace </tag \t\r\n>
        byte[] ws10 = s_utf8.GetBytes("<tag>x</tag \t\r\n>");
        List<CapturedToken> ws10Tokens = ReadAllContiguous(ws10);
        ws10Tokens[^1].Kind.ShouldBe(XmlTokenType.EndElement);
        ws10Tokens[^1].Name.ShouldBe("tag");

        // Fallback: trailing XML 1.1 NEL (0xC2 0x85) and LS (0xE2 0x80 0xA8)
        byte[] ws11 = [.. "<?xml version=\"1.1\"?><tag>x</tag"u8, 0xC2, 0x85, 0xE2, 0x80, 0xA8, (byte)'>'];
        var xml11Opts = new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 };
        List<CapturedToken> ws11Tokens = ReadAllContiguous(ws11, xml11Opts);
        ws11Tokens[^1].Kind.ShouldBe(XmlTokenType.EndElement);
        ws11Tokens[^1].Name.ShouldBe("tag");

        // Multi-segment splits before/inside/after name and right before '>'
        foreach (int chunkSize in new[] { 1, 2, 3, 5 })
        {
            List<CapturedToken> seqTokens = ReadAllSequence(SplitIntoSequence(exact, chunkSize));
            seqTokens.ShouldBe(exactTokens);
            List<CapturedToken> seqWs10 = ReadAllSequence(SplitIntoSequence(ws10, chunkSize));
            seqWs10.ShouldBe(ws10Tokens);
            List<CapturedToken> seqWs11 = ReadAllSequence(SplitIntoSequence(ws11, chunkSize), xml11Opts);
            seqWs11.ShouldBe(ws11Tokens);
        }

        // Streaming isFinalBlock: false ensures NameSpan is not aliased to popped _elementStack
        byte[] streamingXml = s_utf8.GetBytes("<outer><inner>v</inner></outer>");
        var state = new Utf8XmlReaderState();
        int offset = 0;
        var seenEndNames = new List<string>();
        while (offset < streamingXml.Length)
        {
            int windowEnd = Math.Min(streamingXml.Length, offset + 25);
            bool isFinal = windowEnd == streamingXml.Length;
            var reader = new Utf8XmlReader(streamingXml.AsSpan(offset, windowEnd - offset), isFinalBlock: isFinal, state);
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.EndElement)
                    seenEndNames.Add(s_utf8.GetString(reader.NameSpan));
            }
            offset += (int)reader.BytesConsumed;
            state = reader.CurrentState;
        }
        seenEndNames.ShouldBe(new[] { "inner", "outer" });

        // FormatException parity for malformed end tags
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></b>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></ a>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></a b>")));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadAllContiguous(s_utf8.GetBytes("<a></a")));
    }

    [Test]
    public void ValuesAndScalarElements_UnescapedEscapedSegmentedAndRollbackParity()
    {
        string guidStr = "01234567-89ab-cdef-0123-456789abcdef";
        string pad140 = new string(' ', 140);
        string pad530 = new string(' ', 530);
        byte[] xml = s_utf8.GetBytes(
            "<r>" +
            $"<i>-42</i><ie>&#x2D;4&#x32;</ie><io>{pad140}-42{pad140}</io><io512>{pad530}-42</io512>" +
            "<l>9876543210123</l><le>9876543210&#x31;23</le>" +
            "<b>true</b><be>tr&#x75;e</be>" +
            "<d>3.5</d><de>3&#x2E;5</de>" +
            "<m>123.45</m><me>123.&#x34;5</me>" +
            $"<g>{guidStr}</g><ge>&#x30;1234567-89ab-cdef-0123-456789abcdef</ge>" +
            "<dt>2026-04-05T12:30:45Z</dt><dte>2026-04-05T&#x31;2:30:45Z</dte>" +
            "<dto>2026-04-05T12:30:45+02:00</dto><dtoe>2026-04-05T12:30:45+&#x30;2:00</dtoe>" +
            $"<ts>PT1H2M3S</ts><tse>PT&#x31;H2M3S</tse><tso>{pad140}PT1H2M3S{pad140}</tso>" +
            "</r>");

        VerifyScalarValues(new Utf8XmlReader(xml, isFinalBlock: true));
        VerifyScalarValues(new Utf8XmlReader(SplitIntoSequence(xml, chunkSize: 1), isFinalBlock: true));
        VerifyScalarValues(new Utf8XmlReader(SplitIntoSequence(xml, chunkSize: 5), isFinalBlock: true));

        // XML 1.1 NEL/LS normalization inside scalar getter
        byte[] xml11Bytes = [.. "<?xml version=\"1.1\"?><r><dt>"u8, 0xC2, 0x85, .. "2026-04-05T12:30:45Z"u8, 0xE2, 0x80, 0xA8, .. "</dt></r>"u8];
        var r11 = new Utf8XmlReader(xml11Bytes, isFinalBlock: true, new Utf8XmlReaderState(new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 }));
        r11.Read().ShouldBeTrue();
        r11.Read().ShouldBeTrue();
        r11.Read().ShouldBeTrue();
        r11.Read().ShouldBeTrue();
        r11.GetDateTime().ShouldBe(new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc));

        // TryRead*Element fast & escaped paths + rollback on both unescaped and escaped parse failures
        byte[] elemXml = s_utf8.GetBytes(
            "<r>" +
            "<i>-42</i><i>&#x2D;42</i><i>bad</i><i>&#x62;ad</i>" +
            "<l>9876543210123</l><l>9876543210&#x31;23</l><l>bad</l><l>&#x62;ad</l>" +
            "<b>true</b><b>tr&#x75;e</b><b>nope</b><b>no&#x70;e</b>" +
            "<m>12.5</m><m>12&#x2E;5</m><m>bad</m><m>&#x62;ad</m>" +
            "<d>3.5</d><d>3&#x2E;5</d><d>bad</d><d>&#x62;ad</d>" +
            $"<g>{guidStr}</g><g>&#x30;1234567-89ab-cdef-0123-456789abcdef</g><g>bad</g><g>&#x62;ad</g>" +
            "<dt>2026-04-05T12:30:45Z</dt><dt>2026-04-05T&#x31;2:30:45Z</dt><dt>bad</dt><dt>&#x62;ad</dt>" +
            "<dto>2026-04-05T12:30:45+02:00</dto><dto>2026-04-05T12:30:45+&#x30;2:00</dto><dto>bad</dto><dto>&#x62;ad</dto>" +
            "</r>");
        var er = new Utf8XmlReader(elemXml, isFinalBlock: true);
        er.Read().ShouldBeTrue();
        er.TokenType.ShouldBe(XmlTokenType.StartElement);

        var eI = new XmlScalarElement("i");
        er.TryReadInt32Element(eI, out int iv).ShouldBeTrue(); iv.ShouldBe(-42);
        er.TryReadInt32Element(eI, out iv).ShouldBeTrue(); iv.ShouldBe(-42);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadInt32Element(eI, out int v); v.ShouldBe(0); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadInt32Element(eI, out int v); v.ShouldBe(0); return ok; });
        SkipElement(ref er);

        var eL = new XmlScalarElement("l");
        er.TryReadInt64Element(eL, out long lv).ShouldBeTrue(); lv.ShouldBe(9876543210123L);
        er.TryReadInt64Element(eL, out lv).ShouldBeTrue(); lv.ShouldBe(9876543210123L);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadInt64Element(eL, out long v); v.ShouldBe(0L); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadInt64Element(eL, out long v); v.ShouldBe(0L); return ok; });
        SkipElement(ref er);

        var eB = new XmlScalarElement("b");
        er.TryReadBooleanElement(eB, out bool bv).ShouldBeTrue(); bv.ShouldBeTrue();
        er.TryReadBooleanElement(eB, out bv).ShouldBeTrue(); bv.ShouldBeTrue();
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadBooleanElement(eB, out bool v); v.ShouldBeFalse(); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadBooleanElement(eB, out bool v); v.ShouldBeFalse(); return ok; });
        SkipElement(ref er);

        var eM = new XmlScalarElement("m");
        er.TryReadDecimalElement(eM, out decimal mv).ShouldBeTrue(); mv.ShouldBe(12.5m);
        er.TryReadDecimalElement(eM, out mv).ShouldBeTrue(); mv.ShouldBe(12.5m);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDecimalElement(eM, out decimal v); v.ShouldBe(0m); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDecimalElement(eM, out decimal v); v.ShouldBe(0m); return ok; });
        SkipElement(ref er);

        var eD = new XmlScalarElement("d");
        er.TryReadDoubleElement(eD, out double dv).ShouldBeTrue(); dv.ShouldBe(3.5d);
        er.TryReadDoubleElement(eD, out dv).ShouldBeTrue(); dv.ShouldBe(3.5d);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDoubleElement(eD, out double v); v.ShouldBe(0d); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDoubleElement(eD, out double v); v.ShouldBe(0d); return ok; });
        SkipElement(ref er);

        var eG = new XmlScalarElement("g");
        var expectedGuid = new Guid(guidStr);
        er.TryReadGuidElement(eG, out Guid gv).ShouldBeTrue(); gv.ShouldBe(expectedGuid);
        er.TryReadGuidElement(eG, out gv).ShouldBeTrue(); gv.ShouldBe(expectedGuid);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadGuidElement(eG, out Guid v); v.ShouldBe(default(Guid)); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadGuidElement(eG, out Guid v); v.ShouldBe(default(Guid)); return ok; });
        SkipElement(ref er);

        var eDt = new XmlScalarElement("dt");
        var expectedDt = new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc);
        er.TryReadDateTimeElement(eDt, out DateTime dtv).ShouldBeTrue(); dtv.ShouldBe(expectedDt);
        er.TryReadDateTimeElement(eDt, out dtv).ShouldBeTrue(); dtv.ShouldBe(expectedDt);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDateTimeElement(eDt, out DateTime v); v.ShouldBe(default(DateTime)); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDateTimeElement(eDt, out DateTime v); v.ShouldBe(default(DateTime)); return ok; });
        SkipElement(ref er);

        var eDto = new XmlScalarElement("dto");
        var expectedDto = new DateTimeOffset(2026, 4, 5, 12, 30, 45, TimeSpan.FromHours(2));
        er.TryReadDateTimeOffsetElement(eDto, out DateTimeOffset dtov).ShouldBeTrue(); dtov.ShouldBe(expectedDto);
        er.TryReadDateTimeOffsetElement(eDto, out dtov).ShouldBeTrue(); dtov.ShouldBe(expectedDto);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDateTimeOffsetElement(eDto, out DateTimeOffset v); v.ShouldBe(default(DateTimeOffset)); return ok; });
        SkipElement(ref er);
        AssertRollback(ref er, (ref Utf8XmlReader r) => { bool ok = r.TryReadDateTimeOffsetElement(eDto, out DateTimeOffset v); v.ShouldBe(default(DateTimeOffset)); return ok; });
        SkipElement(ref er);

        static void VerifyScalarValues(Utf8XmlReader reader)
        {
            var expectedGuid = new Guid("01234567-89ab-cdef-0123-456789abcdef");
            var expectedDt = new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc);
            var expectedDto = new DateTimeOffset(2026, 4, 5, 12, 30, 45, TimeSpan.FromHours(2));
            var expectedTs = new TimeSpan(1, 2, 3);
            string currentElem = "";
            while (reader.Read())
            {
                if (reader.TokenType == XmlTokenType.StartElement)
                    currentElem = reader.GetName();
                else if (reader.TokenType == XmlTokenType.Text)
                {
                    switch (currentElem)
                    {
                        case "i" or "ie" or "io" or "io512":
                            reader.GetInt32().ShouldBe(-42);
                            break;
                        case "l" or "le":
                            reader.GetInt64().ShouldBe(9876543210123L);
                            break;
                        case "b" or "be":
                            reader.GetBoolean().ShouldBeTrue();
                            break;
                        case "d" or "de":
                            reader.GetDouble().ShouldBe(3.5d);
                            break;
                        case "m" or "me":
                            reader.GetDecimal().ShouldBe(123.45m);
                            break;
                        case "g" or "ge":
                            reader.GetGuid().ShouldBe(expectedGuid);
                            break;
                        case "dt" or "dte":
                            reader.GetDateTime().ShouldBe(expectedDt);
                            break;
                        case "dto" or "dtoe":
                            reader.GetDateTimeOffset().ShouldBe(expectedDto);
                            break;
                        case "ts" or "tse" or "tso":
                            reader.GetTimeSpan().ShouldBe(expectedTs);
                            break;
                    }
                }
            }
        }

        static void AssertRollback(ref Utf8XmlReader reader, ReaderPredicate predicate)
        {
            long before = reader.BytesConsumed;
            predicate(ref reader).ShouldBeFalse();
            reader.BytesConsumed.ShouldBe(before);
        }

        static void SkipElement(ref Utf8XmlReader reader)
        {
            reader.Read().ShouldBeTrue();
            reader.TokenType.ShouldBe(XmlTokenType.StartElement);
            reader.TrySkip().ShouldBeTrue();
            reader.TokenType.ShouldBe(XmlTokenType.EndElement);
        }
    }

    private delegate bool ReaderPredicate(ref Utf8XmlReader reader);
}
