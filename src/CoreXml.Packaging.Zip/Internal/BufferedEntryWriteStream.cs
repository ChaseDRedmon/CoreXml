using System.Buffers;
using System.IO.Compression;
using CoreXml.Internal;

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
    private readonly CountingWriteStream _rawOutput;
    private readonly Action<long, uint> _onClose;
    private readonly Action _onAbort;
    private readonly bool _isDeflate;
    private byte[] _buffer;
    private int _buffered;
    private long _uncompressedLength;
    private uint _crc32;
    private bool _closed;
    private bool _faulted;
    private bool _aborted;

    public BufferedEntryWriteStream(
        CountingWriteStream rawOutput,
        bool useDeflate,
        CompressionLevel compressionLevel,
        Action<long, uint> onClose,
        Action onAbort)
    {
        _rawOutput = rawOutput;
        _onClose = onClose;
        _onAbort = onAbort;
        _isDeflate = useDeflate;
        _destination = useDeflate
            ? new DeflateStream(rawOutput, compressionLevel, leaveOpen: true)
            : rawOutput;
        try
        {
            _buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        }
        catch
        {
            if (_isDeflate)
            {
                _rawOutput.Abort();
                _destination.Dispose();
            }
            throw;
        }
    }

    internal void Abort()
    {
        _aborted = true;
        _rawOutput.Abort();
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
        if (_faulted || _aborted)
            throw new InvalidOperationException("The ZIP entry stream has faulted or been aborted.");
        if (buffer.IsEmpty)
            return;

        if (_buffered == 0 && buffer.Length >= _buffer.Length)
        {
            WriteToDestination(buffer);
            _crc32 = XmlCrc32.Update(_crc32, buffer);
            _uncompressedLength += buffer.Length;
            return;
        }

        if (buffer.Length <= _buffer.Length - _buffered)
        {
            buffer.CopyTo(_buffer.AsSpan(_buffered));
            _buffered += buffer.Length;
            _crc32 = XmlCrc32.Update(_crc32, buffer);
            _uncompressedLength += buffer.Length;
            return;
        }

        FlushBuffer();
        if (buffer.Length >= _buffer.Length)
        {
            WriteToDestination(buffer);
        }
        else
        {
            buffer.CopyTo(_buffer);
            _buffered = buffer.Length;
        }

        _crc32 = XmlCrc32.Update(_crc32, buffer);
        _uncompressedLength += buffer.Length;
    }

    private void WriteToDestination(ReadOnlySpan<byte> data)
    {
        try
        {
            _destination.Write(data);
        }
        catch
        {
            _faulted = true;
            _rawOutput.Abort();
            throw;
        }
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            _faulted = true;
            _rawOutput.Abort();
            cancellationToken.ThrowIfCancellationRequested();
        }
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            _faulted = true;
            _rawOutput.Abort();
            cancellationToken.ThrowIfCancellationRequested();
        }
        Write(buffer.AsSpan(offset, count));
        return Task.CompletedTask;
    }

    public override void Flush()
    {
        if (!_closed && !_faulted && !_aborted)
        {
            FlushBuffer();
            try
            {
                _destination.Flush();
            }
            catch
            {
                _faulted = true;
                _rawOutput.Abort();
                throw;
            }
        }
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            _faulted = true;
            _rawOutput.Abort();
            cancellationToken.ThrowIfCancellationRequested();
        }
        Flush();
        return Task.CompletedTask;
    }

    private void FlushBuffer()
    {
        if (_buffered > 0)
        {
            int count = _buffered;
            _buffered = 0;
            try
            {
                _destination.Write(_buffer, 0, count);
            }
            catch
            {
                _faulted = true;
                _rawOutput.Abort();
                throw;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (!_closed && disposing)
        {
            _closed = true;
            bool commit = !_aborted && !_faulted;
            bool deflateDisposed = false;
            try
            {
                if (commit)
                {
                    FlushBuffer();
                    if (_isDeflate)
                    {
                        deflateDisposed = true;
                        _destination.Dispose();
                    }
                    _onClose(_uncompressedLength, _crc32);
                }
                else
                {
                    _rawOutput.Abort();
                }
            }
            catch
            {
                commit = false;
                _faulted = true;
                _rawOutput.Abort();
                throw;
            }
            finally
            {
                if (_isDeflate && !deflateDisposed)
                {
                    // _rawOutput is already aborted so DeflateStream.Dispose() releases the native zlib
                    // handle without forwarding trailer bytes to the archive stream.
                    try
                    {
                        _destination.Dispose();
                    }
                    catch
                    {
                        // Do not mask the primary failure or skip buffer zeroing / active-entry cleanup.
                    }
                }

                byte[] buf = _buffer;
                _buffer = [];
                if (buf.Length > 0)
                    XmlZeroingArrayPool.Return(buf);

                if (!commit)
                    _onAbort();
            }
        }
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>Counts bytes written to the underlying archive stream, optionally owning stream disposal and supporting abort.</summary>
internal sealed class CountingWriteStream(Stream inner, bool leaveOpen = true) : Stream
{
    private bool _aborted;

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

    internal void Abort() => _aborted = true;

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (_aborted)
            return;
        inner.Write(buffer);
        BytesWritten += buffer.Length;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
        if (!_aborted)
            inner.Flush();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !leaveOpen)
            inner.Dispose();
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
