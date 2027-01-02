using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Mtom;

/// <summary>
/// Zero-dependency RFC 2045 / RFC 2046 / RFC 2387 MIME <c>multipart/*</c> <c>Content-Type</c>
/// parser, formatter, and CSPRNG boundary generator shared across MTOM/XOP, SwA, and AS4 codecs.
/// </summary>
public sealed class XmlMultipartContentType
{
    private const int MaxOutboundBoundaryLength = 70;
    private const int BoundaryRandomBytes = 24;
    private const int MaxQuotedParamLength = 512;

    private static readonly SearchValues<char> s_validBoundaryChars = SearchValues.Create(
        "!#$%&'()*+,-./0123456789:<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");
    private static readonly SearchValues<char> s_validQuotedParamChars = SearchValues.Create(
        " !#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");
    private static readonly SearchValues<char> s_invalidTokenChars = SearchValues.Create(
        " ()<>@,;:\\\"/[]?=");

    private XmlMultipartContentType(
        string mediaType,
        string boundary,
        string? type,
        string? start,
        string? startInfo,
        IReadOnlyDictionary<string, string> parameters)
    {
        MediaType = mediaType;
        Boundary = boundary;
        Type = type;
        Start = start;
        StartInfo = startInfo;
        Parameters = parameters;
    }

    /// <summary>Gets the MIME media type (for example <c>multipart/related</c>).</summary>
    public string MediaType { get; }

    /// <summary>Gets the extracted MIME <c>boundary</c> parameter value.</summary>
    public string Boundary { get; }

    /// <summary>Gets the optional <c>type</c> parameter value (for example <c>application/xop+xml</c> or <c>application/soap+xml</c>).</summary>
    public string? Type { get; }

    /// <summary>Gets the optional raw <c>start</c> parameter value (before <c>Content-ID</c> normalization).</summary>
    public string? Start { get; }

    /// <summary>Gets the optional <c>start-info</c> parameter value.</summary>
    public string? StartInfo { get; }

    /// <summary>Gets the case-insensitive dictionary of parsed <c>Content-Type</c> parameters.</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; }

    /// <summary>
    /// Attempts to normalize <see cref="Start"/> as an RFC 2392 MIME <c>Content-ID</c>
    /// (stripping optional surrounding <c>&lt;...&gt;</c> and validating allowed characters).
    /// </summary>
    public bool TryGetNormalizedStartContentId([NotNullWhen(true)] out string? contentId) =>
        XmlXopCid.TryNormalizeHeaderContentId(Start, out contentId);

    /// <summary>
    /// Parses and validates a MIME <c>multipart/*</c> <c>Content-Type</c> header strictly according to RFC 2045 quoted-string rules.
    /// </summary>
    /// <param name="contentTypeHeader">The raw HTTP/MIME <c>Content-Type</c> header value.</param>
    /// <param name="requireMultipartRelated">When <see langword="true"/> (default), requires the media type to be <c>multipart/related</c>.</param>
    /// <param name="rejectDuplicateParameters">When <see langword="true"/> (default), rejects duplicate case-insensitive parameters.</param>
    public static XmlMultipartContentType Parse(
        string contentTypeHeader,
        bool requireMultipartRelated = true,
        bool rejectDuplicateParameters = true)
    {
        if (!TryParseCore(contentTypeHeader, requireMultipartRelated, rejectDuplicateParameters, out XmlMultipartContentType? result, out string? error))
            throw new XmlProcessingException(error);
        return result;
    }

    /// <summary>
    /// Attempts to parse and validate a MIME <c>multipart/*</c> <c>Content-Type</c> header without throwing.
    /// </summary>
    /// <param name="contentTypeHeader">The raw HTTP/MIME <c>Content-Type</c> header value.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the parsed <see cref="XmlMultipartContentType"/>.</param>
    /// <param name="requireMultipartRelated">When <see langword="true"/> (default), requires the media type to be <c>multipart/related</c>.</param>
    /// <param name="rejectDuplicateParameters">When <see langword="true"/> (default), rejects duplicate case-insensitive parameters.</param>
    public static bool TryParse(
        string? contentTypeHeader,
        [NotNullWhen(true)] out XmlMultipartContentType? result,
        bool requireMultipartRelated = true,
        bool rejectDuplicateParameters = true) =>
        TryParseCore(contentTypeHeader, requireMultipartRelated, rejectDuplicateParameters, out result, out _);

    /// <summary>
    /// Formats a validated RFC 2387 <c>multipart/related</c> <c>Content-Type</c> header value.
    /// </summary>
    public static string FormatMultipartRelated(
        string boundary,
        string? type = null,
        string? startContentId = null,
        string? startInfo = null)
    {
        if (!IsValidBoundary(boundary))
            throw new ArgumentException("MIME boundary length must be between 1 and 70 valid RFC 2046 characters.", nameof(boundary));

        int totalLen = XmlXopConstants.MultipartRelatedMediaType.Length + 12 + boundary.Length + 1; // "; boundary=\"" + boundary + "\""

        if (!string.IsNullOrEmpty(type))
        {
            ValidateQuotedParamValue(type, nameof(type));
            totalLen += 8 + type.Length + 1; // "; type=\"" + type + "\""
        }

        string? normalizedStart = null;
        if (!string.IsNullOrEmpty(startContentId))
        {
            normalizedStart = XmlXopCid.NormalizeHeaderContentId(startContentId);
            totalLen += 10 + normalizedStart.Length + 2; // "; start=\"<" + normalizedStart + ">\""
        }

        if (!string.IsNullOrEmpty(startInfo))
        {
            int escapedStartInfoLen = ValidateAndGetEscapedQuotedParamLength(startInfo, nameof(startInfo));
            totalLen += 14 + escapedStartInfoLen + 1; // "; start-info=\"" + escaped(startInfo) + "\""
        }

        return string.Create(totalLen, (boundary, type, normalizedStart, startInfo), static (span, state) =>
        {
            int pos = 0;
            CopyChars(span, ref pos, XmlXopConstants.MultipartRelatedMediaType);
            if (!string.IsNullOrEmpty(state.type))
            {
                CopyChars(span, ref pos, "; type=\"");
                CopyChars(span, ref pos, state.type);
                span[pos++] = '"';
            }

            if (state.normalizedStart is not null)
            {
                CopyChars(span, ref pos, "; start=\"<");
                CopyChars(span, ref pos, state.normalizedStart);
                CopyChars(span, ref pos, ">\"");
            }

            CopyChars(span, ref pos, "; boundary=\"");
            CopyChars(span, ref pos, state.boundary);
            span[pos++] = '"';

            if (!string.IsNullOrEmpty(state.startInfo))
            {
                CopyChars(span, ref pos, "; start-info=\"");
                CopyEscapedQuotedParamChars(span, ref pos, state.startInfo);
                span[pos++] = '"';
            }
        });
    }

    private static void CopyChars(Span<char> dest, ref int pos, ReadOnlySpan<char> src)
    {
        src.CopyTo(dest[pos..]);
        pos += src.Length;
    }

    /// <summary>
    /// Generates a cryptographically random RFC 2046 MIME multipart boundary (192 bits of entropy)
    /// prefixed with <paramref name="prefix"/> and total length at most 70 characters.
    /// </summary>
    public static string CreateBoundary(string prefix = "corexml")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        int maxPrefixLen = MaxOutboundBoundaryLength - 1 - (BoundaryRandomBytes * 2);
        if (prefix.Length > maxPrefixLen || prefix.AsSpan().ContainsAnyExcept(s_validBoundaryChars))
            throw new ArgumentException("MIME boundary prefix contains invalid characters or exceeds maximum permitted length.", nameof(prefix));

        StackBuffer32<byte> randomStorage = default;
        Span<byte> random = randomStorage.AsSpan(BoundaryRandomBytes);
        RandomNumberGenerator.Fill(random);
        return string.Concat(prefix, "-", Convert.ToHexStringLower(random));
    }

    /// <summary>
    /// Determines whether <paramref name="boundary"/> is a valid outbound RFC 2046 MIME boundary
    /// (1 to 70 safe printable ASCII token characters, excluding whitespace, quotes, and control characters).
    /// </summary>
    public static bool IsValidBoundary([NotNullWhen(true)] string? boundary) =>
        !string.IsNullOrEmpty(boundary) &&
        boundary.Length <= MaxOutboundBoundaryLength &&
        !boundary.AsSpan().ContainsAnyExcept(s_validBoundaryChars);

    internal static string ValidateQuotedParamValue(string value, string paramName)
    {
        if (value.Length == 0 || value.Length > MaxQuotedParamLength)
            throw new ArgumentException("Invalid MIME header value length.", paramName);
        if (value.AsSpan().ContainsAnyExcept(s_validQuotedParamChars))
            throw new ArgumentException("MIME header parameter contains forbidden character.", paramName);
        return value;
    }

    internal static int ValidateAndGetEscapedQuotedParamLength(string value, string paramName)
    {
        if (value.Length == 0 || value.Length > MaxQuotedParamLength)
            throw new ArgumentException("Invalid MIME header value length.", paramName);

        ReadOnlySpan<char> span = value.AsSpan();
        if (span.ContainsAnyExceptInRange('\x20', '\x7E'))
            throw new ArgumentException("MIME header parameter contains forbidden control or non-ASCII character.", paramName);

        int escapedLen = value.Length;
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] is '"' or '\\')
                escapedLen++;
        }

        return escapedLen;
    }

    internal static void CopyEscapedQuotedParamChars(Span<char> dest, ref int pos, ReadOnlySpan<char> src)
    {
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (c is '"' or '\\')
                dest[pos++] = '\\';
            dest[pos++] = c;
        }
    }

    internal static void CopyEscapedQuotedParamAscii(Span<byte> dest, ref int pos, ReadOnlySpan<char> src)
    {
        for (int i = 0; i < src.Length; i++)
        {
            char c = src[i];
            if (c is '"' or '\\')
                dest[pos++] = (byte)'\\';
            dest[pos++] = (byte)c;
        }
    }

    internal static void ParseParameters(
        ReadOnlySpan<char> parameterSpan,
        Action<string, string> onParameter,
        bool rejectDuplicateParameters = true)
    {
        if (parameterSpan.ContainsAnyExceptInRange('\x20', '\x7E'))
            throw new XmlProcessingException("MIME Content-Type header contains forbidden control or non-ASCII characters.");

        var seen = rejectDuplicateParameters ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        if (!TryParseParameters(
            parameterSpan,
            (key, val) =>
            {
                if (seen is not null && !seen.Add(key))
                    return false;
                onParameter(key, val);
                return true;
            },
            out string? error))
        {
            throw new XmlProcessingException(error);
        }
    }

    private static bool TryParseCore(
        string? contentTypeHeader,
        bool requireMultipartRelated,
        bool rejectDuplicateParameters,
        [NotNullWhen(true)] out XmlMultipartContentType? result,
        out string? errorMessage)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(contentTypeHeader))
        {
            errorMessage = "MIME Content-Type header cannot be empty.";
            return false;
        }

        ReadOnlySpan<char> rawSpan = contentTypeHeader.AsSpan();
        if (rawSpan.ContainsAnyExceptInRange('\x20', '\x7E'))
        {
            errorMessage = "MIME Content-Type header contains forbidden control or non-ASCII characters.";
            return false;
        }

        ReadOnlySpan<char> span = rawSpan.Trim();
        int semi = span.IndexOf(';');
        ReadOnlySpan<char> mediaTypeSpan = (semi >= 0 ? span[..semi] : span).Trim();

        if (requireMultipartRelated)
        {
            if (!mediaTypeSpan.Equals(XmlXopConstants.MultipartRelatedMediaType, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Expected 'multipart/related' MIME Content-Type.";
                return false;
            }
        }
        else
        {
            if (!mediaTypeSpan.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) ||
                mediaTypeSpan.Length <= 10 ||
                mediaTypeSpan[10..].ContainsAny(s_invalidTokenChars))
            {
                errorMessage = "Expected 'multipart/*' MIME Content-Type.";
                return false;
            }
        }

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (semi >= 0)
        {
            if (!TryParseParameters(
                span[(semi + 1)..],
                (key, val) =>
                {
                    if (rejectDuplicateParameters)
                        return parameters.TryAdd(key, val);
                    parameters[key] = val;
                    return true;
                },
                out errorMessage))
            {
                return false;
            }
        }

        if (!parameters.TryGetValue("boundary", out string? boundary) || !XmlMultipartReader.IsValidBoundary(boundary))
        {
            errorMessage = "MIME Content-Type header requires a valid 'boundary' parameter.";
            return false;
        }

        parameters.TryGetValue("type", out string? type);
        parameters.TryGetValue("start", out string? start);
        parameters.TryGetValue("start-info", out string? startInfo);

        result = new XmlMultipartContentType(
            mediaTypeSpan.ToString(),
            boundary,
            type,
            start,
            startInfo,
            parameters.AsReadOnly());
        errorMessage = null;
        return true;
    }

    private static bool TryParseParameters(
        ReadOnlySpan<char> span,
        Func<string, string, bool> onParameter,
        out string? errorMessage)
    {
        int pos = 0;
        while (pos < span.Length)
        {
            while (pos < span.Length && (span[pos] == ' ' || span[pos] == ';'))
                pos++;
            if (pos >= span.Length)
                break;

            int nextSemi = span[pos..].IndexOf(';');
            int eq = span[pos..].IndexOf('=');
            if (eq <= 0 || (nextSemi >= 0 && nextSemi < eq))
            {
                errorMessage = "Malformed parameter in MIME Content-Type header.";
                return false;
            }

            ReadOnlySpan<char> keySpan = span.Slice(pos, eq).Trim();
            if (keySpan.IsEmpty || keySpan.ContainsAny(s_invalidTokenChars))
            {
                errorMessage = "Invalid parameter name in MIME Content-Type header.";
                return false;
            }

            string key = keySpan.ToString();
            pos += eq + 1;
            while (pos < span.Length && span[pos] == ' ')
                pos++;

            if (pos >= span.Length || span[pos] == ';')
            {
                errorMessage = "Empty parameter value in MIME Content-Type header.";
                return false;
            }

            string val;
            if (span[pos] == '"')
            {
                pos++;
                var sb = new StringBuilder();
                bool closed = false;
                while (pos < span.Length)
                {
                    char c = span[pos++];
                    if (c == '\\')
                    {
                        if (pos >= span.Length)
                        {
                            errorMessage = "Unterminated escape sequence in quoted MIME Content-Type parameter.";
                            return false;
                        }
                        sb.Append(span[pos++]);
                    }
                    else if (c == '"')
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                if (!closed)
                {
                    errorMessage = "Unterminated quoted parameter in MIME Content-Type header.";
                    return false;
                }

                while (pos < span.Length && span[pos] == ' ')
                    pos++;
                if (pos < span.Length)
                {
                    if (span[pos] != ';')
                    {
                        errorMessage = "Unexpected trailing characters after quoted parameter in MIME Content-Type header.";
                        return false;
                    }
                    pos++;
                }

                val = sb.ToString();
            }
            else
            {
                int valSemi = span[pos..].IndexOf(';');
                ReadOnlySpan<char> rawVal = (valSemi >= 0 ? span.Slice(pos, valSemi) : span[pos..]).Trim();
                if (rawVal.IsEmpty || rawVal.Contains('"'))
                {
                    errorMessage = "Invalid unquoted parameter value in MIME Content-Type header.";
                    return false;
                }

                val = rawVal.ToString();
                pos += valSemi >= 0 ? valSemi + 1 : span.Length - pos;
            }

            if (!onParameter(key, val))
            {
                errorMessage = "Duplicate parameter in MIME Content-Type header.";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }
}
