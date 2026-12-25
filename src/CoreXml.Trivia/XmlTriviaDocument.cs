using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace CoreXml.Trivia;

/// <summary>
/// Immutable, lossless, trivia-preserving UTF-8 XML document whose compact struct-backed spans partition every byte
/// of <see cref="SourceUtf8"/> without gaps, enabling exact byte-for-byte round-tripping and minimal-diff patching.
/// </summary>
public sealed class XmlTriviaDocument
{
    private readonly byte[] _sourceBytes;
    private readonly NodeRecord[] _nodes;
    private readonly ElementRecord[] _elements;
    private readonly AttributeRecord[] _attributes;
    private readonly int[] _childIndices;
    private readonly int[] _prologIndices;
    private readonly int[] _epilogIndices;
    private readonly PiRecord[] _pis;
    private readonly Dictionary<int, RareElementTrivia>? _rareElements;
    private readonly Dictionary<int, (int AttrCount, int ChildCount)>? _overflowCounts;
    private readonly DeclarationRecord? _declarationRecord;
    private readonly int _rootElementIndex;

    private XmlTriviaDeclaration? _declaration;
    private XmlTriviaElement? _root;
    private IReadOnlyList<XmlTriviaNode>? _prologView;
    private IReadOnlyList<XmlTriviaNode>? _epilogView;

    private XmlTriviaDocument(byte[] sourceBytes, XmlTriviaOptions options, XmlTriviaScanner.ScanResult scan)
    {
        _sourceBytes = sourceBytes;
        Options = options;
        SourceUtf8 = sourceBytes;

        HasUtf8Bom = scan.HasUtf8Bom;
        BomSpan = scan.BomSpan;
        _declarationRecord = scan.Declaration;
        _nodes = scan.Nodes;
        _elements = scan.Elements;
        _attributes = scan.Attributes;
        _childIndices = scan.ChildIndices;
        _prologIndices = scan.PrologIndices;
        _epilogIndices = scan.EpilogIndices;
        _pis = scan.Pis;
        _rareElements = scan.RareElements;
        _overflowCounts = scan.OverflowCounts;
        _rootElementIndex = scan.RootElementIndex;
    }

    /// <summary>Gets the immutable UTF-8 source buffer backing all node spans.</summary>
    public ReadOnlyMemory<byte> SourceUtf8 { get; }

    /// <summary>Gets a value indicating whether the source begins with a UTF-8 byte order mark (<c>EF BB BF</c>).</summary>
    public bool HasUtf8Bom { get; }

    /// <summary>Gets the UTF-8 byte span of the BOM (<c>[0..3)</c> if present, otherwise empty).</summary>
    public XmlTriviaSpan BomSpan { get; }

    /// <summary>Gets the optional XML declaration node, or <see langword="null"/> if absent.</summary>
    public XmlTriviaDeclaration? Declaration
    {
        get
        {
            if (_declaration is not null)
            {
                return _declaration;
            }

            if (_declarationRecord is not DeclarationRecord rec)
            {
                return null;
            }

            return _declaration = new XmlTriviaDeclaration(
                this,
                rec.FullSpan,
                rec.VersionSpan,
                rec.VersionQuoteChar,
                rec.EncodingSpan,
                rec.EncodingQuoteChar,
                rec.StandaloneSpan,
                rec.StandaloneQuoteChar);
        }
    }

    /// <summary>
    /// Gets all prolog nodes appearing before <see cref="Root"/> in document order
    /// (including <see cref="Declaration"/> if present, comments, processing instructions, and whitespace).
    /// </summary>
    public IReadOnlyList<XmlTriviaNode> PrologNodes =>
        _prologView ??= _prologIndices.Length == 0
            ? []
            : new NodeListView(this, _prologIndices, 0, _prologIndices.Length, parentElementIndex: -1);

    /// <summary>Gets the root element of the document.</summary>
    public XmlTriviaElement Root => _root ??= new XmlTriviaElement(this, _rootElementIndex);

    /// <summary>
    /// Gets all epilog nodes appearing after <see cref="Root"/> in document order
    /// (comments, processing instructions, and whitespace).
    /// </summary>
    public IReadOnlyList<XmlTriviaNode> EpilogNodes =>
        _epilogView ??= _epilogIndices.Length == 0
            ? []
            : new NodeListView(this, _epilogIndices, 0, _epilogIndices.Length, parentElementIndex: -1);

    /// <summary>Gets the effective <see cref="XmlTriviaOptions"/> used to parse this document.</summary>
    public XmlTriviaOptions Options { get; }

    internal byte[] RawBuffer => _sourceBytes;
    internal NodeRecord[] Nodes => _nodes;
    internal ElementRecord[] Elements => _elements;
    internal AttributeRecord[] Attributes => _attributes;
    internal int[] ChildIndices => _childIndices;

    /// <summary>
    /// Parses and strictly validates a UTF-8 XML document span in a single pass using <see cref="Utf8XmlReader"/>,
    /// building a lossless struct-backed byte-span tree.
    /// </summary>
    /// <param name="utf8Xml">The UTF-8 encoded XML document bytes.</param>
    /// <param name="options">Optional parsing and security quotas. DTDs are always rejected.</param>
    public static XmlTriviaDocument Parse(ReadOnlySpan<byte> utf8Xml, XmlTriviaOptions options = default)
    {
        XmlTriviaScanner.ScanResult scan = XmlTriviaScanner.ValidateAndScan(utf8Xml, options);
        byte[] copy = utf8Xml.ToArray();
        return new XmlTriviaDocument(copy, options, scan);
    }

    /// <summary>
    /// Parses and strictly validates a UTF-8 XML document memory buffer in a single pass using <see cref="Utf8XmlReader"/>,
    /// copying the input to preserve immutability and building a lossless struct-backed byte-span tree.
    /// </summary>
    /// <param name="utf8Xml">The UTF-8 encoded XML document bytes.</param>
    /// <param name="options">Optional parsing and security quotas. DTDs are always rejected.</param>
    public static XmlTriviaDocument Parse(ReadOnlyMemory<byte> utf8Xml, XmlTriviaOptions options = default) =>
        Parse(utf8Xml.Span, options);

    /// <summary>
    /// Encodes <paramref name="xml"/> as strict UTF-8, validates it in a single pass using <see cref="Utf8XmlReader"/>,
    /// and builds a lossless struct-backed byte-span tree.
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

        if (xml.Length > 0 && xml[0] == '\uFEFF')
        {
            throw new FormatException("Leading U+FEFF (BOM) is not permitted in a string XML input.");
        }

        byte[] utf8 = XmlTriviaTextCodec.EncodeStrictUtf8(xml);
        XmlTriviaScanner.ScanResult scan = XmlTriviaScanner.ValidateAndScan(utf8, options, allowBom: false);
        return new XmlTriviaDocument(utf8, options, scan);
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

    /// <summary>Detects the document's dominant line ending (<c>"\r\n"</c> or <c>"\n"</c>) from the first newline byte.</summary>
    public string DetectNewline()
    {
        ReadOnlySpan<byte> bytes = SourceUtf8.Span;
        int idx = bytes.IndexOf((byte)'\n');
        return idx > 0 && bytes[idx - 1] == (byte)'\r' ? "\r\n" : "\n";
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal XmlTriviaElement? GetElementOrNull(int elementIndex)
    {
        if (elementIndex < 0)
        {
            return null;
        }

        return elementIndex == _rootElementIndex ? Root : new XmlTriviaElement(this, elementIndex);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal XmlTriviaElement GetElement(int elementIndex) =>
        elementIndex == _rootElementIndex ? Root : new XmlTriviaElement(this, elementIndex);

    internal XmlTriviaNode MaterializeNode(int nodeIndex, int parentElementIndex)
    {
        ref readonly NodeRecord node = ref _nodes[nodeIndex];
        return node.Kind switch
        {
            XmlTriviaNodeKind.Declaration => Declaration!,
            XmlTriviaNodeKind.Element => GetElement(node.DataIndex),
            XmlTriviaNodeKind.Text => new XmlTriviaText(this, parentElementIndex, node.FullSpan),
            XmlTriviaNodeKind.CData => new XmlTriviaCData(
                this,
                parentElementIndex,
                node.FullSpan,
                new XmlTriviaSpan(node.Start + 9, node.Length - 12)),
            XmlTriviaNodeKind.Comment => new XmlTriviaComment(
                this,
                parentElementIndex,
                node.FullSpan,
                new XmlTriviaSpan(node.Start + 4, node.Length - 7)),
            XmlTriviaNodeKind.ProcessingInstruction => MaterializePi(in node, parentElementIndex),
            XmlTriviaNodeKind.Whitespace => new XmlTriviaWhitespace(this, parentElementIndex, node.FullSpan),
            _ => throw new InvalidOperationException($"Unknown node kind: {node.Kind}."),
        };
    }

    private XmlTriviaProcessingInstruction MaterializePi(in NodeRecord node, int parentElementIndex)
    {
        ref readonly PiRecord pi = ref _pis[node.DataIndex];
        return new XmlTriviaProcessingInstruction(
            this,
            parentElementIndex,
            node.FullSpan,
            new XmlTriviaSpan(node.Start + 2, pi.TargetLength),
            new XmlTriviaSpan(pi.DataStart, pi.DataLength));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal XmlTriviaAttribute MaterializeAttribute(int attrIndex, int parentElementIndex) =>
        new(this, parentElementIndex, attrIndex);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetElementAttrCount(int elementIndex)
    {
        int raw = _elements[elementIndex].RawAttrCount;
        return raw == ElementRecord.CountOverflowSentinel ? _overflowCounts![elementIndex].AttrCount : raw;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int GetElementChildCount(int elementIndex)
    {
        int raw = _elements[elementIndex].RawChildCount;
        return raw == ElementRecord.CountOverflowSentinel ? _overflowCounts![elementIndex].ChildCount : raw;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal RareElementTrivia GetRareTrivia(int elementIndex) => _rareElements![elementIndex];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ReadOnlySpan<byte> GetElementNameUtf8Span(int elementIndex)
    {
        ref readonly ElementRecord elem = ref _elements[elementIndex];
        int start = _nodes[elem.NodeIndex].Start + 1;
        return _sourceBytes.AsSpan(start, elem.NameLength);
    }

    internal int GetElementDepth(int elementIndex)
    {
        int depth = 0;
        int current = elementIndex;
        while (current >= 0)
        {
            depth++;
            current = _elements[current].ParentElement;
        }

        return depth;
    }
}
