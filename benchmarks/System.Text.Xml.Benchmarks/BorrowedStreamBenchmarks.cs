using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using System.Security.Cryptography;
using System.Text.Xml;
using System.Xml;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// The caller owns these two streams. Every operation resets the appropriate stream,
// creates/completes its own reader or writer, and returns without disposing the stream.
public abstract class BorrowedStreamBench<T> : IDisposable where T : class
{
    private SerializerBench<T> _fixture = null!;
    private MemoryStream _input = null!;
    private MemoryStream _output = null!;
    private XmlReaderSettings _readerSettings = null!;

    protected abstract SerializerBench<T> CreateFixture();

    [GlobalSetup]
    public void Setup()
    {
        _fixture = CreateFixture();
        _fixture.PrepareFixture();
        byte[] expected = (byte[])_fixture.Wire.Clone();
        if (!_fixture.NativeWire.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("Borrowed stream fixtures require identical literal wires.");
        _input = new MemoryStream(_fixture.Wire, writable: false);
        _output = new MemoryStream(expected.Length + 17);
        _readerSettings = new()
        {
            ConformanceLevel = ConformanceLevel.Document, DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, CloseInput = false, CheckCharacters = true
        };

        // Repeated calls exercise the same reset/operation bodies timed by BDN.
        // Deliberately start with a longer stale output and a nonzero input position.
        foreach (Func<long> write in new Func<long>[] { NativeWrite, ReflectionWrite, GeneratedDefaultWrite, GeneratedMetadataWrite })
        {
            for (int i = 0; i < 2; i++)
            {
                _output.SetLength(expected.Length + 17);
                _output.Position = 3;
                long length = write();
                if (!_output.CanRead || !_output.CanWrite || !_output.CanSeek ||
                    length != expected.Length || _output.Length != length || _output.Position != length ||
                    !_output.GetBuffer().AsSpan(0, (int)length).SequenceEqual(expected))
                    throw new InvalidOperationException($"{typeof(T).Name}: borrowed write literal, completion or ownership mismatch.");
            }
        }
        foreach (Func<T> read in new Func<T>[] { NativeRead, ReflectionRead, GeneratedDefaultRead, GeneratedMetadataRead })
        {
            for (int i = 0; i < 2; i++)
            {
                _input.Position = 1;
                _fixture.CheckValue(read());
                if (!_input.CanRead || !_input.CanSeek || _input.CanWrite || _input.Position != _input.Length ||
                    _input.Length != expected.Length || !_fixture.Wire.AsSpan().SequenceEqual(expected))
                    throw new InvalidOperationException($"{typeof(T).Name}: borrowed read completion or ownership mismatch.");
            }
        }
        Console.WriteLine($"BDN-STREAM-PREFLIGHT model={typeof(T).Name} bytes={expected.Length} sha256={Convert.ToHexString(SHA256.HashData(expected))} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} outputs=8/8 values=8/8 reuse=pass ownership=pass");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _input.Dispose();
        _output.Dispose();
    }

    private void ResetOutput()
    {
        _output.Position = 0;
        _output.SetLength(0);
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Write")]
    public long NativeWrite()
    {
        ResetOutput();
        _fixture.NativeStreamWrite(_output);
        return _output.Length;
    }

    [Benchmark, BenchmarkCategory("Write")]
    public long ReflectionWrite()
    {
        ResetOutput();
        _fixture.ReflectionStreamWrite(_output);
        return _output.Length;
    }

    [Benchmark, BenchmarkCategory("Write")]
    public long GeneratedDefaultWrite()
    {
        ResetOutput();
        _fixture.DefaultStreamWrite(_output);
        return _output.Length;
    }

    [Benchmark, BenchmarkCategory("Write")]
    public long GeneratedMetadataWrite()
    {
        ResetOutput();
        _fixture.MetadataStreamWrite(_output);
        return _output.Length;
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Read")]
    public T NativeRead()
    {
        _input.Position = 0;
        return _fixture.NativeStreamRead(_input, _readerSettings);
    }

    [Benchmark, BenchmarkCategory("Read")]
    public T ReflectionRead()
    {
        _input.Position = 0;
        return _fixture.ReflectionStreamRead(_input);
    }

    [Benchmark, BenchmarkCategory("Read")]
    public T GeneratedDefaultRead()
    {
        _input.Position = 0;
        return _fixture.DefaultStreamRead(_input);
    }

    [Benchmark, BenchmarkCategory("Read")]
    public T GeneratedMetadataRead()
    {
        _input.Position = 0;
        return _fixture.MetadataStreamRead(_input);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _input?.Dispose();
        _output?.Dispose();
        GC.SuppressFinalize(this);
    }
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class BorrowedFlatBench : BorrowedStreamBench<Flat>
{
    protected override SerializerBench<Flat> CreateFixture() => new FlatBench();
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class BorrowedNestedBench : BorrowedStreamBench<Order>
{
    [Params(3, 10)] public int Items { get; set; }
    protected override SerializerBench<Order> CreateFixture() => new NestedBench { Items = Items };
}
