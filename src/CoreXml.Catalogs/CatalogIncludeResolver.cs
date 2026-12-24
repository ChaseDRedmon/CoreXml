using CoreXml.XInclude;

namespace CoreXml.Catalogs;

/// <summary>
/// <see cref="IXmlIncludeResolver"/> adapter backed by a fail-closed <see cref="CatalogRestrictedResolver"/>
/// for offline XInclude 1.0/1.1 resolution through <see cref="XmlIncludeProcessor"/>.
/// </summary>
public sealed class CatalogIncludeResolver : IXmlIncludeResolver
{
    private readonly CatalogRestrictedResolver _resolver;

    /// <summary>
    /// Initializes a new <see cref="CatalogIncludeResolver"/> wrapping <paramref name="resolver"/>.
    /// </summary>
    public CatalogIncludeResolver(CatalogRestrictedResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
    }

    /// <summary>
    /// Initializes a new filesystem-restricted <see cref="CatalogIncludeResolver"/> confined to <paramref name="rootDirectory"/>.
    /// </summary>
    public CatalogIncludeResolver(XmlCatalog catalog, string rootDirectory, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, rootDirectory, options))
    {
    }

    /// <summary>
    /// Initializes a new virtual-container <see cref="CatalogIncludeResolver"/> with zero filesystem access.
    /// </summary>
    public CatalogIncludeResolver(XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, resourceProvider, options))
    {
    }

    /// <summary>
    /// Gets the underlying <see cref="CatalogRestrictedResolver"/>.
    /// </summary>
    public CatalogRestrictedResolver Resolver => _resolver;

    /// <inheritdoc />
    public XmlIncludeResource? Resolve(XmlIncludeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.IsNullOrEmpty(request.ResolvedUri))
        {
            CatalogResolutionStatus status = _resolver.ResolveUriBytesLogical(request.ResolvedUri, out ReadOnlyMemory<byte> bytes, out string? resolvedUri);
            if (status == CatalogResolutionStatus.Resolved && resolvedUri is not null)
            {
                return XmlIncludeResource.FromBytes(bytes, resolvedUri);
            }

            if (status == CatalogResolutionStatus.MappedNotFound)
            {
                return null;
            }
        }

        if (!string.IsNullOrEmpty(request.Href) &&
            !string.Equals(request.Href, request.ResolvedUri, StringComparison.Ordinal) &&
            _resolver.ResolveUriBytesLogical(request.Href, out ReadOnlyMemory<byte> hrefBytes, out string? hrefResolvedUri) == CatalogResolutionStatus.Resolved &&
            hrefResolvedUri is not null)
        {
            return XmlIncludeResource.FromBytes(hrefBytes, hrefResolvedUri);
        }

        return null;
    }

    /// <inheritdoc />
    public ValueTask<XmlIncludeResource?> ResolveAsync(XmlIncludeRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<XmlIncludeResource?>(Resolve(request));
    }
}
