using System.Buffers;
using System.Globalization;
using CoreXml.Internal;

namespace CoreXml.Iso20022;

/// <summary>
/// Validates ISO 20022 <c>xs:dateTime</c> values requiring an explicit timezone designator
/// (<c>Z</c> or <c>+/-HH:MM</c>) and normalizes them cleanly to UTC <see cref="DateTimeOffset"/>.
/// </summary>
public static class Iso20022DateTimeValidator
{
    /// <summary>Attempts to validate a UTF-16 ISO 20022 timestamp and normalize it to UTC.</summary>
    public static bool TryParseUtc(
        ReadOnlySpan<char> value,
        out DateTimeOffset utcValue,
        out Iso20022ValidationDiagnostic? error,
        int maxFractionDigits = 9)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxFractionDigits);
        utcValue = default;
        error = null;

        // Minimum length: YYYY-MM-DDThh:mm:ss (19 chars; timezone checked below to emit TimezoneRequired)
        if (value.Length < 19)
        {
            error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp is shorter than minimum ISO 20022 xs:dateTime length.");
            return false;
        }

        if (!TryParseFixedDigits(value, 0, 4, out int year) ||
            value[4] != '-' ||
            !TryParseFixedDigits(value, 5, 2, out int month) ||
            value[7] != '-' ||
            !TryParseFixedDigits(value, 8, 2, out int day) ||
            value[10] != 'T' ||
            !TryParseFixedDigits(value, 11, 2, out int hour) ||
            value[13] != ':' ||
            !TryParseFixedDigits(value, 14, 2, out int minute) ||
            value[16] != ':' ||
            !TryParseFixedDigits(value, 17, 2, out int second))
        {
            error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp does not match strict YYYY-MM-DDThh:mm:ss syntax.");
            return false;
        }

        if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp date component is out of calendar bounds.");
            return false;
        }

        if (hour > 23 || minute > 59 || second > 59)
        {
            error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp time component is out of bounds.");
            return false;
        }

        int pos = 19;
        long ticksFraction = 0;
        if (pos < value.Length && value[pos] == '.')
        {
            pos++;
            int fracStart = pos;
            while (pos < value.Length && value[pos] >= '0' && value[pos] <= '9')
                pos++;

            int fracLen = pos - fracStart;
            if (fracLen == 0)
            {
                error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp fractional second separator '.' must be followed by digits.");
                return false;
            }
            if (fracLen > maxFractionDigits)
            {
                error = new(
                    Iso20022ErrorCode.DateTimeFormatViolation,
                    string.Create(CultureInfo.InvariantCulture, $"Timestamp has {fracLen} fractional second digits, exceeding limit {maxFractionDigits}."));
                return false;
            }

            // Convert up to 7 digits to .NET ticks (100ns units); reject non-zero sub-tick precision fail-closed.
            long scale = 1_000_000;
            for (int i = 0; i < fracLen; i++)
            {
                int digit = value[fracStart + i] - '0';
                if (i < 7)
                {
                    ticksFraction += digit * scale;
                    scale /= 10;
                }
                else if (digit != 0)
                {
                    error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp contains non-zero sub-100ns fractional digits that cannot be represented losslessly.");
                    return false;
                }
            }
        }

        if (pos >= value.Length)
        {
            error = new(Iso20022ErrorCode.TimezoneRequired, "Naive timestamps lacking an explicit timezone ('Z' or '+/-HH:MM') are prohibited.");
            return false;
        }

        TimeSpan offset;
        char tzChar = value[pos];
        if (tzChar == 'Z')
        {
            if (pos + 1 != value.Length)
            {
                error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Unexpected trailing characters after UTC 'Z' timezone designator.");
                return false;
            }
            offset = TimeSpan.Zero;
        }
        else if (tzChar is '+' or '-')
        {
            if (pos + 6 != value.Length || value[pos + 3] != ':' ||
                !TryParseFixedDigits(value, pos + 1, 2, out int offHour) ||
                !TryParseFixedDigits(value, pos + 4, 2, out int offMin))
            {
                error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timezone offset must match strict '+/-HH:MM' format.");
                return false;
            }

            if (offHour > 14 || offMin > 59 || (offHour == 14 && offMin != 0))
            {
                error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timezone offset is out of valid ISO 8601 bounds (+/-14:00).");
                return false;
            }

            offset = new TimeSpan(offHour, offMin, 0);
            if (tzChar == '-')
                offset = -offset;
        }
        else
        {
            error = new(Iso20022ErrorCode.TimezoneRequired, "Timestamp timezone must be uppercase 'Z' or '+/-HH:MM'.");
            return false;
        }

        try
        {
            var local = new DateTimeOffset(year, month, day, hour, minute, second, offset).AddTicks(ticksFraction);
            utcValue = local.ToUniversalTime();
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            error = new(Iso20022ErrorCode.DateTimeFormatViolation, "UTC-normalized timestamp exceeds DateTimeOffset range.");
            return false;
        }
    }

    /// <summary>Attempts to validate a UTF-8 ISO 20022 timestamp and normalize it to UTC.</summary>
    public static bool TryParseUtc(
        ReadOnlySpan<byte> utf8Value,
        out DateTimeOffset utcValue,
        out Iso20022ValidationDiagnostic? error,
        int maxFractionDigits = 9)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxFractionDigits);
        long maxLen = 26L + maxFractionDigits;
        if (utf8Value.Length > maxLen || utf8Value.Length > 4096)
        {
            utcValue = default;
            error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp exceeds maximum expected length.");
            return false;
        }

        if (utf8Value.Length <= 64)
        {
            StackBuffer64<char> charsStorage = default;
            Span<char> chars = charsStorage.AsSpan(utf8Value.Length);
            for (int i = 0; i < utf8Value.Length; i++)
            {
                byte b = utf8Value[i];
                if (b >= 0x80)
                {
                    utcValue = default;
                    error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp contains non-ASCII byte.");
                    return false;
                }
                chars[i] = (char)b;
            }
            return TryParseUtc(chars, out utcValue, out error, maxFractionDigits);
        }

        char[] rented = ArrayPool<char>.Shared.Rent(utf8Value.Length);
        try
        {
            Span<char> chars = rented.AsSpan(0, utf8Value.Length);
            for (int i = 0; i < utf8Value.Length; i++)
            {
                byte b = utf8Value[i];
                if (b >= 0x80)
                {
                    utcValue = default;
                    error = new(Iso20022ErrorCode.DateTimeFormatViolation, "Timestamp contains non-ASCII byte.");
                    return false;
                }
                chars[i] = (char)b;
            }
            return TryParseUtc(chars, out utcValue, out error, maxFractionDigits);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>Parses and normalizes an ISO 20022 timestamp to UTC, throwing <see cref="Iso20022ValidationException"/> on failure.</summary>
    public static DateTimeOffset ParseUtc(ReadOnlySpan<char> value, int maxFractionDigits = 9, string elementPath = "")
    {
        if (!TryParseUtc(value, out DateTimeOffset utc, out Iso20022ValidationDiagnostic? error, maxFractionDigits))
            throw new Iso20022ValidationException(error!.ErrorCode, error.Message, elementPath);
        return utc;
    }

    /// <summary>Parses and normalizes a UTF-8 ISO 20022 timestamp to UTC, throwing <see cref="Iso20022ValidationException"/> on failure.</summary>
    public static DateTimeOffset ParseUtc(ReadOnlySpan<byte> utf8Value, int maxFractionDigits = 9, string elementPath = "")
    {
        if (!TryParseUtc(utf8Value, out DateTimeOffset utc, out Iso20022ValidationDiagnostic? error, maxFractionDigits))
            throw new Iso20022ValidationException(error!.ErrorCode, error.Message, elementPath);
        return utc;
    }

    private static bool TryParseFixedDigits(ReadOnlySpan<char> span, int start, int length, out int value)
    {
        int result = 0;
        for (int i = 0; i < length; i++)
        {
            char c = span[start + i];
            if (c < '0' || c > '9')
            {
                value = 0;
                return false;
            }
            result = (result * 10) + (c - '0');
        }
        value = result;
        return true;
    }
}
