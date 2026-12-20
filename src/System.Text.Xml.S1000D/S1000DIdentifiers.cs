using System.Text.Xml.Dom;

namespace System.Text.Xml.S1000D;

/// <summary>S1000D specification issue classification.</summary>
public enum S1000DIssue
{
    /// <summary>Unknown or unspecified issue.</summary>
    Unknown = 0,
    /// <summary>S1000D Issue 4.1.</summary>
    Issue41 = 41,
    /// <summary>S1000D Issue 4.2.</summary>
    Issue42 = 42,
    /// <summary>S1000D Issue 5.0 (supports 5-digit issue numbers).</summary>
    Issue50 = 50,
    /// <summary>S1000D Issue 6.0 (supports 5-digit issue numbers).</summary>
    Issue60 = 60,
}

/// <summary>Parsed S1000D Data Module Code (DMC), Issues 4.1 through 6.0.</summary>
public sealed record DmcCode(
    string ModelIdentCode,
    string SystemDiffCode,
    string SystemCode,
    string SubSystemCode,
    string SubSubSystemCode,
    string AssyCode,
    string DisassyCode,
    string DisassyCodeVariant,
    string InfoCode,
    string InfoCodeVariant,
    string ItemLocationCode,
    string? LearnCode = null,
    string? LearnEventCode = null,
    string? IssueNumber = null,
    string? InWork = null,
    string? LanguageIsoCode = null,
    string? CountryIsoCode = null)
{
    /// <summary>Gets a value indicating whether the DMC uses a 5-digit Issue 5.0/6.0 issue number.</summary>
    public bool HasExtendedIssueNumber => IssueNumber is { Length: 5 };

    /// <summary>Gets the minimum S1000D issue required for this identifier form.</summary>
    public S1000DIssue InferredMinimumIssue => HasExtendedIssueNumber ? S1000DIssue.Issue50 : S1000DIssue.Issue41;

    /// <summary>Formats the base canonical DMC without issue number, language, or file extension.</summary>
    public string ToCanonicalBaseCode()
    {
        string baseCode = string.Concat(
            "DMC-",
            ModelIdentCode, "-",
            SystemDiffCode, "-",
            SystemCode, "-",
            SubSystemCode, SubSubSystemCode, "-",
            AssyCode, "-",
            DisassyCode, DisassyCodeVariant, "-",
            InfoCode, InfoCodeVariant, "-",
            ItemLocationCode);
        return LearnCode is not null && LearnEventCode is not null
            ? string.Concat(baseCode, "-", LearnCode, LearnEventCode)
            : baseCode;
    }

    /// <summary>Formats the canonical DMC including optional issue and language suffixes.</summary>
    public string ToCanonicalCode()
    {
        string code = ToCanonicalBaseCode();
        if (IssueNumber is not null && InWork is not null)
            code = string.Concat(code, "_", IssueNumber, "-", InWork);
        if (LanguageIsoCode is not null && CountryIsoCode is not null)
            code = string.Concat(code, "_", LanguageIsoCode, "-", CountryIsoCode);
        return code;
    }

    /// <inheritdoc />
    public override string ToString() => ToCanonicalCode();
}

/// <summary>Parsed S1000D Publication Module Code (PMC), Issues 4.1 through 6.0.</summary>
public sealed record PmcCode(
    string ModelIdentCode,
    string PmIssuer,
    string PmNumber,
    string PmVolume,
    string? IssueNumber = null,
    string? InWork = null,
    string? LanguageIsoCode = null,
    string? CountryIsoCode = null)
{
    /// <summary>Gets a value indicating whether the PMC uses a 5-digit Issue 5.0/6.0 issue number.</summary>
    public bool HasExtendedIssueNumber => IssueNumber is { Length: 5 };

    /// <summary>Gets the minimum S1000D issue required for this identifier form.</summary>
    public S1000DIssue InferredMinimumIssue => HasExtendedIssueNumber ? S1000DIssue.Issue50 : S1000DIssue.Issue41;

    /// <summary>Formats the base canonical PMC without issue number or language suffixes.</summary>
    public string ToCanonicalBaseCode() =>
        string.Concat("PMC-", ModelIdentCode, "-", PmIssuer, "-", PmNumber, "-", PmVolume);

    /// <summary>Formats the canonical PMC including optional issue and language suffixes.</summary>
    public string ToCanonicalCode()
    {
        string code = ToCanonicalBaseCode();
        if (IssueNumber is not null && InWork is not null)
            code = string.Concat(code, "_", IssueNumber, "-", InWork);
        if (LanguageIsoCode is not null && CountryIsoCode is not null)
            code = string.Concat(code, "_", LanguageIsoCode, "-", CountryIsoCode);
        return code;
    }

    /// <inheritdoc />
    public override string ToString() => ToCanonicalCode();
}

/// <summary>Parsed S1000D Information Control Number (ICN), Issues 4.1 through 6.0.</summary>
public sealed record IcnCode(
    bool IsCageBased,
    string? ModelIdentCode,
    string? SystemDiffCode,
    string? SnsCode,
    string? OrigCode,
    string CageCode,
    string UniqueIdentifier,
    string? VariantCode,
    string IssueNumber,
    string SecurityClassification,
    string? FileExtension = null)
{
    /// <summary>Gets a value indicating whether the ICN uses a 5-digit Issue 5.0/6.0 issue number.</summary>
    public bool HasExtendedIssueNumber => IssueNumber.Length == 5;

    /// <summary>Gets the minimum S1000D issue required for this identifier form.</summary>
    public S1000DIssue InferredMinimumIssue => HasExtendedIssueNumber ? S1000DIssue.Issue50 : S1000DIssue.Issue41;

    /// <summary>Formats the canonical ICN string without file extension.</summary>
    public string ToCanonicalBaseCode()
    {
        if (IsCageBased)
        {
            return VariantCode is not null && OrigCode is not null
                ? string.Concat("ICN-", CageCode, "-", OrigCode, "-", UniqueIdentifier, "-", VariantCode, "-", IssueNumber, "-", SecurityClassification)
                : string.Concat("ICN-", CageCode, "-", UniqueIdentifier, "-", IssueNumber, "-", SecurityClassification);
        }

        return string.Concat(
            "ICN-",
            ModelIdentCode, "-",
            SystemDiffCode, "-",
            SnsCode, "-",
            OrigCode, "-",
            CageCode, "-",
            UniqueIdentifier, "-",
            VariantCode, "-",
            IssueNumber, "-",
            SecurityClassification);
    }

    /// <summary>Formats the canonical ICN string including optional file extension.</summary>
    public string ToCanonicalCode() =>
        FileExtension is not null ? string.Concat(ToCanonicalBaseCode(), ".", FileExtension) : ToCanonicalBaseCode();

    /// <inheritdoc />
    public override string ToString() => ToCanonicalCode();
}

internal static class S1000DIdentifierHelpers
{
    internal const int MaxIdentifierLength = 128;

    internal static bool HasForbiddenChars(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x21 || c >= 0x7F || c is '/' or '\\' or ':' or '?' or '#' or '%' or '"')
                return true;
        }

        return value.Contains("..", StringComparison.Ordinal);
    }

    internal static bool IsAsciiUpperAlnum(ReadOnlySpan<char> span, int minLen, int maxLen)
    {
        if (span.Length < minLen || span.Length > maxLen)
            return false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (!((c is >= 'A' and <= 'Z') || (c is >= '0' and <= '9')))
                return false;
        }

        return true;
    }

    internal static bool IsAsciiDigits(ReadOnlySpan<char> span, int minLen, int maxLen)
    {
        if (span.Length < minLen || span.Length > maxLen)
            return false;
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] is < '0' or > '9')
                return false;
        }

        return true;
    }

    internal static bool IsAsciiLetters(ReadOnlySpan<char> span, int minLen, int maxLen)
    {
        if (span.Length < minLen || span.Length > maxLen)
            return false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (!((c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z')))
                return false;
        }

        return true;
    }

    internal static bool IsIssueNumber(ReadOnlySpan<char> span) =>
        (span.Length == 3 || span.Length == 5) && IsAsciiDigits(span, span.Length, span.Length);

    internal static ReadOnlySpan<char> StripXmlExtension(ReadOnlySpan<char> input, bool allowExtension)
    {
        if (!allowExtension)
            return input;
        if (input.EndsWith(".XML", StringComparison.OrdinalIgnoreCase))
            return input[..^4];
        return input;
    }

    internal static bool TryParseSuffixes(
        string suffixPart,
        out string? issueNumber,
        out string? inWork,
        out string? langIso,
        out string? countryIso)
    {
        issueNumber = null;
        inWork = null;
        langIso = null;
        countryIso = null;

        if (suffixPart.Length == 0)
            return true;

        string[] groups = suffixPart.Split('_');
        if (groups.Length > 2)
            return false;

        int index = 0;
        if (index < groups.Length)
        {
            string[] parts = groups[index].Split('-');
            if (parts.Length != 2)
                return false;

            if (IsIssueNumber(parts[0]) && IsAsciiDigits(parts[1], 2, 2))
            {
                issueNumber = parts[0];
                inWork = parts[1];
                index++;
            }
            else if (IsAsciiLetters(parts[0], 2, 3) && IsAsciiLetters(parts[1], 2, 2))
            {
                langIso = parts[0].ToUpperInvariant();
                countryIso = parts[1].ToUpperInvariant();
                return groups.Length == 1;
            }
            else
            {
                return false;
            }
        }

        if (index < groups.Length)
        {
            string[] parts = groups[index].Split('-');
            if (parts.Length != 2 || !IsAsciiLetters(parts[0], 2, 3) || !IsAsciiLetters(parts[1], 2, 2))
                return false;

            langIso = parts[0].ToUpperInvariant();
            countryIso = parts[1].ToUpperInvariant();
        }

        return true;
    }
}

/// <summary>Parses and validates S1000D Data Module Codes (Issues 4.1-6.0, including 5-digit issue numbers).</summary>
public static class DmcParser
{
    /// <summary>Parses a DMC string or filename and throws <see cref="S1000DException"/> on invalid syntax.</summary>
    public static DmcCode Parse(string value, bool allowFileExtension = true)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!TryParse(value, out DmcCode? dmc, allowFileExtension) || dmc is null)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidIdentifier,
                "S1000D_INVALID_DMC",
                "Invalid S1000D Data Module Code syntax.");
        }

        return dmc;
    }

    /// <summary>Attempts to parse a DMC string or filename.</summary>
    public static bool TryParse(string? value, out DmcCode? result, bool allowFileExtension = true)
    {
        result = null;
        if (string.IsNullOrEmpty(value) || value.Length > S1000DIdentifierHelpers.MaxIdentifierLength)
            return false;

        ReadOnlySpan<char> raw = S1000DIdentifierHelpers.StripXmlExtension(value.AsSpan(), allowFileExtension);
        if (raw.Length < 20 || S1000DIdentifierHelpers.HasForbiddenChars(raw))
            return false;

        if (!raw.StartsWith("DMC-", StringComparison.Ordinal))
            return false;

        string normalized = raw.ToString();
        int underscore = normalized.IndexOf('_', StringComparison.Ordinal);
        string mainPart = underscore >= 0 ? normalized[..underscore] : normalized;
        string suffixPart = underscore >= 0 ? normalized[(underscore + 1)..] : string.Empty;

        string[] tokens = mainPart.Split('-');
        if (tokens.Length is not (9 or 10))
            return false;

        string mic = tokens[1];
        string sdc = tokens[2];
        string sc = tokens[3];
        string sub = tokens[4];
        string assy = tokens[5];
        string disassy = tokens[6];
        string info = tokens[7];
        string ilc = tokens[8];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(mic, 2, 14) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sdc, 1, 4) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sc, 2, 3) ||
            sub.Length != 2 || !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sub, 2, 2) ||
            (assy.Length != 2 && assy.Length != 4) || !S1000DIdentifierHelpers.IsAsciiUpperAlnum(assy, 2, 4) ||
            disassy.Length is < 3 or > 5 || !S1000DIdentifierHelpers.IsAsciiDigits(disassy.AsSpan(0, 2), 2, 2) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(disassy.AsSpan(2), 1, 3) ||
            info.Length != 4 || !S1000DIdentifierHelpers.IsAsciiUpperAlnum(info, 4, 4) ||
            ilc.Length != 1 || ilc[0] is < 'A' or > 'D')
        {
            return false;
        }

        string? learnCode = null;
        string? learnEventCode = null;
        if (tokens.Length == 10)
        {
            string learn = tokens[9];
            if (learn.Length != 4 ||
                !S1000DIdentifierHelpers.IsAsciiUpperAlnum(learn.AsSpan(0, 3), 3, 3) ||
                learn[3] is < 'A' or > 'Z')
            {
                return false;
            }

            learnCode = learn[..3];
            learnEventCode = learn[3..];
        }

        if (!S1000DIdentifierHelpers.TryParseSuffixes(
                suffixPart,
                out string? issueNumber,
                out string? inWork,
                out string? langIso,
                out string? countryIso))
        {
            return false;
        }

        result = new DmcCode(
            mic,
            sdc,
            sc,
            sub[..1],
            sub[1..],
            assy,
            disassy[..2],
            disassy[2..],
            info[..3],
            info[3..],
            ilc,
            learnCode,
            learnEventCode,
            issueNumber,
            inWork,
            langIso,
            countryIso);
        return true;
    }

    /// <summary>Parses a <c>&lt;dmCode&gt;</c> element (with optional sibling issue and language elements).</summary>
    public static DmcCode ParseElement(XmlElementView dmCodeElement, XmlElementView? issueInfoElement = null, XmlElementView? languageElement = null)
    {
        if (!string.Equals(dmCodeElement.LocalName, "dmCode", StringComparison.Ordinal))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidIdentifier,
                "S1000D_INVALID_DMC_ELEMENT",
                "Expected a dmCode element.");
        }

        string mic = dmCodeElement.GetAttribute("modelIdentCode") ?? string.Empty;
        string sdc = dmCodeElement.GetAttribute("systemDiffCode") ?? string.Empty;
        string sc = dmCodeElement.GetAttribute("systemCode") ?? string.Empty;
        string ssc = dmCodeElement.GetAttribute("subSystemCode") ?? string.Empty;
        string sssc = dmCodeElement.GetAttribute("subSubSystemCode") ?? string.Empty;
        string assy = dmCodeElement.GetAttribute("assyCode") ?? string.Empty;
        string dc = dmCodeElement.GetAttribute("disassyCode") ?? string.Empty;
        string dcv = dmCodeElement.GetAttribute("disassyCodeVariant") ?? string.Empty;
        string ic = dmCodeElement.GetAttribute("infoCode") ?? string.Empty;
        string icv = dmCodeElement.GetAttribute("infoCodeVariant") ?? string.Empty;
        string ilc = dmCodeElement.GetAttribute("itemLocationCode") ?? string.Empty;
        string? learn = dmCodeElement.GetAttribute("learnCode");
        string? learnEvent = dmCodeElement.GetAttribute("learnEventCode");

        string assembled = string.Concat("DMC-", mic, "-", sdc, "-", sc, "-", ssc, sssc, "-", assy, "-", dc, dcv, "-", ic, icv, "-", ilc);
        if (!string.IsNullOrEmpty(learn) || !string.IsNullOrEmpty(learnEvent))
            assembled = string.Concat(assembled, "-", learn ?? string.Empty, learnEvent ?? string.Empty);

        if (issueInfoElement is XmlElementView issueEl)
        {
            string? iss = issueEl.GetAttribute("issueNumber");
            string? iw = issueEl.GetAttribute("inWork");
            if (iss is not null || iw is not null)
                assembled = string.Concat(assembled, "_", iss ?? string.Empty, "-", iw ?? string.Empty);
        }

        if (languageElement is XmlElementView langEl)
        {
            string? lang = langEl.GetAttribute("languageIsoCode");
            string? country = langEl.GetAttribute("countryIsoCode");
            if (lang is not null || country is not null)
                assembled = string.Concat(assembled, "_", lang ?? string.Empty, "-", country ?? string.Empty);
        }

        return Parse(assembled, allowFileExtension: false);
    }
}

/// <summary>Parses and validates S1000D Publication Module Codes (Issues 4.1-6.0, including 5-digit issue numbers).</summary>
public static class PmcParser
{
    /// <summary>Parses a PMC string or filename and throws <see cref="S1000DException"/> on invalid syntax.</summary>
    public static PmcCode Parse(string value, bool allowFileExtension = true)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!TryParse(value, out PmcCode? pmc, allowFileExtension) || pmc is null)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidIdentifier,
                "S1000D_INVALID_PMC",
                "Invalid S1000D Publication Module Code syntax.");
        }

        return pmc;
    }

    /// <summary>Attempts to parse a PMC string or filename.</summary>
    public static bool TryParse(string? value, out PmcCode? result, bool allowFileExtension = true)
    {
        result = null;
        if (string.IsNullOrEmpty(value) || value.Length > S1000DIdentifierHelpers.MaxIdentifierLength)
            return false;

        ReadOnlySpan<char> raw = S1000DIdentifierHelpers.StripXmlExtension(value.AsSpan(), allowFileExtension);
        if (raw.Length < 16 || S1000DIdentifierHelpers.HasForbiddenChars(raw))
            return false;

        if (!raw.StartsWith("PMC-", StringComparison.Ordinal))
            return false;

        string normalized = raw.ToString();
        int underscore = normalized.IndexOf('_', StringComparison.Ordinal);
        string mainPart = underscore >= 0 ? normalized[..underscore] : normalized;
        string suffixPart = underscore >= 0 ? normalized[(underscore + 1)..] : string.Empty;

        string[] tokens = mainPart.Split('-');
        if (tokens.Length != 5)
            return false;

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(tokens[1], 2, 14) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(tokens[2], 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(tokens[3], 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiDigits(tokens[4], 2, 2))
        {
            return false;
        }

        if (!S1000DIdentifierHelpers.TryParseSuffixes(
                suffixPart,
                out string? issueNumber,
                out string? inWork,
                out string? langIso,
                out string? countryIso))
        {
            return false;
        }

        result = new PmcCode(tokens[1], tokens[2], tokens[3], tokens[4], issueNumber, inWork, langIso, countryIso);
        return true;
    }

    /// <summary>Parses a <c>&lt;pmCode&gt;</c> element (with optional sibling issue and language elements).</summary>
    public static PmcCode ParseElement(XmlElementView pmCodeElement, XmlElementView? issueInfoElement = null, XmlElementView? languageElement = null)
    {
        if (!string.Equals(pmCodeElement.LocalName, "pmCode", StringComparison.Ordinal))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidIdentifier,
                "S1000D_INVALID_PMC_ELEMENT",
                "Expected a pmCode element.");
        }

        string mic = pmCodeElement.GetAttribute("modelIdentCode") ?? string.Empty;
        string issuer = pmCodeElement.GetAttribute("pmIssuer") ?? string.Empty;
        string number = pmCodeElement.GetAttribute("pmNumber") ?? string.Empty;
        string volume = pmCodeElement.GetAttribute("pmVolume") ?? string.Empty;
        string assembled = string.Concat("PMC-", mic, "-", issuer, "-", number, "-", volume);

        if (issueInfoElement is XmlElementView issueEl)
        {
            string? iss = issueEl.GetAttribute("issueNumber");
            string? iw = issueEl.GetAttribute("inWork");
            if (iss is not null || iw is not null)
                assembled = string.Concat(assembled, "_", iss ?? string.Empty, "-", iw ?? string.Empty);
        }

        if (languageElement is XmlElementView langEl)
        {
            string? lang = langEl.GetAttribute("languageIsoCode");
            string? country = langEl.GetAttribute("countryIsoCode");
            if (lang is not null || country is not null)
                assembled = string.Concat(assembled, "_", lang ?? string.Empty, "-", country ?? string.Empty);
        }

        return Parse(assembled, allowFileExtension: false);
    }
}

/// <summary>Parses and validates S1000D Information Control Numbers (Issues 4.1-6.0, including 5-digit issue numbers).</summary>
public static class IcnParser
{
    /// <summary>Parses an ICN string or filename and throws <see cref="S1000DException"/> on invalid syntax.</summary>
    public static IcnCode Parse(string value, bool allowFileExtension = true)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!TryParse(value, out IcnCode? icn, allowFileExtension) || icn is null)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.InvalidIdentifier,
                "S1000D_INVALID_ICN",
                "Invalid S1000D Information Control Number syntax.");
        }

        return icn;
    }

    /// <summary>Attempts to parse an ICN string or filename (model-based or CAGE-based forms).</summary>
    public static bool TryParse(string? value, out IcnCode? result, bool allowFileExtension = true)
    {
        result = null;
        if (string.IsNullOrEmpty(value) || value.Length > S1000DIdentifierHelpers.MaxIdentifierLength)
            return false;

        ReadOnlySpan<char> raw = value.AsSpan();
        if (S1000DIdentifierHelpers.HasForbiddenChars(raw) || !raw.StartsWith("ICN-", StringComparison.Ordinal))
            return false;

        string? extension = null;
        int dotIndex = raw.LastIndexOf('.');
        if (dotIndex >= 0)
        {
            if (!allowFileExtension)
                return false;
            ReadOnlySpan<char> extSpan = raw[(dotIndex + 1)..];
            if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(extSpan, 1, 8) &&
                !S1000DIdentifierHelpers.IsAsciiLetters(extSpan, 1, 8))
            {
                return false;
            }

            extension = extSpan.ToString().ToUpperInvariant();
            raw = raw[..dotIndex];
        }

        string[] tokens = raw.ToString().Split('-');
        return tokens.Length switch
        {
            10 => TryParseModelBased(tokens, extension, out result),
            7 => TryParseCageVariant(tokens, extension, out result),
            5 => TryParseCageCompact(tokens, extension, out result),
            _ => false,
        };
    }

    private static bool TryParseModelBased(string[] tokens, string? extension, out IcnCode? result)
    {
        result = null;
        string mic = tokens[1];
        string sdc = tokens[2];
        string sns = tokens[3];
        string orig = tokens[4];
        string cage = tokens[5];
        string unique = tokens[6];
        string variant = tokens[7];
        string issue = tokens[8];
        string security = tokens[9];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(mic, 2, 14) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sdc, 1, 4) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sns, 6, 10) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(orig, 1, 1) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(cage, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(unique, 5, 10) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(variant, 1, 1) ||
            !S1000DIdentifierHelpers.IsIssueNumber(issue) ||
            !IsValidSecurityCode(security))
        {
            return false;
        }

        result = new IcnCode(false, mic, sdc, sns, orig, cage, unique, variant, issue, security, extension);
        return true;
    }

    private static bool TryParseCageVariant(string[] tokens, string? extension, out IcnCode? result)
    {
        result = null;
        string cage = tokens[1];
        string orig = tokens[2];
        string unique = tokens[3];
        string variant = tokens[4];
        string issue = tokens[5];
        string security = tokens[6];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(cage, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(orig, 1, 1) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(unique, 5, 10) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(variant, 1, 1) ||
            !S1000DIdentifierHelpers.IsIssueNumber(issue) ||
            !IsValidSecurityCode(security))
        {
            return false;
        }

        result = new IcnCode(true, null, null, null, orig, cage, unique, variant, issue, security, extension);
        return true;
    }

    private static bool TryParseCageCompact(string[] tokens, string? extension, out IcnCode? result)
    {
        result = null;
        string cage = tokens[1];
        string unique = tokens[2];
        string issue = tokens[3];
        string security = tokens[4];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(cage, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(unique, 5, 10) ||
            !S1000DIdentifierHelpers.IsIssueNumber(issue) ||
            !IsValidSecurityCode(security))
        {
            return false;
        }

        result = new IcnCode(true, null, null, null, null, cage, unique, null, issue, security, extension);
        return true;
    }

    private static bool IsValidSecurityCode(ReadOnlySpan<char> code) =>
        S1000DIdentifierHelpers.IsAsciiDigits(code, 2, 2) && !(code[0] == '0' && code[1] == '0');
}
