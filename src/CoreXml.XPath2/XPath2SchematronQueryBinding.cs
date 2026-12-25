using System.Globalization;
using System.Text;
using CoreXml.Schematron;
using CoreXml.XPath;
using CoreXml.XPath2.Internal;

namespace CoreXml.XPath2;

/// <summary>
/// ISO Schematron query-binding provider backed by <see cref="XmlXPath2Expression"/>.
/// Supports <c>xpath2</c>, <c>xpath2.0</c>, <c>xpath3</c>, <c>xpath3.0</c>, and <c>xpath3.1</c> (case-insensitive).
/// Always declines <c>xslt2</c> and <c>xslt3</c>.
/// </summary>
public sealed class XPath2SchematronQueryBinding : ISchematronQueryBinding
{
    private readonly XmlXPath2Options _options;
    private readonly IXmlXPath2DocumentResolver? _documentResolver;

    /// <summary>Initializes a new <see cref="XPath2SchematronQueryBinding"/>.</summary>
    public XPath2SchematronQueryBinding(
        XmlXPath2Options? options = null,
        IXmlXPath2DocumentResolver? documentResolver = null)
    {
        _options = options ?? XmlXPath2Options.Default;
        _documentResolver = documentResolver;
    }

    /// <inheritdoc />
    public bool SupportsQueryBinding(string queryBinding)
    {
        if (string.IsNullOrWhiteSpace(queryBinding))
            return false;
        string trimmed = queryBinding.Trim();
        return string.Equals(trimmed, "xpath2", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "xpath2.0", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "xpath3", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "xpath3.0", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "xpath3.1", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public ISchematronCompiledExpression Compile(
        string expression,
        XmlNamespaceContext namespaces,
        XmlXPathOptions options,
        string site)
    {
        XmlXPath2Options effective = MergeCompilationOptions(_options, options);
        XmlXPath2Expression compiled = XmlXPath2Expression.Compile(expression, namespaces, effective);
        return new CompiledBindingExpression(compiled);
    }

    /// <inheritdoc />
    public ISchematronCompiledExpression CompileContextPattern(
        string contextPattern,
        XmlNamespaceContext namespaces,
        XmlXPathOptions options)
    {
        string rewritten = RewriteXPath2MatchPattern(contextPattern);
        XmlXPath2Options effective = MergeCompilationOptions(_options, options);
        XmlXPath2Expression compiled = XmlXPath2Expression.Compile(rewritten, namespaces, effective);
        return new CompiledBindingExpression(compiled);
    }

    /// <inheritdoc />
    public ISchematronQueryScope CreateRootScope(
        XmlXPathDocument document,
        SchematronValidationOptions options,
        XmlXPathExecutionBudget budget)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(budget);

        XmlXPath2Options effective = ReferenceEquals(options.XPathOptions, XmlXPathOptions.Default)
            ? _options
            : _options with
            {
                MaxStringLength = Math.Min(_options.MaxStringLength, options.XPathOptions.MaxStringLength),
                MaxTotalStringChars = Math.Min(_options.MaxTotalStringChars, options.XPathOptions.MaxTotalStringChars),
            };

        var rootCtx = new XmlXPath2Context
        {
            Options = effective,
            DocumentResolver = _documentResolver,
            Budget = budget,
            CancellationToken = options.CancellationToken,
            SharedStringBudget = new XPath2StringBudget(),
        };
        return new XPath2QueryScope(rootCtx);
    }

    private static XmlXPath2Options MergeCompilationOptions(XmlXPath2Options baseOpts, XmlXPathOptions xpathOpts)
    {
        if (xpathOpts is null || ReferenceEquals(xpathOpts, XmlXPathOptions.Default))
            return baseOpts;

        return baseOpts with
        {
            MaxExpressionLength = Math.Min(baseOpts.MaxExpressionLength, xpathOpts.MaxExpressionLength),
            MaxAstDepth = Math.Min(baseOpts.MaxAstDepth, xpathOpts.MaxAstDepth),
            MaxEvaluationDepth = Math.Min(baseOpts.MaxEvaluationDepth, xpathOpts.MaxEvaluationDepth),
            MaxSequenceLength = Math.Min(baseOpts.MaxSequenceLength, xpathOpts.MaxResultNodes),
            MaxStringLength = Math.Min(baseOpts.MaxStringLength, xpathOpts.MaxStringLength),
            MaxTotalStringChars = Math.Min(baseOpts.MaxTotalStringChars, xpathOpts.MaxTotalStringChars),
        };
    }

    internal static string RewriteXPath2MatchPattern(string pattern)
    {
        List<string> branches = SplitTopLevelUnion(pattern);
        if (branches.Count == 1)
            return RewriteSingleBranch(branches[0]);

        var sb = new StringBuilder(pattern.Length + branches.Count * 28);
        for (int i = 0; i < branches.Count; i++)
        {
            if (i > 0) sb.Append(" | ");
            sb.Append(RewriteSingleBranch(branches[i]));
        }
        return sb.ToString();
    }

    private static string RewriteSingleBranch(string rawBranch)
    {
        string b = rawBranch.Trim();
        if (b.Length == 0)
            throw new SchematronException("CXML_SCH_INVALID_CONTEXT", "Empty union branch in Schematron rule @context.");
        if (string.Equals(b, "/", StringComparison.Ordinal))
            return "/";
        if (b[0] == '/')
            return b;
        if (b.StartsWith("id(", StringComparison.Ordinal) || b.StartsWith("root(", StringComparison.Ordinal))
            return b;
        if (CanRewriteFirstStepAsDescendant(b, out string stripped))
            return "/descendant::" + stripped;
        return "/descendant-or-self::node()/" + b;
    }

    private static bool CanRewriteFirstStepAsDescendant(string branch, out string stripped)
    {
        ReadOnlySpan<char> span = branch.AsSpan();
        if (span.StartsWith("child::", StringComparison.Ordinal))
            span = span[7..];

        if (span.IsEmpty || span[0] is '@' or '.' or '[' or '(')
        {
            stripped = string.Empty;
            return false;
        }

        char quote = '\0';
        bool inBraces = false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (inBraces)
            {
                if (c == '}') inBraces = false;
                continue;
            }
            if (c is '\'' or '"')
                quote = c;
            else if (c == '{')
                inBraces = true;
            else if (c == '[')
            {
                stripped = string.Empty;
                return false;
            }
            else if (c == ':' && i + 1 < span.Length && span[i + 1] == ':')
            {
                stripped = string.Empty;
                return false;
            }
            else if (c == '/')
                break;
        }

        stripped = span.Length == branch.Length ? branch : span.ToString();
        return true;
    }

    private static List<string> SplitTopLevelUnion(string pattern)
    {
        var result = new List<string>(2);
        int depthParen = 0;
        int depthBracket = 0;
        int commentDepth = 0;
        bool inBraces = false;
        char quote = '\0';
        int start = 0;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (commentDepth > 0)
            {
                if (c == '(' && i + 1 < pattern.Length && pattern[i + 1] == ':')
                {
                    commentDepth++;
                    i++;
                }
                else if (c == ':' && i + 1 < pattern.Length && pattern[i + 1] == ')')
                {
                    commentDepth--;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (inBraces)
            {
                if (c == '}') inBraces = false;
                continue;
            }
            if (c == '(' && i + 1 < pattern.Length && pattern[i + 1] == ':')
            {
                commentDepth = 1;
                i++;
            }
            else if (c is '\'' or '"')
                quote = c;
            else if (c == '{')
                inBraces = true;
            else if (c == '(') depthParen++;
            else if (c == ')') depthParen--;
            else if (c == '[') depthBracket++;
            else if (c == ']') depthBracket--;
            else if (depthParen == 0 && depthBracket == 0)
            {
                if (c == '|')
                {
                    result.Add(pattern.Substring(start, i - start));
                    start = i + 1;
                }
                else if (c == 'u' &&
                    pattern.AsSpan(i).StartsWith("union", StringComparison.Ordinal) &&
                    (i == 0 || !IsNameChar(pattern[i - 1])) &&
                    (i + 5 == pattern.Length || !IsNameChar(pattern[i + 5])))
                {
                    result.Add(pattern.Substring(start, i - start));
                    i += 4;
                    start = i + 1;
                }
            }
        }
        result.Add(pattern[start..]);
        return result;
    }

    private static bool IsNameChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':';

    private sealed class XPath2QueryScope(XmlXPath2Context context) : ISchematronQueryScope
    {
        public XmlXPath2Context Context { get; } = context;
        public XmlXPathNode? CurrentNode => Context.CurrentNode;
        public XmlXPathExecutionBudget? Budget => Context.Budget;
        public CancellationToken CancellationToken => Context.CancellationToken;

        public ISchematronQueryScope CreateChildScope(XmlXPathNode? currentNode = null) =>
            new XPath2QueryScope(Context.CreateChildScope(currentNode));

        public void SetVariable(string localName, object? value, string namespaceUri = "")
        {
            XdmSequence seq = ConvertToSequence(value);
            Context.SetVariable(localName, seq, namespaceUri);
        }

        public bool TryGetVariable(string namespaceUri, string localName, out object? value)
        {
            if (Context.TryResolveVariable(namespaceUri, localName, out XdmSequence seq))
            {
                value = seq;
                return true;
            }
            value = null;
            return false;
        }

        private static XdmSequence ConvertToSequence(object? value) => value switch
        {
            null => XdmSequence.Empty,
            XdmSequence seq => seq,
            XdmItem item => XdmSequence.Singleton(item),
            XmlXPathNode node => XdmSequence.Singleton(XdmItem.FromNode(node)),
            string s => XdmSequence.Singleton(XdmItem.FromString(s)),
            bool b => XdmSequence.Singleton(XdmItem.FromBoolean(b)),
            decimal d => XdmSequence.Singleton(XdmItem.FromDecimal(d)),
            long l => XdmSequence.Singleton(XdmItem.FromInteger(l)),
            int i => XdmSequence.Singleton(XdmItem.FromInteger(i)),
            double dbl => XdmSequence.Singleton(XdmItem.FromDouble(dbl)),
            float f => XdmSequence.Singleton(XdmItem.FromFloat(f)),
            _ => throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", $"Unsupported Schematron variable value type '{value.GetType().Name}'."),
        };
    }

    private sealed class CompiledBindingExpression(XmlXPath2Expression expression) : ISchematronCompiledExpression
    {
        public IReadOnlyList<XmlXPathNode> EvaluateNodeSet(XmlXPathNode contextNode, ISchematronQueryScope scope) =>
            expression.EvaluateNodes(contextNode, ((XPath2QueryScope)scope).Context);

        public bool EvaluateBoolean(XmlXPathNode contextNode, ISchematronQueryScope scope) =>
            expression.EvaluateBoolean(contextNode, ((XPath2QueryScope)scope).Context);

        // ISO Schematron with XPath 2.0/3.0 uses XSLT 2.0 value-of semantics: space-separated string values.
        public string EvaluateString(XmlXPathNode contextNode, ISchematronQueryScope scope)
        {
            XmlXPath2Context ctx = ((XPath2QueryScope)scope).Context;
            XdmSequence seq = expression.Evaluate(contextNode, ctx);
            if (seq.Count == 0) return string.Empty;
            int maxLen = ctx.Options.MaxStringLength;
            long maxTotal = ctx.Options.MaxTotalStringChars;
            if (seq.Count == 1)
            {
                string single = seq[0].StringValue;
                if (single.Length > maxLen)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.LimitExceeded,
                        "CXML_XPATH2_LIMIT_STRING_LENGTH",
                        string.Create(CultureInfo.InvariantCulture, $"Schematron value-of string exceeded maximum length of {maxLen}."));
                }
                if (seq[0].IsNode)
                {
                    if (ctx.SharedStringBudget is not null)
                    {
                        ctx.SharedStringBudget.CheckAndCharge(single.Length, maxTotal);
                    }
                    else if (single.Length > maxTotal)
                    {
                        throw new XmlXPathException(
                            XmlXPathFailureKind.LimitExceeded,
                            "CXML_XPATH2_LIMIT_STRING_LENGTH",
                            string.Create(CultureInfo.InvariantCulture, $"Schematron value-of string exceeded maximum total characters ({maxTotal})."));
                    }
                }
                return single;
            }

            var sb = new StringBuilder(Math.Min(seq.Count * 8, 1024));
            for (int i = 0; i < seq.Count; i++)
            {
                ctx.CancellationToken.ThrowIfCancellationRequested();
                string part = seq[i].StringValue;
                long add = (i > 0 ? 1L : 0L) + part.Length;
                if (sb.Length + add > maxLen)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.LimitExceeded,
                        "CXML_XPATH2_LIMIT_STRING_LENGTH",
                        string.Create(CultureInfo.InvariantCulture, $"Schematron value-of string exceeded maximum length of {maxLen}."));
                }
                ctx.SharedStringBudget?.CheckAndCharge(add, maxTotal);
                if (i > 0) sb.Append(' ');
                sb.Append(part);
            }
            return sb.ToString();
        }

        public object EvaluateVariable(XmlXPathNode contextNode, ISchematronQueryScope scope) =>
            expression.Evaluate(contextNode, ((XPath2QueryScope)scope).Context);
    }
}

/// <summary>Extension methods enabling ISO Schematron <c>xpath2</c>/<c>xpath3</c> query binding.</summary>
public static class SchematronXPath2Extensions
{
    /// <summary>Configures <paramref name="options"/> to use <see cref="XPath2SchematronQueryBinding"/> for <c>xpath2</c>/<c>xpath3</c> schemas.</summary>
    public static SchematronCompilationOptions UseXPath2(
        this SchematronCompilationOptions options,
        XmlXPath2Options? xpath2Options = null,
        IXmlXPath2DocumentResolver? documentResolver = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.QueryBinding = new XPath2SchematronQueryBinding(xpath2Options, documentResolver);
        return options;
    }
}
