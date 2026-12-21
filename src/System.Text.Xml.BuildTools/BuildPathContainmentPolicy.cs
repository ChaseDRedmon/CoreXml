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
    // AllowQuery and AllowLiteralHash stay enabled because BuildTools treats '#' as a literal
    // filename character (not a URI fragment) and EvaluateGlobPattern allows '?' wildcards.
    private static readonly XmlVirtualPathOptions s_lexicalOptions = new()
    {
        AllowBackslashes = true,
        AllowDotSegments = true,
        AllowEmptySegments = true,
        AllowQuery = true,
        AllowLiteralHash = true,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
    };

    /// <summary>
    /// Initializes a new containment policy rooted at <paramref name="repositoryRoot"/>.
    /// Uses <see cref="XmlSymlinkRootPolicy.ResolveCanonical"/> so symlinked repository roots
    /// (for example <c>/var -&gt; /private/var</c>) resolve to their canonical directory path.
    /// </summary>
    /// <param name="repositoryRoot">The absolute or relative directory that defines the allowed boundary.</param>
    /// <param name="checkFilesystemSymlinks">When <see langword="true"/>, rejects symlinks and reparse points along the target path.</param>
    public BuildPathContainmentPolicy(string repositoryRoot, bool checkFilesystemSymlinks = true)
    {
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            throw new ArgumentException("Repository root path cannot be null, empty, or whitespace.", nameof(repositoryRoot));
        }

        XmlPathConfinementResult rootResult = XmlPathConfinement.CanonicalizeRoot(
            repositoryRoot,
            XmlSymlinkRootPolicy.ResolveCanonical,
            requireExists: false);
        if (!rootResult.IsValid)
        {
            BuildPathViolationKind kind = MapConfinementStatus(rootResult.Status, repositoryRoot);
            throw new BuildPathContainmentException(
                kind,
                repositoryRoot,
                $"Repository root '{repositoryRoot}' failed containment validation ({rootResult.Status}).");
        }

        RepositoryRoot = rootResult.CanonicalPath!;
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

        if (XmlPathConfinement.HasControlCharacters(path.AsSpan()))
        {
            return Fail(BuildPathViolationKind.ControlCharacter, "Path contains a NUL or control character.");
        }

        if (path.Contains("$(", StringComparison.Ordinal) || path.Contains("${", StringComparison.Ordinal))
        {
            return Fail(BuildPathViolationKind.UnresolvedPropertyExpression, $"Unresolved property expression in path '{path}' is prohibited.");
        }

        XmlVirtualPathResult result = XmlVirtualPath.Normalize(path, baseDirectory: null, s_lexicalOptions);
        if (!result.IsValid)
        {
            return result.Status switch
            {
                XmlVirtualPathStatus.ControlCharacter => Fail(BuildPathViolationKind.ControlCharacter, "Path contains a NUL or control character."),
                XmlVirtualPathStatus.UncPath => Fail(BuildPathViolationKind.UncPath, $"UNC or device path '{path}' is prohibited."),
                XmlVirtualPathStatus.DrivePrefix when path.Length >= 3 && path[2] is '\\' or '/' =>
                    Fail(BuildPathViolationKind.AbsoluteOrRootedPath, $"Absolute drive path '{path}' is prohibited."),
                XmlVirtualPathStatus.DrivePrefix => Fail(BuildPathViolationKind.DriveRelativePath, $"Drive-relative path '{path}' is prohibited."),
                XmlVirtualPathStatus.UriScheme => Fail(BuildPathViolationKind.UriScheme, $"URI scheme in path '{path}' is prohibited."),
                XmlVirtualPathStatus.AbsolutePath => Fail(BuildPathViolationKind.AbsoluteOrRootedPath, $"Rooted path '{path}' is prohibited."),
                XmlVirtualPathStatus.ParentTraversal => Fail(BuildPathViolationKind.ParentTraversal, $"Parent directory traversal '..' in path '{path}' is prohibited."),
                XmlVirtualPathStatus.EmptyPath => Fail(BuildPathViolationKind.EmptyPath, $"Path '{path}' does not reference a contained entry."),
                _ => Fail(BuildPathViolationKind.ParentTraversal, $"Path '{path}' contains a prohibited sequence ({result.Status})."),
            };
        }

        return new BuildPathValidationResult(true, BuildPathViolationKind.None, result.NormalizedPath, null, null);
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
        var options = new XmlPathConfinementOptions
        {
            AllowBackslashes = true,
            AllowDotSegments = true,
            AllowEmptySegments = true,
            AllowQueryAndFragment = true,
            AllowDescendantSymlinks = !CheckFilesystemSymlinks,
            PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
        };

        XmlPathConfinementResult result = XmlPathConfinement.ResolvePath(RepositoryRoot, combinedRelative, options);
        if (!result.IsValid)
        {
            BuildPathViolationKind kind = MapConfinementStatus(result.Status, originalPath);
            string diagnostic = result.Status switch
            {
                XmlPathConfinementStatus.SymlinkDetected or
                XmlPathConfinementStatus.ReparsePointDetected or
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded =>
                    $"Symlink or reparse point detected at '{result.OffendingSegment ?? string.Empty}' while resolving '{originalPath}'.",
                XmlPathConfinementStatus.AccessDenied =>
                    $"Access denied while inspecting path segment '{result.OffendingSegment ?? string.Empty}'.",
                XmlPathConfinementStatus.EscapesRoot =>
                    $"Path '{originalPath}' escapes repository root.",
                _ => $"Path '{originalPath}' failed containment validation ({result.Status}).",
            };
            return Fail(kind, diagnostic);
        }

        return new BuildPathValidationResult(true, BuildPathViolationKind.None, combinedRelative, result.CanonicalPath, null);
    }

    private static BuildPathViolationKind MapConfinementStatus(XmlPathConfinementStatus status, string originalPath) => status switch
    {
        XmlPathConfinementStatus.EmptyPath => BuildPathViolationKind.EmptyPath,
        XmlPathConfinementStatus.ControlCharacter => BuildPathViolationKind.ControlCharacter,
        XmlPathConfinementStatus.UncPath or XmlPathConfinementStatus.RemoteFileAuthority => BuildPathViolationKind.UncPath,
        XmlPathConfinementStatus.UriScheme => BuildPathViolationKind.UriScheme,
        XmlPathConfinementStatus.DrivePrefix when originalPath.Length >= 3 && originalPath[2] is '\\' or '/' =>
            BuildPathViolationKind.AbsoluteOrRootedPath,
        XmlPathConfinementStatus.DrivePrefix => BuildPathViolationKind.DriveRelativePath,
        XmlPathConfinementStatus.AbsolutePath => BuildPathViolationKind.AbsoluteOrRootedPath,
        XmlPathConfinementStatus.ParentTraversal => BuildPathViolationKind.ParentTraversal,
        XmlPathConfinementStatus.EscapesRoot => BuildPathViolationKind.EscapesRoot,
        XmlPathConfinementStatus.SymlinkDetected or
        XmlPathConfinementStatus.ReparsePointDetected or
        XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded or
        XmlPathConfinementStatus.AccessDenied => BuildPathViolationKind.SymlinkDetected,
        _ => BuildPathViolationKind.ParentTraversal,
    };

    private static BuildPathValidationResult Fail(BuildPathViolationKind kind, string diagnostic) =>
        new(false, kind, null, null, diagnostic);
}
