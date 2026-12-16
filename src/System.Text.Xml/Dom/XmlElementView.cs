using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Xml.Nodes;

namespace System.Text.Xml.Dom;

/// <summary>Identifies the kind of child node represented by an <see cref="XmlNodeView"/>.</summary>
public enum XmlDomNodeKind : byte
{
    /// <summary>An XML element (<see cref="XmlElementView"/>).</summary>
    Element = 1,
    /// <summary>Character data text.</summary>
    Text = 2,
    /// <summary>A CDATA section.</summary>
    CData = 3,
    /// <summary>An XML comment.</summary>
    Comment = 4,
    /// <summary>An XML processing instruction.</summary>
    ProcessingInstruction = 5,
    /// <summary>Significant or insignificant whitespace.</summary>
    Whitespace = 6
}

/// <summary>A non-owning view of an element inside an <see cref="XmlDocument"/>. Requires the document to remain alive.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlElementView : IEquatable<XmlElementView>
{
    private readonly XmlDocument? _document;
    private readonly int _index;

    internal XmlElementView(XmlDocument document, int index)
    {
        _document = document;
        _index = index;
    }

    private XmlDocument Document => _document ?? throw new InvalidOperationException("Uninitialized element view.");

    /// <summary>Gets the element's local name.</summary>
    public string LocalName => Document.GetLocalName(_index);

    /// <summary>Gets the original namespace prefix, or the empty string.</summary>
    public string Prefix => Document.GetPrefix(_index);

    /// <summary>Gets the namespace URI in scope on this element, or the empty string.</summary>
    public string NamespaceUri => Document.GetNamespaceUri(_index);

    /// <summary>Gets a value indicating whether this element has any non-declaration attributes.</summary>
    public bool HasAttributes => Document.HasOrdinaryAttributes(_index);

    /// <summary>Gets the parent element view, or <see langword="null"/> for the document root.</summary>
    public XmlElementView? Parent => Document.GetParent(_index);

    /// <summary>Compares the element's local name against a UTF-8 byte span without allocating.</summary>
    public bool LocalNameEquals(ReadOnlySpan<byte> utf8Text) => Document.LocalNameEqualsUtf8(_index, utf8Text);

    /// <summary>Compares the element's local name against a character span without allocating.</summary>
    public bool LocalNameEquals(ReadOnlySpan<char> text) => Document.LocalNameEqualsChars(_index, text);

    /// <summary>Compares the element's namespace URI against a UTF-8 byte span without allocating.</summary>
    public bool NamespaceUriEquals(ReadOnlySpan<byte> utf8Text) => Document.NamespaceUriEqualsUtf8(_index, utf8Text);

    /// <summary>Compares the element's namespace URI against a character span without allocating.</summary>
    public bool NamespaceUriEquals(ReadOnlySpan<char> text) => Document.NamespaceUriEqualsChars(_index, text);

    /// <summary>Gets an attribute value by expanded name, or <see langword="null"/> if absent. The default namespace never qualifies an attribute.</summary>
    public string? GetAttribute(string localName, string namespaceUri = "") =>
        Document.TryGetAttribute(_index, localName, namespaceUri, out string? value) ? value : null;

    /// <summary>Attempts to get an attribute value by expanded name.</summary>
    public bool TryGetAttribute(string localName, [NotNullWhen(true)] out string? value, string namespaceUri = "") =>
        Document.TryGetAttribute(_index, localName, namespaceUri, out value);

    /// <summary>Attempts to find the first immediate child element with the specified expanded name.</summary>
    public bool TryGetElement(string localName, out XmlElementView element, string namespaceUri = "") =>
        Document.TryGetElement(_index, localName, namespaceUri, out element);

    /// <summary>Enumerates the immediate child elements in document order without heap allocation.</summary>
    public ElementEnumerator EnumerateElements()
    {
        XmlDocument doc = Document;
        return new ElementEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1, filterLocal: null, filterNs: null);
    }

    /// <summary>Enumerates immediate child elements matching the specified expanded name in document order.</summary>
    public ElementEnumerator EnumerateElements(string localName, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        XmlDocument doc = Document;
        return new ElementEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1, localName, namespaceUri);
    }

    /// <summary>Enumerates this element's non-declaration attributes in document order without heap allocation.</summary>
    public AttributeEnumerator EnumerateAttributes()
    {
        XmlDocument doc = Document;
        return new AttributeEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1);
    }

    /// <summary>Enumerates all immediate child nodes (elements, text, CDATA, comments, processing instructions, whitespace) in document order.</summary>
    public NodeEnumerator EnumerateNodes()
    {
        XmlDocument doc = Document;
        return new NodeEnumerator(doc, _index, doc.SubtreeEnd(_index) - 1);
    }

    /// <summary>Gets decoded descendant text, including retained whitespace and CDATA, in document order.</summary>
    public string GetInnerText() => Document.InnerText(_index);

    /// <summary>Gets the zero-based starting byte offset of this element's raw UTF-8 slice within the owning <see cref="XmlDocument"/>.</summary>
    public int RawUtf8StartOffset => Document.RawStartOffset(_index);

    /// <summary>Gets the byte count of this element's exact input slice, including its markup.</summary>
    public int RawUtf8Length => Document.RawLength(_index);

    /// <summary>
    /// Gets the zero-based byte offset immediately following the closing <c>&gt;</c> of this element's opening tag
    /// (or following <c>/&gt;</c> for a self-closing element) within the owning <see cref="XmlDocument"/>.
    /// </summary>
    public int StartTagEndOffset => Document.StartTagEndOffset(_index);

    /// <summary>
    /// Gets a zero-copy read-only span over this element's exact UTF-8 input slice, including its markup.
    /// The returned span is only valid while the owning <see cref="XmlDocument"/> remains alive and undisposed.
    /// </summary>
    public ReadOnlySpan<byte> RawUtf8Span => Document.RawSpan(_index);

    /// <summary>
    /// Copies the original UTF-8 slice, including skipped events but not inherited declarations.
    /// A short destination is unchanged. No rented memory escapes the document.
    /// </summary>
    public bool TryCopyRawUtf8(Span<byte> destination, out int bytesWritten) =>
        Document.TryCopy(_index, destination, out bytesWritten);

    /// <summary>
    /// Replays the selected subtree and its inherited namespace bindings using checked writer operations.
    /// Enable namespace and lexical modes on the writer as required by the source.
    /// </summary>
    public void WriteTo(Utf8XmlWriter writer) => Document.WriteTo(_index, writer);

    /// <summary>Replays the selected subtree and its inherited namespace bindings into a <see cref="CoreXmlWriter"/>.</summary>
    public void WriteTo(CoreXmlWriter writer) => Document.WriteTo(_index, writer);

    /// <summary>Materializes an owned, standalone <see cref="XmlElementNode"/> snapshot of this subtree.</summary>
    public XmlElementNode ToElementNode(int maxDepth = 64, long maxCharacters = 16 * 1024 * 1024) =>
        Document.ToElementNode(_index, maxDepth, maxCharacters);

    /// <inheritdoc />
    public bool Equals(XmlElementView other) => ReferenceEquals(_document, other._document) && _index == other._index;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XmlElementView other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_document, _index);

    /// <summary>Determines whether two element views refer to the same element in the same document.</summary>
    public static bool operator ==(XmlElementView left, XmlElementView right) => left.Equals(right);

    /// <summary>Determines whether two element views refer to different elements or documents.</summary>
    public static bool operator !=(XmlElementView left, XmlElementView right) => !left.Equals(right);

    /// <summary>Zero-allocation enumerator over immediate child elements.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct ElementEnumerator : IEnumerable<XmlElementView>, IEnumerator<XmlElementView>
    {
        private readonly XmlDocument? _document;
        private readonly int _parentIndex;
        private readonly int _endIndex;
        private readonly string? _filterLocal;
        private readonly string? _filterNs;
        private int _cursor;
        private int _currentIndex;

        internal ElementEnumerator(XmlDocument document, int parentIndex, int endIndex, string? filterLocal, string? filterNs)
        {
            _document = document;
            _parentIndex = parentIndex;
            _endIndex = endIndex;
            _filterLocal = filterLocal;
            _filterNs = filterNs;
            _cursor = parentIndex + 1;
            _currentIndex = -1;
        }

        /// <summary>Gets the element at the current position of the enumerator.</summary>
        public readonly XmlElementView Current =>
            _document is not null && _currentIndex >= 0 ? new XmlElementView(_document, _currentIndex) : default;

        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator for foreach iteration.</summary>
        public readonly ElementEnumerator GetEnumerator() =>
            _document is not null
                ? new ElementEnumerator(_document, _parentIndex, _endIndex, _filterLocal, _filterNs)
                : default;

        readonly IEnumerator<XmlElementView> IEnumerable<XmlElementView>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances the enumerator to the next matching child element.</summary>
        public bool MoveNext()
        {
            if (_document is null) return false;
            return _document.TryAdvanceElement(_endIndex, ref _cursor, _filterLocal, _filterNs, out _currentIndex);
        }

        /// <summary>Resets the enumerator to its initial position.</summary>
        public void Reset()
        {
            _cursor = _parentIndex + 1;
            _currentIndex = -1;
        }

        /// <inheritdoc />
        public readonly void Dispose() { }
    }

    /// <summary>Zero-allocation enumerator over an element's non-declaration attributes.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct AttributeEnumerator : IEnumerable<XmlAttributeView>, IEnumerator<XmlAttributeView>
    {
        private readonly XmlDocument? _document;
        private readonly int _parentIndex;
        private readonly int _endIndex;
        private int _cursor;
        private int _currentIndex;

        internal AttributeEnumerator(XmlDocument document, int parentIndex, int endIndex)
        {
            _document = document;
            _parentIndex = parentIndex;
            _endIndex = endIndex;
            _cursor = parentIndex + 1;
            _currentIndex = -1;
        }

        /// <summary>Gets the attribute at the current position of the enumerator.</summary>
        public readonly XmlAttributeView Current =>
            _document is not null && _currentIndex >= 0 ? new XmlAttributeView(_document, _currentIndex) : default;

        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator for foreach iteration.</summary>
        public readonly AttributeEnumerator GetEnumerator() =>
            _document is not null ? new AttributeEnumerator(_document, _parentIndex, _endIndex) : default;

        readonly IEnumerator<XmlAttributeView> IEnumerable<XmlAttributeView>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances the enumerator to the next non-declaration attribute.</summary>
        public bool MoveNext()
        {
            if (_document is null) return false;
            return _document.TryAdvanceAttribute(_endIndex, ref _cursor, out _currentIndex);
        }

        /// <summary>Resets the enumerator to its initial position.</summary>
        public void Reset()
        {
            _cursor = _parentIndex + 1;
            _currentIndex = -1;
        }

        /// <inheritdoc />
        public readonly void Dispose() { }
    }

    /// <summary>Zero-allocation enumerator over an element's immediate child nodes in document order.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct NodeEnumerator : IEnumerable<XmlNodeView>, IEnumerator<XmlNodeView>
    {
        private readonly XmlDocument? _document;
        private readonly int _parentIndex;
        private readonly int _endIndex;
        private int _cursor;
        private int _currentIndex;

        internal NodeEnumerator(XmlDocument document, int parentIndex, int endIndex)
        {
            _document = document;
            _parentIndex = parentIndex;
            _endIndex = endIndex;
            _cursor = parentIndex + 1;
            _currentIndex = -1;
        }

        /// <summary>Gets the node at the current position of the enumerator.</summary>
        public readonly XmlNodeView Current =>
            _document is not null && _currentIndex >= 0 ? new XmlNodeView(_document, _currentIndex) : default;

        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator for foreach iteration.</summary>
        public readonly NodeEnumerator GetEnumerator() =>
            _document is not null ? new NodeEnumerator(_document, _parentIndex, _endIndex) : default;

        readonly IEnumerator<XmlNodeView> IEnumerable<XmlNodeView>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances the enumerator to the next immediate child node.</summary>
        public bool MoveNext()
        {
            if (_document is null) return false;
            return _document.TryAdvanceNode(_endIndex, ref _cursor, out _currentIndex);
        }

        /// <summary>Resets the enumerator to its initial position.</summary>
        public void Reset()
        {
            _cursor = _parentIndex + 1;
            _currentIndex = -1;
        }

        /// <inheritdoc />
        public readonly void Dispose() { }
    }
}

/// <summary>A non-owning view of an attribute inside an <see cref="XmlDocument"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlAttributeView : IEquatable<XmlAttributeView>
{
    private readonly XmlDocument? _document;
    private readonly int _index;

    internal XmlAttributeView(XmlDocument document, int index)
    {
        _document = document;
        _index = index;
    }

    private XmlDocument Document => _document ?? throw new InvalidOperationException("Uninitialized attribute view.");

    /// <summary>Gets the attribute's local name.</summary>
    public string LocalName => Document.GetLocalName(_index);

    /// <summary>Gets the attribute's namespace prefix, or the empty string.</summary>
    public string Prefix => Document.GetPrefix(_index);

    /// <summary>Gets the attribute's namespace URI, or the empty string.</summary>
    public string NamespaceUri => Document.GetNamespaceUri(_index);

    /// <summary>Gets the decoded attribute value.</summary>
    public string Value => Document.GetTokenValue(_index);

    /// <summary>Compares the attribute's local name against a UTF-8 byte span without allocating.</summary>
    public bool LocalNameEquals(ReadOnlySpan<byte> utf8Text) => Document.LocalNameEqualsUtf8(_index, utf8Text);

    /// <summary>Compares the attribute's namespace URI against a UTF-8 byte span without allocating.</summary>
    public bool NamespaceUriEquals(ReadOnlySpan<byte> utf8Text) => Document.NamespaceUriEqualsUtf8(_index, utf8Text);

    /// <summary>Compares the attribute's namespace URI against a character span without allocating.</summary>
    public bool NamespaceUriEquals(ReadOnlySpan<char> text) => Document.NamespaceUriEqualsChars(_index, text);

    /// <summary>Compares the attribute's decoded value against a UTF-8 byte span without allocating.</summary>
    public bool ValueEquals(ReadOnlySpan<byte> utf8Text) => Document.AttributeValueEqualsUtf8(_index, utf8Text);

    /// <summary>Compares the attribute's decoded value against a character span without allocating.</summary>
    public bool ValueEquals(ReadOnlySpan<char> text) => Document.AttributeValueEqualsChars(_index, text);

    /// <inheritdoc />
    public bool Equals(XmlAttributeView other) => ReferenceEquals(_document, other._document) && _index == other._index;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XmlAttributeView other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_document, _index);

    /// <summary>Determines whether two attribute views refer to the same attribute in the same document.</summary>
    public static bool operator ==(XmlAttributeView left, XmlAttributeView right) => left.Equals(right);

    /// <summary>Determines whether two attribute views refer to different attributes or documents.</summary>
    public static bool operator !=(XmlAttributeView left, XmlAttributeView right) => !left.Equals(right);
}

/// <summary>A non-owning view of a child node (element, text, CDATA, comment, processing instruction, or whitespace) in document order.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlNodeView : IEquatable<XmlNodeView>
{
    private readonly XmlDocument? _document;
    private readonly int _index;

    internal XmlNodeView(XmlDocument document, int index)
    {
        _document = document;
        _index = index;
    }

    private XmlDocument Document => _document ?? throw new InvalidOperationException("Uninitialized node view.");

    /// <summary>Gets the kind of XML node represented by this view.</summary>
    public XmlDomNodeKind Kind => Document.GetDomNodeKind(_index);

    /// <summary>Returns this node as an <see cref="XmlElementView"/>; throws <see cref="InvalidOperationException"/> if <see cref="Kind"/> is not <see cref="XmlDomNodeKind.Element"/>.</summary>
    public XmlElementView AsElement()
    {
        if (Kind != XmlDomNodeKind.Element)
            throw new InvalidOperationException("This XML node view is not an element.");
        return new XmlElementView(Document, _index);
    }

    /// <summary>Gets the target name for a processing instruction, or the empty string for other node kinds.</summary>
    public string Target => Kind == XmlDomNodeKind.ProcessingInstruction ? Document.GetFullName(_index) : string.Empty;

    /// <summary>Gets the decoded text value for leaf nodes, or <see cref="XmlElementView.GetInnerText"/> for element nodes.</summary>
    public string Value => Kind == XmlDomNodeKind.Element ? Document.InnerText(_index) : Document.GetTokenValue(_index);

    /// <inheritdoc />
    public bool Equals(XmlNodeView other) => ReferenceEquals(_document, other._document) && _index == other._index;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XmlNodeView other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_document, _index);

    /// <summary>Determines whether two node views refer to the same node in the same document.</summary>
    public static bool operator ==(XmlNodeView left, XmlNodeView right) => left.Equals(right);

    /// <summary>Determines whether two node views refer to different nodes or documents.</summary>
    public static bool operator !=(XmlNodeView left, XmlNodeView right) => !left.Equals(right);
}
