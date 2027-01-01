using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>Callback invoked with each decoded byte slice produced by <see cref="Utf8XmlBase64Decoder"/>.</summary>
/// <param name="decodedBytes">Decoded bytes backed by a reused scratch buffer valid only for the duration of the callback.</param>
public delegate void Utf8XmlBase64DecodedHandler(ReadOnlySpan<byte> decodedBytes);

/// <summary>
/// Streaming, bounded, UTF-8-native XML Base64 decoder that strips strictly XML 1.0 whitespace
/// (<c>SP</c>, <c>HT</c>, <c>CR</c>, <c>LF</c>), buffers split Base64 quartets across arbitrary chunk
/// boundaries, enforces strict RFC 4648 padding and decoded-byte limits, and optionally zeroes
/// pooled scratch buffers on reset or disposal.
/// </summary>
public sealed class Utf8XmlBase64Decoder : IDisposable
{
    private const int QuartetBufferSize = 4096; // Multiple of 4
    private const int DecodedBufferSize = 3072; // 4096 / 4 * 3

    private readonly bool _zeroBuffersOnDispose;
    private long _maxDecodedBytes;
    private byte[]? _quartetBuf;
    private byte[]? _decodedBuf;
    private int _quartetPos;
    private long _decodedTotal;
    private bool _seenPadding;
    private bool _completed;
    private bool _disposed;

    /// <summary>Initializes a new <see cref="Utf8XmlBase64Decoder"/>.</summary>
    /// <param name="maxDecodedBytes">Maximum total decoded bytes permitted across all fed chunks (default unbounded).</param>
    /// <param name="zeroBuffersOnDispose">When <see langword="true"/>, zeroes pooled scratch buffers on <see cref="Reset"/> and <see cref="Dispose"/>. Defaults to <see langword="true"/>.</param>
    public Utf8XmlBase64Decoder(long maxDecodedBytes = long.MaxValue, bool zeroBuffersOnDispose = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDecodedBytes);
        _maxDecodedBytes = maxDecodedBytes;
        _zeroBuffersOnDispose = zeroBuffersOnDispose;
    }

    /// <summary>Gets the total number of decoded bytes emitted so far.</summary>
    public long DecodedByteCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _decodedTotal;
        }
    }

    /// <summary>Gets the configured maximum number of decoded bytes permitted.</summary>
    public long MaxDecodedBytes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _maxDecodedBytes;
        }
    }

    /// <summary>Gets a value indicating whether <see cref="Complete"/> has been called since construction or the last <see cref="Reset"/>.</summary>
    public bool IsCompleted
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _completed;
        }
    }

    /// <summary>
    /// Feeds a UTF-8 Base64 chunk, writing decoded bytes directly into <paramref name="destination"/>.
    /// Returns the number of decoded bytes produced by this call.
    /// </summary>
    public int Decode(ReadOnlySpan<byte> utf8Base64, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            ThrowHelper.ThrowInvalidOperationException("The Base64 decoder has already been completed.");

        if (utf8Base64.IsEmpty)
            return 0;

        EnsureBuffers();
        int totalWritten = 0;

        while (!utf8Base64.IsEmpty)
        {
            int space = QuartetBufferSize - _quartetPos;
            int chunkLen = Math.Min(utf8Base64.Length, space);
            int compacted = XmlEncoding.RemoveXmlWhitespace(
                utf8Base64[..chunkLen],
                _quartetBuf.AsSpan(_quartetPos, space));

            if (compacted > 0)
            {
                if (_seenPadding)
                    ThrowHelper.ThrowInvalidBase64();

                _quartetPos += compacted;
                int fullQuartets = _quartetPos & ~3;
                if (fullQuartets > 0)
                {
                    int written = DecodeFullQuartets(fullQuartets);
                    if (written > 0)
                    {
                        Span<byte> dest = destination.GetSpan(written);
                        _decodedBuf.AsSpan(0, written).CopyTo(dest);
                        destination.Advance(written);
                        totalWritten += written;
                    }
                }
            }

            utf8Base64 = utf8Base64[chunkLen..];
        }

        return totalWritten;
    }

    /// <summary>
    /// Feeds a UTF-8 Base64 chunk, optionally invoking <paramref name="onDecoded"/> with each decoded byte slice.
    /// Returns the number of decoded bytes produced by this call.
    /// </summary>
    public int Decode(ReadOnlySpan<byte> utf8Base64, Utf8XmlBase64DecodedHandler? onDecoded = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            ThrowHelper.ThrowInvalidOperationException("The Base64 decoder has already been completed.");

        if (utf8Base64.IsEmpty)
            return 0;

        EnsureBuffers();
        int totalWritten = 0;

        while (!utf8Base64.IsEmpty)
        {
            int space = QuartetBufferSize - _quartetPos;
            int chunkLen = Math.Min(utf8Base64.Length, space);
            int compacted = XmlEncoding.RemoveXmlWhitespace(
                utf8Base64[..chunkLen],
                _quartetBuf.AsSpan(_quartetPos, space));

            if (compacted > 0)
            {
                if (_seenPadding)
                    ThrowHelper.ThrowInvalidBase64();

                _quartetPos += compacted;
                int fullQuartets = _quartetPos & ~3;
                if (fullQuartets > 0)
                {
                    int written = DecodeFullQuartets(fullQuartets);
                    if (written > 0)
                    {
                        onDecoded?.Invoke(_decodedBuf.AsSpan(0, written));
                        totalWritten += written;
                    }
                }
            }

            utf8Base64 = utf8Base64[chunkLen..];
        }

        return totalWritten;
    }

    /// <summary>
    /// Feeds a UTF-8 Base64 chunk asynchronously, invoking <paramref name="onDecodedAsync"/> for each decoded byte slice.
    /// The <see cref="ReadOnlyMemory{T}"/> passed to <paramref name="onDecodedAsync"/> is backed by a reused pooled scratch
    /// buffer and must be consumed or copied before <paramref name="onDecodedAsync"/> completes.
    /// Returns the number of decoded bytes produced by this call.
    /// </summary>
    public async ValueTask<int> DecodeAsync(
        ReadOnlyMemory<byte> utf8Base64,
        Func<ReadOnlyMemory<byte>, ValueTask> onDecodedAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onDecodedAsync);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            ThrowHelper.ThrowInvalidOperationException("The Base64 decoder has already been completed.");

        cancellationToken.ThrowIfCancellationRequested();
        if (utf8Base64.IsEmpty)
            return 0;

        EnsureBuffers();
        int totalWritten = 0;
        int offset = 0;

        while (offset < utf8Base64.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int space = QuartetBufferSize - _quartetPos;
            int chunkLen = Math.Min(utf8Base64.Length - offset, space);
            int compacted = XmlEncoding.RemoveXmlWhitespace(
                utf8Base64.Span.Slice(offset, chunkLen),
                _quartetBuf.AsSpan(_quartetPos, space));

            if (compacted > 0)
            {
                if (_seenPadding)
                    ThrowHelper.ThrowInvalidBase64();

                _quartetPos += compacted;
                int fullQuartets = _quartetPos & ~3;
                if (fullQuartets > 0)
                {
                    int written = DecodeFullQuartets(fullQuartets);
                    if (written > 0)
                    {
                        await onDecodedAsync(_decodedBuf.AsMemory(0, written)).ConfigureAwait(false);
                        totalWritten += written;
                    }
                }
            }

            offset += chunkLen;
        }

        return totalWritten;
    }

    internal ValueTask<int> DecodeAsync<TState>(
        ReadOnlyMemory<byte> utf8Base64,
        TState state,
        Func<TState, ReadOnlyMemory<byte>, ValueTask> onDecodedAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onDecodedAsync);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            ThrowHelper.ThrowInvalidOperationException("The Base64 decoder has already been completed.");

        cancellationToken.ThrowIfCancellationRequested();
        if (utf8Base64.IsEmpty)
            return ValueTask.FromResult(0);

        EnsureBuffers();
        int totalWritten = 0;
        int offset = 0;

        while (offset < utf8Base64.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int space = QuartetBufferSize - _quartetPos;
            int chunkLen = Math.Min(utf8Base64.Length - offset, space);
            int compacted = XmlEncoding.RemoveXmlWhitespace(
                utf8Base64.Span.Slice(offset, chunkLen),
                _quartetBuf.AsSpan(_quartetPos, space));

            if (compacted > 0)
            {
                if (_seenPadding)
                    ThrowHelper.ThrowInvalidBase64();

                _quartetPos += compacted;
                int fullQuartets = _quartetPos & ~3;
                if (fullQuartets > 0)
                {
                    int written = DecodeFullQuartets(fullQuartets);
                    if (written > 0)
                    {
                        ValueTask vt = onDecodedAsync(state, _decodedBuf.AsMemory(0, written));
                        if (!vt.IsCompletedSuccessfully)
                        {
                            return ContinueDecodeAsync(this, vt, written, totalWritten, offset, chunkLen, utf8Base64, state, onDecodedAsync, cancellationToken);
                        }
                        vt.GetAwaiter().GetResult();
                        totalWritten += written;
                    }
                }
            }

            offset += chunkLen;
        }

        return ValueTask.FromResult(totalWritten);

        static async ValueTask<int> ContinueDecodeAsync(
            Utf8XmlBase64Decoder self,
            ValueTask pending,
            int pendingWritten,
            int totalWritten,
            int offset,
            int chunkLen,
            ReadOnlyMemory<byte> utf8Base64,
            TState state,
            Func<TState, ReadOnlyMemory<byte>, ValueTask> onDecodedAsync,
            CancellationToken cancellationToken)
        {
            await pending.ConfigureAwait(false);
            totalWritten += pendingWritten;
            offset += chunkLen;

            while (offset < utf8Base64.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int space = QuartetBufferSize - self._quartetPos;
                int len = Math.Min(utf8Base64.Length - offset, space);
                int compacted = XmlEncoding.RemoveXmlWhitespace(
                    utf8Base64.Span.Slice(offset, len),
                    self._quartetBuf.AsSpan(self._quartetPos, space));

                if (compacted > 0)
                {
                    if (self._seenPadding)
                        ThrowHelper.ThrowInvalidBase64();

                    self._quartetPos += compacted;
                    int fullQuartets = self._quartetPos & ~3;
                    if (fullQuartets > 0)
                    {
                        int written = self.DecodeFullQuartets(fullQuartets);
                        if (written > 0)
                        {
                            await onDecodedAsync(state, self._decodedBuf.AsMemory(0, written)).ConfigureAwait(false);
                            totalWritten += written;
                        }
                    }
                }

                offset += len;
            }

            return totalWritten;
        }
    }

    /// <summary>
    /// Finalizes the Base64 stream, verifying no trailing incomplete quartet remains.
    /// </summary>
    /// <param name="requireNonEmpty">When <see langword="true"/>, throws <see cref="FormatException"/> if zero bytes were decoded.</param>
    public void Complete(bool requireNonEmpty = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
            return;

        if (_quartetPos != 0)
            ThrowHelper.ThrowInvalidBase64();

        if (requireNonEmpty && _decodedTotal == 0)
            ThrowHelper.ThrowInvalidBase64();

        _completed = true;
    }

    /// <summary>
    /// Resets decoder state for reuse across multiple Base64 values while retaining pooled scratch buffers.
    /// </summary>
    /// <param name="maxDecodedBytes">Optional updated maximum decoded byte limit; preserves the current limit when <see langword="null"/>.</param>
    public void Reset(long? maxDecodedBytes = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (maxDecodedBytes is long updatedMax)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(updatedMax, nameof(maxDecodedBytes));
            _maxDecodedBytes = updatedMax;
        }

        if (_zeroBuffersOnDispose)
        {
            if (_quartetBuf is not null)
                CryptographicOperations.ZeroMemory(_quartetBuf.AsSpan(0, Math.Min(QuartetBufferSize, _quartetBuf.Length)));
            if (_decodedBuf is not null)
                CryptographicOperations.ZeroMemory(_decodedBuf.AsSpan(0, Math.Min(DecodedBufferSize, _decodedBuf.Length)));
        }

        _quartetPos = 0;
        _decodedTotal = 0;
        _seenPadding = false;
        _completed = false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        byte[]? q = _quartetBuf;
        if (q is not null)
        {
            _quartetBuf = null;
            ZeroingArrayPool.Return(q, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }

        byte[]? d = _decodedBuf;
        if (d is not null)
        {
            _decodedBuf = null;
            ZeroingArrayPool.Return(d, zeroBuffersOnDispose: _zeroBuffersOnDispose);
        }

        _quartetPos = 0;
        _decodedTotal = 0;
        _seenPadding = false;
        _completed = false;
    }

    private void EnsureBuffers()
    {
        _quartetBuf ??= ArrayPool<byte>.Shared.Rent(QuartetBufferSize);
        _decodedBuf ??= ArrayPool<byte>.Shared.Rent(DecodedBufferSize);
    }

    private int DecodeFullQuartets(int fullQuartets)
    {
        ReadOnlySpan<byte> qSpan = _quartetBuf.AsSpan(0, fullQuartets);
        OperationStatus status = Base64.DecodeFromUtf8(
            qSpan,
            _decodedBuf.AsSpan(0, DecodedBufferSize),
            out int consumed,
            out int written,
            isFinalBlock: true);

        if (status != OperationStatus.Done || consumed != fullQuartets)
            ThrowHelper.ThrowInvalidBase64();

        bool padded = qSpan[^1] == (byte)'=';
        int remainder = _quartetPos - fullQuartets;
        if (padded)
        {
            if (!HasCanonicalPaddingBits(qSpan))
                ThrowHelper.ThrowInvalidBase64();
            _seenPadding = true;
            if (remainder > 0)
                ThrowHelper.ThrowInvalidBase64();
        }

        if (written > _maxDecodedBytes - _decodedTotal)
            throw new XmlProcessingException("Decoded Base64 byte count exceeded maximum permitted limit.", XmlProcessingFailureKind.MaxSizeExceeded);

        _decodedTotal += written;

        if (remainder > 0)
            _quartetBuf.AsSpan(fullQuartets, remainder).CopyTo(_quartetBuf);
        _quartetPos = remainder;

        return written;
    }

    /// <summary>
    /// Verifies that a whitespace-free UTF-8 Base64 payload uses canonical RFC 4648 zero padding bits
    /// and has a valid quartet-aligned length.
    /// </summary>
    public static bool HasCanonicalPaddingBits(ReadOnlySpan<byte> compactBase64)
    {
        if (compactBase64.IsEmpty)
            return true;
        if ((compactBase64.Length & 3) != 0)
            return false;
        if (compactBase64[^1] != (byte)'=')
            return true;
        byte c2 = compactBase64[^2];
        if (c2 == (byte)'=')
            return compactBase64[^3] is (byte)'A' or (byte)'Q' or (byte)'g' or (byte)'w';

        return c2 is (byte)'A' or (byte)'E' or (byte)'I' or (byte)'M'
            or (byte)'Q' or (byte)'U' or (byte)'Y' or (byte)'c'
            or (byte)'g' or (byte)'k' or (byte)'o' or (byte)'s'
            or (byte)'w' or (byte)'0' or (byte)'4' or (byte)'8';
    }

    /// <summary>
    /// Verifies that a UTF-16 Base64 payload (ignoring XML 1.0 whitespace: SP, HT, CR, LF) uses canonical
    /// RFC 4648 zero padding bits and has a valid quartet-aligned non-whitespace length.
    /// </summary>
    public static bool HasCanonicalPaddingBits(ReadOnlySpan<char> base64)
    {
        InspectBase64Chars(base64, out int nonWsLen, out char last1, out char last2, out char last3);
        return IsCanonicalCharPadding(nonWsLen, last1, last2, last3);
    }

    /// <summary>
    /// Strictly decodes a UTF-16 Base64 payload (ignoring XML 1.0 whitespace: SP, HT, CR, LF) into
    /// <paramref name="destination"/>, rejecting non-canonical RFC 4648 padding bits and invalid characters.
    /// On failure, zeroes any bytes written to <paramref name="destination"/> and sets
    /// <paramref name="bytesWritten"/> to <c>0</c>.
    /// </summary>
    public static bool TryDecodeStrict(ReadOnlySpan<char> base64, Span<byte> destination, out int bytesWritten)
    {
        InspectBase64Chars(base64, out int nonWsLen, out char last1, out char last2, out char last3);
        if (!IsCanonicalCharPadding(nonWsLen, last1, last2, last3))
        {
            bytesWritten = 0;
            return false;
        }

        if (nonWsLen == 0)
        {
            bytesWritten = 0;
            return true;
        }

        int padding = 0;
        if (last1 == '=')
        {
            padding = 1;
            if (last2 == '=') padding = 2;
        }
        int expectedLen = (nonWsLen / 4) * 3 - padding;
        if (expectedLen < 0 || expectedLen > destination.Length)
        {
            bytesWritten = 0;
            return false;
        }

        Span<byte> target = destination[..expectedLen];
        if (!Convert.TryFromBase64Chars(base64, target, out int written) || written != expectedLen)
        {
            CryptographicOperations.ZeroMemory(target);
            bytesWritten = 0;
            return false;
        }

        bytesWritten = written;
        return true;
    }

    /// <summary>
    /// Strictly decodes a UTF-8 Base64 payload (stripping strictly XML 1.0 whitespace: SP, HT, CR, LF) into
    /// <paramref name="destination"/>, rejecting non-canonical RFC 4648 padding bits and invalid bytes.
    /// On failure, zeroes any bytes written to <paramref name="destination"/> and sets
    /// <paramref name="bytesWritten"/> to <c>0</c>.
    /// </summary>
    public static bool TryDecodeStrict(ReadOnlySpan<byte> utf8Base64, Span<byte> destination, out int bytesWritten)
    {
        if (utf8Base64.IsEmpty)
        {
            bytesWritten = 0;
            return true;
        }

        if (utf8Base64.IndexOfAny(XmlWhitespace.Utf8SearchValues) < 0)
            return TryDecodeCompactUtf8Strict(utf8Base64, destination, out bytesWritten);

        byte[]? rented = utf8Base64.Length > 256 ? ArrayPool<byte>.Shared.Rent(utf8Base64.Length) : null;
        StackBuffer256<byte> stackStorage = default;
        Span<byte> compactBuf = rented is not null ? rented.AsSpan(0, utf8Base64.Length) : stackStorage.AsSpan(utf8Base64.Length);
        try
        {
            int compactLen = XmlEncoding.RemoveXmlWhitespace(utf8Base64, compactBuf);
            return TryDecodeCompactUtf8Strict(compactBuf[..compactLen], destination, out bytesWritten);
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
            else
                CryptographicOperations.ZeroMemory(compactBuf);
        }
    }

    private static bool TryDecodeCompactUtf8Strict(ReadOnlySpan<byte> compact, Span<byte> destination, out int bytesWritten)
    {
        if (compact.IsEmpty)
        {
            bytesWritten = 0;
            return true;
        }

        if ((compact.Length & 3) != 0 || !HasCanonicalPaddingBits(compact))
        {
            bytesWritten = 0;
            return false;
        }

        int padding = 0;
        if (compact[^1] == (byte)'=')
        {
            padding = 1;
            if (compact[^2] == (byte)'=') padding = 2;
        }
        int expectedLen = (compact.Length / 4) * 3 - padding;
        if (expectedLen < 0 || expectedLen > destination.Length)
        {
            bytesWritten = 0;
            return false;
        }

        Span<byte> target = destination[..expectedLen];
        OperationStatus status = Base64.DecodeFromUtf8(compact, target, out int consumed, out int written, isFinalBlock: true);
        if (status != OperationStatus.Done || consumed != compact.Length || written != expectedLen)
        {
            CryptographicOperations.ZeroMemory(target);
            bytesWritten = 0;
            return false;
        }

        bytesWritten = written;
        return true;
    }

    private static void InspectBase64Chars(
        ReadOnlySpan<char> base64,
        out int nonWsLen,
        out char last1,
        out char last2,
        out char last3)
    {
        nonWsLen = 0;
        last1 = '\0';
        last2 = '\0';
        last3 = '\0';
        for (int i = 0; i < base64.Length; i++)
        {
            char c = base64[i];
            if (!XmlWhitespace.IsXmlWhitespace(c))
            {
                nonWsLen++;
                last3 = last2;
                last2 = last1;
                last1 = c;
            }
        }
    }

    private static bool IsCanonicalCharPadding(int nonWsLen, char last1, char last2, char last3)
    {
        if (nonWsLen == 0)
            return true;
        if (nonWsLen < 4 || (nonWsLen & 3) != 0)
            return false;
        if (last1 != '=')
            return true;
        if (last2 == '=')
            return last3 is 'A' or 'Q' or 'g' or 'w';

        return last2 is 'A' or 'E' or 'I' or 'M'
            or 'Q' or 'U' or 'Y' or 'c'
            or 'g' or 'k' or 'o' or 's'
            or 'w' or '0' or '4' or '8';
    }
}
