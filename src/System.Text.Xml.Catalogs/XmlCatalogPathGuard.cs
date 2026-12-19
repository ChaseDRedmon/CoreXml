using System.Buffers;
using System.Text;

namespace System.Text.Xml.Catalogs;

internal static class XmlCatalogPathGuard
{
    private const int MaxSymlinkHops = 40;

    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string CanonicalizeRootDirectory(string rootDirectory, XmlCatalogOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);

        if (rootDirectory.Contains('\0', StringComparison.Ordinal))
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog root directory contains invalid characters.", $"Catalog root directory contains a null character: '{rootDirectory}'.");

        if (IsUncPath(rootDirectory.AsSpan()))
            throw CreateException(options, XmlCatalogFailureKind.UncPathProhibited, "UNC paths are prohibited for catalog root directories.", $"UNC path prohibited for catalog root directory: '{rootDirectory}'.");

        string fullRoot = Path.GetFullPath(rootDirectory);
        if (IsUncPath(fullRoot.AsSpan()))
            throw CreateException(options, XmlCatalogFailureKind.UncPathProhibited, "UNC paths are prohibited for catalog root directories.", $"UNC path prohibited for catalog root directory: '{fullRoot}'.");

        if (!Directory.Exists(fullRoot))
            throw CreateException(options, XmlCatalogFailureKind.ResourceNotFound, "Catalog root directory does not exist.", $"Catalog root directory does not exist: '{fullRoot}'.", fullRoot);

        // Resolve any symlinks on the root itself so subsequent containment checks compare canonical real paths.
        string resolved = ResolveRootSymlinks(fullRoot, options);
        return EnsureTrailingSeparator(resolved);
    }

    internal static string ResolveAndVerifyFilePath(string canonicalRootWithSep, string targetUri, XmlCatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(targetUri);

        if (targetUri.Length == 0)
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target URI must not be empty.", "Catalog target URI must not be empty.");

        ReadOnlySpan<char> span = targetUri.AsSpan();
        if (span.Contains('\0'))
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target URI contains invalid characters.", $"Catalog target URI contains a null character: '{targetUri}'.");

        if (IsUncPath(span))
            throw CreateException(options, XmlCatalogFailureKind.UncPathProhibited, "UNC paths are prohibited.", $"UNC path prohibited: '{targetUri}'.");

        string pathPart = UnwrapLocalUriOrRejectScheme(targetUri, options);
        if (pathPart.Contains('\0', StringComparison.Ordinal))
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target path contains invalid characters.", $"Catalog target path contains a null character: '{targetUri}'.");

        if (IsUncPath(pathPart.AsSpan()))
            throw CreateException(options, XmlCatalogFailureKind.UncPathProhibited, "UNC paths are prohibited.", $"UNC path prohibited: '{pathPart}'.");

        string rootNoSep = TrimTrailingSeparator(canonicalRootWithSep);

        string relativeToRoot;
        if (Path.IsPathRooted(pathPart))
        {
            string normalizedInput = NormalizeAbsoluteSeparators(pathPart);
            if (!IsWithinRoot(normalizedInput, canonicalRootWithSep, rootNoSep))
            {
                // Still check whether the normalized full path lands inside root (e.g. caller passed /var/... while root is canonicalized).
                string fullInput = Path.GetFullPath(pathPart);
                if (!IsWithinRoot(fullInput, canonicalRootWithSep, rootNoSep))
                {
                    throw CreateException(
                        options,
                        XmlCatalogFailureKind.PathTraversal,
                        "Access denied: resolved target path escapes the allowlisted catalog root directory.",
                        $"Access denied: target '{targetUri}' escapes root '{rootNoSep}'.");
                }

                relativeToRoot = fullInput.Length == rootNoSep.Length ? string.Empty : fullInput[canonicalRootWithSep.Length..];
            }
            else
            {
                relativeToRoot = normalizedInput.Length <= rootNoSep.Length ? string.Empty : normalizedInput[canonicalRootWithSep.Length..];
            }
        }
        else
        {
            relativeToRoot = pathPart;
        }

        string verified = WalkAndVerifySegments(rootNoSep, canonicalRootWithSep, relativeToRoot, options);
        if (!verified.StartsWith(canonicalRootWithSep, s_pathComparison))
        {
            throw CreateException(
                options,
                XmlCatalogFailureKind.PathTraversal,
                "Access denied: resolved target path escapes the allowlisted catalog root directory.",
                $"Access denied: target '{targetUri}' resolved to '{verified}' outside root '{rootNoSep}'.");
        }

        return verified;
    }

    internal static string NormalizeVirtualPath(string targetUri, XmlCatalogOptions options)
    {
        ArgumentNullException.ThrowIfNull(targetUri);

        if (targetUri.Length == 0)
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target URI must not be empty.", "Catalog target URI must not be empty.");

        ReadOnlySpan<char> span = targetUri.AsSpan();
        if (span.Contains('\0'))
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target URI contains invalid characters.", $"Catalog target URI contains a null character: '{targetUri}'.");

        if (IsUncPath(span))
            throw CreateException(options, XmlCatalogFailureKind.UncPathProhibited, "UNC paths are prohibited.", $"UNC path prohibited: '{targetUri}'.");

        string pathPart = UnwrapLocalUriOrRejectScheme(targetUri, options);
        if (pathPart.Contains('\0', StringComparison.Ordinal))
            throw CreateException(options, XmlCatalogFailureKind.InvalidUri, "Catalog target path contains invalid characters.", $"Catalog target path contains a null character: '{targetUri}'.");

        if (IsUncPath(pathPart.AsSpan()))
            throw CreateException(options, XmlCatalogFailureKind.UncPathProhibited, "UNC paths are prohibited.", $"UNC path prohibited: '{pathPart}'.");

        ReadOnlySpan<char> pathSpan = pathPart.AsSpan();
        const int StackCap = 64;
        Span<int> stackStarts = stackalloc int[StackCap];
        Span<int> stackLengths = stackalloc int[StackCap];
        int[]? rentedStarts = null;
        int[]? rentedLengths = null;
        Span<int> starts = stackStarts;
        Span<int> lengths = stackLengths;
        int count = 0;
        int totalChars = 0;

        try
        {
            int pos = 0;
            while (pos < pathSpan.Length)
            {
                int sepOffset = pathSpan[pos..].IndexOfAny('/', '\\');
                ReadOnlySpan<char> part;
                int segStart = pos;
                if (sepOffset < 0)
                {
                    part = pathSpan[pos..];
                    pos = pathSpan.Length;
                }
                else
                {
                    part = pathSpan.Slice(pos, sepOffset);
                    pos += sepOffset + 1;
                }

                if (part.IsEmpty || (part.Length == 1 && part[0] == '.'))
                    continue;

                if (part.Length == 2 && part[0] == '.' && part[1] == '.')
                {
                    if (count == 0)
                    {
                        throw CreateException(
                            options,
                            XmlCatalogFailureKind.PathTraversal,
                            "Access denied: resolved target URI traverses above the virtual catalog root.",
                            $"Access denied: virtual target '{targetUri}' traverses above root.");
                    }

                    count--;
                    totalChars -= lengths[count];
                }
                else
                {
                    if (count == starts.Length)
                    {
                        int newCap = starts.Length * 2;
                        int[] newStarts = ArrayPool<int>.Shared.Rent(newCap);
                        int[] newLengths = ArrayPool<int>.Shared.Rent(newCap);
                        starts[..count].CopyTo(newStarts);
                        lengths[..count].CopyTo(newLengths);
                        if (rentedStarts is not null)
                        {
                            ArrayPool<int>.Shared.Return(rentedStarts);
                            ArrayPool<int>.Shared.Return(rentedLengths!);
                        }

                        rentedStarts = newStarts;
                        rentedLengths = newLengths;
                        starts = newStarts;
                        lengths = newLengths;
                    }

                    starts[count] = segStart;
                    lengths[count] = part.Length;
                    count++;
                    totalChars += part.Length;
                }
            }

            if (count == 0)
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.InvalidUri,
                    "Catalog target URI does not identify a resource.",
                    $"Catalog target URI '{targetUri}' does not identify a resource.");
            }

            int resultLen = totalChars + (count - 1);
            char[]? rentedChars = null;
            Span<char> dst = resultLen <= 256 ? stackalloc char[256] : (rentedChars = ArrayPool<char>.Shared.Rent(resultLen));
            try
            {
                int dstPos = 0;
                for (int i = 0; i < count; i++)
                {
                    if (i > 0)
                        dst[dstPos++] = '/';
                    int segLen = lengths[i];
                    pathSpan.Slice(starts[i], segLen).CopyTo(dst.Slice(dstPos, segLen));
                    dstPos += segLen;
                }

                return new string(dst[..resultLen]);
            }
            finally
            {
                if (rentedChars is not null)
                    ArrayPool<char>.Shared.Return(rentedChars);
            }
        }
        finally
        {
            if (rentedStarts is not null)
            {
                ArrayPool<int>.Shared.Return(rentedStarts);
                ArrayPool<int>.Shared.Return(rentedLengths!);
            }
        }
    }

    internal static bool IsForbiddenScheme(ReadOnlySpan<char> value)
    {
        if (!XmlCatalogIdentifier.TryGetUriScheme(value, out ReadOnlySpan<char> scheme))
            return false;

        return !scheme.Equals("file".AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsUncPath(ReadOnlySpan<char> value)
    {
        if (value.StartsWith("\\\\".AsSpan(), StringComparison.Ordinal))
            return true;

        // Treat POSIX/URI-style leading double slashes as UNC when not a file:/// URI.
        if (value.StartsWith("//".AsSpan(), StringComparison.Ordinal))
            return true;

        if (value.StartsWith("file://".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> after = value["file://".Length..];
            if (!after.StartsWith("/".AsSpan(), StringComparison.Ordinal) &&
                !after.StartsWith("localhost/".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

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

                Span<byte> probe = stackalloc byte[1];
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
            innerException);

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

    private static string UnwrapLocalUriOrRejectScheme(string targetUri, XmlCatalogOptions options)
    {
        ReadOnlySpan<char> span = targetUri.AsSpan();
        if (!XmlCatalogIdentifier.TryGetUriScheme(span, out ReadOnlySpan<char> scheme))
            return targetUri;

        if (!scheme.Equals("file".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            throw CreateException(
                options,
                XmlCatalogFailureKind.NetworkSchemeProhibited,
                $"URI scheme '{scheme.ToString()}' is prohibited by catalog security policy.",
                $"URI scheme '{scheme.ToString()}' in '{targetUri}' is prohibited by catalog security policy.");
        }

        // Only file:///path or file://localhost/path are permitted.
        ReadOnlySpan<char> afterScheme = span[(scheme.Length + 1)..];
        if (afterScheme.StartsWith("//".AsSpan(), StringComparison.Ordinal))
        {
            ReadOnlySpan<char> afterSlashes = afterScheme[2..];
            if (afterSlashes.StartsWith("localhost/".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                afterSlashes = afterSlashes["localhost".Length..];
            }
            else if (!afterSlashes.StartsWith("/".AsSpan(), StringComparison.Ordinal))
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.UncPathProhibited,
                    "Remote file:// authority is prohibited.",
                    $"Remote file:// authority in '{targetUri}' is prohibited.");
            }

            string decoded = PercentDecode(afterSlashes, options);
            if (OperatingSystem.IsWindows() && decoded.Length >= 3 && decoded[0] == '/' &&
                char.IsAsciiLetter(decoded[1]) && decoded[2] == ':')
            {
                return decoded[1..];
            }

            return decoded;
        }

        return PercentDecode(afterScheme, options);
    }

    private static string PercentDecode(ReadOnlySpan<char> input, XmlCatalogOptions options)
    {
        if (!input.Contains('%'))
            return input.ToString();

        var bytes = new List<byte>(input.Length);
        Span<byte> tmp = stackalloc byte[4];
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '%')
            {
                if (i + 2 >= input.Length || !XmlCatalogIdentifier.TryParseHexByte(input[i + 1], input[i + 2], out byte b))
                {
                    throw CreateException(
                        options,
                        XmlCatalogFailureKind.InvalidUri,
                        "Malformed percent-encoding in catalog target URI.",
                        $"Malformed percent-encoding in catalog target URI '{input.ToString()}'.");
                }

                bytes.Add(b);
                i += 2;
            }
            else if (c < 0x80)
            {
                bytes.Add((byte)c);
            }
            else
            {
                int n = Encoding.UTF8.GetBytes(input.Slice(i, 1), tmp);
                for (int j = 0; j < n; j++)
                    bytes.Add(tmp[j]);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string NormalizeAbsoluteSeparators(string path) =>
        path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    private static bool IsWithinRoot(string candidatePath, string canonicalRootWithSep, string rootNoSep) =>
        candidatePath.StartsWith(canonicalRootWithSep, s_pathComparison) ||
        string.Equals(candidatePath, rootNoSep, s_pathComparison);

    private static string WalkAndVerifySegments(
        string rootNoSep,
        string canonicalRootWithSep,
        string relativePath,
        XmlCatalogOptions options)
    {
        int symlinkHops = 0;
        return WalkAndVerifySegmentsInternal(rootNoSep, canonicalRootWithSep, relativePath, ref symlinkHops, options);
    }

    private static string ResolveSegmentSymlinks(
        string path,
        string rootNoSep,
        string canonicalRootWithSep,
        ref int symlinkHops,
        XmlCatalogOptions options)
    {
        string current = path;
        while (true)
        {
            string? linkTarget = TryGetLinkTarget(current);
            if (linkTarget is null)
                return current;

            if (++symlinkHops > MaxSymlinkHops)
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Too many symbolic link redirects encountered while resolving catalog target.",
                    $"Too many symbolic link redirects encountered at '{current}'.");
            }

            string parentDir = Path.GetDirectoryName(current) ?? rootNoSep;
            string combined = Path.IsPathRooted(linkTarget)
                ? linkTarget
                : Path.Combine(parentDir, linkTarget);
            string resolved = Path.GetFullPath(combined);

            if (IsUncPath(resolved.AsSpan()))
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.UncPathProhibited,
                    "Symbolic link target uses a prohibited UNC path.",
                    $"Symbolic link target '{resolved}' uses a prohibited UNC path.");
            }

            if (!IsWithinRoot(resolved, canonicalRootWithSep, rootNoSep))
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Access denied: symbolic link target escapes the allowlisted catalog root directory.",
                    $"Access denied: symlink '{current}' resolves to '{resolved}' outside root '{rootNoSep}'.");
            }

            // If the symlink points to another subpath inside root that itself traverses a symlink,
            // walk every segment of the new target so intermediate symlink escapes cannot hide.
            if (resolved.Length > canonicalRootWithSep.Length)
            {
                string nextRelative = resolved[canonicalRootWithSep.Length..];
                if (nextRelative.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    nextRelative.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                {
                    return WalkAndVerifySegmentsInternal(rootNoSep, canonicalRootWithSep, nextRelative, ref symlinkHops, options);
                }
            }

            current = resolved;
        }
    }

    private static string WalkAndVerifySegmentsInternal(
        string rootNoSep,
        string canonicalRootWithSep,
        string relativePath,
        ref int symlinkHops,
        XmlCatalogOptions options)
    {
        ReadOnlySpan<char> span = relativePath.AsSpan();
        string current = rootNoSep;
        int pos = 0;

        while (pos < span.Length)
        {
            int sepOffset = span[pos..].IndexOfAny('/', '\\');
            ReadOnlySpan<char> segment;
            if (sepOffset < 0)
            {
                segment = span[pos..];
                pos = span.Length;
            }
            else
            {
                segment = span.Slice(pos, sepOffset);
                pos += sepOffset + 1;
            }

            if (segment.IsEmpty || (segment.Length == 1 && segment[0] == '.'))
                continue;

            if (segment.Length == 2 && segment[0] == '.' && segment[1] == '.')
            {
                if (string.Equals(current, rootNoSep, s_pathComparison))
                {
                    throw CreateException(
                        options,
                        XmlCatalogFailureKind.PathTraversal,
                        "Access denied: path traversal outside the allowlisted catalog root directory is prohibited.",
                        $"Access denied: path traversal '{relativePath}' escapes root '{rootNoSep}'.");
                }

                string? parent = Path.GetDirectoryName(current);
                if (parent is null || !IsWithinRoot(parent, canonicalRootWithSep, rootNoSep))
                {
                    throw CreateException(
                        options,
                        XmlCatalogFailureKind.PathTraversal,
                        "Access denied: path traversal outside the allowlisted catalog root directory is prohibited.",
                        $"Access denied: path traversal '{relativePath}' escapes root '{rootNoSep}'.");
                }

                current = parent;
                continue;
            }

            string candidate = Path.Join(current, segment);
            current = ResolveSegmentSymlinks(candidate, rootNoSep, canonicalRootWithSep, ref symlinkHops, options);
        }

        return current;
    }

    private static string ResolveRootSymlinks(string fullRoot, XmlCatalogOptions options)
    {
        string current = fullRoot;
        int hops = 0;
        while (true)
        {
            string? target = TryGetLinkTarget(current);
            if (target is null)
                return current;

            if (++hops > MaxSymlinkHops)
            {
                throw CreateException(
                    options,
                    XmlCatalogFailureKind.SymlinkEscape,
                    "Too many symbolic link redirects encountered while resolving catalog root directory.",
                    $"Too many symbolic link redirects encountered while resolving catalog root '{fullRoot}'.");
            }

            string parent = Path.GetDirectoryName(current) ?? current;
            string combined = Path.IsPathRooted(target) ? target : Path.Combine(parent, target);
            current = Path.GetFullPath(combined);
        }
    }

    private static string? TryGetLinkTarget(string path)
    {
        try
        {
            // FileInfo.LinkTarget uses lstat/readlink on POSIX and inspects reparse points on Windows
            // without following the symlink itself (including directories and dangling links).
            var info = new FileInfo(path);
            string? linkTarget = info.LinkTarget;
            if (linkTarget is not null)
                return linkTarget;

            var dirInfo = new DirectoryInfo(path);
            return dirInfo.LinkTarget;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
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

        if (!writer.TryReadFrom(stream))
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
}
