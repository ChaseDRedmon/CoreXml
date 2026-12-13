using System.Buffers;

namespace System.Text.Xml.Internal.Writer;

// One UTF-8 producer, one borrowed output stream. Finish commits pending codec
// state only after the serializer succeeds. Dispose never emits more bytes.
internal sealed class XmlTranscodingWriteStream : Stream
{
    private const int Block = 4096;
    private const int MaxWrite = 16 * 1024;
    private static readonly UTF8Encoding s_utf8 = new(false, true);
    private readonly Stream _destination;
    private readonly Encoding _encoding;
    private readonly bool _ascii;
    private readonly bool _synchronous;
    private readonly CancellationToken _token;
    private bool _preamble;
    private bool _possibleTail;
    private bool _closed;
    private Decoder? _decoder;
    private Encoder? _encoder;
    private char[]? _chars;
    private byte[]? _bytes;
    private int _offset;
    private int _remaining;

    internal XmlTranscodingWriteStream(Stream destination, Encoding encoding, bool preamble,
        bool synchronous, CancellationToken cancellationToken)
    {
        _destination = destination;
        _encoding = encoding;
        _ascii = encoding.CodePage is 20127 or 28591 or 1252;
        _preamble = preamble;
        _synchronous = synchronous;
        _token = cancellationToken;
    }

    public override bool CanWrite => !_closed;
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    // The serializer can request intermediate flushes while a UTF-8 sequence
    // is split. Do not finalize the codecs or flush the caller's transport.
    public override void Flush() => Check();
    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check();
        return Task.CompletedTask;
    }

    private void Check()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _token.ThrowIfCancellationRequested();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer) => WriteCore(buffer, finish: false);

    internal void Finish()
    {
        WriteCore(default, finish: true);
        _closed = true;
    }

    private void WriteCore(ReadOnlySpan<byte> buffer, bool finish)
    {
        Check();
        if (_preamble)
        {
            _preamble = false;
            _destination.Write(_encoding.Preamble);
            Check();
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

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!_synchronous) return WriteCoreAsync(buffer, false, cancellationToken);
        // The synchronous fast plan writes via the same incremental serializer.
        // All output is synchronous and the producer has no asynchronous source.
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return default;
    }

    internal async ValueTask FinishAsync()
    {
        await WriteCoreAsync(default, true, _token).ConfigureAwait(false);
        _closed = true;
    }

    private async ValueTask WriteCoreAsync(ReadOnlyMemory<byte> buffer, bool finish, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Check();
        if (_preamble)
        {
            _preamble = false;
            await _destination.WriteAsync(_encoding.GetPreamble(), cancellationToken).ConfigureAwait(false);
            Check();
        }
        if (buffer.IsEmpty && (!finish || _decoder is null)) return;
        bool done;
        do
        {
            int count = Next(buffer.Span, finish, out int consumed, out bool direct, out done);
            if (count > 0)
            {
                await _destination.WriteAsync(direct ? buffer[..count] : _bytes.AsMemory(0, count),
                    cancellationToken).ConfigureAwait(false);
                Check();
            }
            buffer = buffer[consumed..];
        } while (!done);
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

    protected override void Dispose(bool disposing)
    {
        _closed = true;
        if (_chars is { } chars)
        {
            _chars = null;
            ArrayPool<char>.Shared.Return(chars, clearArray: true);
        }
        if (_bytes is { } bytes)
        {
            _bytes = null;
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
        base.Dispose(disposing);
    }
}
