using BenchmarkDotNet.Attributes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml.Dom;
using NativeDocument = System.Xml.XmlDocument;
using NativeElement = System.Xml.XmlElement;

namespace P4Performance;

/// <summary>Parse the same UTF-8 bytes and return the same projection from both DOMs.</summary>
[MemoryDiagnoser]
public class XmlDomBench
{
    private const string Item = "<p:item p:id='x&amp;y'>before <b>Ω</b> &amp; after</p:item>";
    private byte[] _wire = null!;

    public readonly record struct Row(string Name, string NamespaceUri, string? Id, string Text);

    [Params(1, 128)]
    public int Items { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _wire = Encoding.UTF8.GetBytes("<root xmlns:p='urn:dom'>" +
            string.Concat(Enumerable.Repeat(Item, Items)) + "</root>");
        var expected = Enumerable.Repeat(new Row("item", "urn:dom", "x&y", "before Ω & after"), Items).ToArray();
        if (!NativeRead().SequenceEqual(expected) || !DocumentRead().SequenceEqual(expected))
            throw new InvalidOperationException("The DOM projection does not match the independent fixture.");
        string core = typeof(XmlDocument).Assembly.Location;
        Console.WriteLine($"BDN-PREFLIGHT model=XmlDom items={Items} bytes={_wire.Length} " +
            $"sha256={Convert.ToHexString(SHA256.HashData(_wire))} coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core)))}");
    }

    [Benchmark(Baseline = true)]
    public Row[] NativeRead()
    {
        using var input = new MemoryStream(_wire, writable: false);
        var document = new NativeDocument { PreserveWhitespace = true, XmlResolver = null };
        document.Load(input);
        var rows = new Row[Items];
        int i = 0;
        foreach (NativeElement element in document.DocumentElement!.ChildNodes)
            rows[i++] = new(element.LocalName, element.NamespaceURI, element.GetAttribute("id", "urn:dom"), element.InnerText);
        return rows;
    }

    [Benchmark]
    public Row[] DocumentRead()
    {
        using var document = XmlDocument.Parse(_wire);
        var rows = new Row[Items];
        int i = 0;
        foreach (XmlElementView element in document.RootElement.EnumerateElements())
            rows[i++] = new(element.LocalName, element.NamespaceUri, element.GetAttribute("id", "urn:dom"), element.GetInnerText());
        return rows;
    }
}
