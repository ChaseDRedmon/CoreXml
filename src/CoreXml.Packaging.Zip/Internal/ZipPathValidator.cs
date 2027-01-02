using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Packaging.Zip;

internal static class ZipPathValidator
{
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string ValidateZipEntryPath(string rawPath, XmlZipPackageLimits limits, bool allowDirectoryTrailingSlash = false)
    {
        if (string.IsNullOrEmpty(rawPath))
            throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot be empty.", rawPath);

        XmlZipPathValidationStatus status = XmlZipPathValidator.ValidateEntryPath(
            rawPath.AsSpan(),
            new XmlZipPathValidationOptions
            {
                MaxPathLength = limits.MaxPathLength,
                AllowDirectoryTrailingSlash = allowDirectoryTrailingSlash,
                AllowNestedArchives = limits.AllowNestedArchives,
            });

        return status switch
        {
            XmlZipPathValidationStatus.Ok => rawPath,
            XmlZipPathValidationStatus.EmptyPath => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot be empty.", rawPath),
            XmlZipPathValidationStatus.PathTooLong => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, string.Create(CultureInfo.InvariantCulture, $"ZIP entry path exceeds MaxPathLength ({limits.MaxPathLength})."), rawPath),
            XmlZipPathValidationStatus.ControlCharacter or XmlZipPathValidationStatus.BackslashProhibited => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path contains forbidden control characters or backslashes.", rawPath),
            XmlZipPathValidationStatus.LeadingSlashProhibited => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot start with '/'.", rawPath),
            XmlZipPathValidationStatus.TrailingSlashProhibited => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot end with '/'.", rawPath),
            XmlZipPathValidationStatus.EmptySegment => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path contains an empty segment ('//').", rawPath),
            XmlZipPathValidationStatus.TraversalSegment => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path contains traversal segment ('.' or '..').", rawPath),
            XmlZipPathValidationStatus.DrivePrefix => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path cannot contain a Windows drive letter.", rawPath),
            XmlZipPathValidationStatus.NestedArchiveExtension => throw new XmlZipPackageException(
                XmlZipPackageFailureKind.NestedArchive,
                $"Nested archive entry '{rawPath}' is disallowed by XmlZipPackageLimits.AllowNestedArchives.",
                rawPath),
            _ => throw new XmlZipPackageException(XmlZipPackageFailureKind.InvalidPath, "ZIP entry path is invalid.", rawPath),
        };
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
                ZeroingArrayPool.Return(rented);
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
