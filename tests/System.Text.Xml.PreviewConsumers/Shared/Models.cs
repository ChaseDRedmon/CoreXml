using System.Text.Xml.Serialization;

namespace PreviewConsumers;

[XmlRoot("parcel", Namespace = "urn:preview")]
public sealed class Parcel
{
    [XmlAttribute("code", Namespace = "urn:labels")]
    public string Code { get; set; } = "";
    [XmlElement("title", Namespace = "urn:preview"), XmlPropertyOrder(1)]
    public string Title { get; set; } = "";
    [XmlElement("detail", Namespace = "urn:preview"), XmlPropertyOrder(2)]
    public Detail Detail { get; set; } = new();
    [XmlElement("numbers", Namespace = "urn:preview"), XmlPropertyOrder(3)]
    public int[] Numbers { get; set; } = [];
    [XmlElement("words", Namespace = "urn:preview"), XmlPropertyOrder(4)]
    public List<string> Words { get; set; } = [];
    [XmlElement("map", Namespace = "urn:preview"), XmlPropertyOrder(5)]
    public Dictionary<string, string> Map { get; set; } = new();
    [XmlElement("optional", Namespace = "urn:preview"), XmlPropertyOrder(6)]
    public string? Optional { get; set; } = "seed";
}

public sealed class Detail
{
    [XmlElement("value", Namespace = "urn:preview")]
    public int Value { get; set; }
}
