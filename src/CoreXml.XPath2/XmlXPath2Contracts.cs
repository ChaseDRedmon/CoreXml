using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.XPath;
using CoreXml.XPath2.Internal;

namespace CoreXml.XPath2;

/// <summary>Bounded resource quotas and feature flags controlling XPath 2.0 / 3.1 compilation and evaluation.</summary>
public sealed record XmlXPath2Options
{
    private readonly int _maxExpressionLength = 16_384;
    private readonly int _maxAstDepth = 64;
    private readonly int _maxEvaluationDepth = 64;
    private readonly int _maxEvaluationSteps = 200_000;
    private readonly int _maxSequenceLength = 65_536;
    private readonly int _maxStringLength = 1_048_576;
    private readonly long _maxTotalStringChars = 16L * 1024 * 1024;
    private readonly int _maxRegexPatternLength = 1_024;
    private readonly TimeSpan _regexMatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets the default bounded XPath 2.0 options.</summary>
    public static XmlXPath2Options Default { get; } = new();

    /// <summary>Gets or initializes the maximum permitted expression length in UTF-16 characters (default 16,384).</summary>
    public int MaxExpressionLength
    {
        get => _maxExpressionLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxExpressionLength = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted AST nesting depth (default 64).</summary>
    public int MaxAstDepth
    {
        get => _maxAstDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxAstDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted recursive evaluation depth (default 64).</summary>
    public int MaxEvaluationDepth
    {
        get => _maxEvaluationDepth;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1024);
            _maxEvaluationDepth = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted evaluation steps per evaluation (default 200,000).</summary>
    public int MaxEvaluationSteps
    {
        get => _maxEvaluationSteps;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxEvaluationSteps = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted item count in any intermediate or final sequence (default 65,536).</summary>
    public int MaxSequenceLength
    {
        get => _maxSequenceLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxSequenceLength = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted length of any single materialized string (default 1,048,576).</summary>
    public int MaxStringLength
    {
        get => _maxStringLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxStringLength = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted cumulative UTF-16 characters materialized across an evaluation (default 16,777,216).</summary>
    public long MaxTotalStringChars
    {
        get => _maxTotalStringChars;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxTotalStringChars = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted regex pattern length in <c>matches</c>/<c>replace</c>/<c>tokenize</c> (default 1,024).</summary>
    public int MaxRegexPatternLength
    {
        get => _maxRegexPatternLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxRegexPatternLength = value;
        }
    }

    /// <summary>Gets or initializes the per-match timeout passed to <c>RegexOptions.NonBacktracking</c> (default 250 ms).</summary>
    public TimeSpan RegexMatchTimeout
    {
        get => _regexMatchTimeout;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            _regexMatchTimeout = value;
        }
    }

    /// <summary>Gets or initializes whether the safe XPath 3.0/3.1 subset (<c>let</c>, <c>!</c>, <c>||</c>, <c>=&gt;</c>) is enabled (default <see langword="true"/>).</summary>
    public bool EnableXPath3Subset { get; init; } = true;
}

/// <summary>
/// Explicit caller-supplied resolver for <c>doc()</c>, <c>doc-available()</c>, and <c>document()</c>.
/// Zero filesystem or network I/O is performed unless explicitly supplied.
/// </summary>
public interface IXmlXPath2DocumentResolver
{
    /// <summary>Resolves <paramref name="uri"/> relative to optional <paramref name="baseUri"/>, returning an indexed document or <see langword="null"/> if absent.</summary>
    XmlXPathDocument? ResolveDocument(string uri, string? baseUri);
}

/// <summary>In-memory dictionary-backed <see cref="IXmlXPath2DocumentResolver"/> performing zero filesystem or network I/O.</summary>
public sealed class DictionaryXmlXPath2DocumentResolver : IXmlXPath2DocumentResolver
{
    private readonly ConcurrentDictionary<string, XmlXPathDocument> _documents = new(StringComparer.Ordinal);

    /// <summary>Registers a pre-indexed <see cref="XmlXPathDocument"/> for the specified URI.</summary>
    public DictionaryXmlXPath2DocumentResolver Add(string uri, XmlXPathDocument document)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        ArgumentNullException.ThrowIfNull(document);
        _documents[uri] = document;
        return this;
    }

    /// <summary>Indexes and registers an <see cref="XmlDocument"/> for the specified URI.</summary>
    public DictionaryXmlXPath2DocumentResolver Add(string uri, XmlDocument document)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        ArgumentNullException.ThrowIfNull(document);
        _documents[uri] = XmlXPathDocument.Create(document);
        return this;
    }

    /// <summary>Parses, indexes, and registers an XML string for the specified URI.</summary>
    public DictionaryXmlXPath2DocumentResolver Add(string uri, string xml)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        ArgumentNullException.ThrowIfNull(xml);
        XmlDocument doc = XmlDocument.Parse(xml);
        _documents[uri] = XmlXPathDocument.Create(doc);
        return this;
    }

    /// <summary>Parses, indexes, and registers UTF-8 XML bytes for the specified URI.</summary>
    public DictionaryXmlXPath2DocumentResolver Add(string uri, ReadOnlyMemory<byte> utf8Xml)
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        XmlDocument doc = XmlDocument.Parse(utf8Xml);
        _documents[uri] = XmlXPathDocument.Create(doc);
        return this;
    }

    /// <inheritdoc />
    public XmlXPathDocument? ResolveDocument(string uri, string? baseUri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (_documents.TryGetValue(uri, out XmlXPathDocument? direct))
            return direct;

        if (!string.IsNullOrEmpty(baseUri) &&
            Uri.TryCreate(baseUri, UriKind.Absolute, out Uri? baseParsed) &&
            Uri.TryCreate(baseParsed, uri, out Uri? combined) &&
            _documents.TryGetValue(combined.OriginalString, out XmlXPathDocument? resolved))
        {
            return resolved;
        }

        return null;
    }
}

/// <summary>Resolves XPath 2.0 variable references (<c>$name</c> or <c>$prefix:name</c>) during evaluation.</summary>
public interface IXmlXPath2VariableResolver
{
    /// <summary>Attempts to resolve a variable by expanded name.</summary>
    bool TryResolveVariable(string namespaceUri, string localName, out XdmSequence value);
}

/// <summary>Resolves custom extension functions during XPath 2.0 evaluation.</summary>
public interface IXmlXPath2FunctionResolver
{
    /// <summary>Attempts to invoke a custom XPath 2.0 function by expanded name.</summary>
    bool TryInvokeFunction(
        string namespaceUri,
        string localName,
        IReadOnlyList<XdmSequence> arguments,
        XmlXPathNode contextNode,
        out XdmSequence result);
}

/// <summary>Runtime evaluation context for XPath 2.0 / 3.1 expressions.</summary>
public sealed class XmlXPath2Context
{
    private readonly XmlXPath2Context? _parent;
    private Dictionary<(string NamespaceUri, string LocalName), XdmSequence>? _variables;
    private Dictionary<(string NamespaceUri, string LocalName), Func<IReadOnlyList<XdmSequence>, XmlXPathNode, XdmSequence>>? _functions;

    /// <summary>Gets a default evaluation context with default quotas and fail-closed external document access.</summary>
    public static XmlXPath2Context Default { get; } = new();

    /// <summary>Gets or initializes the XPath 2.0 quotas and flags.</summary>
    public XmlXPath2Options Options { get; init; } = XmlXPath2Options.Default;

    /// <summary>Gets or initializes the explicit external document resolver for <c>doc()</c>/<c>doc-available()</c>/<c>document()</c>. Defaults to <see langword="null"/> (fail-closed).</summary>
    public IXmlXPath2DocumentResolver? DocumentResolver { get; init; }

    /// <summary>Gets or initializes an optional variable resolver consulted after scoped variables.</summary>
    public IXmlXPath2VariableResolver? VariableResolver { get; init; }

    /// <summary>Gets or initializes an optional custom function resolver.</summary>
    public IXmlXPath2FunctionResolver? FunctionResolver { get; init; }

    /// <summary>Gets or initializes an optional shared aggregate step budget.</summary>
    public XmlXPathExecutionBudget? Budget { get; init; }

    /// <summary>Gets or initializes an optional explicit <c>current()</c> node override.</summary>
    public XmlXPathNode? CurrentNode { get; init; }

    private readonly TimeSpan _implicitTimezone = TimeSpan.Zero;

    /// <summary>Gets or initializes the implicit timezone used when comparing zoned and unzoned temporal values (default UTC).</summary>
    public TimeSpan ImplicitTimezone
    {
        get => _implicitTimezone;
        init
        {
            if (!XdmTemporalHelpers.IsValidTimezone(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Implicit timezone offset must be a whole number of minutes between -14:00 and +14:00.");
            _implicitTimezone = value;
        }
    }

    /// <summary>Gets or initializes the cancellation token checked during evaluation.</summary>
    public CancellationToken CancellationToken { get; init; }

    internal XPath2StringBudget? SharedStringBudget { get; init; }

    /// <summary>Initializes a new evaluation context.</summary>
    public XmlXPath2Context()
    {
    }

    private XmlXPath2Context(XmlXPath2Context parent)
    {
        _parent = parent;
        Options = parent.Options;
        DocumentResolver = parent.DocumentResolver;
        VariableResolver = parent.VariableResolver;
        FunctionResolver = parent.FunctionResolver;
        Budget = parent.Budget;
        CurrentNode = parent.CurrentNode;
        ImplicitTimezone = parent.ImplicitTimezone;
        CancellationToken = parent.CancellationToken;
        SharedStringBudget = parent.SharedStringBudget;
    }

    /// <summary>Creates a child context sharing options, resolvers, budget, and cancellation without copying dictionaries.</summary>
    public XmlXPath2Context CreateChildScope(XmlXPathNode? currentNode = null) =>
        new(this)
        {
            CurrentNode = currentNode ?? CurrentNode,
        };

    /// <summary>Binds a variable in this context scope.</summary>
    public XmlXPath2Context SetVariable(string localName, XdmSequence value, string namespaceUri = "")
    {
        if (ReferenceEquals(this, Default))
            throw new InvalidOperationException("Cannot mutate XmlXPath2Context.Default.");
        ArgumentException.ThrowIfNullOrWhiteSpace(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        (_variables ??= new Dictionary<(string, string), XdmSequence>())[(namespaceUri, localName)] = value;
        return this;
    }

    /// <summary>Binds a custom extension function in this context scope.</summary>
    public XmlXPath2Context SetFunction(
        string localName,
        Func<IReadOnlyList<XdmSequence>, XmlXPathNode, XdmSequence> handler,
        string namespaceUri = "")
    {
        if (ReferenceEquals(this, Default))
            throw new InvalidOperationException("Cannot mutate XmlXPath2Context.Default.");
        ArgumentException.ThrowIfNullOrWhiteSpace(localName);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        (_functions ??= new Dictionary<(string, string), Func<IReadOnlyList<XdmSequence>, XmlXPathNode, XdmSequence>>())[(namespaceUri, localName)] = handler;
        return this;
    }

    internal bool TryResolveVariable(string namespaceUri, string localName, out XdmSequence value)
    {
        for (XmlXPath2Context? cur = this; cur is not null; cur = cur._parent)
        {
            if (cur._variables is not null && cur._variables.TryGetValue((namespaceUri, localName), out value))
                return true;
        }
        if (VariableResolver is not null && VariableResolver.TryResolveVariable(namespaceUri, localName, out value))
            return true;
        value = XdmSequence.Empty;
        return false;
    }

    internal bool TryInvokeFunction(
        string namespaceUri,
        string localName,
        IReadOnlyList<XdmSequence> arguments,
        XmlXPathNode contextNode,
        out XdmSequence result)
    {
        for (XmlXPath2Context? cur = this; cur is not null; cur = cur._parent)
        {
            if (cur._functions is not null && cur._functions.TryGetValue((namespaceUri, localName), out var fn))
            {
                result = fn(arguments, contextNode);
                return true;
            }
        }
        if (FunctionResolver is not null && FunctionResolver.TryInvokeFunction(namespaceUri, localName, arguments, contextNode, out result))
            return true;
        result = XdmSequence.Empty;
        return false;
    }
}

/// <summary>
/// Immutable, thread-safe compiled W3C XPath 2.0 (and opt-in XPath 3.1 subset) expression over <see cref="XmlXPathDocument"/>.
/// </summary>
public sealed class XmlXPath2Expression
{
    private readonly XPath2Expr _root;
    private readonly FrozenDictionary<string, string> _namespaces;

    /// <summary>Gets the original expression text.</summary>
    public string Expression { get; }

    private XmlXPath2Expression(string expression, XPath2Expr root, FrozenDictionary<string, string> namespaces)
    {
        Expression = expression;
        _root = root;
        _namespaces = namespaces;
    }

    /// <summary>Compiles an XPath 2.0 / 3.1 expression with optional namespace bindings and resource quotas.</summary>
    public static XmlXPath2Expression Compile(
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Options? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        XmlXPath2Options effective = options ?? XmlXPath2Options.Default;

        if (expression.Length > effective.MaxExpressionLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_EXPR_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 expression length ({expression.Length}) exceeds maximum allowed length of {effective.MaxExpressionLength}."));
        }

        FrozenDictionary<string, string> nsMap = SnapshotNamespaces(namespaces);
        StackBuffer128<XPath2Token> tokenStorage = default;
        using var parser = new XPath2Parser(
            expression,
            nsMap,
            effective.MaxAstDepth,
            effective.EnableXPath3Subset,
            tokenStorage.AsSpan());
        XPath2Expr root = parser.ParseRoot();
        return new XmlXPath2Expression(expression, root, nsMap);
    }

    private static FrozenDictionary<string, string> SnapshotNamespaces(XmlNamespaceContext? namespaces)
    {
        if (namespaces is null || namespaces.Bindings.Count == 0)
            return FrozenDictionary<string, string>.Empty;

        var dict = new Dictionary<string, string>(namespaces.Bindings.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> kv in namespaces.Bindings)
            dict[kv.Key] = kv.Value;
        return dict.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>Evaluates this expression relative to <paramref name="contextNode"/>.</summary>
    public XdmSequence Evaluate(XmlXPathNode contextNode, XmlXPath2Context? context = null)
    {
        XmlXPath2Context effective = context ?? XmlXPath2Context.Default;
        XPath2ExecutionState state = XPath2ExecutionState.Rent(effective, _namespaces, contextNode);
        try
        {
            var evaluator = new XPath2Evaluator(state);
            return evaluator.EvaluateRoot(_root, contextNode);
        }
        finally
        {
            state.Return();
        }
    }

    /// <summary>Evaluates this expression relative to the document root (<c>/</c>) of <paramref name="document"/>.</summary>
    public XdmSequence Evaluate(XmlDocument document, XmlXPath2Context? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Evaluate(XmlXPathDocument.Create(document).RootNode, context);
    }

    /// <summary>Evaluates this expression relative to <paramref name="contextElement"/>.</summary>
    public XdmSequence Evaluate(XmlElementView contextElement, XmlXPath2Context? context = null)
    {
        XmlXPathDocument doc = XmlXPathDocument.Create(contextElement.OwnerDocument);
        if (!doc.TryGetNodeForElement(contextElement, out XmlXPathNode node))
            throw new InvalidOperationException("Element view could not be located in its owning document.");
        return Evaluate(node, context);
    }

    /// <summary>Evaluates this expression and returns its effective boolean value.</summary>
    public bool EvaluateBoolean(XmlXPathNode contextNode, XmlXPath2Context? context = null) =>
        Evaluate(contextNode, context).EffectiveBooleanValue();

    /// <summary>Evaluates this expression relative to <paramref name="document"/> and returns its effective boolean value.</summary>
    public bool EvaluateBoolean(XmlDocument document, XmlXPath2Context? context = null) =>
        Evaluate(document, context).EffectiveBooleanValue();

    /// <summary>Evaluates this expression and returns its <c>fn:string()</c> value.</summary>
    public string EvaluateString(XmlXPathNode contextNode, XmlXPath2Context? context = null)
    {
        XmlXPath2Context effective = context ?? XmlXPath2Context.Default;
        XPath2ExecutionState state = XPath2ExecutionState.Rent(effective, _namespaces, contextNode);
        try
        {
            var evaluator = new XPath2Evaluator(state);
            XdmSequence seq = evaluator.EvaluateRoot(_root, contextNode);
            if (seq.Count == 0) return string.Empty;
            if (seq.Count == 1)
            {
                string value = seq[0].GetStringValue(state);
                if (!seq[0].IsNode)
                    state.EnsureStringLengthOnly(value.Length);
                return value;
            }
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "A sequence of more than one item is not allowed as the argument of fn:string().");
        }
        finally
        {
            state.Return();
        }
    }

    /// <summary>Evaluates this expression relative to <paramref name="document"/> and returns its <c>fn:string()</c> value.</summary>
    public string EvaluateString(XmlDocument document, XmlXPath2Context? context = null) =>
        EvaluateString(XmlXPathDocument.Create(document).RootNode, context);

    /// <summary>Evaluates this expression as an exact <c>xs:decimal</c>.</summary>
    public decimal EvaluateDecimal(XmlXPathNode contextNode, XmlXPath2Context? context = null)
    {
        XmlXPath2Context effective = context ?? XmlXPath2Context.Default;
        XPath2ExecutionState state = XPath2ExecutionState.Rent(effective, _namespaces, contextNode);
        try
        {
            var evaluator = new XPath2Evaluator(state);
            XdmSequence seq = evaluator.EvaluateRoot(_root, contextNode);
            if (seq.Count != 1)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Expected singleton item for decimal evaluation, got {seq.Count} items."));
            return seq[0].Atomize(state).AsDecimal();
        }
        finally
        {
            state.Return();
        }
    }

    /// <summary>Evaluates this expression relative to <paramref name="document"/> as an exact <c>xs:decimal</c>.</summary>
    public decimal EvaluateDecimal(XmlDocument document, XmlXPath2Context? context = null) =>
        EvaluateDecimal(XmlXPathDocument.Create(document).RootNode, context);

    /// <summary>Evaluates this expression as an IEEE 754 <c>xs:double</c> (returning <see cref="double.NaN"/> for empty or non-numeric values).</summary>
    public double EvaluateDouble(XmlXPathNode contextNode, XmlXPath2Context? context = null)
    {
        XmlXPath2Context effective = context ?? XmlXPath2Context.Default;
        XPath2ExecutionState state = XPath2ExecutionState.Rent(effective, _namespaces, contextNode);
        try
        {
            var evaluator = new XPath2Evaluator(state);
            XdmSequence seq = evaluator.EvaluateRoot(_root, contextNode);
            if (seq.Count == 0) return double.NaN;
            if (seq.Count != 1)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Expected at most one item for double evaluation, got {seq.Count} items."));
            try
            {
                return seq[0].Atomize(state).AsDouble();
            }
            catch (XmlXPathException ex) when (string.Equals(ex.FailureCode, "FORG0001", StringComparison.Ordinal))
            {
                return double.NaN;
            }
        }
        finally
        {
            state.Return();
        }
    }

    /// <summary>Evaluates this expression relative to <paramref name="document"/> as an IEEE 754 <c>xs:double</c>.</summary>
    public double EvaluateDouble(XmlDocument document, XmlXPath2Context? context = null) =>
        EvaluateDouble(XmlXPathDocument.Create(document).RootNode, context);

    /// <summary>Evaluates this expression and returns all items as XML nodes.</summary>
    public IReadOnlyList<XmlXPathNode> EvaluateNodes(XmlXPathNode contextNode, XmlXPath2Context? context = null) =>
        Evaluate(contextNode, context).AsNodes();

    /// <summary>Evaluates this expression relative to <paramref name="document"/> and returns all items as XML nodes.</summary>
    public IReadOnlyList<XmlXPathNode> EvaluateNodes(XmlDocument document, XmlXPath2Context? context = null) =>
        Evaluate(document, context).AsNodes();
}

/// <summary>Convenience XPath 2.0 / 3.1 extension methods over <see cref="XmlDocument"/> and <see cref="XmlElementView"/>.</summary>
public static class XmlDocumentXPath2Extensions
{
    /// <summary>Compiles and evaluates an XPath 2.0 expression against <paramref name="document"/> root.</summary>
    public static XdmSequence EvaluateXPath2(
        this XmlDocument document,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Context? context = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return XmlXPath2Expression.Compile(expression, namespaces, context?.Options).Evaluate(document, context);
    }

    /// <summary>Selects all nodes matched by an XPath 2.0 expression against <paramref name="document"/> root.</summary>
    public static IReadOnlyList<XmlXPathNode> SelectNodesXPath2(
        this XmlDocument document,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Context? context = null) =>
        document.EvaluateXPath2(expression, namespaces, context).AsNodes();

    /// <summary>Returns the first node matched by an XPath 2.0 expression against <paramref name="document"/> root, or <see langword="null"/>.</summary>
    public static XmlXPathNode? SelectSingleNodeXPath2(
        this XmlDocument document,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Context? context = null)
    {
        IReadOnlyList<XmlXPathNode> nodes = document.SelectNodesXPath2(expression, namespaces, context);
        return nodes.Count > 0 ? nodes[0] : null;
    }

    /// <summary>Compiles and evaluates an XPath 2.0 expression relative to <paramref name="element"/>.</summary>
    public static XdmSequence EvaluateXPath2(
        this XmlElementView element,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Context? context = null) =>
        XmlXPath2Expression.Compile(expression, namespaces, context?.Options).Evaluate(element, context);

    /// <summary>Selects all nodes matched by an XPath 2.0 expression relative to <paramref name="element"/>.</summary>
    public static IReadOnlyList<XmlXPathNode> SelectNodesXPath2(
        this XmlElementView element,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Context? context = null) =>
        element.EvaluateXPath2(expression, namespaces, context).AsNodes();

    /// <summary>Returns the first node matched by an XPath 2.0 expression relative to <paramref name="element"/>, or <see langword="null"/>.</summary>
    public static XmlXPathNode? SelectSingleNodeXPath2(
        this XmlElementView element,
        string expression,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Context? context = null)
    {
        IReadOnlyList<XmlXPathNode> nodes = element.SelectNodesXPath2(expression, namespaces, context);
        return nodes.Count > 0 ? nodes[0] : null;
    }
}
