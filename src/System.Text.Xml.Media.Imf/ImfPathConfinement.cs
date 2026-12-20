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

        // Walk every component below the root to block symlink / reparse point escapes.
        string current = canonicalRootWithSep.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            bool isLeaf = i == segments.Length - 1;
            if (isLeaf)
            {
                if (File.Exists(current))
                {
                    var fi = new FileInfo(current);
                    if (fi.LinkTarget is not null || fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' resolves to a symbolic link or reparse point.");
                }
                else if (Directory.Exists(current))
                {
                    var di = new DirectoryInfo(current);
                    if (di.LinkTarget is not null || di.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        throw new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' resolves to a symlinked directory.");
                }
            }
            else if (Directory.Exists(current))
            {
                var di = new DirectoryInfo(current);
                if (di.LinkTarget is not null || di.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' traverses a symbolic link or reparse point directory.");
            }
        }

        return combined;
    }

    internal static string EnsureTrailingSeparator(string path) =>
        path.Length > 0 && (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
