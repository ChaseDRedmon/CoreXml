using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace XmlConformance;

/// <summary>A single explicit catalog-path correction; never changes expected outcomes or test contents.</summary>
public sealed record CatalogOverlay(string ManifestSha256, string FromBaseUri, string ToBaseUri, string Reason)
{
    private static readonly JsonSerializerOptions s_strictJson = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false };

    public static AppliedCatalogOverlay Apply(XDocument catalog, string manifest, string overlayPath)
    {
        var overlay = JsonSerializer.Deserialize<CatalogOverlay>(File.ReadAllText(overlayPath), s_strictJson)
            ?? throw new InvalidDataException("Expected a catalog overlay object.");
        if (string.IsNullOrWhiteSpace(overlay.Reason) || string.IsNullOrWhiteSpace(overlay.ManifestSha256))
            throw new InvalidDataException("Overlay needs a manifest hash and reason.");
        using var stream = File.OpenRead(manifest);
        string hash = Convert.ToHexString(SHA256.HashData(stream));
        if (!hash.Equals(overlay.ManifestSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Overlay does not match the manifest SHA-256.");
        ValidateRelativeDirectory(overlay.FromBaseUri);
        ValidateRelativeDirectory(overlay.ToBaseUri);
        if (string.Equals(overlay.FromBaseUri, overlay.ToBaseUri, StringComparison.Ordinal))
            throw new InvalidDataException("Overlay must change the catalog base URI.");
        var targets = catalog.Descendants("TESTCASES")
            .Where(e => string.Equals((string?)e.Attribute(XNamespace.Xml + "base"), overlay.FromBaseUri, StringComparison.Ordinal)).ToArray();
        if (targets.Length != 1)
            throw new InvalidDataException("Overlay must match exactly one TESTCASES xml:base.");
        // Check both the actual parent base and the replacement before changing the in-memory catalog.
        Uri parentBase = Catalog.ResolveBaseUri(manifest, targets[0].Ancestors().Reverse());
        string root = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        string directory = LocalCatalogResolver.CheckedPath(root, new Uri(parentBase, overlay.ToBaseUri));
        if (!Directory.Exists(directory)) throw new InvalidDataException("Overlay destination must be an existing corpus directory.");
        var ids = targets[0].Descendants("TEST").Select(e => (string)e.Attribute("ID")!).ToArray();
        if (ids.Length == 0) throw new InvalidDataException("Overlay must affect at least one TEST.");
        targets[0].SetAttributeValue(XNamespace.Xml + "base", overlay.ToBaseUri);
        return new AppliedCatalogOverlay(overlay, ids);
    }

    private static void ValidateRelativeDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !value.EndsWith('/')
            || value.IndexOfAny(['\\', '%', ':', '?', '#']) >= 0
            || value.StartsWith('/') || HasDotSegment(value))
            throw new InvalidDataException("Overlay base URIs must be plain relative directory paths without traversal.");
    }

    private static bool HasDotSegment(ReadOnlySpan<char> value)
    {
        foreach (Range range in value.Split('/'))
            if (value[range] is "." or "..") return true;
        return false;
    }
}

public sealed record AppliedCatalogOverlay(CatalogOverlay Correction, string[] CaseIds);
