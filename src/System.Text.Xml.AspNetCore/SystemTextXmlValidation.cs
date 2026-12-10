using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.AspNetCore;

internal enum CollectionStatus : byte
{
    NotCollection = 0,
    Supported = 1,
    Unsupported = 2
}

internal static class SystemTextXmlValidation
{
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    internal static XmlSerializerContext? ResolveContext(SystemTextXmlOptions? options, XmlSerializerOptions serializerOptions)
    {
        if (options?.SerializerContext is { } explicitContext)
        {
            return explicitContext;
        }

        if (serializerOptions.TypeInfoResolver is XmlSerializerContext implicitContext
            && ReferenceEquals(serializerOptions, implicitContext.Options))
        {
            return implicitContext;
        }

        return null;
    }

    internal static bool IsValidRootType(Type type) =>
        type != typeof(void)
        && !type.IsByRef
        && !type.IsPointer
        && !type.IsByRefLike
        && !type.IsFunctionPointer
        && !type.ContainsGenericParameters;

    internal static bool IsSupportedScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || type == typeof(string) || type == typeof(char) || type == typeof(bool)
            || type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)
            || type == typeof(Int128) || type == typeof(UInt128)
            || type == typeof(float) || type == typeof(double) || type == typeof(decimal) || type == typeof(Half)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
            || type == typeof(Guid) || type == typeof(byte[]) || type == typeof(Uri)
            || type == typeof(Memory<byte>) || type == typeof(ReadOnlyMemory<byte>)
            || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(Version);
    }

    internal static CollectionStatus InspectCollection(Type type, out Type? itemType)
    {
        itemType = null;
        if (IsSupportedScalar(type))
        {
            return CollectionStatus.NotCollection;
        }

        if (Nullable.GetUnderlyingType(type) is { IsGenericType: true } underlying
            && underlying.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
        {
            type = underlying;
        }

        if (type.IsArray)
        {
            if (type.GetArrayRank() != 1 || !type.IsSZArray)
            {
                return CollectionStatus.Unsupported;
            }
            itemType = type.GetElementType();
            return CollectionStatus.Supported;
        }

        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            if (def == typeof(IImmutableList<>)
                || def == typeof(IImmutableQueue<>)
                || def == typeof(IImmutableStack<>)
                || def == typeof(IImmutableSet<>)
                || def == typeof(ImmutableList<>)
                || def == typeof(ImmutableHashSet<>)
                || def == typeof(ImmutableSortedSet<>)
                || def == typeof(ImmutableQueue<>)
                || def == typeof(ImmutableStack<>)
                || def == typeof(ImmutableArray<>)
                || def == typeof(LinkedList<>)
                || def == typeof(HashSet<>)
                || def == typeof(SortedSet<>)
                || def == typeof(ISet<>)
                || def == typeof(Queue<>)
                || def == typeof(Stack<>)
                || def == typeof(ConcurrentQueue<>)
                || def == typeof(ConcurrentStack<>))
            {
                itemType = type.GetGenericArguments()[0];
                return CollectionStatus.Supported;
            }

            if (def == typeof(IImmutableDictionary<,>)
                || def == typeof(ImmutableDictionary<,>)
                || def == typeof(ImmutableSortedDictionary<,>))
            {
                Type[] args = type.GetGenericArguments();
                if (args[0] != typeof(string))
                {
                    return CollectionStatus.Unsupported;
                }
                itemType = args[1];
                return CollectionStatus.Supported;
            }
        }

        Type? dictionary = FindGenericInterface(type, typeof(IDictionary<,>));
        if (dictionary is null && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
        {
            dictionary = type;
        }

        if (dictionary is not null)
        {
            Type[] args = dictionary.GetGenericArguments();
            if (args[0] != typeof(string))
            {
                return CollectionStatus.Unsupported;
            }

            if (type.IsInterface)
            {
                Type concrete = typeof(Dictionary<,>).MakeGenericType(args);
                if (!type.IsAssignableFrom(concrete))
                {
                    return CollectionStatus.Unsupported;
                }
            }
            else if (!typeof(IDictionary).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return CollectionStatus.Unsupported;
            }

            itemType = args[1];
            return CollectionStatus.Supported;
        }

        Type? enumerable = FindGenericInterface(type, typeof(IEnumerable<>));
        if (enumerable is not null)
        {
            Type elementType = enumerable.GetGenericArguments()[0];
            if (type.IsInterface)
            {
                Type concrete = typeof(List<>).MakeGenericType(elementType);
                if (!type.IsAssignableFrom(concrete))
                {
                    return CollectionStatus.Unsupported;
                }
            }
            else if (!typeof(IList).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null)
            {
                return CollectionStatus.Unsupported;
            }

            itemType = elementType;
            return CollectionStatus.Supported;
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            return CollectionStatus.Unsupported;
        }

        return CollectionStatus.NotCollection;
    }

    internal static bool IsConcurrentQueueOrStack(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        Type def = type.GetGenericTypeDefinition();
        return def == typeof(ConcurrentQueue<>) || def == typeof(ConcurrentStack<>);
    }

    internal static bool IsDefaultRootNameValidForEdition(Type type, XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fourth)
        {
            return true;
        }

        string name = (Nullable.GetUnderlyingType(type) ?? type).Name;
        if (type.IsArray)
        {
            name = "Array";
        }
        int tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
        {
            name = name[..tick];
        }

        return IsFourthEditionNCName(name);
    }

    internal static bool IsEditionValidTypeInfo(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (options.XmlEdition != Xml10Edition.Fourth)
        {
            return true;
        }

        if (!IsFourthEditionNCName(info.RootName.Name))
        {
            return false;
        }

        XmlTypeInfo memberHost = info.PolymorphicBase ?? info;
        foreach (XmlPropertyInfo property in memberHost.Properties)
        {
            if (property.Kind != XmlMemberKind.Text && !IsFourthEditionNCName(property.Name))
            {
                return false;
            }

            if (property.CollectionItemName is { } itemName && !IsFourthEditionNCName(itemName))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool HasUnconvertibleObjectMember(XmlTypeInfo info, XmlSerializerOptions options)
    {
        if (HasConverter(options, typeof(object)))
        {
            return false;
        }

        XmlTypeInfo memberHost = info.PolymorphicBase ?? info;
        foreach (XmlPropertyInfo property in memberHost.Properties)
        {
            if (property.IgnoreCondition is XmlIgnoreCondition.Always or XmlIgnoreCondition.WhenWriting)
            {
                continue;
            }

            if (HasConverter(options, property.PropertyType))
            {
                continue;
            }

            if (property.PropertyType == typeof(object))
            {
                return true;
            }

            if (InspectCollection(property.PropertyType, out Type? itemType) == CollectionStatus.Supported
                && itemType == typeof(object))
            {
                return true;
            }
        }

        return false;
    }

    private static Type? FindGenericInterface(Type type, Type genericDefinition)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == genericDefinition)
        {
            return type;
        }

        foreach (Type iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == genericDefinition)
            {
                return iface;
            }
        }

        return null;
    }

    internal static bool HasConverter(XmlSerializerOptions options, Type type)
    {
        var converters = options.Converters;
        for (int i = 0; i < converters.Count; i++)
        {
            var converter = converters[i];
            if (converter is XmlConverterFactory factory)
            {
                if (factory.CanConvert(type))
                {
                    return true;
                }
            }
            else if (converter.Type == type)
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsFourthEditionNCName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }
        for (int i = 0; i < name.Length; i++)
        {
            int c = name[i];
            if (c == ':' || !(i == 0 ? IsFourthEditionStart(c) : IsFourthEditionCharacter(c)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsFourthEditionStart(int scalar) => scalar is
        0x003A or >= 0x0041 and <= 0x005A or 0x005F or >= 0x0061 and <= 0x007A or >= 0x00C0 and <= 0x00D6
        or >= 0x00D8 and <= 0x00F6 or >= 0x00F8 and <= 0x0131 or >= 0x0134 and <= 0x013E
        or >= 0x0141 and <= 0x0148 or >= 0x014A and <= 0x017E or >= 0x0180 and <= 0x01C3
        or >= 0x01CD and <= 0x01F0 or >= 0x01F4 and <= 0x01F5 or >= 0x01FA and <= 0x0217
        or >= 0x0250 and <= 0x02A8 or >= 0x02BB and <= 0x02C1 or 0x0386 or >= 0x0388 and <= 0x038A or 0x038C
        or >= 0x038E and <= 0x03A1 or >= 0x03A3 and <= 0x03CE or >= 0x03D0 and <= 0x03D6 or 0x03DA or 0x03DC
        or 0x03DE or 0x03E0 or >= 0x03E2 and <= 0x03F3 or >= 0x0401 and <= 0x040C or >= 0x040E and <= 0x044F
        or >= 0x0451 and <= 0x045C or >= 0x045E and <= 0x0481 or >= 0x0490 and <= 0x04C4
        or >= 0x04C7 and <= 0x04C8 or >= 0x04CB and <= 0x04CC or >= 0x04D0 and <= 0x04EB
        or >= 0x04EE and <= 0x04F5 or >= 0x04F8 and <= 0x04F9 or >= 0x0531 and <= 0x0556 or 0x0559
        or >= 0x0561 and <= 0x0586 or >= 0x05D0 and <= 0x05EA or >= 0x05F0 and <= 0x05F2
        or >= 0x0621 and <= 0x063A or >= 0x0641 and <= 0x064A or >= 0x0671 and <= 0x06B7
        or >= 0x06BA and <= 0x06BE or >= 0x06C0 and <= 0x06CE or >= 0x06D0 and <= 0x06D3 or 0x06D5
        or >= 0x06E5 and <= 0x06E6 or >= 0x0905 and <= 0x0939 or 0x093D or >= 0x0958 and <= 0x0961
        or >= 0x0985 and <= 0x098C or >= 0x098F and <= 0x0990 or >= 0x0993 and <= 0x09A8
        or >= 0x09AA and <= 0x09B0 or 0x09B2 or >= 0x09B6 and <= 0x09B9 or >= 0x09DC and <= 0x09DD
        or >= 0x09DF and <= 0x09E1 or >= 0x09F0 and <= 0x09F1 or >= 0x0A05 and <= 0x0A0A
        or >= 0x0A0F and <= 0x0A10 or >= 0x0A13 and <= 0x0A28 or >= 0x0A2A and <= 0x0A30
        or >= 0x0A32 and <= 0x0A33 or >= 0x0A35 and <= 0x0A36 or >= 0x0A38 and <= 0x0A39
        or >= 0x0A59 and <= 0x0A5C or 0x0A5E or >= 0x0A72 and <= 0x0A74 or >= 0x0A85 and <= 0x0A8B or 0x0A8D
        or >= 0x0A8F and <= 0x0A91 or >= 0x0A93 and <= 0x0AA8 or >= 0x0AAA and <= 0x0AB0
        or >= 0x0AB2 and <= 0x0AB3 or >= 0x0AB5 and <= 0x0AB9 or 0x0ABD or 0x0AE0 or >= 0x0B05 and <= 0x0B0C
        or >= 0x0B0F and <= 0x0B10 or >= 0x0B13 and <= 0x0B28 or >= 0x0B2A and <= 0x0B30
        or >= 0x0B32 and <= 0x0B33 or >= 0x0B36 and <= 0x0B39 or 0x0B3D or >= 0x0B5C and <= 0x0B5D
        or >= 0x0B5F and <= 0x0B61 or >= 0x0B85 and <= 0x0B8A or >= 0x0B8E and <= 0x0B90
        or >= 0x0B92 and <= 0x0B95 or >= 0x0B99 and <= 0x0B9A or 0x0B9C or >= 0x0B9E and <= 0x0B9F
        or >= 0x0BA3 and <= 0x0BA4 or >= 0x0BA8 and <= 0x0BAA or >= 0x0BAE and <= 0x0BB5
        or >= 0x0BB7 and <= 0x0BB9 or >= 0x0C05 and <= 0x0C0C or >= 0x0C0E and <= 0x0C10
        or >= 0x0C12 and <= 0x0C28 or >= 0x0C2A and <= 0x0C33 or >= 0x0C35 and <= 0x0C39
        or >= 0x0C60 and <= 0x0C61 or >= 0x0C85 and <= 0x0C8C or >= 0x0C8E and <= 0x0C90
        or >= 0x0C92 and <= 0x0CA8 or >= 0x0CAA and <= 0x0CB3 or >= 0x0CB5 and <= 0x0CB9 or 0x0CDE
        or >= 0x0CE0 and <= 0x0CE1 or >= 0x0D05 and <= 0x0D0C or >= 0x0D0E and <= 0x0D10
        or >= 0x0D12 and <= 0x0D28 or >= 0x0D2A and <= 0x0D39 or >= 0x0D60 and <= 0x0D61
        or >= 0x0E01 and <= 0x0E2E or 0x0E30 or >= 0x0E32 and <= 0x0E33 or >= 0x0E40 and <= 0x0E45
        or >= 0x0E81 and <= 0x0E82 or 0x0E84 or >= 0x0E87 and <= 0x0E88 or 0x0E8A or 0x0E8D
        or >= 0x0E94 and <= 0x0E97 or >= 0x0E99 and <= 0x0E9F or >= 0x0EA1 and <= 0x0EA3 or 0x0EA5 or 0x0EA7
        or >= 0x0EAA and <= 0x0EAB or >= 0x0EAD and <= 0x0EAE or 0x0EB0 or >= 0x0EB2 and <= 0x0EB3 or 0x0EBD
        or >= 0x0EC0 and <= 0x0EC4 or >= 0x0F40 and <= 0x0F47 or >= 0x0F49 and <= 0x0F69
        or >= 0x10A0 and <= 0x10C5 or >= 0x10D0 and <= 0x10F6 or 0x1100 or >= 0x1102 and <= 0x1103
        or >= 0x1105 and <= 0x1107 or 0x1109 or >= 0x110B and <= 0x110C or >= 0x110E and <= 0x1112 or 0x113C
        or 0x113E or 0x1140 or 0x114C or 0x114E or 0x1150 or >= 0x1154 and <= 0x1155 or 0x1159
        or >= 0x115F and <= 0x1161 or 0x1163 or 0x1165 or 0x1167 or 0x1169 or >= 0x116D and <= 0x116E
        or >= 0x1172 and <= 0x1173 or 0x1175 or 0x119E or 0x11A8 or 0x11AB or >= 0x11AE and <= 0x11AF
        or >= 0x11B7 and <= 0x11B8 or 0x11BA or >= 0x11BC and <= 0x11C2 or 0x11EB or 0x11F0 or 0x11F9
        or >= 0x1E00 and <= 0x1E9B or >= 0x1EA0 and <= 0x1EF9 or >= 0x1F00 and <= 0x1F15
        or >= 0x1F18 and <= 0x1F1D or >= 0x1F20 and <= 0x1F45 or >= 0x1F48 and <= 0x1F4D
        or >= 0x1F50 and <= 0x1F57 or 0x1F59 or 0x1F5B or 0x1F5D or >= 0x1F5F and <= 0x1F7D
        or >= 0x1F80 and <= 0x1FB4 or >= 0x1FB6 and <= 0x1FBC or 0x1FBE or >= 0x1FC2 and <= 0x1FC4
        or >= 0x1FC6 and <= 0x1FCC or >= 0x1FD0 and <= 0x1FD3 or >= 0x1FD6 and <= 0x1FDB
        or >= 0x1FE0 and <= 0x1FEC or >= 0x1FF2 and <= 0x1FF4 or >= 0x1FF6 and <= 0x1FFC or 0x2126
        or >= 0x212A and <= 0x212B or 0x212E or >= 0x2180 and <= 0x2182 or 0x3007 or >= 0x3021 and <= 0x3029
        or >= 0x3041 and <= 0x3094 or >= 0x30A1 and <= 0x30FA or >= 0x3105 and <= 0x312C
        or >= 0x4E00 and <= 0x9FA5 or >= 0xAC00 and <= 0xD7A3;

    private static bool IsFourthEditionCharacter(int scalar) => IsFourthEditionStart(scalar) || scalar is
        >= 0x002D and <= 0x002E or >= 0x0030 and <= 0x0039 or 0x00B7 or >= 0x02D0 and <= 0x02D1
        or >= 0x0300 and <= 0x0345 or >= 0x0360 and <= 0x0361 or 0x0387 or >= 0x0483 and <= 0x0486
        or >= 0x0591 and <= 0x05A1 or >= 0x05A3 and <= 0x05B9 or >= 0x05BB and <= 0x05BD or 0x05BF
        or >= 0x05C1 and <= 0x05C2 or 0x05C4 or 0x0640 or >= 0x064B and <= 0x0652 or >= 0x0660 and <= 0x0669
        or 0x0670 or >= 0x06D6 and <= 0x06E4 or >= 0x06E7 and <= 0x06E8 or >= 0x06EA and <= 0x06ED
        or >= 0x06F0 and <= 0x06F9 or >= 0x0901 and <= 0x0903 or 0x093C or >= 0x093E and <= 0x094D
        or >= 0x0951 and <= 0x0954 or >= 0x0962 and <= 0x0963 or >= 0x0966 and <= 0x096F
        or >= 0x0981 and <= 0x0983 or 0x09BC or >= 0x09BE and <= 0x09C4 or >= 0x09C7 and <= 0x09C8
        or >= 0x09CB and <= 0x09CD or 0x09D7 or >= 0x09E2 and <= 0x09E3 or >= 0x09E6 and <= 0x09EF or 0x0A02
        or 0x0A3C or >= 0x0A3E and <= 0x0A42 or >= 0x0A47 and <= 0x0A48 or >= 0x0A4B and <= 0x0A4D
        or >= 0x0A66 and <= 0x0A71 or >= 0x0A81 and <= 0x0A83 or 0x0ABC or >= 0x0ABE and <= 0x0AC5
        or >= 0x0AC7 and <= 0x0AC9 or >= 0x0ACB and <= 0x0ACD or >= 0x0AE6 and <= 0x0AEF
        or >= 0x0B01 and <= 0x0B03 or 0x0B3C or >= 0x0B3E and <= 0x0B43 or >= 0x0B47 and <= 0x0B48
        or >= 0x0B4B and <= 0x0B4D or >= 0x0B56 and <= 0x0B57 or >= 0x0B66 and <= 0x0B6F
        or >= 0x0B82 and <= 0x0B83 or >= 0x0BBE and <= 0x0BC2 or >= 0x0BC6 and <= 0x0BC8
        or >= 0x0BCA and <= 0x0BCD or 0x0BD7 or >= 0x0BE7 and <= 0x0BEF or >= 0x0C01 and <= 0x0C03
        or >= 0x0C3E and <= 0x0C44 or >= 0x0C46 and <= 0x0C48 or >= 0x0C4A and <= 0x0C4D
        or >= 0x0C55 and <= 0x0C56 or >= 0x0C66 and <= 0x0C6F or >= 0x0C82 and <= 0x0C83
        or >= 0x0CBE and <= 0x0CC4 or >= 0x0CC6 and <= 0x0CC8 or >= 0x0CCA and <= 0x0CCD
        or >= 0x0CD5 and <= 0x0CD6 or >= 0x0CE6 and <= 0x0CEF or >= 0x0D02 and <= 0x0D03
        or >= 0x0D3E and <= 0x0D43 or >= 0x0D46 and <= 0x0D48 or >= 0x0D4A and <= 0x0D4D or 0x0D57
        or >= 0x0D66 and <= 0x0D6F or 0x0E31 or >= 0x0E34 and <= 0x0E3A or >= 0x0E46 and <= 0x0E4E
        or >= 0x0E50 and <= 0x0E59 or 0x0EB1 or >= 0x0EB4 and <= 0x0EB9 or >= 0x0EBB and <= 0x0EBC or 0x0EC6
        or >= 0x0EC8 and <= 0x0ECD or >= 0x0ED0 and <= 0x0ED9 or >= 0x0F18 and <= 0x0F19
        or >= 0x0F20 and <= 0x0F29 or 0x0F35 or 0x0F37 or 0x0F39 or >= 0x0F3E and <= 0x0F3F
        or >= 0x0F71 and <= 0x0F84 or >= 0x0F86 and <= 0x0F8B or >= 0x0F90 and <= 0x0F95 or 0x0F97
        or >= 0x0F99 and <= 0x0FAD or >= 0x0FB1 and <= 0x0FB7 or 0x0FB9 or >= 0x20D0 and <= 0x20DC or 0x20E1
        or 0x3005 or >= 0x302A and <= 0x302F or >= 0x3031 and <= 0x3035 or >= 0x3099 and <= 0x309A
        or >= 0x309D and <= 0x309E or >= 0x30FC and <= 0x30FE;
}
