namespace System.Text.Xml.Media.Imf;

internal static class ImfPathConfinement
{
    // IMF roots reject symlinks and reparse points on the root and all ancestor segments.
    private static readonly XmlPathConfinementOptions s_assetOptions = new()
    {
        AllowDescendantSymlinks = false,
        AllowFileUri = false,
        AllowAbsolutePathsWithinRoot = false,
        AllowParentTraversalWithinRoot = false,
        AllowBackslashes = false,
        AllowDotSegments = false,
        AllowEmptySegments = false,
        AllowQueryAndFragment = false,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
    };

    public static string CanonicalizeRoot(string impRootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(impRootDirectory);

        XmlPathConfinementResult result = XmlPathConfinement.CanonicalizeRoot(
            impRootDirectory,
            XmlSymlinkRootPolicy.Reject,
            requireExists: true);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlPathConfinementStatus.EmptyPath or
                XmlPathConfinementStatus.ControlCharacter or
                XmlPathConfinementStatus.UncPath or
                XmlPathConfinementStatus.RemoteFileAuthority =>
                    new ImfException("IMF_PATH_INVALID", "IMP root directory contains invalid characters or prohibited prefix."),
                XmlPathConfinementStatus.RootNotFound =>
                    new ImfException("IMF_ROOT_NOT_FOUND", $"IMP root directory '{impRootDirectory}' does not exist."),
                XmlPathConfinementStatus.SymlinkDetected or
                XmlPathConfinementStatus.ReparsePointDetected or
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded or
                XmlPathConfinementStatus.AccessDenied or
                XmlPathConfinementStatus.IoError =>
                    new ImfException("IMF_SYMLINK_REJECTED", "IMP root directory or an ancestor cannot be a symbolic link or reparse point."),
                _ => new ImfException("IMF_PATH_INVALID", $"IMP root directory failed validation ({result.Status})."),
            };
        }

        return EnsureTrailingSeparator(result.CanonicalPath!);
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

        XmlPathConfinementResult result = XmlPathConfinement.ResolvePath(canonicalRootWithSep, relativePath, s_assetOptions);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlPathConfinementStatus.EmptyPath or XmlPathConfinementStatus.ControlCharacter =>
                    new ImfException("IMF_PATH_INVALID", "IMP asset path cannot be empty or contain control characters."),
                XmlPathConfinementStatus.BackslashProhibited =>
                    new ImfException("IMF_PATH_TRAVERSAL", $"IMP asset path '{relativePath}' contains prohibited backslash separator."),
                XmlPathConfinementStatus.UriScheme or XmlPathConfinementStatus.RemoteFileAuthority =>
                    new ImfException("IMF_PATH_SCHEME_REJECTED", $"IMP asset path '{relativePath}' cannot contain a URI scheme."),
                XmlPathConfinementStatus.AbsolutePath or XmlPathConfinementStatus.UncPath =>
                    new ImfException("IMF_PATH_ABSOLUTE_REJECTED", $"IMP asset path '{relativePath}' must be relative to the IMP root."),
                XmlPathConfinementStatus.DrivePrefix =>
                    new ImfException("IMF_PATH_DRIVE_REJECTED", $"IMP asset path '{relativePath}' cannot contain a drive specifier."),
                XmlPathConfinementStatus.EscapesRoot =>
                    new ImfException("IMF_PATH_ESCAPE", $"IMP asset path '{relativePath}' escapes the canonical IMP root directory."),
                XmlPathConfinementStatus.SymlinkDetected or
                XmlPathConfinementStatus.ReparsePointDetected or
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded or
                XmlPathConfinementStatus.AccessDenied or
                XmlPathConfinementStatus.IoError =>
                    new ImfException("IMF_SYMLINK_REJECTED", $"IMP asset path '{relativePath}' traverses or resolves to a symbolic link or reparse point."),
                _ => new ImfException("IMF_PATH_TRAVERSAL", $"IMP asset path '{relativePath}' contains a prohibited segment or encoding."),
            };
        }

        return result.CanonicalPath!;
    }

    internal static string EnsureTrailingSeparator(string path) =>
        path.Length > 0 && (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;
}
