namespace CoreXml.Compression;

// Cancel the adapter's next operation, including reads from retained output.
// Never leave pending cancellation on an underlying pipe that can be borrowed
// again. The single producer/consumer owns all operations except Cancel.
internal sealed class PipeCancellation : IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _signal = new();
    private CancellationTokenSource? _linked;
    private CancellationToken _caller;

    internal void Cancel()
    {
        lock (_gate) _signal?.Cancel();
    }

    internal CancellationToken TokenFor(CancellationToken caller)
    {
        CancellationToken local = _signal!.Token;
        if (!caller.CanBeCanceled) return local;
        if (_linked is null || _caller != caller)
        {
            _linked?.Dispose();
            _caller = caller;
            _linked = CancellationTokenSource.CreateLinkedTokenSource(local, caller);
        }
        return _linked.Token;
    }

    internal bool Consume()
    {
        if (!_signal!.IsCancellationRequested) return false;
        Reset();
        return true;
    }

    internal void Reset()
    {
        lock (_gate)
        {
            _linked?.Dispose();
            _linked = null;
            _caller = default;
            _signal?.Dispose();
            _signal = new CancellationTokenSource();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            CancellationTokenSource? linked = _linked;
            _linked = null;
            _caller = default;
            CancellationTokenSource? signal = _signal;
            _signal = null;
            try
            {
                linked?.Dispose();
            }
            finally
            {
                signal?.Dispose();
            }
        }
    }
}
