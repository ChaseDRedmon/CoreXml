using System.Buffers;
using System.Globalization;
using System.Text;

namespace System.Text.Xml.Iso20022;

/// <summary>Supported ISO 20022 character set profiles.</summary>
public enum Iso20022CharacterSet
{
    /// <summary>SWIFT FIN-X restricted ASCII subset: <c>[0-9a-zA-Z/\-\?:\(\)\.,'\+ ]</c> (plus optional CR/LF).</summary>
    FinX = 1,

    /// <summary>ISO 20022 CBPR+ extended Latin / BMP UTF-8 subset rejecting controls, emojis, non-BMP symbols, surrogates, private-use, and unassigned code points.</summary>
    ExtendedUtf8 = 2,
}

/// <summary>Zero-allocation result returned by <see cref="Iso20022CharsetValidator"/>.</summary>
public readonly struct Iso20022CharsetValidationResult : IEquatable<Iso20022CharsetValidationResult>
{
    /// <summary>Gets whether the input satisfied the character set rules.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the zero-based character or code-point position of the first violation, or <c>-1</c> if valid.</summary>
    public int Position { get; }

    /// <summary>Gets the offending Unicode scalar value (or UTF-16 code unit for unpaired surrogates), or <c>-1</c> if valid.</summary>
    public int OffendingCodePoint { get; }

    /// <summary>Gets a non-sensitive error message (never echoing payload text), or <see langword="null"/> if valid.</summary>
    public string? ErrorMessage { get; }

    private Iso20022CharsetValidationResult(bool isValid, int position, int offendingCodePoint, string? errorMessage)
    {
        IsValid = isValid;
        Position = position;
        OffendingCodePoint = offendingCodePoint;
        ErrorMessage = errorMessage;
    }

    /// <summary>Gets a shared valid result instance.</summary>
    public static Iso20022CharsetValidationResult Valid => new(true, -1, -1, null);

    internal static Iso20022CharsetValidationResult Invalid(int position, int codePoint, string message) =>
        new(false, position, codePoint, message);

    /// <inheritdoc/>
    public bool Equals(Iso20022CharsetValidationResult other) =>
        IsValid == other.IsValid &&
        Position == other.Position &&
        OffendingCodePoint == other.OffendingCodePoint &&
        string.Equals(ErrorMessage, other.ErrorMessage, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Iso20022CharsetValidationResult other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(IsValid, Position, OffendingCodePoint, ErrorMessage);

    /// <summary>Compares two validation results for equality.</summary>
    public static bool operator ==(Iso20022CharsetValidationResult left, Iso20022CharsetValidationResult right) => left.Equals(right);

    /// <summary>Compares two validation results for inequality.</summary>
    public static bool operator !=(Iso20022CharsetValidationResult left, Iso20022CharsetValidationResult right) => !left.Equals(right);
}

/// <summary>
/// Validates text against ISO 20022 FIN-X and CBPR+ Extended UTF-8 character set profiles.
/// Error messages report position and code point only and never echo sensitive payload text.
/// </summary>
public static class Iso20022CharsetValidator
{
    private static readonly SearchValues<byte> s_finXSingleLine = CreateFinXSearchValues(allowMultiline: false);
    private static readonly SearchValues<byte> s_finXMultiLine = CreateFinXSearchValues(allowMultiline: true);

    private static SearchValues<byte> CreateFinXSearchValues(bool allowMultiline)
    {
        const string baseChars = "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ/-?:().,'+ ";
        string all = allowMultiline ? baseChars + "\r\n" : baseChars;
        return SearchValues.Create(Encoding.ASCII.GetBytes(all));
    }

    /// <summary>Validates UTF-16 character data against the specified ISO 20022 character set.</summary>
    public static Iso20022CharsetValidationResult Validate(
        ReadOnlySpan<char> value,
        Iso20022CharacterSet characterSet,
        bool allowMultiline = false)
    {
        if (value.IsEmpty)
            return Iso20022CharsetValidationResult.Valid;

        return characterSet switch
        {
            Iso20022CharacterSet.FinX => ValidateFinXChars(value, allowMultiline),
            Iso20022CharacterSet.ExtendedUtf8 => ValidateExtendedUtf8Chars(value, allowMultiline),
            _ => throw new ArgumentOutOfRangeException(nameof(characterSet)),
        };
    }

    /// <summary>Validates UTF-8 byte data against the specified ISO 20022 character set.</summary>
    public static Iso20022CharsetValidationResult Validate(
        ReadOnlySpan<byte> utf8Value,
        Iso20022CharacterSet characterSet,
        bool allowMultiline = false)
    {
        if (utf8Value.IsEmpty)
            return Iso20022CharsetValidationResult.Valid;

        return characterSet switch
        {
            Iso20022CharacterSet.FinX => ValidateFinXUtf8(utf8Value, allowMultiline),
            Iso20022CharacterSet.ExtendedUtf8 => ValidateExtendedUtf8Bytes(utf8Value, allowMultiline),
            _ => throw new ArgumentOutOfRangeException(nameof(characterSet)),
        };
    }

    /// <summary>Ensures UTF-16 text satisfies <paramref name="characterSet"/>, throwing <see cref="Iso20022ValidationException"/> otherwise.</summary>
    public static void EnsureValid(
        ReadOnlySpan<char> value,
        Iso20022CharacterSet characterSet,
        bool allowMultiline = false,
        string elementPath = "")
    {
        Iso20022CharsetValidationResult result = Validate(value, characterSet, allowMultiline);
        if (!result.IsValid)
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.CharacterSetViolation,
                result.ErrorMessage!,
                elementPath,
                result.Position,
                result.OffendingCodePoint);
        }
    }

    /// <summary>Ensures UTF-8 text satisfies <paramref name="characterSet"/>, throwing <see cref="Iso20022ValidationException"/> otherwise.</summary>
    public static void EnsureValid(
        ReadOnlySpan<byte> utf8Value,
        Iso20022CharacterSet characterSet,
        bool allowMultiline = false,
        string elementPath = "")
    {
        Iso20022CharsetValidationResult result = Validate(utf8Value, characterSet, allowMultiline);
        if (!result.IsValid)
        {
            throw new Iso20022ValidationException(
                Iso20022ErrorCode.CharacterSetViolation,
                result.ErrorMessage!,
                elementPath,
                result.Position,
                result.OffendingCodePoint);
        }
    }

    private static Iso20022CharsetValidationResult ValidateFinXChars(ReadOnlySpan<char> value, bool allowMultiline)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c >= 0x80 || !IsFinXByte((byte)c, allowMultiline))
            {
                return Iso20022CharsetValidationResult.Invalid(
                    i,
                    c,
                    string.Create(CultureInfo.InvariantCulture, $"Character U+{((int)c):X4} at position {i} is not permitted in ISO 20022 FIN-X."));
            }
        }
        return Iso20022CharsetValidationResult.Valid;
    }

    private static Iso20022CharsetValidationResult ValidateFinXUtf8(ReadOnlySpan<byte> utf8Value, bool allowMultiline)
    {
        SearchValues<byte> allowed = allowMultiline ? s_finXMultiLine : s_finXSingleLine;
        int badIndex = utf8Value.IndexOfAnyExcept(allowed);
        if (badIndex < 0)
            return Iso20022CharsetValidationResult.Valid;

        // Decode rune at badIndex for accurate code point reporting without echoing payload.
        OperationStatus status = Rune.DecodeFromUtf8(utf8Value[badIndex..], out Rune rune, out _);
        int codePoint = status == OperationStatus.Done ? rune.Value : utf8Value[badIndex];
        return Iso20022CharsetValidationResult.Invalid(
            badIndex,
            codePoint,
            string.Create(CultureInfo.InvariantCulture, $"Code point U+{codePoint:X4} at byte offset {badIndex} is not permitted in ISO 20022 FIN-X."));
    }

    private static Iso20022CharsetValidationResult ValidateExtendedUtf8Chars(ReadOnlySpan<char> value, bool allowMultiline)
    {
        int index = 0;
        while (index < value.Length)
        {
            char c = value[index];
            // Fast path for printable ASCII
            if (c >= 0x20 && c <= 0x7E)
            {
                index++;
                continue;
            }

            if (allowMultiline && (c == '\r' || c == '\n'))
            {
                index++;
                continue;
            }

            OperationStatus status = Rune.DecodeFromUtf16(value[index..], out Rune rune, out int consumed);
            if (status != OperationStatus.Done)
            {
                return Iso20022CharsetValidationResult.Invalid(
                    index,
                    c,
                    string.Create(CultureInfo.InvariantCulture, $"Unpaired surrogate U+{((int)c):X4} at position {index} is prohibited in ISO 20022 Extended UTF-8."));
            }

            if (!IsAllowedExtendedUtf8Rune(rune, allowMultiline))
            {
                return Iso20022CharsetValidationResult.Invalid(
                    index,
                    rune.Value,
                    string.Create(CultureInfo.InvariantCulture, $"Code point U+{rune.Value:X4} at position {index} is not permitted in ISO 20022 Extended UTF-8."));
            }

            index += consumed;
        }
        return Iso20022CharsetValidationResult.Valid;
    }

    private static Iso20022CharsetValidationResult ValidateExtendedUtf8Bytes(ReadOnlySpan<byte> utf8Value, bool allowMultiline)
    {
        int index = 0;
        while (index < utf8Value.Length)
        {
            byte b = utf8Value[index];
            // Fast path for printable ASCII
            if (b >= 0x20 && b <= 0x7E)
            {
                index++;
                continue;
            }

            if (allowMultiline && (b == (byte)'\r' || b == (byte)'\n'))
            {
                index++;
                continue;
            }

            OperationStatus status = Rune.DecodeFromUtf8(utf8Value[index..], out Rune rune, out int consumed);
            if (status != OperationStatus.Done)
            {
                return Iso20022CharsetValidationResult.Invalid(
                    index,
                    b,
                    string.Create(CultureInfo.InvariantCulture, $"Invalid UTF-8 byte sequence (0x{b:X2}) at byte offset {index} is prohibited in ISO 20022 Extended UTF-8."));
            }

            if (!IsAllowedExtendedUtf8Rune(rune, allowMultiline))
            {
                return Iso20022CharsetValidationResult.Invalid(
                    index,
                    rune.Value,
                    string.Create(CultureInfo.InvariantCulture, $"Code point U+{rune.Value:X4} at byte offset {index} is not permitted in ISO 20022 Extended UTF-8."));
            }

            index += consumed;
        }
        return Iso20022CharsetValidationResult.Valid;
    }

    private static bool IsFinXByte(byte b, bool allowMultiline) =>
        (b >= '0' && b <= '9') ||
        (b >= 'A' && b <= 'Z') ||
        (b >= 'a' && b <= 'z') ||
        b is (byte)'/' or (byte)'-' or (byte)'?' or (byte)':' or (byte)'(' or (byte)')' or
             (byte)'.' or (byte)',' or (byte)'\'' or (byte)'+' or (byte)' ' ||
        (allowMultiline && b is (byte)'\r' or (byte)'\n');

    private static bool IsAllowedExtendedUtf8Rune(Rune rune, bool allowMultiline)
    {
        int value = rune.Value;

        // C0 controls (0x00..0x1F)
        if (value < 0x20)
            return allowMultiline && (value == '\r' || value == '\n');

        // Printable ASCII
        if (value <= 0x7E)
            return true;

        // DEL (0x7F) and C1 controls (0x80..0x9F)
        if (value <= 0x9F)
            return false;

        // Non-BMP code points (emojis, supplementary pictographs, astral plane)
        if (value > 0xFFFF)
            return false;

        // Private Use Area (U+E000..U+F8FF)
        if (value >= 0xE000 && value <= 0xF8FF)
            return false;

        // Variation selectors (U+FE00..U+FE0F) and specials/noncharacters (U+FDD0..U+FDEF, U+FFF0..U+FFFF)
        if ((value >= 0xFDD0 && value <= 0xFDEF) ||
            (value >= 0xFE00 && value <= 0xFE0F) ||
            value >= 0xFFF0)
        {
            return false;
        }

        // Common BMP emoji / pictograph symbol blocks (Misc Technical, Misc Symbols, Dingbats, Misc Symbols & Arrows)
        if ((value >= 0x2300 && value <= 0x23FF) ||
            (value >= 0x2600 && value <= 0x27BF) ||
            (value >= 0x2B00 && value <= 0x2BFF))
        {
            return false;
        }

        UnicodeCategory cat = Rune.GetUnicodeCategory(rune);
        return cat is not (
            UnicodeCategory.Control or
            UnicodeCategory.Format or
            UnicodeCategory.Surrogate or
            UnicodeCategory.PrivateUse or
            UnicodeCategory.OtherNotAssigned);
    }
}
