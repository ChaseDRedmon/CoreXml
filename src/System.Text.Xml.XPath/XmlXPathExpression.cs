using System.Collections.Immutable;
using System.Globalization;
using System.Text.Xml.Dom;
using System.Text.Xml.XPath.Internal;

namespace System.Text.Xml.XPath;

/// <summary>
/// An immutable, thread-safe compiled W3C XPath 1.0 expression that can be evaluated repeatedly
/// across <see cref="XmlXPathDocument"/> and <see cref="XmlDocument"/> instances.
/// </summary>
public sealed class XmlXPathExpression
{
    private readonly XPathExpr _root;

    /// <summary>Gets the original XPath 1.0 expression string.</summary>
    public string Expression { get; }

    private XmlXPathExpression(string expression, XPathExpr root)
    {
        Expression = expression;
        _root = root;
    }

    /// <summary>Compiles an XPath 1.0 expression with optional namespace bindings and resource quotas.</summary>
    public static XmlXPathExpression Compile(
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPathOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        XmlXPathOptions effectiveOptions = options ?? XmlXPathOptions.Default;

        if (expression.Length > effectiveOptions.MaxExpressionLength)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH_LIMIT_EXPR_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath expression length ({expression.Length}) exceeds maximum allowed length of {effectiveOptions.MaxExpressionLength}."));
        }

        ImmutableDictionary<string, string> nsMap = namespaces?.Snapshot() ?? ImmutableDictionary<string, string>.Empty;
        var parser = new XPathParser(expression, nsMap, effectiveOptions.MaxAstDepth);
        XPathExpr root = parser.ParseRoot();
        return new XmlXPathExpression(expression, root);
    }

    /// <summary>Evaluates this expression relative to <paramref name="contextNode"/>.</summary>
    public XmlXPathValue Evaluate(XmlXPathNode contextNode, XmlXPathContext? context = null)
    {
        XmlXPathContext effective = context ?? XmlXPathContext.Default;
        var evaluator = new XPathEvaluator(contextNode.OwnerDocument, effective, contextNode);
        return evaluator.Evaluate(_root, contextNode, position: 1, size: 1);
    }

    /// <summary>Evaluates this expression relative to the document root (<c>/</c>) of <paramref name="document"/>.</summary>
    public XmlXPathValue Evaluate(XmlDocument document, XmlXPathContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(document);
        return Evaluate(xpathDoc.RootNode, context);
    }

    /// <summary>Evaluates this expression relative to <paramref name="contextElement"/>.</summary>
    public XmlXPathValue Evaluate(XmlElementView contextElement, XmlXPathContext? context = null)
    {
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(contextElement.OwnerDocument);
        if (!xpathDoc.TryGetNodeForElement(contextElement, out XmlXPathNode node))
            throw new InvalidOperationException("Element view could not be located in its owning document.");
        return Evaluate(node, context);
    }

    /// <summary>Evaluates this expression relative to <paramref name="contextNode"/> and converts the result to a boolean.</summary>
    public bool EvaluateBoolean(XmlXPathNode contextNode, XmlXPathContext? context = null) =>
        Evaluate(contextNode, context).AsBoolean();

    /// <summary>Evaluates this expression relative to <paramref name="document"/> root (<c>/</c>) and converts the result to a boolean.</summary>
    public bool EvaluateBoolean(XmlDocument document, XmlXPathContext? context = null) =>
        Evaluate(document, context).AsBoolean();

    /// <summary>Evaluates this expression relative to <paramref name="contextNode"/> and converts the result to an IEEE 754 double.</summary>
    public double EvaluateNumber(XmlXPathNode contextNode, XmlXPathContext? context = null) =>
        Evaluate(contextNode, context).AsNumber();

    /// <summary>Evaluates this expression relative to <paramref name="document"/> root (<c>/</c>) and converts the result to an IEEE 754 double.</summary>
    public double EvaluateNumber(XmlDocument document, XmlXPathContext? context = null) =>
        Evaluate(document, context).AsNumber();

    /// <summary>Evaluates this expression relative to <paramref name="contextNode"/> and converts the result to a string.</summary>
    public string EvaluateString(XmlXPathNode contextNode, XmlXPathContext? context = null) =>
        Evaluate(contextNode, context).AsString();

    /// <summary>Evaluates this expression relative to <paramref name="document"/> root (<c>/</c>) and converts the result to a string.</summary>
    public string EvaluateString(XmlDocument document, XmlXPathContext? context = null) =>
        Evaluate(document, context).AsString();

    /// <summary>Evaluates this expression relative to <paramref name="contextNode"/> and returns its ordered, deduplicated node-set.</summary>
    public IReadOnlyList<XmlXPathNode> EvaluateNodeSet(XmlXPathNode contextNode, XmlXPathContext? context = null) =>
        Evaluate(contextNode, context).AsNodeSet();

    /// <summary>Evaluates this expression relative to <paramref name="document"/> root (<c>/</c>) and returns its ordered, deduplicated node-set.</summary>
    public IReadOnlyList<XmlXPathNode> EvaluateNodeSet(XmlDocument document, XmlXPathContext? context = null) =>
        Evaluate(document, context).AsNodeSet();
}
