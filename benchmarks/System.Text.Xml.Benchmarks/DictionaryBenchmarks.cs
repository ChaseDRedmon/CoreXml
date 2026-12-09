using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// System.Xml.Serialization.XmlSerializer does not support IDictionary members.
// These are library-only object operations, not a native comparison.
[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class DictionaryBench
{
    [Params(4, 256, 4096)] public int Entries { get; set; }

    private DictionaryPayload _sample = null!;
    private byte[] _wire = null!;
    private XmlSerializerOptions _reflection = null!;
    private DictionaryDefaultContext _default = null!;
    private DictionaryMetadataContext _metadata = null!;

    private static string Key(int i) => string.Create(CultureInfo.InvariantCulture, $"part-{i:D4}&Ω");
    private static int Value(int i) => i * 17 - 5;

    [GlobalSetup]
    public void Setup()
    {
        var (length, expectedSha) = Entries switch
        {
            4 => (256, "7705A777404664D7B33A617D7033D33188CA3F065081246E07048653012A28CE"),
            256 => (14561, "B09920DAF1C5BC092839FB1B0BCD050F8586A09F32594C31F69CC1964E34C80D"),
            4096 => (236948, "48C524B04F6B99A860DAB5E78B27E217351DB73175972021264157EE4B2FB043"),
            _ => throw new ArgumentOutOfRangeException(nameof(Entries))
        };
        _sample = new DictionaryPayload();
        var literal = new StringBuilder("<catalog><Values>");
        for (int i = 0; i < Entries; i++)
        {
            _sample.Values.Add(Key(i), Value(i));
            literal.Append(CultureInfo.InvariantCulture, $"<Entry key=\"part-{i:D4}&amp;Ω\"><Value>{i * 17 - 5}</Value></Entry>");
        }
        literal.Append("</Values></catalog>");
        _wire = Encoding.UTF8.GetBytes(literal.ToString());
        if (_wire.Length != length || !string.Equals(Convert.ToHexString(SHA256.HashData(_wire)), expectedSha, StringComparison.Ordinal))
            throw new InvalidOperationException("Dictionary fixture identity mismatch.");
        _reflection = new() { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        _default = new DictionaryDefaultContext();
        _metadata = new DictionaryMetadataContext();
        var handler = typeof(XmlTypeInfo).GetProperty("SerializeHandler", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing current handler observation property.");
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { _default, _metadata })
        {
            var info = context.GetTypeInfo(typeof(DictionaryPayload)) ?? throw new InvalidOperationException("Missing dictionary payload metadata.");
            if (info.Properties.Count != 1 || info.Properties[0].PropertyType != typeof(Dictionary<string, int>) || handler.GetValue(info) is not null)
                throw new InvalidOperationException("Dictionary payload must use generated metadata, not a direct writer.");
        }
        foreach (byte[] bytes in new[] { ReflectionWrite(), GeneratedDefaultWrite(), GeneratedMetadataWrite() })
            if (!bytes.AsSpan().SequenceEqual(_wire)) throw new InvalidOperationException("Dictionary literal byte oracle mismatch.");
        foreach (DictionaryPayload value in new[] { ReflectionRead(), GeneratedDefaultRead(), GeneratedMetadataRead(), _sample })
            Check(value);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(_wire)), expectedSha, StringComparison.Ordinal)) throw new InvalidOperationException("Dictionary input changed.");
        Console.WriteLine($"BDN-DICTIONARY-PREFLIGHT entries={Entries} bytes={length} sha256={expectedSha} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            "defaultWriteHandler=False metadataWriteHandler=False outputs=3/3 values=3/3 native=not-comparable");
    }

    private void Check(DictionaryPayload value)
    {
        if (value.Values.Count != Entries) throw new InvalidOperationException("Dictionary count mismatch.");
        for (int i = 0; i < Entries; i++)
            if (!value.Values.TryGetValue(Key(i), out int actual) || actual != Value(i))
                throw new InvalidOperationException("Dictionary entry mismatch.");
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Write")]
    public byte[] ReflectionWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _reflection);
    [Benchmark, BenchmarkCategory("Write")]
    public byte[] GeneratedDefaultWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _default);
    [Benchmark, BenchmarkCategory("Write")]
    public byte[] GeneratedMetadataWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _metadata);
    [Benchmark(Baseline = true), BenchmarkCategory("Read")]
    public DictionaryPayload ReflectionRead() => StxSerializer.Deserialize<DictionaryPayload>(_wire.AsSpan(), _reflection)!;
    [Benchmark, BenchmarkCategory("Read")]
    public DictionaryPayload GeneratedDefaultRead() => StxSerializer.Deserialize<DictionaryPayload>(_wire.AsSpan(), _default)!;
    [Benchmark, BenchmarkCategory("Read")]
    public DictionaryPayload GeneratedMetadataRead() => StxSerializer.Deserialize<DictionaryPayload>(_wire.AsSpan(), _metadata)!;
}

[XmlRoot("catalog")]
public sealed class DictionaryPayload
{
    public Dictionary<string, int> Values { get; set; } = new(StringComparer.Ordinal);
}

[XmlSerializable(typeof(DictionaryPayload))]
public partial class DictionaryDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(DictionaryPayload))]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class DictionaryMetadataContext : XmlSerializerContext;
