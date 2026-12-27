using CoreXml.Serialization;
using System.Text;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase(false)]
    [TestCase(true)]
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
        root.Name.ShouldBe(ns + "CustomRoot");
        ((string?)root.Attribute("version")).ShouldBe("2");
        ((string?)root.Element(ns + "Title")).ShouldBe("Order");

        XElement child = root.Elements(ns + "Child").ShouldHaveSingleItem();
        ((string?)child.Attribute("id")).ShouldBe("c1");
        ((string?)child.Element(ns + "Label")).ShouldBe("Nested");
        ((string?)child.Element(foreign + "Foreign")).ShouldBe("External");

        XElement items = root.Elements(ns + "Items").ShouldHaveSingleItem();
        XElement item = items.Elements("Item").ShouldHaveSingleItem();
        ((string?)item.Attribute("id")).ShouldBe("i1");
        ((string?)item.Element(ns + "Label")).ShouldBe("First");
        ((string?)item.Element(foreign + "Foreign")).ShouldBe("F1");

        RootOverrideEnvelope? decoded = useContext
            ? XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride, RootOverrideTestContext.Default)
            : XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride);

        decoded.ShouldNotBeNull();
        decoded.Version.ShouldBe("2");
        decoded.Title.ShouldBe("Order");
        (decoded.Child?.Id).ShouldBe("c1");
        (decoded.Child?.Label).ShouldBe("Nested");
        (decoded.Child?.Foreign).ShouldBe("External");
        (decoded.Items!).ShouldHaveSingleItem();
        decoded.Items![0].Id.ShouldBe("i1");
        decoded.Items[0].Label.ShouldBe("First");
        decoded.Items[0].Foreign.ShouldBe("F1");
    }

    [Test]
    public void DefaultElementNamespace_RejectsUnqualifiedWireElementWhenDisallowUnmapped()
    {
        const string xml = "<CustomRoot xmlns=\"http://example.org/contract\"><Title xmlns=\"\">WrongNs</Title></CustomRoot>";
        var rootOverride = new XmlRootOverride("CustomRoot", ContractNs, defaultElementNamespace: ContractNs);
        var strict = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride, strict));

        // With default Skip handling, the unqualified child does not bind to Title.
        RootOverrideEnvelope? skipped = XmlSerializer.Deserialize<RootOverrideEnvelope>(xml, rootOverride);
        skipped.ShouldNotBeNull();
        skipped.Title.ShouldBeNull();
    }

    [Test]
    public void ScalarsAndCollections_RootOverride_RoundTripWithCustomQName()
    {
        var intOverride = new XmlRootOverride("Count", ContractNs);
        string intXml = XmlSerializer.Serialize(42, intOverride);
        intXml.ShouldBe($"<Count xmlns=\"{ContractNs}\">42</Count>");
        XmlSerializer.Deserialize<int>(intXml, intOverride).ShouldBe(42);

        var nullableOverride = new XmlRootOverride("Maybe", ContractNs);
        string nilXml = XmlSerializer.Serialize<int?>(null, nullableOverride);
        XmlSerializer.Deserialize<int?>(nilXml, nullableOverride).ShouldBeNull();

        var bytesOverride = new XmlRootOverride("Blob", ContractNs);
        byte[] payload = [1, 2, 3, 4];
        string binXml = XmlSerializer.Serialize(payload, bytesOverride);
        XmlSerializer.Deserialize<byte[]>(binXml, bytesOverride).ShouldBe(payload);

        var listOverride = new XmlRootOverride("Batch", ContractNs, defaultElementNamespace: ContractNs);
        List<RootOverrideItem> list = [new RootOverrideItem { Id = "1", Label = "One" }];
        string listXml = XmlSerializer.Serialize(list, listOverride);
        XElement listRoot = XElement.Parse(listXml);
        listRoot.Name.ShouldBe(XNamespace.Get(ContractNs) + "Batch");
        List<RootOverrideItem>? decodedList = XmlSerializer.Deserialize<List<RootOverrideItem>>(listXml, listOverride);
        (decodedList!).ShouldHaveSingleItem();
        decodedList![0].Label.ShouldBe("One");
    }

    [Test]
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
        root.Name.ShouldBe(XNamespace.Get(ContractNs) + "Header");
        ((string?)root.Attribute("lang")).ShouldBe("en");
        root.Value.ShouldBe("hello");
    }

    [Test]
    public void InvalidRootOverride_ThrowsArgumentException()
    {
        var omit = new XmlRootOverride("A", ContractNs, omitRootElement: true);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(1, omit));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Deserialize<int>("<A/>", omit));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(1, new XmlRootOverride("bad:name")));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(1, new XmlRootOverride("")));

        var fourth = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(1, new XmlRootOverride("\u037F"), fourth));
    }
}
