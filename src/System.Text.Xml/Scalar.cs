using System.Globalization;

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
        if (type.IsEnum) return FormatEnum(type, value);
        string result = value switch
        {
            string v => v, char v => ((int)v).ToString(CultureInfo.InvariantCulture), bool v => v ? "true" : "false",
            byte v => v.ToString(CultureInfo.InvariantCulture), sbyte v => v.ToString(CultureInfo.InvariantCulture),
            short v => v.ToString(CultureInfo.InvariantCulture), ushort v => v.ToString(CultureInfo.InvariantCulture),
            int v => v.ToString(CultureInfo.InvariantCulture), uint v => v.ToString(CultureInfo.InvariantCulture),
            long v => v.ToString(CultureInfo.InvariantCulture), ulong v => v.ToString(CultureInfo.InvariantCulture),
            Int128 v => v.ToString(CultureInfo.InvariantCulture), UInt128 v => v.ToString(CultureInfo.InvariantCulture),
            float v => FormatSingle(v), double v => FormatDouble(v), decimal v => v.ToString(NumberFormatInfo.InvariantInfo),
            Half v => FormatSingle((float)v),
            DateTime v => ScalarCalendar.Format(v),
            DateTimeOffset v => ScalarCalendar.Format(v), TimeSpan v => ScalarDuration.Format(v),
            Guid v => v.ToString(), byte[] v => Convert.ToBase64String(v),
            Memory<byte> v => Convert.ToBase64String(v.Span), ReadOnlyMemory<byte> v => Convert.ToBase64String(v.Span),
            Uri v => v.OriginalString, DateOnly v => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly v => v.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture), Version v => v.ToString(),
            _ => throw new NotSupportedException($"'{type}' is not a scalar XML value.")
        };
        // Retain a custom memory manager while its borrowed span is encoded.
        GC.KeepAlive(value);
        return result;
    }

    // Stock-aligned enum wire contract (#365). Reads accept exact member names only for ordinary
    // enums and whitespace-separated exact member names (OR-combined, duplicates allowed) for
    // [Flags]; numbers, commas, case variants and empty text reject. Writes validate against the
    // defined set; undefined values throw in the stock message shape, and flag combinations emit
    // space-separated ascending names like the BCL (Enum.Format "G" uses commas instead).
    internal static string FormatEnum(Type enumType, object value)
    {
        long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        if (!IsDefinedValue(enumType, bits))
            throw new InvalidOperationException($"Instance validation error: '{value}' is not a valid value for {enumType.Name}.");
        if (!HasFlagsAttribute(enumType)) return NameOfValue(enumType, bits);
        var parts = new List<string>();
        foreach (string name in GetNamesSortedByValue(enumType))
        {
            long bit = Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: false), CultureInfo.InvariantCulture);
            if (bit != 0 && (bits & bit) == bit) parts.Add(name);
        }
        // Stock writes zero as the member named None when one exists (observed); otherwise empty.
        return parts.Count > 0 ? string.Join(" ", parts) : NameOfValue(enumType, 0);
    }

    private static bool HasFlagsAttribute(Type enumType) =>
        enumType.GetCustomAttributes(typeof(FlagsAttribute), inherit: false).Length > 0;

    private static bool IsDefinedValue(Type enumType, long bits)
    {
        if (HasFlagsAttribute(enumType))
        {
            // A combination is defined iff every set bit belongs to some defined member; zero is
            // defined (None). ponytail: re-parses names per call; cache a value/bit map if enum
            // writes become hot.
            long covered = 0;
            foreach (string name in GetNamesSortedByValue(enumType))
            {
                long bit = Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: false), CultureInfo.InvariantCulture);
                if (bit != 0) covered |= bit;
            }
            return (bits & ~covered) == 0;
        }
        foreach (string name in GetNamesSortedByValue(enumType))
            if (Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: false), CultureInfo.InvariantCulture) == bits) return true;
        return false;
    }

    private static string NameOfValue(Type enumType, long bits)
    {
        foreach (string name in GetNamesSortedByValue(enumType))
            if (Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: false), CultureInfo.InvariantCulture) == bits) return name;
        throw new InvalidOperationException($"Instance validation error: '{bits}' is not a valid value for {enumType.Name}.");
    }

    // Names sorted by underlying value ascending; the BCL writes flag combinations in this order.
    private static string[] GetNamesSortedByValue(Type enumType)
    {
        string[] names = Enum.GetNames(enumType);
        Array.Sort(names, (a, b) =>
        {
            long va = Convert.ToInt64(Enum.Parse(enumType, a, ignoreCase: false), CultureInfo.InvariantCulture);
            long vb = Convert.ToInt64(Enum.Parse(enumType, b, ignoreCase: false), CultureInfo.InvariantCulture);
            return va.CompareTo(vb);
        });
        return names;
    }

    internal static object ParseEnum(string text, Type enumType)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!HasFlagsAttribute(enumType))
        {
            // Exact member name only: no trimming, no numbers, no commas (stock-observed).
            foreach (string name in GetNamesSortedByValue(enumType))
                if (string.Equals(text, name, StringComparison.Ordinal)) return Enum.Parse(enumType, name, ignoreCase: false);
            throw new InvalidOperationException($"Instance validation error: '{text}' is not a valid value for {enumType.Name}.");
        }

        // [Flags]: whitespace-separated exact member names, OR-combined; duplicates and padding fine.
        long result = 0;
        foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            object? matched = null;
            foreach (string name in GetNamesSortedByValue(enumType))
                if (string.Equals(token, name, StringComparison.Ordinal)) { matched = Enum.Parse(enumType, name, ignoreCase: false); break; }
            if (matched is null)
                throw new InvalidOperationException($"Instance validation error: '{token}' is not a valid value for {enumType.Name}.");
            result |= Convert.ToInt64(matched, CultureInfo.InvariantCulture);
        }
        return Enum.ToObject(enumType, result);
    }

    private static string FormatSingle(float value) => float.IsNegativeInfinity(value) ? "-INF"
        : float.IsPositiveInfinity(value) ? "INF"
        : value == 0 && float.IsNegative(value) ? "-0"
        : value.ToString("R", NumberFormatInfo.InvariantInfo);

    private static string FormatDouble(double value) => double.IsNegativeInfinity(value) ? "-INF"
        : double.IsPositiveInfinity(value) ? "INF"
        : value == 0 && double.IsNegative(value) ? "-0"
        : value.ToString("R", NumberFormatInfo.InvariantInfo);

    private const NumberStyles FloatingStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    private static float ParseSingle(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = text.AsSpan().Trim(" \t\r\n");
        if (value.SequenceEqual("-INF")) return float.NegativeInfinity;
        if (value.SequenceEqual("INF")) return float.PositiveInfinity;
        float result = float.Parse(value, FloatingStyle, NumberFormatInfo.InvariantInfo);
        return result == 0 && value[0] == '-' ? -0f : result;
    }

    private static double ParseDouble(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var value = text.AsSpan().Trim(" \t\r\n");
        if (value.SequenceEqual("-INF")) return double.NegativeInfinity;
        if (value.SequenceEqual("INF")) return double.PositiveInfinity;
        // Preserve the historical double-specific whitespace styles after XML trimming.
        double result = double.Parse(value, FloatingStyle | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, NumberFormatInfo.InvariantInfo);
        return result == 0 && value[0] == '-' ? -0d : result;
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
        if (type == typeof(bool)) return ParseBoolean(text);
        // Preserve the existing fixed-width unsigned lexical contract (no leading sign).
        const NumberStyles unsignedStyle = NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        // BCL XmlSerializer parity (#253): char is its decimal Unicode code point on the wire, so it shares
        // the fixed-width unsigned lexical contract; range failure stays OverflowException like byte/ushort
        // siblings (the BCL oracle reports the same UInt16 range error).
        if (type == typeof(char)) return (char)ushort.Parse(text, unsignedStyle, NumberFormatInfo.InvariantInfo);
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
            float value = ParseSingle(text);
            // Parse the original decimal to avoid binary32-to-binary16 double rounding.
            return float.IsFinite(value) ? Half.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : (Half)value;
        }
        if (type == typeof(float)) return ParseSingle(text);
        if (type == typeof(double)) return ParseDouble(text);
        if (type == typeof(decimal)) return decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, NumberFormatInfo.InvariantInfo);
        if (type == typeof(DateTime)) return ScalarCalendar.ParseDateTime(text);
        if (type == typeof(DateTimeOffset)) return ScalarCalendar.ParseDateTimeOffset(text);
        if (type == typeof(TimeSpan)) return ScalarDuration.Parse(text);
        if (type == typeof(Guid)) return new Guid(text);
        if (type == typeof(byte[])) return Convert.FromBase64String(text);
        if (type == typeof(Memory<byte>)) return new Memory<byte>(Convert.FromBase64String(text));
        if (type == typeof(ReadOnlyMemory<byte>)) return new ReadOnlyMemory<byte>(Convert.FromBase64String(text));
        if (type == typeof(Uri)) return new Uri(text, UriKind.RelativeOrAbsolute);
        if (type == typeof(Version)) return Version.Parse(text);
        if (type == typeof(DateOnly)) return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (type == typeof(TimeOnly)) return TimeOnly.ParseExact(text, ["HH:mm:ss", "HH:mm:ss.FFFFFFF"], CultureInfo.InvariantCulture);
        if (type.IsEnum) return ParseEnum(text, type);
        throw new NotSupportedException($"'{type}' is not a scalar XML value.");
    }
}
