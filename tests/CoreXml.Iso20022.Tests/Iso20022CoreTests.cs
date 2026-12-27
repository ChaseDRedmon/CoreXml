using System.Reflection;
using System.Text;
using CoreXml.Iso20022;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Iso20022.Tests;

public sealed class Iso20022CoreTests
{
    [TestCase("ABC xyz 0123456789/-?:().,'+ ")]
    [TestCase("Invoice 2025-01/15 (Ref: A+B, C'D)?")]
    public void FinX_accepts_allowed_ascii(string input)
    {
        Iso20022CharsetValidationResult r1 = Iso20022CharsetValidator.Validate(input, Iso20022CharacterSet.FinX);
        Iso20022CharsetValidationResult r2 = Iso20022CharsetValidator.Validate(Encoding.UTF8.GetBytes(input), Iso20022CharacterSet.FinX);
        r1.IsValid.ShouldBeTrue();
        r2.IsValid.ShouldBeTrue();
    }

    [Test]
    public void FinX_handles_multiline_opt_in_and_rejects_disallowed_chars_without_leaking_payload()
    {
        const string multiline = "Line 1\r\nLine 2";
        Iso20022CharsetValidator.Validate(multiline, Iso20022CharacterSet.FinX, allowMultiline: false).IsValid.ShouldBeFalse();
        Iso20022CharsetValidator.Validate(multiline, Iso20022CharacterSet.FinX, allowMultiline: true).IsValid.ShouldBeTrue();
        Iso20022CharsetValidator.Validate(Encoding.UTF8.GetBytes(multiline), Iso20022CharacterSet.FinX, allowMultiline: true).IsValid.ShouldBeTrue();

        const string secretWithBadChar = "SECRET-TOKEN_123";
        Iso20022CharsetValidationResult bad = Iso20022CharsetValidator.Validate(secretWithBadChar, Iso20022CharacterSet.FinX);
        bad.IsValid.ShouldBeFalse();
        bad.Position.ShouldBe(12);
        bad.OffendingCodePoint.ShouldBe('_');
        bad.ErrorMessage.ShouldNotBeNull().ShouldNotContain("SECRET-TOKEN", Shouldly.Case.Sensitive);

        Iso20022CharsetValidator.Validate("Muller \u00FC", Iso20022CharacterSet.FinX).IsValid.ShouldBeFalse();
        Iso20022CharsetValidator.Validate("Tab\there", Iso20022CharacterSet.FinX).IsValid.ShouldBeFalse();
        Iso20022CharsetValidator.Validate("Ctrl\0here", Iso20022CharacterSet.FinX).IsValid.ShouldBeFalse();
    }
    [TestCase("Müller Straße 12, Zürich")]
    [TestCase("François Peña — Łódź, Ångström & Sør €100")]
    [TestCase("Valid ASCII 0123456789 !@#$%^&*(){}[]")]
    public void ExtendedUtf8_accepts_cbpr_extended_latin(string input)
    {
        Iso20022CharsetValidator.Validate(input, Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeTrue();
        Iso20022CharsetValidator.Validate(Encoding.UTF8.GetBytes(input), Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeTrue();
    }

    [Test]
    public void ExtendedUtf8_rejects_controls_emojis_surrogates_private_use_and_unassigned()
    {
        // C0 / DEL / C1 controls
        Iso20022CharsetValidator.Validate("abc\u0001def", Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();
        Iso20022CharsetValidator.Validate("abc\u007Fdef", Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();
        Iso20022CharsetValidator.Validate("abc\u0085def", Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();

        // Non-BMP emoji
        Iso20022CharsetValidationResult emoji = Iso20022CharsetValidator.Validate("pay \U0001F600 now", Iso20022CharacterSet.ExtendedUtf8);
        emoji.IsValid.ShouldBeFalse();
        emoji.OffendingCodePoint.ShouldBe(0x1F600);
        emoji.ErrorMessage.ShouldNotBeNull().ShouldNotContain("pay", Shouldly.Case.Sensitive);

        // BMP emoji/dingbat
        Iso20022CharsetValidator.Validate("ok \u2705", Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();
        Iso20022CharsetValidator.Validate("sun \u2600", Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();

        // Unpaired surrogate
        string loneSurrogate = "ab" + '\uD800' + "cd";
        Iso20022CharsetValidator.Validate(loneSurrogate, Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();

        // Private Use Area
        Iso20022CharsetValidator.Validate("pua \uE000", Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();

        // Invalid UTF-8 bytes
        byte[] badUtf8 = [0x41, 0xFF, 0x42];
        Iso20022CharsetValidator.Validate(badUtf8, Iso20022CharacterSet.ExtendedUtf8).IsValid.ShouldBeFalse();
    }

    [Test]
    public void DecimalValidator_enforces_exact_scale_precision_and_rejects_float_syntax()
    {
        // Currency minor-unit scale checks
        Iso20022DecimalValidator.Validate("10.12", "EUR").IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("10.5", "USD").IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("10", "GBP").IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("10.123", "EUR").ErrorCode.ShouldBe(Iso20022ErrorCode.CurrencyScaleMismatch);

        Iso20022DecimalValidator.Validate("1000", "JPY").IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("10.5", "JPY").ErrorCode.ShouldBe(Iso20022ErrorCode.CurrencyScaleMismatch);
        Iso20022DecimalValidator.Validate("10.0", "JPY").ErrorCode.ShouldBe(Iso20022ErrorCode.CurrencyScaleMismatch);

        Iso20022DecimalValidator.Validate("12.345", "KWD").IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("12.345", "BHD").IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("12.3456", "KWD").ErrorCode.ShouldBe(Iso20022ErrorCode.CurrencyScaleMismatch);

        // Exact > 15-digit value that IEEE-754 double would silently round
        Iso20022DecimalValidator.Validate("9999999999999999.99", "EUR").IsValid.ShouldBeTrue();
        // 19 digits exceeds default MaxTotalDigits = 18
        Iso20022DecimalValidator.Validate("12345678901234567.89", "EUR").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalPrecisionExceeded);

        // Reject scientific notation, NaN, INF, leading +, whitespace, bare dot
        Iso20022DecimalValidator.Validate("1e5", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate("1E-2", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate("NaN", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate("INF", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate("-INF", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate("+10.00", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate(".50", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate("10.", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        Iso20022DecimalValidator.Validate(" 10.00", "USD").ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);

        // Sign & zero policy
        Iso20022DecimalValidator.Validate("-10.00", "EUR").ErrorCode.ShouldBe(Iso20022ErrorCode.AmountSignViolation);
        Iso20022DecimalValidator.Validate("-0.00", "EUR").ErrorCode.ShouldBe(Iso20022ErrorCode.AmountSignViolation);
        var allowNeg = new Iso20022DecimalOptions { AllowNegative = true, AllowZero = false, AllowLeadingPlus = true };
        Iso20022DecimalValidator.Validate("-10.00", "EUR", allowNeg).IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("+10.00", "EUR", allowNeg).IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("0.00", "EUR", allowNeg).ErrorCode.ShouldBe(Iso20022ErrorCode.AmountSignViolation);

        // Unknown currency
        Iso20022DecimalValidator.Validate("10.00", "ZZZ").ErrorCode.ShouldBe(Iso20022ErrorCode.UnknownCurrencyCode);

        // UTF-8 overload
        Iso20022DecimalValidator.Validate("123.45"u8, "USD"u8).IsValid.ShouldBeTrue();
        Iso20022DecimalValidator.Validate("123.4"u8, "JPY"u8).ErrorCode.ShouldBe(Iso20022ErrorCode.CurrencyScaleMismatch);

        // >128-byte non-numeric garbage must report DecimalFormatViolation, not DecimalPrecisionExceeded
        byte[] garbage = Encoding.ASCII.GetBytes(new string('X', 200));
        Iso20022DecimalValidator.Validate(garbage, "USD"u8).ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalFormatViolation);
        byte[] longDigits = Encoding.ASCII.GetBytes(new string('1', 200));
        Iso20022DecimalValidator.Validate(longDigits, "USD"u8).ErrorCode.ShouldBe(Iso20022ErrorCode.DecimalPrecisionExceeded);
    }

    [Test]
    public void DateTimeValidator_normalizes_to_utc_and_rejects_naive_or_invalid_timestamps()
    {
        DateTimeOffset z = Iso20022DateTimeValidator.ParseUtc("2025-03-15T14:30:45Z");
        z.Offset.ShouldBe(TimeSpan.Zero);
        z.ShouldBe(new DateTimeOffset(2025, 3, 15, 14, 30, 45, TimeSpan.Zero));

        DateTimeOffset plus = Iso20022DateTimeValidator.ParseUtc("2025-03-15T16:30:45.123+02:00");
        plus.Offset.ShouldBe(TimeSpan.Zero);
        plus.Hour.ShouldBe(14);
        plus.Millisecond.ShouldBe(123);

        DateTimeOffset minus = Iso20022DateTimeValidator.ParseUtc("2025-03-15T09:30:45-05:00"u8);
        minus.Hour.ShouldBe(14);
        minus.Offset.ShouldBe(TimeSpan.Zero);

        // Reject naive timestamps lacking timezone
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45", out _, out Iso20022ValidationDiagnostic? err1).ShouldBeFalse();
        err1!.ErrorCode.ShouldBe(Iso20022ErrorCode.TimezoneRequired);

        // Reject invalid date/time/offset/casing
        Iso20022DateTimeValidator.TryParseUtc("2025-02-29T10:00:00Z", out _, out _).ShouldBeFalse();
        Iso20022DateTimeValidator.TryParseUtc("2024-02-29T10:00:00Z", out _, out _).ShouldBeTrue();
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15t14:30:45Z", out _, out _).ShouldBeFalse();
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45z", out _, out _).ShouldBeFalse();
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45+15:00", out _, out _).ShouldBeFalse();
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15T24:00:00Z", out _, out _).ShouldBeFalse();

        // Sub-100ns fractional digits: reject non-zero, allow trailing zero
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45.12345670Z", out _, out _).ShouldBeTrue();
        Iso20022DateTimeValidator.TryParseUtc("2025-03-15T14:30:45.12345678Z", out _, out Iso20022ValidationDiagnostic? subTickErr).ShouldBeFalse();
        subTickErr!.ErrorCode.ShouldBe(Iso20022ErrorCode.DateTimeFormatViolation);
    }

    [Test]
    public void CodeListProvider_supports_offline_lookup_and_custom_immutable_snapshots()
    {
        Iso20022CodeListProvider defaults = Iso20022CodeListProvider.Default;
        defaults.TryGetCurrencyMinorUnitDigits("EUR", out int eur).ShouldBeTrue();
        eur.ShouldBe(2);
        defaults.TryGetCurrencyMinorUnitDigits("JPY", out int jpy).ShouldBeTrue();
        jpy.ShouldBe(0);
        defaults.TryGetCurrencyMinorUnitDigits("KWD", out int kwd).ShouldBeTrue();
        kwd.ShouldBe(3);
        defaults.TryGetCurrency("XYZ", out _).ShouldBeFalse();

        defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "SALA").ShouldBeTrue();
        defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "NOPE").ShouldBeFalse();
        defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalReturnReason1Code, "AC01"u8).ShouldBeTrue();
        defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalClearingSystemIdentification1Code, "USABA").ShouldBeTrue();

        // Custom immutable override snapshot without mutating Default
        Iso20022CodeListProvider custom = defaults.ToBuilder()
            .SetCurrency("XTS", 4)
            .AddExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "Z999")
            .Build();

        custom.TryGetCurrencyMinorUnitDigits("XTS", out int xts).ShouldBeTrue();
        xts.ShouldBe(4);
        defaults.TryGetCurrency("XTS", out _).ShouldBeFalse();
        custom.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "Z999").ShouldBeTrue();
        defaults.IsValidExternalCode(Iso20022CodeListProvider.ExternalPurpose1Code, "Z999").ShouldBeFalse();
    }

    [Test]
    public void Iso20022_assembly_has_zero_SystemXml_references()
    {
        Assembly asm = typeof(Iso20022EnvelopeReader).Assembly;
        AssemblyName[] refs = asm.GetReferencedAssemblies();
        refs.Any(r => r.Name is not null && r.Name.StartsWith("System.Xml", StringComparison.Ordinal)).ShouldBeFalse();
        refs.Any(r => string.Equals(r.Name, "System.Security.Cryptography.Xml", StringComparison.Ordinal)).ShouldBeFalse();
    }
}
