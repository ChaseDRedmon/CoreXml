using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenReferenceCarryTests
{
    private const int Zeros = 65536;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Long_numeric_and_named_references_reset_across_all_transports(bool attribute)
    {
        string references = "&amp;&lt;&gt;&apos;&quot;&#" + new string('0', Zeros) +
            "128512;&#x" + new string('0', Zeros) + "1F600;&#65;&amp;&#x42;";
        byte[] bytes = Encoding.UTF8.GetBytes(Xml(references, attribute));
        R.Token[] expected = Expected("&<>'\"😀😀A&B", attribute);
        foreach (int chunk in new[] { 1, 7, 4096, bytes.Length })
        {
            var reader = new R();
            var actual = new List<R.Token>();
            for (int offset = 0; offset < bytes.Length; offset += chunk)
            {
                int length = Math.Min(chunk, bytes.Length - offset);
                actual.AddRange(reader.Feed(bytes.AsSpan(offset, length), offset + length == bytes.Length, out int consumed));
                Assert.Equal(length, consumed);
            }
            Assert.Equal(expected, actual.ToArray());
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        }
        foreach (int split in new[] { 0, 4, Zeros / 2, Zeros + 9, bytes.Length - 1, bytes.Length })
        {
            var sequence = Sequence(bytes, split);
            Assert.Equal(expected, new R().Feed(sequence, true, out var consumed));
            Assert.Equal(sequence.End, consumed);
        }
        using var stream = new AsyncChunks(bytes);
        using var adapter = new Utf8XmlStreamReader(stream, 257);
        var streamed = new List<R.Token>();
        while (await adapter.ReadAsync() is { } batch) streamed.AddRange(batch);
        Assert.Equal(expected, streamed.ToArray());
        int calls = stream.Calls;
        Assert.Null(await adapter.ReadAsync());
        Assert.Equal(calls, stream.Calls);
    }

    [Theory]
    [InlineData("ampSuffix")]
    [InlineData("AMP")]
    [InlineData("Amp")]
    [InlineData("ltx")]
    [InlineData("gtx")]
    [InlineData("aposx")]
    [InlineData("quotx")]
    [InlineData("unknown")]
    [InlineData("#999999999999999999999999999999")]
    [InlineData("#12z")]
    [InlineData("#x1G")]
    [InlineData("#X41")]
    [InlineData("#")]
    [InlineData("#x")]
    [InlineData("#0")]
    [InlineData("#xD800")]
    public void Invalid_ASCII_reference_is_delayed_until_semicolon_at_every_split(string body)
    {
        foreach (bool attribute in new[] { false, true })
        {
            byte[] prefix = Encoding.UTF8.GetBytes((attribute ? "<r a='&" : "<r>&") + body);
            for (int split = 0; split <= prefix.Length; split++)
            {
                var reader = new R();
                Assert.Null(Xunit.Record.Exception(() => reader.Feed(prefix.AsSpan(0, split), false, out _)));
                Assert.Null(Xunit.Record.Exception(() => reader.Feed(prefix.AsSpan(split), false, out _)));
                int consumed = -1;
                Assert.Throws<FormatException>(() => reader.Feed(";ignored"u8, false, out consumed));
                Assert.Equal(1, consumed);
                Sticky(reader);
            }
            FailureAtEverySplit(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(prefix) + ";ignored"), prefix.Length + 1);
        }
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\t")]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("é")]
    [InlineData("😀")]
    public void Whitespace_and_nonASCII_fail_before_semicolon(string invalid)
    {
        foreach (string start in new[] { "<r>&amp", "<r a='&amp" })
        {
            byte[] detecting = Encoding.UTF8.GetBytes(start + invalid);
            FailureAtEverySplit(Encoding.UTF8.GetBytes(start + invalid + "still-no-semicolon"), detecting.Length);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Quota_precedes_reference_error(bool documentQuota)
    {
        byte[] bytes = "<r>&unknown;"u8.ToArray();
        var limits = documentQuota ? new R.Limits(MaxDocumentBytes: bytes.Length - 1) :
            new R.Limits(MaxTokenScalars: "&unknown".Length);
        for (int split = 0; split < bytes.Length; split++)
        {
            var reader = new R(limits);
            reader.Feed(bytes.AsSpan(0, split), false, out _);
            int consumed = -1;
            var error = Assert.Throws<R.PolicyException>(() => reader.Feed(bytes.AsSpan(split), false, out consumed));
            Assert.Equal(R.FailureKind.ResourceLimit, error.Kind);
            Assert.Equal(bytes.Length - split, consumed);
            Sticky(reader);
        }
    }

    [Theory]
    [InlineData("<r>&amp")]
    [InlineData("<r a='&#x000")]
    [InlineData("<r>&#999999999999999999999")]
    public void Unterminated_reference_EOF_consumes_all_input_and_is_sticky(string xml)
    {
        FailureAtEverySplit(Encoding.UTF8.GetBytes(xml), Encoding.UTF8.GetByteCount(xml));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Single_final_feed_reference_storage_has_bounded_allocation_growth(bool attribute)
    {
        // Inputs and expected output are outside measurement; both parses emit identical events.
        byte[] shortInput = Encoding.UTF8.GetBytes(Xml("&#x1F600;", attribute));
        byte[] longInput = Encoding.UTF8.GetBytes(Xml("&#x" + new string('0', Zeros) + "1F600;", attribute));
        R.Token[] expected = Expected("😀", attribute);
        for (int i = 0; i < 8; i++)
        {
            Measure(shortInput, expected);
            Measure(longInput, expected);
        }
        long shortBytes = long.MaxValue, longBytes = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            shortBytes = Math.Min(shortBytes, Measure(shortInput, expected));
            longBytes = Math.Min(longBytes, Measure(longInput, expected));
        }
        // Generous fixed slack, but far below one UTF-16 copy of the long spelling.
        Assert.True(longBytes <= shortBytes + 16384, $"Short: {shortBytes}; long: {longBytes}");
    }

    private static long Measure(byte[] bytes, R.Token[] expected)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = new R().Feed(bytes, true, out int consumed);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(bytes.Length, consumed);
        Assert.Equal(expected, result);
        return allocated;
    }

    private static void FailureAtEverySplit(byte[] bytes, int detectingOffset)
    {
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R();
            int first = -1, second = -1;
            Assert.Throws<FormatException>(() =>
            {
                reader.Feed(bytes.AsSpan(0, split), false, out first);
                reader.Feed(bytes.AsSpan(split), true, out second);
            });
            if (split >= detectingOffset && detectingOffset != bytes.Length)
                Assert.Equal(detectingOffset, first);
            else
                Assert.Equal(detectingOffset - split, second);
            Sticky(reader);
            var sequence = Sequence(bytes, split);
            reader = new R();
            SequencePosition position = default;
            Assert.Throws<FormatException>(() => reader.Feed(sequence, true, out position));
            Assert.Equal((long)detectingOffset, sequence.Slice(0, position).Length);
            Sticky(reader);
        }
    }

    private static void Sticky(R reader) =>
        Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));

    private static string Xml(string value, bool attribute) => attribute ? $"<r a='{value}'/>" : $"<r>{value}</r>";
    private static R.Token[] Expected(string value, bool attribute) => new[]
    {
        new R.Token(R.TokenKind.StartElement, "r", ""),
        new R.Token(attribute ? R.TokenKind.Attribute : R.TokenKind.Text, attribute ? "a" : "", value),
        new R.Token(R.TokenKind.EndElement, "r", "")
    };

    private static ReadOnlySequence<byte> Sequence(byte[] bytes, int split)
    {
        var first = new Segment(bytes.AsMemory(0, split));
        var last = first.Add(bytes.AsMemory(split));
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
        public Segment Add(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    private sealed class AsyncChunks(byte[] bytes) : Stream
    {
        private int offset;
        public int Calls { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous read");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            int count = Math.Min(Math.Min(buffer.Length, 113), bytes.Length - offset);
            bytes.AsMemory(offset, count).CopyTo(buffer);
            offset += count;
            return ValueTask.FromResult(count);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
