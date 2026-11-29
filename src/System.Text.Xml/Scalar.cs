using System.Globalization;
using System.Xml;

namespace System.Text.Xml;

internal static class Scalar
{
    internal static bool IsSupported(Type type)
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

    internal static bool IsDefault(object value, Type type)
    {
        if (!IsSupported(type)) throw new NotSupportedException($"Default comparison for '{type}' requires a supported XML scalar value type.");
        // ponytail: one boxed zero per comparison; use a declared typed plan if broader struct support is needed.
        return System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type).Equals(value);
    }

    internal static string FormatDeclared(object value, Type type)
    {
        var actualType = Nullable.GetUnderlyingType(type) ?? type;
        if (!actualType.IsInstanceOfType(value)) throw new ArgumentException($"Value is not assignable to '{type}'.");
        return Format(value, type);
    }

    internal static string Format(object value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Enum.Format(type, value, "G");
        string result = value switch
        {
            string v => v, char v => v.ToString(), bool v => v ? "true" : "false",
            byte v => v.ToString(CultureInfo.InvariantCulture), sbyte v => v.ToString(CultureInfo.InvariantCulture),
            short v => v.ToString(CultureInfo.InvariantCulture), ushort v => v.ToString(CultureInfo.InvariantCulture),
            int v => v.ToString(CultureInfo.InvariantCulture), uint v => v.ToString(CultureInfo.InvariantCulture),
            long v => v.ToString(CultureInfo.InvariantCulture), ulong v => v.ToString(CultureInfo.InvariantCulture),
            Int128 v => v.ToString(CultureInfo.InvariantCulture), UInt128 v => v.ToString(CultureInfo.InvariantCulture),
            float v => XmlConvert.ToString(v), double v => XmlConvert.ToString(v), decimal v => XmlConvert.ToString(v),
            Half v => XmlConvert.ToString((float)v),
            DateTime v => XmlConvert.ToString(v, XmlDateTimeSerializationMode.RoundtripKind),
            DateTimeOffset v => XmlConvert.ToString(v), TimeSpan v => XmlConvert.ToString(v),
            Guid v => XmlConvert.ToString(v), byte[] v => Convert.ToBase64String(v),
            Memory<byte> v => Convert.ToBase64String(v.Span), ReadOnlyMemory<byte> v => Convert.ToBase64String(v.Span),
            Uri v => v.OriginalString, DateOnly v => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly v => v.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), Version v => v.ToString(),
            _ => throw new NotSupportedException($"'{type}' is not a scalar XML value.")
        };
        // Retain a custom memory manager while its borrowed span is encoded.
        GC.KeepAlive(value);
        return result;
    }

    internal static bool ParseBoolean(string text) => text.AsSpan().Trim(" \t\r\n") switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => throw new FormatException($"The string '{text}' is not a valid Boolean value.")
    };

    internal static object Parse(string text, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return text;
        if (type == typeof(char)) return text.Length == 1 ? text[0] : throw new FormatException("A char requires one UTF-16 code unit.");
        if (type == typeof(bool)) return ParseBoolean(text);
        // Preserve the existing fixed-width unsigned lexical contract (no leading sign).
        const NumberStyles unsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        if (type == typeof(byte)) return byte.Parse(text, unsignedStyle, NumberFormatInfo.InvariantInfo);
        if (type == typeof(sbyte)) return sbyte.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
        if (type == typeof(short)) return short.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
        if (type == typeof(ushort)) return ushort.Parse(text, unsignedStyle, NumberFormatInfo.InvariantInfo);
        if (type == typeof(int)) return int.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
        if (type == typeof(uint)) return uint.Parse(text, unsignedStyle, NumberFormatInfo.InvariantInfo);
        if (type == typeof(long)) return long.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
        if (type == typeof(ulong)) return ulong.Parse(text, unsignedStyle, NumberFormatInfo.InvariantInfo);
        if (type == typeof(Int128)) return Int128.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (type == typeof(UInt128)) return UInt128.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (type == typeof(Half))
        {
            float value = XmlConvert.ToSingle(text);
            // Parse the original decimal to avoid binary32-to-binary16 double rounding.
            return float.IsFinite(value) ? Half.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : (Half)value;
        }
        if (type == typeof(float)) return XmlConvert.ToSingle(text);
        if (type == typeof(double)) return XmlConvert.ToDouble(text);
        if (type == typeof(decimal)) return XmlConvert.ToDecimal(text);
        if (type == typeof(DateTime)) return XmlConvert.ToDateTime(text, XmlDateTimeSerializationMode.RoundtripKind);
        if (type == typeof(DateTimeOffset)) return XmlConvert.ToDateTimeOffset(text);
        if (type == typeof(TimeSpan)) return XmlConvert.ToTimeSpan(text);
        if (type == typeof(Guid)) return XmlConvert.ToGuid(text);
        if (type == typeof(byte[])) return Convert.FromBase64String(text);
        if (type == typeof(Memory<byte>)) return new Memory<byte>(Convert.FromBase64String(text));
        if (type == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
        if (type == typeof(Uri)) return new Uri(text, UriKind.RelativeOrAbsolute);
        if (type == typeof(Version)) return Version.Parse(text);
        if (type == typeof(DateOnly)) return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (type == typeof(TimeOnly)) return TimeOnly.ParseExact(text, ["HH:mm:ss", "HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture);
        if (type.IsEnum) return Enum.Parse(type, text, false);
        throw new NotSupportedException($"'{type}' is not a scalar XML value.");
    }
}
