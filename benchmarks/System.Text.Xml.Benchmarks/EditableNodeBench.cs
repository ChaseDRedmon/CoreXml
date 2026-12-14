using BenchmarkDotNet.Attributes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Native = System.Xml;

namespace P4Performance;

/// <summary>Compare complete UTF-8 read, edit and rewrite operations, not parser-only costs.</summary>
[MemoryDiagnoser]
public class EditableNodeBench
{
    private const string Item = "<item id=\"old\">before <b>Ω</b> &amp; after</item>";
    private static readonly Native.XmlWriterSettings s_settings = new()
    {
        Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true,
        Indent = false, NewLineHandling = Native.NewLineHandling.Entitize,
    };
    private readonly EditEnvelopeContext _context = new();
    private byte[] _input = null!;

    [Params(1, 128)]
    public int Items { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        string prefix = "<r><n>" + string.Concat(Enumerable.Repeat(Item, Items - 1));
        _input = Encoding.UTF8.GetBytes(prefix + Item + "</n></r>");
        var expected = XElement.Parse(prefix +
            "<item id=\"x&amp;y\">before <b>Ω</b> &amp; after</item></n></r>", LoadOptions.PreserveWhitespace);
        foreach (byte[] bytes in new[] { NativeEdit(), MappedEdit() })
        {
            var actual = XElement.Parse(Encoding.UTF8.GetString(bytes), LoadOptions.PreserveWhitespace);
            // Expanded names and ordered content must agree. A redundant empty default
            // declaration is not an ordinary attribute and can vary between writers.
            actual.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration && a.Value.Length == 0).Remove();
            if (!XNode.DeepEquals(expected, actual))
                throw new InvalidOperationException("Edited XML differs from the independently specified fixture.");
        }
        string core = typeof(XmlElementNode).Assembly.Location;
        Console.WriteLine($"BDN-PREFLIGHT model=EditableNode items={Items} bytes={_input.Length} " +
            $"sha256={Convert.ToHexString(SHA256.HashData(_input))} coreSha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core)))}");
    }

    [Benchmark(Baseline = true)]
    public byte[] NativeEdit()
    {
        using var input = new MemoryStream(_input, writable: false);
        var document = new Native.XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        document.Load(input);
        var item = (Native.XmlElement)document.DocumentElement!.FirstChild!.LastChild!;
        item.SetAttribute("id", "x&y");
        using var output = new MemoryStream();
        using (var writer = Native.XmlWriter.Create(output, s_settings)) document.WriteTo(writer);
        return output.ToArray();
    }

    [Benchmark]
    public byte[] MappedEdit()
    {
        using var input = new MemoryStream(_input, writable: false);
        EditEnvelope envelope = XmlSerializer.Deserialize<EditEnvelope>(input, _context)!;
        var item = (XmlElementNode)envelope.Node!.ChildNodes[^1];
        item.SetAttribute(new XmlAttributeNode("id", "x&y"));
        using var output = new MemoryStream();
        XmlSerializer.Serialize(output, envelope, _context);
        return output.ToArray();
    }
}

[XmlRoot("r")]
public sealed class EditEnvelope
{
    [XmlElement("n")] public XmlElementNode? Node { get; set; }
}

[XmlSerializable(typeof(EditEnvelope))]
public partial class EditEnvelopeContext : XmlSerializerContext;
