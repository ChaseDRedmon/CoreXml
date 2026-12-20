using System.Globalization;

namespace System.Text.Xml.Schema;

/// <summary>
/// Provides W3C XML Schema 1.0 proleptic Gregorian calendar and lexical date/timezone parsing helpers
/// following the XSD 1.0 no-year-zero convention (where year <c>-1</c> corresponds to astronomical year <c>0</c>).
/// </summary>
public static class XmlSchemaTemporal
{
    /// <summary>
    /// Determines whether the specified XSD 1.0 year is a leap year in the proleptic Gregorian calendar
    /// without year zero (for example, <c>-1</c> is astronomical year <c>0</c>, which is a leap year).
    /// </summary>
    /// <param name="year">The XSD 1.0 year. Must be non-zero.</param>
    /// <returns><see langword="true"/> if <paramref name="year"/> is a leap year; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="year"/> is zero.</exception>
    public static bool IsProlepticLeapYear(int year)
    {
        ArgumentOutOfRangeException.ThrowIfZero(year);
        int astroYear = year < 0 ? year + 1 : year;
        return (astroYear % 4 == 0 && astroYear % 100 != 0) || (astroYear % 400 == 0);
    }

    /// <summary>
    /// Returns the number of days in the specified month of an XSD 1.0 proleptic Gregorian year (without year zero).
    /// </summary>
    /// <param name="year">The XSD 1.0 year. Must be non-zero.</param>
    /// <param name="month">The month number from 1 through 12.</param>
    /// <returns>The number of days in the specified month.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="year"/> is zero or <paramref name="month"/> is outside 1 through 12.</exception>
    public static int DaysInProlepticMonth(int year, int month)
    {
        ArgumentOutOfRangeException.ThrowIfZero(year);
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be between 1 and 12.");

        if (month != 2)
            return month is 4 or 6 or 9 or 11 ? 30 : 31;

        return IsProlepticLeapYear(year) ? 29 : 28;
    }

    /// <summary>
    /// Attempts to parse an exact W3C XML Schema 1.0 lexical timezone slice (empty, <c>Z</c>, or <c>[+-]HH:MM</c> within <c>±14:00</c>).
    /// </summary>
    /// <param name="text">The exact timezone character span to parse.</param>
    /// <param name="offset">
    /// When this method returns <see langword="true"/>, receives <see langword="null"/> if <paramref name="text"/> is empty,
    /// <see cref="TimeSpan.Zero"/> for <c>Z</c>, or the parsed offset for <c>[+-]HH:MM</c>.
    /// When this method returns <see langword="false"/>, receives <see langword="null"/>.
    /// </param>
    /// <returns><see langword="true"/> if <paramref name="text"/> is a valid XSD 1.0 timezone slice (including empty); otherwise, <see langword="false"/>.</returns>
    public static bool TryParseTimezone(ReadOnlySpan<char> text, out TimeSpan? offset)
    {
        offset = null;
        if (text.IsEmpty)
            return true;

        if (text.Length == 1 && text[0] == 'Z')
        {
            offset = TimeSpan.Zero;
            return true;
        }

        if (text.Length != 6 || text[0] is not ('+' or '-') || text[3] != ':')
            return false;

        if (!TryParseTwoDigits(text.Slice(1, 2), out int hours) ||
            !TryParseTwoDigits(text.Slice(4, 2), out int minutes))
        {
            return false;
        }

        if (minutes > 59 || hours > 14 || (hours == 14 && minutes != 0))
            return false;

        var magnitude = new TimeSpan(hours, minutes, 0);
        offset = text[0] == '-' ? -magnitude : magnitude;
        return true;
    }

    /// <summary>
    /// Attempts to parse a leading W3C XML Schema 1.0 date part (<c>[-]YYYY[Y...]-MM-DD</c>),
    /// rejecting year zero, leading zeros on years with more than four digits, and invalid calendar dates.
    /// </summary>
    /// <param name="text">The character span beginning with the lexical date part.</param>
    /// <param name="year">When this method returns <see langword="true"/>, receives the parsed non-zero XSD year.</param>
    /// <param name="month">When this method returns <see langword="true"/>, receives the parsed month (1 through 12).</param>
    /// <param name="day">When this method returns <see langword="true"/>, receives the parsed day of the month.</param>
    /// <param name="consumed">When this method returns <see langword="true"/>, receives the number of characters consumed.</param>
    /// <returns><see langword="true"/> if a valid leading date part was parsed; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseDatePart(ReadOnlySpan<char> text, out int year, out int month, out int day, out int consumed)
    {
        year = 0;
        month = 0;
        day = 0;
        consumed = 0;

        int pos = 0;
        bool negative = false;
        if (pos < text.Length && text[pos] == '-')
        {
            negative = true;
            pos++;
        }

        int yearStart = pos;
        while (pos < text.Length && char.IsAsciiDigit(text[pos]))
            pos++;

        int yearDigits = pos - yearStart;
        if (yearDigits < 4)
            return false;
        if (yearDigits > 4 && text[yearStart] == '0')
            return false;

        if (!int.TryParse(text.Slice(yearStart, yearDigits), NumberStyles.None, CultureInfo.InvariantCulture, out int unsignedYear) ||
            unsignedYear == 0)
        {
            return false;
        }

        if (pos + 6 > text.Length || text[pos] != '-' || text[pos + 3] != '-')
            return false;

        if (!TryParseTwoDigits(text.Slice(pos + 1, 2), out int parsedMonth) ||
            !TryParseTwoDigits(text.Slice(pos + 4, 2), out int parsedDay))
        {
            return false;
        }

        if (parsedMonth is < 1 or > 12)
            return false;

        int parsedYear = negative ? -unsignedYear : unsignedYear;
        if (parsedDay < 1 || parsedDay > DaysInProlepticMonth(parsedYear, parsedMonth))
            return false;

        year = parsedYear;
        month = parsedMonth;
        day = parsedDay;
        consumed = pos + 6;
        return true;
    }

    private static bool TryParseTwoDigits(ReadOnlySpan<char> digits, out int value)
    {
        value = 0;
        if (digits.Length != 2)
            return false;

        uint d0 = (uint)(digits[0] - '0');
        uint d1 = (uint)(digits[1] - '0');
        if (d0 > 9 || d1 > 9)
            return false;

        value = (int)(d0 * 10 + d1);
        return true;
    }
}
