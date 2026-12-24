using System.Runtime.InteropServices;

namespace CoreXml;

/// <summary>
/// Selects how <see cref="XmlSerializer.SerializeAsyncEnumerable{T}(System.IO.Stream, System.Collections.Generic.IAsyncEnumerable{T}, XmlAsyncSequenceMode, XmlSerializerOptions?, System.Threading.CancellationToken)"/>
/// and its <see cref="System.IO.Pipelines.PipeWriter"/> overloads frame asynchronous sequences into XML output.
/// </summary>
public enum XmlAsyncSequenceMode
{
    /// <summary>
    /// Emits a single well-formed XML 1.0 document wrapping sequence elements inside a root container element
    /// (<c>&lt;List&gt;&lt;Item&gt;...&lt;/Item&gt;&lt;/List&gt;</c>), compatible with <see cref="XmlSerializer.Deserialize{T}(string, XmlSerializerOptions?)"/>
    /// for <see cref="System.Collections.Generic.List{T}"/> and <see cref="XmlSerializer.DeserializeAsyncEnumerable{T}(System.IO.Stream, XmlSerializerOptions?, System.Threading.CancellationToken)"/>.
    /// </summary>
    WrappedDocument = 0,

    /// <summary>
    /// Emits zero or more independent well-formed UTF-8 XML 1.0 documents, each prefixed by the ASCII Record Separator
    /// byte (<c>0x1E</c>, RFC 7464-style framing). Because <c>0x1E</c> is strictly forbidden inside XML 1.0 documents,
    /// frames never collide with XML text, attributes, indentation, or CDATA, and never pretend multiple roots are one document.
    /// </summary>
    FramedDocuments = 1,
}

/// <summary>
/// Configures quotas, XML 1.0 edition, namespace mode, and lexical mode for <see cref="Utf8XmlWriter"/>
/// and <see cref="Utf8XmlStreamWriter"/> construction and reuse via <c>Reset</c>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public struct XmlWriterOptions
{
    internal const int DefaultMaxDepth = 64;
    internal const int DefaultMaxNameLength = 1024;
    internal const int DefaultMaxAttributes = 256;
    internal const long DefaultMaxDocumentBytes = 16 * 1024 * 1024;

    private byte _xmlEdition;
    private byte _xmlVersion;
    private int _maxDepth;
    private int _maxNameLength;
    private int _maxAttributesEncoded;
    private int _maxNamespaceDeclarations;
    private long _maxDocumentBytes;

    /// <summary>Selects the XML 1.0 name and declaration repertoire. Defaults to <see cref="Xml10Edition.Fifth"/>.</summary>
    public Xml10Edition XmlEdition
    {
        readonly get => _xmlEdition == 0 ? Xml10Edition.Fifth : (Xml10Edition)_xmlEdition;
        set
        {
            if (value is not (Xml10Edition.Fourth or Xml10Edition.Fifth))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _xmlEdition = (byte)value;
        }
    }

    /// <summary>Selects the XML version (<see cref="XmlVersion.Xml10"/> or <see cref="XmlVersion.Xml11"/>). Defaults to <see cref="XmlVersion.Xml10"/>.</summary>
    public XmlVersion XmlVersion
    {
        readonly get => (XmlVersion)_xmlVersion;
        set
        {
            if (value is not (XmlVersion.Xml10 or XmlVersion.Xml11))
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _xmlVersion = (byte)value;
        }
    }

    internal readonly bool IsXml11 => _xmlVersion == (byte)XmlVersion.Xml11;

    /// <summary>Maximum element nesting depth. Zero selects the default (64).</summary>
    public int MaxDepth
    {
        readonly get => _maxDepth == 0 ? DefaultMaxDepth : _maxDepth;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 4096);
            _maxDepth = value;
        }
    }

    /// <summary>Maximum XML name length in UTF-16 code units. Zero selects the default (1024).</summary>
    public int MaxNameLength
    {
        readonly get => _maxNameLength == 0 ? DefaultMaxNameLength : _maxNameLength;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxNameLength = value;
        }
    }

    /// <summary>Maximum attributes permitted on each element (zero forbids all attributes). Defaults to 256.</summary>
    public int MaxAttributes
    {
        readonly get => _maxAttributesEncoded == 0 ? DefaultMaxAttributes : _maxAttributesEncoded - 1;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (value == int.MaxValue)
                ThrowHelper.ThrowArgumentOutOfRangeException(nameof(value));
            _maxAttributesEncoded = value + 1;
        }
    }

    /// <summary>
    /// Maximum XML namespace declarations (<c>xmlns</c> / <c>xmlns:*</c>) permitted on each element when
    /// <see cref="NamespaceMode"/> is enabled. Zero (the default) shares the <see cref="MaxAttributes"/> budget;
    /// setting a positive value enforces an independent namespace-declaration budget separate from regular attributes.
    /// </summary>
    public int MaxNamespaceDeclarations
    {
        readonly get => _maxNamespaceDeclarations;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxNamespaceDeclarations = value;
        }
    }

    /// <summary>Maximum emitted UTF-8 bytes including markup and escaping. Zero selects the default (16 MiB).</summary>
    public long MaxDocumentBytes
    {
        readonly get => _maxDocumentBytes == 0 ? DefaultMaxDocumentBytes : _maxDocumentBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxDocumentBytes = value;
        }
    }

    /// <summary>Enables XML Namespaces 1.0 QName validation and explicit xmlns scope tracking. Defaults to <see langword="false"/>.</summary>
    public bool NamespaceMode { get; set; }

    /// <summary>Enables validated comments, processing instructions, CDATA sections, and typed XML declarations. Defaults to <see langword="false"/>.</summary>
    public bool LexicalMode { get; set; }

    /// <summary>
    /// Enables well-balanced external general parsed entity / fragment writing: permits zero or more top-level elements,
    /// top-level text/CDATA/comments/PIs, and inherited namespace bindings without emitting a synthetic wrapper element.
    /// Forbids XML declarations. Defaults to <see langword="false"/>.
    /// </summary>
    public bool FragmentMode { get; set; }

    /// <summary>
    /// Enables active-chunk sink buffering on <see cref="Utf8XmlWriter"/>. When <see langword="false"/> (the default),
    /// every write advances the underlying <see cref="System.Buffers.IBufferWriter{T}"/> immediately with no
    /// <see cref="Utf8XmlWriter.Flush()"/> call required. When <see langword="true"/>, the writer caches the active
    /// chunk obtained via <see cref="System.Buffers.IBufferWriter{T}.GetMemory(int)"/> across token writes and commits
    /// bytes when the chunk fills, when <see cref="Utf8XmlWriter.Flush()"/> is called, or when
    /// <see cref="Utf8XmlWriter.Complete()"/> succeeds.
    /// </summary>
    public bool BufferedOutput { get; set; }

    internal readonly bool IsFourthEdition => XmlEditionPolicy.IsFourth(XmlEdition);
}
