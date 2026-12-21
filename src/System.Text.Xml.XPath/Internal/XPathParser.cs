using System.Collections.Frozen;
using System.Globalization;

namespace System.Text.Xml.XPath.Internal;

/// <summary>Recursive-descent W3C XPath 1.0 parser with strict AST depth enforcement and eager namespace resolution.</summary>
internal ref struct XPathParser
{
    private readonly string _source;
    private readonly FrozenDictionary<string, string> _namespaces;
    private readonly int _maxAstDepth;
    private XPathLexer _lexer;
    private XPathToken _current;
    private int _depth;

    private static readonly XPathStep s_descendantOrSelfAnyNode = new(
        XPathAxis.DescendantOrSelf,
        new XPathNodeTest(XPathNodeTestKind.AnyNode, string.Empty, string.Empty, null),
        []);

    public XPathParser(string source, FrozenDictionary<string, string> namespaces, int maxAstDepth)
    {
        _source = source;
        _namespaces = namespaces;
        _maxAstDepth = maxAstDepth;
        _lexer = new XPathLexer(source.AsSpan());
        _current = _lexer.NextToken();
        _depth = 0;
    }

    public XPathExpr ParseRoot()
    {
        XPathExpr expr = ParseOrExpr();
        if (_current.Kind != XPathTokenKind.EndOfInput)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidExpression,
                "STX_XPATH_UNEXPECTED_TOKEN",
                string.Create(CultureInfo.InvariantCulture, $"Unexpected token '{_current.GetString(_source)}' at position {_current.Position}."),
                _current.Position);
        }
        return expr;
    }

    private void EnterDepth()
    {
        _depth++;
        if (_depth > _maxAstDepth)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH_LIMIT_AST_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath expression exceeds maximum AST nesting depth of {_maxAstDepth}."),
                _current.Position);
        }
    }

    private void ExitDepth() => _depth--;

    private XPathToken Advance()
    {
        XPathToken prev = _current;
        _current = _lexer.NextToken();
        return prev;
    }

    private void Expect(XPathTokenKind kind, string description)
    {
        if (_current.Kind != kind)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidExpression,
                "STX_XPATH_EXPECTED_TOKEN",
                string.Create(CultureInfo.InvariantCulture, $"Expected {description} at position {_current.Position}."),
                _current.Position);
        }
        Advance();
    }

    private XPathExpr ParseOrExpr()
    {
        EnterDepth();
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParseAndExpr();
            while (_current.Kind == XPathTokenKind.Or)
            {
                EnterDepth();
                chainDepth++;
                Advance();
                XPathExpr right = ParseAndExpr();
                left = new XPathBinaryExpr(XPathBinaryOperator.Or, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth + 1; }
    }

    private XPathExpr ParseAndExpr()
    {
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParseEqualityExpr();
            while (_current.Kind == XPathTokenKind.And)
            {
                EnterDepth();
                chainDepth++;
                Advance();
                XPathExpr right = ParseEqualityExpr();
                left = new XPathBinaryExpr(XPathBinaryOperator.And, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth; }
    }

    private XPathExpr ParseEqualityExpr()
    {
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParseRelationalExpr();
            while (_current.Kind is XPathTokenKind.Equal or XPathTokenKind.NotEqual)
            {
                EnterDepth();
                chainDepth++;
                XPathBinaryOperator op = Advance().Kind == XPathTokenKind.Equal
                    ? XPathBinaryOperator.Equal
                    : XPathBinaryOperator.NotEqual;
                XPathExpr right = ParseRelationalExpr();
                left = new XPathBinaryExpr(op, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth; }
    }

    private XPathExpr ParseRelationalExpr()
    {
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParseAdditiveExpr();
            while (_current.Kind is XPathTokenKind.LessThan or XPathTokenKind.LessOrEqual or XPathTokenKind.GreaterThan or XPathTokenKind.GreaterOrEqual)
            {
                EnterDepth();
                chainDepth++;
                XPathBinaryOperator op = Advance().Kind switch
                {
                    XPathTokenKind.LessThan => XPathBinaryOperator.LessThan,
                    XPathTokenKind.LessOrEqual => XPathBinaryOperator.LessOrEqual,
                    XPathTokenKind.GreaterThan => XPathBinaryOperator.GreaterThan,
                    _ => XPathBinaryOperator.GreaterOrEqual,
                };
                XPathExpr right = ParseAdditiveExpr();
                left = new XPathBinaryExpr(op, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth; }
    }

    private XPathExpr ParseAdditiveExpr()
    {
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParseMultiplicativeExpr();
            while (_current.Kind is XPathTokenKind.Plus or XPathTokenKind.Minus)
            {
                EnterDepth();
                chainDepth++;
                XPathBinaryOperator op = Advance().Kind == XPathTokenKind.Plus
                    ? XPathBinaryOperator.Add
                    : XPathBinaryOperator.Subtract;
                XPathExpr right = ParseMultiplicativeExpr();
                left = new XPathBinaryExpr(op, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth; }
    }

    private XPathExpr ParseMultiplicativeExpr()
    {
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParseUnaryExpr();
            while (_current.Kind is XPathTokenKind.Multiply or XPathTokenKind.Div or XPathTokenKind.Mod)
            {
                EnterDepth();
                chainDepth++;
                XPathBinaryOperator op = Advance().Kind switch
                {
                    XPathTokenKind.Multiply => XPathBinaryOperator.Multiply,
                    XPathTokenKind.Div => XPathBinaryOperator.Divide,
                    _ => XPathBinaryOperator.Modulo,
                };
                XPathExpr right = ParseUnaryExpr();
                left = new XPathBinaryExpr(op, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth; }
    }

    private XPathExpr ParseUnaryExpr()
    {
        if (_current.Kind == XPathTokenKind.Minus)
        {
            EnterDepth();
            try
            {
                Advance();
                return new XPathNegateExpr(ParseUnaryExpr());
            }
            finally { ExitDepth(); }
        }
        return ParseUnionExpr();
    }

    private XPathExpr ParseUnionExpr()
    {
        int chainDepth = 0;
        try
        {
            XPathExpr left = ParsePathExpr();
            while (_current.Kind == XPathTokenKind.Pipe)
            {
                EnterDepth();
                chainDepth++;
                Advance();
                XPathExpr right = ParsePathExpr();
                left = new XPathBinaryExpr(XPathBinaryOperator.Union, left, right);
            }
            return left;
        }
        finally { _depth -= chainDepth; }
    }

    private XPathExpr ParsePathExpr()
    {
        if (IsPrimaryExprStart(_current.Kind))
        {
            XPathExpr primary = ParsePrimaryExpr();
            List<XPathExpr>? predicates = null;
            while (_current.Kind == XPathTokenKind.LeftBracket)
            {
                predicates ??= new List<XPathExpr>(2);
                predicates.Add(ParsePredicate());
            }

            List<XPathStep>? trailingSteps = null;
            if (_current.Kind is XPathTokenKind.Slash or XPathTokenKind.DoubleSlash)
            {
                trailingSteps = new List<XPathStep>(4);
                ParseTrailingSteps(trailingSteps);
            }

            if (predicates is null && trailingSteps is null)
                return primary;

            return new XPathFilterExpr(
                primary,
                predicates is not null ? predicates.ToArray() : [],
                trailingSteps?.ToArray());
        }

        return ParseLocationPath();
    }

    private static bool IsPrimaryExprStart(XPathTokenKind kind) =>
        kind is XPathTokenKind.Variable or XPathTokenKind.LeftParen or XPathTokenKind.Literal or XPathTokenKind.Number or XPathTokenKind.FunctionName;

    private XPathExpr ParsePrimaryExpr()
    {
        switch (_current.Kind)
        {
            case XPathTokenKind.Variable:
            {
                XPathToken tok = Advance();
                ReadOnlySpan<char> prefix = tok.GetPrefixSpan(_source);
                string ns = prefix.IsEmpty ? string.Empty : ResolvePrefix(prefix, tok.Position);
                return new XPathVariableExpr(ns, tok.GetLocalNameSpan(_source).ToString());
            }
            case XPathTokenKind.LeftParen:
            {
                Advance();
                XPathExpr inner = ParseOrExpr();
                Expect(XPathTokenKind.RightParen, "')'");
                return inner;
            }
            case XPathTokenKind.Literal:
                return new XPathLiteralExpr(Advance().GetString(_source));
            case XPathTokenKind.Number:
                return new XPathNumberExpr(Advance().NumberValue);
            case XPathTokenKind.FunctionName:
                return ParseFunctionCall();
            default:
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.InvalidExpression,
                    "STX_XPATH_EXPECTED_PRIMARY",
                    string.Create(CultureInfo.InvariantCulture, $"Expected primary expression at position {_current.Position}."),
                    _current.Position);
        }
    }

    private XPathFunctionCallExpr ParseFunctionCall()
    {
        EnterDepth();
        try
        {
            XPathToken nameTok = Advance();
            ReadOnlySpan<char> prefix = nameTok.GetPrefixSpan(_source);
            string ns = prefix.IsEmpty ? string.Empty : ResolvePrefix(prefix, nameTok.Position);
            string local = nameTok.GetLocalNameSpan(_source).ToString();
            Expect(XPathTokenKind.LeftParen, "'('");

            if (_current.Kind == XPathTokenKind.RightParen)
            {
                Advance();
                return new XPathFunctionCallExpr(ns, local, []);
            }

            var args = new List<XPathExpr>(4);
            while (true)
            {
                args.Add(ParseOrExpr());
                if (_current.Kind != XPathTokenKind.Comma)
                    break;
                Advance();
            }

            Expect(XPathTokenKind.RightParen, "')'");
            return new XPathFunctionCallExpr(ns, local, args.ToArray());
        }
        finally { ExitDepth(); }
    }

    private XPathLocationPathExpr ParseLocationPath()
    {
        var steps = new List<XPathStep>(4);
        bool isAbsolute = false;

        if (_current.Kind == XPathTokenKind.Slash)
        {
            isAbsolute = true;
            Advance();
            if (!IsStepStart(_current.Kind))
                return new XPathLocationPathExpr(isAbsolute: true, []);
            steps.Add(ParseStep());
        }
        else if (_current.Kind == XPathTokenKind.DoubleSlash)
        {
            isAbsolute = true;
            Advance();
            steps.Add(s_descendantOrSelfAnyNode);
            steps.Add(ParseStep());
        }
        else
        {
            steps.Add(ParseStep());
        }

        ParseTrailingSteps(steps);
        return new XPathLocationPathExpr(isAbsolute, steps.ToArray());
    }

    private void ParseTrailingSteps(List<XPathStep> steps)
    {
        while (_current.Kind is XPathTokenKind.Slash or XPathTokenKind.DoubleSlash)
        {
            bool isDouble = Advance().Kind == XPathTokenKind.DoubleSlash;
            if (isDouble)
                steps.Add(s_descendantOrSelfAnyNode);
            steps.Add(ParseStep());
        }
    }

    private static bool IsStepStart(XPathTokenKind kind) =>
        kind is XPathTokenKind.Dot or XPathTokenKind.DotDot or XPathTokenKind.At or XPathTokenKind.AxisName or XPathTokenKind.NameTest or XPathTokenKind.NodeType;

    private XPathStep ParseStep()
    {
        if (_current.Kind == XPathTokenKind.Dot)
        {
            Advance();
            return new XPathStep(
                XPathAxis.Self,
                new XPathNodeTest(XPathNodeTestKind.AnyNode, string.Empty, string.Empty, null),
                []);
        }

        if (_current.Kind == XPathTokenKind.DotDot)
        {
            Advance();
            return new XPathStep(
                XPathAxis.Parent,
                new XPathNodeTest(XPathNodeTestKind.AnyNode, string.Empty, string.Empty, null),
                []);
        }

        XPathAxis axis;
        if (_current.Kind == XPathTokenKind.At)
        {
            Advance();
            axis = XPathAxis.Attribute;
        }
        else if (_current.Kind == XPathTokenKind.AxisName)
        {
            XPathToken axisTok = Advance();
            axis = ParseAxisName(axisTok.GetSpan(_source), axisTok.Position);
            Expect(XPathTokenKind.DoubleColon, "'::'");
        }
        else
        {
            axis = XPathAxis.Child;
        }

        XPathNodeTest nodeTest = ParseNodeTest(axis);

        List<XPathExpr>? predicates = null;
        while (_current.Kind == XPathTokenKind.LeftBracket)
        {
            predicates ??= new List<XPathExpr>(2);
            predicates.Add(ParsePredicate());
        }

        return new XPathStep(axis, nodeTest, predicates is not null ? predicates.ToArray() : []);
    }

    private XPathNodeTest ParseNodeTest(XPathAxis axis)
    {
        if (_current.Kind == XPathTokenKind.NodeType)
        {
            XPathToken typeTok = Advance();
            ReadOnlySpan<char> name = typeTok.GetSpan(_source);
            Expect(XPathTokenKind.LeftParen, "'('");

            if (name is "node")
            {
                Expect(XPathTokenKind.RightParen, "')'");
                return new XPathNodeTest(XPathNodeTestKind.AnyNode, string.Empty, string.Empty, null);
            }
            if (name is "text")
            {
                Expect(XPathTokenKind.RightParen, "')'");
                return new XPathNodeTest(XPathNodeTestKind.Text, string.Empty, string.Empty, null);
            }
            if (name is "comment")
            {
                Expect(XPathTokenKind.RightParen, "')'");
                return new XPathNodeTest(XPathNodeTestKind.Comment, string.Empty, string.Empty, null);
            }
            if (name is "processing-instruction")
            {
                string? target = null;
                if (_current.Kind == XPathTokenKind.Literal)
                    target = Advance().GetString(_source);
                Expect(XPathTokenKind.RightParen, "')'");
                return new XPathNodeTest(XPathNodeTestKind.ProcessingInstruction, string.Empty, string.Empty, target);
            }
        }

        if (_current.Kind == XPathTokenKind.NameTest)
        {
            XPathToken nameTok = Advance();
            ReadOnlySpan<char> span = nameTok.GetSpan(_source);
            if (span is "*")
                return new XPathNodeTest(XPathNodeTestKind.PrincipalWildcard, string.Empty, string.Empty, null);

            if (nameTok.ColonOffset >= 0)
            {
                ReadOnlySpan<char> prefix = nameTok.GetPrefixSpan(_source);
                ReadOnlySpan<char> localSpan = nameTok.GetLocalNameSpan(_source);
                string ns = ResolvePrefix(prefix, nameTok.Position);
                if (localSpan is "*")
                    return new XPathNodeTest(XPathNodeTestKind.NamespaceWildcard, ns, string.Empty, null);
                return new XPathNodeTest(XPathNodeTestKind.ExpandedName, ns, localSpan.ToString(), null);
            }

            // Unprefixed NameTest: XPath 1.0 §2.3 never applies a default namespace; namespace URI is always "".
            _ = axis;
            return new XPathNodeTest(XPathNodeTestKind.ExpandedName, string.Empty, nameTok.GetString(_source), null);
        }

        throw XmlXPathException.Create(
            XmlXPathFailureKind.InvalidExpression,
            "STX_XPATH_EXPECTED_NODETEST",
            string.Create(CultureInfo.InvariantCulture, $"Expected node test at position {_current.Position}."),
            _current.Position);
    }

    private XPathExpr ParsePredicate()
    {
        Expect(XPathTokenKind.LeftBracket, "'['");
        XPathExpr expr = ParseOrExpr();
        Expect(XPathTokenKind.RightBracket, "']'");
        return expr;
    }

    private readonly string ResolvePrefix(ReadOnlySpan<char> prefix, int position)
    {
        if (prefix is "xml")
            return XmlNamespaceContext.XmlNamespaceUri;
        if (_namespaces.Count > 0 && _namespaces.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(prefix, out string? uri))
            return uri;
        throw XmlXPathException.Create(
            XmlXPathFailureKind.UnknownNamespacePrefix,
            "STX_XPATH_UNKNOWN_PREFIX",
            $"Namespace prefix '{prefix}' is not bound in the XPath namespace context.",
            position);
    }

    private static XPathAxis ParseAxisName(ReadOnlySpan<char> name, int position) => name switch
    {
        "child" => XPathAxis.Child,
        "descendant" => XPathAxis.Descendant,
        "parent" => XPathAxis.Parent,
        "ancestor" => XPathAxis.Ancestor,
        "following-sibling" => XPathAxis.FollowingSibling,
        "preceding-sibling" => XPathAxis.PrecedingSibling,
        "following" => XPathAxis.Following,
        "preceding" => XPathAxis.Preceding,
        "attribute" => XPathAxis.Attribute,
        "namespace" => XPathAxis.Namespace,
        "self" => XPathAxis.Self,
        "descendant-or-self" => XPathAxis.DescendantOrSelf,
        "ancestor-or-self" => XPathAxis.AncestorOrSelf,
        _ => throw XmlXPathException.Create(
            XmlXPathFailureKind.InvalidExpression,
            "STX_XPATH_UNKNOWN_AXIS",
            string.Create(CultureInfo.InvariantCulture, $"Unknown XPath axis '{name}' at position {position}."),
            position),
    };
}
