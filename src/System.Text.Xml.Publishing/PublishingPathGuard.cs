using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace System.Text.Xml.Publishing;

internal static class PublishingPathGuard
{
    // Pure virtual-container reference resolution via XmlVirtualPath (no filesystem access).
    public static bool LooksLikeSchemeUri(string value) =>
        !string.IsNullOrEmpty(value) && XmlPathConfinement.TryGetUriScheme(value.AsSpan(), out _);

    public static bool TryResolveVirtualReference(
        string? basePath,
        string? rawReference,
        int maxPathLength,
        [NotNullWhen(true)] out string? normalizedPath,
        out string? fragment,
        out string? errorReason,
        out PublishingFailureKind failureKind)
    {
        normalizedPath = null;
        fragment = null;
        errorReason = null;
        failureKind = PublishingFailureKind.PathTraversal;

        if (string.IsNullOrWhiteSpace(rawReference))
        {
            errorReason = "Reference is empty.";
            return false;
        }

        string baseDir = string.IsNullOrEmpty(basePath) ? string.Empty : GetDirectory(basePath);
        var options = new XmlVirtualPathOptions
        {
            AllowBackslashes = false,
            AllowDotSegments = true,
            AllowEmptySegments = false,
            AllowParentTraversalWithinBase = true,
            AllowAbsolutePath = false,
            AllowFragment = true,
            AllowQuery = false,
            AllowEmptyPathWithFragment = true,
            TrimWhitespace = true,
            PercentEncodingPolicy = XmlPercentEncodingPolicy.RejectEncodedSpecials,
            MaxLength = maxPathLength,
        };

        XmlVirtualPathResult result = XmlVirtualPath.Normalize(rawReference, baseDir, options);
        if (!result.IsValid)
        {
            string trimmed = rawReference.Trim();
            switch (result.Status)
            {
                case XmlVirtualPathStatus.PathTooLong:
                    errorReason = string.Create(CultureInfo.InvariantCulture, $"Reference exceeds max path length ({maxPathLength}).");
                    failureKind = PublishingFailureKind.LimitExceeded;
                    break;
                case XmlVirtualPathStatus.UriScheme:
                    errorReason = $"Network or scheme URI '{trimmed}' is prohibited in offline resolution.";
                    failureKind = PublishingFailureKind.NetworkSchemeProhibited;
                    break;
                case XmlVirtualPathStatus.UncPath when trimmed.StartsWith("//", StringComparison.Ordinal):
                    errorReason = $"Network or scheme URI '{trimmed}' is prohibited in offline resolution.";
                    failureKind = PublishingFailureKind.NetworkSchemeProhibited;
                    break;
                case XmlVirtualPathStatus.ControlCharacter or XmlVirtualPathStatus.BackslashProhibited:
                    errorReason = "Reference contains control characters or backslashes.";
                    break;
                case XmlVirtualPathStatus.AbsolutePath or XmlVirtualPathStatus.DrivePrefix or XmlVirtualPathStatus.UncPath:
                    errorReason = $"Absolute path '{trimmed}' is prohibited.";
                    break;
                case XmlVirtualPathStatus.QueryProhibited:
                    errorReason = "Query strings are prohibited in offline publishing references.";
                    break;
                case XmlVirtualPathStatus.PercentEncodedSeparatorOrControl or XmlVirtualPathStatus.MalformedPercentEncoding:
                    errorReason = "Percent-encoded control characters or separators are prohibited.";
                    break;
                case XmlVirtualPathStatus.EmptySegment:
                    errorReason = "Reference contains an empty path segment.";
                    break;
                case XmlVirtualPathStatus.ParentTraversal:
                    errorReason = "Path traversal escapes the allowed root.";
                    break;
                default:
                    errorReason = "Resolved reference path is empty.";
                    break;
            }

            return false;
        }

        fragment = result.Fragment;
        normalizedPath = result.NormalizedPath!.Length == 0 && fragment is not null
            ? basePath ?? string.Empty
            : result.NormalizedPath;
        return true;
    }

    public static string GetDirectory(string normalizedPath) =>
        XmlVirtualPath.GetDirectory(normalizedPath);
}
