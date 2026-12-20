using System.Buffers;

namespace System.Text.Xml.Manufacturing;

internal sealed class SlidingUtf8XmlReader : IDisposable
{
    private readonly Stream _stream;
    private readonly int _maxBufferSize;
    private readonly bool _privacySafe;
    private byte[] _buffer;
    private int _offset;
    private int _count;
    private bool _eof;
    private int _prevConsumed = -1;
    private Utf8XmlReaderState _state;
    private long _totalBytesRead;
    private bool _disposed;

    internal SlidingUtf8XmlReader(
        Stream stream,
        Utf8XmlReaderOptions options,
        int initialBufferSize,
        int maxBufferSize,
        bool privacySafe)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _stream = stream;
        _maxBufferSize = maxBufferSize > 0 ? maxBufferSize : initialBufferSize;
        int actualInitial = Math.Min(initialBufferSize, _maxBufferSize);
        _privacySafe = privacySafe;
        _buffer = ArrayPool<byte>.Shared.Rent(actualInitial);
        _state = new Utf8XmlReaderState(options);
    }

    internal long TotalBytesRead => _totalBytesRead;

    internal ReadOnlySpan<byte> GetNextChunk(out bool isFinal, out Utf8XmlReaderState state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_eof && _count == _buffer.Length && _prevConsumed == 0)
        {
            GrowBuffer();
        }

        if (_offset > 0 && _count > 0)
        {
            Buffer.BlockCopy(_buffer, _offset, _buffer, 0, _count);
            _offset = 0;
        }
        else if (_count == 0)
        {
            _offset = 0;
        }

        if (!_eof && (_count < _buffer.Length / 2 || (_prevConsumed == 0 && _count < _buffer.Length)))
        {
            int available = _buffer.Length - _count;
            int read = _stream.Read(_buffer, _count, available);
            if (read == 0)
            {
                _eof = true;
            }
            else
            {
                _count += read;
                _totalBytesRead += read;
            }
        }

        isFinal = _eof;
        state = _state;
        return _buffer.AsSpan(_offset, _count);
    }

    internal bool CommitAndContinue(long consumed, Utf8XmlReaderState state, bool isFinal)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (consumed < 0 || consumed > _count)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.InvalidXml,
                "MFG_READER_CURSOR",
                "Streaming XML reader reported an invalid buffer consumption count.",
                _privacySafe);
        }

        int step = (int)consumed;
        _offset += step;
        _count -= step;
        _prevConsumed = step;
        _state = state;

        if (isFinal && _count == 0)
            return false;

        if (isFinal && step == 0)
            return false;

        return true;
    }

    private void GrowBuffer()
    {
        if (_buffer.Length >= _maxBufferSize)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.LimitExceeded,
                "MFG_BUFFER_LIMIT",
                "A single XML token exceeded the configured streaming buffer limit.",
                _privacySafe);
        }

        long doubled = (long)_buffer.Length * 2;
        int nextSize = (int)Math.Min(doubled, _maxBufferSize);
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
        if (_count > 0)
            Buffer.BlockCopy(_buffer, _offset, grown, 0, _count);

        ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
        _buffer = grown;
        _offset = 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ArrayPool<byte>.Shared.Return(_buffer, clearArray: true);
        _buffer = [];
    }
}
