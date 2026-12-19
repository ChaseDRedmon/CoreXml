using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace System.Text.Xml.RelaxNg.Internal;

internal enum BuiltInDatatypeKind : byte
{
    BuiltinString = 0,
    BuiltinToken = 1,
    XsdString = 2,
    XsdNormalizedString = 3,
    XsdToken = 4,
    XsdLanguage = 5,
    XsdNmToken = 6,
    XsdNmTokens = 7,
    XsdName = 8,
    XsdNCName = 9,
    XsdId = 10,
    XsdIdRef = 11,
    XsdIdRefs = 12,
    XsdEntity = 13,
    XsdEntities = 14,
    XsdBoolean = 15,
    XsdDecimal = 16,
    XsdInteger = 17,
    XsdNonPositiveInteger = 18,
    XsdNegativeInteger = 19,
    XsdLong = 20,
    XsdInt = 21,
    XsdShort = 22,
    XsdByte = 23,
    XsdNonNegativeInteger = 24,
    XsdUnsignedLong = 25,
    XsdUnsignedInt = 26,
    XsdUnsignedShort = 27,
    XsdUnsignedByte = 28,
    XsdPositiveInteger = 29,
    XsdFloat = 30,
    XsdDouble = 31,
    XsdDuration = 32,
    XsdDateTime = 33,
    XsdTime = 34,
    XsdDate = 35,
    XsdGYearMonth = 36,
    XsdGYear = 37,
    XsdGMonthDay = 38,
    XsdGDay = 39,
    XsdGMonth = 40,
    XsdHexBinary = 41,
    XsdBase64Binary = 42,
    XsdAnyUri = 43,
    XsdQName = 44,
    XsdNotation = 45,
}

internal enum XsdWhiteSpace : byte
{
    Preserve = 0,
    Replace = 1,
    Collapse = 2,
}

internal sealed class CompiledDatatype : IEquatable<CompiledDatatype>
{
    private readonly string _key;

    internal BuiltInDatatypeKind Kind { get; }
    internal XsdWhiteSpace WhiteSpace { get; }
    internal int? Length { get; }
    internal int? MinLength { get; }
    internal int? MaxLength { get; }
    internal int? TotalDigits { get; }
    internal int? FractionDigits { get; }
    internal Regex[] Patterns { get; }
    internal string[] Enumerations { get; }
    internal DatatypeValue? MinInclusive { get; }
    internal DatatypeValue? MaxInclusive { get; }
    internal DatatypeValue? MinExclusive { get; }
    internal DatatypeValue? MaxExclusive { get; }

    internal CompiledDatatype(
        BuiltInDatatypeKind kind,
        XsdWhiteSpace whiteSpace,
        int? length,
        int? minLength,
        int? maxLength,
        int? totalDigits,
        int? fractionDigits,
        Regex[] patterns,
        string[] enumerations,
        DatatypeValue? minInclusive,
        DatatypeValue? maxInclusive,
        DatatypeValue? minExclusive,
        DatatypeValue? maxExclusive,
        string key)
    {
        Kind = kind;
        WhiteSpace = whiteSpace;
        Length = length;
        MinLength = minLength;
        MaxLength = maxLength;
        TotalDigits = totalDigits;
        FractionDigits = fractionDigits;
        Patterns = patterns;
        Enumerations = enumerations;
        MinInclusive = minInclusive;
        MaxInclusive = maxInclusive;
        MinExclusive = minExclusive;
        MaxExclusive = maxExclusive;
        _key = key;
    }

    internal bool Allows(string lexical, Func<string, string?>? prefixLookup) =>
        TryParse(lexical, prefixLookup, out DatatypeValue value) && CheckFacets(value, lexical);

    internal bool ValueEquals(string candidate, Func<string, string?>? candidateNs, string expectedLexical, DatatypeValue expectedValue)
    {
        if (Kind == BuiltInDatatypeKind.BuiltinString)
            return string.Equals(candidate, expectedLexical, StringComparison.Ordinal);
        if (Kind == BuiltInDatatypeKind.BuiltinToken)
            return string.Equals(RelaxNgXmlTextHelpers.CollapseXmlWhitespace(candidate), expectedValue.StringValue, StringComparison.Ordinal);
        return TryParse(candidate, candidateNs, out DatatypeValue parsed) && parsed.ValueEquals(expectedValue);
    }

    internal bool TryParse(string lexical, Func<string, string?>? prefixLookup, out DatatypeValue value)
    {
        string normalized = WhiteSpace switch
        {
            XsdWhiteSpace.Replace => RelaxNgXmlTextHelpers.ReplaceXmlWhitespace(lexical),
            XsdWhiteSpace.Collapse => RelaxNgXmlTextHelpers.CollapseXmlWhitespace(lexical),
            _ => lexical,
        };

        return RelaxNgDatatypes.TryParseBaseValue(Kind, normalized, prefixLookup, out value);
    }

    private bool CheckFacets(DatatypeValue value, string rawLexical)
    {
        string normalized = WhiteSpace switch
        {
            XsdWhiteSpace.Replace => RelaxNgXmlTextHelpers.ReplaceXmlWhitespace(rawLexical),
            XsdWhiteSpace.Collapse => RelaxNgXmlTextHelpers.CollapseXmlWhitespace(rawLexical),
            _ => rawLexical,
        };

        if (Patterns.Length > 0)
        {
            for (int i = 0; i < Patterns.Length; i++)
            {
                try
                {
                    if (!Patterns[i].IsMatch(normalized))
                        return false;
                }
                catch (RegexMatchTimeoutException)
                {
                    return false;
                }
            }
        }

        if (Length.HasValue && value.FacetLength != Length.Value)
            return false;
        if (MinLength.HasValue && value.FacetLength < MinLength.Value)
            return false;
        if (MaxLength.HasValue && value.FacetLength > MaxLength.Value)
            return false;

        if (TotalDigits.HasValue || FractionDigits.HasValue)
        {
            if (value.Tag != DatatypeValueTag.Decimal)
                return false;
            (int total, int frac) = CountDigits(normalized);
            if (TotalDigits.HasValue && total > TotalDigits.Value)
                return false;
            if (FractionDigits.HasValue && frac > FractionDigits.Value)
                return false;
        }

        if (MinInclusive.HasValue && (!TryCompare(value, MinInclusive.Value, out int c1) || c1 < 0))
            return false;
        if (MaxInclusive.HasValue && (!TryCompare(value, MaxInclusive.Value, out int c2) || c2 > 0))
            return false;
        if (MinExclusive.HasValue && (!TryCompare(value, MinExclusive.Value, out int c3) || c3 <= 0))
            return false;
        if (MaxExclusive.HasValue && (!TryCompare(value, MaxExclusive.Value, out int c4) || c4 >= 0))
            return false;

        if (Enumerations.Length > 0)
        {
            bool matched = false;
            for (int i = 0; i < Enumerations.Length; i++)
            {
                string enumNormalized = WhiteSpace switch
                {
                    XsdWhiteSpace.Replace => RelaxNgXmlTextHelpers.ReplaceXmlWhitespace(Enumerations[i]),
                    XsdWhiteSpace.Collapse => RelaxNgXmlTextHelpers.CollapseXmlWhitespace(Enumerations[i]),
                    _ => Enumerations[i],
                };
                if (RelaxNgDatatypes.TryParseBaseValue(Kind, enumNormalized, prefixLookup: null, out DatatypeValue enumVal) &&
                    value.ValueEquals(enumVal))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched)
                return false;
        }

        return true;
    }

    private static (int Total, int Fraction) CountDigits(string normalized)
    {
        ReadOnlySpan<char> span = normalized.AsSpan().Trim();
        if (!span.IsEmpty && span[0] is '+' or '-')
            span = span[1..];
        int dot = span.IndexOf('.');
        ReadOnlySpan<char> intPart = dot >= 0 ? span[..dot] : span;
        ReadOnlySpan<char> fracPart = dot >= 0 ? span[(dot + 1)..] : default;
        intPart = intPart.TrimStart('0');
        fracPart = fracPart.TrimEnd('0');
        int total = intPart.Length + fracPart.Length;
        return (Math.Max(total, 1), fracPart.Length);
    }

    private static bool TryCompare(DatatypeValue left, DatatypeValue right, out int result)
    {
        result = 0;
        if (left.Tag != right.Tag)
            return false;

        switch (left.Tag)
        {
            case DatatypeValueTag.Decimal:
                result = left.DecimalValue.CompareDecimalTo(right.DecimalValue);
                return true;
            case DatatypeValueTag.Float:
                if (double.IsNaN(left.FloatValue) || double.IsNaN(right.FloatValue))
                    return false;
                result = left.FloatValue.CompareTo(right.FloatValue);
                return true;
            case DatatypeValueTag.DateTime:
                result = left.DateTimeValue.CompareTo(right.DateTimeValue);
                return true;
            case DatatypeValueTag.Duration:
                return left.DurationValue.TryCompareTo(right.DurationValue, out result);
            default:
                return false;
        }
    }

    public bool Equals(CompiledDatatype? other) =>
        other is not null && string.Equals(_key, other._key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is CompiledDatatype other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_key);
}

internal enum DatatypeValueTag : byte
{
    String = 0,
    Boolean = 1,
    Decimal = 2,
    Float = 3,
    DateTime = 4,
    Duration = 5,
    Binary = 6,
    QName = 7,
    List = 8,
}

internal readonly struct ExactDecimal : IEquatable<ExactDecimal>
{
    internal const int MaxDigits = 1_024;
    internal BigInteger Unscaled { get; }
    internal int Scale { get; }

    internal ExactDecimal(BigInteger unscaled, int scale)
    {
        if (scale > 0 && !unscaled.IsZero)
        {
            while (scale > 0 && (unscaled % 10).IsZero)
            {
                unscaled /= 10;
                scale--;
            }
        }
        Unscaled = unscaled.IsZero ? BigInteger.Zero : unscaled;
        Scale = unscaled.IsZero ? 0 : scale;
    }

    internal static bool TryParse(ReadOnlySpan<char> text, out ExactDecimal result)
    {
        result = default;
        if (text.IsEmpty)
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

        var digits = new StringBuilder(Math.Min(text.Length, MaxDigits));
        int scale = 0;
        bool seenDot = false;
        bool seenDigit = false;
        bool seenNonZero = false;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9')
            {
                seenDigit = true;
                if (c != '0')
                    seenNonZero = true;
                if (seenNonZero || !seenDot)
                {
                    if (seenNonZero && digits.Length >= MaxDigits)
                        return false;
                    if (seenNonZero)
                        digits.Append(c);
                }
                if (seenDot)
                {
                    scale++;
                    if (scale > MaxDigits)
                        return false;
                }
            }
            else if (c == '.' && !seenDot)
            {
                seenDot = true;
            }
            else
            {
                return false;
            }
        }

        if (!seenDigit)
            return false;
        if (!seenNonZero)
        {
            result = new ExactDecimal(BigInteger.Zero, 0);
            return true;
        }
        if (!BigInteger.TryParse(digits.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out BigInteger mag))
            return false;
        result = new ExactDecimal(negative ? -mag : mag, scale);
        return true;
    }

    public int CompareDecimalTo(ExactDecimal other)
    {
        if (Scale == other.Scale)
            return Unscaled.CompareTo(other.Unscaled);
        if (Scale > other.Scale)
        {
            int diff = Scale - other.Scale;
            if (diff > MaxDigits)
                return other.Unscaled.IsZero ? Unscaled.Sign : (other.Unscaled.Sign < 0 ? 1 : -1);
            BigInteger scaledOther = other.Unscaled * BigInteger.Pow(10, diff);
            return Unscaled.CompareTo(scaledOther);
        }
        int diff2 = other.Scale - Scale;
        if (diff2 > MaxDigits)
            return Unscaled.IsZero ? -other.Unscaled.Sign : (Unscaled.Sign < 0 ? -1 : 1);
        BigInteger scaledThis = Unscaled * BigInteger.Pow(10, diff2);
        return scaledThis.CompareTo(other.Unscaled);
    }

    public bool Equals(ExactDecimal other) => Scale == other.Scale && Unscaled == other.Unscaled;
    public override bool Equals(object? obj) => obj is ExactDecimal other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Unscaled, Scale);
}

internal readonly struct XsdDuration : IEquatable<XsdDuration>
{
    private readonly bool _negative;
    private readonly long _months;
    private readonly decimal _seconds;

    internal XsdDuration(bool negative, long months, decimal seconds)
    {
        _negative = negative && (months != 0 || seconds != 0);
        _months = months;
        _seconds = seconds;
    }

    internal static bool TryParse(ReadOnlySpan<char> text, out XsdDuration result)
    {
        result = default;
        if (text.IsEmpty)
            return false;
        int i = 0;
        bool neg = false;
        if (text[i] == '-')
        {
            neg = true;
            i++;
        }
        if (i >= text.Length || text[i++] != 'P')
            return false;

        long years = 0;
        long months = 0;
        long days = 0;
        long hours = 0;
        long minutes = 0;
        decimal seconds = 0;
        bool inTime = false;
        bool anyPart = false;
        bool afterT = false;

        while (i < text.Length)
        {
            if (text[i] == 'T')
            {
                if (inTime)
                    return false;
                inTime = true;
                afterT = true;
                i++;
                continue;
            }

            int start = i;
            while (i < text.Length && text[i] is >= '0' and <= '9')
                i++;
            if (i == start || i >= text.Length)
                return false;

            ReadOnlySpan<char> numSpan = text[start..i];
            if (text[i] == '.' && inTime)
            {
                int fracStart = ++i;
                while (i < text.Length && text[i] is >= '0' and <= '9')
                    i++;
                if (i == fracStart || i >= text.Length || text[i] != 'S')
                    return false;
                if (!decimal.TryParse(text[start..i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds))
                    return false;
                anyPart = true;
                afterT = false;
                i++;
                if (i != text.Length)
                    return false;
                break;
            }

            if (!long.TryParse(numSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long val))
                return false;

            char designator = text[i++];
            anyPart = true;
            afterT = false;
            if (!inTime)
            {
                switch (designator)
                {
                    case 'Y': years = val; break;
                    case 'M': months = val; break;
                    case 'D': days = val; break;
                    default: return false;
                }
            }
            else
            {
                switch (designator)
                {
                    case 'H': hours = val; break;
                    case 'M': minutes = val; break;
                    case 'S': seconds = val; break;
                    default: return false;
                }
            }
        }

        if (!anyPart || afterT)
            return false;

        try
        {
            checked
            {
                long totalMonths = years * 12 + months;
                decimal totalSeconds = days * 86400m + hours * 3600m + minutes * 60m + seconds;
                result = new XsdDuration(neg, totalMonths, totalSeconds);
                return true;
            }
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    internal bool TryCompareTo(XsdDuration other, out int result)
    {
        long m1 = _negative ? -_months : _months;
        long m2 = other._negative ? -other._months : other._months;
        decimal s1 = _negative ? -_seconds : _seconds;
        decimal s2 = other._negative ? -other._seconds : other._seconds;
        if (m1 == m2)
        {
            result = s1.CompareTo(s2);
            return true;
        }
        if (s1 == s2)
        {
            result = m1.CompareTo(m2);
            return true;
        }
        // Conservative partial order check using min/max month lengths (28..31 days)
        decimal min1 = m1 * 28m * 86400m + s1;
        decimal max1 = m1 * 31m * 86400m + s1;
        decimal min2 = m2 * 28m * 86400m + s2;
        decimal max2 = m2 * 31m * 86400m + s2;
        if (max1 < min2) { result = -1; return true; }
        if (min1 > max2) { result = 1; return true; }
        result = 0;
        return false;
    }

    public bool Equals(XsdDuration other) =>
        _negative == other._negative && _months == other._months && _seconds == other._seconds;

    public override bool Equals(object? obj) => obj is XsdDuration other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_negative, _months, _seconds);
}

internal readonly struct DatatypeValue
{
    internal DatatypeValueTag Tag { get; }
    internal string? StringValue { get; }
    internal string? NamespaceUri { get; }
    internal bool BoolValue { get; }
    internal ExactDecimal DecimalValue { get; }
    internal double FloatValue { get; }
    internal DateTimeOffset DateTimeValue { get; }
    internal XsdDuration DurationValue { get; }
    internal byte[]? BinaryValue { get; }
    internal string[]? ListValue { get; }
    internal int FacetLength { get; }

    private DatatypeValue(
        DatatypeValueTag tag,
        string? str = null,
        string? ns = null,
        bool boolVal = false,
        ExactDecimal decVal = default,
        double floatVal = 0,
        DateTimeOffset dtVal = default,
        XsdDuration durVal = default,
        byte[]? binVal = null,
        string[]? listVal = null,
        int facetLength = 0)
    {
        Tag = tag;
        StringValue = str;
        NamespaceUri = ns;
        BoolValue = boolVal;
        DecimalValue = decVal;
        FloatValue = floatVal;
        DateTimeValue = dtVal;
        DurationValue = durVal;
        BinaryValue = binVal;
        ListValue = listVal;
        FacetLength = facetLength;
    }

    internal static DatatypeValue ForString(string value) =>
        new(DatatypeValueTag.String, str: value, facetLength: CountCodePoints(value));

    internal static DatatypeValue ForBool(bool value) =>
        new(DatatypeValueTag.Boolean, boolVal: value);

    internal static DatatypeValue ForDecimal(ExactDecimal value) =>
        new(DatatypeValueTag.Decimal, decVal: value);

    internal static DatatypeValue ForFloat(double value) =>
        new(DatatypeValueTag.Float, floatVal: value);

    internal static DatatypeValue ForDateTime(DateTimeOffset value) =>
        new(DatatypeValueTag.DateTime, dtVal: value);

    internal static DatatypeValue ForDuration(XsdDuration value) =>
        new(DatatypeValueTag.Duration, durVal: value);

    internal static DatatypeValue ForBinary(byte[] value) =>
        new(DatatypeValueTag.Binary, binVal: value, facetLength: value.Length);

    internal static DatatypeValue ForQName(string ns, string local) =>
        new(DatatypeValueTag.QName, str: local, ns: ns, facetLength: local.Length);

    internal static DatatypeValue ForList(string[] items) =>
        new(DatatypeValueTag.List, listVal: items, facetLength: items.Length);

    internal bool ValueEquals(DatatypeValue other)
    {
        if (Tag != other.Tag)
            return false;

        return Tag switch
        {
            DatatypeValueTag.String => string.Equals(StringValue, other.StringValue, StringComparison.Ordinal),
            DatatypeValueTag.Boolean => BoolValue == other.BoolValue,
            DatatypeValueTag.Decimal => DecimalValue.Equals(other.DecimalValue),
            DatatypeValueTag.Float => (double.IsNaN(FloatValue) && double.IsNaN(other.FloatValue)) || FloatValue == other.FloatValue,
            DatatypeValueTag.DateTime => DateTimeValue.Equals(other.DateTimeValue),
            DatatypeValueTag.Duration => DurationValue.Equals(other.DurationValue),
            DatatypeValueTag.Binary => BinaryValue is not null && other.BinaryValue is not null && BinaryValue.AsSpan().SequenceEqual(other.BinaryValue),
            DatatypeValueTag.QName => string.Equals(StringValue, other.StringValue, StringComparison.Ordinal) && string.Equals(NamespaceUri, other.NamespaceUri, StringComparison.Ordinal),
            DatatypeValueTag.List => ListEquals(ListValue, other.ListValue),
            _ => false,
        };
    }

    private static bool ListEquals(string[]? a, string[]? b)
    {
        if (a is null || b is null || a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static int CountCodePoints(string s)
    {
        int count = 0;
        for (int i = 0; i < s.Length; i++)
        {
            count++;
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                i++;
        }
        return count;
    }
}

internal static class RelaxNgDatatypes
{
    private const string InitialNameCharClass = @":A-Z_a-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u02FF\u0370-\u037D\u037F-\u1FFF\u200C-\u200D\u2070-\u218F\u2C00-\u2FEF\u3001-\uD7FF\uF900-\uFDCF\uFDF0-\uFFFD";
    private const string NameCharClass = InitialNameCharClass + @"\-\.0-9\u00B7\u0300-\u036F\u203F-\u2040";
    private const string XmlSpaceClass = @"\x20\x09\x0A\x0D";

    private static readonly Regex LanguageRegex = new(@"\A[a-zA-Z]{1,8}(?:-[a-zA-Z0-9]{1,8})*\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex DateRegex = new(@"\A(?<y>-?(?:000[1-9]|00[1-9][0-9]|0[1-9][0-9]{2}|[1-9][0-9]{3,}))-(?<m>0[1-9]|1[0-2])-(?<d>0[1-9]|[12][0-9]|3[01])(?<tz>Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex TimeRegex = new(@"\A(?:(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]+)?|24:00:00(?:\.0+)?)(?<tz>Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex DateTimeRegex = new(@"\A(?<y>-?(?:000[1-9]|00[1-9][0-9]|0[1-9][0-9]{2}|[1-9][0-9]{3,}))-(?<m>0[1-9]|1[0-2])-(?<d>0[1-9]|[12][0-9]|3[01])T(?:(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]+)?|24:00:00(?:\.0+)?)(?<tz>Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex GYearMonthRegex = new(@"\A-?(?:000[1-9]|00[1-9][0-9]|0[1-9][0-9]{2}|[1-9][0-9]{3,})-(?:0[1-9]|1[0-2])(?:Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex GYearRegex = new(@"\A-?(?:000[1-9]|00[1-9][0-9]|0[1-9][0-9]{2}|[1-9][0-9]{3,})(?:Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex GMonthDayRegex = new(@"\A--(?:0[1-9]|1[0-2])-(?:0[1-9]|[12][0-9]|3[01])(?:Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex GDayRegex = new(@"\A---(?:0[1-9]|[12][0-9]|3[01])(?:Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));
    private static readonly Regex GMonthRegex = new(@"\A--(?:0[1-9]|1[0-2])(?:Z|[+-](?:0[0-9]|1[0-3]):[0-5][0-9]|[+-]14:00)?\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromMilliseconds(250));

    private static readonly BigInteger LongMin = long.MinValue;
    private static readonly BigInteger LongMax = long.MaxValue;
    private static readonly BigInteger IntMin = int.MinValue;
    private static readonly BigInteger IntMax = int.MaxValue;
    private static readonly BigInteger ShortMin = short.MinValue;
    private static readonly BigInteger ShortMax = short.MaxValue;
    private static readonly BigInteger ByteMin = sbyte.MinValue;
    private static readonly BigInteger ByteMax = sbyte.MaxValue;
    private static readonly BigInteger ULongMax = ulong.MaxValue;
    private static readonly BigInteger UIntMax = uint.MaxValue;
    private static readonly BigInteger UShortMax = ushort.MaxValue;
    private static readonly BigInteger UByteMax = byte.MaxValue;

    internal static CompiledDatatype Compile(
        string datatypeLibrary,
        string typeName,
        IReadOnlyList<ParamAst> paramsList,
        RelaxNgCompilationOptions options,
        int line,
        int column)
    {
        BuiltInDatatypeKind kind = ResolveKind(datatypeLibrary, typeName, line, column);
        XsdWhiteSpace ws = GetDefaultWhiteSpace(kind);

        if (datatypeLibrary.Length == 0 && paramsList.Count > 0)
        {
            throw new RelaxNgException(
                $"Built-in RELAX NG datatype '{typeName}' does not accept parameters.",
                RelaxNgErrorCode.SchemaCompileError,
                options.BaseUri,
                line,
                column);
        }

        int? length = null, minLength = null, maxLength = null, totalDigits = null, fractionDigits = null;
        string? minIncStr = null, maxIncStr = null, minExcStr = null, maxExcStr = null;
        List<Regex>? patterns = null;
        List<string>? enumerations = null;
        var key = new StringBuilder();
        key.Append((int)kind);

        for (int i = 0; i < paramsList.Count; i++)
        {
            ParamAst p = paramsList[i];
            key.Append('|').Append(p.Name.Length).Append(':').Append(p.Name).Append('=').Append(p.Value.Length).Append(':').Append(p.Value);
            switch (p.Name)
            {
                case "length":
                    length = ParseNonNegativeIntParam(p, options);
                    break;
                case "minLength":
                    minLength = ParseNonNegativeIntParam(p, options);
                    break;
                case "maxLength":
                    maxLength = ParseNonNegativeIntParam(p, options);
                    break;
                case "totalDigits":
                    totalDigits = ParsePositiveIntParam(p, options);
                    break;
                case "fractionDigits":
                    fractionDigits = ParseNonNegativeIntParam(p, options);
                    break;
                case "pattern":
                    patterns ??= [];
                    patterns.Add(CompileXsdPattern(p.Value, options, p.Line, p.Column));
                    break;
                case "enumeration":
                    enumerations ??= [];
                    enumerations.Add(p.Value);
                    break;
                case "minInclusive":
                    minIncStr = p.Value;
                    break;
                case "maxInclusive":
                    maxIncStr = p.Value;
                    break;
                case "minExclusive":
                    minExcStr = p.Value;
                    break;
                case "maxExclusive":
                    maxExcStr = p.Value;
                    break;
                case "whiteSpace":
                    ws = p.Value switch
                    {
                        "preserve" => XsdWhiteSpace.Preserve,
                        "replace" => XsdWhiteSpace.Replace,
                        "collapse" => XsdWhiteSpace.Collapse,
                        _ => throw new RelaxNgException($"Invalid whiteSpace facet value '{p.Value}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri, p.Line, p.Column),
                    };
                    break;
                default:
                    throw new RelaxNgException(
                        $"Unsupported datatype facet '{p.Name}' for '{typeName}'.",
                        RelaxNgErrorCode.SchemaCompileError,
                        options.BaseUri,
                        p.Line,
                        p.Column);
            }
        }

        DatatypeValue? minInc = ParseBoundParam(kind, minIncStr, "minInclusive", options, line, column);
        DatatypeValue? maxInc = ParseBoundParam(kind, maxIncStr, "maxInclusive", options, line, column);
        DatatypeValue? minExc = ParseBoundParam(kind, minExcStr, "minExclusive", options, line, column);
        DatatypeValue? maxExc = ParseBoundParam(kind, maxExcStr, "maxExclusive", options, line, column);

        return new CompiledDatatype(
            kind,
            ws,
            length,
            minLength,
            maxLength,
            totalDigits,
            fractionDigits,
            patterns is null ? [] : [.. patterns],
            enumerations is null ? [] : [.. enumerations],
            minInc,
            maxInc,
            minExc,
            maxExc,
            key.ToString());
    }

    private static BuiltInDatatypeKind ResolveKind(string library, string name, int line, int column)
    {
        if (library.Length == 0)
        {
            return name switch
            {
                "string" => BuiltInDatatypeKind.BuiltinString,
                "token" => BuiltInDatatypeKind.BuiltinToken,
                _ => throw new RelaxNgException($"Unknown built-in RELAX NG datatype '{name}'.", RelaxNgErrorCode.SchemaCompileError, null, line, column),
            };
        }

        if (!string.Equals(library, RelaxNgConstants.XsdDatatypesNamespace, StringComparison.Ordinal))
        {
            throw new RelaxNgException(
                $"Unsupported RELAX NG datatype library '{library}'.",
                RelaxNgErrorCode.SchemaCompileError,
                null,
                line,
                column);
        }

        return name switch
        {
            "string" => BuiltInDatatypeKind.XsdString,
            "normalizedString" => BuiltInDatatypeKind.XsdNormalizedString,
            "token" => BuiltInDatatypeKind.XsdToken,
            "language" => BuiltInDatatypeKind.XsdLanguage,
            "NMTOKEN" => BuiltInDatatypeKind.XsdNmToken,
            "NMTOKENS" => BuiltInDatatypeKind.XsdNmTokens,
            "Name" => BuiltInDatatypeKind.XsdName,
            "NCName" => BuiltInDatatypeKind.XsdNCName,
            "ID" => BuiltInDatatypeKind.XsdId,
            "IDREF" => BuiltInDatatypeKind.XsdIdRef,
            "IDREFS" => BuiltInDatatypeKind.XsdIdRefs,
            "ENTITY" => BuiltInDatatypeKind.XsdEntity,
            "ENTITIES" => BuiltInDatatypeKind.XsdEntities,
            "boolean" => BuiltInDatatypeKind.XsdBoolean,
            "decimal" => BuiltInDatatypeKind.XsdDecimal,
            "integer" => BuiltInDatatypeKind.XsdInteger,
            "nonPositiveInteger" => BuiltInDatatypeKind.XsdNonPositiveInteger,
            "negativeInteger" => BuiltInDatatypeKind.XsdNegativeInteger,
            "long" => BuiltInDatatypeKind.XsdLong,
            "int" => BuiltInDatatypeKind.XsdInt,
            "short" => BuiltInDatatypeKind.XsdShort,
            "byte" => BuiltInDatatypeKind.XsdByte,
            "nonNegativeInteger" => BuiltInDatatypeKind.XsdNonNegativeInteger,
            "unsignedLong" => BuiltInDatatypeKind.XsdUnsignedLong,
            "unsignedInt" => BuiltInDatatypeKind.XsdUnsignedInt,
            "unsignedShort" => BuiltInDatatypeKind.XsdUnsignedShort,
            "unsignedByte" => BuiltInDatatypeKind.XsdUnsignedByte,
            "positiveInteger" => BuiltInDatatypeKind.XsdPositiveInteger,
            "float" => BuiltInDatatypeKind.XsdFloat,
            "double" => BuiltInDatatypeKind.XsdDouble,
            "duration" => BuiltInDatatypeKind.XsdDuration,
            "dateTime" => BuiltInDatatypeKind.XsdDateTime,
            "time" => BuiltInDatatypeKind.XsdTime,
            "date" => BuiltInDatatypeKind.XsdDate,
            "gYearMonth" => BuiltInDatatypeKind.XsdGYearMonth,
            "gYear" => BuiltInDatatypeKind.XsdGYear,
            "gMonthDay" => BuiltInDatatypeKind.XsdGMonthDay,
            "gDay" => BuiltInDatatypeKind.XsdGDay,
            "gMonth" => BuiltInDatatypeKind.XsdGMonth,
            "hexBinary" => BuiltInDatatypeKind.XsdHexBinary,
            "base64Binary" => BuiltInDatatypeKind.XsdBase64Binary,
            "anyURI" => BuiltInDatatypeKind.XsdAnyUri,
            "QName" => BuiltInDatatypeKind.XsdQName,
            "NOTATION" => BuiltInDatatypeKind.XsdNotation,
            _ => throw new RelaxNgException($"Unknown XSD datatype '{name}'.", RelaxNgErrorCode.SchemaCompileError, null, line, column),
        };
    }

    private static XsdWhiteSpace GetDefaultWhiteSpace(BuiltInDatatypeKind kind) => kind switch
    {
        BuiltInDatatypeKind.BuiltinString or BuiltInDatatypeKind.XsdString => XsdWhiteSpace.Preserve,
        BuiltInDatatypeKind.XsdNormalizedString => XsdWhiteSpace.Replace,
        _ => XsdWhiteSpace.Collapse,
    };

    private static int ParseNonNegativeIntParam(ParamAst p, RelaxNgCompilationOptions options)
    {
        if (!int.TryParse(p.Value.AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < 0)
            throw new RelaxNgException($"Facet '{p.Name}' requires a non-negative integer, got '{p.Value}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri, p.Line, p.Column);
        return v;
    }

    private static int ParsePositiveIntParam(ParamAst p, RelaxNgCompilationOptions options)
    {
        if (!int.TryParse(p.Value.AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < 1)
            throw new RelaxNgException($"Facet '{p.Name}' requires a positive integer, got '{p.Value}'.", RelaxNgErrorCode.SchemaCompileError, options.BaseUri, p.Line, p.Column);
        return v;
    }

    private static DatatypeValue? ParseBoundParam(
        BuiltInDatatypeKind kind,
        string? raw,
        string facetName,
        RelaxNgCompilationOptions options,
        int line,
        int column)
    {
        if (raw is null)
            return null;
        if (!TryParseBaseValue(kind, RelaxNgXmlTextHelpers.CollapseXmlWhitespace(raw), prefixLookup: null, out DatatypeValue value))
        {
            throw new RelaxNgException(
                $"Facet '{facetName}' value '{raw}' is not valid for datatype {kind}.",
                RelaxNgErrorCode.SchemaCompileError,
                options.BaseUri,
                line,
                column);
        }
        return value;
    }

    internal static Regex CompileXsdPattern(string xsdPattern, RelaxNgCompilationOptions options, int line, int column)
    {
        if (xsdPattern.Length > options.MaxRegexPatternLength)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"XSD pattern length ({xsdPattern.Length}) exceeds MaxRegexPatternLength ({options.MaxRegexPatternLength})."),
                RelaxNgErrorCode.LimitExceeded,
                options.BaseUri,
                line,
                column);
        }

        string translated = TranslateXsdRegex(xsdPattern, options.BaseUri, line, column);
        try
        {
            return new Regex(translated, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, options.RegexMatchTimeout);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new RelaxNgException(
                $"Unsupported or invalid XSD pattern '{xsdPattern}' under NonBacktracking regex engine: {ex.Message}",
                RelaxNgErrorCode.SchemaCompileError,
                options.BaseUri,
                line,
                column,
                ex);
        }
    }

    private static string TranslateXsdRegex(string pattern, string? baseUri, int line, int column)
    {
        var sb = new StringBuilder(pattern.Length + 16);
        sb.Append(@"\A(?:");
        bool inCharClass = false;
        int charClassDepth = 0;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length)
            {
                char next = pattern[++i];
                switch (next)
                {
                    case 'i': AppendClass(sb, InitialNameCharClass, inCharClass, negate: false); break;
                    case 'I': AppendClass(sb, InitialNameCharClass, inCharClass, negate: true); break;
                    case 'c': AppendClass(sb, NameCharClass, inCharClass, negate: false); break;
                    case 'C': AppendClass(sb, NameCharClass, inCharClass, negate: true); break;
                    case 's': AppendClass(sb, XmlSpaceClass, inCharClass, negate: false); break;
                    case 'S': AppendClass(sb, XmlSpaceClass, inCharClass, negate: true); break;
                    case 'd': sb.Append(@"\p{Nd}"); break;
                    case 'D': sb.Append(@"\P{Nd}"); break;
                    case 'w': sb.Append(inCharClass ? @"\u0000-\uFFFF-[\p{P}\p{Z}\p{C}]" : @"[^\p{P}\p{Z}\p{C}]"); break;
                    case 'W': sb.Append(inCharClass ? @"\p{P}\p{Z}\p{C}" : @"[\p{P}\p{Z}\p{C}]"); break;
                    case 'p' or 'P':
                        sb.Append('\\').Append(next);
                        if (i + 1 < pattern.Length && pattern[i + 1] == '{')
                        {
                            int close = pattern.AsSpan(i + 1).IndexOf('}');
                            if (close < 0)
                                throw new RelaxNgException($"Unterminated Unicode property escape in pattern '{pattern}'.", RelaxNgErrorCode.SchemaCompileError, baseUri, line, column);
                            string prop = pattern.Substring(i + 2, close - 1);
                            sb.Append('{').Append(MapUnicodeProperty(prop)).Append('}');
                            i += close + 1;
                        }
                        break;
                    default:
                        sb.Append('\\').Append(next);
                        break;
                }
                continue;
            }

            if (c == '[')
            {
                inCharClass = true;
                charClassDepth++;
                sb.Append('[');
                continue;
            }

            if (c == ']' && inCharClass)
            {
                charClassDepth = Math.Max(0, charClassDepth - 1);
                if (charClassDepth == 0)
                    inCharClass = false;
                sb.Append(']');
                continue;
            }

            if (!inCharClass && c == '.')
            {
                sb.Append(@"[^\r\n]");
                continue;
            }

            if (!inCharClass && c is '^' or '$')
            {
                sb.Append('\\').Append(c);
                continue;
            }

            sb.Append(c);
        }

        sb.Append(@")\z");
        return sb.ToString();
    }

    private static void AppendClass(StringBuilder sb, string chars, bool inCharClass, bool negate)
    {
        if (inCharClass)
            sb.Append(negate ? @"\u0000-\uFFFF-[" : string.Empty).Append(chars).Append(negate ? "]" : string.Empty);
        else
            sb.Append(negate ? "[^" : "[").Append(chars).Append(']');
    }

    private static string MapUnicodeProperty(string prop) => prop switch
    {
        "IsGreek" => "IsGreekandCoptic",
        "IsCombiningMarksforSymbols" => "IsCombiningDiacriticalMarksforSymbols",
        "IsPrivateUse" => "IsPrivateUseArea",
        _ => prop,
    };

    internal static bool TryParseBaseValue(
        BuiltInDatatypeKind kind,
        string normalized,
        Func<string, string?>? prefixLookup,
        out DatatypeValue value)
    {
        value = default;
        switch (kind)
        {
            case BuiltInDatatypeKind.BuiltinString:
            case BuiltInDatatypeKind.BuiltinToken:
            case BuiltInDatatypeKind.XsdString:
            case BuiltInDatatypeKind.XsdNormalizedString:
            case BuiltInDatatypeKind.XsdToken:
                value = DatatypeValue.ForString(normalized);
                return true;

            case BuiltInDatatypeKind.XsdLanguage:
                if (!LanguageRegex.IsMatch(normalized))
                    return false;
                value = DatatypeValue.ForString(normalized);
                return true;

            case BuiltInDatatypeKind.XsdNmToken:
                if (!RelaxNgXmlTextHelpers.IsValidNmToken(normalized))
                    return false;
                value = DatatypeValue.ForString(normalized);
                return true;

            case BuiltInDatatypeKind.XsdName:
                if (!RelaxNgXmlTextHelpers.IsValidName(normalized))
                    return false;
                value = DatatypeValue.ForString(normalized);
                return true;

            case BuiltInDatatypeKind.XsdNCName:
            case BuiltInDatatypeKind.XsdId:
            case BuiltInDatatypeKind.XsdIdRef:
            case BuiltInDatatypeKind.XsdEntity:
                if (!RelaxNgXmlTextHelpers.IsValidNcName(normalized))
                    return false;
                value = DatatypeValue.ForString(normalized);
                return true;

            case BuiltInDatatypeKind.XsdNmTokens:
                return TryParseTokenList(normalized, isNcName: false, out value);

            case BuiltInDatatypeKind.XsdIdRefs:
            case BuiltInDatatypeKind.XsdEntities:
                return TryParseTokenList(normalized, isNcName: true, out value);

            case BuiltInDatatypeKind.XsdBoolean:
                if (normalized is "true" or "1")
                {
                    value = DatatypeValue.ForBool(true);
                    return true;
                }
                if (normalized is "false" or "0")
                {
                    value = DatatypeValue.ForBool(false);
                    return true;
                }
                return false;

            case BuiltInDatatypeKind.XsdDecimal:
                if (!ExactDecimal.TryParse(normalized, out ExactDecimal dec))
                    return false;
                value = DatatypeValue.ForDecimal(dec);
                return true;

            case BuiltInDatatypeKind.XsdInteger:
            case BuiltInDatatypeKind.XsdNonPositiveInteger:
            case BuiltInDatatypeKind.XsdNegativeInteger:
            case BuiltInDatatypeKind.XsdLong:
            case BuiltInDatatypeKind.XsdInt:
            case BuiltInDatatypeKind.XsdShort:
            case BuiltInDatatypeKind.XsdByte:
            case BuiltInDatatypeKind.XsdNonNegativeInteger:
            case BuiltInDatatypeKind.XsdUnsignedLong:
            case BuiltInDatatypeKind.XsdUnsignedInt:
            case BuiltInDatatypeKind.XsdUnsignedShort:
            case BuiltInDatatypeKind.XsdUnsignedByte:
            case BuiltInDatatypeKind.XsdPositiveInteger:
                return TryParseInteger(kind, normalized, out value);

            case BuiltInDatatypeKind.XsdFloat:
                if (!TryParseXsdFloat(normalized, isDouble: false, out double f))
                    return false;
                value = DatatypeValue.ForFloat(f);
                return true;

            case BuiltInDatatypeKind.XsdDouble:
                if (!TryParseXsdFloat(normalized, isDouble: true, out double d))
                    return false;
                value = DatatypeValue.ForFloat(d);
                return true;

            case BuiltInDatatypeKind.XsdDuration:
                if (!XsdDuration.TryParse(normalized, out XsdDuration dur))
                    return false;
                value = DatatypeValue.ForDuration(dur);
                return true;

            case BuiltInDatatypeKind.XsdDateTime:
                return TryParseDateTime(normalized, out value);
            case BuiltInDatatypeKind.XsdDate:
                return TryParseDate(normalized, out value);
            case BuiltInDatatypeKind.XsdTime:
                return TryParseTime(normalized, out value);
            case BuiltInDatatypeKind.XsdGYearMonth:
                return TryParseRegexDate(GYearMonthRegex, normalized, out value);
            case BuiltInDatatypeKind.XsdGYear:
                return TryParseRegexDate(GYearRegex, normalized, out value);
            case BuiltInDatatypeKind.XsdGMonthDay:
                return TryParseRegexDate(GMonthDayRegex, normalized, out value);
            case BuiltInDatatypeKind.XsdGDay:
                return TryParseRegexDate(GDayRegex, normalized, out value);
            case BuiltInDatatypeKind.XsdGMonth:
                return TryParseRegexDate(GMonthRegex, normalized, out value);

            case BuiltInDatatypeKind.XsdHexBinary:
                return TryParseHexBinary(normalized, out value);
            case BuiltInDatatypeKind.XsdBase64Binary:
                return TryParseBase64Binary(normalized, out value);

            case BuiltInDatatypeKind.XsdAnyUri:
                if (!IsValidAnyUri(normalized))
                    return false;
                value = DatatypeValue.ForString(normalized);
                return true;

            case BuiltInDatatypeKind.XsdQName:
            case BuiltInDatatypeKind.XsdNotation:
                return TryParseQName(normalized, prefixLookup, out value);

            default:
                return false;
        }
    }

    private static bool TryParseTokenList(string normalized, bool isNcName, out DatatypeValue value)
    {
        value = default;
        if (normalized.Length == 0)
            return false;
        string[] parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            bool ok = isNcName ? RelaxNgXmlTextHelpers.IsValidNcName(parts[i]) : RelaxNgXmlTextHelpers.IsValidNmToken(parts[i]);
            if (!ok)
                return false;
        }
        value = DatatypeValue.ForList(parts);
        return true;
    }

    private static bool TryParseInteger(BuiltInDatatypeKind kind, string normalized, out DatatypeValue value)
    {
        value = default;
        if (normalized.Length == 0 || normalized.Contains('.', StringComparison.Ordinal))
            return false;
        int start = normalized[0] is '+' or '-' ? 1 : 0;
        if (start == normalized.Length)
            return false;
        for (int i = start; i < normalized.Length; i++)
        {
            if (normalized[i] is < '0' or > '9')
                return false;
        }
        if (!BigInteger.TryParse(normalized, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger bi))
            return false;

        bool inRange = kind switch
        {
            BuiltInDatatypeKind.XsdInteger => true,
            BuiltInDatatypeKind.XsdNonPositiveInteger => bi <= BigInteger.Zero,
            BuiltInDatatypeKind.XsdNegativeInteger => bi < BigInteger.Zero,
            BuiltInDatatypeKind.XsdLong => bi >= LongMin && bi <= LongMax,
            BuiltInDatatypeKind.XsdInt => bi >= IntMin && bi <= IntMax,
            BuiltInDatatypeKind.XsdShort => bi >= ShortMin && bi <= ShortMax,
            BuiltInDatatypeKind.XsdByte => bi >= ByteMin && bi <= ByteMax,
            BuiltInDatatypeKind.XsdNonNegativeInteger => bi >= BigInteger.Zero,
            BuiltInDatatypeKind.XsdUnsignedLong => bi >= BigInteger.Zero && bi <= ULongMax,
            BuiltInDatatypeKind.XsdUnsignedInt => bi >= BigInteger.Zero && bi <= UIntMax,
            BuiltInDatatypeKind.XsdUnsignedShort => bi >= BigInteger.Zero && bi <= UShortMax,
            BuiltInDatatypeKind.XsdUnsignedByte => bi >= BigInteger.Zero && bi <= UByteMax,
            BuiltInDatatypeKind.XsdPositiveInteger => bi > BigInteger.Zero,
            _ => false,
        };
        if (!inRange)
            return false;

        value = DatatypeValue.ForDecimal(new ExactDecimal(bi, 0));
        return true;
    }

    private static bool TryParseXsdFloat(string normalized, bool isDouble, out double result)
    {
        result = 0;
        if (normalized.Length == 0)
            return false;
        if (normalized is "INF") { result = double.PositiveInfinity; return true; }
        if (normalized is "-INF") { result = double.NegativeInfinity; return true; }
        if (normalized is "NaN") { result = double.NaN; return true; }
        // Reject .NET-only strings like "Infinity" or commas/whitespace
        for (int i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] is not ((>= '0' and <= '9') or '.' or '-' or '+' or 'e' or 'E'))
                return false;
        }
        NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (isDouble)
            return double.TryParse(normalized, style, CultureInfo.InvariantCulture, out result);
        if (!float.TryParse(normalized, style, CultureInfo.InvariantCulture, out float f))
            return false;
        result = f;
        return true;
    }

    private static bool TryParseDateTime(string normalized, out DatatypeValue value)
    {
        value = default;
        Match m = DateTimeRegex.Match(normalized);
        if (!m.Success)
            return false;
        int tPos = normalized.AsSpan().IndexOf('T');
        bool isEndOfDay = tPos >= 0 && normalized.AsSpan(tPos + 1).StartsWith("24:00:00", StringComparison.Ordinal);
        if (isEndOfDay)
        {
            if (!TryParseEndOfDay(m, hasDate: true, out DateTimeOffset eod))
                return false;
            value = DatatypeValue.ForDateTime(eod);
            return true;
        }
        if (!DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
            return false;
        value = DatatypeValue.ForDateTime(dto);
        return true;
    }

    private static bool TryParseDate(string normalized, out DatatypeValue value)
    {
        value = default;
        Match m = DateRegex.Match(normalized);
        if (!m.Success)
            return false;
        if (!int.TryParse(m.Groups["y"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y) ||
            !int.TryParse(m.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int mo) ||
            !int.TryParse(m.Groups["d"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int d))
        {
            return false;
        }
        if (y is < 1 or > 9999 || d > DateTime.DaysInMonth(y, mo))
            return false;
        TimeSpan offset = ParseTzOffset(m.Groups["tz"].Value);
        try
        {
            value = DatatypeValue.ForDateTime(new DateTimeOffset(y, mo, d, 0, 0, 0, offset).ToUniversalTime());
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryParseTime(string normalized, out DatatypeValue value)
    {
        value = default;
        Match m = TimeRegex.Match(normalized);
        if (!m.Success)
            return false;
        if (normalized.StartsWith("24:00:00", StringComparison.Ordinal))
        {
            if (!TryParseEndOfDay(m, hasDate: false, out DateTimeOffset eod))
                return false;
            value = DatatypeValue.ForDateTime(eod);
            return true;
        }
        if (!DateTimeOffset.TryParse("2000-01-01T" + normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
            return false;
        value = DatatypeValue.ForDateTime(dto);
        return true;
    }

    private static bool TryParseRegexDate(Regex regex, string normalized, out DatatypeValue value)
    {
        value = default;
        if (!regex.IsMatch(normalized))
            return false;
        value = DatatypeValue.ForString(normalized);
        return true;
    }

    private static bool TryParseEndOfDay(Match m, bool hasDate, out DateTimeOffset dto)
    {
        dto = default;
        if (!hasDate)
        {
            TimeSpan tz = ParseTzOffset(m.Groups["tz"].Value);
            dto = new DateTimeOffset(2000, 1, 2, 0, 0, 0, tz).ToUniversalTime();
            return true;
        }
        if (!int.TryParse(m.Groups["y"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int y) ||
            !int.TryParse(m.Groups["m"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int mo) ||
            !int.TryParse(m.Groups["d"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int d) ||
            y is < 1 or > 9999 || d > DateTime.DaysInMonth(y, mo))
        {
            return false;
        }
        TimeSpan offset = ParseTzOffset(m.Groups["tz"].Value);
        if (y == 9999 && mo == 12 && d == 31)
            return false;
        try
        {
            dto = new DateTimeOffset(y, mo, d, 0, 0, 0, offset).AddDays(1).ToUniversalTime();
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static TimeSpan ParseTzOffset(string tz)
    {
        if (tz.Length == 0 || tz is "Z")
            return TimeSpan.Zero;
        int sign = tz[0] == '-' ? -1 : 1;
        int hh = (tz[1] - '0') * 10 + (tz[2] - '0');
        int mm = (tz[4] - '0') * 10 + (tz[5] - '0');
        return new TimeSpan(sign * hh, sign * mm, 0);
    }

    private static bool TryParseHexBinary(string normalized, out DatatypeValue value)
    {
        value = default;
        if ((normalized.Length & 1) != 0)
            return false;
        try
        {
            byte[] bytes = normalized.Length == 0 ? [] : Convert.FromHexString(normalized);
            value = DatatypeValue.ForBinary(bytes);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryParseBase64Binary(string normalized, out DatatypeValue value)
    {
        value = default;
        if (normalized.Length == 0)
        {
            value = DatatypeValue.ForBinary([]);
            return true;
        }
        // Strip XML whitespace per XSD §3.2.16
        string compact = normalized.Contains(' ', StringComparison.Ordinal)
            ? normalized.Replace(" ", string.Empty, StringComparison.Ordinal)
            : normalized;
        if ((compact.Length & 3) != 0)
            return false;
        // Canonical trailing-zero-bit check
        if (compact.EndsWith("==", StringComparison.Ordinal))
        {
            int idx = GetBase64Value(compact[^3]);
            if (idx < 0 || (idx & 0x0F) != 0)
                return false;
        }
        else if (compact[^1] == '=')
        {
            int idx = GetBase64Value(compact[^2]);
            if (idx < 0 || (idx & 0x03) != 0)
                return false;
        }

        byte[] buf = new byte[(compact.Length / 4) * 3];
        if (!Convert.TryFromBase64String(compact, buf, out int written))
            return false;
        value = DatatypeValue.ForBinary(written == buf.Length ? buf : buf[..written]);
        return true;
    }

    private static int GetBase64Value(char c) => c switch
    {
        >= 'A' and <= 'Z' => c - 'A',
        >= 'a' and <= 'z' => c - 'a' + 26,
        >= '0' and <= '9' => c - '0' + 52,
        '+' => 62,
        '/' => 63,
        _ => -1,
    };

    private static bool IsValidAnyUri(string normalized)
    {
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (c is < ' ' or '\u007F')
                return false;
        }
        return true;
    }

    private static bool TryParseQName(string normalized, Func<string, string?>? prefixLookup, out DatatypeValue value)
    {
        value = default;
        int colon = normalized.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            if (!RelaxNgXmlTextHelpers.IsValidNcName(normalized))
                return false;
            string ns = prefixLookup?.Invoke(string.Empty) ?? string.Empty;
            value = DatatypeValue.ForQName(ns, normalized);
            return true;
        }
        string prefix = normalized[..colon];
        string local = normalized[(colon + 1)..];
        if (!RelaxNgXmlTextHelpers.IsValidNcName(prefix) || !RelaxNgXmlTextHelpers.IsValidNcName(local))
            return false;
        if (prefixLookup is null)
        {
            value = DatatypeValue.ForQName(string.Empty, normalized);
            return true;
        }
        string? resolvedNs = prefixLookup(prefix);
        if (resolvedNs is null)
            return false;
        value = DatatypeValue.ForQName(resolvedNs, local);
        return true;
    }
}
