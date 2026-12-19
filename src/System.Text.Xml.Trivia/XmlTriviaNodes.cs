namespace System.Text.Xml.Trivia;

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
    private protected XmlTriviaNode(XmlTriviaDocument ownerDocument, XmlTriviaElement? parent, XmlTriviaSpan fullSpan)
    {
        OwnerDocument = ownerDocument;
        Parent = parent;
        FullSpan = fullSpan;
    }

    /// <summary>Gets the kind of this node.</summary>
    public abstract XmlTriviaNodeKind Kind { get; }

    /// <summary>Gets the owning <see cref="XmlTriviaDocument"/>.</summary>
    public XmlTriviaDocument OwnerDocument { get; }

    /// <summary>Gets the parent element, or <see langword="null"/> for document-level nodes and the root element.</summary>
    public XmlTriviaElement? Parent { get; }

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
        : base(ownerDocument, parent: null, fullSpan)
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
    private string? _name;
    private string? _prefix;
    private string? _localName;
    private string? _rawValue;
    private string? _decodedValue;

    internal XmlTriviaAttribute(
        XmlTriviaDocument ownerDocument,
        XmlTriviaElement parent,
        XmlTriviaSpan leadingTriviaSpan,
        XmlTriviaSpan nameSpan,
        XmlTriviaSpan equalsTriviaSpan,
        char quoteChar,
        XmlTriviaSpan rawValueSpan)
        : base(ownerDocument, parent, new XmlTriviaSpan(leadingTriviaSpan.Start, rawValueSpan.End + 1 - leadingTriviaSpan.Start))
    {
        LeadingTriviaSpan = leadingTriviaSpan;
        NameSpan = nameSpan;
        EqualsTriviaSpan = equalsTriviaSpan;
        QuoteChar = quoteChar;
        RawValueSpan = rawValueSpan;
        ValueWithQuotesSpan = new XmlTriviaSpan(rawValueSpan.Start - 1, rawValueSpan.Length + 2);
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Attribute;

    /// <summary>Gets the UTF-8 byte span of whitespace/indentation immediately preceding the attribute name.</summary>
    public XmlTriviaSpan LeadingTriviaSpan { get; }

    /// <summary>Gets the UTF-8 byte span of the attribute's lexical QName.</summary>
    public XmlTriviaSpan NameSpan { get; }

    /// <summary>Gets the UTF-8 byte span covering optional whitespace, <c>=</c>, and optional whitespace before the opening quote.</summary>
    public XmlTriviaSpan EqualsTriviaSpan { get; }

    /// <summary>Gets the quote delimiter character (<c>'</c> or <c>"</c>).</summary>
    public char QuoteChar { get; }

    /// <summary>Gets the UTF-8 byte span strictly inside the quotes, preserving exact entity spellings and line endings.</summary>
    public XmlTriviaSpan RawValueSpan { get; }

    /// <summary>Gets the UTF-8 byte span of the attribute value including both opening and closing quotes.</summary>
    public XmlTriviaSpan ValueWithQuotesSpan { get; }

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
/// </summary>
public sealed class XmlTriviaElement : XmlTriviaNode
{
    private string? _name;
    private string? _prefix;
    private string? _localName;
    private readonly XmlTriviaAttribute[] _attributes;
    private List<XmlTriviaNode>? _children;

    internal XmlTriviaElement(
        XmlTriviaDocument ownerDocument,
        XmlTriviaElement? parent,
        XmlTriviaSpan openTagSpan,
        XmlTriviaSpan nameSpan,
        XmlTriviaSpan openTagClosingTriviaSpan,
        bool isSelfClosing,
        XmlTriviaAttribute[] attributes)
        : base(ownerDocument, parent, openTagSpan)
    {
        OpenTagSpan = openTagSpan;
        NameSpan = nameSpan;
        OpenTagClosingTriviaSpan = openTagClosingTriviaSpan;
        IsSelfClosing = isSelfClosing;
        _attributes = attributes;
        ContentSpan = new XmlTriviaSpan(openTagSpan.End, 0);
        CloseTagSpan = XmlTriviaSpan.Empty;
        CloseTagNameSpan = XmlTriviaSpan.Empty;
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Element;

    /// <summary>Gets the UTF-8 byte span of the element name in its opening tag.</summary>
    public XmlTriviaSpan NameSpan { get; }

    /// <summary>Gets the UTF-8 byte span covering the entire opening tag (<c>&lt;...&gt;</c> or <c>&lt;.../&gt;</c>).</summary>
    public XmlTriviaSpan OpenTagSpan { get; }

    /// <summary>Gets the UTF-8 byte span of trailing whitespace immediately before <c>&gt;</c> or <c>/&gt;</c>.</summary>
    public XmlTriviaSpan OpenTagClosingTriviaSpan { get; }

    /// <summary>Gets the UTF-8 byte span between <see cref="OpenTagSpan"/>.End and <see cref="CloseTagSpan"/>.Start (empty if self-closing).</summary>
    public XmlTriviaSpan ContentSpan { get; internal set; }

    /// <summary>Gets the UTF-8 byte span of the closing tag (<c>&lt;/...&gt;</c>), or empty if self-closing.</summary>
    public XmlTriviaSpan CloseTagSpan { get; internal set; }

    /// <summary>Gets the UTF-8 byte span of the element name in the closing tag, or empty if self-closing.</summary>
    public XmlTriviaSpan CloseTagNameSpan { get; internal set; }

    /// <summary>Gets a value indicating whether this element uses self-closing syntax (<c>/&gt;</c>).</summary>
    public bool IsSelfClosing { get; }

    /// <summary>Gets the element's lexical QName.</summary>
    public string Name => _name ??= NameSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);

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
    public IReadOnlyList<XmlTriviaAttribute> Attributes => _attributes;

    /// <summary>Gets the child nodes in exact source order (elements, text, CDATA, comments, PIs, and whitespace).</summary>
    public IReadOnlyList<XmlTriviaNode> Children => _children ?? (IReadOnlyList<XmlTriviaNode>)[];

    internal void AddChild(XmlTriviaNode child) => (_children ??= new List<XmlTriviaNode>(1)).Add(child);

    /// <summary>Finds an attribute by exact lexical QName, or returns <see langword="null"/>.</summary>
    public XmlTriviaAttribute? GetAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        for (int i = 0; i < _attributes.Length; i++)
        {
            if (string.Equals(_attributes[i].Name, name, StringComparison.Ordinal))
            {
                return _attributes[i];
            }
        }

        return null;
    }

    /// <summary>Finds an attribute by exact UTF-8 lexical QName without allocating strings, or returns <see langword="null"/>.</summary>
    public XmlTriviaAttribute? GetAttribute(ReadOnlySpan<byte> utf8Name)
    {
        ReadOnlySpan<byte> source = OwnerDocument.SourceUtf8.Span;
        for (int i = 0; i < _attributes.Length; i++)
        {
            if (_attributes[i].NameSpan.Slice(source).SequenceEqual(utf8Name))
            {
                return _attributes[i];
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
        if (_children is null)
        {
            yield break;
        }

        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i] is XmlTriviaElement el)
            {
                yield return el;
            }
        }
    }

    /// <summary>Enumerates direct child elements matching <paramref name="name"/> (exact lexical QName).</summary>
    public IEnumerable<XmlTriviaElement> Elements(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_children is null)
        {
            yield break;
        }

        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i] is XmlTriviaElement el && string.Equals(el.Name, name, StringComparison.Ordinal))
            {
                yield return el;
            }
        }
    }

    /// <summary>Returns the first direct child element matching <paramref name="name"/>, or <see langword="null"/>.</summary>
    public XmlTriviaElement? Element(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_children is null)
        {
            return null;
        }

        for (int i = 0; i < _children.Count; i++)
        {
            if (_children[i] is XmlTriviaElement el && string.Equals(el.Name, name, StringComparison.Ordinal))
            {
                return el;
            }
        }

        return null;
    }

    /// <summary>Enumerates all descendant elements in document order (iteratively without recursion).</summary>
    public IEnumerable<XmlTriviaElement> Descendants()
    {
        var stack = new Stack<XmlTriviaElement>();
        PushChildrenReversed(stack, this);
        while (stack.Count > 0)
        {
            XmlTriviaElement current = stack.Pop();
            yield return current;
            PushChildrenReversed(stack, current);
        }
    }

    /// <summary>Enumerates all descendant elements matching <paramref name="name"/> (exact lexical QName).</summary>
    public IEnumerable<XmlTriviaElement> Descendants(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (XmlTriviaElement el in Descendants())
        {
            if (string.Equals(el.Name, name, StringComparison.Ordinal))
            {
                yield return el;
            }
        }
    }

    /// <summary>
    /// Concatenates the decoded text, whitespace, and CDATA content of all descendants in document order.
    /// </summary>
    public string GetInnerText()
    {
        if (_children is null || _children.Count == 0)
        {
            return string.Empty;
        }

        if (_children.Count == 1)
        {
            return _children[0] switch
            {
                XmlTriviaText t => t.DecodedValue,
                XmlTriviaCData cd => cd.Value,
                XmlTriviaWhitespace ws => ws.Value,
                _ => string.Empty,
            };
        }

        var sb = new StringBuilder();
        var stack = new Stack<XmlTriviaNode>();
        for (int i = _children.Count - 1; i >= 0; i--)
        {
            stack.Push(_children[i]);
        }

        while (stack.Count > 0)
        {
            XmlTriviaNode node = stack.Pop();
            switch (node)
            {
                case XmlTriviaText t:
                    sb.Append(t.DecodedValue);
                    break;
                case XmlTriviaCData cd:
                    sb.Append(cd.Value);
                    break;
                case XmlTriviaWhitespace ws:
                    sb.Append(ws.Value);
                    break;
                case XmlTriviaElement el when el._children is not null:
                    for (int i = el._children.Count - 1; i >= 0; i--)
                    {
                        stack.Push(el._children[i]);
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    private static void PushChildrenReversed(Stack<XmlTriviaElement> stack, XmlTriviaElement element)
    {
        if (element._children is null)
        {
            return;
        }

        for (int i = element._children.Count - 1; i >= 0; i--)
        {
            if (element._children[i] is XmlTriviaElement child)
            {
                stack.Push(child);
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

    internal XmlTriviaText(XmlTriviaDocument ownerDocument, XmlTriviaElement parent, XmlTriviaSpan fullSpan)
        : base(ownerDocument, parent, fullSpan)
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

    internal XmlTriviaCData(XmlTriviaDocument ownerDocument, XmlTriviaElement parent, XmlTriviaSpan fullSpan, XmlTriviaSpan contentSpan)
        : base(ownerDocument, parent, fullSpan)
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

    internal XmlTriviaComment(XmlTriviaDocument ownerDocument, XmlTriviaElement? parent, XmlTriviaSpan fullSpan, XmlTriviaSpan contentSpan)
        : base(ownerDocument, parent, fullSpan)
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
        XmlTriviaElement? parent,
        XmlTriviaSpan fullSpan,
        XmlTriviaSpan targetSpan,
        XmlTriviaSpan dataSpan)
        : base(ownerDocument, parent, fullSpan)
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

    internal XmlTriviaWhitespace(XmlTriviaDocument ownerDocument, XmlTriviaElement? parent, XmlTriviaSpan fullSpan)
        : base(ownerDocument, parent, fullSpan)
    {
    }

    /// <inheritdoc />
    public override XmlTriviaNodeKind Kind => XmlTriviaNodeKind.Whitespace;

    /// <summary>Gets the exact whitespace characters including original CRLF/LF/tab sequences.</summary>
    public string Value => _value ??= FullSpan.DecodeUtf8(OwnerDocument.SourceUtf8.Span);
}
