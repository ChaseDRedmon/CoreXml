using System.IO.Compression;
using System.Security.Cryptography;
using CoreXml.As4;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4GzipIncrementalBoundsTests
{
    [Test]
    public void Compress_FailsIncrementallyBeforeAllocatingPastMaxOutputBytes()
    {
        byte[] incompressible = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
        const int maxOutput = 1024;

        long before = GC.GetAllocatedBytesForCurrentThread();
        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Compress(incompressible, maxOutputBytes: maxOutput, CompressionLevel.NoCompression));
        long after = GC.GetAllocatedBytesForCurrentThread();

        ex.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("AS4_GZIP_COMPRESS_LIMIT");
        (after - before < incompressible.Length / 2).ShouldBeTrue($"Expected bounded allocation before full compression, allocated {after - before} bytes.");
    }

    [Test]
    public async Task CompressAsync_FailsIncrementallyAtMaxOutputBytes()
    {
        byte[] incompressible = RandomNumberGenerator.GetBytes(64 * 1024);
        using var input = new MemoryStream(incompressible);
        using var output = new CountingRejectStream(maxAllowed: 2048);

        As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4GzipCodec.CompressAsync(input, output, maxOutputBytes: 2048, CompressionLevel.NoCompression));
        ex.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("AS4_GZIP_COMPRESS_LIMIT");
        (output.Written <= 2048).ShouldBeTrue();
    }

    [Test]
    public void Decompress_RoundTripsAndEnforcesMaxUncompressedBytes()
    {
        byte[] plain = "AS4 GZip round-trip payload using XmlPooledBufferWriter views."u8.ToArray();
        byte[] compressed = As4GzipCodec.Compress(plain, maxOutputBytes: 4096);
        byte[] roundTripped = As4GzipCodec.Decompress(compressed, maxUncompressedBytes: plain.Length, maxCompressionRatio: 20.0);
        roundTripped.ShouldBe(plain);

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(compressed, maxUncompressedBytes: plain.Length - 1, maxCompressionRatio: 20.0));
        ex.FailureKind.ShouldBe(As4FailureKind.CompressionLimitExceeded);
        ex.FailureCode.ShouldBe("AS4_GZIP_MAX_UNCOMPRESSED_BYTES");
    }

    private sealed class CountingRejectStream(long maxAllowed) : Stream
    {
        public long Written { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Written;
        public override long Position { get => Written; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Written += buffer.Length;
            (Written <= maxAllowed).ShouldBeTrue($"Underlying output received {Written} bytes (> {maxAllowed}).");
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }
}
