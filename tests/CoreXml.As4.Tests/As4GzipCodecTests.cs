using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.As4.Tests;

public sealed class As4GzipCodecTests
{
    [Test]
    public async Task Compress_And_Decompress_RoundTrip_And_BclInterop()
    {
        byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<Invoice><Line id=\"1\">Sample</Line></Invoice>", 64)));
        byte[] gz = As4GzipCodec.Compress(payload, maxOutputBytes: 1024 * 1024);

        // Verify BCL GZipStream reads our output cleanly.
        using (var bclIn = new MemoryStream(gz))
        using (var bclGz = new GZipStream(bclIn, CompressionMode.Decompress))
        using (var bclOut = new MemoryStream())
        {
            await bclGz.CopyToAsync(bclOut);
            bclOut.ToArray().ShouldBe(payload);
        }

        // Verify our codec reads its own output cleanly (sync + async).
        byte[] restored = As4GzipCodec.Decompress(gz, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0);
        restored.ShouldBe(payload);

        using var inStream = new MemoryStream(gz);
        using var outStream = new MemoryStream();
        long written = await As4GzipCodec.DecompressAsync(inStream, outStream, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0);
        written.ShouldBe(payload.Length);
        outStream.ToArray().ShouldBe(payload);
    }

    [Test]
    public void Decompress_Rejects_GzipBomb_Exceeding_MaxUncompressedBytes()
    {
        byte[] zeros = new byte[256 * 1024]; // Highly compressible bomb fixture
        byte[] bomb = As4GzipCodec.Compress(zeros, maxOutputBytes: 64 * 1024, CompressionLevel.SmallestSize);
        (bomb.Length < 2048).ShouldBeTrue();

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(bomb, maxUncompressedBytes: 64 * 1024, maxCompressionRatio: 10_000.0));
        ex.FailureKind.ShouldBe(As4FailureKind.CompressionLimitExceeded);
    }

    [Test]
    public async Task DecompressAsync_Rejects_GzipBomb_Exceeding_MaxCompressionRatio()
    {
        byte[] zeros = new byte[128 * 1024];
        byte[] bomb = As4GzipCodec.Compress(zeros, maxOutputBytes: 64 * 1024, CompressionLevel.SmallestSize);

        using var input = new MemoryStream(bomb);
        using var output = new MemoryStream();
        As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
            await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: 10 * 1024 * 1024, maxCompressionRatio: 20.0));
        ex.FailureKind.ShouldBe(As4FailureKind.CompressionRatioExceeded);
    }

    [Test]
    public void Decompress_Rejects_Concatenated_MultiMember_Gzip()
    {
        byte[] m1 = As4GzipCodec.Compress("part-one"u8, 1024);
        byte[] m2 = As4GzipCodec.Compress("part-two"u8, 1024);
        byte[] combined = [.. m1, .. m2];

        As4Exception ex = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(combined, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0));
        ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public void Decompress_Rejects_Trailing_Garbage_And_Corrupt_Crc()
    {
        byte[] valid = As4GzipCodec.Compress("hello-as4"u8, 1024);
        byte[] trailing = [.. valid, 0xDE, 0xAD, 0xBE, 0xEF];
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(trailing, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);

        byte[] badCrc = (byte[])valid.Clone();
        badCrc[^6] ^= 0xFF;
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(badCrc, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public void Decompress_Rejects_Invalid_Flags_And_Magic()
    {
        byte[] valid = As4GzipCodec.Compress("hello"u8, 1024);
        byte[] badFlag = (byte[])valid.Clone();
        badFlag[3] = 0x80; // Reserved flag bit
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(badFlag, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);

        byte[] badMagic = (byte[])valid.Clone();
        badMagic[0] = 0x00;
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(badMagic, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public async Task Decompress_Rejects_Large_Trailing_And_MultiMember_Without_Hanging()
    {
        byte[] m1 = As4GzipCodec.Compress("first-member-payload"u8, 1024);
        byte[] largeTrailing = [.. m1, .. new byte[80 * 1024]];

        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(largeTrailing, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);

        using (var inStream = new MemoryStream(largeTrailing))
        using (var outStream = new MemoryStream())
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(inStream, outStream, 1024 * 1024, 100.0));
            ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
        }

        byte[] largeSecondMember = As4GzipCodec.Compress(RandomNumberGenerator.GetBytes(80 * 1024), 256 * 1024);
        byte[] multiMemberLarge = [.. m1, .. largeSecondMember];
        ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(multiMemberLarge, 1024 * 1024, 100.0)).FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
    }

    [Test]
    public async Task DecompressAsync_Handles_Optional_Header_Flags_And_Rejects_Trailing_Data()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<doc>header-flags-ok</doc>");
        byte[] baseGz = As4GzipCodec.Compress(payload, maxOutputBytes: 1024);

        // Build RFC 1952 header with FEXTRA | FNAME | FCOMMENT | FHCRC (0x04 | 0x08 | 0x10 | 0x02 = 0x1E)
        byte[] extra = [0x01, 0x02, 0x03, 0x04, 0x05];
        byte[] fname = Encoding.ASCII.GetBytes("payload.xml\0");
        byte[] fcomment = Encoding.ASCII.GetBytes("optional-comment\0");
        using var combined = new MemoryStream();
        combined.Write([0x1F, 0x8B, 8, 0x1E, 0, 0, 0, 0, 0, 0xFF]);
        combined.Write([(byte)extra.Length, 0]);
        combined.Write(extra);
        combined.Write(fname);
        combined.Write(fcomment);
        combined.Write([0x00, 0x00]); // placeholder FHCRC
        combined.Write(baseGz, 10, baseGz.Length - 10);
        byte[] gzWithHeaders = combined.ToArray();

        using (var input = new MemoryStream(gzWithHeaders))
        using (var output = new MemoryStream())
        {
            long written = await As4GzipCodec.DecompressAsync(input, output, 1024 * 1024, 100.0);
            written.ShouldBe(payload.Length);
            output.ToArray().ShouldBe(payload);
        }

        byte[] trailing = [.. gzWithHeaders, 0x00];
        using (var input = new MemoryStream(trailing))
        using (var output = new MemoryStream())
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(input, output, 1024 * 1024, 100.0));
            ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
        }
    }

    [Test]
    public async Task DecompressAsync_Handles_32KiB_Holdback_Boundaries_And_Rejects_Trailing_Byte()
    {
        foreach (int size in new[] { 32_759, 32_760, 32_768, 65_536, 100_000 })
        {
            byte[] payload = RandomNumberGenerator.GetBytes(size);
            byte[] gz = As4GzipCodec.Compress(payload, maxOutputBytes: size + (size / 4) + 4096);

            using (var input = new MemoryStream(gz))
            using (var output = new MemoryStream())
            {
                long written = await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: size + 1024, maxCompressionRatio: 100.0);
                written.ShouldBe(size);
                output.ToArray().ShouldBe(payload);
            }

            byte[] withTrailing = [.. gz, 0xFF];
            using (var input = new MemoryStream(withTrailing))
            using (var output = new MemoryStream())
            {
                As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                    await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: size + 1024, maxCompressionRatio: 100.0));
                ex.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
            }
        }
    }

    [Test]
    public async Task Decompress_Rejects_Identical_Concatenated_MultiMember_Gzip_Sync_And_Async()
    {
        byte[] m1 = As4GzipCodec.Compress("part-one"u8, 1024);
        byte[] combined = [.. m1, .. m1];

        As4Exception syncEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
            As4GzipCodec.Decompress(combined, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0));
        syncEx.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
        syncEx.FailureCode.ShouldBe("AS4_GZIP_TRAILING_DATA");

        foreach (int chunkSize in new[] { 1, 7, 1024 })
        {
            using var input = new NonSeekableChunkedStream(combined, chunkSize);
            using var output = new MemoryStream();
            As4Exception asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: 1024 * 1024, maxCompressionRatio: 100.0));
            asyncEx.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
            asyncEx.FailureCode.ShouldBe("AS4_GZIP_TRAILING_DATA");
        }
    }

    [Test]
    public async Task Decompress_Rejects_Forged_Trailing_Data_Ending_In_Exact_Trailer_Sync_And_Async()
    {
        byte[][] payloads =
        [
            "small-as4-payload"u8.ToArray(),
            RandomNumberGenerator.GetBytes(110 * 1024),
        ];

        foreach (byte[] payload in payloads)
        {
            byte[] valid = As4GzipCodec.Compress(payload, maxOutputBytes: payload.Length + (payload.Length / 4) + 4096);
            int headLen = valid.Length - 8;

            foreach (int extraLen in new[] { 1, 8, 12, 100, 8192, 65536 })
            {
                byte[] forged = new byte[valid.Length + extraLen];
                valid.AsSpan(0, headLen).CopyTo(forged);
                forged.AsSpan(headLen, extraLen).Fill(0xAA);
                valid.AsSpan(headLen, 8).CopyTo(forged.AsSpan(headLen + extraLen));

                As4Exception syncEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
                    As4GzipCodec.Decompress(forged, maxUncompressedBytes: Math.Max(payload.Length + 1024, 1024 * 1024), maxCompressionRatio: 100.0));
                syncEx.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
                syncEx.FailureCode.ShouldBe("AS4_GZIP_TRAILING_DATA");

                using var input = new NonSeekableChunkedStream(forged, payload.Length < 1024 ? 7 : 4096);
                using var output = new MemoryStream();
                As4Exception asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                    await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: Math.Max(payload.Length + 1024, 1024 * 1024), maxCompressionRatio: 100.0));
                asyncEx.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
                asyncEx.FailureCode.ShouldBe("AS4_GZIP_TRAILING_DATA");
            }
        }
    }

    [Test]
    public async Task Decompress_Rejects_ZeroByte_And_OneByte_Deflate_Streams_Sync_And_Async()
    {
        // Valid 10B RFC 1952 header + 0B deflate + 8B zero trailer (CRC=0, ISIZE=0)
        byte[] zeroDeflate =
        [
            0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0xFF,
            0, 0, 0, 0, 0, 0, 0, 0,
        ];
        // Valid 10B header + 1B truncated fixed-Huffman block (0x03) + 8B zero trailer
        byte[] oneByteDeflate =
        [
            0x1F, 0x8B, 8, 0, 0, 0, 0, 0, 0, 0xFF,
            0x03,
            0, 0, 0, 0, 0, 0, 0, 0,
        ];

        foreach (byte[] malformed in new[] { zeroDeflate, oneByteDeflate })
        {
            As4Exception syncEx = ShouldlyTestExtensions.ShouldThrowExact<As4Exception>(() =>
                As4GzipCodec.Decompress(malformed, maxUncompressedBytes: 1024, maxCompressionRatio: 100.0));
            syncEx.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
            syncEx.FailureCode.ShouldBe("AS4_GZIP_CORRUPT_DEFLATE");

            using var input = new NonSeekableChunkedStream(malformed, 1);
            using var output = new MemoryStream();
            As4Exception asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: 1024, maxCompressionRatio: 100.0));
            asyncEx.FailureKind.ShouldBe(As4FailureKind.InvalidGzip);
            asyncEx.FailureCode.ShouldBe("AS4_GZIP_CORRUPT_DEFLATE");
        }
    }

    [Test]
    public async Task Decompress_Accepts_Boundary_Sizes_Across_All_CompressionLevels_And_Chunked_Streams()
    {
        CompressionLevel[] levels =
        [
            CompressionLevel.NoCompression,
            CompressionLevel.Fastest,
            CompressionLevel.Optimal,
            CompressionLevel.SmallestSize,
        ];
        int[] sizes = [0, 1, 255, 256, 32_767, 32_768, 32_769, 65_536, 100_000];

        foreach (int size in sizes)
        {
            byte[] payload = size == 0 ? [] : RandomNumberGenerator.GetBytes(size);
            foreach (CompressionLevel level in levels)
            {
                byte[] gz = As4GzipCodec.Compress(payload, maxOutputBytes: size + (size / 4) + 4096, level);

                byte[] syncOut = As4GzipCodec.Decompress(gz, maxUncompressedBytes: Math.Max(size, 1), maxCompressionRatio: 100.0);
                syncOut.ShouldBe(payload);

                int chunkSize = size <= 256 ? 1 : (size <= 32_769 ? 7 : 4096);
                using var input = new NonSeekableChunkedStream(gz, chunkSize);
                using var output = new MemoryStream();
                long written = await As4GzipCodec.DecompressAsync(input, output, maxUncompressedBytes: Math.Max(size, 1), maxCompressionRatio: 100.0);
                written.ShouldBe(size);
                output.ToArray().ShouldBe(payload);
            }
        }
    }

    [Test]
    public async Task CompressAsync_Uses_Only_Async_Stream_Operations_Across_Empty_Small_And_MultiChunk_Payloads()
    {
        CompressionLevel[] levels =
        [
            CompressionLevel.NoCompression,
            CompressionLevel.Fastest,
            CompressionLevel.Optimal,
            CompressionLevel.SmallestSize,
        ];
        int[] sizes = [0, 1, 255, 32_768, 100_000];

        foreach (int size in sizes)
        {
            byte[] payload = size == 0 ? [] : RandomNumberGenerator.GetBytes(size);
            foreach (CompressionLevel level in levels)
            {
                await using var input = new AsyncOnlyReadStream(payload, maxChunk: 17_000);
                await using var output = new AsyncOnlyWriteStream();
                long maxOut = size + (size / 4) + 4096;

                long written = await As4GzipCodec.CompressAsync(input, output, maxOut, level);
                byte[] gz = output.ToArray();
                written.ShouldBe(gz.Length);

                // Verify BCL GZipStream interop (proves exact RFC 1952 header, deflate stream, CRC-32, ISIZE).
                using (var bclIn = new MemoryStream(gz))
                using (var bclGz = new GZipStream(bclIn, CompressionMode.Decompress))
                using (var bclOut = new MemoryStream())
                {
                    await bclGz.CopyToAsync(bclOut);
                    bclOut.ToArray().ShouldBe(payload);
                }

                // Verify As4GzipCodec.DecompressAsync round-trip.
                using var decIn = new MemoryStream(gz);
                using var decOut = new MemoryStream();
                long decoded = await As4GzipCodec.DecompressAsync(decIn, decOut, Math.Max(size, 1), maxCompressionRatio: 100.0);
                decoded.ShouldBe(size);
                decOut.ToArray().ShouldBe(payload);
            }
        }
    }

    [Test]
    public async Task CompressAsync_LimitExceeded_And_Cancellation_Abort_Without_Flushing_Partial_Bytes()
    {
        byte[] payload = RandomNumberGenerator.GetBytes(80 * 1024);

        // 1. maxOutputBytes exceeded -> AS4_GZIP_COMPRESS_LIMIT with zero bytes flushed.
        await using (var input = new AsyncOnlyReadStream(payload, maxChunk: 16 * 1024))
        await using (var output = new AsyncOnlyWriteStream())
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.CompressAsync(input, output, maxOutputBytes: 128, CompressionLevel.Fastest));
            ex.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
            ex.FailureCode.ShouldBe("AS4_GZIP_COMPRESS_LIMIT");
            output.ToArray().ShouldBeEmpty();
        }

        // 2. maxOutputBytes smaller than 10-byte GZip header -> AS4_GZIP_COMPRESS_LIMIT with zero bytes flushed.
        await using (var input = new AsyncOnlyReadStream(payload, maxChunk: 16 * 1024))
        await using (var output = new AsyncOnlyWriteStream())
        {
            As4Exception ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<As4Exception>(async () =>
                await As4GzipCodec.CompressAsync(input, output, maxOutputBytes: 5, CompressionLevel.Fastest));
            ex.FailureKind.ShouldBe(As4FailureKind.LimitExceeded);
            ex.FailureCode.ShouldBe("AS4_GZIP_COMPRESS_LIMIT");
            output.ToArray().ShouldBeEmpty();
        }

        // 3. Cancellation mid-stream -> OperationCanceledException preserved with zero bytes flushed.
        using var cts = new CancellationTokenSource();
        await using (var input = new AsyncOnlyReadStream(payload, maxChunk: 16 * 1024, cancelAfterReads: 1, cts: cts))
        await using (var output = new AsyncOnlyWriteStream())
        {
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await As4GzipCodec.CompressAsync(input, output, maxOutputBytes: 256 * 1024, CompressionLevel.Fastest, cts.Token));
            output.ToArray().ShouldBeEmpty();
        }
    }

    private sealed class AsyncOnlyReadStream(
        byte[] data,
        int maxChunk,
        int? cancelAfterReads = null,
        CancellationTokenSource? cts = null) : Stream
    {
        private int _pos;
        private int _reads;
        private bool _disposedViaAsync;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("Synchronous Flush is not supported.");
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous Read is not supported.");
        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("Synchronous Read is not supported.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous Write is not supported.");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new InvalidOperationException("Synchronous Write is not supported.");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cancelAfterReads is { } limit && _reads >= limit && cts is not null)
            {
                cts.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            int rem = data.Length - _pos;
            if (rem <= 0)
                return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunk);
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            _reads++;
            return ValueTask.FromResult(n);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposedViaAsync)
                throw new InvalidOperationException("Synchronous Dispose is not supported.");
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            _disposedViaAsync = true;
            return base.DisposeAsync();
        }
    }

    private sealed class AsyncOnlyWriteStream : Stream
    {
        private readonly MemoryStream _inner = new();
        private bool _disposedViaAsync;

        public byte[] ToArray() => _inner.ToArray();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("Synchronous Flush is not supported.");
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous Read is not supported.");
        public override int Read(Span<byte> buffer) => throw new InvalidOperationException("Synchronous Read is not supported.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous Write is not supported.");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new InvalidOperationException("Synchronous Write is not supported.");

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _inner.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposedViaAsync)
                throw new InvalidOperationException("Synchronous Dispose is not supported.");
            _inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            _disposedViaAsync = true;
            await _inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class NonSeekableChunkedStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int rem = data.Length - _pos;
            if (rem <= 0)
                return 0;
            int n = Math.Min(Math.Min(rem, buffer.Length), maxChunk);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
