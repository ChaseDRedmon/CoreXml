using System.Text.Xml.Dom;

namespace System.Text.Xml.XPath;

/// <summary>Convenience XPath 1.0 extension methods over <see cref="XmlDocument"/> and <see cref="XmlElementView"/>.</summary>
public static class XmlDocumentXPathExtensions
{
    /// <summary>Compiles and evaluates an XPath 1.0 expression against <paramref name="document"/>'s root node (<c>/</c>).</summary>
    public static XmlXPathValue EvaluateXPath(
        this XmlDocument document,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlXPathExpression compiled = XmlXPathExpression.Compile(expression, namespaces, context?.Options);
        return compiled.Evaluate(document, context);
    }

    /// <summary>Compiles and evaluates an XPath 1.0 node-set expression against <paramref name="document"/>'s root node (<c>/</c>).</summary>
    public static IReadOnlyList<XmlXPathNode> SelectNodes(
        this XmlDocument document,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathContext? context = null) =>
        document.EvaluateXPath(expression, namespaces, context).AsNodeSet();

    /// <summary>Returns the first node matched by <paramref name="expression"/> in document order, or <see langword="null"/> if empty.</summary>
    public static XmlXPathNode? SelectSingleNode(
        this XmlDocument document,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathContext? context = null)
    {
        IReadOnlyList<XmlXPathNode> nodes = document.SelectNodes(expression, namespaces, context);
        return nodes.Count > 0 ? nodes[0] : null;
    }

    /// <summary>Compiles and evaluates an XPath 1.0 expression relative to <paramref name="element"/>.</summary>
    public static XmlXPathValue EvaluateXPath(
        this XmlElementView element,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathContext? context = null)
    {
        XmlXPathExpression compiled = XmlXPathExpression.Compile(expression, namespaces, context?.Options);
        return compiled.Evaluate(element, context);
    }

    /// <summary>Compiles and evaluates an XPath 1.0 node-set expression relative to <paramref name="element"/>.</summary>
    public static IReadOnlyList<XmlXPathNode> SelectNodes(
        this XmlElementView element,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathContext? context = null) =>
        element.EvaluateXPath(expression, namespaces, context).AsNodeSet();

    /// <summary>Returns the first node matched by <paramref name="expression"/> relative to <paramref name="element"/>, or <see langword="null"/>.</summary>
    public static XmlXPathNode? SelectSingleNode(
        this XmlElementView element,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathContext? context = null)
    {
        IReadOnlyList<XmlXPathNode> nodes = element.SelectNodes(expression, namespaces, context);
        return nodes.Count > 0 ? nodes[0] : null;
    }
}
