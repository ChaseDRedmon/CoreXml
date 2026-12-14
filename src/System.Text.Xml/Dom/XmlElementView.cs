namespace System.Text.Xml.Dom;

/// <summary>A non-owning view of an element. All operations require its document to remain alive.</summary>
public readonly struct XmlElementView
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
    public string LocalName
    {
        get
        {
            string name = Document.Name(_index);
            return name[(name.IndexOf(':', StringComparison.Ordinal) + 1)..];
        }
    }

    /// <summary>Gets the original namespace prefix, or the empty string.</summary>
    public string Prefix
    {
        get
        {
            string name = Document.Name(_index);
            int colon = name.IndexOf(':', StringComparison.Ordinal);
            return colon < 0 ? string.Empty : name[..colon];
        }
    }

    /// <summary>Gets the namespace URI in scope on this element, or the empty string.</summary>
    public string NamespaceUri => Document.NamespaceUri(_index);

    /// <summary>Gets an attribute by expanded name, or null if absent. The default namespace never qualifies an attribute.</summary>
    public string? GetAttribute(string localName, string namespaceUri = "") =>
        Document.Attribute(_index, localName, namespaceUri);

    /// <summary>Enumerates the immediate child elements in document order.</summary>
    public IEnumerable<XmlElementView> EnumerateElements() => Document.Elements(_index);

    /// <summary>Gets decoded descendant text, including retained whitespace and CDATA, in document order.</summary>
    public string GetInnerText() => Document.InnerText(_index);

    /// <summary>Gets the byte count of this element's exact input slice, including its markup.</summary>
    public int RawUtf8Length => Document.RawLength(_index);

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
}
