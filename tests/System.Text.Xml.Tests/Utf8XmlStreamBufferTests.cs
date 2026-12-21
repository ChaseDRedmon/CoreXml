using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8XmlStreamBufferTests
{
    private sealed class ChunkedReadStream(byte[] data, int maxChunkBytes) : Stream
    {
        private int _pos;
        public bool Disposed { get; private set; }
        public int ReadCalls { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;

            int toCopy = Math.Min(remaining, Math.Min(count, maxChunkBytes));
            data.AsSpan(_pos, toCopy).CopyTo(buffer.AsSpan(offset, toCopy));
            _pos += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class WriteOnlyStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        private Segment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public static ReadOnlySequence<byte> Create(params byte[][] chunks)
        {
            if (chunks.Length == 0)
                return ReadOnlySequence<byte>.Empty;

            Segment first = new(chunks[0]);
            Segment current = first;
            for (int i = 1; i < chunks.Length; i++)
            {
                var next = new Segment(chunks[i]);
                current.SetNext(next, current.RunningIndex + current.Memory.Length);
                current = next;
            }

            return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
        }

        private void SetNext(Segment next, long runningIndex)
        {
            Next = next;
            next.RunningIndex = runningIndex;
        }
    }

    [Fact]
    public void Constructor_ValidatesArguments()
    {
        using var stream = new MemoryStream();
        using var writeOnly = new WriteOnlyStream();

        Assert.Throws<ArgumentNullException>(() => new Utf8XmlStreamBuffer(null!));
        Assert.Throws<ArgumentException>(() => new Utf8XmlStreamBuffer(writeOnly));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, initialBufferSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, initialBufferSize: -4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, maxBufferBytes: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, maxBufferBytes: -1));
    }

    [Fact]
    public void EmptyStream_ReportsEofWithoutLimitReached()
    {
        using var stream = new ChunkedReadStream([], maxChunkBytes: 16);
        using var buffer = new Utf8XmlStreamBuffer(stream, initialBufferSize: 32, maxBufferBytes: 128);

        Assert.False(buffer.IsEndOfStream);
        Assert.False(buffer.IsBufferLimitReached);
        Assert.Equal(0L, buffer.BytesRead);
        Assert.True(buffer.Buffer.IsEmpty);

        Assert.False(buffer.TryFill());
        Assert.True(buffer.IsEndOfStream);
        Assert.False(buffer.IsBufferLimitReached);
        Assert.Equal(0L, buffer.BytesRead);
        Assert.True(buffer.Buffer.IsEmpty);

        // Repeated calls after EOF remain false.
        Assert.False(buffer.TryFill());
        Assert.True(buffer.IsEndOfStream);
    }

    [Fact]
    public void LeaveOpen_And_DisposeGuards()
    {
        var openStream = new ChunkedReadStream("abc"u8.ToArray(), maxChunkBytes: 3);
        using (var buf = new Utf8XmlStreamBuffer(openStream, initialBufferSize: 16, maxBufferBytes: 32, leaveOpen: true))
        {
            Assert.True(buf.TryFill());
            Assert.Equal("abc"u8.ToArray(), buf.Buffer.ToArray());
        }
        Assert.False(openStream.Disposed);
        openStream.Dispose();

        var ownedStream = new ChunkedReadStream("xyz"u8.ToArray(), maxChunkBytes: 3);
        var ownedBuf = new Utf8XmlStreamBuffer(ownedStream, initialBufferSize: 16, maxBufferBytes: 32, leaveOpen: false);
        ownedBuf.Dispose();
        ownedBuf.Dispose(); // idempotent
        Assert.True(ownedStream.Disposed);

        Assert.Throws<ObjectDisposedException>(() => _ = ownedBuf.Buffer.Length);
        Assert.Throws<ObjectDisposedException>(() => _ = ownedBuf.BufferOffset);
        Assert.Throws<ObjectDisposedException>(() => _ = ownedBuf.BufferCapacity);
        Assert.Throws<ObjectDisposedException>(() => _ = ownedBuf.GetRetainedSlice(0, 0).Length);
        Assert.Throws<ObjectDisposedException>(() => ownedBuf.Advance(0));
        Assert.Throws<ObjectDisposedException>(() => ownedBuf.TryFill());
        Assert.Throws<ObjectDisposedException>(() => ownedBuf.TryFill(1));
    }

    [Fact]
    public void TryFill_MinBytes_SingleReadVsFillTarget_And_ArgumentValidation()
    {
        byte[] payload = new byte[40];
        Array.Fill(payload, (byte)'x');

        using var stream1 = new ChunkedReadStream(payload, maxChunkBytes: 5);
        using var buf1 = new Utf8XmlStreamBuffer(stream1, initialBufferSize: 32, maxBufferBytes: 64);
        Assert.Throws<ArgumentOutOfRangeException>(() => buf1.TryFill(-1));
        Assert.True(buf1.TryFill()); // minBytes == 0 -> single Read call
        Assert.Equal(1, stream1.ReadCalls);
        Assert.Equal(5, buf1.Buffer.Length);

        using var stream2 = new ChunkedReadStream(payload, maxChunkBytes: 5);
        using var buf2 = new Utf8XmlStreamBuffer(stream2, initialBufferSize: 32, maxBufferBytes: 64);
        Assert.True(buf2.TryFill(minBytes: 18));
        Assert.Equal(4, stream2.ReadCalls);
        Assert.Equal(20, buf2.Buffer.Length);
        Assert.Equal(20L, buf2.BytesRead);

        Assert.True(buf2.TryFill(minBytes: int.MaxValue));
        Assert.Equal(32, buf2.Buffer.Length);
        Assert.False(buf2.IsEndOfStream);
    }

    [Fact]
    public void Compaction_Growth_And_ExactNonPowerOfTwoMaxBufferBytes()
    {
        // Non-power-of-two cap smaller than ArrayPool's rounded bucket size (32 vs 24).
        byte[] data = Encoding.ASCII.GetBytes("<root>" + new string('a', 40) + "</root>");
        using var stream = new ChunkedReadStream(data, maxChunkBytes: 7);
        using var buffer = new Utf8XmlStreamBuffer(stream, initialBufferSize: 10, maxBufferBytes: 24);

        Assert.Equal(24, buffer.MaxBufferBytes);
        Assert.True(buffer.TryFill(int.MaxValue));
        Assert.Equal(16, buffer.BufferCapacity); // ArrayPool bucket for 10
        Assert.Equal(16, buffer.Buffer.Length);

        // Advance partially and verify retained slice survives until next TryFill.
        int start = buffer.BufferOffset + 1;
        buffer.Advance(6);
        Assert.Equal(6, buffer.BufferOffset);
        Assert.Equal(10, buffer.Buffer.Length);
        Assert.Equal("root"u8.ToArray(), buffer.GetRetainedSlice(start, 4).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Advance(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Advance(11));

        // Next fill compacts 10 bytes to offset 0 and reads up to capacity (16).
        Assert.True(buffer.TryFill(int.MaxValue));
        Assert.Equal(0, buffer.BufferOffset);
        Assert.Equal(16, buffer.Buffer.Length);
        Assert.Equal(data[6..22], buffer.Buffer.ToArray());

        // Full buffer grows up to exact maxBufferBytes (24), not ArrayPool's 32 bucket.
        Assert.True(buffer.TryFill(int.MaxValue));
        Assert.Equal(24, buffer.BufferCapacity);
        Assert.Equal(24, buffer.Buffer.Length);
        Assert.False(buffer.IsBufferLimitReached);

        // Filling again at maxBufferBytes reports IsBufferLimitReached without EOF.
        Assert.False(buffer.TryFill());
        Assert.True(buffer.IsBufferLimitReached);
        Assert.False(buffer.IsEndOfStream);
    }

    private sealed class TrackingArrayPool : ArrayPool<byte>
    {
        private readonly ArrayPool<byte> _inner = Create(maxArrayLength: 64 * 1024, maxArraysPerBucket: 8);
        public List<(byte[] Buffer, bool ClearArray)> Returns { get; } = [];

        public override byte[] Rent(int minimumLength) => _inner.Rent(minimumLength);

        public override void Return(byte[] array, bool clearArray = false)
        {
            _inner.Return(array, clearArray);
            Returns.Add((array, clearArray));
        }
    }

    [Fact]
    public void ZeroBuffersOnDispose_ClearsRentedBufferOnReturn()
    {
        const int initialSize = 1024;
        const int maxSize = 2048;
        byte[] payload = new byte[maxSize];
        Array.Fill(payload, (byte)'S');

        var zeroingPool = new TrackingArrayPool();
        using (var stream = new MemoryStream(payload, writable: false))
        using (var buffer = new Utf8XmlStreamBuffer(stream, zeroingPool, initialBufferSize: initialSize, maxBufferBytes: maxSize, zeroBuffersOnDispose: true))
        {
            Assert.True(buffer.ZeroBuffersOnDispose);
            Assert.True(buffer.TryFill(initialSize));
            Assert.Equal((byte)'S', buffer.Buffer[0]);
            Assert.Equal((byte)'S', buffer.Buffer[^1]);

            // Trigger buffer growth so the replaced initial buffer is returned with clearArray: true.
            Assert.True(buffer.TryFill(maxSize));
            Assert.Equal(maxSize, buffer.Buffer.Length);
        }

        Assert.Equal(2, zeroingPool.Returns.Count);
        foreach ((byte[] returned, bool clearArray) in zeroingPool.Returns)
        {
            Assert.True(clearArray);
            Assert.Equal(-1, returned.AsSpan().IndexOfAnyExcept((byte)0));
        }

        // Verify zeroBuffersOnDispose: false passes clearArray: false on return.
        var nonZeroingPool = new TrackingArrayPool();
        using (var stream = new MemoryStream(payload, writable: false))
        using (var buffer = new Utf8XmlStreamBuffer(stream, nonZeroingPool, initialBufferSize: initialSize, maxBufferBytes: initialSize, zeroBuffersOnDispose: false))
        {
            Assert.False(buffer.ZeroBuffersOnDispose);
            Assert.True(buffer.TryFill(initialSize));
        }

        Assert.Single(nonZeroingPool.Returns);
        Assert.False(nonZeroingPool.Returns[0].ClearArray);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(13)]
    public void SplitTokenBoundaryCuts_WithUtf8XmlStreamBufferAndRangeHelpers_MatchFullParse(int chunkSize)
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<ns:root xmlns:ns=\"urn:test\" attr=\"a &amp; b\">" +
            "<!-- comment -->" +
            "<?pi data?>" +
            "<ns:item id=\"42\">h\u00e9llo <![CDATA[<>]]>&lt;world&gt;</ns:item>" +
            "<empty/>" +
            "<ns:emptyAttr x=\"1\"/>" +
            "</ns:root>";

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        var expected = CollectTokens(utf8);

        using var stream = new ChunkedReadStream(utf8, chunkSize);
        using var buffer = new Utf8XmlStreamBuffer(stream, initialBufferSize: 8, maxBufferBytes: 4096);
        var state = new Utf8XmlReaderState(new Utf8XmlReaderOptions());
        var actual = new List<(XmlTokenType Type, string Name, string Prefix, string Local, string Value, bool Empty)>();

        while (true)
        {
            if (buffer.Buffer.IsEmpty && !buffer.IsEndOfStream)
                buffer.TryFill();
            if (buffer.Buffer.IsEmpty && buffer.IsEndOfStream)
                break;

            var reader = new Utf8XmlReader(buffer.Buffer, buffer.IsEndOfStream, state);
            if (reader.Read())
            {
                int tokenBase = buffer.BufferOffset;
                bool isSyntheticEnd = reader.TokenType == XmlTokenType.EndElement && reader.IsEmptyElement;

                string name;
                string prefix;
                string local;
                if (isSyntheticEnd)
                {
                    Assert.False(reader.TryGetNameRange(out int ns, out int nl));
                    Assert.Equal((0, 0), (ns, nl));
                    Assert.False(reader.TryGetPrefixRange(out int ps, out int pl));
                    Assert.Equal((0, 0), (ps, pl));
                    Assert.False(reader.TryGetLocalNameRange(out int ls, out int ll));
                    Assert.Equal((0, 0), (ls, ll));
                    name = reader.GetName();
                    prefix = reader.GetPrefix();
                    local = reader.GetLocalName();
                }
                else
                {
                    Assert.True(reader.TryGetNameRange(out int ns, out int nl));
                    Assert.True(reader.TryGetPrefixRange(out int ps, out int pl));
                    Assert.True(reader.TryGetLocalNameRange(out int ls, out int ll));
                    name = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + ns, nl));
                    prefix = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + ps, pl));
                    local = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + ls, ll));
                }

                Assert.True(reader.TryGetValueRange(out int vs, out int vl));
                string value = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + vs, vl));

                actual.Add((reader.TokenType, name, prefix, local, value, reader.IsEmptyElement));
                state = reader.CurrentState;
                buffer.Advance((int)reader.BytesConsumed);
                continue;
            }

            int partial = (int)reader.BytesConsumed;
            if (partial > 0)
            {
                state = reader.CurrentState;
                buffer.Advance(partial);
            }

            if (buffer.IsEndOfStream)
                break;

            Assert.True(buffer.TryFill());
        }

        Assert.Equal(expected, CoalesceText(actual));
    }

    [Fact]
    public void TryGetRanges_AllTokenTypes_Bom_SingleAndMultiSegmentSequences()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] body = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?>\n" +
            "<p:r a=\"1\" p:b=\"2\">hi<![CDATA[cd]]><!--c--><?t d?><?bare?><e/><p:f g=\"3\"/></p:r>");
        byte[] doc = [.. bom, .. body];

        // Span input with UTF-8 BOM.
        var spanReader = new Utf8XmlReader(doc);
        int tokenCount = 0;
        while (spanReader.Read())
        {
            tokenCount++;
            if (spanReader.TokenType == XmlTokenType.EndElement && spanReader.IsEmptyElement)
            {
                Assert.False(spanReader.TryGetNameRange(out int ns, out int nl));
                Assert.False(spanReader.TryGetPrefixRange(out int ps, out int pl));
                Assert.False(spanReader.TryGetLocalNameRange(out int ls, out int ll));
                Assert.Equal((0, 0, 0, 0, 0, 0), (ns, nl, ps, pl, ls, ll));
            }
            else
            {
                Assert.True(spanReader.TryGetNameRange(out int ns, out int nl));
                Assert.True(doc.AsSpan(ns, nl).SequenceEqual(spanReader.NameSpan));
                Assert.True(spanReader.TryGetPrefixRange(out int ps, out int pl));
                Assert.True(doc.AsSpan(ps, pl).SequenceEqual(spanReader.PrefixSpan));
                Assert.True(spanReader.TryGetLocalNameRange(out int ls, out int ll));
                Assert.True(doc.AsSpan(ls, ll).SequenceEqual(spanReader.LocalNameSpan));
            }

            Assert.True(spanReader.TryGetValueRange(out int vs, out int vl));
            Assert.True(doc.AsSpan(vs, vl).SequenceEqual(spanReader.ValueSpan));
        }
        Assert.True(tokenCount > 10);

        // Single-segment ReadOnlySequence returns true.
        var singleSeq = new ReadOnlySequence<byte>(doc);
        var singleReader = new Utf8XmlReader(singleSeq);
        Assert.True(singleReader.Read());
        Assert.True(singleReader.TryGetNameRange(out int sn, out int snl));
        Assert.Equal("xml"u8.ToArray(), doc.AsSpan(sn, snl).ToArray());

        // Multi-segment ReadOnlySequence returns false for all 4 range methods.
        int split = doc.Length / 2;
        var multiSeq = Segment.Create(doc[..split], doc[split..]);
        var multiReader = new Utf8XmlReader(multiSeq);
        while (multiReader.Read())
        {
            Assert.False(multiReader.TryGetNameRange(out int ns, out int nl));
            Assert.False(multiReader.TryGetPrefixRange(out int ps, out int pl));
            Assert.False(multiReader.TryGetLocalNameRange(out int ls, out int ll));
            Assert.False(multiReader.TryGetValueRange(out int vs, out int vl));
            Assert.Equal((0, 0, 0, 0, 0, 0, 0, 0), (ns, nl, ps, pl, ls, ll, vs, vl));
        }
    }

    private static List<(XmlTokenType Type, string Name, string Prefix, string Local, string Value, bool Empty)> CollectTokens(byte[] utf8)
    {
        var list = new List<(XmlTokenType, string, string, string, string, bool)>();
        var reader = new Utf8XmlReader(utf8);
        while (reader.Read())
        {
            list.Add((
                reader.TokenType,
                Encoding.UTF8.GetString(reader.NameSpan),
                Encoding.UTF8.GetString(reader.PrefixSpan),
                Encoding.UTF8.GetString(reader.LocalNameSpan),
                Encoding.UTF8.GetString(reader.ValueSpan),
                reader.IsEmptyElement));
        }
        return list;
    }

    private static List<(XmlTokenType Type, string Name, string Prefix, string Local, string Value, bool Empty)> CoalesceText(
        List<(XmlTokenType Type, string Name, string Prefix, string Local, string Value, bool Empty)> tokens)
    {
        var merged = new List<(XmlTokenType, string, string, string, string, bool)>(tokens.Count);
        foreach (var tok in tokens)
        {
            if (tok.Type == XmlTokenType.Text && merged.Count > 0 && merged[^1].Item1 == XmlTokenType.Text)
            {
                var prev = merged[^1];
                merged[^1] = (prev.Item1, prev.Item2, prev.Item3, prev.Item4, prev.Item5 + tok.Value, prev.Item6);
            }
            else
            {
                merged.Add(tok);
            }
        }
        return merged;
    }
}
