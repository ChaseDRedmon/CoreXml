namespace System.Text.Xml.Manufacturing;

internal sealed class SlidingUtf8XmlReader : IDisposable
{
    private readonly Utf8XmlStreamBuffer _streamBuffer;
    private readonly bool _privacySafe;
    private int _prevConsumed = -1;
    private Utf8XmlReaderState _state;
    private bool _disposed;

    internal SlidingUtf8XmlReader(
        Stream stream,
        Utf8XmlReaderOptions options,
        int initialBufferSize,
        int maxBufferSize,
        bool privacySafe)
    {
        ArgumentNullException.ThrowIfNull(stream);
        int effectiveMax = maxBufferSize > 0 ? maxBufferSize : initialBufferSize;
        _privacySafe = privacySafe;
        _streamBuffer = new Utf8XmlStreamBuffer(
            stream,
            initialBufferSize,
            effectiveMax,
            leaveOpen: true,
            zeroBuffersOnDispose: true);
        _state = new Utf8XmlReaderState(options);
    }

    internal long TotalBytesRead => _streamBuffer.BytesRead;

    internal ReadOnlySpan<byte> GetNextChunk(out bool isFinal, out Utf8XmlReaderState state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_streamBuffer.IsEndOfStream &&
            (_streamBuffer.Buffer.Length < _streamBuffer.BufferCapacity / 2 || _prevConsumed == 0))
        {
            if (!_streamBuffer.TryFill() && _streamBuffer.IsBufferLimitReached)
            {
                throw ManufacturingDiagnostics.Create(
                    ManufacturingFailureKind.LimitExceeded,
                    "MFG_BUFFER_LIMIT",
                    "A single XML token exceeded the configured streaming buffer limit.",
                    _privacySafe);
            }
        }

        isFinal = _streamBuffer.IsEndOfStream;
        state = _state;
        return _streamBuffer.Buffer;
    }

    internal bool CommitAndContinue(long consumed, Utf8XmlReaderState state, bool isFinal)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int available = _streamBuffer.Buffer.Length;
        if (consumed < 0 || consumed > available)
        {
            throw ManufacturingDiagnostics.Create(
                ManufacturingFailureKind.InvalidXml,
                "MFG_READER_CURSOR",
                "Streaming XML reader reported an invalid buffer consumption count.",
                _privacySafe);
        }

        int step = (int)consumed;
        _streamBuffer.Advance(step);
        _prevConsumed = step;
        _state = state;

        if (isFinal && _streamBuffer.Buffer.IsEmpty)
            return false;

        if (isFinal && step == 0)
            return false;

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _streamBuffer.Dispose();
    }
}
