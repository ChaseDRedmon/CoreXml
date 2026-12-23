using System.Globalization;
using CoreXml.Internal;

namespace CoreXml.Iso20022;

/// <summary>Options controlling exact lexical ISO 20022 <c>xs:decimal</c> validation.</summary>
public sealed class Iso20022DecimalOptions
{
    /// <summary>Gets the default profile matching ISO 20022 <c>ActiveCurrencyAndAmount</c> (max 18 total digits, max 5 fraction digits, non-negative, no leading <c>+</c>).</summary>
    public static Iso20022DecimalOptions ActiveCurrencyAndAmount { get; } = new()
    {
        MaxTotalDigits = 18,
        MaxFractionDigits = 5,
        AllowLeadingPlus = false,
        AllowNegative = false,
        AllowZero = true,
    };

    /// <summary>Gets or initializes the maximum number of digits (integer + fraction combined). Defaults to 18.</summary>
    public int MaxTotalDigits
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            field = value;
        }
    } = 18;

    /// <summary>Gets or initializes an optional upper bound on fraction digits independent of currency scale.</summary>
    public int? MaxFractionDigits
    {
        get;
        init
        {
            if (value is < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    } = 5;

    /// <summary>Gets or initializes whether a leading <c>+</c> sign is permitted. Defaults to <see langword="false"/>.</summary>
    public bool AllowLeadingPlus { get; init; }

    /// <summary>Gets or initializes whether negative values are permitted. Defaults to <see langword="false"/>.</summary>
    public bool AllowNegative { get; init; }

    /// <summary>Gets or initializes whether zero values are permitted. Defaults to <see langword="true"/>.</summary>
    public bool AllowZero { get; init; } = true;

    /// <summary>Gets or initializes the offline code list snapshot used to enforce currency minor-unit scales.</summary>
    public Iso20022CodeListProvider CodeListProvider
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = Iso20022CodeListProvider.Default;
}

/// <summary>Zero-allocation result returned by <see cref="Iso20022DecimalValidator"/>.</summary>
public readonly struct Iso20022DecimalValidationResult
{
    /// <summary>Gets whether the decimal value passed all lexical, precision, sign, and currency-scale rules.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the structured error code, or <see cref="Iso20022ErrorCode.None"/> when valid.</summary>
    public Iso20022ErrorCode ErrorCode { get; }

    /// <summary>Gets the total number of written digits (integer + fraction).</summary>
    public int TotalDigits { get; }

    /// <summary>Gets the number of written fractional digits.</summary>
    public int FractionDigits { get; }

    /// <summary>Gets whether the lexical value carries a leading minus sign.</summary>
    public bool IsNegative { get; }

    /// <summary>Gets whether all written digits are zero.</summary>
    public bool IsZero { get; }

    /// <summary>Gets a non-sensitive diagnostic message (never echoing amount values), or <see langword="null"/> when valid.</summary>
    public string? ErrorMessage { get; }

    internal Iso20022DecimalValidationResult(
        bool isValid,
        Iso20022ErrorCode errorCode,
        int totalDigits,
        int fractionDigits,
        bool isNegative,
        bool isZero,
        string? errorMessage)
    {
        IsValid = isValid;
        ErrorCode = errorCode;
        TotalDigits = totalDigits;
        FractionDigits = fractionDigits;
        IsNegative = isNegative;
        IsZero = isZero;
        ErrorMessage = errorMessage;
    }

    internal static Iso20022DecimalValidationResult Invalid(Iso20022ErrorCode code, string message, int totalDigits = 0, int fractionDigits = 0) =>
        new(false, code, totalDigits, fractionDigits, false, false, message);
}

/// <summary>
/// Performs exact lexical <c>xs:decimal</c> validation with zero binary <see cref="float"/> or <see cref="double"/> rounding.
/// Rejects scientific notation, <c>NaN</c>, <c>INF</c>, disallowed signs, excessive digit precision, and currency minor-unit mismatches.
/// </summary>
public static class Iso20022DecimalValidator
{
    /// <summary>Validates a UTF-16 lexical decimal amount, optionally enforcing an ISO 4217 currency minor-unit scale.</summary>
    public static Iso20022DecimalValidationResult Validate(
        ReadOnlySpan<char> lexicalValue,
        ReadOnlySpan<char> currencyCode = default,
        Iso20022DecimalOptions? options = null)
    {
        Iso20022DecimalOptions opts = options ?? Iso20022DecimalOptions.ActiveCurrencyAndAmount;
        if (lexicalValue.IsEmpty)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount cannot be empty.");

        int idx = 0;
        bool isNegative = false;
        char first = lexicalValue[0];
        if (first == '-')
        {
            isNegative = true;
            idx = 1;
        }
        else if (first == '+')
        {
            if (!opts.AllowLeadingPlus)
                return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Leading '+' sign is prohibited by the active ISO 20022 decimal profile.");
            idx = 1;
        }

        if (idx >= lexicalValue.Length)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount contains a sign without digits.");

        int intDigits = 0;
        int fracDigits = 0;
        bool seenDot = false;
        bool allZero = true;

        for (; idx < lexicalValue.Length; idx++)
        {
            char c = lexicalValue[idx];
            if (c >= '0' && c <= '9')
            {
                if (c != '0')
                    allZero = false;
                if (seenDot)
                    fracDigits++;
                else
                    intDigits++;
            }
            else if (c == '.' && !seenDot)
            {
                if (intDigits == 0)
                    return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount must include at least one integer digit before '.'.");
                seenDot = true;
            }
            else
            {
                return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount contains prohibited syntax (scientific notation, NaN, INF, whitespace, or non-ASCII character).");
            }
        }

        if (intDigits == 0 || (seenDot && fracDigits == 0))
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount must have digits on both sides of '.'.");

        int totalDigits = intDigits + fracDigits;
        if (totalDigits > opts.MaxTotalDigits)
        {
            return Iso20022DecimalValidationResult.Invalid(
                Iso20022ErrorCode.DecimalPrecisionExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Decimal amount has {totalDigits} total digits, exceeding limit {opts.MaxTotalDigits}."),
                totalDigits,
                fracDigits);
        }

        if (opts.MaxFractionDigits is int maxFrac && fracDigits > maxFrac)
        {
            return Iso20022DecimalValidationResult.Invalid(
                Iso20022ErrorCode.DecimalPrecisionExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Decimal amount has {fracDigits} fraction digits, exceeding limit {maxFrac}."),
                totalDigits,
                fracDigits);
        }

        if (!currencyCode.IsEmpty)
        {
            if (!opts.CodeListProvider.TryGetCurrency(currencyCode, out Iso20022CurrencyInfo currency))
            {
                return Iso20022DecimalValidationResult.Invalid(
                    Iso20022ErrorCode.UnknownCurrencyCode,
                    "Currency code is not present in the configured offline ISO 4217 code list snapshot.",
                    totalDigits,
                    fracDigits);
            }

            if (fracDigits > currency.MinorUnitDigits)
            {
                return Iso20022DecimalValidationResult.Invalid(
                    Iso20022ErrorCode.CurrencyScaleMismatch,
                    string.Create(CultureInfo.InvariantCulture, $"Amount fraction scale ({fracDigits}) exceeds currency {currency.Code} minor-unit scale ({currency.MinorUnitDigits})."),
                    totalDigits,
                    fracDigits);
            }
        }

        if (isNegative && !allZero && !opts.AllowNegative)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.AmountSignViolation, "Negative amounts are prohibited by the active ISO 20022 decimal profile.", totalDigits, fracDigits);

        if (isNegative && allZero && !opts.AllowNegative)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.AmountSignViolation, "Signed negative zero is prohibited by the active ISO 20022 decimal profile.", totalDigits, fracDigits);

        if (allZero && !opts.AllowZero)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.AmountSignViolation, "Zero amounts are prohibited by the active ISO 20022 decimal profile.", totalDigits, fracDigits);

        return new Iso20022DecimalValidationResult(true, Iso20022ErrorCode.None, totalDigits, fracDigits, isNegative, allZero, null);
    }

    /// <summary>Validates a UTF-8 lexical decimal amount, optionally enforcing an ISO 4217 currency minor-unit scale.</summary>
    public static Iso20022DecimalValidationResult Validate(
        ReadOnlySpan<byte> utf8LexicalValue,
        ReadOnlySpan<byte> utf8CurrencyCode = default,
        Iso20022DecimalOptions? options = null)
    {
        if (utf8LexicalValue.IsEmpty)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount cannot be empty.");

        if (utf8LexicalValue.Length > 128)
        {
            for (int i = 0; i < utf8LexicalValue.Length; i++)
            {
                byte b = utf8LexicalValue[i];
                if (!((b >= '0' && b <= '9') || b is (byte)'.' or (byte)'-' or (byte)'+'))
                    return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount contains prohibited syntax.");
            }
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalPrecisionExceeded, "Decimal amount exceeds maximum lexical length.");
        }

        StackBuffer128<char> valueCharsStorage = default;
        Span<char> valueChars = valueCharsStorage.AsSpan(utf8LexicalValue.Length);
        for (int i = 0; i < utf8LexicalValue.Length; i++)
        {
            byte b = utf8LexicalValue[i];
            if (b >= 0x80)
                return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.DecimalFormatViolation, "Decimal amount contains non-ASCII byte.");
            valueChars[i] = (char)b;
        }

        if (utf8CurrencyCode.IsEmpty)
            return Validate(valueChars, default, options);

        if (utf8CurrencyCode.Length != 3)
            return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.UnknownCurrencyCode, "Currency code must be exactly 3 uppercase ASCII letters.");

        StackBuffer4<char> ccyCharsStorage = default;
        Span<char> ccyChars = ccyCharsStorage.AsSpan(3);
        for (int i = 0; i < 3; i++)
        {
            byte b = utf8CurrencyCode[i];
            if (b >= 0x80)
                return Iso20022DecimalValidationResult.Invalid(Iso20022ErrorCode.UnknownCurrencyCode, "Currency code must contain uppercase ASCII letters only.");
            ccyChars[i] = (char)b;
        }

        return Validate(valueChars, ccyChars, options);
    }

    /// <summary>Ensures a lexical decimal amount satisfies all rules, throwing <see cref="Iso20022ValidationException"/> otherwise.</summary>
    public static void EnsureValid(
        ReadOnlySpan<char> lexicalValue,
        ReadOnlySpan<char> currencyCode = default,
        Iso20022DecimalOptions? options = null,
        string elementPath = "")
    {
        Iso20022DecimalValidationResult result = Validate(lexicalValue, currencyCode, options);
        if (!result.IsValid)
            throw new Iso20022ValidationException(result.ErrorCode, result.ErrorMessage!, elementPath);
    }

    /// <summary>Ensures a UTF-8 lexical decimal amount satisfies all rules, throwing <see cref="Iso20022ValidationException"/> otherwise.</summary>
    public static void EnsureValid(
        ReadOnlySpan<byte> utf8LexicalValue,
        ReadOnlySpan<byte> utf8CurrencyCode = default,
        Iso20022DecimalOptions? options = null,
        string elementPath = "")
    {
        Iso20022DecimalValidationResult result = Validate(utf8LexicalValue, utf8CurrencyCode, options);
        if (!result.IsValid)
            throw new Iso20022ValidationException(result.ErrorCode, result.ErrorMessage!, elementPath);
    }
}
