using BenchmarkDotNet.Attributes;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// Two independently released, nonempty memory reads followed by completed reads to EOF.
internal sealed class DeferredReadStream(byte[] wire) : Stream
{
    private sealed class Request(Memory<byte> buffer)
    {
        internal Memory<byte> Buffer = buffer;
        internal readonly TaskCompletionSource<int> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly MemoryStream _inner = new(wire, writable: false);
    private TaskCompletionSource<Request>[] _ready = [];
    private int _gates, _releases;
    internal bool EofSeen { get; private set; }
    internal bool Settled => _gates == 2 && _releases == 2 && _ready.All(s => s.Task.IsCompletedSuccessfully &&
        s.Task.Result.Buffer.IsEmpty && s.Task.Result.Completion.Task.IsCompletedSuccessfully && s.Task.Result.Completion.Task.Result > 0);

    internal void Arm()
    {
        if (_ready.Length != 0 && !Settled) throw new InvalidOperationException("Previous deferred reads did not settle.");
        Position = 0;
        _gates = _releases = 0;
        EofSeen = false;
        _ready = [new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously)];
    }

    internal Task WaitForGate(int stage) => _ready[stage].Task;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return ValueTask.FromResult(0);
        if (_gates == 2) return ValueTask.FromResult(ReadCompleted(buffer));
        var request = new Request(buffer);
        _ready[_gates++].SetResult(request);
        return new(request.Completion.Task);
    }

    internal Task<int> Release(int stage)
    {
        if (stage != _releases || !_ready[stage].Task.IsCompletedSuccessfully)
            throw new InvalidOperationException("No next pending read.");
        var request = _ready[stage].Task.Result;
        _releases++;
        // Bound the first positive delivery to leave ordinary input for the second gate.
        ThreadPool.QueueUserWorkItem(static state => state.Stream.Complete(state.Request, state.Stage),
            (Stream: this, Request: request, Stage: stage), preferLocal: false);
        return request.Completion.Task;
    }

    private void Complete(Request request, int stage)
    {
        int count = 0;
        Exception? failure = null;
        try
        {
            var buffer = request.Buffer;
            count = ReadCompleted(stage == 0 ? buffer[..Math.Min(4, buffer.Length)] : buffer);
        }
        catch (Exception error) { failure = error; }
        // Release the borrowed memory before completing the transfer.
        request.Buffer = default;
        if (failure is null) request.Completion.SetResult(count);
        else request.Completion.SetException(failure);
    }

    private int ReadCompleted(Memory<byte> buffer)
    {
        int count = _inner.Read(buffer.Span);
        if (count == 0) EofSeen = true;
        return count;
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use memory ReadAsync.");
    public override int Read(Span<byte> buffer) => throw new NotSupportedException("Use memory ReadAsync.");
    public override int ReadByte() => throw new NotSupportedException("Use memory ReadAsync.");
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => throw new NotSupportedException("Use memory ReadAsync.");
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}

[MemoryDiagnoser]
public class DeferredAsyncScalarReadBench : IDisposable
{
    private DeferredReadStream _input = null!;
    private XmlSerializerOptions _options = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        byte[] wire = Encoding.UTF8.GetBytes("<String>Ω &amp; Co</String>");
        byte[] expected = (byte[])wire.Clone();
        _options = new() { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        _input = new(wire);
        for (int i = 0; i < 2; i++)
        {
            _input.Position = 1;
            if (!string.Equals(await Read().ConfigureAwait(false), "Ω & Co", StringComparison.Ordinal) || !_input.Settled || !_input.EofSeen ||
                !_input.CanRead || !_input.CanSeek || _input.CanWrite || _input.Length != expected.Length ||
                _input.Position != _input.Length || !wire.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException("Deferred scalar read fixture/settlement mismatch.");
        }
        SuspendedAsyncPreflight.Report("String", expected, "values=2/2 readTransfers=4/4", "memory-two-read-suspensions");
    }

    [GlobalCleanup]
    public void Dispose() { _input?.Dispose(); GC.SuppressFinalize(this); }

    [Benchmark]
    public async Task<string?> Read()
    {
        _input.Arm();
        Task<string?> operation = StxSerializer.DeserializeAsync<string>(_input, _options).AsTask();
        for (int stage = 0; stage < 2; stage++)
        {
            Task ready = _input.WaitForGate(stage);
            await Task.WhenAny(ready, operation).ConfigureAwait(false);
            if (!ready.IsCompletedSuccessfully || operation.IsCompleted)
            {
                await operation.ConfigureAwait(false);
                throw new InvalidOperationException("Expected an independently pending read before release.");
            }
            try { await _input.Release(stage).ConfigureAwait(false); }
            catch
            {
                // Let a public operation failure remain primary; the issued transfer has settled.
                await operation.ConfigureAwait(false);
                throw;
            }
        }
        string? value = await operation.ConfigureAwait(false);
        if (!_input.Settled) throw new InvalidOperationException("Expected two completed nonempty read transfers.");
        return value;
    }
}
