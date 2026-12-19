using System.Text.Xml.Schema;

namespace System.Text.Xml.Catalogs;

/// <summary>
/// <see cref="IXmlSchemaResolver"/> adapter backed by a fail-closed <see cref="CatalogRestrictedResolver"/>,
/// enabling offline W3C XSD 1.0 compilation through <see cref="XmlSchemaSet"/> with zero network I/O.
/// </summary>
public sealed class CatalogSchemaResolver : IXmlSchemaResolver
{
    private readonly CatalogRestrictedResolver _resolver;

    /// <summary>
    /// Initializes a new <see cref="CatalogSchemaResolver"/> wrapping <paramref name="resolver"/>.
    /// </summary>
    public CatalogSchemaResolver(CatalogRestrictedResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = resolver;
    }

    /// <summary>
    /// Initializes a new filesystem-restricted <see cref="CatalogSchemaResolver"/> confined to <paramref name="rootDirectory"/>.
    /// </summary>
    public CatalogSchemaResolver(XmlCatalog catalog, string rootDirectory, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, rootDirectory, options))
    {
    }

    /// <summary>
    /// Initializes a new virtual-container <see cref="CatalogSchemaResolver"/> with zero filesystem access.
    /// </summary>
    public CatalogSchemaResolver(XmlCatalog catalog, Func<string, ReadOnlyMemory<byte>?> resourceProvider, XmlCatalogOptions? options = null)
        : this(new CatalogRestrictedResolver(catalog, resourceProvider, options))
    {
    }

    /// <summary>
    /// Gets the underlying <see cref="CatalogRestrictedResolver"/>.
    /// </summary>
    public CatalogRestrictedResolver Resolver => _resolver;

    /// <inheritdoc />
    public ReadOnlyMemory<byte>? ResolveSchema(string? targetNamespace, string? schemaLocation)
    {
        if (!string.IsNullOrEmpty(schemaLocation))
        {
            if (_resolver.TryResolveUriBytes(schemaLocation, out ReadOnlyMemory<byte> bytes, out _))
                return bytes;

            if (_resolver.TryResolveSystemBytes(schemaLocation, out bytes, out _))
                return bytes;
        }

        if (!string.IsNullOrEmpty(targetNamespace))
        {
            if (_resolver.TryResolveUriBytes(targetNamespace, out ReadOnlyMemory<byte> bytes, out _))
                return bytes;

            if (_resolver.TryResolvePublicBytes(targetNamespace, out bytes, out _))
                return bytes;
        }

        return null;
    }
}
