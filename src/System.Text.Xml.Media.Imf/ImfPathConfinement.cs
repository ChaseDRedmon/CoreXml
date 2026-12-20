namespace System.Text.Xml.Media.Imf;

internal static class ImfPathConfinement
{
    public static string CanonicalizeRoot(string impRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(impRootDirectory);
        if (impRootDirectory.Contains('\0', StringComparison.Ordinal))
            throw new ImfException("IMF_PATH_INVALID", "IMP root directory cannot contain NUL characters.");

        string fullRoot = Path.GetFullPath(impRootDirectory);
        if (!Directory.Exists(fullRoot))
            throw new ImfException("IMF_ROOT_NOT_FOUND", $"IMP root directory '{impRootDirectory}' does not exist.");

        var rootInfo = new DirectoryInfo(fullRoot);
        if (rootInfo.LinkTarget is not null || rootInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ImfException("IMF_SYMLINK_REJECTED", "IMP root directory cannot be a symbolic link or reparse point.");

        return EnsureTrailingSeparator(fullRoot);
    }

    public static string ResolveAssetPath(string impRootDirectory, string relativePath)
    {
        string rootWithSep = CanonicalizeRoot(impRootDirectory);
        return ResolveUnderCanonicalRoot(rootWithSep, relativePath);
    }

    internal static string ResolveUnderCanonicalRoot(string canonicalRootWithSep, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new ImfException("IMF_PATH_INVALID", "IMP asset relative path cannot be empty.");

        if (relativePath.Contains('\0', StringComparison.Ordinal))
            throw new ImfException("IMF_PATH_INVALID", "IMP asset path cannot contain NUL characters.");

        if (relativePath.Contains('\\', StringComparison.Ordinal))
            throw new ImfException("IMF_PATH_TRAVERSAL", $"IMP asset path '{relativePath}' contains prohibited backslash separator.");

        if (relativePath.Contains("://", StringComparison.Ordinal) || relativePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            throw new ImfException("IMF_PATH_SCHEME_REJECTED", $"IMP asset path '{relativePath}' cannot contain a URI scheme.");

        if (Path.IsPathRooted(relativePath) || relativePath[0] == '/')
            throw new ImfException("IMF_PATH_ABSOLUTE_REJECTED", $"IMP asset path '{relativePath}' must be relative to the IMP root.");

        if (relativePath.Length >= 2 && char.IsAsciiLetter(relativePath[0]) && relativePath[1] == ':')
            throw new ImfException("IMF_PATH_DRIVE_REJECTED", $"IMP asset path '{relativePath}' cannot contain a drive specifier.");

        string[] segments = relativePath.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal) || string.Equals(seg, "..", StringComparison.Ordinal))
                throw new ImfException("IMF_PATH_TRAVERSAL", $"IMP asset path '{relativePath}' contains prohibited segment '{seg}'.");
        }

        string combined = Path.GetFullPath(Path.Combine(canonicalRootWithSep, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        StringComparison comp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!combined.StartsWith(canonicalRootWithSep, comp))
            throw new ImfException("IMF_PATH_ESCAPE", $"IMP asset path '{relativePath}' escapes the canonical IMP root directory.");

        // Walk every component below the root to block symlink / reparse point escapes (including dangling symlinks).
        string current = canonicalRootWithSep.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            bool isLeaf = i == segments.Length - 1;
            RejectIfSymlinkOrReparsePoint(current, relativePath, isLeaf);
        }

        return combined;
    }

    private static void RejectIfSymlinkOrReparsePoint(string fullPath, string relativePath, bool isLeaf)
    {
        // FileInfo.LinkTarget / Attributes work on dangling symlinks without requiring File.Exists/Directory.Exists.
        var fi = new FileInfo(fullPath);
        if (fi.LinkTarget is not null)
        {
            string kind = isLeaf ? "symbolic link or reparse point" : "symbolic link or reparse point directory";
            throw new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' resolves to a {kind}.");
        }

        var di = new DirectoryInfo(fullPath);
        if (di.LinkTarget is not null)
            throw new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' traverses a symbolic link or reparse point directory.");

        FileAttributes attrs = fi.Attributes;
        if (attrs != (FileAttributes)(-1) && attrs.HasFlag(FileAttributes.ReparsePoint))
            throw new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' resolves to a symbolic link or reparse point.");
    }

    internal static string EnsureTrailingSeparator(string path) =>
        path.Length > 0 && (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
