using BenchmarkDotNet.Attributes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;

namespace P4Performance;

[MemoryDiagnoser]
public class WideAttributeBench
{
    [Params(24, 64, 256, 1024, 4096)]
    public int Count { get; set; }

    private byte[] _bytes = [];
    private Utf8XmlReaderState _state;

    [GlobalSetup]
    public void Setup()
    {
        var xml = new StringBuilder("<r");
        for (int i = 0; i < Count; i++) xml.Append(" a").Append(i).Append("='v'");
        _bytes = Encoding.UTF8.GetBytes(xml.Append("/>").ToString());
        _state = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxAttributes = Count });
        if (ReadAttributes() != Count) throw new InvalidOperationException("Incomplete start tag.");
        string core = typeof(Utf8XmlReader).Assembly.Location;
        Console.WriteLine($"BDN-TOKEN-PREFLIGHT model=WideAttributes count={Count} bytes={_bytes.Length} " +
            $"sha256={Convert.ToHexString(SHA256.HashData(_bytes))} coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core)))}");
    }

    [Benchmark]
    public int ReadAttributes()
    {
        int seen = 0;
        var reader = new Utf8XmlReader(_bytes, state: _state);
        while (reader.Read())
            if (reader.TokenType == XmlTokenType.Attribute) seen++;
        return seen;
    }
}
