using System.Buffers;
using System.IO.Compression;

namespace CoreXml.Packaging.Zip;

/// <summary>
/// Bounded 64 KiB pooled staging stream sitting in front of a deflate or stored ZIP entry writer.
/// Batches small UTF-8 XML token writes into 64 KiB blocks without buffering the full part,
/// and provides a zero-allocation synchronous <see cref="WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/> fast path for <see cref="Utf8XmlStreamWriter"/>.
/// </summary>
internal sealed class BufferedEntryWriteStream : Stream
{
    private const int DefaultBufferSize = 65536;

    private readonly Stream _destination;
    private readonly Action<long, uint> _onClose;
    private readonly bool _isDeflate;
    private byte[] _buffer;
    private int _buffered;
    private long _uncompressedLength;
    private uint _crc32;
    private bool _closed;

    public BufferedEntryWriteStream(Stream rawOutput, bool useDeflate, CompressionLevel compressionLevel, Action<long, uint> onClose)
    {
        _onClose = onClose;
        _isDeflate = useDeflate;
        _destination = useDeflate
            ? new DeflateStream(rawOutput, compressionLevel, leaveOpen: true)
            : rawOutput;
        _buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _uncompressedLength;
    public override long Position
    {
        get => _uncompressedLength;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (buffer.IsEmpty)
            return;

        _crc32 = Crc32Helper.Update(_crc32, buffer);
        _uncompressedLength += buffer.Length;

        if (_buffered == 0 && buffer.Length >= _buffer.Length)
        {
            _destination.Write(buffer);
            return;
        }

        if (buffer.Length <= _buffer.Length - _buffered)
        {
            buffer.CopyTo(_buffer.AsSpan(_buffered));
            _buffered += buffer.Length;
            return;
        }

        FlushBuffer();
        if (buffer.Length >= _buffer.Length)
        {
            _destination.Write(buffer);
        }
        else
        {
            buffer.CopyTo(_buffer);
            _buffered = buffer.Length;
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.AsSpan(offset, count));
        return Task.CompletedTask;
    }

    public override void Flush()
    {
        if (!_closed)
        {
            FlushBuffer();
            _destination.Flush();
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Flush();
        return Task.CompletedTask;
    }

    private void FlushBuffer()
    {
        if (_buffered > 0)
        {
            _destination.Write(_buffer, 0, _buffered);
            _buffered = 0;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (!_closed && disposing)
        {
            _closed = true;
            try
            {
                FlushBuffer();
                if (_isDeflate)
                    _destination.Dispose();
                _onClose(_uncompressedLength, _crc32);
            }
            finally
            {
                byte[] buf = _buffer;
                _buffer = [];
                if (buf.Length > 0)
                    ArrayPool<byte>.Shared.Return(buf, clearArray: true);
            }
        }
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>Counts bytes written to the underlying archive stream without taking ownership of it.</summary>
internal sealed class CountingWriteStream(Stream inner) : Stream
{
    public long BytesWritten { get; private set; }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => BytesWritten;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        BytesWritten += buffer.Length;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
