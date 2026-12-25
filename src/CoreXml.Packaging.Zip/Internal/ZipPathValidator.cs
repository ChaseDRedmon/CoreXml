using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Packaging.Zip;

internal static class ZipPathValidator
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly SearchValues<char> s_controlOrBackslash =
        SearchValues.Create("\0\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\x7F\\");

    private static readonly string[] s_nestedArchiveExtensions =
    [
        ".zip", ".zipx", ".docx", ".docm", ".dotx", ".dotm",
        ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb",
        ".pptx", ".pptm", ".potx", ".potm", ".ppsx",
        ".odt", ".ods", ".odp", ".odg", ".epub", ".jar", ".war", ".ear",
        ".nupkg", ".snupkg", ".amlx", ".asice", ".asics", ".sce", ".scs",
        ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".rar",
    ];

    public static bool IsDirectoryEntry(string rawPath) =>
        rawPath.Length > 0 && rawPath[^1] == '/';

    public static string ValidateZipEntryPath(string rawPath, XmlZipPackageLimits limits, bool allowDirectoryTrailingSlash = false)
    {
        if (string.IsNullOrEmpty(rawPath))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot be empty.", rawPath);

        if (rawPath.Length > limits.MaxPathLength)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, string.Create(CultureInfo.InvariantCulture, $"ZIP entry path exceeds MaxPathLength ({limits.MaxPathLength})."), rawPath);

        if (rawPath.AsSpan().ContainsAny(s_controlOrBackslash))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path contains forbidden control characters or backslashes.", rawPath);

        if (rawPath[0] == '/')
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot start with '/'.", rawPath);

        if (rawPath.Length >= 2 && char.IsAsciiLetter(rawPath[0]) && rawPath[1] == ':')
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot contain a Windows drive letter.", rawPath);

        bool isDir = rawPath[^1] == '/';
        if (isDir && !allowDirectoryTrailingSlash)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot end with '/'.", rawPath);

        ReadOnlySpan<char> span = isDir ? rawPath.AsSpan(0, rawPath.Length - 1) : rawPath.AsSpan();
        if (span.IsEmpty)
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot be empty.", rawPath);

        int segStart = 0;
        while (segStart <= span.Length)
        {
            int slash = span[segStart..].IndexOf('/');
            ReadOnlySpan<char> segment = slash < 0 ? span[segStart..] : span.Slice(segStart, slash);

            if (segment.IsEmpty)
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path contains an empty segment ('//').", rawPath);

            if (segment is "." or "..")
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path contains traversal segment ('.' or '..').", rawPath);

            if (slash < 0)
                break;

            segStart += slash + 1;
        }

        if (!isDir && !limits.AllowNestedArchives && HasNestedArchiveExtension(span))
        {
            throw new XmlZipPackageException(
                XmlZipPackageFailureKind.NestedArchive,
                $"Nested archive entry '{rawPath}' is disallowed by XmlZipPackageLimits.AllowNestedArchives.",
                rawPath);
        }

        return rawPath;
    }

    public static string NormalizeOpcPartPath(string rawPath, XmlZipPackageLimits limits, bool stripLeadingSlash)
    {
        if (string.IsNullOrEmpty(rawPath))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "OPC part path cannot be empty.", rawPath);

        string candidate = stripLeadingSlash && rawPath[0] == '/' ? rawPath[1..] : rawPath;
        if (candidate.Contains('%', StringComparison.Ordinal))
        {
            candidate = NormalizePercentEncodedUtf8(candidate, rawPath);
        }

        ValidateZipEntryPath(candidate, limits, allowDirectoryTrailingSlash: false);
        return candidate;
    }

    public static string ToAsciiLowerKey(string path)
    {
        bool needsLower = false;
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c is >= 'A' and <= 'Z')
            {
                needsLower = true;
                break;
            }
        }

        if (!needsLower)
            return path;

        return string.Create(path.Length, path, static (dst, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                dst[i] = c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;
            }
        });
    }

    public static bool IsInterleavedPiecePart(string normalizedPath)
    {
        int slash = normalizedPath.AsSpan().LastIndexOf('/');
        ReadOnlySpan<char> fileName = slash >= 0 ? normalizedPath.AsSpan(slash + 1) : normalizedPath.AsSpan();
        if (fileName.EndsWith(".piece", StringComparison.OrdinalIgnoreCase))
            return true;
        if (fileName.EndsWith(".last.piece", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static bool HasNestedArchiveExtension(ReadOnlySpan<char> path)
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

    private static string NormalizePercentEncodedUtf8(string value, string originalPath)
    {
        int maxBytes = checked(value.Length * 3);
        byte[]? rented = maxBytes > 512 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        StackBuffer512<byte> stackBufStorage = default;
        Span<byte> stackBuf = stackBufStorage.AsSpan();
        Span<byte> buffer = rented is not null ? rented.AsSpan(0, maxBytes) : stackBuf[..maxBytes];
        try
        {
            int written = 0;
            int i = 0;
            while (i < value.Length)
            {
                char c = value[i];
                if (c == '%')
                {
                    if (i + 2 >= value.Length || !TryHex(value[i + 1], out int hi) || !TryHex(value[i + 2], out int lo))
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "OPC part path contains malformed percent-encoding.", originalPath);

                    byte decoded = (byte)((hi << 4) | lo);
                    if (decoded < 0x20 || decoded == 0x7F || decoded == (byte)'\\' || decoded == (byte)'/')
                        throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "OPC part path contains forbidden percent-encoded character.", originalPath);

                    buffer[written++] = decoded;
                    i += 3;
                }
                else if (c < 0x80)
                {
                    buffer[written++] = (byte)c;
                    i++;
                }
                else
                {
                    int charLen = char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]) ? 2 : 1;
                    written += Encoding.UTF8.GetBytes(value.AsSpan(i, charLen), buffer[written..]);
                    i += charLen;
                }
            }

            try
            {
                return s_strictUtf8.GetString(buffer[..written]);
            }
            catch (DecoderFallbackException ex)
            {
                throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "OPC part path contains invalid UTF-8 percent-encoding.", originalPath, ex);
            }
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    private static bool TryHex(char c, out int value)
    {
        if (c is >= '0' and <= '9') { value = c - '0'; return true; }
        if (c is >= 'a' and <= 'f') { value = c - 'a' + 10; return true; }
        if (c is >= 'A' and <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }
}
