using BenchmarkDotNet.Attributes;

namespace P4Performance;

// Add a second deferred operation after the existing unique pending write transfer.
// Only the controller releases either gate; the flush request is distinct from its settlement.
internal sealed class DeferredFlushStream(int capacity) : Stream
{
    private readonly SingleSuspensionStream _inner = new(capacity);
    private TaskCompletionSource _flushRequested = null!;
    private TaskCompletionSource _flushCompletion = null!;
    private CancellationToken _flushToken;
    private bool _flushReleased;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);
    internal byte[] GetBuffer() => _inner.GetBuffer();
    internal bool TransferPending => _inner.Pending;
    internal Task ReleaseTransfer() => _inner.Release();
    internal Task FlushRequested => _flushRequested.Task;
    internal bool FlushPending => _flushRequested.Task.IsCompletedSuccessfully && !_flushCompletion.Task.IsCompleted;
    internal bool Settled => _inner.Settled && _inner.Flushes == 1 && _flushReleased &&
        _flushRequested.Task.IsCompletedSuccessfully && _flushCompletion.Task.IsCompletedSuccessfully;

    internal void Arm()
    {
        if (_flushCompletion is not null && !Settled)
            throw new InvalidOperationException("Previous deferred flush did not settle.");
        _inner.Arm(write: true);
        _flushRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _flushCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _flushToken = default;
        _flushReleased = false;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
        _inner.WriteAsync(buffer, token);

    public override Task FlushAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_inner.Settled || _flushRequested.Task.IsCompleted)
            throw new InvalidOperationException("Expected one flush after the deferred transfer settled.");
        _flushToken = token;
        _flushRequested.SetResult();
        return _flushCompletion.Task;
    }

    internal Task ReleaseFlush()
    {
        if (!FlushPending || _flushReleased) throw new InvalidOperationException("No unique pending flush.");
        _flushReleased = true;
        ThreadPool.QueueUserWorkItem(static stream => stream.CompleteFlush(), this, preferLocal: false);
        return _flushCompletion.Task;
    }

    private void CompleteFlush()
    {
        Exception? failure = null;
        try
        {
            // The underlying memory flush is known-completed; the public flush gate is not.
            _inner.FlushAsync(_flushToken).GetAwaiter().GetResult();
        }
        catch (Exception error) { failure = error; }
        _flushToken = default;
        if (failure is null) _flushCompletion.SetResult();
        else _flushCompletion.SetException(failure);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Write-only operation.");
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use memory WriteAsync.");
    public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException("Use memory WriteAsync.");
    public override void WriteByte(byte value) => throw new NotSupportedException("Use memory WriteAsync.");
    public override void Flush() => throw new NotSupportedException("Use FlushAsync.");
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        throw new NotSupportedException("Use memory WriteAsync.");
}

[MemoryDiagnoser]
public class SuspendedAsyncFlatFlushWriteBench : IDisposable
{
    private FlatBench _fixture = null!;
    private DeferredFlushStream _output = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = new FlatBench();
        _fixture.PrepareFixture();
        byte[] expected = (byte[])_fixture.Wire.Clone();
        _output = new(expected.Length + 17);
        foreach (Func<Task<long>> write in new Func<Task<long>>[] { ReflectionWrite, GeneratedDefaultWrite, GeneratedMetadataWrite })
            for (int i = 0; i < 2; i++)
            {
                _output.SetLength(expected.Length + 17);
                _output.Position = 3;
                long length = await write().ConfigureAwait(false);
                if (!_output.Settled || !_output.CanRead || !_output.CanSeek || !_output.CanWrite ||
                    length != expected.Length || _output.Length != length || _output.Position != length ||
                    !_output.GetBuffer().AsSpan(0, (int)length).SequenceEqual(expected))
                    throw new InvalidOperationException("Deferred flush fixture/settlement mismatch.");
            }
        SuspendedAsyncPreflight.Report("Flat", expected, "outputs=6/6 transfers=6/6 flushes=6/6", "memory-two-stage-flush");
    }

    [GlobalCleanup]
    public void Dispose() { _output?.Dispose(); GC.SuppressFinalize(this); }

    [Benchmark(Baseline = true)]
    public Task<long> ReflectionWrite()
    {
        _output.Arm();
        return Complete(_fixture.ReflectionStreamWriteAsync(_output));
    }

    [Benchmark]
    public Task<long> GeneratedDefaultWrite()
    {
        _output.Arm();
        return Complete(_fixture.DefaultStreamWriteAsync(_output));
    }

    [Benchmark]
    public Task<long> GeneratedMetadataWrite()
    {
        _output.Arm();
        return Complete(_fixture.MetadataStreamWriteAsync(_output));
    }

    private async Task<long> Complete(Task operation)
    {
        bool transferObserved = !operation.IsCompleted && _output.TransferPending;
        Task? transfer = _output.TransferPending ? _output.ReleaseTransfer() : null;
        Task? flush = null;
        bool flushObserved = false;
        try
        {
            // Don't wait indefinitely for a flush if the operation terminates before requesting it.
            await Task.WhenAny(operation, _output.FlushRequested).ConfigureAwait(false);
            flushObserved = !operation.IsCompleted && _output.FlushPending;
            if (_output.FlushPending) flush = _output.ReleaseFlush();
            await operation.ConfigureAwait(false);
            if (transfer is not null) await transfer.ConfigureAwait(false);
            if (flush is not null) await flush.ConfigureAwait(false);
        }
        catch
        {
            if (transfer is not null) try { await transfer.ConfigureAwait(false); } catch { }
            if (flush is not null) try { await flush.ConfigureAwait(false); } catch { }
            throw;
        }
        if (!transferObserved || !flushObserved || !_output.Settled)
            throw new InvalidOperationException("Expected two observed incomplete public operation stages.");
        return _output.Length;
    }
}
