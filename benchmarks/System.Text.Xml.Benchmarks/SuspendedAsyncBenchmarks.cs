using BenchmarkDotNet.Attributes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// A reusable synthetic transport with exactly one deferred memory transfer per operation.
// The benchmark releases it only after the public operation has returned incomplete.
internal sealed class SingleSuspensionStream : Stream
{
    private readonly MemoryStream _inner;
    private bool _armed;
    private Memory<byte> _readMemory;
    private ReadOnlyMemory<byte> _writeMemory;
    private TaskCompletionSource<int>? _completion;
    private bool _reading;
    internal int Gates { get; private set; }
    internal int Releases { get; private set; }
    internal int Flushes { get; private set; }
    internal bool EofSeen { get; private set; }
    internal bool Pending => _completion is not null;
    internal bool Settled => !_armed && !Pending && _readMemory.IsEmpty && _writeMemory.IsEmpty && Gates == 1 && Releases == 1;

    internal SingleSuspensionStream(int capacity) => _inner = new(capacity);
    internal SingleSuspensionStream(byte[] input) => _inner = new(input, writable: false);
    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => _inner.SetLength(value);
    internal byte[] GetBuffer() => _inner.GetBuffer();
    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }

    internal void Arm(bool write)
    {
        if (_armed || Pending) throw new InvalidOperationException("Previous suspension did not settle.");
        Position = 0;
        if (write) SetLength(0);
        Gates = Releases = Flushes = 0;
        EofSeen = false;
        _armed = true;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return ValueTask.FromResult(0);
        if (!_armed) return ValueTask.FromResult(ReadCompleted(buffer));
        _armed = false;
        Gates++;
        _reading = true;
        _readMemory = buffer;
        _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return new(_completion.Task);
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return ValueTask.CompletedTask;
        if (!_armed) { _inner.Write(buffer.Span); return ValueTask.CompletedTask; }
        _armed = false;
        Gates++;
        _reading = false;
        _writeMemory = buffer;
        _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return new(_completion.Task);
    }

    internal Task Release()
    {
        if (!Pending || Releases != 0) throw new InvalidOperationException("No unique pending transfer.");
        Releases++;
        var completion = _completion!;
        ThreadPool.QueueUserWorkItem(static stream => stream.CompleteTransfer(), this, preferLocal: false);
        return completion.Task;
    }

    private int ReadCompleted(Memory<byte> buffer)
    {
        int count = _inner.Read(buffer.Span);
        if (count == 0) EofSeen = true;
        return count;
    }

    private void CompleteTransfer()
    {
        var completion = _completion!;
        int count = 0;
        Exception? failure = null;
        try
        {
            if (_reading) count = ReadCompleted(_readMemory);
            else _inner.Write(_writeMemory.Span);
        }
        catch (Exception error) { failure = error; }
        _readMemory = default;
        _writeMemory = default;
        _completion = null;
        if (failure is null) completion.SetResult(count);
        else completion.SetException(failure);
    }

    public override Task FlushAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Flushes++;
        return Task.CompletedTask;
    }

    // A different transport route must fail readiness rather than silently measure completed I/O.
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use memory ReadAsync.");
    public override int Read(Span<byte> buffer) => throw new NotSupportedException("Use memory ReadAsync.");
    public override int ReadByte() => throw new NotSupportedException("Use memory ReadAsync.");
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use memory WriteAsync.");
    public override void Write(ReadOnlySpan<byte> buffer) => throw new NotSupportedException("Use memory WriteAsync.");
    public override void WriteByte(byte value) => throw new NotSupportedException("Use memory WriteAsync.");
    public override void Flush() => throw new NotSupportedException("Use FlushAsync.");
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => throw new NotSupportedException("Use memory ReadAsync.");
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) => throw new NotSupportedException("Use memory WriteAsync.");
}

[MemoryDiagnoser]
public class SuspendedAsyncFlatWriteBench : IDisposable
{
    private FlatBench _fixture = null!;
    private SingleSuspensionStream _output = null!;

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
                if (!_output.Settled || _output.Flushes != 1 || !_output.CanRead || !_output.CanSeek || !_output.CanWrite ||
                    length != expected.Length || _output.Length != length || _output.Position != length ||
                    !_output.GetBuffer().AsSpan(0, (int)length).SequenceEqual(expected))
                    throw new InvalidOperationException("Suspended write fixture/settlement mismatch.");
            }
        SuspendedAsyncPreflight.Report("Flat", expected, "outputs=6/6 suspensions=6/6");
    }

    [GlobalCleanup]
    public void Dispose() { _output?.Dispose(); GC.SuppressFinalize(this); }

    [Benchmark(Baseline = true)]
    public Task<long> ReflectionWrite()
    {
        _output.Arm(write: true);
        return Complete(_fixture.ReflectionStreamWriteAsync(_output));
    }
    [Benchmark]
    public Task<long> GeneratedDefaultWrite()
    {
        _output.Arm(write: true);
        return Complete(_fixture.DefaultStreamWriteAsync(_output));
    }
    [Benchmark]
    public Task<long> GeneratedMetadataWrite()
    {
        _output.Arm(write: true);
        return Complete(_fixture.MetadataStreamWriteAsync(_output));
    }

    private async Task<long> Complete(Task operation)
    {
        bool witnessed = !operation.IsCompleted && _output.Pending;
        Task? release = _output.Pending ? _output.Release() : null;
        try { await operation.ConfigureAwait(false); }
        catch
        {
            if (release is not null) try { await release.ConfigureAwait(false); } catch { }
            throw;
        }
        if (release is not null) await release.ConfigureAwait(false);
        if (!witnessed || !_output.Settled) throw new InvalidOperationException("Expected one incomplete write transfer.");
        return _output.Length;
    }
}

[MemoryDiagnoser]
public class SuspendedAsyncScalarReadBench : IDisposable
{
    private SingleSuspensionStream _input = null!;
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
                !_input.CanRead || !_input.CanSeek || _input.CanWrite || _input.Length != expected.Length || _input.Position != _input.Length || !wire.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException("Suspended read fixture/settlement mismatch.");
        }
        SuspendedAsyncPreflight.Report("String", expected, "values=2/2 suspensions=2/2");
    }

    [GlobalCleanup]
    public void Dispose() { _input?.Dispose(); GC.SuppressFinalize(this); }

    [Benchmark]
    public async Task<string?> Read()
    {
        _input.Arm(write: false);
        var operation = StxSerializer.DeserializeAsync<string>(_input, _options);
        bool witnessed = !operation.IsCompleted && _input.Pending;
        Task? release = _input.Pending ? _input.Release() : null;
        string? value;
        try { value = await operation.ConfigureAwait(false); }
        catch
        {
            if (release is not null) try { await release.ConfigureAwait(false); } catch { }
            throw;
        }
        if (release is not null) await release.ConfigureAwait(false);
        if (!witnessed || !_input.Settled) throw new InvalidOperationException("Expected one incomplete read transfer.");
        return value;
    }
}

internal static class SuspendedAsyncPreflight
{
    internal static void Report(string model, byte[] wire, string counts, string transport = "memory-one-suspension")
    {
        string hash = Convert.ToHexString(SHA256.HashData(wire));
        var expected = model switch
        {
            "Flat" => (69, "DAA3C87C300538C3522C618C4203A3BEF1BF3403374EEC51294A383B312A7D60"),
            "String" => (28, "763A15C9F05D8737A6A1EDF6054F5F314B81BEC756EA0511E9E9E5A49BBD9E65"),
            _ => throw new InvalidOperationException("Unexpected suspended fixture.")
        };
        if ((wire.Length, hash) != expected) throw new InvalidOperationException("Suspended fixture identity mismatch.");
        Console.WriteLine($"BDN-SUSPENDED-PREFLIGHT model={model} bytes={wire.Length} sha256={hash} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            $"{counts} transport={transport} ownership=pass native=not-comparable");
    }
}
