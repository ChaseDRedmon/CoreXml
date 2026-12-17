using System.Text.Xml.Internal;

namespace System.Text.Xml.Dom;

/// <summary>
/// Configures parsing, document base URI (<c>xml:base</c>), and W3C <c>xml:id</c> 1.0 processing
/// for <see cref="XmlDocument"/>.
/// </summary>
public sealed class XmlDocumentOptions
{
    private const int DefaultMaxDocumentBytes = 16 * 1024 * 1024;

    private int _maxDocumentBytes = DefaultMaxDocumentBytes;
    private string _baseUri = string.Empty;
    private XmlIdProcessingMode _xmlIdMode = XmlIdProcessingMode.None;

    /// <summary>Gets or sets the underlying UTF-8 reader options (edition, version, depth, quotas).</summary>
    public Utf8XmlReaderOptions ReaderOptions { get; init; }

    /// <summary>Gets or sets the maximum permitted document size in UTF-8 bytes. Defaults to 16 MiB.</summary>
    public int MaxDocumentBytes
    {
        get => _maxDocumentBytes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxDocumentBytes = value;
        }
    }

    /// <summary>
    /// Gets or sets the base URI of the document entity used to resolve relative <c>xml:base</c>
    /// attributes and URI references on <see cref="XmlElementView"/>. Defaults to the empty string.
    /// </summary>
    public string BaseUri
    {
        get => _baseUri;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _baseUri = value;
        }
    }

    /// <summary>
    /// Gets or sets how W3C <c>xml:id</c> 1.0 attributes are validated and indexed during parsing.
    /// Defaults to <see cref="XmlIdProcessingMode.None"/>.
    /// </summary>
    public XmlIdProcessingMode XmlIdMode
    {
        get => _xmlIdMode;
        init
        {
            if (value is not (XmlIdProcessingMode.None or XmlIdProcessingMode.Index or XmlIdProcessingMode.Strict))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _xmlIdMode = value;
        }
    }
}
