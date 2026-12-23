using System.Buffers;
using CoreXml.Dom;
using CoreXml.Internal;

namespace CoreXml.S1000D;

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

    internal static string ToUpperAscii(ReadOnlySpan<char> span)
    {
        char[]? rented = span.Length > 16 ? ArrayPool<char>.Shared.Rent(span.Length) : null;
        StackBuffer16<char> bufStorage = default;
        Span<char> buf = rented is not null ? rented.AsSpan(0, span.Length) : bufStorage.AsSpan(span.Length);
        try
        {
            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i];
                buf[i] = c is >= 'a' and <= 'z' ? (char)(c - 32) : c;
            }
            return new string(buf);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    internal static bool TryParseSuffixes(
        ReadOnlySpan<char> suffixPart,
        out string? issueNumber,
        out string? inWork,
        out string? langIso,
        out string? countryIso)
    {
        issueNumber = null;
        inWork = null;
        langIso = null;
        countryIso = null;

        if (suffixPart.IsEmpty)
            return true;

        StackBuffer4<Range> groupRangesStorage = default;
        Span<Range> groupRanges = groupRangesStorage.AsSpan(3);
        int groupCount = suffixPart.Split(groupRanges, '_');
        if (groupCount > 2)
            return false;

        StackBuffer4<Range> partRangesStorage = default;
        Span<Range> partRanges = partRangesStorage.AsSpan(3);
        int index = 0;
        if (index < groupCount)
        {
            ReadOnlySpan<char> group = suffixPart[groupRanges[index]];
            int partCount = group.Split(partRanges, '-');
            if (partCount != 2)
                return false;

            ReadOnlySpan<char> p0 = group[partRanges[0]];
            ReadOnlySpan<char> p1 = group[partRanges[1]];
            if (IsIssueNumber(p0) && IsAsciiDigits(p1, 2, 2))
            {
                issueNumber = p0.ToString();
                inWork = p1.ToString();
                index++;
            }
            else if (IsAsciiLetters(p0, 2, 3) && IsAsciiLetters(p1, 2, 2))
            {
                langIso = ToUpperAscii(p0);
                countryIso = ToUpperAscii(p1);
                return groupCount == 1;
            }
            else
            {
                return false;
            }
        }

        if (index < groupCount)
        {
            ReadOnlySpan<char> group = suffixPart[groupRanges[index]];
            int partCount = group.Split(partRanges, '-');
            if (partCount != 2)
                return false;

            ReadOnlySpan<char> p0 = group[partRanges[0]];
            ReadOnlySpan<char> p1 = group[partRanges[1]];
            if (!IsAsciiLetters(p0, 2, 3) || !IsAsciiLetters(p1, 2, 2))
                return false;

            langIso = ToUpperAscii(p0);
            countryIso = ToUpperAscii(p1);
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

        int underscore = raw.IndexOf('_');
        ReadOnlySpan<char> mainPart = underscore >= 0 ? raw[..underscore] : raw;
        ReadOnlySpan<char> suffixPart = underscore >= 0 ? raw[(underscore + 1)..] : [];

        StackBuffer16<Range> tokenRangesStorage = default;
        Span<Range> tokenRanges = tokenRangesStorage.AsSpan(11);
        int tokenCount = mainPart.Split(tokenRanges, '-');
        if (tokenCount is not (9 or 10))
            return false;

        ReadOnlySpan<char> mic = mainPart[tokenRanges[1]];
        ReadOnlySpan<char> sdc = mainPart[tokenRanges[2]];
        ReadOnlySpan<char> sc = mainPart[tokenRanges[3]];
        ReadOnlySpan<char> sub = mainPart[tokenRanges[4]];
        ReadOnlySpan<char> assy = mainPart[tokenRanges[5]];
        ReadOnlySpan<char> disassy = mainPart[tokenRanges[6]];
        ReadOnlySpan<char> info = mainPart[tokenRanges[7]];
        ReadOnlySpan<char> ilc = mainPart[tokenRanges[8]];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(mic, 2, 14) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sdc, 1, 4) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sc, 2, 3) ||
            sub.Length != 2 || !S1000DIdentifierHelpers.IsAsciiUpperAlnum(sub, 2, 2) ||
            (assy.Length != 2 && assy.Length != 4) || !S1000DIdentifierHelpers.IsAsciiUpperAlnum(assy, 2, 4) ||
            disassy.Length is < 3 or > 5 || !S1000DIdentifierHelpers.IsAsciiDigits(disassy[..2], 2, 2) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(disassy[2..], 1, 3) ||
            info.Length != 4 || !S1000DIdentifierHelpers.IsAsciiUpperAlnum(info, 4, 4) ||
            ilc.Length != 1 || ilc[0] is < 'A' or > 'D')
        {
            return false;
        }

        string? learnCode = null;
        string? learnEventCode = null;
        if (tokenCount == 10)
        {
            ReadOnlySpan<char> learn = mainPart[tokenRanges[9]];
            if (learn.Length != 4 ||
                !S1000DIdentifierHelpers.IsAsciiUpperAlnum(learn[..3], 3, 3) ||
                learn[3] is < 'A' or > 'Z')
            {
                return false;
            }

            learnCode = learn[..3].ToString();
            learnEventCode = learn[3..].ToString();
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
            mic.ToString(),
            sdc.ToString(),
            sc.ToString(),
            sub[..1].ToString(),
            sub[1..].ToString(),
            assy.ToString(),
            disassy[..2].ToString(),
            disassy[2..].ToString(),
            info[..3].ToString(),
            info[3..].ToString(),
            ilc.ToString(),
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

        int underscore = raw.IndexOf('_');
        ReadOnlySpan<char> mainPart = underscore >= 0 ? raw[..underscore] : raw;
        ReadOnlySpan<char> suffixPart = underscore >= 0 ? raw[(underscore + 1)..] : [];

        StackBuffer8<Range> tokenRangesStorage = default;
        Span<Range> tokenRanges = tokenRangesStorage.AsSpan(6);
        int tokenCount = mainPart.Split(tokenRanges, '-');
        if (tokenCount != 5)
            return false;

        ReadOnlySpan<char> mic = mainPart[tokenRanges[1]];
        ReadOnlySpan<char> issuer = mainPart[tokenRanges[2]];
        ReadOnlySpan<char> number = mainPart[tokenRanges[3]];
        ReadOnlySpan<char> volume = mainPart[tokenRanges[4]];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(mic, 2, 14) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(issuer, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(number, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiDigits(volume, 2, 2))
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

        result = new PmcCode(mic.ToString(), issuer.ToString(), number.ToString(), volume.ToString(), issueNumber, inWork, langIso, countryIso);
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

        ReadOnlySpan<char> extensionSpan = default;
        bool hasExtension = false;
        int dotIndex = raw.LastIndexOf('.');
        if (dotIndex >= 0)
        {
            if (!allowFileExtension)
                return false;
            extensionSpan = raw[(dotIndex + 1)..];
            if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(extensionSpan, 1, 8) &&
                !S1000DIdentifierHelpers.IsAsciiLetters(extensionSpan, 1, 8))
            {
                return false;
            }

            hasExtension = true;
            raw = raw[..dotIndex];
        }

        StackBuffer16<Range> tokenRangesStorage = default;
        Span<Range> tokenRanges = tokenRangesStorage.AsSpan(11);
        int tokenCount = raw.Split(tokenRanges, '-');
        return tokenCount switch
        {
            10 => TryParseModelBased(raw, tokenRanges, hasExtension, extensionSpan, out result),
            7 => TryParseCageVariant(raw, tokenRanges, hasExtension, extensionSpan, out result),
            5 => TryParseCageCompact(raw, tokenRanges, hasExtension, extensionSpan, out result),
            _ => false,
        };
    }

    private static bool TryParseModelBased(ReadOnlySpan<char> raw, ReadOnlySpan<Range> tokens, bool hasExtension, ReadOnlySpan<char> extensionSpan, out IcnCode? result)
    {
        result = null;
        ReadOnlySpan<char> mic = raw[tokens[1]];
        ReadOnlySpan<char> sdc = raw[tokens[2]];
        ReadOnlySpan<char> sns = raw[tokens[3]];
        ReadOnlySpan<char> orig = raw[tokens[4]];
        ReadOnlySpan<char> cage = raw[tokens[5]];
        ReadOnlySpan<char> unique = raw[tokens[6]];
        ReadOnlySpan<char> variant = raw[tokens[7]];
        ReadOnlySpan<char> issue = raw[tokens[8]];
        ReadOnlySpan<char> security = raw[tokens[9]];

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

        string? extension = hasExtension ? S1000DIdentifierHelpers.ToUpperAscii(extensionSpan) : null;
        result = new IcnCode(false, mic.ToString(), sdc.ToString(), sns.ToString(), orig.ToString(), cage.ToString(), unique.ToString(), variant.ToString(), issue.ToString(), security.ToString(), extension);
        return true;
    }

    private static bool TryParseCageVariant(ReadOnlySpan<char> raw, ReadOnlySpan<Range> tokens, bool hasExtension, ReadOnlySpan<char> extensionSpan, out IcnCode? result)
    {
        result = null;
        ReadOnlySpan<char> cage = raw[tokens[1]];
        ReadOnlySpan<char> orig = raw[tokens[2]];
        ReadOnlySpan<char> unique = raw[tokens[3]];
        ReadOnlySpan<char> variant = raw[tokens[4]];
        ReadOnlySpan<char> issue = raw[tokens[5]];
        ReadOnlySpan<char> security = raw[tokens[6]];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(cage, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(orig, 1, 1) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(unique, 5, 10) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(variant, 1, 1) ||
            !S1000DIdentifierHelpers.IsIssueNumber(issue) ||
            !IsValidSecurityCode(security))
        {
            return false;
        }

        string? extension = hasExtension ? S1000DIdentifierHelpers.ToUpperAscii(extensionSpan) : null;
        result = new IcnCode(true, null, null, null, orig.ToString(), cage.ToString(), unique.ToString(), variant.ToString(), issue.ToString(), security.ToString(), extension);
        return true;
    }

    private static bool TryParseCageCompact(ReadOnlySpan<char> raw, ReadOnlySpan<Range> tokens, bool hasExtension, ReadOnlySpan<char> extensionSpan, out IcnCode? result)
    {
        result = null;
        ReadOnlySpan<char> cage = raw[tokens[1]];
        ReadOnlySpan<char> unique = raw[tokens[2]];
        ReadOnlySpan<char> issue = raw[tokens[3]];
        ReadOnlySpan<char> security = raw[tokens[4]];

        if (!S1000DIdentifierHelpers.IsAsciiUpperAlnum(cage, 5, 5) ||
            !S1000DIdentifierHelpers.IsAsciiUpperAlnum(unique, 5, 10) ||
            !S1000DIdentifierHelpers.IsIssueNumber(issue) ||
            !IsValidSecurityCode(security))
        {
            return false;
        }

        string? extension = hasExtension ? S1000DIdentifierHelpers.ToUpperAscii(extensionSpan) : null;
        result = new IcnCode(true, null, null, null, null, cage.ToString(), unique.ToString(), null, issue.ToString(), security.ToString(), extension);
        return true;
    }

    private static bool IsValidSecurityCode(ReadOnlySpan<char> code) =>
        S1000DIdentifierHelpers.IsAsciiDigits(code, 2, 2) && !(code[0] == '0' && code[1] == '0');
}
