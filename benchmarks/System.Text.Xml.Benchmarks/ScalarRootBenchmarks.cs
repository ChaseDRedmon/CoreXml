using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using StxSerializer = System.Text.Xml.XmlSerializer;
using NativeSerializer = System.Xml.Serialization.XmlSerializer;

namespace P4Performance;

// Scalar roots use built-in scalar dispatch, not generated object handlers.
// Cache both routes' setup; return complete owned bytes or the scalar value.
[MemoryDiagnoser, GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
public class ScalarRootBench
{
    private string _value = null!;
    private byte[] _wire = null!;
    private XmlSerializerOptions _options = null!;
    private NativeSerializer _native = null!;
    private System.Xml.Serialization.XmlSerializerNamespaces _namespaces = null!;
    private XmlWriterSettings _writerSettings = null!;
    private XmlReaderSettings _readerSettings = null!;

    [GlobalSetup]
    public void Setup()
    {
        _value = "Ω & Co";
        _wire = Encoding.UTF8.GetBytes("<String>Ω &amp; Co</String>");
        byte[] original = (byte[])_wire.Clone();
        string hash = Convert.ToHexString(SHA256.HashData(original));
        if (original.Length != 28 || !string.Equals(hash, "763A15C9F05D8737A6A1EDF6054F5F314B81BEC756EA0511E9E9E5A49BBD9E65", StringComparison.Ordinal))
            throw new InvalidOperationException("Scalar root fixture identity mismatch.");
        _options = new() { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        _options.MakeReadOnly();
        // The native default string root is different; select the common literal mapping.
        _native = new NativeSerializer(typeof(string), new System.Xml.Serialization.XmlRootAttribute("String") { Namespace = "" });
        _namespaces = new();
        _namespaces.Add("", "");
        _writerSettings = new()
        {
            Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, Indent = false,
            CloseOutput = false, CheckCharacters = true, NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        };
        _readerSettings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = true,
            CloseInput = false, ConformanceLevel = ConformanceLevel.Document, MaxCharactersInDocument = 67108864
        };
        byte[] native = NativeWrite();
        if (!native.AsSpan().SequenceEqual(original) || !PublicWrite().AsSpan().SequenceEqual(original) ||
!string.Equals(NativeRead(), _value, StringComparison.Ordinal) || !string.Equals(PublicRead(), _value, StringComparison.Ordinal) || !_wire.AsSpan().SequenceEqual(original))
            throw new InvalidOperationException("Scalar root literal/value mismatch.");
        Console.WriteLine($"BDN-PREFLIGHT model=StringRoot bytes={original.Length} sha256={hash} " +
            $"coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(StxSerializer).Assembly.Location)))} " +
            $"nativeBytes={native.Length} nativeSha256={Convert.ToHexString(SHA256.HashData(native))} outputs=2/2 values=2/2 scalar=built-in");
    }

    [Benchmark(Baseline = true), BenchmarkCategory("Write")]
    public byte[] NativeWrite()
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, _writerSettings))
            _native.Serialize(writer, _value, _namespaces);
        return stream.ToArray();
    }

    [Benchmark, BenchmarkCategory("Write")]
    public byte[] PublicWrite() => StxSerializer.SerializeToUtf8Bytes(_value, _options);

    [Benchmark(Baseline = true), BenchmarkCategory("Read")]
    public string NativeRead()
    {
        using var stream = new MemoryStream(_wire, writable: false);
        string value;
        using (var reader = XmlReader.Create(stream, _readerSettings))
        {
            value = (string)_native.Deserialize(reader)!;
            if (reader.MoveToContent() != XmlNodeType.None || !reader.EOF)
                throw new InvalidOperationException("Native scalar reader did not complete the document.");
        }
        if (!stream.CanRead || !stream.CanSeek || stream.CanWrite || stream.Position != stream.Length)
            throw new InvalidOperationException("Native scalar reader completion/ownership mismatch.");
        return value;
    }

    [Benchmark, BenchmarkCategory("Read")]
    public string PublicRead() => StxSerializer.Deserialize<string>(_wire.AsSpan(), _options)!;
}
