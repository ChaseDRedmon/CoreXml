using System.ComponentModel;

namespace CoreXml.Internal;

/// <summary>
/// Owned XML scalar parsing helpers for source-generated one-pass deserializers and <see cref="FastXmlReader"/>.
/// Delegates to the exact <see cref="Scalar"/> lexical contracts without any <c>System.Xml.XmlConvert</c> dependency.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastScalar
{
    public static bool TryParseBoolean(string text, out bool value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return XmlScalar.TryParseBoolean(text.AsSpan().Trim(" \t\r\n"), out value);
    }

    public static bool ParseBoolean(string text) => Scalar.ParseBoolean(text);
    public static byte ParseByte(string text) => Scalar.ParseByte(text);
    public static sbyte ParseSByte(string text) => Scalar.ParseSByte(text);
    public static short ParseInt16(string text) => Scalar.ParseInt16(text);
    public static ushort ParseUInt16(string text) => Scalar.ParseUInt16(text);
    public static int ParseInt32(string text) => Scalar.ParseInt32(text);
    public static uint ParseUInt32(string text) => Scalar.ParseUInt32(text);
    public static long ParseInt64(string text) => Scalar.ParseInt64(text);
    public static ulong ParseUInt64(string text) => Scalar.ParseUInt64(text);
    public static float ParseSingle(string text) => Scalar.ParseSingle(text);
    public static double ParseDouble(string text) => Scalar.ParseDouble(text);
    public static decimal ParseDecimal(string text) => Scalar.ParseDecimal(text);
    public static DateTime ParseDateTime(string text) => ScalarCalendar.ParseDateTime(text);
    public static DateTimeOffset ParseDateTimeOffset(string text) => ScalarCalendar.ParseDateTimeOffset(text);
    public static TimeSpan ParseTimeSpan(string text) => ScalarDuration.Parse(text);
    public static Guid ParseGuid(string text) => Scalar.ParseGuid(text);
}
