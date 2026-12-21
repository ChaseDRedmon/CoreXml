namespace System.Text.Xml.Catalogs;

/// <summary>
/// <see cref="IXmlExternalResourceResolver"/> adapter backed by a fail-closed <see cref="CatalogRestrictedResolver"/>
/// for opt-in bounded external DTD and entity resolution in <c>System.Text.Xml</c>.
/// </summary>
public sealed class CatalogExternalResourceResolver : IXmlExternalResourceResolver
{
    private readonly CatalogRestrictedResolver _resolver;

    /// <summary>
    /// Initializes a new <see cref="CatalogExternalResourceResolver"/> wrapping <paramref name="resolver"/>.
    /// </summary>
    public CatalogExternalResourceResolver(CatalogRestrictedResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
    }

    /// <summary>
    /// Initializes a new filesystem-restricted <see cref="CatalogExternalResourceResolver"/> confined to <paramref name="rootDirectory"/>.
    /// </summary>
    public CatalogExternalResourceResolver(XmlCatalog catalog, string rootDirectory, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, rootDirectory, options))
    {
    }

    /// <summary>
    /// Initializes a new virtual-container <see cref="CatalogExternalResourceResolver"/> with zero filesystem access.
    /// </summary>
    public CatalogExternalResourceResolver(XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, resourceProvider, options))
    {
    }

    /// <summary>
    /// Gets the underlying <see cref="CatalogRestrictedResolver"/>.
    /// </summary>
    public CatalogRestrictedResolver Resolver => _resolver;

    /// <inheritdoc />
    public XmlExternalResource? Resolve(XmlExternalResourceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string systemId = string.IsNullOrEmpty(request.SystemId) || string.IsNullOrEmpty(request.BaseUri)
            ? request.SystemId
            : XmlCatalogIdentifier.ResolveBaseUri(request.BaseUri, request.SystemId);

        CatalogResolutionStatus status = _resolver.ResolveExternalBytes(request.PublicId, systemId, out ReadOnlyMemory<byte> bytes, out string? resolvedUri);
        if (status == CatalogResolutionStatus.Resolved && resolvedUri is not null)
            return XmlExternalResource.FromBytes(bytes, resolvedUri);
        if (status == CatalogResolutionStatus.MappedNotFound)
            return null;

        if (!string.Equals(systemId, request.SystemId, StringComparison.Ordinal) &&
            _resolver.ResolveExternalBytes(request.PublicId, request.SystemId, out bytes, out resolvedUri) == CatalogResolutionStatus.Resolved &&
            resolvedUri is not null)
        {
            return XmlExternalResource.FromBytes(bytes, resolvedUri);
        }

        return null;
    }

    /// <inheritdoc />
    public ValueTask<XmlExternalResource?> ResolveAsync(XmlExternalResourceRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<XmlExternalResource?>(Resolve(request));
    }
}
