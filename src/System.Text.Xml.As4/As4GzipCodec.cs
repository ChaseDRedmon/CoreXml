using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace System.Text.Xml.As4;

/// <summary>
/// Single-member RFC 1952 streaming GZip codec enforcing BOTH <c>MaxUncompressedBytes</c> AND
/// <c>MaxCompressionRatio</c> incrementally during inflation. Rejects concatenated multi-member
/// trick payloads, trailing garbage, invalid flags, and CRC-32 / ISIZE mismatches fail-closed.
/// </summary>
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

    private static readonly uint[] s_crcTable = BuildCrc32Table();

    /// <summary>Compresses <paramref name="input"/> into a single RFC 1952 GZip member.</summary>
    public static byte[] Compress(ReadOnlySpan<byte> input, int maxOutputBytes, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxOutputBytes);

        using var ms = new MemoryStream(Math.Min(Math.Max(input.Length / 2, 64), maxOutputBytes));
        uint crc = ComputeCrc32(0, input);
        uint isize = unchecked((uint)input.Length);

        WriteGzipHeader(ms, compressionLevel);
        using (var deflate = new DeflateStream(ms, compressionLevel, leaveOpen: true))
        {
            if (!input.IsEmpty)
                deflate.Write(input);
        }
        WriteGzipTrailer(ms, crc, isize);

        if (ms.Length > maxOutputBytes)
            throw As4Exception.Create(As4FailureKind.LimitExceeded, "AS4_GZIP_COMPRESS_LIMIT");

        return ms.ToArray();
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

        using var countingOut = new BoundedWriteStream(output, maxOutputBytes, As4FailureKind.LimitExceeded, "AS4_GZIP_COMPRESS_LIMIT");
        WriteGzipHeader(countingOut, compressionLevel);

        uint crc = 0;
        uint isize = 0;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            using (var deflate = new DeflateStream(countingOut, compressionLevel, leaveOpen: true))
            {
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    crc = ComputeCrc32(crc, buffer.AsSpan(0, read));
                    isize = unchecked(isize + (uint)read);
                    await deflate.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }

        WriteGzipTrailer(countingOut, crc, isize);
        return countingOut.BytesWritten;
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

        using var input = new MemoryStream(compressed.ToArray(), writable: false);
        using var output = new MemoryStream();
        _ = DecompressSyncCore(input, output, maxUncompressedBytes, maxCompressionRatio);
        return output.ToArray();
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

                    long compressedSoFar = headerBytes + tail.TotalBytesReadFromUnderlying;
                    CheckCompressionRatio(totalOut, compressedSoFar, maxCompressionRatio);

                    crc = ComputeCrc32(crc, outBuf.AsSpan(0, read));
                    output.Write(outBuf, 0, read);
                }
            }
            catch (InvalidDataException ex)
            {
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CORRUPT_DEFLATE", ex);
            }

            // Ensure no trailing garbage or concatenated GZip member follows:
            Span<byte> trailer = stackalloc byte[8];
            tail.ReadAndVerifyEofTrailerSync(trailer, crc, unchecked((uint)totalOut));
            return totalOut;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(outBuf, clearArray: true);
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
        long headerBytes = await ReadGzipHeaderAsync(tail, cancellationToken).ConfigureAwait(false);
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
                while ((read = await deflate.ReadAsync(outBuf.AsMemory(0, ChunkSize), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (read > maxUncompressedBytes - totalOut)
                        throw As4Exception.Create(As4FailureKind.CompressionLimitExceeded, "AS4_GZIP_MAX_UNCOMPRESSED_BYTES");
                    totalOut += read;

                    long compressedSoFar = headerBytes + tail.TotalBytesReadFromUnderlying;
                    CheckCompressionRatio(totalOut, compressedSoFar, maxCompressionRatio);

                    crc = ComputeCrc32(crc, outBuf.AsSpan(0, read));
                    await output.WriteAsync(outBuf.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (InvalidDataException ex)
            {
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_CORRUPT_DEFLATE", ex);
            }

            byte[] trailer = new byte[8];
            await tail.ReadAndVerifyEofTrailerAsync(trailer, crc, unchecked((uint)totalOut), cancellationToken).ConfigureAwait(false);
            return totalOut;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(outBuf, clearArray: true);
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
        byte xfl = level switch
        {
            CompressionLevel.SmallestSize => (byte)2,
            CompressionLevel.Fastest => (byte)4,
            _ => (byte)0,
        };
        ReadOnlySpan<byte> header = [GzipId1, GzipId2, GzipMethodDeflate, 0, 0, 0, 0, 0, xfl, 0xFF];
        output.Write(header);
    }

    private static void WriteGzipTrailer(Stream output, uint crc32, uint isize)
    {
        Span<byte> trailer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[..4], crc32);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..], isize);
        output.Write(trailer);
    }

    private static long ReadGzipHeaderSync(TrailerHoldbackStream stream)
    {
        Span<byte> fixedHeader = stackalloc byte[10];
        if (!stream.ReadExactRawSync(fixedHeader))
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");

        ValidateFixedHeader(fixedHeader, out byte flg);
        long bytes = 10;

        if ((flg & FlagFextra) != 0)
        {
            Span<byte> lenBuf = stackalloc byte[2];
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
            Span<byte> crc16 = stackalloc byte[2];
            if (!stream.ReadExactRawSync(crc16))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_FHCRC");
            bytes += 2;
        }

        return bytes;
    }

    private static async ValueTask<long> ReadGzipHeaderAsync(TrailerHoldbackStream stream, CancellationToken cancellationToken)
    {
        byte[] fixedHeader = new byte[10];
        if (!await stream.ReadExactRawAsync(fixedHeader, cancellationToken).ConfigureAwait(false))
            throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");

        ValidateFixedHeader(fixedHeader, out byte flg);
        long bytes = 10;

        if ((flg & FlagFextra) != 0)
        {
            byte[] lenBuf = new byte[2];
            if (!await stream.ReadExactRawAsync(lenBuf, cancellationToken).ConfigureAwait(false))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_FEXTRA");
            int xlen = BinaryPrimitives.ReadUInt16LittleEndian(lenBuf);
            if (xlen > MaxHeaderFieldBytes)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_FEXTRA_TOO_LARGE");
            bytes += 2 + xlen;
            await SkipExactAsync(stream, xlen, cancellationToken).ConfigureAwait(false);
        }

        if ((flg & FlagFname) != 0)
            bytes += await SkipNullTerminatedAsync(stream, cancellationToken).ConfigureAwait(false);
        if ((flg & FlagFcomment) != 0)
            bytes += await SkipNullTerminatedAsync(stream, cancellationToken).ConfigureAwait(false);
        if ((flg & FlagFhcrc) != 0)
        {
            byte[] crc16 = new byte[2];
            if (!await stream.ReadExactRawAsync(crc16, cancellationToken).ConfigureAwait(false))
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
        Span<byte> scratch = stackalloc byte[256];
        int remaining = count;
        while (remaining > 0)
        {
            int step = Math.Min(remaining, scratch.Length);
            if (!stream.ReadExactRawSync(scratch[..step]))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            remaining -= step;
        }
    }

    private static async ValueTask SkipExactAsync(TrailerHoldbackStream stream, int count, CancellationToken cancellationToken)
    {
        byte[] scratch = new byte[Math.Min(count, 256)];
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
        Span<byte> single = stackalloc byte[1];
        for (int i = 1; i <= MaxHeaderFieldBytes; i++)
        {
            if (!stream.ReadExactRawSync(single))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            if (single[0] == 0)
                return i;
        }
        throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_HEADER_FIELD_TOO_LARGE");
    }

    private static async ValueTask<long> SkipNullTerminatedAsync(TrailerHoldbackStream stream, CancellationToken cancellationToken)
    {
        byte[] single = new byte[1];
        for (int i = 1; i <= MaxHeaderFieldBytes; i++)
        {
            if (!await stream.ReadExactRawAsync(single, cancellationToken).ConfigureAwait(false))
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRUNCATED_HEADER");
            if (single[0] == 0)
                return i;
        }
        throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_HEADER_FIELD_TOO_LARGE");
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(uint previous, ReadOnlySpan<byte> data)
    {
        uint crc = ~previous;
        uint[] table = s_crcTable;
        for (int i = 0; i < data.Length; i++)
            crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    /// <summary>
    /// Buffers the final 8 bytes of the underlying stream so <see cref="DeflateStream"/> never consumes
    /// the RFC 1952 trailer. On completion, verifies exact 8-byte trailer (CRC32 + ISIZE) AND ensures
    /// zero extra bytes (rejecting concatenated multi-member GZip payloads and trailing garbage).
    /// </summary>
    private sealed class TrailerHoldbackStream : Stream
    {
        private readonly Stream _inner;
        private readonly byte[] _buf;
        private int _pos;
        private int _filled;
        private bool _eof;
        private long _deflateBytesFed;

        public long TotalBytesReadFromUnderlying { get; private set; }

        public TrailerHoldbackStream(Stream inner)
        {
            _inner = inner;
            _buf = ArrayPool<byte>.Shared.Rent(ChunkSize + 8);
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
            while (avail <= 8 && !_eof)
            {
                if (!FillSync(minBytes: 9))
                    break;
                avail = _filled - _pos;
            }

            int releasable = Math.Max(0, avail - 8);
            if (releasable == 0)
                return 0;

            int take = Math.Min(releasable, buffer.Length);
            _buf.AsSpan(_pos, take).CopyTo(buffer);
            _pos += take;
            _deflateBytesFed += take;
            return take;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
                return 0;

            int avail = _filled - _pos;
            while (avail <= 8 && !_eof)
            {
                if (!await FillAsync(minBytes: 9, cancellationToken).ConfigureAwait(false))
                    break;
                avail = _filled - _pos;
            }

            int releasable = Math.Max(0, avail - 8);
            if (releasable == 0)
                return 0;

            int take = Math.Min(releasable, buffer.Length);
            _buf.AsMemory(_pos, take).CopyTo(buffer);
            _pos += take;
            _deflateBytesFed += take;
            return take;
        }

        public void ReadAndVerifyEofTrailerSync(Span<byte> trailer, uint expectedCrc, uint expectedIsize)
        {
            int remaining = _filled - _pos;
            if (remaining > 8)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");

            while (remaining <= 8 && !_eof)
            {
                FillSync(minBytes: 9);
                remaining = _filled - _pos;
                if (remaining > 8)
                    throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");
            }

            if (remaining != 8)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, remaining < 8 ? "AS4_GZIP_TRUNCATED_TRAILER" : "AS4_GZIP_TRAILING_DATA");

            _buf.AsSpan(_pos, 8).CopyTo(trailer);
            _pos = _filled;
            VerifyTrailerValues(trailer, expectedCrc, expectedIsize);
        }

        public async ValueTask ReadAndVerifyEofTrailerAsync(byte[] trailer, uint expectedCrc, uint expectedIsize, CancellationToken cancellationToken)
        {
            int remaining = _filled - _pos;
            if (remaining > 8)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");

            while (remaining <= 8 && !_eof)
            {
                await FillAsync(minBytes: 9, cancellationToken).ConfigureAwait(false);
                remaining = _filled - _pos;
                if (remaining > 8)
                    throw As4Exception.Create(As4FailureKind.InvalidGzip, "AS4_GZIP_TRAILING_DATA");
            }

            if (remaining != 8)
                throw As4Exception.Create(As4FailureKind.InvalidGzip, remaining < 8 ? "AS4_GZIP_TRUNCATED_TRAILER" : "AS4_GZIP_TRAILING_DATA");

            _buf.AsSpan(_pos, 8).CopyTo(trailer);
            _pos = _filled;
            VerifyTrailerValues(trailer, expectedCrc, expectedIsize);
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
                {
                    _filled += n;
                    TotalBytesReadFromUnderlying += n;
                }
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
                {
                    _filled += n;
                    TotalBytesReadFromUnderlying += n;
                }
            }
            return _filled - _pos > 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                ArrayPool<byte>.Shared.Return(_buf, clearArray: true);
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

    private sealed class BoundedWriteStream(Stream inner, long maxBytes, As4FailureKind kind, string code) : Stream
    {
        public long BytesWritten { get; private set; }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Charge(buffer.Length);
            inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Charge(buffer.Length);
            return inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Charge(count);
            return inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        private void Charge(int count)
        {
            if (count > maxBytes - BytesWritten)
                throw As4Exception.Create(kind, code);
            BytesWritten += count;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position { get => BytesWritten; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
