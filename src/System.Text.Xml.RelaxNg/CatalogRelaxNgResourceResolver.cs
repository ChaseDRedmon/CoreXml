using System.Text.Xml.Catalogs;
using System.Text.Xml.RelaxNg.Internal;

namespace System.Text.Xml.RelaxNg;

/// <summary>
/// <see cref="IRelaxNgResourceResolver"/> adapter backed by a fail-closed <see cref="CatalogRestrictedResolver"/>,
/// enabling offline RELAX NG (<c>include</c>, <c>externalRef</c>) and NVDL schema resolution with zero network I/O.
/// </summary>
public sealed class CatalogRelaxNgResourceResolver : IRelaxNgResourceResolver
{
    private readonly CatalogRestrictedResolver _resolver;

    /// <summary>
    /// Initializes a new <see cref="CatalogRelaxNgResourceResolver"/> wrapping <paramref name="resolver"/>.
    /// </summary>
    public CatalogRelaxNgResourceResolver(CatalogRestrictedResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
    }

    /// <summary>
    /// Initializes a new filesystem-restricted <see cref="CatalogRelaxNgResourceResolver"/> confined to <paramref name="rootDirectory"/>.
    /// </summary>
    public CatalogRelaxNgResourceResolver(XmlCatalog catalog, string rootDirectory, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, rootDirectory, options))
    {
    }

    /// <summary>
    /// Initializes a new virtual-container <see cref="CatalogRelaxNgResourceResolver"/> with zero filesystem access.
    /// </summary>
    public CatalogRelaxNgResourceResolver(XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, resourceProvider, options))
    {
    }

    /// <summary>
    /// Gets the underlying <see cref="CatalogRestrictedResolver"/>.
    /// </summary>
    public CatalogRestrictedResolver Resolver => _resolver;

    /// <inheritdoc />
    public ReadOnlyMemory<byte>? ResolveResource(string href, string? baseUri)
    {
        if (string.IsNullOrEmpty(href))
            return null;

        if (TryResolveCandidate(href, out ReadOnlyMemory<byte>? exact))
            return exact;

        if (!string.IsNullOrEmpty(baseUri))
        {
            string combined = RelaxNgXmlTextHelpers.ResolveEffectiveUri(href, baseUri);
            if (!string.Equals(combined, href, StringComparison.Ordinal) &&
                TryResolveCandidate(combined, out ReadOnlyMemory<byte>? resolved))
            {
                return resolved;
            }
        }

        return null;
    }

    private bool TryResolveCandidate(string candidate, out ReadOnlyMemory<byte>? result)
    {
        CatalogResolutionStatus uriStatus = _resolver.ResolveUriBytes(candidate, out ReadOnlyMemory<byte> bytes, out _);
        if (uriStatus == CatalogResolutionStatus.Resolved)
        {
            result = bytes;
            return true;
        }

        if (uriStatus == CatalogResolutionStatus.MappedNotFound)
        {
            result = null;
            return true;
        }

        CatalogResolutionStatus sysStatus = _resolver.ResolveSystemBytes(candidate, out bytes, out _);
        if (sysStatus == CatalogResolutionStatus.Resolved)
        {
            result = bytes;
            return true;
        }

        if (sysStatus == CatalogResolutionStatus.MappedNotFound)
        {
            result = null;
            return true;
        }

        result = null;
        return false;
    }
}
