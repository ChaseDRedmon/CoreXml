using System.ComponentModel;
using System.Globalization;

namespace System.Text.Xml.Internal;

/// <summary>
/// Owned XML scalar parsing helpers for source-generated one-pass deserializers and <see cref="FastXmlReader"/>.
/// Delegates to the exact <see cref="Scalar"/> lexical contracts without any <c>System.Xml.XmlConvert</c> dependency.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class FastScalar
{
    private const NumberStyles UnsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    public static bool TryParseBoolean(string text, out bool value)
    {
        ArgumentNullException.ThrowIfNull(text);
        switch (text.AsSpan().Trim(" \t\r\n"))
        {
            case "true" or "1":
                value = true;
                return true;
            case "false" or "0":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }

    public static bool ParseBoolean(string text) => Scalar.ParseBoolean(text);
    public static byte ParseByte(string text) => byte.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
    public static sbyte ParseSByte(string text) => sbyte.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
    public static short ParseInt16(string text) => short.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
    public static ushort ParseUInt16(string text) => ushort.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
    public static int ParseInt32(string text) => int.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
    public static uint ParseUInt32(string text) => uint.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
    public static long ParseInt64(string text) => long.Parse(text, NumberStyles.Integer, NumberFormatInfo.InvariantInfo);
    public static ulong ParseUInt64(string text) => ulong.Parse(text, UnsignedStyle, NumberFormatInfo.InvariantInfo);
    public static float ParseSingle(string text) => Scalar.ParseSingle(text);
    public static double ParseDouble(string text) => Scalar.ParseDouble(text);
    public static decimal ParseDecimal(string text) => decimal.Parse(text, DecimalStyle, NumberFormatInfo.InvariantInfo);
    public static DateTime ParseDateTime(string text) => ScalarCalendar.ParseDateTime(text);
    public static DateTimeOffset ParseDateTimeOffset(string text) => ScalarCalendar.ParseDateTimeOffset(text);
    public static TimeSpan ParseTimeSpan(string text) => ScalarDuration.Parse(text);
    public static Guid ParseGuid(string text) => new(text);
}
