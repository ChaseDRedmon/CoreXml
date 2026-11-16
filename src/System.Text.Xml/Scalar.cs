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
            || type == typeof(float) || type == typeof(double) || type == typeof(decimal)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
            || type == typeof(Guid) || type == typeof(byte[]) || type == typeof(Uri)
            || type == typeof(Memory<byte>) || type == typeof(ReadOnlyMemory<byte>)
            || type == typeof(DateOnly) || type == typeof(TimeOnly);
    }

    internal static string Format(object value, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Enum.Format(type, value, "G");
        string result = value switch
        {
            string v => v, char v => v.ToString(), bool v => XmlConvert.ToString(v),
            byte v => XmlConvert.ToString(v), sbyte v => XmlConvert.ToString(v),
            short v => XmlConvert.ToString(v), ushort v => XmlConvert.ToString(v),
            int v => XmlConvert.ToString(v), uint v => XmlConvert.ToString(v),
            long v => XmlConvert.ToString(v), ulong v => XmlConvert.ToString(v),
            float v => XmlConvert.ToString(v), double v => XmlConvert.ToString(v), decimal v => XmlConvert.ToString(v),
            DateTime v => XmlConvert.ToString(v, XmlDateTimeSerializationMode.RoundtripKind),
            DateTimeOffset v => XmlConvert.ToString(v), TimeSpan v => XmlConvert.ToString(v),
            Guid v => XmlConvert.ToString(v), byte[] v => Convert.ToBase64String(v),
            Memory<byte> v => Convert.ToBase64String(v.Span), ReadOnlyMemory<byte> v => Convert.ToBase64String(v.Span),
            Uri v => v.OriginalString, DateOnly v => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly v => v.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            _ => throw new NotSupportedException($"'{type}' is not a scalar XML value.")
        };
        // Retain a custom memory manager while its borrowed span is encoded.
        GC.KeepAlive(value);
        return result;
    }

    internal static object Parse(string text, Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return text;
        if (type == typeof(char)) return text.Length == 1 ? text[0] : throw new FormatException("A char requires one UTF-16 code unit.");
        if (type == typeof(bool)) return XmlConvert.ToBoolean(text);
        if (type == typeof(byte)) return XmlConvert.ToByte(text);
        if (type == typeof(sbyte)) return XmlConvert.ToSByte(text);
        if (type == typeof(short)) return XmlConvert.ToInt16(text);
        if (type == typeof(ushort)) return XmlConvert.ToUInt16(text);
        if (type == typeof(int)) return XmlConvert.ToInt32(text);
        if (type == typeof(uint)) return XmlConvert.ToUInt32(text);
        if (type == typeof(long)) return XmlConvert.ToInt64(text);
        if (type == typeof(ulong)) return XmlConvert.ToUInt64(text);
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
        if (type == typeof(DateOnly)) return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (type == typeof(TimeOnly)) return TimeOnly.ParseExact(text, ["HH:mm:ss", "HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture);
        if (type.IsEnum) return Enum.Parse(type, text, false);
        throw new NotSupportedException($"'{type}' is not a scalar XML value.");
    }
}
