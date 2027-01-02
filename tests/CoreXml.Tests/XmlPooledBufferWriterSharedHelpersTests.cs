using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class XmlPooledBufferWriterSharedHelpersTests
{
    private sealed class ChunkedSyncStream(byte[] data, int chunkSize, Action<int>? onRead = null) : Stream
    {
        private int _pos;
        private int _calls;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            _calls++;
            onRead?.Invoke(_calls);
            int remaining = data.Length - _pos;
            if (remaining <= 0)
                return 0;

            int toCopy = Math.Min(remaining, Math.Min(buffer.Length, chunkSize));
            data.AsSpan(_pos, toCopy).CopyTo(buffer);
            _pos += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FaultyCountStream(int returnCount) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => returnCount;
        public override int Read(Span<byte> buffer) => returnCount;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class WriteOnlyStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    [Test]
    public void TryReadFrom_WithCancellationToken_ValidatesArgumentsAndPreCanceledToken()
    {
        using var writer = new XmlPooledBufferWriter(64, zeroBuffersOnDispose: true, maxBytes: 128);
        using var writeOnly = new WriteOnlyStream();
        using var ms = new MemoryStream("hello"u8.ToArray());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => _ = writer.TryReadFrom(null!, CancellationToken.None));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => _ = writer.TryReadFrom(writeOnly, CancellationToken.None));
        ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() => _ = writer.TryReadFrom(ms, cts.Token));

        writer.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = writer.TryReadFrom(ms, CancellationToken.None));
    }

    [Test]
    public void TryReadFrom_WithCancellationToken_CancelsBetweenChunksAndBeforeEofProbe_AndZeroesBuffers()
    {
        byte[] payload = Encoding.ASCII.GetBytes("SECRET_CHUNKED_DATA_0123456789ABCDEF");

        // Cancel between chunks.
        var pool1 = new CanaryArrayPool();
        using (var cts = new CancellationTokenSource())
        using (var stream = new ChunkedSyncStream(payload, chunkSize: 8, onRead: call =>
        {
            if (call == 2)
                cts.Cancel();
        }))
        using (var writer = new XmlPooledBufferWriter(pool1, initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 64))
        {
            ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() => _ = writer.TryReadFrom(stream, cts.Token));
        }
        pool1.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);

        // Cancel right before final 1-byte EOF probe when exact MaxBytes has been read.
        var pool2 = new CanaryArrayPool();
        using (var cts = new CancellationTokenSource())
        using (var stream = new ChunkedSyncStream(payload, chunkSize: 16, onRead: call =>
        {
            if (call == 1)
                cts.Cancel();
        }))
        using (var writer = new XmlPooledBufferWriter(pool2, initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 16))
        {
            ShouldlyTestExtensions.ShouldThrowExact<OperationCanceledException>(() => _ = writer.TryReadFrom(stream, cts.Token));
        }
        pool2.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [TestCase(-1)]
    [TestCase(1000)]
    public void TryReadFrom_WithCancellationToken_FaultyStreamCount_FailsClosedAndZeroes(int badReadCount)
    {
        var pool = new CanaryArrayPool();
        using (var stream = new FaultyCountStream(badReadCount))
        using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 32, zeroBuffersOnDispose: true, maxBytes: 32))
        {
            writer.TryReadFrom(stream, CancellationToken.None).ShouldBeFalse();
            writer.MaxBytesExceeded.ShouldBeTrue();
            writer.WrittenCount.ShouldBe(0);
        }
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public void WriteStrictUtf8_EncodesEmptyAsciiMultibyteAndLargeInputs()
    {
        using var writer = new XmlPooledBufferWriter(initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 300_000);

        writer.WriteStrictUtf8([], maxBytes: 0).ShouldBe(0);
        writer.WrittenCount.ShouldBe(0);

        int n1 = writer.WriteStrictUtf8("hello".AsSpan());
        n1.ShouldBe(5);

        const string unicode = " caf\u00e9 \u20AC \U0001F600";
        int n2 = writer.WriteStrictUtf8(unicode.AsSpan());
        byte[] expectedUnicode = Encoding.UTF8.GetBytes(unicode);
        n2.ShouldBe(expectedUnicode.Length);
        Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe("hello" + unicode);

        // Multi-iteration >65536-byte write with 3-byte characters.
        writer.Reset();
        string big = new('\u20AC', 30_000);
        int writtenBig = writer.WriteStrictUtf8(big.AsSpan());
        writtenBig.ShouldBe(90_000);
        Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe(big);
    }

    [Test]
    public void WriteStrictUtf8_InvalidSurrogates_ThrowEncoderFallbackAndRollbackAtomically()
    {
        var pool = new CanaryArrayPool();
        using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 32, zeroBuffersOnDispose: true, maxBytes: 16384))
        {
            writer.WriteStrictUtf8("KEEP:".AsSpan()).ShouldBe(5);

            // Unpaired high surrogate, unpaired low surrogate, and trailing high surrogate across chunk boundary.
            string[] badInputs =
            [
                "SECRET_\uD800_BAD",
                "SECRET_\uDC00_BAD",
                new string('a', 5000) + "\uD83D",
            ];

            foreach (string bad in badInputs)
            {
                ShouldlyTestExtensions.ShouldThrowExact<EncoderFallbackException>(() =>
                    _ = writer.WriteStrictUtf8(bad.AsSpan()));

                writer.WrittenCount.ShouldBe(5);
                writer.MaxBytesExceeded.ShouldBeFalse();
                Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe("KEEP:");

                // Rolled-back tail bytes inside the backing buffer must be zeroed.
                byte[] backing = writer.GetBackingArrayForTests();
                backing.AsSpan(5, Math.Min(64, backing.Length - 5)).IndexOfAnyExcept((byte)0).ShouldBe(-1);
            }
        }
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public void WriteStrictUtf8_MaxBytesAndTightBudget_EnforceExactBoundaryWithoutInfiniteLoop()
    {
        var pool = new CanaryArrayPool();
        using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 32, zeroBuffersOnDispose: true, maxBytes: 100))
        {
            // Exact fit succeeds.
            writer.WriteStrictUtf8("ab\u20AC".AsSpan(), maxBytes: 5).ShouldBe(5);
            writer.MaxBytesExceeded.ShouldBeFalse();

            // Tight budget < 4 bytes left for 3-byte char ("ab" = 2 bytes, 2 bytes left for 3-byte '€') must not loop infinitely.
            XmlProcessingException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                _ = writer.WriteStrictUtf8("ab\u20AC".AsSpan(), maxBytes: 4));
            ex1.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.MaxBytesExceeded.ShouldBeTrue();
            writer.WrittenCount.ShouldBe(5); // Atomic rollback preserves prior 5 bytes.

            // Tight budget < 4 bytes left for 4-byte surrogate pair ("a" = 1 byte, 3 bytes left for 4-byte emoji).
            writer.Reset();
            XmlProcessingException ex2 = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                _ = writer.WriteStrictUtf8("a\U0001F600".AsSpan(), maxBytes: 4));
            ex2.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.MaxBytesExceeded.ShouldBeTrue();
            writer.WrittenCount.ShouldBe(0);

            // O(1) lower-bound reject when chars.Length > effectiveLimit.
            writer.Reset();
            XmlProcessingException ex3 = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                _ = writer.WriteStrictUtf8("abcdef".AsSpan(), maxBytes: 5));
            ex3.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.MaxBytesExceeded.ShouldBeTrue();
            writer.WrittenCount.ShouldBe(0);

            // Combined writer.MaxBytes vs per-call maxBytes: writer.MaxBytes (100) wins when per-call is larger.
            writer.Reset();
            writer.WriteStrictUtf8(new string('x', 95).AsSpan()).ShouldBe(95);
            XmlProcessingException ex4 = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                _ = writer.WriteStrictUtf8("123456".AsSpan(), maxBytes: 50));
            ex4.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
            writer.WrittenCount.ShouldBe(95);

            // Validation errors.
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() =>
                _ = writer.WriteStrictUtf8("a".AsSpan(), maxBytes: -1));
        }
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);

        var disposedWriter = new XmlPooledBufferWriter(16);
        disposedWriter.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() =>
            _ = disposedWriter.WriteStrictUtf8("a".AsSpan()));
    }
}
