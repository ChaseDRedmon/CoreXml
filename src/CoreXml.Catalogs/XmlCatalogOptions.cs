namespace CoreXml.Catalogs;

/// <summary>
/// Configuration and safety quotas for parsing, compiling, and resolving OASIS XML Catalogs 1.1 documents.
/// </summary>
public sealed class XmlCatalogOptions
{
    private long _maxCatalogBytes = 4L * 1024 * 1024;
    private int _maxEntries = 100_000;
    private int _maxDelegationDepth = 16;
    private int _maxNextCatalogDepth = 16;
    private XmlCatalogPrefer _defaultPrefer = XmlCatalogPrefer.Public;

    /// <summary>
    /// Initializes a new <see cref="XmlCatalogOptions"/> instance with secure default quotas.
    /// </summary>
    public XmlCatalogOptions()
    {
    }

    /// <summary>
    /// Gets or sets the maximum UTF-8 byte count allowed for a single catalog document or resolved resource.
    /// Defaults to <c>4 MiB</c>.
    /// </summary>
    public long MaxCatalogBytes
    {
        get => _maxCatalogBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxCatalogBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum total number of catalog entries accepted while compiling a catalog graph.
    /// Defaults to <c>100,000</c>.
    /// </summary>
    public int MaxEntries
    {
        get => _maxEntries;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxEntries = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum nesting depth for <c>delegatePublic</c>, <c>delegateSystem</c>, and <c>delegateURI</c> chains.
    /// Defaults to <c>16</c>.
    /// </summary>
    public int MaxDelegationDepth
    {
        get => _maxDelegationDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxDelegationDepth = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum nesting depth for <c>nextCatalog</c> chains.
    /// Defaults to <c>16</c>.
    /// </summary>
    public int MaxNextCatalogDepth
    {
        get => _maxNextCatalogDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxNextCatalogDepth = value;
        }
    }

    /// <summary>
    /// Gets or sets the default <c>prefer</c> mode when a <c>&lt;catalog&gt;</c> element omits the <c>prefer</c> attribute.
    /// Defaults to <see cref="XmlCatalogPrefer.Public"/>.
    /// </summary>
    public XmlCatalogPrefer DefaultPrefer
    {
        get => _defaultPrefer;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _defaultPrefer = value;
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether exception messages, inner exceptions, and <see cref="XmlCatalogException.CatalogUri"/>
    /// should omit internal absolute filesystem paths. Defaults to <see langword="true"/>.
    /// </summary>
    public bool PrivacySafeDiagnostics { get; set; } = true;

    /// <summary>
    /// Gets a value indicating whether DTD processing is permitted while parsing catalog files.
    /// Always returns <see langword="false"/>; catalog DTDs are unconditionally prohibited.
    /// </summary>
#pragma warning disable CA1822 // Keep instance read-only property matching XmlCatalogOptions contract.
    public bool AllowDtd => false;
#pragma warning restore CA1822

    internal XmlCatalogOptions Clone() => new()
    {
        MaxCatalogBytes = _maxCatalogBytes,
        MaxEntries = _maxEntries,
        MaxDelegationDepth = _maxDelegationDepth,
        MaxNextCatalogDepth = _maxNextCatalogDepth,
        DefaultPrefer = _defaultPrefer,
        PrivacySafeDiagnostics = PrivacySafeDiagnostics,
    };

    internal string? FormatCatalogUri(string? catalogUri) =>
        PrivacySafeDiagnostics && catalogUri is not null &&
        (Path.IsPathRooted(catalogUri) ||
         (catalogUri.Length > 0 && catalogUri[0] is '/' or '\\') ||
         XmlPathConfinement.IsWindowsDrivePrefix(catalogUri.AsSpan()) ||
         catalogUri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            ? null
            : catalogUri;
}
