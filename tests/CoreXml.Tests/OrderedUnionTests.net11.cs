using CoreXml;
using CoreXml.Nodes;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class OrderedUnionTests
{
    [Test]
    public void Classifier_replay_rejects_capture_before_losing_inherited_prefixes()
    {
        const string input = """<Outer xmlns:p="urn:codes"><choice><n code="p:Code"/></choice></Outer>""";
        var error = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<OrderedOuter>(input));
        error.Message.ShouldContain("replay",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Direct_case_cannot_own_the_discriminator_twice()
    {
        const string input = """<OrderedDirect case="XmlElementNode"><b/></OrderedDirect>""";
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize<OrderedDirect>(input));
        OrderedDirect value = XmlSerializer.Deserialize<OrderedBox>("<R><n><b/></n></R>")!.Node!;
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(value));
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
