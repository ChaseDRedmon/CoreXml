using System.Globalization;

namespace System.Text.Xml.BuildTools;

/// <summary>
/// Categorizes why a build-system path failed <see cref="BuildPathContainmentPolicy"/> validation.
/// </summary>
public enum BuildPathViolationKind
{
    /// <summary>The path passed containment validation.</summary>
    None = 0,

    /// <summary>The path was null, empty, or whitespace.</summary>
    EmptyPath = 1,

    /// <summary>The path contained a NUL or ASCII control character.</summary>
    ControlCharacter = 2,

    /// <summary>The path contained a URI scheme prefix such as <c>file:</c> or <c>https:</c>.</summary>
    UriScheme = 3,

    /// <summary>The path was rooted or absolute.</summary>
    AbsoluteOrRootedPath = 4,

    /// <summary>The path used UNC or device-namespace syntax (<c>\\server\share</c> or <c>//server/share</c>).</summary>
    UncPath = 5,

    /// <summary>The path used Windows drive-relative syntax (for example <c>C:foo</c>).</summary>
    DriveRelativePath = 6,

    /// <summary>The path contained a parent-directory traversal segment (<c>..</c>).</summary>
    ParentTraversal = 7,

    /// <summary>The resolved path escaped the configured repository root.</summary>
    EscapesRoot = 8,

    /// <summary>A symlink or reparse point was encountered along the repository-relative path.</summary>
    SymlinkDetected = 9,

    /// <summary>The path contained an unexpanded MSBuild (<c>$(...)</c>) or Maven (<c>${...}</c>) expression.</summary>
    UnresolvedPropertyExpression = 10,
}

/// <summary>
/// Describes the outcome of validating a path against <see cref="BuildPathContainmentPolicy"/>.
/// </summary>
/// <param name="IsAllowed"><see langword="true"/> when the path satisfies all containment rules.</param>
/// <param name="ViolationKind">The failure category when <paramref name="IsAllowed"/> is <see langword="false"/>.</param>
/// <param name="NormalizedRelativePath">The normalized slash-separated relative path when valid.</param>
/// <param name="ResolvedFullPath">The resolved canonical full path beneath the repository root when valid.</param>
/// <param name="Diagnostic">A human-readable diagnostic message when validation fails.</param>
public readonly record struct BuildPathValidationResult(
    bool IsAllowed,
    BuildPathViolationKind ViolationKind,
    string? NormalizedRelativePath,
    string? ResolvedFullPath,
    string? Diagnostic);

/// <summary>
/// Exception thrown when a build-system file reference violates <see cref="BuildPathContainmentPolicy"/>.
/// </summary>
public sealed class BuildPathContainmentException : InvalidOperationException
{
    /// <summary>Initializes a new instance of <see cref="BuildPathContainmentException"/>.</summary>
    public BuildPathContainmentException(BuildPathViolationKind violationKind, string attemptedPath, string message)
        : base(message)
    {
        ViolationKind = violationKind;
        AttemptedPath = attemptedPath;
    }

    /// <summary>Gets the specific containment rule violated.</summary>
    public BuildPathViolationKind ViolationKind { get; }

    /// <summary>Gets the offending path string.</summary>
    public string AttemptedPath { get; }
}

/// <summary>
/// Enforces fail-closed repository-root path containment for build-system references including
/// MSBuild <c>&lt;Import&gt;</c> and <c>&lt;ProjectReference&gt;</c>, Maven <c>&lt;relativePath&gt;</c>
/// and <c>&lt;module&gt;</c>, and NuSpec <c>&lt;file src&gt;</c>.
/// </summary>
public sealed class BuildPathContainmentPolicy
{
    private readonly string _rootWithSeparator;
    private readonly StringComparison _pathComparison;

    /// <summary>
    /// Initializes a new containment policy rooted at <paramref name="repositoryRoot"/>.
    /// </summary>
    /// <param name="repositoryRoot">The absolute or relative directory that defines the allowed boundary.</param>
    /// <param name="checkFilesystemSymlinks">When <see langword="true"/>, rejects symlinks and reparse points along the target path.</param>
    public BuildPathContainmentPolicy(string repositoryRoot, bool checkFilesystemSymlinks = true)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            throw new ArgumentException("Repository root path cannot be null, empty, or whitespace.", nameof(repositoryRoot));
        }

        string fullRoot = Path.GetFullPath(repositoryRoot);
        if (Directory.Exists(fullRoot))
        {
            var rootInfo = new DirectoryInfo(fullRoot);
            FileSystemInfo? resolved = rootInfo.ResolveLinkTarget(returnFinalTarget: true);
            if (resolved is not null)
            {
                fullRoot = Path.GetFullPath(resolved.FullName);
            }
        }

        RepositoryRoot = TrimTrailingSeparators(fullRoot);
        _rootWithSeparator = RepositoryRoot.Length > 0 && RepositoryRoot[^1] == Path.DirectorySeparatorChar
            ? RepositoryRoot
            : RepositoryRoot + Path.DirectorySeparatorChar;
        _pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        CheckFilesystemSymlinks = checkFilesystemSymlinks;
    }

    /// <summary>Gets the canonicalized repository root directory path.</summary>
    public string RepositoryRoot { get; }

    /// <summary>Gets a value indicating whether filesystem symlinks and reparse points are rejected.</summary>
    public bool CheckFilesystemSymlinks { get; }

    /// <summary>
    /// Validates a path lexically without checking a filesystem root.
    /// </summary>
    public static BuildPathValidationResult ValidateLexical(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Fail(BuildPathViolationKind.EmptyPath, "Path cannot be null, empty, or whitespace.");
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] < 0x20 || path[i] == 0x7F)
            {
                return Fail(BuildPathViolationKind.ControlCharacter, "Path contains a NUL or control character.");
            }
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return Fail(BuildPathViolationKind.UncPath, $"UNC or device path '{path}' is prohibited.");
        }

        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            if (path.Length >= 3 && (path[2] == '\\' || path[2] == '/'))
            {
                return Fail(BuildPathViolationKind.AbsoluteOrRootedPath, $"Absolute drive path '{path}' is prohibited.");
            }

            return Fail(BuildPathViolationKind.DriveRelativePath, $"Drive-relative path '{path}' is prohibited.");
        }

        if (HasUriScheme(path))
        {
            return Fail(BuildPathViolationKind.UriScheme, $"URI scheme in path '{path}' is prohibited.");
        }

        if (path[0] == '/' || path[0] == '\\')
        {
            return Fail(BuildPathViolationKind.AbsoluteOrRootedPath, $"Rooted path '{path}' is prohibited.");
        }

        if (path.Contains("$(", StringComparison.Ordinal) || path.Contains("${", StringComparison.Ordinal))
        {
            return Fail(BuildPathViolationKind.UnresolvedPropertyExpression, $"Unresolved property expression in path '{path}' is prohibited.");
        }

        string normalizedInput = path.Replace('\\', '/');
        string[] rawSegments = normalizedInput.Split('/');
        var cleanSegments = new List<string>(rawSegments.Length);
        for (int i = 0; i < rawSegments.Length; i++)
        {
            string seg = rawSegments[i];
            if (seg.Length == 0 || string.Equals(seg, ".", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(seg, "..", StringComparison.Ordinal))
            {
                return Fail(BuildPathViolationKind.ParentTraversal, $"Parent directory traversal '..' in path '{path}' is prohibited.");
            }

            cleanSegments.Add(seg);
        }

        if (cleanSegments.Count == 0)
        {
            return Fail(BuildPathViolationKind.EmptyPath, $"Path '{path}' does not reference a contained entry.");
        }

        string normalized = string.Join('/', cleanSegments);
        return new BuildPathValidationResult(true, BuildPathViolationKind.None, normalized, null, null);
    }

    /// <summary>
    /// Evaluates <paramref name="path"/> (optionally relative to <paramref name="baseRelativeDirectory"/>) against this policy.
    /// </summary>
    public BuildPathValidationResult Evaluate(string? path, string? baseRelativeDirectory = null)
    {
        BuildPathValidationResult lexical = ValidateLexical(path);
        if (!lexical.IsAllowed)
        {
            return lexical;
        }

        string combinedRelative = lexical.NormalizedRelativePath!;
        if (!string.IsNullOrEmpty(baseRelativeDirectory))
        {
            BuildPathValidationResult baseResult = ValidateLexical(baseRelativeDirectory);
            if (!baseResult.IsAllowed)
            {
                return Fail(
                    baseResult.ViolationKind,
                    string.Create(CultureInfo.InvariantCulture, $"Base directory invalid: {baseResult.Diagnostic}"));
            }

            combinedRelative = baseResult.NormalizedRelativePath + "/" + combinedRelative;
        }

        return EvaluateCombinedRelative(combinedRelative, path!);
    }

    /// <summary>
    /// Evaluates a NuSpec-style path pattern that may contain <c>*</c>, <c>?</c>, or <c>**</c> wildcards,
    /// enforcing lexical safety on the entire pattern and filesystem containment/symlink checks on its static prefix.
    /// </summary>
    public BuildPathValidationResult EvaluateGlobPattern(string? pattern, string? baseRelativeDirectory = null)
    {
        BuildPathValidationResult lexical = ValidateLexical(pattern);
        if (!lexical.IsAllowed)
        {
            return lexical;
        }

        string combined = lexical.NormalizedRelativePath!;
        if (!string.IsNullOrEmpty(baseRelativeDirectory))
        {
            BuildPathValidationResult baseResult = ValidateLexical(baseRelativeDirectory);
            if (!baseResult.IsAllowed)
            {
                return Fail(
                    baseResult.ViolationKind,
                    string.Create(CultureInfo.InvariantCulture, $"Base directory invalid: {baseResult.Diagnostic}"));
            }

            combined = baseResult.NormalizedRelativePath + "/" + combined;
        }

        string[] segments = combined.Split('/');
        var prefixSegments = new List<string>(segments.Length);
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.IndexOfAny(['*', '?']) >= 0)
            {
                break;
            }

            prefixSegments.Add(seg);
        }

        if (prefixSegments.Count == 0)
        {
            return new BuildPathValidationResult(true, BuildPathViolationKind.None, combined, RepositoryRoot, null);
        }

        string staticPrefix = string.Join('/', prefixSegments);
        BuildPathValidationResult prefixCheck = EvaluateCombinedRelative(staticPrefix, pattern!);
        if (!prefixCheck.IsAllowed)
        {
            return prefixCheck;
        }

        return new BuildPathValidationResult(true, BuildPathViolationKind.None, combined, prefixCheck.ResolvedFullPath, null);
    }

    /// <summary>
    /// Validates <paramref name="path"/> and returns the canonical contained full path, throwing
    /// <see cref="BuildPathContainmentException"/> on any violation.
    /// </summary>
    public string ResolveAndEnsureContained(string path, string? baseRelativeDirectory = null)
    {
        BuildPathValidationResult result = Evaluate(path, baseRelativeDirectory);
        if (!result.IsAllowed)
        {
            throw new BuildPathContainmentException(result.ViolationKind, path ?? string.Empty, result.Diagnostic ?? "Path containment violation.");
        }

        return result.ResolvedFullPath!;
    }

    private BuildPathValidationResult EvaluateCombinedRelative(string combinedRelative, string originalPath)
    {
        string osRelative = Path.DirectorySeparatorChar == '/'
            ? combinedRelative
            : combinedRelative.Replace('/', Path.DirectorySeparatorChar);
        string candidateFull = Path.GetFullPath(Path.Combine(RepositoryRoot, osRelative));

        if (!candidateFull.StartsWith(_rootWithSeparator, _pathComparison))
        {
            return Fail(BuildPathViolationKind.EscapesRoot, $"Path '{originalPath}' escapes repository root.");
        }

        if (CheckFilesystemSymlinks)
        {
            string[] segments = combinedRelative.Split('/');
            string current = RepositoryRoot;
            for (int i = 0; i < segments.Length; i++)
            {
                current = Path.Combine(current, segments[i]);
                if (IsSymlinkOrReparsePoint(current, out string? linkDiagnostic))
                {
                    return Fail(
                        BuildPathViolationKind.SymlinkDetected,
                        linkDiagnostic ?? $"Symlink or reparse point detected at '{segments[i]}' while resolving '{originalPath}'.");
                }
            }
        }

        return new BuildPathValidationResult(true, BuildPathViolationKind.None, combinedRelative, candidateFull, null);
    }

    private static bool IsSymlinkOrReparsePoint(string fullPath, out string? diagnostic)
    {
        diagnostic = null;
        FileSystemInfo? info = null;
        if (File.Exists(fullPath))
        {
            info = new FileInfo(fullPath);
        }
        else if (Directory.Exists(fullPath))
        {
            info = new DirectoryInfo(fullPath);
        }
        else
        {
            // Check dangling symlinks via File.ResolveLinkTarget / DirectoryInfo metadata.
            var probe = new FileInfo(fullPath);
            if (probe.LinkTarget is not null)
            {
                diagnostic = $"Dangling symlink detected at '{fullPath}'.";
                return true;
            }

            try
            {
                if (probe.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    diagnostic = $"Reparse point detected at '{fullPath}'.";
                    return true;
                }
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                diagnostic = $"Access denied while inspecting path segment '{fullPath}'.";
                return true;
            }

            return false;
        }

        if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            diagnostic = $"Symlink or reparse point detected at '{fullPath}'.";
            return true;
        }

        return false;
    }

    private static bool HasUriScheme(string path)
    {
        int colon = path.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return false;
        }

        int slash = path.IndexOfAny(['/', '\\']);
        if (slash >= 0 && slash < colon)
        {
            return false;
        }

        if (!char.IsAsciiLetter(path[0]))
        {
            return false;
        }

        for (int i = 1; i < colon; i++)
        {
            char c = path[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '.' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static string TrimTrailingSeparators(string path)
    {
        string root = Path.GetPathRoot(path) ?? string.Empty;
        int len = path.Length;
        while (len > root.Length && (path[len - 1] == Path.DirectorySeparatorChar || path[len - 1] == Path.AltDirectorySeparatorChar))
        {
            len--;
        }

        return len == path.Length ? path : path[..len];
    }

    private static BuildPathValidationResult Fail(BuildPathViolationKind kind, string diagnostic) =>
        new(false, kind, null, null, diagnostic);
}
