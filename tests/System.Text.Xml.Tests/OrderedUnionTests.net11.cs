using System.Text.Xml;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class OrderedUnionTests
{
    [Fact]
    public void Classifier_replay_rejects_capture_before_losing_inherited_prefixes()
    {
        const string input = """<Outer xmlns:p="urn:codes"><choice><n code="p:Code"/></choice></Outer>""";
        var error = Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<OrderedOuter>(input));
        Assert.Contains("replay", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Direct_case_cannot_own_the_discriminator_twice()
    {
        const string input = """<OrderedDirect case="XmlElementNode"><b/></OrderedDirect>""";
        Assert.Throws<NotSupportedException>(() => XmlSerializer.Deserialize<OrderedDirect>(input));
        OrderedDirect value = XmlSerializer.Deserialize<OrderedBox>("<R><n><b/></n></R>")!.Node!;
        Assert.Throws<NotSupportedException>(() => XmlSerializer.Serialize(value));
    }
}

[XmlRoot("Outer")]
public sealed class OrderedOuter
{
    [XmlElement("choice")] public OrderedChoice Value { get; set; }
}

[XmlUnion(TypeClassifier = typeof(XmlUnionStructuralClassifier))]
public union OrderedChoice(OrderedBox, int);

[XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "case", DiscriminatorNamespace = "")]
public union OrderedDirect(XmlElementNode, int);
