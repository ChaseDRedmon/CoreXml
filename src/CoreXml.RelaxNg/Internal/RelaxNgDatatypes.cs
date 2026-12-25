using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Schema;

namespace CoreXml.RelaxNg.Internal;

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

    internal bool Allows(string lexical, Func<string, string?>? prefixLookup)
    {
        string normalized = Normalize(lexical);
        return RelaxNgDatatypes.TryParseBaseValue(Kind, normalized, prefixLookup, out DatatypeValue value) &&
               CheckFacetsNormalized(value, normalized);
    }

    internal bool ValueEquals(string candidate, Func<string, string?>? candidateNs, string expectedLexical, DatatypeValue expectedValue)
    {
        if (Kind == BuiltInDatatypeKind.BuiltinString)
            return string.Equals(candidate, expectedLexical, StringComparison.Ordinal);
        if (Kind == BuiltInDatatypeKind.BuiltinToken)
            return string.Equals(RelaxNgXmlTextHelpers.CollapseXmlWhitespace(candidate), expectedValue.StringValue, StringComparison.Ordinal);
        return TryParse(candidate, candidateNs, out DatatypeValue parsed) && parsed.ValueEquals(expectedValue);
    }

    internal bool TryParse(string lexical, Func<string, string?>? prefixLookup, out DatatypeValue value) =>
        RelaxNgDatatypes.TryParseBaseValue(Kind, Normalize(lexical), prefixLookup, out value);

    private string Normalize(string lexical) => WhiteSpace switch
    {
        XsdWhiteSpace.Replace => RelaxNgXmlTextHelpers.ReplaceXmlWhitespace(lexical),
        XsdWhiteSpace.Collapse => RelaxNgXmlTextHelpers.CollapseXmlWhitespace(lexical),
        _ => lexical,
    };

    private bool CheckFacetsNormalized(DatatypeValue value, string normalized)
    {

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
                string enumNormalized = Normalize(Enumerations[i]);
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
                return left.DateTimeValue.TryCompareTo(right.DateTimeValue, out result);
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
    internal const int MaxLexicalLength = 65_536;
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

        ReadOnlySpan<char> body = text[i..];
        int dotIndex = -1;
        bool seenDigit = false;
        for (int j = 0; j < body.Length; j++)
        {
            char c = body[j];
            if (c is >= '0' and <= '9')
            {
                seenDigit = true;
            }
            else if (c == '.' && dotIndex < 0)
            {
                dotIndex = j;
            }
            else
            {
                return false;
            }
        }

        if (!seenDigit)
            return false;

        ReadOnlySpan<char> intPart = dotIndex >= 0 ? body[..dotIndex] : body;
        ReadOnlySpan<char> fracPart = dotIndex >= 0 ? body[(dotIndex + 1)..] : default;

        ReadOnlySpan<char> intSig = intPart.TrimStart('0');
        ReadOnlySpan<char> fracSig = fracPart.TrimEnd('0');

        if (intSig.IsEmpty && fracSig.IsEmpty)
        {
            result = new ExactDecimal(BigInteger.Zero, 0);
            return true;
        }

        int scale = fracSig.Length;
        if (scale > MaxDigits)
            return false;

        BigInteger mag;
        if (intSig.IsEmpty)
        {
            ReadOnlySpan<char> magSpan = fracSig.TrimStart('0');
            if (magSpan.Length > MaxDigits)
                return false;
            if (!BigInteger.TryParse(magSpan, NumberStyles.None, CultureInfo.InvariantCulture, out mag))
                return false;
        }
        else if (fracSig.IsEmpty)
        {
            if (intSig.Length > MaxDigits)
                return false;
            if (!BigInteger.TryParse(intSig, NumberStyles.None, CultureInfo.InvariantCulture, out mag))
                return false;
        }
        else
        {
            int significantDigits = intSig.Length + fracSig.Length;
            if (significantDigits > MaxDigits)
                return false;

            StackBuffer1024<char> combinedStorage = default;
            Span<char> combined = combinedStorage.AsSpan(significantDigits);
            intSig.CopyTo(combined);
            fracSig.CopyTo(combined[intSig.Length..]);
            if (!BigInteger.TryParse(combined, NumberStyles.None, CultureInfo.InvariantCulture, out mag))
                return false;
        }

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

internal readonly struct XsdTemporalValue : IEquatable<XsdTemporalValue>
{
    private static readonly Int128 FourteenHoursTicks = (Int128)14L * TimeSpan.TicksPerHour;

    internal Int128 UtcTicks { get; }
    internal string SubTickDigits { get; }
    internal bool HasTimezone { get; }

    internal XsdTemporalValue(Int128 utcTicks, string subTickDigits, bool hasTimezone)
    {
        UtcTicks = utcTicks;
        SubTickDigits = subTickDigits;
        HasTimezone = hasTimezone;
    }

    internal static Int128 ProlepticDaysFromEpoch(long y, int m, int d)
    {
        if (m <= 2) { y--; m += 12; }
        Int128 y128 = y;
        Int128 era = y128 >= 0 ? y128 / 400 : (y128 - 399) / 400;
        Int128 yoe = y128 - era * 400;
        Int128 doy = (153 * (m - 3) + 2) / 5 + d - 1;
        Int128 doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return (era * 146097 + doe) - 306;
    }

    internal static BigInteger ProlepticDaysFromEpochBig(BigInteger y, int m, int d)
    {
        if (m <= 2) { y--; m += 12; }
        BigInteger era = y >= 0 ? y / 400 : (y - 399) / 400;
        BigInteger yoe = y - era * 400;
        BigInteger doy = (153 * (m - 3) + 2) / 5 + d - 1;
        BigInteger doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return (era * 146097 + doe) - 306;
    }

    private static int CompareInstant(Int128 leftTicks, string leftSub, Int128 rightTicks, string rightSub)
    {
        int cmp = leftTicks.CompareTo(rightTicks);
        return cmp != 0 ? cmp : string.CompareOrdinal(leftSub, rightSub);
    }

    internal bool TryCompareTo(XsdTemporalValue other, out int result)
    {
        string lSub = SubTickDigits ?? string.Empty;
        string rSub = other.SubTickDigits ?? string.Empty;

        if (HasTimezone == other.HasTimezone)
        {
            result = CompareInstant(UtcTicks, lSub, other.UtcTicks, rSub);
            return true;
        }

        // XSD 1.0 §3.2.7.4: unzoned instant represents [t - 14h, t + 14h] relative to UTC.
        if (HasTimezone)
        {
            if (other.UtcTicks >= Int128.MinValue + FourteenHoursTicks &&
                CompareInstant(UtcTicks, lSub, other.UtcTicks - FourteenHoursTicks, rSub) < 0)
            {
                result = -1;
                return true;
            }
            if (other.UtcTicks <= Int128.MaxValue - FourteenHoursTicks &&
                CompareInstant(UtcTicks, lSub, other.UtcTicks + FourteenHoursTicks, rSub) > 0)
            {
                result = 1;
                return true;
            }
            result = 0;
            return false;
        }

        if (UtcTicks <= Int128.MaxValue - FourteenHoursTicks &&
            CompareInstant(UtcTicks + FourteenHoursTicks, lSub, other.UtcTicks, rSub) < 0)
        {
            result = -1;
            return true;
        }
        if (UtcTicks >= Int128.MinValue + FourteenHoursTicks &&
            CompareInstant(UtcTicks - FourteenHoursTicks, lSub, other.UtcTicks, rSub) > 0)
        {
            result = 1;
            return true;
        }
        result = 0;
        return false;
    }

    public bool Equals(XsdTemporalValue other) =>
        UtcTicks == other.UtcTicks &&
        HasTimezone == other.HasTimezone &&
        string.Equals(SubTickDigits ?? string.Empty, other.SubTickDigits ?? string.Empty, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is XsdTemporalValue other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(UtcTicks, HasTimezone, StringComparer.Ordinal.GetHashCode(SubTickDigits ?? string.Empty));
}

internal readonly struct XsdDuration : IEquatable<XsdDuration>
{
    private static readonly (int Year, int Month)[] ReferenceDates =
    [
        (1696, 9),
        (1697, 2),
        (1903, 3),
        (1903, 7),
    ];

    private readonly long _months;
    private readonly Int128 _ticks;
    private readonly string _subTickDigits;
    private readonly bool _subTickNegative;

    internal XsdDuration(long months, Int128 ticks, string subTickDigits, bool subTickNegative)
    {
        _months = months;
        _ticks = ticks;
        _subTickDigits = subTickDigits;
        _subTickNegative = subTickDigits.Length > 0 && subTickNegative;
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
        if (i >= text.Length)
            return false;

        Int128 years = 0;
        Int128 months = 0;
        Int128 days = 0;
        Int128 hours = 0;
        Int128 minutes = 0;
        Int128 secTicks = 0;
        string subTickDigits = string.Empty;
        bool inTime = false;
        bool anyPart = false;
        int stage = 0; // 1=Y,2=M,3=D,4=H,5=Min,6=S

        try
        {
            while (i < text.Length)
            {
                if (text[i] == 'T')
                {
                    if (inTime || i + 1 >= text.Length)
                        return false;
                    inTime = true;
                    i++;
                    continue;
                }

                int start = i;
                while (i < text.Length && text[i] is >= '0' and <= '9')
                    i++;
                int intLen = i - start;
                if (intLen == 0)
                    return false;

                long fracTicks = 0;
                string compSubTick = string.Empty;
                bool hasFrac = false;
                if (i < text.Length && text[i] == '.')
                {
                    hasFrac = true;
                    int fracStart = ++i;
                    while (i < text.Length && text[i] is >= '0' and <= '9')
                        i++;
                    int fracLen = i - fracStart;
                    if (fracLen == 0)
                        return false;
                    long scale = 1_000_000;
                    for (int k = 0; k < Math.Min(fracLen, 7); k++)
                    {
                        fracTicks += (text[fracStart + k] - '0') * scale;
                        scale /= 10;
                    }
                    if (fracLen > 7)
                    {
                        ReadOnlySpan<char> sub = text.Slice(fracStart + 7, fracLen - 7).TrimEnd('0');
                        if (!sub.IsEmpty)
                            compSubTick = sub.ToString();
                    }
                }

                if (i >= text.Length)
                    return false;

                char designator = text[i++];
                ReadOnlySpan<char> sigInt = text.Slice(start, intLen).TrimStart('0');
                Int128 val = 0;
                if (!sigInt.IsEmpty && (sigInt.Length > 39 || !Int128.TryParse(sigInt, NumberStyles.None, CultureInfo.InvariantCulture, out val)))
                    return false;

                if (!inTime)
                {
                    if (hasFrac)
                        return false;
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
                anyPart = true;
            }

            if (!anyPart)
                return false;

            Int128 totalMonths = checked(years * 12 + months);
            if (totalMonths > long.MaxValue)
                return false;
            Int128 totalTicks = checked(
                days * TimeSpan.TicksPerDay +
                hours * TimeSpan.TicksPerHour +
                minutes * TimeSpan.TicksPerMinute +
                secTicks);
            long signedMonths = neg ? -(long)totalMonths : (long)totalMonths;
            Int128 signedTicks = neg ? checked(-totalTicks) : totalTicks;
            result = new XsdDuration(signedMonths, signedTicks, subTickDigits, neg);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    internal bool TryCompareTo(XsdDuration other, out int result)
    {
        if (_months == other._months)
        {
            int tickCmp = _ticks.CompareTo(other._ticks);
            result = tickCmp != 0 ? tickCmp : CompareSignedSubTicks(this, other);
            return true;
        }

        int? agreed = null;
        for (int i = 0; i < ReferenceDates.Length; i++)
        {
            (int refYear, int refMonth) = ReferenceDates[i];
            Int128 daysA = AddMonthsFromRef(refYear, refMonth, _months);
            Int128 daysB = AddMonthsFromRef(refYear, refMonth, other._months);
            Int128 dMonthTicks = (daysA - daysB) * TimeSpan.TicksPerDay;
            int cmp = CompareSum(dMonthTicks, _ticks, other._ticks);
            if (cmp == 0)
                cmp = CompareSignedSubTicks(this, other);
            if (agreed is null)
                agreed = cmp;
            else if (agreed.Value != cmp)
            {
                result = 0;
                return false;
            }
        }
        result = agreed ?? 0;
        return true;
    }

    private static Int128 AddMonthsFromRef(int refYear, int refMonth, long months)
    {
        Int128 total = (Int128)refYear * 12 + (refMonth - 1) + months;
        Int128 newAstroYear = total >= 0 ? total / 12 : (total - 11) / 12;
        int newMonth = (int)(total - newAstroYear * 12) + 1;
        return XsdTemporalValue.ProlepticDaysFromEpoch((long)newAstroYear, newMonth, 1);
    }

    private static int CompareSum(Int128 dMonthTicks, Int128 leftTicks, Int128 rightTicks)
    {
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

    private static int CompareSignedSubTicks(XsdDuration left, XsdDuration right)
    {
        string lSub = left._subTickDigits ?? string.Empty;
        string rSub = right._subTickDigits ?? string.Empty;
        bool lEmpty = lSub.Length == 0;
        bool rEmpty = rSub.Length == 0;
        if (lEmpty && rEmpty) return 0;
        if (lEmpty) return right._subTickNegative ? 1 : -1;
        if (rEmpty) return left._subTickNegative ? -1 : 1;
        if (left._subTickNegative != right._subTickNegative)
            return left._subTickNegative ? -1 : 1;
        int cmp = string.CompareOrdinal(lSub, rSub);
        return left._subTickNegative ? -cmp : cmp;
    }

    public bool Equals(XsdDuration other) => TryCompareTo(other, out int cmp) && cmp == 0;

    public override bool Equals(object? obj) => obj is XsdDuration other && Equals(other);

    public override int GetHashCode()
    {
        // Hash the exact value at reference date 1696-09-01 using Euclidean day/tick normalization
        // (remTicks in [0, TicksPerDay)). Any two durations with Equals == true agree on all 4 reference
        // dates and therefore agree identically at 1696-09-01 (covering P1Y365D == P2Y, -P1Y365D == -P2Y,
        // P400Y == P146097D, etc.).
        Int128 dayShift = _ticks / TimeSpan.TicksPerDay;
        long remTicks = (long)(_ticks % TimeSpan.TicksPerDay);
        if (remTicks < 0)
        {
            dayShift--;
            remTicks += TimeSpan.TicksPerDay;
        }
        Int128 refDays = AddMonthsFromRef(1696, 9, _months) + dayShift;
        string sub = _subTickDigits ?? string.Empty;
        bool subNeg = sub.Length > 0 && _subTickNegative;
        return HashCode.Combine(refDays, remTicks, subNeg, StringComparer.Ordinal.GetHashCode(sub));
    }
}

internal readonly struct DatatypeValue
{
    internal DatatypeValueTag Tag { get; }
    internal string? StringValue { get; }
    internal string? NamespaceUri { get; }
    internal bool BoolValue { get; }
    internal ExactDecimal DecimalValue { get; }
    internal double FloatValue { get; }
    internal XsdTemporalValue DateTimeValue { get; }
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
        XsdTemporalValue dtVal = default,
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

    internal static DatatypeValue ForDateTime(XsdTemporalValue value) =>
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
    internal const int MaxIntegerLexicalLength = 65_536;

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
        try
        {
            return XmlSchemaRegex.Compile(xsdPattern, options.MaxRegexPatternLength, options.RegexMatchTimeout);
        }
        catch (XmlSchemaException ex)
        {
            RelaxNgErrorCode code = ex.ErrorCode == XmlSchemaErrorCode.LimitExceeded
                ? RelaxNgErrorCode.LimitExceeded
                : RelaxNgErrorCode.SchemaCompileError;
            throw new RelaxNgException(ex.Message, code, options.BaseUri, line, column, ex);
        }
    }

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
                if (!IsValidLanguage(normalized))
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
                return TryParseGYearMonth(normalized, out value);
            case BuiltInDatatypeKind.XsdGYear:
                return TryParseGYear(normalized, out value);
            case BuiltInDatatypeKind.XsdGMonthDay:
                return TryParseGMonthDay(normalized, out value);
            case BuiltInDatatypeKind.XsdGDay:
                return TryParseGDay(normalized, out value);
            case BuiltInDatatypeKind.XsdGMonth:
                return TryParseGMonth(normalized, out value);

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

        ReadOnlySpan<char> span = normalized.AsSpan();
        int count = 0;
        foreach (Range range in span.Split(' '))
        {
            ReadOnlySpan<char> token = span[range];
            if (token.IsEmpty)
                continue;
            bool ok = isNcName ? RelaxNgXmlTextHelpers.IsValidNcName(token) : RelaxNgXmlTextHelpers.IsValidNmToken(token);
            if (!ok)
                return false;
            count++;
        }

        string[] parts = new string[count];
        int idx = 0;
        foreach (Range range in span.Split(' '))
        {
            ReadOnlySpan<char> token = span[range];
            if (token.IsEmpty)
                continue;
            parts[idx++] = new string(token);
        }

        value = DatatypeValue.ForList(parts);
        return true;
    }

    private static bool TryParseInteger(BuiltInDatatypeKind kind, string normalized, out DatatypeValue value)
    {
        value = default;
        if (normalized.Length == 0 || normalized.Length > MaxIntegerLexicalLength)
            return false;

        ReadOnlySpan<char> digits = normalized.AsSpan();
        bool negative = false;
        if (digits[0] == '-')
        {
            negative = true;
            digits = digits[1..];
        }
        else if (digits[0] == '+')
        {
            digits = digits[1..];
        }

        if (digits.IsEmpty)
            return false;

        for (int i = 0; i < digits.Length; i++)
        {
            if (digits[i] is < '0' or > '9')
                return false;
        }

        ReadOnlySpan<char> sig = digits.TrimStart('0');
        if (sig.IsEmpty)
        {
            if (kind is BuiltInDatatypeKind.XsdNegativeInteger or BuiltInDatatypeKind.XsdPositiveInteger)
                return false;
            value = DatatypeValue.ForDecimal(new ExactDecimal(BigInteger.Zero, 0));
            return true;
        }

        switch (kind)
        {
            case BuiltInDatatypeKind.XsdLong:
            case BuiltInDatatypeKind.XsdInt:
            case BuiltInDatatypeKind.XsdShort:
            case BuiltInDatatypeKind.XsdByte:
            {
                if (sig.Length > 20)
                    return false;

                long signedVal;
                if (negative)
                {
                    StackBuffer32<char> signedBufStorage = default;
                    Span<char> signedBuf = signedBufStorage.AsSpan(sig.Length + 1);
                    signedBuf[0] = '-';
                    sig.CopyTo(signedBuf[1..]);
                    if (!long.TryParse(signedBuf, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out signedVal))
                        return false;
                }
                else
                {
                    if (!long.TryParse(sig, NumberStyles.None, CultureInfo.InvariantCulture, out signedVal))
                        return false;
                }

                bool inSignedRange = kind switch
                {
                    BuiltInDatatypeKind.XsdLong => true,
                    BuiltInDatatypeKind.XsdInt => signedVal is >= int.MinValue and <= int.MaxValue,
                    BuiltInDatatypeKind.XsdShort => signedVal is >= short.MinValue and <= short.MaxValue,
                    BuiltInDatatypeKind.XsdByte => signedVal is >= sbyte.MinValue and <= sbyte.MaxValue,
                    _ => false,
                };
                if (!inSignedRange)
                    return false;

                value = DatatypeValue.ForDecimal(new ExactDecimal(new BigInteger(signedVal), 0));
                return true;
            }

            case BuiltInDatatypeKind.XsdUnsignedLong:
            case BuiltInDatatypeKind.XsdUnsignedInt:
            case BuiltInDatatypeKind.XsdUnsignedShort:
            case BuiltInDatatypeKind.XsdUnsignedByte:
            {
                if (negative || sig.Length > 20)
                    return false;

                if (!ulong.TryParse(sig, NumberStyles.None, CultureInfo.InvariantCulture, out ulong unsignedVal))
                    return false;

                bool inUnsignedRange = kind switch
                {
                    BuiltInDatatypeKind.XsdUnsignedLong => true,
                    BuiltInDatatypeKind.XsdUnsignedInt => unsignedVal <= uint.MaxValue,
                    BuiltInDatatypeKind.XsdUnsignedShort => unsignedVal <= ushort.MaxValue,
                    BuiltInDatatypeKind.XsdUnsignedByte => unsignedVal <= byte.MaxValue,
                    _ => false,
                };
                if (!inUnsignedRange)
                    return false;

                value = DatatypeValue.ForDecimal(new ExactDecimal(new BigInteger(unsignedVal), 0));
                return true;
            }

            case BuiltInDatatypeKind.XsdInteger:
            case BuiltInDatatypeKind.XsdNonPositiveInteger:
            case BuiltInDatatypeKind.XsdNegativeInteger:
            case BuiltInDatatypeKind.XsdNonNegativeInteger:
            case BuiltInDatatypeKind.XsdPositiveInteger:
            {
                if (kind is BuiltInDatatypeKind.XsdNonPositiveInteger or BuiltInDatatypeKind.XsdNegativeInteger && !negative)
                    return false;
                if (kind is BuiltInDatatypeKind.XsdNonNegativeInteger or BuiltInDatatypeKind.XsdPositiveInteger && negative)
                    return false;
                if (sig.Length > ExactDecimal.MaxDigits)
                    return false;

                if (!BigInteger.TryParse(sig, NumberStyles.None, CultureInfo.InvariantCulture, out BigInteger mag))
                    return false;

                BigInteger bi = negative ? -mag : mag;
                value = DatatypeValue.ForDecimal(new ExactDecimal(bi, 0));
                return true;
            }

            default:
                return false;
        }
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

    private static bool IsValidLanguage(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty)
            return false;

        int i = 0;
        int segLen = 0;
        while (i < s.Length && char.IsAsciiLetter(s[i]))
        {
            segLen++;
            if (segLen > 8)
                return false;
            i++;
        }
        if (segLen == 0)
            return false;

        while (i < s.Length)
        {
            if (s[i++] != '-')
                return false;
            segLen = 0;
            while (i < s.Length && char.IsAsciiLetterOrDigit(s[i]))
            {
                segLen++;
                if (segLen > 8)
                    return false;
                i++;
            }
            if (segLen == 0)
                return false;
        }

        return true;
    }

    private static bool TryParseDateTime(string normalized, out DatatypeValue value)
    {
        value = default;
        ReadOnlySpan<char> s = normalized.AsSpan();
        if (!XmlSchemaTemporal.TryParseDatePart(s, out int y, out int mo, out int d, out int pos) ||
            pos >= s.Length ||
            s[pos] != 'T')
        {
            return false;
        }
        pos++;
        if (!TryParseTimePart(s, ref pos, out int hour, out int minute, out int second, out long fracTicks, out string subTickDigits, out bool is24) ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporal(y, mo, d, hour, minute, second, fracTicks, subTickDigits, is24, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseDate(string normalized, out DatatypeValue value)
    {
        value = default;
        if (!XmlSchemaTemporal.TryParseDatePart(normalized, out int y, out int mo, out int d, out int consumed) ||
            !XmlSchemaTemporal.TryParseTimezone(normalized.AsSpan(consumed), out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporal(y, mo, d, 0, 0, 0, 0, string.Empty, is24: false, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseTime(string normalized, out DatatypeValue value)
    {
        value = default;
        ReadOnlySpan<char> s = normalized.AsSpan();
        int pos = 0;
        if (!TryParseTimePart(s, ref pos, out int hour, out int minute, out int second, out long fracTicks, out string subTickDigits, out _) ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        // Per XSD 1.0 §3.2.8, 24:00:00 equals 00:00:00 for xs:time (no day rollover), anchored on 1972-12-31.
        if (!TryBuildTemporal(1972, 12, 31, hour, minute, second, fracTicks, subTickDigits, is24: false, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseTimePart(ReadOnlySpan<char> s, ref int pos, out int hour, out int minute, out int second, out long fracTicks, out string subTickDigits, out bool is24)
    {
        hour = minute = second = 0;
        fracTicks = 0;
        subTickDigits = string.Empty;
        is24 = false;
        if (!TryParseTwoDigits(s, ref pos, out hour))
            return false;
        if (pos >= s.Length || s[pos++] != ':')
            return false;
        if (!TryParseTwoDigits(s, ref pos, out minute) || minute > 59)
            return false;
        if (pos >= s.Length || s[pos++] != ':')
            return false;
        if (!TryParseTwoDigits(s, ref pos, out second) || second > 59)
            return false;

        if (pos < s.Length && s[pos] == '.')
        {
            pos++;
            int fracStart = pos;
            while (pos < s.Length && char.IsAsciiDigit(s[pos]))
                pos++;
            int fracLen = pos - fracStart;
            if (fracLen == 0)
                return false;
            long scale = 1_000_000;
            for (int i = 0; i < Math.Min(fracLen, 7); i++)
            {
                fracTicks += (s[fracStart + i] - '0') * scale;
                scale /= 10;
            }
            if (hour == 24)
            {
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

    private static bool TryParseGYearMonth(ReadOnlySpan<char> s, out DatatypeValue value)
    {
        value = default;
        int pos = 0;
        if (!TryParseXsdYearBig(s, ref pos, out BigInteger year) ||
            pos >= s.Length || s[pos++] != '-' ||
            !TryParseTwoDigits(s, ref pos, out int month) || month is < 1 or > 12 ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporalBigYear(year, month, 1, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseGYear(ReadOnlySpan<char> s, out DatatypeValue value)
    {
        value = default;
        int pos = 0;
        if (!TryParseXsdYearBig(s, ref pos, out BigInteger year) ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporalBigYear(year, 1, 1, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseGMonthDay(ReadOnlySpan<char> s, out DatatypeValue value)
    {
        value = default;
        if (s.Length < 7 || s[0] != '-' || s[1] != '-')
            return false;
        int pos = 2;
        if (!TryParseTwoDigits(s, ref pos, out int month) || month is < 1 or > 12 ||
            pos >= s.Length || s[pos++] != '-' ||
            !TryParseTwoDigits(s, ref pos, out int day) || day < 1 || day > DateTime.DaysInMonth(1972, month) ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporal(1972, month, day, 0, 0, 0, 0, string.Empty, is24: false, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseGDay(ReadOnlySpan<char> s, out DatatypeValue value)
    {
        value = default;
        if (s.Length < 5 || s[0] != '-' || s[1] != '-' || s[2] != '-')
            return false;
        int pos = 3;
        if (!TryParseTwoDigits(s, ref pos, out int day) || day is < 1 or > 31 ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporal(1972, 12, day, 0, 0, 0, 0, string.Empty, is24: false, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryParseGMonth(ReadOnlySpan<char> s, out DatatypeValue value)
    {
        value = default;
        if (s.Length < 4 || s[0] != '-' || s[1] != '-')
            return false;
        int pos = 2;
        if (!TryParseTwoDigits(s, ref pos, out int month) || month is < 1 or > 12 ||
            !XmlSchemaTemporal.TryParseTimezone(s[pos..], out TimeSpan? tz))
        {
            return false;
        }
        if (!TryBuildTemporal(1972, month, 1, 0, 0, 0, 0, string.Empty, is24: false, tz, out XsdTemporalValue temporal))
            return false;
        value = DatatypeValue.ForDateTime(temporal);
        return true;
    }

    private static bool TryBuildTemporal(
        int year, int month, int day, int hour, int minute, int second, long fracTicks,
        string subTickDigits, bool is24, TimeSpan? tz, out XsdTemporalValue temporal)
    {
        Int128 days;
        if (year is >= 1 and <= 9999)
        {
            days = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).Ticks / TimeSpan.TicksPerDay;
        }
        else
        {
            long astroYear = year < 0 ? (long)year + 1 : year;
            days = XsdTemporalValue.ProlepticDaysFromEpoch(astroYear, month, day);
        }

        if (is24)
            days++;

        try
        {
            long timeTicks = ((hour * 3600L + minute * 60L + second) * TimeSpan.TicksPerSecond) + fracTicks;
            long tzOffsetTicks = tz?.Ticks ?? 0L;
            Int128 utcTicks = checked(days * TimeSpan.TicksPerDay + timeTicks - tzOffsetTicks);
            temporal = new XsdTemporalValue(utcTicks, subTickDigits, tz.HasValue);
            return true;
        }
        catch (OverflowException)
        {
            temporal = default;
            return false;
        }
    }

    private static bool TryBuildTemporalBigYear(BigInteger year, int month, int day, TimeSpan? tz, out XsdTemporalValue temporal)
    {
        if (year >= int.MinValue + 1 && year <= int.MaxValue)
            return TryBuildTemporal((int)year, month, day, 0, 0, 0, 0, string.Empty, is24: false, tz, out temporal);

        try
        {
            BigInteger astroYear = year < 0 ? year + 1 : year;
            BigInteger days = XsdTemporalValue.ProlepticDaysFromEpochBig(astroYear, month, day);
            BigInteger utcBig = days * TimeSpan.TicksPerDay - (tz?.Ticks ?? 0L);
            if (utcBig < (BigInteger)Int128.MinValue || utcBig > (BigInteger)Int128.MaxValue)
            {
                temporal = default;
                return false;
            }
            temporal = new XsdTemporalValue((Int128)utcBig, string.Empty, tz.HasValue);
            return true;
        }
        catch (OverflowException)
        {
            temporal = default;
            return false;
        }
    }

    private static bool TryParseXsdYearBig(ReadOnlySpan<char> s, ref int pos, out BigInteger year)
    {
        year = BigInteger.Zero;
        bool negative = false;
        if (pos < s.Length && s[pos] == '-')
        {
            negative = true;
            pos++;
        }
        int start = pos;
        while (pos < s.Length && char.IsAsciiDigit(s[pos]))
            pos++;
        int digits = pos - start;
        if (digits < 4)
            return false;
        if (digits == 4 && s[start] == '0' && s[start + 1] == '0' && s[start + 2] == '0' && s[start + 3] == '0')
            return false;
        if (digits > 4 && s[start] == '0')
            return false;
        if (digits > 25) // ~5e23 years max in Int128 ticks
            return false;
        if (!BigInteger.TryParse(s.Slice(start, digits), NumberStyles.None, CultureInfo.InvariantCulture, out BigInteger mag) || mag.IsZero)
            return false;
        year = negative ? -mag : mag;
        return true;
    }

    private static bool TryParseTwoDigits(ReadOnlySpan<char> s, ref int pos, out int value)
    {
        value = 0;
        if (pos + 2 > s.Length)
            return false;
        uint d0 = (uint)(s[pos] - '0');
        uint d1 = (uint)(s[pos + 1] - '0');
        if (d0 > 9 || d1 > 9)
            return false;
        pos += 2;
        value = (int)(d0 * 10 + d1);
        return true;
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
        // Strip XML whitespace per XSD §3.2.16 without allocating an intermediate string
        char[]? rented = normalized.Length > 256 ? ArrayPool<char>.Shared.Rent(normalized.Length) : null;
        try
        {
            StackBuffer256<char> scratchStorage = default;
            Span<char> scratch = rented is not null ? rented.AsSpan(0, normalized.Length) : scratchStorage.AsSpan();
            int compactLen = XmlWhitespace.Remove(normalized.AsSpan(), scratch);
            if (compactLen == 0)
            {
                value = DatatypeValue.ForBinary([]);
                return true;
            }
            ReadOnlySpan<char> compact = scratch[..compactLen];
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
            if (!Convert.TryFromBase64Chars(compact, buf, out int written))
                return false;
            value = DatatypeValue.ForBinary(written == buf.Length ? buf : buf[..written]);
            return true;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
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
