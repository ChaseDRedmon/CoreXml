using System.Globalization;
using System.Text;

namespace CoreXml.Packaging.Asic;

internal static class AsicUriCodec
{
    private static readonly string[] s_nestedArchiveExtensions =
    [
        ".zip", ".zipx", ".docx", ".docm", ".dotx", ".dotm",
        ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb",
        ".pptx", ".pptm", ".potx", ".potm", ".ppsx",
        ".odt", ".ods", ".odp", ".odg", ".epub", ".jar", ".war", ".ear",
        ".nupkg", ".snupkg", ".amlx", ".asice", ".asics", ".sce", ".scs",
        ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".rar",
    ];

    internal static bool HasNestedArchiveExtension(ReadOnlySpan<char> path)
    {
        int lastSlash = path.LastIndexOf('/');
        ReadOnlySpan<char> name = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        int lastDot = name.LastIndexOf('.');
        if (lastDot < 0)
            return false;

        ReadOnlySpan<char> ext = name[lastDot..];
        foreach (string blocked in s_nestedArchiveExtensions)
        {
            if (ext.Equals(blocked.AsSpan(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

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
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_EMPTY_PATH", "Archive entry path cannot be empty.", path);
        if (path.Length > maxPathLength)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_PATH_TOO_LONG", string.Create(CultureInfo.InvariantCulture, $"Archive entry path exceeds MaxPathLength ({maxPathLength})."), path);
        if (path[0] == '/' || path[^1] == '/')
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_PATH", "Archive entry path cannot begin or end with '/'.", path);
        if (path.Contains('\\', StringComparison.Ordinal) || path.Contains('\0', StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_PATH", "Archive entry path contains disallowed separator or NUL character.", path);
        if (path.Contains("//", StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_PATH", "Archive entry path contains empty segment.", path);

        if (!path.IsNormalized(NormalizationForm.FormC))
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_NON_NFC_PATH", "Archive entry path must be Unicode NFC normalized.", path);

        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (char.IsControl(c))
                throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_PATH", "Archive entry path contains control characters.", path);
        }

        if (!allowSubdirectories && path.Contains('/', StringComparison.Ordinal))
            throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_ASICS_SUBDIR_FORBIDDEN", "ASiC-S allows only a single root-level data object (no subdirectories).", path);

        ReadOnlySpan<char> remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            int slash = remaining.IndexOf('/');
            ReadOnlySpan<char> segment = slash >= 0 ? remaining[..slash] : remaining;
            if (segment.IsEmpty || segment is "." or "..")
                throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_PATH", "Archive entry path contains traversal segment.", path);

            // Also reject drive-prefix-like colon in first segment (e.g., C:foo)
            if (segment.Length >= 2 && char.IsAsciiLetter(segment[0]) && segment[1] == ':')
                throw new AsicException(AsicFailureKind.InvalidPath, "CXML_ASIC_INVALID_PATH", "Archive entry path contains drive prefix.", path);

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
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_URI_TOO_LONG", "Encoded ASiC reference URI exceeds maximum length (2048).", normalizedEntryPath);

        return uri;
    }

    public static void ValidateMediaType(string mediaType, string entryPath)
    {
        if (string.IsNullOrWhiteSpace(mediaType))
            throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_INVALID_MEDIA_TYPE", "Manifest media-type cannot be empty.", entryPath);
        if (mediaType.Length > 255)
            throw new AsicException(AsicFailureKind.LimitExceeded, "CXML_ASIC_MEDIA_TYPE_TOO_LONG", "Manifest media-type exceeds 255 characters.", entryPath);

        int slash = mediaType.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == mediaType.Length - 1 || mediaType.AsSpan(slash + 1).Contains('/'))
            throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_INVALID_MEDIA_TYPE", "Manifest media-type must be in 'type/subtype' format.", entryPath);

        for (int i = 0; i < mediaType.Length; i++)
        {
            if (i == slash)
                continue;
            if (!IsMediaTypeTokenChar(mediaType[i]))
                throw new AsicException(AsicFailureKind.InvalidManifest, "CXML_ASIC_INVALID_MEDIA_TYPE", "Manifest media-type contains invalid characters.", entryPath);
        }
    }

    private static bool IsMediaTypeTokenChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '!' or '#' or '$' or '&' or '-' or '^' or '_' or '.' or '+';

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
}
