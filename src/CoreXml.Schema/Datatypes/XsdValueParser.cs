using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using CoreXml.Internal;

namespace CoreXml.Schema.Datatypes;

/// <summary>
/// Normalized XSD 1.0 simple value representation supporting exact value-space equality and partial ordering
/// for facets (<c>enumeration</c>, <c>min/maxInclusive</c>, <c>min/maxExclusive</c>, <c>fixed</c>, and identity keys).
/// </summary>
internal readonly struct XsdTypedValue : IEquatable<XsdTypedValue>
{
    private readonly object? _temporalValue;

    internal XsdBuiltInType PrimitiveKind { get; }
    internal string? TextValue { get; }
    internal string? SecondaryText { get; } // namespace URI for QName
    internal bool BoolValue { get; }
    internal XsdDecimalValue DecimalValue { get; }
    internal double FloatValue { get; }
    internal XsdDateTimeValue DateTimeValue => _temporalValue is XsdDateTimeValue dt ? dt : default;
    internal XsdDurationValue DurationValue => _temporalValue is XsdDurationValue dur ? dur : default;
    internal byte[]? BinaryValue { get; }
    internal XsdTypedValue[]? ListItems { get; }
    internal int CharacterOrByteLength { get; }

    private XsdTypedValue(
        XsdBuiltInType primitiveKind,
        string? textValue = null,
        string? secondaryText = null,
        bool boolValue = false,
        XsdDecimalValue decimalValue = default,
        double floatValue = 0,
        object? temporalValue = null,
        byte[]? binaryValue = null,
        XsdTypedValue[]? listItems = null,
        int length = 0)
    {
        PrimitiveKind = primitiveKind;
        TextValue = textValue;
        SecondaryText = secondaryText;
        BoolValue = boolValue;
        DecimalValue = decimalValue;
        FloatValue = floatValue;
        _temporalValue = temporalValue;
        BinaryValue = binaryValue;
        ListItems = listItems;
        CharacterOrByteLength = length;
    }

    internal static XsdTypedValue FromString(XsdBuiltInType kind, string text) =>
        new(kind, textValue: text, length: CountCodePoints(text));

    internal static XsdTypedValue FromQName(string ns, string localName) =>
        new(XsdBuiltInType.QName, textValue: localName, secondaryText: ns, length: localName.Length);

    internal static XsdTypedValue FromBool(bool value) =>
        new(XsdBuiltInType.Boolean, boolValue: value);

    internal static XsdTypedValue FromDecimal(XsdBuiltInType kind, XsdDecimalValue value) =>
        new(kind, decimalValue: value);

    internal static XsdTypedValue FromFloat(XsdBuiltInType kind, double value) =>
        new(kind, floatValue: value);

    internal static XsdTypedValue FromDateTime(XsdBuiltInType kind, XsdDateTimeValue value) =>
        new(kind, temporalValue: value);

    internal static XsdTypedValue FromDuration(XsdDurationValue value) =>
        new(XsdBuiltInType.Duration, temporalValue: value);

    internal static XsdTypedValue FromBinary(XsdBuiltInType kind, byte[] bytes) =>
        new(kind, binaryValue: bytes, length: bytes.Length);

    internal static XsdTypedValue FromList(XsdTypedValue[] items) =>
        new(XsdBuiltInType.AnySimpleType, listItems: items, length: items.Length);

    public bool Equals(XsdTypedValue other)
    {
        if (ListItems is not null || other.ListItems is not null)
        {
            if (ListItems is null || other.ListItems is null || ListItems.Length != other.ListItems.Length)
                return false;
            for (int i = 0; i < ListItems.Length; i++)
            {
                if (!ListItems[i].Equals(other.ListItems[i]))
                    return false;
            }
            return true;
        }

        if (XsdBuiltInTypes.IsDecimalFamily(PrimitiveKind) && XsdBuiltInTypes.IsDecimalFamily(other.PrimitiveKind))
            return DecimalValue.CompareDecimalTo(other.DecimalValue) == 0;

        if (PrimitiveKind != other.PrimitiveKind &&
            !(IsStringDerived(PrimitiveKind) && IsStringDerived(other.PrimitiveKind)))
        {
            return false;
        }

        return PrimitiveKind switch
        {
            XsdBuiltInType.Boolean => BoolValue == other.BoolValue,
            XsdBuiltInType.Float or XsdBuiltInType.Double =>
                (double.IsNaN(FloatValue) && double.IsNaN(other.FloatValue)) || FloatValue == other.FloatValue,
            XsdBuiltInType.DateTime or XsdBuiltInType.Date or XsdBuiltInType.Time
                or XsdBuiltInType.GYearMonth or XsdBuiltInType.GYear or XsdBuiltInType.GMonthDay
                or XsdBuiltInType.GDay or XsdBuiltInType.GMonth =>
                DateTimeValue.CompareTo(other.DateTimeValue) == 0,
            XsdBuiltInType.Duration => DurationValue.CompareTo(other.DurationValue) == 0,
            XsdBuiltInType.HexBinary or XsdBuiltInType.Base64Binary =>
                BinaryValue is not null && other.BinaryValue is not null &&
                BinaryValue.AsSpan().SequenceEqual(other.BinaryValue),
            XsdBuiltInType.QName =>
                string.Equals(TextValue, other.TextValue, StringComparison.Ordinal) &&
                string.Equals(SecondaryText, other.SecondaryText, StringComparison.Ordinal),
            _ => string.Equals(TextValue, other.TextValue, StringComparison.Ordinal),
        };
    }

    public override bool Equals(object? obj) => obj is XsdTypedValue other && Equals(other);

    public override int GetHashCode()
    {
        if (ListItems is not null)
        {
            var hc = new HashCode();
            for (int i = 0; i < ListItems.Length; i++)
                hc.Add(ListItems[i]);
            return hc.ToHashCode();
        }

        if (XsdBuiltInTypes.IsDecimalFamily(PrimitiveKind))
            return DecimalValue.GetHashCode();

        return PrimitiveKind switch
        {
            XsdBuiltInType.Boolean => BoolValue.GetHashCode(),
            XsdBuiltInType.Float or XsdBuiltInType.Double => FloatValue.GetHashCode(),
            XsdBuiltInType.DateTime or XsdBuiltInType.Date or XsdBuiltInType.Time
                or XsdBuiltInType.GYearMonth or XsdBuiltInType.GYear or XsdBuiltInType.GMonthDay
                or XsdBuiltInType.GDay or XsdBuiltInType.GMonth => DateTimeValue.GetHashCode(),
            XsdBuiltInType.Duration => DurationValue.GetHashCode(),
            XsdBuiltInType.HexBinary or XsdBuiltInType.Base64Binary => HashBytes(BinaryValue),
            XsdBuiltInType.QName => HashCode.Combine(SecondaryText, TextValue),
            _ => StringComparer.Ordinal.GetHashCode(TextValue ?? string.Empty),
        };
    }

    /// <summary>
    /// Compares two ordered values. Returns <see langword="null"/> if the values are incomparable under
    /// XSD 1.0 partial ordering (for example <c>NaN</c>, or zoned vs unzoned date/time within 14 hours).
    /// </summary>
    internal int? TryCompareTo(XsdTypedValue other)
    {
        if (XsdBuiltInTypes.IsDecimalFamily(PrimitiveKind) && XsdBuiltInTypes.IsDecimalFamily(other.PrimitiveKind))
            return DecimalValue.CompareDecimalTo(other.DecimalValue);

        return PrimitiveKind switch
        {
            XsdBuiltInType.Float or XsdBuiltInType.Double =>
                (double.IsNaN(FloatValue) || double.IsNaN(other.FloatValue)) ? null : FloatValue.CompareTo(other.FloatValue),
            XsdBuiltInType.DateTime or XsdBuiltInType.Date or XsdBuiltInType.Time
                or XsdBuiltInType.GYearMonth or XsdBuiltInType.GYear or XsdBuiltInType.GMonthDay
                or XsdBuiltInType.GDay or XsdBuiltInType.GMonth => DateTimeValue.CompareTo(other.DateTimeValue),
            XsdBuiltInType.Duration => DurationValue.CompareTo(other.DurationValue),
            _ => null,
        };
    }

    private static bool IsStringDerived(XsdBuiltInType t) => t is
        XsdBuiltInType.AnySimpleType or XsdBuiltInType.String or XsdBuiltInType.NormalizedString or
        XsdBuiltInType.Token or XsdBuiltInType.Language or XsdBuiltInType.NmToken or
        XsdBuiltInType.Name or XsdBuiltInType.NCName or XsdBuiltInType.Id or XsdBuiltInType.IdRef or
        XsdBuiltInType.Entity or XsdBuiltInType.AnyUri or XsdBuiltInType.Notation;

    private static int CountCodePoints(string s)
    {
        ReadOnlySpan<char> span = s.AsSpan();
        int count = 0;
        while (!span.IsEmpty)
        {
            int idx = span.IndexOfAnyInRange('\uD800', '\uDFFF');
            if (idx < 0)
                return count + span.Length;

            count += idx + 1;
            int step = char.IsHighSurrogate(span[idx]) && idx + 1 < span.Length && char.IsLowSurrogate(span[idx + 1]) ? 2 : 1;
            span = span[(idx + step)..];
        }
        return count;
    }

    private static int HashBytes(byte[]? bytes)
    {
        if (bytes is null) return 0;
        var hc = new HashCode();
        hc.AddBytes(bytes);
        return hc.ToHashCode();
    }
}

/// <summary>Exact arbitrary-precision XSD 1.0 decimal preserving significant totalDigits and fractionDigits.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct XsdDecimalValue : IEquatable<XsdDecimalValue>
{
    internal const int MaxLexicalLength = 65_536;
    internal const int MaxDecimalDigits = 1024;

    internal bool IsNegative { get; }
    internal string IntDigits { get; }
    internal string FracDigits { get; }
    internal int TotalDigits { get; }
    internal int FractionDigits { get; }

    private XsdDecimalValue(bool isNegative, string intDigits, string fracDigits, int totalDigits, int fractionDigits)
    {
        IsNegative = isNegative;
        IntDigits = intDigits;
        FracDigits = fracDigits;
        TotalDigits = totalDigits;
        FractionDigits = fractionDigits;
    }

    internal BigInteger Unscaled
    {
        get
        {
            string intD = IntDigits ?? string.Empty;
            string fracD = FracDigits ?? string.Empty;
            if (intD.Length == 0 && fracD.Length == 0)
                return BigInteger.Zero;

            BigInteger mag;
            if (fracD.Length == 0 && intD.Length <= 19 && XmlScalar.TryParseUInt64(intD, out ulong fastMag))
            {
                mag = new BigInteger(fastMag);
            }
            else
            {
                int len = intD.Length + fracD.Length;
                char[]? rented = len > 256 ? ArrayPool<char>.Shared.Rent(len) : null;
                StackBuffer256<char> digitsStorage = default;
                Span<char> digits = rented is not null ? rented.AsSpan(0, len) : digitsStorage.AsSpan(len);
                try
                {
                    intD.AsSpan().CopyTo(digits);
                    fracD.AsSpan().CopyTo(digits[intD.Length..]);
                    mag = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
                }
                finally
                {
                    if (rented is not null)
                        ArrayPool<char>.Shared.Return(rented, clearArray: true);
                }
            }

            return IsNegative && !mag.IsZero ? -mag : mag;
        }
    }

    internal static bool TryParse(ReadOnlySpan<char> text, bool requireInteger, out XsdDecimalValue result)
    {
        result = default;
        if (text.IsEmpty || text.Length > MaxLexicalLength)
            return false;

        int i = 0;
        bool negative = false;
        if (text[i] == '-')
        {
            negative = true;
            i++;
        }
        else if (text[i] == '+')
        {
            i++;
        }

        if (i >= text.Length)
            return false;

        int intStart = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
            i++;
        int intLen = i - intStart;

        int fracStart = -1;
        int fracLen = 0;
        if (i < text.Length && text[i] == '.')
        {
            if (requireInteger)
                return false;
            i++;
            fracStart = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
                i++;
            fracLen = i - fracStart;
        }

        if (i != text.Length || (intLen == 0 && fracLen == 0))
            return false;

        // Canonicalize: trim leading zeros from integer part and trailing zeros from fractional part.
        ReadOnlySpan<char> intPart = text.Slice(intStart, intLen).TrimStart('0');
        ReadOnlySpan<char> fracPart = fracStart >= 0 ? text.Slice(fracStart, fracLen).TrimEnd('0') : default;

        int significantDigits = intPart.Length + fracPart.Length;
        if (significantDigits > MaxDecimalDigits)
            return false;

        int totalDigits = significantDigits == 0 ? 1 : significantDigits; // "0" has 1 totalDigit per XSD 1.0 §4.3.11
        int fractionDigits = fracPart.Length;

        if (significantDigits == 0)
        {
            result = new XsdDecimalValue(isNegative: false, string.Empty, string.Empty, totalDigits, fractionDigits: 0);
            return true;
        }

        string intStr = intPart.IsEmpty ? string.Empty : intPart.ToString();
        string fracStr = fracPart.IsEmpty ? string.Empty : fracPart.ToString();
        result = new XsdDecimalValue(negative, intStr, fracStr, totalDigits, fractionDigits);
        return true;
    }

    public int CompareDecimalTo(XsdDecimalValue other)
    {
        string lInt = IntDigits ?? string.Empty;
        string lFrac = FracDigits ?? string.Empty;
        string rInt = other.IntDigits ?? string.Empty;
        string rFrac = other.FracDigits ?? string.Empty;

        bool lZero = lInt.Length == 0 && lFrac.Length == 0;
        bool rZero = rInt.Length == 0 && rFrac.Length == 0;
        if (lZero && rZero)
            return 0;
        if (lZero)
            return other.IsNegative ? 1 : -1;
        if (rZero)
            return IsNegative ? -1 : 1;

        if (IsNegative != other.IsNegative)
            return IsNegative ? -1 : 1;

        int cmp = lInt.Length.CompareTo(rInt.Length);
        if (cmp == 0)
            cmp = lInt.AsSpan().SequenceCompareTo(rInt.AsSpan());
        if (cmp == 0)
            cmp = lFrac.AsSpan().SequenceCompareTo(rFrac.AsSpan());
        if (cmp == 0)
            return 0;

        int magSign = cmp < 0 ? -1 : 1;
        return IsNegative ? -magSign : magSign;
    }

    public bool Equals(XsdDecimalValue other) =>
        IsNegative == other.IsNegative &&
        string.Equals(IntDigits ?? string.Empty, other.IntDigits ?? string.Empty, StringComparison.Ordinal) &&
        string.Equals(FracDigits ?? string.Empty, other.FracDigits ?? string.Empty, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is XsdDecimalValue other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(IsNegative, IntDigits ?? string.Empty, FracDigits ?? string.Empty);

    public static bool operator ==(XsdDecimalValue left, XsdDecimalValue right) => left.Equals(right);

    public static bool operator !=(XsdDecimalValue left, XsdDecimalValue right) => !left.Equals(right);
}

/// <summary>XSD 1.0 dateTime / date / time / g* value supporting year 0000 rejection, full ±int.MaxValue years, >7-digit fractional precision, 24:00:00, ±14:00, and partial ordering.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct XsdDateTimeValue : IEquatable<XsdDateTimeValue>
{
    private static readonly Int128 FourteenHoursTicks = (Int128)14L * TimeSpan.TicksPerHour;

    internal Int128 UtcTicks { get; }
    internal string SubTickDigits { get; }
    internal bool HasTimezone { get; }

    private XsdDateTimeValue(Int128 utcTicks, string subTickDigits, bool hasTimezone)
    {
        UtcTicks = utcTicks;
        SubTickDigits = subTickDigits;
        HasTimezone = hasTimezone;
    }

    private static int CompareInstant(Int128 leftTicks, string leftSub, Int128 rightTicks, string rightSub)
    {
        int cmp = leftTicks.CompareTo(rightTicks);
        return cmp != 0 ? cmp : string.CompareOrdinal(leftSub, rightSub);
    }

    internal int? CompareTo(XsdDateTimeValue other)
    {
        string lSub = SubTickDigits ?? string.Empty;
        string rSub = other.SubTickDigits ?? string.Empty;

        if (HasTimezone == other.HasTimezone)
            return CompareInstant(UtcTicks, lSub, other.UtcTicks, rSub);

        // XSD 1.0 §3.2.7.4: unzoned instant represents [t - 14h, t + 14h] relative to UTC.
        if (HasTimezone)
        {
            // this is zoned (P), other is unzoned (Q)
            if (other.UtcTicks >= Int128.MinValue + FourteenHoursTicks &&
                CompareInstant(UtcTicks, lSub, other.UtcTicks - FourteenHoursTicks, rSub) < 0)
                return -1;
            if (other.UtcTicks <= Int128.MaxValue - FourteenHoursTicks &&
                CompareInstant(UtcTicks, lSub, other.UtcTicks + FourteenHoursTicks, rSub) > 0)
                return 1;
            return null;
        }
        // this is unzoned (P), other is zoned (Q)
        if (UtcTicks <= Int128.MaxValue - FourteenHoursTicks &&
            CompareInstant(UtcTicks + FourteenHoursTicks, lSub, other.UtcTicks, rSub) < 0)
            return -1;
        if (UtcTicks >= Int128.MinValue + FourteenHoursTicks &&
            CompareInstant(UtcTicks - FourteenHoursTicks, lSub, other.UtcTicks, rSub) > 0)
            return 1;
        return null;
    }

    public bool Equals(XsdDateTimeValue other) =>
        UtcTicks == other.UtcTicks &&
        HasTimezone == other.HasTimezone &&
        string.Equals(SubTickDigits ?? string.Empty, other.SubTickDigits ?? string.Empty, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is XsdDateTimeValue other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(UtcTicks, HasTimezone, StringComparer.Ordinal.GetHashCode(SubTickDigits ?? string.Empty));

    public static bool operator ==(XsdDateTimeValue left, XsdDateTimeValue right) => left.Equals(right);

    public static bool operator !=(XsdDateTimeValue left, XsdDateTimeValue right) => !left.Equals(right);

    internal static bool TryParse(XsdBuiltInType kind, ReadOnlySpan<char> text, out XsdDateTimeValue result)
    {
        result = default;
        return kind switch
        {
            XsdBuiltInType.DateTime => TryParseDateTime(text, out result),
            XsdBuiltInType.Date => TryParseDate(text, out result),
            XsdBuiltInType.Time => TryParseTime(text, out result),
            XsdBuiltInType.GYearMonth => TryParseGYearMonth(text, out result),
            XsdBuiltInType.GYear => TryParseGYear(text, out result),
            XsdBuiltInType.GMonthDay => TryParseGMonthDay(text, out result),
            XsdBuiltInType.GDay => TryParseGDay(text, out result),
            XsdBuiltInType.GMonth => TryParseGMonth(text, out result),
            _ => false,
        };
    }

    private static bool TryParseDateTime(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (!TryParseDatePart(s, ref pos, out int year, out int month, out int day))
            return false;
        if (pos >= s.Length || s[pos] != 'T')
            return false;
        pos++;
        if (!TryParseTimePart(s, ref pos, out int hour, out int minute, out int second, out long fracTicks, out string subTickDigits, out bool is24))
            return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tzOffsetTicks) || pos != s.Length)
            return false;

        return TryBuildTicks(year, month, day, hour, minute, second, fracTicks, subTickDigits, is24, hasTz, tzOffsetTicks, out result);
    }

    private static bool TryParseDate(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (!TryParseDatePart(s, ref pos, out int year, out int month, out int day))
            return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tzOffsetTicks) || pos != s.Length)
            return false;
        return TryBuildTicks(year, month, day, 0, 0, 0, 0, string.Empty, is24: false, hasTz, tzOffsetTicks, out result);
    }

    private static bool TryParseTime(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (!TryParseTimePart(s, ref pos, out int hour, out int minute, out int second, out long fracTicks, out string subTickDigits, out _))
            return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tzOffsetTicks) || pos != s.Length)
            return false;
        // Per XSD 1.0 §3.2.8, 24:00:00 equals 00:00:00 for xs:time (no day rollover)
        return TryBuildTicks(1972, 12, 31, hour, minute, second, fracTicks, subTickDigits, is24: false, hasTz, tzOffsetTicks, out result);
    }

    private static bool TryParseGYearMonth(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (!TryParseYear(s, ref pos, out int year)) return false;
        if (pos >= s.Length || s[pos++] != '-') return false;
        if (!TryParseTwoDigits(s, ref pos, out int month) || month is < 1 or > 12) return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tz) || pos != s.Length) return false;
        return TryBuildTicks(year, month, 1, 0, 0, 0, 0, string.Empty, false, hasTz, tz, out result);
    }

    private static bool TryParseGYear(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (!TryParseYear(s, ref pos, out int year)) return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tz) || pos != s.Length) return false;
        return TryBuildTicks(year, 1, 1, 0, 0, 0, 0, string.Empty, false, hasTz, tz, out result);
    }

    private static bool TryParseGMonthDay(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (s.Length < 7 || s[0] != '-' || s[1] != '-') return false;
        pos = 2;
        if (!TryParseTwoDigits(s, ref pos, out int month) || month is < 1 or > 12) return false;
        if (pos >= s.Length || s[pos++] != '-') return false;
        if (!TryParseTwoDigits(s, ref pos, out int day) || day < 1 || day > DateTime.DaysInMonth(1972, month)) return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tz) || pos != s.Length) return false;
        return TryBuildTicks(1972, month, day, 0, 0, 0, 0, string.Empty, false, hasTz, tz, out result);
    }

    private static bool TryParseGDay(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (s.Length < 5 || s[0] != '-' || s[1] != '-' || s[2] != '-') return false;
        pos = 3;
        if (!TryParseTwoDigits(s, ref pos, out int day) || day is < 1 or > 31) return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tz) || pos != s.Length) return false;
        return TryBuildTicks(1972, 12, day, 0, 0, 0, 0, string.Empty, false, hasTz, tz, out result);
    }

    private static bool TryParseGMonth(ReadOnlySpan<char> s, out XsdDateTimeValue result)
    {
        result = default;
        int pos = 0;
        if (s.Length < 4 || s[0] != '-' || s[1] != '-') return false;
        pos = 2;
        if (!TryParseTwoDigits(s, ref pos, out int month) || month is < 1 or > 12) return false;
        if (!TryParseTimezone(s, ref pos, out bool hasTz, out long tz) || pos != s.Length) return false;
        return TryBuildTicks(1972, month, 1, 0, 0, 0, 0, string.Empty, false, hasTz, tz, out result);
    }

    private static bool TryParseYear(ReadOnlySpan<char> s, ref int pos, out int year)
    {
        year = 0;
        bool negative = false;
        if (pos < s.Length && s[pos] == '-')
        {
            negative = true;
            pos++;
        }

        int start = pos;
        while (pos < s.Length && s[pos] is >= '0' and <= '9')
            pos++;
        int len = pos - start;
        if (len < 4) return false;
        if (len > 4 && s[start] == '0') return false; // XSD 1.0 forbids leading zeros on >4-digit years
        if (!int.TryParse(s.Slice(start, len), NumberStyles.None, CultureInfo.InvariantCulture, out int y))
            return false;
        if (y == 0) return false; // XSD 1.0 forbids year 0000
        year = negative ? -y : y;
        return true;
    }

    private static bool TryParseDatePart(ReadOnlySpan<char> s, ref int pos, out int year, out int month, out int day)
    {
        if (!XmlSchemaTemporal.TryParseDatePart(s[pos..], out year, out month, out day, out int consumed))
            return false;
        pos += consumed;
        return true;
    }

    private static bool TryParseTimePart(ReadOnlySpan<char> s, ref int pos, out int hour, out int minute, out int second, out long fracTicks, out string subTickDigits, out bool is24)
    {
        hour = minute = second = 0;
        fracTicks = 0;
        subTickDigits = string.Empty;
        is24 = false;
        if (!TryParseTwoDigits(s, ref pos, out hour)) return false;
        if (pos >= s.Length || s[pos++] != ':') return false;
        if (!TryParseTwoDigits(s, ref pos, out minute) || minute > 59) return false;
        if (pos >= s.Length || s[pos++] != ':') return false;
        if (!TryParseTwoDigits(s, ref pos, out second) || second > 59) return false;

        if (pos < s.Length && s[pos] == '.')
        {
            pos++;
            int fracStart = pos;
            while (pos < s.Length && s[pos] is >= '0' and <= '9')
                pos++;
            int fracLen = pos - fracStart;
            if (fracLen == 0) return false;
            long scale = 1_000_000;
            for (int i = 0; i < Math.Min(fracLen, 7); i++)
            {
                fracTicks += (s[fracStart + i] - '0') * scale;
                scale /= 10;
            }
            if (hour == 24)
            {
                // 24:00:00.000... is valid only if every fractional digit is '0'
                if (s.Slice(fracStart, fracLen).ContainsAnyExcept('0'))
                    return false;
            }
            else if (fracLen > 7)
            {
                ReadOnlySpan<char> sub = s.Slice(fracStart + 7, fracLen - 7).TrimEnd('0');
                if (!sub.IsEmpty)
                    subTickDigits = sub.ToString();
            }
        }

        if (hour == 24)
        {
            if (minute != 0 || second != 0 || fracTicks != 0)
                return false;
            is24 = true;
            hour = 0;
            return true;
        }
        return hour is >= 0 and <= 23;
    }

    private static bool TryParseTimezone(ReadOnlySpan<char> s, ref int pos, out bool hasTz, out long offsetTicks)
    {
        hasTz = false;
        offsetTicks = 0;
        if (!XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? offset))
            return false;
        pos = s.Length;
        if (offset is { } tz)
        {
            hasTz = true;
            offsetTicks = tz.Ticks;
        }
        return true;
    }

    private static bool TryParseTwoDigits(ReadOnlySpan<char> s, ref int pos, out int value)
    {
        value = 0;
        if (pos + 2 > s.Length) return false;
        char c0 = s[pos], c1 = s[pos + 1];
        if (c0 is < '0' or > '9' || c1 is < '0' or > '9') return false;
        value = (c0 - '0') * 10 + (c1 - '0');
        pos += 2;
        return true;
    }

    private static bool TryBuildTicks(
        int year, int month, int day, int hour, int minute, int second, long fracTicks,
        string subTickDigits, bool is24, bool hasTz, long tzOffsetTicks, out XsdDateTimeValue result)
    {
        // Map years 1..9999 accurately via DateTime ticks; outside that range compute proleptic days in Int128.
        Int128 days;
        if (year is >= 1 and <= 9999)
        {
            days = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).Ticks / TimeSpan.TicksPerDay;
        }
        else
        {
            long astroYear = year < 0 ? (long)year + 1 : year;
            days = ProlepticDaysFromEpoch(astroYear, month, day);
        }

        if (is24)
            days++;

        try
        {
            long timeTicks = ((hour * 3600L + minute * 60L + second) * TimeSpan.TicksPerSecond) + fracTicks;
            Int128 utcTicks = checked(days * TimeSpan.TicksPerDay + timeTicks - tzOffsetTicks);
            result = new XsdDateTimeValue(utcTicks, subTickDigits, hasTz);
            return true;
        }
        catch (OverflowException)
        {
            result = default;
            return false;
        }
    }

    internal static Int128 ProlepticDaysFromEpoch(long y, int m, int d)
    {
        // Shift epoch so astronomical (1, 1, 1) == 0, matching DateTime(1, 1, 1).Ticks / TicksPerDay.
        if (m <= 2) { y--; m += 12; }
        Int128 y128 = y;
        Int128 era = y128 >= 0 ? y128 / 400 : (y128 - 399) / 400;
        Int128 yoe = y128 - era * 400;
        Int128 doy = (153 * (m - 3) + 2) / 5 + d - 1;
        Int128 doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return (era * 146097 + doe) - 306;
    }
}

/// <summary>XSD 1.0 duration with exact overflow-safe 4-reference-date partial order per W3C XML Schema Part 2 §3.2.6.2.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct XsdDurationValue : IEquatable<XsdDurationValue>
{
    private static readonly (int Year, int Month)[] ReferenceDates =
    [
        (1696, 9),
        (1697, 2),
        (1903, 3),
        (1903, 7),
    ];

    internal long Months { get; }
    internal Int128 Ticks { get; }
    internal string SubTickDigits { get; }
    internal bool SubTickNegative { get; }

    private XsdDurationValue(long months, Int128 ticks, string subTickDigits, bool subTickNegative)
    {
        Months = months;
        Ticks = ticks;
        SubTickDigits = subTickDigits;
        SubTickNegative = subTickDigits.Length > 0 && subTickNegative;
    }

    internal static bool TryParse(ReadOnlySpan<char> s, out XsdDurationValue result)
    {
        result = default;
        if (s.IsEmpty) return false;
        int pos = 0;
        bool negative = false;
        if (s[pos] == '-')
        {
            negative = true;
            pos++;
        }
        if (pos >= s.Length || s[pos++] != 'P') return false;
        if (pos >= s.Length) return false;

        bool inTime = false;
        bool anyComponent = false;
        int stage = 0; // 1=Y,2=M,3=D,4=H,5=Min,6=S
        Int128 years = 0, months = 0, days = 0, hours = 0, minutes = 0;
        Int128 secTicks = 0;
        string subTickDigits = string.Empty;

        try
        {
            while (pos < s.Length)
            {
                if (s[pos] == 'T')
                {
                    if (inTime || pos + 1 >= s.Length) return false;
                    inTime = true;
                    pos++;
                    continue;
                }

                int numStart = pos;
                while (pos < s.Length && s[pos] is >= '0' and <= '9')
                    pos++;
                int intLen = pos - numStart;
                if (intLen == 0) return false;

                long fracTicks = 0;
                string compSubTick = string.Empty;
                bool hasFrac = false;
                if (pos < s.Length && s[pos] == '.')
                {
                    hasFrac = true;
                    pos++;
                    int fracStart = pos;
                    while (pos < s.Length && s[pos] is >= '0' and <= '9')
                        pos++;
                    int fracLen = pos - fracStart;
                    if (fracLen == 0) return false;
                    long scale = 1_000_000;
                    for (int k = 0; k < Math.Min(fracLen, 7); k++)
                    {
                        fracTicks += (s[fracStart + k] - '0') * scale;
                        scale /= 10;
                    }
                    if (fracLen > 7)
                    {
                        ReadOnlySpan<char> sub = s.Slice(fracStart + 7, fracLen - 7).TrimEnd('0');
                        if (!sub.IsEmpty)
                            compSubTick = sub.ToString();
                    }
                }

                if (pos >= s.Length) return false;
                char designator = s[pos++];
                ReadOnlySpan<char> sigInt = s.Slice(numStart, intLen).TrimStart('0');
                Int128 val = 0;
                if (!sigInt.IsEmpty && (sigInt.Length > 39 || !Int128.TryParse(sigInt, NumberStyles.None, CultureInfo.InvariantCulture, out val)))
                    return false;

                if (!inTime)
                {
                    if (hasFrac) return false;
                    switch (designator)
                    {
                        case 'Y' when stage < 1: years = val; stage = 1; break;
                        case 'M' when stage < 2: months = val; stage = 2; break;
                        case 'D' when stage < 3: days = val; stage = 3; break;
                        default: return false;
                    }
                }
                else
                {
                    switch (designator)
                    {
                        case 'H' when !hasFrac && stage < 4: hours = val; stage = 4; break;
                        case 'M' when !hasFrac && stage < 5: minutes = val; stage = 5; break;
                        case 'S' when stage < 6:
                            secTicks = checked(val * TimeSpan.TicksPerSecond + fracTicks);
                            subTickDigits = compSubTick;
                            stage = 6;
                            break;
                        default: return false;
                    }
                }
                anyComponent = true;
            }

            if (!anyComponent) return false;

            Int128 totalMonths = checked(years * 12 + months);
            if (totalMonths > long.MaxValue) return false;
            Int128 totalTicks = checked(
                days * TimeSpan.TicksPerDay +
                hours * TimeSpan.TicksPerHour +
                minutes * TimeSpan.TicksPerMinute +
                secTicks);
            long signedMonths = negative ? -(long)totalMonths : (long)totalMonths;
            Int128 signedTicks = negative ? checked(-totalTicks) : totalTicks;
            result = new XsdDurationValue(signedMonths, signedTicks, subTickDigits, negative);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    internal int? CompareTo(XsdDurationValue other)
    {
        if (Months == other.Months)
        {
            int tickCmp = Ticks.CompareTo(other.Ticks);
            return tickCmp != 0 ? tickCmp : CompareSignedSubTicks(this, other);
        }

        int? agreed = null;
        for (int i = 0; i < ReferenceDates.Length; i++)
        {
            (int refYear, int refMonth) = ReferenceDates[i];
            Int128 daysA = AddMonthsFromRef(refYear, refMonth, Months);
            Int128 daysB = AddMonthsFromRef(refYear, refMonth, other.Months);
            Int128 dMonthTicks = (daysA - daysB) * TimeSpan.TicksPerDay;
            int cmp = CompareSum(dMonthTicks, Ticks, other.Ticks);
            if (cmp == 0)
                cmp = CompareSignedSubTicks(this, other);
            if (agreed is null)
                agreed = cmp;
            else if (agreed.Value != cmp)
                return null;
        }
        return agreed;
    }

    private static Int128 AddMonthsFromRef(int refYear, int refMonth, long months)
    {
        Int128 total = (Int128)refYear * 12 + (refMonth - 1) + months;
        Int128 newAstroYear = total >= 0 ? total / 12 : (total - 11) / 12;
        int newMonth = (int)(total - newAstroYear * 12) + 1;
        return XsdDateTimeValue.ProlepticDaysFromEpoch((long)newAstroYear, newMonth, 1);
    }

    private static int CompareSum(Int128 dMonthTicks, Int128 leftTicks, Int128 rightTicks)
    {
        // Computes sign(dMonthTicks + leftTicks - rightTicks) without overflow for durations bounded by long months
        // (|dMonthTicks| <= 4.85e32, well within Int128 range).
        if (dMonthTicks >= 0 && leftTicks >= rightTicks)
            return (dMonthTicks == 0 && leftTicks == rightTicks) ? 0 : 1;
        if (dMonthTicks <= 0 && leftTicks <= rightTicks)
            return (dMonthTicks == 0 && leftTicks == rightTicks) ? 0 : -1;

        if (rightTicks > 0 && leftTicks < Int128.MinValue + rightTicks)
            return -1;
        if (rightTicks < 0 && leftTicks > Int128.MaxValue + rightTicks)
            return 1;

        Int128 dTicks = leftTicks - rightTicks;
        if (dTicks > 0 && dMonthTicks > Int128.MaxValue - dTicks)
            return 1;
        if (dTicks < 0 && dMonthTicks < Int128.MinValue - dTicks)
            return -1;

        return (dMonthTicks + dTicks).CompareTo(Int128.Zero);
    }

    private static int CompareSignedSubTicks(XsdDurationValue left, XsdDurationValue right)
    {
        string lSub = left.SubTickDigits ?? string.Empty;
        string rSub = right.SubTickDigits ?? string.Empty;
        bool lEmpty = lSub.Length == 0;
        bool rEmpty = rSub.Length == 0;
        if (lEmpty && rEmpty) return 0;
        if (lEmpty) return right.SubTickNegative ? 1 : -1;
        if (rEmpty) return left.SubTickNegative ? -1 : 1;
        if (left.SubTickNegative != right.SubTickNegative)
            return left.SubTickNegative ? -1 : 1;
        int cmp = string.CompareOrdinal(lSub, rSub);
        return left.SubTickNegative ? -cmp : cmp;
    }

    public bool Equals(XsdDurationValue other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is XsdDurationValue other && Equals(other);

    public override int GetHashCode()
    {
        // Hash the exact value at reference date 1696-09-01 using Euclidean day/tick normalization
        // (remTicks in [0, TicksPerDay)). Any two durations with Equals == true agree on all 4 reference
        // dates and therefore agree identically at 1696-09-01 (covering P1Y365D == P2Y, -P1Y365D == -P2Y,
        // P400Y == P146097D, etc.).
        Int128 dayShift = Ticks / TimeSpan.TicksPerDay;
        long remTicks = (long)(Ticks % TimeSpan.TicksPerDay);
        if (remTicks < 0)
        {
            dayShift--;
            remTicks += TimeSpan.TicksPerDay;
        }
        Int128 refDays = AddMonthsFromRef(1696, 9, Months) + dayShift;
        string sub = SubTickDigits ?? string.Empty;
        bool subNeg = sub.Length > 0 && SubTickNegative;
        return HashCode.Combine(refDays, remTicks, subNeg, StringComparer.Ordinal.GetHashCode(sub));
    }

    public static bool operator ==(XsdDurationValue left, XsdDurationValue right) => left.Equals(right);

    public static bool operator !=(XsdDurationValue left, XsdDurationValue right) => !left.Equals(right);
}

internal static class XsdValueParser
{
    internal const int MaxDiagnosticValueChars = 128;

    internal static string FormatDiagnosticValue(ReadOnlySpan<char> value)
    {
        if (value.Length <= MaxDiagnosticValueChars)
            return value.ToString();
        int cut = char.IsHighSurrogate(value[MaxDiagnosticValueChars - 1])
            ? MaxDiagnosticValueChars - 1
            : MaxDiagnosticValueChars;
        return string.Concat(value[..cut], "...");
    }

    private static readonly BigInteger MinLong = long.MinValue;
    private static readonly BigInteger MaxLong = long.MaxValue;
    private static readonly BigInteger MinInt = int.MinValue;
    private static readonly BigInteger MaxInt = int.MaxValue;
    private static readonly BigInteger MinShort = short.MinValue;
    private static readonly BigInteger MaxShort = short.MaxValue;
    private static readonly BigInteger MinSByte = sbyte.MinValue;
    private static readonly BigInteger MaxSByte = sbyte.MaxValue;
    private static readonly BigInteger MaxULong = ulong.MaxValue;
    private static readonly BigInteger MaxUInt = uint.MaxValue;
    private static readonly BigInteger MaxUShort = ushort.MaxValue;
    private static readonly BigInteger MaxByte = byte.MaxValue;

    internal static string NormalizeWhiteSpace(string value, XsdWhiteSpaceHandling handling) => handling switch
    {
        XsdWhiteSpaceHandling.Preserve => value,
        XsdWhiteSpaceHandling.Replace => XmlWhitespace.Replace(value),
        _ => XmlWhitespace.Collapse(value),
    };

    internal static bool TryParseBuiltIn(
        XsdBuiltInType type,
        string normalizedLexical,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out string? error) =>
        TryParseBuiltIn(type, normalizedLexical.AsSpan(), normalizedLexical, prefixLookup, out typedValue, out error);

    internal static bool TryParseBuiltIn(
        XsdBuiltInType type,
        ReadOnlySpan<char> normalizedLexical,
        string? normalizedString,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out string? error)
    {
        typedValue = default;
        error = null;

        switch (type)
        {
            case XsdBuiltInType.AnyType:
            case XsdBuiltInType.AnySimpleType:
            case XsdBuiltInType.String:
            case XsdBuiltInType.NormalizedString:
            case XsdBuiltInType.Token:
                typedValue = XsdTypedValue.FromString(type, normalizedString ?? normalizedLexical.ToString());
                return true;

            case XsdBuiltInType.Language:
                if (!IsValidLanguage(normalizedLexical))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:language value.";
                    return false;
                }
                typedValue = XsdTypedValue.FromString(type, normalizedString ?? normalizedLexical.ToString());
                return true;

            case XsdBuiltInType.NmToken:
                if (!XmlName.IsValidNmToken(normalizedLexical))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:NMTOKEN.";
                    return false;
                }
                typedValue = XsdTypedValue.FromString(type, normalizedString ?? normalizedLexical.ToString());
                return true;

            case XsdBuiltInType.Name:
                if (!XmlName.IsValidName(normalizedLexical))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:Name.";
                    return false;
                }
                typedValue = XsdTypedValue.FromString(type, normalizedString ?? normalizedLexical.ToString());
                return true;

            case XsdBuiltInType.NCName:
            case XsdBuiltInType.Id:
            case XsdBuiltInType.IdRef:
            case XsdBuiltInType.Entity:
                if (!XmlName.IsValidNCName(normalizedLexical))
                {
                    error = string.Create(CultureInfo.InvariantCulture, $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:{type}.");
                    return false;
                }
                typedValue = XsdTypedValue.FromString(type, normalizedString ?? normalizedLexical.ToString());
                return true;

            case XsdBuiltInType.NmTokens:
            case XsdBuiltInType.IdRefs:
            case XsdBuiltInType.Entities:
                return TryParseBuiltInList(XsdBuiltInTypes.GetBuiltInListItemType(type), normalizedLexical, normalizedString, prefixLookup, out typedValue, out error);

            case XsdBuiltInType.Boolean:
                if (XmlScalar.TryParseBoolean(normalizedLexical, out bool bVal))
                {
                    typedValue = XsdTypedValue.FromBool(bVal);
                    return true;
                }
                error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:boolean.";
                return false;

            case XsdBuiltInType.Decimal:
                if (!XsdDecimalValue.TryParse(normalizedLexical, requireInteger: false, out XsdDecimalValue dec))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:decimal.";
                    return false;
                }
                typedValue = XsdTypedValue.FromDecimal(type, dec);
                return true;

            case XsdBuiltInType.Integer:
            case XsdBuiltInType.NonPositiveInteger:
            case XsdBuiltInType.NegativeInteger:
            case XsdBuiltInType.Long:
            case XsdBuiltInType.Int:
            case XsdBuiltInType.Short:
            case XsdBuiltInType.Byte:
            case XsdBuiltInType.NonNegativeInteger:
            case XsdBuiltInType.UnsignedLong:
            case XsdBuiltInType.UnsignedInt:
            case XsdBuiltInType.UnsignedShort:
            case XsdBuiltInType.UnsignedByte:
            case XsdBuiltInType.PositiveInteger:
                if (!XsdDecimalValue.TryParse(normalizedLexical, requireInteger: true, out XsdDecimalValue intVal) ||
                    (type != XsdBuiltInType.Integer && !IsInIntegerRange(type, intVal.Unscaled)))
                {
                    error = string.Create(CultureInfo.InvariantCulture, $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:{type}.");
                    return false;
                }
                typedValue = XsdTypedValue.FromDecimal(type, intVal);
                return true;

            case XsdBuiltInType.Float:
                if (!XmlScalar.TryParseSingle(normalizedLexical, out float fVal))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:float.";
                    return false;
                }
                typedValue = XsdTypedValue.FromFloat(type, fVal);
                return true;

            case XsdBuiltInType.Double:
                if (!XmlScalar.TryParseDouble(normalizedLexical, out double dVal))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:double.";
                    return false;
                }
                typedValue = XsdTypedValue.FromFloat(type, dVal);
                return true;

            case XsdBuiltInType.Duration:
                if (!XsdDurationValue.TryParse(normalizedLexical, out XsdDurationValue dur))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:duration.";
                    return false;
                }
                typedValue = XsdTypedValue.FromDuration(dur);
                return true;

            case XsdBuiltInType.DateTime:
            case XsdBuiltInType.Date:
            case XsdBuiltInType.Time:
            case XsdBuiltInType.GYearMonth:
            case XsdBuiltInType.GYear:
            case XsdBuiltInType.GMonthDay:
            case XsdBuiltInType.GDay:
            case XsdBuiltInType.GMonth:
                if (!XsdDateTimeValue.TryParse(type, normalizedLexical, out XsdDateTimeValue dt))
                {
                    error = string.Create(CultureInfo.InvariantCulture, $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:{type}.");
                    return false;
                }
                typedValue = XsdTypedValue.FromDateTime(type, dt);
                return true;

            case XsdBuiltInType.HexBinary:
                if (!TryParseHexBinary(normalizedLexical, out byte[] hexBytes))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:hexBinary.";
                    return false;
                }
                typedValue = XsdTypedValue.FromBinary(type, hexBytes);
                return true;

            case XsdBuiltInType.Base64Binary:
                if (!TryParseBase64Binary(normalizedLexical, out byte[] b64Bytes))
                {
                    error = "Value is not a valid xs:base64Binary.";
                    return false;
                }
                typedValue = XsdTypedValue.FromBinary(type, b64Bytes);
                return true;

            case XsdBuiltInType.AnyUri:
                if (!IsValidAnyUri(normalizedLexical))
                {
                    error = $"'{FormatDiagnosticValue(normalizedLexical)}' is not a valid xs:anyURI.";
                    return false;
                }
                typedValue = XsdTypedValue.FromString(type, normalizedString ?? normalizedLexical.ToString());
                return true;

            case XsdBuiltInType.QName:
            case XsdBuiltInType.Notation:
                return TryParseQName(normalizedLexical, normalizedString, prefixLookup, out typedValue, out error);

            default:
                error = string.Create(CultureInfo.InvariantCulture, $"Unsupported XSD built-in type '{type}'.");
                return false;
        }
    }

    private static bool TryParseBuiltInList(
        XsdBuiltInType itemType,
        ReadOnlySpan<char> normalizedLexical,
        string? normalizedString,
        Func<string, string?>? prefixLookup,
        out XsdTypedValue typedValue,
        out string? error)
    {
        typedValue = default;
        if (normalizedLexical.IsEmpty)
        {
            error = "xs:NMTOKENS / xs:IDREFS / xs:ENTITIES requires at least one token.";
            return false;
        }

        int count = 0;
        foreach (Range r in normalizedLexical.Split(' '))
        {
            if (!normalizedLexical[r].IsEmpty) count++;
        }

        var items = new XsdTypedValue[count];
        int idx = 0;
        foreach (Range r in normalizedLexical.Split(' '))
        {
            ReadOnlySpan<char> token = normalizedLexical[r];
            if (token.IsEmpty) continue;
            string? partStr = token.Length == normalizedLexical.Length ? normalizedString : null;
            if (!TryParseBuiltIn(itemType, token, partStr, prefixLookup, out items[idx++], out error))
                return false;
        }

        typedValue = XsdTypedValue.FromList(items);
        error = null;
        return true;
    }

    private static bool TryParseQName(ReadOnlySpan<char> text, string? textString, Func<string, string?>? prefixLookup, out XsdTypedValue typedValue, out string? error)
    {
        typedValue = default;
        error = null;
        int colon = text.IndexOf(':');
        if (colon < 0)
        {
            if (!XmlName.IsValidNCName(text))
            {
                error = $"'{FormatDiagnosticValue(text)}' is not a valid xs:QName.";
                return false;
            }
            string ns = prefixLookup?.Invoke(string.Empty) ?? string.Empty;
            typedValue = XsdTypedValue.FromQName(ns, textString ?? text.ToString());
            return true;
        }

        ReadOnlySpan<char> prefix = text[..colon];
        ReadOnlySpan<char> local = text[(colon + 1)..];
        if (!XmlName.IsValidNCName(prefix) || !XmlName.IsValidNCName(local))
        {
            error = $"'{FormatDiagnosticValue(text)}' is not a valid xs:QName.";
            return false;
        }

        string prefixStr = prefix.ToString();
        string? nsUri = prefixLookup?.Invoke(prefixStr);
        if (prefixLookup is not null && nsUri is null)
        {
            error = $"Unbound namespace prefix '{FormatDiagnosticValue(prefixStr)}' in xs:QName '{FormatDiagnosticValue(text)}'.";
            return false;
        }
        typedValue = XsdTypedValue.FromQName(nsUri ?? string.Empty, local.ToString());
        return true;
    }

    private static bool IsInIntegerRange(XsdBuiltInType type, BigInteger v) => type switch
    {
        XsdBuiltInType.Integer => true,
        XsdBuiltInType.NonPositiveInteger => v <= BigInteger.Zero,
        XsdBuiltInType.NegativeInteger => v < BigInteger.Zero,
        XsdBuiltInType.NonNegativeInteger => v >= BigInteger.Zero,
        XsdBuiltInType.PositiveInteger => v > BigInteger.Zero,
        XsdBuiltInType.Long => v >= MinLong && v <= MaxLong,
        XsdBuiltInType.Int => v >= MinInt && v <= MaxInt,
        XsdBuiltInType.Short => v >= MinShort && v <= MaxShort,
        XsdBuiltInType.Byte => v >= MinSByte && v <= MaxSByte,
        XsdBuiltInType.UnsignedLong => v >= BigInteger.Zero && v <= MaxULong,
        XsdBuiltInType.UnsignedInt => v >= BigInteger.Zero && v <= MaxUInt,
        XsdBuiltInType.UnsignedShort => v >= BigInteger.Zero && v <= MaxUShort,
        XsdBuiltInType.UnsignedByte => v >= BigInteger.Zero && v <= MaxByte,
        _ => false,
    };

    private static bool IsValidLanguage(ReadOnlySpan<char> s)
    {
        // RFC 3066 / XSD 1.0 pattern: [a-zA-Z]{1,8}(-[a-zA-Z0-9]{1,8})*
        if (s.IsEmpty) return false;
        int i = 0;
        int sub = 0;
        while (i < s.Length && char.IsAsciiLetter(s[i])) { sub++; i++; }
        if (sub is < 1 or > 8) return false;
        while (i < s.Length)
        {
            if (s[i++] != '-') return false;
            sub = 0;
            while (i < s.Length && char.IsAsciiLetterOrDigit(s[i])) { sub++; i++; }
            if (sub is < 1 or > 8) return false;
        }
        return true;
    }

    private static bool TryParseHexBinary(ReadOnlySpan<char> s, out byte[] bytes)
    {
        bytes = [];
        if ((s.Length & 1) != 0) return false;
        if (s.Length == 0) return true;
        byte[] result = new byte[s.Length / 2];
        if (Convert.FromHexString(s, result, out _, out int written) != OperationStatus.Done || written != result.Length)
            return false;
        bytes = result;
        return true;
    }

    private static bool TryParseBase64Binary(ReadOnlySpan<char> s, out byte[] bytes)
    {
        bytes = [];
        if (s.IsEmpty) return true;

        // Strip XML whitespace per XSD 1.0 §3.2.16 without allocating StringBuilder/string.
        char[]? rented = null;
        try
        {
            StackBuffer256<char> compactBufStorage = default;
            Span<char> compactBuf = s.Length <= 256
                ? compactBufStorage.AsSpan()
                : (rented = ArrayPool<char>.Shared.Rent(s.Length));

            int compactLen = XmlWhitespace.Remove(s, compactBuf);
            if (compactLen == 0) return true;
            if ((compactLen & 3) != 0) return false;

            ReadOnlySpan<char> compact = compactBuf[..compactLen];

            // XSD 1.0 §3.2.16 canonical trailing zero-bits check & exact output sizing:
            int padding = 0;
            if (compact[^1] == '=')
            {
                if (compact[^2] == '=')
                {
                    padding = 2;
                    // 2 padding chars: previous char must have bottom 4 bits = 0 (A,Q,g,w)
                    if (compact[^3] is not ('A' or 'Q' or 'g' or 'w'))
                        return false;
                }
                else
                {
                    padding = 1;
                    // 1 padding char: previous char must have bottom 2 bits = 0 (A,E,I,M,Q,U,Y,c,g,k,o,s,w,0,4,8)
                    if (compact[^2] is not ('A' or 'E' or 'I' or 'M' or 'Q' or 'U' or 'Y' or 'c' or 'g' or 'k' or 'o' or 's' or 'w' or '0' or '4' or '8'))
                        return false;
                }
            }

            int exactLen = (compactLen / 4) * 3 - padding;
            if (exactLen <= 0) return false;
            byte[] buf = new byte[exactLen];
            if (!Convert.TryFromBase64Chars(compact, buf, out int written) || written != exactLen)
                return false;
            bytes = buf;
            return true;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private static bool IsValidAnyUri(ReadOnlySpan<char> s)
    {
        // Reject malformed percent escapes and multiple '#' fragments per XSD 1.0 §3.2.17
        bool seenHash = false;
        while (!s.IsEmpty)
        {
            int idx = s.IndexOfAny('#', '%');
            if (idx < 0)
                return true;

            if (s[idx] == '#')
            {
                if (seenHash) return false;
                seenHash = true;
                s = s[(idx + 1)..];
            }
            else
            {
                if (idx + 2 >= s.Length || !char.IsAsciiHexDigit(s[idx + 1]) || !char.IsAsciiHexDigit(s[idx + 2]))
                    return false;
                s = s[(idx + 3)..];
            }
        }
        return true;
    }
}
