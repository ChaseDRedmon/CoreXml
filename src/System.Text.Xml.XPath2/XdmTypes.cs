using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml.XPath;

namespace System.Text.Xml.XPath2;

/// <summary>Identifies the W3C XDM atomic value type carried by an <see cref="XdmItem"/>.</summary>
public enum XdmAtomicType : byte
{
    /// <summary>W3C <c>xs:untypedAtomic</c>.</summary>
    UntypedAtomic = 1,

    /// <summary>W3C <c>xs:string</c>.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches normative W3C XDM atomic type name xs:string.")]
    String = 2,

    /// <summary>W3C <c>xs:boolean</c>.</summary>
    Boolean = 3,

    /// <summary>W3C <c>xs:decimal</c>.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches normative W3C XDM atomic type name xs:decimal.")]
    Decimal = 4,

    /// <summary>W3C <c>xs:integer</c> (derived from <c>xs:decimal</c>).</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches normative W3C XDM atomic type name xs:integer.")]
    Integer = 5,

    /// <summary>W3C <c>xs:double</c>.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches normative W3C XDM atomic type name xs:double.")]
    Double = 6,

    /// <summary>W3C <c>xs:float</c>.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches normative W3C XDM atomic type name xs:float.")]
    Float = 7,

    /// <summary>W3C <c>xs:date</c>.</summary>
    Date = 8,

    /// <summary>W3C <c>xs:dateTime</c>.</summary>
    DateTime = 9,

    /// <summary>W3C <c>xs:time</c>.</summary>
    Time = 10,

    /// <summary>W3C <c>xs:duration</c>.</summary>
    Duration = 11,

    /// <summary>W3C <c>xs:yearMonthDuration</c> (derived from <c>xs:duration</c>).</summary>
    YearMonthDuration = 12,

    /// <summary>W3C <c>xs:dayTimeDuration</c> (derived from <c>xs:duration</c>).</summary>
    DayTimeDuration = 13,

    /// <summary>W3C <c>xs:QName</c>.</summary>
    QName = 14,

    /// <summary>W3C <c>xs:anyURI</c>.</summary>
    AnyUri = 15,
}

internal static class XdmTemporalHelpers
{
    internal static bool TryParseTimezone(ReadOnlySpan<char> text, out TimeSpan? timezoneOffset)
    {
        timezoneOffset = null;
        if (text.IsEmpty)
            return true;

        if (text.Length == 1 && text[0] == 'Z')
        {
            timezoneOffset = TimeSpan.Zero;
            return true;
        }

        if (text.Length != 6 || (text[0] != '+' && text[0] != '-') || text[3] != ':')
            return false;

        if (!TryParseFixedDigits(text.Slice(1, 2), out int hours) ||
            !TryParseFixedDigits(text.Slice(4, 2), out int minutes))
            return false;

        if (minutes > 59 || hours > 14 || (hours == 14 && minutes != 0))
            return false;

        var mag = new TimeSpan(hours, minutes, 0);
        timezoneOffset = text[0] == '-' ? -mag : mag;
        return true;
    }

    internal static void AppendTimezone(StringBuilder sb, TimeSpan? tz)
    {
        if (tz is not { } offset)
            return;
        if (offset == TimeSpan.Zero)
        {
            sb.Append('Z');
            return;
        }

        sb.Append(offset < TimeSpan.Zero ? '-' : '+');
        TimeSpan mag = offset.Duration();
        sb.Append(CultureInfo.InvariantCulture, $"{mag.Hours:D2}:{mag.Minutes:D2}");
    }

    internal static bool TryParseFixedDigits(ReadOnlySpan<char> span, out int value)
    {
        value = 0;
        if (span.IsEmpty)
            return false;
        for (int i = 0; i < span.Length; i++)
        {
            uint d = (uint)(span[i] - '0');
            if (d > 9)
                return false;
            value = value * 10 + (int)d;
        }
        return true;
    }

    internal static bool TryParseDatePart(ReadOnlySpan<char> span, out int year, out int month, out int day, out int consumed)
    {
        year = 0;
        month = 0;
        day = 0;
        consumed = 0;
        int pos = 0;
        bool negative = false;
        if (pos < span.Length && span[pos] == '-')
        {
            negative = true;
            pos++;
        }

        int yearStart = pos;
        while (pos < span.Length && (uint)(span[pos] - '0') <= 9)
            pos++;
        int yearDigits = pos - yearStart;
        if (yearDigits < 4 || yearDigits > 9)
            return false;

        if (!int.TryParse(span.Slice(yearStart, yearDigits), NumberStyles.None, CultureInfo.InvariantCulture, out int y) || y == 0)
            return false;
        if (y > 9999)
            return false;

        year = negative ? -y : y;
        if (pos + 6 > span.Length || span[pos] != '-' || span[pos + 3] != '-')
            return false;
        if (!TryParseFixedDigits(span.Slice(pos + 1, 2), out month) ||
            !TryParseFixedDigits(span.Slice(pos + 4, 2), out day))
            return false;

        if (month is < 1 or > 12)
            return false;
        int maxDay = DaysInMonth(year, month);
        if (day < 1 || day > maxDay)
            return false;

        consumed = pos + 6;
        return true;
    }

    internal static bool TryParseTimePart(ReadOnlySpan<char> span, out int hour, out int minute, out decimal second, out bool is24Hour, out int consumed)
    {
        hour = 0;
        minute = 0;
        second = 0m;
        is24Hour = false;
        consumed = 0;

        if (span.Length < 8 || span[2] != ':' || span[5] != ':')
            return false;

        if (!TryParseFixedDigits(span.Slice(0, 2), out hour) ||
            !TryParseFixedDigits(span.Slice(3, 2), out minute) ||
            !TryParseFixedDigits(span.Slice(6, 2), out int wholeSec))
            return false;

        int pos = 8;
        decimal frac = 0m;
        if (pos < span.Length && span[pos] == '.')
        {
            pos++;
            int fracStart = pos;
            while (pos < span.Length && (uint)(span[pos] - '0') <= 9)
                pos++;
            if (pos == fracStart)
                return false;
            if (!decimal.TryParse(span.Slice(fracStart - 1, pos - fracStart + 1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out frac))
                return false;
        }

        if (hour == 24)
        {
            if (minute != 0 || wholeSec != 0 || frac != 0m)
                return false;
            is24Hour = true;
            hour = 0;
        }
        else if (hour > 23 || minute > 59 || wholeSec > 59)
        {
            return false;
        }

        second = wholeSec + frac;
        consumed = pos;
        return true;
    }

    internal static int DaysInMonth(int year, int month)
    {
        int prolepticYear = year < 0 ? year + 1 : year;
        if (month == 2)
            return IsLeapYear(prolepticYear) ? 29 : 28;
        return month is 4 or 6 or 9 or 11 ? 30 : 31;
    }

    internal static bool IsLeapYear(int prolepticYear) =>
        (prolepticYear % 4 == 0 && prolepticYear % 100 != 0) || prolepticYear % 400 == 0;

    internal static string FormatSeconds(decimal second)
    {
        int whole = (int)decimal.Truncate(second);
        decimal frac = second - whole;
        if (frac == 0m)
            return whole.ToString("D2", CultureInfo.InvariantCulture);

        string fracStr = frac.ToString("0.############################", CultureInfo.InvariantCulture);
        int dot = fracStr.IndexOf('.', StringComparison.Ordinal);
        return string.Concat(whole.ToString("D2", CultureInfo.InvariantCulture), fracStr.AsSpan(dot));
    }

    internal static int FindTimezoneStart(ReadOnlySpan<char> span, int startIndex)
    {
        for (int i = startIndex; i < span.Length; i++)
        {
            char c = span[i];
            if (c is 'Z' or '+' or '-')
                return i;
        }
        return span.Length;
    }

    internal static decimal ToEpochSecondsUtc(int year, int month, int day, int hour, int minute, decimal second, TimeSpan? tz, TimeSpan implicitTz)
    {
        if (year >= 1 && year <= 9999)
        {
            var dt = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
            TimeSpan effTz = tz ?? implicitTz;
            long baseSeconds = (dt.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerSecond;
            return baseSeconds + second - (decimal)effTz.TotalSeconds;
        }

        // Proleptic Gregorian fallback for negative XSD years (-9999..-1)
        long days = DaysSinceEpoch(year, month, day);
        TimeSpan effectiveTz = tz ?? implicitTz;
        return days * 86400m + hour * 3600m + minute * 60m + second - (decimal)effectiveTz.TotalSeconds;
    }

    internal static long DaysSinceEpoch(int xsdYear, int month, int day)
    {
        // XSD has no year 0: year -1 is proleptic year 0.
        long y = xsdYear < 0 ? xsdYear + 1 : xsdYear;
        long m = month;
        if (m <= 2)
        {
            y--;
            m += 12;
        }
        long era = y >= 0 ? y / 400 : (y - 399) / 400;
        long yoe = y - era * 400;
        long doy = (153 * (m - 3) + 2) / 5 + day - 1;
        long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146097 + doe - 719468;
    }

    internal static readonly long MinEpochDays = DaysSinceEpoch(-9999, 1, 1);
    internal static readonly long MaxEpochDays = DaysSinceEpoch(9999, 12, 31);

    internal static void FromDaysSinceEpoch(long days, out int xsdYear, out int month, out int day)
    {
        if (days < MinEpochDays || days > MaxEpochDays)
            throw new OverflowException("XDM date year out of supported range (-9999..9999).");
        long z = days + 719468;
        long era = z >= 0 ? z / 146097 : (z - 146096) / 146097;
        long doe = z - era * 146097;
        long yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
        long y = yoe + era * 400;
        long doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        long mp = (5 * doy + 2) / 153;
        day = (int)(doy - (153 * mp + 2) / 5 + 1);
        month = (int)(mp < 10 ? mp + 3 : mp - 9);
        if (month <= 2)
            y++;
        xsdYear = (int)(y <= 0 ? y - 1 : y);
    }

    internal static (int Year, int Month, int Day) AddMonthsClamped(int year, int month, int day, long totalMonths)
    {
        checked
        {
            long zeroBasedYear = year < 0 ? year + 1 : year;
            long total = zeroBasedYear * 12 + (month - 1) + totalMonths;
            long newZeroYear = total >= 0 ? total / 12 : (total - 11) / 12;
            int newMonth = (int)(total - newZeroYear * 12) + 1;
            int newYear = (int)(newZeroYear <= 0 ? newZeroYear - 1 : newZeroYear);
            if (newYear is < -9999 or > 9999)
                throw new OverflowException("XDM date year out of supported range (-9999..9999).");
            int maxDay = DaysInMonth(newYear, newMonth);
            return (newYear, newMonth, Math.Min(day, maxDay));
        }
    }

    internal static bool IsValidTimezone(TimeSpan tz) =>
        tz >= TimeSpan.FromHours(-14) && tz <= TimeSpan.FromHours(14) && tz.Seconds == 0 && tz.Milliseconds == 0;
}

/// <summary>Represents a W3C XDM <c>xs:duration</c>, <c>xs:yearMonthDuration</c>, or <c>xs:dayTimeDuration</c> value.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmDuration : IEquatable<XdmDuration>, IComparable<XdmDuration>
{
    private readonly long _totalMonths;
    private readonly decimal _totalSeconds;
    private readonly XdmAtomicType _kind;

    /// <summary>Initializes a new <see cref="XdmDuration"/>.</summary>
    public XdmDuration(long totalMonths, decimal totalSeconds, XdmAtomicType kind = XdmAtomicType.Duration)
    {
        if (kind is not (XdmAtomicType.Duration or XdmAtomicType.YearMonthDuration or XdmAtomicType.DayTimeDuration))
            throw new ArgumentOutOfRangeException(nameof(kind), "Duration kind must be Duration, YearMonthDuration, or DayTimeDuration.");
        if ((totalMonths > 0 && totalSeconds < 0m) || (totalMonths < 0 && totalSeconds > 0m))
            throw new ArgumentException("XDM duration components cannot mix positive and negative signs.", nameof(totalSeconds));
        if (kind == XdmAtomicType.YearMonthDuration)
            totalSeconds = 0m;
        else if (kind == XdmAtomicType.DayTimeDuration)
            totalMonths = 0;

        _totalMonths = totalMonths;
        _totalSeconds = totalSeconds;
        _kind = kind;
    }

    /// <summary>Gets the specific duration type (<see cref="XdmAtomicType.Duration"/>, <see cref="XdmAtomicType.YearMonthDuration"/>, or <see cref="XdmAtomicType.DayTimeDuration"/>).</summary>
    public XdmAtomicType Kind => _kind == default ? XdmAtomicType.Duration : _kind;

    /// <summary>Gets the total signed months component (<c>years * 12 + months</c>).</summary>
    public long TotalMonths => _totalMonths;

    /// <summary>Gets the total signed seconds component (<c>days * 86400 + hours * 3600 + minutes * 60 + seconds</c>).</summary>
    public decimal TotalSeconds => _totalSeconds;

    /// <summary>Gets the signed years component.</summary>
    public long Years => _totalMonths / 12;

    /// <summary>Gets the signed months component within the year (-11..11).</summary>
    public int Months => (int)(_totalMonths % 12);

    /// <summary>Gets the signed days component.</summary>
    public long Days => (long)decimal.Truncate(_totalSeconds / 86400m);

    /// <summary>Gets the signed hours component within the day (-23..23).</summary>
    public int Hours => (int)decimal.Truncate((_totalSeconds % 86400m) / 3600m);

    /// <summary>Gets the signed minutes component within the hour (-59..59).</summary>
    public int Minutes => (int)decimal.Truncate((_totalSeconds % 3600m) / 60m);

    /// <summary>Gets the signed seconds component within the minute (-59.999...59.999...).</summary>
    public decimal Seconds => _totalSeconds % 60m;

    /// <summary>Creates an <c>xs:yearMonthDuration</c> from total months.</summary>
    public static XdmDuration FromMonths(long totalMonths) => new(totalMonths, 0m, XdmAtomicType.YearMonthDuration);

    /// <summary>Creates an <c>xs:dayTimeDuration</c> from total seconds.</summary>
    public static XdmDuration FromSeconds(decimal totalSeconds) => new(0, totalSeconds, XdmAtomicType.DayTimeDuration);

    /// <summary>Creates an <c>xs:dayTimeDuration</c> from a <see cref="TimeSpan"/>.</summary>
    public static XdmDuration FromTimeSpan(TimeSpan span) => new(0, (decimal)span.Ticks / TimeSpan.TicksPerSecond, XdmAtomicType.DayTimeDuration);

    /// <summary>Parses a W3C XSD duration lexical string.</summary>
    public static XdmDuration Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryParse(text, out XdmDuration result))
            throw new FormatException($"Invalid XDM duration literal '{text}'.");
        return result;
    }

    /// <summary>Attempts to parse a W3C XSD duration lexical string.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out XdmDuration result)
    {
        result = default;
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (s.Length < 2)
            return false;

        int pos = 0;
        bool negative = false;
        if (s[pos] == '-')
        {
            negative = true;
            pos++;
        }

        if (pos >= s.Length || s[pos] != 'P')
            return false;
        pos++;

        bool inTime = false;
        bool sawAny = false;
        bool sawYearMonth = false;
        bool sawDayTime = false;
        long totalMonths = 0;
        decimal totalSeconds = 0m;
        int lastDateOrder = 0;
        int lastTimeOrder = 0;

        try
        {
            while (pos < s.Length)
            {
                if (s[pos] == 'T')
                {
                    if (inTime || pos + 1 >= s.Length)
                        return false;
                    inTime = true;
                    pos++;
                    continue;
                }

                int numStart = pos;
                while (pos < s.Length && (uint)(s[pos] - '0') <= 9)
                    pos++;
                bool hasDot = false;
                if (pos < s.Length && s[pos] == '.')
                {
                    hasDot = true;
                    pos++;
                    int fracStart = pos;
                    while (pos < s.Length && (uint)(s[pos] - '0') <= 9)
                        pos++;
                    if (pos == fracStart)
                        return false;
                }

                if (pos == numStart || pos >= s.Length)
                    return false;

                ReadOnlySpan<char> numSpan = s.Slice(numStart, pos - numStart);
                char designator = s[pos++];
                if (hasDot && !(inTime && designator == 'S'))
                    return false;

                sawAny = true;
                if (!inTime)
                {
                    switch (designator)
                    {
                        case 'Y':
                            if (lastDateOrder >= 1) return false;
                            lastDateOrder = 1;
                            sawYearMonth = true;
                            totalMonths = checked(totalMonths + long.Parse(numSpan, NumberStyles.None, CultureInfo.InvariantCulture) * 12);
                            break;
                        case 'M':
                            if (lastDateOrder >= 2) return false;
                            lastDateOrder = 2;
                            sawYearMonth = true;
                            totalMonths = checked(totalMonths + long.Parse(numSpan, NumberStyles.None, CultureInfo.InvariantCulture));
                            break;
                        case 'D':
                            if (lastDateOrder >= 3) return false;
                            lastDateOrder = 3;
                            sawDayTime = true;
                            totalSeconds += long.Parse(numSpan, NumberStyles.None, CultureInfo.InvariantCulture) * 86400m;
                            break;
                        default:
                            return false;
                    }
                }
                else
                {
                    switch (designator)
                    {
                        case 'H':
                            if (lastTimeOrder >= 1) return false;
                            lastTimeOrder = 1;
                            sawDayTime = true;
                            totalSeconds += long.Parse(numSpan, NumberStyles.None, CultureInfo.InvariantCulture) * 3600m;
                            break;
                        case 'M':
                            if (lastTimeOrder >= 2) return false;
                            lastTimeOrder = 2;
                            sawDayTime = true;
                            totalSeconds += long.Parse(numSpan, NumberStyles.None, CultureInfo.InvariantCulture) * 60m;
                            break;
                        case 'S':
                            if (lastTimeOrder >= 3) return false;
                            lastTimeOrder = 3;
                            sawDayTime = true;
                            totalSeconds += decimal.Parse(numSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
                            break;
                        default:
                            return false;
                    }
                }
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        if (!sawAny)
            return false;

        if (negative)
        {
            totalMonths = -totalMonths;
            totalSeconds = -totalSeconds;
        }

        XdmAtomicType kind = sawYearMonth && !sawDayTime
            ? XdmAtomicType.YearMonthDuration
            : sawDayTime && !sawYearMonth
                ? XdmAtomicType.DayTimeDuration
                : XdmAtomicType.Duration;

        result = new XdmDuration(totalMonths, totalSeconds, kind);
        return true;
    }

    /// <summary>Converts this duration to <c>xs:yearMonthDuration</c> by discarding day-time components.</summary>
    public XdmDuration ToYearMonthDuration() => FromMonths(_totalMonths);

    /// <summary>Converts this duration to <c>xs:dayTimeDuration</c> by discarding year-month components.</summary>
    public XdmDuration ToDayTimeDuration() => FromSeconds(_totalSeconds);

    /// <inheritdoc />
    public override string ToString()
    {
        if (_totalMonths == 0 && _totalSeconds == 0m)
            return Kind == XdmAtomicType.DayTimeDuration ? "PT0S" : "P0M";

        var sb = new StringBuilder(32);
        if (_totalMonths < 0 || _totalSeconds < 0m)
            sb.Append('-');
        sb.Append('P');

        long absMonths = Math.Abs(_totalMonths);
        long y = absMonths / 12;
        long m = absMonths % 12;
        if (y != 0) sb.Append(CultureInfo.InvariantCulture, $"{y}Y");
        if (m != 0) sb.Append(CultureInfo.InvariantCulture, $"{m}M");

        decimal absSecs = Math.Abs(_totalSeconds);
        long d = (long)decimal.Truncate(absSecs / 86400m);
        decimal rem = absSecs - d * 86400m;
        if (d != 0) sb.Append(CultureInfo.InvariantCulture, $"{d}D");

        int h = (int)decimal.Truncate(rem / 3600m);
        rem -= h * 3600m;
        int min = (int)decimal.Truncate(rem / 60m);
        decimal sec = rem - min * 60m;

        if (h != 0 || min != 0 || sec != 0m)
        {
            sb.Append('T');
            if (h != 0) sb.Append(CultureInfo.InvariantCulture, $"{h}H");
            if (min != 0) sb.Append(CultureInfo.InvariantCulture, $"{min}M");
            if (sec != 0m)
            {
                string secText = sec.ToString("0.############################", CultureInfo.InvariantCulture);
                sb.Append(secText).Append('S');
            }
        }

        return sb.ToString();
    }

    /// <inheritdoc />
    public bool Equals(XdmDuration other) => _totalMonths == other._totalMonths && _totalSeconds == other._totalSeconds;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmDuration other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_totalMonths, _totalSeconds);

    /// <summary>Compares two durations of compatible subtype (<c>yearMonthDuration</c> or <c>dayTimeDuration</c>).</summary>
    public int CompareTo(XdmDuration other)
    {
        if (_totalMonths == other._totalMonths)
            return _totalSeconds.CompareTo(other._totalSeconds);
        if (_totalSeconds == other._totalSeconds)
            return _totalMonths.CompareTo(other._totalMonths);
        throw new InvalidOperationException("Cannot order mixed xs:duration values with differing months and seconds.");
    }

    /// <summary>Negates a duration.</summary>
    public static XdmDuration operator -(XdmDuration value) => new(checked(-value._totalMonths), -value._totalSeconds, value.Kind);

    /// <summary>Adds two durations of matching subtype.</summary>
    public static XdmDuration operator +(XdmDuration left, XdmDuration right)
    {
        if (left.Kind == XdmAtomicType.YearMonthDuration && right.Kind == XdmAtomicType.YearMonthDuration)
            return FromMonths(checked(left._totalMonths + right._totalMonths));
        if (left.Kind == XdmAtomicType.DayTimeDuration && right.Kind == XdmAtomicType.DayTimeDuration)
            return FromSeconds(left._totalSeconds + right._totalSeconds);
        throw new InvalidOperationException("XDM duration addition requires two yearMonthDurations or two dayTimeDurations.");
    }

    /// <summary>Subtracts two durations of matching subtype.</summary>
    public static XdmDuration operator -(XdmDuration left, XdmDuration right) => left + (-right);

    /// <summary>Multiplies a duration by a decimal scalar.</summary>
    public static XdmDuration operator *(XdmDuration left, decimal right)
    {
        if (left.Kind == XdmAtomicType.YearMonthDuration)
            return FromMonths(checked((long)decimal.Floor(left._totalMonths * right + 0.5m)));
        if (left.Kind == XdmAtomicType.DayTimeDuration)
            return FromSeconds(left._totalSeconds * right);
        throw new InvalidOperationException("XDM duration multiplication requires yearMonthDuration or dayTimeDuration.");
    }

    /// <summary>Multiplies a duration by a double scalar.</summary>
    public static XdmDuration operator *(XdmDuration left, double right)
    {
        if (double.IsNaN(right) || double.IsInfinity(right))
            throw new OverflowException("Cannot multiply XDM duration by NaN or Infinity.");
        return left * (decimal)right;
    }

    /// <summary>Divides a duration by a decimal scalar.</summary>
    public static XdmDuration operator /(XdmDuration left, decimal right)
    {
        if (right == 0m)
            throw new DivideByZeroException("Division by zero.");
        if (left.Kind == XdmAtomicType.YearMonthDuration)
            return FromMonths(checked((long)decimal.Floor(left._totalMonths / right + 0.5m)));
        if (left.Kind == XdmAtomicType.DayTimeDuration)
            return FromSeconds(left._totalSeconds / right);
        throw new InvalidOperationException("XDM duration division requires yearMonthDuration or dayTimeDuration.");
    }

    /// <summary>Equality operator.</summary>
    public static bool operator ==(XdmDuration left, XdmDuration right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmDuration left, XdmDuration right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(XdmDuration left, XdmDuration right) => left.CompareTo(right) < 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(XdmDuration left, XdmDuration right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(XdmDuration left, XdmDuration right) => left.CompareTo(right) > 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(XdmDuration left, XdmDuration right) => left.CompareTo(right) >= 0;
}

/// <summary>Represents a W3C XDM <c>xs:date</c> value with optional timezone offset.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmDate : IEquatable<XdmDate>, IComparable<XdmDate>
{
    /// <summary>Gets the XSD year (negative values represent BCE without year 0).</summary>
    public int Year { get; }

    /// <summary>Gets the month (1..12).</summary>
    public int Month { get; }

    /// <summary>Gets the day of month (1..31).</summary>
    public int Day { get; }

    /// <summary>Gets the optional timezone offset (-14:00..+14:00).</summary>
    public TimeSpan? TimezoneOffset { get; }

    /// <summary>Initializes a new <see cref="XdmDate"/>.</summary>
    public XdmDate(int year, int month, int day, TimeSpan? timezoneOffset = null)
    {
        if (year == 0 || month is < 1 or > 12 || day < 1 || day > XdmTemporalHelpers.DaysInMonth(year, month))
            throw new ArgumentOutOfRangeException(nameof(day), "Invalid XDM date components.");
        if (timezoneOffset is { } tz && !XdmTemporalHelpers.IsValidTimezone(tz))
            throw new ArgumentOutOfRangeException(nameof(timezoneOffset), "Timezone offset must be between -14:00 and +14:00.");
        Year = year;
        Month = month;
        Day = day;
        TimezoneOffset = timezoneOffset;
    }

    /// <summary>Parses a W3C XSD <c>xs:date</c> lexical string.</summary>
    public static XdmDate Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryParse(text, out XdmDate result))
            throw new FormatException($"Invalid XDM date literal '{text}'.");
        return result;
    }

    /// <summary>Attempts to parse a W3C XSD <c>xs:date</c> lexical string.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out XdmDate result)
    {
        result = default;
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (!XdmTemporalHelpers.TryParseDatePart(s, out int year, out int month, out int day, out int consumed))
            return false;
        if (!XdmTemporalHelpers.TryParseTimezone(s[consumed..], out TimeSpan? tz))
            return false;
        result = new XdmDate(year, month, day, tz);
        return true;
    }

    /// <summary>Adds an <see cref="XdmDuration"/> to this date.</summary>
    public XdmDate Add(XdmDuration duration)
    {
        int y = Year;
        int m = Month;
        int d = Day;
        if (duration.TotalMonths != 0)
            (y, m, d) = XdmTemporalHelpers.AddMonthsClamped(y, m, d, duration.TotalMonths);
        if (duration.TotalSeconds != 0m)
        {
            long wholeDays = checked((long)decimal.Floor(duration.TotalSeconds / 86400m));
            long newEpochDays = checked(XdmTemporalHelpers.DaysSinceEpoch(y, m, d) + wholeDays);
            if (newEpochDays < XdmTemporalHelpers.MinEpochDays || newEpochDays > XdmTemporalHelpers.MaxEpochDays)
                throw new OverflowException("XDM date year out of supported range (-9999..9999).");
            XdmTemporalHelpers.FromDaysSinceEpoch(newEpochDays, out y, out m, out d);
        }
        return new XdmDate(y, m, d, TimezoneOffset);
    }

    /// <summary>Subtracts an <see cref="XdmDuration"/> from this date.</summary>
    public XdmDate Subtract(XdmDuration duration) => Add(-duration);

    /// <summary>Computes the <c>xs:dayTimeDuration</c> elapsed from <paramref name="other"/> to this date.</summary>
    public XdmDuration Subtract(XdmDate other, TimeSpan? implicitTimezone = null)
    {
        TimeSpan imp = implicitTimezone ?? TimeSpan.Zero;
        decimal a = XdmTemporalHelpers.ToEpochSecondsUtc(Year, Month, Day, 0, 0, 0m, TimezoneOffset, imp);
        decimal b = XdmTemporalHelpers.ToEpochSecondsUtc(other.Year, other.Month, other.Day, 0, 0, 0m, other.TimezoneOffset, imp);
        return XdmDuration.FromSeconds(a - b);
    }

    /// <summary>Adjusts this date to the specified timezone (or removes the timezone when <see langword="null"/>).</summary>
    public XdmDate AdjustTimezone(TimeSpan? timezone)
    {
        if (timezone is null)
            return new XdmDate(Year, Month, Day, null);
        if (!XdmTemporalHelpers.IsValidTimezone(timezone.Value))
            throw new ArgumentOutOfRangeException(nameof(timezone));
        if (TimezoneOffset is null)
            return new XdmDate(Year, Month, Day, timezone);
        decimal deltaSecs = (decimal)(timezone.Value - TimezoneOffset.Value).TotalSeconds;
        long totalDays = XdmTemporalHelpers.DaysSinceEpoch(Year, Month, Day) + (long)decimal.Floor(deltaSecs / 86400m);
        XdmTemporalHelpers.FromDaysSinceEpoch(totalDays, out int y, out int m, out int d);
        return new XdmDate(y, m, d, timezone);
    }

    /// <summary>Compares two dates using the specified implicit timezone when one lacks a timezone.</summary>
    public int CompareTo(XdmDate other, TimeSpan implicitTimezone)
    {
        decimal a = XdmTemporalHelpers.ToEpochSecondsUtc(Year, Month, Day, 0, 0, 0m, TimezoneOffset, implicitTimezone);
        decimal b = XdmTemporalHelpers.ToEpochSecondsUtc(other.Year, other.Month, other.Day, 0, 0, 0m, other.TimezoneOffset, implicitTimezone);
        return a.CompareTo(b);
    }

    /// <inheritdoc />
    public int CompareTo(XdmDate other) => CompareTo(other, TimeSpan.Zero);

    /// <inheritdoc />
    public bool Equals(XdmDate other) => CompareTo(other) == 0 && TimezoneOffset == other.TimezoneOffset;

    /// <summary>Checks W3C XDM value equality using the given implicit timezone.</summary>
    public bool ValueEquals(XdmDate other, TimeSpan implicitTimezone) => CompareTo(other, implicitTimezone) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmDate other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Year, Month, Day, TimezoneOffset);

    /// <inheritdoc />
    public override string ToString()
    {
        var sb = new StringBuilder(20);
        if (Year < 0)
            sb.Append(CultureInfo.InvariantCulture, $"-{-Year:D4}-{Month:D2}-{Day:D2}");
        else
            sb.Append(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}-{Day:D2}");
        XdmTemporalHelpers.AppendTimezone(sb, TimezoneOffset);
        return sb.ToString();
    }

    /// <summary>Adds a duration to a date.</summary>
    public static XdmDate operator +(XdmDate left, XdmDuration right) => left.Add(right);

    /// <summary>Subtracts a duration from a date.</summary>
    public static XdmDate operator -(XdmDate left, XdmDuration right) => left.Subtract(right);

    /// <summary>Computes the duration between two dates.</summary>
    public static XdmDuration operator -(XdmDate left, XdmDate right) => left.Subtract(right);

    /// <summary>Equality operator.</summary>
    public static bool operator ==(XdmDate left, XdmDate right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmDate left, XdmDate right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(XdmDate left, XdmDate right) => left.CompareTo(right) < 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(XdmDate left, XdmDate right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(XdmDate left, XdmDate right) => left.CompareTo(right) > 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(XdmDate left, XdmDate right) => left.CompareTo(right) >= 0;
}

/// <summary>Represents a W3C XDM <c>xs:time</c> value with optional timezone offset.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmTime : IEquatable<XdmTime>, IComparable<XdmTime>
{
    /// <summary>Gets the hour (0..23).</summary>
    public int Hour { get; }

    /// <summary>Gets the minute (0..59).</summary>
    public int Minute { get; }

    /// <summary>Gets the second (0..59.999...).</summary>
    public decimal Second { get; }

    /// <summary>Gets the optional timezone offset (-14:00..+14:00).</summary>
    public TimeSpan? TimezoneOffset { get; }

    /// <summary>Initializes a new <see cref="XdmTime"/>.</summary>
    public XdmTime(int hour, int minute, decimal second, TimeSpan? timezoneOffset = null)
    {
        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0m or >= 60m)
            throw new ArgumentOutOfRangeException(nameof(hour), "Invalid XDM time components.");
        if (timezoneOffset is { } tz && !XdmTemporalHelpers.IsValidTimezone(tz))
            throw new ArgumentOutOfRangeException(nameof(timezoneOffset), "Timezone offset must be between -14:00 and +14:00.");
        Hour = hour;
        Minute = minute;
        Second = second;
        TimezoneOffset = timezoneOffset;
    }

    /// <summary>Parses a W3C XSD <c>xs:time</c> lexical string.</summary>
    public static XdmTime Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryParse(text, out XdmTime result))
            throw new FormatException($"Invalid XDM time literal '{text}'.");
        return result;
    }

    /// <summary>Attempts to parse a W3C XSD <c>xs:time</c> lexical string.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out XdmTime result)
    {
        result = default;
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (!XdmTemporalHelpers.TryParseTimePart(s, out int hour, out int minute, out decimal second, out _, out int consumed))
            return false;
        if (!XdmTemporalHelpers.TryParseTimezone(s[consumed..], out TimeSpan? tz))
            return false;
        result = new XdmTime(hour, minute, second, tz);
        return true;
    }

    /// <summary>Adds an <c>xs:dayTimeDuration</c> wrapping modulo 24 hours.</summary>
    public XdmTime Add(XdmDuration duration)
    {
        decimal total = Hour * 3600m + Minute * 60m + Second + duration.TotalSeconds;
        total %= 86400m;
        if (total < 0m)
            total += 86400m;
        int h = (int)decimal.Truncate(total / 3600m);
        total -= h * 3600m;
        int m = (int)decimal.Truncate(total / 60m);
        decimal s = total - m * 60m;
        return new XdmTime(h, m, s, TimezoneOffset);
    }

    /// <summary>Subtracts an <c>xs:dayTimeDuration</c> wrapping modulo 24 hours.</summary>
    public XdmTime Subtract(XdmDuration duration) => Add(-duration);

    /// <summary>Computes the <c>xs:dayTimeDuration</c> difference between two times on the same reference day.</summary>
    public XdmDuration Subtract(XdmTime other, TimeSpan? implicitTimezone = null)
    {
        TimeSpan imp = implicitTimezone ?? TimeSpan.Zero;
        decimal a = XdmTemporalHelpers.ToEpochSecondsUtc(1972, 12, 31, Hour, Minute, Second, TimezoneOffset, imp);
        decimal b = XdmTemporalHelpers.ToEpochSecondsUtc(1972, 12, 31, other.Hour, other.Minute, other.Second, other.TimezoneOffset, imp);
        return XdmDuration.FromSeconds(a - b);
    }

    /// <summary>Adjusts this time to the specified timezone (or removes it when <see langword="null"/>).</summary>
    public XdmTime AdjustTimezone(TimeSpan? timezone)
    {
        if (timezone is null)
            return new XdmTime(Hour, Minute, Second, null);
        if (!XdmTemporalHelpers.IsValidTimezone(timezone.Value))
            throw new ArgumentOutOfRangeException(nameof(timezone));
        if (TimezoneOffset is null)
            return new XdmTime(Hour, Minute, Second, timezone);
        decimal delta = (decimal)(timezone.Value - TimezoneOffset.Value).TotalSeconds;
        XdmTime shifted = Add(XdmDuration.FromSeconds(delta));
        return new XdmTime(shifted.Hour, shifted.Minute, shifted.Second, timezone);
    }

    /// <summary>Compares two times using the specified implicit timezone when one lacks a timezone.</summary>
    public int CompareTo(XdmTime other, TimeSpan implicitTimezone)
    {
        decimal a = XdmTemporalHelpers.ToEpochSecondsUtc(1972, 12, 31, Hour, Minute, Second, TimezoneOffset, implicitTimezone);
        decimal b = XdmTemporalHelpers.ToEpochSecondsUtc(1972, 12, 31, other.Hour, other.Minute, other.Second, other.TimezoneOffset, implicitTimezone);
        return a.CompareTo(b);
    }

    /// <inheritdoc />
    public int CompareTo(XdmTime other) => CompareTo(other, TimeSpan.Zero);

    /// <inheritdoc />
    public bool Equals(XdmTime other) => CompareTo(other) == 0 && TimezoneOffset == other.TimezoneOffset;

    /// <summary>Checks W3C XDM value equality using the given implicit timezone.</summary>
    public bool ValueEquals(XdmTime other, TimeSpan implicitTimezone) => CompareTo(other, implicitTimezone) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmTime other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Hour, Minute, Second, TimezoneOffset);

    /// <inheritdoc />
    public override string ToString()
    {
        var sb = new StringBuilder(24);
        sb.Append(CultureInfo.InvariantCulture, $"{Hour:D2}:{Minute:D2}:{XdmTemporalHelpers.FormatSeconds(Second)}");
        XdmTemporalHelpers.AppendTimezone(sb, TimezoneOffset);
        return sb.ToString();
    }

    /// <summary>Adds a duration to a time.</summary>
    public static XdmTime operator +(XdmTime left, XdmDuration right) => left.Add(right);

    /// <summary>Subtracts a duration from a time.</summary>
    public static XdmTime operator -(XdmTime left, XdmDuration right) => left.Subtract(right);

    /// <summary>Computes the duration between two times.</summary>
    public static XdmDuration operator -(XdmTime left, XdmTime right) => left.Subtract(right);

    /// <summary>Equality operator.</summary>
    public static bool operator ==(XdmTime left, XdmTime right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmTime left, XdmTime right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(XdmTime left, XdmTime right) => left.CompareTo(right) < 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(XdmTime left, XdmTime right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(XdmTime left, XdmTime right) => left.CompareTo(right) > 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(XdmTime left, XdmTime right) => left.CompareTo(right) >= 0;
}

/// <summary>Represents a W3C XDM <c>xs:dateTime</c> value with optional timezone offset.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmDateTime : IEquatable<XdmDateTime>, IComparable<XdmDateTime>
{
    /// <summary>Gets the XSD year (negative values represent BCE without year 0).</summary>
    public int Year { get; }

    /// <summary>Gets the month (1..12).</summary>
    public int Month { get; }

    /// <summary>Gets the day of month (1..31).</summary>
    public int Day { get; }

    /// <summary>Gets the hour (0..23).</summary>
    public int Hour { get; }

    /// <summary>Gets the minute (0..59).</summary>
    public int Minute { get; }

    /// <summary>Gets the second (0..59.999...).</summary>
    public decimal Second { get; }

    /// <summary>Gets the optional timezone offset (-14:00..+14:00).</summary>
    public TimeSpan? TimezoneOffset { get; }

    /// <summary>Gets the date component.</summary>
    public XdmDate Date => new(Year, Month, Day, TimezoneOffset);

    /// <summary>Gets the time component.</summary>
    public XdmTime Time => new(Hour, Minute, Second, TimezoneOffset);

    /// <summary>Initializes a new <see cref="XdmDateTime"/>.</summary>
    public XdmDateTime(int year, int month, int day, int hour, int minute, decimal second, TimeSpan? timezoneOffset = null)
    {
        if (year == 0 || month is < 1 or > 12 || day < 1 || day > XdmTemporalHelpers.DaysInMonth(year, month))
            throw new ArgumentOutOfRangeException(nameof(day), "Invalid XDM dateTime date components.");
        if (hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0m or >= 60m)
            throw new ArgumentOutOfRangeException(nameof(hour), "Invalid XDM dateTime time components.");
        if (timezoneOffset is { } tz && !XdmTemporalHelpers.IsValidTimezone(tz))
            throw new ArgumentOutOfRangeException(nameof(timezoneOffset), "Timezone offset must be between -14:00 and +14:00.");
        Year = year;
        Month = month;
        Day = day;
        Hour = hour;
        Minute = minute;
        Second = second;
        TimezoneOffset = timezoneOffset;
    }

    /// <summary>Creates an <see cref="XdmDateTime"/> from a <see cref="DateTimeOffset"/>.</summary>
    public static XdmDateTime FromDateTimeOffset(DateTimeOffset dto) =>
        new(dto.Year, dto.Month, dto.Day, dto.Hour, dto.Minute, dto.Second + (dto.Ticks % TimeSpan.TicksPerSecond) / (decimal)TimeSpan.TicksPerSecond, dto.Offset);

    /// <summary>Parses a W3C XSD <c>xs:dateTime</c> lexical string.</summary>
    public static XdmDateTime Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryParse(text, out XdmDateTime result))
            throw new FormatException($"Invalid XDM dateTime literal '{text}'.");
        return result;
    }

    /// <summary>Attempts to parse a W3C XSD <c>xs:dateTime</c> lexical string.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out XdmDateTime result)
    {
        result = default;
        ReadOnlySpan<char> s = XmlWhitespace.Trim(text);
        if (!XdmTemporalHelpers.TryParseDatePart(s, out int year, out int month, out int day, out int dateLen))
            return false;
        if (dateLen >= s.Length || s[dateLen] != 'T')
            return false;
        ReadOnlySpan<char> afterT = s[(dateLen + 1)..];
        if (!XdmTemporalHelpers.TryParseTimePart(afterT, out int hour, out int minute, out decimal second, out bool is24Hour, out int timeLen))
            return false;
        if (!XdmTemporalHelpers.TryParseTimezone(afterT[timeLen..], out TimeSpan? tz))
            return false;

        if (is24Hour)
        {
            long nextDay = XdmTemporalHelpers.DaysSinceEpoch(year, month, day) + 1;
            XdmTemporalHelpers.FromDaysSinceEpoch(nextDay, out year, out month, out day);
        }

        result = new XdmDateTime(year, month, day, hour, minute, second, tz);
        return true;
    }

    /// <summary>Adds an <see cref="XdmDuration"/> to this date-time.</summary>
    public XdmDateTime Add(XdmDuration duration)
    {
        int y = Year;
        int m = Month;
        int d = Day;
        if (duration.TotalMonths != 0)
            (y, m, d) = XdmTemporalHelpers.AddMonthsClamped(y, m, d, duration.TotalMonths);

        decimal totalSecs = Hour * 3600m + Minute * 60m + Second + duration.TotalSeconds;
        long dayDelta = checked((long)decimal.Floor(totalSecs / 86400m));
        decimal remSecs = totalSecs - dayDelta * 86400m;

        long epochDays = checked(XdmTemporalHelpers.DaysSinceEpoch(y, m, d) + dayDelta);
        if (epochDays < XdmTemporalHelpers.MinEpochDays || epochDays > XdmTemporalHelpers.MaxEpochDays)
            throw new OverflowException("XDM dateTime year out of supported range (-9999..9999).");
        XdmTemporalHelpers.FromDaysSinceEpoch(epochDays, out y, out m, out d);

        int h = (int)decimal.Truncate(remSecs / 3600m);
        remSecs -= h * 3600m;
        int min = (int)decimal.Truncate(remSecs / 60m);
        decimal sec = remSecs - min * 60m;
        return new XdmDateTime(y, m, d, h, min, sec, TimezoneOffset);
    }

    /// <summary>Subtracts an <see cref="XdmDuration"/> from this date-time.</summary>
    public XdmDateTime Subtract(XdmDuration duration) => Add(-duration);

    /// <summary>Computes the <c>xs:dayTimeDuration</c> elapsed from <paramref name="other"/> to this date-time.</summary>
    public XdmDuration Subtract(XdmDateTime other, TimeSpan? implicitTimezone = null)
    {
        TimeSpan imp = implicitTimezone ?? TimeSpan.Zero;
        decimal a = XdmTemporalHelpers.ToEpochSecondsUtc(Year, Month, Day, Hour, Minute, Second, TimezoneOffset, imp);
        decimal b = XdmTemporalHelpers.ToEpochSecondsUtc(other.Year, other.Month, other.Day, other.Hour, other.Minute, other.Second, other.TimezoneOffset, imp);
        return XdmDuration.FromSeconds(a - b);
    }

    /// <summary>Adjusts this date-time to the specified timezone (or removes it when <see langword="null"/>).</summary>
    public XdmDateTime AdjustTimezone(TimeSpan? timezone)
    {
        if (timezone is null)
            return new XdmDateTime(Year, Month, Day, Hour, Minute, Second, null);
        if (!XdmTemporalHelpers.IsValidTimezone(timezone.Value))
            throw new ArgumentOutOfRangeException(nameof(timezone));
        if (TimezoneOffset is null)
            return new XdmDateTime(Year, Month, Day, Hour, Minute, Second, timezone);
        decimal delta = (decimal)(timezone.Value - TimezoneOffset.Value).TotalSeconds;
        XdmDateTime shifted = Add(XdmDuration.FromSeconds(delta));
        return new XdmDateTime(shifted.Year, shifted.Month, shifted.Day, shifted.Hour, shifted.Minute, shifted.Second, timezone);
    }

    /// <summary>Compares two date-times using the specified implicit timezone when one lacks a timezone.</summary>
    public int CompareTo(XdmDateTime other, TimeSpan implicitTimezone)
    {
        decimal a = XdmTemporalHelpers.ToEpochSecondsUtc(Year, Month, Day, Hour, Minute, Second, TimezoneOffset, implicitTimezone);
        decimal b = XdmTemporalHelpers.ToEpochSecondsUtc(other.Year, other.Month, other.Day, other.Hour, other.Minute, other.Second, other.TimezoneOffset, implicitTimezone);
        return a.CompareTo(b);
    }

    /// <inheritdoc />
    public int CompareTo(XdmDateTime other) => CompareTo(other, TimeSpan.Zero);

    /// <inheritdoc />
    public bool Equals(XdmDateTime other) => CompareTo(other) == 0 && TimezoneOffset == other.TimezoneOffset;

    /// <summary>Checks W3C XDM value equality using the given implicit timezone.</summary>
    public bool ValueEquals(XdmDateTime other, TimeSpan implicitTimezone) => CompareTo(other, implicitTimezone) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmDateTime other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Year, Month, Day, Hour, Minute, Second, TimezoneOffset);

    /// <inheritdoc />
    public override string ToString()
    {
        var sb = new StringBuilder(32);
        if (Year < 0)
            sb.Append(CultureInfo.InvariantCulture, $"-{-Year:D4}-{Month:D2}-{Day:D2}T{Hour:D2}:{Minute:D2}:{XdmTemporalHelpers.FormatSeconds(Second)}");
        else
            sb.Append(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}-{Day:D2}T{Hour:D2}:{Minute:D2}:{XdmTemporalHelpers.FormatSeconds(Second)}");
        XdmTemporalHelpers.AppendTimezone(sb, TimezoneOffset);
        return sb.ToString();
    }

    /// <summary>Adds a duration to a date-time.</summary>
    public static XdmDateTime operator +(XdmDateTime left, XdmDuration right) => left.Add(right);

    /// <summary>Subtracts a duration from a date-time.</summary>
    public static XdmDateTime operator -(XdmDateTime left, XdmDuration right) => left.Subtract(right);

    /// <summary>Computes the duration between two date-times.</summary>
    public static XdmDuration operator -(XdmDateTime left, XdmDateTime right) => left.Subtract(right);

    /// <summary>Equality operator.</summary>
    public static bool operator ==(XdmDateTime left, XdmDateTime right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmDateTime left, XdmDateTime right) => !left.Equals(right);

    /// <summary>Less-than operator.</summary>
    public static bool operator <(XdmDateTime left, XdmDateTime right) => left.CompareTo(right) < 0;

    /// <summary>Less-than-or-equal operator.</summary>
    public static bool operator <=(XdmDateTime left, XdmDateTime right) => left.CompareTo(right) <= 0;

    /// <summary>Greater-than operator.</summary>
    public static bool operator >(XdmDateTime left, XdmDateTime right) => left.CompareTo(right) > 0;

    /// <summary>Greater-than-or-equal operator.</summary>
    public static bool operator >=(XdmDateTime left, XdmDateTime right) => left.CompareTo(right) >= 0;
}

/// <summary>Represents a W3C XDM <c>xs:QName</c> value.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XdmQName : IEquatable<XdmQName>
{
    /// <summary>Gets the optional namespace prefix (not significant in equality).</summary>
    public string Prefix { get; }

    /// <summary>Gets the local name.</summary>
    public string LocalName { get; }

    /// <summary>Gets the namespace URI (empty string for no namespace).</summary>
    public string NamespaceUri { get; }

    /// <summary>Initializes a new <see cref="XdmQName"/>.</summary>
    public XdmQName(string localName, string namespaceUri = "", string prefix = "")
    {
        ArgumentException.ThrowIfNullOrEmpty(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        ArgumentNullException.ThrowIfNull(prefix);
        LocalName = localName;
        NamespaceUri = namespaceUri;
        Prefix = prefix;
    }

    /// <inheritdoc />
    public bool Equals(XdmQName other) =>
        string.Equals(NamespaceUri, other.NamespaceUri, StringComparison.Ordinal) &&
        string.Equals(LocalName, other.LocalName, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XdmQName other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(
        StringComparer.Ordinal.GetHashCode(NamespaceUri ?? string.Empty),
        StringComparer.Ordinal.GetHashCode(LocalName ?? string.Empty));

    /// <inheritdoc />
    public override string ToString() =>
        string.IsNullOrEmpty(Prefix) ? (LocalName ?? string.Empty) : string.Concat(Prefix, ":", LocalName);

    /// <summary>Equality operator (compares namespace URI and local name only).</summary>
    public static bool operator ==(XdmQName left, XdmQName right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(XdmQName left, XdmQName right) => !left.Equals(right);
}
