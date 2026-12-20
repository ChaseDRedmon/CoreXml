using System.Buffers;
using System.Text;

namespace System.Text.Xml.S1000D;

internal static class CsdbPathGuard
{
    private static readonly SearchValues<char> s_uriDelimiters = SearchValues.Create("/\\?#");
    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string CanonicalizeRootDirectory(string rootDirectory, bool privacySafe)
    {
        if (string.IsNullOrEmpty(rootDirectory))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_INVALID_ROOT",
                "CSDB root directory must not be empty.",
                privacySafe);
        }

        if (ContainsControlChars(rootDirectory.AsSpan()) || IsUncPath(rootDirectory.AsSpan()))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ROOT_REJECTED",
                "CSDB root directory contains disallowed characters or UNC prefix.",
                privacySafe);
        }

        string fullRoot = Path.GetFullPath(rootDirectory);
        if (IsUncPath(fullRoot.AsSpan()))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ROOT_UNC",
                "CSDB root directory cannot be a UNC path.",
                privacySafe);
        }

        if (!Directory.Exists(fullRoot))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.AssetNotFound,
                "S1000D_CSDB_ROOT_MISSING",
                "CSDB root directory does not exist.",
                privacySafe);
        }

        string resolved = ResolveExistingRootNoSymlinkEscape(fullRoot, privacySafe);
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

        string[] segments = rawPath.Split(['/', '\\']);
        var clean = new List<string>(segments.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal))
                continue;

            if (string.Equals(seg, "..", StringComparison.Ordinal) || seg.Contains(':', StringComparison.Ordinal))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_TRAVERSAL",
                    "Parent directory traversal or drive-qualified segment is prohibited in a CSDB reference.",
                    privacySafe);
            }

            clean.Add(seg);
        }

        if (clean.Count == 0)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_EMPTY_PATH",
                "CSDB asset reference did not resolve to a valid relative path.",
                privacySafe);
        }

        return string.Join('/', clean);
    }

    internal static string ResolveContainedDirectoryFile(string canonicalRootWithSep, string rawRelativePath, int maxPathLength, bool privacySafe)
    {
        string normalized = ValidateAndNormalizeRelativePath(rawRelativePath, maxPathLength, privacySafe);
        string[] segments = normalized.Split('/');

        string current = canonicalRootWithSep.TrimEnd(Path.DirectorySeparatorChar);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            bool isLast = i == segments.Length - 1;
            RejectIfSymlinkOrReparse(current, isDirectory: !isLast, privacySafe);
        }

        string fullCandidate = Path.GetFullPath(current);
        if (!fullCandidate.StartsWith(canonicalRootWithSep, s_pathComparison))
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ESCAPE",
                "Resolved asset path escapes the contained CSDB root directory.",
                privacySafe);
        }

        return fullCandidate;
    }

    internal static bool HasUriScheme(ReadOnlySpan<char> value)
    {
        if (value.StartsWith("//", StringComparison.Ordinal))
            return true;

        int colon = value.IndexOf(':');
        if (colon <= 0)
            return false;

        int slash = value.IndexOfAny(s_uriDelimiters);
        if (slash >= 0 && slash < colon)
            return false;

        char first = value[0];
        if (!((first is >= 'a' and <= 'z') || (first is >= 'A' and <= 'Z')))
            return false;

        for (int i = 1; i < colon; i++)
        {
            char c = value[i];
            if (!((c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z') || (c is >= '0' and <= '9') || c is '+' or '-' or '.'))
                return false;
        }

        return true;
    }

    internal static bool ContainsControlChars(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c == 0x7F)
                return true;
        }

        return false;
    }

    internal static bool IsUncPath(ReadOnlySpan<char> value) =>
        value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal);

    private static string ResolveExistingRootNoSymlinkEscape(string fullRoot, bool privacySafe)
    {
        try
        {
            var info = new DirectoryInfo(fullRoot);
            FileSystemInfo? target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target is not null ? Path.GetFullPath(target.FullName) : fullRoot;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ROOT_RESOLVE",
                "Failed to resolve CSDB root directory safely.",
                privacySafe,
                ex);
        }
    }

    private static void RejectIfSymlinkOrReparse(string path, bool isDirectory, bool privacySafe)
    {
        // Inspect LinkTarget / ReparsePoint WITHOUT gating on File.Exists/Directory.Exists so dangling symlinks are blocked.
        try
        {
            FileSystemInfo info = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
            if (info.LinkTarget is not null)
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_SYMLINK_BLOCKED",
                    "Symbolic links are prohibited inside a contained CSDB directory.",
                    privacySafe);
            }

            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }

            if (attrs.HasFlag(FileAttributes.ReparsePoint))
            {
                throw S1000DDiagnostics.Create(
                    S1000DFailureKind.PathTraversalBlocked,
                    "S1000D_CSDB_REPARSE_BLOCKED",
                    "Reparse points are prohibited inside a contained CSDB directory.",
                    privacySafe);
            }
        }
        catch (S1000DException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw S1000DDiagnostics.Create(
                S1000DFailureKind.PathTraversalBlocked,
                "S1000D_CSDB_ENTRY_CHECK_FAILED",
                "Failed to verify CSDB entry containment.",
                privacySafe,
                ex);
        }
    }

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
