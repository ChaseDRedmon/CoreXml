namespace CoreXml.Catalogs;

internal static class XmlCatalogPathGuard
{
    // Catalog roots deliberately use XmlSymlinkRootPolicy.ResolveCanonical so symlinked OS/user
    // roots (e.g., /var -> /private/var) canonicalize to their real path before descendant checks.
    private static readonly XmlPathConfinementOptions s_fileResolveOptions = new()
    {
        AllowDescendantSymlinks = true,
        AllowFileUri = true,
        AllowAbsolutePathsWithinRoot = true,
        AllowParentTraversalWithinRoot = true,
        AllowBackslashes = true,
        AllowDotSegments = true,
        AllowEmptySegments = true,
        AllowQueryAndFragment = true,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
    };

    private static readonly XmlVirtualPathOptions s_virtualPathOptions = new()
    {
        AllowBackslashes = true,
        AllowDotSegments = true,
        AllowEmptySegments = true,
        AllowParentTraversalWithinBase = true,
        AllowAbsolutePath = true,
        AllowLiteralHash = true,
        AllowQuery = true,
        AllowFileUri = true,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
    };

    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string CanonicalizeRootDirectory(string rootDirectory, XmlCatalogOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);

        XmlPathConfinementResult result = XmlPathConfinement.CanonicalizeRoot(
            rootDirectory,
            XmlSymlinkRootPolicy.ResolveCanonical,
            requireExists: true);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlPathConfinementStatus.ControlCharacter => CreateException(
                    options,
                    XmlCatalogFailureKind.InvalidUri,
                    "Catalog root directory contains invalid characters.",
                    $"Catalog root directory contains invalid control characters: '{rootDirectory}'."),
                XmlPathConfinementStatus.UncPath or XmlPathConfinementStatus.RemoteFileAuthority => CreateException(
                    options,
                    XmlCatalogFailureKind.UncPathProhibited,
                    "UNC paths are prohibited for catalog root directories.",
                    $"UNC path prohibited for catalog root directory: '{rootDirectory}'."),
                XmlPathConfinementStatus.RootNotFound => CreateException(
                    options,
                    XmlCatalogFailureKind.ResourceNotFound,
                    "Catalog root directory does not exist.",
                    options.PrivacySafeDiagnostics
                        ? "Catalog root directory does not exist."
                        : $"Catalog root directory does not exist: '{Path.GetFullPath(rootDirectory)}'.",
                    options.PrivacySafeDiagnostics ? null : Path.GetFullPath(rootDirectory)),
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded => CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Too many symbolic link redirects encountered while resolving catalog root directory.",
                    $"Too many symbolic link redirects encountered while resolving catalog root '{rootDirectory}'."),
                XmlPathConfinementStatus.SymlinkDetected or XmlPathConfinementStatus.ReparsePointDetected => CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Catalog root directory symbolic link or reparse point could not be resolved safely.",
                    $"Catalog root directory '{rootDirectory}' contains an unsafe symbolic link or reparse point."),
                _ => CreateException(
                    options,
                    XmlCatalogFailureKind.IoError,
                    "Failed to resolve catalog root directory.",
                    $"Failed to resolve catalog root directory '{rootDirectory}' ({result.Status})."),
            };
        }

        return EnsureTrailingSeparator(result.CanonicalPath!);
    }

    internal static string ResolveAndVerifyFilePath(string canonicalRootWithSep, string targetUri, XmlCatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(targetUri);

        if (targetUri.Length == 0)
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target URI must not be empty.", "Catalog target URI must not be empty.");

        XmlPathConfinementResult result = XmlPathConfinement.ResolvePath(canonicalRootWithSep, targetUri, s_fileResolveOptions);
        if (!result.IsValid)
        {
            string rootNoSep = TrimTrailingSeparator(canonicalRootWithSep);
            throw result.Status switch
            {
                XmlPathConfinementStatus.EmptyPath or
                XmlPathConfinementStatus.ControlCharacter or
                XmlPathConfinementStatus.PercentEncodedSeparatorOrControl or
                XmlPathConfinementStatus.MalformedPercentEncoding or
                XmlPathConfinementStatus.InvalidSegment or
                XmlPathConfinementStatus.DrivePrefix => CreateException(
                    options,
                    XmlCatalogFailureKind.InvalidUri,
                    "Catalog target URI contains invalid characters or encoding.",
                    $"Catalog target URI '{targetUri}' is invalid ({result.Status})."),
                XmlPathConfinementStatus.UncPath => CreateException(
                    options,
                    XmlCatalogFailureKind.UncPathProhibited,
                    "UNC paths are prohibited.",
                    $"UNC path prohibited: '{targetUri}'."),
                XmlPathConfinementStatus.RemoteFileAuthority => CreateException(
                    options,
                    XmlCatalogFailureKind.UncPathProhibited,
                    "Remote file:// authority is prohibited.",
                    $"Remote file:// authority in '{targetUri}' is prohibited."),
                XmlPathConfinementStatus.UriScheme => CreateSchemeException(targetUri, options),
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded => CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Too many symbolic link redirects encountered while resolving catalog target.",
                    $"Too many symbolic link redirects encountered resolving '{targetUri}'."),
                XmlPathConfinementStatus.SymlinkDetected or XmlPathConfinementStatus.ReparsePointDetected => CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Access denied: symbolic link target escapes the allowlisted catalog root directory.",
                    $"Access denied: symlink in '{targetUri}' is prohibited or escapes root '{rootNoSep}'."),
                XmlPathConfinementStatus.ParentTraversal or XmlPathConfinementStatus.EscapesRoot or XmlPathConfinementStatus.AbsolutePath => CreateException(
                    options,
                    XmlCatalogFailureKind.PathTraversal,
                    "Access denied: resolved target path escapes the allowlisted catalog root directory.",
                    $"Access denied: target '{targetUri}' escapes root '{rootNoSep}'."),
                _ => CreateException(
                    options,
                    XmlCatalogFailureKind.IoError,
                    "Failed to verify catalog target path.",
                    $"Failed to verify catalog target path '{targetUri}' ({result.Status})."),
            };
        }

        return result.CanonicalPath!;
    }

    internal static string NormalizeVirtualPath(string targetUri, XmlCatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(targetUri);

        if (targetUri.Length == 0)
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target URI must not be empty.", "Catalog target URI must not be empty.");

        XmlVirtualPathResult result = XmlVirtualPath.Normalize(targetUri, baseDirectory: null, s_virtualPathOptions);
        if (!result.IsValid)
        {
            throw result.Status switch
            {
                XmlVirtualPathStatus.ControlCharacter or
                XmlVirtualPathStatus.PercentEncodedSeparatorOrControl or
                XmlVirtualPathStatus.MalformedPercentEncoding or
                XmlVirtualPathStatus.DrivePrefix => CreateException(
                    options,
                    XmlCatalogFailureKind.InvalidUri,
                    "Catalog target URI contains invalid characters.",
                    $"Catalog target URI '{targetUri}' is invalid ({result.Status})."),
                XmlVirtualPathStatus.UncPath => CreateException(
                    options,
                    XmlCatalogFailureKind.UncPathProhibited,
                    "UNC paths are prohibited.",
                    $"UNC path prohibited: '{targetUri}'."),
                XmlVirtualPathStatus.UriScheme => CreateSchemeException(targetUri, options),
                XmlVirtualPathStatus.ParentTraversal => CreateException(
                    options,
                    XmlCatalogFailureKind.PathTraversal,
                    "Access denied: resolved target URI traverses above the virtual catalog root.",
                    $"Access denied: virtual target '{targetUri}' traverses above root."),
                _ => CreateException(
                    options,
                    XmlCatalogFailureKind.InvalidUri,
                    "Catalog target URI does not identify a resource.",
                    $"Catalog target URI '{targetUri}' does not identify a resource."),
            };
        }

        return result.NormalizedPath!;
    }

    internal static bool IsForbiddenScheme(ReadOnlySpan<char> value)
    {
        if (!XmlPathConfinement.TryGetUriScheme(value, out ReadOnlySpan<char> scheme))
            return false;

        return !scheme.Equals("file".AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsUncPath(ReadOnlySpan<char> value) =>
        XmlPathConfinement.IsUncOrRemotePath(value);

    internal static byte[] ReadBoundedFile(string verifiedPath, long maxBytes, XmlCatalogOptions options)
    {
        try
        {
            using var stream = new FileStream(verifiedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            int effectiveMax = (int)Math.Min(maxBytes, Array.MaxLength);
            if (stream.CanSeek)
            {
                long len = stream.Length;
                if (len > effectiveMax)
                {
                    throw CreateException(
                        options,
                        XmlCatalogFailureKind.LimitExceeded,
                        $"Resource size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(maxBytes)}).",
                        $"Resource '{verifiedPath}' size ({XmlCatalogIdentifier.FormatLong(len)}) exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(maxBytes)}).",
                        verifiedPath);
                }

                if (len == 0)
                    return [];

                byte[] exact = new byte[(int)len];
                int totalRead = 0;
                while (totalRead < exact.Length)
                {
                    int n = stream.Read(exact, totalRead, exact.Length - totalRead);
                    if (n == 0)
                        return totalRead == 0 ? [] : exact.AsSpan(0, totalRead).ToArray();
                    totalRead += n;
                }

                byte probeByte = 0;
                Span<byte> probe = new(ref probeByte);
                if (stream.Read(probe) > 0)
                {
                    throw CreateException(
                        options,
                        XmlCatalogFailureKind.LimitExceeded,
                        $"Resource size exceeds MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(maxBytes)}).",
                        $"Resource '{verifiedPath}' grew beyond MaxCatalogBytes ({XmlCatalogIdentifier.FormatLong(maxBytes)}).",
                        verifiedPath);
                }

                return exact;
            }

            return ReadBoundedStream(stream, maxBytes, options, verifiedPath, isCatalogStream: false);
        }
        catch (XmlCatalogException)
        {
            throw;
        }
        catch (FileNotFoundException ex)
        {
            throw CreateException(
                options,
                XmlCatalogFailureKind.ResourceNotFound,
                "Requested catalog resource was not found.",
                $"Catalog resource not found: '{verifiedPath}'.",
                verifiedPath,
                ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw CreateException(
                options,
                XmlCatalogFailureKind.ResourceNotFound,
                "Requested catalog resource directory was not found.",
                $"Catalog resource directory not found: '{verifiedPath}'.",
                verifiedPath,
                ex);
        }
        catch (IOException ex)
        {
            throw CreateException(
                options,
                XmlCatalogFailureKind.IoError,
                "Failed to read requested catalog resource.",
                $"Failed to read catalog resource '{verifiedPath}': {ex.Message}",
                verifiedPath,
                ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw CreateException(
                options,
                XmlCatalogFailureKind.IoError,
                "Access denied while reading requested catalog resource.",
                $"Access denied reading catalog resource '{verifiedPath}': {ex.Message}",
                verifiedPath,
                ex);
        }
    }

    internal static XmlCatalogException CreateException(
        XmlCatalogOptions options,
        XmlCatalogFailureKind kind,
        string safeMessage,
        string detailedMessage,
        string? catalogUri = null,
        Exception? innerException = null) =>
        new(
            options.PrivacySafeDiagnostics ? safeMessage : detailedMessage,
            kind,
            options.FormatCatalogUri(catalogUri),
            options.PrivacySafeDiagnostics ? null : innerException);

    internal static string EnsureTrailingSeparator(string path) =>
        path.Length > 0 && path[^1] == Path.DirectorySeparatorChar ? path : string.Concat(path, Path.DirectorySeparatorChar);

    internal static string TrimTrailingSeparator(string path)
    {
        if (path.Length <= 1)
            return path;

        string root = Path.GetPathRoot(path) ?? string.Empty;
        if (string.Equals(path, root, s_pathComparison))
            return path;

        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    internal static byte[] ReadBoundedStream(
        Stream stream,
        long maxBytes,
        XmlCatalogOptions options,
        string? uri,
        bool isCatalogStream)
    {
        int effectiveMax = (int)Math.Min(maxBytes, Array.MaxLength);
        using var writer = new XmlPooledBufferWriter(
            initialCapacity: Math.Min(4096, Math.Max(effectiveMax, 1)),
            zeroBuffersOnDispose: true,
            maxBytes: effectiveMax);

        bool withinLimit;
        try
        {
            withinLimit = writer.TryReadFrom(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            XmlCatalogFailureKind failureKind = ex is FileNotFoundException or DirectoryNotFoundException
                ? XmlCatalogFailureKind.ResourceNotFound
                : XmlCatalogFailureKind.IoError;

            if (isCatalogStream)
            {
                throw CreateException(
                    options,
                    failureKind,
                    "Failed to read XML catalog stream.",
                    $"Failed to read XML catalog stream '{uri}': {ex.Message}",
                    uri,
                    ex);
            }

            throw CreateException(
                options,
                failureKind,
                "Failed to read catalog resource stream.",
                $"Failed to read catalog resource stream '{uri}': {ex.Message}",
                uri,
                ex);
        }

        if (!withinLimit)
        {
            string formattedLimit = XmlCatalogIdentifier.FormatLong(maxBytes);
            if (isCatalogStream)
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.LimitExceeded,
                    $"Catalog stream exceeds MaxCatalogBytes ({formattedLimit}).",
                    $"Catalog stream '{uri}' exceeds MaxCatalogBytes ({formattedLimit}).",
                    uri);
            }

            throw CreateException(
                options,
                XmlCatalogFailureKind.LimitExceeded,
                $"Resource size exceeds MaxCatalogBytes ({formattedLimit}).",
                $"Resource '{uri}' exceeds MaxCatalogBytes ({formattedLimit}).",
                uri);
        }

        return writer.ToArray();
    }

    private static XmlCatalogException CreateSchemeException(string targetUri, XmlCatalogOptions options)
    {
        string scheme = XmlPathConfinement.TryGetUriScheme(targetUri.AsSpan(), out ReadOnlySpan<char> span)
            ? span.ToString()
            : "unknown";
        return CreateException(
            options,
            XmlCatalogFailureKind.NetworkSchemeProhibited,
            "URI scheme is prohibited by catalog security policy.",
            $"URI scheme '{scheme}' in '{targetUri}' is prohibited by catalog security policy.");
    }
}
