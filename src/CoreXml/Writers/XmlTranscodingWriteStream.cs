using System.Buffers;
using System.Text;

namespace CoreXml;

/// <summary>
/// Bounded streaming UTF-8-to-target-<see cref="Encoding"/> write adapter for <see cref="XmlSerializer"/>.
/// Call <see cref="Finish"/> or <see cref="FinishAsync"/> after serialization completes to commit any trailing
/// codec state; <see cref="Stream.Dispose()"/> releases pooled buffers without emitting additional bytes or closing the destination stream.
/// </summary>
public sealed class XmlTranscodingWriteStream : Stream
{
    private const int Block = 4096;
    private const int MaxWrite = 16 * 1024;
    private static readonly UTF8Encoding s_utf8 = new(false, true);
    private static readonly byte[] s_utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] s_utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] s_utf16BeBom = [0xFE, 0xFF];
    private static readonly byte[] s_utf32LeBom = [0xFF, 0xFE, 0x00, 0x00];
    private static readonly byte[] s_utf32BeBom = [0x00, 0x00, 0xFE, 0xFF];
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "Caller owns the destination Stream lifetime; XmlTranscodingWriteStream leaves the destination stream open.")]
    private readonly Stream _destination;
    private readonly Encoding _encoding;
    private readonly bool _ascii;
    private readonly bool _synchronous;
    private readonly CancellationToken _token;
    private bool _preamble;
    private bool _possibleTail;
    private bool _closed;
    private bool _faulted;
    private Decoder? _decoder;
    private Encoder? _encoder;
    private char[]? _chars;
    private byte[]? _bytes;
    private int _offset;
    private int _remaining;

    /// <summary>Initializes a new <see cref="XmlTranscodingWriteStream"/> writing transcoded XML to <paramref name="destination"/>.</summary>
    public XmlTranscodingWriteStream(
        Stream destination,
        Encoding encoding,
        bool emitPreamble = false,
        bool synchronous = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(encoding);
        _destination = destination;
        _encoding = encoding;
        _ascii = encoding.CodePage is 20127 or 28591 or 1252;
        _preamble = emitPreamble;
        _synchronous = synchronous;
        _token = cancellationToken;
    }

    /// <inheritdoc />
    public override bool CanWrite => !_closed;
    /// <inheritdoc />
    public override bool CanRead => false;
    /// <inheritdoc />
    public override bool CanSeek => false;
    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    // The serializer can request intermediate flushes while a UTF-8 sequence
    // is split. Do not finalize the codecs or flush the caller's transport.
    /// <inheritdoc />
    public override void Flush() => Check();

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check();
        return Task.CompletedTask;
    }

    private void Check()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_faulted)
            ThrowHelper.ThrowInvalidOperationException("The transcoding stream is faulted.");
        _token.ThrowIfCancellationRequested();
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        Write(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer) => WriteCore(buffer, finish: false);

    /// <summary>Synchronously flushes any pending transcoder state (such as trailing shift sequences) to the destination stream.</summary>
    public void Finish()
    {
        WriteCore(default, finish: true);
        _closed = true;
    }

    private void WriteCore(ReadOnlySpan<byte> buffer, bool finish)
    {
        Check();
        try
        {
            if (_preamble)
            {
                _preamble = false;
                ReadOnlySpan<byte> preamble = _encoding.Preamble;
                if (!preamble.IsEmpty)
                {
                    _destination.Write(preamble);
                    Check();
                }
            }
            if (buffer.IsEmpty && (!finish || _decoder is null)) return;
            bool done;
            do
            {
                int count = Next(buffer, finish, out int consumed, out bool direct, out done);
                if (count > 0)
                {
                    _destination.Write(direct ? buffer[..count] : _bytes.AsSpan(0, count));
                    Check();
                }
                buffer = buffer[consumed..];
            } while (!done);
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!_synchronous) return WriteCoreAsync(buffer, false, cancellationToken);
        // The synchronous fast plan writes via the same incremental serializer.
        // All output is synchronous and the producer has no asynchronous source.
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return default;
    }

    /// <summary>Asynchronously flushes any pending transcoder state (such as trailing shift sequences) to the destination stream.</summary>
    public ValueTask FinishAsync(CancellationToken cancellationToken = default)
    {
        CancellationToken effective = cancellationToken.CanBeCanceled ? cancellationToken : _token;
        if (_synchronous)
        {
            effective.ThrowIfCancellationRequested();
            Finish();
            return default;
        }
        return FinishCoreAsync(effective);
    }

    private async ValueTask FinishCoreAsync(CancellationToken cancellationToken)
    {
        await WriteCoreAsync(default, true, cancellationToken).ConfigureAwait(false);
        _closed = true;
    }

    private async ValueTask WriteCoreAsync(ReadOnlyMemory<byte> buffer, bool finish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check();

        CancellationTokenSource? linked = null;
        CancellationToken effectiveToken;
        if (_token.CanBeCanceled && cancellationToken.CanBeCanceled && _token != cancellationToken)
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(_token, cancellationToken);
            effectiveToken = linked.Token;
        }
        else
        {
            effectiveToken = cancellationToken.CanBeCanceled ? cancellationToken : _token;
        }

        try
        {
            if (_preamble)
            {
                _preamble = false;
                ReadOnlyMemory<byte> preamble = GetPreambleMemory();
                if (!preamble.IsEmpty)
                {
                    await _destination.WriteAsync(preamble, effectiveToken).ConfigureAwait(false);
                    Check();
                }
            }
            if (buffer.IsEmpty && (!finish || _decoder is null)) return;
            bool done;
            do
            {
                int count = Next(buffer.Span, finish, out int consumed, out bool direct, out done);
                if (count > 0)
                {
                    await _destination.WriteAsync(direct ? buffer[..count] : _bytes.AsMemory(0, count),
                        effectiveToken).ConfigureAwait(false);
                    Check();
                }
                buffer = buffer[consumed..];
            } while (!done);
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            linked?.Dispose();
        }
    }

    private ReadOnlyMemory<byte> GetPreambleMemory()
    {
        ReadOnlySpan<byte> preamble = _encoding.Preamble;
        if (preamble.IsEmpty) return ReadOnlyMemory<byte>.Empty;
        if (preamble.SequenceEqual(s_utf8Bom)) return s_utf8Bom;
        if (preamble.SequenceEqual(s_utf16LeBom)) return s_utf16LeBom;
        if (preamble.SequenceEqual(s_utf16BeBom)) return s_utf16BeBom;
        if (preamble.SequenceEqual(s_utf32LeBom)) return s_utf32LeBom;
        if (preamble.SequenceEqual(s_utf32BeBom)) return s_utf32BeBom;
        return _encoding.GetPreamble();
    }

    private int Next(ReadOnlySpan<byte> input, bool finish, out int consumed, out bool direct, out bool done)
    {
        consumed = 0;
        direct = false;
        if (_remaining == 0)
        {
            // A prior chunk ending in a non-ASCII byte may leave a partial
            // sequence. Always pass the next block through that decoder.
            if (_ascii && !_possibleTail && !finish)
            {
                int count = Math.Min(MaxWrite, input.Length);
                if (Ascii.IsValid(input[..count]))
                {
                    direct = true;
                    done = count == input.Length;
                    consumed = count;
                    return count;
                }
            }

            _decoder ??= s_utf8.GetDecoder();
            _chars ??= ArrayPool<char>.Shared.Rent(Block);
            _decoder.Convert(input, _chars.AsSpan(0, Block), finish, out consumed, out _remaining, out _);
            _possibleTail = consumed != 0 && input[consumed - 1] >= 0x80;
            _offset = 0;
        }

        _encoder ??= _encoding.GetEncoder();
        _bytes ??= ArrayPool<byte>.Shared.Rent(MaxWrite);
        _encoder.Convert(_chars.AsSpan(_offset, _remaining), _bytes.AsSpan(0, MaxWrite), finish,
            out int used, out int written, out bool complete);
        _offset += used;
        _remaining -= used;
        done = complete && consumed == input.Length;
        return written;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        _closed = true;
        if (_chars is { } chars)
        {
            _chars = null;
            CoreXml.Internal.ZeroingArrayPool.Return(chars);
        }
        if (_bytes is { } bytes)
        {
            _bytes = null;
            CoreXml.Internal.ZeroingArrayPool.Return(bytes);
        }
        base.Dispose(disposing);
    }
}
