using System.Text;

namespace System.Text.Xml.S1000D;

internal static class CsdbPathGuard
{
    // CSDB roots use XmlSymlinkRootPolicy.ResolveCanonical to canonicalize symlinked OS/user roots
    // (such as /var -> /private/var) while rejecting all descendant symlinks and reparse points.
    private static readonly XmlVirtualPathOptions s_relativeOptions = new()
    {
        AllowBackslashes = true,
        AllowDotSegments = true,
        AllowEmptySegments = true,
        RejectColonInSegments = true,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectAll,
    };

    internal static string CanonicalizeRootDirectory(string rootDirectory, bool privacySafe)
    {
        XmlPathConfinementResult result = XmlPathConfinement.CanonicalizeRoot(
            rootDirectory,
            XmlSymlinkRootPolicy.ResolveCanonical,
            requireExists: true);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlPathConfinementStatus.EmptyPath => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_INVALID_ROOT",
                    "CSDB root directory must not be empty.",
                    privacySafe),
                XmlPathConfinementStatus.ControlCharacter or
                XmlPathConfinementStatus.UncPath or
                XmlPathConfinementStatus.RemoteFileAuthority => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_ROOT_REJECTED",
                    "CSDB root directory contains disallowed characters or UNC prefix.",
                    privacySafe),
                XmlPathConfinementStatus.RootNotFound => S1000DDiagnostics.Create(
                    S1000DFailureKind.AssetNotFound,
                    "S1000D_CSDB_ROOT_MISSING",
                    "CSDB root directory does not exist.",
                    privacySafe),
                _ => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_ROOT_RESOLVE",
                    "Failed to resolve CSDB root directory safely.",
                    privacySafe),
            };
        }

        string resolved = result.CanonicalPath!;
        return resolved.Length > 0 && resolved[^1] == Path.DirectorySeparatorChar
            ? resolved
            : string.Concat(resolved, Path.DirectorySeparatorChar);
    }

    internal static string ValidateAndNormalizeRelativePath(string rawPath, int maxPathLength, bool privacySafe)
    {
        if (string.IsNullOrEmpty(rawPath) || rawPath.Length > maxPathLength)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_INVALID_PATH",
                "CSDB asset reference path is empty or exceeds length limits.",
                privacySafe);
        }

        ReadOnlySpan<char> span = rawPath.AsSpan();
        ReadOnlySpan<char> trimmedStart = span.TrimStart();
        if (ContainsControlChars(span) || IsUncPath(span) || IsUncPath(trimmedStart) ||
            span.Contains('%') || span.Contains('?') || span.Contains('#'))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_DISALLOWED_PATH",
                "CSDB asset reference contains disallowed characters or UNC prefix.",
                privacySafe);
        }

        if (rawPath[0] is '/' or '\\' || trimmedStart.IsEmpty || trimmedStart[0] is '/' or '\\' || Path.IsPathRooted(rawPath))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ABSOLUTE_PATH",
                "Absolute paths are prohibited inside a CSDB package.",
                privacySafe);
        }

        if (HasUriScheme(trimmedStart))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.ExternalReferenceProhibited,
                "S1000D_CSDB_EXTERNAL_SCHEME",
                "External URI schemes are prohibited inside an air-gapped CSDB package.",
                privacySafe);
        }

        XmlVirtualPathOptions opts = s_relativeOptions with { MaxLength = maxPathLength };
        XmlVirtualPathResult result = XmlVirtualPath.Normalize(rawPath, baseDirectory: null, opts);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlVirtualPathStatus.PathTooLong => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_INVALID_PATH",
                    "CSDB asset reference path is empty or exceeds length limits.",
                    privacySafe),
                XmlVirtualPathStatus.EmptyPath => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_EMPTY_PATH",
                    "CSDB asset reference did not resolve to a valid relative path.",
                    privacySafe),
                XmlVirtualPathStatus.UriScheme => S1000DDiagnostics.Create(
                    S1000DFailureKind.ExternalReferenceProhibited,
                    "S1000D_CSDB_EXTERNAL_SCHEME",
                    "External URI schemes are prohibited inside an air-gapped CSDB package.",
                    privacySafe),
                _ => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_TRAVERSAL",
                    "Parent directory traversal or drive-qualified segment is prohibited in a CSDB reference.",
                    privacySafe),
            };
        }

        return result.NormalizedPath!;
    }

    internal static string ResolveContainedDirectoryFile(string canonicalRootWithSep, string rawRelativePath, int maxPathLength, bool privacySafe)
    {
        string normalized = ValidateAndNormalizeRelativePath(rawRelativePath, maxPathLength, privacySafe);
        var options = new XmlPathConfinementOptions
        {
            AllowBackslashes = true,
            AllowDotSegments = true,
            AllowEmptySegments = true,
            RejectColonInSegments = true,
            AllowDescendantSymlinks = false,
            PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectAll,
            MaxPathLength = maxPathLength,
        };

        XmlPathConfinementResult result = XmlPathConfinement.ResolvePath(canonicalRootWithSep, normalized, options);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlPathConfinementStatus.SymlinkDetected or XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_SYMLINK_BLOCKED",
                    "Symbolic links are prohibited inside a contained CSDB directory.",
                    privacySafe),
                XmlPathConfinementStatus.ReparsePointDetected => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_REPARSE_BLOCKED",
                    "Reparse points are prohibited inside a contained CSDB directory.",
                    privacySafe),
                XmlPathConfinementStatus.AccessDenied or XmlPathConfinementStatus.IoError => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_ENTRY_CHECK_FAILED",
                    "Failed to verify CSDB entry containment.",
                    privacySafe),
                _ => S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_ESCAPE",
                    "Resolved asset path escapes the contained CSDB root directory.",
                    privacySafe),
            };
        }

        return result.CanonicalPath!;
    }

    internal static bool HasUriScheme(ReadOnlySpan<char> value) =>
        value.StartsWith("//", StringComparison.Ordinal) || XmlPathConfinement.TryGetUriScheme(value, out _);

    internal static bool ContainsControlChars(ReadOnlySpan<char> value) =>
        XmlPathConfinement.HasControlCharacters(value);

    internal static bool IsUncPath(ReadOnlySpan<char> value) =>
        value.StartsWith("\\\\".AsSpan(), StringComparison.Ordinal) ||
        value.StartsWith("//".AsSpan(), StringComparison.Ordinal);

    internal static string DecodeSafeFileNameKey(string rawKey)
    {
        if (rawKey.StartsWith("URN:S1000D:", StringComparison.OrdinalIgnoreCase))
            return rawKey["URN:S1000D:".Length..];
        if (rawKey.StartsWith("urn:s1000d:", StringComparison.OrdinalIgnoreCase))
            return rawKey["urn:s1000d:".Length..];
        return rawKey;
    }

    internal static bool IsSvgMagic(ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> trimmed = content;
        while (!trimmed.IsEmpty && trimmed[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            trimmed = trimmed[1..];
        return trimmed.StartsWith("<svg"u8) || trimmed.StartsWith("<?xml"u8);
    }

    internal static string NormalizeHexOrUtf8(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
}
