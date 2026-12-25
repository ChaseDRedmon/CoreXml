using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.Media.Dash;

/// <summary>
/// Exact rational ISO 8601 duration in seconds backed by <see cref="Int128"/> numerator and denominator.
/// Preserves sub-100ns precision (nanoseconds, picoseconds, arbitrary fractional digits) without <see cref="TimeSpan"/> rounding or overflow.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct DashDuration : IEquatable<DashDuration>, IComparable<DashDuration>
{
    /// <summary>Zero duration (<c>PT0S</c>).</summary>
    public static DashDuration Zero => new(0, 1);

    /// <summary>Gets the reduced numerator in seconds.</summary>
    public Int128 SecondsNumerator { get; }

    /// <summary>Gets the strictly positive reduced denominator in seconds.</summary>
    public Int128 SecondsDenominator { get; }

    /// <summary>Gets whether this duration is negative.</summary>
    public bool IsNegative => SecondsNumerator < 0;

    /// <summary>Gets whether this duration equals zero.</summary>
    public bool IsZero => SecondsNumerator == 0;

    /// <summary>Initializes a default zero duration.</summary>
    public DashDuration()
    {
        SecondsNumerator = 0;
        SecondsDenominator = 1;
    }

    private DashDuration(Int128 numerator, Int128 denominator)
    {
        SecondsNumerator = numerator;
        SecondsDenominator = denominator == 0 ? 1 : denominator;
    }

    /// <summary>Creates a normalized exact rational duration in seconds.</summary>
    public static DashDuration FromRational(Int128 secondsNumerator, Int128 secondsDenominator)
    {
        if (secondsDenominator == 0)
            throw new DashException("DASH_DIVIDE_BY_ZERO", "Duration denominator cannot be zero.");
        if (secondsNumerator == 0)
            return Zero;
        checked
        {
            if (secondsDenominator < 0)
            {
                secondsNumerator = -secondsNumerator;
                secondsDenominator = -secondsDenominator;
            }
            Int128 g = Gcd(secondsNumerator, secondsDenominator);
            return new DashDuration(secondsNumerator / g, secondsDenominator / g);
        }
    }

    /// <summary>Creates an exact duration from whole seconds.</summary>
    public static DashDuration FromSeconds(long seconds) => new(seconds, 1);

    /// <summary>Creates an exact duration from nanoseconds.</summary>
    public static DashDuration FromNanoseconds(Int128 nanoseconds) => FromRational(nanoseconds, 1_000_000_000);

    /// <summary>Creates an exact duration from picoseconds.</summary>
    public static DashDuration FromPicoseconds(Int128 picoseconds) => FromRational(picoseconds, 1_000_000_000_000);

    /// <summary>Parses an ISO 8601 duration (<c>[-]P[nW][nD][T[nH][nM][n[.f]S]]</c>) with exact sub-100ns precision.</summary>
    public static DashDuration Parse(ReadOnlySpan<char> value)
    {
        if (!TryParseCore(value, out DashDuration result, out string? code, out string? msg))
            throw new DashException(code!, msg!);
        return result;
    }

    /// <summary>Attempts to parse an ISO 8601 duration with exact sub-100ns precision.</summary>
    public static bool TryParse(ReadOnlySpan<char> value, out DashDuration duration) =>
        TryParseCore(value, out duration, out _, out _);

    /// <summary>Converts to an exact integer nanosecond count when representable without rounding.</summary>
    public bool TryToExactNanoseconds(out Int128 nanoseconds)
    {
        checked
        {
            Int128 den = SecondsDenominator == 0 ? 1 : SecondsDenominator;
            Int128 scaled = SecondsNumerator * 1_000_000_000;
            if (scaled % den == 0)
            {
                nanoseconds = scaled / den;
                return true;
            }
            nanoseconds = 0;
            return false;
        }
    }

    /// <summary>Converts to <see cref="TimeSpan"/> by truncating toward zero to 100ns ticks; throws on overflow.</summary>
    public TimeSpan ToTimeSpanTruncated()
    {
        checked
        {
            Int128 den = SecondsDenominator == 0 ? 1 : SecondsDenominator;
            Int128 ticks = (SecondsNumerator * TimeSpan.TicksPerSecond) / den;
            if (ticks < long.MinValue || ticks > long.MaxValue)
                throw new OverflowException("DASH duration exceeds TimeSpan range.");
            return TimeSpan.FromTicks((long)ticks);
        }
    }

    /// <summary>Formats this duration losslessly as an ISO 8601 string (up to <paramref name="maxFractionDigits"/> when repeating).</summary>
    public string ToIso8601String(int maxFractionDigits = 28)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxFractionDigits);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxFractionDigits, 38);

        if (SecondsNumerator == 0)
            return "PT0S";

        var sb = new StringBuilder(32);
        UInt128 num = AbsToUInt128(SecondsNumerator);
        UInt128 den = AbsToUInt128(SecondsDenominator == 0 ? 1 : SecondsDenominator);
        if (SecondsNumerator < 0)
            sb.Append('-');

        sb.Append('P');
        UInt128 totalWholeSeconds = num / den;
        UInt128 rem = num % den;

        UInt128 days = totalWholeSeconds / 86400;
        totalWholeSeconds %= 86400;
        if (days > 0)
        {
            sb.Append(days.ToString(CultureInfo.InvariantCulture));
            sb.Append('D');
        }

        if (totalWholeSeconds > 0 || rem != 0 || days == 0)
        {
            sb.Append('T');
            UInt128 hours = totalWholeSeconds / 3600;
            totalWholeSeconds %= 3600;
            UInt128 minutes = totalWholeSeconds / 60;
            UInt128 seconds = totalWholeSeconds % 60;

            if (hours > 0)
            {
                sb.Append(hours.ToString(CultureInfo.InvariantCulture));
                sb.Append('H');
            }
            if (minutes > 0)
            {
                sb.Append(minutes.ToString(CultureInfo.InvariantCulture));
                sb.Append('M');
            }
            if (seconds > 0 || rem != 0 || (hours == 0 && minutes == 0))
            {
                sb.Append(seconds.ToString(CultureInfo.InvariantCulture));
                if (rem != 0 && maxFractionDigits > 0)
                {
                    sb.Append('.');
                    int fracStart = sb.Length;
                    for (int i = 0; i < maxFractionDigits && rem != 0; i++)
                    {
                        rem *= 10;
                        UInt128 digit = rem / den;
                        rem %= den;
                        sb.Append((char)('0' + (int)digit));
                    }
                    while (sb.Length > fracStart && sb[^1] == '0')
                        sb.Length--;
                    if (sb.Length == fracStart)
                        sb.Length--;
                }
                sb.Append('S');
            }
        }

        return sb.ToString();
    }

    /// <summary>Adds two durations exactly.</summary>
    public static DashDuration operator +(DashDuration left, DashDuration right)
    {
        checked
        {
            Int128 ld = left.SecondsDenominator == 0 ? 1 : left.SecondsDenominator;
            Int128 rd = right.SecondsDenominator == 0 ? 1 : right.SecondsDenominator;
            Int128 g = Gcd(ld, rd);
            return FromRational(left.SecondsNumerator * (rd / g) + right.SecondsNumerator * (ld / g), (ld / g) * rd);
        }
    }

    /// <summary>Subtracts two durations exactly.</summary>
    public static DashDuration operator -(DashDuration left, DashDuration right) => left + (-right);

    /// <summary>Negates a duration.</summary>
    public static DashDuration operator -(DashDuration value) =>
        new(checked(-value.SecondsNumerator), value.SecondsDenominator == 0 ? 1 : value.SecondsDenominator);

    /// <summary>Multiplies a duration by an exact integer.</summary>
    public static DashDuration operator *(DashDuration left, long right)
    {
        checked
        {
            return FromRational(left.SecondsNumerator * right, left.SecondsDenominator == 0 ? 1 : left.SecondsDenominator);
        }
    }

    /// <summary>Divides a duration by a non-zero integer.</summary>
    public static DashDuration operator /(DashDuration left, long right)
    {
        checked
        {
            if (right == 0)
                throw new DivideByZeroException("Cannot divide duration by zero.");
            return FromRational(left.SecondsNumerator, (left.SecondsDenominator == 0 ? 1 : left.SecondsDenominator) * right);
        }
    }

    /// <inheritdoc/>
    public int CompareTo(DashDuration other)
    {
        Int128 ld = SecondsDenominator == 0 ? 1 : SecondsDenominator;
        Int128 rd = other.SecondsDenominator == 0 ? 1 : other.SecondsDenominator;
        int signL = SecondsNumerator.CompareTo(0);
        int signR = other.SecondsNumerator.CompareTo(0);
        if (signL != signR)
            return signL.CompareTo(signR);
        if (signL == 0)
            return 0;

        int mag = ComparePositiveRationals(AbsToUInt128(SecondsNumerator), AbsToUInt128(ld), AbsToUInt128(other.SecondsNumerator), AbsToUInt128(rd));
        return signL > 0 ? mag : -mag;
    }

    private static UInt128 AbsToUInt128(Int128 v) =>
        v < 0 ? unchecked((UInt128)(-(v + 1)) + 1) : (UInt128)v;

    private static int ComparePositiveRationals(UInt128 a, UInt128 b, UInt128 c, UInt128 d)
    {
        while (true)
        {
            UInt128 q1 = a / b;
            UInt128 q2 = c / d;
            if (q1 != q2)
                return q1.CompareTo(q2);
            UInt128 r1 = a % b;
            UInt128 r2 = c % d;
            if (r1 == 0 && r2 == 0)
                return 0;
            if (r1 == 0)
                return -1;
            if (r2 == 0)
                return 1;
            (a, b, c, d) = (d, r2, b, r1);
        }
    }

    /// <inheritdoc/>
    public bool Equals(DashDuration other) =>
        SecondsNumerator == other.SecondsNumerator &&
        (SecondsDenominator == 0 ? (Int128)1 : SecondsDenominator) == (other.SecondsDenominator == 0 ? (Int128)1 : other.SecondsDenominator);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is DashDuration other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(SecondsNumerator, SecondsDenominator == 0 ? (Int128)1 : SecondsDenominator);

    /// <inheritdoc/>
    public override string ToString() => ToIso8601String();

    /// <summary>Equality operator.</summary>
    public static bool operator ==(DashDuration left, DashDuration right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(DashDuration left, DashDuration right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(DashDuration left, DashDuration right) => left.CompareTo(right) < 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(DashDuration left, DashDuration right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(DashDuration left, DashDuration right) => left.CompareTo(right) > 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(DashDuration left, DashDuration right) => left.CompareTo(right) >= 0;

    internal static Int128 Gcd(Int128 a, Int128 b)
    {
        UInt128 ua = AbsToUInt128(a);
        UInt128 ub = AbsToUInt128(b);
        while (ub != 0)
        {
            UInt128 t = ua % ub;
            ua = ub;
            ub = t;
        }
        return ua == 0 ? 1 : checked((Int128)ua);
    }

    private static bool TryParseCore(ReadOnlySpan<char> value, out DashDuration result, out string? code, out string? message)
    {
        result = Zero;
        code = null;
        message = null;

        ReadOnlySpan<char> s = value.Trim();
        if (s.IsEmpty)
        {
            code = "DASH_EMPTY_DURATION";
            message = "ISO 8601 duration cannot be empty.";
            return false;
        }

        int i = 0;
        bool negative = false;
        if (s[i] == '-')
        {
            negative = true;
            i++;
        }

        if (i >= s.Length || s[i] != 'P')
        {
            code = "DASH_INVALID_DURATION";
            message = $"ISO 8601 duration '{s.ToString()}' must begin with 'P'.";
            return false;
        }
        i++;

        try
        {
            bool inTime = false;
            bool sawComponent = false;
            bool seenW = false, seenD = false, seenH = false, seenM = false, seenS = false;
            Int128 wholeSeconds = 0;
            Int128 fracNum = 0;
            Int128 fracDen = 1;

            while (i < s.Length)
            {
                if (s[i] == 'T')
                {
                    if (inTime || i + 1 >= s.Length)
                    {
                        code = "DASH_INVALID_DURATION";
                        message = $"Invalid 'T' separator in ISO 8601 duration '{s.ToString()}'.";
                        return false;
                    }
                    inTime = true;
                    i++;
                    continue;
                }

                int numStart = i;
                while (i < s.Length && (uint)(s[i] - '0') <= 9)
                    i++;
                if (i == numStart)
                {
                    code = "DASH_INVALID_DURATION";
                    message = $"Expected numeric value in ISO 8601 duration '{s.ToString()}'.";
                    return false;
                }

                Int128 intPart = 0;
                for (int j = numStart; j < i; j++)
                    checked { intPart = intPart * 10 + (s[j] - '0'); }

                bool hasFrac = false;
                Int128 localFracNum = 0;
                Int128 localFracDen = 1;
                if (i < s.Length && s[i] is '.' or ',')
                {
                    hasFrac = true;
                    i++;
                    int fracStart = i;
                    while (i < s.Length && (uint)(s[i] - '0') <= 9)
                    {
                        checked
                        {
                            localFracNum = localFracNum * 10 + (s[i] - '0');
                            localFracDen *= 10;
                        }
                        i++;
                    }
                    if (i == fracStart)
                    {
                        code = "DASH_INVALID_DURATION";
                        message = "Fractional component in ISO 8601 duration must contain digits.";
                        return false;
                    }
                }

                if (i >= s.Length)
                {
                    code = "DASH_INVALID_DURATION";
                    message = "Missing unit designator in ISO 8601 duration.";
                    return false;
                }

                char unit = s[i++];
                sawComponent = true;

                checked
                {
                    if (!inTime)
                    {
                        if (hasFrac)
                        {
                            code = "DASH_INVALID_DURATION";
                            message = "Fractional values are only supported on seconds.";
                            return false;
                        }
                        switch (unit)
                        {
                            case 'W':
                                if (seenW || seenD) { code = "DASH_INVALID_DURATION"; message = "Duplicate or out-of-order 'W' unit in ISO 8601 duration."; return false; }
                                seenW = true;
                                wholeSeconds += intPart * 604_800;
                                break;
                            case 'D':
                                if (seenW || seenD) { code = "DASH_INVALID_DURATION"; message = "Duplicate or out-of-order 'D' unit in ISO 8601 duration."; return false; }
                                seenD = true;
                                wholeSeconds += intPart * 86_400;
                                break;
                            case 'Y':
                            case 'M':
                                code = "DASH_AMBIGUOUS_CALENDAR_UNIT";
                                message = $"Exact rational DashDuration rejects ambiguous calendar unit '{unit}'.";
                                return false;
                            default:
                                code = "DASH_INVALID_DURATION";
                                message = $"Unexpected date unit '{unit}' in ISO 8601 duration.";
                                return false;
                        }
                    }
                    else
                    {
                        switch (unit)
                        {
                            case 'H':
                                if (seenH || seenM || seenS) { code = "DASH_INVALID_DURATION"; message = "Duplicate or out-of-order 'H' unit in ISO 8601 duration."; return false; }
                                if (hasFrac) { code = "DASH_INVALID_DURATION"; message = "Fractional hours are not supported."; return false; }
                                seenH = true;
                                wholeSeconds += intPart * 3_600;
                                break;
                            case 'M':
                                if (seenM || seenS) { code = "DASH_INVALID_DURATION"; message = "Duplicate or out-of-order 'M' unit in ISO 8601 duration."; return false; }
                                if (hasFrac) { code = "DASH_INVALID_DURATION"; message = "Fractional minutes are not supported."; return false; }
                                seenM = true;
                                wholeSeconds += intPart * 60;
                                break;
                            case 'S':
                                if (seenS) { code = "DASH_INVALID_DURATION"; message = "Duplicate 'S' unit in ISO 8601 duration."; return false; }
                                seenS = true;
                                wholeSeconds += intPart;
                                fracNum = localFracNum;
                                fracDen = localFracDen;
                                break;
                            default:
                                code = "DASH_INVALID_DURATION";
                                message = $"Unexpected time unit '{unit}' in ISO 8601 duration.";
                                return false;
                        }
                    }
                }
            }

            if (!sawComponent)
            {
                code = "DASH_INVALID_DURATION";
                message = $"ISO 8601 duration '{s.ToString()}' contains no components.";
                return false;
            }

            checked
            {
                Int128 num = wholeSeconds * fracDen + fracNum;
                if (negative)
                    num = -num;
                result = FromRational(num, fracDen);
                return true;
            }
        }
        catch (OverflowException)
        {
            result = Zero;
            code = "DASH_DURATION_OVERFLOW";
            message = $"ISO 8601 duration '{s.ToString()}' overflows exact rational bounds.";
            return false;
        }
    }
}
