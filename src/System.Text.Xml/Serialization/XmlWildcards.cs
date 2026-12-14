namespace System.Text.Xml.Serialization;

/// <summary>Captures unmatched elements on a public read-write List of XML element nodes.</summary>
/// <remarks>Members are emitted after declared elements, in wildcard-list order.</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class XmlAnyElementAttribute : Attribute;

/// <summary>Captures unmatched attributes on a public read-write List of XML attribute nodes.</summary>
/// <remarks>Namespace declarations and serializer metadata are not ordinary attributes.</remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class XmlAnyAttributeAttribute : Attribute;
