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

        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] < 0x20 || path[i] == 0x7F)
            {
                diagnostic = "ResXFileRef path contains a NUL or control character.";
                return false;
            }
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            diagnostic = $"ResXFileRef UNC or device path '{path}' is prohibited.";
            return false;
        }

        if (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
        {
            diagnostic = $"ResXFileRef drive-qualified path '{path}' is prohibited.";
            return false;
        }

        if (HasUriScheme(path))
        {
            diagnostic = $"ResXFileRef URI scheme in path '{path}' is prohibited.";
            return false;
        }

        if (path[0] == '/' || path[0] == '\\')
        {
            diagnostic = $"ResXFileRef rooted path '{path}' is prohibited.";
            return false;
        }

        if (path.Contains("$(", StringComparison.Ordinal) || path.Contains("${", StringComparison.Ordinal))
        {
            diagnostic = $"ResXFileRef unresolved expression in path '{path}' is prohibited.";
            return false;
        }

        string[] rawSegments = path.Replace('\\', '/').Split('/');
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
                diagnostic = $"ResXFileRef parent traversal '..' in path '{path}' is prohibited.";
                return false;
            }

            cleanSegments.Add(seg);
        }

        if (cleanSegments.Count == 0)
        {
            diagnostic = $"ResXFileRef path '{path}' does not reference a file.";
            return false;
        }

        normalizedRelative = string.Join('/', cleanSegments);
        if (string.IsNullOrWhiteSpace(repositoryRoot))
        {
            return true;
        }

        string fullRoot = Path.GetFullPath(repositoryRoot);
        if (Directory.Exists(fullRoot))
        {
            FileSystemInfo? resolved = new DirectoryInfo(fullRoot).ResolveLinkTarget(returnFinalTarget: true);
            if (resolved is not null)
            {
                fullRoot = Path.GetFullPath(resolved.FullName);
            }
        }

        string trimmedRoot = TrimTrailingSeparators(fullRoot);
        string rootWithSep = trimmedRoot.Length > 0 && trimmedRoot[^1] == Path.DirectorySeparatorChar
            ? trimmedRoot
            : trimmedRoot + Path.DirectorySeparatorChar;
        string osRelative = Path.DirectorySeparatorChar == '/'
            ? normalizedRelative
            : normalizedRelative.Replace('/', Path.DirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(trimmedRoot, osRelative));
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (!candidate.StartsWith(rootWithSep, cmp))
        {
            diagnostic = $"ResXFileRef path '{path}' escapes repository root.";
            return false;
        }

        if (checkFilesystemSymlinks)
        {
            string current = trimmedRoot;
            for (int i = 0; i < cleanSegments.Count; i++)
            {
                current = Path.Combine(current, cleanSegments[i]);
                if (IsSymlinkOrReparsePoint(current))
                {
                    diagnostic = string.Create(
                        CultureInfo.InvariantCulture,
                        $"ResXFileRef path '{path}' traverses a symlink or reparse point at '{cleanSegments[i]}'.");
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsSymlinkOrReparsePoint(string fullPath)
    {
        FileSystemInfo info = File.Exists(fullPath)
            ? new FileInfo(fullPath)
            : Directory.Exists(fullPath)
                ? new DirectoryInfo(fullPath)
                : new FileInfo(fullPath);
        if (info.LinkTarget is not null)
        {
            return true;
        }

        try
        {
            return info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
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
}
