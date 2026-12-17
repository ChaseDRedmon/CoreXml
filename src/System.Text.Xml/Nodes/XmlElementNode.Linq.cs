using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Dom;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;

namespace System.Text.Xml.Nodes;

/// <summary>
/// Represents a declarative XML namespace binding (<c>xmlns</c> or <c>xmlns:prefix</c>) for functional construction
/// of <see cref="XmlElementNode"/> trees.
/// </summary>
public readonly record struct XmlNamespaceDeclaration
{
    /// <summary>Gets the namespace prefix (empty string for default <c>xmlns="..."</c>).</summary>
    public string Prefix { get; }

    /// <summary>Gets the bound namespace URI.</summary>
    public string NamespaceUri { get; }

    /// <summary>Initializes a namespace declaration for functional construction.</summary>
    public XmlNamespaceDeclaration(string prefix, string namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        Prefix = prefix;
        NamespaceUri = namespaceUri;
    }
}

public sealed partial class XmlElementNode
{
    private const int MaxContentNestingDepth = 64;

    /// <summary>Creates an empty element from an <see cref="XmlExpandedName"/>.</summary>
    public XmlElementNode(XmlExpandedName name)
        : this(ValidateExpandedName(name).Name, name.Namespace, prefix: string.Empty)
    {
    }

    /// <summary>
    /// Creates an element from an <see cref="XmlExpandedName"/> and functional content items
    /// (child <see cref="XmlNode"/> instances, <see cref="XmlAttributeNode"/>, <see cref="XmlNamespaceDeclaration"/>,
    /// <see cref="XmlElementView"/>, <see cref="XmlAttributeView"/>, <see cref="XmlNodeView"/>, scalars, strings, or nested enumerables).
    /// </summary>
    /// <remarks>
    /// For two or three plain <see cref="string"/> arguments, C# overload resolution selects
    /// <see cref="XmlElementNode(string, string, string)"/>. Use <see cref="Create(XmlExpandedName, ReadOnlySpan{object?})"/>
    /// or pass an <see cref="XmlExpandedName"/> explicitly when constructing <c>("name", "text")</c>.
    /// </remarks>
    public XmlElementNode(XmlExpandedName name, params ReadOnlySpan<object?> content)
        : this(ValidateExpandedName(name).Name, name.Namespace, prefix: string.Empty)
    {
        AddContentItems(content, insertIndex: -1, depth: 0);
    }

    /// <summary>
    /// Creates an element from an <see cref="XmlExpandedName"/> and functional content items without colliding with
    /// the <see cref="XmlElementNode(string, string, string)"/> constructor.
    /// </summary>
    public static XmlElementNode Create(XmlExpandedName name, params ReadOnlySpan<object?> content) =>
        new(name, content);

    /// <summary>Gets this element's expanded name (local name and namespace URI).</summary>
    public XmlExpandedName Name => new(_localName, _namespaceUri);

    /// <summary>Gets or sets the concatenated text content of this element (replaces all child nodes on set).</summary>
    public string Value
    {
        get => GetInnerText();
        set => SetValue(value);
    }

    /// <summary>Gets the owning <see cref="XmlDocumentNode"/> if this element is attached inside one, or <see langword="null"/>.</summary>
    public XmlDocumentNode? Document
    {
        get
        {
            XmlElementNode cur = this;
            while (cur._parent is not null)
                cur = cur._parent;
            return cur._document;
        }
    }

    /// <summary>Declares or updates a namespace binding (<c>xmlns</c> when <paramref name="prefix"/> is empty, or <c>xmlns:prefix</c>).</summary>
    public void SetNamespaceDeclaration(string prefix, string namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (prefix.Length != 0 && !Internal.XmlNameCharacters.IsNCName(prefix, fourthEdition: false))
            ThrowHelper.ThrowArgumentException("Expected a valid XML namespace prefix without colons.", nameof(prefix));
        if (Utf8XmlNamespaceScope.InvalidBinding(prefix, namespaceUri))
            ThrowHelper.ThrowArgumentException("Invalid XML namespace binding.", nameof(namespaceUri));
        Utf8XmlWriter.ValidateCharacters(namespaceUri);

        if (string.Equals(_prefix, prefix, StringComparison.Ordinal) &&
            !string.Equals(_namespaceUri, namespaceUri, StringComparison.Ordinal))
        {
            ThrowHelper.ThrowArgumentException("Cannot rebind the namespace prefix used by this element's own name.", nameof(prefix));
        }

        if (prefix.Length != 0 && HasConflictingAttributePrefix(prefix, namespaceUri))
            ThrowHelper.ThrowArgumentException("Cannot rebind a namespace prefix already used by an attribute on this element.", nameof(prefix));

        SetDeclarationInternal(prefix, namespaceUri);
    }

    /// <summary>Appends functional content items (nodes, attributes, declarations, scalars, or enumerables) to this element.</summary>
    public void Add(params ReadOnlySpan<object?> content) =>
        AddContentItems(content, insertIndex: -1, depth: 0);

    /// <summary>Prepends functional content items before any existing child nodes of this element.</summary>
    public void AddFirst(params ReadOnlySpan<object?> content) =>
        AddContentItems(content, insertIndex: 0, depth: 0);

    /// <summary>Inserts functional content nodes immediately before this element inside its parent.</summary>
    public void AddBeforeSelf(params ReadOnlySpan<object?> content)
    {
        XmlElementNode? parent = _parent;
        if (parent is null)
        {
            if (_document is not null)
            {
                _document.InsertRelativeTo(this, content, after: false);
                return;
            }
            ThrowHelper.ThrowInvalidOperationException("Cannot insert siblings around an element that has no parent.");
        }

        int idx = parent!.IndexOfChild(this);
        if (idx < 0)
            ThrowHelper.ThrowInvalidOperationException("Element is not attached to its parent.");
        parent.AddContentItems(content, insertIndex: idx, depth: 0, allowAttributes: false);
    }

    /// <summary>Inserts functional content nodes immediately after this element inside its parent.</summary>
    public void AddAfterSelf(params ReadOnlySpan<object?> content)
    {
        XmlElementNode? parent = _parent;
        if (parent is null)
        {
            if (_document is not null)
            {
                _document.InsertRelativeTo(this, content, after: true);
                return;
            }
            ThrowHelper.ThrowInvalidOperationException("Cannot insert siblings around an element that has no parent.");
        }

        int idx = parent!.IndexOfChild(this);
        if (idx < 0)
            ThrowHelper.ThrowInvalidOperationException("Element is not attached to its parent.");
        parent.AddContentItems(content, insertIndex: idx + 1, depth: 0, allowAttributes: false);
    }

    /// <summary>Replaces this element in its parent with the specified functional content nodes.</summary>
    public void ReplaceWith(params ReadOnlySpan<object?> content)
    {
        XmlElementNode? parent = _parent;
        if (parent is null)
        {
            if (_document is not null)
            {
                _document.ReplaceNode(this, content);
                return;
            }
            ThrowHelper.ThrowInvalidOperationException("Cannot replace an element that has no parent.");
        }

        // Materialize & detach/clone replacement items BEFORE removing 'this' so el.ReplaceWith(el.Elements()) works!
        var materialized = new List<XmlNode>(content.Length);
        CollectReplacementNodes(content, materialized, depth: 0);

        int idx = parent!.IndexOfChild(this);
        if (idx < 0)
            ThrowHelper.ThrowInvalidOperationException("Element is not attached to its parent.");

        parent.RemoveChildAt(idx);
        for (int i = 0; i < materialized.Count; i++)
        {
            XmlNode node = materialized[i];
            if (node is XmlElementNode el && (el._parent is not null || el._document is not null || IsAncestorOrSelf(parent, el)))
                node = el.Clone();
            parent.InsertChild(idx + i, node);
        }
    }

    /// <summary>Replaces all child nodes of this element with the formatted scalar or string <paramref name="value"/>.</summary>
    public void SetValue(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is XmlNode or XmlAttributeNode or XmlNamespaceDeclaration)
            ThrowHelper.ThrowArgumentException("SetValue expects a string or scalar value, not an XML node or attribute.", nameof(value));
        string text = value is string s ? s : Scalar.Format(value, value.GetType());
        XmlTextNode? textNode = text.Length > 0 ? new XmlTextNode(text) : null;
        RemoveNodes();
        if (textNode is not null)
            AppendChild(textNode);
    }

    /// <summary>
    /// Adds, updates, or removes the first immediate child element matching <paramref name="name"/>.
    /// When <paramref name="value"/> is <see langword="null"/>, removes the matching child element if present.
    /// </summary>
    public void SetElementValue(XmlExpandedName name, object? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        XmlElementNode? existing = Element(name);
        if (value is null)
        {
            existing?.Remove();
            return;
        }

        if (existing is null)
        {
            var created = new XmlElementNode(name);
            created.SetValue(value);
            AppendChild(created);
        }
        else
        {
            existing.SetValue(value);
        }
    }

    /// <summary>
    /// Adds, updates, or removes the ordinary attribute matching <paramref name="name"/>.
    /// When <paramref name="value"/> is <see langword="null"/>, removes the attribute if present.
    /// </summary>
    public void SetAttributeValue(XmlExpandedName name, object? value, string prefix = "")
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(prefix);

        if (value is null)
        {
            _ = RemoveAttribute(name.Name, name.Namespace);
            return;
        }

        string effectivePrefix = prefix;
        if (effectivePrefix.Length == 0 && Attribute(name) is { } existingAttr)
            effectivePrefix = existingAttr.Prefix;

        SetAttribute(new XmlAttributeNode(name, value, effectivePrefix));
    }

    /// <summary>Removes this element from its parent element or owning <see cref="XmlDocumentNode"/>.</summary>
    public void Remove()
    {
        if (!Detach())
            ThrowHelper.ThrowInvalidOperationException("Cannot remove an element that has no parent.");
    }

    /// <summary>Removes all child nodes from this element.</summary>
    public void RemoveNodes()
    {
        int count = ChildCount;
        for (int i = count - 1; i >= 0; i--)
        {
            if (GetChildAt(i) is XmlElementNode elem)
                DetachElementScope(elem);
        }
        _children = null;
        InvalidateDepth();
    }

    /// <summary>Removes all ordinary attributes from this element (namespace declarations are preserved).</summary>
    public void RemoveAttributes() => _attributes = null;

    /// <summary>Removes all child nodes and all ordinary attributes from this element.</summary>
    public void RemoveAll()
    {
        RemoveNodes();
        RemoveAttributes();
    }

    // -------------------------------------------------------------------------
    // LINQ-to-XML Axes
    // -------------------------------------------------------------------------

    /// <summary>Returns the first immediate child element matching <paramref name="name"/>, or <see langword="null"/>.</summary>
    public XmlElementNode? Element(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int count = ChildCount;
        for (int i = 0; i < count; i++)
        {
            if (GetChildAt(i) is XmlElementNode elem &&
                string.Equals(elem._localName, name.Name, StringComparison.Ordinal) &&
                string.Equals(elem._namespaceUri, name.Namespace, StringComparison.Ordinal))
            {
                return elem;
            }
        }
        return null;
    }

    /// <summary>Returns immediate child elements matching <paramref name="name"/> in document order.</summary>
    public IEnumerable<XmlElementNode> Elements(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Elements(name.Name, name.Namespace);
    }

    /// <summary>Returns all descendant elements in preorder document order (iterative).</summary>
    public IEnumerable<XmlElementNode> Descendants() =>
        DescendantsCore(filter: null, includeSelf: false);

    /// <summary>Returns descendant elements matching <paramref name="name"/> in preorder document order (iterative).</summary>
    public IEnumerable<XmlElementNode> Descendants(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return DescendantsCore(name, includeSelf: false);
    }

    /// <summary>Returns this element followed by all descendant elements in preorder document order (iterative).</summary>
    public IEnumerable<XmlElementNode> DescendantsAndSelf() =>
        DescendantsCore(filter: null, includeSelf: true);

    /// <summary>Returns this element and descendant elements matching <paramref name="name"/> in preorder document order (iterative).</summary>
    public IEnumerable<XmlElementNode> DescendantsAndSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return DescendantsCore(name, includeSelf: true);
    }

    private IEnumerable<XmlElementNode> DescendantsCore(XmlExpandedName? filter, bool includeSelf)
    {
        if (includeSelf && MatchesFilter(this, filter))
            yield return this;

        var stack = new Stack<(XmlElementNode Node, int NextChild)>(16);
        stack.Push((this, 0));

        while (stack.Count > 0)
        {
            (XmlElementNode node, int next) = stack.Pop();
            int count = node.ChildCount;
            while (next < count)
            {
                XmlNode child = node.GetChildAt(next++);
                if (child is XmlElementNode childElem)
                {
                    stack.Push((node, next));
                    if (MatchesFilter(childElem, filter))
                        yield return childElem;
                    if (childElem._children is not null)
                        stack.Push((childElem, 0));
                    break;
                }
            }
        }
    }

    /// <summary>Returns ancestor elements from immediate parent up to root.</summary>
    public IEnumerable<XmlElementNode> Ancestors() =>
        AncestorsCore(filter: null, includeSelf: false);

    /// <summary>Returns ancestor elements matching <paramref name="name"/> from immediate parent up to root.</summary>
    public IEnumerable<XmlElementNode> Ancestors(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return AncestorsCore(name, includeSelf: false);
    }

    /// <summary>Returns this element followed by its ancestor elements up to root.</summary>
    public IEnumerable<XmlElementNode> AncestorsAndSelf() =>
        AncestorsCore(filter: null, includeSelf: true);

    /// <summary>Returns this element and ancestor elements matching <paramref name="name"/> up to root.</summary>
    public IEnumerable<XmlElementNode> AncestorsAndSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return AncestorsCore(name, includeSelf: true);
    }

    private IEnumerable<XmlElementNode> AncestorsCore(XmlExpandedName? filter, bool includeSelf)
    {
        for (XmlElementNode? cur = includeSelf ? this : _parent; cur is not null; cur = cur._parent)
        {
            if (MatchesFilter(cur, filter))
                yield return cur;
        }
    }

    /// <summary>Returns sibling elements preceding this element in document order.</summary>
    public IEnumerable<XmlElementNode> ElementsBeforeSelf() =>
        ElementsBeforeSelfCore(filter: null);

    /// <summary>Returns sibling elements preceding this element matching <paramref name="name"/> in document order.</summary>
    public IEnumerable<XmlElementNode> ElementsBeforeSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ElementsBeforeSelfCore(name);
    }

    private IEnumerable<XmlElementNode> ElementsBeforeSelfCore(XmlExpandedName? filter)
    {
        XmlElementNode? parent = _parent;
        if (parent is null)
            yield break;

        int count = parent.ChildCount;
        for (int i = 0; i < count; i++)
        {
            XmlNode sibling = parent.GetChildAt(i);
            if (ReferenceEquals(sibling, this))
                yield break;
            if (sibling is XmlElementNode elem && MatchesFilter(elem, filter))
                yield return elem;
        }
    }

    /// <summary>Returns sibling elements following this element in document order.</summary>
    public IEnumerable<XmlElementNode> ElementsAfterSelf() =>
        ElementsAfterSelfCore(filter: null);

    /// <summary>Returns sibling elements following this element matching <paramref name="name"/> in document order.</summary>
    public IEnumerable<XmlElementNode> ElementsAfterSelf(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ElementsAfterSelfCore(name);
    }

    private IEnumerable<XmlElementNode> ElementsAfterSelfCore(XmlExpandedName? filter)
    {
        XmlElementNode? parent = _parent;
        if (parent is null)
            yield break;

        int count = parent.ChildCount;
        bool foundSelf = false;
        for (int i = 0; i < count; i++)
        {
            XmlNode sibling = parent.GetChildAt(i);
            if (!foundSelf)
            {
                if (ReferenceEquals(sibling, this))
                    foundSelf = true;
                continue;
            }
            if (sibling is XmlElementNode elem && MatchesFilter(elem, filter))
                yield return elem;
        }
    }

    /// <summary>Returns the ordinary attribute matching <paramref name="name"/>, or <see langword="null"/> if absent.</summary>
    public XmlAttributeNode? Attribute(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        switch (_attributes)
        {
            case XmlAttributeNode single:
                if (string.Equals(single.LocalName, name.Name, StringComparison.Ordinal) &&
                    string.Equals(single.NamespaceUri, name.Namespace, StringComparison.Ordinal))
                    return single;
                break;
            case List<XmlAttributeNode> list:
                for (int i = 0; i < list.Count; i++)
                {
                    XmlAttributeNode attr = list[i];
                    if (string.Equals(attr.LocalName, name.Name, StringComparison.Ordinal) &&
                        string.Equals(attr.NamespaceUri, name.Namespace, StringComparison.Ordinal))
                        return attr;
                }
                break;
        }
        return null;
    }

    /// <summary>Returns all immediate child nodes in document order.</summary>
    public IEnumerable<XmlNode> Nodes()
    {
        int count = ChildCount;
        for (int i = 0; i < count; i++)
            yield return GetChildAt(i);
    }

    // -------------------------------------------------------------------------
    // Typed Scalar Accessors & Explicit Casts
    // -------------------------------------------------------------------------

    /// <summary>Parses <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public T GetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() =>
        Scalar.Parse<T>(GetInnerText());

    /// <summary>Attempts to parse <see cref="Value"/> as <typeparamref name="T"/> using XSD/XML scalar lexical rules.</summary>
    public bool TryGetValue<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>(
        [MaybeNullWhen(false)] out T value) =>
        Scalar.TryParse(GetInnerText(), out value);

    /// <summary>Explicitly converts an element to its concatenated text value, or <see langword="null"/> if the element is <see langword="null"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<string>() / Value is provided.")]
    [return: NotNullIfNotNull(nameof(element))]
    public static explicit operator string?(XmlElementNode? element) => element?.GetInnerText();

    /// <summary>Explicitly parses an element's text value as a <see cref="bool"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<bool>() is provided.")]
    public static explicit operator bool(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<bool>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="bool"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<bool?>() is provided.")]
    public static explicit operator bool?(XmlElementNode? element) => element is null ? null : Scalar.Parse<bool>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as an <see cref="int"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<int>() is provided.")]
    public static explicit operator int(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<int>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="int"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<int?>() is provided.")]
    public static explicit operator int?(XmlElementNode? element) => element is null ? null : Scalar.Parse<int>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="uint"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<uint>() is provided.")]
    public static explicit operator uint(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<uint>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="uint"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<uint?>() is provided.")]
    public static explicit operator uint?(XmlElementNode? element) => element is null ? null : Scalar.Parse<uint>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="long"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<long>() is provided.")]
    public static explicit operator long(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<long>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="long"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<long?>() is provided.")]
    public static explicit operator long?(XmlElementNode? element) => element is null ? null : Scalar.Parse<long>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="ulong"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<ulong>() is provided.")]
    public static explicit operator ulong(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<ulong>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="ulong"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<ulong?>() is provided.")]
    public static explicit operator ulong?(XmlElementNode? element) => element is null ? null : Scalar.Parse<ulong>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="float"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<float>() is provided.")]
    public static explicit operator float(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<float>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="float"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<float?>() is provided.")]
    public static explicit operator float?(XmlElementNode? element) => element is null ? null : Scalar.Parse<float>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="double"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<double>() is provided.")]
    public static explicit operator double(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<double>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="double"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<double?>() is provided.")]
    public static explicit operator double?(XmlElementNode? element) => element is null ? null : Scalar.Parse<double>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="decimal"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<decimal>() is provided.")]
    public static explicit operator decimal(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<decimal>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="decimal"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<decimal?>() is provided.")]
    public static explicit operator decimal?(XmlElementNode? element) => element is null ? null : Scalar.Parse<decimal>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="DateTime"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTime>() is provided.")]
    public static explicit operator DateTime(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<DateTime>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="DateTime"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTime?>() is provided.")]
    public static explicit operator DateTime?(XmlElementNode? element) => element is null ? null : Scalar.Parse<DateTime>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="DateTimeOffset"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTimeOffset>() is provided.")]
    public static explicit operator DateTimeOffset(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<DateTimeOffset>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="DateTimeOffset"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateTimeOffset?>() is provided.")]
    public static explicit operator DateTimeOffset?(XmlElementNode? element) => element is null ? null : Scalar.Parse<DateTimeOffset>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="TimeSpan"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeSpan>() is provided.")]
    public static explicit operator TimeSpan(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<TimeSpan>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="TimeSpan"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeSpan?>() is provided.")]
    public static explicit operator TimeSpan?(XmlElementNode? element) => element is null ? null : Scalar.Parse<TimeSpan>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="Guid"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<Guid>() is provided.")]
    public static explicit operator Guid(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<Guid>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="Guid"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<Guid?>() is provided.")]
    public static explicit operator Guid?(XmlElementNode? element) => element is null ? null : Scalar.Parse<Guid>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="DateOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateOnly>() is provided.")]
    public static explicit operator DateOnly(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<DateOnly>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="DateOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<DateOnly?>() is provided.")]
    public static explicit operator DateOnly?(XmlElementNode? element) => element is null ? null : Scalar.Parse<DateOnly>(element.GetInnerText());

    /// <summary>Explicitly parses an element's text value as a <see cref="TimeOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeOnly>() is provided.")]
    public static explicit operator TimeOnly(XmlElementNode element) { ArgumentNullException.ThrowIfNull(element); return Scalar.Parse<TimeOnly>(element.GetInnerText()); }
    /// <summary>Explicitly parses an element's text value as a nullable <see cref="TimeOnly"/>.</summary>
    [SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "Named alternate GetValue<TimeOnly?>() is provided.")]
    public static explicit operator TimeOnly?(XmlElementNode? element) => element is null ? null : Scalar.Parse<TimeOnly>(element.GetInnerText());

    // -------------------------------------------------------------------------
    // XmlSerializer Bridge
    // -------------------------------------------------------------------------

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using reflection or configured <paramref name="options"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlSerializerOptions? options = null) =>
        XmlSerializer.DeserializeNode<T>(this, options);

    /// <summary>Deserializes this element subtree into <paramref name="returnType"/> using reflection or configured <paramref name="options"/>.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public object? Deserialize(Type returnType, XmlSerializerOptions? options = null) =>
        XmlSerializer.DeserializeNode(this, returnType, options);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> with an explicit root element override.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlRootOverride rootOverride, XmlSerializerOptions? options = null) =>
        XmlSerializer.DeserializeNode<T>(this, rootOverride, options);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using explicit metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public T? Deserialize<T>(XmlSerializerOptions options, XmlTypeInfo<T> typeInfo) =>
        XmlSerializer.DeserializeNode(this, options, typeInfo);

    /// <summary>Deserializes this element subtree using explicit metadata.</summary>
    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    public object? Deserialize(XmlSerializerOptions options, XmlTypeInfo typeInfo) =>
        XmlSerializer.DeserializeNode(this, options, typeInfo);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public T? Deserialize<T>(XmlSerializerContext context) =>
        XmlSerializer.DeserializeNode<T>(this, context);

    /// <summary>Deserializes this element subtree into <paramref name="returnType"/> using a source-generated <see cref="XmlSerializerContext"/> (AOT-safe).</summary>
    public object? Deserialize(Type returnType, XmlSerializerContext context) =>
        XmlSerializer.DeserializeNode(this, returnType, context);

    /// <summary>Deserializes this element subtree into <typeparamref name="T"/> using a source-generated <see cref="XmlSerializerContext"/> and root override (AOT-safe).</summary>
    public T? Deserialize<T>(XmlRootOverride rootOverride, XmlSerializerContext context) =>
        XmlSerializer.DeserializeNode<T>(this, rootOverride, context);

    // -------------------------------------------------------------------------
    // Functional Construction Helpers
    // -------------------------------------------------------------------------

    private static XmlExpandedName ValidateExpandedName(XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name;
    }

    private static bool MatchesFilter(XmlElementNode node, XmlExpandedName? filter) =>
        filter is null ||
        (string.Equals(node._localName, filter.Name, StringComparison.Ordinal) &&
         string.Equals(node._namespaceUri, filter.Namespace, StringComparison.Ordinal));

    private static bool IsAncestorOrSelf(XmlElementNode target, XmlElementNode candidate)
    {
        for (XmlElementNode? cur = target; cur is not null; cur = cur._parent)
        {
            if (ReferenceEquals(cur, candidate))
                return true;
        }
        return false;
    }

    private void AddContentItems(ReadOnlySpan<object?> items, int insertIndex, int depth, bool allowAttributes = true)
    {
        int nextIdx = insertIndex;
        for (int i = 0; i < items.Length; i++)
            AddSingleContentItem(items[i], ref nextIdx, depth, allowAttributes);
    }

    private void AddSingleContentItem(object? item, ref int insertIndex, int depth, bool allowAttributes)
    {
        if (item is null)
            return;

        // 1. string MUST precede IEnumerable!
        if (item is string s)
        {
            if (s.Length > 0)
                InsertChildAtTracking(new XmlTextNode(s), ref insertIndex);
            return;
        }

        // 2. XmlNode (auto-clone attached or ancestor/self XmlElementNode)
        if (item is XmlNode node)
        {
            if (node is XmlElementNode elem && (elem._parent is not null || elem._document is not null || IsAncestorOrSelf(this, elem)))
                node = elem.Clone();
            InsertChildAtTracking(node, ref insertIndex);
            return;
        }

        // 3. XmlAttributeNode (reject duplicates on functional construction / Add)
        if (item is XmlAttributeNode attr)
        {
            if (!allowAttributes)
                ThrowHelper.ThrowInvalidOperationException("Attributes cannot be inserted as sibling content.");
            if (TryGetAttribute(attr.LocalName, out _, attr.NamespaceUri))
                ThrowHelper.ThrowInvalidOperationException($"Duplicate attribute '{attr.LocalName}' in namespace '{attr.NamespaceUri}'.");
            SetAttribute(attr);
            return;
        }

        // 4. Declarative xmlns binding
        if (item is XmlNamespaceDeclaration nsDecl)
        {
            if (!allowAttributes)
                ThrowHelper.ThrowInvalidOperationException("Namespace declarations cannot be inserted as sibling content.");
            SetNamespaceDeclaration(nsDecl.Prefix, nsDecl.NamespaceUri);
            return;
        }

        // 5. Read-only DOM views
        if (item is XmlElementView elemView)
        {
            InsertChildAtTracking(elemView.ToElementNode(), ref insertIndex);
            return;
        }

        if (item is XmlAttributeView attrView)
        {
            if (!allowAttributes)
                ThrowHelper.ThrowInvalidOperationException("Attributes cannot be inserted as sibling content.");
            if (TryGetAttribute(attrView.LocalName, out _, attrView.NamespaceUri))
                ThrowHelper.ThrowInvalidOperationException($"Duplicate attribute '{attrView.LocalName}' in namespace '{attrView.NamespaceUri}'.");
            SetAttribute(new XmlAttributeNode(attrView.LocalName, attrView.Value, attrView.NamespaceUri, attrView.Prefix));
            return;
        }

        if (item is XmlNodeView nodeView)
        {
            XmlNode converted = ConvertNodeView(nodeView);
            InsertChildAtTracking(converted, ref insertIndex);
            return;
        }

        // 6. byte[] MUST precede IEnumerable (formats as Base64 via Scalar)!
        if (item is byte[] bytes)
        {
            string b64 = Scalar.Format(bytes, typeof(byte[]));
            if (b64.Length > 0)
                InsertChildAtTracking(new XmlTextNode(b64), ref insertIndex);
            return;
        }

        // 7. Nested IEnumerable flattening with depth guard
        if (item is IEnumerable enumerable)
        {
            if (depth >= MaxContentNestingDepth)
                ThrowHelper.ThrowInvalidOperationException("Functional content enumeration exceeds the maximum nesting depth.");
            foreach (object? child in enumerable)
                AddSingleContentItem(child, ref insertIndex, depth + 1, allowAttributes);
            return;
        }

        // 8. Scalar formatting
        string formatted = Scalar.Format(item, item.GetType());
        if (formatted.Length > 0)
            InsertChildAtTracking(new XmlTextNode(formatted), ref insertIndex);
    }

    private void InsertChildAtTracking(XmlNode node, ref int insertIndex)
    {
        if (insertIndex < 0)
        {
            AppendChild(node);
        }
        else
        {
            InsertChild(insertIndex, node);
            insertIndex++;
        }
    }

    internal static XmlNode ConvertNodeView(XmlNodeView view) => view.Kind switch
    {
        XmlDomNodeKind.Element => view.AsElement().ToElementNode(),
        XmlDomNodeKind.Text or XmlDomNodeKind.Whitespace => new XmlTextNode(view.Value),
        XmlDomNodeKind.CData => new XmlCDataNode(view.Value),
        XmlDomNodeKind.Comment => new XmlCommentNode(view.Value),
        XmlDomNodeKind.ProcessingInstruction => new XmlProcessingInstructionNode(view.Target, view.Value),
        _ => throw new InvalidOperationException("Unsupported XML DOM node kind."),
    };

    private static void CollectReplacementNodes(ReadOnlySpan<object?> items, List<XmlNode> destination, int depth)
    {
        for (int i = 0; i < items.Length; i++)
            CollectSingleReplacement(items[i], destination, depth);
    }

    private static void CollectSingleReplacement(object? item, List<XmlNode> destination, int depth)
    {
        if (item is null)
            return;
        if (item is string s)
        {
            if (s.Length > 0)
                destination.Add(new XmlTextNode(s));
            return;
        }
        if (item is XmlNode node)
        {
            destination.Add(node is XmlElementNode el && (el._parent is not null || el._document is not null) ? el.Clone() : node);
            return;
        }
        if (item is XmlAttributeNode or XmlAttributeView or XmlNamespaceDeclaration)
        {
            ThrowHelper.ThrowInvalidOperationException("Attributes or namespace declarations cannot replace an element node.");
            return;
        }
        if (item is XmlElementView elemView)
        {
            destination.Add(elemView.ToElementNode());
            return;
        }
        if (item is XmlNodeView nodeView)
        {
            destination.Add(ConvertNodeView(nodeView));
            return;
        }
        if (item is byte[] bytes)
        {
            string b64 = Scalar.Format(bytes, typeof(byte[]));
            if (b64.Length > 0)
                destination.Add(new XmlTextNode(b64));
            return;
        }
        if (item is IEnumerable enumerable)
        {
            if (depth >= MaxContentNestingDepth)
                ThrowHelper.ThrowInvalidOperationException("Functional content enumeration exceeds the maximum nesting depth.");
            foreach (object? child in enumerable)
                CollectSingleReplacement(child, destination, depth + 1);
            return;
        }
        string formatted = Scalar.Format(item, item.GetType());
        if (formatted.Length > 0)
            destination.Add(new XmlTextNode(formatted));
    }
}
