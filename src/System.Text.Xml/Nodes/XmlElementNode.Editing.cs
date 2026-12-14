namespace System.Text.Xml.Nodes;

public sealed partial class XmlElementNode
{
    // Keep the original blocked representation until the caller asks to edit
    // or inspect children. The first block doubles as the editing state, so
    // existing read/replay consumers do not pay for a second object graph.
    private sealed class Editor : Block
    {
        internal readonly List<XmlNode> Children = [];
        internal readonly List<XmlAttributeNode> Attributes = [];
        internal readonly Dictionary<string, string> Declarations = new(StringComparer.Ordinal);
        internal readonly IReadOnlyList<XmlNode> ChildView;
        internal readonly IReadOnlyList<XmlAttributeNode> AttributeView;
        internal Editor? Parent;
        internal XmlElementNode? Cached;

        internal Editor(Part start, Editor? parent) : base(1)
        {
            Parts[0] = start;
            Count = 1;
            Parent = parent;
            ChildView = Children.AsReadOnly();
            AttributeView = Attributes.AsReadOnly();
        }

        internal void Invalidate()
        {
            for (Editor? node = this; node is not null; node = node.Parent)
                node.Cached = null;
        }

        internal Dictionary<string, string> Scope()
        {
            var scope = new Dictionary<string, string>(StringComparer.Ordinal);
            for (Editor? node = this; node is not null; node = node.Parent)
                foreach ((string prefix, string uri) in node.Declarations)
                    scope.TryAdd(prefix, uri);
            return scope;
        }

        internal int IndexOfAttribute(string localName, string namespaceUri)
        {
            for (int i = 0; i < Attributes.Count; i++)
                if (string.Equals(Attributes[i].LocalName, localName, StringComparison.Ordinal) &&
                    string.Equals(Attributes[i].NamespaceUri, namespaceUri, StringComparison.Ordinal))
                    return i;
            return -1;
        }
    }

    private XmlElementNode(Editor editor) => _first = editor;

    /// <summary>Creates an element with a fixed expanded name and an empty content list.</summary>
    public XmlElementNode(string localName, string namespaceUri = "", string prefix = "")
    {
        ValidateName(localName, namespaceUri, prefix, attribute: false);
        var editor = new Editor(new Part(Kind.Start, prefix, localName, namespaceUri, ""), parent: null);
        editor.Declarations.Add("", prefix.Length == 0 ? namespaceUri : "");
        if (prefix.Length != 0 && !string.Equals(prefix, "xml", StringComparison.Ordinal))
            editor.Declarations.Add(prefix, namespaceUri);
        _first = editor;
    }

    /// <summary>A live read-only view of the text and element children in document order.</summary>
    public IReadOnlyList<XmlNode> ChildNodes => Edit().ChildView;

    /// <summary>A live read-only view of ordinary attributes, excluding namespace declarations.</summary>
    public IReadOnlyList<XmlAttributeNode> Attributes => Edit().AttributeView;

    /// <summary>Appends an element or text. Detach an element from its previous parent first.</summary>
    public void AppendChild(XmlNode child) => InsertChild(Edit().Children.Count, child);

    /// <summary>Inserts a text or element node at a zero-based child position.</summary>
    public void InsertChild(int index, XmlNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child is XmlAttributeNode)
            ThrowHelper.ThrowArgumentException("Use SetAttribute to attach an attribute.", nameof(child));
        Editor parent = Edit();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, parent.Children.Count);
        if (child is XmlElementNode element)
        {
            Editor nested = element.Edit();
            if (nested.Parent is not null)
                ThrowHelper.ThrowInvalidOperationException("Detach the child from its parent first.");
            for (Editor? node = parent; node is not null; node = node.Parent)
                if (ReferenceEquals(nested, node))
                    ThrowHelper.ThrowInvalidOperationException("A node cannot contain itself.");
            nested.Parent = parent;
            nested.Cached = null;
        }
        parent.Children.Insert(index, child);
        parent.Invalidate();
    }

    /// <summary>Removes the first occurrence by identity. The detached element retains its effective namespace bindings.</summary>
    public bool RemoveChild(XmlNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        Editor parent = Edit();
        int index = parent.Children.IndexOf(child);
        if (index < 0) return false;
        if (child is XmlElementNode element)
        {
            Editor nested = element.Edit();
            foreach ((string prefix, string uri) in nested.Scope())
                nested.Declarations.TryAdd(prefix, uri);
            nested.Parent = null;
            nested.Cached = null;
        }
        parent.Children.RemoveAt(index);
        parent.Invalidate();
        return true;
    }

    /// <summary>Adds or replaces an attribute by expanded name. An existing prefix cannot be rebound.</summary>
    public void SetAttribute(XmlAttributeNode attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        Editor node = Edit();
        string prefix = attribute.Prefix;
        if (prefix.Length != 0 && !string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            for (Editor? ancestor = node; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (!ancestor.Declarations.TryGetValue(prefix, out string? uri)) continue;
                if (!string.Equals(uri, attribute.NamespaceUri, StringComparison.Ordinal))
                    ThrowHelper.ThrowArgumentException("The attribute prefix is already bound to another namespace.", nameof(attribute));
                break;
            }
            node.Declarations.TryAdd(prefix, attribute.NamespaceUri);
        }
        int index = node.IndexOfAttribute(attribute.LocalName, attribute.NamespaceUri);
        if (index < 0) node.Attributes.Add(attribute);
        else node.Attributes[index] = attribute;
        node.Invalidate();
    }

    /// <summary>Removes an ordinary attribute without removing bindings that may still be used in QName values.</summary>
    public bool RemoveAttribute(string localName, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        Editor node = Edit();
        int index = node.IndexOfAttribute(localName, namespaceUri);
        if (index < 0) return false;
        node.Attributes.RemoveAt(index);
        node.Invalidate();
        return true;
    }

    private Editor Edit()
    {
        if (_first is Editor existing) return existing;
        var root = new Editor(_first.Parts[0], parent: null);
        Editor current = root;
        int index = 1;
        for (Block? block = _first; block is not null; block = block.Next, index = 0)
        {
            for (; index < block.Count; index++)
            {
                ref readonly Part part = ref block.Parts[index];
                switch (part.Kind)
                {
                    case Kind.Start:
                        var child = new Editor(part, current);
                        current.Children.Add(new XmlElementNode(child));
                        current = child;
                        break;
                    case Kind.Attribute when string.Equals(part.Namespace, Xmlns, StringComparison.Ordinal):
                        current.Declarations.Add(part.Prefix.Length == 0 ? "" : part.Name, part.Value);
                        break;
                    case Kind.Attribute:
                        current.Attributes.Add(new XmlAttributeNode(part.Name, part.Value, part.Namespace, part.Prefix));
                        break;
                    case Kind.Text:
                        current.Children.Add(new XmlTextNode(part.Value));
                        break;
                    case Kind.End:
                        current = current.Parent!;
                        break;
                }
            }
        }
        _first = root;
        return root;
    }

    // Use the existing checked replay and streaming chunker. Walk iteratively,
    // including when the application manually created a deeply nested tree.
    private XmlElementNode Snapshot(int maxDepth)
    {
        if (_first is not Editor root) return this;
        if (root.Cached is not null) return root.Cached;
        var builder = new Builder(maxDepth, long.MaxValue);
        var stack = new Stack<(Editor Node, int Next)>();
        stack.Push((root, -1));
        while (stack.TryPop(out var frame))
        {
            (Editor node, int next) = frame;
            if (next < 0)
            {
                ref readonly Part name = ref node.Parts[0];
                builder.Start(name.Prefix, name.Name, name.Namespace);
                if (ReferenceEquals(root, node)) builder.RootBindings(node.Scope());
                else
                    foreach ((string prefix, string uri) in node.Declarations)
                        builder.Declaration(prefix, uri);
                foreach (XmlAttributeNode attribute in node.Attributes)
                    builder.Attribute(attribute.Prefix, attribute.LocalName, attribute.NamespaceUri, attribute.Value);
                next = 0;
            }
            if (next == node.Children.Count)
            {
                builder.End();
                continue;
            }
            stack.Push((node, next + 1));
            if (node.Children[next] is XmlElementNode child)
                stack.Push((child.Edit(), -1));
            else builder.Text(((XmlTextNode)node.Children[next]).Value);
        }
        XmlElementNode result = builder.Finish();
        // An attached subtree emitted on its own can inherit new bindings from an ancestor.
        if (root.Parent is null) root.Cached = result;
        return result;
    }
}
