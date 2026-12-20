using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace System.Text.Xml.Publishing;

internal static class PublishingPathGuard
{
    public static bool LooksLikeSchemeUri(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        int colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
            return false;

        int slash = value.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0 && slash < colon)
            return false;

        if (!char.IsAsciiLetter(value[0]))
            return false;

        for (int i = 1; i < colon; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }

        return true;
    }

    public static bool TryResolveVirtualReference(
        string? basePath,
        string? rawReference,
        int maxPathLength,
        [NotNullWhen(true)] out string? normalizedPath,
        out string? fragment,
        out string? errorReason,
        out PublishingFailureKind failureKind)
    {
        normalizedPath = null;
        fragment = null;
        errorReason = null;
        failureKind = PublishingFailureKind.PathTraversal;

        if (string.IsNullOrWhiteSpace(rawReference))
        {
            errorReason = "Reference is empty.";
            return false;
        }

        string trimmed = rawReference.Trim();
        if (trimmed.Length > maxPathLength)
        {
            errorReason = string.Create(CultureInfo.InvariantCulture, $"Reference exceeds max path length ({maxPathLength}).");
            failureKind = PublishingFailureKind.LimitExceeded;
            return false;
        }

        if (HasControlOrBackslash(trimmed))
        {
            errorReason = "Reference contains control characters or backslashes.";
            return false;
        }

        int hash = trimmed.IndexOf('#', StringComparison.Ordinal);
        string pathPart = hash >= 0 ? trimmed[..hash] : trimmed;
        fragment = hash >= 0 ? trimmed[(hash + 1)..] : null;

        if (pathPart.Length == 0)
        {
            normalizedPath = basePath ?? string.Empty;
            return true;
        }

        if (pathPart.StartsWith("//", StringComparison.Ordinal) || LooksLikeSchemeUri(pathPart))
        {
            errorReason = $"Network or scheme URI '{pathPart}' is prohibited in offline resolution.";
            failureKind = PublishingFailureKind.NetworkSchemeProhibited;
            return false;
        }

        if (pathPart[0] == '/' || HasWindowsDrivePrefix(pathPart))
        {
            errorReason = $"Absolute path '{pathPart}' is prohibited.";
            return false;
        }

        if (pathPart.Contains('?', StringComparison.Ordinal))
        {
            errorReason = "Query strings are prohibited in offline publishing references.";
            return false;
        }

        if (ContainsEncodedTraversalOrControl(pathPart))
        {
            errorReason = "Percent-encoded control characters or separators are prohibited.";
            return false;
        }

        var segments = new List<string>(8);
        if (!string.IsNullOrEmpty(basePath))
        {
            string baseDir = GetDirectory(basePath);
            if (!string.IsNullOrEmpty(baseDir))
            {
                foreach (string seg in baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries))
                    segments.Add(seg);
            }
        }

        string[] parts = pathPart.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            string seg = parts[i];
            if (seg.Length == 0)
            {
                errorReason = "Reference contains an empty path segment.";
                return false;
            }

            if (string.Equals(seg, ".", StringComparison.Ordinal))
                continue;

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                if (segments.Count == 0)
                {
                    errorReason = "Path traversal escapes the allowed root.";
                    return false;
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(seg);
        }

        if (segments.Count == 0)
        {
            errorReason = "Resolved reference path is empty.";
            return false;
        }

        normalizedPath = string.Join('/', segments);
        return true;
    }

    public static string GetDirectory(string normalizedPath)
    {
        int slash = normalizedPath.AsSpan().LastIndexOf('/');
        return slash <= 0 ? string.Empty : normalizedPath[..slash];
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

    private static bool ContainsEncodedTraversalOrControl(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '%')
                continue;
            if (i + 2 >= value.Length)
                return true;

            int hi = HexVal(value[i + 1]);
            int lo = HexVal(value[i + 2]);
            if (hi < 0 || lo < 0)
                return true;

            byte b = (byte)((hi << 4) | lo);
            if (b < 0x20 || b == 0x7F || b == (byte)'/' || b == (byte)'\\')
                return true;

            i += 2;
        }

        return false;
    }

    private static int HexVal(char c)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        if (c is >= 'A' and <= 'F') return c - 'A' + 10;
        return -1;
    }
}
