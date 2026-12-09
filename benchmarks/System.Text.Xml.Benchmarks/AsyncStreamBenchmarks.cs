using BenchmarkDotNet.Attributes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// Completed MemoryStream I/O measures the public async API, not transport latency
// or scheduling after an incomplete await. BCL XmlSerializer has no async peer.
public abstract class AsyncWriteBench<T> : IDisposable where T : class
{
    private SerializerBench<T> _fixture = null!;
    private MemoryStream _output = null!;

    protected abstract SerializerBench<T> CreateFixture();

    [GlobalSetup]
    public async Task Setup()
    {
        _fixture = CreateFixture();
        _fixture.PrepareFixture();
        byte[] expected = (byte[])_fixture.Wire.Clone();
        _output = new MemoryStream(expected.Length + 17);
        foreach (Func<Task<long>> write in new Func<Task<long>>[] { ReflectionWriteAsync, GeneratedDefaultWriteAsync, GeneratedMetadataWriteAsync })
        {
            for (int i = 0; i < 2; i++)
            {
                _output.SetLength(expected.Length + 17);
                _output.Position = 3;
                long length = await write();
                if (!_output.CanRead || !_output.CanWrite || !_output.CanSeek ||
                    length != expected.Length || _output.Length != length || _output.Position != length ||
                    !_output.GetBuffer().AsSpan(0, (int)length).SequenceEqual(expected))
                    throw new InvalidOperationException($"{typeof(T).Name}: async write literal, completion or ownership mismatch.");
            }
        }
        AsyncStreamPreflight.Report(typeof(T).Name, expected, "outputs=6/6");
    }

    [GlobalCleanup]
    public void Dispose() { _output?.Dispose(); GC.SuppressFinalize(this); }

    private void ResetOutput()
    {
        _output.Position = 0;
        _output.SetLength(0);
    }

    [Benchmark(Baseline = true)]
    public async Task<long> ReflectionWriteAsync()
    {
        ResetOutput();
        await _fixture.ReflectionStreamWriteAsync(_output).ConfigureAwait(false);
        return _output.Length;
    }

    [Benchmark]
    public async Task<long> GeneratedDefaultWriteAsync()
    {
        ResetOutput();
        await _fixture.DefaultStreamWriteAsync(_output).ConfigureAwait(false);
        return _output.Length;
    }

    [Benchmark]
    public async Task<long> GeneratedMetadataWriteAsync()
    {
        ResetOutput();
        await _fixture.MetadataStreamWriteAsync(_output).ConfigureAwait(false);
        return _output.Length;
    }
}

[MemoryDiagnoser]
public class AsyncFlatWriteBench : AsyncWriteBench<Flat>
{
    protected override SerializerBench<Flat> CreateFixture() => new FlatBench();
}

[MemoryDiagnoser]
public class AsyncLongTextWriteBench : AsyncWriteBench<TextPayload>
{
    protected override SerializerBench<TextPayload> CreateFixture() => new LongTextBench { Shape = "Escaped" };
}

[MemoryDiagnoser]
public class AsyncScalarReadBench : IDisposable
{
    private MemoryStream _input = null!;
    private XmlSerializerOptions _options = null!;

    [Params(1, 2000)] public int Repetitions { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        string expected = string.Concat(Enumerable.Repeat("Ω & Co", Repetitions));
        byte[] wire = Encoding.UTF8.GetBytes("<String>" + string.Concat(Enumerable.Repeat("Ω &amp; Co", Repetitions)) + "</String>");
        byte[] original = (byte[])wire.Clone();
        _options = new() { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        _input = new MemoryStream(wire, writable: false);
        for (int i = 0; i < 2; i++)
        {
            _input.Position = 1;
            if (!string.Equals(await ReadAsync(), expected, StringComparison.Ordinal) ||
                !_input.CanRead || !_input.CanSeek || _input.CanWrite || _input.Position != _input.Length ||
                _input.Length != original.Length || !wire.AsSpan().SequenceEqual(original))
                throw new InvalidOperationException("Async scalar read value, completion or ownership mismatch.");
        }
        AsyncStreamPreflight.Report("String", original, "values=2/2");
    }

    [GlobalCleanup]
    public void Dispose() { _input?.Dispose(); GC.SuppressFinalize(this); }

    [Benchmark]
    public async Task<string?> ReadAsync()
    {
        _input.Position = 0;
        return await StxSerializer.DeserializeAsync<string>(_input, _options).ConfigureAwait(false);
    }
}

internal static class AsyncStreamPreflight
{
    internal static void Report(string model, byte[] expected, string counts) =>
        Console.WriteLine($"BDN-ASYNC-PREFLIGHT model={model} bytes={expected.Length} sha256={Convert.ToHexString(SHA256.HashData(expected))} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            $"{counts} transport=memory-stream-completed reuse=pass ownership=pass native=not-comparable");
}
