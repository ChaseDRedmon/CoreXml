using System.Globalization;
using System.Reflection;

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
    // [Flags]; numbers, commas, case variants and unknown tokens reject. Writes first match a declared
    // member — stock emits an exact defined composite's name ("ReadWrite") before any decomposition.
    // Otherwise a flag combination decomposes into every member whose bits are fully contained in the
    // value (non-subtractive: stock emits aliases too) in DECLARATION order — stock output is not
    // value-ordered ({Z=4,A=1,M=8,S=2} with 15 writes "Z A M S", oracle run 6) — and is valid only
    // when the collected bits cover the whole value; anything else throws InvalidOperationException in
    // the stock message shape (neither Enum.Parse nor Enum.Format "G" reproduces stock's observed
    // behavior).
    // ponytail: re-parses member names per call; cache a name-to-bit map if enums get hot (#365 perf gate measures first).
    internal static string FormatEnum(Type enumType, object value)
    {
        RejectOversizedUlongMembers(enumType);
        // Stock converts through IConvertible.ToInt64 too, so ulong-backed values beyond Int64 overflow in both.
        long bits = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        string[] names = DeclaredNames(enumType);
        foreach (string name in names)
            if (ValueOf(enumType, name) == bits) return name;
        if (!HasFlagsAttribute(enumType))
            throw new InvalidOperationException($"Instance validation error: '{value}' is not a valid value for {WriteDisplay(enumType)}.");

        var parts = new List<string>();
        long covered = 0;
        foreach (string name in names)
        {
            long bit = ValueOf(enumType, name);
            if (bit != 0 && (bits & bit) == bit)
            {
                parts.Add(name);
                covered |= bit;
            }
        }
        if (covered != bits)
            throw new InvalidOperationException($"Instance validation error: '{value}' is not a valid value for {WriteDisplay(enumType)}.");

        // Zero with no zero-valued member formats as empty text; stock serializes that as an empty element.
        return string.Join(" ", parts);
    }

    private static long ValueOf(Type enumType, string name) =>
        Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: false), CultureInfo.InvariantCulture);

    // Stock orders exact-match preference and decomposition by declaration (metadata) order: {B=1,A=1,C=2}
    // writes "B"/"B A C" and equal-value aliases keep their declared sequence (oracle runs 6-7).
    // Enum.GetNames sorts by underlying value and gives no tie guarantee for equal-valued aliases, so
    // literal fields are collected directly; GetFields returns them in metadata order.
    private static string[] DeclaredNames(Type enumType)
    {
        var names = new List<string>();
        foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            if (field.IsLiteral) names.Add(field.Name);
        return names.ToArray();
    }

    // Stock rejects ulong-backed enums whose members exceed Int64 at serializer model construction, so
    // every write and read of such an enum throws OverflowException regardless of value (oracle runs
    // 6-7: even a defined low member or the default fails). Reproduce that rejection at the codec boundary.
    private static void RejectOversizedUlongMembers(Type enumType)
    {
        if (enumType.GetEnumUnderlyingType() != typeof(ulong)) return;
        foreach (string name in DeclaredNames(enumType))
            ValueOf(enumType, name); // first overflow propagates with the runtime's Int64-overflow message
    }

    private static bool HasFlagsAttribute(Type enumType) =>
        enumType.GetCustomAttributes(typeof(FlagsAttribute), inherit: false).Length > 0;

    // Stock message type displays (oracle /var/tmp/stx-bcl-enum-oracle04, runs 4-5): writes use the
    // dot-separated full name ("Ns.Plain"; nested "Outer.Inner"); flags reads use C# symbol display
    // ("global::Ns.Fl", "global::Outer.IF"); ordinary reads use the bare type name. '+' becomes '.' in
    // both display forms, and a global-namespace type's write display is its bare name.
    private static string WriteDisplay(Type enumType) => (enumType.FullName ?? enumType.Name).Replace('+', '.');

    internal static object ParseEnum(string text, Type enumType)
    {
        ArgumentNullException.ThrowIfNull(text);
        RejectOversizedUlongMembers(enumType); // stock rejects oversized-member ulong enums on reads too (oracle run 7)
        string[] names = DeclaredNames(enumType);
        if (!HasFlagsAttribute(enumType))
        {
            // Exact member name only: no trimming, no numbers, no commas (stock-observed).
            // Ordinary read errors name the bare type name even for nested enums (stock-observed: "for Inner.").
            foreach (string name in names)
                if (string.Equals(text, name, StringComparison.Ordinal)) return Enum.Parse(enumType, name, ignoreCase: false);
            throw new InvalidOperationException($"Instance validation error: '{text}' is not a valid value for {enumType.Name}.");
        }

        // [Flags]: whitespace-separated exact member names, OR-combined; duplicates and padding fine.
        // Empty or whitespace-only text reads as zero without throwing (stock-observed — stock's token
        // split ignores empty entries). Flags read errors use the global:: symbol display (stock-observed).
        long result = 0;
        foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            object? matched = null;
            foreach (string name in names)
                if (string.Equals(token, name, StringComparison.Ordinal)) { matched = Enum.Parse(enumType, name, ignoreCase: false); break; }
            if (matched is null)
                throw new InvalidOperationException($"Instance validation error: '{token}' is not a valid value for global::{WriteDisplay(enumType)}.");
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
