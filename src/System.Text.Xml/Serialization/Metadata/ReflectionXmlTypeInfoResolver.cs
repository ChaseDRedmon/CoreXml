using System.Reflection;
using System.Xml;

namespace System.Text.Xml.Serialization.Metadata;

/// <summary>Reflection-backed public-property contracts. Prefer generated contexts for static models.</summary>
public sealed class ReflectionXmlTypeInfoResolver : IXmlTypeInfoResolver
{
    public static ReflectionXmlTypeInfoResolver Instance { get; } = new();

    public XmlTypeInfo? GetTypeInfo(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (!type.IsClass || !type.IsVisible || type == typeof(object) || type.IsAbstract || type.ContainsGenericParameters)
            throw new NotSupportedException($"'{type}' is not a supported concrete object contract.");
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Any(m => m.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute))))
                throw new NotSupportedException("C# required members need constructor/required-contract support (not yet implemented).");
        var root = type.GetCustomAttribute<XmlRootAttribute>();
        var properties = new List<XmlPropertyInfo>();
        foreach (var p in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (p.GetMethod?.IsPublic != true || p.GetIndexParameters().Length != 0) continue;
            bool ignored = p.IsDefined(typeof(XmlIgnoreAttribute)), required = p.IsDefined(typeof(XmlRequiredAttribute));
            if (ignored && required) throw new InvalidOperationException($"Conflicting XmlIgnore and XmlRequired on property '{p.Name}'.");
            if (ignored) continue;
            var element = p.GetCustomAttribute<XmlElementAttribute>();
            var attribute = p.GetCustomAttribute<XmlAttributeAttribute>();
            bool text = p.IsDefined(typeof(XmlTextAttribute));
            if ((element is null ? 0 : 1) + (attribute is null ? 0 : 1) + (text ? 1 : 0) > 1)
                throw new InvalidOperationException($"Conflicting XML mapping on '{p.Name}'.");
            if (p.SetMethod?.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)) == true)
                throw new NotSupportedException($"Init-only property '{p.Name}' needs constructor binding (not yet supported).");
            properties.Add(new XmlPropertyInfo(element?.Name ?? attribute?.Name ?? p.Name, p.PropertyType,
                p.GetValue, p.SetMethod?.IsPublic == true ? p.SetValue : null,
                attribute is not null ? XmlMemberKind.Attribute : text ? XmlMemberKind.Text : XmlMemberKind.Element,
                element?.Namespace ?? attribute?.Namespace ?? "", required, p.GetCustomAttribute<XmlPropertyOrderAttribute>()?.Order ?? 0));
        }
        var constructor = type.GetConstructor(Type.EmptyTypes);
        bool callbacks = !Scalar.IsSupported(type) && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
        return new XmlTypeInfo(type, root?.Name ?? XmlConvert.EncodeLocalName(type.Name),
            constructor is null ? null : () => constructor.Invoke(null), properties, root?.Namespace ?? "",
            callbacks && typeof(IXmlOnSerializing).IsAssignableFrom(type) ? static o => ((IXmlOnSerializing)o).OnSerializing() : null,
            callbacks && typeof(IXmlOnSerialized).IsAssignableFrom(type) ? static o => ((IXmlOnSerialized)o).OnSerialized() : null,
            callbacks && typeof(IXmlOnDeserializing).IsAssignableFrom(type) ? static o => ((IXmlOnDeserializing)o).OnDeserializing() : null,
            callbacks && typeof(IXmlOnDeserialized).IsAssignableFrom(type) ? static o => ((IXmlOnDeserialized)o).OnDeserialized() : null,
            type.GetCustomAttribute<XmlUnmappedMemberHandlingAttribute>(inherit: false)?.UnmappedMemberHandling);
    }
}
