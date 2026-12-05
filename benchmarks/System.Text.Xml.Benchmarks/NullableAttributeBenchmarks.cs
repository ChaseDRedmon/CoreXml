using BenchmarkDotNet.Attributes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// Nullable value attributes have no ordinary native XmlSerializer equivalent.
[MemoryDiagnoser]
public class NullableAttributeBench
{
    [Params(false, true)] public bool Nil { get; set; }
    private NullableAttributePayload _sample = null!;
    private XmlSerializerOptions _reflection = null!;
    private NullableAttributeDefaultContext _default = null!;
    private NullableAttributeMetadataContext _metadata = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sample = new() { Count = Nil ? null : -7, Active = Nil ? null : false, Value = 17 };
        byte[] wire = Encoding.UTF8.GetBytes(Nil ? "<optional><Value>17</Value></optional>"
            : "<optional count=\"-7\" active=\"false\"><Value>17</Value></optional>");
        _reflection = new() { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        _default = new();
        _metadata = new();
        var handler = typeof(XmlTypeInfo).GetProperty("SerializeHandler", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing current handler observation property.");
        bool direct = typeof(XmlTypeInfo).GetField("SupportsDirectNullableAttributeHandlers")?.GetRawConstantValue() is true;
        if ((handler.GetValue(_default.NullableAttributePayload) is not null) != direct ||
            handler.GetValue(_metadata.NullableAttributePayload) is not null)
            throw new InvalidOperationException("Nullable attribute handler capability mismatch.");
        foreach (byte[] bytes in new[] { ReflectionWrite(), GeneratedDefaultWrite(), GeneratedMetadataWrite() })
        {
            if (!bytes.AsSpan().SequenceEqual(wire)) throw new InvalidOperationException("Nullable attribute literal byte oracle mismatch.");
            var value = StxSerializer.Deserialize<NullableAttributePayload>(bytes.AsSpan(), _metadata)!;
            if (value.Count != (Nil ? (int?)null : -7) || value.Active != (Nil ? (bool?)null : false) || value.Value != 17)
                throw new InvalidOperationException("Nullable attribute value oracle mismatch.");
        }
        Console.WriteLine($"BDN-NULLABLE-ATTRIBUTE-PREFLIGHT nil={Nil} bytes={wire.Length} sha256={Convert.ToHexString(SHA256.HashData(wire))} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            $"defaultWriteHandler={direct} metadataWriteHandler=False outputs=3/3 values=3/3 native=not-comparable");
    }

    [Benchmark(Baseline = true)] public byte[] ReflectionWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _reflection);
    [Benchmark] public byte[] GeneratedDefaultWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _default);
    [Benchmark] public byte[] GeneratedMetadataWrite() => StxSerializer.SerializeToUtf8Bytes(_sample, _metadata);
}

[XmlRoot("optional")]
public sealed class NullableAttributePayload
{
    public int Value { get; set; }
    [XmlAttribute("count"), XmlPropertyOrder(-1)] public int? Count { get; set; }
    [XmlAttribute("active")] public bool? Active { get; set; }
}

[XmlSerializable(typeof(NullableAttributePayload))]
public partial class NullableAttributeDefaultContext : XmlSerializerContext;

[XmlSerializable(typeof(NullableAttributePayload))]
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
public partial class NullableAttributeMetadataContext : XmlSerializerContext;
