using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests;

public sealed class ConvertedPart
{
    [XmlElement("message"), XmlConverter(typeof(MarkerConverter))]
    public string Message { get; set; }
    [XmlElement("other")]
    public string Other { get; set; }
}

public sealed class MarkerConverter : XmlConverter<string>
{
    public override string Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string value = reader.ReadElementContentAsString();
        return value.StartsWith("marker-", StringComparison.Ordinal)
            ? value[7..] : throw new InvalidDataException("Missing conversion marker.");
    }

    public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) =>
        writer.WriteString("marker-" + value);
}

[XmlSerializable(typeof(ConvertedPart))]
public sealed partial class ConvertedPartContext : XmlSerializerContext;

public sealed class RebuiltConverterTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Namespace_rebuild_keeps_the_converter_on_only_the_configured_member(bool generated)
    {
        XNamespace ns = "urn:example:part";
        var rootOverride = new XmlRootOverride("entry", ns.NamespaceName, ns.NamespaceName);
        var input = new ConvertedPart { Message = "A & B", Other = "unchanged" };
        string xml = generated
            ? XmlSerializer.Serialize(input, rootOverride, ConvertedPartContext.Default)
            : XmlSerializer.Serialize(input, rootOverride);
        XElement root = XElement.Parse(xml);
        Assert.Equal(ns + "entry", root.Name);
        Assert.Equal("marker-A & B", root.Element(ns + "message")?.Value);
        Assert.Equal(input.Other, root.Element(ns + "other")?.Value);
        var result = generated
            ? XmlSerializer.Deserialize<ConvertedPart>(xml, rootOverride, ConvertedPartContext.Default)
            : XmlSerializer.Deserialize<ConvertedPart>(xml, rootOverride);
        Assert.Equal(input.Message, result.Message);
        Assert.Equal(input.Other, result.Other);
    }
}
