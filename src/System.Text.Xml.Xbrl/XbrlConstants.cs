using System.Globalization;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Xbrl;

/// <summary>Well-known XML namespace URIs used across XBRL 2.1, Taxonomy Package 1.0, XDT 1.0, iXBRL 1.1, OIM 1.0, Formula 1.0, and Table Linkbase 1.0.</summary>
public static class XbrlNamespaces
{
    /// <summary>XBRL 2.1 instance namespace URI.</summary>
    public const string Xbrli = "http://www.xbrl.org/2003/instance";

    /// <summary>XBRL 2.1 linkbase namespace URI.</summary>
    public const string Link = "http://www.xbrl.org/2003/linkbase";

    /// <summary>W3C XLink namespace URI.</summary>
    public const string XLink = "http://www.w3.org/1999/xlink";

    /// <summary>XBRL Dimensions 1.0 instance namespace URI.</summary>
    public const string Xbrldi = "http://xbrl.org/2006/xbrldi";

    /// <summary>XBRL Dimensions 1.0 taxonomy namespace URI.</summary>
    public const string Xbrldt = "http://xbrl.org/2005/xbrldt";

    /// <summary>Inline XBRL 1.1 namespace URI.</summary>
    public const string Ix11 = "http://www.xbrl.org/2013/inlineXBRL";

    /// <summary>Inline XBRL 1.0 namespace URI.</summary>
    public const string Ix10 = "http://www.xbrl.org/2008/inlineXBRL";

    /// <summary>Inline XBRL Transformation Registry 4 namespace URI.</summary>
    public const string Ixt4 = "http://www.xbrl.org/inlineXBRL/transformation/2020-02-12";

    /// <summary>Inline XBRL Transformation Registry 3 namespace URI.</summary>
    public const string Ixt3 = "http://www.xbrl.org/inlineXBRL/transformation/2015-02-26";

    /// <summary>Inline XBRL Transformation Registry 5 namespace URI.</summary>
    public const string Ixt5 = "http://www.xbrl.org/inlineXBRL/transformation/2022-02-16";

    /// <summary>XHTML namespace URI.</summary>
    public const string Xhtml = "http://www.w3.org/1999/xhtml";

    /// <summary>Taxonomy Package 1.0 metadata namespace URI.</summary>
    public const string TaxonomyPackage = "http://xbrl.org/2016/taxonomy-package";

    /// <summary>OASIS XML Catalog namespace URI.</summary>
    public const string Catalog = "urn:oasis:names:tc:entity:xmlns:xml:catalog";

    /// <summary>OIM 1.0 xBRL-JSON document type URI.</summary>
    public const string OimJsonDocumentType = "https://xbrl.org/2021/xbrl-json";

    /// <summary>OIM 1.0 xBRL-CSV document type URI.</summary>
    public const string OimCsvDocumentType = "https://xbrl.org/2021/xbrl-csv";

    /// <summary>W3C XML Schema namespace URI.</summary>
    public const string Xsd = "http://www.w3.org/2001/XMLSchema";

    /// <summary>W3C XML Schema Instance namespace URI.</summary>
    public const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>W3C XML namespace URI.</summary>
    public const string Xml = "http://www.w3.org/XML/1998/namespace";

    /// <summary>ISO 4217 currency measure namespace URI.</summary>
    public const string Iso4217 = "http://www.xbrl.org/2003/iso4217";

    /// <summary>XBRL Formula 1.0 value assertion namespace URI.</summary>
    public const string ValueAssertion = "http://xbrl.org/2008/assertion/value";

    /// <summary>XBRL Formula 1.0 existence assertion namespace URI.</summary>
    public const string ExistenceAssertion = "http://xbrl.org/2008/assertion/existence";

    /// <summary>XBRL Formula 1.0 consistency assertion namespace URI.</summary>
    public const string ConsistencyAssertion = "http://xbrl.org/2008/assertion/consistency";

    /// <summary>XBRL Variables 1.0 namespace URI.</summary>
    public const string Variable = "http://xbrl.org/2008/variable";

    /// <summary>XBRL Concept Filter namespace URI.</summary>
    public const string ConceptFilter = "http://xbrl.org/2008/filter/concept";

    /// <summary>XBRL Table Linkbase 1.0 namespace URI.</summary>
    public const string Table = "http://xbrl.org/2014/table";

    /// <summary>XBRL Dimensions 1.0 arcrole for <c>hypercube-dimension</c>.</summary>
    public const string ArcRoleHypercubeDimension = "http://xbrl.org/int/dim/arcrole/hypercube-dimension";

    /// <summary>XBRL Dimensions 1.0 arcrole for <c>all</c>.</summary>
    public const string ArcRoleAll = "http://xbrl.org/int/dim/arcrole/all";

    /// <summary>XBRL Dimensions 1.0 arcrole for <c>notAll</c>.</summary>
    public const string ArcRoleNotAll = "http://xbrl.org/int/dim/arcrole/notAll";

    /// <summary>XBRL Dimensions 1.0 arcrole for <c>dimension-domain</c>.</summary>
    public const string ArcRoleDimensionDomain = "http://xbrl.org/int/dim/arcrole/dimension-domain";

    /// <summary>XBRL Dimensions 1.0 arcrole for <c>domain-member</c>.</summary>
    public const string ArcRoleDomainMember = "http://xbrl.org/int/dim/arcrole/domain-member";

    /// <summary>XBRL Dimensions 1.0 arcrole for <c>dimension-default</c>.</summary>
    public const string ArcRoleDimensionDefault = "http://xbrl.org/int/dim/arcrole/dimension-default";

    /// <summary>XBRL 2.1 footnote arcrole URI.</summary>
    public const string ArcRoleFactFootnote = "http://www.xbrl.org/2003/arcrole/fact-footnote";

    /// <summary>XBRL 2.1 parent-child presentation arcrole URI.</summary>
    public const string ArcRoleParentChild = "http://www.xbrl.org/2003/arcrole/parent-child";

    /// <summary>XBRL 2.1 summation-item calculation arcrole URI.</summary>
    public const string ArcRoleSummationItem = "http://www.xbrl.org/2003/arcrole/summation-item";

    /// <summary>XBRL 2.1 concept-label arcrole URI.</summary>
    public const string ArcRoleConceptLabel = "http://www.xbrl.org/2003/arcrole/concept-label";

    /// <summary>XBRL 2.1 concept-reference arcrole URI.</summary>
    public const string ArcRoleConceptReference = "http://www.xbrl.org/2003/arcrole/concept-reference";

    /// <summary>XBRL Formula 1.0 variable-set arcrole URI.</summary>
    public const string ArcRoleVariableSet = "http://xbrl.org/arcrole/2008/variable-set";

    /// <summary>XBRL Formula 1.0 variable-filter arcrole URI.</summary>
    public const string ArcRoleVariableFilter = "http://xbrl.org/arcrole/2008/variable-filter";
}

/// <summary>Categorizes failures raised by <see cref="XbrlException"/>.</summary>
public enum XbrlFailureKind
{
    /// <summary>Unspecified XBRL error.</summary>
    None = 0,

    /// <summary>Malformed or invalid Taxonomy Package 1.0 archive.</summary>
    InvalidPackage = 1,

    /// <summary>Path traversal, symlink, absolute, UNC, or control-character path violation.</summary>
    PathViolation = 2,

    /// <summary>Unmapped remote URI or network fetch attempt prohibited by offline catalog policy.</summary>
    RemoteReferenceProhibited = 3,

    /// <summary>DTD or entity declaration rejected fail-closed.</summary>
    DtdProhibited = 4,

    /// <summary>Malformed XML input.</summary>
    InvalidXml = 5,

    /// <summary>Invalid taxonomy schema or linkbase structure.</summary>
    InvalidTaxonomy = 6,

    /// <summary>Invalid XBRL or Inline XBRL instance structure.</summary>
    InvalidInstance = 7,

    /// <summary>Duplicate identifier, context, unit, concept, or policy element.</summary>
    DuplicateDefinition = 8,

    /// <summary>XBRL Dimensions 1.0 constraint violation.</summary>
    DimensionViolation = 9,

    /// <summary>Cyclic <c>continuedAt</c> chain detected in Inline XBRL.</summary>
    ContinuationCycle = 10,

    /// <summary>Inline XBRL <c>continuedAt</c> chain exceeded configured depth limit.</summary>
    ContinuationDepthExceeded = 11,

    /// <summary>Missing required <c>xml:lang</c> attribute on <c>ix:nonNumeric</c>.</summary>
    MissingLanguage = 12,

    /// <summary>Unknown or invalid Inline XBRL transformation format or numeric lexical value.</summary>
    InvalidFormat = 13,

    /// <summary>Invalid OIM xBRL-JSON or xBRL-CSV document.</summary>
    OimError = 14,

    /// <summary>Invalid Formula 1.0 or Table Linkbase 1.0 definition or expression.</summary>
    FormulaError = 15,

    /// <summary>Configured resource quota exceeded.</summary>
    LimitExceeded = 16,
}

/// <summary>Exception thrown when XBRL package, DTS, instance, iXBRL, OIM, or formula processing fails.</summary>
public sealed class XbrlException : Exception
{
    /// <summary>Gets the failure category.</summary>
    public XbrlFailureKind FailureKind { get; }

    /// <summary>Gets a stable diagnostic code identifying the failure.</summary>
    public string Code { get; }

    /// <summary>Initializes a new <see cref="XbrlException"/>.</summary>
    public XbrlException(XbrlFailureKind failureKind, string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = failureKind;
        Code = code ?? throw new ArgumentNullException(nameof(code));
    }
}

/// <summary>Bounded resource quotas for XBRL package, DTS, instance, iXBRL, and OIM processing.</summary>
public sealed class XbrlLimits
{
    /// <summary>Gets the default XBRL resource limits.</summary>
    public static XbrlLimits Default { get; } = new();

    /// <summary>Gets or sets the maximum entries permitted in a Taxonomy Package ZIP archive. Defaults to 10,000.</summary>
    public int MaxEntries { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum decompressed bytes per ZIP entry. Defaults to 64 MiB.</summary>
    public long MaxEntryBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>Gets or sets the maximum aggregate decompressed bytes across a package. Defaults to 256 MiB.</summary>
    public long MaxTotalBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Gets or sets the maximum decompression ratio per ZIP entry. Defaults to 100.0.</summary>
    public double MaxCompressionRatio { get; set; } = 100.0;

    /// <summary>Gets or sets the maximum XML document byte size. Defaults to 64 MiB.</summary>
    public int MaxDocumentBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>Gets or sets the maximum element nesting depth. Defaults to 64.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of DTS documents loaded transitively. Defaults to 1,024.</summary>
    public int MaxDtsDocuments { get; set; } = 1_024;

    /// <summary>Gets or sets the maximum facts permitted in an instance. Defaults to 200,000.</summary>
    public int MaxFacts { get; set; } = 200_000;

    /// <summary>Gets or sets the maximum contexts permitted in an instance. Defaults to 100,000.</summary>
    public int MaxContexts { get; set; } = 100_000;

    /// <summary>Gets or sets the maximum units permitted in an instance. Defaults to 10,000.</summary>
    public int MaxUnits { get; set; } = 10_000;

    /// <summary>Gets or sets the maximum <c>continuedAt</c> chain depth in Inline XBRL. Defaults to 64.</summary>
    public int MaxContinuationDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum rows permitted when reading xBRL-CSV tables. Defaults to 200,000.</summary>
    public int MaxCsvRows { get; set; } = 200_000;

    /// <summary>Gets or sets the maximum byte size permitted for xBRL-CSV tables. Defaults to 64 MiB.</summary>
    public int MaxCsvBytes { get; set; } = 64 * 1024 * 1024;

    /// <summary>Validates that all configured quotas are positive and finite.</summary>
    public void Validate()
    {
        if (MaxEntries <= 0) throw new InvalidOperationException("MaxEntries must be positive.");
        if (MaxEntryBytes <= 0) throw new InvalidOperationException("MaxEntryBytes must be positive.");
        if (MaxTotalBytes <= 0) throw new InvalidOperationException("MaxTotalBytes must be positive.");
        if (double.IsNaN(MaxCompressionRatio) || double.IsInfinity(MaxCompressionRatio) || MaxCompressionRatio <= 0.0)
            throw new InvalidOperationException("MaxCompressionRatio must be positive and finite.");
        if (MaxDocumentBytes <= 0) throw new InvalidOperationException("MaxDocumentBytes must be positive.");
        if (MaxDepth <= 0) throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxDtsDocuments <= 0) throw new InvalidOperationException("MaxDtsDocuments must be positive.");
        if (MaxFacts <= 0) throw new InvalidOperationException("MaxFacts must be positive.");
        if (MaxContexts <= 0) throw new InvalidOperationException("MaxContexts must be positive.");
        if (MaxUnits <= 0) throw new InvalidOperationException("MaxUnits must be positive.");
        if (MaxContinuationDepth <= 0) throw new InvalidOperationException("MaxContinuationDepth must be positive.");
        if (MaxCsvRows <= 0) throw new InvalidOperationException("MaxCsvRows must be positive.");
        if (MaxCsvBytes <= 0) throw new InvalidOperationException("MaxCsvBytes must be positive.");
    }

    internal XbrlLimits CloneValidated()
    {
        Validate();
        return new XbrlLimits
        {
            MaxEntries = MaxEntries,
            MaxEntryBytes = MaxEntryBytes,
            MaxTotalBytes = MaxTotalBytes,
            MaxCompressionRatio = MaxCompressionRatio,
            MaxDocumentBytes = MaxDocumentBytes,
            MaxDepth = MaxDepth,
            MaxDtsDocuments = MaxDtsDocuments,
            MaxFacts = MaxFacts,
            MaxContexts = MaxContexts,
            MaxUnits = MaxUnits,
            MaxContinuationDepth = MaxContinuationDepth,
            MaxCsvRows = MaxCsvRows,
            MaxCsvBytes = MaxCsvBytes,
        };
    }
}

internal static class XbrlGuards
{
    internal static bool HasControlCharacters(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c == 0x7F)
                return true;
        }
        return false;
    }

    internal static bool IsRemoteOrUncUri(ReadOnlySpan<char> uri)
    {
        ReadOnlySpan<char> trimmed = uri.TrimStart();
        if (trimmed.IsEmpty)
            return false;
        if (trimmed.StartsWith("\\\\".AsSpan(), StringComparison.Ordinal) ||
            trimmed.StartsWith("//".AsSpan(), StringComparison.Ordinal))
        {
            return true;
        }

        if (trimmed.Length >= 3 && char.IsAsciiLetter(trimmed[0]))
        {
            int colon = -1;
            for (int i = 1; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == ':')
                {
                    colon = i;
                    break;
                }
                if (!char.IsAsciiLetterOrDigit(c) && c != '+' && c != '-' && c != '.')
                    return false;
            }

            // Reject drive-letter absolute paths (e.g., C:\...) as well as URI schemes like http:, https:, ftp:, file:.
            if (colon == 1 && trimmed.Length >= 3 && (trimmed[2] == '\\' || trimmed[2] == '/'))
                return true;

            if (colon >= 2)
            {
                ReadOnlySpan<char> scheme = trimmed[..colon];
                return !scheme.Equals("urn", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    internal static string NormalizeRelativePackagePath(string rawPath, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_EMPTY_PATH", "Package path cannot be empty.");

        if (HasControlCharacters(rawPath))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_CTRL_CHAR", "Package path contains control characters.");

        if (rawPath.Contains('\\', StringComparison.Ordinal))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_BACKSLASH", $"Package path '{rawPath}' cannot contain backslashes.");

        if (rawPath.Length > 0 && rawPath[0] == '/')
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_ABS_PATH", $"Package path '{rawPath}' cannot be absolute.");

        if (IsRemoteOrUncUri(rawPath))
            throw new XbrlException(XbrlFailureKind.RemoteReferenceProhibited, "STX_XBRL_REMOTE_PATH", $"Remote or absolute URI '{rawPath}' is prohibited.");

        var segments = new List<string>();
        if (!string.IsNullOrEmpty(baseDirectory))
        {
            foreach (string part in baseDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "." or "..")
                    throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_BASE_PATH", $"Invalid base directory '{baseDirectory}'.");
                segments.Add(part);
            }
        }

        string pathOnly = rawPath;
        int hashIdx = pathOnly.IndexOf('#', StringComparison.Ordinal);
        if (hashIdx >= 0)
            pathOnly = pathOnly[..hashIdx];
        int queryIdx = pathOnly.IndexOf('?', StringComparison.Ordinal);
        if (queryIdx >= 0)
            pathOnly = pathOnly[..queryIdx];

        foreach (string part in pathOnly.Split('/', StringSplitOptions.None))
        {
            if (part.Length == 0 || string.Equals(part, ".", StringComparison.Ordinal))
                continue;
            if (string.Equals(part, "..", StringComparison.Ordinal))
            {
                if (segments.Count == 0)
                    throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_TRAVERSAL", $"Path '{rawPath}' escapes package root.");
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            if (part.Length >= 2 && char.IsAsciiLetter(part[0]) && part[1] == ':')
                throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_DRIVE_PATH", $"Drive path segment '{part}' is prohibited.");
            segments.Add(part);
        }

        if (segments.Count == 0)
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_EMPTY_NORM", $"Path '{rawPath}' normalized to empty.");

        return string.Join('/', segments);
    }

    internal static void EnsureContainedWithinPrefix(string normalizedPath, string requiredRootPrefix)
    {
        if (HasControlCharacters(normalizedPath))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_CTRL_CHAR", "Path contains control characters.");

        string prefixWithSlash = requiredRootPrefix.Length > 0 && requiredRootPrefix[^1] == '/' ? requiredRootPrefix : requiredRootPrefix + "/";
        if (!normalizedPath.StartsWith(prefixWithSlash, StringComparison.Ordinal))
        {
            throw new XbrlException(
                XbrlFailureKind.PathViolation,
                "STX_XBRL_ROOT_ESCAPE",
                $"Path '{normalizedPath}' escapes package root '{prefixWithSlash}'.");
        }
    }

    internal static void EnsureNotSymlinkPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || HasControlCharacters(path))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_INVALID_FILE", "File path is empty or contains control characters.");

        // Check raw lexical path segments BEFORE Path.GetFullPath collapses "symlink_dir/../real.zip".
        CheckLexicalSymlinkSegments(path);

        // Check FileAttributes and LinkTarget on the resolved entry and ancestors without gating on File.Exists.
        string full = Path.GetFullPath(path);
        var fileInfo = new FileInfo(full);
        if (fileInfo.LinkTarget is not null)
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_SYMLINK", $"Symlink file '{path}' is prohibited.");

        if (fileInfo.Attributes != (FileAttributes)(-1) && fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_REPARSE", $"Reparse point '{path}' is prohibited.");

        // Also walk ancestor directories to catch symlinked parent directories.
        DirectoryInfo? dir = fileInfo.Directory;
        while (dir is not null)
        {
            if (dir.LinkTarget is not null || (dir.Attributes != (FileAttributes)(-1) && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_SYMLINK_DIR", $"Symlinked parent directory '{dir.FullName}' is prohibited.");
            dir = dir.Parent;
        }
    }

    private static void CheckLexicalSymlinkSegments(string rawPath)
    {
        var prefix = new StringBuilder(rawPath.Length);
        bool isAbsolute = Path.IsPathRooted(rawPath);
        if (isAbsolute && rawPath.Length > 0 && rawPath[0] is '/' or '\\')
            prefix.Append(rawPath[0]);

        string[] segments = rawPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (string.Equals(seg, "..", StringComparison.Ordinal))
                break; // All preceding segments already checked; stop before lexical collapse.
            if (string.Equals(seg, ".", StringComparison.Ordinal))
                continue;

            if (prefix.Length > 0 && prefix[^1] is not ('/' or '\\'))
                prefix.Append(Path.DirectorySeparatorChar);
            prefix.Append(seg);

            string current = prefix.ToString();
            if (i == 0 && seg.Length == 2 && char.IsAsciiLetter(seg[0]) && seg[1] == ':')
                continue;

            var di = new DirectoryInfo(current);
            if (di.LinkTarget is not null || (di.Attributes != (FileAttributes)(-1) && di.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_SYMLINK_DIR", $"Symlinked path segment '{current}' is prohibited.");

            var fi = new FileInfo(current);
            if (fi.LinkTarget is not null || (fi.Attributes != (FileAttributes)(-1) && fi.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new XbrlException(XbrlFailureKind.PathViolation, "STX_XBRL_SYMLINK", $"Symlinked path segment '{current}' is prohibited.");
        }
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

            // Reject silent System.Decimal rounding on >28-digit values below decimal.MaxValue
            // by verifying canonical normalized equality against candidate.ToString().
            string roundTripped = candidate.ToString(CultureInfo.InvariantCulture);
            if (!TryNormalizeCanonicalDecimal(trimmed, out string inputSig, out long inputScale, out bool inputNeg) ||
                !TryNormalizeCanonicalDecimal(roundTripped, out string rtSig, out long rtScale, out bool rtNeg))
            {
                return false;
            }

            if (inputNeg != rtNeg || inputScale != rtScale || !string.Equals(inputSig, rtSig, StringComparison.Ordinal))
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
        if (eIdx >= 0)
        {
            if (!long.TryParse(s[(i + eIdx + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
                return false;
        }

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

    internal static bool IsValidLexicalDecimal(ReadOnlySpan<char> lexical)
    {
        ReadOnlySpan<char> s = lexical.Trim();
        if (s.IsEmpty)
            return false;

        int i = 0;
        if (s[i] is '+' or '-')
        {
            i++;
            if (i >= s.Length)
                return false;
        }

        bool sawDigit = false;
        bool sawDot = false;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsAsciiDigit(c))
            {
                sawDigit = true;
                i++;
            }
            else if (c == '.' && !sawDot)
            {
                sawDot = true;
                i++;
            }
            else
            {
                break;
            }
        }

        if (!sawDigit)
            return false;

        if (i < s.Length && s[i] is 'e' or 'E')
        {
            i++;
            if (i < s.Length && s[i] is '+' or '-')
                i++;
            bool sawExpDigit = false;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                sawExpDigit = true;
                i++;
            }
            if (!sawExpDigit)
                return false;
        }

        return i == s.Length;
    }

    /// <summary>Scales an exact decimal lexical string by 10^scale without using binary floating-point.</summary>
    internal static string ScaleExactDecimal(string lexical, int scale)
    {
        if (scale == 0)
            return lexical;

        string s = lexical.Trim();
        bool negative = false;
        int start = 0;
        if (s.Length > 0 && s[0] is '+' or '-')
        {
            negative = s[0] == '-';
            start = 1;
        }

        string body = s[start..];
        int eIdx = body.IndexOfAny(['e', 'E']);
        int exponent = 0;
        if (eIdx >= 0)
        {
            if (!int.TryParse(body.AsSpan(eIdx + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsedExp))
                throw new XbrlException(XbrlFailureKind.InvalidFormat, "STX_XBRL_SCALE_OVERFLOW", $"Exponent overflow in decimal '{lexical}'.");
            exponent = parsedExp;
            body = body[..eIdx];
        }

        int dotIdx = body.IndexOf('.', StringComparison.Ordinal);
        string digits;
        int fracLen;
        if (dotIdx >= 0)
        {
            digits = string.Concat(body.AsSpan(0, dotIdx), body.AsSpan(dotIdx + 1));
            fracLen = body.Length - dotIdx - 1;
        }
        else
        {
            digits = body;
            fracLen = 0;
        }

        long totalShift;
        try
        {
            totalShift = checked((long)exponent + scale - fracLen);
        }
        catch (OverflowException ex)
        {
            throw new XbrlException(XbrlFailureKind.InvalidFormat, "STX_XBRL_SCALE_OVERFLOW", string.Create(CultureInfo.InvariantCulture, $"Scale overflow on decimal '{lexical}' with scale {scale}."), ex);
        }

        if (totalShift < -10_000 || totalShift > 10_000)
            throw new XbrlException(XbrlFailureKind.InvalidFormat, "STX_XBRL_SCALE_RANGE", string.Create(CultureInfo.InvariantCulture, $"Scale shift {totalShift} exceeds bounded decimal precision."));

        // Trim leading zeros before placing decimal point, keeping at least one zero if all zeros.
        int firstNonZero = 0;
        while (firstNonZero < digits.Length - 1 && digits[firstNonZero] == '0')
            firstNonZero++;
        digits = digits[firstNonZero..];

        if (string.Equals(digits, "0", StringComparison.Ordinal))
            return "0";

        string unsignedResult;
        if (totalShift >= 0)
        {
            unsignedResult = totalShift == 0 ? digits : digits + new string('0', (int)totalShift);
        }
        else
        {
            int newPointPos = digits.Length + (int)totalShift;
            if (newPointPos > 0)
            {
                unsignedResult = string.Concat(digits.AsSpan(0, newPointPos), ".", digits.AsSpan(newPointPos));
            }
            else
            {
                unsignedResult = string.Concat("0.", new string('0', -newPointPos), digits);
            }
        }

        return negative ? "-" + unsignedResult : unsignedResult;
    }

    internal static void SkipElement(ref Utf8XmlReader reader)
    {
        if (reader.TokenType != XmlTokenType.StartElement)
            return;

        int targetDepth = reader.CurrentDepth - 1;
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == targetDepth)
                return;
        }

        throw new XbrlException(XbrlFailureKind.InvalidXml, "STX_XBRL_UNEXPECTED_EOF", "Unexpected end of XML while skipping element body.");
    }

    internal static string ReadElementTextAndSkipChildren(ref Utf8XmlReader reader)
    {
        if (reader.TokenType != XmlTokenType.StartElement)
            return string.Empty;

        int targetDepth = reader.CurrentDepth - 1;
        var sb = new StringBuilder();
        while (reader.Read())
        {
            if (reader.TokenType == XmlTokenType.EndElement && reader.CurrentDepth == targetDepth)
                return sb.ToString();

            if (reader.TokenType is XmlTokenType.Text or XmlTokenType.CData or XmlTokenType.Whitespace)
            {
                sb.Append(reader.GetString());
            }
            else if (reader.TokenType == XmlTokenType.StartElement)
            {
                SkipElement(ref reader);
            }
        }

        throw new XbrlException(XbrlFailureKind.InvalidXml, "STX_XBRL_UNEXPECTED_EOF", "Unexpected end of XML while reading element text.");
    }

    internal static XmlExpandedName ResolveQName(string qname, IReadOnlyDictionary<string, string> namespaces, bool useDefaultNamespace)
    {
        int colon = qname.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            if (useDefaultNamespace && namespaces.TryGetValue(string.Empty, out string? defaultNs) && defaultNs.Length > 0)
                return new XmlExpandedName(qname, defaultNs);
            return new XmlExpandedName(qname, string.Empty);
        }

        if (colon == 0 || colon == qname.Length - 1 || qname.AsSpan(colon + 1).IndexOf(':') >= 0)
            throw new XbrlException(XbrlFailureKind.InvalidXml, "STX_XBRL_INVALID_QNAME", $"Invalid QName '{qname}'.");

        string prefix = qname[..colon];
        string local = qname[(colon + 1)..];
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return new XmlExpandedName(local, XbrlNamespaces.Xml);

        if (!namespaces.TryGetValue(prefix, out string? uri))
            throw new XbrlException(XbrlFailureKind.InvalidXml, "STX_XBRL_UNBOUND_PREFIX", $"Unbound namespace prefix '{prefix}' in QName '{qname}'.");

        return new XmlExpandedName(local, uri);
    }

    internal static string GetDirectoryName(string normalizedPath)
    {
        int slash = normalizedPath.AsSpan().LastIndexOf('/');
        return slash <= 0 ? string.Empty : normalizedPath[..slash];
    }

    internal static string FormatXmlExpandedName(XmlExpandedName name, IReadOnlyDictionary<string, string>? uriToPrefix)
    {
        if (name.Namespace.Length == 0)
            return name.Name;

        if (uriToPrefix is not null && uriToPrefix.TryGetValue(name.Namespace, out string? prefix) && !string.IsNullOrEmpty(prefix))
            return string.Concat(prefix, ":", name.Name);

        return string.Create(CultureInfo.InvariantCulture, $"Q{{{name.Namespace}}}{name.Name}");
    }

    internal static void ThrowIfDtd(ReadOnlySpan<byte> utf8Xml, string sourceName)
    {
        // Utf8XmlReader already rejects DTDs; fast pre-scan also catches malformed DOCTYPE declarations with clear error kind.
        int i = 0;
        if (utf8Xml.Length >= 3 && utf8Xml[0] == 0xEF && utf8Xml[1] == 0xBB && utf8Xml[2] == 0xBF)
            i = 3;

        while (i < utf8Xml.Length)
        {
            byte b = utf8Xml[i];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                i++;
                continue;
            }
            if (b != (byte)'<')
                return;
            if (i + 1 >= utf8Xml.Length)
                return;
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
                    throw new XbrlException(
                        XbrlFailureKind.DtdProhibited,
                        "STX_XBRL_DTD_PROHIBITED",
                        $"DTD/DOCTYPE declarations are prohibited in '{sourceName}'.");
                }
            }
            return;
        }
    }

    internal static XmlDocument ParseDocumentStrict(ReadOnlySpan<byte> utf8Xml, XbrlLimits limits, string sourceName)
    {
        if (utf8Xml.Length > limits.MaxDocumentBytes)
        {
            throw new XbrlException(
                XbrlFailureKind.LimitExceeded,
                "STX_XBRL_DOC_TOO_LARGE",
                string.Create(CultureInfo.InvariantCulture, $"XML document '{sourceName}' ({utf8Xml.Length} bytes) exceeds MaxDocumentBytes ({limits.MaxDocumentBytes})."));
        }

        ThrowIfDtd(utf8Xml, sourceName);
        try
        {
            return XmlDocument.Parse(
                utf8Xml,
                new XmlDocumentOptions
                {
                    MaxDocumentBytes = limits.MaxDocumentBytes,
                    ReaderOptions = new Utf8XmlReaderOptions { MaxDepth = limits.MaxDepth },
                });
        }
        catch (XbrlException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or XmlProcessingException)
        {
            if (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("DOCTYPE", StringComparison.OrdinalIgnoreCase))
            {
                throw new XbrlException(XbrlFailureKind.DtdProhibited, "STX_XBRL_DTD_PROHIBITED", $"DTD prohibited in '{sourceName}'.", ex);
            }
            throw new XbrlException(XbrlFailureKind.InvalidXml, "STX_XBRL_INVALID_XML", $"Failed to parse XML '{sourceName}': {ex.Message}", ex);
        }
    }
}
