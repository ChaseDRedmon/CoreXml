using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using CoreXml.Internal.Platform;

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

    public static char ParseChar(string text) => (char)Scalar.ParseUInt16(text);
    public static Half ParseHalf(string text) => Scalar.ParseHalf(text);
    public static Int128 ParseInt128(string text) => Scalar.ParseInt128(text);
    public static UInt128 ParseUInt128(string text) => Scalar.ParseUInt128(text);
    public static DateOnly ParseDateOnly(string text) => Scalar.ParseDateOnly(text);
    public static TimeOnly ParseTimeOnly(string text) => ScalarCalendar.ParseTimeOnly(text);
    public static Uri ParseUri(string text) => Scalar.ParseUri(text);

    public static bool TryParseUri(string text, [NotNullWhen(true)] out Uri? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Uri.TryCreate(text, UriKind.RelativeOrAbsolute, out value);
    }

    public static Version ParseVersion(string text) => Scalar.ParseVersion(text);

    public static bool TryParseVersion(string text, [NotNullWhen(true)] out Version? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Version.TryParse(text, out value);
    }

    public static XmlHexBinary ParseHexBinary(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new XmlHexBinary(Convert.FromHexString(text.AsSpan().Trim(" \t\r\n")));
    }

    public static Memory<byte> ParseMemoryByte(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new Memory<byte>(Convert.FromBase64String(text));
    }

    public static ReadOnlyMemory<byte> ParseReadOnlyMemoryByte(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
    }

    public static bool TryParseExtendedNumeric<T>(string text, out T value) where T : struct
    {
        ArgumentNullException.ThrowIfNull(text);
        return NumericCompat.TryParseValue(text, out value);
    }

    public static T ParseExtendedNumeric<T>(string text) where T : struct =>
        NumericCompat.ParseValue<T>(text);
}
