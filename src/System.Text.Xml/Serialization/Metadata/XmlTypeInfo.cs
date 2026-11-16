using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Xml;

namespace System.Text.Xml.Serialization.Metadata;

public enum XmlMemberKind { Element, Attribute, Text }

public interface IXmlTypeInfoResolver
{
    XmlTypeInfo? GetTypeInfo(Type type);
}

public sealed class XmlPropertyInfo
{
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false)
    {
        ArgumentNullException.ThrowIfNull(propertyType);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (kind != XmlMemberKind.Text) XmlConvert.VerifyNCName(name);
        if (namespaceUri == "http://www.w3.org/2000/xmlns/" || (kind == XmlMemberKind.Attribute && name == "xmlns"))
            throw new ArgumentException("Namespace declarations are not object members.", nameof(name));
        if (kind == XmlMemberKind.Attribute && name == "nil" && namespaceUri == "http://www.w3.org/2001/XMLSchema-instance")
            throw new ArgumentException("The xsi:nil attribute is reserved for null values.", nameof(name));
        Name = name;
        PropertyType = propertyType;
        Get = get;
        Set = set;
        Kind = kind;
        NamespaceUri = namespaceUri;
        IsRequired = isRequired;
    }

    /// <summary>Constructs an immutable member with signed output order; the original overload uses zero.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired) => Order = order;

    /// <summary>Constructs an immutable member with a write predicate evaluated after its getter.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order) => ShouldSerialize = shouldSerialize;

    /// <summary>Optional write predicate; false omits optional members and rejects suppression of required members.</summary>
    public Func<object, object?, bool>? ShouldSerialize { get; }
    /// <summary>Output order within the attribute/content phases; equal values retain definition-list order.</summary>
    public int Order { get; }
    public string Name { get; }
    public string NamespaceUri { get; }
    /// <summary>Declared member type; retains public parameterless constructors for concrete collection construction.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type PropertyType { get; }
    public Func<object, object?> Get { get; }
    public Action<object, object?>? Set { get; }
    public XmlMemberKind Kind { get; }
    public bool IsRequired { get; }
}

public class XmlTypeInfo
{
    internal readonly Dictionary<(string, string, XmlMemberKind), int> Lookup = new();
    internal readonly int TextIndex = -1;

    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject,
        IEnumerable<XmlPropertyInfo> properties, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        XmlConvert.VerifyNCName(rootName);
        if (namespaceUri == "http://www.w3.org/2000/xmlns/")
            throw new ArgumentException("The xmlns namespace is reserved.", nameof(namespaceUri));
        Type = type;
        RootName = new XmlQualifiedName(rootName, namespaceUri);
        CreateObject = createObject;
        var members = properties.OrderBy(p => p?.Order ?? 0).ToArray();
        Properties = new ReadOnlyCollection<XmlPropertyInfo>(members);
        for (int i = 0; i < members.Length; i++)
        {
            var p = members[i] ?? throw new ArgumentException("Null property metadata.", nameof(properties));
            if (!Lookup.TryAdd((p.Name, p.NamespaceUri, p.Kind), i))
                throw new ArgumentException($"Duplicate XML member '{p.Name}'.", nameof(properties));
            if (p.Kind == XmlMemberKind.Text)
            {
                if (TextIndex >= 0) throw new ArgumentException("Only one text member is supported.", nameof(properties));
                TextIndex = i;
            }
            if (p.Kind != XmlMemberKind.Element && !Scalar.IsSupported(p.PropertyType))
                throw new NotSupportedException("Attribute and text members must have built-in scalar types.");
        }
        if (TextIndex >= 0 && members.Any(p => p.Kind == XmlMemberKind.Element))
            throw new NotSupportedException("Mixed-content object binding requires a lossless content model; use System.Xml.Linq.");
    }

    /// <summary>Constructs an ordinary-class definition with object-local lifecycle callbacks.</summary>
    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
        string namespaceUri, Action<object>? onSerializing, Action<object>? onSerialized,
        Action<object>? onDeserializing, Action<object>? onDeserialized)
        : this(type, rootName, createObject, properties, namespaceUri)
    {
        if ((onSerializing is not null || onSerialized is not null || onDeserializing is not null || onDeserialized is not null) &&
            (!type.IsClass || Scalar.IsSupported(type) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type)))
            throw new NotSupportedException("Lifecycle callbacks require a non-scalar, non-enumerable class contract.");
        OnSerializing = onSerializing; OnSerialized = onSerialized;
        OnDeserializing = onDeserializing; OnDeserialized = onDeserialized;
    }

    /// <summary>Constructs an ordinary-class definition with an optional object-binding unmapped-member override.</summary>
    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
        string namespaceUri, Action<object>? onSerializing, Action<object>? onSerialized,
        Action<object>? onDeserializing, Action<object>? onDeserialized, XmlUnmappedMemberHandling? unmappedMemberHandling)
        : this(type, rootName, createObject, properties, namespaceUri, onSerializing, onSerialized, onDeserializing, onDeserialized)
    {
        if (unmappedMemberHandling is { } handling)
        {
            if (!Enum.IsDefined(handling)) throw new ArgumentOutOfRangeException(nameof(unmappedMemberHandling));
            if (!type.IsClass || Scalar.IsSupported(type) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
                throw new NotSupportedException("Unmapped-member handling requires a non-scalar, non-enumerable class contract.");
        }
        UnmappedMemberHandling = unmappedMemberHandling;
    }

    /// <summary>Overrides options for unknown attributes/elements during ordinary object binding; null inherits options.</summary>
    /// <remarks>Nil, scalar, collection and structural hosts retain options policy. Does not cascade to other contracts.</remarks>
    public XmlUnmappedMemberHandling? UnmappedMemberHandling { get; }

    /// <summary>Runs before ordinary object member getters, after contract compatibility checks.</summary>
    public Action<object>? OnSerializing { get; }
    /// <summary>Runs after successful object content, not after host close, flush or document completion.</summary>
    public Action<object>? OnSerialized { get; }
    /// <summary>Runs after a compatible instance is constructed, before ordinary assignments.</summary>
    public Action<object>? OnDeserializing { get; }
    /// <summary>Runs after successful object binding and required checks, not after document completion.</summary>
    public Action<object>? OnDeserialized { get; }
    internal bool HasCallbacks => OnSerializing is not null || OnSerialized is not null || OnDeserializing is not null || OnDeserialized is not null;

    public Type Type { get; }
    public XmlQualifiedName RootName { get; }
    public Func<object>? CreateObject { get; }
    public IReadOnlyList<XmlPropertyInfo> Properties { get; }
}

/// <summary>Immutable metadata associated with T; factory binding is typed, other members retain the base API.</summary>
public sealed class XmlTypeInfo<T> : XmlTypeInfo
{
    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri = "")
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri) { }

    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<object>? onSerializing, Action<object>? onSerialized, Action<object>? onDeserializing, Action<object>? onDeserialized)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized) { }

    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<object>? onSerializing, Action<object>? onSerialized, Action<object>? onDeserializing, Action<object>? onDeserialized,
        XmlUnmappedMemberHandling? unmappedMemberHandling)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized, unmappedMemberHandling) { }
}
