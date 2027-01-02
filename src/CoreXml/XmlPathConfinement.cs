using System.Buffers;

namespace CoreXml;

/// <summary>
/// Specifies how <see cref="XmlPathConfinement"/> handles symbolic links or reparse points
/// encountered on the confinement root directory or its ancestor segments.
/// </summary>
public enum XmlSymlinkRootPolicy
{
    /// <summary>
    /// Rejects the root directory when the root itself or any ancestor segment is a symbolic link or reparse point.
    /// </summary>
    Reject = 0,

    /// <summary>
    /// Resolves symbolic links on the root directory and its ancestors to a canonical real directory path
    /// (bounded by <see cref="XmlPathConfinement.MaxSymlinkHops"/>).
    /// </summary>
    ResolveCanonical = 1,
}

/// <summary>Classifies the outcome of a filesystem path confinement validation.</summary>
public enum XmlPathConfinementStatus
{
    /// <summary>The path passed all confinement checks.</summary>
    Ok = 0,

    /// <summary>The path was null, empty, or resolved to the root directory when a descendant was required.</summary>
    EmptyPath = 1,

    /// <summary>The path contained an ASCII control character (<c>&lt; 0x20</c> or <c>0x7F</c>).</summary>
    ControlCharacter = 2,

    /// <summary>The path used UNC or device syntax (<c>\\server\share</c> or <c>//server/share</c>).</summary>
    UncPath = 3,

    /// <summary>A <c>file://</c> URI specified a non-local remote authority.</summary>
    RemoteFileAuthority = 4,

    /// <summary>The path began with a disallowed RFC 3986 URI scheme.</summary>
    UriScheme = 5,

    /// <summary>The path began with a disallowed Windows drive prefix (for example <c>C:\</c>, <c>C:/</c>, or <c>C:</c>).</summary>
    DrivePrefix = 6,

    /// <summary>The path was absolute or rooted when only relative paths were permitted.</summary>
    AbsolutePath = 7,

    /// <summary>The path contained a prohibited percent-encoded separator, traversal sequence, control character, or disallowed <c>%</c>.</summary>
    PercentEncodedSeparatorOrControl = 8,

    /// <summary>The path contained malformed percent-encoding or invalid UTF-8 bytes after decoding.</summary>
    MalformedPercentEncoding = 9,

    /// <summary>The path contained a backslash (<c>\</c>) when backslashes were prohibited.</summary>
    BackslashProhibited = 10,

    /// <summary>The path contained a prohibited <c>..</c> segment, lexical <c>sym/../other</c> traversal, or escaped the root.</summary>
    ParentTraversal = 11,

    /// <summary>The resolved path escaped the confined root directory boundary.</summary>
    EscapesRoot = 12,

    /// <summary>A symbolic link (including a dangling symbolic link) was encountered or escaped the confined root.</summary>
    SymlinkDetected = 13,

    /// <summary>A non-symlink filesystem reparse point was encountered.</summary>
    ReparsePointDetected = 14,

    /// <summary>Symbolic link resolution encountered a loop or exceeded <see cref="XmlPathConfinement.MaxSymlinkHops"/>.</summary>
    SymlinkLoopOrLimitExceeded = 15,

    /// <summary>The requested root directory does not exist.</summary>
    RootNotFound = 16,

    /// <summary>The path contained a disallowed empty or <c>.</c> segment.</summary>
    InvalidSegment = 17,

    /// <summary>The raw or normalized path exceeded <see cref="XmlPathConfinementOptions.MaxPathLength"/>.</summary>
    PathTooLong = 18,

    /// <summary>The path contained a query (<c>?</c>) or fragment (<c>#</c>) delimiter when prohibited.</summary>
    QueryOrFragmentProhibited = 19,

    /// <summary>Access was denied while inspecting a filesystem entry.</summary>
    AccessDenied = 20,

    /// <summary>An I/O error occurred while inspecting a filesystem entry.</summary>
    IoError = 21,

    /// <summary>An enumerated directory or file vanished or could not be re-verified during traversal.</summary>
    VanishedEntry = 22,

    /// <summary>Directory traversal exceeded <see cref="XmlDirectoryWalkOptions.MaxDepth"/>.</summary>
    MaxDepthExceeded = 23,

    /// <summary>Directory traversal exceeded <see cref="XmlDirectoryWalkOptions.MaxEntries"/>.</summary>
    MaxEntriesExceeded = 24,
}

/// <summary>Policy for handling symbolic links, reparse points, or vanished entries during confined directory walks.</summary>
public enum XmlConfinedWalkPolicy
{
    /// <summary>Fail closed immediately and abort the walk.</summary>
    Reject = 0,

    /// <summary>Skip the offending entry and continue walking remaining entries.</summary>
    Skip = 1,
}

/// <summary>Options controlling <see cref="XmlPathConfinement.WalkConfinedFiles"/>. Defaults to fail-closed.</summary>
public readonly record struct XmlDirectoryWalkOptions
{
    /// <summary>Policy when a live symlink, dangling symlink, or non-symlink reparse point is encountered. Defaults to <see cref="XmlConfinedWalkPolicy.Reject"/>.</summary>
    public XmlConfinedWalkPolicy SymlinkPolicy { get; init; }

    /// <summary>Policy when an enumerated directory or file vanishes (TOCTOU) during traversal. Defaults to <see cref="XmlConfinedWalkPolicy.Reject"/>.</summary>
    public XmlConfinedWalkPolicy VanishedEntryPolicy { get; init; }

    /// <summary>Maximum directory nesting depth beneath root (<c>0</c> = no depth limit; root children are at depth <c>0</c>). Negative values throw <see cref="ArgumentOutOfRangeException"/>.</summary>
    public int MaxDepth { get; init; }

    /// <summary>Maximum number of yielded file entries (<c>0</c> = no limit). Negative values throw <see cref="ArgumentOutOfRangeException"/>.</summary>
    public int MaxEntries { get; init; }

    /// <summary>Optional observer callback invoked immediately before re-verifying and enumerating each queued subdirectory.</summary>
    public Action<DirectoryInfo>? OnDirectoryEntering { get; init; }

    /// <summary>Optional observer callback invoked immediately before inspecting each enumerated filesystem entry.</summary>
    public Action<FileSystemInfo>? OnEntryInspecting { get; init; }
}

/// <summary>Describes a verified file entry yielded by <see cref="XmlPathConfinement.WalkConfinedFiles"/>.</summary>
/// <param name="FullPath">The verified canonical full filesystem path of the file.</param>
/// <param name="RelativePath">The normalized forward-slash relative path beneath the confinement root.</param>
/// <param name="FileInfo">The inspected <see cref="FileInfo"/> for the file.</param>
/// <param name="Depth">The zero-based directory nesting depth beneath the root (<c>0</c> for direct children of the root).</param>
public readonly record struct XmlConfinedFileEntry(
    string FullPath,
    string RelativePath,
    FileInfo FileInfo,
    int Depth);

/// <summary>
/// Options controlling <see cref="XmlPathConfinement.ResolvePath"/>.
/// The default value is fail-closed: it rejects descendant symlinks, <c>file:</c> URIs,
/// absolute paths, parent traversal, backslashes, dot segments, empty segments,
/// query/fragment delimiters, and encoded separators/traversal/controls.
/// </summary>
public readonly record struct XmlPathConfinementOptions
{
    /// <summary>Gets or sets a value indicating whether descendant symbolic links inside the root may be followed (up to <see cref="XmlPathConfinement.MaxSymlinkHops"/>) provided they remain confined within the root.</summary>
    public bool AllowDescendantSymlinks { get; init; }

    /// <summary>Gets or sets a value indicating whether local <c>file:///</c> or <c>file://localhost/</c> URIs are accepted and unwrapped.</summary>
    public bool AllowFileUri { get; init; }

    /// <summary>Gets or sets a value indicating whether absolute paths that stay strictly within the confined root are accepted.</summary>
    public bool AllowAbsolutePathsWithinRoot { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>..</c> segments that do not escape the root or follow a symlink segment are allowed.</summary>
    public bool AllowParentTraversalWithinRoot { get; init; }

    /// <summary>Gets or sets a value indicating whether backslashes (<c>\</c>) are accepted and normalized to the platform directory separator.</summary>
    public bool AllowBackslashes { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>.</c> segments are accepted and collapsed.</summary>
    public bool AllowDotSegments { get; init; }

    /// <summary>Gets or sets a value indicating whether empty segments (such as <c>a//b</c> or trailing <c>/</c>) are ignored.</summary>
    public bool AllowEmptySegments { get; init; }

    /// <summary>Gets or sets a value indicating whether <c>?</c> and <c>#</c> characters are permitted.</summary>
    public bool AllowQueryAndFragment { get; init; }

    /// <summary>Gets or sets a value indicating whether colons (<c>:</c>) inside non-scheme path segments are rejected.</summary>
    public bool RejectColonInSegments { get; init; }

    /// <summary>Gets or sets how percent-encoded sequences are handled.</summary>
    public XmlPercentEncodingPolicy PercentEncodingPolicy { get; init; }

    /// <summary>Gets or sets the maximum allowed raw path length in UTF-16 code units, or <c>0</c> for no limit.</summary>
    public int MaxPathLength { get; init; }
}

/// <summary>Non-throwing result returned by <see cref="XmlPathConfinement"/> operations.</summary>
/// <param name="Status">The validation outcome.</param>
/// <param name="CanonicalPath">The verified canonical filesystem path when <see cref="IsValid"/> is <see langword="true"/>.</param>
/// <param name="RelativePath">The normalized forward-slash relative path beneath the root when produced.</param>
/// <param name="OffendingSegment">The single segment name associated with a failure when available (never a full host path).</param>
public readonly record struct XmlPathConfinementResult(
    XmlPathConfinementStatus Status,
    string? CanonicalPath = null,
    string? RelativePath = null,
    string? OffendingSegment = null)
{
    /// <summary>Gets a value indicating whether the check succeeded.</summary>
    public bool IsValid => Status == XmlPathConfinementStatus.Ok;
}

/// <summary>
/// Shared fail-closed filesystem path confinement primitive enforcing canonical root boundaries,
/// full ancestor symlink/reparse inspection (including dangling links), symlink hop bounds,
/// and strict lexical validation.
/// </summary>
public static class XmlPathConfinement
{
    /// <summary>Maximum number of symbolic link redirects allowed during path or root canonicalization.</summary>
    public const int MaxSymlinkHops = 40;

    private static readonly SearchValues<char> s_uriDelimiters = SearchValues.Create("/\\?#");

    private static readonly StringComparison s_pathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> contains any ASCII control character (<c>&lt; 0x20</c> or <c>0x7F</c>).</summary>
    public static bool HasControlCharacters(ReadOnlySpan<char> value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 || c == 0x7F)
                return true;
        }

        return false;
    }

    internal static bool IsUncPrefix(ReadOnlySpan<char> value) =>
        value.StartsWith("\\\\".AsSpan(), StringComparison.Ordinal) ||
        value.StartsWith("//".AsSpan(), StringComparison.Ordinal);

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> uses UNC syntax (<c>\\</c> or <c>//</c>) or a non-local <c>file://</c> authority.</summary>
    public static bool IsUncOrRemotePath(ReadOnlySpan<char> value)
    {
        if (IsUncPrefix(value))
        {
            return true;
        }

        if (value.StartsWith("file://".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> after = value["file://".Length..];
            if (after.StartsWith("localhost/".AsSpan(), StringComparison.OrdinalIgnoreCase))
                after = after["localhost".Length..];

            if (after.IsEmpty || after[0] != '/')
                return true;

            if (after.StartsWith("//".AsSpan(), StringComparison.Ordinal) ||
                after.StartsWith("/\\".AsSpan(), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="value"/> starts with a single ASCII letter followed by <c>:</c> (such as <c>C:\</c>, <c>C:/</c>, or <c>C:foo</c>).</summary>
    public static bool IsWindowsDrivePrefix(ReadOnlySpan<char> value) =>
        value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';

    /// <summary>
    /// Attempts to extract an RFC 3986 §3.1 URI scheme prefix from <paramref name="value"/>.
    /// Single-letter Windows drive prefixes (<c>C:\</c>, <c>C:/</c>) are excluded.
    /// </summary>
    public static bool TryGetUriScheme(ReadOnlySpan<char> value, out ReadOnlySpan<char> scheme)
    {
        scheme = default;
        if (value.Length < 2 || !char.IsAsciiLetter(value[0]))
            return false;

        int colon = value.IndexOf(':');
        if (colon <= 0)
            return false;

        int delimiter = value.IndexOfAny(s_uriDelimiters);
        if (delimiter >= 0 && delimiter < colon)
            return false;

        if (colon == 1 && colon + 1 < value.Length && value[colon + 1] is '\\' or '/')
            return false;

        for (int i = 1; i < colon; i++)
        {
            char c = value[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }

        scheme = value[..colon];
        return true;
    }

    /// <summary>Returns <see langword="true"/> if <paramref name="candidatePath"/> equals or lies strictly within <paramref name="canonicalRoot"/> on a segment boundary.</summary>
    public static bool IsWithinRoot(string candidatePath, string canonicalRoot)
    {
        ArgumentNullException.ThrowIfNull(candidatePath);
        ArgumentNullException.ThrowIfNull(canonicalRoot);

        string rootNoSep = TrimTrailingSeparator(canonicalRoot);
        string rootWithSep = EnsureTrailingSeparator(rootNoSep);
        return candidatePath.StartsWith(rootWithSep, s_pathComparison) ||
               string.Equals(candidatePath, rootNoSep, s_pathComparison);
    }

    /// <summary>
    /// Inspects a single filesystem path without following symlinks and without gating on <see cref="FileSystemInfo.Exists"/>,
    /// detecting live and dangling symbolic links as well as non-symlink reparse points.
    /// Returns <see cref="XmlPathConfinementStatus.Ok"/> when the path does not exist and is not a dangling symlink;
    /// callers walking already-enumerated directory entries that require fail-closed vanished-entry detection must verify existence separately.
    /// </summary>
    public static XmlPathConfinementResult InspectEntryNoFollow(string path)
    {
        if (string.IsNullOrEmpty(path))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (HasControlCharacters(path.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter);

        return InspectPathNoFollowCore(path, segmentName: null);
    }

    /// <summary>
    /// Inspects a <see cref="FileSystemInfo"/> instance directly without following symlinks and without gating on <see cref="FileSystemInfo.Exists"/>.
    /// Returns <see cref="XmlPathConfinementStatus.Ok"/> when the entry does not exist and is not a dangling symlink;
    /// callers walking already-enumerated directory entries that require fail-closed vanished-entry detection must refresh and verify existence separately.
    /// </summary>
    public static XmlPathConfinementResult InspectEntryNoFollow(FileSystemInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        try
        {
            if (info.LinkTarget is not null)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: info.Name);

            FileAttributes attrs = info.Attributes;
            if (attrs != (FileAttributes)(-1) && attrs.HasFlag(FileAttributes.ReparsePoint))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.ReparsePointDetected, OffendingSegment: info.Name);

            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);
        }
        catch (FileNotFoundException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);
        }
        catch (DirectoryNotFoundException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);
        }
        catch (UnauthorizedAccessException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.AccessDenied, OffendingSegment: info.Name);
        }
        catch (IOException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.IoError, OffendingSegment: info.Name);
        }
    }

    /// <summary>
    /// Validates and canonicalizes a confinement root directory according to <paramref name="rootSymlinkPolicy"/>.
    /// </summary>
    /// <param name="rootDirectory">The candidate root directory path.</param>
    /// <param name="rootSymlinkPolicy">Whether symlinks on the root or its ancestors are rejected or resolved canonically.</param>
    /// <param name="requireExists">When <see langword="true"/>, fails with <see cref="XmlPathConfinementStatus.RootNotFound"/> if the directory does not exist.</param>
    public static XmlPathConfinementResult CanonicalizeRoot(
        string rootDirectory,
        XmlSymlinkRootPolicy rootSymlinkPolicy = XmlSymlinkRootPolicy.Reject,
        bool requireExists = true)
    {
        if (string.IsNullOrEmpty(rootDirectory))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (HasControlCharacters(rootDirectory.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter);

        if (IsUncOrRemotePath(rootDirectory.AsSpan()))
            return new XmlPathConfinementResult(ClassifyUncOrRemote(rootDirectory.AsSpan()));

        if (rootSymlinkPolicy == XmlSymlinkRootPolicy.Reject)
        {
            XmlPathConfinementResult lexCheck = ValidateAbsolutePath(
                rootDirectory,
                XmlSymlinkRootPolicy.Reject,
                rejectParentTraversal: false);
            if (!lexCheck.IsValid)
                return lexCheck;

            string trimmed = lexCheck.CanonicalPath!;
            if (requireExists && !Directory.Exists(trimmed))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.RootNotFound);

            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, trimmed);
        }

        string fullRoot = Path.GetFullPath(rootDirectory);
        if (IsUncOrRemotePath(fullRoot.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath);

        XmlPathConfinementResult resolved = ResolveCanonicalPath(fullRoot, out bool resolvedTerminalSymlink);
        if (!resolved.IsValid)
            return resolved;

        string canonical = TrimTrailingSeparator(resolved.CanonicalPath!);
        if (resolvedTerminalSymlink && !Directory.Exists(canonical))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected);

        if (requireExists && !Directory.Exists(canonical))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.RootNotFound);

        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, canonical);
    }

    /// <summary>
    /// Validates an absolute or relative host filesystem path lexically before normalization and inspects
    /// every ancestor segment for symbolic links or reparse points according to <paramref name="rootSymlinkPolicy"/>.
    /// </summary>
    public static XmlPathConfinementResult ValidateAbsolutePath(
        string path,
        XmlSymlinkRootPolicy rootSymlinkPolicy = XmlSymlinkRootPolicy.Reject,
        bool rejectParentTraversal = true)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (HasControlCharacters(path.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter);

        if (IsUncOrRemotePath(path.AsSpan()))
            return new XmlPathConfinementResult(ClassifyUncOrRemote(path.AsSpan()));

        // Inspect raw lexical segments BEFORE Path.GetFullPath can collapse "sym/../other".
        bool isRooted = Path.IsPathRooted(path);
        string[] rawSegments = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        string prefix = string.Empty;
        if (isRooted && path.Length > 0 && path[0] is '/' or '\\')
        {
            prefix = Path.DirectorySeparatorChar.ToString();
        }
        else if (!isRooted)
        {
            string cwd = Path.GetFullPath(".");
            if (rootSymlinkPolicy == XmlSymlinkRootPolicy.Reject)
            {
                XmlPathConfinementResult cwdCheck = CheckAncestorsNoFollow(cwd);
                if (!cwdCheck.IsValid)
                    return cwdCheck;
            }

            prefix = cwd;
        }

        bool sawSymlink = false;
        for (int i = 0; i < rawSegments.Length; i++)
        {
            string seg = rawSegments[i];
            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                if (rejectParentTraversal || sawSymlink)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.ParentTraversal, OffendingSegment: seg);

                string? parent = Path.GetDirectoryName(prefix);
                if (parent is not null)
                    prefix = parent;
                continue;
            }

            if (string.Equals(seg, ".", StringComparison.Ordinal))
                continue;

            if (i == 0 && isRooted && seg.Length == 2 && char.IsAsciiLetter(seg[0]) && seg[1] == ':')
            {
                prefix = seg + Path.DirectorySeparatorChar;
                continue;
            }

            prefix = prefix.Length == 0
                ? seg
                : Path.Combine(prefix, seg);

            if (rootSymlinkPolicy == XmlSymlinkRootPolicy.Reject)
            {
                XmlPathConfinementResult check = InspectPathNoFollowCore(prefix, seg);
                if (!check.IsValid)
                    return check;
            }
            else
            {
                string? linkTarget = TryGetLinkTarget(prefix, out bool isNonLinkReparse, out XmlPathConfinementStatus targetErr);
                if (targetErr != XmlPathConfinementStatus.Ok)
                    return new XmlPathConfinementResult(targetErr, OffendingSegment: seg);

                if (isNonLinkReparse)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.ReparsePointDetected, OffendingSegment: seg);

                if (linkTarget is not null)
                    sawSymlink = true;
            }
        }

        string full = Path.GetFullPath(path);
        if (IsUncOrRemotePath(full.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath);

        if (rootSymlinkPolicy == XmlSymlinkRootPolicy.Reject)
        {
            XmlPathConfinementResult fullCheck = CheckAncestorsNoFollow(full);
            if (!fullCheck.IsValid)
                return fullCheck;

            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, TrimTrailingSeparator(full));
        }

        XmlPathConfinementResult resolved = ResolveCanonicalPath(full, out _);
        return resolved.IsValid
            ? new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, TrimTrailingSeparator(resolved.CanonicalPath!))
            : resolved;
    }

    /// <summary>
    /// Resolves and verifies <paramref name="path"/> strictly inside <paramref name="canonicalRoot"/>,
    /// enforcing lexical checks, percent-encoding rules, ancestor symlink/reparse inspection, and hop limits.
    /// </summary>
    public static XmlPathConfinementResult ResolvePath(
        string canonicalRoot,
        string path,
        XmlPathConfinementOptions options = default)
    {
        if (string.IsNullOrEmpty(canonicalRoot))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (string.IsNullOrEmpty(path))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (options.MaxPathLength > 0 && path.Length > options.MaxPathLength)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.PathTooLong);

        if (HasControlCharacters(path.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter);

        if (!options.AllowQueryAndFragment && path.AsSpan().IndexOfAny('?', '#') >= 0)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.QueryOrFragmentProhibited);

        if (IsUncPrefix(path.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath);

        string pathPart = path;
        bool unwrappedFileUri = false;
        if (IsWindowsDrivePrefix(pathPart.AsSpan()))
        {
            bool isAbsoluteDrive = pathPart.Length >= 3 && pathPart[2] is '\\' or '/';
            if (!isAbsoluteDrive || !options.AllowAbsolutePathsWithinRoot)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.DrivePrefix);
        }
        else if (TryGetUriScheme(pathPart.AsSpan(), out ReadOnlySpan<char> scheme))
        {
            if (!options.AllowFileUri || !scheme.Equals("file".AsSpan(), StringComparison.OrdinalIgnoreCase))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.UriScheme);

            if (IsUncOrRemotePath(pathPart.AsSpan()))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.RemoteFileAuthority);

            XmlVirtualPathStatus unwrapStatus = TryUnwrapLocalFileUri(
                pathPart.AsSpan(),
                scheme.Length,
                allowWindowsDriveSlash: OperatingSystem.IsWindows() && options.AllowAbsolutePathsWithinRoot,
                options.PercentEncodingPolicy,
                out string? unwrapped);
            if (unwrapStatus != XmlVirtualPathStatus.Ok)
                return new XmlPathConfinementResult(MapVirtualStatus(unwrapStatus));

            pathPart = unwrapped!;
            unwrappedFileUri = true;
        }

        if (!unwrappedFileUri)
        {
            XmlVirtualPathStatus pctStatus = XmlVirtualPath.ValidateAndOptionallyDecodePercentEncoding(
                pathPart,
                options.PercentEncodingPolicy,
                out pathPart);
            if (pctStatus != XmlVirtualPathStatus.Ok)
                return new XmlPathConfinementResult(MapVirtualStatus(pctStatus));
        }

        if (unwrappedFileUri || options.PercentEncodingPolicy == XmlPercentEncodingPolicy.DecodeAndValidate)
        {
            if (HasControlCharacters(pathPart.AsSpan()))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter);

            if (IsUncPrefix(pathPart.AsSpan()))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath);

            if (IsWindowsDrivePrefix(pathPart.AsSpan()))
            {
                bool isAbsoluteDrive = pathPart.Length >= 3 && pathPart[2] is '\\' or '/';
                if (!isAbsoluteDrive || !options.AllowAbsolutePathsWithinRoot)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.DrivePrefix);
            }

            if (TryGetUriScheme(pathPart.AsSpan(), out _))
            {
                if (options.AllowFileUri && IsUncOrRemotePath(pathPart.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.RemoteFileAuthority);

                return new XmlPathConfinementResult(XmlPathConfinementStatus.UriScheme);
            }
        }

        if (!options.AllowBackslashes && pathPart.Contains('\\', StringComparison.Ordinal))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.BackslashProhibited);

        string rootNoSep = TrimTrailingSeparator(canonicalRoot);
        string rootWithSep = EnsureTrailingSeparator(rootNoSep);

        string relativeToRoot;
        if (pathPart.Length == 0)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (Path.IsPathRooted(pathPart) || pathPart[0] == '/' || (options.AllowBackslashes && pathPart[0] == '\\'))
        {
            if (!options.AllowAbsolutePathsWithinRoot)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.AbsolutePath);

            string normalizedInput = options.AllowBackslashes
                ? pathPart.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)
                : pathPart;

            if (IsWithinRootWithValues(normalizedInput, rootWithSep, rootNoSep))
            {
                relativeToRoot = normalizedInput.Length <= rootNoSep.Length
                    ? string.Empty
                    : normalizedInput[rootWithSep.Length..];
            }
            else
            {
                return WalkAbsoluteAndVerifyWithinRoot(rootNoSep, rootWithSep, pathPart, options);
            }
        }
        else
        {
            relativeToRoot = pathPart;
        }

        return WalkAndVerifyRelative(rootNoSep, rootWithSep, relativeToRoot, options);
    }

    /// <summary>
    /// Iteratively walks files strictly confined beneath <paramref name="canonicalRoot"/>,
    /// inspecting every directory and file for live/dangling symbolic links, reparse points,
    /// vanished entries (TOCTOU), and boundary escapes without recursion.
    /// </summary>
    /// <param name="canonicalRoot">The already-canonicalized confinement root directory path.</param>
    /// <param name="onFile">Callback invoked for each verified file entry. Caller exceptions propagate untouched.</param>
    /// <param name="options">Traversal policies, bounds, and optional observer hooks. Defaults to fail-closed.</param>
    /// <param name="cancellationToken">Optional token to cancel the directory walk.</param>
    /// <returns>A confinement result with <see cref="XmlPathConfinementStatus.Ok"/> on completion or the failing status.</returns>
    public static XmlPathConfinementResult WalkConfinedFiles(
        string canonicalRoot,
        Action<XmlConfinedFileEntry> onFile,
        XmlDirectoryWalkOptions options = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onFile);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxDepth, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxEntries, nameof(options));

        if (string.IsNullOrEmpty(canonicalRoot))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (HasControlCharacters(canonicalRoot.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter);

        if (IsUncOrRemotePath(canonicalRoot.AsSpan()))
            return new XmlPathConfinementResult(ClassifyUncOrRemote(canonicalRoot.AsSpan()));

        string rootNoSep = TrimTrailingSeparator(canonicalRoot);
        string rootWithSep = EnsureTrailingSeparator(rootNoSep);
        var rootInfo = new DirectoryInfo(rootNoSep);

        // Always inspect root itself without following symlinks (detects dangling/live symlink roots).
        XmlPathConfinementResult rootInspect = InspectEntryNoFollow(rootInfo);
        if (!rootInspect.IsValid)
            return rootInspect;

        if (!rootInfo.Exists)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.RootNotFound);

        var pendingDirs = new Stack<(DirectoryInfo Dir, int Depth)>();
        pendingDirs.Push((rootInfo, 0));
        int fileCount = 0;

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (DirectoryInfo currentDir, int depth) = pendingDirs.Pop();

            if (options.MaxDepth > 0 && depth > options.MaxDepth)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.MaxDepthExceeded, OffendingSegment: currentDir.Name);

            if (!ReferenceEquals(currentDir, rootInfo))
            {
                options.OnDirectoryEntering?.Invoke(currentDir);
                XmlPathConfinementResult dirCheck = InspectAndRefreshEntry(currentDir);
                if (!dirCheck.IsValid)
                {
                    if (ShouldSkipWalkFailure(dirCheck.Status, options))
                        continue;
                    return dirCheck;
                }
            }

            IEnumerator<FileSystemInfo> enumerator;
            try
            {
                enumerator = currentDir.EnumerateFileSystemInfos().GetEnumerator();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (options.VanishedEntryPolicy == XmlConfinedWalkPolicy.Skip)
                    continue;
                return new XmlPathConfinementResult(XmlPathConfinementStatus.VanishedEntry, OffendingSegment: currentDir.Name);
            }
            catch (UnauthorizedAccessException)
            {
                return new XmlPathConfinementResult(XmlPathConfinementStatus.AccessDenied, OffendingSegment: currentDir.Name);
            }
            catch (IOException)
            {
                return new XmlPathConfinementResult(XmlPathConfinementStatus.IoError, OffendingSegment: currentDir.Name);
            }

            using (enumerator)
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileSystemInfo fsi;
                    try
                    {
                        if (!enumerator.MoveNext())
                            break;
                        fsi = enumerator.Current;
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        if (options.VanishedEntryPolicy == XmlConfinedWalkPolicy.Skip)
                            break;
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.VanishedEntry, OffendingSegment: currentDir.Name);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.AccessDenied, OffendingSegment: currentDir.Name);
                    }
                    catch (IOException)
                    {
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.IoError, OffendingSegment: currentDir.Name);
                    }

                    options.OnEntryInspecting?.Invoke(fsi);

                    XmlPathConfinementResult entryCheck = InspectAndRefreshEntry(fsi);
                    if (!entryCheck.IsValid)
                    {
                        if (ShouldSkipWalkFailure(entryCheck.Status, options))
                            continue;
                        return entryCheck;
                    }

                    string canonicalItem = Path.GetFullPath(fsi.FullName);
                    if (!canonicalItem.StartsWith(rootWithSep, s_pathComparison))
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.EscapesRoot, OffendingSegment: fsi.Name);

                    if (fsi is DirectoryInfo subDir)
                    {
                        if (options.MaxDepth > 0 && depth + 1 > options.MaxDepth)
                            return new XmlPathConfinementResult(XmlPathConfinementStatus.MaxDepthExceeded, OffendingSegment: subDir.Name);

                        pendingDirs.Push((subDir, depth + 1));
                        continue;
                    }

                    if (fsi is FileInfo file)
                    {
                        fileCount++;
                        if (options.MaxEntries > 0 && fileCount > options.MaxEntries)
                            return new XmlPathConfinementResult(XmlPathConfinementStatus.MaxEntriesExceeded, OffendingSegment: file.Name);

                        string rel = canonicalItem[rootWithSep.Length..];
                        if (Path.DirectorySeparatorChar != '/')
                            rel = rel.Replace('\\', '/');

                        onFile(new XmlConfinedFileEntry(canonicalItem, rel, file, depth));
                    }
                }
            }
        }

        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, rootNoSep);
    }

    private static XmlPathConfinementResult InspectAndRefreshEntry(FileSystemInfo info)
    {
        // Inspect LinkTarget / ReparsePoint BEFORE Refresh/Exists so dangling symlinks always report SymlinkDetected.
        XmlPathConfinementResult preCheck = InspectEntryNoFollow(info);
        if (!preCheck.IsValid)
            return preCheck;

        try
        {
            info.Refresh();
            XmlPathConfinementResult postCheck = InspectEntryNoFollow(info);
            if (!postCheck.IsValid)
                return postCheck;

            if (!info.Exists || info.Attributes == (FileAttributes)(-1))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.VanishedEntry, OffendingSegment: info.Name);

            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.VanishedEntry, OffendingSegment: info.Name);
        }
        catch (UnauthorizedAccessException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.AccessDenied, OffendingSegment: info.Name);
        }
        catch (IOException)
        {
            return new XmlPathConfinementResult(XmlPathConfinementStatus.IoError, OffendingSegment: info.Name);
        }
    }

    private static bool ShouldSkipWalkFailure(XmlPathConfinementStatus status, XmlDirectoryWalkOptions options) =>
        status switch
        {
            XmlPathConfinementStatus.SymlinkDetected or XmlPathConfinementStatus.ReparsePointDetected =>
                options.SymlinkPolicy == XmlConfinedWalkPolicy.Skip,
            XmlPathConfinementStatus.VanishedEntry =>
                options.VanishedEntryPolicy == XmlConfinedWalkPolicy.Skip,
            _ => false,
        };

    internal static XmlVirtualPathStatus TryUnwrapLocalFileUri(
        ReadOnlySpan<char> uri,
        int schemeLength,
        bool allowWindowsDriveSlash,
        XmlPercentEncodingPolicy percentPolicy,
        out string? unwrapped)
    {
        unwrapped = null;
        ReadOnlySpan<char> afterScheme = uri[(schemeLength + 1)..];
        ReadOnlySpan<char> rawPath;
        if (afterScheme.StartsWith("//".AsSpan(), StringComparison.Ordinal))
        {
            ReadOnlySpan<char> afterSlashes = afterScheme[2..];
            if (afterSlashes.StartsWith("localhost/".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                rawPath = afterSlashes["localhost".Length..];
            }
            else if (afterSlashes.StartsWith("/".AsSpan(), StringComparison.Ordinal))
            {
                rawPath = afterSlashes;
            }
            else
            {
                return XmlVirtualPathStatus.UncPath;
            }
        }
        else
        {
            rawPath = afterScheme;
        }

        XmlPercentEncodingPolicy effectivePolicy = percentPolicy == XmlPercentEncodingPolicy.RejectAll
            ? XmlPercentEncodingPolicy.RejectAll
            : XmlPercentEncodingPolicy.DecodeAndValidate;

        XmlVirtualPathStatus pctStatus = XmlVirtualPath.ValidateAndOptionallyDecodePercentEncoding(
            rawPath.ToString(),
            effectivePolicy,
            out string decoded);
        if (pctStatus != XmlVirtualPathStatus.Ok)
            return pctStatus;

        if (allowWindowsDriveSlash && decoded.Length >= 3 && decoded[0] == '/' &&
            char.IsAsciiLetter(decoded[1]) && decoded[2] == ':')
        {
            unwrapped = decoded[1..];
            return XmlVirtualPathStatus.Ok;
        }

        unwrapped = decoded;
        return XmlVirtualPathStatus.Ok;
    }

    private static XmlPathConfinementResult WalkAndVerifyRelative(
        string rootNoSep,
        string rootWithSep,
        string relativePath,
        XmlPathConfinementOptions options)
    {
        if (relativePath.Length == 0)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        var pending = new Stack<(string Segment, bool FromSymlink)>();
        PushSegmentsReversed(pending, relativePath, options.AllowBackslashes, fromSymlink: false, out bool invalidEmpty);
        if (invalidEmpty && !options.AllowEmptySegments)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.InvalidSegment);

        string current = rootNoSep;
        int symlinkHops = 0;
        bool sawUserSymlink = false;

        while (pending.Count > 0)
        {
            (string seg, bool fromSymlink) = pending.Pop();
            if (seg.Length == 0)
            {
                if (!options.AllowEmptySegments)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.InvalidSegment);
                continue;
            }

            if (string.Equals(seg, ".", StringComparison.Ordinal))
            {
                if (!options.AllowDotSegments)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.InvalidSegment, OffendingSegment: seg);
                continue;
            }

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                if (fromSymlink)
                {
                    if (string.Equals(current, rootNoSep, s_pathComparison))
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: seg);
                }
                else
                {
                    if (!options.AllowParentTraversalWithinRoot || sawUserSymlink)
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.ParentTraversal, OffendingSegment: seg);

                    if (string.Equals(current, rootNoSep, s_pathComparison))
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.ParentTraversal, OffendingSegment: seg);
                }

                string? parent = Path.GetDirectoryName(current);
                if (parent is null || !IsWithinRootWithValues(parent, rootWithSep, rootNoSep))
                {
                    return new XmlPathConfinementResult(
                        fromSymlink ? XmlPathConfinementStatus.SymlinkDetected : XmlPathConfinementStatus.ParentTraversal,
                        OffendingSegment: seg);
                }

                current = parent;
                continue;
            }

            if (options.RejectColonInSegments && seg.Contains(':', StringComparison.Ordinal))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.DrivePrefix, OffendingSegment: seg);

            string candidate = Path.Join(current, seg);
            if (!options.AllowDescendantSymlinks)
            {
                XmlPathConfinementResult check = InspectPathNoFollowCore(candidate, seg);
                if (!check.IsValid)
                    return check;

                current = candidate;
                continue;
            }

            string? linkTarget = TryGetLinkTarget(candidate, out bool isNonLinkReparse, out XmlPathConfinementStatus inspectError);
            if (inspectError != XmlPathConfinementStatus.Ok)
                return new XmlPathConfinementResult(inspectError, OffendingSegment: seg);

            if (linkTarget is not null)
            {
                if (!fromSymlink)
                    sawUserSymlink = true;

                if (++symlinkHops > MaxSymlinkHops)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded, OffendingSegment: seg);

                if (HasControlCharacters(linkTarget.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter, OffendingSegment: seg);

                if (IsUncOrRemotePath(linkTarget.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath, OffendingSegment: seg);

                if (Path.IsPathRooted(linkTarget))
                {
                    string normalizedTarget = linkTarget.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                    if (!IsWithinRootWithValues(normalizedTarget, rootWithSep, rootNoSep))
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: seg);

                    string targetRel = normalizedTarget.Length <= rootNoSep.Length
                        ? string.Empty
                        : normalizedTarget[rootWithSep.Length..];
                    current = rootNoSep;
                    PushSegmentsReversed(pending, targetRel, allowBackslashes: true, fromSymlink: true, out _);
                }
                else
                {
                    // Keep current at the symlink's parent directory and expand raw target segments
                    // so chained symlinks and '..' inside the target are inspected step-by-step.
                    PushSegmentsReversed(pending, linkTarget, allowBackslashes: true, fromSymlink: true, out _);
                }

                continue;
            }

            if (isNonLinkReparse)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.ReparsePointDetected, OffendingSegment: seg);

            current = candidate;
        }

        string verified = Path.GetFullPath(current);
        if (string.Equals(verified, rootNoSep, s_pathComparison))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (!verified.StartsWith(rootWithSep, s_pathComparison))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EscapesRoot);

        string rel = verified[rootWithSep.Length..];
        string normalizedRel = Path.DirectorySeparatorChar == '/' ? rel : rel.Replace('\\', '/');
        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, verified, normalizedRel);
    }

    private static void PushSegmentsReversed(
        Stack<(string Segment, bool FromSymlink)> stack,
        string path,
        bool allowBackslashes,
        bool fromSymlink,
        out bool hadEmptySegment)
    {
        hadEmptySegment = false;
        if (path.Length == 0)
        {
            hadEmptySegment = true;
            return;
        }

        ReadOnlySpan<char> span = path.AsSpan();
        int end = span.Length;
        while (end > 0)
        {
            int sep = allowBackslashes
                ? span[..end].LastIndexOfAny('/', '\\')
                : span[..end].LastIndexOf('/');

            ReadOnlySpan<char> seg;
            if (sep < 0)
            {
                seg = span[..end];
                end = 0;
            }
            else
            {
                seg = span[(sep + 1)..end];
                end = sep;
                if (seg.IsEmpty)
                {
                    hadEmptySegment = true;
                    continue;
                }

                if (end == 0)
                    hadEmptySegment = true;
            }

            if (seg.IsEmpty)
            {
                hadEmptySegment = true;
                continue;
            }

            stack.Push((seg.ToString(), fromSymlink));
        }
    }

    private static XmlPathConfinementResult WalkAbsoluteAndVerifyWithinRoot(
        string rootNoSep,
        string rootWithSep,
        string absolutePath,
        XmlPathConfinementOptions options)
    {
        string osRoot = Path.GetPathRoot(absolutePath) ?? string.Empty;
        if (osRoot.Length == 0)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.AbsolutePath);

        var pending = new Stack<(string Segment, bool FromSymlink)>();
        PushSegmentsReversed(pending, absolutePath[osRoot.Length..], options.AllowBackslashes, fromSymlink: false, out bool hadEmptySegment);
        if (hadEmptySegment && !options.AllowEmptySegments)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.InvalidSegment);

        string current = osRoot;
        int symlinkHops = 0;
        bool sawUserSymlink = false;

        while (pending.Count > 0)
        {
            (string seg, bool fromSymlink) = pending.Pop();
            if (seg.Length == 0)
            {
                if (!options.AllowEmptySegments)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.InvalidSegment);
                continue;
            }

            if (string.Equals(seg, ".", StringComparison.Ordinal))
            {
                if (!options.AllowDotSegments)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.InvalidSegment, OffendingSegment: seg);
                continue;
            }

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                if (!fromSymlink && (!options.AllowParentTraversalWithinRoot || sawUserSymlink))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.ParentTraversal, OffendingSegment: seg);

                string? parent = Path.GetDirectoryName(current);
                if (fromSymlink && IsWithinRootWithValues(current, rootWithSep, rootNoSep) &&
                    (parent is null || !IsWithinRootWithValues(parent, rootWithSep, rootNoSep)))
                {
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: seg);
                }

                current = parent ?? osRoot;
                continue;
            }

            bool insideRoot = IsWithinRootWithValues(current, rootWithSep, rootNoSep);
            if (insideRoot && options.RejectColonInSegments && seg.Contains(':', StringComparison.Ordinal))
                return new XmlPathConfinementResult(XmlPathConfinementStatus.DrivePrefix, OffendingSegment: seg);

            string candidate = Path.Join(current, seg);
            if (!options.AllowDescendantSymlinks)
            {
                XmlPathConfinementResult check = InspectPathNoFollowCore(candidate, seg);
                if (!check.IsValid)
                    return check;

                current = candidate;
                continue;
            }

            string? linkTarget = TryGetLinkTarget(candidate, out bool isNonLinkReparse, out XmlPathConfinementStatus inspectError);
            if (inspectError != XmlPathConfinementStatus.Ok)
                return new XmlPathConfinementResult(inspectError, OffendingSegment: seg);

            if (linkTarget is not null)
            {
                if (!fromSymlink)
                    sawUserSymlink = true;

                if (++symlinkHops > MaxSymlinkHops)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded, OffendingSegment: seg);

                if (HasControlCharacters(linkTarget.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter, OffendingSegment: seg);

                if (IsUncOrRemotePath(linkTarget.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath, OffendingSegment: seg);

                if (Path.IsPathRooted(linkTarget))
                {
                    string targetRoot = Path.GetPathRoot(linkTarget) ?? osRoot;
                    string normalizedTarget = linkTarget.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                    if (insideRoot && !IsWithinRootWithValues(normalizedTarget, rootWithSep, rootNoSep))
                        return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: seg);

                    current = targetRoot;
                    PushSegmentsReversed(pending, normalizedTarget[targetRoot.Length..], allowBackslashes: true, fromSymlink: true, out _);
                }
                else
                {
                    PushSegmentsReversed(pending, linkTarget, allowBackslashes: true, fromSymlink: true, out _);
                }

                continue;
            }

            if (isNonLinkReparse)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.ReparsePointDetected, OffendingSegment: seg);

            current = candidate;
        }

        string verified = Path.GetFullPath(current);
        if (string.Equals(verified, rootNoSep, s_pathComparison))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        if (!verified.StartsWith(rootWithSep, s_pathComparison))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EscapesRoot);

        string rel = verified[rootWithSep.Length..];
        string normalizedRel = Path.DirectorySeparatorChar == '/' ? rel : rel.Replace('\\', '/');
        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, verified, normalizedRel);
    }

    private static XmlPathConfinementResult ResolveCanonicalPath(string fullPath, out bool resolvedTerminalSymlink)
    {
        int symlinkHops = 0;
        resolvedTerminalSymlink = false;
        string osRoot = Path.GetPathRoot(fullPath) ?? string.Empty;
        if (osRoot.Length == 0)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.EmptyPath);

        string current = osRoot;
        var pending = new Stack<(string Segment, bool FromSymlink)>();
        PushSegmentsReversed(pending, fullPath[osRoot.Length..], allowBackslashes: true, fromSymlink: false, out _);

        while (pending.Count > 0)
        {
            (string seg, bool fromSymlink) = pending.Pop();
            if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal))
                continue;

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                current = Path.GetDirectoryName(current) ?? osRoot;
                continue;
            }

            string candidate = Path.Join(current, seg);
            string? target = TryGetLinkTarget(candidate, out bool isNonLinkReparse, out XmlPathConfinementStatus inspectError);
            if (inspectError != XmlPathConfinementStatus.Ok)
                return new XmlPathConfinementResult(inspectError, OffendingSegment: seg);

            if (target is not null)
            {
                if (++symlinkHops > MaxSymlinkHops)
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded, OffendingSegment: seg);

                if (HasControlCharacters(target.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.ControlCharacter, OffendingSegment: seg);

                if (IsUncOrRemotePath(target.AsSpan()))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath, OffendingSegment: seg);

                resolvedTerminalSymlink = true;
                if (Path.IsPathRooted(target))
                {
                    string targetRoot = Path.GetPathRoot(target) ?? osRoot;
                    current = targetRoot;
                    PushSegmentsReversed(pending, target[targetRoot.Length..], allowBackslashes: true, fromSymlink: true, out _);
                }
                else
                {
                    PushSegmentsReversed(pending, target, allowBackslashes: true, fromSymlink: true, out _);
                }

                continue;
            }

            if (isNonLinkReparse)
                return new XmlPathConfinementResult(XmlPathConfinementStatus.ReparsePointDetected, OffendingSegment: seg);

            current = candidate;

            // Detect dangling symlink ancestors when transitioning from a symlink expansion to a non-symlink child segment.
            if (fromSymlink)
            {
                if (pending.Count > 0 && !pending.Peek().FromSymlink && !Directory.Exists(current))
                    return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: seg);
            }
            else
            {
                resolvedTerminalSymlink = false;
            }
        }

        string canonical = Path.GetFullPath(current);
        if (IsUncOrRemotePath(canonical.AsSpan()))
            return new XmlPathConfinementResult(XmlPathConfinementStatus.UncPath);

        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok, canonical);
    }

    private static XmlPathConfinementResult CheckAncestorsNoFollow(string fullPath)
    {
        string osRoot = Path.GetPathRoot(fullPath) ?? string.Empty;
        if (osRoot.Length == 0 || fullPath.Length <= osRoot.Length)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);

        string[] segments = fullPath[osRoot.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        string current = osRoot;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            XmlPathConfinementResult check = InspectPathNoFollowCore(current, segments[i]);
            if (!check.IsValid)
                return check;
        }

        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);
    }

    private static XmlPathConfinementResult InspectPathNoFollowCore(string fullPath, string? segmentName)
    {
        string? linkTarget = TryGetLinkTarget(fullPath, out bool isNonLinkReparse, out XmlPathConfinementStatus inspectError);
        if (inspectError != XmlPathConfinementStatus.Ok)
            return new XmlPathConfinementResult(inspectError, OffendingSegment: segmentName);

        if (linkTarget is not null)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.SymlinkDetected, OffendingSegment: segmentName);

        if (isNonLinkReparse)
            return new XmlPathConfinementResult(XmlPathConfinementStatus.ReparsePointDetected, OffendingSegment: segmentName);

        return new XmlPathConfinementResult(XmlPathConfinementStatus.Ok);
    }

    private static string? TryGetLinkTarget(
        string fullPath,
        out bool isNonLinkReparse,
        out XmlPathConfinementStatus errorStatus)
    {
        isNonLinkReparse = false;
        errorStatus = XmlPathConfinementStatus.Ok;
        try
        {
            // FileInfo.LinkTarget uses lstat/readlink on POSIX and inspects reparse points on Windows
            // without following the link and without gating on Exists (catches dangling symlinks).
            var fileInfo = new FileInfo(fullPath);
            string? target = fileInfo.LinkTarget;
            if (target is not null)
                return target;

            var dirInfo = new DirectoryInfo(fullPath);
            target = dirInfo.LinkTarget;
            if (target is not null)
                return target;

            FileAttributes attrs = fileInfo.Attributes;
            if (attrs != (FileAttributes)(-1) && attrs.HasFlag(FileAttributes.ReparsePoint))
                isNonLinkReparse = true;

            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            errorStatus = XmlPathConfinementStatus.AccessDenied;
            return null;
        }
        catch (IOException)
        {
            errorStatus = XmlPathConfinementStatus.IoError;
            return null;
        }
    }

    private static XmlPathConfinementStatus ClassifyUncOrRemote(ReadOnlySpan<char> value) =>
        value.StartsWith("file://".AsSpan(), StringComparison.OrdinalIgnoreCase)
            ? XmlPathConfinementStatus.RemoteFileAuthority
            : XmlPathConfinementStatus.UncPath;

    private static XmlPathConfinementStatus MapVirtualStatus(XmlVirtualPathStatus status) => status switch
    {
        XmlVirtualPathStatus.Ok => XmlPathConfinementStatus.Ok,
        XmlVirtualPathStatus.EmptyPath => XmlPathConfinementStatus.EmptyPath,
        XmlVirtualPathStatus.ControlCharacter => XmlPathConfinementStatus.ControlCharacter,
        XmlVirtualPathStatus.UncPath => XmlPathConfinementStatus.UncPath,
        XmlVirtualPathStatus.UriScheme => XmlPathConfinementStatus.UriScheme,
        XmlVirtualPathStatus.DrivePrefix => XmlPathConfinementStatus.DrivePrefix,
        XmlVirtualPathStatus.AbsolutePath => XmlPathConfinementStatus.AbsolutePath,
        XmlVirtualPathStatus.BackslashProhibited => XmlPathConfinementStatus.BackslashProhibited,
        XmlVirtualPathStatus.PercentEncodedSeparatorOrControl => XmlPathConfinementStatus.PercentEncodedSeparatorOrControl,
        XmlVirtualPathStatus.MalformedPercentEncoding => XmlPathConfinementStatus.MalformedPercentEncoding,
        XmlVirtualPathStatus.ParentTraversal => XmlPathConfinementStatus.ParentTraversal,
        XmlVirtualPathStatus.EmptySegment or XmlVirtualPathStatus.DotSegmentProhibited => XmlPathConfinementStatus.InvalidSegment,
        XmlVirtualPathStatus.QueryProhibited or XmlVirtualPathStatus.FragmentProhibited => XmlPathConfinementStatus.QueryOrFragmentProhibited,
        XmlVirtualPathStatus.PathTooLong => XmlPathConfinementStatus.PathTooLong,
        _ => XmlPathConfinementStatus.InvalidSegment,
    };

    private static bool IsWithinRootWithValues(string candidatePath, string rootWithSep, string rootNoSep) =>
        candidatePath.StartsWith(rootWithSep, s_pathComparison) ||
        string.Equals(candidatePath, rootNoSep, s_pathComparison);

    private static string EnsureTrailingSeparator(string path) =>
        path.Length > 0 && path[^1] == Path.DirectorySeparatorChar
            ? path
            : string.Concat(path, Path.DirectorySeparatorChar);

    private static string TrimTrailingSeparator(string path)
    {
        if (path.Length <= 1)
            return path;

        string root = Path.GetPathRoot(path) ?? string.Empty;
        int len = path.Length;
        while (len > root.Length && (path[len - 1] == Path.DirectorySeparatorChar || path[len - 1] == Path.AltDirectorySeparatorChar))
            len--;

        return len == path.Length ? path : path[..len];
    }
}
