using System.Globalization;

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
        if (text is null) throw Invalid(text, readerDuration);
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        int position = 0;
        bool negative = !value.IsEmpty && value[0] == '-';
        if (negative) position++;
        if (position == value.Length || value[position++] != 'P') throw Invalid(text, readerDuration);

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
                if (time || ++position == value.Length) throw Invalid(text, readerDuration);
                time = true;
            }

            int start = position;
            while (position < value.Length && char.IsAsciiDigit(value[position])) position++;
            int digits = position - start;
            int component = 0;
            if (digits != 0 && !int.TryParse(value.Slice(start, digits), NumberStyles.None, CultureInfo.InvariantCulture, out component))
            {
                if (readerDuration)
                    throw new OverflowException($"Value '{text.Trim()}' was either too large or too small for Duration.");
                throw Invalid(text, readerDuration);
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
            if ((!fractional && digits == 0) || position == value.Length) throw Invalid(text, readerDuration);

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
            if (rank <= lastRank || (fractional && rank != 5)) throw Invalid(text, readerDuration);
            components[rank] = component;
            lastRank = rank;
            // Seconds terminate the duration; later digits are a lexical tail, not a component.
            if (rank == 5 && position != value.Length) throw Invalid(text, readerDuration);
        }
        if (lastRank < 0) throw Invalid(text, readerDuration);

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
#pragma warning disable MA0054 // Contract exposes a raw OverflowException without an inner exception (OwnedGenericValueReaderTests).
            throw new OverflowException("Value 'Duration' was either too large or too small for TimeSpan.");
#pragma warning restore MA0054
        }
    }

    private static FormatException Invalid(string? text, bool readerDuration) => readerDuration
        ? new($"The string '{text?.Trim()}' is not a valid Duration value.")
        : new($"The string '{text}' is not a valid TimeSpan value.");
}
