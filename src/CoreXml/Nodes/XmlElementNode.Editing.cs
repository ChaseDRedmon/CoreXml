using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;

namespace CoreXml.Nodes;

public sealed partial class XmlElementNode
{
    /// <summary>Creates an element with a fixed expanded name and an empty content list.</summary>
    public XmlElementNode(string localName, string namespaceUri = "", string prefix = "")
    {
        ValidateName(localName, namespaceUri, prefix, attribute: false);
        _localName = localName;
        _namespaceUri = namespaceUri;
        _prefix = prefix;
        _maxRelativeDepth = 1;
        if (prefix.Length == 0)
        {
            if (namespaceUri.Length != 0)
                SetDeclarationInternal(string.Empty, namespaceUri);
        }
        else if (!string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            SetDeclarationInternal(prefix, namespaceUri);
        }
    }

    /// <summary>A live read-only view of the child nodes in document order.</summary>
    public IReadOnlyList<XmlNode> ChildNodes => _childView ??= new ChildNodeList(this);

    /// <summary>A live read-only view of ordinary attributes, excluding namespace declarations.</summary>
    public IReadOnlyList<XmlAttributeNode> Attributes => _attributeView ??= new AttributeNodeList(this);

    /// <summary>Gets an attribute value by expanded name, or <see langword="null"/> if absent.</summary>
    public string? GetAttribute(string localName, string namespaceUri = "") =>
        TryGetAttribute(localName, out string? value, namespaceUri) ? value : null;

    /// <summary>Attempts to get an attribute value by expanded name.</summary>
    public bool TryGetAttribute(string localName, [NotNullWhen(true)] out string? value, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        switch (_attributes)
        {
            case XmlAttributeNode single:
                if (string.Equals(single.LocalName, localName, StringComparison.Ordinal) &&
                    string.Equals(single.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                {
                    value = single.Value;
                    return true;
                }
                break;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    if (string.Equals(attr.LocalName, localName, StringComparison.Ordinal) &&
                        string.Equals(attr.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                    {
                        value = attr.Value;
                        return true;
                    }
                }
                break;
        }
        value = null;
        return false;
    }

    /// <summary>Gets concatenated descendant text and CDATA content in document order.</summary>
    public string GetInnerText()
    {
        switch (_children)
        {
            case null:
                return string.Empty;
            case XmlTextNode singleText:
                return singleText.Value;
            case XmlCDataNode singleCData:
                return singleCData.Value;
            case XmlCommentNode or XmlProcessingInstructionNode:
                return string.Empty;
        }

        string? first = null;
        StringBuilder? sb = null;
        var stack = new InlineStack<WalkFrame>();
        stack.Push(new WalkFrame(this, 0));
        while (stack.Count > 0)
        {
            ref WalkFrame frame = ref stack.PeekRef();
            XmlElementNode node = frame.Node;
            int childCount = node.ChildCount;
            bool descended = false;
            while (frame.NextChild < childCount)
            {
                XmlNode child = node.GetChildAt(frame.NextChild++);
                switch (child)
                {
                    case XmlElementNode childElem:
                        switch (childElem._children)
                        {
                            case null:
                            case XmlCommentNode or XmlProcessingInstructionNode:
                                break;
                            case XmlTextNode leafText:
                                AppendTextPiece(leafText.Value, ref first, ref sb);
                                break;
                            case XmlCDataNode leafCData:
                                AppendTextPiece(leafCData.Value, ref first, ref sb);
                                break;
                            default:
                                stack.Push(new WalkFrame(childElem, 0));
                                descended = true;
                                break;
                        }
                        break;
                    case XmlTextNode text:
                        AppendTextPiece(text.Value, ref first, ref sb);
                        break;
                    case XmlCDataNode cdata:
                        AppendTextPiece(cdata.Value, ref first, ref sb);
                        break;
                }
                if (descended)
                    break;
            }
            if (!descended)
                stack.Pop();
        }
        return sb is not null ? sb.ToString() : first ?? string.Empty;
    }

    private static void AppendTextPiece(string piece, ref string? first, ref StringBuilder? sb)
    {
        if (piece.Length == 0) return;
        if (sb is not null)
        {
            sb.Append(piece);
        }
        else if (first is null)
        {
            first = piece;
        }
        else
        {
            sb = new StringBuilder(first.Length + piece.Length);
            sb.Append(first).Append(piece);
        }
    }

    /// <summary>Enumerates the immediate child elements in document order.</summary>
    public IEnumerable<XmlElementNode> Elements()
    {
        int count = ChildCount;
        for (int i = 0; i < count; i++)
        {
            if (GetChildAt(i) is XmlElementNode elem)
                yield return elem;
        }
    }

    /// <summary>Enumerates immediate child elements matching the specified expanded name in document order.</summary>
    public IEnumerable<XmlElementNode> Elements(string localName, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        return ElementsCore(localName, namespaceUri);
    }

    private IEnumerable<XmlElementNode> ElementsCore(string localName, string namespaceUri)
    {
        int count = ChildCount;
        for (int i = 0; i < count; i++)
        {
            if (GetChildAt(i) is XmlElementNode elem &&
                string.Equals(elem._localName, localName, StringComparison.Ordinal) &&
                string.Equals(elem._namespaceUri, namespaceUri, StringComparison.Ordinal))
            {
                yield return elem;
            }
        }
    }

    /// <summary>Appends a child node. Detach an <see cref="XmlElementNode"/> from its previous parent first.</summary>
    public void AppendChild(XmlNode child) => InsertChild(ChildCount, child);

    /// <summary>Inserts a child node at a zero-based child position.</summary>
    public void InsertChild(int index, XmlNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        int count = ChildCount;
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, count);
        if (child is XmlElementNode element)
        {
            ValidateAttachable(element);
            element._parent = this;
        }
        InsertChildCore(index, child);
        InvalidateDepth();
    }

    /// <summary>Removes the first occurrence by identity. A detached element retains its effective namespace bindings.</summary>
    public bool RemoveChild(XmlNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        int index = IndexOfChild(child);
        if (index < 0) return false;
        RemoveChildAtCore(index, child);
        return true;
    }

    /// <summary>Removes the child node at the specified zero-based index. A detached element retains its effective namespace bindings.</summary>
    public void RemoveChildAt(int index)
    {
        int count = ChildCount;
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count);
        XmlNode child = GetChildAt(index);
        RemoveChildAtCore(index, child);
    }

    /// <summary>Replaces an existing child node with a new child node in place.</summary>
    public void ReplaceChild(XmlNode oldChild, XmlNode newChild)
    {
        ArgumentNullException.ThrowIfNull(oldChild);
        ArgumentNullException.ThrowIfNull(newChild);
        int index = IndexOfChild(oldChild);
        if (index < 0)
            ThrowHelper.ThrowArgumentException("The node to replace is not a child of this element.", nameof(oldChild));
        if (ReferenceEquals(oldChild, newChild)) return;

        if (newChild is XmlElementNode newElem)
            ValidateAttachable(newElem);

        if (oldChild is XmlElementNode oldElem)
            DetachElementScope(oldElem);

        if (newChild is XmlElementNode attachElem)
            attachElem._parent = this;

        if (_children is XmlNode)
            _children = newChild;
        else
            ((List<XmlNode>)_children!)[index] = newChild;

        InvalidateDepth();
    }

    /// <summary>Detaches this element from its parent element or owning <see cref="XmlDocumentNode"/>, retaining its effective namespace bindings.</summary>
    /// <returns><see langword="true"/> if the element had a parent or owning document and was detached; otherwise <see langword="false"/>.</returns>
    public bool Detach()
    {
        XmlElementNode? parent = _parent;
        if (parent is not null)
            return parent.RemoveChild(this);
        XmlDocumentNode? doc = _document;
        if (doc is not null)
            return doc.RemoveNodeInternal(this);
        return false;
    }

    private struct CloneFrame(XmlElementNode source, XmlElementNode target, int nextChild)
    {
        internal readonly XmlElementNode Source = source;
        internal readonly XmlElementNode Target = target;
        internal int NextChild = nextChild;
    }

    /// <summary>Creates an independent deep copy of this element subtree, including its effective namespace bindings.</summary>
    public XmlElementNode Clone()
    {
        var cloneRoot = new XmlElementNode(_localName, _namespaceUri, _prefix, parent: null);
        // Copy effective namespace bindings so a clone of an attached subtree is self-contained.
        CopyEffectiveScopeTo(cloneRoot);
        CopyAttributesTo(this, cloneRoot);

        if (_children is null) return cloneRoot;

        var stack = new InlineStack<CloneFrame>();
        stack.Push(new CloneFrame(this, cloneRoot, 0));
        while (stack.Count > 0)
        {
            ref CloneFrame frame = ref stack.PeekRef();
            XmlElementNode src = frame.Source;
            XmlElementNode dst = frame.Target;
            int count = src.ChildCount;
            bool descended = false;
            while (frame.NextChild < count)
            {
                XmlNode child = src.GetChildAt(frame.NextChild++);
                if (child is XmlElementNode childElem)
                {
                    var childClone = new XmlElementNode(childElem._localName, childElem._namespaceUri, childElem._prefix, dst);
                    if (childElem._declarations is { } decls)
                        childClone._declarations = [.. decls];
                    CopyAttributesTo(childElem, childClone);
                    dst.AddChildUnchecked(childClone);
                    if (childElem._children is not null)
                    {
                        stack.Push(new CloneFrame(childElem, childClone, 0));
                        descended = true;
                        break;
                    }
                }
                else
                {
                    // Leaf nodes (XmlTextNode, XmlCDataNode, XmlCommentNode, XmlProcessingInstructionNode) are immutable.
                    dst.AddChildUnchecked(child);
                }
            }
            if (!descended)
            {
                dst._maxRelativeDepth = src._maxRelativeDepth;
                stack.Pop();
            }
        }
        return cloneRoot;
    }

    /// <summary>Adds or replaces an attribute by expanded name. Shadowing an ancestor prefix is permitted; rebinding a prefix already bound on this element is rejected.</summary>
    public void SetAttribute(XmlAttributeNode attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        string prefix = attribute.Prefix;
        if (prefix.Length != 0 && !string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            // Check conflict against this element's own prefix.
            if (string.Equals(_prefix, prefix, StringComparison.Ordinal) &&
                !string.Equals(_namespaceUri, attribute.NamespaceUri, StringComparison.Ordinal))
                ThrowHelper.ThrowArgumentException("The attribute prefix is already bound to another namespace on this element.", nameof(attribute));

            // Check conflict against sibling attributes on this element (which may inherit a prefix from an ancestor).
            if (HasConflictingAttributePrefix(prefix, attribute.NamespaceUri))
                ThrowHelper.ThrowArgumentException("The attribute prefix is already bound to another namespace on this element.", nameof(attribute));

            // Check conflict against explicit declarations on this element.
            if (TryGetLocalDeclaration(prefix, out string? existingUri))
            {
                if (!string.Equals(existingUri, attribute.NamespaceUri, StringComparison.Ordinal))
                    ThrowHelper.ThrowArgumentException("The attribute prefix is already bound to another namespace on this element.", nameof(attribute));
            }
            else
            {
                SetDeclarationInternal(prefix, attribute.NamespaceUri);
            }
        }

        switch (_attributes)
        {
            case null:
                _attributes = attribute;
                return;
            case XmlAttributeNode single:
                if (string.Equals(single.LocalName, attribute.LocalName, StringComparison.Ordinal) &&
                    string.Equals(single.NamespaceUri, attribute.NamespaceUri, StringComparison.Ordinal))
                {
                    _attributes = attribute;
                    return;
                }
                _attributes = new List<XmlAttributeNode>(2) { single, attribute };
                return;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode current = list[i];
                    if (string.Equals(current.LocalName, attribute.LocalName, StringComparison.Ordinal) &&
                        string.Equals(current.NamespaceUri, attribute.NamespaceUri, StringComparison.Ordinal))
                    {
                        list[i] = attribute;
                        return;
                    }
                }
                list.Add(attribute);
                return;
        }
    }

    /// <summary>Removes an ordinary attribute without removing bindings that may still be used in QName values.</summary>
    public bool RemoveAttribute(string localName, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        switch (_attributes)
        {
            case null:
                return false;
            case XmlAttributeNode single:
                if (string.Equals(single.LocalName, localName, StringComparison.Ordinal) &&
                    string.Equals(single.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                {
                    _attributes = null;
                    return true;
                }
                return false;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    if (string.Equals(attr.LocalName, localName, StringComparison.Ordinal) &&
                        string.Equals(attr.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                    {
                        list.RemoveAt(i);
                        if (list.Count == 0) _attributes = null;
                        else if (list.Count == 1) _attributes = list[0];
                        return true;
                    }
                }
                return false;
            default:
                return false;
        }
    }

    private void ValidateAttachable(XmlElementNode element)
    {
        if (element._parent is not null || element._document is not null)
            ThrowHelper.ThrowInvalidOperationException("Detach the child from its parent first.");
        for (XmlElementNode? node = this; node is not null; node = node._parent)
            if (ReferenceEquals(element, node))
                ThrowHelper.ThrowInvalidOperationException("A node cannot contain itself.");
    }

    private void RemoveChildAtCore(int index, XmlNode child)
    {
        if (child is XmlElementNode element)
            DetachElementScope(element);

        if (_children is XmlNode)
        {
            _children = null;
        }
        else
        {
            var list = (List<XmlNode>)_children!;
            list.RemoveAt(index);
            if (list.Count == 0) _children = null;
            else if (list.Count == 1) _children = list[0];
        }
        InvalidateDepth();
    }

    private static void DetachElementScope(XmlElementNode element)
    {
        element.CopyEffectiveScopeTo(element);
        element._parent = null;
    }

    private void CopyEffectiveScopeTo(XmlElementNode target)
    {
        // Preserve own declarations first, then fill unshadowed ancestor bindings.
        if (!ReferenceEquals(this, target) && _declarations is { } ownDecls)
        {
            for (int i = 0; i < ownDecls.Count; i++)
                target.TryAddDeclarationInternal(ownDecls[i].Key, ownDecls[i].Value);
        }

        bool hasDefault = _prefix.Length == 0 || target.TryGetLocalDeclaration(string.Empty, out _);
        if (_prefix.Length == 0 && _namespaceUri.Length != 0)
            target.TryAddDeclarationInternal(string.Empty, _namespaceUri);
        else if (_prefix.Length != 0 && !string.Equals(_prefix, "xml", StringComparison.Ordinal))
            target.TryAddDeclarationInternal(_prefix, _namespaceUri);

        // Preserve own prefixed attribute bindings before walking ancestors so shadowed ancestor bindings cannot overwrite them.
        switch (_attributes)
        {
            case XmlAttributeNode singleAttr when singleAttr.Prefix.Length != 0 &&
                !string.Equals(singleAttr.Prefix, "xml", StringComparison.Ordinal):
                target.TryAddDeclarationInternal(singleAttr.Prefix, singleAttr.NamespaceUri);
                break;
            case List<XmlAttributeNode> attrList:
                for (int i = 0; i < attrList.Count; i++)
                {
                    XmlAttributeNode attr = attrList[i];
                    if (attr.Prefix.Length != 0 && !string.Equals(attr.Prefix, "xml", StringComparison.Ordinal))
                        target.TryAddDeclarationInternal(attr.Prefix, attr.NamespaceUri);
                }
                break;
        }

        for (XmlElementNode? ancestor = _parent; ancestor is not null; ancestor = ancestor._parent)
        {
            if (ancestor._declarations is { } ancDecls)
            {
                for (int i = 0; i < ancDecls.Count; i++)
                {
                    string p = ancDecls[i].Key;
                    string u = ancDecls[i].Value;
                    if (p.Length == 0)
                    {
                        if (!hasDefault)
                        {
                            hasDefault = true;
                            if (u.Length != 0)
                                target.TryAddDeclarationInternal(string.Empty, u);
                        }
                    }
                    else
                    {
                        target.TryAddDeclarationInternal(p, u);
                    }
                }
            }
            if (ancestor._prefix.Length == 0)
            {
                if (!hasDefault)
                {
                    hasDefault = true;
                    if (ancestor._namespaceUri.Length != 0)
                        target.TryAddDeclarationInternal(string.Empty, ancestor._namespaceUri);
                }
            }
            else if (!string.Equals(ancestor._prefix, "xml", StringComparison.Ordinal))
            {
                target.TryAddDeclarationInternal(ancestor._prefix, ancestor._namespaceUri);
            }
        }
    }

    private static void CopyAttributesTo(XmlElementNode source, XmlElementNode target)
    {
        switch (source._attributes)
        {
            case XmlAttributeNode single:
                target._attributes = single;
                break;
            case List<XmlAttributeNode> list:
                target._attributes = new List<XmlAttributeNode>(list);
                break;
        }
    }

    private string ResolveEffectiveDefaultNamespace()
    {
        for (XmlElementNode? node = this; node is not null; node = node._parent)
        {
            if (node.TryGetLocalDeclaration(string.Empty, out string? uri))
                return uri;
            if (node._prefix.Length == 0)
                return node._namespaceUri;
        }
        return string.Empty;
    }

    private static bool TryLookupPrefixInAncestors(XmlElementNode? start, string prefix, [NotNullWhen(true)] out string? uri)
    {
        for (XmlElementNode? node = start; node is not null; node = node._parent)
        {
            if (node.TryGetLocalDeclaration(prefix, out uri))
                return true;
            if (string.Equals(node._prefix, prefix, StringComparison.Ordinal))
            {
                uri = node._namespaceUri;
                return true;
            }
        }
        uri = null;
        return false;
    }

    private bool HasConflictingAttributePrefix(string prefix, string namespaceUri)
    {
        switch (_attributes)
        {
            case XmlAttributeNode single:
                return string.Equals(single.Prefix, prefix, StringComparison.Ordinal) &&
                    !string.Equals(single.NamespaceUri, namespaceUri, StringComparison.Ordinal);
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    if (string.Equals(attr.Prefix, prefix, StringComparison.Ordinal) &&
                        !string.Equals(attr.NamespaceUri, namespaceUri, StringComparison.Ordinal))
                        return true;
                }
                return false;
            default:
                return false;
        }
    }

    private bool TryGetLocalDeclaration(string prefix, [NotNullWhen(true)] out string? uri)
    {
        if (_declarations is { } decls)
        {
            for (int i = 0; i < decls.Count; i++)
            {
                if (string.Equals(decls[i].Key, prefix, StringComparison.Ordinal))
                {
                    uri = decls[i].Value;
                    return true;
                }
            }
        }
        uri = null;
        return false;
    }

    private void SetDeclarationInternal(string prefix, string uri)
    {
        _declarations ??= [with(2)];
        for (int i = 0; i < _declarations.Count; i++)
        {
            if (string.Equals(_declarations[i].Key, prefix, StringComparison.Ordinal))
            {
                _declarations[i] = new KeyValuePair<string, string>(prefix, uri);
                return;
            }
        }
        _declarations.Add(new KeyValuePair<string, string>(prefix, uri));
    }

    private void TryAddDeclarationInternal(string prefix, string uri)
    {
        if (TryGetLocalDeclaration(prefix, out _)) return;
        (_declarations ??= [with(2)]).Add(new KeyValuePair<string, string>(prefix, uri));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddChildUnchecked(XmlNode child)
    {
        switch (_children)
        {
            case null:
                _children = child;
                return;
            case XmlNode single:
                _children = new List<XmlNode>(4) { single, child };
                return;
            case List<XmlNode> list:
                list.Add(child);
                return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddAttributeUnchecked(XmlAttributeNode attr)
    {
        switch (_attributes)
        {
            case null:
                _attributes = attr;
                return;
            case XmlAttributeNode single:
                _attributes = new List<XmlAttributeNode>(2) { single, attr };
                return;
            case List<XmlAttributeNode> list:
                list.Add(attr);
                return;
        }
    }

    private void InsertChildCore(int index, XmlNode child)
    {
        switch (_children)
        {
            case null:
                _children = child;
                return;
            case XmlNode single:
#pragma warning disable IDE0028 // Target type is object; collection expression cannot be target-typed here
                _children = index == 0
                    ? new List<XmlNode>(4) { child, single }
                    : new List<XmlNode>(4) { single, child };
#pragma warning restore IDE0028
                return;
            case List<XmlNode> list:
                list.Insert(index, child);
                return;
        }
    }

    internal int IndexOfChild(XmlNode child) => _children switch
    {
        null => -1,
        XmlNode single => ReferenceEquals(single, child) ? 0 : -1,
        List<XmlNode> list => list.IndexOf(child),
        _ => -1
    };

    internal int ChildCount => _children switch
    {
        null => 0,
        XmlNode => 1,
        List<XmlNode> list => list.Count,
        _ => 0
    };

    internal XmlNode GetChildAt(int index) => _children switch
    {
        XmlNode single when index == 0 => single,
        List<XmlNode> list => list[index],
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    private int AttributeCount => _attributes switch
    {
        null => 0,
        XmlAttributeNode => 1,
        List<XmlAttributeNode> list => list.Count,
        _ => 0
    };

    private XmlAttributeNode GetAttributeAt(int index) => _attributes switch
    {
        XmlAttributeNode single when index == 0 => single,
        List<XmlAttributeNode> list => list[index],
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    private void InvalidateDepth()
    {
        for (XmlElementNode? node = this; node is not null; node = node._parent)
            node._maxRelativeDepth = 0;
    }

    internal int GetSubtreeDepth(int limit)
    {
        if (_maxRelativeDepth > 0) return _maxRelativeDepth;
        if (limit < 1) return 1;
        if (_children is null)
        {
            _maxRelativeDepth = 1;
            return 1;
        }

        int maxDepth = 1;
        var stack = new InlineStack<WalkFrame>();
        stack.Push(new WalkFrame(this, 0));
        while (stack.Count > 0)
        {
            int currentDepth = stack.Count;
            ref WalkFrame frame = ref stack.PeekRef();
            XmlElementNode node = frame.Node;
            int count = node.ChildCount;
            bool descended = false;
            while (frame.NextChild < count)
            {
                if (node.GetChildAt(frame.NextChild++) is not XmlElementNode childElem)
                    continue;

                if (childElem._maxRelativeDepth > 0)
                {
                    int candidate = currentDepth + childElem._maxRelativeDepth;
                    if (candidate > maxDepth)
                    {
                        maxDepth = candidate;
                        if (maxDepth > limit) return maxDepth;
                    }
                }
                else
                {
                    int nextDepth = currentDepth + 1;
                    if (nextDepth > maxDepth)
                    {
                        maxDepth = nextDepth;
                        if (maxDepth > limit) return maxDepth;
                    }
                    if (childElem._children is XmlElementNode or List<XmlNode>)
                    {
                        stack.Push(new WalkFrame(childElem, 0));
                        descended = true;
                        break;
                    }
                }
            }
            if (!descended)
                stack.Pop();
        }
        _maxRelativeDepth = maxDepth;
        return maxDepth;
    }

    private sealed class ChildNodeList(XmlElementNode owner) : IList<XmlNode>, IReadOnlyList<XmlNode>
    {
        public int Count => owner.ChildCount;
        public bool IsReadOnly => true;

        public XmlNode this[int index]
        {
            get => owner.GetChildAt(index);
            set => throw new NotSupportedException("ChildNodes is read-only; use InsertChild, RemoveChild, or ReplaceChild.");
        }

        public int IndexOf(XmlNode item) => owner.IndexOfChild(item);
        public bool Contains(XmlNode item) => owner.IndexOfChild(item) >= 0;

        public void CopyTo(XmlNode[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
            int count = owner.ChildCount;
            if (array.Length - arrayIndex < count)
                ThrowHelper.ThrowArgumentException("Destination array is too small.", nameof(array));
            for (int i = 0; i < count; i++)
                array[arrayIndex + i] = owner.GetChildAt(i);
        }

        public IEnumerator<XmlNode> GetEnumerator()
        {
            int count = owner.ChildCount;
            for (int i = 0; i < count; i++)
                yield return owner.GetChildAt(i);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Add(XmlNode item) => throw new NotSupportedException("ChildNodes is read-only; use AppendChild.");
        public void Clear() => throw new NotSupportedException("ChildNodes is read-only; use RemoveChild.");
        public void Insert(int index, XmlNode item) => throw new NotSupportedException("ChildNodes is read-only; use InsertChild.");
        public bool Remove(XmlNode item) => throw new NotSupportedException("ChildNodes is read-only; use RemoveChild.");
        public void RemoveAt(int index) => throw new NotSupportedException("ChildNodes is read-only; use RemoveChildAt.");
    }

    private sealed class AttributeNodeList(XmlElementNode owner) : IList<XmlAttributeNode>, IReadOnlyList<XmlAttributeNode>
    {
        public int Count => owner.AttributeCount;
        public bool IsReadOnly => true;

        public XmlAttributeNode this[int index]
        {
            get => owner.GetAttributeAt(index);
            set => throw new NotSupportedException("Attributes is read-only; use SetAttribute.");
        }

        public int IndexOf(XmlAttributeNode item)
        {
            return owner._attributes switch
            {
                XmlAttributeNode single => ReferenceEquals(single, item) ? 0 : -1,
                List<XmlAttributeNode> list => list.IndexOf(item),
                _ => -1,
            };
        }

        public bool Contains(XmlAttributeNode item) => IndexOf(item) >= 0;

        public void CopyTo(XmlAttributeNode[] array, int arrayIndex)
        {
            ArgumentNullException.ThrowIfNull(array);
            ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
            int count = owner.AttributeCount;
            if (array.Length - arrayIndex < count)
                ThrowHelper.ThrowArgumentException("Destination array is too small.", nameof(array));
            for (int i = 0; i < count; i++)
                array[arrayIndex + i] = owner.GetAttributeAt(i);
        }

        public IEnumerator<XmlAttributeNode> GetEnumerator()
        {
            int count = owner.AttributeCount;
            for (int i = 0; i < count; i++)
                yield return owner.GetAttributeAt(i);
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Add(XmlAttributeNode item) => throw new NotSupportedException("Attributes is read-only; use SetAttribute.");
        public void Clear() => throw new NotSupportedException("Attributes is read-only; use RemoveAttribute.");
        public void Insert(int index, XmlAttributeNode item) => throw new NotSupportedException("Attributes is read-only; use SetAttribute.");
        public bool Remove(XmlAttributeNode item) => throw new NotSupportedException("Attributes is read-only; use RemoveAttribute.");
        public void RemoveAt(int index) => throw new NotSupportedException("Attributes is read-only; use RemoveAttribute.");
    }
}
