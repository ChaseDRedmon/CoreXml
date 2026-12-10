using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace System.Text.Xml;

internal static class ScalarDuration
{
    internal static string Format(TimeSpan value)
    {
        long ticks = value.Ticks;
        // Avoid negating MinValue in the signed domain.
        ulong magnitude = ticks < 0 ? (ulong)(-(ticks + 1)) + 1 : (ulong)ticks;
        var result = new StringBuilder(ticks < 0 ? "-P" : "P");
        ulong days = magnitude / (ulong)TimeSpan.TicksPerDay;
        ulong remainder = magnitude % (ulong)TimeSpan.TicksPerDay;
        if (days != 0) Append(days, 'D');
        if (remainder != 0 || magnitude == 0)
        {
            result.Append('T');
            ulong hours = remainder / (ulong)TimeSpan.TicksPerHour;
            remainder %= (ulong)TimeSpan.TicksPerHour;
            ulong minutes = remainder / (ulong)TimeSpan.TicksPerMinute;
            remainder %= (ulong)TimeSpan.TicksPerMinute;
            ulong seconds = remainder / (ulong)TimeSpan.TicksPerSecond;
            ulong fraction = remainder % (ulong)TimeSpan.TicksPerSecond;
            if (hours != 0) Append(hours, 'H');
            if (minutes != 0) Append(minutes, 'M');
            if (seconds != 0 || fraction != 0 || magnitude == 0)
            {
                result.Append(seconds.ToString(CultureInfo.InvariantCulture));
                if (fraction != 0)
                {
                    result.Append('.');
                    result.Append(fraction.ToString("D7", CultureInfo.InvariantCulture).TrimEnd('0'));
                }
                result.Append('S');
            }
        }
        return result.ToString();

        void Append(ulong number, char unit) => result.Append(number.ToString(CultureInfo.InvariantCulture)).Append(unit);
    }

    internal static TimeSpan Parse(string text) => Parse(text, readerDuration: false);

    // Untyped reader conversion exposes XsdDuration's lexical diagnostics, rather than
    // the serializer-compatible TimeSpan remapping used by XmlConvert.ToTimeSpan.
    internal static TimeSpan ParseReaderDuration(string text) => Parse(text, readerDuration: true);

    private static TimeSpan Parse(string text, bool readerDuration)
    {
        if (text is null) ThrowInvalid(text, readerDuration);
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        int position = 0;
        bool negative = !value.IsEmpty && value[0] == '-';
        if (negative) position++;
        if (position == value.Length || value[position++] != 'P') ThrowInvalid(text, readerDuration);

        // Ranks are Y, M, D, H, M, S; T switches the meaning of M.
        Span<int> components = stackalloc int[6];
        components.Clear();
        int lastRank = -1;
        bool time = false;
        int fractionTicks = 0;
        while (position < value.Length)
        {
            if (value[position] == 'T')
            {
                if (time || ++position == value.Length) ThrowInvalid(text, readerDuration);
                time = true;
            }

            int start = position;
            while (position < value.Length && char.IsAsciiDigit(value[position])) position++;
            int digits = position - start;
            int component = 0;
            if (digits != 0 && !int.TryParse(value.Slice(start, digits), NumberStyles.None, CultureInfo.InvariantCulture, out component))
            {
                if (readerDuration)
                    ThrowHelper.ThrowOverflowException($"Value '{text.Trim()}' was either too large or too small for Duration.");
                ThrowInvalid(text, readerDuration);
            }

            bool fractional = time && position < value.Length && value[position] == '.';
            if (fractional)
            {
                position++;
                int scale = (int)TimeSpan.TicksPerSecond;
                while (position < value.Length && char.IsAsciiDigit(value[position]))
                {
                    scale /= 10;
                    fractionTicks += (value[position++] - '0') * scale;
                }
            }
            if ((!fractional && digits == 0) || position == value.Length) ThrowInvalid(text, readerDuration);

            char unit = value[position++];
            int rank = (time, unit) switch
            {
                (false, 'Y') => 0,
                (false, 'M') => 1,
                (false, 'D') => 2,
                (true, 'H') => 3,
                (true, 'M') => 4,
                (true, 'S') => 5,
                _ => -1
            };
            if (rank <= lastRank || (fractional && rank != 5)) ThrowInvalid(text, readerDuration);
            components[rank] = component;
            lastRank = rank;
            // Seconds terminate the duration; later digits are a lexical tail, not a component.
            if (rank == 5 && position != value.Length) ThrowInvalid(text, readerDuration);
        }
        if (lastRank < 0) ThrowInvalid(text, readerDuration);

        try
        {
            checked
            {
                ulong days = ((ulong)components[0] + (ulong)components[1] / 12) * 365
                    + (ulong)components[1] % 12 * 30 + (ulong)components[2];
                ulong seconds = ((days * 24 + (ulong)components[3]) * 60 + (ulong)components[4]) * 60
                    + (ulong)components[5];
                ulong magnitude = seconds * (ulong)TimeSpan.TicksPerSecond + (ulong)fractionTicks;
                if (negative && magnitude == (ulong)long.MaxValue + 1) return TimeSpan.MinValue;
                long ticks = (long)magnitude;
                return new TimeSpan(negative ? -ticks : ticks);
            }
        }
        catch (OverflowException)
        {
            ThrowHelper.ThrowOverflowException("Value 'Duration' was either too large or too small for TimeSpan.");
            return default;
        }
    }

    internal static bool TryParseUtf8(ReadOnlySpan<byte> value, out TimeSpan result)
    {
        result = default;
        if (value.IsEmpty) return false;
        int position = 0;
        bool negative = value[0] == (byte)'-';
        if (negative) position++;
        if (position == value.Length || value[position++] != (byte)'P') return false;

        Span<int> components = stackalloc int[6];
        components.Clear();
        int lastRank = -1;
        bool time = false;
        int fractionTicks = 0;
        while (position < value.Length)
        {
            if (value[position] == (byte)'T')
            {
                if (time || ++position == value.Length) return false;
                time = true;
            }

            int start = position;
            int component = 0;
            while (position < value.Length && (uint)(value[position] - (byte)'0') <= 9)
            {
                int d = value[position++] - (byte)'0';
                if (component > (int.MaxValue - d) / 10) return false;
                component = component * 10 + d;
            }
            int digits = position - start;

            bool fractional = time && position < value.Length && value[position] == (byte)'.';
            if (fractional)
            {
                position++;
                int scale = (int)TimeSpan.TicksPerSecond;
                while (position < value.Length && (uint)(value[position] - (byte)'0') <= 9)
                {
                    scale /= 10;
                    fractionTicks += (value[position++] - (byte)'0') * scale;
                }
            }
            if ((!fractional && digits == 0) || position == value.Length) return false;

            byte unit = value[position++];
            int rank = (time, unit) switch
            {
                (false, (byte)'Y') => 0,
                (false, (byte)'M') => 1,
                (false, (byte)'D') => 2,
                (true, (byte)'H') => 3,
                (true, (byte)'M') => 4,
                (true, (byte)'S') => 5,
                _ => -1
            };
            if (rank <= lastRank || (fractional && rank != 5)) return false;
            components[rank] = component;
            lastRank = rank;
            if (rank == 5 && position != value.Length) return false;
        }
        if (lastRank < 0) return false;

        ulong yearsAndMonths = (ulong)components[0] + (ulong)components[1] / 12;
        if (yearsAndMonths > ulong.MaxValue / 365) return false;
        ulong days = yearsAndMonths * 365;
        ulong extraDays = (ulong)components[1] % 12 * 30 + (ulong)components[2];
        if (days > ulong.MaxValue - extraDays) return false;
        days += extraDays;

        const ulong maxSeconds = ((ulong)long.MaxValue + 1) / (ulong)TimeSpan.TicksPerSecond;
        if (days > maxSeconds / 86400) return false;
        ulong seconds = ((days * 24 + (ulong)components[3]) * 60 + (ulong)components[4]) * 60 + (ulong)components[5];
        if (seconds > maxSeconds) return false;
        ulong magBase = seconds * (ulong)TimeSpan.TicksPerSecond;
        ulong maxMag = negative ? (ulong)long.MaxValue + 1 : (ulong)long.MaxValue;
        if ((ulong)fractionTicks > maxMag - magBase) return false;
        ulong magnitude = magBase + (ulong)fractionTicks;
        if (negative && magnitude == (ulong)long.MaxValue + 1)
        {
            result = TimeSpan.MinValue;
            return true;
        }
        long ticks = (long)magnitude;
        result = new TimeSpan(negative ? -ticks : ticks);
        return true;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalid(string? text, bool readerDuration) =>
        throw new FormatException(readerDuration
            ? $"The string '{text?.Trim()}' is not a valid Duration value."
            : $"The string '{text}' is not a valid TimeSpan value.");
}
