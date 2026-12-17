using System.Collections;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Xml.Dom;

namespace System.Text.Xml.XPath;

/// <summary>Identifies the W3C XPath 1.0 data model node kind.</summary>
public enum XmlXPathNodeKind : byte
{
    /// <summary>The synthetic document root node (<c>/</c>).</summary>
    Root = 1,

    /// <summary>An XML element node.</summary>
    Element = 2,

    /// <summary>An ordinary (non-declaration) XML attribute node.</summary>
    Attribute = 3,

    /// <summary>An in-scope namespace node on an element.</summary>
    Namespace = 4,

    /// <summary>A coalesced XML character data / CDATA / whitespace text node.</summary>
    Text = 5,

    /// <summary>An XML comment node.</summary>
    Comment = 6,

    /// <summary>An XML processing instruction node.</summary>
    ProcessingInstruction = 7,
}

/// <summary>
/// Indexed, read-only XPath 1.0 data model projection built in a single pass over an <see cref="XmlDocument"/>.
/// Reusable across arbitrarily many XPath evaluations while the underlying <see cref="XmlDocument"/> remains undisposed.
/// </summary>
public sealed class XmlXPathDocument
{
    [StructLayout(LayoutKind.Auto)]
    internal struct NodeRecord
    {
        public XmlXPathNodeKind Kind;
        public int Parent;          // -1 for Root
        public int FirstChild;      // -1 if none
        public int NextSibling;     // -1 if none
        public int PreviousSibling; // -1 if none
        public int FirstAttribute;  // Element: start index of attributes (immediately following element)
        public int AttributeCount;  // Element: number of ordinary attributes
        public int SubtreeEnd;      // Exclusive end index in _nodes[] for Root/Element; index + 1 for leaves
        public int SourceRowIndex;  // Row index in XmlDocument (-1 for Root)
        public string? CoalescedText; // Non-null only when 2+ adjacent DOM text/CDATA/whitespace rows merged
    }

    private readonly XmlDocument _sourceDocument;
    private readonly NodeRecord[] _nodes;
    private readonly int _rootElementOrder;
    private readonly Dictionary<int, XmlNamespaceView[]> _namespaceCache = new();
    private Dictionary<string, int>? _idIndex;

    private XmlXPathDocument(XmlDocument sourceDocument, NodeRecord[] nodes, int rootElementOrder)
    {
        _sourceDocument = sourceDocument;
        _nodes = nodes;
        _rootElementOrder = rootElementOrder;
    }

    /// <summary>Builds a reusable XPath 1.0 indexed tree over <paramref name="document"/> in O(N) time.</summary>
    public static XmlXPathDocument Create(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int estimated = Math.Max(8, document.RowCount);
        var list = new List<NodeRecord>(estimated);

        // Index 0: Synthetic XPath Document Root node ('/')
        list.Add(new NodeRecord
        {
            Kind = XmlXPathNodeKind.Root,
            Parent = -1,
            FirstChild = -1,
            NextSibling = -1,
            PreviousSibling = -1,
            FirstAttribute = 0,
            AttributeCount = 0,
            SubtreeEnd = 1,
            SourceRowIndex = -1,
        });

        int rootElemOrder = -1;
        int prevTopChild = -1;

        foreach (XmlNodeView topNode in document.EnumerateDocumentNodes())
        {
            int addedOrder;
            switch (topNode.Kind)
            {
                case XmlDomNodeKind.Element:
                {
                    XmlElementView rootElem = topNode.AsElement();
                    addedOrder = AppendElementIterative(list, rootElem, parentOrder: 0);
                    rootElemOrder = addedOrder;
                    break;
                }
                case XmlDomNodeKind.Comment:
                    addedOrder = list.Count;
                    list.Add(new NodeRecord
                    {
                        Kind = XmlXPathNodeKind.Comment,
                        Parent = 0,
                        FirstChild = -1,
                        NextSibling = -1,
                        PreviousSibling = prevTopChild,
                        SubtreeEnd = addedOrder + 1,
                        SourceRowIndex = topNode.DocumentOrder,
                    });
                    break;
                case XmlDomNodeKind.ProcessingInstruction:
                    addedOrder = list.Count;
                    list.Add(new NodeRecord
                    {
                        Kind = XmlXPathNodeKind.ProcessingInstruction,
                        Parent = 0,
                        FirstChild = -1,
                        NextSibling = -1,
                        PreviousSibling = prevTopChild,
                        SubtreeEnd = addedOrder + 1,
                        SourceRowIndex = topNode.DocumentOrder,
                    });
                    break;
                default:
                    continue;
            }

            LinkChild(list, parentOrder: 0, childOrder: addedOrder, ref prevTopChild);
        }

        NodeRecord rootRec = list[0];
        rootRec.SubtreeEnd = list.Count;
        list[0] = rootRec;

        return new XmlXPathDocument(document, list.ToArray(), rootElemOrder);
    }

    /// <summary>Gets the underlying <see cref="XmlDocument"/>.</summary>
    public XmlDocument SourceDocument => _sourceDocument;

    /// <summary>Gets the synthetic document root node (<c>/</c>).</summary>
    public XmlXPathNode RootNode => new(this, 0);

    /// <summary>Gets the document's root element node.</summary>
    public XmlXPathNode RootElementNode => new(this, _rootElementOrder);

    /// <summary>Gets the total number of indexed non-namespace nodes in this document (dense upper bound for <see cref="XmlXPathNode.DocumentOrder"/>).</summary>
    public int NodeCount => _nodes.Length;

    /// <summary>Gets the XPath node at the specified dense <paramref name="documentOrder"/>.</summary>
    public XmlXPathNode GetNode(int documentOrder)
    {
        if ((uint)documentOrder >= (uint)_nodes.Length)
            throw new ArgumentOutOfRangeException(nameof(documentOrder));
        return new XmlXPathNode(this, documentOrder);
    }

    /// <summary>Attempts to locate the <see cref="XmlXPathNode"/> corresponding to an <see cref="XmlElementView"/> from <see cref="SourceDocument"/>.</summary>
    public bool TryGetNodeForElement(XmlElementView element, out XmlXPathNode node)
    {
        if (!ReferenceEquals(element.OwnerDocument, _sourceDocument))
        {
            node = default;
            return false;
        }

        int targetRow = element.DocumentOrder;
        // SourceRowIndex is strictly increasing across Element records (and Root has -1).
        int lo = 1;
        int hi = _nodes.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int row = _nodes[mid].SourceRowIndex;
            if (row == targetRow)
            {
                if (_nodes[mid].Kind == XmlXPathNodeKind.Element)
                {
                    node = new XmlXPathNode(this, mid);
                    return true;
                }
                break;
            }
            if (row < targetRow)
                lo = mid + 1;
            else
                hi = mid - 1;
        }

        // Linear fallback in case coalesced text or attributes share boundary row ordering.
        for (int i = 1; i < _nodes.Length; i++)
        {
            if (_nodes[i].Kind == XmlXPathNodeKind.Element && _nodes[i].SourceRowIndex == targetRow)
            {
                node = new XmlXPathNode(this, i);
                return true;
            }
        }

        node = default;
        return false;
    }

    internal ref readonly NodeRecord GetRecord(int order) => ref _nodes[order];

    internal XmlNamespaceView[] GetElementNamespaces(int elementOrder)
    {
        lock (_namespaceCache)
        {
            if (_namespaceCache.TryGetValue(elementOrder, out XmlNamespaceView[]? cached))
                return cached;

            _sourceDocument.TryGetElementAt(_nodes[elementOrder].SourceRowIndex, out XmlElementView elem);
            var list = new List<XmlNamespaceView>(8);
            foreach (XmlNamespaceView ns in elem.EnumerateNamespaces())
                list.Add(ns);

            // Deterministic order: default namespace first (empty prefix), then ordinal prefix sort (xml included).
            list.Sort(static (a, b) => string.CompareOrdinal(a.Prefix, b.Prefix));
            XmlNamespaceView[] arr = list.ToArray();
            _namespaceCache[elementOrder] = arr;
            return arr;
        }
    }

    internal bool TryFindElementById(string id, out int elementOrder) =>
        TryFindElementById(id.AsSpan(), out elementOrder);

    internal bool TryFindElementById(ReadOnlySpan<char> id, out int elementOrder)
    {
        Dictionary<string, int>? index = Volatile.Read(ref _idIndex);
        if (index is null)
        {
            var built = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 1; i < _nodes.Length; i++)
            {
                ref readonly NodeRecord rec = ref _nodes[i];
                if (rec.Kind != XmlXPathNodeKind.Element || rec.AttributeCount == 0)
                    continue;

                int attrEnd = rec.FirstAttribute + rec.AttributeCount;
                for (int a = rec.FirstAttribute; a < attrEnd; a++)
                {
                    if (_sourceDocument.TryGetAttributeAt(_nodes[a].SourceRowIndex, out XmlAttributeView attr))
                    {
                        bool isXmlId = attr.LocalNameEquals("id") && attr.NamespaceUriEquals(XmlNamespaceContext.XmlNamespaceUri);
                        bool isIdAttr = isXmlId ||
                            (attr.NamespaceUri.Length == 0 && (attr.LocalNameEquals("Id") || attr.LocalNameEquals("ID") || attr.LocalNameEquals("id")));
                        if (isIdAttr)
                        {
                            string val = isXmlId ? XmlId.Normalize(attr.Value) : attr.Value;
                            if (val.Length > 0)
                                built.TryAdd(val, i);
                        }
                    }
                }
            }
            index = Interlocked.CompareExchange(ref _idIndex, built, null) ?? built;
        }

        return index.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(id, out elementOrder);
    }

    internal string GetNodeLocalName(int order, int nsOrdinal)
    {
        if (nsOrdinal >= 0)
            return GetElementNamespaces(order)[nsOrdinal].Prefix;

        ref readonly NodeRecord rec = ref _nodes[order];
        switch (rec.Kind)
        {
            case XmlXPathNodeKind.Element:
                _sourceDocument.TryGetElementAt(rec.SourceRowIndex, out XmlElementView elem);
                return elem.LocalName;
            case XmlXPathNodeKind.Attribute:
                _sourceDocument.TryGetAttributeAt(rec.SourceRowIndex, out XmlAttributeView attr);
                return attr.LocalName;
            case XmlXPathNodeKind.ProcessingInstruction:
                _sourceDocument.TryGetNodeAt(rec.SourceRowIndex, out XmlNodeView pi);
                return pi.Target;
            default:
                return string.Empty;
        }
    }

    internal string GetNodePrefix(int order, int nsOrdinal)
    {
        if (nsOrdinal >= 0)
            return string.Empty;

        ref readonly NodeRecord rec = ref _nodes[order];
        switch (rec.Kind)
        {
            case XmlXPathNodeKind.Element:
                _sourceDocument.TryGetElementAt(rec.SourceRowIndex, out XmlElementView elem);
                return elem.Prefix;
            case XmlXPathNodeKind.Attribute:
                _sourceDocument.TryGetAttributeAt(rec.SourceRowIndex, out XmlAttributeView attr);
                return attr.Prefix;
            default:
                return string.Empty;
        }
    }

    internal string GetNodeNamespaceUri(int order, int nsOrdinal)
    {
        if (nsOrdinal >= 0)
            return string.Empty;

        ref readonly NodeRecord rec = ref _nodes[order];
        switch (rec.Kind)
        {
            case XmlXPathNodeKind.Element:
                _sourceDocument.TryGetElementAt(rec.SourceRowIndex, out XmlElementView elem);
                return elem.NamespaceUri;
            case XmlXPathNodeKind.Attribute:
                _sourceDocument.TryGetAttributeAt(rec.SourceRowIndex, out XmlAttributeView attr);
                return attr.NamespaceUri;
            default:
                return string.Empty;
        }
    }

    internal string GetNodeQualifiedName(int order, int nsOrdinal)
    {
        if (nsOrdinal >= 0)
            return GetElementNamespaces(order)[nsOrdinal].Prefix;

        ref readonly NodeRecord rec = ref _nodes[order];
        switch (rec.Kind)
        {
            case XmlXPathNodeKind.Element:
            {
                _sourceDocument.TryGetElementAt(rec.SourceRowIndex, out XmlElementView elem);
                string p = elem.Prefix;
                return p.Length == 0 ? elem.LocalName : string.Concat(p, ":", elem.LocalName);
            }
            case XmlXPathNodeKind.Attribute:
            {
                _sourceDocument.TryGetAttributeAt(rec.SourceRowIndex, out XmlAttributeView attr);
                string p = attr.Prefix;
                return p.Length == 0 ? attr.LocalName : string.Concat(p, ":", attr.LocalName);
            }
            case XmlXPathNodeKind.ProcessingInstruction:
            {
                _sourceDocument.TryGetNodeAt(rec.SourceRowIndex, out XmlNodeView pi);
                return pi.Target;
            }
            default:
                return string.Empty;
        }
    }

    internal string GetNodeStringValue(int order, int nsOrdinal)
    {
        if (nsOrdinal >= 0)
            return GetElementNamespaces(order)[nsOrdinal].NamespaceUri;

        ref readonly NodeRecord rec = ref _nodes[order];
        switch (rec.Kind)
        {
            case XmlXPathNodeKind.Root:
                return _sourceDocument.RootElement.GetInnerText();
            case XmlXPathNodeKind.Element:
                _sourceDocument.TryGetElementAt(rec.SourceRowIndex, out XmlElementView elem);
                return elem.GetInnerText();
            case XmlXPathNodeKind.Attribute:
                _sourceDocument.TryGetAttributeAt(rec.SourceRowIndex, out XmlAttributeView attr);
                return attr.Value;
            case XmlXPathNodeKind.Text:
                if (rec.CoalescedText is not null)
                    return rec.CoalescedText;
                _sourceDocument.TryGetNodeAt(rec.SourceRowIndex, out XmlNodeView txt);
                return txt.Value;
            case XmlXPathNodeKind.Comment:
            case XmlXPathNodeKind.ProcessingInstruction:
                _sourceDocument.TryGetNodeAt(rec.SourceRowIndex, out XmlNodeView leaf);
                return leaf.Value;
            default:
                return string.Empty;
        }
    }

    internal int? GetRawUtf8StartOffset(int order, int nsOrdinal)
    {
        if (nsOrdinal >= 0)
            return null;

        ref readonly NodeRecord rec = ref _nodes[order];
        if (rec.Kind == XmlXPathNodeKind.Element && _sourceDocument.TryGetElementAt(rec.SourceRowIndex, out XmlElementView elem))
            return elem.RawUtf8StartOffset;
        if (rec.Kind == XmlXPathNodeKind.Attribute && _sourceDocument.TryGetAttributeAt(rec.SourceRowIndex, out XmlAttributeView attr))
            return attr.OwnerElement.RawUtf8StartOffset;
        return null;
    }

    private static int AppendElementIterative(List<NodeRecord> list, XmlElementView rootElement, int parentOrder)
    {
        var stack = new Stack<BuildFrame>(16);
        int rootOrder = BeginElement(list, rootElement, parentOrder);
        stack.Push(new BuildFrame(rootOrder, rootElement.EnumerateNodes()));

        while (stack.Count > 0)
        {
            BuildFrame frame = stack.Pop();
            bool pushedChild = false;

            while (frame.Enumerator.MoveNext())
            {
                XmlNodeView child = frame.Enumerator.Current;
                XmlDomNodeKind kind = child.Kind;

                if (kind is XmlDomNodeKind.Text or XmlDomNodeKind.CData or XmlDomNodeKind.Whitespace)
                {
                    string val = child.Value;
                    if (val.Length == 0)
                        continue;

                    if (frame.PendingTextStartRow < 0)
                    {
                        frame.PendingTextStartRow = child.DocumentOrder;
                        frame.PendingSingleText = val;
                    }
                    else
                    {
                        frame.PendingTextBuilder ??= new StringBuilder(frame.PendingSingleText);
                        frame.PendingTextBuilder.Append(val);
                    }
                    continue;
                }

                FlushPendingText(list, ref frame);

                if (kind == XmlDomNodeKind.Element)
                {
                    XmlElementView childElem = child.AsElement();
                    int childOrder = BeginElement(list, childElem, frame.ElementOrder);
                    LinkChild(list, frame.ElementOrder, childOrder, ref frame.PrevChildOrder);
                    // Resume parent frame after completing child subtree.
                    stack.Push(frame);
                    stack.Push(new BuildFrame(childOrder, childElem.EnumerateNodes()));
                    pushedChild = true;
                    break;
                }

                if (kind is XmlDomNodeKind.Comment or XmlDomNodeKind.ProcessingInstruction)
                {
                    int leafOrder = list.Count;
                    list.Add(new NodeRecord
                    {
                        Kind = kind == XmlDomNodeKind.Comment ? XmlXPathNodeKind.Comment : XmlXPathNodeKind.ProcessingInstruction,
                        Parent = frame.ElementOrder,
                        FirstChild = -1,
                        NextSibling = -1,
                        PreviousSibling = frame.PrevChildOrder,
                        SubtreeEnd = leafOrder + 1,
                        SourceRowIndex = child.DocumentOrder,
                    });
                    LinkChild(list, frame.ElementOrder, leafOrder, ref frame.PrevChildOrder);
                }
            }

            if (!pushedChild)
            {
                FlushPendingText(list, ref frame);
                NodeRecord elemRec = list[frame.ElementOrder];
                elemRec.SubtreeEnd = list.Count;
                list[frame.ElementOrder] = elemRec;
            }
        }

        return rootOrder;
    }

    private static int BeginElement(List<NodeRecord> list, XmlElementView element, int parentOrder)
    {
        int elemOrder = list.Count;
        int firstAttr = elemOrder + 1;
        list.Add(new NodeRecord
        {
            Kind = XmlXPathNodeKind.Element,
            Parent = parentOrder,
            FirstChild = -1,
            NextSibling = -1,
            PreviousSibling = -1,
            FirstAttribute = firstAttr,
            AttributeCount = 0,
            SubtreeEnd = firstAttr,
            SourceRowIndex = element.DocumentOrder,
        });

        int attrCount = 0;
        if (element.HasAttributes)
        {
            foreach (XmlAttributeView attr in element.EnumerateAttributes())
            {
                int attrOrder = list.Count;
                list.Add(new NodeRecord
                {
                    Kind = XmlXPathNodeKind.Attribute,
                    Parent = elemOrder,
                    FirstChild = -1,
                    NextSibling = -1,
                    PreviousSibling = -1,
                    SubtreeEnd = attrOrder + 1,
                    SourceRowIndex = attr.DocumentOrder,
                });
                attrCount++;
            }
        }

        if (attrCount > 0)
        {
            NodeRecord rec = list[elemOrder];
            rec.AttributeCount = attrCount;
            list[elemOrder] = rec;
        }

        return elemOrder;
    }

    private static void FlushPendingText(List<NodeRecord> list, ref BuildFrame frame)
    {
        if (frame.PendingTextStartRow < 0)
            return;

        int textOrder = list.Count;
        string? coalesced = frame.PendingTextBuilder?.ToString();
        list.Add(new NodeRecord
        {
            Kind = XmlXPathNodeKind.Text,
            Parent = frame.ElementOrder,
            FirstChild = -1,
            NextSibling = -1,
            PreviousSibling = frame.PrevChildOrder,
            SubtreeEnd = textOrder + 1,
            SourceRowIndex = frame.PendingTextStartRow,
            CoalescedText = coalesced,
        });
        LinkChild(list, frame.ElementOrder, textOrder, ref frame.PrevChildOrder);

        frame.PendingTextStartRow = -1;
        frame.PendingSingleText = null;
        frame.PendingTextBuilder = null;
    }

    private static void LinkChild(List<NodeRecord> list, int parentOrder, int childOrder, ref int prevChildOrder)
    {
        if (prevChildOrder < 0)
        {
            NodeRecord p = list[parentOrder];
            p.FirstChild = childOrder;
            list[parentOrder] = p;
        }
        else
        {
            NodeRecord prev = list[prevChildOrder];
            prev.NextSibling = childOrder;
            list[prevChildOrder] = prev;

            NodeRecord child = list[childOrder];
            child.PreviousSibling = prevChildOrder;
            list[childOrder] = child;
        }
        prevChildOrder = childOrder;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct BuildFrame(int elementOrder, XmlElementView.NodeEnumerator enumerator)
    {
        public readonly int ElementOrder = elementOrder;
        public XmlElementView.NodeEnumerator Enumerator = enumerator;
        public int PrevChildOrder = -1;
        public int PendingTextStartRow = -1;
        public string? PendingSingleText;
        public StringBuilder? PendingTextBuilder;
    }
}

/// <summary>A lightweight value-type handle to any XPath 1.0 node within an <see cref="XmlXPathDocument"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct XmlXPathNode : IEquatable<XmlXPathNode>, IComparable<XmlXPathNode>
{
    private readonly XmlXPathDocument? _document;
    private readonly int _order;
    private readonly int _namespaceOrdinal; // -1 for non-namespace nodes; >= 0 for Namespace axis nodes on _order element

    internal XmlXPathNode(XmlXPathDocument document, int order, int namespaceOrdinal = -1)
    {
        _document = document;
        _order = order;
        _namespaceOrdinal = namespaceOrdinal;
    }

    private XmlXPathDocument Document => _document ?? throw new InvalidOperationException("Uninitialized XPath node.");

    /// <summary>Gets the owning <see cref="XmlXPathDocument"/>.</summary>
    public XmlXPathDocument OwnerDocument => Document;

    /// <summary>Gets the XPath 1.0 node kind.</summary>
    public XmlXPathNodeKind Kind
    {
        get
        {
            XmlXPathDocument doc = Document;
            return _namespaceOrdinal >= 0 ? XmlXPathNodeKind.Namespace : doc.GetRecord(_order).Kind;
        }
    }

    /// <summary>Gets the dense zero-based preorder document-order index within <see cref="OwnerDocument"/> (for namespace nodes, the owner element's order).</summary>
    public int DocumentOrder => _order;

    internal int NamespaceOrdinal => _namespaceOrdinal;

    /// <summary>Gets the local name of this node (namespace prefix for namespace nodes, PI target for PIs, empty string for root/text/comment).</summary>
    public string LocalName => Document.GetNodeLocalName(_order, _namespaceOrdinal);

    /// <summary>Gets the namespace prefix of this element or attribute node, or empty string.</summary>
    public string Prefix => Document.GetNodePrefix(_order, _namespaceOrdinal);

    /// <summary>Gets the namespace URI of this element or attribute node, or empty string.</summary>
    public string NamespaceUri => Document.GetNodeNamespaceUri(_order, _namespaceOrdinal);

    /// <summary>Gets the XPath <c>name()</c> value (qualified name for elements/attributes, prefix for namespaces, target for PIs).</summary>
    public string Name => Document.GetNodeQualifiedName(_order, _namespaceOrdinal);

    /// <summary>Gets the XPath 1.0 §5 string-value of this node.</summary>
    public string StringValue => Document.GetNodeStringValue(_order, _namespaceOrdinal);

    /// <summary>Gets the parent node, or <see langword="null"/> for the document root.</summary>
    public XmlXPathNode? Parent
    {
        get
        {
            XmlXPathDocument doc = Document;
            if (_namespaceOrdinal >= 0)
                return new XmlXPathNode(doc, _order);
            int p = doc.GetRecord(_order).Parent;
            return p >= 0 ? new XmlXPathNode(doc, p) : null;
        }
    }

    /// <summary>Gets the first child node, or <see langword="null"/> if this node has no children.</summary>
    public XmlXPathNode? FirstChild
    {
        get
        {
            XmlXPathDocument doc = Document;
            if (_namespaceOrdinal >= 0)
                return null;
            int c = doc.GetRecord(_order).FirstChild;
            return c >= 0 ? new XmlXPathNode(doc, c) : null;
        }
    }

    /// <summary>Gets the next sibling node, or <see langword="null"/> if none.</summary>
    public XmlXPathNode? NextSibling
    {
        get
        {
            XmlXPathDocument doc = Document;
            if (_namespaceOrdinal >= 0)
                return null;
            int s = doc.GetRecord(_order).NextSibling;
            return s >= 0 ? new XmlXPathNode(doc, s) : null;
        }
    }

    /// <summary>Gets the previous sibling node, or <see langword="null"/> if none.</summary>
    public XmlXPathNode? PreviousSibling
    {
        get
        {
            XmlXPathDocument doc = Document;
            if (_namespaceOrdinal >= 0)
                return null;
            int s = doc.GetRecord(_order).PreviousSibling;
            return s >= 0 ? new XmlXPathNode(doc, s) : null;
        }
    }

    /// <summary>Gets the zero-based UTF-8 byte offset of this element (or owning element for attributes) in the source document, if available.</summary>
    public int? RawUtf8StartOffset => Document.GetRawUtf8StartOffset(_order, _namespaceOrdinal);

    /// <summary>Attempts to retrieve the underlying <see cref="XmlElementView"/> if this node is an element.</summary>
    public bool TryGetElementView(out XmlElementView element)
    {
        XmlXPathDocument doc = Document;
        if (_namespaceOrdinal < 0 && doc.GetRecord(_order).Kind == XmlXPathNodeKind.Element)
            return doc.SourceDocument.TryGetElementAt(doc.GetRecord(_order).SourceRowIndex, out element);
        element = default;
        return false;
    }

    /// <summary>Attempts to retrieve the underlying <see cref="XmlAttributeView"/> if this node is an attribute.</summary>
    public bool TryGetAttributeView(out XmlAttributeView attribute)
    {
        XmlXPathDocument doc = Document;
        if (_namespaceOrdinal < 0 && doc.GetRecord(_order).Kind == XmlXPathNodeKind.Attribute)
            return doc.SourceDocument.TryGetAttributeAt(doc.GetRecord(_order).SourceRowIndex, out attribute);
        attribute = default;
        return false;
    }

    /// <summary>Attempts to retrieve the underlying <see cref="XmlNodeView"/> if this node is an element, text, comment, or PI.</summary>
    public bool TryGetNodeView(out XmlNodeView node)
    {
        XmlXPathDocument doc = Document;
        if (_namespaceOrdinal < 0)
        {
            int row = doc.GetRecord(_order).SourceRowIndex;
            if (row >= 0 && doc.GetRecord(_order).Kind != XmlXPathNodeKind.Attribute)
                return doc.SourceDocument.TryGetNodeAt(row, out node);
        }
        node = default;
        return false;
    }

    /// <summary>Attempts to retrieve the underlying <see cref="XmlNamespaceView"/> if this node is a namespace node.</summary>
    public bool TryGetNamespaceView(out XmlNamespaceView ns)
    {
        XmlXPathDocument doc = Document;
        if (_namespaceOrdinal >= 0)
        {
            ns = doc.GetElementNamespaces(_order)[_namespaceOrdinal];
            return true;
        }
        ns = default;
        return false;
    }

    /// <summary>Enumerates immediate child nodes in document order.</summary>
    public ChildEnumerator EnumerateChildren()
    {
        XmlXPathDocument doc = Document;
        int first = _namespaceOrdinal >= 0 ? -1 : doc.GetRecord(_order).FirstChild;
        return new ChildEnumerator(doc, first);
    }

    /// <summary>Enumerates attribute nodes on this element in document order.</summary>
    public AttributeEnumerator EnumerateAttributes()
    {
        XmlXPathDocument doc = Document;
        if (_namespaceOrdinal >= 0 || doc.GetRecord(_order).Kind != XmlXPathNodeKind.Element)
            return default;
        ref readonly XmlXPathDocument.NodeRecord rec = ref doc.GetRecord(_order);
        return new AttributeEnumerator(doc, rec.FirstAttribute, rec.FirstAttribute + rec.AttributeCount);
    }

    /// <summary>Enumerates in-scope namespace nodes on this element.</summary>
    public NamespaceEnumerator EnumerateNamespaces()
    {
        XmlXPathDocument doc = Document;
        if (_namespaceOrdinal >= 0 || doc.GetRecord(_order).Kind != XmlXPathNodeKind.Element)
            return default;
        return new NamespaceEnumerator(doc, _order, doc.GetElementNamespaces(_order).Length);
    }

    /// <inheritdoc />
    public bool Equals(XmlXPathNode other) =>
        ReferenceEquals(_document, other._document) &&
        _order == other._order &&
        _namespaceOrdinal == other._namespaceOrdinal;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XmlXPathNode other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_document, _order, _namespaceOrdinal);

    /// <summary>Compares two nodes from the same document by W3C XPath 1.0 document order.</summary>
    public int CompareTo(XmlXPathNode other)
    {
        int cmp = _order.CompareTo(other._order);
        if (cmp != 0)
            return cmp;
        // Same _order: Element (_namespaceOrdinal == -1) precedes its Namespace nodes (_namespaceOrdinal >= 0).
        return _namespaceOrdinal.CompareTo(other._namespaceOrdinal);
    }

    /// <summary>Determines whether two node handles refer to the same node.</summary>
    public static bool operator ==(XmlXPathNode left, XmlXPathNode right) => left.Equals(right);

    /// <summary>Determines whether two node handles refer to different nodes.</summary>
    public static bool operator !=(XmlXPathNode left, XmlXPathNode right) => !left.Equals(right);

    /// <summary>Compares two nodes in document order.</summary>
    public static bool operator <(XmlXPathNode left, XmlXPathNode right) => left.CompareTo(right) < 0;

    /// <summary>Compares two nodes in document order.</summary>
    public static bool operator <=(XmlXPathNode left, XmlXPathNode right) => left.CompareTo(right) <= 0;

    /// <summary>Compares two nodes in document order.</summary>
    public static bool operator >(XmlXPathNode left, XmlXPathNode right) => left.CompareTo(right) > 0;

    /// <summary>Compares two nodes in document order.</summary>
    public static bool operator >=(XmlXPathNode left, XmlXPathNode right) => left.CompareTo(right) >= 0;

    /// <summary>Zero-allocation enumerator over immediate child nodes.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct ChildEnumerator : IEnumerable<XmlXPathNode>, IEnumerator<XmlXPathNode>
    {
        private readonly XmlXPathDocument? _doc;
        private readonly int _first;
        private int _next;
        private int _current;

        internal ChildEnumerator(XmlXPathDocument doc, int first)
        {
            _doc = doc;
            _first = first;
            _next = first;
            _current = -1;
        }

        /// <summary>Gets the current child node.</summary>
        public readonly XmlXPathNode Current => _doc is not null && _current >= 0 ? new XmlXPathNode(_doc, _current) : default;
        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator.</summary>
        public readonly ChildEnumerator GetEnumerator() => _doc is not null ? new ChildEnumerator(_doc, _first) : default;
        readonly IEnumerator<XmlXPathNode> IEnumerable<XmlXPathNode>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances to the next child node.</summary>
        public bool MoveNext()
        {
            if (_doc is null || _next < 0)
                return false;
            _current = _next;
            _next = _doc.GetRecord(_current).NextSibling;
            return true;
        }

        /// <summary>Resets the enumerator.</summary>
        public void Reset()
        {
            _next = _first;
            _current = -1;
        }

        /// <inheritdoc />
        public readonly void Dispose() { }
    }

    /// <summary>Zero-allocation enumerator over attribute nodes on an element.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct AttributeEnumerator : IEnumerable<XmlXPathNode>, IEnumerator<XmlXPathNode>
    {
        private readonly XmlXPathDocument? _doc;
        private readonly int _start;
        private readonly int _end;
        private int _cursor;

        internal AttributeEnumerator(XmlXPathDocument doc, int start, int end)
        {
            _doc = doc;
            _start = start;
            _end = end;
            _cursor = start - 1;
        }

        /// <summary>Gets the current attribute node.</summary>
        public readonly XmlXPathNode Current => _doc is not null && _cursor >= _start && _cursor < _end ? new XmlXPathNode(_doc, _cursor) : default;
        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator.</summary>
        public readonly AttributeEnumerator GetEnumerator() => _doc is not null ? new AttributeEnumerator(_doc, _start, _end) : default;
        readonly IEnumerator<XmlXPathNode> IEnumerable<XmlXPathNode>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances to the next attribute node.</summary>
        public bool MoveNext()
        {
            if (_doc is null) return false;
            int next = _cursor + 1;
            if (next < _end)
            {
                _cursor = next;
                return true;
            }
            return false;
        }

        /// <summary>Resets the enumerator.</summary>
        public void Reset() => _cursor = _start - 1;

        /// <inheritdoc />
        public readonly void Dispose() { }
    }

    /// <summary>Zero-allocation enumerator over namespace nodes on an element.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct NamespaceEnumerator : IEnumerable<XmlXPathNode>, IEnumerator<XmlXPathNode>
    {
        private readonly XmlXPathDocument? _doc;
        private readonly int _elementOrder;
        private readonly int _count;
        private int _index;

        internal NamespaceEnumerator(XmlXPathDocument doc, int elementOrder, int count)
        {
            _doc = doc;
            _elementOrder = elementOrder;
            _count = count;
            _index = -1;
        }

        /// <summary>Gets the current namespace node.</summary>
        public readonly XmlXPathNode Current => _doc is not null && (uint)_index < (uint)_count ? new XmlXPathNode(_doc, _elementOrder, _index) : default;
        readonly object IEnumerator.Current => Current;

        /// <summary>Returns a fresh enumerator.</summary>
        public readonly NamespaceEnumerator GetEnumerator() => _doc is not null ? new NamespaceEnumerator(_doc, _elementOrder, _count) : default;
        readonly IEnumerator<XmlXPathNode> IEnumerable<XmlXPathNode>.GetEnumerator() => GetEnumerator();
        readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Advances to the next namespace node.</summary>
        public bool MoveNext()
        {
            if (_doc is null) return false;
            int next = _index + 1;
            if (next < _count)
            {
                _index = next;
                return true;
            }
            return false;
        }

        /// <summary>Resets the enumerator.</summary>
        public void Reset() => _index = -1;

        /// <inheritdoc />
        public readonly void Dispose() { }
    }
}
