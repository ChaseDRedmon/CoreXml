using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace CoreXml;

internal static class ScalarCalendar
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF";
    private const string TimestampFormatWithKind = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK";

    internal static string Format(DateTime value) =>
        value.ToString(TimestampFormatWithKind, CultureInfo.InvariantCulture);

    internal static string Format(DateTimeOffset value) =>
        value.ToString(value.Offset == TimeSpan.Zero ? TimestampFormat + "'Z'" : TimestampFormat + "zzz",
            CultureInfo.InvariantCulture);

    internal static TimeOnly ParseTimeOnly(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> value = text.AsSpan().Trim(" \t\r\n");
        if (value.Length < 8 || value[2] != ':' || value[5] != ':')
            ThrowBadTimeOnly();
        int hour = Digits(value, 0, 2);
        if (hour == 24)
        {
            if (!IsEndOfDay(value))
                ThrowBadTimeOnly();
            return TimeOnly.MinValue;
        }
        int minute = Digits(value, 3, 2);
        int second = Digits(value, 6, 2);
        if (hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
            ThrowBadTimeOnly();
        if (value.Length == 8)
            return new TimeOnly(hour, minute, second);
        if (value.Length == 9 || value[8] != '.')
            ThrowBadTimeOnly();
        ReadOnlySpan<char> digits = value[9..];
        int fraction = 0;
        int firstDiscarded = 0;
        bool trailingNonzero = false;
        for (int i = 0; i < digits.Length; i++)
        {
            int digit = digits[i] - '0';
            if ((uint)digit > 9)
                ThrowBadTimeOnly();
            if (i < 7) fraction = fraction * 10 + digit;
            else if (i == 7) firstDiscarded = digit;
            else trailingNonzero |= digit != 0;
        }
        for (int i = digits.Length; i < 7; i++)
            fraction *= 10;
        if (firstDiscarded > 5 || (firstDiscarded == 5 && (trailingNonzero || (fraction & 1) != 0)))
            fraction++;
        long ticks = hour * TimeSpan.TicksPerHour +
                     minute * TimeSpan.TicksPerMinute +
                     second * TimeSpan.TicksPerSecond +
                     fraction;
        if (ticks >= TimeSpan.TicksPerDay)
            ticks -= TimeSpan.TicksPerDay;
        return new TimeOnly(ticks);
    }

    // Check every digit before rounding to ticks. A tiny nonzero fraction
    // cannot turn an invalid 24:00:00.000000001 into the next midnight.
    private static bool IsEndOfDay(ReadOnlySpan<char> value) =>
        value.StartsWith("24:00:00", StringComparison.Ordinal) &&
        (value.Length == 8 || (value.Length > 9 && value[8] == '.' && !value[9..].ContainsAnyExcept('0')));

    internal static bool TryParseTimeOnlyUtf8(ReadOnlySpan<byte> value, out TimeOnly result)
    {
        if (value.Length < 8 || value[2] != (byte)':' || value[5] != (byte)':')
        {
            result = default;
            return false;
        }
        int hour = DigitsUtf8(value, 0, 2);
        if (hour == 24)
        {
            if (value.StartsWith("24:00:00"u8) &&
                (value.Length == 8 || (value.Length > 9 && value[8] == (byte)'.' && !value[9..].ContainsAnyExcept((byte)'0'))))
            {
                result = TimeOnly.MinValue;
                return true;
            }
            result = default;
            return false;
        }
        int minute = DigitsUtf8(value, 3, 2);
        int second = DigitsUtf8(value, 6, 2);
        if (hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
        {
            result = default;
            return false;
        }
        if (value.Length == 8)
        {
            result = new TimeOnly(hour, minute, second);
            return true;
        }
        if (value.Length == 9 || value[8] != (byte)'.')
        {
            result = default;
            return false;
        }
        ReadOnlySpan<byte> digits = value[9..];
        int fraction = 0;
        int firstDiscarded = 0;
        bool trailingNonzero = false;
        for (int i = 0; i < digits.Length; i++)
        {
            int digit = digits[i] - (byte)'0';
            if ((uint)digit > 9)
            {
                result = default;
                return false;
            }
            if (i < 7) fraction = fraction * 10 + digit;
            else if (i == 7) firstDiscarded = digit;
            else trailingNonzero |= digit != 0;
        }
        for (int i = digits.Length; i < 7; i++)
            fraction *= 10;
        if (firstDiscarded > 5 || (firstDiscarded == 5 && (trailingNonzero || (fraction & 1) != 0)))
            fraction++;
        long ticks = hour * TimeSpan.TicksPerHour +
                     minute * TimeSpan.TicksPerMinute +
                     second * TimeSpan.TicksPerSecond +
                     fraction;
        if (ticks >= TimeSpan.TicksPerDay)
            ticks -= TimeSpan.TicksPerDay;
        result = new TimeOnly(ticks);
        return true;
    }

    internal static DateTime ParseDateTime(string s)
    {
        DateTime value = Parse(s, out int zone, out TimeSpan offset);
        if (zone == 0) return value;
        if (zone == 1) return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        if (offset < TimeSpan.FromHours(-14) || offset > TimeSpan.FromHours(14))
            ThrowBadFormat();

        long utcTicks = value.Ticks - offset.Ticks;
        if (utcTicks >= DateTime.MinValue.Ticks && utcTicks <= DateTime.MaxValue.Ticks)
            return new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();

        // At the endpoints, apply the local offset before clamping, as for ordinary numeric zones.
        long localTicks = utcTicks + TimeZoneInfo.Local.GetUtcOffset(value).Ticks;
        return new DateTime(Math.Clamp(localTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Local);
    }

    internal static DateTime ParseDataContractUtcDateTime(string s)
    {
        DateTime value = Parse(s, out int zone, out TimeSpan offset);
        if (zone is 0 or 1)
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        if (offset < TimeSpan.FromHours(-14) || offset > TimeSpan.FromHours(14))
            ThrowBadFormat();

        long utcTicks = value.Ticks - offset.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            throw new XmlProcessingException("The DataContract DateTime value is outside the representable UTC range.");
        return new DateTime(utcTicks, DateTimeKind.Utc);
    }

    internal static DateTimeOffset ParseDateTimeOffset(string s)
    {
        ArgumentNullException.ThrowIfNull(s);
        DateTime value = Parse(s, out int zone, out TimeSpan offset);
        return new DateTimeOffset(value, zone == 0 ? TimeZoneInfo.Local.GetUtcOffset(value) : offset);
    }

    private static DateTime Parse(string s, out int zone, out TimeSpan offset)
    {
        // Access Length first: the DateTime route retains its existing null-reference behavior.
        ReadOnlySpan<char> text = s.AsSpan(0, s.Length).Trim();
        zone = 0;
        offset = TimeSpan.Zero;
        if (!text.IsEmpty && (text[^1] == 'Z' || text[^1] == 'z'))
        {
            zone = 1;
            text = text[..^1];
        }
        else if (text.Length >= 6 && (text[^6] == '+' || text[^6] == '-')
            && text[^3] == ':' && Digits(text, text.Length - 5, 2) is >= 0 and int zh
            && Digits(text, text.Length - 2, 2) is >= 0 and int zm)
        {
            if (zm > 59)
                ThrowBadFormat();
            int sign = text[^6] == '-' ? -1 : 1;
            offset = new TimeSpan(sign * zh, sign * zm, 0);
            zone = 2;
            text = text[..^6];
        }

        int year = 1904, month = 1, day = 1;
        int timeStart = -1;
        bool currentYear = false;
        bool timeOnly = text.Length >= 8 && text[2] == ':';
        bool valid;
        if (timeOnly)
        {
            timeStart = 0;
            valid = true;
        }
        else if (text.Length >= 10 && text[4] == '-' && text[7] == '-')
        {
            year = Digits(text, 0, 4);
            month = Digits(text, 5, 2);
            day = Digits(text, 8, 2);
            valid = text.Length == 10 || (text.Length >= 19 && text[10] == 'T');
            if (text.Length >= 19) timeStart = 11;
        }
        else if (text.Length == 7 && text[0] != '-' && text[4] == '-')
        {
            year = Digits(text, 0, 4);
            month = Digits(text, 5, 2);
            valid = true;
        }
        else if (text.Length == 4 && text[0] != '-')
        {
            year = Digits(text, 0, 4);
            valid = true;
        }
        else if (text.Length == 7 && text.StartsWith("--", StringComparison.Ordinal) && text[4] == '-')
        {
            month = Digits(text, 2, 2);
            day = Digits(text, 5, 2);
            valid = true;
        }
        else if (text.Length == 5 && text.StartsWith("---", StringComparison.Ordinal))
        {
            day = Digits(text, 3, 2);
            currentYear = true;
            valid = true;
        }
        else if ((text.Length == 4 || (text.Length == 6 && text[4..] is "--"))
            && text.StartsWith("--", StringComparison.Ordinal))
        {
            month = Digits(text, 2, 2);
            currentYear = true;
            valid = true;
        }
        else
        {
            valid = false;
        }

        if (!valid || year < 1 || year > 9999 || month < 1 || month > 12
            || day < 1 || day > DateTime.DaysInMonth(year, month))
            ThrowBadFormat();

        int hour = 0, minute = 0, second = 0, fraction = 0;
        if (timeStart >= 0)
        {
            ReadOnlySpan<char> time = text[timeStart..];
            hour = Digits(time, 0, 2);
            if (hour == 24)
            {
                if (!IsEndOfDay(time)) ThrowBadFormat();
                if (timeOnly) return DateTime.SpecifyKind(DateTime.Now.Date, DateTimeKind.Unspecified);
                return new DateTime(year, month, day).AddDays(1);
            }
            minute = Digits(time, 3, 2);
            second = Digits(time, 6, 2);
            if (time.Length < 8 || time[2] != ':' || time[5] != ':'
                || hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
                ThrowBadFormat();
            if (time.Length > 8)
            {
                if (time[8] != '.' || time.Length == 9) ThrowBadFormat();
                ReadOnlySpan<char> digits = time[9..];
                int firstDiscarded = 0;
                bool trailingNonzero = false;
                for (int i = 0; i < digits.Length; i++)
                {
                    int digit = digits[i] - '0';
                    if ((uint)digit > 9) ThrowBadFormat();
                    if (i < 7) fraction = fraction * 10 + digit;
                    else if (i == 7) firstDiscarded = digit;
                    else trailingNonzero |= digit != 0;
                }
                for (int i = digits.Length; i < 7; i++) fraction *= 10;
                if (firstDiscarded > 5 || (firstDiscarded == 5 && (trailingNonzero || (fraction & 1) != 0)))
                    fraction++;
            }
        }

        // Round on a real calendar before supplying omitted fields. A time-only midnight carry
        // projects its resulting time of day onto today, not onto tomorrow.
        DateTime value = new DateTime(year, month, day, hour, minute, second).AddTicks(fraction);
        if (timeOnly) return DateTime.SpecifyKind(DateTime.Now.Date, DateTimeKind.Unspecified).Add(value.TimeOfDay);
        if (currentYear) return new DateTime(DateTime.Now.Year, value.Month, value.Day);
        return value;
    }

    private static int Digits(ReadOnlySpan<char> text, int start, int count)
    {
        if (start < 0 || start > text.Length - count) return -1;
        int value = 0;
        foreach (char ch in text.Slice(start, count))
        {
            int digit = ch - '0';
            if ((uint)digit > 9) return -1;
            value = value * 10 + digit;
        }
        return value;
    }

    internal static bool TryParseDateTimeUtf8(ReadOnlySpan<byte> text, out DateTime result)
    {
        if (!TryParseUtf8Core(text, out DateTime value, out int zone, out TimeSpan offset))
        {
            result = default;
            return false;
        }
        if (zone == 0) { result = value; return true; }
        if (zone == 1) { result = DateTime.SpecifyKind(value, DateTimeKind.Utc); return true; }

        long utcTicks = value.Ticks - offset.Ticks;
        if (utcTicks >= DateTime.MinValue.Ticks && utcTicks <= DateTime.MaxValue.Ticks)
        {
            result = new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();
            return true;
        }
        long localTicks = utcTicks + TimeZoneInfo.Local.GetUtcOffset(value).Ticks;
        result = new DateTime(Math.Clamp(localTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Local);
        return true;
    }

    internal static bool TryParseDateTimeOffsetUtf8(ReadOnlySpan<byte> text, out DateTimeOffset result)
    {
        if (!TryParseUtf8Core(text, out DateTime value, out int zone, out TimeSpan offset))
        {
            result = default;
            return false;
        }
        TimeSpan finalOffset = zone == 0 ? TimeZoneInfo.Local.GetUtcOffset(value) : offset;
        long utcTicks = value.Ticks - finalOffset.Ticks;
        if (finalOffset.Ticks < -TimeSpan.TicksPerHour * 14 || finalOffset.Ticks > TimeSpan.TicksPerHour * 14 ||
            finalOffset.Ticks % TimeSpan.TicksPerMinute != 0 ||
            utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
        {
            result = default;
            return false;
        }
        result = new DateTimeOffset(value, finalOffset);
        return true;
    }

    internal static bool TryParseDateTimeOffsetUtf8(ReadOnlySpan<byte> text, TimeSpan defaultOffset, out DateTimeOffset result)
    {
        ValidateDefaultOffset(defaultOffset);
        if (!TryParseUtf8Core(text, out DateTime value, out int zone, out TimeSpan offset))
        {
            result = default;
            return false;
        }
        TimeSpan finalOffset = zone == 0 ? defaultOffset : offset;
        long utcTicks = value.Ticks - finalOffset.Ticks;
        if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
        {
            result = default;
            return false;
        }
        result = new DateTimeOffset(value, finalOffset);
        return true;
    }

    internal static void ValidateDefaultOffset(TimeSpan defaultOffset)
    {
        if (defaultOffset.Ticks < -TimeSpan.TicksPerHour * 14 ||
            defaultOffset.Ticks > TimeSpan.TicksPerHour * 14 ||
            defaultOffset.Ticks % TimeSpan.TicksPerMinute != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(defaultOffset),
                defaultOffset,
                "Default offset must be specified in whole minutes between -14:00 and +14:00.");
        }
    }

    private static bool TryParseUtf8Core(ReadOnlySpan<byte> text, out DateTime result, out int zone, out TimeSpan offset)
    {
        result = default;
        zone = 0;
        offset = TimeSpan.Zero;
        if (text.IsEmpty) return false;

        if (text[^1] is (byte)'Z' or (byte)'z')
        {
            zone = 1;
            text = text[..^1];
        }
        else if (text.Length >= 6 && text[^6] is (byte)'+' or (byte)'-'
            && text[^3] == (byte)':' && DigitsUtf8(text, text.Length - 5, 2) is >= 0 and int zh
            && DigitsUtf8(text, text.Length - 2, 2) is >= 0 and int zm)
        {
            if (zm > 59 || zh > 14 || (zh == 14 && zm != 0))
                return false;
            int sign = text[^6] == (byte)'-' ? -1 : 1;
            offset = new TimeSpan(sign * zh, sign * zm, 0);
            zone = 2;
            text = text[..^6];
        }

        int year = 1904, month = 1, day = 1;
        int timeStart = -1;
        bool currentYear = false;
        bool timeOnly = text.Length >= 8 && text[2] == (byte)':';
        bool valid;
        if (timeOnly)
        {
            timeStart = 0;
            valid = true;
        }
        else if (text.Length >= 10 && text[4] == (byte)'-' && text[7] == (byte)'-')
        {
            year = DigitsUtf8(text, 0, 4);
            month = DigitsUtf8(text, 5, 2);
            day = DigitsUtf8(text, 8, 2);
            valid = text.Length == 10 || (text.Length >= 19 && text[10] == (byte)'T');
            if (text.Length >= 19) timeStart = 11;
        }
        else if (text.Length == 7 && text[0] != (byte)'-' && text[4] == (byte)'-')
        {
            year = DigitsUtf8(text, 0, 4);
            month = DigitsUtf8(text, 5, 2);
            valid = true;
        }
        else if (text.Length == 4 && text[0] != (byte)'-')
        {
            year = DigitsUtf8(text, 0, 4);
            valid = true;
        }
        else if (text.Length == 7 && text.StartsWith("--"u8) && text[4] == (byte)'-')
        {
            month = DigitsUtf8(text, 2, 2);
            day = DigitsUtf8(text, 5, 2);
            valid = true;
        }
        else if (text.Length == 5 && text.StartsWith("---"u8))
        {
            day = DigitsUtf8(text, 3, 2);
            currentYear = true;
            valid = true;
        }
        else if ((text.Length == 4 || (text.Length == 6 && text[4..].SequenceEqual("--"u8))) && text.StartsWith("--"u8))
        {
            month = DigitsUtf8(text, 2, 2);
            currentYear = true;
            valid = true;
        }
        else
        {
            valid = false;
        }

        if (!valid || year < 1 || year > 9999 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;

        int hour = 0, minute = 0, second = 0, fraction = 0;
        if (timeStart >= 0)
        {
            ReadOnlySpan<byte> time = text[timeStart..];
            hour = DigitsUtf8(time, 0, 2);
            if (hour == 24)
            {
                if (!time.StartsWith("24:00:00"u8) ||
                    (time.Length != 8 && (time.Length <= 9 || time[8] != (byte)'.' || time[9..].ContainsAnyExcept((byte)'0'))))
                    return false;
                if (year == 9999 && month == 12 && day == 31) return false;
                result = timeOnly ? DateTime.SpecifyKind(DateTime.Now.Date, DateTimeKind.Unspecified)
                                  : new DateTime(year, month, day).AddDays(1);
                return true;
            }
            minute = DigitsUtf8(time, 3, 2);
            second = DigitsUtf8(time, 6, 2);
            if (time.Length < 8 || time[2] != (byte)':' || time[5] != (byte)':'
                || hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
                return false;
            if (time.Length > 8)
            {
                if (time[8] != (byte)'.' || time.Length == 9) return false;
                ReadOnlySpan<byte> digits = time[9..];
                int firstDiscarded = 0;
                bool trailingNonzero = false;
                for (int i = 0; i < digits.Length; i++)
                {
                    int digit = digits[i] - (byte)'0';
                    if ((uint)digit > 9) return false;
                    if (i < 7) fraction = fraction * 10 + digit;
                    else if (i == 7) firstDiscarded = digit;
                    else trailingNonzero |= digit != 0;
                }
                for (int i = digits.Length; i < 7; i++) fraction *= 10;
                if (firstDiscarded > 5 || (firstDiscarded == 5 && (trailingNonzero || (fraction & 1) != 0)))
                    fraction++;
            }
        }

        long baseTicks = new DateTime(year, month, day, hour, minute, second).Ticks;
        if (baseTicks > DateTime.MaxValue.Ticks - fraction) return false;
        DateTime value = new(baseTicks + fraction);
        if (timeOnly) result = DateTime.SpecifyKind(DateTime.Now.Date, DateTimeKind.Unspecified).Add(value.TimeOfDay);
        else if (currentYear)
        {
            int nowYear = DateTime.Now.Year;
            if (value.Day > DateTime.DaysInMonth(nowYear, value.Month)) return false;
            result = new DateTime(nowYear, value.Month, value.Day);
        }
        else result = value;
        return true;
    }

    private static int DigitsUtf8(ReadOnlySpan<byte> text, int start, int count)
    {
        if (start < 0 || start > text.Length - count) return -1;
        int value = 0;
        foreach (byte ch in text.Slice(start, count))
        {
            int digit = ch - (byte)'0';
            if ((uint)digit > 9) return -1;
            value = value * 10 + digit;
        }
        return value;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBadFormat() =>
        throw new FormatException("The XML value is not a valid AllXsd value.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBadTimeOnly() =>
        throw new FormatException("The XML value is not a valid TimeOnly.");
}
