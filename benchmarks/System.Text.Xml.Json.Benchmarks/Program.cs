using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Xml;
using System.Text.Xml.Json;
using System.Text.Xml.Serialization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

if (args is ["--verify"])
{
    foreach (int size in new[] { 1, 50, 500, 5000 })
    {
        using var candidate = new TranscodeBench { Count = size };
        candidate.Setup();
        Console.WriteLine($"Verified rows={size}, XML={candidate.ToXml()}, JSON={candidate.ToJson()}");
    }
    return;
}
BenchmarkSwitcher.FromAssembly(typeof(TranscodeBench).Assembly).Run(args);

[MemoryDiagnoser]
public class TranscodeBench : IDisposable
{
    private readonly XmlJsonTranscoder _map = XmlJsonTranscoder.FromContext<Batch>(XmlContext.Default);
    private readonly ArrayBufferWriter<byte> _destination = new();
    private readonly MemoryStream _stream = new();
    private byte[] _xml = [];
    private byte[] _json = [];

    [Params(1, 50, 500, 5000)]
    public int Count { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var batch = new Batch();
        for (int i = 0; i < Count; i++)
        {
            batch.Rows.Add(new Row
            {
                Number = i,
                Code = $"urn:synthetic:directory:{i}",
                Active = i % 2 == 0,
                Name = $"Clinic {i} & associates",
                Rank = i + 0.125m,
            });
        }
        _xml = XmlSerializer.SerializeToUtf8Bytes(batch, XmlContext.Default);
        HopToJson();
        _json = _destination.WrittenSpan.ToArray();
        ToJson();
        Verify();
        ToXml();
        byte[] other = _destination.WrittenSpan.ToArray();
        VerifyXml(other, batch);
        _destination.ResetWrittenCount();
        _map.XmlToJson(other, _destination);
        Verify();
        HopToXml();
        VerifyXml(_stream.GetBuffer().AsSpan(0, checked((int)_stream.Length)), batch);
        _destination.ResetWrittenCount();
        _map.XmlToJson(_stream.GetBuffer().AsSpan(0, checked((int)_stream.Length)), _destination);
        Verify();
    }

    private static void VerifyXml(ReadOnlySpan<byte> xml, Batch expected)
    {
        Batch actual = XmlSerializer.Deserialize<Batch>(xml, XmlContext.Default)!;
        if (actual.Rows.Count != expected.Rows.Count) throw new InvalidDataException("Wrong row count.");
        for (int i = 0; i < actual.Rows.Count; ++i)
        {
            Row a = actual.Rows[i];
            Row b = expected.Rows[i];
            if (a.Number != b.Number || a.Active != b.Active || a.Rank != b.Rank ||
                !string.Equals(a.Name, b.Name, StringComparison.Ordinal) || !string.Equals(a.Code, b.Code, StringComparison.Ordinal))
                throw new InvalidDataException("Different row values.");
        }
    }

    private void Verify()
    {
        if (!_destination.WrittenSpan.SequenceEqual(_json))
            throw new InvalidDataException("Different JSON bytes or XML values.");
    }

    [Benchmark]
    public int HopToJson()
    {
        _destination.ResetWrittenCount();
        Batch batch = XmlSerializer.Deserialize<Batch>(_xml.AsSpan(), XmlContext.Default)!;
        using var writer = new Utf8JsonWriter(_destination);
        writer.WriteStartObject();
        writer.WritePropertyName("Batch"u8);
        JsonSerializer.Serialize(writer, batch, JsonContext.Default.Batch);
        writer.WriteEndObject();
        writer.Flush();
        return _destination.WrittenCount;
    }

    [Benchmark]
    public int ToJson()
    {
        _destination.ResetWrittenCount();
        _map.XmlToJson(_xml, _destination);
        return _destination.WrittenCount;
    }

    [Benchmark]
    public int HopToXml()
    {
        _stream.SetLength(0);
        var reader = new Utf8JsonReader(_json);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
            !reader.Read() || !reader.ValueTextEquals("Batch"u8) || !reader.Read())
            throw new InvalidDataException();
        Batch batch = JsonSerializer.Deserialize(ref reader, JsonContext.Default.Batch)!;
        if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject || reader.Read())
            throw new InvalidDataException();
        XmlSerializer.Serialize(_stream, batch, XmlContext.Default);
        return checked((int)_stream.Length);
    }

    [Benchmark]
    public int ToXml()
    {
        _destination.ResetWrittenCount();
        _map.JsonToXml(_json, _destination);
        return _destination.WrittenCount;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _stream.Dispose();
        GC.SuppressFinalize(this);
    }
}

public sealed class Batch
{
    [XmlElement("Row", IsUnwrapped = true)]
    [JsonPropertyName("Row")]
    public List<Row> Rows { get; set; } = [];
}

public sealed class Row
{
    public int Number { get; set; }
    public string Code { get; set; } = "";
    public bool Active { get; set; }
    public string Name { get; set; } = "";
    public decimal Rank { get; set; }
}

[XmlSerializable(typeof(Batch))]
[XmlSerializable(typeof(Row))]
public sealed partial class XmlContext : XmlSerializerContext;

[JsonSerializable(typeof(Batch))]
internal sealed partial class JsonContext : JsonSerializerContext;
