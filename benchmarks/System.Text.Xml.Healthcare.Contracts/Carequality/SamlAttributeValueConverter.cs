using System.Text.Xml.Serialization;
using System.Xml;

namespace System.Text.Xml.Healthcare.Contracts.Carequality;

/// <summary>
/// Narrow ITI-40 test projection. The contract permits either text or a single coded child.
/// Converting just the choice keeps the three enclosing collections in generated metadata.
/// </summary>
public sealed class SamlAttributeValueConverter : XmlConverter<SamlAttributeValue>
{
    internal const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string V3 = CarequalityNamespaces.Hl7V3;
    private static readonly XmlQualifiedName Coded = new("CE", V3);

    public override SamlAttributeValue Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        bool empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (empty) return new() { StringValue = string.Empty };

        string text = reader.NodeType is CoreXmlNodeType.Element or CoreXmlNodeType.EndElement
            ? string.Empty : reader.ReadContentAsString();
        if (reader.NodeType == CoreXmlNodeType.EndElement)
        {
            reader.ReadEndElement();
            return new() { StringValue = text };
        }

        if (!string.IsNullOrWhiteSpace(text) || reader.NodeType != CoreXmlNodeType.Element ||
            !string.Equals(reader.NamespaceURI, V3, StringComparison.Ordinal) || reader.LocalName is not ("Role" or "PurposeOfUse"))
            throw new XmlException("Expected text or one HL7 Role or PurposeOfUse.");

        bool role = string.Equals(reader.LocalName, "Role", StringComparison.Ordinal);
        string? type = reader.GetAttribute("type", Xsi);
        if (type is not null)
        {
            var name = type.AsSpan().Trim(" \t\r\n");
            int colon = name.IndexOf(':');
            if (colon == 0 || !name[(colon + 1)..].SequenceEqual("CE") ||
                !string.Equals(reader.LookupNamespace(colon < 0 ? string.Empty : name[..colon].ToString()), V3, StringComparison.Ordinal))
                throw new XmlException("Expected an HL7 CE type.");
        }
        var code = new SamlHl7CodedElement
        {
            Code = reader.GetAttribute("code") ?? throw new XmlException("Missing code."),
            CodeSystem = reader.GetAttribute("codeSystem") ?? throw new XmlException("Missing code system."),
            CodeSystemName = reader.GetAttribute("codeSystemName"),
            DisplayName = reader.GetAttribute("displayName"),
            ExplicitType = type is null ? null : Coded,
        };
        empty = reader.IsEmptyElement;
        reader.ReadStartElement();
        if (!empty) reader.ReadEndElement();
        reader.ReadEndElement();
        return role ? new() { Role = code } : new() { PurposeOfUse = code };
    }

    public override void Write(CoreXmlWriter writer, SamlAttributeValue value, XmlSerializerOptions options)
    {
        var code = value.Role ?? value.PurposeOfUse;
        if (value.StringValue is { } text && code is null)
        {
            writer.WriteString(text);
            return;
        }
        if (code is null || value.StringValue is not null || (value.Role is not null && value.PurposeOfUse is not null))
            throw new XmlException("Exactly one text or coded value is required.");
        if (code.ExplicitType is not null && !Coded.Equals(code.ExplicitType))
            throw new XmlException("Expected an HL7 CE type.");
        writer.WriteStartElement(string.Empty, value.Role is null ? "PurposeOfUse" : "Role", V3);
        if (code.ExplicitType is not null)
        {
            writer.WriteStartAttribute("xsi", "type", Xsi);
            writer.WriteQualifiedName("CE", V3);
            writer.WriteEndAttribute();
        }
        writer.WriteAttributeString("code", code.Code);
        writer.WriteAttributeString("codeSystem", code.CodeSystem);
        if (code.CodeSystemName is not null) writer.WriteAttributeString("codeSystemName", code.CodeSystemName);
        if (code.DisplayName is not null) writer.WriteAttributeString("displayName", code.DisplayName);
        writer.WriteEndElement();
    }
}
