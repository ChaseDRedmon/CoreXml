using System.Collections.ObjectModel;
using System.Xml;

namespace System.Text.Xml.Serialization.Metadata;

public enum XmlMemberKind { Element, Attribute, Text }

public interface IXmlTypeInfoResolver
{
    XmlTypeInfo? GetTypeInfo(Type type);
}

public sealed class XmlPropertyInfo
{
    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set,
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
    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired) => Order = order;

    /// <summary>Constructs an immutable member with a write predicate evaluated after its getter.</summary>
    public XmlPropertyInfo(string name, Type propertyType, Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order) => ShouldSerialize = shouldSerialize;

    /// <summary>Optional write predicate; false omits optional members and rejects suppression of required members.</summary>
    public Func<object, object?, bool>? ShouldSerialize { get; }
    /// <summary>Output order within the attribute/content phases; equal values retain definition-list order.</summary>
    public int Order { get; }
    public string Name { get; }
    public string NamespaceUri { get; }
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
}
