using System.Reflection;
using System.Text;
using System.Text.Xml.Iso20022;
using Xunit;

namespace SystemTextXml.Iso20022.Tests;

public sealed class Iso20022CoreTests
{
    [Theory]
    [InlineData("ABC xyz 0123456789/-?:().,'+ ")]
    [InlineData("Invoice 2025-01/15 (Ref: A+B, C'D)?")]
    public void FinX_accepts_allowed_ascii(string input)
    {
        Iso20022CharsetValidationResult r1 = Iso20022CharsetValidator.Validate(input, Iso20022CharacterSet.FinX);
        Iso20022CharsetValidationResult r2 = Iso20022CharsetValidator.Validate(Encoding.UTF8.GetBytes(input), Iso20022CharacterSet.FinX);
        Assert.True(r1.IsValid);
        Assert.True(r2.IsValid);
    }

    [Fact]
    public void FinX_handles_multiline_opt_in_and_rejects_disallowed_chars_without_leaking_payload()
    {
        const string multiline = "Line 1\r\nLine 2";
        Assert.False(Iso20022CharsetValidator.Validate(multiline, Iso20022CharacterSet.FinX, allowMultiline: false).IsValid);
        Assert.True(Iso20022CharsetValidator.Validate(multiline, Iso20022CharacterSet.FinX, allowMultiline: true).IsValid);
        Assert.True(Iso20022CharsetValidator.Validate(Encoding.UTF8.GetBytes(multiline), Iso20022CharacterSet.FinX, allowMultiline: true).IsValid);

        const string secretWithBadChar = "SECRET-TOKEN_123";
        Iso20022CharsetValidationResult bad = Iso20022CharsetValidator.Validate(secretWithBadChar, Iso20022CharacterSet.FinX);
        Assert.False(bad.IsValid);
        Assert.Equal(12, bad.Position);
        Assert.Equal('_', bad.OffendingCodePoint);
        Assert.DoesNotContain("SECRET-TOKEN", bad.ErrorMessage, StringComparison.Ordinal);

        Assert.False(Iso20022CharsetValidator.Validate("Muller \u00FC", Iso20022CharacterSet.FinX).IsValid);
        Assert.False(Iso20022CharsetValidator.Validate("Tab\there", Iso20022CharacterSet.FinX).IsValid);
        Assert.False(Iso20022CharsetValidator.Validate("Ctrl\0here", Iso20022CharacterSet.FinX).IsValid);
    }

    [Theory]
    [InlineData("Müller Straße 12, Zürich")]
    [InlineData("François Peña — Łódź, Ångström & Sør €100")]
    [InlineData("Valid ASCII 0123456789 !@#$%^&*(){}[]")]
    public void ExtendedUtf8_accepts_cbpr_extended_latin(string input)
    {
        Assert.True(Iso20022CharsetValidator.Validate(input, Iso20022CharacterSet.ExtendedUtf8).IsValid);
        Assert.True(Iso20022CharsetValidator.Validate(Encoding.UTF8.GetBytes(input), Iso20022CharacterSet.ExtendedUtf8).IsValid);
    }

    [Fact]
    public void ExtendedUtf8_rejects_controls_emojis_surrogates_private_use_and_unassigned()
    {
        // C0 / DEL / C1 controls
        Assert.False(Iso20022CharsetValidator.Validate("abc\u0001def", Iso20022CharacterSet.ExtendedUtf8).IsValid);
        Assert.False(Iso20022CharsetValidator.Validate("abc\u007Fdef", Iso20022CharacterSet.ExtendedUtf8).IsValid);
        Assert.False(Iso20022CharsetValidator.Validate("abc\u0085def", Iso20022CharacterSet.ExtendedUtf8).IsValid);

        // Non-BMP emoji
        Iso20022CharsetValidationResult emoji = Iso20022CharsetValidator.Validate("pay \U0001F600 now", Iso20022CharacterSet.ExtendedUtf8);
        Assert.False(emoji.IsValid);
        Assert.Equal(0x1F600, emoji.OffendingCodePoint);
        Assert.DoesNotContain("pay", emoji.ErrorMessage, StringComparison.Ordinal);

        // BMP emoji/dingbat
        Assert.False(Iso20022CharsetValidator.Validate("ok \u2705", Iso20022CharacterSet.ExtendedUtf8).IsValid);
        Assert.False(Iso20022CharsetValidator.Validate("sun \u2600", Iso20022CharacterSet.ExtendedUtf8).IsValid);

        // Unpaired surrogate
        string loneSurrogate = "ab" + '\uD800' + "cd";
        Assert.False(Iso20022CharsetValidator.Validate(loneSurrogate, Iso20022CharacterSet.ExtendedUtf8).IsValid);

        // Private Use Area
        Assert.False(Iso20022CharsetValidator.Validate("pua \uE000", Iso20022CharacterSet.ExtendedUtf8).IsValid);

        // Invalid UTF-8 bytes
        byte[] badUtf8 = [0x41, 0xFF, 0x42];
        Assert.False(Iso20022CharsetValidator.Validate(badUtf8, Iso20022CharacterSet.ExtendedUtf8).IsValid);
    }

    [Fact]
    public void DecimalValidator_enforces_exact_scale_precision_and_rejects_float_syntax()
    {
        // Currency minor-unit scale checks
        Assert.True(Iso20022DecimalValidator.Validate("10.12", "EUR").IsValid);
        Assert.True(Iso20022DecimalValidator.Validate("10.5", "USD").IsValid);
        Assert.True(Iso20022DecimalValidator.Validate("10", "GBP").IsValid);
        Assert.Equal(Iso20022ErrorCode.CurrencyScaleMismatch, Iso20022DecimalValidator.Validate("10.123", "EUR").ErrorCode);

        Assert.True(Iso20022DecimalValidator.Validate("1000", "JPY").IsValid);
        Assert.Equal(Iso20022ErrorCode.CurrencyScaleMismatch, Iso20022DecimalValidator.Validate("10.5", "JPY").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.CurrencyScaleMismatch, Iso20022DecimalValidator.Validate("10.0", "JPY").ErrorCode);

        Assert.True(Iso20022DecimalValidator.Validate("12.345", "KWD").IsValid);
        Assert.True(Iso20022DecimalValidator.Validate("12.345", "BHD").IsValid);
        Assert.Equal(Iso20022ErrorCode.CurrencyScaleMismatch, Iso20022DecimalValidator.Validate("12.3456", "KWD").ErrorCode);

        // Exact > 15-digit value that IEEE-754 double would silently round
        Assert.True(Iso20022DecimalValidator.Validate("9999999999999999.99", "EUR").IsValid);
        // 19 digits exceeds default MaxTotalDigits = 18
        Assert.Equal(Iso20022ErrorCode.DecimalPrecisionExceeded, Iso20022DecimalValidator.Validate("12345678901234567.89", "EUR").ErrorCode);

        // Reject scientific notation, NaN, INF, leading +, whitespace, bare dot
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("1e5", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("1E-2", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("NaN", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("INF", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("-INF", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("+10.00", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate(".50", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate("10.", "USD").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate(" 10.00", "USD").ErrorCode);

        // Sign & zero policy
        Assert.Equal(Iso20022ErrorCode.AmountSignViolation, Iso20022DecimalValidator.Validate("-10.00", "EUR").ErrorCode);
        Assert.Equal(Iso20022ErrorCode.AmountSignViolation, Iso20022DecimalValidator.Validate("-0.00", "EUR").ErrorCode);
        var allowNeg = new Iso20022DecimalOptions { AllowNegative = true, AllowZero = false, AllowLeadingPlus = true };
        Assert.True(Iso20022DecimalValidator.Validate("-10.00", "EUR", allowNeg).IsValid);
        Assert.True(Iso20022DecimalValidator.Validate("+10.00", "EUR", allowNeg).IsValid);
        Assert.Equal(Iso20022ErrorCode.AmountSignViolation, Iso20022DecimalValidator.Validate("0.00", "EUR", allowNeg).ErrorCode);

        // Unknown currency
        Assert.Equal(Iso20022ErrorCode.UnknownCurrencyCode, Iso20022DecimalValidator.Validate("10.00", "ZZZ").ErrorCode);

        // UTF-8 overload
        Assert.True(Iso20022DecimalValidator.Validate("123.45"u8, "USD"u8).IsValid);
        Assert.Equal(Iso20022ErrorCode.CurrencyScaleMismatch, Iso20022DecimalValidator.Validate("123.4"u8, "JPY"u8).ErrorCode);

        // >128-byte non-numeric garbage must report DecimalFormatViolation, not DecimalPrecisionExceeded
        byte[] garbage = Encoding.ASCII.GetBytes(new string('X', 200));
        Assert.Equal(Iso20022ErrorCode.DecimalFormatViolation, Iso20022DecimalValidator.Validate(garbage, "USD"u8).ErrorCode);
        byte[] longDigits = Encoding.ASCII.GetBytes(new string('1', 200));
        Assert.Equal(Iso20022ErrorCode.DecimalPrecisionExceeded, Iso20022DecimalValidator.Validate(longDigits, "USD"u8).ErrorCode);
    }

    [Fact]
    public void DateTimeValidator_normalizes_to_utc_and_rejects_naive_or_invalid_timestamps()
    {
        DateTimeOffset z = Iso20022DateTimeValidator.ParseUtc("2025-03-15T14:30:45Z");
        Assert.Equal(TimeSpan.Zero, z.Offset);
        Assert.Equal(new DateTimeOffset(2025, 3, 15, 14, 30, 45, TimeSpan.Zero), z);

        DateTimeOffset plus = Iso20022DateTimeValidator.ParseUtc("2025-03-15T16:30:45.123+02:00");
        Assert.Equal(TimeSpan.Zero, plus.Offset);
        Assert.Equal(14, plus.Hour);
        Assert.Equal(123, plus.Millisecond);

        DateTimeOffset minus = Iso20022DateTimeValidator.ParseUtc("2025-03-15T09:30:45-05:00"u8);
        Assert.Equal(14, minus.Hour);
        Assert.Equal(TimeSpan.Zero, minus.Offset);

        // Reject naive timestamps lacking timezone
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45", out _, out Iso20022ValidationDiagnostic? err1));
        Assert.Equal(Iso20022ErrorCode.TimezoneRequired, err1!.ErrorCode);

        // Reject invalid date/time/offset/casing
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-02-29T10:00:00Z", out _, out _));
        Assert.True(Iso20022DateTimeValidator.TryParseUtc("2024-02-29T10:00:00Z", out _, out _));
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-03-15t14:30:45Z", out _, out _));
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45z", out _, out _));
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45+15:00", out _, out _));
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-03-15T24:00:00Z", out _, out _));

        // Sub-100ns fractional digits: reject non-zero, allow trailing zero
        Assert.True(Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45.12345670Z", out _, out _));
        Assert.False(Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45.12345678Z", out _, out Iso20022ValidationDiagnostic? subTickErr));
        Assert.Equal(Iso20022ErrorCode.DateTimeFormatViolation, subTickErr!.ErrorCode);
    }

    [Fact]
    public void CodeListProvider_supports_offline_lookup_and_custom_immutable_snapshots()
    {
        Iso20022CodeListProvider defaults = Iso20022CodeListProvider.Default;
        Assert.True(defaults.TryGetCurrencyMinorUnitDigits("EUR", out int eur));
        Assert.Equal(2, eur);
        Assert.True(defaults.TryGetCurrencyMinorUnitDigits("JPY", out int jpy));
        Assert.Equal(0, jpy);
        Assert.True(defaults.TryGetCurrencyMinorUnitDigits("KWD", out int kwd));
        Assert.Equal(3, kwd);
        Assert.False(defaults.TryGetCurrency("XYZ", out _));

        Assert.True(defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "SALA"));
        Assert.False(defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "NOPE"));
        Assert.True(defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalReturnReason1Code, "AC01"u8));
        Assert.True(defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalClearingSystemIdentification1Code, "USABA"));

        // Custom immutable override snapshot without mutating Default
        Iso20022CodeListProvider custom = defaults.ToBuilder()
            .SetCurrency("XTS", 4)
            .AddExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "Z999")
            .Build();

        Assert.True(custom.TryGetCurrencyMinorUnitDigits("XTS", out int xts));
        Assert.Equal(4, xts);
        Assert.False(defaults.TryGetCurrency("XTS", out _));
        Assert.True(custom.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "Z999"));
        Assert.False(defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "Z999"));
    }

    [Fact]
    public void Iso20022_assembly_has_zero_SystemXml_references()
    {
        Assembly asm = typeof(Iso20022EnvelopeReader).Assembly;
        AssemblyName[] refs = asm.GetReferencedAssemblies();
        Assert.DoesNotContain(refs, r => r.Name is not null && r.Name.StartsWith("System.Xml", StringComparison.Ordinal));
        Assert.DoesNotContain(refs, r => string.Equals(r.Name, "System.Security.Cryptography.Xml", StringComparison.Ordinal));
    }
}
