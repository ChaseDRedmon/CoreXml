namespace System.Text.Xml.DtdInfoset;

/// <summary>
/// Selects the OASIS XML Catalogs 1.1 <c>prefer</c> mode controlling whether <c>public</c> and
/// <c>delegatePublic</c> entries apply when a <c>system</c> identifier is also supplied.
/// </summary>
public enum DtdCatalogPrefer
{
    /// <summary>Public identifiers may match even when a system identifier is present (OASIS default).</summary>
    Public = 0,

    /// <summary>Public identifier entries apply only when no system identifier is present.</summary>
    System = 1,
}

/// <summary>
/// Immutable safety and resource limits enforced when loading OASIS XML Catalogs 1.1 documents.
/// </summary>
public sealed class DtdCatalogLimits
{
    private long _maxCatalogBytes = 4L * 1024 * 1024;
    private int _maxCatalogDepth = 8;
    private int _maxCatalogEntries = 16_384;
    private int _maxCatalogDocuments = 32;

    /// <summary>Gets the shared default catalog limits.</summary>
    public static DtdCatalogLimits Default { get; } = new();

    /// <summary>Gets or initializes the maximum byte size of any single catalog document (default 4 MiB).</summary>
    public long MaxCatalogBytes
    {
        get => _maxCatalogBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxCatalogBytes = value;
        }
    }

    /// <summary>Gets or initializes the maximum nesting depth of <c>group</c>, <c>nextCatalog</c>, and delegate catalogs (default 8; range 1..64).</summary>
    public int MaxCatalogDepth
    {
        get => _maxCatalogDepth;
        init
        {
            if (value is < 1 or > 64)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _maxCatalogDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum total catalog entries parsed across all loaded catalogs (default 16,384; range 1..1,000,000).</summary>
    public int MaxCatalogEntries
    {
        get => _maxCatalogEntries;
        init
        {
            if (value is < 1 or > 1_000_000)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _maxCatalogEntries = value;
        }
    }

    /// <summary>Gets or initializes the maximum distinct catalog documents loaded for one resolver (default 32; range 1..1,024).</summary>
    public int MaxCatalogDocuments
    {
        get => _maxCatalogDocuments;
        init
        {
            if (value is < 1 or > 1_024)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _maxCatalogDocuments = value;
        }
    }
}
