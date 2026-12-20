using System.Globalization;

namespace System.Text.Xml.Fpml;

/// <summary>Well-known FpML 5.x XML namespace URIs.</summary>
public static class FpmlNamespaces
{
    /// <summary>FpML 5 confirmation view namespace URI.</summary>
    public const string Confirmation = "http://www.fpml.org/FpML-5/confirmation";

    /// <summary>FpML 5 recordkeeping view namespace URI.</summary>
    public const string Recordkeeping = "http://www.fpml.org/FpML-5/recordkeeping";

    /// <summary>FpML 5 reporting view namespace URI.</summary>
    public const string Reporting = "http://www.fpml.org/FpML-5/reporting";

    /// <summary>FpML 5 transparency view namespace URI.</summary>
    public const string Transparency = "http://www.fpml.org/FpML-5/transparency";

    /// <summary>FpML 5 pretrade view namespace URI.</summary>
    public const string Pretrade = "http://www.fpml.org/FpML-5/pretrade";

    /// <summary>FpML 5 legal view namespace URI.</summary>
    public const string Legal = "http://www.fpml.org/FpML-5/legal";

    /// <summary>FpML 5 master view namespace URI.</summary>
    public const string Master = "http://www.fpml.org/FpML-5/master";

    /// <summary>W3C XML namespace URI.</summary>
    public const string Xml = "http://www.w3.org/XML/1998/namespace";
}

/// <summary>Identifies the FpML 5.x specification version declared on an envelope.</summary>
public enum FpmlVersion
{
    /// <summary>Unknown or unsupported FpML version.</summary>
    Unknown = 0,

    /// <summary>FpML 5.13 (<c>fpmlVersion="5-13"</c>).</summary>
    V513 = 1,

    /// <summary>FpML 5.14 (<c>fpmlVersion="5-14"</c>).</summary>
    V514 = 2,
}

/// <summary>Categorizes failures raised by <see cref="FpmlException"/>.</summary>
public enum FpmlFailureKind
{
    /// <summary>Unspecified FpML error.</summary>
    None = 0,

    /// <summary>Malformed or invalid FpML message envelope.</summary>
    InvalidEnvelope = 1,

    /// <summary>DTD or entity declaration rejected fail-closed.</summary>
    DtdProhibited = 2,

    /// <summary>Duplicate <c>id</c> attribute or duplicate policy/header element.</summary>
    DuplicateId = 3,

    /// <summary>Internal <c>href</c> fragment did not resolve to any indexed <c>id</c>.</summary>
    UnresolvedReference = 4,

    /// <summary>External or non-fragment <c>href</c> prohibited (zero SSRF / network I/O).</summary>
    ExternalReferenceProhibited = 5,

    /// <summary>Cycle detected while traversing internal <c>id</c>/<c>href</c> references.</summary>
    ReferenceCycle = 6,

    /// <summary>Internal reference graph exceeded configured traversal depth.</summary>
    ReferenceDepthExceeded = 7,

    /// <summary>Diamond-DAG reference expansion exceeded configured expansion limit.</summary>
    DiamondDagLimitExceeded = 8,

    /// <summary>Invalid lexical decimal value on monetary or rate element.</summary>
    InvalidDecimal = 9,

    /// <summary>Configured resource quota exceeded.</summary>
    LimitExceeded = 10,

    /// <summary>FpML validation rule pack failed.</summary>
    ValidationFailed = 11,
}

/// <summary>Exception thrown when FpML envelope parsing, reference resolution, or validation fails.</summary>
public sealed class FpmlException : Exception
{
    /// <summary>Gets the failure category.</summary>
    public FpmlFailureKind FailureKind { get; }

    /// <summary>Gets a stable diagnostic code.</summary>
    public string Code { get; }

    /// <summary>Initializes a new <see cref="FpmlException"/>.</summary>
    public FpmlException(FpmlFailureKind failureKind, string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        Code = code ?? throw new ArgumentNullException(nameof(code));
    }
}

/// <summary>Bounded resource quotas for FpML envelope parsing and reference graph traversal.</summary>
public sealed class FpmlLimits
{
    /// <summary>Gets the default FpML resource limits.</summary>
    public static FpmlLimits Default { get; } = new();

    /// <summary>Gets or sets the maximum UTF-8 document byte length. Defaults to 64 MiB.</summary>
    public int MaxDocumentBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>Gets or sets the maximum XML nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum trades permitted in a single envelope. Defaults to 100,000.</summary>
    public int MaxTrades { get; set; } = 100_000;

    /// <summary>Gets or sets the maximum parties permitted in a single envelope. Defaults to 50,000.</summary>
    public int MaxParties { get; set; } = 50_000;

    /// <summary>Gets or sets the maximum <c>id</c>/<c>href</c> entries permitted in a reference graph. Defaults to 200,000.</summary>
    public int MaxReferences { get; set; } = 200_000;

    /// <summary>Gets or sets the maximum traversal depth in the <c>id</c>/<c>href</c> reference graph. Defaults to 16.</summary>
    public int MaxReferenceDepth { get; set; } = 16;

    /// <summary>Gets or sets the maximum expanded edge traversals permitted across diamond DAGs. Defaults to 10,000.</summary>
    public int MaxExpandedReferences { get; set; } = 10_000;

    /// <summary>Validates that all configured limits are positive.</summary>
    public void Validate()
    {
        if (MaxDocumentBytes <= 0) throw new InvalidOperationException("MaxDocumentBytes must be positive.");
        if (MaxDepth <= 0) throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxTrades <= 0) throw new InvalidOperationException("MaxTrades must be positive.");
        if (MaxParties <= 0) throw new InvalidOperationException("MaxParties must be positive.");
        if (MaxReferences <= 0) throw new InvalidOperationException("MaxReferences must be positive.");
        if (MaxReferenceDepth <= 0) throw new InvalidOperationException("MaxReferenceDepth must be positive.");
        if (MaxExpandedReferences <= 0) throw new InvalidOperationException("MaxExpandedReferences must be positive.");
    }

    internal FpmlLimits CloneValidated()
    {
        Validate();
        return new FpmlLimits
        {
            MaxDocumentBytes = MaxDocumentBytes,
            MaxDepth = MaxDepth,
            MaxTrades = MaxTrades,
            MaxParties = MaxParties,
            MaxReferences = MaxReferences,
            MaxReferenceDepth = MaxReferenceDepth,
            MaxExpandedReferences = MaxExpandedReferences,
        };
    }
}

internal static class FpmlGuards
{
    internal static bool IsFpmlNamespace(string ns) =>
        ns.StartsWith("http://www.fpml.org/FpML-5/", StringComparison.Ordinal);

    internal static FpmlVersion ParseVersion(string? raw) => raw switch
    {
        "5-13" => FpmlVersion.V513,
        "5-14" => FpmlVersion.V514,
        _ => FpmlVersion.Unknown,
    };

    internal static bool IsValidLexicalDecimal(ReadOnlySpan<char> lexical)
    {
        ReadOnlySpan<char> s = lexical.Trim();
        if (s.IsEmpty) return false;
        int i = 0;
        if (s[i] is '+' or '-')
        {
            i++;
            if (i >= s.Length) return false;
        }
        bool sawDigit = false;
        bool sawDot = false;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsAsciiDigit(c)) { sawDigit = true; i++; }
            else if (c == '.' && !sawDot) { sawDot = true; i++; }
            else break;
        }
        if (!sawDigit) return false;
        if (i < s.Length && s[i] is 'e' or 'E')
        {
            i++;
            if (i < s.Length && s[i] is '+' or '-') i++;
            bool sawExp = false;
            while (i < s.Length && char.IsAsciiDigit(s[i])) { sawExp = true; i++; }
            if (!sawExp) return false;
        }
        return i == s.Length;
    }

    internal static bool TryParseExactDecimal(ReadOnlySpan<char> lexical, out decimal value)
    {
        value = 0m;
        ReadOnlySpan<char> trimmed = lexical.Trim();
        if (trimmed.IsEmpty || !IsValidLexicalDecimal(trimmed))
            return false;

        try
        {
            if (!decimal.TryParse(
                trimmed,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture,
                out decimal candidate))
            {
                return false;
            }

            string roundTripped = candidate.ToString(CultureInfo.InvariantCulture);
            if (!TryNormalizeCanonicalDecimal(trimmed, out string inDigits, out long inScale, out bool inNeg) ||
                !TryNormalizeCanonicalDecimal(roundTripped, out string rtDigits, out long rtScale, out bool rtNeg))
            {
                return false;
            }

            if (inNeg != rtNeg || inScale != rtScale || !string.Equals(inDigits, rtDigits, StringComparison.Ordinal))
                return false;

            value = candidate;
            return true;
        }
        catch (OverflowException)
        {
            value = 0m;
            return false;
        }
    }

    private static bool TryNormalizeCanonicalDecimal(ReadOnlySpan<char> s, out string digits, out long scale, out bool negative)
    {
        digits = "0";
        scale = 0;
        negative = false;
        int i = 0;
        if (i < s.Length && s[i] is '+' or '-')
        {
            negative = s[i] == '-';
            i++;
        }

        int eIdx = s[i..].IndexOfAny('e', 'E');
        ReadOnlySpan<char> mantissa = eIdx >= 0 ? s.Slice(i, eIdx) : s[i..];
        long exponent = 0;
        if (eIdx >= 0 && !long.TryParse(s[(i + eIdx + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            return false;

        var sb = new StringBuilder(mantissa.Length);
        int fracLen = 0;
        bool sawDot = false;
        for (int k = 0; k < mantissa.Length; k++)
        {
            char c = mantissa[k];
            if (c == '.')
            {
                if (sawDot) return false;
                sawDot = true;
            }
            else if (char.IsAsciiDigit(c))
            {
                sb.Append(c);
                if (sawDot) fracLen++;
            }
            else
            {
                return false;
            }
        }

        int start = 0;
        while (start < sb.Length && sb[start] == '0') start++;
        if (start == sb.Length)
        {
            digits = "0";
            scale = 0;
            negative = false;
            return true;
        }

        int end = sb.Length - 1;
        int trailingZeros = 0;
        while (end > start && sb[end] == '0')
        {
            end--;
            trailingZeros++;
        }

        try
        {
            scale = checked(exponent - fracLen + trailingZeros);
        }
        catch (OverflowException)
        {
            return false;
        }

        digits = sb.ToString(start, end - start + 1);
        return true;
    }

    internal static void ThrowIfDtd(ReadOnlySpan<byte> utf8Xml)
    {
        int i = 0;
        if (utf8Xml.Length >= 3 && utf8Xml[0] == 0xEF && utf8Xml[1] == 0xBB && utf8Xml[2] == 0xBF)
            i = 3;

        while (i < utf8Xml.Length)
        {
            byte b = utf8Xml[i];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') { i++; continue; }
            if (b != (byte)'<') return;
            if (i + 1 >= utf8Xml.Length) return;
            byte next = utf8Xml[i + 1];
            if (next == (byte)'?')
            {
                int end = utf8Xml[(i + 2)..].IndexOf("?>"u8);
                if (end < 0) return;
                i += 2 + end + 2;
                continue;
            }
            if (next == (byte)'!')
            {
                ReadOnlySpan<byte> rest = utf8Xml[(i + 2)..];
                if (rest.StartsWith("--"u8))
                {
                    int end = rest[2..].IndexOf("-->"u8);
                    if (end < 0) return;
                    i += 4 + end + 3;
                    continue;
                }
                if (rest.StartsWith("DOCTYPE"u8))
                {
                    throw new FpmlException(
                        FpmlFailureKind.DtdProhibited,
                        "STX_FPML_DTD_PROHIBITED",
                        "DTD/DOCTYPE declarations are prohibited in FpML documents.");
                }
            }
            return;
        }
    }

    internal static bool IsSafeFragmentHref(string href)
    {
        if (string.IsNullOrEmpty(href) || href[0] != '#' || href.Length == 1)
            return false;
        for (int i = 1; i < href.Length; i++)
        {
            char c = href[i];
            if (c < 0x20 || c == 0x7F || c is '/' or '\\' or ':')
                return false;
        }
        return true;
    }
}
