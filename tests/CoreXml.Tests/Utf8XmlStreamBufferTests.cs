using System.Buffers;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
    public void Constructor_ValidatesArguments()
    {
        using var stream = new MemoryStream();
        using var writeOnly = new WriteOnlyStream();

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new Utf8XmlStreamBuffer(null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new Utf8XmlStreamBuffer(writeOnly));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, initialBufferSize: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, initialBufferSize: -4));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, maxBufferBytes: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new Utf8XmlStreamBuffer(stream, maxBufferBytes: -1));
    }

    [Test]
    public void EmptyStream_ReportsEofWithoutLimitReached()
    {
        using var stream = new ChunkedReadStream([], maxChunkBytes: 16);
        using var buffer = new Utf8XmlStreamBuffer(stream, initialBufferSize: 32, maxBufferBytes: 128);

        buffer.IsEndOfStream.ShouldBeFalse();
        buffer.IsBufferLimitReached.ShouldBeFalse();
        buffer.BytesRead.ShouldBe(0L);
        buffer.Buffer.IsEmpty.ShouldBeTrue();

        buffer.TryFill().ShouldBeFalse();
        buffer.IsEndOfStream.ShouldBeTrue();
        buffer.IsBufferLimitReached.ShouldBeFalse();
        buffer.BytesRead.ShouldBe(0L);
        buffer.Buffer.IsEmpty.ShouldBeTrue();

        // Repeated calls after EOF remain false.
        buffer.TryFill().ShouldBeFalse();
        buffer.IsEndOfStream.ShouldBeTrue();
    }

    [Test]
    public void LeaveOpen_And_DisposeGuards()
    {
        var openStream = new ChunkedReadStream("abc"u8.ToArray(), maxChunkBytes: 3);
        using (var buf = new Utf8XmlStreamBuffer(openStream, initialBufferSize: 16, maxBufferBytes: 32, leaveOpen: true))
        {
            buf.TryFill().ShouldBeTrue();
            buf.Buffer.ToArray().ShouldBe("abc"u8.ToArray());
        }
        openStream.Disposed.ShouldBeFalse();
        openStream.Dispose();

        var ownedStream = new ChunkedReadStream("xyz"u8.ToArray(), maxChunkBytes: 3);
        var ownedBuf = new Utf8XmlStreamBuffer(ownedStream, initialBufferSize: 16, maxBufferBytes: 32, leaveOpen: false);
        ownedBuf.Dispose();
        ownedBuf.Dispose(); // idempotent
        ownedStream.Disposed.ShouldBeTrue();

        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = ownedBuf.Buffer.Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = ownedBuf.BufferOffset);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = ownedBuf.BufferCapacity);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = ownedBuf.GetRetainedSlice(0, 0).Length);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => ownedBuf.Advance(0));
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => ownedBuf.TryFill());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => ownedBuf.TryFill(1));
    }

    [Test]
    public void TryFill_MinBytes_SingleReadVsFillTarget_And_ArgumentValidation()
    {
        byte[] payload = new byte[40];
        Array.Fill(payload, (byte)'x');

        using var stream1 = new ChunkedReadStream(payload, maxChunkBytes: 5);
        using var buf1 = new Utf8XmlStreamBuffer(stream1, initialBufferSize: 32, maxBufferBytes: 64);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => buf1.TryFill(-1));
        buf1.TryFill().ShouldBeTrue(); // minBytes == 0 -> single Read call
        stream1.ReadCalls.ShouldBe(1);
        buf1.Buffer.Length.ShouldBe(5);

        using var stream2 = new ChunkedReadStream(payload, maxChunkBytes: 5);
        using var buf2 = new Utf8XmlStreamBuffer(stream2, initialBufferSize: 32, maxBufferBytes: 64);
        buf2.TryFill(minBytes: 18).ShouldBeTrue();
        stream2.ReadCalls.ShouldBe(4);
        buf2.Buffer.Length.ShouldBe(20);
        buf2.BytesRead.ShouldBe(20L);

        buf2.TryFill(minBytes: int.MaxValue).ShouldBeTrue();
        buf2.Buffer.Length.ShouldBe(32);
        buf2.IsEndOfStream.ShouldBeFalse();
    }

    [Test]
    public void Compaction_Growth_And_ExactNonPowerOfTwoMaxBufferBytes()
    {
        // Non-power-of-two cap smaller than ArrayPool's rounded bucket size (32 vs 24).
        byte[] data = Encoding.ASCII.GetBytes("<root>" + new string('a', 40) + "</root>");
        using var stream = new ChunkedReadStream(data, maxChunkBytes: 7);
        using var buffer = new Utf8XmlStreamBuffer(stream, initialBufferSize: 10, maxBufferBytes: 24);

        buffer.MaxBufferBytes.ShouldBe(24);
        buffer.TryFill(int.MaxValue).ShouldBeTrue();
        buffer.BufferCapacity.ShouldBe(16); // ArrayPool bucket for 10
        buffer.Buffer.Length.ShouldBe(16);

        // Advance partially and verify retained slice survives until next TryFill.
        int start = buffer.BufferOffset + 1;
        buffer.Advance(6);
        buffer.BufferOffset.ShouldBe(6);
        buffer.Buffer.Length.ShouldBe(10);
        buffer.GetRetainedSlice(start, 4).ToArray().ShouldBe("root"u8.ToArray());
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => buffer.Advance(-1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => buffer.Advance(11));

        // Next fill compacts 10 bytes to offset 0 and reads up to capacity (16).
        buffer.TryFill(int.MaxValue).ShouldBeTrue();
        buffer.BufferOffset.ShouldBe(0);
        buffer.Buffer.Length.ShouldBe(16);
        buffer.Buffer.ToArray().ShouldBe(data[6..22]);

        // Full buffer grows up to exact maxBufferBytes (24), not ArrayPool's 32 bucket.
        buffer.TryFill(int.MaxValue).ShouldBeTrue();
        buffer.BufferCapacity.ShouldBe(24);
        buffer.Buffer.Length.ShouldBe(24);
        buffer.IsBufferLimitReached.ShouldBeFalse();

        // Filling again at maxBufferBytes reports IsBufferLimitReached without EOF.
        buffer.TryFill().ShouldBeFalse();
        buffer.IsBufferLimitReached.ShouldBeTrue();
        buffer.IsEndOfStream.ShouldBeFalse();
    }

    private sealed class TrackingArrayPool : ArrayPool<byte>
    {
        private readonly ArrayPool<byte> _inner = Create(maxArrayLength: 64 * 1024, maxArraysPerBucket: 8);
        public List<(byte[] Buffer, bool ClearArray, bool WasZeroedOnEntry)> Returns { get; } = [];

        public override byte[] Rent(int minimumLength) => _inner.Rent(minimumLength);

        public override void Return(byte[] array, bool clearArray = false)
        {
            bool wasZeroed = array.AsSpan().IndexOfAnyExcept((byte)0) == -1;
            _inner.Return(array, clearArray);
            Returns.Add((array, clearArray, wasZeroed));
        }
    }

    [Test]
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
            buffer.ZeroBuffersOnDispose.ShouldBeTrue();
            buffer.TryFill(initialSize).ShouldBeTrue();
            buffer.Buffer[0].ShouldBe((byte)'S');
            buffer.Buffer[^1].ShouldBe((byte)'S');

            // Trigger buffer growth so the replaced initial buffer is scrubbed via ZeroingArrayPool before Return(..., clearArray: false).
            buffer.TryFill(maxSize).ShouldBeTrue();
            buffer.Buffer.Length.ShouldBe(maxSize);
        }

        zeroingPool.Returns.Count.ShouldBe(2);
        foreach ((byte[] returned, bool clearArray, bool wasZeroedOnEntry) in zeroingPool.Returns)
        {
            // ZeroingArrayPool zeroes via CryptographicOperations.ZeroMemory before calling pool.Return(..., clearArray: false).
            _ = returned;
            wasZeroedOnEntry.ShouldBeTrue();
            clearArray.ShouldBeFalse();
        }

        // Verify zeroBuffersOnDispose: false skips zeroing and passes clearArray: false on return.
        var nonZeroingPool = new TrackingArrayPool();
        using (var stream = new MemoryStream(payload, writable: false))
        using (var buffer = new Utf8XmlStreamBuffer(stream, nonZeroingPool, initialBufferSize: initialSize, maxBufferBytes: initialSize, zeroBuffersOnDispose: false))
        {
            buffer.ZeroBuffersOnDispose.ShouldBeFalse();
            buffer.TryFill(initialSize).ShouldBeTrue();
        }

        nonZeroingPool.Returns.ShouldHaveSingleItem();
        nonZeroingPool.Returns[0].ClearArray.ShouldBeFalse();
        nonZeroingPool.Returns[0].WasZeroedOnEntry.ShouldBeFalse();
    }

    private sealed class ThrowingAfterPrefixStream(byte[] prefix) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos < prefix.Length)
            {
                int n = Math.Min(count, prefix.Length - _pos);
                prefix.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
                _pos += n;
                return n;
            }
            throw new IOException("simulated read fault");
        }
    }

    [Test]
    public void CanaryArrayPool_NonPowerOfTwoCompactionGrowthEofLimitAndMidReadIoException_NeverEmitsStaleTailAndZeroesAllReturns()
    {
        byte[] data = Encoding.ASCII.GetBytes("<doc>SECRET_STREAM_PAYLOAD_0123456789_ABCDEFGH</doc>");
        var pool = new CanaryArrayPool();
        ReadOnlySpan<byte> canaryPrefix = pool.CanaryPattern[..10];

        using (var stream = new ChunkedReadStream(data, maxChunkBytes: 7))
        using (var buffer = new Utf8XmlStreamBuffer(stream, pool, initialBufferSize: 17, maxBufferBytes: 45, zeroBuffersOnDispose: true))
        {
            buffer.TryFill(int.MaxValue).ShouldBeTrue();
            buffer.BufferCapacity.ShouldBe(32); // CanaryArrayPool power-of-two bucket for 17
            buffer.Buffer.Length.ShouldBe(32);
            buffer.Buffer.IndexOf(canaryPrefix).ShouldBe(-1);

            int retainedStart = buffer.BufferOffset + 1;
            buffer.Advance(5); // advance past "<doc>"
            buffer.GetRetainedSlice(retainedStart, 3).ToArray().ShouldBe("doc"u8.ToArray());

            // Compact and fill up to 32 bytes
            buffer.TryFill(int.MaxValue).ShouldBeTrue();
            buffer.BufferOffset.ShouldBe(0);
            buffer.Buffer.Length.ShouldBe(32);
            buffer.Buffer.IndexOf(canaryPrefix).ShouldBe(-1);
            buffer.Buffer.ToArray().ShouldBe(data[5..37]);

            // Grow past 32 up to exact non-power-of-two maxBufferBytes (45 < 64 bucket)
            buffer.TryFill(int.MaxValue).ShouldBeTrue();
            buffer.BufferCapacity.ShouldBe(45);
            buffer.Buffer.Length.ShouldBe(45);
            buffer.Buffer.IndexOf(canaryPrefix).ShouldBe(-1);
            buffer.Buffer.ToArray().ShouldBe(data[5..50]);

            // Cap reached without exposing bucket tail bytes 45..64
            buffer.TryFill().ShouldBeFalse();
            buffer.IsBufferLimitReached.ShouldBeTrue();
            buffer.IsEndOfStream.ShouldBeFalse();

            // Drain remainder to EOF
            buffer.Advance(45);
            buffer.TryFill(int.MaxValue).ShouldBeTrue();
            buffer.Buffer.ToArray().ShouldBe(data[50..]);
            buffer.Buffer.IndexOf(canaryPrefix).ShouldBe(-1);
            buffer.TryFill().ShouldBeFalse();
            buffer.IsEndOfStream.ShouldBeTrue();
        }

        pool.TotalRents.ShouldBe(2);
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);

        // Mid-read IOException must still scrub and return the rented buffer cleanly on Dispose.
        var faultPool = new CanaryArrayPool();
        using (var faultStream = new ThrowingAfterPrefixStream("SECRET_BEFORE_FAULT"u8.ToArray()))
        using (var buffer = new Utf8XmlStreamBuffer(faultStream, faultPool, initialBufferSize: 20, maxBufferBytes: 64, zeroBuffersOnDispose: true))
        {
            buffer.TryFill().ShouldBeTrue();
            buffer.Buffer.ToArray().ShouldBe("SECRET_BEFORE_FAULT"u8.ToArray());
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => buffer.TryFill());
        }

        faultPool.TotalRents.ShouldBe(1);
        faultPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }
    [TestCase(1)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(13)]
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
                    reader.TryGetNameRange(out int ns, out int nl).ShouldBeFalse();
                    ((ns, nl)).ShouldBe((0, 0));
                    reader.TryGetPrefixRange(out int ps, out int pl).ShouldBeFalse();
                    ((ps, pl)).ShouldBe((0, 0));
                    reader.TryGetLocalNameRange(out int ls, out int ll).ShouldBeFalse();
                    ((ls, ll)).ShouldBe((0, 0));
                    name = reader.GetName();
                    prefix = reader.GetPrefix();
                    local = reader.GetLocalName();
                }
                else
                {
                    reader.TryGetNameRange(out int ns, out int nl).ShouldBeTrue();
                    reader.TryGetPrefixRange(out int ps, out int pl).ShouldBeTrue();
                    reader.TryGetLocalNameRange(out int ls, out int ll).ShouldBeTrue();
                    name = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + ns, nl));
                    prefix = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + ps, pl));
                    local = Encoding.UTF8.GetString(buffer.GetRetainedSlice(tokenBase + ls, ll));
                }

                reader.TryGetValueRange(out int vs, out int vl).ShouldBeTrue();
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

            buffer.TryFill().ShouldBeTrue();
        }

        CoalesceText(actual).ShouldBe(expected);
    }

    [Test]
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
                spanReader.TryGetNameRange(out int ns, out int nl).ShouldBeFalse();
                spanReader.TryGetPrefixRange(out int ps, out int pl).ShouldBeFalse();
                spanReader.TryGetLocalNameRange(out int ls, out int ll).ShouldBeFalse();
                ((ns, nl, ps, pl, ls, ll)).ShouldBe((0, 0, 0, 0, 0, 0));
            }
            else
            {
                spanReader.TryGetNameRange(out int ns, out int nl).ShouldBeTrue();
                doc.AsSpan(ns, nl).SequenceEqual(spanReader.NameSpan).ShouldBeTrue();
                spanReader.TryGetPrefixRange(out int ps, out int pl).ShouldBeTrue();
                doc.AsSpan(ps, pl).SequenceEqual(spanReader.PrefixSpan).ShouldBeTrue();
                spanReader.TryGetLocalNameRange(out int ls, out int ll).ShouldBeTrue();
                doc.AsSpan(ls, ll).SequenceEqual(spanReader.LocalNameSpan).ShouldBeTrue();
            }

            spanReader.TryGetValueRange(out int vs, out int vl).ShouldBeTrue();
            doc.AsSpan(vs, vl).SequenceEqual(spanReader.ValueSpan).ShouldBeTrue();
        }
        (tokenCount > 10).ShouldBeTrue();

        // Single-segment ReadOnlySequence returns true.
        var singleSeq = new ReadOnlySequence<byte>(doc);
        var singleReader = new Utf8XmlReader(singleSeq);
        singleReader.Read().ShouldBeTrue();
        singleReader.TryGetNameRange(out int sn, out int snl).ShouldBeTrue();
        doc.AsSpan(sn, snl).ToArray().ShouldBe("xml"u8.ToArray());

        // Multi-segment ReadOnlySequence returns false for all 4 range methods.
        int split = doc.Length / 2;
        var multiSeq = Segment.Create(doc[..split], doc[split..]);
        var multiReader = new Utf8XmlReader(multiSeq);
        while (multiReader.Read())
        {
            multiReader.TryGetNameRange(out int ns, out int nl).ShouldBeFalse();
            multiReader.TryGetPrefixRange(out int ps, out int pl).ShouldBeFalse();
            multiReader.TryGetLocalNameRange(out int ls, out int ll).ShouldBeFalse();
            multiReader.TryGetValueRange(out int vs, out int vl).ShouldBeFalse();
            ((ns, nl, ps, pl, ls, ll, vs, vl)).ShouldBe((0, 0, 0, 0, 0, 0, 0, 0));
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
