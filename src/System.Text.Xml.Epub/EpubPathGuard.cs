using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace System.Text.Xml.Epub;

internal static class EpubConstants
{
    public const string MediaType = "application/epub+zip";
    public const string PackageMediaType = "application/oebps-package+xml";
    public const string MimetypePath = "mimetype";
    public const string ContainerPath = "META-INF/container.xml";
    public const string EncryptionPath = "META-INF/encryption.xml";
    public const string SignaturesPath = "META-INF/signatures.xml";

    public const string ContainerNamespace = "urn:oasis:names:tc:opendocument:xmlns:container";
    public const string OpfNamespace = "http://www.idpf.org/2007/opf";
    public const string DcNamespace = "http://purl.org/dc/elements/1.1/";
    public const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
    public const string EpubOpsNamespace = "http://www.idpf.org/2007/ops";
    public const string SmilNamespace = "http://www.w3.org/ns/SMIL";
    public const string SvgNamespace = "http://www.w3.org/2000/svg";
    public const string MathMlNamespace = "http://www.w3.org/1998/Math/MathML";
    public const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    public const string XLinkNamespace = "http://www.w3.org/1999/xlink";
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    public const string XmlEncNamespace = "http://www.w3.org/2001/04/xmlenc#";
    public const string XmlEnc11Namespace = "http://www.w3.org/2009/xmlenc11#";
}

internal static class EpubPathGuard
{
    public static bool IsForbiddenEncryptionTarget(string normalizedPath) =>
        string.Equals(normalizedPath, EpubConstants.MimetypePath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedPath, EpubConstants.ContainerPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedPath, EpubConstants.EncryptionPath, StringComparison.OrdinalIgnoreCase);

    public static bool TryNormalizeContainerPath(string? rawPath, int maxPathLength, [NotNullWhen(true)] out string? normalizedPath, out string? errorReason)
    {
        return TryResolveRelativePath(baseDirectory: string.Empty, rawPath, maxPathLength, out normalizedPath, out _, out errorReason, allowFragment: false);
    }

    public static bool TryResolveRelativePath(
        string baseDirectory,
        string? rawReference,
        int maxPathLength,
        [NotNullWhen(true)] out string? normalizedPath,
        out string? fragment,
        out string? errorReason,
        bool allowFragment = true)
    {
        normalizedPath = null;
        fragment = null;
        errorReason = null;

        if (string.IsNullOrEmpty(rawReference))
        {
            errorReason = "Path reference is empty.";
            return false;
        }

        if (rawReference.Length > maxPathLength)
        {
            errorReason = string.Create(CultureInfo.InvariantCulture, $"Path reference exceeds MaxPathLength ({maxPathLength}).");
            return false;
        }

        if (HasControlOrBackslash(rawReference))
        {
            errorReason = "Path contains control characters or backslashes.";
            return false;
        }

        string pathPart = rawReference;
        int hashIndex = rawReference.IndexOf('#', StringComparison.Ordinal);
        if (hashIndex >= 0)
        {
            if (!allowFragment)
            {
                errorReason = "Fragment identifiers are not permitted in this path reference.";
                return false;
            }

            fragment = rawReference[(hashIndex + 1)..];
            pathPart = rawReference[..hashIndex];
        }

        if (pathPart.Contains('?', StringComparison.Ordinal))
        {
            errorReason = "Query strings are not permitted in container-internal paths.";
            return false;
        }

        if (pathPart.Length == 0)
        {
            errorReason = "Path reference has no container path component.";
            return false;
        }

        if (pathPart[0] == '/' || HasWindowsDrivePrefix(pathPart) || LooksLikeSchemeUri(pathPart))
        {
            errorReason = "Absolute paths, drive prefixes, and URI schemes are not permitted in container paths.";
            return false;
        }

        // Check raw lexical segments first before decoding percent-escapes to catch encoded traversal/separators.
        if (!TryDecodeAndValidate(pathPart, out string decoded))
        {
            errorReason = "Path contains invalid or prohibited percent-encoded sequences.";
            return false;
        }

        if (HasControlOrBackslash(decoded) || (decoded.Length > 0 && decoded[0] == '/') || HasWindowsDrivePrefix(decoded) || LooksLikeSchemeUri(decoded))
        {
            errorReason = "Decoded path contains prohibited characters, separators, or URI scheme.";
            return false;
        }

        var segments = new List<string>(8);
        if (!string.IsNullOrEmpty(baseDirectory))
        {
            string[] baseParts = baseDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < baseParts.Length; i++)
                segments.Add(baseParts[i]);
        }

        string[] parts = decoded.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            string seg = parts[i];
            if (seg.Length == 0)
            {
                errorReason = "Path contains empty segment.";
                return false;
            }

            if (string.Equals(seg, ".", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                if (segments.Count == 0)
                {
                    errorReason = "Path traversal escapes package root.";
                    return false;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(seg);
        }

        if (segments.Count == 0)
        {
            errorReason = "Resolved path is empty.";
            return false;
        }

        string result = string.Join('/', segments);
        if (result.Length > maxPathLength)
        {
            errorReason = string.Create(CultureInfo.InvariantCulture, $"Resolved path exceeds MaxPathLength ({maxPathLength}).");
            return false;
        }

        normalizedPath = result;
        return true;
    }

    public static string GetDirectory(string normalizedPath)
    {
        int slash = normalizedPath.AsSpan().LastIndexOf('/');
        return slash <= 0 ? string.Empty : normalizedPath[..slash];
    }

    public static bool LooksLikeExternalUri(string? reference, out Uri? absoluteUri)
    {
        absoluteUri = null;
        if (string.IsNullOrWhiteSpace(reference))
            return false;

        string trimmed = reference.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            Uri.TryCreate("https:" + trimmed, UriKind.Absolute, out absoluteUri);
            return true;
        }

        if (LooksLikeSchemeUri(trimmed))
        {
            Uri.TryCreate(trimmed, UriKind.Absolute, out absoluteUri);
            return true;
        }

        return false;
    }

    public static bool LooksLikeSchemeUri(string value)
    {
        int colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            return false;

        int slash = value.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0 && slash < colon)
            return false;

        // First char must be ASCII letter per RFC 3986.
        char first = value[0];
        if (!char.IsAsciiLetter(first))
            return false;

        for (int i = 1; i < colon; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }

        return true;
    }

    private static bool HasControlOrBackslash(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c == 0x7F || c == '\\')
                return true;
        }

        return false;
    }

    private static bool HasWindowsDrivePrefix(string value) =>
        value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';

    private static bool TryDecodeAndValidate(string value, out string decoded)
    {
        if (!value.Contains('%', StringComparison.Ordinal))
        {
            decoded = value;
            return true;
        }

        var buffer = new ArrayBufferWriter<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c != '%')
            {
                if (c < 0x80)
                {
                    Span<byte> span = buffer.GetSpan(1);
                    span[0] = (byte)c;
                    buffer.Advance(1);
                }
                else
                {
                    int maxBytes = Encoding.UTF8.GetMaxByteCount(1);
                    Span<byte> span = buffer.GetSpan(maxBytes);
                    int written = Encoding.UTF8.GetBytes(value.AsSpan(i, char.IsHighSurrogate(c) && i + 1 < value.Length ? 2 : 1), span);
                    buffer.Advance(written);
                    if (char.IsHighSurrogate(c) && i + 1 < value.Length)
                        i++;
                }

                continue;
            }

            if (i + 2 >= value.Length)
            {
                decoded = string.Empty;
                return false;
            }

            int hi = HexVal(value[i + 1]);
            int lo = HexVal(value[i + 2]);
            if (hi < 0 || lo < 0)
            {
                decoded = string.Empty;
                return false;
            }

            byte b = (byte)((hi << 4) | lo);
            // Reject encoded control chars, slashes, and backslashes outright.
            if (b < 0x20 || b == 0x7F || b == (byte)'/' || b == (byte)'\\')
            {
                decoded = string.Empty;
                return false;
            }

            Span<byte> outSpan = buffer.GetSpan(1);
            outSpan[0] = b;
            buffer.Advance(1);
            i += 2;
        }

        try
        {
            decoded = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(buffer.WrittenSpan);
            return true;
        }
        catch (DecoderFallbackException)
        {
            decoded = string.Empty;
            return false;
        }
    }

    private static int HexVal(char c)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        if (c is >= 'A' and <= 'F') return c - 'A' + 10;
        return -1;
    }
}
