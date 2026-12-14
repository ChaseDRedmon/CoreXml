using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Xml.Nodes;

namespace System.Text.Xml.Serialization.Metadata;

public sealed partial class ReflectionXmlTypeInfoResolver
{
    private static bool CollectWildcard(PropertyInfo property, ref List<PropertyInfo>? wildcards)
    {
        bool elements = property.IsDefined(typeof(XmlAnyElementAttribute), inherit: false);
        bool attributes = property.IsDefined(typeof(XmlAnyAttributeAttribute), inherit: false);
        if (!elements && !attributes) return false;
        Type expected = elements ? typeof(List<XmlElementNode>) : typeof(List<XmlAttributeNode>);
        if (elements == attributes || property.PropertyType != expected || property.GetIndexParameters().Length != 0 ||
            property.GetMethod is not { IsPublic: true, IsStatic: false } ||
            property.SetMethod is not { IsPublic: true, IsStatic: false } setter ||
            setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) ||
            property.IsDefined(typeof(RequiredMemberAttribute), inherit: false))
            throw new InvalidOperationException($"'{property.Name}' requires one wildcard attribute and a public read-write '{expected}' property.");
        foreach (var metadata in property.CustomAttributes)
            if (metadata.AttributeType.Assembly == typeof(XmlAnyElementAttribute).Assembly &&
                metadata.AttributeType != typeof(XmlAnyElementAttribute) && metadata.AttributeType != typeof(XmlAnyAttributeAttribute))
                throw new InvalidOperationException($"Wildcard '{property.Name}' cannot have another XML member mapping.");
        (wildcards ??= []).Add(property);
        return true;
    }

    private static XmlTypeInfo AttachWildcards(XmlTypeInfo info, List<PropertyInfo>? wildcards)
    {
        if (wildcards is null) return info;
        foreach (var property in wildcards)
        {
            if (property.PropertyType == typeof(List<XmlElementNode>))
                info = info.WithAnyElements(o => (List<XmlElementNode>?)property.GetValue(o),
                    (o, v) => property.SetValue(o, v));
            else
                info = info.WithAnyAttributes(o => (List<XmlAttributeNode>?)property.GetValue(o),
                    (o, v) => property.SetValue(o, v));
        }
        return info;
    }
}
