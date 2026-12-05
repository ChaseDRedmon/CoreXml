using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// Public string operations, including the complete returned string and per-operation reader.
// Setup uses the same independent literal/model fixtures as the owned and borrowed matrices.
public abstract class StringSerializerBench<T> where T : class
{
    private SerializerBench<T> _fixture = null!;
    private string _wire = null!;
    private XmlReaderSettings _readerSettings = null!;

    protected abstract SerializerBench<T> CreateFixture();

    [GlobalSetup]
    public void Setup()
    {
        _fixture = CreateFixture();
        _fixture.PrepareFixture();
        byte[] expected = _fixture.Wire;
        if (!_fixture.NativeWire.AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("String fixtures require identical literal wires.");
        _wire = new UTF8Encoding(false, true).GetString(expected);
        string sha = Convert.ToHexString(SHA256.HashData(expected));
        var pin = (typeof(T).Name, expected.Length) switch
        {
            ("Flat", 69) => (68, "DAA3C87C300538C3522C618C4203A3BEF1BF3403374EEC51294A383B312A7D60"),
            ("Order", 494) => (494, "6CAEEC9477B9DC3698B8B25F6BD5D6B686AF2F58E319770D8A4FB46DE83FC259"),
            ("Order", 908) => (908, "D60DA6847725B6662AAE78D9CBFC350B617F339EEBA3496794603CA0A07EFECA"),
            _ => throw new InvalidOperationException("Unexpected string fixture.")
        };
        if ((_wire.Length, sha) != pin) throw new InvalidOperationException("String fixture identity mismatch.");
        _readerSettings = new()
        {
            ConformanceLevel = ConformanceLevel.Document, DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null, CloseInput = false, CheckCharacters = true
        };
        for (int i = 0; i < 2; i++)
        {
            foreach (string output in new[] { NativeWrite(), ReflectionWrite(), GeneratedDefaultWrite(), GeneratedMetadataWrite() })
                if (!string.Equals(output, _wire, StringComparison.Ordinal))
                    throw new InvalidOperationException($"{typeof(T).Name}: string literal mismatch.");
            foreach (T value in new[] { NativeRead(), ReflectionRead(), GeneratedDefaultRead(), GeneratedMetadataRead() })
                _fixture.CheckValue(value);
        }
        Console.WriteLine($"BDN-STRING-PREFLIGHT model={typeof(T).Name} chars={_wire.Length} utf8Bytes={expected.Length} sha256={sha} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            "outputs=8/8 values=8/8 generated=metadata carrier=string");
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Write")]
    public string NativeWrite() => _fixture.NativeStringWrite();
    [Benchmark, BenchmarkCategory("Write")]
    public string ReflectionWrite() => _fixture.ReflectionStringWrite();
    [Benchmark, BenchmarkCategory("Write")]
    public string GeneratedDefaultWrite() => _fixture.DefaultStringWrite();
    [Benchmark, BenchmarkCategory("Write")]
    public string GeneratedMetadataWrite() => _fixture.MetadataStringWrite();
    [Benchmark(Baseline = true), BenchmarkCategory("Read")]
    public T NativeRead() => _fixture.NativeStringRead(_wire, _readerSettings);
    [Benchmark, BenchmarkCategory("Read")]
    public T ReflectionRead() => _fixture.ReflectionStringRead(_wire);
    [Benchmark, BenchmarkCategory("Read")]
    public T GeneratedDefaultRead() => _fixture.DefaultStringRead(_wire);
    [Benchmark, BenchmarkCategory("Read")]
    public T GeneratedMetadataRead() => _fixture.MetadataStringRead(_wire);
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class StringFlatBench : StringSerializerBench<Flat>
{
    protected override SerializerBench<Flat> CreateFixture() => new FlatBench();
}

[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
public class StringNestedBench : StringSerializerBench<Order>
{
    [Params(3, 10)] public int Items { get; set; }
    protected override SerializerBench<Order> CreateFixture() => new NestedBench { Items = Items };
}
