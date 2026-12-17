using System.Xml;

namespace System.Text.Xml.Serialization.Metadata;

internal sealed class XmlNamespaceDeclarationsInfo
{
    private enum StorageKind
    {
        StxNamespaces,
        BclNamespaces,
        Dictionary,
        IDictionary,
        IReadOnlyDictionary
    }

    private readonly StorageKind _kind;

    internal Type MemberType { get; }
    internal Func<object, object?>? Get { get; }
    internal Action<object, object?>? Set { get; }

    private XmlNamespaceDeclarationsInfo(Type memberType, StorageKind kind, Func<object, object?>? get, Action<object, object?>? set)
    {
        MemberType = memberType;
        _kind = kind;
        Get = get;
        Set = set;
    }

    internal static XmlNamespaceDeclarationsInfo Create(Type memberType, Func<object, object?>? get, Action<object, object?>? set)
    {
        ArgumentNullException.ThrowIfNull(memberType);
        if (get is null && set is null)
        {
            throw new ArgumentException("At least one accessor (getter or setter) must be provided for [XmlNamespaceDeclarations].", nameof(get));
        }
        StorageKind kind = ClassifyMemberType(memberType);
        return new XmlNamespaceDeclarationsInfo(memberType, kind, get, set);
    }

    internal static bool IsSupportedMemberType(Type memberType) =>
        memberType == typeof(XmlSerializerNamespaces) ||
        memberType == typeof(System.Xml.Serialization.XmlSerializerNamespaces) ||
        memberType == typeof(Dictionary<string, string>) ||
        memberType == typeof(IDictionary<string, string>) ||
        memberType == typeof(IReadOnlyDictionary<string, string>);

    private static StorageKind ClassifyMemberType(Type memberType)
    {
        if (memberType == typeof(XmlSerializerNamespaces)) return StorageKind.StxNamespaces;
        if (memberType == typeof(System.Xml.Serialization.XmlSerializerNamespaces)) return StorageKind.BclNamespaces;
        if (memberType == typeof(Dictionary<string, string>)) return StorageKind.Dictionary;
        if (memberType == typeof(IDictionary<string, string>)) return StorageKind.IDictionary;
        if (memberType == typeof(IReadOnlyDictionary<string, string>)) return StorageKind.IReadOnlyDictionary;
        throw new NotSupportedException(
            $"[XmlNamespaceDeclarations] member type '{memberType}' is not supported. Use XmlSerializerNamespaces, System.Xml.Serialization.XmlSerializerNamespaces, Dictionary<string, string>, IDictionary<string, string>, or IReadOnlyDictionary<string, string>.");
    }

    internal List<KeyValuePair<string, string>>? ExtractBindings(object owner, Xml10Edition edition)
    {
        if (Get is null) return null;
        object? raw = Get(owner);
        if (raw is null) return null;

        List<KeyValuePair<string, string>>? result = null;
        switch (_kind)
        {
            case StorageKind.StxNamespaces:
            {
                if (raw is not XmlSerializerNamespaces stx)
                {
                    ThrowHelper.ThrowValueNotAssignable(MemberType);
                    return null;
                }
                if (stx.Count == 0) return null;
                stx.ValidateForEdition(edition);
                ReadOnlySpan<KeyValuePair<string, string>> span = stx.AsSpan();
                result = new List<KeyValuePair<string, string>>(span.Length);
                for (int i = 0; i < span.Length; i++) result.Add(span[i]);
                return result;
            }
            case StorageKind.BclNamespaces:
            {
                if (raw is not System.Xml.Serialization.XmlSerializerNamespaces bcl)
                {
                    ThrowHelper.ThrowValueNotAssignable(MemberType);
                    return null;
                }
                XmlQualifiedName[] entries = bcl.ToArray();
                if (entries.Length == 0) return null;
                result = new List<KeyValuePair<string, string>>(entries.Length);
                for (int i = 0; i < entries.Length; i++)
                {
                    string prefix = entries[i].Name;
                    string ns = entries[i].Namespace;
                    XmlSerializerNamespaces.ValidateBinding(prefix, ns, edition);
                    Upsert(result, prefix, ns);
                }
                return result;
            }
            case StorageKind.Dictionary:
            case StorageKind.IDictionary:
            {
                if (raw is not IDictionary<string, string> dict)
                {
                    ThrowHelper.ThrowValueNotAssignable(MemberType);
                    return null;
                }
                if (dict.Count == 0) return null;
                result = new List<KeyValuePair<string, string>>(dict.Count);
                foreach (KeyValuePair<string, string> kvp in dict)
                {
                    XmlSerializerNamespaces.ValidateBinding(kvp.Key, kvp.Value, edition);
                    Upsert(result, kvp.Key, kvp.Value);
                }
                return result;
            }
            case StorageKind.IReadOnlyDictionary:
            {
                if (raw is not IReadOnlyDictionary<string, string> roDict)
                {
                    ThrowHelper.ThrowValueNotAssignable(MemberType);
                    return null;
                }
                if (roDict.Count == 0) return null;
                result = new List<KeyValuePair<string, string>>(roDict.Count);
                foreach (KeyValuePair<string, string> kvp in roDict)
                {
                    XmlSerializerNamespaces.ValidateBinding(kvp.Key, kvp.Value, edition);
                    Upsert(result, kvp.Key, kvp.Value);
                }
                return result;
            }
            default:
                return null;
        }
    }

    internal void CommitRead(object owner, List<KeyValuePair<string, string>>? captured)
    {
        if (captured is null || captured.Count == 0) return;

        if (Set is null)
        {
            if (Get is null) return;
            object? existing = Get(owner);
            if (existing is null) return;
            switch (_kind)
            {
                case StorageKind.StxNamespaces:
                {
                    var stx = (XmlSerializerNamespaces)existing;
                    for (int i = 0; i < captured.Count; i++) stx.Add(captured[i].Key, captured[i].Value);
                    return;
                }
                case StorageKind.BclNamespaces:
                {
                    var bcl = (System.Xml.Serialization.XmlSerializerNamespaces)existing;
                    for (int i = 0; i < captured.Count; i++) bcl.Add(captured[i].Key, captured[i].Value);
                    return;
                }
                case StorageKind.Dictionary:
                case StorageKind.IDictionary:
                {
                    var dict = (IDictionary<string, string>)existing;
                    for (int i = 0; i < captured.Count; i++) dict[captured[i].Key] = captured[i].Value;
                    return;
                }
                default:
                    return;
            }
        }

        object created;
        switch (_kind)
        {
            case StorageKind.StxNamespaces:
            {
                var stx = new XmlSerializerNamespaces();
                for (int i = 0; i < captured.Count; i++) stx.Add(captured[i].Key, captured[i].Value);
                created = stx;
                break;
            }
            case StorageKind.BclNamespaces:
            {
                var bcl = new System.Xml.Serialization.XmlSerializerNamespaces();
                for (int i = 0; i < captured.Count; i++) bcl.Add(captured[i].Key, captured[i].Value);
                created = bcl;
                break;
            }
            default:
            {
                var dict = new Dictionary<string, string>(captured.Count, StringComparer.Ordinal);
                for (int i = 0; i < captured.Count; i++) dict[captured[i].Key] = captured[i].Value;
                created = dict;
                break;
            }
        }
        Set(owner, created);
    }

    private static void Upsert(List<KeyValuePair<string, string>> list, string prefix, string ns)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Key, prefix, StringComparison.Ordinal))
            {
                list[i] = new KeyValuePair<string, string>(prefix, ns);
                return;
            }
        }
        list.Add(new KeyValuePair<string, string>(prefix, ns));
    }
}

public partial class XmlTypeInfo
{
    internal XmlNamespaceDeclarationsInfo? NamespaceDeclarations { get; }

    private XmlTypeInfo(XmlTypeInfo source, XmlNamespaceDeclarationsInfo namespaceDeclarations) : this(source)
    {
        NamespaceDeclarations = namespaceDeclarations;
        SerializeHandler = null;
    }

    /// <summary>Returns an immutable copy configured with an <see cref="XmlNamespaceDeclarationsAttribute"/> member.</summary>
    public XmlTypeInfo WithNamespaceDeclarations(Type memberType, Func<object, object?>? get, Action<object, object?>? set)
    {
        XmlNamespaceDeclarationsInfo info = XmlNamespaceDeclarationsInfo.Create(memberType, get, set);
        return new XmlTypeInfo(this, info);
    }
}

public sealed partial class XmlTypeInfo<T>
{
    /// <summary>Returns an immutable copy configured with an <see cref="XmlNamespaceDeclarationsAttribute"/> member.</summary>
    public new XmlTypeInfo<T> WithNamespaceDeclarations(Type memberType, Func<object, object?>? get, Action<object, object?>? set) =>
        new(base.WithNamespaceDeclarations(memberType, get, set));

    /// <summary>Returns an immutable copy configured with a typed <see cref="XmlNamespaceDeclarationsAttribute"/> member.</summary>
    public XmlTypeInfo<T> WithNamespaceDeclarations<TMember>(Func<T, TMember?>? get, Action<T, TMember?>? set)
    {
        Func<object, object?>? boxedGet = get is null ? null : o => get((T)o);
        Action<object, object?>? boxedSet = set is null ? null : (o, v) => set((T)o, (TMember?)v);
        return new XmlTypeInfo<T>(base.WithNamespaceDeclarations(typeof(TMember), boxedGet, boxedSet));
    }
}
