using System.Collections;
using System.Globalization;
using System.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Schema;

/// <summary>Projects a finite, supplied flat-class write contract to owned XSD 1.0 text.</summary>
/// <remarks>Validation is one-way for successful writes of nonnull roots, not a deserialization
/// guarantee or an exact characterization of emitted documents. No external schemas are resolved.</remarks>
public static class XmlSchemaProjection
{
    private const string Xsd = "http://www.w3.org/2001/XMLSchema";
    private const int OutputLimit = 64 * 1024;

    /// <summary>Exports empty-namespace Element/Attribute contracts over string, bool, int and nullable bool/int.</summary>
    /// <remarks>Uses exactly these options and this definition, never resolver lookup. Converter registrations
    /// reject before freezing; otherwise options freeze even when projection subsequently rejects.
    /// As with serialization, concurrent mutation of mutable options is not supported.</remarks>
    public static string Export(XmlTypeInfo typeInfo, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(options);
        // MakeReadOnly currently only tests converter factory identity. Keep rejection before it:
        // neither converter Type getters nor future eager converter initialization may be probed here.
        if (options.Converters.Count != 0) throw Unsupported();
        options.MakeReadOnly();

        var type = typeInfo.Type;
        VerifyRuntimeType(type);
        // Do not use CollectionShape.Inspect: it can construct generic types and reflection invokers.
        if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters || type == typeof(object) ||
            Scalar.IsSupported(type) || typeof(IEnumerable).IsAssignableFrom(type) ||
            typeof(Delegate).IsAssignableFrom(type) || typeInfo.PolymorphicBase is not null ||
            typeInfo.DerivedTypes is not null || options.IgnoreReferenceCycles ||
            typeInfo.RootName.Namespace.Length != 0 || typeInfo.Properties.Count > 64)
            throw Unsupported();
        VerifyName(typeInfo.RootName.Name);
        foreach (var property in typeInfo.Properties)
        {
            VerifyName(property.Name);
            if (property.NamespaceUri.Length != 0 ||
                property.Kind is not (XmlMemberKind.Element or XmlMemberKind.Attribute)) throw Unsupported();
            _ = SchemaType(property.PropertyType);
            if (property.Kind == XmlMemberKind.Element && options.MaxDepth < 2 &&
                (property.IsRequired || EffectiveCondition(property, options) != XmlIgnoreCondition.WhenWriting))
                throw Unsupported();
        }

        using var text = new BoundedWriter();
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            CheckCharacters = true,
            NewLineHandling = NewLineHandling.Entitize
        }))
        {
            writer.WriteStartElement("xs", "schema", Xsd);
            writer.WriteAttributeString("elementFormDefault", "unqualified");
            writer.WriteAttributeString("attributeFormDefault", "unqualified");
            writer.WriteStartElement("xs", "element", Xsd);
            writer.WriteAttributeString("name", typeInfo.RootName.Name);
            // Root is deliberately not nillable: null roots are outside this profile.
            writer.WriteStartElement("xs", "complexType", Xsd);
            writer.WriteStartElement("xs", "sequence", Xsd);
            // XmlTypeInfo snapshots members in stable Order order; the serializer uses that list
            // in two phases (attributes first). XSD sequences describe only the content phase.
            foreach (var property in typeInfo.Properties)
            {
                if (property.Kind != XmlMemberKind.Element || Omitted(property, options)) continue;
                var condition = EffectiveCondition(property, options);
                bool conditional = !property.IsRequired && (property.ShouldSerialize is not null ||
                    condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull ||
                    property.IgnoreCondition is null && options.IgnoreNullValues && CanBeNull(property.PropertyType));
                bool nullable = CanBeNull(property.PropertyType) &&
                    (!options.RespectNullableAnnotations || property.IsGetNullable) &&
                    (property.IsRequired || !(condition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull) &&
                        !(property.IgnoreCondition is null && options.IgnoreNullValues));
                writer.WriteStartElement("xs", "element", Xsd);
                writer.WriteAttributeString("name", property.Name);
                writer.WriteAttributeString("type", SchemaType(property.PropertyType));
                writer.WriteAttributeString("minOccurs", conditional ? "0" : "1");
                writer.WriteAttributeString("nillable", nullable ? "true" : "false");
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            foreach (var property in typeInfo.Properties)
            {
                if (property.Kind != XmlMemberKind.Attribute || Omitted(property, options)) continue;
                var condition = EffectiveCondition(property, options);
                bool optional = !property.IsRequired && (CanBeNull(property.PropertyType) ||
                    property.ShouldSerialize is not null || condition == XmlIgnoreCondition.WhenWritingDefault);
                writer.WriteStartElement("xs", "attribute", Xsd);
                writer.WriteAttributeString("name", property.Name);
                writer.WriteAttributeString("type", SchemaType(property.PropertyType));
                writer.WriteAttributeString("use", optional ? "optional" : "required");
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        return text.ToString();
    }

    private static XmlIgnoreCondition EffectiveCondition(XmlPropertyInfo property, XmlSerializerOptions options) =>
        property.IgnoreCondition ?? options.DefaultIgnoreCondition;

    private static bool Omitted(XmlPropertyInfo property, XmlSerializerOptions options) =>
        !property.IsRequired && EffectiveCondition(property, options) == XmlIgnoreCondition.WhenWriting;

    private static bool CanBeNull(Type type) => type == typeof(string) || Nullable.GetUnderlyingType(type) is not null;

    private static void VerifyRuntimeType(Type type)
    {
        // object.GetType is nonvirtual; never ask a supplied Type wrapper about itself.
        if (!ReferenceEquals(((object)type).GetType(), typeof(object).GetType())) throw Unsupported();
    }

    private static string SchemaType(Type type)
    {
        VerifyRuntimeType(type);
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return "xs:string";
        if (type == typeof(bool)) return "xs:boolean";
        if (type == typeof(int)) return "xs:int";
        throw Unsupported();
    }

    private static void VerifyName(string name)
    {
        if (name.Length is 0 or > 256) throw Unsupported();
        try { XmlConvert.VerifyNCName(name); }
        catch (XmlException) { throw Unsupported(); }
        // XSD 1.0 names use the XML 1.0 fourth-edition name repertoire. Reject surrogate
        // pairs rather than export names that the XML writer accepts but XSD cannot declare.
        if (name.Any(char.IsSurrogate)) throw Unsupported();
    }

    private static NotSupportedException Unsupported() =>
        new("The supplied write contract is outside the finite XML schema projection profile.");

    private sealed class BoundedWriter() : StringWriter(CultureInfo.InvariantCulture)
    {
        private void Check(int count)
        {
            if (count > OutputLimit - GetStringBuilder().Length) throw Unsupported();
        }

        public override void Write(char value) { Check(1); base.Write(value); }
        public override void Write(string? value) { Check(value?.Length ?? 0); base.Write(value); }
        public override void Write(char[] buffer, int index, int count) { Check(count); base.Write(buffer, index, count); }
        public override void Write(ReadOnlySpan<char> buffer) { Check(buffer.Length); base.Write(buffer); }
    }
}
