using CoreXml.Internal;
using System.Text;

namespace CoreXml.XInclude;

/// <summary>
/// Configures opt-in W3C XInclude 1.0/1.1 processing for <see cref="XmlIncludeProcessor"/>.
/// External resolution is fail-closed by default (<see cref="Resolver"/> is <see langword="null"/>) and never performs implicit I/O.
/// </summary>
public sealed class XmlIncludeOptions
{
    private string _baseUri = string.Empty;
    private XmlVersion _xmlVersion = XmlVersion.Xml10;
    private Xml10Edition _xmlEdition = Xml10Edition.Fifth;
    private int _maxIncludeDepth = 16;
    private int _maxIncludedDocuments = 64;
    private long _maxResourceBytes = 4 * 1024 * 1024;
    private long _maxTotalInputBytes = 16 * 1024 * 1024;
    private long _maxOutputBytes = 16 * 1024 * 1024;
    private int _maxElementDepth = 64;

    /// <summary>
    /// Gets or sets the explicit resolver used to fetch external XInclude resources.
    /// Defaults to <see langword="null"/> (fail-closed: any external <c>href</c> throws a fatal <see cref="XmlProcessingException"/>).
    /// </summary>
    public IXmlIncludeResolver? Resolver { get; init; }

    /// <summary>Gets or sets the base URI of the top-level input document. Defaults to the empty string.</summary>
    public string BaseUri
    {
        get => _baseUri;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _baseUri = value;
        }
    }

    /// <summary>Gets or sets the XML version (<see cref="XmlVersion.Xml10"/> or <see cref="XmlVersion.Xml11"/>). Defaults to <see cref="XmlVersion.Xml10"/>.</summary>
    public XmlVersion XmlVersion
    {
        get => _xmlVersion;
        init
        {
            if (value is not (XmlVersion.Xml10 or XmlVersion.Xml11))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _xmlVersion = value;
        }
    }

    /// <summary>Gets or sets the XML 1.0 edition. Defaults to <see cref="Xml10Edition.Fifth"/>.</summary>
    public Xml10Edition XmlEdition
    {
        get => _xmlEdition;
        init
        {
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _xmlEdition = value;
        }
    }

    /// <summary>Gets or sets an optional <see cref="System.Text.EncodingProvider"/> used when decoding <c>parse="text"</c> or non-UTF-8 included resources.</summary>
    public EncodingProvider? EncodingProvider { get; init; }

    /// <summary>Gets or sets the maximum recursive inclusion nesting depth (1..256). Defaults to 16.</summary>
    public int MaxIncludeDepth
    {
        get => _maxIncludeDepth;
        init
        {
            if (value is < 1 or > 256)
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _maxIncludeDepth = value;
        }
    }

    /// <summary>Gets or sets the maximum total number of included resources per processing run (1..4096). Defaults to 64.</summary>
    public int MaxIncludedDocuments
    {
        get => _maxIncludedDocuments;
        init
        {
            if (value is < 1 or > 4096)
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _maxIncludedDocuments = value;
        }
    }

    /// <summary>Gets or sets the maximum byte size of any single included resource. Defaults to 4 MiB.</summary>
    public long MaxResourceBytes
    {
        get => _maxResourceBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxResourceBytes = value;
        }
    }

    /// <summary>Gets or sets the cumulative byte budget across all included resources in one run. Defaults to 16 MiB.</summary>
    public long MaxTotalInputBytes
    {
        get => _maxTotalInputBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxTotalInputBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum output document size in UTF-8 bytes. Defaults to 16 MiB.</summary>
    public long MaxOutputBytes
    {
        get => _maxOutputBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxOutputBytes = value;
        }
    }

    /// <summary>Gets or sets the maximum element nesting depth in input and output documents (1..1024). Defaults to 64.</summary>
    public int MaxElementDepth
    {
        get => _maxElementDepth;
        init
        {
            if (value is < 1 or > 1024)
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _maxElementDepth = value;
        }
    }

    /// <summary>Gets or sets whether W3C XInclude §4.5.5 <c>xml:base</c> fixup is performed on included top-level elements. Defaults to <see langword="true"/>.</summary>
    public bool FixupBaseUris { get; init; } = true;

    /// <summary>Gets or sets whether W3C XInclude §4.5.6 <c>xml:lang</c> fixup is performed on included top-level elements. Defaults to <see langword="true"/>.</summary>
    public bool FixupLanguage { get; init; } = true;

    /// <summary>Gets or sets whether XInclude 1.1 §4.3 attribute copying and <c>set-xml-id</c> are enabled. Defaults to <see langword="true"/>.</summary>
    public bool AllowAttributeCopying { get; init; } = true;

    internal void Validate()
    {
        if (_xmlVersion == XmlVersion.Xml11 && _xmlEdition == Xml10Edition.Fourth)
            ThrowHelper.ThrowInvalidOperationException("XmlVersion.Xml11 cannot be combined with Xml10Edition.Fourth.");
    }
}
