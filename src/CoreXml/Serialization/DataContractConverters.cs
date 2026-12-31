using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;

namespace CoreXml.Serialization;

/// <summary>Internal marker for DataContract converters that participate in reference preservation.</summary>
internal interface IDataContractReferenceAwareConverter;

/// <summary>Shared DataContract naming and namespace helpers matching <see cref="DataContractSerializer"/> wire conventions.</summary>
internal static class DataContractNaming
{
    internal const string SerializationNamespace = "http://schemas.microsoft.com/2003/10/Serialization/";
    internal const string ArraysNamespace = "http://schemas.microsoft.com/2003/10/Serialization/Arrays";
    internal const string SystemDataContractNamespace = "http://schemas.datacontract.org/2004/07/System";
    internal const string DefaultNamespacePrefix = "http://schemas.datacontract.org/2004/07/";

    private static readonly ConcurrentDictionary<Assembly, Dictionary<string, string>> s_contractNamespaces = new();

    internal static bool TryGetPrimitiveWireName(Type type, out string wireName, out string wireNamespace)
    {
        if (type == typeof(string)) { wireName = "string"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(int)) { wireName = "int"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(long)) { wireName = "long"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(bool)) { wireName = "boolean"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(double)) { wireName = "double"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(float)) { wireName = "float"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(decimal)) { wireName = "decimal"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(DateTime)) { wireName = "dateTime"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(byte[])) { wireName = "base64Binary"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(short)) { wireName = "short"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(ushort)) { wireName = "unsignedShort"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(uint)) { wireName = "unsignedInt"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(ulong)) { wireName = "unsignedLong"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(sbyte)) { wireName = "byte"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(byte)) { wireName = "unsignedByte"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(Guid)) { wireName = "guid"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(TimeSpan)) { wireName = "duration"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(char)) { wireName = "char"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(Uri)) { wireName = "anyURI"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(XmlQualifiedName)) { wireName = "QName"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(object)) { wireName = "anyType"; wireNamespace = SerializationNamespace; return true; }
        if (type == typeof(DateTimeOffset)) { wireName = "DateTimeOffset"; wireNamespace = SystemDataContractNamespace; return true; }
        wireName = string.Empty;
        wireNamespace = string.Empty;
        return false;
    }

    internal static string GetDefaultClrNamespace(Type type)
    {
        string clrNs = type.Namespace ?? string.Empty;
        Dictionary<string, string> map = s_contractNamespaces.GetOrAdd(type.Assembly, static asm =>
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ContractNamespaceAttribute attr in asm.GetCustomAttributes<ContractNamespaceAttribute>())
            {
                if (attr.ClrNamespace is not null && attr.ContractNamespace is not null)
                    dict[attr.ClrNamespace] = attr.ContractNamespace;
            }
            return dict;
        });

        if (map.TryGetValue(clrNs, out string? mapped))
            return mapped;

        return string.Concat(DefaultNamespacePrefix, clrNs);
    }

    [RequiresUnreferencedCode("DataContract namespace resolution inspects implemented interfaces and custom attributes.")]
    internal static string GetNamespace(Type type)
    {
        Type actual = Nullable.GetUnderlyingType(type) ?? type;
        if (TryGetPrimitiveWireName(actual, out _, out string primNs))
            return primNs;

        if (actual.GetCustomAttribute<CollectionDataContractAttribute>(inherit: false) is { } cdc)
        {
            if (cdc.IsNamespaceSetExplicitly)
                return cdc.Namespace ?? string.Empty;
            return GetDefaultClrNamespace(actual);
        }

        if (actual.GetCustomAttribute<DataContractAttribute>(inherit: false) is { } dc)
        {
            if (dc.IsNamespaceSetExplicitly)
                return dc.Namespace ?? string.Empty;
            return GetDefaultClrNamespace(actual);
        }

        if (IsDictionaryType(actual, out Type? _, out Type? _))
        {
            return ArraysNamespace;
        }

        if (IsCollectionType(actual, out Type? itemType))
        {
            if (Nullable.GetUnderlyingType(itemType) is not null)
                return SystemDataContractNamespace;
            if (TryGetPrimitiveWireName(itemType, out _, out _))
                return ArraysNamespace;
            return GetNamespace(itemType);
        }

        return GetDefaultClrNamespace(actual);
    }

    [RequiresUnreferencedCode("DataContract wire name resolution inspects implemented interfaces and custom attributes.")]
    internal static string GetWireName(Type type)
    {
        Type actual = Nullable.GetUnderlyingType(type) ?? type;
        if (TryGetPrimitiveWireName(actual, out string primName, out _))
            return primName;

        if (actual.GetCustomAttribute<CollectionDataContractAttribute>(inherit: false) is { } cdc &&
            cdc.IsNameSetExplicitly && !string.IsNullOrEmpty(cdc.Name))
        {
            return ExpandGenericNameTemplate(cdc.Name, actual);
        }

        if (actual.GetCustomAttribute<DataContractAttribute>(inherit: false) is { } dc &&
            dc.IsNameSetExplicitly && !string.IsNullOrEmpty(dc.Name))
        {
            return ExpandGenericNameTemplate(dc.Name, actual);
        }

        if (IsDictionaryType(actual, out Type? keyType, out Type? valueType))
        {
            return string.Concat("ArrayOfKeyValueOf", GetGenericArgToken(keyType), GetGenericArgToken(valueType));
        }

        if (IsCollectionType(actual, out Type? itemType))
        {
            return string.Concat("ArrayOf", GetGenericArgToken(itemType));
        }

        return GetDefaultTypeName(actual);
    }

    [RequiresUnreferencedCode("DataContract generic type naming inspects generic argument types.")]
    internal static string GetDefaultTypeName(Type type)
    {
        string rawName = type.Name;
        int tick = rawName.AsSpan().IndexOf('`');
        string baseName = tick >= 0 ? rawName[..tick] : rawName;

        if (type.IsNested && type.DeclaringType is { } declaring)
        {
            string parentName = GetDefaultTypeName(declaring);
            baseName = string.Concat(parentName, ".", baseName);
        }

        if (!type.IsGenericType)
            return Internal.XmlNameCharacters.EncodeLocalName(baseName);

        Type[] args = type.GetGenericArguments();
        var sb = new StringBuilder(baseName.Length + args.Length * 12);
        sb.Append(baseName).Append("Of");
        for (int i = 0; i < args.Length; i++)
            sb.Append(GetGenericArgToken(args[i]));
        return Internal.XmlNameCharacters.EncodeLocalName(sb.ToString());
    }

    [RequiresUnreferencedCode("DataContract generic argument naming inspects argument types.")]
    private static string GetGenericArgToken(Type arg)
    {
        if (Nullable.GetUnderlyingType(arg) is { } nullableUnderlying)
            return string.Concat("NullableOf", GetGenericArgToken(nullableUnderlying));
        if (TryGetPrimitiveWireName(arg, out string prim, out _))
            return prim;
        return GetWireName(arg);
    }

    [RequiresUnreferencedCode("DataContract generic template expansion inspects generic argument types.")]
    private static string ExpandGenericNameTemplate(string template, Type type)
    {
        if (!type.IsGenericType || !template.Contains('{', StringComparison.Ordinal))
            return Internal.XmlNameCharacters.EncodeLocalName(template);

        Type[] args = type.GetGenericArguments();
        string result = template;
        for (int i = 0; i < args.Length; i++)
        {
            string placeholder = string.Create(CultureInfo.InvariantCulture, $"{{{i}}}");
            result = result.Replace(placeholder, GetGenericArgToken(args[i]), StringComparison.Ordinal);
        }
        return Internal.XmlNameCharacters.EncodeLocalName(result);
    }

    [RequiresUnreferencedCode("Inspecting dictionary interfaces requires unreferenced interface metadata.")]
    internal static bool IsDictionaryType(Type type, [NotNullWhen(true)] out Type? keyType, [NotNullWhen(true)] out Type? valueType)
    {
        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            if (def == typeof(Dictionary<,>) ||
                def == typeof(IDictionary<,>) ||
                def == typeof(IReadOnlyDictionary<,>) ||
                def == typeof(FrozenDictionary<,>))
            {
                Type[] args = type.GetGenericArguments();
                keyType = args[0];
                valueType = args[1];
                return true;
            }
        }

        foreach (Type iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IDictionary<,>))
            {
                Type[] args = iface.GetGenericArguments();
                keyType = args[0];
                valueType = args[1];
                return true;
            }
        }

        keyType = null;
        valueType = null;
        return false;
    }

    [RequiresUnreferencedCode("Inspecting collection interfaces requires unreferenced interface metadata.")]
    internal static bool IsCollectionType(Type type, [NotNullWhen(true)] out Type? itemType)
    {
        if (type == typeof(string) || type == typeof(byte[]))
        {
            itemType = null;
            return false;
        }

        if (Nullable.GetUnderlyingType(type) is { IsGenericType: true } underlying &&
            underlying.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
        {
            type = underlying;
        }

        if (IsDictionaryType(type, out _, out _))
        {
            itemType = null;
            return false;
        }

        if (type.IsArray && type.GetArrayRank() == 1)
        {
            itemType = type.GetElementType()!;
            return true;
        }

        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) ||
                def == typeof(IEnumerable<>) || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>) ||
                def == typeof(HashSet<>) || def == typeof(ISet<>) || def == typeof(IReadOnlySet<>) ||
                def == typeof(Queue<>) || def == typeof(Stack<>) ||
                def == typeof(Collection<>) || def == typeof(ReadOnlyCollection<>) ||
                def == typeof(ImmutableArray<>) || def == typeof(FrozenSet<>))
            {
                itemType = type.GetGenericArguments()[0];
                return true;
            }
        }

        if (type.Assembly == typeof(FrozenSet<>).Assembly)
        {
            for (Type? cur = type.BaseType; cur is not null && cur != typeof(object); cur = cur.BaseType)
            {
                if (cur.IsGenericType && cur.GetGenericTypeDefinition() == typeof(FrozenSet<>))
                {
                    itemType = cur.GetGenericArguments()[0];
                    return true;
                }
            }
        }

        if (type.IsDefined(typeof(CollectionDataContractAttribute), inherit: false))
        {
            foreach (Type iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    itemType = iface.GetGenericArguments()[0];
                    return true;
                }
            }
        }

        itemType = null;
        return false;
    }

    [RequiresUnreferencedCode("Inspecting collection item metadata requires unreferenced type metadata.")]
    internal static (string ItemName, string ItemNamespace) GetCollectionItemInfo(Type collectionType, Type itemType)
    {
        if (collectionType.GetCustomAttribute<CollectionDataContractAttribute>(inherit: false) is { } cdc)
        {
            string colNs = cdc.IsNamespaceSetExplicitly ? (cdc.Namespace ?? string.Empty) : GetDefaultClrNamespace(collectionType);
            string itemName = cdc.IsItemNameSetExplicitly && !string.IsNullOrEmpty(cdc.ItemName)
                ? Internal.XmlNameCharacters.EncodeLocalName(cdc.ItemName)
                : GetWireName(itemType);
            return (itemName, colNs);
        }

        if (Nullable.GetUnderlyingType(itemType) is { } nullableUnderlying)
        {
            string itemName = TryGetPrimitiveWireName(nullableUnderlying, out string primName, out _)
                ? primName
                : GetWireName(nullableUnderlying);
            return (itemName, SystemDataContractNamespace);
        }

        if (TryGetPrimitiveWireName(itemType, out string plainPrimName, out _))
            return (plainPrimName, ArraysNamespace);

        return (GetWireName(itemType), GetNamespace(itemType));
    }

    [RequiresUnreferencedCode("Inspecting dictionary wire metadata requires unreferenced type metadata.")]
    internal static (string EntryName, string KeyName, string ValueName, string Namespace) GetDictionaryWireInfo(Type dictType, Type keyType, Type valueType)
    {
        if (dictType.GetCustomAttribute<CollectionDataContractAttribute>(inherit: false) is { } cdc)
        {
            string colNs = cdc.IsNamespaceSetExplicitly ? (cdc.Namespace ?? string.Empty) : GetDefaultClrNamespace(dictType);
            string entry = cdc.IsItemNameSetExplicitly && !string.IsNullOrEmpty(cdc.ItemName)
                ? Internal.XmlNameCharacters.EncodeLocalName(cdc.ItemName)
                : string.Concat("KeyValueOf", GetGenericArgToken(keyType), GetGenericArgToken(valueType));
            string key = cdc.IsKeyNameSetExplicitly && !string.IsNullOrEmpty(cdc.KeyName)
                ? Internal.XmlNameCharacters.EncodeLocalName(cdc.KeyName)
                : "Key";
            string val = cdc.IsValueNameSetExplicitly && !string.IsNullOrEmpty(cdc.ValueName)
                ? Internal.XmlNameCharacters.EncodeLocalName(cdc.ValueName)
                : "Value";
            return (entry, key, val, colNs);
        }

        string defaultEntry = string.Concat("KeyValueOf", GetGenericArgToken(keyType), GetGenericArgToken(valueType));
        return (defaultEntry, "Key", "Value", ArraysNamespace);
    }
}

/// <summary>
/// AOT-safe converter that serializes and deserializes <see cref="DateTimeOffset"/> using the
/// WCF <see cref="DataContractSerializer"/> composite wire representation
/// (<c>&lt;DateTime&gt;</c> + <c>&lt;OffsetMinutes&gt;</c> in <c>http://schemas.datacontract.org/2004/07/System</c>).
/// </summary>
public sealed class DataContractDateTimeOffsetConverter : XmlConverter<DateTimeOffset>
{
    /// <summary>Gets the shared singleton instance.</summary>
    public static DataContractDateTimeOffsetConverter Instance { get; } = new();

    /// <inheritdoc />
    public override DateTimeOffset Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ReadCoreDateTimeOffset(reader, options);
    }

    /// <inheritdoc />
    public override void Write(CoreXmlWriter writer, DateTimeOffset value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteCoreDateTimeOffset(writer, value);
    }

    internal static DateTimeOffset ReadCoreDateTimeOffset(CoreXmlReader reader, XmlSerializerOptions? options = null)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            throw new XmlProcessingException("DataContract DateTimeOffset element is missing DateTime and OffsetMinutes.");
        }

        reader.ReadStartElement();
        DateTime? utcDateTime = null;
        int? offsetMinutes = null;

        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
            {
                reader.Read();
                continue;
            }
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                throw new XmlProcessingException("Unexpected end of XML while reading DataContract DateTimeOffset.");

            if (reader.NodeType == CoreXmlNodeType.Element)
            {
                if (string.Equals(reader.NamespaceURI, DataContractNaming.SystemDataContractNamespace, StringComparison.Ordinal))
                {
                    if (string.Equals(reader.LocalName, "DateTime", StringComparison.Ordinal))
                    {
                        if (utcDateTime.HasValue)
                            throw new XmlProcessingException("Duplicate 'DateTime' element in DataContract DateTimeOffset.");
                        string text = reader.ReadElementContentAsString();
                        utcDateTime = ScalarCalendar.ParseDataContractUtcDateTime(text);
                        continue;
                    }
                    if (string.Equals(reader.LocalName, "OffsetMinutes", StringComparison.Ordinal))
                    {
                        if (offsetMinutes.HasValue)
                            throw new XmlProcessingException("Duplicate 'OffsetMinutes' element in DataContract DateTimeOffset.");
                        string text = reader.ReadElementContentAsString();
                        offsetMinutes = Scalar.ParseInt32(text);
                        continue;
                    }
                }
                XmlSerializer.SkipConverterElementBounded(reader, options);
            }
            else
            {
                reader.Read();
            }
        }
        reader.ReadEndElement();

        if (!utcDateTime.HasValue || !offsetMinutes.HasValue)
            throw new XmlProcessingException("DataContract DateTimeOffset element requires both DateTime and OffsetMinutes.");

        return CreateDateTimeOffset(utcDateTime.Value, offsetMinutes.Value);
    }

    private static DateTimeOffset CreateDateTimeOffset(DateTime utcDateTime, int offsetMinutes)
    {
        if (offsetMinutes is < -840 or > 840)
            throw new XmlProcessingException("The DataContract DateTimeOffset OffsetMinutes value is out of range.", new ArgumentOutOfRangeException(nameof(offsetMinutes)));

        return ApplyOffset(utcDateTime, TimeSpan.FromMinutes(offsetMinutes));
    }

    private static DateTimeOffset ApplyOffset(DateTime utcDateTime, TimeSpan offset)
    {
        long localTicks = utcDateTime.Ticks + offset.Ticks;
        if (localTicks < DateTime.MinValue.Ticks || localTicks > DateTime.MaxValue.Ticks)
            throw new XmlProcessingException("The DataContract DateTimeOffset value is outside the representable range.", new ArgumentOutOfRangeException(nameof(offset)));

        return new DateTimeOffset(localTicks, offset);
    }

    internal static void WriteCoreDateTimeOffset(CoreXmlWriter writer, DateTimeOffset value)
    {
        const string ns = DataContractNaming.SystemDataContractNamespace;
        writer.WriteStartElement("DateTime", ns);
        writer.WriteString(ScalarCalendar.Format(value.UtcDateTime));
        writer.WriteEndElement();

        writer.WriteStartElement("OffsetMinutes", ns);
        int minutes = (int)value.Offset.TotalMinutes;
        writer.WriteString(minutes.ToString(CultureInfo.InvariantCulture));
        writer.WriteEndElement();
    }
}

/// <summary>AOT-safe nullable wrapper for <see cref="DataContractDateTimeOffsetConverter"/>.</summary>
public sealed class DataContractNullableDateTimeOffsetConverter : XmlConverter<DateTimeOffset?>
{
    /// <summary>Gets the shared singleton instance.</summary>
    public static DataContractNullableDateTimeOffsetConverter Instance { get; } = new();

    /// <inheritdoc />
    public override DateTimeOffset? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return DataContractDateTimeOffsetConverter.ReadCoreDateTimeOffset(reader, options);
    }

    /// <inheritdoc />
    public override void Write(CoreXmlWriter writer, DateTimeOffset? value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value.HasValue)
            DataContractDateTimeOffsetConverter.WriteCoreDateTimeOffset(writer, value.Value);
    }
}

/// <summary>
/// AOT-safe DataContract enum converter supporting <see cref="EnumMemberAttribute"/> wire names,
/// <see cref="DataContractAttribute"/> opt-in filtering, and space-separated <see cref="FlagsAttribute"/> values.
/// </summary>
public sealed class DataContractEnumConverter<TEnum> : XmlConverter<TEnum> where TEnum : struct, Enum
{
    private readonly (TEnum Value, string WireName, ulong RawBits)[] _members;
    private readonly Dictionary<string, ulong> _nameToBits;
    private readonly Dictionary<ulong, string> _bitsToName;
    private readonly bool _isFlags;

    /// <summary>Initializes an AOT-safe DataContract enum converter from explicit member mappings.</summary>
    public DataContractEnumConverter(IEnumerable<KeyValuePair<TEnum, string>> members, bool isFlags)
    {
        ArgumentNullException.ThrowIfNull(members);
        _isFlags = isFlags;
        var list = new List<(TEnum Value, string WireName, ulong RawBits)>();
        _nameToBits = [with(StringComparer.Ordinal)];
        _bitsToName = [];
        foreach (KeyValuePair<TEnum, string> entry in members)
        {
            ulong bits = ToUInt64(entry.Key);
            list.Add((entry.Key, entry.Value, bits));
            _nameToBits.TryAdd(entry.Value, bits);
            _bitsToName.TryAdd(bits, entry.Value);
        }
        _members = [.. list];
    }

    /// <inheritdoc />
    public override TEnum Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        string text = reader.ReadElementContentAsString();
        return ParseValue(text);
    }

    /// <inheritdoc />
    public override void Write(CoreXmlWriter writer, TEnum value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        string formatted = FormatValue(value);
        if (formatted.Length > 0)
            writer.WriteString(formatted);
    }

    internal string FormatValue(TEnum value)
    {
        ulong raw = ToUInt64(value);
        if (_bitsToName.TryGetValue(raw, out string? exact))
            return exact;

        if (!_isFlags)
            throw new XmlProcessingException($"Enum value is not a valid DataContract enum member of '{typeof(TEnum)}'.");

        if (raw == 0)
            return string.Empty;

        ulong remaining = raw;
        var sb = new StringBuilder();
        for (int i = _members.Length - 1; i >= 0; i--)
        {
            ulong bits = _members[i].RawBits;
            if (bits != 0 && (remaining & bits) == bits)
            {
                if (sb.Length > 0) sb.Insert(0, ' ');
                sb.Insert(0, _members[i].WireName);
                remaining &= ~bits;
                if (remaining == 0) break;
            }
        }

        if (remaining != 0)
            throw new XmlProcessingException($"Flags enum value cannot be represented using DataContract enum members of '{typeof(TEnum)}'.");

        return sb.ToString();
    }

    internal TEnum ParseValue(string text)
    {
        ReadOnlySpan<char> trimmed = text.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            if (_isFlags)
                return FromUInt64(0);
            throw new XmlProcessingException($"Empty string is not a valid value for enum '{typeof(TEnum)}'.");
        }

        if (!_isFlags)
        {
            string key = trimmed.Length == text.Length ? text : trimmed.ToString();
            if (_nameToBits.TryGetValue(key, out ulong exact))
                return FromUInt64(exact);
            throw new XmlProcessingException($"Invalid enum value for '{typeof(TEnum)}'.");
        }

        ulong combined = 0;
        int pos = 0;
        while (pos < trimmed.Length)
        {
            while (pos < trimmed.Length && char.IsWhiteSpace(trimmed[pos])) pos++;
            if (pos >= trimmed.Length) break;
            int start = pos;
            while (pos < trimmed.Length && !char.IsWhiteSpace(trimmed[pos])) pos++;
            string token = trimmed[start..pos].ToString();
            if (!_nameToBits.TryGetValue(token, out ulong bits))
                throw new XmlProcessingException($"Invalid flags enum token for '{typeof(TEnum)}'.");
            combined |= bits;
        }
        return FromUInt64(combined);
    }

    private static ulong ToUInt64(TEnum value)
    {
        return Type.GetTypeCode(typeof(TEnum)) switch
        {
            TypeCode.SByte => unchecked((ulong)(long)(sbyte)(object)value),
            TypeCode.Int16 => unchecked((ulong)(long)(short)(object)value),
            TypeCode.Int32 => unchecked((ulong)(long)(int)(object)value),
            TypeCode.Int64 => unchecked((ulong)(long)(object)value),
            TypeCode.Byte => (byte)(object)value,
            TypeCode.UInt16 => (ushort)(object)value,
            TypeCode.UInt32 => (uint)(object)value,
            TypeCode.UInt64 => (ulong)(object)value,
            _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture)
        };
    }

    private static TEnum FromUInt64(ulong bits)
    {
        return Type.GetTypeCode(typeof(TEnum)) switch
        {
            TypeCode.SByte => (TEnum)(object)unchecked((sbyte)(long)bits),
            TypeCode.Int16 => (TEnum)(object)unchecked((short)(long)bits),
            TypeCode.Int32 => (TEnum)(object)unchecked((int)(long)bits),
            TypeCode.Int64 => (TEnum)(object)unchecked((long)bits),
            TypeCode.Byte => (TEnum)(object)(byte)bits,
            TypeCode.UInt16 => (TEnum)(object)(ushort)bits,
            TypeCode.UInt32 => (TEnum)(object)(uint)bits,
            TypeCode.UInt64 => (TEnum)(object)bits,
            _ => (TEnum)Enum.ToObject(typeof(TEnum), bits)
        };
    }
}

/// <summary>AOT-safe nullable wrapper for <see cref="DataContractEnumConverter{TEnum}"/>.</summary>
public sealed class DataContractNullableEnumConverter<TEnum> : XmlConverter<TEnum?> where TEnum : struct, Enum
{
    private readonly DataContractEnumConverter<TEnum> _inner;

    /// <summary>Initializes a nullable wrapper around <paramref name="inner"/>.</summary>
    public DataContractNullableEnumConverter(DataContractEnumConverter<TEnum> inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    /// <inheritdoc />
    public override TEnum? Read(CoreXmlReader reader, XmlSerializerOptions options) => _inner.Read(reader, options);

    /// <inheritdoc />
    public override void Write(CoreXmlWriter writer, TEnum? value, XmlSerializerOptions options)
    {
        if (value.HasValue)
            _inner.Write(writer, value.Value, options);
    }
}

/// <summary>
/// AOT-safe converter for DataContract dictionary wire format
/// (<c>&lt;KeyValueOf...&gt;&lt;Key&gt;...&lt;/Key&gt;&lt;Value&gt;...&lt;/Value&gt;&lt;/KeyValueOf...&gt;</c>
/// or custom <see cref="CollectionDataContractAttribute"/> item/key/value names).
/// </summary>
public sealed class DataContractDictionaryConverter<TDict, TKey, TValue> : XmlConverter<TDict>, IDataContractReferenceAwareConverter
    where TDict : class, IEnumerable<KeyValuePair<TKey, TValue>>
    where TKey : notnull
{
    private readonly string _entryName;
    private readonly string _keyName;
    private readonly string _valueName;
    private readonly string _namespaceUri;
    private readonly Func<TDict> _factory;
    private readonly Action<TDict, TKey, TValue> _add;

    /// <summary>Initializes a DataContract dictionary converter with explicit wire element names and delegates.</summary>
    public DataContractDictionaryConverter(
        string entryName,
        string keyName,
        string valueName,
        string namespaceUri,
        Func<TDict> factory,
        Action<TDict, TKey, TValue> add)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        ArgumentNullException.ThrowIfNull(keyName);
        ArgumentNullException.ThrowIfNull(valueName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(add);
        _entryName = entryName;
        _keyName = keyName;
        _valueName = valueName;
        _namespaceUri = namespaceUri;
        _factory = factory;
        _add = add;
    }

    /// <inheritdoc />
    public override TDict Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        TDict dict = _factory();
        bool trackedRef = XmlSerializer.TryRegisterConverterInstance(reader, dict);
        try
        {
            if (reader.IsEmptyElement)
            {
                reader.Read();
                return dict;
            }

            bool requiresComparison = XmlSerializer.IsOrderedDictionaryType(dict.GetType());
            ReadEntries(reader, options, dict, _entryName, _keyName, _valueName, _namespaceUri, requiresComparison, _add);
            return dict;
        }
        finally
        {
            if (trackedRef)
                XmlSerializer.EndConverterInstanceConstruction(dict);
        }
    }

    internal static void ReadEntries(
        CoreXmlReader reader,
        XmlSerializerOptions options,
        TDict dict,
        string entryName,
        string keyName,
        string valueName,
        string namespaceUri,
        bool requiresComparison,
        Action<TDict, TKey, TValue> add)
    {
        HashSet<TKey>? fallbackSeenKeys = null;
        reader.ReadStartElement();
        while (reader.NodeType != CoreXmlNodeType.EndElement)
        {
            if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
            {
                reader.Read();
                continue;
            }
            if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                throw new XmlProcessingException("Unexpected end of XML while reading DataContract dictionary.");

            if (reader.NodeType == CoreXmlNodeType.Element &&
                string.Equals(reader.LocalName, entryName, StringComparison.Ordinal) &&
                string.Equals(reader.NamespaceURI, namespaceUri, StringComparison.Ordinal))
            {
                if (reader.IsEmptyElement)
                {
                    reader.Read();
                    throw new XmlProcessingException($"Dictionary entry '{entryName}' is missing '{keyName}' and '{valueName}'.");
                }
                reader.ReadStartElement();
                bool hasKey = false;
                bool hasValue = false;
                TKey? key = default;
                TValue? value = default;
                while (reader.NodeType != CoreXmlNodeType.EndElement)
                {
                    if (reader.NodeType is CoreXmlNodeType.Whitespace or CoreXmlNodeType.SignificantWhitespace or CoreXmlNodeType.Comment or CoreXmlNodeType.ProcessingInstruction)
                    {
                        reader.Read();
                        continue;
                    }
                    if (reader.EOF || reader.NodeType == CoreXmlNodeType.None)
                        throw new XmlProcessingException("Unexpected end of XML while reading DataContract dictionary entry.");

                    if (reader.NodeType == CoreXmlNodeType.Element &&
                        string.Equals(reader.NamespaceURI, namespaceUri, StringComparison.Ordinal))
                    {
                        if (string.Equals(reader.LocalName, keyName, StringComparison.Ordinal))
                        {
                            if (hasKey)
                                throw new XmlProcessingException($"Duplicate dictionary key element '{keyName}' in '{entryName}'.");
                            object? kObj = XmlSerializer.ReadNestedElement(reader, typeof(TKey), options) ?? throw new XmlProcessingException($"Dictionary key '{keyName}' cannot be null.");
                            key = (TKey)kObj;
                            hasKey = true;
                            continue;
                        }
                        if (string.Equals(reader.LocalName, valueName, StringComparison.Ordinal))
                        {
                            if (hasValue)
                                throw new XmlProcessingException($"Duplicate dictionary value element '{valueName}' in '{entryName}'.");
                            object? vObj = XmlSerializer.ReadNestedElement(reader, typeof(TValue), options);
                            value = vObj is null ? default : (TValue)vObj;
                            hasValue = true;
                            continue;
                        }
                    }
                    XmlSerializer.SkipConverterElementBounded(reader, options);
                }
                reader.ReadEndElement();
                if (!hasKey || !hasValue)
                    throw new XmlProcessingException($"Dictionary entry '{entryName}' requires both '{keyName}' and '{valueName}'.");
                XmlSerializer.ValidateConverterHashedOrOrderedKey(reader, key!, requiresComparison, options);
                bool duplicateKey;
                if (dict is IDictionary<TKey, TValue> genericDict)
                    duplicateKey = genericDict.ContainsKey(key!);
                else if (dict is IReadOnlyDictionary<TKey, TValue> readOnlyDict)
                    duplicateKey = readOnlyDict.ContainsKey(key!);
                else if (dict is System.Collections.IDictionary nonGenericDict)
                    duplicateKey = nonGenericDict.Contains(key!);
                else
                {
                    fallbackSeenKeys ??= [];
                    duplicateKey = !fallbackSeenKeys.Add(key!);
                }
                if (duplicateKey)
                    throw new XmlProcessingException("Duplicate dictionary key.");
                add(dict, key!, value!);
            }
            else if (reader.NodeType == CoreXmlNodeType.Element)
            {
                XmlSerializer.SkipConverterElementBounded(reader, options);
            }
            else
            {
                reader.Read();
            }
        }
        reader.ReadEndElement();
    }

    /// <inheritdoc />
    public override void Write(CoreXmlWriter writer, TDict value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        foreach (KeyValuePair<TKey, TValue> entry in value)
        {
            writer.WriteStartElement(_entryName, _namespaceUri);
            XmlSerializer.WriteNestedElement(writer, _keyName, _namespaceUri, entry.Key, typeof(TKey), options);
            XmlSerializer.WriteNestedElement(writer, _valueName, _namespaceUri, entry.Value, typeof(TValue), options);
            writer.WriteEndElement();
        }
    }
}

/// <summary>AOT-safe converter for DataContract <see cref="FrozenDictionary{TKey, TValue}"/> wire format.</summary>
internal sealed class DataContractFrozenDictionaryConverter<TDict, TKey, TValue> : XmlConverter<TDict>, IDataContractReferenceAwareConverter
    where TDict : FrozenDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly string _entryName;
    private readonly string _keyName;
    private readonly string _valueName;
    private readonly string _namespaceUri;

    internal DataContractFrozenDictionaryConverter(
        string entryName,
        string keyName,
        string valueName,
        string namespaceUri)
    {
        _entryName = entryName;
        _keyName = keyName;
        _valueName = valueName;
        _namespaceUri = namespaceUri;
    }

    public override TDict Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        if (typeof(TDict) != typeof(FrozenDictionary<TKey, TValue>))
            throw new NotSupportedException($"Cannot deserialize DataContract dictionary directly into concrete internal type '{typeof(TDict)}'; deserialize as '{typeof(FrozenDictionary<TKey, TValue>)}'.");
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return (TDict)FrozenDictionary<TKey, TValue>.Empty;
        }

        var builder = new Dictionary<TKey, TValue>();
        DataContractDictionaryConverter<Dictionary<TKey, TValue>, TKey, TValue>.ReadEntries(
            reader,
            options,
            builder,
            _entryName,
            _keyName,
            _valueName,
            _namespaceUri,
            requiresComparison: false,
            static (dict, key, val) => dict.Add(key, val));
        FrozenDictionary<TKey, TValue> result = builder.Count == 0
            ? FrozenDictionary<TKey, TValue>.Empty
            : FrozenDictionary.ToFrozenDictionary(builder);
        return (TDict)result;
    }

    public override void Write(CoreXmlWriter writer, TDict value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);
        foreach (KeyValuePair<TKey, TValue> entry in value)
        {
            writer.WriteStartElement(_entryName, _namespaceUri);
            XmlSerializer.WriteNestedElement(writer, _keyName, _namespaceUri, entry.Key, typeof(TKey), options);
            XmlSerializer.WriteNestedElement(writer, _valueName, _namespaceUri, entry.Value, typeof(TValue), options);
            writer.WriteEndElement();
        }
    }
}

/// <summary>Reflection-backed DataContract converter factory for enums (<see cref="EnumMemberAttribute"/> &amp; <see cref="FlagsAttribute"/>).</summary>
internal sealed class DataContractEnumConverterFactory : XmlConverterFactory
{
    public static DataContractEnumConverterFactory Instance { get; } = new();

    public override bool CanConvert(Type typeToConvert)
    {
        Type actual = Nullable.GetUnderlyingType(typeToConvert) ?? typeToConvert;
        return actual.IsEnum;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "DataContractXmlTypeInfoResolver entrypoints warn on reflection usage.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "DataContractXmlTypeInfoResolver entrypoints warn on dynamic code usage.")]
    public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options)
    {
        Type? nullableUnderlying = Nullable.GetUnderlyingType(typeToConvert);
        Type enumType = nullableUnderlying ?? typeToConvert;
        return CreateEnumConverter(enumType, nullableUnderlying is not null);
    }

    [RequiresUnreferencedCode("Reflection-based DataContract enum conversion inspects enum fields.")]
    [RequiresDynamicCode("Reflection-based DataContract enum conversion constructs generic converters at runtime.")]
    private static XmlConverter CreateEnumConverter(Type enumType, bool isNullable)
    {
        bool isDataContract = enumType.IsDefined(typeof(DataContractAttribute), inherit: false);
        bool isFlags = enumType.IsDefined(typeof(FlagsAttribute), inherit: false);
        Type kvpType = typeof(KeyValuePair<,>).MakeGenericType(enumType, typeof(string));
        Type listType = typeof(List<>).MakeGenericType(kvpType);
        var list = (IList)Activator.CreateInstance(listType)!;

        foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            EnumMemberAttribute? attr = field.GetCustomAttribute<EnumMemberAttribute>(inherit: false);
            if (isDataContract && attr is null)
                continue;
            string wireName = attr?.IsValueSetExplicitly == true && attr.Value is not null ? attr.Value : field.Name;
            object val = field.GetValue(null)!;
            list.Add(Activator.CreateInstance(kvpType, val, wireName)!);
        }

        Type converterType = typeof(DataContractEnumConverter<>).MakeGenericType(enumType);
        var inner = (XmlConverter)Activator.CreateInstance(converterType, list, isFlags)!;
        if (!isNullable)
            return inner;

        Type nullableConverterType = typeof(DataContractNullableEnumConverter<>).MakeGenericType(enumType);
        return (XmlConverter)Activator.CreateInstance(nullableConverterType, inner)!;
    }
}

/// <summary>Reflection-backed DataContract converter factory for dictionaries and <see cref="CollectionDataContractAttribute"/> dictionaries.</summary>
internal sealed class DataContractDictionaryConverterFactory : XmlConverterFactory
{
    public static DataContractDictionaryConverterFactory Instance { get; } = new();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "DataContractXmlTypeInfoResolver entrypoints warn on reflection usage.")]
    public override bool CanConvert(Type typeToConvert) =>
        DataContractNaming.IsDictionaryType(typeToConvert, out _, out _);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "DataContractXmlTypeInfoResolver entrypoints warn on reflection usage.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "DataContractXmlTypeInfoResolver entrypoints warn on dynamic code usage.")]
    public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options) =>
        CreateDictionaryConverter(typeToConvert);

    [RequiresUnreferencedCode("Reflection-based DataContract dictionary conversion inspects dictionary types.")]
    [RequiresDynamicCode("Reflection-based DataContract dictionary conversion constructs generic converters at runtime.")]
    private static XmlConverter CreateDictionaryConverter(Type dictType)
    {
        if (!DataContractNaming.IsDictionaryType(dictType, out Type? keyType, out Type? valueType))
            throw new NotSupportedException($"Type '{dictType}' is not a supported dictionary.");

        (string entryName, string keyName, string valueName, string ns) =
            DataContractNaming.GetDictionaryWireInfo(dictType, keyType, valueType);

        if (IsGenuineBclFrozenDictionary(dictType))
        {
            MethodInfo frozenHelper = typeof(DataContractDictionaryConverterFactory)
                .GetMethod(nameof(CreateFrozenConverter), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(dictType, keyType, valueType);
            return (XmlConverter)frozenHelper.Invoke(null, [entryName, keyName, valueName, ns])!;
        }

        Type concreteType = dictType.IsInterface || dictType.IsAbstract
            ? typeof(Dictionary<,>).MakeGenericType(keyType, valueType)
            : dictType;

        if (!dictType.IsAssignableFrom(concreteType) || concreteType.GetConstructor(Type.EmptyTypes) is null)
            throw new NotSupportedException($"Type '{dictType}' is not a supported DataContract dictionary.");

        MethodInfo helper = typeof(DataContractDictionaryConverterFactory)
            .GetMethod(nameof(CreateTypedConverter), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(dictType, concreteType, keyType, valueType);
        return (XmlConverter)helper.Invoke(null, [entryName, keyName, valueName, ns])!;
    }

    private static bool IsGenuineBclFrozenDictionary(Type type)
    {
        if (type.Assembly != typeof(FrozenDictionary<,>).Assembly)
            return false;
        for (Type? cur = type; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == typeof(FrozenDictionary<,>))
                return true;
        }
        return false;
    }

    private static DataContractFrozenDictionaryConverter<TDict, TKey, TValue> CreateFrozenConverter<TDict, TKey, TValue>(
        string entryName, string keyName, string valueName, string ns)
        where TDict : FrozenDictionary<TKey, TValue>
        where TKey : notnull =>
        new(entryName, keyName, valueName, ns);

    private static DataContractDictionaryConverter<TDict, TKey, TValue> CreateTypedConverter<TDict, TConcrete, TKey, TValue>(
        string entryName, string keyName, string valueName, string ns)
        where TDict : class, IEnumerable<KeyValuePair<TKey, TValue>>
        where TConcrete : class, TDict, new()
        where TKey : notnull
    {
        return new DataContractDictionaryConverter<TDict, TKey, TValue>(
            entryName,
            keyName,
            valueName,
            ns,
            static () => new TConcrete(),
            static (dict, key, val) =>
            {
                var map = (IDictionary<TKey, TValue>)dict;
                if (map.ContainsKey(key))
                    throw new XmlProcessingException("Duplicate dictionary key.");
                map.Add(key, val);
            });
    }
}
