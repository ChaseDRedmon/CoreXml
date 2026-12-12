using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text.Xml.Serialization;

namespace System.Text.Xml.Compression;

/// <summary>Compresses one Zstandard frame directly into another pipe.</summary>
/// <remarks>
/// Single producer. Flushes make the current frame readable but do not end it.
/// Await completion to publish the trailer. When leaving the destination open,
/// synchronous completion appends the trailer and the caller must flush the destination.
/// Dispose after the last use to release the native encoder.
/// </remarks>
public sealed class ZstandardPipeWriter : PipeWriter, IDisposable, IAsyncDisposable
{
    private const int OutputBlock = 16 * 1024;
    private readonly ZstandardEncoder _encoder;
    private readonly int _flushThreshold;
    private readonly bool _leaveOpen;
    private readonly PipeCancellation _cancellation = new();
    private PipeWriter? _destination;
    private byte[]? _input;
    private long _written;
    private long _flushed;
    private long? _expected;
    private bool _disposed;
    private bool _closedByReader;
    private Exception? _failure;
    private bool _started;

    /// <summary>Starts a frame. The caller owns any dictionary supplied in <paramref name="options"/>.</summary>
    /// <param name="destination">The compressed output pipe.</param>
    /// <param name="options">The encoder configuration, retained across resets.</param>
    /// <param name="leaveOpen">Whether completion leaves the destination open.</param>
    /// <param name="flushThreshold">Maximum input chunk for WriteAsync. A synchronous producer controls its own flush points.</param>
    public ZstandardPipeWriter(PipeWriter destination, ZstandardCompressionOptions? options = null,
        bool leaveOpen = true, int flushThreshold = 16 * 1024)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(flushThreshold);
        _encoder = options is null ? new ZstandardEncoder() : new ZstandardEncoder(options);
        _destination = destination;
        _flushThreshold = flushThreshold;
        _leaveOpen = leaveOpen;
    }

    /// <summary>Reuses the completed encoder configuration for a new frame and destination.</summary>
    public void Reset(PipeWriter destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_destination is not null)
            throw new InvalidOperationException("Complete the previous frame before resetting the writer.");
        _destination = destination;
        _cancellation.Reset();
        _written = _flushed = 0;
        _expected = null;
        _closedByReader = _started = false;
        _failure = null;
    }

    /// <summary>Sets the exact uncompressed length before starting this frame.</summary>
    public void SetSourceLength(long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        CheckNotStarted();
        _encoder.SetSourceLength(length);
        _expected = length;
    }

    /// <summary>Uses a raw prefix for this frame only. Keep it unchanged until completion.</summary>
    public void SetPrefix(ReadOnlyMemory<byte> prefix)
    {
        CheckNotStarted();
        _encoder.SetPrefix(prefix);
    }

    /// <inheritdoc/>
    public override bool CanGetUnflushedBytes => true;

    /// <summary>Gets the uncompressed byte count since the last successful flush.</summary>
    public override long UnflushedBytes => _written - _flushed;

    /// <inheritdoc/>
    public override Memory<byte> GetMemory(int sizeHint = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        CheckActive();
        if (_input is null || _input.Length < sizeHint)
        {
            ReturnInput();
            _input = ArrayPool<byte>.Shared.Rent(Math.Max(sizeHint, Math.Min(_flushThreshold, OutputBlock)));
        }
        return _input;
    }

    /// <inheritdoc/>
    public override Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

    /// <inheritdoc/>
    public override void Advance(int bytes)
    {
        CheckActive();
        if (_input is null || (uint)bytes > (uint)_input.Length)
            throw new ArgumentOutOfRangeException(nameof(bytes));
        if (bytes != 0)
            Encode(_input.AsSpan(0, bytes), final: false);
    }

    /// <inheritdoc/>
    public override async ValueTask<FlushResult> WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        CheckActive();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            while (true)
            {
                int count = Math.Min(source.Length, _flushThreshold);
                if (count != 0)
                    Encode(source.Span[..count], final: false);
                source = source[count..];
                FlushResult result = await FlushAsync(cancellationToken).ConfigureAwait(false);
                if (source.IsEmpty) return result;
                if (result.IsCanceled || result.IsCompleted)
                {
                    // FlushResult carries no consumed count. Never let a later
                    // completion publish the prefix as a successful whole frame.
                    Exception error = result.IsCanceled
                        ? new OperationCanceledException(cancellationToken)
                        : new IOException("The destination stopped reading within a write.");
                    await EndAsync(error, default).ConfigureAwait(false);
                    return result;
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        catch (Exception ex)
        {
            await EndAsync(ex, default).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    public override async ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
    {
        CheckActive();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (UnflushedBytes != 0)
            {
                while (true)
                {
                    OperationStatus status = _encoder.Flush(_destination.GetSpan(OutputBlock), out int written);
                    _destination.Advance(written);
                    if (status == OperationStatus.Done) break;
                    if (status != OperationStatus.DestinationTooSmall || written == 0)
                        throw new InvalidDataException("Failed to flush the Zstandard frame.");
                }
            }

            FlushResult result = await PublishAsync(_destination, cancellationToken).ConfigureAwait(false);
            _closedByReader = result.IsCompleted;
            if (!result.IsCanceled) _flushed = _written;
            return result;
        }
        catch (Exception ex)
        {
            _failure = ex;
            throw;
        }
    }

    /// <inheritdoc/>
    public override void CancelPendingFlush() => _cancellation.Cancel();

    private async ValueTask<FlushResult> PublishAsync(PipeWriter destination, CancellationToken cancellationToken)
    {
        if (_cancellation.Consume()) return new FlushResult(isCanceled: true, isCompleted: false);
        try
        {
            return await destination.FlushAsync(_cancellation.TokenFor(cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cancellation.Consume())
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new FlushResult(isCanceled: true, isCompleted: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>Serializes one XML document, closes the frame and flushes its trailer.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public async Task SerializeAsync<T>(T value, XmlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        CheckNotStarted();
        try
        {
            await XmlSerializer.SerializeAsync(this, value, options, cancellationToken).ConfigureAwait(false);
            await EndAsync(null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await EndAsync(ex, default).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Serializes one document with context metadata, closes the frame and flushes its trailer.</summary>
    public async Task SerializeAsync<T>(T value, XmlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        CheckNotStarted();
        try
        {
            await XmlSerializer.SerializeAsync(this, value, context, cancellationToken).ConfigureAwait(false);
            await EndAsync(null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await EndAsync(ex, default).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Ends this frame. With a caller-owned pipe the caller must flush it. Supply a failure to abort the frame.</summary>
    public override void Complete(Exception? exception = null)
    {
        if (_destination is not { } destination) return;
        try
        {
            exception ??= _failure;
            if (exception is null && !_closedByReader)
                Encode([], final: true);
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            ReleaseFrame();
            if (!_leaveOpen) destination.Complete(exception);
        }
    }

    /// <summary>Ends the frame and flushes the destination, or aborts the frame when given an exception.</summary>
    public override ValueTask CompleteAsync(Exception? exception = null) => EndAsync(exception, default);

    private async ValueTask EndAsync(Exception? failure, CancellationToken cancellationToken)
    {
        if (_destination is not { } destination) return;
        try
        {
            failure ??= _failure;
            if (failure is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_closedByReader) throw new IOException("The destination stopped reading before the frame was complete.");
                Encode([], final: true);
                FlushResult result = await PublishAsync(destination, cancellationToken).ConfigureAwait(false);
                if (result.IsCanceled) throw new OperationCanceledException(cancellationToken);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            ReleaseFrame();
            if (!_leaveOpen) await destination.CompleteAsync(failure).ConfigureAwait(false);
        }
    }

    /// <summary>Completes synchronously and releases the encoder.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        try { Complete(); }
        finally
        {
            _disposed = true;
            _encoder.Dispose();
        }
    }

    /// <summary>Completes asynchronously and releases the encoder.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try { await CompleteAsync().ConfigureAwait(false); }
        finally
        {
            _disposed = true;
            _encoder.Dispose();
        }
    }

    private void Encode(ReadOnlySpan<byte> source, bool final)
    {
        _started = true;
        try
        {
            _written = checked(_written + source.Length);
            if (_expected is long expected && (_written > expected || (final && _written != expected)))
                throw new InvalidDataException("The uncompressed length differs from the declared source length.");

            while (true)
            {
                OperationStatus status = _encoder.Compress(source, _destination!.GetSpan(OutputBlock),
                    out int consumed, out int written, final);
                _destination.Advance(written);
                source = source[consumed..];
                if (status == OperationStatus.Done && source.IsEmpty) return;
                if (status != OperationStatus.DestinationTooSmall || (consumed == 0 && written == 0))
                    throw new InvalidDataException("Failed to compress the Zstandard frame.");
            }
        }
        catch (Exception ex)
        {
            _failure = ex;
            throw;
        }
    }

    [MemberNotNull(nameof(_destination))]
    private void CheckActive()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_destination is null || _failure is not null || _closedByReader)
            throw new InvalidOperationException("The compressor is no longer writable.");
    }

    private void CheckNotStarted()
    {
        CheckActive();
        if (_started) throw new InvalidOperationException("The frame has already started.");
    }

    private void ReleaseFrame()
    {
        _destination = null;
        _cancellation.Dispose();
        _failure = null;
        _flushed = _written;
        ReturnInput();
        _encoder.Reset();
    }

    private void ReturnInput()
    {
        if (_input is not null)
        {
            ArrayPool<byte>.Shared.Return(_input, clearArray: true);
            _input = null;
        }
    }
}
