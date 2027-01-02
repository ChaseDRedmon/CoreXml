using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using CoreXml.Internal;

namespace CoreXml.As4;

/// <summary>
/// Single-member RFC 1952 streaming GZip codec enforcing BOTH <c>MaxUncompressedBytes</c> AND
/// <c>MaxCompressionRatio</c> incrementally during inflation. Rejects concatenated multi-member
/// trick payloads, trailing garbage, invalid flags, and CRC-32 / ISIZE mismatches fail-closed.
/// </summary>
/// <remarks>
/// <b>BREACH / CRIME warning:</b> Compressing data before encryption can leak length side-channels.
/// Do not compress attacker-controlled text together with secrets, bearer tokens, or sensitive ePHI
/// in the same encrypted AS4 attachment or TLS response.
/// </remarks>
public static class As4GzipCodec
{
    private const byte GzipId1 = 0x1F;
    private const byte GzipId2 = 0x8B;
    private const byte GzipMethodDeflate = 8;
    private const byte FlagFtext = 0x01;
    private const byte FlagFhcrc = 0x02;
    private const byte FlagFextra = 0x04;
    private const byte FlagFname = 0x08;
    private const byte FlagFcomment = 0x10;
    private const byte AllowedFlagsMask = FlagFtext | FlagFhcrc | FlagFextra | FlagFname | FlagFcomment;
    private const int MinBytesForRatioCheck = 256;
    private const int MaxHeaderFieldBytes = 16 * 1024;
    private const int ChunkSize = 32 * 1024;

    /// <summary>Compresses <paramref name="input"/> into a single RFC 1952 GZip member.</summary>
    public static byte[] Compress(ReadOnlySpan<byte> input, int maxOutputBytes, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOutputBytes);

        using var pooled = new XmlPooledBufferWriter(
            Math.Min(Math.Max(input.Length / 2, 64), maxOutputBytes),
            zeroBuffersOnDispose: true,
            maxBytes: maxOutputBytes);
        using Stream outStream = pooled.AsWriteStream(leaveOpen: true);
        uint crc = XmlCrc32.Update(0, input);
        uint isize = unchecked((uint)input.Length);

        try
        {
            WriteGzipHeader(outStream, compressionLevel);
            if (input.IsEmpty)
            {
                // Canonical RFC 1951 2-byte final empty deflate block (BFINAL=1, BTYPE=01, EOB).
                // On .NET 10, disposing a DeflateStream with zero writes emits 0 bytes (invalid RFC 1952).
                outStream.Write([0x03, 0x00]);
            }
            else
            {
                using var deflate = new DeflateStream(outStream, compressionLevel, leaveOpen: true);
                deflate.Write(input);
            }
            WriteGzipTrailer(outStream, crc, isize);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_GZIP_COMPRESS_LIMIT", ex);
        }

        return pooled.ToArray();
    }

    /// <summary>Compresses <paramref name="input"/> into <paramref name="output"/> as a single RFC 1952 GZip member while bounding output bytes.</summary>
    public static async ValueTask<long> CompressAsync(
        Stream input,
        Stream output,
        long maxOutputBytes,
        CompressionLevel compressionLevel = CompressionLevel.Fastest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOutputBytes);

        var writer = new XmlStreamBufferWriter(output, bufferSize: ChunkSize, leaveOpen: true, zeroBuffersOnDispose: true, maxBytes: maxOutputBytes);
        await using (writer.ConfigureAwait(false))
        {
            uint crc = 0;
            uint isize = 0;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
            try
            {
                Stream countingOut = writer.AsWriteStream(leaveOpen: true);
                await using (countingOut.ConfigureAwait(false))
                {
                    WriteGzipHeaderBytes(buffer.AsSpan(0, 10), compressionLevel);
                    await countingOut.WriteAsync(buffer.AsMemory(0, 10), cancellationToken).ConfigureAwait(false);

                    bool wroteAny = false;
                    var deflate = new DeflateStream(countingOut, compressionLevel, leaveOpen: true);
                    bool deflateCompleted = false;
                    try
                    {
                        int read;
                        while ((read = await input.ReadAsync(buffer.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            wroteAny = true;
                            ReadOnlyMemory<byte> chunk = buffer.AsMemory(0, read);
                            crc = XmlCrc32.Update(crc, chunk.Span);
                            isize = unchecked(isize + (uint)read);
                            await deflate.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
                        }
                        deflateCompleted = true;
                    }
                    finally
                    {
                        if (!deflateCompleted)
                            writer.Abort();
                        try
                        {
                            await deflate.DisposeAsync().ConfigureAwait(false);
                        }
                        catch when (!deflateCompleted)
                        {
                            // Preserve the primary failure (e.g. cancellation or limit exceeded) instead of masking it.
                        }
                    }

                    if (!wroteAny && writer.BytesWritten == 10)
                    {
                        // On .NET 10, disposing a DeflateStream with zero writes emits 0 bytes (invalid RFC 1952).
                        buffer[0] = 0x03;
                        buffer[1] = 0x00;
                        await countingOut.WriteAsync(buffer.AsMemory(0, 2), cancellationToken).ConfigureAwait(false);
                    }

                    WriteGzipTrailerBytes(buffer.AsSpan(0, 8), crc, isize);
                    await countingOut.WriteAsync(buffer.AsMemory(0, 8), cancellationToken).ConfigureAwait(false);
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                    return writer.BytesWritten;
                }
            }
            catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
            {
                writer.Abort();
                throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_GZIP_COMPRESS_LIMIT", ex);
            }
            catch
            {
                writer.Abort();
                throw;
            }
            finally
            {
                XmlZeroingArrayPool.Return(buffer);
            }
        }
    }

    /// <summary>
    /// Decompresses a single RFC 1952 GZip member while enforcing <paramref name="maxUncompressedBytes"/>
    /// and <paramref name="maxCompressionRatio"/> incrementally during inflation.
    /// </summary>
    public static byte[] Decompress(ReadOnlySpan<byte> compressed, long maxUncompressedBytes, double maxCompressionRatio)
    {
        ValidateDecompressArgs(maxUncompressedBytes, maxCompressionRatio);
        if (compressed.Length < 18)
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TOO_SHORT");

        using var inBuf = new XmlPooledBufferWriter(compressed.Length, zeroBuffersOnDispose: true, maxBytes: compressed.Length);
        inBuf.Write(compressed);
        using Stream input = inBuf.AsReadStream(leaveOpen: true);

        int maxOut = (int)Math.Min(maxUncompressedBytes, int.MaxValue);
        int initialOut = (int)Math.Min(Math.Max((long)compressed.Length * 4, 256), maxOut);
        using var outBuf = new XmlPooledBufferWriter(initialOut, zeroBuffersOnDispose: true, maxBytes: maxOut);
        using Stream output = outBuf.AsWriteStream(leaveOpen: true);
        try
        {
            _ = DecompressSyncCore(input, output, maxUncompressedBytes, maxCompressionRatio);
        }
        catch (XmlProcessingException ex) when (ex.FailureKind == XmlProcessingFailureKind.MaxSizeExceeded)
        {
            throw As4Exception.Create(As4FailureKind.CompressionLimitExceeded, "AS4_GZIP_MAX_UNCOMPRESSED_BYTES", ex);
        }
        return outBuf.ToArray();
    }

    /// <summary>
    /// Stream-decompresses a single RFC 1952 GZip member from <paramref name="compressedInput"/> into <paramref name="output"/>,
    /// enforcing <paramref name="maxUncompressedBytes"/> and <paramref name="maxCompressionRatio"/> incrementally on every chunk
    /// and rejecting concatenated multi-member streams or trailing garbage.
    /// </summary>
    public static async ValueTask<long> DecompressAsync(
        Stream compressedInput,
        Stream output,
        long maxUncompressedBytes,
        double maxCompressionRatio,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compressedInput);
        ArgumentNullException.ThrowIfNull(output);
        ValidateDecompressArgs(maxUncompressedBytes, maxCompressionRatio);
        return await DecompressWithTrailerHoldbackAsync(compressedInput, output, maxUncompressedBytes, maxCompressionRatio, cancellationToken).ConfigureAwait(false);
    }

    private static long DecompressSyncCore(
        Stream compressedInput,
        Stream output,
        long maxUncompressedBytes,
        double maxCompressionRatio)
    {
        using var tail = new TrailerHoldbackStream(compressedInput);
        long headerBytes = ReadGzipHeaderSync(tail);
        tail.ResetDeflateCount();

        uint crc = 0;
        long totalOut = 0;
        byte[] outBuf = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            try
            {
                using var deflate = new DeflateStream(tail, CompressionMode.Decompress, leaveOpen: true);
                int read;
                while ((read = deflate.Read(outBuf, 0, ChunkSize)) > 0)
                {
                    if (read > maxUncompressedBytes - totalOut)
                        throw As4Exception.Create(As4FailureKind.CompressionLimitExceeded, "AS4_GZIP_MAX_UNCOMPRESSED_BYTES");
                    totalOut += read;

                    long compressedSoFar = headerBytes + tail.DeflateBytesFed;
                    CheckCompressionRatio(totalOut, compressedSoFar, maxCompressionRatio);

                    crc = XmlCrc32.Update(crc, outBuf.AsSpan(0, read));
                    output.Write(outBuf, 0, read);
                }
            }
            catch (InvalidDataException ex)
            {
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CORRUPT_DEFLATE", ex);
            }

            if (tail.DeflateBytesFed < 2)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CORRUPT_DEFLATE");

            // Ensure no trailing garbage or concatenated GZip member follows:
            StackBuffer8<byte> trailerStorage = default;
            Span<byte> trailer = trailerStorage.AsSpan();
            tail.ReadAndVerifyEofTrailerSync(trailer, crc, unchecked((uint)totalOut));
            return totalOut;
        }
        finally
        {
            XmlZeroingArrayPool.Return(outBuf);
        }
    }

    private static async ValueTask<long> DecompressWithTrailerHoldbackAsync(
        Stream compressedInput,
        Stream output,
        long maxUncompressedBytes,
        double maxCompressionRatio,
        CancellationToken cancellationToken)
    {
        using var tail = new TrailerHoldbackStream(compressedInput);
        byte[] outBuf = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            long headerBytes = await ReadGzipHeaderAsync(tail, outBuf, cancellationToken).ConfigureAwait(false);
            tail.ResetDeflateCount();

            uint crc = 0;
            long totalOut = 0;
            try
            {
                using var deflate = new DeflateStream(tail, CompressionMode.Decompress, leaveOpen: true);
                int read;
                while ((read = await deflate.ReadAsync(outBuf.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (read > maxUncompressedBytes - totalOut)
                        throw As4Exception.Create(As4FailureKind.CompressionLimitExceeded, "AS4_GZIP_MAX_UNCOMPRESSED_BYTES");
                    totalOut += read;

                    long compressedSoFar = headerBytes + tail.DeflateBytesFed;
                    CheckCompressionRatio(totalOut, compressedSoFar, maxCompressionRatio);

                    crc = XmlCrc32.Update(crc, outBuf.AsSpan(0, read));
                    await output.WriteAsync(outBuf.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (InvalidDataException ex)
            {
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CORRUPT_DEFLATE", ex);
            }

            if (tail.DeflateBytesFed < 2)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CORRUPT_DEFLATE");

            await tail.ReadAndVerifyEofTrailerAsync(outBuf.AsMemory(0, 8), crc, unchecked((uint)totalOut), cancellationToken).ConfigureAwait(false);
            return totalOut;
        }
        finally
        {
            XmlZeroingArrayPool.Return(outBuf);
        }
    }

    private static void CheckCompressionRatio(long uncompressedBytes, long compressedBytes, double maxCompressionRatio)
    {
        if (uncompressedBytes <= MinBytesForRatioCheck)
            return;

        long denom = Math.Max(compressedBytes, 1L);
        if ((double)uncompressedBytes / denom > maxCompressionRatio)
            throw As4Exception.Create(As4FailureKind.CompressionRatioExceeded, "AS4_GZIP_MAX_COMPRESSION_RATIO");
    }

    private static void ValidateDecompressArgs(long maxUncompressedBytes, double maxCompressionRatio)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUncompressedBytes);
        if (double.IsNaN(maxCompressionRatio) || double.IsInfinity(maxCompressionRatio) || maxCompressionRatio <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxCompressionRatio), "MaxCompressionRatio must be a finite positive number.");
    }

    private static void WriteGzipHeader(Stream output, CompressionLevel level)
    {
        StackBuffer16<byte> headerStorage = default;
        Span<byte> header = headerStorage.AsSpan(10);
        WriteGzipHeaderBytes(header, level);
        output.Write(header);
    }

    private static void WriteGzipHeaderBytes(Span<byte> destination, CompressionLevel level)
    {
        byte xfl = level switch
        {
            CompressionLevel.SmallestSize => 2,
            CompressionLevel.Fastest => 4,
            _ => 0,
        };
        destination[0] = GzipId1;
        destination[1] = GzipId2;
        destination[2] = GzipMethodDeflate;
        destination[3] = 0;
        destination[4] = 0;
        destination[5] = 0;
        destination[6] = 0;
        destination[7] = 0;
        destination[8] = xfl;
        destination[9] = 0xFF;
    }

    private static void WriteGzipTrailer(Stream output, uint crc32, uint isize)
    {
        StackBuffer8<byte> trailerStorage = default;
        Span<byte> trailer = trailerStorage.AsSpan();
        WriteGzipTrailerBytes(trailer, crc32, isize);
        output.Write(trailer);
    }

    private static void WriteGzipTrailerBytes(Span<byte> destination, uint crc32, uint isize)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination[..4], crc32);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], isize);
    }

    private static long ReadGzipHeaderSync(TrailerHoldbackStream stream)
    {
        StackBuffer16<byte> fixedHeaderStorage = default;
        Span<byte> fixedHeader = fixedHeaderStorage.AsSpan(10);
        if (!stream.ReadExactRawSync(fixedHeader))
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");

        ValidateFixedHeader(fixedHeader, out byte flg);
        long bytes = 10;

        if ((flg & FlagFextra) != 0)
        {
            StackBuffer4<byte> lenBufStorage = default;
            Span<byte> lenBuf = lenBufStorage.AsSpan(2);
            if (!stream.ReadExactRawSync(lenBuf))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_FEXTRA");
            int xlen = BinaryPrimitives.ReadUInt16LittleEndian(lenBuf);
            if (xlen > MaxHeaderFieldBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_FEXTRA_TOO_LARGE");
            bytes += 2 + xlen;
            SkipExactSync(stream, xlen);
        }

        if ((flg & FlagFname) != 0)
            bytes += SkipNullTerminatedSync(stream);
        if ((flg & FlagFcomment) != 0)
            bytes += SkipNullTerminatedSync(stream);
        if ((flg & FlagFhcrc) != 0)
        {
            StackBuffer4<byte> crc16Storage = default;
            Span<byte> crc16 = crc16Storage.AsSpan(2);
            if (!stream.ReadExactRawSync(crc16))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_FHCRC");
            bytes += 2;
        }

        return bytes;
    }

    private static async ValueTask<long> ReadGzipHeaderAsync(TrailerHoldbackStream stream, byte[] scratch, CancellationToken cancellationToken)
    {
        if (!await stream.ReadExactRawAsync(scratch.AsMemory(0, 10), cancellationToken).ConfigureAwait(false))
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");

        ValidateFixedHeader(scratch.AsSpan(0, 10), out byte flg);
        long bytes = 10;

        if ((flg & FlagFextra) != 0)
        {
            if (!await stream.ReadExactRawAsync(scratch.AsMemory(0, 2), cancellationToken).ConfigureAwait(false))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_FEXTRA");
            int xlen = BinaryPrimitives.ReadUInt16LittleEndian(scratch.AsSpan(0, 2));
            if (xlen > MaxHeaderFieldBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_FEXTRA_TOO_LARGE");
            bytes += 2 + xlen;
            await SkipExactAsync(stream, xlen, scratch, cancellationToken).ConfigureAwait(false);
        }

        if ((flg & FlagFname) != 0)
            bytes += await SkipNullTerminatedAsync(stream, scratch, cancellationToken).ConfigureAwait(false);
        if ((flg & FlagFcomment) != 0)
            bytes += await SkipNullTerminatedAsync(stream, scratch, cancellationToken).ConfigureAwait(false);
        if ((flg & FlagFhcrc) != 0)
        {
            if (!await stream.ReadExactRawAsync(scratch.AsMemory(0, 2), cancellationToken).ConfigureAwait(false))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_FHCRC");
            bytes += 2;
        }

        return bytes;
    }

    private static void ValidateFixedHeader(ReadOnlySpan<byte> header, out byte flags)
    {
        if (header[0] != GzipId1 || header[1] != GzipId2 || header[2] != GzipMethodDeflate)
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_INVALID_MAGIC");

        flags = header[3];
        if ((flags & ~AllowedFlagsMask) != 0)
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_RESERVED_FLAGS");
    }

    private static void SkipExactSync(TrailerHoldbackStream stream, int count)
    {
        StackBuffer256<byte> scratchStorage = default;
        Span<byte> scratch = scratchStorage.AsSpan();
        int remaining = count;
        while (remaining > 0)
        {
            int step = Math.Min(remaining, scratch.Length);
            if (!stream.ReadExactRawSync(scratch[..step]))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            remaining -= step;
        }
    }

    private static async ValueTask SkipExactAsync(TrailerHoldbackStream stream, int count, byte[] scratch, CancellationToken cancellationToken)
    {
        int remaining = count;
        while (remaining > 0)
        {
            int step = Math.Min(remaining, scratch.Length);
            if (!await stream.ReadExactRawAsync(scratch.AsMemory(0, step), cancellationToken).ConfigureAwait(false))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            remaining -= step;
        }
    }

    private static long SkipNullTerminatedSync(TrailerHoldbackStream stream)
    {
        byte singleByte = 0;
        Span<byte> single = new(ref singleByte);
        for (int i = 1; i <= MaxHeaderFieldBytes; i++)
        {
            if (!stream.ReadExactRawSync(single))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            if (single[0] == 0)
                return i;
        }
        throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_HEADER_FIELD_TOO_LARGE");
    }

    private static async ValueTask<long> SkipNullTerminatedAsync(TrailerHoldbackStream stream, byte[] scratch, CancellationToken cancellationToken)
    {
        Memory<byte> single = scratch.AsMemory(0, 1);
        for (int i = 1; i <= MaxHeaderFieldBytes; i++)
        {
            if (!await stream.ReadExactRawAsync(single, cancellationToken).ConfigureAwait(false))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            if (scratch[0] == 0)
                return i;
        }
        throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_HEADER_FIELD_TOO_LARGE");
    }

    /// <summary>
    /// Buffers the final 9 bytes during bulk deflation (releasing the final deflate byte only at exact EOF)
    /// so <see cref="DeflateStream"/> never consumes the RFC 1952 trailer and never silently swallows
    /// trailing bytes or concatenated multi-member GZip streams in its internal input buffer. On completion,
    /// verifies the exact 8-byte trailer (CRC32 + ISIZE) AND ensures zero extra bytes remain.
    /// </summary>
    private sealed class TrailerHoldbackStream : Stream
    {
        private const int TrailerBytes = 8;
        private const int BulkHoldbackBytes = TrailerBytes + 1;

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the underlying stream lifetime; TrailerHoldbackStream leaves _inner open.")]
        private readonly Stream _inner;
        private readonly byte[] _buf;
        private int _pos;
        private int _filled;
        private bool _eof;
        private int _disposed;
        private long _deflateBytesFed;

        public long DeflateBytesFed => _deflateBytesFed;

        public TrailerHoldbackStream(Stream inner)
        {
            _inner = inner;
            _buf = ArrayPool<byte>.Shared.Rent(ChunkSize);
        }

        public void ResetDeflateCount() => _deflateBytesFed = 0;

        public bool ReadExactRawSync(Span<byte> dest)
        {
            int offset = 0;
            while (offset < dest.Length)
            {
                int avail = _filled - _pos;
                if (avail == 0)
                {
                    if (!FillSync(minBytes: 1))
                        return false;
                    avail = _filled - _pos;
                }
                int take = Math.Min(avail, dest.Length - offset);
                _buf.AsSpan(_pos, take).CopyTo(dest[offset..]);
                _pos += take;
                offset += take;
            }
            return true;
        }

        public async ValueTask<bool> ReadExactRawAsync(Memory<byte> dest, CancellationToken cancellationToken)
        {
            int offset = 0;
            while (offset < dest.Length)
            {
                int avail = _filled - _pos;
                if (avail == 0)
                {
                    if (!await FillAsync(minBytes: 1, cancellationToken).ConfigureAwait(false))
                        return false;
                    avail = _filled - _pos;
                }
                int take = Math.Min(avail, dest.Length - offset);
                _buf.AsMemory(_pos, take).CopyTo(dest[offset..]);
                _pos += take;
                offset += take;
            }
            return true;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty)
                return 0;

            int avail = _filled - _pos;
            while (avail <= BulkHoldbackBytes && !_eof)
            {
                if (!FillSync(minBytes: BulkHoldbackBytes + 1))
                    break;
                avail = _filled - _pos;
            }

            int releasable;
            if (avail > BulkHoldbackBytes)
            {
                releasable = avail - BulkHoldbackBytes;
            }
            else if (_eof && avail == BulkHoldbackBytes)
            {
                // Valid single-member stream (E == 0): bulk mode released D - 1 bytes, leaving
                // [finalDeflateByte][8B trailer]. Release that 1 final deflate byte so DeflateStream
                // reaches Z_STREAM_END, leaving exactly 8 bytes.
                // Trailing data (E >= 1): bulk mode already released D + (E - 1) >= D bytes, so
                // DeflateStream already reached Z_STREAM_END and never calls Read again, leaving >= 9 bytes.
                releasable = 1;
            }
            else
            {
                return 0;
            }

            int take = Math.Min(releasable, buffer.Length);
            _buf.AsSpan(_pos, take).CopyTo(buffer);
            _pos += take;
            _deflateBytesFed += take;
            return take;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
                return 0;

            int avail = _filled - _pos;
            while (avail <= BulkHoldbackBytes && !_eof)
            {
                if (!await FillAsync(minBytes: BulkHoldbackBytes + 1, cancellationToken).ConfigureAwait(false))
                    break;
                avail = _filled - _pos;
            }

            int releasable;
            if (avail > BulkHoldbackBytes)
            {
                releasable = avail - BulkHoldbackBytes;
            }
            else if (_eof && avail == BulkHoldbackBytes)
            {
                releasable = 1;
            }
            else
            {
                return 0;
            }

            int take = Math.Min(releasable, buffer.Length);
            _buf.AsMemory(_pos, take).CopyTo(buffer);
            _pos += take;
            _deflateBytesFed += take;
            return take;
        }

        public void ReadAndVerifyEofTrailerSync(Span<byte> trailer, uint expectedCrc, uint expectedIsize)
        {
            int remaining = _filled - _pos;
            if (remaining > TrailerBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");

            while (remaining <= TrailerBytes && !_eof)
            {
                FillSync(minBytes: BulkHoldbackBytes);
                remaining = _filled - _pos;
                if (remaining > TrailerBytes)
                    throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");
            }

            if (remaining != TrailerBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, remaining < TrailerBytes ? "AS4_GZIP_TRUNCATED_TRAILER" : "AS4_GZIP_TRAILING_DATA");

            _buf.AsSpan(_pos, TrailerBytes).CopyTo(trailer);
            _pos = _filled;
            VerifyTrailerValues(trailer, expectedCrc, expectedIsize);
        }

        public async ValueTask ReadAndVerifyEofTrailerAsync(Memory<byte> trailer, uint expectedCrc, uint expectedIsize, CancellationToken cancellationToken)
        {
            int remaining = _filled - _pos;
            if (remaining > TrailerBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");

            while (remaining <= TrailerBytes && !_eof)
            {
                await FillAsync(minBytes: BulkHoldbackBytes, cancellationToken).ConfigureAwait(false);
                remaining = _filled - _pos;
                if (remaining > TrailerBytes)
                    throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");
            }

            if (remaining != TrailerBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, remaining < TrailerBytes ? "AS4_GZIP_TRUNCATED_TRAILER" : "AS4_GZIP_TRAILING_DATA");

            _buf.AsSpan(_pos, TrailerBytes).CopyTo(trailer.Span);
            _pos = _filled;
            VerifyTrailerValues(trailer.Span, expectedCrc, expectedIsize);
        }

        private static void VerifyTrailerValues(ReadOnlySpan<byte> trailer, uint expectedCrc, uint expectedIsize)
        {
            uint actualCrc = BinaryPrimitives.ReadUInt32LittleEndian(trailer[..4]);
            uint actualIsize = BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]);
            if (actualCrc != expectedCrc)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CRC_MISMATCH");
            if (actualIsize != expectedIsize)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_ISIZE_MISMATCH");
        }

        private bool FillSync(int minBytes)
        {
            if (_eof)
                return false;

            if (_pos > 0)
            {
                int rem = _filled - _pos;
                if (rem > 0)
                    _buf.AsSpan(_pos, rem).CopyTo(_buf);
                _pos = 0;
                _filled = rem;
            }

            while (_filled - _pos < minBytes && !_eof)
            {
                int space = _buf.Length - _filled;
                if (space == 0)
                    break;
                int n = _inner.Read(_buf, _filled, space);
                if (n == 0)
                    _eof = true;
                else
                    _filled += n;
            }
            return _filled - _pos > 0;
        }

        private async ValueTask<bool> FillAsync(int minBytes, CancellationToken cancellationToken)
        {
            if (_eof)
                return false;

            if (_pos > 0)
            {
                int rem = _filled - _pos;
                if (rem > 0)
                    _buf.AsSpan(_pos, rem).CopyTo(_buf);
                _pos = 0;
                _filled = rem;
            }

            while (_filled - _pos < minBytes && !_eof)
            {
                int space = _buf.Length - _filled;
                if (space == 0)
                    break;
                int n = await _inner.ReadAsync(_buf.AsMemory(_filled, space), cancellationToken).ConfigureAwait(false);
                if (n == 0)
                    _eof = true;
                else
                    _filled += n;
            }
            return _filled - _pos > 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
                XmlZeroingArrayPool.Return(_buf);
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _deflateBytesFed; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
