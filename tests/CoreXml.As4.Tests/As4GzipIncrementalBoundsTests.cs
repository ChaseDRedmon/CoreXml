using System.IO.Compression;
using System.Security.Cryptography;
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

    [Test]
    public async Task Decompress_CompressionRatio_DoesNotDoubleCountLargeGzipHeader_Sync_And_Async()
    {
        // Build a valid GZip member with a 16 KiB FEXTRA header and a 200 KiB compressible payload.
        // True ratio is uncompressed / (header + deflate) ~= 200_000 / 16_610 ~= 12.0x.
        // The old double-counting formula divided by (2 * header + deflate + 8) ~= 33_010 (~6.0x) and bypassed maxRatio = 10.0.
        byte[] payload = new byte[200 * 1024];
        byte[] baseGz = As4GzipCodec.Compress(payload, maxOutputBytes: 64 * 1024, CompressionLevel.SmallestSize);
        int deflateLen = baseGz.Length - 18;

        const int fextraLen = 16 * 1024;
        byte[] fextra = new byte[fextraLen];
        Array.Fill(fextra, (byte)0x42);

        using var ms = new MemoryStream();
        ms.Write([0x1F, 0x8B, 8, 0x04, 0, 0, 0, 0, 0, 0xFF]); // FEXTRA flag = 0x04
        ms.Write([(byte)(fextraLen & 0xFF), (byte)(fextraLen >> 8)]);
        ms.Write(fextra);
        ms.Write(baseGz, 10, baseGz.Length - 10);
        byte[] gzWithLargeHeader = ms.ToArray();

        long headerBytes = 10L + 2L + fextraLen;
        double trueRatio = (double)payload.Length / (headerBytes + deflateLen);
        double strictLimitBelowTrue = trueRatio - 1.0;
        double generousLimitAboveTrue = trueRatio + 1.0;

        // Verify strictLimitBelowTrue exceeds the old buggy formula's value so this test genuinely catches double-counting.
        double oldBuggyRatio = (double)payload.Length / ((2L * headerBytes) + deflateLen + 8L);
        (strictLimitBelowTrue > oldBuggyRatio).ShouldBeTrue();

        As4Exception syncEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(gzWithLargeHeader, maxUncompressedBytes: payload.Length, maxCompressionRatio: strictLimitBelowTrue));
        syncEx.FailureKind.ShouldBe(As4FailureKind.CompressionRatioExceeded);
        syncEx.FailureCode.ShouldBe("AS4_GZIP_MAX_COMPRESSION_RATIO");

        using (var inFail = new MemoryStream(gzWithLargeHeader))
        using (var outFail = new MemoryStream())
        {
            As4Exception asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(inFail, outFail, maxUncompressedBytes: payload.Length, maxCompressionRatio: strictLimitBelowTrue));
            asyncEx.FailureKind.ShouldBe(As4FailureKind.CompressionRatioExceeded);
            asyncEx.FailureCode.ShouldBe("AS4_GZIP_MAX_COMPRESSION_RATIO");
        }

        // Just above the true ratio succeeds on both sync and async.
        byte[] syncOk = As4GzipCodec.Decompress(gzWithLargeHeader, maxUncompressedBytes: payload.Length, maxCompressionRatio: generousLimitAboveTrue);
        syncOk.Length.ShouldBe(payload.Length);

        using (var inOk = new MemoryStream(gzWithLargeHeader))
        using (var outOk = new MemoryStream())
        {
            long written = await As4GzipCodec.DecompressAsync(inOk, outOk, maxUncompressedBytes: payload.Length, maxCompressionRatio: generousLimitAboveTrue);
            written.ShouldBe(payload.Length);
        }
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
