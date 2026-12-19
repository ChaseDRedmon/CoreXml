namespace System.Text.Xml.DtdInfoset;

/// <summary>
/// Configures opt-in bounded DTD Infoset parsing for <see cref="DtdInfosetReader"/>.
/// </summary>
public sealed class DtdInfosetOptions
{
    private XmlExternalDtdLimits _externalDtdLimits = XmlExternalDtdLimits.Default;
    private string _baseUri = string.Empty;
    private int _maxDepth = 64;
    private long _maxCharactersInDocument = 16L * 1024 * 1024;
    private long _maxCharactersFromEntities = 1024L * 1024;
    private int _maxOutputBytes = 32 * 1024 * 1024;
    private int _maxRecordedDefaultAttributes = 65_536;
    private Xml10Edition _xmlEdition = Xml10Edition.Fifth;
    private XmlVersion _xmlVersion = XmlVersion.Xml10;

    /// <summary>Gets or initializes the optional external DTD/entity resolver. Defaults to <see langword="null"/> (fail-closed).</summary>
    public IXmlExternalResourceResolver? ExternalDtdResolver { get; init; }

    /// <summary>Gets or initializes the external DTD resource limits enforced by core <see cref="System.Text.Xml"/>.</summary>
    public XmlExternalDtdLimits ExternalDtdLimits
    {
        get => _externalDtdLimits;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _externalDtdLimits = value;
        }
    }

    /// <summary>
    /// Gets or initializes an optional bounded allowlist of named character entities.
    /// </summary>
    /// <remarks>
    /// Pairing a non-empty table with an opaque custom <see cref="IXmlExternalResourceResolver"/> (other than
    /// <see cref="CatalogJailedDtdResolver"/> or <see cref="System.Text.Xml.Catalogs.CatalogExternalResourceResolver"/>)
    /// uses an in-memory wrapper subset, requiring
    /// <see cref="XmlExternalDtdLimits.MaxExternalResources"/> &gt;= 2 and
    /// <see cref="XmlExternalDtdLimits.MaxExternalEntityDepth"/> &gt;= 2.
    /// Pairing a non-ASCII custom table with a non-UTF-8 ASCII-compatible external DTD uses the same extra
    /// resource slot and nesting depth via a parameter-entity fallback.
    /// </remarks>
    public DtdNamedEntityTable? NamedEntityTable { get; init; }

    /// <summary>Gets or initializes whether internal DTD subsets (<c>[...]</c>) are permitted. Defaults to <see langword="true"/>.</summary>
    public bool AllowInternalSubset { get; init; } = true;

    /// <summary>Gets or initializes whether DTD-defaulted and <c>#FIXED</c> attributes are emitted and recorded. Defaults to <see langword="true"/>.</summary>
    public bool IncludeDefaultAttributes { get; init; } = true;

    /// <summary>Gets or initializes whether <c>ISO-8859-1</c> and <c>Windows-1252</c> encodings are permitted for input documents and external DTD resources. Defaults to <see langword="false"/>.</summary>
    public bool AllowLatin1AndWindows1252 { get; init; }

    /// <summary>Gets or initializes the document base URI supplied to core parsing and resolution. Defaults to <see cref="string.Empty"/>.</summary>
    public string BaseUri
    {
        get => _baseUri;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _baseUri = value;
        }
    }

    /// <summary>Gets or initializes the maximum element nesting depth (default 64).</summary>
    public int MaxDepth
    {
        get => _maxDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum document characters admitted by core parsing (default 16 MiB).</summary>
    public long MaxCharactersInDocument
    {
        get => _maxCharactersInDocument;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxCharactersInDocument = value;
        }
    }

    /// <summary>Gets or initializes the maximum expanded entity characters admitted by core parsing (default 1 MiB).</summary>
    public long MaxCharactersFromEntities
    {
        get => _maxCharactersFromEntities;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxCharactersFromEntities = value;
        }
    }

    /// <summary>Gets or initializes the maximum materialized DTD-free UTF-8 output bytes (default 32 MiB).</summary>
    public int MaxOutputBytes
    {
        get => _maxOutputBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxOutputBytes = value;
        }
    }

    /// <summary>Gets or initializes the maximum number of defaulted attribute occurrences recorded in <see cref="DtdInfosetDocument.DefaultedAttributes"/> (default 65,536).</summary>
    public int MaxRecordedDefaultAttributes
    {
        get => _maxRecordedDefaultAttributes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxRecordedDefaultAttributes = value;
        }
    }

    /// <summary>Gets or initializes the XML 1.0 edition (default <see cref="Xml10Edition.Fifth"/>).</summary>
    public Xml10Edition XmlEdition
    {
        get => _xmlEdition;
        init
        {
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _xmlEdition = value;
        }
    }

    /// <summary>Gets or initializes the XML version (default <see cref="XmlVersion.Xml10"/>).</summary>
    public XmlVersion XmlVersion
    {
        get => _xmlVersion;
        init
        {
            if (value is not (XmlVersion.Xml10 or XmlVersion.Xml11))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _xmlVersion = value;
        }
    }

    internal void Validate()
    {
        if (XmlVersion == XmlVersion.Xml11 && XmlEdition == Xml10Edition.Fourth)
        {
            throw new InvalidOperationException("XML 1.1 cannot be combined with XML 1.0 Fourth Edition.");
        }
    }
}
