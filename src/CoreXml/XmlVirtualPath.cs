using System.Buffers;
using System.Text;
using CoreXml.Internal;

namespace CoreXml;

/// <summary>Specifies how percent-encoded sequences are handled during path validation.</summary>
public enum XmlPercentEncodingPolicy
{
    /// <summary>
    /// Rejects malformed percent-encoding, encoded control characters (<c>&lt; 0x20</c> or <c>0x7F</c>),
    /// encoded path separators (<c>%2f</c>, <c>%5c</c>), encoded traversal (<c>%2e</c> dot segments or <c>%2e%2e</c>),
    /// and multi-encoded equivalents (such as <c>%252f</c>, <c>%255c</c>, <c>%252e</c>, or <c>%2500</c>).
    /// </summary>
    RejectEncodedSpecials = 0,

    /// <summary>Rejects any literal <c>%</c> character.</summary>
    RejectAll = 1,

    /// <summary>
    /// Validates percent-encoding with the same restrictions as <see cref="RejectEncodedSpecials"/>
    /// and decodes remaining valid UTF-8 percent-escapes.
    /// </summary>
    DecodeAndValidate = 2,

    /// <summary>Performs no percent-encoding validation or decoding.</summary>
    AllowRaw = 3,
}

/// <summary>Classifies the outcome of validating and normalizing a pure virtual-container path.</summary>
public enum XmlVirtualPathStatus
{
    /// <summary>The virtual path is valid and normalized.</summary>
    Ok = 0,

    /// <summary>The path was null, empty, or produced no resource segments.</summary>
    EmptyPath = 1,

    /// <summary>The path contained an ASCII control character (<c>&lt; 0x20</c> or <c>0x7F</c>).</summary>
    ControlCharacter = 2,

    /// <summary>The path used UNC syntax (<c>\\server\share</c> or <c>//server/share</c>) or a remote <c>file://</c> authority when <see cref="XmlVirtualPathOptions.AllowFileUri"/> is enabled.</summary>
    UncPath = 3,

    /// <summary>The path began with an RFC 3986 URI scheme.</summary>
    UriScheme = 4,

    /// <summary>The path began with a Windows drive prefix (for example <c>C:\</c>, <c>C:/</c>, or <c>C:</c>).</summary>
    DrivePrefix = 5,

    /// <summary>The path was rooted or absolute.</summary>
    AbsolutePath = 6,

    /// <summary>The path contained a backslash (<c>\</c>) when backslashes were prohibited.</summary>
    BackslashProhibited = 7,

    /// <summary>The path contained a prohibited percent-encoded separator, traversal sequence, control character, or disallowed <c>%</c>.</summary>
    PercentEncodedSeparatorOrControl = 8,

    /// <summary>The path contained malformed percent-encoding or invalid UTF-8 bytes after decoding.</summary>
    MalformedPercentEncoding = 9,

    /// <summary>The path contained a prohibited <c>..</c> segment or traversed above the container root.</summary>
    ParentTraversal = 10,

    /// <summary>The path contained an empty segment (such as <c>a//b</c> or a trailing slash).</summary>
    EmptySegment = 11,

    /// <summary>The path contained a <c>.</c> segment when dot segments were prohibited.</summary>
    DotSegmentProhibited = 12,

    /// <summary>The path contained a query string (<c>?</c>) when queries were prohibited.</summary>
    QueryProhibited = 13,

    /// <summary>The path contained a fragment identifier (<c>#</c>) when fragments were prohibited.</summary>
    FragmentProhibited = 14,

    /// <summary>The raw or normalized path exceeded <see cref="XmlVirtualPathOptions.MaxLength"/>.</summary>
    PathTooLong = 15,

    /// <summary>The normalized path exceeded <see cref="XmlVirtualPathOptions.MaxSegments"/>.</summary>
    TooManySegments = 16,

    /// <summary>A segment contained a colon (<c>:</c>) when colons in segments were prohibited.</summary>
    ColonInSegment = 17,
}

/// <summary>
/// Options controlling <see cref="XmlVirtualPath.Normalize"/>.
/// The default value is fail-closed: it rejects backslashes, dot segments, empty segments,
/// parent traversal, absolute paths, queries, fragments, URI schemes, drive prefixes,
/// UNC paths, control characters, and encoded separators/traversal/controls.
/// </summary>
public readonly record struct XmlVirtualPathOptions
{
    /// <summary>Gets or sets a value indicating whether backslashes (<c>\</c>) are accepted and normalized to <c>/</c>.</summary>
    public bool AllowBackslashes { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>.</c> segments are accepted and collapsed.</summary>
    public bool AllowDotSegments { get; init; }

    /// <summary>Gets or sets a value indicating whether empty segments (for example <c>a//b</c> or trailing <c>/</c>) are ignored.</summary>
    public bool AllowEmptySegments { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>..</c> segments are allowed to pop segments within the base directory without escaping root.</summary>
    public bool AllowParentTraversalWithinBase { get; init; }

    /// <summary>Gets or sets a value indicating whether leading <c>/</c> (or <c>\</c> when allowed) is permitted and stripped relative to the virtual root.</summary>
    public bool AllowAbsolutePath { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>#fragment</c> suffixes are permitted and returned separately (ignored when <see cref="AllowLiteralHash"/> is <see langword="true"/>).</summary>
    public bool AllowFragment { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>#</c> is treated as a literal filename character rather than splitting a URI fragment.</summary>
    public bool AllowLiteralHash { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>?query</c> suffixes are permitted.</summary>
    public bool AllowQuery { get; init; }

    /// <summary>Gets or sets a value indicating whether a pure fragment reference (such as <c>#section</c>) is valid when <see cref="AllowFragment"/> is enabled.</summary>
    public bool AllowEmptyPathWithFragment { get; init; }

    /// <summary>Gets or sets a value indicating whether colons (<c>:</c>) inside non-scheme path segments are rejected.</summary>
    public bool RejectColonInSegments { get; init; }

    /// <summary>Gets or sets a value indicating whether local <c>file:///</c> or <c>file://localhost/</c> URIs are unwrapped (remote authorities remain rejected).</summary>
    public bool AllowFileUri { get; init; }

    /// <summary>Gets or sets a value indicating whether leading and trailing whitespace should be trimmed from the input before validation.</summary>
    public bool TrimWhitespace { get; init; }

    /// <summary>Gets or sets how percent-encoded sequences are handled.</summary>
    public XmlPercentEncodingPolicy PercentEncodingPolicy { get; init; }

    /// <summary>Gets or sets the maximum allowed path length in UTF-16 code units, or <c>0</c> for no limit.</summary>
    public int MaxLength { get; init; }

    /// <summary>Gets or sets the maximum allowed normalized segment count, or <c>0</c> for no limit.</summary>
    public int MaxSegments { get; init; }
}

/// <summary>Non-throwing result returned by <see cref="XmlVirtualPath.Normalize"/>.</summary>
/// <param name="Status">The validation status.</param>
/// <param name="NormalizedPath">The normalized forward-slash-separated virtual path when <see cref="IsValid"/> is <see langword="true"/>.</param>
/// <param name="Fragment">The fragment identifier (without leading <c>#</c>) when allowed and present.</param>
public readonly record struct XmlVirtualPathResult(
    XmlVirtualPathStatus Status,
    string? NormalizedPath = null,
    string? Fragment = null)
{
    /// <summary>Gets a value indicating whether validation succeeded.</summary>
    public bool IsValid => Status == XmlVirtualPathStatus.Ok;
}

/// <summary>
/// Pure virtual-container path validator and normalizer performing zero filesystem access.
/// </summary>
public static class XmlVirtualPath
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Validates and normalizes a virtual-container path without touching the filesystem.</summary>
    /// <param name="path">The raw virtual path or reference.</param>
    /// <param name="baseDirectory">Optional normalized base directory within the virtual container.</param>
    /// <param name="options">Validation and normalization options (defaults to fail-closed).</param>
    /// <returns>A non-throwing <see cref="XmlVirtualPathResult"/> describing the outcome.</returns>
    public static XmlVirtualPathResult Normalize(
        string? path,
        string? baseDirectory = null,
        XmlVirtualPathOptions options = default)
    {
        if (string.IsNullOrEmpty(path))
            return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptyPath);

        if (XmlPathConfinement.HasControlCharacters(path.AsSpan()))
            return new XmlVirtualPathResult(XmlVirtualPathStatus.ControlCharacter);

        string working = options.TrimWhitespace ? path.Trim() : path;
        if (working.Length == 0)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptyPath);

        if (options.MaxLength > 0 && working.Length > options.MaxLength)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.PathTooLong);

        if (!options.AllowBackslashes && working.Contains('\\', StringComparison.Ordinal))
            return new XmlVirtualPathResult(XmlVirtualPathStatus.BackslashProhibited);

        if (XmlPathConfinement.IsUncPrefix(working.AsSpan()))
            return new XmlVirtualPathResult(XmlVirtualPathStatus.UncPath);

        string pathPart = working;
        string? fragment = null;
        if (!options.AllowLiteralHash)
        {
            int hashIdx = working.IndexOf('#', StringComparison.Ordinal);
            if (hashIdx >= 0)
            {
                if (!options.AllowFragment)
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.FragmentProhibited);

                fragment = working[(hashIdx + 1)..];
                pathPart = working[..hashIdx];
            }
        }

        if (!options.AllowQuery && pathPart.Contains('?', StringComparison.Ordinal))
            return new XmlVirtualPathResult(XmlVirtualPathStatus.QueryProhibited);

        if (pathPart.Length == 0)
        {
            if (fragment is not null && options.AllowEmptyPathWithFragment)
                return new XmlVirtualPathResult(XmlVirtualPathStatus.Ok, string.Empty, fragment);

            return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptyPath);
        }

        bool unwrappedFileUri = false;
        if (XmlPathConfinement.IsWindowsDrivePrefix(pathPart.AsSpan()))
        {
            return new XmlVirtualPathResult(XmlVirtualPathStatus.DrivePrefix);
        }

        if (XmlPathConfinement.TryGetUriScheme(pathPart.AsSpan(), out ReadOnlySpan<char> scheme))
        {
            if (!options.AllowFileUri || !scheme.Equals("file".AsSpan(), StringComparison.OrdinalIgnoreCase))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.UriScheme);

            if (XmlPathConfinement.IsUncOrRemotePath(pathPart.AsSpan()))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.UncPath);

            XmlVirtualPathStatus unwrapStatus = XmlPathConfinement.TryUnwrapLocalFileUri(
                pathPart.AsSpan(),
                scheme.Length,
                allowWindowsDriveSlash: false,
                options.PercentEncodingPolicy,
                out string? unwrapped);
            if (unwrapStatus != XmlVirtualPathStatus.Ok)
                return new XmlVirtualPathResult(unwrapStatus);

            pathPart = unwrapped!;
            unwrappedFileUri = true;
        }

        if (!unwrappedFileUri)
        {
            XmlVirtualPathStatus pctStatus = ValidateAndOptionallyDecodePercentEncoding(
                pathPart,
                options.PercentEncodingPolicy,
                out pathPart);
            if (pctStatus != XmlVirtualPathStatus.Ok)
                return new XmlVirtualPathResult(pctStatus);
        }

        if (unwrappedFileUri || options.PercentEncodingPolicy == XmlPercentEncodingPolicy.DecodeAndValidate)
        {
            if (XmlPathConfinement.HasControlCharacters(pathPart.AsSpan()))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.ControlCharacter);

            if (!options.AllowBackslashes && pathPart.Contains('\\', StringComparison.Ordinal))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.BackslashProhibited);

            if (XmlPathConfinement.IsUncPrefix(pathPart.AsSpan()))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.UncPath);

            if (XmlPathConfinement.IsWindowsDrivePrefix(pathPart.AsSpan()))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.DrivePrefix);

            if (XmlPathConfinement.TryGetUriScheme(pathPart.AsSpan(), out _))
            {
                if (options.AllowFileUri && XmlPathConfinement.IsUncOrRemotePath(pathPart.AsSpan()))
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.UncPath);

                return new XmlVirtualPathResult(XmlVirtualPathStatus.UriScheme);
            }
        }

        if (pathPart.Length == 0)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptyPath);

        bool startsWithSep = pathPart[0] == '/' || (options.AllowBackslashes && pathPart[0] == '\\');
        if (startsWithSep && !options.AllowAbsolutePath)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.AbsolutePath);

        // Build segment stack from optional base directory (skipped when input is absolute within virtual root).
        var segments = new List<string>(8);
        if (!startsWithSep && !string.IsNullOrEmpty(baseDirectory))
        {
            ReadOnlySpan<char> baseSpan = baseDirectory.AsSpan();
            if (XmlPathConfinement.HasControlCharacters(baseSpan))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.ControlCharacter);

            if (!options.AllowBackslashes && baseSpan.Contains('\\'))
                return new XmlVirtualPathResult(XmlVirtualPathStatus.BackslashProhibited);

            int bPos = 0;
            while (bPos < baseSpan.Length)
            {
                int bSep = options.AllowBackslashes
                    ? baseSpan[bPos..].IndexOfAny('/', '\\')
                    : baseSpan[bPos..].IndexOf('/');
                ReadOnlySpan<char> bPart;
                if (bSep < 0)
                {
                    bPart = baseSpan[bPos..];
                    bPos = baseSpan.Length;
                }
                else
                {
                    bPart = baseSpan.Slice(bPos, bSep);
                    bPos += bSep + 1;
                }

                if (bPart.IsEmpty)
                    continue;

                if (bPart is "." or "..")
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.ParentTraversal);

                segments.Add(bPart.ToString());
            }
        }

        ReadOnlySpan<char> span = pathPart.AsSpan();
        int pos = 0;
        if (startsWithSep)
        {
            while (pos < span.Length && (span[pos] == '/' || (options.AllowBackslashes && span[pos] == '\\')))
                pos++;
        }

        while (pos < span.Length)
        {
            int sepOffset = options.AllowBackslashes
                ? span[pos..].IndexOfAny('/', '\\')
                : span[pos..].IndexOf('/');
            ReadOnlySpan<char> seg;
            bool hadTrailingSep;
            if (sepOffset < 0)
            {
                seg = span[pos..];
                pos = span.Length;
                hadTrailingSep = false;
            }
            else
            {
                seg = span.Slice(pos, sepOffset);
                pos += sepOffset + 1;
                hadTrailingSep = pos == span.Length;
            }

            if (seg.IsEmpty)
            {
                if (!options.AllowEmptySegments)
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptySegment);
                continue;
            }

            if (seg is ".")
            {
                if (!options.AllowDotSegments)
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.DotSegmentProhibited);
            }
            else if (seg is "..")
            {
                if (!options.AllowParentTraversalWithinBase || segments.Count == 0)
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.ParentTraversal);

                segments.RemoveAt(segments.Count - 1);
            }
            else
            {
                if (options.RejectColonInSegments && seg.Contains(':'))
                    return new XmlVirtualPathResult(XmlVirtualPathStatus.ColonInSegment);

                segments.Add(seg.ToString());
            }

            if (hadTrailingSep && !options.AllowEmptySegments)
                return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptySegment);
        }

        if (segments.Count == 0)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.EmptyPath);

        if (options.MaxSegments > 0 && segments.Count > options.MaxSegments)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.TooManySegments);

        string normalized = segments.Count == 1 ? segments[0] : string.Join('/', segments);
        if (options.MaxLength > 0 && normalized.Length > options.MaxLength)
            return new XmlVirtualPathResult(XmlVirtualPathStatus.PathTooLong);

        return new XmlVirtualPathResult(XmlVirtualPathStatus.Ok, normalized, fragment);
    }

    /// <summary>Returns the parent directory portion of a forward-slash-normalized virtual path, or empty string at root.</summary>
    public static string GetDirectory(string normalizedPath)
    {
        ArgumentNullException.ThrowIfNull(normalizedPath);
        int slash = normalizedPath.AsSpan().LastIndexOf('/');
        return slash <= 0 ? string.Empty : normalizedPath[..slash];
    }

    internal static XmlVirtualPathStatus ValidateAndOptionallyDecodePercentEncoding(
        string input,
        XmlPercentEncodingPolicy policy,
        out string output)
    {
        output = input;
        if (policy == XmlPercentEncodingPolicy.AllowRaw)
            return XmlVirtualPathStatus.Ok;

        if (!input.Contains('%', StringComparison.Ordinal))
            return XmlVirtualPathStatus.Ok;

        if (policy == XmlPercentEncodingPolicy.RejectAll)
            return XmlVirtualPathStatus.PercentEncodedSeparatorOrControl;

        bool decode = policy == XmlPercentEncodingPolicy.DecodeAndValidate;
        ReadOnlySpan<char> span = input.AsSpan();
        ArrayBufferWriter<byte>? buffer = decode ? new ArrayBufferWriter<byte>(span.Length) : null;

        int segStart = 0;
        bool segHadPercent = false;
        int segDecodedLen = 0;
        StackBuffer4<char> segProbeStorage = default;
        Span<char> segProbe = segProbeStorage.AsSpan();
        bool checkedMultiEncoded = false;

        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c is '/' or '\\')
            {
                if (segHadPercent && IsEncodedDotOrDotDot(segProbe, segDecodedLen))
                    return XmlVirtualPathStatus.PercentEncodedSeparatorOrControl;

                segStart = i + 1;
                segHadPercent = false;
                segDecodedLen = 0;

                if (buffer is not null)
                    WriteByte(buffer, (byte)c);
                continue;
            }

            if (c != '%')
            {
                if (segDecodedLen < segProbe.Length)
                    segProbe[segDecodedLen] = c;
                segDecodedLen++;

                if (buffer is not null)
                {
                    if (c < 0x80)
                    {
                        WriteByte(buffer, (byte)c);
                    }
                    else
                    {
                        bool isSurrogatePair = char.IsHighSurrogate(c) && i + 1 < span.Length && char.IsLowSurrogate(span[i + 1]);
                        int charCount = isSurrogatePair ? 2 : 1;
                        int maxBytes = Encoding.UTF8.GetMaxByteCount(charCount);
                        Span<byte> dest = buffer.GetSpan(maxBytes);
                        int written = Encoding.UTF8.GetBytes(span.Slice(i, charCount), dest);
                        buffer.Advance(written);
                        if (isSurrogatePair)
                            i++;
                    }
                }

                continue;
            }

            if (!TryParsePercentByte(span, i, out byte b))
                return XmlVirtualPathStatus.MalformedPercentEncoding;

            if (IsForbiddenPercentByte(b))
                return XmlVirtualPathStatus.PercentEncodedSeparatorOrControl;

            // Reject adjacent %2e%2e anywhere inside a segment (including prefixed forms like a%2e%2e).
            if (b == (byte)'.' && i + 5 < span.Length && span[i + 3] == '%' &&
                TryParsePercentByte(span, i + 3, out byte nextB) && nextB == (byte)'.')
            {
                return XmlVirtualPathStatus.PercentEncodedSeparatorOrControl;
            }

            // Detect double-, multi-, or mixed-encoded forbidden bytes (%252f, %255c, %252e, %2500, %25%32%66, ...).
            // Run at most once per invocation because IsMultiEncodedForbidden inspects the entire input span.
            if (b == (byte)'%' && !checkedMultiEncoded)
            {
                checkedMultiEncoded = true;
                if (IsMultiEncodedForbidden(span))
                    return XmlVirtualPathStatus.PercentEncodedSeparatorOrControl;
            }

            segHadPercent = true;
            if (segDecodedLen < segProbe.Length)
                segProbe[segDecodedLen] = b < 0x80 ? (char)b : 'x';
            segDecodedLen++;

            if (buffer is not null)
                WriteByte(buffer, b);

            i += 2;
        }

        if (segHadPercent && segStart <= span.Length && IsEncodedDotOrDotDot(segProbe, segDecodedLen))
            return XmlVirtualPathStatus.PercentEncodedSeparatorOrControl;

        if (buffer is not null)
        {
            try
            {
                output = s_strictUtf8.GetString(buffer.WrittenSpan);
            }
            catch (DecoderFallbackException)
            {
                return XmlVirtualPathStatus.MalformedPercentEncoding;
            }
        }

        return XmlVirtualPathStatus.Ok;
    }

    internal static bool TryParsePercentByte(ReadOnlySpan<char> span, int percentIndex, out byte value)
    {
        if (percentIndex + 2 >= span.Length)
        {
            value = 0;
            return false;
        }

        int hi = FromHexDigit(span[percentIndex + 1]);
        int lo = FromHexDigit(span[percentIndex + 2]);
        if ((hi | lo) < 0)
        {
            value = 0;
            return false;
        }

        value = (byte)((hi << 4) | lo);
        return true;
    }

    private static bool IsForbiddenPercentByte(byte b) =>
        b < 0x20 || b == 0x7F || b == (byte)'/' || b == (byte)'\\';

    private static bool IsEncodedDotOrDotDot(ReadOnlySpan<char> probe, int decodedLength) =>
        (decodedLength == 1 && probe[0] == '.') ||
        (decodedLength == 2 && probe[0] == '.' && probe[1] == '.');

    private static bool IsMultiEncodedForbidden(ReadOnlySpan<char> input)
    {
        const int MaxDecodePasses = 16;
        string current = input.ToString();
        for (int pass = 0; pass < MaxDecodePasses; pass++)
        {
            bool changed = false;
            var sb = new StringBuilder(current.Length);
            ReadOnlySpan<char> span = current.AsSpan();
            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i];
                if (c == '%' && TryParsePercentByte(span, i, out byte b))
                {
                    if (pass > 0 && (IsForbiddenPercentByte(b) || b == (byte)'.'))
                        return true;

                    sb.Append((char)b);
                    changed = true;
                    i += 2;
                }
                else
                {
                    sb.Append(c);
                }
            }

            if (!changed)
                return false;

            current = sb.ToString();
        }

        // Fail closed when repeated percent-decoding does not reach a fixed point within MaxDecodePasses.
        return true;
    }

    private static int FromHexDigit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1,
    };

    private static void WriteByte(ArrayBufferWriter<byte> buffer, byte value)
    {
        Span<byte> dest = buffer.GetSpan(1);
        dest[0] = value;
        buffer.Advance(1);
    }
}
