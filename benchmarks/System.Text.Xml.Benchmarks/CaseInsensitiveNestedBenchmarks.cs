using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using System.Security.Cryptography;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using S = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// Same independent document and value oracle as NestedBench. Compare the enabled
// option against the existing case-sensitive rows without changing input bytes.
[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByParams)]
public class CaseInsensitiveNestedBench
{
    [Params(3, 256)] public int Items { get; set; }
    private byte[] _wire = null!;
    private XmlSerializerOptions _reflection = null!;
    private DefaultContext _default = null!;
    private MetadataContext _metadata = null!;

    [GlobalSetup]
    public void Setup()
    {
        var fixture = new NestedBench { Items = Items };
        fixture.PrepareInput();
        _wire = fixture.Wire;
        byte[] original = (byte[])_wire.Clone();
        _reflection = new() { PropertyNameCaseInsensitive = true, TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        _default = new(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        _metadata = new(new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        fixture.CheckValue(ReflectionRead());
        fixture.CheckValue(GeneratedDefaultRead());
        fixture.CheckValue(GeneratedMetadataRead());
        if (!_wire.AsSpan().SequenceEqual(original)) throw new InvalidOperationException("Case-insensitive input changed.");
        // Prove enabled option semantics outside timing with independently changed
        // member element casing, leaving root and collection structure exact.
        byte[] aliases = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(original)
            .Replace("<Sku>", "<sKU>", StringComparison.Ordinal).Replace("</Sku>", "</sKU>", StringComparison.Ordinal));
        fixture.CheckValue(S.Deserialize<Order>(aliases.AsSpan(), _reflection));
        fixture.CheckValue(S.Deserialize<Order>(aliases.AsSpan(), _default));
        fixture.CheckValue(S.Deserialize<Order>(aliases.AsSpan(), _metadata));
        Console.WriteLine($"BDN-PREFLIGHT model=CaseInsensitiveOrder items={Items} bytes={original.Length} sha256={Convert.ToHexString(SHA256.HashData(original))} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(S).Assembly.Location)))} values=3/3 aliases=3/3 native=not-comparable");
    }

    [Benchmark(Baseline = true)] public Order ReflectionRead() => S.Deserialize<Order>(_wire.AsSpan(), _reflection)!;
    [Benchmark] public Order GeneratedDefaultRead() => S.Deserialize<Order>(_wire.AsSpan(), _default)!;
    [Benchmark] public Order GeneratedMetadataRead() => S.Deserialize<Order>(_wire.AsSpan(), _metadata)!;
}
