using System.Buffers;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;

namespace CoreXml.Compression;

/// <summary>Pulls concatenated Zstandard frames from a compressed pipe, exposing decompressed bytes.</summary>
/// <remarks>
/// Single consumer. Process or copy the returned sequence before advancing.
/// Consumed segments are cleared and returned to the pool. Unconsumed bytes are
/// retained across reads. Dispose after the last use to release the native decoder.
/// </remarks>
public sealed class ZstandardPipeReader : PipeReader, IDisposable
{
    private const int BlockSize = 16 * 1024;
    private const int DefaultMaxWindowLog2 = 24;
    private const int MaxConsecutiveEmptyFrames = 16;
    private const long MinZeroOutputCompressedBytes = 4096L;
    private const long MaxZeroOutputCompressedBytes = 1024L * 1024L;
    private readonly ZstandardDecoder _decoder;
    private readonly bool _leaveOpen;
    private readonly long _maxDecompressedBytes;
    private readonly long _maxCompressedBytes;
    private readonly long _baseZeroOutputCompressedBytes;
    private readonly PipeCancellation _cancellation = new();
    private PipeReader? _source;
    private ReadOnlyMemory<byte> _prefix;
    private Block? _head;
    private Block? _tail;
    private Block? _spare;
    private int _offset;
    private long _produced;
    private long _compressedConsumed;
    private long _frameProduced;
    private int _consecutiveEmptyFrames;
    private long _totalZeroOutputCompressedBytes;
    private long _buffered;
    private long _examined;
    private bool _inFrame;
    private bool _hasFrame;
    private bool _drain;
    private bool _canceled;
    private bool _eof;
    private bool _reading;
    private bool _outstanding;
    private bool _disposed;
    private bool _faulted;
    private Exception? _failure;

    /// <summary>Gets the conservative default maximum decompressed byte limit (16 MiB) applied by the 1-, 2-, and 3-argument constructors.</summary>
    public const long DefaultMaxDecompressedBytes = 16L * 1024 * 1024;

    /// <summary>Creates a pull decoder for one or more concatenated frames with the conservative 16 MiB <see cref="DefaultMaxDecompressedBytes"/> cap.</summary>
    /// <param name="source">Compressed input. Use PipeReader.Create for an existing read-only sequence.</param>
    public ZstandardPipeReader(PipeReader source)
        : this(source, options: null, leaveOpen: true, DefaultMaxDecompressedBytes, long.MaxValue)
    {
    }

    /// <summary>Creates a pull decoder for one or more concatenated frames with the conservative 16 MiB <see cref="DefaultMaxDecompressedBytes"/> cap.</summary>
    /// <param name="source">Compressed input. Use PipeReader.Create for an existing read-only sequence.</param>
    /// <param name="leaveOpen">Whether completion leaves the source open.</param>
    public ZstandardPipeReader(PipeReader source, bool leaveOpen)
        : this(source, options: null, leaveOpen, DefaultMaxDecompressedBytes, long.MaxValue)
    {
    }

    /// <summary>Creates a pull decoder for one or more concatenated frames with the conservative 16 MiB <see cref="DefaultMaxDecompressedBytes"/> cap.</summary>
    /// <param name="source">Compressed input. Use PipeReader.Create for an existing read-only sequence.</param>
    /// <param name="options">Decoder configuration. Keep any dictionary alive through the last use.</param>
    public ZstandardPipeReader(PipeReader source, ZstandardDecompressionOptions? options)
        : this(source, options, leaveOpen: true, DefaultMaxDecompressedBytes, long.MaxValue)
    {
    }

    /// <summary>Creates a pull decoder for one or more concatenated frames with the conservative 16 MiB <see cref="DefaultMaxDecompressedBytes"/> cap.</summary>
    /// <param name="source">Compressed input. Use PipeReader.Create for an existing read-only sequence.</param>
    /// <param name="options">Decoder configuration. Keep any dictionary alive through the last use.</param>
    /// <param name="leaveOpen">Whether completion leaves the source open.</param>
    public ZstandardPipeReader(PipeReader source, ZstandardDecompressionOptions? options, bool leaveOpen)
        : this(source, options, leaveOpen, DefaultMaxDecompressedBytes, long.MaxValue)
    {
    }

    /// <summary>Creates a pull decoder for one or more concatenated frames.</summary>
    /// <param name="source">Compressed input. Use PipeReader.Create for an existing read-only sequence.</param>
    /// <param name="options">Decoder configuration. Keep any dictionary alive through the last use.</param>
    /// <param name="leaveOpen">Whether completion leaves the source open.</param>
    /// <param name="maxDecompressedBytes">Maximum output across all frames since construction or reset.</param>
    public ZstandardPipeReader(PipeReader source, ZstandardDecompressionOptions? options = null,
        bool leaveOpen = true, long maxDecompressedBytes = long.MaxValue)
        : this(source, options, leaveOpen, maxDecompressedBytes, long.MaxValue)
    {
    }

    /// <summary>Creates a pull decoder for one or more concatenated frames with explicit decompressed and compressed byte limits.</summary>
    /// <param name="source">Compressed input. Use PipeReader.Create for an existing read-only sequence.</param>
    /// <param name="options">Decoder configuration. Keep any dictionary alive through the last use.</param>
    /// <param name="leaveOpen">Whether completion leaves the source open.</param>
    /// <param name="maxDecompressedBytes">Maximum output across all frames since construction or reset.</param>
    /// <param name="maxCompressedBytes">Maximum compressed input bytes consumed across all frames since construction or reset.</param>
    public ZstandardPipeReader(
        PipeReader source,
        ZstandardDecompressionOptions? options,
        bool leaveOpen,
        long maxDecompressedBytes,
        long maxCompressedBytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDecompressedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxCompressedBytes);
        _source = source;
        _decoder = options is null
            ? new ZstandardDecoder(new ZstandardDecompressionOptions { MaxWindowLog2 = DefaultMaxWindowLog2 })
            : new ZstandardDecoder(options);
        _leaveOpen = leaveOpen;
        _maxDecompressedBytes = maxDecompressedBytes;
        _maxCompressedBytes = maxCompressedBytes;
        _baseZeroOutputCompressedBytes = Math.Clamp(maxDecompressedBytes, MinZeroOutputCompressedBytes, MaxZeroOutputCompressedBytes);
    }

    /// <summary>Reuses the decoder configuration on a new source after completing the previous one.</summary>
    public void Reset(PipeReader source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_source is not null) throw new InvalidOperationException("Complete the previous input before resetting the reader.");
        _cancellation.Reset();
        _source = source;
        _offset = 0;
        _produced = _compressedConsumed = _frameProduced = _totalZeroOutputCompressedBytes = _buffered = _examined = 0;
        _consecutiveEmptyFrames = 0;
        _inFrame = _hasFrame = _drain = _canceled = _eof = _outstanding = _faulted = false;
        _failure = null;
    }

    /// <summary>Uses the same raw prefix for each frame until completion. Keep the prefix unchanged during reads.</summary>
    public void SetPrefix(ReadOnlyMemory<byte> prefix)
    {
        CheckReadable();
        if (_inFrame || _hasFrame) throw new InvalidOperationException("Decompression has started.");
        _prefix = prefix;
    }

    /// <inheritdoc/>
    public override bool TryRead(out ReadResult result)
    {
        CheckReadable();
        _reading = true;
        try
        {
            while (!TryExpose(out result))
            {
                if (!_source!.TryRead(out ReadResult compressed)) return false;
                Receive(compressed);
            }
            return true;
        }
        finally { _reading = false; }
    }

    /// <inheritdoc/>
    // Reuse the suspended state across backpressured chunks. Each ValueTask has one consumer.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        CheckReadable();
        _reading = true;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryExpose(out ReadResult result)) return result;
                if (_source!.TryRead(out ReadResult available))
                {
                    Receive(available);
                    continue;
                }

                // Only a genuinely pending transport read needs a linked token.
                // Canceling the source directly could cancel the next owner's read.
                try
                {
                    Receive(await _source.ReadAsync(_cancellation.TokenFor(cancellationToken)).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (_cancellation.Consume())
                {
                    _canceled = true;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
            }
        }
        finally { _reading = false; }
    }

    /// <inheritdoc/>
    public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);

    /// <inheritdoc/>
    public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
    {
        if (!_outstanding) throw new InvalidOperationException("Advance requires a successful read.");
        ReadOnlySequence<byte> data = Current;
        long consumedBytes = data.Slice(0, consumed).Length;
        long examinedBytes = data.Slice(0, examined).Length;
        if (consumedBytes < 0 || examinedBytes < consumedBytes || examinedBytes > _buffered)
            throw new InvalidOperationException("Invalid consumed or examined position.");

        _outstanding = false;
        _buffered -= consumedBytes;
        _examined = examinedBytes - consumedBytes;
        while (consumedBytes != 0)
        {
            int available = _head!.Memory.Length - _offset;
            if (consumedBytes < available)
            {
                _offset += (int)consumedBytes;
                break;
            }
            consumedBytes -= available;
            ReleaseHead();
        }
    }

    /// <inheritdoc/>
    public override void CancelPendingRead() => _cancellation.Cancel();

    /// <inheritdoc/>
    public override void Complete(Exception? exception = null)
    {
        Exception? effective = exception ?? _failure;
        PipeReader? source = Release();
        if (!_leaveOpen) source?.Complete(effective);
    }

    /// <inheritdoc/>
    public override ValueTask CompleteAsync(Exception? exception = null)
    {
        Exception? effective = exception ?? _failure;
        PipeReader? source = Release();
        return !_leaveOpen && source is not null ? source.CompleteAsync(effective) : default;
    }

    /// <summary>Completes the reader and releases its decoder.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (_reading) throw new InvalidOperationException("Finish the pending read before disposing the reader.");
        try { Complete(); }
        finally
        {
            _disposed = true;
            try
            {
                _decoder.Dispose();
            }
            finally
            {
                _cancellation.Dispose();
            }
        }
    }

    private ReadOnlySequence<byte> Current => _head is null ? default :
        new ReadOnlySequence<byte>(_head, _offset, _tail!, _tail!.Memory.Length);

    private void CheckReadable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_source is null || _faulted) throw new InvalidOperationException("The decoder is no longer readable.");
        if (_outstanding || _reading)
            throw new InvalidOperationException("Finish and advance the previous read before starting another.");
    }

    private bool TryExpose(out ReadResult result)
    {
        // The decoder can have more output even after consuming the last
        // available compressed byte. Never block the producer in that case.
        if (_cancellation.Consume()) _canceled = true;
        if (!_canceled && _drain && _examined == _buffered)
            Decode([]);
        if (_examined == _buffered && !_eof && !_canceled)
        {
            result = default;
            return false;
        }
        result = new ReadResult(Current, _canceled, _eof);
        _outstanding = true;
        _canceled = false;
        return true;
    }

    private void Receive(ReadResult result)
    {
        ReadOnlySequence<byte> data = result.Buffer;
        long consumed = 0;
        try
        {
            if (result.IsCanceled)
            {
                _canceled = true;
                return;
            }

            foreach (ReadOnlyMemory<byte> part in data)
            {
                ReadOnlySpan<byte> input = part.Span;
                while (!input.IsEmpty)
                {
                    int used = Decode(input);
                    consumed += used;
                    if (_buffered > _examined) break;
                    input = input[used..];
                }
                if (_buffered > _examined) break;
            }

            if (result.IsCompleted && consumed == data.Length && !_drain)
            {
                if (_inFrame || !_hasFrame)
                    throw new InvalidDataException("Incomplete Zstandard input.");
                _eof = true;
            }
        }
        catch (Exception ex)
        {
            Fault(ex);
            throw;
        }
        finally
        {
            _source!.AdvanceTo(data.GetPosition(consumed));
        }
    }

    private int Decode(ReadOnlySpan<byte> input)
    {
        try
        {
            if (!_inFrame)
            {
                if (!_prefix.IsEmpty) _decoder.SetPrefix(_prefix);
                _inFrame = true;
            }
            Block block = WritableBlock();
            OperationStatus status = _decoder.Decompress(input, block.Free, out int used, out int written);
            if (status == OperationStatus.InvalidData ||
                (used == 0 && written == 0 && (!input.IsEmpty || status == OperationStatus.DestinationTooSmall)))
                throw new InvalidDataException("Invalid Zstandard frame.");
            if (used > _maxCompressedBytes - _compressedConsumed)
                throw new InvalidDataException("The compressed byte limit was exceeded.");
            if (written > _maxDecompressedBytes - _produced)
                throw new InvalidDataException("The decompressed byte limit was exceeded.");

            _compressedConsumed += used;
            if (written == 0 && used > 0)
            {
                long allowedZeroOutput = _produced > (long.MaxValue - _baseZeroOutputCompressedBytes) / 2L
                    ? long.MaxValue
                    : _baseZeroOutputCompressedBytes + (_produced * 2L);
                if (used > allowedZeroOutput - _totalZeroOutputCompressedBytes)
                    throw new InvalidDataException("Zero-output Zstandard input exceeded its byte limit.");
                _totalZeroOutputCompressedBytes += used;
            }

            block.Commit(written);
            _produced += written;
            _frameProduced += written;
            _buffered += written;
            _drain = status == OperationStatus.DestinationTooSmall;
            if (status == OperationStatus.Done)
            {
                if (_frameProduced == 0)
                {
                    _consecutiveEmptyFrames++;
                    if (_consecutiveEmptyFrames > MaxConsecutiveEmptyFrames)
                        throw new InvalidDataException("Too many consecutive empty Zstandard frames.");
                }
                else
                {
                    _consecutiveEmptyFrames = 0;
                }
                _frameProduced = 0;
                _inFrame = false;
                _hasFrame = true;
                _decoder.Reset();
            }
            return used;
        }
        catch (Exception ex)
        {
            Fault(ex);
            throw;
        }
    }

    private void Fault(Exception ex)
    {
        if (!_faulted)
        {
            _faulted = true;
            _failure = ex;
            ReleaseBufferedBlocks();
            _decoder.Reset();
        }
    }

    private void ReleaseBufferedBlocks()
    {
        _buffered = 0;
        _examined = 0;
        _offset = 0;
        _outstanding = false;
        while (_head is not null) ReleaseHead();
    }

    private Block WritableBlock()
    {
        if (_tail is not null && !_tail.Free.IsEmpty) return _tail;
        Block next = _spare ?? new Block();
        _spare = null;
        next.Rent(_tail);
        _head ??= next;
        _tail = next;
        return next;
    }

    private void ReleaseHead()
    {
        Block block = _head!;
        _head = block.Following;
        if (_head is null) _tail = null;
        _offset = 0;
        block.Return();
        _spare = block;
    }

    private PipeReader? Release()
    {
        if (_reading) throw new InvalidOperationException("Finish the pending read before completing the reader.");
        PipeReader? source = _source;
        if (source is null) return null;
        _source = null;
        _failure = null;
        _cancellation.Dispose();
        _prefix = default;
        ReleaseBufferedBlocks();
        _decoder.Reset();
        return source;
    }

    private sealed class Block : ReadOnlySequenceSegment<byte>
    {
        private byte[]? _bytes;

        internal Block? Following => (Block?)Next;
        internal Span<byte> Free => _bytes.AsSpan(Memory.Length, BlockSize - Memory.Length);

        internal void Rent(Block? previous)
        {
            _bytes = ArrayPool<byte>.Shared.Rent(BlockSize);
            RunningIndex = 0;
            if (previous is not null)
            {
                RunningIndex = previous.RunningIndex + previous.Memory.Length;
                previous.Next = this;
            }
        }

        internal void Commit(int count) => Memory = _bytes.AsMemory(0, Memory.Length + count);

        internal void Return()
        {
            Next = null;
            Memory = default;
            byte[]? bytes = _bytes;
            _bytes = null;
            if (bytes is not null)
                CoreXml.Internal.ZeroingArrayPool.Return(bytes);
        }
    }
}
