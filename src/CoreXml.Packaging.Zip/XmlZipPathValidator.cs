using System.Buffers;
using System.Collections.ObjectModel;
using System.Text;

namespace CoreXml.Packaging.Zip;

/// <summary>Classifies the outcome of validating a ZIP archive entry path.</summary>
public enum XmlZipPathValidationStatus
{
    /// <summary>The path passed all validation checks.</summary>
    Ok = 0,

    /// <summary>The path was empty or consisted solely of a trailing directory slash.</summary>
    EmptyPath = 1,

    /// <summary>The path exceeded <see cref="XmlZipPathValidationOptions.MaxPathLength"/>.</summary>
    PathTooLong = 2,

    /// <summary>The path contained a prohibited control character.</summary>
    ControlCharacter = 3,

    /// <summary>The path contained a backslash (<c>\</c>).</summary>
    BackslashProhibited = 4,

    /// <summary>The path started with a leading forward slash (<c>/</c>).</summary>
    LeadingSlashProhibited = 5,

    /// <summary>The path ended with a trailing forward slash (<c>/</c>) when directory entries were disallowed.</summary>
    TrailingSlashProhibited = 6,

    /// <summary>The path contained an empty path segment (for example <c>//</c>).</summary>
    EmptySegment = 7,

    /// <summary>The path contained a traversal segment (<c>.</c> or <c>..</c>).</summary>
    TraversalSegment = 8,

    /// <summary>The path contained a Windows drive prefix (for example <c>C:</c>).</summary>
    DrivePrefix = 9,

    /// <summary>The path contained a subdirectory separator (<c>/</c>) when subdirectories were disallowed.</summary>
    SubdirectoryProhibited = 10,

    /// <summary>The path was not normalized to Unicode Normalization Form C (NFC).</summary>
    NotUnicodeNfcNormalized = 11,

    /// <summary>The filename had a blocked nested-archive extension.</summary>
    NestedArchiveExtension = 12,
}

/// <summary>
/// Options controlling <see cref="XmlZipPathValidator.ValidateEntryPath"/>.
/// Defaults are fail-closed for trailing directory slashes and nested archive extensions.
/// </summary>
public readonly record struct XmlZipPathValidationOptions
{
    /// <summary>Gets or sets the maximum permitted path length in UTF-16 code units, or <c>0</c> for no limit. Negative values throw <see cref="ArgumentOutOfRangeException"/>.</summary>
    public int MaxPathLength { get; init; }

    /// <summary>Gets or sets a value indicating whether a trailing <c>/</c> directory entry marker is allowed. Defaults to <see langword="false"/>.</summary>
    public bool AllowDirectoryTrailingSlash { get; init; }

    /// <summary>Gets or sets a value indicating whether nested archive file extensions are allowed. Defaults to <see langword="false"/>.</summary>
    public bool AllowNestedArchives { get; init; }

    /// <summary>Gets or sets a value indicating whether subdirectories (<c>/</c>) are prohibited (for example, ASiC-S root-level data objects). Defaults to <see langword="false"/>.</summary>
    public bool DisallowSubdirectories { get; init; }

    /// <summary>Gets or sets a value indicating whether Unicode Normalization Form C (NFC) is required. Defaults to <see langword="false"/>.</summary>
    public bool RequireUnicodeNfc { get; init; }

    /// <summary>Gets or sets a value indicating whether Unicode control characters (via <see cref="char.IsControl(char)"/>, including C1 controls) are rejected in addition to ASCII <c>0x00</c>–<c>0x1F</c> and <c>0x7F</c>. Defaults to <see langword="false"/>.</summary>
    public bool RejectUnicodeControlCharacters { get; init; }

    /// <summary>Gets or sets a value indicating whether Windows drive prefixes (such as <c>C:</c>) are rejected in any path segment rather than only the first segment. Defaults to <see langword="false"/>.</summary>
    public bool RejectDrivePrefixInAnySegment { get; init; }
}

/// <summary>Shared fail-closed ZIP entry path validator and nested-archive extension detector.</summary>
public static class XmlZipPathValidator
{
    private static readonly SearchValues<char> s_asciiControl =
        SearchValues.Create("\0\x01\x02\x03\x04\x05\x06\x07\x08\x09\x0A\x0B\x0C\x0D\x0E\x0F\x10\x11\x12\x13\x14\x15\x16\x17\x18\x19\x1A\x1B\x1C\x1D\x1E\x1F\x7F");

    private static readonly string[] s_nestedArchiveExtensions =
    [
        ".zip", ".zipx", ".docx", ".docm", ".dotx", ".dotm",
        ".xlsx", ".xlsm", ".xltx", ".xltm", ".xlsb",
        ".pptx", ".pptm", ".potx", ".potm", ".ppsx",
        ".odt", ".ods", ".odp", ".odg", ".epub", ".jar", ".war", ".ear",
        ".nupkg", ".snupkg", ".amlx", ".asice", ".asics", ".sce", ".scs",
        ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".rar",
    ];

    private static readonly ReadOnlyCollection<string> s_nestedArchiveExtensionsReadOnly =
        Array.AsReadOnly(s_nestedArchiveExtensions);

    /// <summary>Gets the canonical list of 38 blocked nested-archive file extensions (lowercase, with leading dot).</summary>
    public static IReadOnlyList<string> NestedArchiveExtensions => s_nestedArchiveExtensionsReadOnly;

    /// <summary>Returns <see langword="true"/> if <paramref name="path"/> ends with <c>/</c>.</summary>
    public static bool IsDirectoryEntry(ReadOnlySpan<char> path) =>
        !path.IsEmpty && path[^1] == '/';

    /// <summary>Returns <see langword="true"/> if the filename portion of <paramref name="path"/> has a blocked nested-archive extension (ordinal case-insensitive).</summary>
    public static bool HasNestedArchiveExtension(ReadOnlySpan<char> path)
    {
        int lastSlash = path.LastIndexOf('/');
        ReadOnlySpan<char> name = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        int lastDot = name.LastIndexOf('.');
        if (lastDot < 0)
            return false;

        ReadOnlySpan<char> ext = name[lastDot..];
        foreach (string blocked in s_nestedArchiveExtensions)
        {
            if (ext.Equals(blocked.AsSpan(), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Validates <paramref name="path"/> against ZIP entry confinement, normalization, and nested-archive rules without throwing.</summary>
    public static XmlZipPathValidationStatus ValidateEntryPath(
        ReadOnlySpan<char> path,
        XmlZipPathValidationOptions options = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxPathLength, nameof(options));

        if (path.IsEmpty)
            return XmlZipPathValidationStatus.EmptyPath;

        if (options.MaxPathLength > 0 && path.Length > options.MaxPathLength)
            return XmlZipPathValidationStatus.PathTooLong;

        if (path.Contains('\\'))
            return XmlZipPathValidationStatus.BackslashProhibited;

        if (path.ContainsAny(s_asciiControl))
            return XmlZipPathValidationStatus.ControlCharacter;

        if (options.RejectUnicodeControlCharacters)
        {
            for (int i = 0; i < path.Length; i++)
            {
                if (char.IsControl(path[i]))
                    return XmlZipPathValidationStatus.ControlCharacter;
            }
        }

        if (path[0] == '/')
            return XmlZipPathValidationStatus.LeadingSlashProhibited;

        bool isDir = path[^1] == '/';
        if (isDir && !options.AllowDirectoryTrailingSlash)
            return XmlZipPathValidationStatus.TrailingSlashProhibited;

        ReadOnlySpan<char> span = isDir ? path[..^1] : path;
        if (span.IsEmpty)
            return XmlZipPathValidationStatus.EmptyPath;

        if (options.RequireUnicodeNfc && !Ascii.IsValid(path))
        {
            try
            {
                if (!path.ToString().IsNormalized(NormalizationForm.FormC))
                    return XmlZipPathValidationStatus.NotUnicodeNfcNormalized;
            }
            catch (ArgumentException)
            {
                return XmlZipPathValidationStatus.NotUnicodeNfcNormalized;
            }
        }

        if (options.DisallowSubdirectories && span.Contains('/'))
            return XmlZipPathValidationStatus.SubdirectoryProhibited;

        if (!options.RejectDrivePrefixInAnySegment && IsWindowsDrivePrefix(span))
            return XmlZipPathValidationStatus.DrivePrefix;

        int segStart = 0;
        while (segStart <= span.Length)
        {
            int slash = span[segStart..].IndexOf('/');
            ReadOnlySpan<char> segment = slash < 0 ? span[segStart..] : span.Slice(segStart, slash);

            if (segment.IsEmpty)
                return XmlZipPathValidationStatus.EmptySegment;

            if (segment is "." or "..")
                return XmlZipPathValidationStatus.TraversalSegment;

            if (options.RejectDrivePrefixInAnySegment && IsWindowsDrivePrefix(segment))
                return XmlZipPathValidationStatus.DrivePrefix;

            if (slash < 0)
                break;

            segStart += slash + 1;
        }

        if (!isDir && !options.AllowNestedArchives && HasNestedArchiveExtension(span))
            return XmlZipPathValidationStatus.NestedArchiveExtension;

        return XmlZipPathValidationStatus.Ok;
    }

    /// <summary>Returns an ASCII-lowercased comparison key for case-collision detection without allocating when already lowercase.</summary>
    public static string ToAsciiLowerKey(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        bool needsLower = false;
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c is >= 'A' and <= 'Z')
            {
                needsLower = true;
                break;
            }
        }

        if (!needsLower)
            return path;

        return string.Create(path.Length, path, static (dst, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                dst[i] = c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;
            }
        });
    }

    private static bool IsWindowsDrivePrefix(ReadOnlySpan<char> value) =>
        value.Length >= 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';
}
