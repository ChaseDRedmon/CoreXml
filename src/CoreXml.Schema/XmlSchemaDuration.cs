using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Schema;

/// <summary>
/// W3C XSD 1.0 <c>xs:duration</c> value supporting overflow-safe <see cref="Int128"/> arithmetic,
/// arbitrary fractional second precision, 4-reference-date partial ordering per XML Schema Part 2 §3.2.6.2,
/// and consistent <see cref="Equals(XmlSchemaDuration)"/> / <see cref="GetHashCode"/> semantics.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlSchemaDuration : IEquatable<XmlSchemaDuration>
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
    private readonly string? _subTickDigits;
    private readonly bool _subTickNegative;

    private XmlSchemaDuration(long months, Int128 ticks, string subTickDigits, bool subTickNegative)
    {
        _months = months;
        _ticks = ticks;
        _subTickDigits = subTickDigits;
        _subTickNegative = subTickDigits.Length > 0 && subTickNegative;
    }

    /// <summary>Gets the total signed month component (<c>years * 12 + months</c>).</summary>
    public long Months => _months;

    /// <summary>Gets the signed fixed-length component expressed in 100-nanosecond ticks.</summary>
    public Int128 Ticks => _ticks;

    /// <summary>Parses a W3C XSD 1.0 <c>xs:duration</c> lexical value from UTF-16 characters.</summary>
    public static bool TryParse(ReadOnlySpan<char> lexical, out XmlSchemaDuration value)
    {
        value = default;
        if (lexical.IsEmpty)
            return false;

        int pos = 0;
        bool negative = false;
        if (lexical[pos] == '-')
        {
            negative = true;
            pos++;
        }

        if (pos >= lexical.Length || lexical[pos++] != 'P')
            return false;
        if (pos >= lexical.Length)
            return false;

        bool inTime = false;
        bool anyComponent = false;
        int stage = 0; // 1=Y,2=M,3=D,4=H,5=Min,6=S
        Int128 years = 0, months = 0, days = 0, hours = 0, minutes = 0;
        Int128 secTicks = 0;
        string subTickDigits = string.Empty;

        try
        {
            while (pos < lexical.Length)
            {
                if (lexical[pos] == 'T')
                {
                    if (inTime || pos + 1 >= lexical.Length)
                        return false;
                    inTime = true;
                    pos++;
                    continue;
                }

                int numStart = pos;
                while (pos < lexical.Length && lexical[pos] is >= '0' and <= '9')
                    pos++;
                int intLen = pos - numStart;
                if (intLen == 0)
                    return false;

                long fracTicks = 0;
                string compSubTick = string.Empty;
                bool hasFrac = false;
                if (pos < lexical.Length && lexical[pos] == '.')
                {
                    hasFrac = true;
                    pos++;
                    int fracStart = pos;
                    while (pos < lexical.Length && lexical[pos] is >= '0' and <= '9')
                        pos++;
                    int fracLen = pos - fracStart;
                    if (fracLen == 0)
                        return false;

                    long scale = 1_000_000;
                    for (int k = 0; k < Math.Min(fracLen, 7); k++)
                    {
                        fracTicks += (lexical[fracStart + k] - '0') * scale;
                        scale /= 10;
                    }

                    if (fracLen > 7)
                    {
                        ReadOnlySpan<char> sub = lexical.Slice(fracStart + 7, fracLen - 7).TrimEnd('0');
                        if (!sub.IsEmpty)
                            compSubTick = sub.ToString();
                    }
                }

                if (pos >= lexical.Length)
                    return false;
                char designator = lexical[pos++];
                ReadOnlySpan<char> sigInt = lexical.Slice(numStart, intLen).TrimStart('0');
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

                anyComponent = true;
            }

            if (!anyComponent)
                return false;

            Int128 totalMonths = checked(years * 12 + months);
            if (totalMonths > long.MaxValue)
                return false;

            Int128 totalTicks = checked(
                days * TimeSpan.TicksPerDay +
                hours * TimeSpan.TicksPerHour +
                minutes * TimeSpan.TicksPerMinute +
                secTicks);
            long signedMonths = negative ? -(long)totalMonths : (long)totalMonths;
            Int128 signedTicks = negative ? checked(-totalTicks) : totalTicks;
            value = new XmlSchemaDuration(signedMonths, signedTicks, subTickDigits, negative);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>Parses a W3C XSD 1.0 <c>xs:duration</c> lexical value from UTF-8 bytes.</summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Lexical, out XmlSchemaDuration value)
    {
        if (utf8Lexical.IsEmpty)
        {
            value = default;
            return false;
        }

        char[]? rented = utf8Lexical.Length > 128 ? ArrayPool<char>.Shared.Rent(utf8Lexical.Length) : null;
        StackBuffer128<char> charsStorage = default;
        Span<char> chars = rented is not null ? rented.AsSpan(0, utf8Lexical.Length) : charsStorage.AsSpan(utf8Lexical.Length);
        try
        {
            if (Ascii.ToUtf16(utf8Lexical, chars, out _) != OperationStatus.Done)
            {
                value = default;
                return false;
            }

            return TryParse(chars, out value);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>
    /// Compares this duration with <paramref name="other"/> using the W3C XML Schema Part 2 §3.2.6.2
    /// 4-reference-date partial order. Returns <see langword="null"/> when the two durations are indeterminate.
    /// </summary>
    public int? ComparePartialTo(XmlSchemaDuration other)
    {
        if (_months == other._months)
        {
            int tickCmp = _ticks.CompareTo(other._ticks);
            return tickCmp != 0 ? tickCmp : CompareSignedSubTicks(this, other);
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
                return null;
        }

        return agreed;
    }

    /// <inheritdoc />
    public bool Equals(XmlSchemaDuration other) => ComparePartialTo(other) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XmlSchemaDuration other && Equals(other);

    /// <inheritdoc />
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

    /// <summary>Determines whether two <see cref="XmlSchemaDuration"/> values are equal in the XSD 1.0 value space.</summary>
    public static bool operator ==(XmlSchemaDuration left, XmlSchemaDuration right) => left.Equals(right);

    /// <summary>Determines whether two <see cref="XmlSchemaDuration"/> values are not equal in the XSD 1.0 value space.</summary>
    public static bool operator !=(XmlSchemaDuration left, XmlSchemaDuration right) => !left.Equals(right);

    private static Int128 AddMonthsFromRef(int refYear, int refMonth, long months)
    {
        Int128 total = (Int128)refYear * 12 + (refMonth - 1) + months;
        Int128 newAstroYear = total >= 0 ? total / 12 : (total - 11) / 12;
        int newMonth = (int)(total - newAstroYear * 12) + 1;
        return ProlepticDaysFromEpoch((long)newAstroYear, newMonth, 1);
    }

    private static Int128 ProlepticDaysFromEpoch(long y, int m, int d)
    {
        if (m <= 2) { y--; m += 12; }
        Int128 y128 = y;
        Int128 era = y128 >= 0 ? y128 / 400 : (y128 - 399) / 400;
        Int128 yoe = y128 - era * 400;
        Int128 doy = (153 * (m - 3) + 2) / 5 + d - 1;
        Int128 doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return (era * 146097 + doe) - 306;
    }

    private static int CompareSum(Int128 dMonthTicks, Int128 leftTicks, Int128 rightTicks)
    {
        // Computes sign(dMonthTicks + leftTicks - rightTicks) without overflow for durations bounded by long months.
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

    private static int CompareSignedSubTicks(XmlSchemaDuration left, XmlSchemaDuration right)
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
}
