using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Serialization;
using System.Xml;
using Bcl = System.Xml.Serialization;

namespace System.Text.Xml.Healthcare.Contracts.Tefca;

// The NE2008 queryMatchObservation and minimumDegreeMatch values derive from
// abstract ANY. The fixture uses a typed INT in the HL7 namespace.
[Bcl.XmlType("INT", Namespace = TefcaNamespaces.Hl7V3)]
[XmlConverter(typeof(XcpdIntegerConverter))]
public sealed class XcpdInteger
{
    [Bcl.XmlAttribute("type", Namespace = XcpdIntegerConverter.Xsi)]
    public XmlQualifiedName ExplicitType { get; set; } = new("INT", TefcaNamespaces.Hl7V3);

    [Bcl.XmlAttribute("value")]
    public int Value { get; set; }
}

public sealed class XcpdIntegerConverter : XmlConverter<XcpdInteger>
{
    internal const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    public override XcpdInteger Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        string type = reader.GetAttribute("type", Xsi)?.Trim(' ', '\t', '\r', '\n') ?? throw new XmlException("Missing HL7 integer type.");
        int colon = type.IndexOf(':', StringComparison.Ordinal);
        if (colon == 0 || !type.AsSpan(colon + 1).SequenceEqual("INT") ||
            !string.Equals(reader.LookupNamespace(colon < 0 ? string.Empty : type[..colon]), TefcaNamespaces.Hl7V3, StringComparison.Ordinal))
            throw new XmlException("Expected a qualified HL7 INT.");
        int value = XmlConvert.ToInt32(reader.GetAttribute("value") ?? throw new XmlException("Missing integer value."));
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty) reader.ReadEndElement();
        return new XcpdInteger { Value = value };
    }

    public override void Write(CoreXmlWriter writer, XcpdInteger value, XmlSerializerOptions options)
    {
        if (value.ExplicitType is not { Name: "INT", Namespace: TefcaNamespaces.Hl7V3 })
            throw new XmlException("Expected a qualified HL7 INT.");
        writer.WriteStartAttribute("xsi", "type", Xsi);
        writer.WriteQualifiedName("INT", TefcaNamespaces.Hl7V3);
        writer.WriteEndAttribute();
        writer.WriteAttributeString("value", XmlConvert.ToString(value.Value));
    }
}

// An EN/PN is ordered. Distinct part types let the stock XmlSerializer
// preserve the same order as the explicit System.Text.Xml converter.
[XmlConverter(typeof(XcpdNameConverter))]
public sealed class XcpdPersonName
{
    [Bcl.XmlAttribute("use")]
    public string? Use { get; set; }

    [Bcl.XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    // The stock XmlSerializer can assign null when the name contains only attributes.
    [AllowNull]
    [Bcl.XmlText(typeof(string))]
    [Bcl.XmlElement("prefix", typeof(XcpdPrefix), Namespace = TefcaNamespaces.Hl7V3)]
    [Bcl.XmlElement("given", typeof(XcpdGiven), Namespace = TefcaNamespaces.Hl7V3)]
    [Bcl.XmlElement("family", typeof(XcpdFamily), Namespace = TefcaNamespaces.Hl7V3)]
    [Bcl.XmlElement("suffix", typeof(XcpdSuffix), Namespace = TefcaNamespaces.Hl7V3)]
    [Bcl.XmlElement("delimiter", typeof(XcpdDelimiter), Namespace = TefcaNamespaces.Hl7V3)]
    public object[] Parts { get; set => field = value ?? []; } = [];
}

public abstract class XcpdNamePart
{
    [Bcl.XmlAttribute("qualifier")]
    public string? Qualifier { get; set; }

    [Bcl.XmlAttribute("nullFlavor")]
    public string? NullFlavor { get; set; }

    [Bcl.XmlText]
    public string? Text { get; set; }
}

public sealed class XcpdPrefix : XcpdNamePart;
public sealed class XcpdGiven : XcpdNamePart;
public sealed class XcpdFamily : XcpdNamePart;
public sealed class XcpdSuffix : XcpdNamePart;
public sealed class XcpdDelimiter : XcpdNamePart;

public sealed class XcpdNameConverter : XmlConverter<XcpdPersonName>
{
    public override XcpdPersonName Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        var name = new XcpdPersonName { Use = reader.GetAttribute("use"), NullFlavor = reader.GetAttribute("nullFlavor") };
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return name;

        var parts = new List<object>();
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element when reader.NamespaceURI is TefcaNamespaces.Hl7V3:
                    XcpdNamePart part = reader.LocalName switch
                    {
                        "prefix" => new XcpdPrefix(),
                        "given" => new XcpdGiven(),
                        "family" => new XcpdFamily(),
                        "suffix" => new XcpdSuffix(),
                        "delimiter" => new XcpdDelimiter(),
                        _ => throw new XmlException("Unknown HL7 name component."),
                    };
                    part.Qualifier = reader.GetAttribute("qualifier");
                    part.NullFlavor = reader.GetAttribute("nullFlavor");
                    part.Text = reader.ReadElementContentAsString();
                    parts.Add(part);
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.CDATA:
                case CoreXmlNodeType.SignificantWhitespace:
                case CoreXmlNodeType.Whitespace:
                    parts.Add(reader.Value);
                    reader.Read();
                    break;
                case CoreXmlNodeType.Comment:
                case CoreXmlNodeType.ProcessingInstruction:
                    reader.Read();
                    break;
                default:
                    throw new XmlException("Unexpected content in an HL7 name.");
            }
        }
        reader.ReadEndElement();
        name.Parts = parts.ToArray();
        return name;
    }

    public override void Write(CoreXmlWriter writer, XcpdPersonName value, XmlSerializerOptions options)
    {
        if (value.Use is { } use) writer.WriteAttributeString("use", use);
        if (value.NullFlavor is { } missing) writer.WriteAttributeString("nullFlavor", missing);
        foreach (object item in value.Parts)
        {
            if (item is string text)
            {
                writer.WriteString(text);
                continue;
            }
            string local = item switch
            {
                XcpdPrefix => "prefix",
                XcpdGiven => "given",
                XcpdFamily => "family",
                XcpdSuffix => "suffix",
                XcpdDelimiter => "delimiter",
                _ => throw new XmlException("Unknown HL7 name component."),
            };
            var part = (XcpdNamePart)item;
            writer.WriteStartElement(local, TefcaNamespaces.Hl7V3);
            if (part.Qualifier is { } qualifier) writer.WriteAttributeString("qualifier", qualifier);
            if (part.NullFlavor is { } flavor) writer.WriteAttributeString("nullFlavor", flavor);
            if (!string.IsNullOrEmpty(part.Text)) writer.WriteString(part.Text);
            writer.WriteEndElement();
        }
    }
}
