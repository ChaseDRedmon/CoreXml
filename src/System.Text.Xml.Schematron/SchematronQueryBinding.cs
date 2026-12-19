using System.Text.Xml.XPath;

namespace System.Text.Xml.Schematron;

/// <summary>
/// Execution scope passed to compiled expressions during non-XPath-1.0 ISO Schematron validation.
/// </summary>
public interface ISchematronQueryScope
{
    /// <summary>Gets the explicit <c>current()</c> node override for this scope, if any.</summary>
    XmlXPathNode? CurrentNode { get; }

    /// <summary>Gets the shared step budget across the validation run, if any.</summary>
    XmlXPathExecutionBudget? Budget { get; }

    /// <summary>Gets the cancellation token observed during evaluation.</summary>
    CancellationToken CancellationToken { get; }

    /// <summary>Creates a nested child scope inheriting variables, budget, and options.</summary>
    ISchematronQueryScope CreateChildScope(XmlXPathNode? currentNode = null);

    /// <summary>Binds a variable in this scope.</summary>
    void SetVariable(string localName, object? value, string namespaceUri = "");

    /// <summary>Attempts to resolve a variable visible from this scope or any ancestor scope.</summary>
    bool TryGetVariable(string namespaceUri, string localName, out object? value);
}

/// <summary>
/// Compiled expression produced by an <see cref="ISchematronQueryBinding"/>.
/// </summary>
public interface ISchematronCompiledExpression
{
    /// <summary>Evaluates the expression relative to <paramref name="contextNode"/> and returns matching nodes.</summary>
    IReadOnlyList<XmlXPathNode> EvaluateNodeSet(XmlXPathNode contextNode, ISchematronQueryScope scope);

    /// <summary>Evaluates the expression relative to <paramref name="contextNode"/> and returns its effective boolean value.</summary>
    bool EvaluateBoolean(XmlXPathNode contextNode, ISchematronQueryScope scope);

    /// <summary>Evaluates the expression relative to <paramref name="contextNode"/> and returns its string representation.</summary>
    string EvaluateString(XmlXPathNode contextNode, ISchematronQueryScope scope);

    /// <summary>Evaluates a <c>&lt;let&gt;</c> variable expression relative to <paramref name="contextNode"/>.</summary>
    object? EvaluateVariable(XmlXPathNode contextNode, ISchematronQueryScope scope);
}

/// <summary>
/// Extensibility contract allowing callers to bind alternative ISO Schematron query languages
/// (such as <c>xpath2</c> or <c>xpath3</c>) without coupling <c>System.Text.Xml.Schematron</c>
/// to a specific engine package.
/// </summary>
public interface ISchematronQueryBinding
{
    /// <summary>Returns <see langword="true"/> if this binding handles the specified Schematron <c>@queryBinding</c> token.</summary>
    bool SupportsQueryBinding(string queryBinding);

    /// <summary>Compiles a Schematron expression at the specified schema <paramref name="site"/>.</summary>
    ISchematronCompiledExpression Compile(string expression, XmlNamespaceContext namespaces, XmlXPathOptions options, string site);

    /// <summary>Compiles a Schematron <c>rule/@context</c> match pattern evaluated from the document root.</summary>
    ISchematronCompiledExpression CompileContextPattern(string contextPattern, XmlNamespaceContext namespaces, XmlXPathOptions options);

    /// <summary>Creates the root evaluation scope for a single Schematron validation run.</summary>
    ISchematronQueryScope CreateRootScope(XmlXPathDocument document, SchematronValidationOptions options, XmlXPathExecutionBudget budget);
}
