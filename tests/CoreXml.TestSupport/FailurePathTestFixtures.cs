using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Numerics;
using Shouldly;

namespace CoreXml.TestSupport;

/// <summary>
/// Deterministic <see cref="ArrayPool{T}"/> for <see cref="char"/> buffers that poisons rented arrays
/// with a recognizable canary, detects leaks/double-returns, and proves buffers were wiped to '\0'
/// before <see cref="Return"/> ran.
/// </summary>
public sealed class CanaryCharArrayPool : ArrayPool<char>
{
    private const string DefaultCanary = "PHI_CHAR_CANARY_999|";

    private readonly char[] _pattern;
    private readonly ConcurrentDictionary<char[], (int Requested, int Bucket)> _outstanding = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentQueue<string> _violations = new();
    private readonly ConcurrentQueue<(int Requested, int Bucket, bool ClearArray, bool WasZeroedOnEntry)> _returns = new();
    private int _totalRents;
    private int _totalReturns;

    public CanaryCharArrayPool(string? canaryPattern = null)
    {
        _pattern = (string.IsNullOrEmpty(canaryPattern) ? DefaultCanary : canaryPattern).ToCharArray();
    }

    public int TotalRents => Volatile.Read(ref _totalRents);

    public int TotalReturns => Volatile.Read(ref _totalReturns);

    public int OutstandingCount => _outstanding.Count;

    public override char[] Rent(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);
        int requested = Math.Max(32, minimumLength);
        int bucketSize = (int)BitOperations.RoundUpToPowerOf2((uint)requested);
        char[] buffer = new char[bucketSize];
        for (int i = 0; i < buffer.Length; i++)
            buffer[i] = _pattern[i % _pattern.Length];

        _outstanding[buffer] = (minimumLength, bucketSize);
        Interlocked.Increment(ref _totalRents);
        return buffer;
    }

    public override void Return(char[] array, bool clearArray = false)
    {
        Interlocked.Increment(ref _totalReturns);
        if (!_outstanding.TryRemove(array, out (int Requested, int Bucket) lease))
        {
            _violations.Enqueue($"Double-return or foreign char[] returned (length={array.Length}).");
            return;
        }

        bool wasZeroedOnEntry = array.AsSpan().IndexOfAnyExcept('\0') == -1;
        _returns.Enqueue((lease.Requested, lease.Bucket, clearArray, wasZeroedOnEntry));

        if (clearArray)
            Array.Clear(array);
    }

    public void AssertAllReturnedAndZeroed(bool requireZeroedOnEntry = true)
    {
        _violations.ToArray().ShouldBeEmpty("Detected double-return or foreign char[] return.");
        _outstanding.Count.ShouldBe(0, $"Detected {_outstanding.Count} leaked pooled char[] buffer(s).");
        TotalReturns.ShouldBe(TotalRents);

        foreach ((int req, int bucket, bool clearArray, bool wasZeroed) in _returns.ToArray())
        {
            if (requireZeroedOnEntry)
            {
                wasZeroed.ShouldBeTrue(
                    $"Returned char[] (requested={req}, bucket={bucket}, clearArray={clearArray}) contained non-zero residue on Return entry.");
                clearArray.ShouldBeFalse(
                    $"Expected ZeroingArrayPool to call Return(..., clearArray: false) after ZeroMemory (requested={req}, bucket={bucket}).");
            }
            else
            {
                (wasZeroed || clearArray).ShouldBeTrue(
                    $"Returned char[] (requested={req}, bucket={bucket}) was neither pre-zeroed nor returned with clearArray: true.");
            }
        }
    }
}

/// <summary>
/// Wraps <see cref="CanaryArrayPool"/> and injects a configured exception (default <see cref="OutOfMemoryException"/>)
/// on the Nth <see cref="Rent"/> call to deterministically exercise pool-growth unwind paths.
/// </summary>
public sealed class FaultingCanaryArrayPool : ArrayPool<byte>
{
    private readonly CanaryArrayPool _inner;
    private readonly int _failOnRentOrdinal;
    private readonly Func<Exception> _exceptionFactory;
    private int _rentAttempts;

    public FaultingCanaryArrayPool(int failOnRentOrdinal, Func<Exception>? exceptionFactory = null, byte[]? canaryPattern = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(failOnRentOrdinal);
        _inner = new CanaryArrayPool(canaryPattern);
        _failOnRentOrdinal = failOnRentOrdinal;
        _exceptionFactory = exceptionFactory ?? (static () => new OutOfMemoryException("Simulated pool growth OOM."));
    }

    public CanaryArrayPool Inner => _inner;

    public int RentAttempts => Volatile.Read(ref _rentAttempts);

    public override byte[] Rent(int minimumLength)
    {
        int attempt = Interlocked.Increment(ref _rentAttempts);
        if (attempt == _failOnRentOrdinal)
            throw _exceptionFactory();
        return _inner.Rent(minimumLength);
    }

    public override void Return(byte[] array, bool clearArray = false) =>
        _inner.Return(array, clearArray);

    public void AssertAllReturnedAndZeroed(bool requireZeroedOnEntry = true) =>
        _inner.AssertAllReturnedAndZeroed(requireZeroedOnEntry);
}

/// <summary>
/// Configurable fault-injecting <see cref="Stream"/> supporting read/write/flush faults, chunked delivery,
/// mid-stream cancellation, and disposal/output accounting.
/// </summary>
public sealed class FaultingStream : Stream
{
    private readonly byte[] _readData;
    private readonly MemoryStream _written = new();
    private readonly int _maxBytesPerRead;
    private readonly int _failOnReadCall;
    private readonly int _failOnWriteCall;
    private readonly int _failAfterWriteBytes;
    private readonly bool _failOnFlush;
    private readonly bool _failOnDispose;
    private readonly Func<Exception> _exceptionFactory;
    private readonly CancellationTokenSource? _cancelOnReadCts;
    private readonly int _cancelAfterReadCall;
    private int _readOffset;
    private int _readCalls;
    private int _writeCalls;
    private int _disposeCount;

    public FaultingStream(
        byte[]? readData = null,
        int maxBytesPerRead = int.MaxValue,
        int failOnReadCall = -1,
        int failOnWriteCall = -1,
        int failAfterWriteBytes = -1,
        bool failOnFlush = false,
        bool failOnDispose = false,
        Func<Exception>? exceptionFactory = null,
        CancellationTokenSource? cancelOnReadCts = null,
        int cancelAfterReadCall = -1)
    {
        _readData = readData ?? [];
        _maxBytesPerRead = Math.Max(1, maxBytesPerRead);
        _failOnReadCall = failOnReadCall;
        _failOnWriteCall = failOnWriteCall;
        _failAfterWriteBytes = failAfterWriteBytes;
        _failOnFlush = failOnFlush;
        _failOnDispose = failOnDispose;
        _exceptionFactory = exceptionFactory ?? (static () => new IOException("Simulated mid-stream I/O fault."));
        _cancelOnReadCts = cancelOnReadCts;
        _cancelAfterReadCall = cancelAfterReadCall;
    }

    public int ReadCalls => Volatile.Read(ref _readCalls);

    public int WriteCalls => Volatile.Read(ref _writeCalls);

    public int DisposeCount => Volatile.Read(ref _disposeCount);

    public long BytesWritten => _written.Length;

    public byte[] GetWrittenBytes() => _written.ToArray();

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
        if (_failOnFlush)
            throw _exceptionFactory();
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_failOnFlush)
            return Task.FromException(_exceptionFactory());
        return Task.CompletedTask;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int call = Interlocked.Increment(ref _readCalls);
        if (_failOnReadCall > 0 && call >= _failOnReadCall)
            throw _exceptionFactory();

        int remaining = _readData.Length - _readOffset;
        if (remaining <= 0)
            return 0;

        int toCopy = Math.Min(remaining, Math.Min(buffer.Length, _maxBytesPerRead));
        _readData.AsSpan(_readOffset, toCopy).CopyTo(buffer);
        _readOffset += toCopy;

        if (_cancelOnReadCts is not null && _cancelAfterReadCall > 0 && call >= _cancelAfterReadCall)
            _cancelOnReadCts.Cancel();

        return toCopy;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);

        int call = Interlocked.Increment(ref _readCalls);
        if (_failOnReadCall > 0 && call >= _failOnReadCall)
            return ValueTask.FromException<int>(_exceptionFactory());

        int remaining = _readData.Length - _readOffset;
        if (remaining <= 0)
            return ValueTask.FromResult(0);

        int toCopy = Math.Min(remaining, Math.Min(buffer.Length, _maxBytesPerRead));
        _readData.AsSpan(_readOffset, toCopy).CopyTo(buffer.Span);
        _readOffset += toCopy;

        if (_cancelOnReadCts is not null && _cancelAfterReadCall > 0 && call >= _cancelAfterReadCall)
            _cancelOnReadCts.Cancel();

        return ValueTask.FromResult(toCopy);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        int call = Interlocked.Increment(ref _writeCalls);
        if (_failOnWriteCall > 0 && call >= _failOnWriteCall)
            throw _exceptionFactory();
        if (_failAfterWriteBytes >= 0 && _written.Length + buffer.Length > _failAfterWriteBytes)
            throw _exceptionFactory();

        _written.Write(buffer);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);

        try
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
        catch (Exception ex)
        {
            return ValueTask.FromException(ex);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        int count = Interlocked.Increment(ref _disposeCount);
        if (disposing)
            _written.Dispose();
        base.Dispose(disposing);
        if (_failOnDispose && count == 1)
            throw _exceptionFactory();
    }
}

/// <summary>
/// Configurable fault-injecting <see cref="PipeReader"/> delivering chunks and tracking
/// <see cref="AdvanceTo(SequencePosition, SequencePosition)"/> / <see cref="Complete"/> symmetry.
/// </summary>
public sealed class FaultingPipeReader : PipeReader
{
    private readonly byte[] _data;
    private readonly int _chunkSize;
    private readonly int _failOnReadCall;
    private readonly Func<Exception> _exceptionFactory;
    private int _readCalls;
    private int _advanceCalls;
    private int _completeCalls;
    private int _cancelPendingCalls;
    private int _consumed;
    private int _delivered;
    private bool _readingActive;
    private ReadOnlySequence<byte> _currentSequence;

    public FaultingPipeReader(
        byte[] data,
        int chunkSize = 16,
        int failOnReadCall = -1,
        Func<Exception>? exceptionFactory = null)
    {
        _data = data;
        _chunkSize = Math.Max(1, chunkSize);
        _failOnReadCall = failOnReadCall;
        _exceptionFactory = exceptionFactory ?? (static () => new IOException("Simulated PipeReader fault."));
    }

    public int ReadCalls => Volatile.Read(ref _readCalls);

    public int AdvanceCalls => Volatile.Read(ref _advanceCalls);

    public int CompleteCalls => Volatile.Read(ref _completeCalls);

    public int CancelPendingReadCalls => Volatile.Read(ref _cancelPendingCalls);

    public bool IsReadingActive => _readingActive;

    public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);

    public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
    {
        if (!_readingActive)
            throw new InvalidOperationException("AdvanceTo called when no read is in progress.");
        _readingActive = false;
        Interlocked.Increment(ref _advanceCalls);
        int delta = (int)_currentSequence.Slice(0, consumed).Length;
        _currentSequence = default;
        _consumed += delta;
    }

    public override void CancelPendingRead() => Interlocked.Increment(ref _cancelPendingCalls);

    public override void Complete(Exception? exception = null) => Interlocked.Increment(ref _completeCalls);

    public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<ReadResult>(cancellationToken);
        if (_readingActive)
            throw new InvalidOperationException("Reading is already in progress.");

        int call = Interlocked.Increment(ref _readCalls);
        if (_failOnReadCall > 0 && call >= _failOnReadCall)
            return ValueTask.FromException<ReadResult>(_exceptionFactory());

        _delivered = Math.Min(_data.Length, _delivered + _chunkSize);
        bool isCompleted = _delivered >= _data.Length;
        _readingActive = true;
        _currentSequence = new ReadOnlySequence<byte>(_data.AsMemory(_consumed, _delivered - _consumed));
        return ValueTask.FromResult(new ReadResult(_currentSequence, isCanceled: false, isCompleted));
    }

    public override bool TryRead(out ReadResult result)
    {
        result = default;
        return false;
    }
}

/// <summary>
/// Configurable fault-injecting <see cref="PipeWriter"/> supporting mid-stream flush/memory faults
/// and written-byte inspection.
/// </summary>
public sealed class FaultingPipeWriter : PipeWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new();
    private readonly int _failOnFlushCall;
    private readonly int _failOnGetMemoryCall;
    private readonly Func<Exception> _exceptionFactory;
    private int _flushCalls;
    private int _getMemoryCalls;
    private int _completeCalls;

    public FaultingPipeWriter(
        int failOnFlushCall = -1,
        int failOnGetMemoryCall = -1,
        Func<Exception>? exceptionFactory = null)
    {
        _failOnFlushCall = failOnFlushCall;
        _failOnGetMemoryCall = failOnGetMemoryCall;
        _exceptionFactory = exceptionFactory ?? (static () => new IOException("Simulated PipeWriter fault."));
    }

    public int FlushCalls => Volatile.Read(ref _flushCalls);

    public int CompleteCalls => Volatile.Read(ref _completeCalls);

    public ReadOnlySpan<byte> WrittenSpan => _buffer.WrittenSpan;

    public override void Advance(int bytes) => _buffer.Advance(bytes);

    public override void CancelPendingFlush() { }

    public override void Complete(Exception? exception = null) => Interlocked.Increment(ref _completeCalls);

    public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<FlushResult>(cancellationToken);

        int call = Interlocked.Increment(ref _flushCalls);
        if (_failOnFlushCall > 0 && call >= _failOnFlushCall)
            return ValueTask.FromException<FlushResult>(_exceptionFactory());

        return ValueTask.FromResult(new FlushResult(isCanceled: false, isCompleted: false));
    }

    public override Memory<byte> GetMemory(int sizeHint = 0)
    {
        int call = Interlocked.Increment(ref _getMemoryCalls);
        if (_failOnGetMemoryCall > 0 && call >= _failOnGetMemoryCall)
            throw _exceptionFactory();
        return _buffer.GetMemory(sizeHint);
    }

    public override Span<byte> GetSpan(int sizeHint = 0)
    {
        int call = Interlocked.Increment(ref _getMemoryCalls);
        if (_failOnGetMemoryCall > 0 && call >= _failOnGetMemoryCall)
            throw _exceptionFactory();
        return _buffer.GetSpan(sizeHint);
    }
}
