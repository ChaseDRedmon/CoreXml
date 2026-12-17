using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace System.Text.Xml.Mtom;

/// <summary>Strict RFC 2392 <c>cid:</c> URI and MIME <c>Content-ID</c> parsing, normalization, and formatting helpers.</summary>
public static class XmlXopCid
{
    private const int MaxContentIdLength = 1024;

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
            throw new XmlProcessingException($"XOP Include 'href' must use the 'cid:' URI scheme; rejected '{href}'.");

        ReadOnlySpan<char> encoded = span[4..];
        if (encoded.Length > MaxContentIdLength * 3)
            throw new XmlProcessingException("XOP Include 'href' exceeds maximum permitted length.");

        // Reject raw control chars, whitespace, angle brackets, or backslashes before decoding.
        for (int i = 0; i < encoded.Length; i++)
        {
            char ch = encoded[i];
            if (ch <= 0x20 || ch >= 0x7F || ch is '<' or '>' or '\\')
                throw new XmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XOP Include 'href' contains forbidden character U+{(int)ch:X4}."));
        }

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

        for (int i = 0; i < encoded.Length; i++)
        {
            char ch = encoded[i];
            if (ch <= 0x20 || ch >= 0x7F || ch is '<' or '>' or '\\')
            {
                contentId = null;
                return false;
            }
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
        var sb = new StringBuilder(normalizedContentId.Length + 8);
        sb.Append("cid:");
        for (int i = 0; i < normalizedContentId.Length; i++)
        {
            char ch = normalizedContentId[i];
            if (IsUnreservedCidHrefChar(ch))
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('%');
                sb.Append(((byte)ch).ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    /// <summary>Normalizes a MIME <c>Content-ID</c> header value by stripping optional surrounding <c>&lt;...&gt;</c>.</summary>
    public static string NormalizeHeaderContentId(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
            throw new XmlProcessingException("MIME part Content-ID header cannot be empty.");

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
        if (string.IsNullOrWhiteSpace(headerValue))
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
        if (contentId.IsEmpty || contentId.Length > MaxContentIdLength)
            return false;

        for (int i = 0; i < contentId.Length; i++)
        {
            char ch = contentId[i];
            if (ch <= 0x20 || ch >= 0x7F || ch is '<' or '>' or '\\' or '"' or '\'')
                return false;
        }

        return !contentId.Contains("..", StringComparison.Ordinal);
    }

    internal static void ValidateNormalizedContentId(string contentId)
    {
        if (string.IsNullOrEmpty(contentId) || contentId.Length > MaxContentIdLength)
            throw new XmlProcessingException("Invalid XOP Content-ID length.");

        for (int i = 0; i < contentId.Length; i++)
        {
            char ch = contentId[i];
            if (ch <= 0x20 || ch >= 0x7F || ch is '<' or '>' or '\\' or '"' or '\'')
                throw new XmlProcessingException($"Invalid character in XOP Content-ID at index {i.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (contentId.Contains("..", StringComparison.Ordinal))
            throw new XmlProcessingException("XOP Content-ID cannot contain path traversal segments ('..').");
    }

    internal static string GenerateContentId(int sequenceNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"stx-{Guid.NewGuid():N}-{sequenceNumber}@system.text.xml");

    private static string PercentDecodeCid(ReadOnlySpan<char> encoded)
    {
        if (!encoded.Contains('%'))
            return encoded.ToString();

        var bytes = new byte[encoded.Length];
        int byteLen = 0;
        for (int i = 0; i < encoded.Length; i++)
        {
            char ch = encoded[i];
            if (ch == '%')
            {
                if (i + 2 >= encoded.Length ||
                    !TryHexValue(encoded[i + 1], out int hi) ||
                    !TryHexValue(encoded[i + 2], out int lo))
                {
                    throw new XmlProcessingException("Malformed percent-encoding in XOP Include 'href'.");
                }
                byte decodedByte = (byte)((hi << 4) | lo);
                if (decodedByte <= 0x20 || decodedByte >= 0x7F)
                    throw new XmlProcessingException("Percent-decoded XOP Content-ID contains forbidden control, whitespace, or non-ASCII byte.");
                bytes[byteLen++] = decodedByte;
                i += 2;
            }
            else
            {
                bytes[byteLen++] = (byte)ch;
            }
        }
        return Encoding.ASCII.GetString(bytes, 0, byteLen);
    }

    private static bool TryPercentDecodeCid(ReadOnlySpan<char> encoded, [NotNullWhen(true)] out string? decoded)
    {
        if (!encoded.Contains('%'))
        {
            decoded = encoded.ToString();
            return true;
        }

        byte[] bytes = new byte[encoded.Length];
        int byteLen = 0;
        for (int i = 0; i < encoded.Length; i++)
        {
            char ch = encoded[i];
            if (ch == '%')
            {
                if (i + 2 >= encoded.Length ||
                    !TryHexValue(encoded[i + 1], out int hi) ||
                    !TryHexValue(encoded[i + 2], out int lo))
                {
                    decoded = null;
                    return false;
                }
                byte decodedByte = (byte)((hi << 4) | lo);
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

        decoded = Encoding.ASCII.GetString(bytes, 0, byteLen);
        return true;
    }

    private static bool TryHexValue(char c, out int value)
    {
        if (c is >= '0' and <= '9') { value = c - '0'; return true; }
        if (c is >= 'a' and <= 'f') { value = c - 'a' + 10; return true; }
        if (c is >= 'A' and <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }

    private static bool IsUnreservedCidHrefChar(char ch) =>
        (ch is >= 'A' and <= 'Z') ||
        (ch is >= 'a' and <= 'z') ||
        (ch is >= '0' and <= '9') ||
        ch is '-' or '.' or '_' or '~' or '@' or '+' or '=';
}
