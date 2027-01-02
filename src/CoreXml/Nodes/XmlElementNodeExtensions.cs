namespace CoreXml.Nodes;

/// <summary>LINQ-to-XML chained sequence extension methods over <see cref="IEnumerable{T}"/> of <see cref="XmlElementNode"/>.</summary>
public static class XmlElementNodeExtensions
{
    /// <summary>Returns all immediate child elements of every element in <paramref name="source"/> in document order.</summary>
    public static IEnumerable<XmlElementNode> Elements(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ElementsCore(source, filter: null);
    }

    /// <summary>Returns immediate child elements matching <paramref name="name"/> of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementNode> Elements(this IEnumerable<XmlElementNode> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return ElementsCore(source, name);
    }

    private static IEnumerable<XmlElementNode> ElementsCore(IEnumerable<XmlElementNode> source, XmlExpandedName? filter)
    {
        foreach (XmlElementNode? elem in source)
        {
            if (elem is null) continue;
            IEnumerable<XmlElementNode> children = filter is null ? elem.Elements() : elem.Elements(filter);
            foreach (XmlElementNode child in children)
                yield return child;
        }
    }

    /// <summary>Returns all descendant elements of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementNode> Descendants(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return DescendantsCore(source, filter: null, includeSelf: false);
    }

    /// <summary>Returns descendant elements matching <paramref name="name"/> of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementNode> Descendants(this IEnumerable<XmlElementNode> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return DescendantsCore(source, name, includeSelf: false);
    }

    /// <summary>Returns each element in <paramref name="source"/> followed by all of its descendant elements.</summary>
    public static IEnumerable<XmlElementNode> DescendantsAndSelf(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return DescendantsCore(source, filter: null, includeSelf: true);
    }

    /// <summary>Returns each element in <paramref name="source"/> and its descendants that match <paramref name="name"/>.</summary>
    public static IEnumerable<XmlElementNode> DescendantsAndSelf(this IEnumerable<XmlElementNode> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return DescendantsCore(source, name, includeSelf: true);
    }

    private static IEnumerable<XmlElementNode> DescendantsCore(IEnumerable<XmlElementNode> source, XmlExpandedName? filter, bool includeSelf)
    {
        foreach (XmlElementNode? elem in source)
        {
            if (elem is null) continue;
            IEnumerable<XmlElementNode> seq = includeSelf
                ? (filter is null ? elem.DescendantsAndSelf() : elem.DescendantsAndSelf(filter))
                : (filter is null ? elem.Descendants() : elem.Descendants(filter));
            foreach (XmlElementNode d in seq)
                yield return d;
        }
    }

    /// <summary>Returns all ancestor elements of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementNode> Ancestors(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AncestorsCore(source, filter: null, includeSelf: false);
    }

    /// <summary>Returns ancestor elements matching <paramref name="name"/> of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementNode> Ancestors(this IEnumerable<XmlElementNode> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return AncestorsCore(source, name, includeSelf: false);
    }

    /// <summary>Returns each element in <paramref name="source"/> followed by its ancestor elements.</summary>
    public static IEnumerable<XmlElementNode> AncestorsAndSelf(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AncestorsCore(source, filter: null, includeSelf: true);
    }

    /// <summary>Returns each element in <paramref name="source"/> and its ancestors matching <paramref name="name"/>.</summary>
    public static IEnumerable<XmlElementNode> AncestorsAndSelf(this IEnumerable<XmlElementNode> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return AncestorsCore(source, name, includeSelf: true);
    }

    private static IEnumerable<XmlElementNode> AncestorsCore(IEnumerable<XmlElementNode> source, XmlExpandedName? filter, bool includeSelf)
    {
        foreach (XmlElementNode? elem in source)
        {
            if (elem is null) continue;
            IEnumerable<XmlElementNode> seq = includeSelf
                ? (filter is null ? elem.AncestorsAndSelf() : elem.AncestorsAndSelf(filter))
                : (filter is null ? elem.Ancestors() : elem.Ancestors(filter));
            foreach (XmlElementNode a in seq)
                yield return a;
        }
    }

    /// <summary>Returns all ordinary attributes of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlAttributeNode> Attributes(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AttributesCore(source, filter: null);
    }

    /// <summary>Returns ordinary attributes matching <paramref name="name"/> from every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlAttributeNode> Attributes(this IEnumerable<XmlElementNode> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return AttributesCore(source, name);
    }

    private static IEnumerable<XmlAttributeNode> AttributesCore(IEnumerable<XmlElementNode> source, XmlExpandedName? filter)
    {
        foreach (XmlElementNode? elem in source)
        {
            if (elem is null) continue;
            if (filter is null)
            {
                IReadOnlyList<XmlAttributeNode> attrs = elem.Attributes;
                for (int i = 0; i < attrs.Count; i++)
                    yield return attrs[i];
            }
            else if (elem.Attribute(filter) is { } matched)
            {
                yield return matched;
            }
        }
    }

    /// <summary>Returns all immediate child nodes of every element in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlNode> Nodes(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return NodesCore(source);
    }

    private static IEnumerable<XmlNode> NodesCore(IEnumerable<XmlElementNode> source)
    {
        foreach (XmlElementNode? elem in source)
        {
            if (elem is null) continue;
            int count = elem.ChildCount;
            for (int i = 0; i < count; i++)
                yield return elem.GetChildAt(i);
        }
    }

    /// <summary>
    /// Returns the distinct elements in <paramref name="source"/> sorted in document order.
    /// Throws <see cref="InvalidOperationException"/> if elements do not share a common root element.
    /// </summary>
    public static IEnumerable<XmlElementNode> InDocumentOrder(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);

        XmlElementNode? first = null;
        HashSet<XmlElementNode>? seen = null;
        foreach (XmlElementNode? elem in source)
        {
            if (elem is null)
                continue;

            if (first is null)
            {
                first = elem;
            }
            else if (seen is null)
            {
                if (!ReferenceEquals(first, elem))
                {
                    int cap = source is ICollection<XmlElementNode> col ? col.Count : 0;
                    seen = cap > 0
                        ? new HashSet<XmlElementNode>(cap, ReferenceEqualityComparer.Instance)
                        : [with(ReferenceEqualityComparer.Instance)];
                    seen.Add(first);
                    seen.Add(elem);
                }
            }
            else
            {
                seen.Add(elem);
            }
        }

        if (first is null)
            return [];
        if (seen is null)
            return [first];

        XmlElementNode root = first;
        while (root.Parent is { } parent)
            root = parent;

        var ordered = new List<XmlElementNode>(seen.Count);
        if (seen.Contains(root))
            ordered.Add(root);

        int remaining = seen.Count - ordered.Count;
        if (root.HasChildren && remaining > 0)
        {
            var stack = new InlineStack<XmlElementNode.WalkFrame>();
            stack.Push(new XmlElementNode.WalkFrame(root, 0));
            while (stack.Count > 0)
            {
                ref XmlElementNode.WalkFrame frame = ref stack.PeekRef();
                XmlElementNode node = frame.Node;
                int childCount = node.ChildCount;
                bool descended = false;
                while (frame.NextChild < childCount)
                {
                    XmlNode child = node.GetChildAt(frame.NextChild++);
                    if (child is XmlElementNode childElem)
                    {
                        if (seen.Contains(childElem))
                        {
                            ordered.Add(childElem);
                            if (--remaining == 0)
                                return ordered;
                        }
                        if (childElem.HasChildren)
                        {
                            stack.Push(new XmlElementNode.WalkFrame(childElem, 0));
                            descended = true;
                            break;
                        }
                    }
                }
                if (!descended)
                    stack.Pop();
            }
        }

        if (ordered.Count != seen.Count)
            throw new InvalidOperationException("Cannot order XmlElementNode instances that do not share a common root element.");

        return ordered;
    }

    /// <summary>Removes every element in <paramref name="source"/> from its parent (snapshot-safe against mutation during iteration).</summary>
    public static void Remove(this IEnumerable<XmlElementNode> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var snapshot = new List<XmlElementNode>();
        foreach (XmlElementNode? elem in source)
        {
            if (elem is not null)
                snapshot.Add(elem);
        }
        for (int i = 0; i < snapshot.Count; i++)
            snapshot[i].Remove();
    }
}
