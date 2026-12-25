using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using CoreXml.XPath;

namespace CoreXml.XPath2.Internal;

internal ref struct XPath2Parser
{
    private readonly string _source;
    private Span<XPath2Token> _tokens;
    private XPath2Token[]? _rentedTokens;
    private int _tokenCount;
    private readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _nsLookup;
    private readonly bool _hasNsLookup;
    private readonly int _maxDepth;
    private readonly bool _enableXPath3;
    private int _pos;
    private int _depth;

    internal XPath2Parser(
        string expression,
        FrozenDictionary<string, string> namespaces,
        int maxDepth,
        bool enableXPath3,
        Span<XPath2Token> initialBuffer)
    {
        _source = expression;
        _tokens = initialBuffer;
        _rentedTokens = null;
        _tokenCount = 0;
        _hasNsLookup = namespaces.Count > 0 && namespaces.TryGetAlternateLookup(out _nsLookup);
        _maxDepth = maxDepth;
        _enableXPath3 = enableXPath3;
        _pos = 0;
        _depth = 0;

        try
        {
            var lexer = new XPath2Lexer(expression);
            while (true)
            {
                XPath2Token tok = lexer.NextToken();
                if (_tokenCount == _tokens.Length)
                    GrowTokens();
                _tokens[_tokenCount++] = tok;
                if (tok.Kind == XPath2TokenKind.Eof)
                    break;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Dispose()
    {
        if (_rentedTokens is { } rented)
        {
            _rentedTokens = null;
            ArrayPool<XPath2Token>.Shared.Return(rented, clearArray: true);
        }
    }

    private void GrowTokens()
    {
        int nextSize = _tokens.Length < 256 ? 256 : checked(_tokens.Length * 2);
        XPath2Token[] next = ArrayPool<XPath2Token>.Shared.Rent(nextSize);
        _tokens[.._tokenCount].CopyTo(next);
        if (_rentedTokens is { } prev)
            ArrayPool<XPath2Token>.Shared.Return(prev, clearArray: true);
        _rentedTokens = next;
        _tokens = next;
    }

    internal XPath2Expr ParseRoot()
    {
        XPath2Expr expr = ParseExpr();
        if (Current.Kind != XPath2TokenKind.Eof)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "XPST0003",
                $"Unexpected trailing token '{Current.GetDisplayText(_source)}' in XPath 2.0 expression.",
                Current.Position);
        }
        return expr;
    }

    private readonly XPath2Token Current => _tokens[_pos];

    private readonly XPath2Token Peek(int offset)
    {
        int idx = _pos + offset;
        return idx < _tokenCount ? _tokens[idx] : _tokens[_tokenCount - 1];
    }

    private XPath2Token Advance() => _tokens[_pos++];

    private bool Match(XPath2TokenKind kind)
    {
        if (Current.Kind == kind)
        {
            _pos++;
            return true;
        }
        return false;
    }

    private bool MatchKeyword(string keyword)
    {
        if (Current.Kind == XPath2TokenKind.Name && Current.GetSpan(_source).SequenceEqual(keyword.AsSpan()))
        {
            _pos++;
            return true;
        }
        return false;
    }

    private readonly bool IsKeyword(string keyword, int offset = 0)
    {
        XPath2Token t = Peek(offset);
        return t.Kind == XPath2TokenKind.Name && t.GetSpan(_source).SequenceEqual(keyword.AsSpan());
    }

    private XPath2Token Expect(XPath2TokenKind kind, string description)
    {
        if (Current.Kind != kind)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "XPST0003",
                $"Expected {description}, but found '{Current.GetDisplayText(_source)}'.",
                Current.Position);
        }
        return Advance();
    }

    private void ExpectKeyword(string keyword)
    {
        if (!MatchKeyword(keyword))
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "XPST0003",
                $"Expected keyword '{keyword}', but found '{Current.GetDisplayText(_source)}'.",
                Current.Position);
        }
    }

    private void EnterDepth()
    {
        if (_depth >= _maxDepth)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_AST_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 expression nesting exceeded MaxAstDepth ({_maxDepth})."),
                Current.Position);
        }
        _depth++;
    }

    private void ExitDepth() => _depth--;

    private XPath2Expr ParseExpr()
    {
        EnterDepth();
        try
        {
            XPath2Expr first = ParseExprSingle();
            if (Current.Kind != XPath2TokenKind.Comma)
                return first;

            var items = new List<XPath2Expr>(4) { first };
            while (Match(XPath2TokenKind.Comma))
                items.Add(ParseExprSingle());
            return new XPath2SequenceExpr(items.ToArray());
        }
        finally
        {
            ExitDepth();
        }
    }

    private XPath2Expr ParseExprSingle()
    {
        EnterDepth();
        try
        {
            if (IsKeyword("for") && Peek(1).Kind == XPath2TokenKind.Dollar)
                return ParseForExpr();
            if (_enableXPath3 && IsKeyword("let") && Peek(1).Kind == XPath2TokenKind.Dollar)
                return ParseLetExpr();
            if ((IsKeyword("some") || IsKeyword("every")) && Peek(1).Kind == XPath2TokenKind.Dollar)
                return ParseQuantifiedExpr();
            if (IsKeyword("if") && Peek(1).Kind == XPath2TokenKind.LParen)
                return ParseIfExpr();

            return ParseOrExpr();
        }
        finally
        {
            ExitDepth();
        }
    }

    private XPath2ForExpr ParseForExpr()
    {
        Advance(); // for
        var bindings = new List<XPath2Binding>(2);
        int extraDepth = 0;
        try
        {
            while (true)
            {
                Expect(XPath2TokenKind.Dollar, "'$'");
                XPath2QNameRef varName = ParseVarName();
                ExpectKeyword("in");
                XPath2Expr seqExpr = ParseExprSingle();
                bindings.Add(new XPath2Binding(varName, seqExpr));
                if (!Match(XPath2TokenKind.Comma))
                    break;
                EnterDepth();
                extraDepth++;
            }

            ExpectKeyword("return");
            XPath2Expr returnExpr = ParseExprSingle();
            return new XPath2ForExpr(bindings.ToArray(), returnExpr);
        }
        finally
        {
            _depth -= extraDepth;
        }
    }

    private XPath2LetExpr ParseLetExpr()
    {
        Advance(); // let
        var bindings = new List<XPath2Binding>(2);
        do
        {
            Expect(XPath2TokenKind.Dollar, "'$'");
            XPath2QNameRef varName = ParseVarName();
            Expect(XPath2TokenKind.Assign, "':='");
            XPath2Expr valExpr = ParseExprSingle();
            bindings.Add(new XPath2Binding(varName, valExpr));
        }
        while (Match(XPath2TokenKind.Comma));

        ExpectKeyword("return");
        XPath2Expr returnExpr = ParseExprSingle();
        return new XPath2LetExpr(bindings.ToArray(), returnExpr);
    }

    private XPath2QuantifiedExpr ParseQuantifiedExpr()
    {
        bool isEvery = MatchKeyword("every");
        if (!isEvery)
            ExpectKeyword("some");

        var bindings = new List<XPath2Binding>(2);
        int extraDepth = 0;
        try
        {
            while (true)
            {
                Expect(XPath2TokenKind.Dollar, "'$'");
                XPath2QNameRef varName = ParseVarName();
                ExpectKeyword("in");
                XPath2Expr seqExpr = ParseExprSingle();
                bindings.Add(new XPath2Binding(varName, seqExpr));
                if (!Match(XPath2TokenKind.Comma))
                    break;
                EnterDepth();
                extraDepth++;
            }

            ExpectKeyword("satisfies");
            XPath2Expr satisfiesExpr = ParseExprSingle();
            return new XPath2QuantifiedExpr(isEvery, bindings.ToArray(), satisfiesExpr);
        }
        finally
        {
            _depth -= extraDepth;
        }
    }

    private XPath2IfExpr ParseIfExpr()
    {
        Advance(); // if
        Expect(XPath2TokenKind.LParen, "'('");
        XPath2Expr cond = ParseExpr();
        Expect(XPath2TokenKind.RParen, "')'");
        ExpectKeyword("then");
        XPath2Expr thenExpr = ParseExprSingle();
        ExpectKeyword("else");
        XPath2Expr elseExpr = ParseExprSingle();
        return new XPath2IfExpr(cond, thenExpr, elseExpr);
    }

    private XPath2Expr ParseOrExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseAndExpr();
            while (MatchKeyword("or"))
            {
                EnterDepth();
                chainDepth++;
                left = new XPath2BinaryExpr(XPath2BinaryOp.Or, left, ParseAndExpr());
            }
            return left;
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseAndExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseComparisonExpr();
            while (MatchKeyword("and"))
            {
                EnterDepth();
                chainDepth++;
                left = new XPath2BinaryExpr(XPath2BinaryOp.And, left, ParseComparisonExpr());
            }
            return left;
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseComparisonExpr()
    {
        XPath2Expr left = ParseStringConcatExpr();
        XPath2BinaryOp op = Current.Kind switch
        {
            XPath2TokenKind.Eq => XPath2BinaryOp.GenEq,
            XPath2TokenKind.Ne => XPath2BinaryOp.GenNe,
            XPath2TokenKind.Lt => XPath2BinaryOp.GenLt,
            XPath2TokenKind.Le => XPath2BinaryOp.GenLe,
            XPath2TokenKind.Gt => XPath2BinaryOp.GenGt,
            XPath2TokenKind.Ge => XPath2BinaryOp.GenGe,
            XPath2TokenKind.NodeBefore => XPath2BinaryOp.NodeBefore,
            XPath2TokenKind.NodeAfter => XPath2BinaryOp.NodeAfter,
            XPath2TokenKind.Name => Current.GetSpan(_source) switch
            {
                "eq" => XPath2BinaryOp.ValEq,
                "ne" => XPath2BinaryOp.ValNe,
                "lt" => XPath2BinaryOp.ValLt,
                "le" => XPath2BinaryOp.ValLe,
                "gt" => XPath2BinaryOp.ValGt,
                "ge" => XPath2BinaryOp.ValGe,
                "is" => XPath2BinaryOp.NodeIs,
                _ => default,
            },
            _ => default,
        };

        if (op == default)
            return left;

        Advance();
        return new XPath2BinaryExpr(op, left, ParseStringConcatExpr());
    }

    private XPath2Expr ParseStringConcatExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseRangeExpr();
            while (Current.Kind == XPath2TokenKind.PipePipe)
            {
                if (!_enableXPath3)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "XPST0003",
                        "The '||' operator requires EnableXPath3Subset = true.",
                        Current.Position);
                }
                EnterDepth();
                chainDepth++;
                Advance();
                left = new XPath2BinaryExpr(XPath2BinaryOp.StringConcat, left, ParseRangeExpr());
            }
            return left;
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseRangeExpr()
    {
        XPath2Expr left = ParseAdditiveExpr();
        if (MatchKeyword("to"))
            return new XPath2BinaryExpr(XPath2BinaryOp.RangeTo, left, ParseAdditiveExpr());
        return left;
    }

    private XPath2Expr ParseAdditiveExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseMultiplicativeExpr();
            while (true)
            {
                if (Match(XPath2TokenKind.Plus))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Add, left, ParseMultiplicativeExpr());
                }
                else if (Match(XPath2TokenKind.Minus))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Sub, left, ParseMultiplicativeExpr());
                }
                else
                {
                    return left;
                }
            }
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseMultiplicativeExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseUnionExpr();
            while (true)
            {
                if (Match(XPath2TokenKind.Star))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Mul, left, ParseUnionExpr());
                }
                else if (MatchKeyword("div"))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Div, left, ParseUnionExpr());
                }
                else if (MatchKeyword("idiv"))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.IDiv, left, ParseUnionExpr());
                }
                else if (MatchKeyword("mod"))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Mod, left, ParseUnionExpr());
                }
                else
                {
                    return left;
                }
            }
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseUnionExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseIntersectExceptExpr();
            while (Match(XPath2TokenKind.Pipe) || MatchKeyword("union"))
            {
                EnterDepth();
                chainDepth++;
                left = new XPath2BinaryExpr(XPath2BinaryOp.Union, left, ParseIntersectExceptExpr());
            }
            return left;
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseIntersectExceptExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParseInstanceOfExpr();
            while (true)
            {
                if (MatchKeyword("intersect"))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Intersect, left, ParseInstanceOfExpr());
                }
                else if (MatchKeyword("except"))
                {
                    EnterDepth();
                    chainDepth++;
                    left = new XPath2BinaryExpr(XPath2BinaryOp.Except, left, ParseInstanceOfExpr());
                }
                else
                {
                    return left;
                }
            }
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseInstanceOfExpr()
    {
        XPath2Expr expr = ParseTreatExpr();
        if (IsKeyword("instance") && IsKeyword("of", 1))
        {
            Advance();
            Advance();
            return new XPath2InstanceOfExpr(expr, ParseSequenceType());
        }
        return expr;
    }

    private XPath2Expr ParseTreatExpr()
    {
        XPath2Expr expr = ParseCastableExpr();
        if (IsKeyword("treat") && IsKeyword("as", 1))
        {
            Advance();
            Advance();
            return new XPath2TreatAsExpr(expr, ParseSequenceType());
        }
        return expr;
    }

    private XPath2Expr ParseCastableExpr()
    {
        XPath2Expr expr = ParseCastExpr();
        if (IsKeyword("castable") && IsKeyword("as", 1))
        {
            Advance();
            Advance();
            return new XPath2CastableExpr(expr, ParseSingleType());
        }
        return expr;
    }

    private XPath2Expr ParseCastExpr()
    {
        XPath2Expr expr = ParseArrowExpr();
        if (IsKeyword("cast") && IsKeyword("as", 1))
        {
            Advance();
            Advance();
            return new XPath2CastExpr(expr, ParseSingleType());
        }
        return expr;
    }

    private XPath2Expr ParseArrowExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr expr = ParseUnaryExpr();
            while (Current.Kind == XPath2TokenKind.Arrow)
            {
                if (!_enableXPath3)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "XPST0003",
                        "The '=>' arrow operator requires EnableXPath3Subset = true.",
                        Current.Position);
                }
                EnterDepth();
                chainDepth++;
                Advance(); // =>
                XPath2QNameRef fnName = ParseFunctionName();
                XPath2Expr[] restArgs = ParseArgumentList();
                var allArgs = new XPath2Expr[restArgs.Length + 1];
                allArgs[0] = expr;
                Array.Copy(restArgs, 0, allArgs, 1, restArgs.Length);
                expr = new XPath2FunctionCallExpr(fnName, allArgs);
            }
            return expr;
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParseUnaryExpr()
    {
        bool negate = false;
        while (Current.Kind is XPath2TokenKind.Minus or XPath2TokenKind.Plus)
        {
            if (Advance().Kind == XPath2TokenKind.Minus)
                negate = !negate;
        }
        XPath2Expr inner = ParseSimpleMapExpr();
        return negate ? new XPath2UnaryExpr(negate: true, inner) : inner;
    }

    private XPath2Expr ParseSimpleMapExpr()
    {
        int chainDepth = 0;
        try
        {
            XPath2Expr left = ParsePathExpr();
            while (Current.Kind == XPath2TokenKind.Bang)
            {
                if (!_enableXPath3)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "XPST0003",
                        "The '!' simple map operator requires EnableXPath3Subset = true.",
                        Current.Position);
                }
                EnterDepth();
                chainDepth++;
                Advance();
                left = new XPath2BinaryExpr(XPath2BinaryOp.SimpleMap, left, ParsePathExpr());
            }
            return left;
        }
        finally
        {
            _depth -= chainDepth;
        }
    }

    private XPath2Expr ParsePathExpr()
    {
        if (Match(XPath2TokenKind.Slash))
        {
            if (!CanStartRelativePath(Current.Kind))
                return new XPath2PathExpr(isAbsolute: true, []);

            var steps = new List<XPath2Expr>(4);
            ParseRelativePathSteps(steps);
            return new XPath2PathExpr(isAbsolute: true, steps.ToArray());
        }

        if (Match(XPath2TokenKind.SlashSlash))
        {
            var steps = new List<XPath2Expr>(4)
            {
                new XPath2StepExpr(
                    XPath2Axis.DescendantOrSelf,
                    new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.AnyNode },
                    []),
            };
            ParseRelativePathSteps(steps);
            return new XPath2PathExpr(isAbsolute: true, steps.ToArray());
        }

        XPath2Expr firstStep = ParseStepExpr();
        if (Current.Kind is not (XPath2TokenKind.Slash or XPath2TokenKind.SlashSlash))
            return firstStep;

        var relSteps = new List<XPath2Expr>(4) { firstStep };
        while (true)
        {
            if (Match(XPath2TokenKind.SlashSlash))
            {
                relSteps.Add(new XPath2StepExpr(
                    XPath2Axis.DescendantOrSelf,
                    new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.AnyNode },
                    []));
                relSteps.Add(ParseStepExpr());
            }
            else if (Match(XPath2TokenKind.Slash))
            {
                relSteps.Add(ParseStepExpr());
            }
            else
            {
                break;
            }
        }
        return new XPath2PathExpr(isAbsolute: false, relSteps.ToArray());
    }

    private void ParseRelativePathSteps(List<XPath2Expr> steps)
    {
        steps.Add(ParseStepExpr());
        while (true)
        {
            if (Match(XPath2TokenKind.SlashSlash))
            {
                steps.Add(new XPath2StepExpr(
                    XPath2Axis.DescendantOrSelf,
                    new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.AnyNode },
                    []));
                steps.Add(ParseStepExpr());
            }
            else if (Match(XPath2TokenKind.Slash))
            {
                steps.Add(ParseStepExpr());
            }
            else
            {
                break;
            }
        }
    }

    private static bool CanStartRelativePath(XPath2TokenKind kind) =>
        kind is XPath2TokenKind.Name or XPath2TokenKind.EQName or XPath2TokenKind.Star or XPath2TokenKind.At
            or XPath2TokenKind.Dot or XPath2TokenKind.DotDot or XPath2TokenKind.LParen or XPath2TokenKind.Dollar
            or XPath2TokenKind.StringLiteral or XPath2TokenKind.IntegerLiteral or XPath2TokenKind.DecimalLiteral
            or XPath2TokenKind.DoubleLiteral;

    private XPath2Expr ParseStepExpr()
    {
        EnterDepth();
        try
        {
            // Check if this is a FilterExpr (literal, var ref, parenthesized expr, context item '.', or non-kind-test function call)
            if (Current.Kind is XPath2TokenKind.StringLiteral or XPath2TokenKind.IntegerLiteral
                or XPath2TokenKind.DecimalLiteral or XPath2TokenKind.DoubleLiteral
                or XPath2TokenKind.Dollar or XPath2TokenKind.LParen or XPath2TokenKind.Dot)
            {
                XPath2Expr primary = ParsePrimaryExpr();
                XPath2Expr[] preds = ParsePredicates();
                return preds.Length == 0 ? primary : new XPath2FilterExpr(primary, preds);
            }

            if (IsFunctionCallStart())
            {
                XPath2Expr primary = ParseFunctionCall();
                XPath2Expr[] preds = ParsePredicates();
                return preds.Length == 0 ? primary : new XPath2FilterExpr(primary, preds);
            }

            // Otherwise AxisStep
            if (Match(XPath2TokenKind.DotDot))
            {
                return new XPath2StepExpr(
                    XPath2Axis.Parent,
                    new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.AnyNode },
                    ParsePredicates());
            }

            XPath2Axis axis = XPath2Axis.Child;
            if (Match(XPath2TokenKind.At))
            {
                axis = XPath2Axis.Attribute;
            }
            else if (Current.Kind == XPath2TokenKind.Name && Peek(1).Kind == XPath2TokenKind.ColonColon)
            {
                XPath2Token axisTok = Advance();
                axis = ParseAxisName(axisTok.GetSpan(_source), axisTok.Position);
                Advance(); // ::
            }

            XPath2NodeTest nodeTest = ParseNodeTest(axis);
            XPath2Expr[] stepPreds = ParsePredicates();
            return new XPath2StepExpr(axis, nodeTest, stepPreds);
        }
        finally
        {
            ExitDepth();
        }
    }

    private readonly bool IsFunctionCallStart()
    {
        // Q{uri}local(
        if (Current.Kind == XPath2TokenKind.EQName && Peek(1).Kind == XPath2TokenKind.LParen)
            return true;

        // prefix:local(
        if (Current.Kind == XPath2TokenKind.Name && Peek(1).Kind == XPath2TokenKind.Colon &&
            Peek(2).Kind == XPath2TokenKind.Name && Peek(3).Kind == XPath2TokenKind.LParen)
            return true;

        // unqualified name( -- must NOT be a KindTest
        if (Current.Kind == XPath2TokenKind.Name && Peek(1).Kind == XPath2TokenKind.LParen)
            return !IsKindTestName(Current.GetSpan(_source));

        return false;
    }

    private static bool IsKindTestName(ReadOnlySpan<char> name) =>
        name is "node" or "text" or "comment" or "processing-instruction"
            or "element" or "attribute" or "document-node" or "namespace-node" or "item";

    private XPath2Expr ParsePrimaryExpr()
    {
        XPath2Token tok = Current;
        switch (tok.Kind)
        {
            case XPath2TokenKind.StringLiteral:
                Advance();
                return new XPath2LiteralExpr(XdmItem.FromString(tok.GetString(_source)));
            case XPath2TokenKind.IntegerLiteral:
                Advance();
                ReadOnlySpan<char> intSpan = tok.GetSpan(_source);
                if (long.TryParse(intSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long lv))
                    return new XPath2LiteralExpr(XdmItem.FromInteger(lv));
                if (decimal.TryParse(intSpan, NumberStyles.None, CultureInfo.InvariantCulture, out decimal bigInt))
                    return new XPath2LiteralExpr(XdmItem.FromDecimal(bigInt));
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOAR0002", $"Integer literal '{tok.GetDisplayText(_source)}' overflows decimal range.", tok.Position);
            case XPath2TokenKind.DecimalLiteral:
                Advance();
                if (decimal.TryParse(tok.GetSpan(_source), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal dv))
                    return new XPath2LiteralExpr(XdmItem.FromDecimal(dv));
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOAR0002", $"Decimal literal '{tok.GetDisplayText(_source)}' overflows decimal range.", tok.Position);
            case XPath2TokenKind.DoubleLiteral:
                Advance();
                if (double.TryParse(tok.GetSpan(_source), NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl))
                    return new XPath2LiteralExpr(XdmItem.FromDouble(dbl));
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOAR0002", $"Invalid double literal '{tok.GetDisplayText(_source)}'.", tok.Position);
            case XPath2TokenKind.Dot:
                Advance();
                return XPath2ContextItemExpr.Instance;
            case XPath2TokenKind.Dollar:
                Advance();
                return new XPath2VarRefExpr(ParseVarName());
            case XPath2TokenKind.LParen:
                Advance();
                if (Match(XPath2TokenKind.RParen))
                    return XPath2EmptyExpr.Instance;
                XPath2Expr inner = ParseExpr();
                Expect(XPath2TokenKind.RParen, "')'");
                return inner;
            default:
                throw new XmlXPathException(
                    XmlXPathFailureKind.InvalidExpression,
                    "XPST0003",
                    $"Expected primary expression, found '{tok.GetDisplayText(_source)}'.",
                    tok.Position);
        }
    }

    private XPath2FunctionCallExpr ParseFunctionCall()
    {
        XPath2QNameRef name = ParseFunctionName();
        XPath2Expr[] args = ParseArgumentList();
        return new XPath2FunctionCallExpr(name, args);
    }

    private XPath2Expr[] ParseArgumentList()
    {
        Expect(XPath2TokenKind.LParen, "'('");
        if (Match(XPath2TokenKind.RParen))
            return [];

        var args = new List<XPath2Expr>(4);
        do
        {
            args.Add(ParseExprSingle());
        }
        while (Match(XPath2TokenKind.Comma));
        Expect(XPath2TokenKind.RParen, "')'");
        return args.ToArray();
    }

    private XPath2Expr[] ParsePredicates()
    {
        if (Current.Kind != XPath2TokenKind.LBracket)
            return [];

        var preds = new List<XPath2Expr>(2);
        while (Match(XPath2TokenKind.LBracket))
        {
            preds.Add(ParseExpr());
            Expect(XPath2TokenKind.RBracket, "']'");
        }
        return preds.ToArray();
    }

    private XPath2NodeTest ParseNodeTest(XPath2Axis axis)
    {
        if (Current.Kind == XPath2TokenKind.Name && Peek(1).Kind == XPath2TokenKind.LParen && IsKindTestName(Current.GetSpan(_source)))
            return ParseKindTest();

        if (Current.Kind == XPath2TokenKind.EQName)
        {
            XPath2Token eq = Advance();
            ReadOnlySpan<char> localSpan = eq.GetSpan(_source);
            bool anyLocal = localSpan is "*";
            return new XPath2NodeTest
            {
                IsKindTest = false,
                MatchAnyNamespace = false,
                MatchAnyLocalName = anyLocal,
                NamespaceUri = eq.GetNamespaceUri(_source),
                LocalName = anyLocal ? "*" : eq.GetString(_source),
            };
        }

        if (Current.Kind == XPath2TokenKind.Star)
        {
            XPath2Token star = Advance();
            if (Current.Kind == XPath2TokenKind.Colon &&
                Current.Position == star.Position + 1 &&
                Peek(1).Kind == XPath2TokenKind.Name &&
                Peek(1).Position == Current.Position + 1)
            {
                Advance(); // :
                XPath2Token local = Advance();
                return new XPath2NodeTest
                {
                    IsKindTest = false,
                    MatchAnyNamespace = true,
                    MatchAnyLocalName = false,
                    NamespaceUri = string.Empty,
                    LocalName = local.GetString(_source),
                };
            }

            return new XPath2NodeTest
            {
                IsKindTest = false,
                MatchAnyNamespace = true,
                MatchAnyLocalName = true,
                NamespaceUri = string.Empty,
                LocalName = "*",
            };
        }

        if (Current.Kind == XPath2TokenKind.Name)
        {
            XPath2Token first = Advance();
            if (Current.Kind == XPath2TokenKind.Colon && Current.Position == first.Position + first.Length)
            {
                XPath2Token colon = Advance();
                if (Current.Position != colon.Position + 1)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "XPST0003",
                        "Whitespace is not permitted after ':' in a NameTest.",
                        Current.Position);
                }

                string nsUri = ResolveElementNamespace(first.GetSpan(_source), first.Position);
                if (Current.Kind == XPath2TokenKind.Star && Current.Position == colon.Position + 1)
                {
                    Advance();
                    return new XPath2NodeTest
                    {
                        IsKindTest = false,
                        MatchAnyNamespace = false,
                        MatchAnyLocalName = true,
                        NamespaceUri = nsUri,
                        LocalName = "*",
                    };
                }
                if (Current.Kind == XPath2TokenKind.Star)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "XPST0003",
                        "Whitespace is not permitted after ':' in a NameTest.",
                        Current.Position);
                }

                XPath2Token local = Expect(XPath2TokenKind.Name, "local name");
                return new XPath2NodeTest
                {
                    IsKindTest = false,
                    MatchAnyNamespace = false,
                    MatchAnyLocalName = false,
                    NamespaceUri = nsUri,
                    LocalName = local.GetString(_source),
                };
            }

            // Unprefixed element/attribute name matches no namespace (axis == Attribute always no-ns unless prefixed).
            _ = axis;
            return new XPath2NodeTest
            {
                IsKindTest = false,
                MatchAnyNamespace = false,
                MatchAnyLocalName = false,
                NamespaceUri = string.Empty,
                LocalName = first.GetString(_source),
            };
        }

        throw new XmlXPathException(
            XmlXPathFailureKind.InvalidExpression,
            "XPST0003",
            $"Expected node test, found '{Current.GetDisplayText(_source)}'.",
            Current.Position);
    }

    private XPath2NodeTest ParseKindTest()
    {
        XPath2Token kw = Advance();
        Expect(XPath2TokenKind.LParen, "'('");

        ReadOnlySpan<char> kwSpan = kw.GetSpan(_source);
        switch (kwSpan)
        {
            case "node":
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.AnyNode };
            case "text":
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.Text };
            case "comment":
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.Comment };
            case "namespace-node":
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.NamespaceNode };
            case "item":
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.AnyItem };
            case "processing-instruction":
            {
                string? target = null;
                if (Current.Kind is XPath2TokenKind.StringLiteral or XPath2TokenKind.Name)
                    target = Advance().GetString(_source);
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.ProcessingInstruction, TargetName = target };
            }
            case "document-node":
            {
                if (Current.Kind != XPath2TokenKind.RParen)
                {
                    // Accept document-node(element(...)) by parsing the inner KindTest.
                    if (Current.Kind == XPath2TokenKind.Name && Peek(1).Kind == XPath2TokenKind.LParen && Current.GetSpan(_source) is "element")
                    {
                        XPath2NodeTest inner = ParseKindTest();
                        Expect(XPath2TokenKind.RParen, "')'");
                        return new XPath2NodeTest
                        {
                            IsKindTest = true,
                            KindTest = XPath2KindTestKind.DocumentNode,
                            MatchAnyNamespace = inner.MatchAnyNamespace,
                            MatchAnyLocalName = inner.MatchAnyLocalName,
                            NamespaceUri = inner.NamespaceUri,
                            LocalName = inner.LocalName,
                        };
                    }
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPST0003", "Invalid document-node() test.", Current.Position);
                }
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest { IsKindTest = true, KindTest = XPath2KindTestKind.DocumentNode, MatchAnyLocalName = true, MatchAnyNamespace = true };
            }
            case "element":
            case "attribute":
            {
                bool isAttr = kwSpan is "attribute";
                XPath2KindTestKind kt = isAttr ? XPath2KindTestKind.Attribute : XPath2KindTestKind.Element;
                if (Match(XPath2TokenKind.RParen))
                    return new XPath2NodeTest { IsKindTest = true, KindTest = kt, MatchAnyNamespace = true, MatchAnyLocalName = true };

                bool anyName = false;
                string nsUri = string.Empty;
                string local = "*";
                if (Match(XPath2TokenKind.Star))
                {
                    anyName = true;
                }
                else
                {
                    XPath2QNameRef q = ParseElementOrTypeName(resolveDefaultXs: false);
                    nsUri = q.NamespaceUri;
                    local = q.LocalName;
                }

                if (Match(XPath2TokenKind.Comma))
                {
                    // Optional type name accepted syntactically (untyped DOM ignores schema type annotations unless validated).
                    _ = ParseElementOrTypeName(resolveDefaultXs: true);
                    Match(XPath2TokenKind.Question);
                }
                Expect(XPath2TokenKind.RParen, "')'");
                return new XPath2NodeTest
                {
                    IsKindTest = true,
                    KindTest = kt,
                    MatchAnyNamespace = anyName,
                    MatchAnyLocalName = anyName,
                    NamespaceUri = nsUri,
                    LocalName = local,
                };
            }
            default:
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPST0003", $"Unknown kind test '{kw.GetDisplayText(_source)}()'.", kw.Position);
        }
    }

    private XPath2SequenceType ParseSequenceType()
    {
        if (IsKeyword("empty-sequence") && Peek(1).Kind == XPath2TokenKind.LParen)
        {
            Advance();
            Advance();
            Expect(XPath2TokenKind.RParen, "')'");
            return new XPath2SequenceType { IsEmptySequence = true };
        }

        bool isKind;
        XPath2NodeTest kt = default;
        XPath2AtomicTarget atomic = default;

        if (Current.Kind == XPath2TokenKind.Name && Peek(1).Kind == XPath2TokenKind.LParen && IsKindTestName(Current.GetSpan(_source)))
        {
            isKind = true;
            kt = ParseKindTest();
        }
        else
        {
            isKind = false;
            atomic = ParseAtomicType();
        }

        XPath2Occurrence occ = Current.Kind switch
        {
            XPath2TokenKind.Question => XPath2Occurrence.Optional,
            XPath2TokenKind.Star => XPath2Occurrence.ZeroOrMore,
            XPath2TokenKind.Plus => XPath2Occurrence.OneOrMore,
            _ => XPath2Occurrence.ExactlyOne,
        };
        if (occ != XPath2Occurrence.ExactlyOne)
            Advance();

        return new XPath2SequenceType
        {
            IsEmptySequence = false,
            IsKindTest = isKind,
            KindTest = kt,
            AtomicTarget = atomic,
            Occurrence = occ,
        };
    }

    private XPath2SingleType ParseSingleType()
    {
        XPath2AtomicTarget target = ParseAtomicType();
        bool allowEmpty = Match(XPath2TokenKind.Question);
        return new XPath2SingleType { AtomicTarget = target, AllowEmpty = allowEmpty };
    }

    private XPath2AtomicTarget ParseAtomicType()
    {
        ReadOnlySpan<char> nsUri;
        ReadOnlySpan<char> localName;
        if (Current.Kind == XPath2TokenKind.EQName)
        {
            XPath2Token eq = Advance();
            nsUri = eq.GetNamespaceUriSpan(_source);
            localName = eq.GetSpan(_source);
        }
        else
        {
            XPath2Token first = Expect(XPath2TokenKind.Name, "QName");
            if (Current.Kind == XPath2TokenKind.Colon && Current.Position == first.Position + first.Length)
            {
                Advance();
                XPath2Token local = Expect(XPath2TokenKind.Name, "local name");
                nsUri = ResolveFunctionOrTypeNamespace(first.GetSpan(_source), first.Position);
                localName = local.GetSpan(_source);
            }
            else
            {
                nsUri = ReadOnlySpan<char>.Empty;
                localName = first.GetSpan(_source);
            }
        }

        if (!nsUri.SequenceEqual(XPath2Namespaces.Xs.AsSpan()))
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidType,
                "XPST0051",
                $"Unknown atomic type '{{{nsUri.ToString()}}}{localName.ToString()}'.",
                Current.Position);
        }

        if (!XPath2TypeSystem.TryParseAtomicTarget(localName, out XPath2AtomicTarget target))
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidType,
                "XPST0051",
                $"Unsupported XML Schema atomic type 'xs:{localName.ToString()}'.",
                Current.Position);
        }
        return target;
    }

    private XPath2QNameRef ParseVarName()
    {
        if (Current.Kind == XPath2TokenKind.EQName)
        {
            XPath2Token eq = Advance();
            if (eq.GetSpan(_source) is "*")
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPST0003", "Wildcard is not valid in variable name.", eq.Position);
            return new XPath2QNameRef { NamespaceUri = eq.GetNamespaceUri(_source), LocalName = eq.GetString(_source), Prefix = string.Empty };
        }

        XPath2Token first = Expect(XPath2TokenKind.Name, "variable name");
        if (Current.Kind == XPath2TokenKind.Colon && Current.Position == first.Position + first.Length)
        {
            Advance();
            XPath2Token local = Expect(XPath2TokenKind.Name, "local variable name");
            return new XPath2QNameRef
            {
                NamespaceUri = ResolveElementNamespace(first.GetSpan(_source), first.Position),
                LocalName = local.GetString(_source),
                Prefix = first.GetString(_source),
            };
        }
        return new XPath2QNameRef { NamespaceUri = string.Empty, LocalName = first.GetString(_source), Prefix = string.Empty };
    }

    private XPath2QNameRef ParseFunctionName()
    {
        if (Current.Kind == XPath2TokenKind.EQName)
        {
            XPath2Token eq = Advance();
            if (eq.GetSpan(_source) is "*")
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPST0003", "Wildcard is not valid in function name.", eq.Position);
            return new XPath2QNameRef { NamespaceUri = eq.GetNamespaceUri(_source), LocalName = eq.GetString(_source), Prefix = string.Empty };
        }

        XPath2Token first = Expect(XPath2TokenKind.Name, "function name");
        if (Current.Kind == XPath2TokenKind.Colon && Current.Position == first.Position + first.Length)
        {
            Advance();
            XPath2Token local = Expect(XPath2TokenKind.Name, "local function name");
            return new XPath2QNameRef
            {
                NamespaceUri = ResolveFunctionOrTypeNamespace(first.GetSpan(_source), first.Position),
                LocalName = local.GetString(_source),
                Prefix = first.GetString(_source),
            };
        }
        // Default function namespace is fn:
        return new XPath2QNameRef { NamespaceUri = XPath2Namespaces.Fn, LocalName = first.GetString(_source), Prefix = string.Empty };
    }

    private XPath2QNameRef ParseElementOrTypeName(bool resolveDefaultXs)
    {
        if (Current.Kind == XPath2TokenKind.EQName)
        {
            XPath2Token eq = Advance();
            return new XPath2QNameRef { NamespaceUri = eq.GetNamespaceUri(_source), LocalName = eq.GetString(_source), Prefix = string.Empty };
        }

        XPath2Token first = Expect(XPath2TokenKind.Name, "QName");
        if (Current.Kind == XPath2TokenKind.Colon && Current.Position == first.Position + first.Length)
        {
            Advance();
            XPath2Token local = Expect(XPath2TokenKind.Name, "local name");
            ReadOnlySpan<char> prefixSpan = first.GetSpan(_source);
            string nsUri = resolveDefaultXs
                ? ResolveFunctionOrTypeNamespace(prefixSpan, first.Position)
                : ResolveElementNamespace(prefixSpan, first.Position);
            return new XPath2QNameRef { NamespaceUri = nsUri, LocalName = local.GetString(_source), Prefix = first.GetString(_source) };
        }
        return new XPath2QNameRef { NamespaceUri = string.Empty, LocalName = first.GetString(_source), Prefix = string.Empty };
    }

    private readonly string ResolveElementNamespace(ReadOnlySpan<char> prefix, int pos)
    {
        if (prefix is "xml")
            return XPath2Namespaces.Xml;
        if (_hasNsLookup && _nsLookup.TryGetValue(prefix, out string? uri))
            return uri;
        throw new XmlXPathException(
            XmlXPathFailureKind.UnknownNamespacePrefix,
            "XPST0081",
            $"Namespace prefix '{prefix.ToString()}' is not bound in this XPath 2.0 context.",
            pos);
    }

    private readonly string ResolveFunctionOrTypeNamespace(ReadOnlySpan<char> prefix, int pos)
    {
        if (prefix is "xml")
            return XPath2Namespaces.Xml;
        if (_hasNsLookup && _nsLookup.TryGetValue(prefix, out string? uri))
            return uri;
        if (prefix is "xs")
            return XPath2Namespaces.Xs;
        if (prefix is "fn")
            return XPath2Namespaces.Fn;
        throw new XmlXPathException(
            XmlXPathFailureKind.UnknownNamespacePrefix,
            "XPST0081",
            $"Namespace prefix '{prefix.ToString()}' is not bound in this XPath 2.0 context.",
            pos);
    }

    private static XPath2Axis ParseAxisName(ReadOnlySpan<char> name, int pos) => name switch
    {
        "child" => XPath2Axis.Child,
        "descendant" => XPath2Axis.Descendant,
        "attribute" => XPath2Axis.Attribute,
        "self" => XPath2Axis.Self,
        "descendant-or-self" => XPath2Axis.DescendantOrSelf,
        "following-sibling" => XPath2Axis.FollowingSibling,
        "following" => XPath2Axis.Following,
        "namespace" => XPath2Axis.Namespace,
        "parent" => XPath2Axis.Parent,
        "ancestor" => XPath2Axis.Ancestor,
        "preceding-sibling" => XPath2Axis.PrecedingSibling,
        "preceding" => XPath2Axis.Preceding,
        "ancestor-or-self" => XPath2Axis.AncestorOrSelf,
        _ => throw new XmlXPathException(
            XmlXPathFailureKind.InvalidExpression,
            "XPST0003",
            $"Unknown XPath 2.0 axis '{name.ToString()}::'.",
            pos),
    };
}
