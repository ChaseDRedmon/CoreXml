using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Internal.Writer;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class CanaryPoolHardeningTests
{
    private sealed class NonSeekableReadStream(byte[] data) : Stream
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
            int n = Math.Min(count, data.Length - _pos);
            if (n <= 0) return 0;
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
            _pos += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n = Math.Min(buffer.Length, data.Length - _pos);
            if (n <= 0) return ValueTask.FromResult(0);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
    }

    private sealed class FaultingReadStream(byte[] prefix, Exception fault) : Stream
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
            throw fault;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_pos < prefix.Length)
            {
                int n = Math.Min(buffer.Length, prefix.Length - _pos);
                prefix.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                return ValueTask.FromResult(n);
            }
            return ValueTask.FromException<int>(fault);
        }
    }

    private sealed class FaultingWriteStream(int failAfterBytes, Exception fault) : Stream
    {
        private int _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_written + count > failAfterBytes)
                throw fault;
            _written += count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_written + buffer.Length > failAfterBytes)
                return ValueTask.FromException(fault);
            _written += buffer.Length;
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public void XmlPooledBufferWriter_ShortWriteAndGrowthIntoPoisonedBuckets_NeverEmitsStaleTailAndZeroesAllReturns()
    {
        var pool = new CanaryArrayPool();
        ReadOnlySpan<byte> canaryPrefix = pool.CanaryPattern[..10];

        using (var buffer = new XmlPooledBufferWriter(pool, initialCapacity: 17, zeroBuffersOnDispose: true, maxBytes: 4096))
        {
            using (var writer = new Utf8XmlWriter(buffer))
            {
                writer.StartElement("p");
                writer.Attribute("id", "42");
                writer.Text("SECRET_PHI_RECORD");
                writer.EndElement();
                writer.Complete();
            }

            ReadOnlySpan<byte> written = buffer.WrittenSpan;
            Encoding.UTF8.GetString(written).ShouldBe("<p id=\"42\">SECRET_PHI_RECORD</p>");
            written.IndexOf(canaryPrefix).ShouldBe(-1);

            // Force growth across non-power-of-two capacity into a larger poisoned bucket.
            byte[] filler = Encoding.ASCII.GetBytes(new string('X', 600));
            filler.CopyTo(buffer.GetSpan(filler.Length));
            buffer.Advance(filler.Length);

            buffer.WrittenSpan.Length.ShouldBe(written.Length + filler.Length);
            buffer.WrittenSpan.IndexOf(canaryPrefix).ShouldBe(-1);
        }

        pool.TotalRents.ShouldBeGreaterThanOrEqualTo(2);
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public void XmlPooledBufferWriter_DeferredReturnWithActiveLease_PreservesBytesUntilLeaseDisposesThenZeroes()
    {
        var pool = new CanaryArrayPool();
        IMemoryOwner<byte> lease;
        byte[] secret = Encoding.UTF8.GetBytes("<Assertion>SECRET_SAML_TOKEN</Assertion>");

        using (var buffer = new XmlPooledBufferWriter(pool, initialCapacity: 40, zeroBuffersOnDispose: true))
        {
            secret.CopyTo(buffer.GetSpan(secret.Length));
            buffer.Advance(secret.Length);

            lease = buffer.LeaseWrittenMemory();
            lease.Memory.Length.ShouldBe(secret.Length);
            lease.Memory.Span.IndexOf(pool.CanaryPattern[..8]).ShouldBe(-1);
            lease.Memory.ToArray().ShouldBe(secret);

            // Trigger growth while lease is active so the leased slab goes to _deferredReturns.
            byte[] big = new byte[1024];
            big.AsSpan().Fill((byte)'B');
            big.CopyTo(buffer.GetSpan(big.Length));
            buffer.Advance(big.Length);
            buffer.WrittenSpan.IndexOf(pool.CanaryPattern[..8]).ShouldBe(-1);
        }

        // Writer disposed; both the leased slab and the grown slab are deferred until the active lease disposes.
        pool.OutstandingCount.ShouldBe(2);
        lease.Memory.ToArray().ShouldBe(secret);

        lease.Dispose();
        lease.Dispose(); // idempotent
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public async Task XmlPooledBufferWriter_TryReadFrom_And_TryReadFromAsync_ScrubAndReturnAllBuffersIncludingProbeOnLimitErrorAndCancel()
    {
        // 1. Exact MaxBytes + 1 probe overflow (sync, non-seekable so CanSeek fast-path does not short-circuit)
        {
            var pool = new CanaryArrayPool();
            byte[] payload = Encoding.ASCII.GetBytes("0123456789ABCDEF!"); // 17 bytes > maxBytes 16
            using var stream = new NonSeekableReadStream(payload);
            using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 10, zeroBuffersOnDispose: true, maxBytes: 16))
            {
                writer.TryReadFrom(stream).ShouldBeFalse();
                writer.WrittenCount.ShouldBe(0);
            }
            pool.TotalRents.ShouldBeGreaterThanOrEqualTo(1);
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }

        // 2. Exact MaxBytes + 1 probe overflow (async, non-seekable so 1-byte pooled probe is rented & returned)
        {
            var pool = new CanaryArrayPool();
            byte[] payload = Encoding.ASCII.GetBytes("0123456789ABCDEF!");
            using var stream = new NonSeekableReadStream(payload);
            using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 10, zeroBuffersOnDispose: true, maxBytes: 16))
            {
                (await writer.TryReadFromAsync(stream)).ShouldBeFalse();
                writer.WrittenCount.ShouldBe(0);
            }
            pool.TotalRents.ShouldBeGreaterThanOrEqualTo(2); // main buffer + 1-byte probe
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }

        // 3. Stream throws IOException mid-read (sync & async)
        {
            var pool = new CanaryArrayPool();
            using var faultingSync = new FaultingReadStream("SECRET_PARTIAL"u8.ToArray(), new IOException("disk fail"));
            using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 12, zeroBuffersOnDispose: true, maxBytes: 128))
            {
                ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => writer.TryReadFrom(faultingSync));
            }
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);

            var asyncPool = new CanaryArrayPool();
            using var faultingAsync = new FaultingReadStream("SECRET_PARTIAL"u8.ToArray(), new IOException("net fail"));
            using (var writer = new XmlPooledBufferWriter(asyncPool, initialCapacity: 12, zeroBuffersOnDispose: true, maxBytes: 128))
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(async () => await writer.TryReadFromAsync(faultingAsync));
            }
            asyncPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }

        // 4. PipeReader cancellation mid-read
        {
            var pool = new CanaryArrayPool();
            var pipe = new Pipe();
            await pipe.Writer.WriteAsync("SECRET_PIPE_CHUNK"u8.ToArray());
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            using (var writer = new XmlPooledBufferWriter(pool, initialCapacity: 16, zeroBuffersOnDispose: true, maxBytes: 256))
            {
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await writer.TryReadFromAsync(pipe.Reader, cts.Token));
            }
            await pipe.Reader.CompleteAsync();
            await pipe.Writer.CompleteAsync();
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }
    }

    [Test]
    public void Utf8XmlStreamWriterStage_GrowthResetAndDispose_NeverLeaksStaleTailAndZeroesAllReturns()
    {
        var pool = new CanaryArrayPool();
        ReadOnlySpan<byte> canaryPrefix = pool.CanaryPattern[..10];

        using (var stage = new Utf8XmlStreamWriter.Stage(capacity: 10_000, pool: pool))
        {
            byte[] part1 = Encoding.ASCII.GetBytes("<tag>SECRET_STAGE_1</tag>");
            part1.CopyTo(stage.GetSpan(part1.Length));
            stage.Advance(part1.Length);
            stage.WrittenMemory.Span.ToArray().ShouldBe(part1);
            stage.WrittenMemory.Span.IndexOf(canaryPrefix).ShouldBe(-1);

            // Grow past initial 4096 bucket.
            byte[] part2 = Encoding.ASCII.GetBytes(new string('Z', 5000));
            part2.CopyTo(stage.GetSpan(part2.Length));
            stage.Advance(part2.Length);
            stage.Count.ShouldBe(part1.Length + part2.Length);
            stage.WrittenMemory.Span.IndexOf(canaryPrefix).ShouldBe(-1);

            stage.Reset();
            stage.Count.ShouldBe(0);
        }

        pool.TotalRents.ShouldBe(2);
        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public async Task XmlStreamBufferWriter_PoisonedBucketsOversizedShrinkAndStreamFault_NeverLeaksStaleTailAndZeroesAllReturns()
    {
        // 1. Happy path with normal write + oversized single write (triggers shrink + zeroing)
        {
            var pool = new CanaryArrayPool();
            using var dest = new MemoryStream();
            await using (var writer = new XmlStreamBufferWriter(dest, pool, bufferSize: 50, leaveOpen: true, zeroBuffersOnDispose: true))
            {
                byte[] small = Encoding.ASCII.GetBytes("<small>SECRET_A</small>");
                small.CopyTo(writer.GetSpan(small.Length));
                writer.Advance(small.Length);

                byte[] big = Encoding.ASCII.GetBytes("<big>" + new string('M', 200) + "</big>");
                big.CopyTo(writer.GetSpan(big.Length));
                writer.Advance(big.Length);
                await writer.FlushAsync();

                string emitted = Encoding.UTF8.GetString(dest.ToArray());
                emitted.ShouldBe(Encoding.UTF8.GetString(small) + Encoding.UTF8.GetString(big));
                dest.ToArray().AsSpan().IndexOf(pool.CanaryPattern[..10]).ShouldBe(-1);
            }

            pool.TotalRents.ShouldBeGreaterThanOrEqualTo(2);
            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }

        // 2. Destination stream faults during flush and dispose-flush: Dispose finally still scrubs & returns buffer cleanly.
        {
            var pool = new CanaryArrayPool();
            using var faulting = new FaultingWriteStream(failAfterBytes: 10, new IOException("sink closed"));
            var writer = new XmlStreamBufferWriter(faulting, pool, bufferSize: 50, leaveOpen: true, zeroBuffersOnDispose: true);
            byte[] data = Encoding.ASCII.GetBytes("SECRET_OVERFLOW_PAYLOAD");
            data.CopyTo(writer.GetSpan(data.Length));
            writer.Advance(data.Length);
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => writer.Flush());
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => writer.Dispose());

            pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
        }
    }

    [Test]
    public void XmlZeroingMemoryPool_WithCanaryBackingPool_ScrubsAndReturnsEveryRent()
    {
        var canary = new CanaryArrayPool();
        var memPool = new XmlZeroingMemoryPool(canary);

        using (IMemoryOwner<byte> owner = memPool.Rent(123))
        {
            owner.Memory.Length.ShouldBeGreaterThanOrEqualTo(123);
            "SECRET_MEM_POOL_DATA"u8.CopyTo(owner.Memory.Span);
        }

        canary.TotalRents.ShouldBe(1);
        canary.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }

    [Test]
    public void CoreUtf8XmlWriter_CloseAndAbortAndDispose_WorkCleanlyOnHappyAndFaultedPaths()
    {
        var pool = new CanaryArrayPool();
        using (var sink = new XmlPooledBufferWriter(pool, initialCapacity: 64, zeroBuffersOnDispose: true))
        {
            // Happy path with multiple attributes exercising Utf8XmlWriter._pendingAttrArena.
            using (var w = new CoreUtf8XmlWriter(sink, namespaceAware: true))
            {
                w.WriteStartElement("root");
                w.WriteAttributeString("a", "SECRET_ATTR_1");
                w.WriteAttributeString("b", "SECRET_ATTR_2");
                w.WriteString("SECRET_BODY");
                w.WriteEndElement();
                w.Close();
            }

            string xml = Encoding.UTF8.GetString(sink.WrittenSpan);
            xml.ShouldBe("<root a=\"SECRET_ATTR_1\" b=\"SECRET_ATTR_2\">SECRET_BODY</root>");
            sink.WrittenSpan.IndexOf(pool.CanaryPattern[..10]).ShouldBe(-1);
        }

        pool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);

        // Faulted / aborted path via AbortAndDispose must leave no leaked sink/arena buffers and must not throw.
        var abortPool = new CanaryArrayPool();
        using (var sink = new XmlPooledBufferWriter(abortPool, initialCapacity: 64, zeroBuffersOnDispose: true))
        {
            var w = new CoreUtf8XmlWriter(sink, namespaceAware: true);
            w.WriteStartElement("root");
            w.WriteAttributeString("a", "SECRET_UNFLUSHED_ATTR");
            // Simulate exception abort mid-start-tag without WriteEndElement/Close
            w.AbortAndDispose();
            w.AbortAndDispose(); // idempotent
        }

        abortPool.AssertAllReturnedAndZeroed(requireZeroedOnEntry: true);
    }
}
