using System.Diagnostics.CodeAnalysis;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal enum FastScalarKind : byte
{
    None = 0,
    String,
    Boolean,
    Byte,
    SByte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Single,
    Double,
    Decimal,
    Guid,
    DateTime,
    DateTimeOffset,
    TimeSpan,
    ByteArray
}

internal enum FastPropKind : byte
{
    ScalarElement,
    NestedElement,
    ScalarArray,
    ScalarList,
    NestedArray,
    NestedList
}

internal static class ReflectionFastCommon
{
    internal const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";
    internal const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    internal static XmlTypeInfo? TryResolveChildTypeInfoNoSideEffects(Type childType, XmlSerializerOptions options)
    {
        if (options.TryGetCachedTypeInfo(childType, out XmlTypeInfo? cached))
            return cached;
        if (options.TypeInfoResolver is XmlSerializerContext ctx)
        {
            try
            {
                var info = ctx.GetTypeInfo(childType);
                return info?.Type == childType ? info : null;
            }
            catch { return null; }
        }
        if (options.TypeInfoResolver is DataContractXmlTypeInfoResolver dc)
        {
            try { return dc.TryGetTypeInfoNoSideEffects(childType); }
            catch { return null; }
        }
        // An unconfigured cold reflection lookup cannot reproduce option-specific
        // contracts. Let normal resolution populate the cache without probing user policies.
        if (options.PropertyNamingPolicy is not null || options.InferClosedTypePolymorphism ||
            options.PreserveInitOnlyPropertyDefaults) return null;
        if (options.TypeInfoResolver is null)
        {
            if (!XmlSerializerOptions.IsReflectionContractDiscoveryEnabled) return null;
            try { return ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(childType); }
            catch { return null; }
        }
        if (options.TypeInfoResolver is ReflectionXmlTypeInfoResolver r)
        {
            try { return r.GetTypeInfo(childType); }
            catch { return null; }
        }
        return null;
    }

    internal static bool AreConvertersFastPathCompatible(XmlSerializerOptions options, out bool hasDataContractDateTimeOffsetConverter)
    {
        hasDataContractDateTimeOffsetConverter = false;
        IList<XmlConverter> converters = options.Converters;
        int count = converters.Count;
        if (count == 0)
            return true;
        for (int i = 0; i < count; i++)
        {
            XmlConverter c = converters[i];
            if (ReferenceEquals(c, DataContractDateTimeOffsetConverter.Instance) ||
                ReferenceEquals(c, DataContractNullableDateTimeOffsetConverter.Instance))
            {
                hasDataContractDateTimeOffsetConverter = true;
            }
            else if (!ReferenceEquals(c, DataContractEnumConverterFactory.Instance) &&
                     !ReferenceEquals(c, DataContractDictionaryConverterFactory.Instance))
            {
                return false;
            }
        }
        return true;
    }

    internal static FastScalarKind GetScalarKind(Type type)
    {
        if (type == typeof(string)) return FastScalarKind.String;
        if (type == typeof(bool)) return FastScalarKind.Boolean;
        if (type == typeof(byte)) return FastScalarKind.Byte;
        if (type == typeof(sbyte)) return FastScalarKind.SByte;
        if (type == typeof(short)) return FastScalarKind.Int16;
        if (type == typeof(ushort)) return FastScalarKind.UInt16;
        if (type == typeof(int)) return FastScalarKind.Int32;
        if (type == typeof(uint)) return FastScalarKind.UInt32;
        if (type == typeof(long)) return FastScalarKind.Int64;
        if (type == typeof(ulong)) return FastScalarKind.UInt64;
        if (type == typeof(float)) return FastScalarKind.Single;
        if (type == typeof(double)) return FastScalarKind.Double;
        if (type == typeof(decimal)) return FastScalarKind.Decimal;
        if (type == typeof(Guid)) return FastScalarKind.Guid;
        if (type == typeof(DateTime)) return FastScalarKind.DateTime;
        if (type == typeof(DateTimeOffset)) return FastScalarKind.DateTimeOffset;
        if (type == typeof(TimeSpan)) return FastScalarKind.TimeSpan;
        if (type == typeof(byte[])) return FastScalarKind.ByteArray;
        return FastScalarKind.None;
    }

    internal static bool IsSafeName(string name, out bool valid4e)
    {
        valid4e = false;
        if (string.IsNullOrEmpty(name) || !XmlNameCharacters.IsNCName(name.AsSpan())) return false;
        valid4e = XmlNameCharacters.IsFourthEditionNCName(name);
        return true;
    }

    internal static bool IsSafeNamespace(string ns)
    {
        if (ns.Length == 0) return true;
        if (string.Equals(ns, XmlnsNamespace, StringComparison.Ordinal) ||
            string.Equals(ns, XmlNamespace, StringComparison.Ordinal))
            return false;
        ReadOnlySpan<char> span = ns.AsSpan();
        if (!span.ContainsAnyExceptInRange('\x20', '\uD7FF'))
            return true;
        return !span.ContainsAnyInRange('\0', '\x1F') &&
               !span.ContainsAnyInRange('\uD800', '\uDFFF') &&
               !span.ContainsAny('\uFFFE', '\uFFFF');
    }
}
