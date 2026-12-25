using System.Buffers;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml.Trivia;

/// <summary>Identifies the concrete kind of an <see cref="XmlTriviaNode"/>.</summary>
public enum XmlTriviaNodeKind : byte
{
    /// <summary>An XML declaration (<c>&lt;?xml ... ?&gt;</c>).</summary>
    Declaration = 1,

    /// <summary>An XML element (<c>&lt;Name ...&gt;...&lt;/Name&gt;</c> or <c>&lt;Name .../&gt;</c>).</summary>
    Element = 2,

    /// <summary>An XML attribute inside an element start tag.</summary>
    Attribute = 3,

    /// <summary>Character data inside an element containing non-whitespace characters or entity references.</summary>
    Text = 4,

    /// <summary>A CDATA section (<c>&lt;![CDATA[...]]&gt;</c>).</summary>
    CData = 5,

    /// <summary>An XML comment (<c>&lt;!--...--&gt;</c>).</summary>
    Comment = 6,

    /// <summary>A processing instruction (<c>&lt;?target data?&gt;</c>).</summary>
    ProcessingInstruction = 7,

    /// <summary>A run of XML whitespace bytes (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>).</summary>
    Whitespace = 8,
}

/// <summary>
/// Base class for all lossless UTF-8 span-backed nodes in an <see cref="XmlTriviaDocument"/>.
/// Every node maps to an exact byte range <see cref="FullSpan"/> within <see cref="OwnerDocument"/>.
/// </summary>
public abstract class XmlTriviaNode
{
    private readonly int _parentElementIndex;

    private protected XmlTriviaNode(XmlTriviaDocument ownerDocument, int parentElementIndex, XmlTriviaSpan fullSpan)
    {
        OwnerDocument = ownerDocument;
        _parentElementIndex = parentElementIndex;
        FullSpan = fullSpan;
    }

    /// <summary>Gets the kind of this node.</summary>
    public abstract XmlTriviaNodeKind Kind { get; }

    /// <summary>Gets the owning <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument OwnerDocument { get; }

    internal int ParentElementIndex => _parentElementIndex;

    /// <summary>Gets the parent element, or <see langword="null"/> for document-level nodes and the root element.</summary>
    public XmlTriviaElement? Parent => OwnerDocument.GetElementOrNull(_parentElementIndex);

    /// <summary>Gets the exact UTF-8 byte span covering this node in <see cref="XmlTriviaDocument.SourceUtf8"/>.</summary>
    public XmlTriviaSpan FullSpan { get; internal set; }

    /// <summary>Gets the raw UTF-8 byte slice corresponding to <see cref="FullSpan"/>.</summary>
    public ReadOnlySpan<byte> RawUtf8Span => FullSpan.Slice(OwnerDocument.SourceUtf8.Span);

    /// <summary>Decodes and returns the exact raw XML text covered by <see cref="FullSpan"/>.</summary>
    public string GetRawXml() => FullSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);
}

/// <summary>Represents the optional XML declaration (<c>&lt;?xml ... ?&gt;</c>) at the start of a document.</summary>
public sealed class XmlTriviaDeclaration : XmlTriviaNode
{
    private string? _version;
    private string? _encoding;
    private string? _standalone;

    internal XmlTriviaDeclaration(
        XmlTriviaDocument ownerDocument,
        XmlTriviaSpan fullSpan,
        XmlTriviaSpan versionSpan,
        char versionQuoteChar,
        XmlTriviaSpan encodingSpan,
        char? encodingQuoteChar,
        XmlTriviaSpan standaloneSpan,
        char? standaloneQuoteChar)
        : base(ownerDocument, parentElementIndex: -1, fullSpan)
    {
        VersionSpan = versionSpan;
        VersionQuoteChar = versionQuoteChar;
        EncodingSpan = encodingSpan;
        EncodingQuoteChar = encodingQuoteChar;
        StandaloneSpan = standaloneSpan;
        StandaloneQuoteChar = standaloneQuoteChar;
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Declaration;

    /// <summary>Gets the UTF-8 byte span of the <c>version</c> pseudo-attribute value (excluding quotes).</summary>
    public XmlTriviaSpan VersionSpan { get; }

    /// <summary>Gets the quote character (<c>'</c> or <c>"</c>) used for the <c>version</c> pseudo-attribute.</summary>
    public char VersionQuoteChar { get; }

    /// <summary>Gets the UTF-8 byte span of the <c>encoding</c> pseudo-attribute value (excluding quotes), or empty if omitted.</summary>
    public XmlTriviaSpan EncodingSpan { get; }

    /// <summary>Gets the quote character used for the <c>encoding</c> pseudo-attribute, or <see langword="null"/> if omitted.</summary>
    public char? EncodingQuoteChar { get; }

    /// <summary>Gets the UTF-8 byte span of the <c>standalone</c> pseudo-attribute value (excluding quotes), or empty if omitted.</summary>
    public XmlTriviaSpan StandaloneSpan { get; }

    /// <summary>Gets the quote character used for the <c>standalone</c> pseudo-attribute, or <see langword="null"/> if omitted.</summary>
    public char? StandaloneQuoteChar { get; }

    /// <summary>Gets the <c>version</c> pseudo-attribute value.</summary>
    public string Version => _version ??= VersionSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

    /// <summary>Gets the <c>encoding</c> pseudo-attribute value, or <see langword="null"/> if omitted.</summary>
    public string? Encoding => EncodingSpan.IsEmpty ? null : (_encoding ??= EncodingSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span));

    /// <summary>Gets the <c>standalone</c> pseudo-attribute value, or <see langword="null"/> if omitted.</summary>
    public string? Standalone => StandaloneSpan.IsEmpty ? null : (_standalone ??= StandaloneSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span));
}

/// <summary>
/// Represents an XML attribute within an <see cref="XmlTriviaElement"/> start tag, preserving leading trivia,
/// spacing around <c>=</c>, quote character, and exact raw entity spellings.
/// </summary>
/// <remarks>
/// <see cref="XmlTriviaNode.FullSpan"/> begins at <see cref="LeadingTriviaSpan"/>.Start and ends at the
/// closing quote exclusive (<c>RawValueSpan.End + 1</c>), allowing contiguous partitioning and clean removal.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Represents an XML attribute trivia node rather than a CLR Attribute.")]
public sealed class XmlTriviaAttribute : XmlTriviaNode
{
    private readonly int _attrIndex;
    private string? _name;
    private string? _prefix;
    private string? _localName;
    private string? _rawValue;
    private string? _decodedValue;

    internal XmlTriviaAttribute(XmlTriviaDocument ownerDocument, int parentElementIndex, int attrIndex)
        : base(ownerDocument, parentElementIndex, ownerDocument.Attributes[attrIndex].FullSpan)
    {
        _attrIndex = attrIndex;
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Attribute;

    /// <summary>Gets the UTF-8 byte span of whitespace/indentation immediately preceding the attribute name.</summary>
    public XmlTriviaSpan LeadingTriviaSpan => OwnerDocument.Attributes[_attrIndex].LeadingTriviaSpan;

    /// <summary>Gets the UTF-8 byte span of the attribute's lexical QName.</summary>
    public XmlTriviaSpan NameSpan => OwnerDocument.Attributes[_attrIndex].NameSpan;

    /// <summary>Gets the UTF-8 byte span covering optional whitespace, <c>=</c>, and optional whitespace before the opening quote.</summary>
    public XmlTriviaSpan EqualsTriviaSpan => OwnerDocument.Attributes[_attrIndex].EqualsTriviaSpan;

    /// <summary>Gets the quote delimiter character (<c>'</c> or <c>"</c>).</summary>
    public char QuoteChar => OwnerDocument.Attributes[_attrIndex].QuoteChar;

    /// <summary>Gets the UTF-8 byte span strictly inside the quotes, preserving exact entity spellings and line endings.</summary>
    public XmlTriviaSpan RawValueSpan => OwnerDocument.Attributes[_attrIndex].RawValueSpan;

    /// <summary>Gets the UTF-8 byte span of the attribute value including both opening and closing quotes.</summary>
    public XmlTriviaSpan ValueWithQuotesSpan => OwnerDocument.Attributes[_attrIndex].ValueWithQuotesSpan;

    /// <summary>Gets the attribute's lexical QName.</summary>
    public string Name => _name ??= NameSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

    /// <summary>Gets the attribute's namespace prefix, or <see cref="string.Empty"/> if unprefixed.</summary>
    public string Prefix
    {
        get
        {
            EnsureSplitName();
            return _prefix!;
        }
    }

    /// <summary>Gets the attribute's local name.</summary>
    public string LocalName
    {
        get
        {
            EnsureSplitName();
            return _localName!;
        }
    }

    /// <summary>Gets the exact raw attribute value text inside quotes without entity decoding or normalization.</summary>
    public string RawValue => _rawValue ??= RawValueSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

    /// <summary>Gets the entity-decoded and XML-normalized attribute value.</summary>
    public string DecodedValue => _decodedValue ??= XmlTriviaTextCodec.DecodeAttributeValue(
        RawValueSpan.Slice(OwnerDocument.SourceUtf8.Span),
        OwnerDocument.Options.XmlVersion);

    private void EnsureSplitName()
    {
        if (_localName is null)
        {
            (_prefix, _localName) = XmlTriviaTextCodec.SplitQName(Name);
        }
    }
}

/// <summary>
/// Represents an XML element with exact spans for its open tag, closing trivia, attributes, content, and close tag.
/// Backed lazily by the owning document's compact struct tables.
/// </summary>
public sealed class XmlTriviaElement : XmlTriviaNode
{
    private readonly int _elementIndex;
    private string? _name;
    private string? _prefix;
    private string? _localName;
    private IReadOnlyList<XmlTriviaAttribute>? _attributesView;
    private IReadOnlyList<XmlTriviaNode>? _childrenView;

    internal XmlTriviaElement(XmlTriviaDocument ownerDocument, int elementIndex)
        : base(
            ownerDocument,
            ownerDocument.Elements[elementIndex].ParentElement,
            ownerDocument.Nodes[ownerDocument.Elements[elementIndex].NodeIndex].FullSpan)
    {
        _elementIndex = elementIndex;
    }

    internal int ElementIndex => _elementIndex;

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Element;

    /// <summary>Gets the UTF-8 byte span of the element name in its opening tag.</summary>
    public XmlTriviaSpan NameSpan
    {
        get
        {
            ref readonly ElementRecord elem = ref OwnerDocument.Elements[_elementIndex];
            return new XmlTriviaSpan(FullSpan.Start + 1, elem.NameLength);
        }
    }

    /// <summary>Gets the UTF-8 byte span covering the entire opening tag (<c>&lt;...&gt;</c> or <c>&lt;.../&gt;</c>).</summary>
    public XmlTriviaSpan OpenTagSpan => new(FullSpan.Start, OwnerDocument.Elements[_elementIndex].OpenTagLength);

    /// <summary>Gets the UTF-8 byte span of trailing whitespace immediately before <c>&gt;</c> or <c>/&gt;</c>.</summary>
    public XmlTriviaSpan OpenTagClosingTriviaSpan
    {
        get
        {
            ref readonly ElementRecord elem = ref OwnerDocument.Elements[_elementIndex];
            int closeMarkerLen = elem.IsSelfClosing ? 2 : 1;
            int openTagEnd = FullSpan.Start + elem.OpenTagLength;
            int triviaEnd = openTagEnd - closeMarkerLen;
            if (elem.HasRareTrivia)
            {
                RareElementTrivia rare = OwnerDocument.GetRareTrivia(_elementIndex);
                return new XmlTriviaSpan(rare.OpenTagClosingTriviaStart, triviaEnd - rare.OpenTagClosingTriviaStart);
            }

            int triviaLen = elem.HasSingleSpaceClose ? 1 : 0;
            return new XmlTriviaSpan(triviaEnd - triviaLen, triviaLen);
        }
    }

    /// <summary>Gets the UTF-8 byte span between <see cref="OpenTagSpan"/>.End and <see cref="CloseTagSpan"/>.Start (empty if self-closing).</summary>
    public XmlTriviaSpan ContentSpan
    {
        get
        {
            ref readonly ElementRecord elem = ref OwnerDocument.Elements[_elementIndex];
            int openTagEnd = FullSpan.Start + elem.OpenTagLength;
            if (elem.IsSelfClosing)
            {
                return new XmlTriviaSpan(openTagEnd, 0);
            }

            int closeTagStart = elem.HasRareTrivia
                ? OwnerDocument.GetRareTrivia(_elementIndex).CloseTagStart
                : FullSpan.End - (elem.NameLength + 3);
            return new XmlTriviaSpan(openTagEnd, closeTagStart - openTagEnd);
        }
    }

    /// <summary>Gets the UTF-8 byte span of the closing tag (<c>&lt;/...&gt;</c>), or empty if self-closing.</summary>
    public XmlTriviaSpan CloseTagSpan
    {
        get
        {
            ref readonly ElementRecord elem = ref OwnerDocument.Elements[_elementIndex];
            if (elem.IsSelfClosing)
            {
                return XmlTriviaSpan.Empty;
            }

            int closeTagStart = elem.HasRareTrivia
                ? OwnerDocument.GetRareTrivia(_elementIndex).CloseTagStart
                : FullSpan.End - (elem.NameLength + 3);
            return new XmlTriviaSpan(closeTagStart, FullSpan.End - closeTagStart);
        }
    }

    /// <summary>Gets the UTF-8 byte span of the element name in the closing tag, or empty if self-closing.</summary>
    public XmlTriviaSpan CloseTagNameSpan
    {
        get
        {
            ref readonly ElementRecord elem = ref OwnerDocument.Elements[_elementIndex];
            if (elem.IsSelfClosing)
            {
                return XmlTriviaSpan.Empty;
            }

            if (elem.HasRareTrivia)
            {
                RareElementTrivia rare = OwnerDocument.GetRareTrivia(_elementIndex);
                return new XmlTriviaSpan(rare.CloseTagStart + 2, rare.CloseTagNameLength);
            }

            int closeTagStart = FullSpan.End - (elem.NameLength + 3);
            return new XmlTriviaSpan(closeTagStart + 2, elem.NameLength);
        }
    }

    /// <summary>Gets a value indicating whether this element uses self-closing syntax (<c>/&gt;</c>).</summary>
    public bool IsSelfClosing => OwnerDocument.Elements[_elementIndex].IsSelfClosing;

    /// <summary>Gets the element's lexical QName.</summary>
    public string Name => _name ??= NameSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

    /// <summary>Gets the element's resolved namespace URI by walking ancestor <c>xmlns</c> declarations, or <see cref="string.Empty"/> if unnamespaced.</summary>
    public string NamespaceUri => LookupNamespace(Prefix);

    /// <summary>Resolves <paramref name="prefix"/> in this element's lexical scope by walking ancestor <c>xmlns</c> declarations.</summary>
    public string LookupNamespace(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return "http://www.w3.org/XML/1998/namespace";
        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            return "http://www.w3.org/2000/xmlns/";

        byte[]? rented = null;
        int maxBytes = prefix.Length == 0 ? 0 : 6 + Encoding.UTF8.GetMaxByteCount(prefix.Length);
        StackBuffer256<byte> bufStorage = default;
        Span<byte> buf = maxBytes == 0
            ? default
            : maxBytes <= 192
                ? bufStorage.AsSpan(192)
                : (rented = ArrayPool<byte>.Shared.Rent(maxBytes));

        try
        {
            scoped ReadOnlySpan<byte> attrNameUtf8;
            if (prefix.Length == 0)
            {
                attrNameUtf8 = "xmlns"u8;
            }
            else
            {
                "xmlns:"u8.CopyTo(buf);
                if (Utf8.FromUtf16(prefix.AsSpan(), buf[6..], out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                    return string.Empty;
                attrNameUtf8 = buf[..(6 + written)];
            }

            XmlTriviaElement? current = this;
            while (current is not null)
            {
                XmlTriviaAttribute? decl = current.GetAttribute(attrNameUtf8);
                if (decl is not null)
                    return decl.DecodedValue;
                current = current.Parent;
            }
            return string.Empty;
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    /// <summary>
    /// Detects the leading indentation immediately preceding this element on its line.
    /// When <paramref name="requireLineBreak"/> is <see langword="true"/>, returns <paramref name="defaultIndent"/>
    /// unless the preceding whitespace sibling contains a newline (<c>'\n'</c>).
    /// </summary>
    public string DetectLeadingIndent(string defaultIndent = "  ", bool requireLineBreak = false)
    {
        ArgumentNullException.ThrowIfNull(defaultIndent);
        XmlTriviaElement? parent = Parent;
        if (parent is null)
            return defaultIndent;

        ReadOnlySpan<byte> src = OwnerDocument.SourceUtf8.Span;
        IReadOnlyList<XmlTriviaNode> children = parent.Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i].FullSpan.Start == FullSpan.Start)
            {
                if (i > 0 && children[i - 1].Kind == XmlTriviaNodeKind.Whitespace)
                {
                    ReadOnlySpan<byte> ws = children[i - 1].FullSpan.Slice(src);
                    int lastNl = ws.LastIndexOf((byte)'\n');
                    if (lastNl >= 0)
                    {
                        ReadOnlySpan<byte> tail = ws[(lastNl + 1)..];
                        return tail.IsEmpty ? string.Empty : Encoding.UTF8.GetString(tail);
                    }
                    if (!requireLineBreak)
                        return ws.IsEmpty ? string.Empty : Encoding.UTF8.GetString(ws);
                }
                break;
            }
        }

        return defaultIndent;
    }

    /// <summary>Gets the element's namespace prefix, or <see cref="string.Empty"/> if unprefixed.</summary>
    public string Prefix
    {
        get
        {
            EnsureSplitName();
            return _prefix!;
        }
    }

    /// <summary>Gets the element's local name.</summary>
    public string LocalName
    {
        get
        {
            EnsureSplitName();
            return _localName!;
        }
    }

    /// <summary>Gets the attributes in exact source order.</summary>
    public IReadOnlyList<XmlTriviaAttribute> Attributes
    {
        get
        {
            if (_attributesView is not null)
            {
                return _attributesView;
            }

            int count = OwnerDocument.GetElementAttrCount(_elementIndex);
            return _attributesView = count == 0
                ? []
                : new AttributeListView(OwnerDocument, _elementIndex, OwnerDocument.Elements[_elementIndex].AttrStart, count);
        }
    }

    /// <summary>Gets the child nodes in exact source order (elements, text, CDATA, comments, PIs, and whitespace).</summary>
    public IReadOnlyList<XmlTriviaNode> Children
    {
        get
        {
            if (_childrenView is not null)
            {
                return _childrenView;
            }

            int count = OwnerDocument.GetElementChildCount(_elementIndex);
            return _childrenView = count == 0
                ? []
                : new NodeListView(
                    OwnerDocument,
                    OwnerDocument.ChildIndices,
                    OwnerDocument.Elements[_elementIndex].ChildStart,
                    count,
                    _elementIndex);
        }
    }

    /// <summary>Finds an attribute by exact lexical QName, or returns <see langword="null"/>.</summary>
    public XmlTriviaAttribute? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int count = OwnerDocument.GetElementAttrCount(_elementIndex);
        if (count == 0)
        {
            return null;
        }

        byte[]? rented = null;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length);
        StackBuffer256<byte> utf8NameStorage = default;
        Span<byte> utf8Name = maxBytes <= 192
            ? utf8NameStorage.AsSpan(192)
            : (rented = ArrayPool<byte>.Shared.Rent(maxBytes));
        try
        {
            if (Utf8.FromUtf16(name.AsSpan(), utf8Name, out _, out int len, replaceInvalidSequences: false) != OperationStatus.Done)
                return null;
            return GetAttribute(utf8Name[..len]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    /// <summary>Finds an attribute by exact UTF-8 lexical QName without allocating strings, or returns <see langword="null"/>.</summary>
    public XmlTriviaAttribute? GetAttribute(ReadOnlySpan<byte> utf8Name)
    {
        int count = OwnerDocument.GetElementAttrCount(_elementIndex);
        if (count == 0)
        {
            return null;
        }

        int start = OwnerDocument.Elements[_elementIndex].AttrStart;
        AttributeRecord[] attrs = OwnerDocument.Attributes;
        byte[] source = OwnerDocument.RawBuffer;
        for (int i = 0; i < count; i++)
        {
            int idx = start + i;
            ref readonly AttributeRecord attr = ref attrs[idx];
            if (attr.NameLength == utf8Name.Length
                && source.AsSpan(attr.NameStart, attr.NameLength).SequenceEqual(utf8Name))
            {
                return OwnerDocument.MaterializeAttribute(idx, _elementIndex);
            }
        }

        return null;
    }

    /// <summary>Attempts to find an attribute by exact lexical QName.</summary>
    public bool TryGetAttribute(string name, out XmlTriviaAttribute? attribute)
    {
        attribute = GetAttribute(name);
        return attribute is not null;
    }

    /// <summary>Enumerates direct child elements in document order.</summary>
    public IEnumerable<XmlTriviaElement> Elements()
    {
        XmlTriviaDocument doc = OwnerDocument;
        int count = doc.GetElementChildCount(_elementIndex);
        if (count == 0)
        {
            yield break;
        }

        int start = doc.Elements[_elementIndex].ChildStart;
        int[] childIndices = doc.ChildIndices;
        NodeRecord[] nodes = doc.Nodes;
        for (int i = 0; i < count; i++)
        {
            ref readonly NodeRecord node = ref nodes[childIndices[start + i]];
            if (node.Kind == XmlTriviaNodeKind.Element)
            {
                yield return doc.GetElement(node.DataIndex);
            }
        }
    }

    /// <summary>Enumerates direct child elements matching <paramref name="name"/> (exact lexical QName).</summary>
    public IEnumerable<XmlTriviaElement> Elements(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlTriviaDocument doc = OwnerDocument;
        int count = doc.GetElementChildCount(_elementIndex);
        if (count == 0)
        {
            yield break;
        }

        byte[]? utf8Name = TryEncodeLookupNameUtf8(name);
        if (utf8Name is null)
        {
            yield break;
        }

        int start = doc.Elements[_elementIndex].ChildStart;
        int[] childIndices = doc.ChildIndices;
        NodeRecord[] nodes = doc.Nodes;
        for (int i = 0; i < count; i++)
        {
            ref readonly NodeRecord node = ref nodes[childIndices[start + i]];
            if (node.Kind == XmlTriviaNodeKind.Element
                && doc.GetElementNameUtf8Span(node.DataIndex).SequenceEqual(utf8Name))
            {
                yield return doc.GetElement(node.DataIndex);
            }
        }
    }

    /// <summary>Returns the first direct child element matching <paramref name="name"/>, or <see langword="null"/>.</summary>
    public XmlTriviaElement? Element(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlTriviaDocument doc = OwnerDocument;
        int count = doc.GetElementChildCount(_elementIndex);
        if (count == 0)
        {
            return null;
        }

        byte[]? rented = null;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(name.Length);
        StackBuffer256<byte> bufStorage = default;
        Span<byte> buf = maxBytes <= 192
            ? bufStorage.AsSpan(192)
            : (rented = ArrayPool<byte>.Shared.Rent(maxBytes));
        try
        {
            if (Utf8.FromUtf16(name.AsSpan(), buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
            {
                return null;
            }

            ReadOnlySpan<byte> utf8Name = buf[..written];
            int start = doc.Elements[_elementIndex].ChildStart;
            int[] childIndices = doc.ChildIndices;
            NodeRecord[] nodes = doc.Nodes;
            for (int i = 0; i < count; i++)
            {
                ref readonly NodeRecord node = ref nodes[childIndices[start + i]];
                if (node.Kind == XmlTriviaNodeKind.Element
                    && doc.GetElementNameUtf8Span(node.DataIndex).SequenceEqual(utf8Name))
                {
                    return doc.GetElement(node.DataIndex);
                }
            }

            return null;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    /// <summary>Returns the first direct child element matching <paramref name="localName"/> (ignoring any namespace prefix), or <see langword="null"/>.</summary>
    public XmlTriviaElement? ElementByLocalName(string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        XmlTriviaDocument doc = OwnerDocument;
        int count = doc.GetElementChildCount(_elementIndex);
        if (count == 0)
        {
            return null;
        }

        byte[]? rented = null;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(localName.Length);
        StackBuffer256<byte> bufStorage = default;
        Span<byte> buf = maxBytes <= 192
            ? bufStorage.AsSpan(192)
            : (rented = ArrayPool<byte>.Shared.Rent(maxBytes));
        try
        {
            if (Utf8.FromUtf16(localName.AsSpan(), buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
            {
                return null;
            }

            ReadOnlySpan<byte> utf8Local = buf[..written];
            int start = doc.Elements[_elementIndex].ChildStart;
            int[] childIndices = doc.ChildIndices;
            NodeRecord[] nodes = doc.Nodes;
            for (int i = 0; i < count; i++)
            {
                ref readonly NodeRecord node = ref nodes[childIndices[start + i]];
                if (node.Kind == XmlTriviaNodeKind.Element)
                {
                    ReadOnlySpan<byte> nameSpan = doc.GetElementNameUtf8Span(node.DataIndex);
                    int colon = nameSpan.IndexOf((byte)':');
                    ReadOnlySpan<byte> elemLocal = colon >= 0 ? nameSpan[(colon + 1)..] : nameSpan;
                    if (elemLocal.SequenceEqual(utf8Local))
                    {
                        return doc.GetElement(node.DataIndex);
                    }
                }
            }

            return null;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    /// <summary>Enumerates all descendant elements in document order (iteratively without recursion).</summary>
    public IEnumerable<XmlTriviaElement> Descendants()
    {
        XmlTriviaDocument doc = OwnerDocument;
        var stack = new Stack<int>();
        PushChildElementsReversed(stack, doc, _elementIndex);
        while (stack.Count > 0)
        {
            int elemIdx = stack.Pop();
            yield return doc.GetElement(elemIdx);
            PushChildElementsReversed(stack, doc, elemIdx);
        }
    }

    /// <summary>Enumerates all descendant elements matching <paramref name="name"/> (exact lexical QName).</summary>
    public IEnumerable<XmlTriviaElement> Descendants(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlTriviaDocument doc = OwnerDocument;
        byte[]? utf8Name = TryEncodeLookupNameUtf8(name);
        if (utf8Name is null)
        {
            yield break;
        }

        var stack = new Stack<int>();
        PushChildElementsReversed(stack, doc, _elementIndex);
        while (stack.Count > 0)
        {
            int elemIdx = stack.Pop();
            if (doc.GetElementNameUtf8Span(elemIdx).SequenceEqual(utf8Name))
            {
                yield return doc.GetElement(elemIdx);
            }

            PushChildElementsReversed(stack, doc, elemIdx);
        }
    }

    private static byte[]? TryEncodeLookupNameUtf8(string name)
    {
        try
        {
            return XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(name);
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// Concatenates the decoded text, whitespace, and CDATA content of all descendants in document order.
    /// </summary>
    public string GetInnerText()
    {
        XmlTriviaDocument doc = OwnerDocument;
        int count = doc.GetElementChildCount(_elementIndex);
        if (count == 0)
        {
            return string.Empty;
        }

        int[] childIndices = doc.ChildIndices;
        NodeRecord[] nodes = doc.Nodes;
        byte[] source = doc.RawBuffer;
        XmlVersion xmlVersion = doc.Options.XmlVersion;

        if (count == 1)
        {
            ref readonly NodeRecord single = ref nodes[childIndices[doc.Elements[_elementIndex].ChildStart]];
            return single.Kind switch
            {
                XmlTriviaNodeKind.Text => XmlTriviaTextCodec.DecodeText(source.AsSpan(single.Start, single.Length), xmlVersion),
                XmlTriviaNodeKind.CData => XmlTriviaTextCodec.DecodeStrictUtf8(source.AsSpan(single.Start + 9, single.Length - 12)),
                XmlTriviaNodeKind.Whitespace => XmlTriviaTextCodec.DecodeStrictUtf8(source.AsSpan(single.Start, single.Length)),
                _ => string.Empty,
            };
        }

        var sb = new StringBuilder();
        var stack = new Stack<int>();
        int start = doc.Elements[_elementIndex].ChildStart;
        for (int i = count - 1; i >= 0; i--)
        {
            stack.Push(childIndices[start + i]);
        }

        while (stack.Count > 0)
        {
            ref readonly NodeRecord node = ref nodes[stack.Pop()];
            switch (node.Kind)
            {
                case XmlTriviaNodeKind.Text:
                    sb.Append(XmlTriviaTextCodec.DecodeText(source.AsSpan(node.Start, node.Length), xmlVersion));
                    break;
                case XmlTriviaNodeKind.CData:
                    sb.Append(XmlTriviaTextCodec.DecodeStrictUtf8(source.AsSpan(node.Start + 9, node.Length - 12)));
                    break;
                case XmlTriviaNodeKind.Whitespace:
                    sb.Append(XmlTriviaTextCodec.DecodeStrictUtf8(source.AsSpan(node.Start, node.Length)));
                    break;
                case XmlTriviaNodeKind.Element:
                {
                    int childCount = doc.GetElementChildCount(node.DataIndex);
                    int childStart = doc.Elements[node.DataIndex].ChildStart;
                    for (int i = childCount - 1; i >= 0; i--)
                    {
                        stack.Push(childIndices[childStart + i]);
                    }

                    break;
                }
            }
        }

        return sb.ToString();
    }

    private static void PushChildElementsReversed(Stack<int> stack, XmlTriviaDocument doc, int elementIndex)
    {
        int count = doc.GetElementChildCount(elementIndex);
        if (count == 0)
        {
            return;
        }

        int start = doc.Elements[elementIndex].ChildStart;
        int[] childIndices = doc.ChildIndices;
        NodeRecord[] nodes = doc.Nodes;
        for (int i = count - 1; i >= 0; i--)
        {
            ref readonly NodeRecord node = ref nodes[childIndices[start + i]];
            if (node.Kind == XmlTriviaNodeKind.Element)
            {
                stack.Push(node.DataIndex);
            }
        }
    }

    private void EnsureSplitName()
    {
        if (_localName is null)
        {
            (_prefix, _localName) = XmlTriviaTextCodec.SplitQName(Name);
        }
    }
}

/// <summary>Represents character data text inside an element, preserving exact raw entity spellings and line endings.</summary>
public sealed class XmlTriviaText : XmlTriviaNode
{
    private string? _rawValue;
    private string? _decodedValue;

    internal XmlTriviaText(XmlTriviaDocument ownerDocument, int parentElementIndex, XmlTriviaSpan fullSpan)
        : base(ownerDocument, parentElementIndex, fullSpan)
    {
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Text;

    /// <summary>Gets the exact raw text without entity decoding or line-ending normalization.</summary>
    public string RawValue => _rawValue ??= FullSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

    /// <summary>Gets the entity-decoded and line-ending-normalized text value.</summary>
    public string DecodedValue => _decodedValue ??= XmlTriviaTextCodec.DecodeText(
        FullSpan.Slice(OwnerDocument.SourceUtf8.Span),
        OwnerDocument.Options.XmlVersion);
}

/// <summary>Represents a CDATA section (<c>&lt;![CDATA[...]]&gt;</c>).</summary>
public sealed class XmlTriviaCData : XmlTriviaNode
{
    private string? _value;

    internal XmlTriviaCData(XmlTriviaDocument ownerDocument, int parentElementIndex, XmlTriviaSpan fullSpan, XmlTriviaSpan contentSpan)
        : base(ownerDocument, parentElementIndex, fullSpan)
    {
        ContentSpan = contentSpan;
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.CData;

    /// <summary>Gets the UTF-8 byte span of the content between <c>&lt;![CDATA[</c> and <c>]]&gt;</c>.</summary>
    public XmlTriviaSpan ContentSpan { get; }

    /// <summary>Gets the CDATA text content.</summary>
    public string Value => _value ??= ContentSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);
}

/// <summary>Represents an XML comment (<c>&lt;!--...--&gt;</c>).</summary>
public sealed class XmlTriviaComment : XmlTriviaNode
{
    private string? _value;

    internal XmlTriviaComment(XmlTriviaDocument ownerDocument, int parentElementIndex, XmlTriviaSpan fullSpan, XmlTriviaSpan contentSpan)
        : base(ownerDocument, parentElementIndex, fullSpan)
    {
        ContentSpan = contentSpan;
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Comment;

    /// <summary>Gets the UTF-8 byte span of the comment body between <c>&lt;!--</c> and <c>--&gt;</c>.</summary>
    public XmlTriviaSpan ContentSpan { get; }

    /// <summary>Gets the comment text content.</summary>
    public string Value => _value ??= ContentSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);
}

/// <summary>Represents a processing instruction (<c>&lt;?target data?&gt;</c>).</summary>
public sealed class XmlTriviaProcessingInstruction : XmlTriviaNode
{
    private string? _target;
    private string? _data;

    internal XmlTriviaProcessingInstruction(
        XmlTriviaDocument ownerDocument,
        int parentElementIndex,
        XmlTriviaSpan fullSpan,
        XmlTriviaSpan targetSpan,
        XmlTriviaSpan dataSpan)
        : base(ownerDocument, parentElementIndex, fullSpan)
    {
        TargetSpan = targetSpan;
        DataSpan = dataSpan;
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.ProcessingInstruction;

    /// <summary>Gets the UTF-8 byte span of the PI target name.</summary>
    public XmlTriviaSpan TargetSpan { get; }

    /// <summary>Gets the UTF-8 byte span of the PI data payload (excluding separating whitespace and <c>?&gt;</c>).</summary>
    public XmlTriviaSpan DataSpan { get; }

    /// <summary>Gets the processing instruction target name.</summary>
    public string Target => _target ??= TargetSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

    /// <summary>Gets the processing instruction data payload.</summary>
    public string Data => _data ??= DataSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);
}

/// <summary>Represents a run of XML whitespace bytes (<c>0x20</c>, <c>0x09</c>, <c>0x0A</c>, <c>0x0D</c>).</summary>
public sealed class XmlTriviaWhitespace : XmlTriviaNode
{
    private string? _value;

    internal XmlTriviaWhitespace(XmlTriviaDocument ownerDocument, int parentElementIndex, XmlTriviaSpan fullSpan)
        : base(ownerDocument, parentElementIndex, fullSpan)
    {
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Whitespace;

    /// <summary>Gets the exact whitespace characters including original CRLF/LF/tab sequences.</summary>
    public string Value => _value ??= FullSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);
}
