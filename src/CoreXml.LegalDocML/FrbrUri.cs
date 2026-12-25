using System.Text;
namespace CoreXml.LegalDocML;

/// <summary>Well-known constants for Akoma Ntoso 1.0 (<c>akomantoso30</c>).</summary>
public static class AkomaNtosoConstants
{
    /// <summary>OASIS LegalDocML Akoma Ntoso 3.0 XML namespace URI.</summary>
    public const string NamespaceUri = "http://docs.oasis-open.org/legaldocml/ns/akn/3.0";

    /// <summary>Root element local name.</summary>
    public const string RootElementName = "akomaNtoso";
}

/// <summary>FRBR bibliographic abstraction level.</summary>
public enum FrbrLevel
{
    /// <summary>FRBR Work level (<c>/akn/{country}/{docType}/.../{date}/{number}</c>).</summary>
    Work = 0,

    /// <summary>FRBR Expression level (adds <c>/{lang}@{version}</c>).</summary>
    Expression = 1,

    /// <summary>FRBR Manifestation level (adds <c>.{format}</c>).</summary>
    Manifestation = 2,
}

/// <summary>Parsed and validated Akoma Ntoso 1.0 FRBR URI (zero network resolution).</summary>
public sealed class FrbrUri : IEquatable<FrbrUri>
{
    /// <summary>Gets the ISO/jurisdiction country code segment.</summary>
    public string Country { get; }

    /// <summary>Gets the document type segment (for example <c>act</c>, <c>bill</c>, <c>judgment</c>).</summary>
    public string DocType { get; }

    /// <summary>Gets the optional document subtype segment.</summary>
    public string? Subtype { get; }

    /// <summary>Gets the optional issuing actor segment.</summary>
    public string? Actor { get; }

    /// <summary>Gets the work creation date or year (<c>YYYY</c> or <c>YYYY-MM-DD</c>).</summary>
    public string Date { get; }

    /// <summary>Gets the document number or <c>nn</c> placeholder.</summary>
    public string Number { get; }

    /// <summary>Gets the 3-letter ISO 639-2 language code for Expression/Manifestation URIs.</summary>
    public string? Language { get; }

    /// <summary>Gets the optional expression version/date token following <c>@</c>.</summary>
    public string? Version { get; }

    /// <summary>Gets the optional manifestation format extension (without leading dot).</summary>
    public string? Format { get; }

    /// <summary>Gets the optional fragment selector following <c>~</c>.</summary>
    public string? Fragment { get; }

    /// <summary>Gets the FRBR level represented by this URI.</summary>
    public FrbrLevel Level { get; }

    private FrbrUri(
        string country,
        string docType,
        string? subtype,
        string? actor,
        string date,
        string number,
        string? language,
        string? version,
        string? format,
        string? fragment,
        FrbrLevel level)
    {
        Country = country;
        DocType = docType;
        Subtype = subtype;
        Actor = actor;
        Date = date;
        Number = number;
        Language = language;
        Version = version;
        Format = format;
        Fragment = fragment;
        Level = level;
    }

    /// <summary>Parses a strict Akoma Ntoso FRBR URI or throws <see cref="FormatException"/>.</summary>
    public static FrbrUri Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!TryParse(input, out FrbrUri? parsed) || parsed is null)
            throw new FormatException($"Invalid Akoma Ntoso FRBR URI: '{input}'.");
        return parsed;
    }

    /// <summary>Attempts to parse a strict Akoma Ntoso FRBR URI without performing any network or filesystem I/O.</summary>
    public static bool TryParse(string? input, out FrbrUri? uri)
    {
        uri = null;
        if (string.IsNullOrEmpty(input))
            return false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c < 0x20 || c == 0x7F || c == '\\' || char.IsWhiteSpace(c))
                return false;
        }

        string s = input;

        // Refuse absolute external URLs or traversal segments.
        if (!s.StartsWith("/akn/", StringComparison.Ordinal) ||
            s.Contains("://", StringComparison.Ordinal) ||
            s.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        string? fragment = null;
        int tildeIdx = s.IndexOf('~', StringComparison.Ordinal);
        if (tildeIdx >= 0)
        {
            fragment = s[(tildeIdx + 1)..];
            if (!IsValidFragment(fragment))
                return false;
            s = s[..tildeIdx];
        }

        string[] parts = s.Split('/', StringSplitOptions.None);
        // Expected: "", "akn", country, docType, [subtype], [actor], date, number, [lang@version[.fmt]]
        if (parts.Length < 6 || parts.Length > 9)
            return false;

        string country = parts[2];
        string docType = parts[3];
        if (!IsSlugSegment(country) || !IsSlugSegment(docType))
            return false;

        int tailEnd = parts.Length - 1;
        string? language = null;
        string? version = null;
        string? format = null;
        FrbrLevel level = FrbrLevel.Work;

        if (parts[tailEnd].Contains('@', StringComparison.Ordinal))
        {
            string exprPart = parts[tailEnd];
            tailEnd--;
            int atIdx = exprPart.IndexOf('@', StringComparison.Ordinal);
            if (atIdx != 3 || exprPart.AsSpan(atIdx + 1).Contains('@'))
                return false;

            language = exprPart[..3];
            for (int i = 0; i < 3; i++)
            {
                if (!char.IsAsciiLetterLower(language[i]))
                    return false;
            }

            string afterAt = exprPart[(atIdx + 1)..];
            int dotIdx = afterAt.AsSpan().LastIndexOf('.');
            if (dotIdx >= 0)
            {
                format = afterAt[(dotIdx + 1)..];
                if (!IsFormatExtension(format))
                    return false;
                version = dotIdx == 0 ? null : afterAt[..dotIdx];
                level = FrbrLevel.Manifestation;
            }
            else
            {
                version = afterAt.Length == 0 ? null : afterAt;
                level = FrbrLevel.Expression;
            }

            if (version is not null && !IsVersionToken(version))
                return false;
        }

        // Remaining work segments are parts[4..tailEnd]: optional subtype/actor followed by date and number.
        int remaining = tailEnd - 3;
        if (remaining < 2 || remaining > 4)
            return false;

        string number = parts[tailEnd];
        string date = parts[tailEnd - 1];
        if (!IsDateOrYear(date) || !IsSlugSegment(number))
            return false;

        string? subtype = remaining >= 3 ? parts[4] : null;
        string? actor = remaining == 4 ? parts[5] : null;
        if ((subtype is not null && !IsSlugSegment(subtype)) ||
            (actor is not null && !IsSlugSegment(actor)))
        {
            return false;
        }

        uri = new FrbrUri(country, docType, subtype, actor, date, number, language, version, format, fragment, level);
        return true;
    }

    /// <summary>Returns the canonical FRBR Work-level URI corresponding to this identifier.</summary>
    public FrbrUri ToWorkUri() =>
        Level == FrbrLevel.Work && Fragment is null
            ? this
            : new FrbrUri(Country, DocType, Subtype, Actor, Date, Number, language: null, version: null, format: null, fragment: null, FrbrLevel.Work);

    /// <summary>Formats this FRBR URI back to its canonical Akoma Ntoso string representation.</summary>
    public string FormatUri()
    {
        var sb = new StringBuilder(64);
        sb.Append("/akn/").Append(Country).Append('/').Append(DocType);
        if (Subtype is not null)
            sb.Append('/').Append(Subtype);
        if (Actor is not null)
            sb.Append('/').Append(Actor);
        sb.Append('/').Append(Date).Append('/').Append(Number);
        if (Language is not null)
        {
            sb.Append('/').Append(Language).Append('@');
            if (Version is not null)
                sb.Append(Version);
            if (Format is not null)
                sb.Append('.').Append(Format);
        }

        if (Fragment is not null)
            sb.Append('~').Append(Fragment);

        return sb.ToString();
    }

    /// <inheritdoc />
    public override string ToString() => FormatUri();

    /// <inheritdoc />
    public bool Equals(FrbrUri? other) =>
        other is not null && string.Equals(FormatUri(), other.FormatUri(), StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is FrbrUri other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(FormatUri());

    private static bool IsSlugSegment(string value)
    {
        if (value.Length == 0 || value.Length > 64)
            return false;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
                return false;
        }

        return true;
    }

    private static bool IsDateOrYear(string value)
    {
        if (value.Length == 4)
        {
            return char.IsAsciiDigit(value[0]) && char.IsAsciiDigit(value[1]) &&
                   char.IsAsciiDigit(value[2]) && char.IsAsciiDigit(value[3]) &&
                   !string.Equals(value, "0000", StringComparison.Ordinal);
        }

        if (value.Length == 10)
        {
            return XmlScalar.TryParseDateOnly(value.AsSpan(), out _);
        }

        return false;
    }

    private static bool IsVersionToken(string value)
    {
        if (value.Length == 0 || value.Length > 64)
            return false;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
                return false;
        }

        if (string.Equals(value, "0000", StringComparison.Ordinal))
            return false;

        if (value.Length == 10 &&
            char.IsAsciiDigit(value[0]) && char.IsAsciiDigit(value[1]) &&
            char.IsAsciiDigit(value[2]) && char.IsAsciiDigit(value[3]) &&
            value[4] == '-' &&
            char.IsAsciiDigit(value[5]) && char.IsAsciiDigit(value[6]) &&
            value[7] == '-' &&
            char.IsAsciiDigit(value[8]) && char.IsAsciiDigit(value[9]))
        {
            return XmlScalar.TryParseDateOnly(value.AsSpan(), out _);
        }

        return true;
    }

    private static bool IsFormatExtension(string value)
    {
        if (value.Length == 0 || value.Length > 16)
            return false;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c))
                return false;
        }

        return true;
    }

    private static bool IsValidFragment(string value)
    {
        if (value.Length == 0 || value.Length > 128 || value.Contains("..", StringComparison.Ordinal))
            return false;

        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
                return false;
        }

        return true;
    }
}
