using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace CoreXml.XPath;

/// <summary>Bounded resource quotas controlling XPath 1.0 compilation and evaluation.</summary>
public sealed record XmlXPathOptions
{
    private readonly int _maxExpressionLength = 8_192;
    private readonly int _maxAstDepth = 64;
    private readonly int _maxEvaluationDepth = 64;
    private readonly int _maxEvaluationSteps = 100_000;
    private readonly int _maxResultNodes = 65_536;
    private readonly int _maxStringLength = 1_048_576;
    private readonly long _maxTotalStringChars = 16L * 1024 * 1024;

    /// <summary>Gets the default bounded XPath 1.0 options.</summary>
    public static XmlXPathOptions Default { get; } = new();

    /// <summary>Gets or initializes the maximum permitted XPath expression length in UTF-16 characters (default 8,192).</summary>
    public int MaxExpressionLength
    {
        get => _maxExpressionLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxExpressionLength = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted expression AST nesting depth (default 64).</summary>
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

    /// <summary>Gets or initializes the maximum permitted evaluation steps per evaluation (default 100,000).</summary>
    public int MaxEvaluationSteps
    {
        get => _maxEvaluationSteps;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxEvaluationSteps = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted number of nodes in any intermediate or final node-set (default 65,536).</summary>
    public int MaxResultNodes
    {
        get => _maxResultNodes;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxResultNodes = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted length of any single string materialized during XPath evaluation in UTF-16 characters (default 1,048,576).</summary>
    public int MaxStringLength
    {
        get => _maxStringLength;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxStringLength = value;
        }
    }

    /// <summary>Gets or initializes the maximum permitted cumulative UTF-16 characters materialized across an evaluation or shared <see cref="XmlXPathExecutionBudget"/> (default 16,777,216).</summary>
    public long MaxTotalStringChars
    {
        get => _maxTotalStringChars;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxTotalStringChars = value;
        }
    }
}

/// <summary>Immutable-friendly namespace prefix mapping used to resolve QNames during XPath 1.0 compilation.</summary>
public sealed class XmlNamespaceContext
{
    internal static string XmlNamespaceUri => XmlNamespace.Xml.NamespaceName;
    internal static string XmlnsNamespaceUri => XmlNamespace.Xmlns.NamespaceName;

    private readonly Dictionary<string, string> _bindings;

    /// <summary>Gets an empty namespace context (only the built-in <c>xml</c> prefix is bound).</summary>
    public static XmlNamespaceContext Empty { get; } = new(readOnly: true);

    private readonly bool _readOnly;

    /// <summary>Initializes a new mutable namespace context.</summary>
    public XmlNamespaceContext()
        : this(readOnly: false)
    {
    }

    private XmlNamespaceContext(bool readOnly)
    {
        _bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        _readOnly = readOnly;
    }

    /// <summary>Initializes a new namespace context populated from existing prefix-to-URI pairs.</summary>
    public XmlNamespaceContext(IEnumerable<KeyValuePair<string, string>> bindings)
        : this(readOnly: false)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        foreach (KeyValuePair<string, string> kvp in bindings)
            AddNamespace(kvp.Key, kvp.Value);
    }

    /// <summary>Gets the explicitly registered prefix-to-URI bindings (excluding the implicit <c>xml</c> prefix).</summary>
    public IReadOnlyDictionary<string, string> Bindings => _readOnly ? ImmutableDictionary<string, string>.Empty : _bindings;

    /// <summary>Registers or replaces a namespace prefix binding. Returns this context for fluent chaining.</summary>
    public XmlNamespaceContext AddNamespace(string prefix, string namespaceUri)
    {
        if (_readOnly)
            throw new InvalidOperationException("Cannot modify XmlNamespaceContext.Empty.");
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(namespaceUri);

        if (string.Equals(prefix, "xmlns", StringComparison.Ordinal))
            throw new ArgumentException("The 'xmlns' prefix is reserved and cannot be bound.", nameof(prefix));
        if (string.Equals(namespaceUri, XmlnsNamespaceUri, StringComparison.Ordinal))
            throw new ArgumentException("The XMLNS namespace URI cannot be bound to a prefix.", nameof(namespaceUri));
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            if (!string.Equals(namespaceUri, XmlNamespaceUri, StringComparison.Ordinal))
                throw new ArgumentException("The 'xml' prefix may only be bound to 'http://www.w3.org/XML/1998/namespace'.", nameof(namespaceUri));
            return this;
        }
        if (string.Equals(namespaceUri, XmlNamespaceUri, StringComparison.Ordinal))
            throw new ArgumentException("Only the 'xml' prefix may be bound to the XML namespace URI.", nameof(namespaceUri));
        if (!XmlName.IsValidNCName(prefix))
            throw new ArgumentException($"Prefix '{prefix}' is not a valid XML NCName.", nameof(prefix));

        _bindings[prefix] = namespaceUri;
        return this;
    }

    /// <summary>Attempts to resolve a namespace prefix (including the built-in <c>xml</c> prefix).</summary>
    public bool TryLookupNamespace(string prefix, [NotNullWhen(true)] out string? namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
        {
            namespaceUri = XmlNamespaceUri;
            return true;
        }
        return _bindings.TryGetValue(prefix, out namespaceUri);
    }

    internal FrozenDictionary<string, string> Snapshot() =>
        _bindings.Count == 0
            ? FrozenDictionary<string, string>.Empty
            : _bindings.ToFrozenDictionary(StringComparer.Ordinal);
}

/// <summary>Resolves XPath variable references (<c>$name</c> or <c>$prefix:name</c>) during evaluation.</summary>
public interface IXmlXPathVariableResolver
{
    /// <summary>Attempts to resolve a variable by expanded name.</summary>
    bool TryResolveVariable(string namespaceUri, string localName, out XmlXPathValue value);
}

/// <summary>Resolves custom extension functions (such as XMLDSig <c>here()</c>) during XPath evaluation.</summary>
public interface IXmlXPathFunctionResolver
{
    /// <summary>Attempts to invoke a custom XPath function by expanded name.</summary>
    bool TryInvokeFunction(
        string namespaceUri,
        string localName,
        IReadOnlyList<XmlXPathValue> arguments,
        XmlXPathNode contextNode,
        out XmlXPathValue result);
}

/// <summary>Shared mutable step counter enforcing aggregate XPath step limits across multiple evaluations.</summary>
public sealed class XmlXPathExecutionBudget
{
    private long _stepsEvaluated;
    private long _stringCharsAllocated;

    /// <summary>Gets the maximum permitted aggregate steps.</summary>
    public long MaxSteps { get; }

    /// <summary>Gets the total steps charged so far.</summary>
    public long StepsEvaluated => Volatile.Read(ref _stepsEvaluated);

    /// <summary>Initializes a new execution budget with the specified maximum step count.</summary>
    public XmlXPathExecutionBudget(long maxSteps)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSteps);
        MaxSteps = maxSteps;
    }

    /// <summary>Charges <paramref name="steps"/> against the budget, throwing <see cref="XmlXPathException"/> if exceeded.</summary>
    public void Charge(long steps, CancellationToken cancellationToken = default)
    {
        if (steps <= 0)
            return;

        long total = Interlocked.Add(ref _stepsEvaluated, steps);
        if (total > MaxSteps)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH_LIMIT_STEPS",
                string.Create(CultureInfo.InvariantCulture, $"XPath evaluation exceeded the maximum step budget of {MaxSteps}."));
        }

        if ((total & 0xFF) == 0)
            cancellationToken.ThrowIfCancellationRequested();
    }

    internal void EnsureRemainingStringChars(long chars, long maxTotalStringChars)
    {
        if (chars <= 0)
            return;

        long current = Volatile.Read(ref _stringCharsAllocated);
        if (chars > maxTotalStringChars - current)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH_LIMIT_STRING_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath evaluation exceeded the maximum cumulative string character limit of {maxTotalStringChars}."));
        }
    }

    internal void ChargeStringChars(long chars, long maxTotalStringChars)
    {
        if (chars <= 0)
            return;

        while (true)
        {
            long current = Volatile.Read(ref _stringCharsAllocated);
            if (chars > maxTotalStringChars - current)
            {
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"XPath evaluation exceeded the maximum cumulative string character limit of {maxTotalStringChars}."));
            }

            if (Interlocked.CompareExchange(ref _stringCharsAllocated, current + chars, current) == current)
                return;
        }
    }
}

/// <summary>Runtime evaluation context providing quotas, variables, extension functions, <c>current()</c> override, and cancellation.</summary>
public sealed class XmlXPathContext
{
    private readonly XmlXPathContext? _parent;
    private Dictionary<(string NamespaceUri, string LocalName), XmlXPathValue>? _variables;
    private Dictionary<(string NamespaceUri, string LocalName), Func<IReadOnlyList<XmlXPathValue>, XmlXPathNode, XmlXPathValue>>? _functions;

    /// <summary>Gets a default evaluation context with default quotas and no custom variables or functions.</summary>
    public static XmlXPathContext Default { get; } = new();

    /// <summary>Gets or initializes the XPath resource quotas.</summary>
    public XmlXPathOptions Options { get; init; } = XmlXPathOptions.Default;

    /// <summary>Gets or initializes an optional external variable resolver checked after local/parent variable bindings.</summary>
    public IXmlXPathVariableResolver? VariableResolver { get; init; }

    /// <summary>Gets or initializes an optional external function resolver checked after local/parent function bindings.</summary>
    public IXmlXPathFunctionResolver? FunctionResolver { get; init; }

    /// <summary>Gets or initializes an optional shared aggregate step budget across multiple evaluations.</summary>
    public XmlXPathExecutionBudget? Budget { get; init; }

    /// <summary>Gets or initializes an optional explicit <c>current()</c> node override (when omitted, <c>current()</c> returns the outermost evaluation context node).</summary>
    public XmlXPathNode? CurrentNode { get; init; }

    /// <summary>Gets or initializes the cancellation token checked during evaluation.</summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>Initializes a new XPath evaluation context.</summary>
    public XmlXPathContext()
    {
    }

    private XmlXPathContext(XmlXPathContext parent)
    {
        _parent = parent;
        Options = parent.Options;
        VariableResolver = parent.VariableResolver;
        FunctionResolver = parent.FunctionResolver;
        Budget = parent.Budget;
        CurrentNode = parent.CurrentNode;
        CancellationToken = parent.CancellationToken;
    }

    /// <summary>Creates a child context that inherits options, budget, cancellation, variables, and functions without copying dictionaries.</summary>
    public XmlXPathContext CreateChildScope(XmlXPathNode? currentNode = null) =>
        new(this)
        {
            CurrentNode = currentNode ?? CurrentNode,
        };

    /// <summary>Binds a variable in this context scope (unqualified or namespace-qualified).</summary>
    public XmlXPathContext SetVariable(string localName, XmlXPathValue value, string namespaceUri = "")
    {
        if (ReferenceEquals(this, Default))
            throw new InvalidOperationException("Cannot mutate XmlXPathContext.Default.");
        ArgumentException.ThrowIfNullOrWhiteSpace(localName);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        (_variables ??= new Dictionary<(string, string), XmlXPathValue>())[((namespaceUri, localName))] = value;
        return this;
    }

    /// <summary>Binds a custom extension function in this context scope.</summary>
    public XmlXPathContext SetFunction(
        string localName,
        Func<IReadOnlyList<XmlXPathValue>, XmlXPathNode, XmlXPathValue> handler,
        string namespaceUri = "")
    {
        if (ReferenceEquals(this, Default))
            throw new InvalidOperationException("Cannot mutate XmlXPathContext.Default.");
        ArgumentException.ThrowIfNullOrWhiteSpace(localName);
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        (_functions ??= new Dictionary<(string, string), Func<IReadOnlyList<XmlXPathValue>, XmlXPathNode, XmlXPathValue>>())[((namespaceUri, localName))] = handler;
        return this;
    }

    internal bool TryResolveVariable(string namespaceUri, string localName, out XmlXPathValue value)
    {
        for (XmlXPathContext? cur = this; cur is not null; cur = cur._parent)
        {
            if (cur._variables is not null && cur._variables.TryGetValue((namespaceUri, localName), out value))
                return true;
        }
        if (VariableResolver is not null && VariableResolver.TryResolveVariable(namespaceUri, localName, out value))
            return true;
        value = default;
        return false;
    }

    internal bool TryInvokeFunction(
        string namespaceUri,
        string localName,
        IReadOnlyList<XmlXPathValue> arguments,
        XmlXPathNode contextNode,
        out XmlXPathValue result)
    {
        for (XmlXPathContext? cur = this; cur is not null; cur = cur._parent)
        {
            if (cur._functions is not null && cur._functions.TryGetValue((namespaceUri, localName), out var fn))
            {
                result = fn(arguments, contextNode);
                return true;
            }
        }
        if (FunctionResolver is not null && FunctionResolver.TryInvokeFunction(namespaceUri, localName, arguments, contextNode, out result))
            return true;
        result = default;
        return false;
    }
}
