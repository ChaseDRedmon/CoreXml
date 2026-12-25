using System.Text;
using System.Text.Json;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Json;

internal enum WireKind
{
    Object, Array, String, Binary, Boolean, SByte, Byte, Int16, UInt16, Int32, UInt32, Int64, UInt64, Single, Double, Decimal,
}

/// <summary>One name and value shape. No factories, member accessors, or user objects are retained.</summary>
internal sealed class Field(string localName, string ns, string jsonName, WireKind kind, bool nullable)
{
    internal string Name { get; } = localName;
    internal string Namespace { get; } = ns;
    internal string Key { get; } = jsonName;
    internal JsonEncodedText EncodedKey { get; } = JsonEncodedText.Encode(jsonName);
    internal byte[] KeyBytes { get; } = Encoding.UTF8.GetBytes(jsonName);
    internal WireKind Kind { get; } = kind;
    internal bool Nullable { get; } = nullable;
    internal Field? Item { get; set; }
    internal bool Unwrapped { get; set; }
    internal bool Required { get; set; }
    internal XmlMemberKind MemberKind { get; set; }
    internal int Index { get; set; }
    internal string? QualifiedAttribute { get; set; }
    internal string? Declaration { get; set; }
    internal Shape? Shape { get; set; }
    internal XmlScalarElement? Simple { get; set; }
    internal XmlScalarElement? RepeatedObject { get; set; }

    internal void CheckName(string local, string ns)
    {
        if (!string.Equals(Name, local, StringComparison.Ordinal) || !string.Equals(Namespace, ns, StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected XML name or namespace.");
    }
}

internal sealed class Shape
{
    internal Field[] Members { get; set; } = [];
    internal Field? Text { get; set; }
    internal bool HasRequired { get; set; }

    internal Field FindXml(XmlMemberKind kind, string local, string ns)
    {
        foreach (Field field in Members)
        {
            if (field.MemberKind == kind && string.Equals(field.Name, local, StringComparison.Ordinal)
                && string.Equals(field.Namespace, ns, StringComparison.Ordinal)) return field;
        }
        throw new InvalidDataException("Unknown XML member.");
    }

    internal Field FindJson(ReadOnlySpan<byte> key)
    {
        foreach (Field field in Members)
            if (key.SequenceEqual(field.KeyBytes)) return field;
        throw new InvalidDataException("Unknown JSON member.");
    }
}

/// <summary>Per-depth member tracking, reused across siblings of the same or a different type.</summary>
internal sealed class SeenMembers
{
    private ulong _first;
    private ulong[]? _extra;

    internal void Clear()
    {
        _first = 0;
        if (_extra is not null) Array.Clear(_extra);
    }

    // Called once on a freshly opened object after consuming the declaration-order
    // prefix. A later out-of-order member must still observe every earlier match.
    internal void MarkPrefix(int count) => _first = count == 64 ? ulong.MaxValue : (1UL << count) - 1;

    internal void Add(Field field)
    {
        int index = field.Index;
        ulong mask = 1UL << (index & 63);
        if (index < 64)
        {
            if ((_first & mask) != 0) throw new InvalidDataException("Duplicate member.");
            _first |= mask;
        }
        else
        {
            int slot = (index >> 6) - 1;
            if (_extra is null || _extra.Length <= slot) Array.Resize(ref _extra, slot + 1);
            if ((_extra[slot] & mask) != 0) throw new InvalidDataException("Duplicate member.");
            _extra[slot] |= mask;
        }
    }

    internal void Verify(Shape shape)
    {
        if (!shape.HasRequired) return;
        foreach (Field field in shape.Members)
        {
            if (!field.Required) continue;
            int slot = (field.Index >> 6) - 1;
            ulong value = slot < 0 ? _first : _extra is not null && slot < _extra.Length ? _extra[slot] : 0;
            if ((value & (1UL << (field.Index & 63))) == 0)
                throw new InvalidDataException("A required member is missing.");
        }
    }
}

internal sealed class Schema
{
    private readonly Dictionary<Type, Shape> _shapes = [];
    private readonly Func<Type, XmlTypeInfo?>? _resolver;
    private readonly XmlJsonTranscodeOptions _options;
    private readonly bool _useMemberName;

    private Schema(Func<Type, XmlTypeInfo?>? resolver, bool useMemberName, XmlJsonTranscodeOptions options)
    {
        _resolver = resolver;
        _useMemberName = useMemberName;
        _options = options;
    }

    internal static Field Compile(XmlTypeInfo root, Func<Type, XmlTypeInfo?>? resolver,
        bool useMemberName, XmlJsonTranscodeOptions options)
    {
        var schema = new Schema(resolver, useMemberName, options);
        return schema.Build(root.Type, root.RootName.Name, root.RootName.Namespace,
            schema.Key(root.RootName.Name), root, null);
    }

    private string Key(string name)
    {
        string key = _options.PropertyNamingPolicy is null ? name : _options.PropertyNamingPolicy.ConvertName(name);
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("Empty JSON name.");
        return key;
    }

    private Field Build(Type type, string name, string ns, string key, XmlTypeInfo? supplied, XmlPropertyInfo? property)
    {
        Type actual = Nullable.GetUnderlyingType(type) ?? type;
        bool nullable = !type.IsValueType || actual != type;
        if (property is not null)
            nullable &= property.IsGetNullable && property.IsSetNullable;
        if (actual != typeof(byte[]) && ItemType(actual) is { } itemType)
        {
            if (property is null && supplied is null)
                throw new NotSupportedException("Jagged or nested arrays require a contract wrapper.");
            bool unwrapped = property?.IsUnwrappedCollection == true;
            if (property is not null && !property.IsCollectionNullable)
                nullable = false;
            string itemName = unwrapped ? name : property?.CollectionItemName ?? (_useMemberName && property is not null ? name : "Item");
            string itemNs = unwrapped ? ns : property?.CollectionItemNamespace ?? (_useMemberName && property is not null ? ns : "");
            Field item = Build(itemType, itemName, itemNs, key, null, null);
            if (item.Kind == WireKind.Object && itemNs.Length == 0 && itemName.Length <= 4096)
                item.RepeatedObject = new XmlScalarElement(itemName);
            return new Field(name, ns, key, WireKind.Array, nullable)
            {
                Unwrapped = unwrapped,
                Item = item,
            };
        }

        WireKind kind = Classify(actual);
        var field = new Field(name, ns, key, kind, nullable);
        if (kind != WireKind.Object)
        {
            if (property is { Kind: XmlMemberKind.Element } && ns.Length == 0 && name.Length <= 4096)
                field.Simple = new XmlScalarElement(name);
            return field;
        }
        if (_shapes.TryGetValue(actual, out Shape? cached))
        {
            field.Shape = cached;
            return field;
        }

        XmlTypeInfo metadata = supplied ?? _resolver?.Invoke(actual)
            ?? throw new NotSupportedException($"Missing metadata for {actual}.");
        if (metadata.Type != actual || metadata.IsUnion || metadata.Converter is not null || metadata.DerivedTypes is not null)
            throw new NotSupportedException("Static, converter-free object metadata is required.");
        var shape = new Shape { Members = new Field[metadata.Properties.Count] };
        _shapes.Add(actual, shape);
        field.Shape = shape;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<(XmlMemberKind Kind, string LocalName, string Namespace)>();
        for (int i = 0; i < shape.Members.Length; i++)
        {
            XmlPropertyInfo p = metadata.Properties[i];
            if (p.Converter is not null) throw new NotSupportedException("Custom converters do not define a JSON shape.");
            string json = p.Kind switch
            {
                XmlMemberKind.Attribute => _options.AttributePrefix + Key(p.Name),
                XmlMemberKind.Text => _options.TextKey,
                _ => Key(p.Name),
            };
            if (!keys.Add(json) || !names.Add((p.Kind, p.Name, p.NamespaceUri)))
                throw new InvalidOperationException("Ambiguous wire names.");
            Field member = Build(p.PropertyType, p.Name, p.NamespaceUri, json, null, p);
            if (member.Kind is WireKind.Object or WireKind.Array && p.Kind != XmlMemberKind.Element)
                throw new NotSupportedException("Attributes and text require scalar types.");
            member.Index = i;
            member.Required = p.IsRequired;
            member.MemberKind = p.Kind;
            shape.HasRequired |= p.IsRequired;
            if (p.Kind == XmlMemberKind.Text)
            {
                if (shape.Text is not null) throw new InvalidOperationException("Multiple text members.");
                shape.Text = member;
            }
            if (p.Kind == XmlMemberKind.Attribute && p.NamespaceUri.Length != 0)
            {
                string prefix = string.Equals(p.NamespaceUri, XmlNamespaces.Xml, StringComparison.Ordinal) ? "xml" : "a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!string.Equals(prefix, "xml", StringComparison.Ordinal)) member.Declaration = "xmlns:" + prefix;
                member.QualifiedAttribute = prefix + ":" + p.Name;
            }
            shape.Members[i] = member;
        }
        return field;
    }

    private static Type? ItemType(Type type)
    {
        if (type.IsSZArray) return type.GetElementType();
        if (!type.IsGenericType) return null;
        Type definition = type.GetGenericTypeDefinition();
        if (definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(IReadOnlyList<>)
            || definition == typeof(IEnumerable<>) || definition == typeof(ICollection<>) || definition == typeof(IReadOnlyCollection<>)
            || definition == typeof(HashSet<>)) return type.GetGenericArguments()[0];
        return null;
    }

    private static WireKind Classify(Type type)
    {
        if (type == typeof(string) || type == typeof(char) || type == typeof(DateTime) || type == typeof(DateTimeOffset)
            || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(TimeSpan) || type == typeof(Guid) || type.IsEnum)
            return WireKind.String;
        if (type == typeof(byte[])) return WireKind.Binary;
        if (type == typeof(bool)) return WireKind.Boolean;
        if (type == typeof(sbyte)) return WireKind.SByte;
        if (type == typeof(byte)) return WireKind.Byte;
        if (type == typeof(short)) return WireKind.Int16;
        if (type == typeof(ushort)) return WireKind.UInt16;
        if (type == typeof(int)) return WireKind.Int32;
        if (type == typeof(uint)) return WireKind.UInt32;
        if (type == typeof(long)) return WireKind.Int64;
        if (type == typeof(ulong)) return WireKind.UInt64;
        if (type == typeof(float)) return WireKind.Single;
        if (type == typeof(double)) return WireKind.Double;
        if (type == typeof(decimal)) return WireKind.Decimal;
        return WireKind.Object;
    }
}
