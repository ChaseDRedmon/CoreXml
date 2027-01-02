using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace CoreXml.Mtom;

internal sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
{
    private long _bytesRead;
    private bool _disposed;

    public override bool CanRead => !_disposed && inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _bytesRead;
        set => throw new NotSupportedException();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        int read = inner.Read(buffer);
        Charge(read);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
            return 0;

        int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Charge(read);
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await inner.DisposeAsync().ConfigureAwait(false);
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void Charge(int count)
    {
        if (count > maxBytes - _bytesRead)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"MIME part body exceeds configured maxDecodedBytes limit ({maxBytes} bytes)."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }
        _bytesRead += count;
    }
}

internal sealed class StreamingBase64DecodeStream : Stream
{
    private const int InputBufferSize = 8192;

    private static readonly SearchValues<byte> s_unpaddedBase64Bytes = SearchValues.Create(
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"u8);

    [InlineArray(4)]
    private struct QuantumBuffer4
    {
        private byte _element0;
    }

    [InlineArray(3)]
    private struct OverflowBuffer3
    {
        private byte _element0;
    }

    private readonly Stream _inner;
    private readonly long? _maxDecodedBytes;
    private byte[]? _inBuf;
    private int _inPos;
    private int _inLen;
    private QuantumBuffer4 _quantum;
    private int _quantumLen;
    private OverflowBuffer3 _overflow;
    private int _overflowPos;
    private int _overflowLen;
    private long _decodedTotal;
    private bool _seenPadding;
    private bool _eof;
    private bool _disposed;

    internal StreamingBase64DecodeStream(Stream inner, long? maxDecodedBytes)
    {
        _inner = inner;
        _maxDecodedBytes = maxDecodedBytes;
        _inBuf = ArrayPool<byte>.Shared.Rent(InputBufferSize);
    }

    public override bool CanRead => !_disposed && _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _decodedTotal;
        set => throw new NotSupportedException();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        int destWritten = DrainOverflow(buffer);
        if (destWritten > 0 && (destWritten >= buffer.Length || _overflowPos < _overflowLen))
            return destWritten;

        while (destWritten < buffer.Length)
        {
            if (_inPos < _inLen)
            {
                ProcessAvailableInput(buffer, ref destWritten);
                if (destWritten > 0)
                    return destWritten;
                continue;
            }

            if (_eof)
                break;

            int read = _inner.Read(_inBuf!, 0, _inBuf!.Length);
            if (read == 0)
            {
                _eof = true;
                if (_quantumLen != 0)
                    ThrowInvalidBase64("Truncated Base64 quantum at end of MIME part.");
                break;
            }

            _inPos = 0;
            _inLen = read;
            ProcessAvailableInput(buffer, ref destWritten);
            if (destWritten > 0)
                return destWritten;
        }

        return destWritten;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
            return 0;

        int destWritten = DrainOverflow(buffer.Span);
        if (destWritten > 0 && (destWritten >= buffer.Length || _overflowPos < _overflowLen))
            return destWritten;

        while (destWritten < buffer.Length)
        {
            if (_inPos < _inLen)
            {
                ProcessAvailableInput(buffer.Span, ref destWritten);
                if (destWritten > 0)
                    return destWritten;
                continue;
            }

            if (_eof)
                break;

            int read = await _inner.ReadAsync(_inBuf.AsMemory(0, _inBuf!.Length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                _eof = true;
                if (_quantumLen != 0)
                    ThrowInvalidBase64("Truncated Base64 quantum at end of MIME part.");
                break;
            }

            _inPos = 0;
            _inLen = read;
            ProcessAvailableInput(buffer.Span, ref destWritten);
            if (destWritten > 0)
                return destWritten;
        }

        return destWritten;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                WipeAndReturnBuffers();
            }
            finally
            {
                _inner.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            try
            {
                WipeAndReturnBuffers();
            }
            finally
            {
                await _inner.DisposeAsync().ConfigureAwait(false);
            }
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void WipeAndReturnBuffers()
    {
        byte[]? buf = Interlocked.Exchange(ref _inBuf, null);
        if (buf is not null)
            XmlZeroingArrayPool.Return(buf);
        CryptographicOperations.ZeroMemory(_quantum);
        CryptographicOperations.ZeroMemory(_overflow);
        _inPos = 0;
        _inLen = 0;
        _quantumLen = 0;
        _overflowPos = 0;
        _overflowLen = 0;
    }

    private int DrainOverflow(Span<byte> dest)
    {
        int available = _overflowLen - _overflowPos;
        if (available <= 0)
            return 0;

        int take = Math.Min(available, dest.Length);
        ((ReadOnlySpan<byte>)_overflow).Slice(_overflowPos, take).CopyTo(dest);
        _overflowPos += take;
        if (_overflowPos == _overflowLen)
        {
            _overflowPos = 0;
            _overflowLen = 0;
            CryptographicOperations.ZeroMemory(_overflow);
        }
        return take;
    }

    private void ProcessAvailableInput(Span<byte> dest, ref int destWritten)
    {
        ReadOnlySpan<byte> src = _inBuf.AsSpan(0, _inLen);
        while (_inPos < _inLen && destWritten < dest.Length)
        {
            // SIMD fast path for contiguous unpadded Base64 runs when aligned and within budget.
            if (_quantumLen == 0 && !_seenPadding && dest.Length - destWritten >= 3)
            {
                long budgetBytes = _maxDecodedBytes is long max
                    ? max - _decodedTotal
                    : long.MaxValue;
                if (budgetBytes >= 3)
                {
                    ReadOnlySpan<byte> rem = src[_inPos..];
                    int runLen = rem.IndexOfAnyExcept(s_unpaddedBase64Bytes);
                    if (runLen < 0)
                        runLen = rem.Length;
                    int quadChars = runLen & ~3;
                    if (quadChars >= 4)
                    {
                        int maxOutByDest = ((dest.Length - destWritten) / 3) * 3;
                        int maxOutByBudget = budgetBytes >= int.MaxValue ? maxOutByDest : (int)Math.Min(maxOutByDest, (budgetBytes / 3) * 3);
                        int takeChars = Math.Min(quadChars >> 2, maxOutByBudget / 3) << 2;
                        if (takeChars >= 4)
                        {
                            OperationStatus status = Base64.DecodeFromUtf8(
                                rem[..takeChars],
                                dest[destWritten..],
                                out int consumed,
                                out int written,
                                isFinalBlock: false);
                            if (status != OperationStatus.Done || consumed != takeChars)
                                ThrowInvalidBase64("Invalid Base64 sequence in MIME part.");
                            ChargeDecoded(written);
                            _inPos += consumed;
                            destWritten += written;
                            continue;
                        }
                    }
                }
            }

            byte b = src[_inPos++];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                continue;

            if (_seenPadding)
                ThrowInvalidBase64("Unexpected Base64 data after padding terminator in MIME part.");

            if (b == (byte)'=' && _quantumLen < 2)
                ThrowInvalidBase64("Invalid Base64 padding position in MIME part.");

            if (_quantumLen == 3 && _quantum[2] == (byte)'=' && b != (byte)'=')
                ThrowInvalidBase64("Invalid character following Base64 padding byte in MIME part.");

            _quantum[_quantumLen++] = b;
            if (_quantumLen == 4)
            {
                DecodeQuantum(dest, ref destWritten);
                _quantumLen = 0;
                CryptographicOperations.ZeroMemory(_quantum);
                if (destWritten >= dest.Length || _overflowPos < _overflowLen)
                    return;
            }
        }
    }

    private void DecodeQuantum(Span<byte> dest, ref int destWritten)
    {
        int v0 = DecodeBase64Char(_quantum[0]);
        int v1 = DecodeBase64Char(_quantum[1]);
        if (v0 < 0 || v1 < 0)
            ThrowInvalidBase64("Invalid Base64 character in MIME part.");

        if (_quantum[2] == (byte)'=')
        {
            if (_quantum[3] != (byte)'=')
                ThrowInvalidBase64("Invalid Base64 padding sequence in MIME part.");
            if ((v1 & 0x0F) != 0)
                ThrowInvalidBase64("Non-canonical non-zero trailing padding bits in Base64 MIME part.");

            ChargeDecoded(1);
            EmitByte((byte)((v0 << 2) | (v1 >> 4)), dest, ref destWritten);
            _seenPadding = true;
        }
        else if (_quantum[3] == (byte)'=')
        {
            int v2 = DecodeBase64Char(_quantum[2]);
            if (v2 < 0)
                ThrowInvalidBase64("Invalid Base64 character in MIME part.");
            if ((v2 & 0x03) != 0)
                ThrowInvalidBase64("Non-canonical non-zero trailing padding bits in Base64 MIME part.");

            ChargeDecoded(2);
            EmitByte((byte)((v0 << 2) | (v1 >> 4)), dest, ref destWritten);
            EmitByte((byte)(((v1 & 0x0F) << 4) | (v2 >> 2)), dest, ref destWritten);
            _seenPadding = true;
        }
        else
        {
            int v2 = DecodeBase64Char(_quantum[2]);
            int v3 = DecodeBase64Char(_quantum[3]);
            if (v2 < 0 || v3 < 0)
                ThrowInvalidBase64("Invalid Base64 character in MIME part.");

            ChargeDecoded(3);
            EmitByte((byte)((v0 << 2) | (v1 >> 4)), dest, ref destWritten);
            EmitByte((byte)(((v1 & 0x0F) << 4) | (v2 >> 2)), dest, ref destWritten);
            EmitByte((byte)(((v2 & 0x03) << 6) | v3), dest, ref destWritten);
        }
    }

    private void EmitByte(byte value, Span<byte> dest, ref int destWritten)
    {
        if (destWritten < dest.Length)
            dest[destWritten++] = value;
        else
            _overflow[_overflowLen++] = value;
    }

    private void ChargeDecoded(int count)
    {
        if (_maxDecodedBytes is long max && count > max - _decodedTotal)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Decoded Base64 MIME part exceeds configured maxDecodedBytes limit ({max} bytes)."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }
        _decodedTotal += count;
    }

    private static int DecodeBase64Char(byte b) => b switch
    {
        >= (byte)'A' and <= (byte)'Z' => b - 'A',
        >= (byte)'a' and <= (byte)'z' => b - 'a' + 26,
        >= (byte)'0' and <= (byte)'9' => b - '0' + 52,
        (byte)'+' => 62,
        (byte)'/' => 63,
        _ => -1,
    };

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowInvalidBase64(string message) =>
        throw new XmlProcessingException(message, XmlProcessingFailureKind.Unspecified);
}
