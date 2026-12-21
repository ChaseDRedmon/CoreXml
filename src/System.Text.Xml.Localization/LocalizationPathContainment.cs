using System.Globalization;

namespace System.Text.Xml.Localization;

/// <summary>Categorizes fail-closed security rejections raised by <see cref="ResxSafeReader"/> and <see cref="ResxSafeWriter"/>.</summary>
public enum ResxSecurityFailureKind
{
    /// <summary>An unsafe or disallowed <c>mimetype</c> (such as binary, SOAP, or bytearray base64) was encountered.</summary>
    UnsafeMimeType = 0,

    /// <summary>An unsafe or non-allowlisted <c>type</c> (such as an arbitrary <c>TypeConverter</c>) was encountered.</summary>
    UnsafeType = 1,

    /// <summary>A <c>ResXFileRef</c> path escaped the repository root or used a prohibited path form.</summary>
    UnsafeFileRefPath = 2,

    /// <summary>A Document Type Definition (DTD) was encountered.</summary>
    DtdProhibited = 3,

    /// <summary>A <c>&lt;resheader&gt;</c> declared an unsafe or unsupported <c>resmimetype</c>.</summary>
    InvalidHeader = 4,

    /// <summary>A <c>&lt;data&gt;</c> or <c>ResXFileRef</c> entry was malformed.</summary>
    MalformedEntry = 5,
}

/// <summary>Exception thrown when a <c>.resx</c> document violates fail-closed security invariants.</summary>
public sealed class ResxSecurityException : InvalidOperationException
{
    /// <summary>Initializes a new instance of <see cref="ResxSecurityException"/>.</summary>
    public ResxSecurityException(ResxSecurityFailureKind failureKind, string? entryName, string? valueOrType, string message)
        : base(message)
    {
        FailureKind = failureKind;
        EntryName = entryName;
        ValueOrType = valueOrType;
    }

    /// <summary>Gets the failure category.</summary>
    public ResxSecurityFailureKind FailureKind { get; }

    /// <summary>Gets the offending <c>&lt;data name="..."&gt;</c> entry name, if available.</summary>
    public string? EntryName { get; }

    /// <summary>Gets the offending mimetype, type name, or path value, if available.</summary>
    public string? ValueOrType { get; }
}

internal static class LocalizationPathContainment
{
    // Repository roots use XmlSymlinkRootPolicy.ResolveCanonical to handle symlinked OS/user roots
    // (such as /var -> /private/var), while descendant symlink/reparse inspection never gates on info.Exists.
    private static readonly XmlVirtualPathOptions s_lexicalOptions = new()
    {
        AllowBackslashes = true,
        AllowDotSegments = true,
        AllowEmptySegments = true,
        AllowQuery = true,
        AllowLiteralHash = true,
        PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
    };

    internal static bool TryValidate(
        string? path,
        string? repositoryRoot,
        bool checkFilesystemSymlinks,
        out string? normalizedRelative,
        out string? diagnostic)
    {
        normalizedRelative = null;
        diagnostic = null;

        if (string.IsNullOrWhiteSpace(path))
        {
            diagnostic = "ResXFileRef path cannot be null, empty, or whitespace.";
            return false;
        }

        if (XmlPathConfinement.HasControlCharacters(path.AsSpan()))
        {
            diagnostic = "ResXFileRef path contains a NUL or control character.";
            return false;
        }

        if (path.Contains("$(", StringComparison.Ordinal) || path.Contains("${", StringComparison.Ordinal))
        {
            diagnostic = $"ResXFileRef unresolved expression in path '{path}' is prohibited.";
            return false;
        }

        XmlVirtualPathResult lexical = XmlVirtualPath.Normalize(path, baseDirectory: null, s_lexicalOptions);
        if (!lexical.IsValid)
        {
            diagnostic = lexical.Status switch
            {
                XmlVirtualPathStatus.ControlCharacter => "ResXFileRef path contains a NUL or control character.",
                XmlVirtualPathStatus.UncPath => $"ResXFileRef UNC or device path '{path}' is prohibited.",
                XmlVirtualPathStatus.DrivePrefix => $"ResXFileRef drive-qualified path '{path}' is prohibited.",
                XmlVirtualPathStatus.UriScheme => $"ResXFileRef URI scheme in path '{path}' is prohibited.",
                XmlVirtualPathStatus.AbsolutePath => $"ResXFileRef rooted path '{path}' is prohibited.",
                XmlVirtualPathStatus.ParentTraversal => $"ResXFileRef parent traversal '..' in path '{path}' is prohibited.",
                XmlVirtualPathStatus.EmptyPath => $"ResXFileRef path '{path}' does not reference a file.",
                _ => $"ResXFileRef path '{path}' contains a prohibited sequence ({lexical.Status}).",
            };
            return false;
        }

        normalizedRelative = lexical.NormalizedPath!;
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return true;
        }

        XmlPathConfinementResult rootResult = XmlPathConfinement.CanonicalizeRoot(
            repositoryRoot,
            XmlSymlinkRootPolicy.ResolveCanonical,
            requireExists: false);
        if (!rootResult.IsValid)
        {
            diagnostic = string.Create(
                CultureInfo.InvariantCulture,
                $"ResXFileRef repository root failed confinement validation ({rootResult.Status}).");
            normalizedRelative = null;
            return false;
        }

        var resolveOptions = new XmlPathConfinementOptions
        {
            AllowBackslashes = true,
            AllowDotSegments = true,
            AllowEmptySegments = true,
            AllowQueryAndFragment = true,
            AllowDescendantSymlinks = !checkFilesystemSymlinks,
            PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
        };

        XmlPathConfinementResult resolved = XmlPathConfinement.ResolvePath(rootResult.CanonicalPath!, normalizedRelative, resolveOptions);
        if (!resolved.IsValid)
        {
            diagnostic = resolved.Status switch
            {
                XmlPathConfinementStatus.SymlinkDetected or
                XmlPathConfinementStatus.ReparsePointDetected or
                XmlPathConfinementStatus.SymlinkLoopOrLimitExceeded or
                XmlPathConfinementStatus.AccessDenied => string.Create(
                    CultureInfo.InvariantCulture,
                    $"ResXFileRef path '{path}' traverses a symlink or reparse point at '{resolved.OffendingSegment ?? string.Empty}'."),
                XmlPathConfinementStatus.EscapesRoot => $"ResXFileRef path '{path}' escapes repository root.",
                _ => $"ResXFileRef path '{path}' failed containment validation ({resolved.Status}).",
            };
            normalizedRelative = null;
            return false;
        }

        return true;
    }
}
