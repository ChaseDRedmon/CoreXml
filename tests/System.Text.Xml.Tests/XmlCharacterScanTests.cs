using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Intrinsics;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlCharacterScanTests
{
    // Call the fixed-width operations directly. .NET can execute them on narrower
    // hardware, so wide lanes remain covered even when normal dispatch skips them.
    private static int ValidLength(ReadOnlySpan<ushort> block) => block.Length switch
    {
        4 => XmlCharacterScan.ValidLength(Vector64.Create(block)),
        8 => XmlCharacterScan.ValidLength(Vector128.Create(block)),
        16 => XmlCharacterScan.ValidLength(Vector256.Create(block)),
        32 => XmlCharacterScan.ValidLength(Vector512.Create(block)),
        _ => throw new ArgumentOutOfRangeException(nameof(block)),
    };

    private static long Adjustment(ReadOnlySpan<byte> block) => block.Length switch
    {
        8 => XmlCharacterScan.Utf16Adjustment(Vector64.Create(block)),
        16 => XmlCharacterScan.Utf16Adjustment(Vector128.Create(block)),
        32 => XmlCharacterScan.Utf16Adjustment(Vector256.Create(block)),
        64 => XmlCharacterScan.Utf16Adjustment(Vector512.Create(block)),
        _ => throw new ArgumentOutOfRangeException(nameof(block)),
    };

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void SingleUnits_OnlyFinalHighSurrogatesMayRemainPending(int width)
    {
        Span<ushort> block = stackalloc ushort[width];
        block.Fill('x');
        for (int code = 0; code <= ushort.MaxValue; code++)
        {
            int lane = code % width;
            block[lane] = (ushort)code;
            int expected = XmlConvert.IsXmlChar((char)code) ? width :
                lane == width - 1 && char.IsHighSurrogate((char)code) ? width - 1 : 0;
            Assert.Equal(expected, ValidLength(block));
            block[lane] = 'x';
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void AdjacentSurrogates_MustMatchAtEveryLane(int width)
    {
        Span<ushort> block = stackalloc ushort[width];
        for (int start = 0; start < width - 1; start++)
        {
            block.Fill('\t');
            block[start] = 0xDBFF;
            block[start + 1] = 0xDC00;
            Assert.Equal(width, ValidLength(block));
            block[start + 1] = 0xD800;
            Assert.Equal(0, ValidLength(block));
            block[start] = 0xDFFF;
            Assert.Equal(0, ValidLength(block));
        }

        for (int i = 0; i < width; i += 2)
        {
            block[i] = 0xD800;
            block[i + 1] = 0xDFFF;
        }
        Assert.Equal(width, ValidLength(block));
        block[width - 1] = 0xFFFE;
        Assert.Equal(0, ValidLength(block));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void Utf8Blocks_SplitScalarsCountExactlyOnce(int width)
    {
        const string unit = "x\u0080\u07FF\u0800\uD7FF\uE000\uFFFD\U00010000\U0010FFFF";
        string body = string.Concat(Enumerable.Repeat(unit, 8));
        for (int shift = 0; shift < width; shift++)
        {
            string value = new string('x', shift) + body;
            int pad = (width - Encoding.UTF8.GetByteCount(value) % width) % width;
            value += new string('x', pad);
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            long chars = bytes.Length;
            for (int i = 0; i < bytes.Length; i += width)
                chars += Adjustment(bytes.AsSpan(i, width));
            Assert.Equal((long)value.Length, chars);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PipeReader_ExactUtf16QuotaIncludesMixedWidthsAndScalarTail(bool withBom)
    {
        string value = string.Concat(Enumerable.Repeat("Ω\U0001F600漢", 11)) + "abcdefg";
        string xml = "<String>" + value + "</String>";
        byte[] bytes = Encoding.UTF8.GetBytes(withBom ? "\uFEFF" + xml : xml);
        // 123 UTF-8 bytes after the BOM exercise 64 + 32 + 16 + 8 + 3 where available.
        Assert.Equal(withBom ? 126 : 123, bytes.Length);

        async Task<string?> Read(int limit)
        {
            var reader = PipeReader.Create(new ReadOnlySequence<byte>(bytes));
            try
            {
                var options = new XmlSerializerOptions { MaxCharactersInDocument = limit };
                return await XmlSerializer.DeserializeAsync<string>(reader, options);
            }
            finally
            {
                await reader.CompleteAsync();
            }
        }

        Assert.Equal(value, await Read(xml.Length));
        await Assert.ThrowsAsync<XmlProcessingException>(() => Read(xml.Length - 1));
    }

    [Fact]
    public async Task PipeReader_Utf16QuotaBoundarySweep_MatchesExactLengthAcross0To136BytesAndSegments()
    {
        // Sweep UTF-8 payload byte lengths 0..136 across Vector64/128/256/512 width boundaries
        // (Count - 1, Count, Count + 1) using mixed 1/2/3/4-byte UTF-8 scalars, both single-segment
        // and multi-segment (splitting across UTF-8 multibyte boundaries).
        const string pattern = "aΩ漢\U0001F600"; // 1 + 2 + 3 + 4 = 10 UTF-8 bytes, 5 UTF-16 chars
        for (int targetPayloadBytes = 0; targetPayloadBytes <= 136; targetPayloadBytes++)
        {
            var sb = new StringBuilder();
            int byteCount = 0;
            while (byteCount + 10 <= targetPayloadBytes)
            {
                sb.Append(pattern);
                byteCount += 10;
            }
            if (targetPayloadBytes - byteCount >= 4)
            {
                sb.Append("\U0001F600");
                byteCount += 4;
            }
            if (targetPayloadBytes - byteCount >= 3)
            {
                sb.Append('漢');
                byteCount += 3;
            }
            if (targetPayloadBytes - byteCount >= 2)
            {
                sb.Append('Ω');
                byteCount += 2;
            }
            while (byteCount < targetPayloadBytes)
            {
                sb.Append('z');
                byteCount++;
            }

            string payload = sb.ToString();
            Assert.Equal(targetPayloadBytes, Encoding.UTF8.GetByteCount(payload));
            string xml = "<String>" + payload + "</String>";
            byte[] bytes = Encoding.UTF8.GetBytes(xml);

            // Single-segment check at exact limit and limit - 1.
            await VerifyQuotaAsync(new ReadOnlySequence<byte>(bytes), payload, xml.Length);

            // Multi-segment check at representative width boundaries, splitting across chunk edges.
            if (targetPayloadBytes is 0 or 7 or 8 or 9 or 15 or 16 or 17 or 31 or 32 or 33 or 63 or 64 or 65 or 127 or 128 or 129 or 136)
            {
                int split = Math.Max(1, bytes.Length / 2);
                ReadOnlySequence<byte> segmented = CreateMultiSegmentSequence(bytes, split, Math.Max(1, split / 2));
                await VerifyQuotaAsync(segmented, payload, xml.Length);
            }
        }

        static async Task VerifyQuotaAsync(ReadOnlySequence<byte> seq, string expectedPayload, int exactLimit)
        {
            var okReader = PipeReader.Create(seq);
            try
            {
                string? result = await XmlSerializer.DeserializeAsync<string>(
                    okReader, new XmlSerializerOptions { MaxCharactersInDocument = exactLimit });
                Assert.Equal(expectedPayload, result);
            }
            finally
            {
                await okReader.CompleteAsync();
            }

            var failReader = PipeReader.Create(seq);
            try
            {
                await Assert.ThrowsAsync<XmlProcessingException>(() =>
                    XmlSerializer.DeserializeAsync<string>(
                        failReader, new XmlSerializerOptions { MaxCharactersInDocument = exactLimit - 1 }).AsTask());
            }
            finally
            {
                await failReader.CompleteAsync();
            }
        }

        static ReadOnlySequence<byte> CreateMultiSegmentSequence(byte[] data, int splitA, int splitB)
        {
            if (data.Length <= 2)
                return new ReadOnlySequence<byte>(data);

            int p1 = Math.Clamp(splitB, 1, data.Length - 2);
            int p2 = Math.Clamp(splitA, p1 + 1, data.Length - 1);
            var first = new ChunkSegment(data.AsMemory(0, p1));
            var second = first.Append(data.AsMemory(p1, p2 - p1));
            var third = second.Append(data.AsMemory(p2));
            return new ReadOnlySequence<byte>(first, 0, third, third.Memory.Length);
        }
    }

    private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
    {
        public ChunkSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ChunkSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ChunkSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void WriterSlices_PreserveFirstErrorBeforeCommittingText(int width)
    {
        string prefix = string.Concat(Enumerable.Repeat("\t" + new string('a', width - 2) + "\U0001F600", 32));
        string valid = prefix + "\uE000\uFFFD";
        Assert.Equal(Encoding.UTF8.GetBytes(valid), XmlEncodedText.EncodeText(valid).EncodedUtf8Bytes.ToArray());
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink);
        writer.StartElement("e");
        string source = "\uDC00" + valid + "\uD800";
        writer.Text(source, 1, valid.Length);
        writer.EndElement();
        writer.Complete();
        Assert.Equal($"<e>{valid}</e>", Encoding.UTF8.GetString(sink.WrittenSpan));

        foreach (string invalid in new[] { "\uD800x\uFFFF", "\uFFFF\uDC00", "\uDC00", "\u001F" })
        {
            string text = prefix + invalid;
            var expected = Assert.Throws<ArgumentException>(() => Utf8XmlWriter.ValidateCharacters(text));
            writer.Reset();
            writer.StartElement("e");
            int before = sink.WrittenCount;
            var actual = Assert.Throws<ArgumentException>(() => writer.Text(text));
            Assert.Equal(expected.Message, actual.Message);
            Assert.Equal(expected.ParamName, actual.ParamName);
            Assert.Equal(before, sink.WrittenCount);
            var encoded = Assert.Throws<ArgumentException>(() => XmlEncodedText.EncodeAttributeValue(text));
            Assert.Equal(expected.Message, encoded.Message);
            Assert.Equal(expected.ParamName, encoded.ParamName);
        }
    }

    [Fact]
    public void ReaderValidation_RejectsInvalidSuffixesAfterWholePairs()
    {
        for (int lane = 0; lane < 96; lane++)
        {
            string prefix = new string('a', lane) + "\U00010000\U0010FFFF";
            string suffix = new string('b', 96);
            Assert.True(Utf8XmlPrimitives.HasOnlyValidXmlChars(prefix + "\t\r\n\uE000" + suffix));
            foreach (char invalid in "\u0000\u001F\uD800\uDC00\uFFFE\uFFFF")
                Assert.False(Utf8XmlPrimitives.HasOnlyValidXmlChars(prefix + invalid + suffix));
        }
    }
}
