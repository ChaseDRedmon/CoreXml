using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Mtom;

/// <summary>Strict RFC 2392 <c>cid:</c> URI and MIME <c>Content-ID</c> parsing, normalization, and formatting helpers.</summary>
public static class XmlXopCid
{
    private const int MaxContentIdLength = 1024;
    private static readonly SearchValues<char> s_validHrefChars = SearchValues.Create(
        "!\"#$%&'()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");
    private static readonly SearchValues<char> s_validNormalizedCidChars = SearchValues.Create(
        "!#$%&()*+,-./0123456789:;=?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_`abcdefghijklmnopqrstuvwxyz{|}~");
    private static readonly SearchValues<char> s_unreservedCidHrefChars = SearchValues.Create(
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~@+=");

    /// <summary>
    /// Validates and decodes an <c>&lt;xop:Include href="cid:..."/&gt;</c> URI into its normalized Content-ID
    /// (without angle brackets). Rejects non-<c>cid:</c> schemes, NUL bytes, control characters, whitespace,
    /// angle brackets, path-traversal segments, and malformed percent-encoding.
    /// </summary>
    public static string ParseCidHref(string? href)
    {
        if (string.IsNullOrEmpty(href))
            throw new XmlProcessingException("XOP Include element requires a non-empty 'href' attribute.");

        ReadOnlySpan<char> span = href.AsSpan();
        if (span.Length <= 4 || !span[..4].Equals("cid:", StringComparison.OrdinalIgnoreCase))
            throw new XmlProcessingException("XOP Include 'href' must use the 'cid:' URI scheme.");

        ReadOnlySpan<char> encoded = span[4..];
        if (encoded.Length > MaxContentIdLength * 3)
            throw new XmlProcessingException("XOP Include 'href' exceeds maximum permitted length.");

        // Reject raw control chars, whitespace, angle brackets, or backslashes before decoding.
        int badIdx = encoded.IndexOfAnyExcept(s_validHrefChars);
        if (badIdx >= 0)
            throw new XmlProcessingException("XOP Include 'href' contains a forbidden character.");

        string decoded = PercentDecodeCid(encoded);
        ValidateNormalizedContentId(decoded);
        return decoded;
    }

    /// <summary>
    /// Attempts to validate and decode an RFC 2392 <c>cid:</c> URI into its normalized Content-ID without throwing.
    /// </summary>
    public static bool TryParseCidHref(string? href, [NotNullWhen(true)] out string? contentId)
    {
        if (string.IsNullOrEmpty(href))
        {
            contentId = null;
            return false;
        }

        ReadOnlySpan<char> span = href.AsSpan();
        if (span.Length <= 4 || !span[..4].Equals("cid:", StringComparison.OrdinalIgnoreCase))
        {
            contentId = null;
            return false;
        }

        ReadOnlySpan<char> encoded = span[4..];
        if (encoded.Length > MaxContentIdLength * 3)
        {
            contentId = null;
            return false;
        }

        if (encoded.ContainsAnyExcept(s_validHrefChars))
        {
            contentId = null;
            return false;
        }

        if (!TryPercentDecodeCid(encoded, out string? decoded) || !IsValidNormalizedContentId(decoded.AsSpan()))
        {
            contentId = null;
            return false;
        }

        contentId = decoded;
        return true;
    }

    /// <summary>Formats a normalized Content-ID as an RFC 2392 <c>cid:</c> URI for <c>xop:Include/@href</c>.</summary>
    public static string FormatCidHref(string normalizedContentId)
    {
        ValidateNormalizedContentId(normalizedContentId);
        ReadOnlySpan<char> remaining = normalizedContentId.AsSpan();
        int firstEsc = remaining.IndexOfAnyExcept(s_unreservedCidHrefChars);
        if (firstEsc < 0)
            return "cid:" + normalizedContentId;

        var sb = new StringBuilder(normalizedContentId.Length + 8);
        sb.Append("cid:");
        sb.Append(remaining[..firstEsc]);
        remaining = remaining[firstEsc..];
        while (!remaining.IsEmpty)
        {
            sb.Append(CultureInfo.InvariantCulture, $"%{(byte)remaining[0]:X2}");
            remaining = remaining[1..];
            int nextEsc = remaining.IndexOfAnyExcept(s_unreservedCidHrefChars);
            if (nextEsc < 0)
            {
                sb.Append(remaining);
                break;
            }
            if (nextEsc > 0)
            {
                sb.Append(remaining[..nextEsc]);
                remaining = remaining[nextEsc..];
            }
        }
        return sb.ToString();
    }

    /// <summary>Normalizes a MIME <c>Content-ID</c> header value by stripping optional surrounding <c>&lt;...&gt;</c>.</summary>
    public static string NormalizeHeaderContentId(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
            throw new XmlProcessingException("MIME part Content-ID header cannot be empty.");
        if (headerValue.AsSpan().ContainsAny('\r', '\n', '\0'))
            throw new XmlProcessingException("MIME part Content-ID header contains forbidden CR, LF, or NUL character.");

        ReadOnlySpan<char> trimmed = headerValue.AsSpan().Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>')
            trimmed = trimmed[1..^1];

        string normalized = trimmed.ToString();
        ValidateNormalizedContentId(normalized);
        return normalized;
    }

    /// <summary>
    /// Attempts to normalize a MIME <c>Content-ID</c> header value (stripping optional surrounding <c>&lt;...&gt;</c>)
    /// without throwing.
    /// </summary>
    public static bool TryNormalizeHeaderContentId(string? headerValue, [NotNullWhen(true)] out string? contentId)
    {
        if (string.IsNullOrWhiteSpace(headerValue) || headerValue.AsSpan().ContainsAny('\r', '\n', '\0'))
        {
            contentId = null;
            return false;
        }

        ReadOnlySpan<char> trimmed = headerValue.AsSpan().Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>')
            trimmed = trimmed[1..^1];

        if (!IsValidNormalizedContentId(trimmed))
        {
            contentId = null;
            return false;
        }

        contentId = trimmed.ToString();
        return true;
    }

    /// <summary>Determines whether <paramref name="contentId"/> is a valid normalized Content-ID token.</summary>
    public static bool IsValidNormalizedContentId(ReadOnlySpan<char> contentId)
    {
        if (contentId.IsEmpty || contentId.Length > MaxContentIdLength || contentId.ContainsAnyExcept(s_validNormalizedCidChars))
            return false;

        return !contentId.Contains("..", StringComparison.Ordinal);
    }

    internal static void ValidateNormalizedContentId(string contentId)
    {
        if (string.IsNullOrEmpty(contentId) || contentId.Length > MaxContentIdLength)
            throw new XmlProcessingException("Invalid XOP Content-ID length.");

        int badIdx = contentId.AsSpan().IndexOfAnyExcept(s_validNormalizedCidChars);
        if (badIdx >= 0)
            throw new XmlProcessingException($"Invalid character in XOP Content-ID at index {badIdx.ToString(CultureInfo.InvariantCulture)}.");

        if (contentId.Contains("..", StringComparison.Ordinal))
            throw new XmlProcessingException("XOP Content-ID cannot contain path traversal segments ('..').");
    }

    internal static string GenerateContentId(int sequenceNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"stx-{Guid.NewGuid():N}-{sequenceNumber}@corexml");

    private static string PercentDecodeCid(ReadOnlySpan<char> encoded)
    {
        if (!TryPercentDecodeCid(encoded, out string? decoded, out bool malformedHex))
        {
            throw new XmlProcessingException(malformedHex
                ? "Malformed percent-encoding in XOP Include 'href'."
                : "Percent-decoded XOP Content-ID contains forbidden control, whitespace, or non-ASCII byte.");
        }
        return decoded;
    }

    private static bool TryPercentDecodeCid(ReadOnlySpan<char> encoded, [NotNullWhen(true)] out string? decoded) =>
        TryPercentDecodeCid(encoded, out decoded, out _);

    private static bool TryPercentDecodeCid(ReadOnlySpan<char> encoded, [NotNullWhen(true)] out string? decoded, out bool malformedHex)
    {
        malformedHex = false;
        if (!encoded.Contains('%'))
        {
            decoded = encoded.ToString();
            return true;
        }

        byte[]? rented = encoded.Length > 256 ? ArrayPool<byte>.Shared.Rent(encoded.Length) : null;
        StackBuffer256<byte> bytesStorage = default;
        Span<byte> bytes = rented is not null ? rented.AsSpan(0, encoded.Length) : bytesStorage.AsSpan(encoded.Length);
        try
        {
            int byteLen = 0;
            for (int i = 0; i < encoded.Length; i++)
            {
                char ch = encoded[i];
                if (ch == '%')
                {
                    byte decodedByte = 0;
                    if (i + 2 >= encoded.Length ||
                        Convert.FromHexString(encoded.Slice(i + 1, 2), new Span<byte>(ref decodedByte), out _, out int written) != OperationStatus.Done ||
                        written != 1)
                    {
                        malformedHex = true;
                        decoded = null;
                        return false;
                    }
                    if (decodedByte <= 0x20 || decodedByte >= 0x7F)
                    {
                        decoded = null;
                        return false;
                    }
                    bytes[byteLen++] = decodedByte;
                    i += 2;
                }
                else
                {
                    bytes[byteLen++] = (byte)ch;
                }
            }

            decoded = Encoding.ASCII.GetString(bytes[..byteLen]);
            return true;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }
}
