using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace System.Text.Xml.Epub;

internal static class EpubConstants
{
    public const string MediaType = "application/epub+zip";
    public const string PackageMediaType = "application/oebps-package+xml";
    public const string MimetypePath = "mimetype";
    public const string ContainerPath = "META-INF/container.xml";
    public const string EncryptionPath = "META-INF/encryption.xml";
    public const string SignaturesPath = "META-INF/signatures.xml";

    public const string ContainerNamespace = "urn:oasis:names:tc:opendocument:xmlns:container";
    public const string OpfNamespace = "http://www.idpf.org/2007/opf";
    public const string DcNamespace = "http://purl.org/dc/elements/1.1/";
    public const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
    public const string EpubOpsNamespace = "http://www.idpf.org/2007/ops";
    public const string SmilNamespace = "http://www.w3.org/ns/SMIL";
    public const string SvgNamespace = "http://www.w3.org/2000/svg";
    public const string MathMlNamespace = "http://www.w3.org/1998/Math/MathML";
    public const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    public const string XLinkNamespace = "http://www.w3.org/1999/xlink";
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    public const string XmlEncNamespace = "http://www.w3.org/2001/04/xmlenc#";
    public const string XmlEnc11Namespace = "http://www.w3.org/2009/xmlenc11#";
}

internal static class EpubPathGuard
{
    // Pure virtual-container path checks via XmlVirtualPath (no filesystem access).
    public static bool IsForbiddenEncryptionTarget(string normalizedPath) =>
        string.Equals(normalizedPath, EpubConstants.MimetypePath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedPath, EpubConstants.ContainerPath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(normalizedPath, EpubConstants.EncryptionPath, StringComparison.OrdinalIgnoreCase);

    public static bool TryNormalizeContainerPath(string? rawPath, int maxPathLength, [NotNullWhen(true)] out string? normalizedPath, out string? errorReason)
    {
        return TryResolveRelativePath(baseDirectory: string.Empty, rawPath, maxPathLength, out normalizedPath, out _, out errorReason, allowFragment: false);
    }

    public static bool TryResolveRelativePath(
        string baseDirectory,
        string? rawReference,
        int maxPathLength,
        [NotNullWhen(true)] out string? normalizedPath,
        out string? fragment,
        out string? errorReason,
        bool allowFragment = true)
    {
        var options = new XmlVirtualPathOptions
        {
            AllowBackslashes = false,
            AllowDotSegments = true,
            AllowEmptySegments = false,
            AllowParentTraversalWithinBase = true,
            AllowAbsolutePath = false,
            AllowFragment = allowFragment,
            AllowQuery = false,
            AllowEmptyPathWithFragment = false,
            PercentEncodingPolicy = XmlPercentEncodingPolicy.DecodeAndValidate,
            MaxLength = maxPathLength,
        };

        XmlVirtualPathResult result = XmlVirtualPath.Normalize(rawReference, baseDirectory, options);
        if (!result.IsValid)
        {
            normalizedPath = null;
            fragment = null;
            errorReason = result.Status switch
            {
                XmlVirtualPathStatus.EmptyPath => "Path reference is empty.",
                XmlVirtualPathStatus.PathTooLong => string.Create(CultureInfo.InvariantCulture, $"Path reference exceeds MaxPathLength ({maxPathLength})."),
                XmlVirtualPathStatus.ControlCharacter or XmlVirtualPathStatus.BackslashProhibited =>
                    "Path contains control characters or backslashes.",
                XmlVirtualPathStatus.FragmentProhibited => "Fragment identifiers are not permitted in this path reference.",
                XmlVirtualPathStatus.QueryProhibited => "Query strings are not permitted in container-internal paths.",
                XmlVirtualPathStatus.AbsolutePath or XmlVirtualPathStatus.UncPath or XmlVirtualPathStatus.DrivePrefix or XmlVirtualPathStatus.UriScheme =>
                    "Absolute paths, drive prefixes, and URI schemes are not permitted in container paths.",
                XmlVirtualPathStatus.PercentEncodedSeparatorOrControl or XmlVirtualPathStatus.MalformedPercentEncoding =>
                    "Path contains invalid or prohibited percent-encoded sequences.",
                XmlVirtualPathStatus.EmptySegment => "Path contains empty segment.",
                XmlVirtualPathStatus.ParentTraversal => "Path traversal escapes package root.",
                _ => "Path reference is invalid.",
            };
            return false;
        }

        normalizedPath = result.NormalizedPath!;
        fragment = result.Fragment;
        errorReason = null;
        return true;
    }

    public static string GetDirectory(string normalizedPath) =>
        XmlVirtualPath.GetDirectory(normalizedPath);

    public static bool LooksLikeExternalUri(string? reference, out Uri? absoluteUri)
    {
        absoluteUri = null;
        if (string.IsNullOrWhiteSpace(reference))
            return false;

        string trimmed = reference.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            Uri.TryCreate("https:" + trimmed, UriKind.Absolute, out absoluteUri);
            return true;
        }

        if (LooksLikeSchemeUri(trimmed))
        {
            Uri.TryCreate(trimmed, UriKind.Absolute, out absoluteUri);
            return true;
        }

        return false;
    }

    public static bool LooksLikeSchemeUri(string value) =>
        XmlPathConfinement.TryGetUriScheme(value.AsSpan(), out _);
}
