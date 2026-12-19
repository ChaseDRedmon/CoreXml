using System.Globalization;
using System.Text;

namespace System.Text.Xml.Packaging.Asic;

internal static class AsicUriCodec
{
    public static bool IsMetaInfPath(string path) =>
        path.StartsWith(AsicConstants.MetaInfPrefix, StringComparison.OrdinalIgnoreCase)
        || string.Equals(path, "META-INF", StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedSignatureEntryPath(string path, AsicContainerKind kind)
    {
        if (kind == AsicContainerKind.AsicS)
            return string.Equals(path, AsicConstants.DefaultSignaturesEntryPath, StringComparison.Ordinal);

        // ASiC-E: META-INF/signatures*.xml directly under META-INF/ (no subdirectories, strict ASCII filename).
        if (!path.StartsWith("META-INF/signatures", StringComparison.Ordinal) ||
            !path.EndsWith(".xml", StringComparison.Ordinal))
        {
            return false;
        }

        string fileName = path["META-INF/".Length..];
        if (fileName.Contains('/', StringComparison.Ordinal))
            return false;

        for (int i = 0; i < fileName.Length; i++)
        {
            char c = fileName[i];
            if (!IsSafeFileNameChar(c))
                return false;
        }

        return true;
    }

    public static string ValidateEntryPath(string path, int maxPathLength, bool allowSubdirectories)
    {
        if (string.IsNullOrEmpty(path))
            throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_EMPTY_PATH", "Archive entry path cannot be empty.", path);
        if (path.Length > maxPathLength)
            throw new AsicException(AsicFailureKind.LimitExceeded, "STX_ASIC_PATH_TOO_LONG", string.Create(CultureInfo.InvariantCulture, $"Archive entry path exceeds MaxPathLength ({maxPathLength})."), path);
        if (path[0] == '/' || path[^1] == '/')
            throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_INVALID_PATH", "Archive entry path cannot begin or end with '/'.", path);
        if (path.Contains('\\', StringComparison.Ordinal) || path.Contains('\0', StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_INVALID_PATH", "Archive entry path contains disallowed separator or NUL character.", path);
        if (path.Contains("//", StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_INVALID_PATH", "Archive entry path contains empty segment.", path);

        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (char.IsControl(c))
                throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_INVALID_PATH", "Archive entry path contains control characters.", path);
        }

        if (!allowSubdirectories && path.Contains('/', StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_ASICS_SUBDIR_FORBIDDEN", "ASiC-S allows only a single root-level data object (no subdirectories).", path);

        ReadOnlySpan<char> remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            int slash = remaining.IndexOf('/');
            ReadOnlySpan<char> segment = slash >= 0 ? remaining[..slash] : remaining;
            if (segment.IsEmpty || segment is "." or "..")
                throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_INVALID_PATH", "Archive entry path contains traversal segment.", path);

            // Also reject drive-prefix-like colon in first segment (e.g., C:foo)
            if (segment.Length >= 2 && char.IsAsciiLetter(segment[0]) && segment[1] == ':')
                throw new AsicException(AsicFailureKind.InvalidPath, "STX_ASIC_INVALID_PATH", "Archive entry path contains drive prefix.", path);

            remaining = slash >= 0 ? remaining[(slash + 1)..] : [];
        }

        return path;
    }

    public static string EncodeEntryPathToReferenceUri(string normalizedEntryPath, int maxPathLength = 2048)
    {
        _ = ValidateEntryPath(normalizedEntryPath, maxPathLength, allowSubdirectories: true);

        byte[] utf8 = Encoding.UTF8.GetBytes(normalizedEntryPath);
        var sb = new StringBuilder(utf8.Length + 16);
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (b == (byte)'/' || IsRfc3986Unreserved(b) || IsSafeSubDelim(b))
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%');
                sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        string uri = sb.ToString();
        if (uri.Length > 2048)
            throw new AsicException(AsicFailureKind.LimitExceeded, "STX_ASIC_URI_TOO_LONG", "Encoded ASiC reference URI exceeds maximum length (2048).", normalizedEntryPath);

        return uri;
    }

    public static string DecodeAndValidateReferenceUri(string uri)
    {
        if (string.IsNullOrEmpty(uri))
            throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "Reference URI cannot be empty.");
        if (uri.Length > 2048)
            throw new AsicException(AsicFailureKind.LimitExceeded, "STX_ASIC_URI_TOO_LONG", "Reference URI exceeds maximum length (2048).");
        if (uri[0] == '/' || uri[^1] == '/')
            throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "ASiC reference URI must be a relative path without leading or trailing '/'.");
        if (uri.Contains('#', StringComparison.Ordinal) || uri.Contains('?', StringComparison.Ordinal) || uri.Contains('\\', StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "ASiC reference URI cannot contain fragments, queries, or backslashes.");

        // Reject URI schemes (e.g., http:, file:, jar:, cid:)
        int colon = uri.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            int firstSlash = uri.IndexOf('/', StringComparison.Ordinal);
            if (firstSlash < 0 || colon < firstSlash)
                throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_ABSOLUTE_URI_FORBIDDEN", "ASiC reference URI cannot specify a URI scheme.");
        }

        byte[] decodedBytes = new byte[uri.Length];
        int written = 0;
        for (int i = 0; i < uri.Length; i++)
        {
            char c = uri[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c))
                throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "ASiC reference URI contains whitespace or control characters.");

            if (c == '%')
            {
                if (i + 2 >= uri.Length)
                    throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "Truncated percent-encoding in ASiC reference URI.");
                int hi = FromHex(uri[i + 1]);
                int lo = FromHex(uri[i + 2]);
                if (hi < 0 || lo < 0)
                    throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "Invalid percent-encoding in ASiC reference URI.");
                byte b = (byte)((hi << 4) | lo);
                if (b is (byte)'/' or (byte)'\\' or 0)
                    throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_ENCODED_SEPARATOR_FORBIDDEN", "Encoded path separator or NUL byte is forbidden in ASiC reference URI.");
                if (b < 0x20 || b == 0x7F)
                    throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "Encoded control character is forbidden in ASiC reference URI.");
                decodedBytes[written++] = b;
                i += 2;
            }
            else if (c > 0x7F)
            {
                throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "Unencoded non-ASCII character in ASiC reference URI.");
            }
            else
            {
                decodedBytes[written++] = (byte)c;
            }
        }

        string decoded;
        try
        {
            decoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(decodedBytes.AsSpan(0, written));
        }
        catch (DecoderFallbackException ex)
        {
            throw new AsicException(AsicFailureKind.InvalidUri, "STX_ASIC_INVALID_URI", "ASiC reference URI does not decode to valid UTF-8.", innerException: ex);
        }

        _ = ValidateEntryPath(decoded, 2048, allowSubdirectories: true);
        return decoded;
    }

    public static void ValidateMediaType(string mediaType, string entryPath)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
            throw new AsicException(AsicFailureKind.InvalidManifest, "STX_ASIC_INVALID_MEDIA_TYPE", "Manifest media-type cannot be empty.", entryPath);
        if (mediaType.Length > 255)
            throw new AsicException(AsicFailureKind.LimitExceeded, "STX_ASIC_MEDIA_TYPE_TOO_LONG", "Manifest media-type exceeds 255 characters.", entryPath);
        for (int i = 0; i < mediaType.Length; i++)
        {
            char c = mediaType[i];
            if (c <= 0x20 || c >= 0x7F)
                throw new AsicException(AsicFailureKind.InvalidManifest, "STX_ASIC_INVALID_MEDIA_TYPE", "Manifest media-type contains invalid characters.", entryPath);
        }
    }

    private static bool IsSafeFileNameChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-';

    private static bool IsRfc3986Unreserved(byte b) =>
        (b >= 'A' && b <= 'Z') ||
        (b >= 'a' && b <= 'z') ||
        (b >= '0' && b <= '9') ||
        b is (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~';

    private static bool IsSafeSubDelim(byte b) =>
        b is (byte)'!' or (byte)'$' or (byte)'&' or (byte)'\'' or (byte)'(' or (byte)')'
            or (byte)'*' or (byte)'+' or (byte)',' or (byte)';' or (byte)'=';

    private static int FromHex(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1,
    };
}
