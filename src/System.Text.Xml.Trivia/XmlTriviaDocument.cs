using System.Buffers;
using System.Globalization;

namespace System.Text.Xml.Trivia;

/// <summary>
/// Immutable, lossless, trivia-preserving UTF-8 XML document whose spans partition every byte of
/// <see cref="SourceUtf8"/> without gaps, enabling exact byte-for-byte round-tripping and minimal-diff patching.
/// </summary>
public sealed class XmlTriviaDocument
{
    private readonly byte[] _sourceBytes;

    private XmlTriviaDocument(byte[] sourceBytes, XmlTriviaOptions options)
    {
        _sourceBytes = sourceBytes;
        Options = options;
        SourceUtf8 = sourceBytes;

        XmlTriviaScanner.ScanResult scan = XmlTriviaScanner.Scan(this, sourceBytes, options.XmlVersion == XmlVersion.Xml11);
        HasUtf8Bom = scan.HasUtf8Bom;
        BomSpan = scan.BomSpan;
        Declaration = scan.Declaration;
        PrologNodes = scan.PrologNodes;
        Root = scan.Root;
        EpilogNodes = scan.EpilogNodes;
    }

    /// <summary>Gets the immutable UTF-8 source buffer backing all node spans.</summary>
    public ReadOnlyMemory<byte> SourceUtf8 { get; }

    /// <summary>Gets a value indicating whether the source begins with a UTF-8 byte order mark (<c>EF BB BF</c>).</summary>
    public bool HasUtf8Bom { get; }

    /// <summary>Gets the UTF-8 byte span of the BOM (<c>[0..3)</c> if present, otherwise empty).</summary>
    public XmlTriviaSpan BomSpan { get; }

    /// <summary>Gets the optional XML declaration node, or <see langword="null"/> if absent.</summary>
    public XmlTriviaDeclaration? Declaration { get; }

    /// <summary>
    /// Gets all prolog nodes appearing before <see cref="Root"/> in document order
    /// (including <see cref="Declaration"/> if present, comments, processing instructions, and whitespace).
    /// </summary>
    public IReadOnlyList<XmlTriviaNode> PrologNodes { get; }

    /// <summary>Gets the root element of the document.</summary>
    public XmlTriviaElement Root { get; }

    /// <summary>
    /// Gets all epilog nodes appearing after <see cref="Root"/> in document order
    /// (comments, processing instructions, and whitespace).
    /// </summary>
    public IReadOnlyList<XmlTriviaNode> EpilogNodes { get; }

    /// <summary>Gets the effective <see cref="XmlTriviaOptions"/> used to parse this document.</summary>
    public XmlTriviaOptions Options { get; }

    internal byte[] RawBuffer => _sourceBytes;

    /// <summary>
    /// Parses and strictly validates a UTF-8 XML document span using <see cref="Utf8XmlReader"/>,
    /// building a lossless byte-span tree.
    /// </summary>
    /// <param name="utf8Xml">The UTF-8 encoded XML document bytes.</param>
    /// <param name="options">Optional parsing and security quotas. DTDs are always rejected.</param>
    public static XmlTriviaDocument Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default)
    {
        XmlTriviaScanner.ValidateDocument(utf8Xml, options);
        byte[] copy = utf8Xml.ToArray();
        return new XmlTriviaDocument(copy, options);
    }

    /// <summary>
    /// Parses and strictly validates a UTF-8 XML document memory buffer using <see cref="Utf8XmlReader"/>,
    /// copying the input to preserve immutability and building a lossless byte-span tree.
    /// </summary>
    /// <param name="utf8Xml">The UTF-8 encoded XML document bytes.</param>
    /// <param name="options">Optional parsing and security quotas. DTDs are always rejected.</param>
    public static XmlTriviaDocument Parse(ReadOnlyMemory<byte> utf8Xml, XmlTriviaOptions options = default) =>
        Parse(utf8Xml.Span, options);

    /// <summary>
    /// Encodes <paramref name="xml"/> as strict UTF-8, validates it using <see cref="Utf8XmlReader"/>,
    /// and builds a lossless byte-span tree.
    /// </summary>
    /// <param name="xml">The XML document text.</param>
    /// <param name="options">Optional parsing and security quotas. DTDs are always rejected.</param>
    public static XmlTriviaDocument Parse(string xml, XmlTriviaOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(xml);
        // Quick conservative upper bound check before encoding to avoid huge allocations on oversized strings.
        if (xml.Length > options.MaxInputBytes)
        {
            throw new XmlProcessingException(
                string.Create(CultureInfo.InvariantCulture, $"Input character length {xml.Length} exceeds MaxInputBytes limit of {options.MaxInputBytes}."),
                XmlProcessingFailureKind.MaxSizeExceeded);
        }

        byte[] utf8 = XmlTriviaTextCodec.EncodeStrictUtf8(xml);
        XmlTriviaScanner.ValidateDocument(utf8, options);
        return new XmlTriviaDocument(utf8, options);
    }

    /// <summary>Writes the exact untouched UTF-8 source bytes to <paramref name="destination"/>.</summary>
    public void Save(IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Write(_sourceBytes);
    }

    /// <summary>Returns a copy of the exact untouched UTF-8 source bytes.</summary>
    public byte[] ToUtf8Bytes() => _sourceBytes.ToArray();

    /// <summary>Decodes the exact untouched UTF-8 source bytes (without emitting a BOM character) as a string.</summary>
    public string ToXmlString()
    {
        int start = HasUtf8Bom ? 3 : 0;
        return XmlTriviaTextCodec.DecodeStrictUtf8(_sourceBytes.AsSpan(start));
    }
}
