using CoreXml.Serialization;
using System.Text;
using System.Xml.Linq;
using Xunit;

namespace CoreXml.Tests;

public sealed class RootOverrideItem
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    public string? Label { get; set; }

    [XmlElement("Foreign", Namespace = "urn:foreign")]
    public string? Foreign { get; set; }
}

public sealed class RootOverrideEnvelope
{
    [XmlAttribute("version")]
    public string? Version { get; set; }

    public string? Title { get; set; }

    public RootOverrideItem? Child { get; set; }

    public List<RootOverrideItem>? Items { get; set; }
}

public sealed class RootOverrideTextHolder
{
    [XmlAttribute("lang")]
    public string? Lang { get; set; }

    [XmlText]
    public string? Body { get; set; }
}

[XmlSerializable(typeof(RootOverrideEnvelope))]
[XmlSerializable(typeof(RootOverrideItem))]
[XmlSerializable(typeof(RootOverrideTextHolder))]
public sealed partial class RootOverrideTestContext : XmlSerializerContext;

public sealed class XmlRootOverrideTests
{
    private const string ContractNs = "http://example.org/contract";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComplexObject_RootAndDefaultNamespaceOverride_RoundTripsAndPreservesAttributesAndExplicitNamespaces(bool useContext)
    {
        var input = new RootOverrideEnvelope
        {
            Version = "2",
            Title = "Order",
            Child = new RootOverrideItem { Id = "c1", Label = "Nested", Foreign = "External" },
            Items = [new RootOverrideItem { Id = "i1", Label = "First", Foreign = "F1" }]
        };
        var rootOverride = new XmlRootOverride("CustomRoot", ContractNs, defaultElementNamespace: ContractNs);

        string xml = useContext
            ? XmlSerializer.Serialize(input, rootOverride, RootOverrideTestContext.Default)
            : XmlSerializer.Serialize(input, rootOverride);

        XNamespace ns = ContractNs;
        XNamespace foreign = "urn:foreign";
        XElement root = XElement.Parse(xml);
        Assert.Equal(ns + "CustomRoot", root.Name);
        Assert.Equal("2", (string?)root.Attribute("version"));
        Assert.Equal("Order", (string?)root.Element(ns + "Title"));

        XElement child = Assert.Single(root.Elements(ns + "Child"));
        Assert.Equal("c1", (string?)child.Attribute("id"));
        Assert.Equal("Nested", (string?)child.Element(ns + "Label"));
        Assert.Equal("External", (string?)child.Element(foreign + "Foreign"));

        XElement items = Assert.Single(root.Elements(ns + "Items"));
        XElement item = Assert.Single(items.Elements("Item"));
        Assert.Equal("i1", (string?)item.Attribute("id"));
        Assert.Equal("First", (string?)item.Element(ns + "Label"));
        Assert.Equal("F1", (string?)item.Element(foreign + "Foreign"));

        RootOverrideEnvelope? decoded = useContext
            ? XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride, RootOverrideTestContext.Default)
            : XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride);

        Assert.NotNull(decoded);
        Assert.Equal("2", decoded.Version);
        Assert.Equal("Order", decoded.Title);
        Assert.Equal("c1", decoded.Child?.Id);
        Assert.Equal("Nested", decoded.Child?.Label);
        Assert.Equal("External", decoded.Child?.Foreign);
        Assert.Single(decoded.Items!);
        Assert.Equal("i1", decoded.Items![0].Id);
        Assert.Equal("First", decoded.Items[0].Label);
        Assert.Equal("F1", decoded.Items[0].Foreign);
    }

    [Fact]
    public void DefaultElementNamespace_RejectsUnqualifiedWireElementWhenDisallowUnmapped()
    {
        const string xml = "<CustomRoot xmlns=\"http://example.org/contract\"><Title xmlns=\"\">WrongNs</Title></CustomRoot>";
        var rootOverride = new XmlRootOverride("CustomRoot", ContractNs, defaultElementNamespace: ContractNs);
        var strict = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };

        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride, strict));

        // With default Skip handling, the unqualified child does not bind to Title.
        RootOverrideEnvelope? skipped = XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride);
        Assert.NotNull(skipped);
        Assert.Null(skipped.Title);
    }

    [Fact]
    public void ScalarsAndCollections_RootOverride_RoundTripWithCustomQName()
    {
        var intOverride = new XmlRootOverride("Count", ContractNs);
        string intXml = XmlSerializer.Serialize(42, intOverride);
        Assert.Equal($"<Count xmlns=\"{ContractNs}\">42</Count>", intXml);
        Assert.Equal(42, XmlSerializer.Deserialize<int>(intXml, intOverride));

        var nullableOverride = new XmlRootOverride("Maybe", ContractNs);
        string nilXml = XmlSerializer.Serialize<int?>(null, nullableOverride);
        Assert.Null(XmlSerializer.Deserialize<int?>(nilXml, nullableOverride));

        var bytesOverride = new XmlRootOverride("Blob", ContractNs);
        byte[] payload = [1, 2, 3, 4];
        string binXml = XmlSerializer.Serialize(payload, bytesOverride);
        Assert.Equal(payload, XmlSerializer.Deserialize<byte[]>(binXml, bytesOverride));

        var listOverride = new XmlRootOverride("Batch", ContractNs, defaultElementNamespace: ContractNs);
        List<RootOverrideItem> list = [new RootOverrideItem { Id = "1", Label = "One" }];
        string listXml = XmlSerializer.Serialize(list, listOverride);
        XElement listRoot = XElement.Parse(listXml);
        Assert.Equal(XNamespace.Get(ContractNs) + "Batch", listRoot.Name);
        List<RootOverrideItem>? decodedList = XmlSerializer.Deserialize<List<RootOverrideItem>>(listXml, listOverride);
        Assert.Single(decodedList!);
        Assert.Equal("One", decodedList![0].Label);
    }

    [Fact]
    public void OmitRootElement_WritesContentsDirectlyIntoCallerElement()
    {
        using var stream = new MemoryStream();
        using (CoreXmlWriter writer = XmlSerializerOptions.Default.CreateCandidateWriter(stream))
        {
            writer.WriteStartElement("Header", ContractNs);
            var contentsOverride = new XmlRootOverride("Header", ContractNs, defaultElementNamespace: ContractNs, omitRootElement: true);
            XmlSerializer.Serialize(writer, new RootOverrideTextHolder { Lang = "en", Body = "hello" }, contentsOverride, RootOverrideTestContext.Default);
            writer.WriteEndElement();
        }

        string xml = Encoding.UTF8.GetString(stream.ToArray());
        XElement root = XElement.Parse(xml);
        Assert.Equal(XNamespace.Get(ContractNs) + "Header", root.Name);
        Assert.Equal("en", (string?)root.Attribute("lang"));
        Assert.Equal("hello", root.Value);
    }

    [Fact]
    public void InvalidRootOverride_ThrowsArgumentException()
    {
        var omit = new XmlRootOverride("A", ContractNs, omitRootElement: true);
        Assert.Throws<ArgumentException>(() => XmlSerializer.Serialize(1, omit));
        Assert.Throws<ArgumentException>(() => XmlSerializer.Deserialize<int>("<A/>", omit));
        Assert.Throws<ArgumentException>(() => XmlSerializer.Serialize(1, new XmlRootOverride("bad:name")));
        Assert.Throws<ArgumentException>(() => XmlSerializer.Serialize(1, new XmlRootOverride("")));

        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        Assert.Throws<ArgumentException>(() => XmlSerializer.Serialize(1, new XmlRootOverride("\u037F"), fourth));
    }
}
