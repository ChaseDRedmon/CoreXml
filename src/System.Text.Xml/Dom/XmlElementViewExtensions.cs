namespace System.Text.Xml.Dom;

/// <summary>LINQ-to-XML chained sequence extension methods over <see cref="IEnumerable{T}"/> of <see cref="XmlElementView"/>.</summary>
public static class XmlElementViewExtensions
{
    /// <summary>Returns all immediate child elements of every view in <paramref name="source"/> in document order.</summary>
    public static IEnumerable<XmlElementView> Elements(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ElementsCore(source, filter: null);
    }

    /// <summary>Returns immediate child elements matching <paramref name="name"/> of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementView> Elements(this IEnumerable<XmlElementView> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return ElementsCore(source, name);
    }

    private static IEnumerable<XmlElementView> ElementsCore(IEnumerable<XmlElementView> source, XmlExpandedName? filter)
    {
        foreach (XmlElementView elem in source)
        {
            XmlElementView.ElementEnumerator e = filter is null ? elem.Elements() : elem.Elements(filter);
            while (e.MoveNext())
                yield return e.Current;
        }
    }

    /// <summary>Returns all descendant elements of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementView> Descendants(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return DescendantsCore(source, filter: null, includeSelf: false);
    }

    /// <summary>Returns descendant elements matching <paramref name="name"/> of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementView> Descendants(this IEnumerable<XmlElementView> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return DescendantsCore(source, name, includeSelf: false);
    }

    /// <summary>Returns each view in <paramref name="source"/> followed by all of its descendant elements.</summary>
    public static IEnumerable<XmlElementView> DescendantsAndSelf(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return DescendantsCore(source, filter: null, includeSelf: true);
    }

    /// <summary>Returns each view in <paramref name="source"/> and its descendants matching <paramref name="name"/>.</summary>
    public static IEnumerable<XmlElementView> DescendantsAndSelf(this IEnumerable<XmlElementView> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return DescendantsCore(source, name, includeSelf: true);
    }

    private static IEnumerable<XmlElementView> DescendantsCore(IEnumerable<XmlElementView> source, XmlExpandedName? filter, bool includeSelf)
    {
        foreach (XmlElementView elem in source)
        {
            XmlElementView.DescendantEnumerator e = includeSelf
                ? (filter is null ? elem.DescendantsAndSelf() : elem.DescendantsAndSelf(filter))
                : (filter is null ? elem.Descendants() : elem.Descendants(filter));
            while (e.MoveNext())
                yield return e.Current;
        }
    }

    /// <summary>Returns all ancestor elements of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementView> Ancestors(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AncestorsCore(source, filter: null, includeSelf: false);
    }

    /// <summary>Returns ancestor elements matching <paramref name="name"/> of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlElementView> Ancestors(this IEnumerable<XmlElementView> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return AncestorsCore(source, name, includeSelf: false);
    }

    /// <summary>Returns each view in <paramref name="source"/> followed by its ancestor elements.</summary>
    public static IEnumerable<XmlElementView> AncestorsAndSelf(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AncestorsCore(source, filter: null, includeSelf: true);
    }

    /// <summary>Returns each view in <paramref name="source"/> and its ancestors matching <paramref name="name"/>.</summary>
    public static IEnumerable<XmlElementView> AncestorsAndSelf(this IEnumerable<XmlElementView> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return AncestorsCore(source, name, includeSelf: true);
    }

    private static IEnumerable<XmlElementView> AncestorsCore(IEnumerable<XmlElementView> source, XmlExpandedName? filter, bool includeSelf)
    {
        foreach (XmlElementView elem in source)
        {
            XmlElementView.AncestorEnumerator e = includeSelf
                ? (filter is null ? elem.AncestorsAndSelf() : elem.AncestorsAndSelf(filter))
                : (filter is null ? elem.Ancestors() : elem.Ancestors(filter));
            while (e.MoveNext())
                yield return e.Current;
        }
    }

    /// <summary>Returns all ordinary attributes of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlAttributeView> Attributes(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return AttributesCore(source, filter: null);
    }

    /// <summary>Returns ordinary attributes matching <paramref name="name"/> from every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlAttributeView> Attributes(this IEnumerable<XmlElementView> source, XmlExpandedName name)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(name);
        return AttributesCore(source, name);
    }

    private static IEnumerable<XmlAttributeView> AttributesCore(IEnumerable<XmlElementView> source, XmlExpandedName? filter)
    {
        foreach (XmlElementView elem in source)
        {
            XmlElementView.AttributeEnumerator e = filter is null ? elem.Attributes() : elem.Attributes(filter);
            while (e.MoveNext())
                yield return e.Current;
        }
    }

    /// <summary>Returns all immediate child nodes of every view in <paramref name="source"/>.</summary>
    public static IEnumerable<XmlNodeView> Nodes(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return NodesCore(source);
    }

    private static IEnumerable<XmlNodeView> NodesCore(IEnumerable<XmlElementView> source)
    {
        foreach (XmlElementView elem in source)
        {
            XmlElementView.NodeEnumerator e = elem.Nodes();
            while (e.MoveNext())
                yield return e.Current;
        }
    }

    /// <summary>
    /// Returns the distinct element views in <paramref name="source"/> sorted in document order.
    /// Throws <see cref="InvalidOperationException"/> if views belong to different <see cref="XmlDocument"/> instances.
    /// </summary>
    public static IEnumerable<XmlElementView> InDocumentOrder(this IEnumerable<XmlElementView> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        XmlDocument? owner = null;
        var seen = new HashSet<int>();
        var result = new List<XmlElementView>();

        foreach (XmlElementView view in source)
        {
            XmlDocument doc = view.OwnerDocument;
            if (owner is null)
                owner = doc;
            else if (!ReferenceEquals(owner, doc))
                throw new InvalidOperationException("Cannot order XmlElementView instances from different XmlDocument instances.");

            if (seen.Add(view.DocumentOrder))
                result.Add(view);
        }

        if (result.Count > 1)
            result.Sort(static (a, b) => a.DocumentOrder.CompareTo(b.DocumentOrder));

        return result;
    }
}
