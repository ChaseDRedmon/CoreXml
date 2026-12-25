using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.XPath.Internal;

/// <summary>Bounded W3C XPath 1.0 evaluator supporting all 13 axes, 27 core functions, <c>current()</c>, and custom resolvers.</summary>
internal struct XPathEvaluator
{
    private readonly XmlXPathDocument _document;
    private readonly XmlXPathContext _context;
    private readonly XmlXPathOptions _options;
    private readonly XmlXPathNode _outerCurrentNode;
    private List<List<XmlXPathNode>>? _scratchLists;
    private long _localSteps;
    private long _localStringChars;
    private int _depth;

    public XPathEvaluator(XmlXPathDocument document, XmlXPathContext context, XmlXPathNode outerCurrentNode)
    {
        _document = document;
        _context = context;
        _options = context.Options;
        _outerCurrentNode = context.CurrentNode ?? outerCurrentNode;
        _scratchLists = null;
        _localSteps = 0;
        _localStringChars = 0;
        _depth = 0;
    }

    private readonly List<XmlXPathNode> RentScratchList(int minCapacity = 8)
    {
        if (_scratchLists is { Count: > 0 })
        {
            int last = _scratchLists.Count - 1;
            List<XmlXPathNode> list = _scratchLists[last];
            _scratchLists.RemoveAt(last);
            if (list.Capacity < minCapacity)
                list.Capacity = minCapacity;
            return list;
        }
        return new List<XmlXPathNode>(minCapacity);
    }

    private void ReturnScratchList(List<XmlXPathNode> list)
    {
        list.Clear();
        _scratchLists ??= new List<List<XmlXPathNode>>(4);
        if (_scratchLists.Count < 16)
            _scratchLists.Add(list);
    }

    public XmlXPathValue Evaluate(XPathExpr expr, XmlXPathNode contextNode, int position, int size)
    {
        _depth++;
        if (_depth > _options.MaxEvaluationDepth)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH_LIMIT_EVAL_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath evaluation exceeded maximum recursion depth of {_options.MaxEvaluationDepth}."));
        }

        try
        {
            ChargeSteps(1);

            switch (expr)
            {
                case XPathLiteralExpr lit:
                    return XmlXPathValue.FromString(lit.Value);

                case XPathNumberExpr num:
                    return XmlXPathValue.FromNumber(num.Value);

                case XPathVariableExpr varExpr:
                    if (_context.TryResolveVariable(varExpr.NamespaceUri, varExpr.LocalName, out XmlXPathValue varVal))
                        return varVal;
                    throw XmlXPathException.Create(
                        XmlXPathFailureKind.UnknownVariable,
                        "CXML_XPATH_UNKNOWN_VARIABLE",
                        $"XPath variable '${varExpr.LocalName}' is not defined in the evaluation context.");

                case XPathNegateExpr neg:
                    return XmlXPathValue.FromNumber(-ValueAsNumber(Evaluate(neg.Operand, contextNode, position, size)));

                case XPathBinaryExpr bin:
                    return EvaluateBinary(bin, contextNode, position, size);

                case XPathFunctionCallExpr fn:
                    return EvaluateFunction(fn, contextNode, position, size);

                case XPathLocationPathExpr loc:
                    return XmlXPathValue.FromNodeSet(EvaluateLocationPath(loc, contextNode));

                case XPathFilterExpr filter:
                    return EvaluateFilter(filter, contextNode, position, size);

                default:
                    throw XmlXPathException.Create(
                        XmlXPathFailureKind.InvalidExpression,
                        "CXML_XPATH_UNSUPPORTED_EXPR",
                        "Unsupported XPath expression node.");
            }
        }
        finally
        {
            _depth--;
        }
    }

    private void ChargeSteps(long steps)
    {
        _localSteps += steps;
        if (_localSteps > _options.MaxEvaluationSteps)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH_LIMIT_STEPS",
                string.Create(CultureInfo.InvariantCulture, $"XPath evaluation exceeded maximum step limit of {_options.MaxEvaluationSteps}."));
        }
        if ((_localSteps & 0xFF) == 0)
            _context.CancellationToken.ThrowIfCancellationRequested();

        _context.Budget?.Charge(steps, _context.CancellationToken);
    }

    private readonly void EnsureNodeSetLimit(int count)
    {
        if (count > _options.MaxResultNodes)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH_LIMIT_NODES",
                string.Create(CultureInfo.InvariantCulture, $"XPath node-set exceeded maximum node limit of {_options.MaxResultNodes}."));
        }
    }

    private readonly void EnsureStringLengthLimit(long length)
    {
        if ((ulong)length > (ulong)_options.MaxStringLength)
            ThrowStringLengthExceeded(_options.MaxStringLength);
    }

    private readonly void EnsureCanAllocateStringChars(long chars)
    {
        if (chars <= 0)
            return;

        EnsureStringLengthLimit(chars);

        long maxTotal = _options.MaxTotalStringChars;
        if (chars > maxTotal - _localStringChars)
            ThrowTotalStringCharsExceeded(maxTotal);

        _context.Budget?.EnsureRemainingStringChars(chars, maxTotal);
    }

    private void ChargeStringChars(long chars)
    {
        if (chars <= 0)
            return;

        EnsureStringLengthLimit(chars);

        long maxTotal = _options.MaxTotalStringChars;
        if (chars > maxTotal - _localStringChars)
            ThrowTotalStringCharsExceeded(maxTotal);

        _localStringChars += chars;
        _context.Budget?.ChargeStringChars(chars, maxTotal);
    }

    private static void ThrowStringLengthExceeded(int maxLen)
    {
        throw XmlXPathException.Create(
            XmlXPathFailureKind.LimitExceeded,
            "CXML_XPATH_LIMIT_STRING_LENGTH",
            string.Create(CultureInfo.InvariantCulture, $"XPath string exceeded maximum length limit of {maxLen} characters."));
    }

    private static void ThrowTotalStringCharsExceeded(long maxTotal)
    {
        throw XmlXPathException.Create(
            XmlXPathFailureKind.LimitExceeded,
            "CXML_XPATH_LIMIT_STRING_LENGTH",
            string.Create(CultureInfo.InvariantCulture, $"XPath evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
    }

    private string GetNodeStringValue(XmlXPathNode node)
    {
        string value = node.StringValue;
        ChargeStringChars(value.Length);
        return value;
    }

    private string ValueAsString(XmlXPathValue value)
    {
        if (value.Kind == XmlXPathValueKind.NodeSet)
        {
            IReadOnlyList<XmlXPathNode> nodes = value.AsNodeSet();
            return nodes.Count > 0 ? GetNodeStringValue(nodes[0]) : string.Empty;
        }
        return value.AsString();
    }

    private double ValueAsNumber(XmlXPathValue value)
    {
        if (value.Kind == XmlXPathValueKind.NodeSet)
            return XmlXPathValue.StringToNumber(ValueAsString(value));
        return value.AsNumber();
    }

    private XmlXPathValue EvaluateBinary(XPathBinaryExpr bin, XmlXPathNode contextNode, int position, int size)
    {
        // Short-circuit boolean operators per XPath 1.0 §3.4.
        if (bin.Operator == XPathBinaryOperator.Or)
        {
            if (Evaluate(bin.Left, contextNode, position, size).AsBoolean())
                return XmlXPathValue.FromBoolean(true);
            return XmlXPathValue.FromBoolean(Evaluate(bin.Right, contextNode, position, size).AsBoolean());
        }

        if (bin.Operator == XPathBinaryOperator.And)
        {
            if (!Evaluate(bin.Left, contextNode, position, size).AsBoolean())
                return XmlXPathValue.FromBoolean(false);
            return XmlXPathValue.FromBoolean(Evaluate(bin.Right, contextNode, position, size).AsBoolean());
        }

        XmlXPathValue left = Evaluate(bin.Left, contextNode, position, size);
        XmlXPathValue right = Evaluate(bin.Right, contextNode, position, size);

        switch (bin.Operator)
        {
            case XPathBinaryOperator.Union:
            {
                IReadOnlyList<XmlXPathNode> leftSet = left.AsNodeSet();
                IReadOnlyList<XmlXPathNode> rightSet = right.AsNodeSet();
                if (leftSet.Count == 0)
                    return XmlXPathValue.FromNodeSet(rightSet);
                if (rightSet.Count == 0)
                    return XmlXPathValue.FromNodeSet(leftSet);
                return XmlXPathValue.FromNodeSet(MergeUnion(leftSet, rightSet));
            }
            case XPathBinaryOperator.Add:
                return XmlXPathValue.FromNumber(ValueAsNumber(left) + ValueAsNumber(right));
            case XPathBinaryOperator.Subtract:
                return XmlXPathValue.FromNumber(ValueAsNumber(left) - ValueAsNumber(right));
            case XPathBinaryOperator.Multiply:
                return XmlXPathValue.FromNumber(ValueAsNumber(left) * ValueAsNumber(right));
            case XPathBinaryOperator.Divide:
                return XmlXPathValue.FromNumber(ValueAsNumber(left) / ValueAsNumber(right));
            case XPathBinaryOperator.Modulo:
                return XmlXPathValue.FromNumber(ValueAsNumber(left) % ValueAsNumber(right));
            case XPathBinaryOperator.Equal:
            case XPathBinaryOperator.NotEqual:
            case XPathBinaryOperator.LessThan:
            case XPathBinaryOperator.LessOrEqual:
            case XPathBinaryOperator.GreaterThan:
            case XPathBinaryOperator.GreaterOrEqual:
                return XmlXPathValue.FromBoolean(CompareValues(left, right, bin.Operator));
            default:
                throw XmlXPathException.Create(XmlXPathFailureKind.InvalidExpression, "CXML_XPATH_INVALID_OP", "Unsupported binary operator.");
        }
    }

    private bool CompareValues(XmlXPathValue left, XmlXPathValue right, XPathBinaryOperator op)
    {
        bool leftIsNs = left.Kind == XmlXPathValueKind.NodeSet;
        bool rightIsNs = right.Kind == XmlXPathValueKind.NodeSet;

        if (leftIsNs && rightIsNs)
        {
            IReadOnlyList<XmlXPathNode> lNodes = left.AsNodeSet();
            IReadOnlyList<XmlXPathNode> rNodes = right.AsNodeSet();
            if (lNodes.Count == 0 || rNodes.Count == 0)
                return false;

            if (op is XPathBinaryOperator.Equal or XPathBinaryOperator.NotEqual)
            {
                string?[]? rCache = null;
                try
                {
                    if (lNodes.Count > 1 && rNodes.Count > 1)
                    {
                        rCache = ArrayPool<string?>.Shared.Rent(rNodes.Count);
                        Array.Clear(rCache, 0, rNodes.Count);
                    }

                    string? rSingle = null;
                    for (int i = 0; i < lNodes.Count; i++)
                    {
                        string ls = GetNodeStringValue(lNodes[i]);
                        for (int j = 0; j < rNodes.Count; j++)
                        {
                            ChargeSteps(1);
                            string rs = rCache is not null
                                ? (rCache[j] ??= GetNodeStringValue(rNodes[j]))
                                : rNodes.Count == 1
                                    ? (rSingle ??= GetNodeStringValue(rNodes[0]))
                                    : GetNodeStringValue(rNodes[j]);
                            bool eq = string.Equals(ls, rs, StringComparison.Ordinal);
                            if (op == XPathBinaryOperator.Equal ? eq : !eq)
                                return true;
                        }
                    }
                    return false;
                }
                finally
                {
                    if (rCache is not null)
                        ArrayPool<string?>.Shared.Return(rCache, clearArray: true);
                }
            }

            // Relational node-set vs node-set: compare numeric values.
            (bool HasValue, double Value)[]? rNumCache = null;
            try
            {
                if (lNodes.Count > 1 && rNodes.Count > 1)
                {
                    rNumCache = ArrayPool<(bool HasValue, double Value)>.Shared.Rent(rNodes.Count);
                    Array.Clear(rNumCache, 0, rNodes.Count);
                }

                (bool HasValue, double Value) rSingleNum = default;
                for (int i = 0; i < lNodes.Count; i++)
                {
                    double ln = XmlXPathValue.StringToNumber(GetNodeStringValue(lNodes[i]));
                    if (double.IsNaN(ln))
                    {
                        ChargeSteps(1);
                        continue;
                    }
                    for (int j = 0; j < rNodes.Count; j++)
                    {
                        ChargeSteps(1);
                        double rn;
                        if (rNumCache is not null)
                        {
                            ref (bool HasValue, double Value) entry = ref rNumCache[j];
                            if (!entry.HasValue)
                                entry = (true, XmlXPathValue.StringToNumber(GetNodeStringValue(rNodes[j])));
                            rn = entry.Value;
                        }
                        else if (rNodes.Count == 1)
                        {
                            if (!rSingleNum.HasValue)
                                rSingleNum = (true, XmlXPathValue.StringToNumber(GetNodeStringValue(rNodes[0])));
                            rn = rSingleNum.Value;
                        }
                        else
                        {
                            rn = XmlXPathValue.StringToNumber(GetNodeStringValue(rNodes[j]));
                        }

                        if (CompareNumbers(ln, rn, op))
                            return true;
                    }
                }
                return false;
            }
            finally
            {
                if (rNumCache is not null)
                    ArrayPool<(bool HasValue, double Value)>.Shared.Return(rNumCache, clearArray: true);
            }
        }

        if (leftIsNs)
            return CompareNodeSetToScalar(left.AsNodeSet(), right, op);
        if (rightIsNs)
            return CompareNodeSetToScalar(right.AsNodeSet(), left, FlipOperator(op));

        // Both operands are scalar (Boolean, Number, or String).
        if (op is XPathBinaryOperator.Equal or XPathBinaryOperator.NotEqual)
        {
            bool eq;
            if (left.Kind == XmlXPathValueKind.Boolean || right.Kind == XmlXPathValueKind.Boolean)
                eq = left.AsBoolean() == right.AsBoolean();
            else if (left.Kind == XmlXPathValueKind.Number || right.Kind == XmlXPathValueKind.Number)
                eq = left.AsNumber() == right.AsNumber();
            else
                eq = string.Equals(left.AsString(), right.AsString(), StringComparison.Ordinal);

            return op == XPathBinaryOperator.Equal ? eq : !eq;
        }

        return CompareNumbers(left.AsNumber(), right.AsNumber(), op);
    }

    private bool CompareNodeSetToScalar(IReadOnlyList<XmlXPathNode> nodes, XmlXPathValue scalar, XPathBinaryOperator op)
    {
        // W3C XPath 1.0 §3.4: NodeSet vs Boolean converts NodeSet via boolean() first!
        if (scalar.Kind == XmlXPathValueKind.Boolean)
        {
            bool lb = nodes.Count > 0;
            bool rb = scalar.AsBoolean();
            return op switch
            {
                XPathBinaryOperator.Equal => lb == rb,
                XPathBinaryOperator.NotEqual => lb != rb,
                _ => CompareNumbers(lb ? 1.0 : 0.0, rb ? 1.0 : 0.0, op),
            };
        }

        if (nodes.Count == 0)
            return false;

        if (scalar.Kind == XmlXPathValueKind.Number)
        {
            double rn = scalar.AsNumber();
            for (int i = 0; i < nodes.Count; i++)
            {
                ChargeSteps(1);
                double ln = XmlXPathValue.StringToNumber(GetNodeStringValue(nodes[i]));
                if (CompareNumbers(ln, rn, op))
                    return true;
            }
            return false;
        }

        // Scalar is String
        string rs = ValueAsString(scalar);
        if (op is XPathBinaryOperator.Equal or XPathBinaryOperator.NotEqual)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                ChargeSteps(1);
                bool eq = string.Equals(GetNodeStringValue(nodes[i]), rs, StringComparison.Ordinal);
                if (op == XPathBinaryOperator.Equal ? eq : !eq)
                    return true;
            }
            return false;
        }

        double rnum = XmlXPathValue.StringToNumber(rs);
        for (int i = 0; i < nodes.Count; i++)
        {
            ChargeSteps(1);
            double lnum = XmlXPathValue.StringToNumber(GetNodeStringValue(nodes[i]));
            if (CompareNumbers(lnum, rnum, op))
                return true;
        }
        return false;
    }

    private static bool CompareNumbers(double l, double r, XPathBinaryOperator op) => op switch
    {
        XPathBinaryOperator.Equal => l == r,
        XPathBinaryOperator.NotEqual => l != r,
        XPathBinaryOperator.LessThan => l < r,
        XPathBinaryOperator.LessOrEqual => l <= r,
        XPathBinaryOperator.GreaterThan => l > r,
        XPathBinaryOperator.GreaterOrEqual => l >= r,
        _ => false,
    };

    private static XPathBinaryOperator FlipOperator(XPathBinaryOperator op) => op switch
    {
        XPathBinaryOperator.LessThan => XPathBinaryOperator.GreaterThan,
        XPathBinaryOperator.LessOrEqual => XPathBinaryOperator.GreaterOrEqual,
        XPathBinaryOperator.GreaterThan => XPathBinaryOperator.LessThan,
        XPathBinaryOperator.GreaterOrEqual => XPathBinaryOperator.LessOrEqual,
        _ => op,
    };

    private XmlXPathValue EvaluateFilter(XPathFilterExpr filter, XmlXPathNode contextNode, int position, int size)
    {
        XmlXPathValue primaryVal = Evaluate(filter.Primary, contextNode, position, size);
        IReadOnlyList<XmlXPathNode> current = primaryVal.AsNodeSet();

        if (filter.Predicates.Length > 0 && current.Count > 0)
        {
            // FilterExpr predicates always evaluate in forward document order (XPath 1.0 §3.3).
            bool hasTrailing = filter.TrailingSteps is { Length: > 0 };
            List<XmlXPathNode> buf = RentScratchList(current.Count);
            for (int i = 0; i < current.Count; i++)
                buf.Add(current[i]);

            for (int p = 0; p < filter.Predicates.Length && buf.Count > 0; p++)
            {
                bool isLast = p == filter.Predicates.Length - 1 && !hasTrailing;
                List<XmlXPathNode> next = isLast ? new List<XmlXPathNode>(buf.Count) : RentScratchList(buf.Count);
                ApplyPredicate(buf, filter.Predicates[p], next);
                ReturnScratchList(buf);
                buf = next;
            }

            if (buf.Count == 0)
            {
                if (hasTrailing)
                    ReturnScratchList(buf);
                return XmlXPathValue.FromNodeSet(Array.Empty<XmlXPathNode>());
            }

            if (hasTrailing)
            {
                IReadOnlyList<XmlXPathNode> trailed = EvaluateSteps(buf, filter.TrailingSteps!);
                ReturnScratchList(buf);
                return XmlXPathValue.FromNodeSet(trailed);
            }

            return XmlXPathValue.FromNodeSet(buf);
        }

        if (filter.TrailingSteps is { Length: > 0 } && current.Count > 0)
            current = EvaluateSteps(current, filter.TrailingSteps);

        return XmlXPathValue.FromNodeSet(current);
    }

    private IReadOnlyList<XmlXPathNode> EvaluateLocationPath(XPathLocationPathExpr loc, XmlXPathNode contextNode)
    {
        XmlXPathNode startNode = loc.IsAbsolute ? _document.RootNode : contextNode;
        if (loc.Steps.Length == 0)
            return [startNode];

        return EvaluateStepsFromSingleNode(startNode, loc.Steps);
    }

    private IReadOnlyList<XmlXPathNode> EvaluateStepsFromSingleNode(XmlXPathNode startNode, XPathStep[] steps)
    {
        int startStep = 0;
        List<XmlXPathNode> current;

        if (steps.Length >= 2 &&
            steps[0].Axis == XPathAxis.DescendantOrSelf &&
            steps[0].NodeTest.Kind == XPathNodeTestKind.AnyNode &&
            steps[0].Predicates.Length == 0 &&
            steps[1].Axis is XPathAxis.Child or XPathAxis.Attribute)
        {
            bool isFinal = steps.Length == 2;
            current = isFinal ? new List<XmlXPathNode>(8) : RentScratchList(8);
            EvaluateFusedDescendantStep(startNode, steps[1], current);
            startStep = 2;
        }
        else
        {
            bool isFinal = steps.Length == 1;
            current = isFinal ? new List<XmlXPathNode>(8) : RentScratchList(8);
            EvaluateSingleStepFromNode(startNode, steps[0], current);
            startStep = 1;
        }

        if (current.Count == 0)
        {
            if (startStep < steps.Length)
                ReturnScratchList(current);
            return Array.Empty<XmlXPathNode>();
        }

        for (int s = startStep; s < steps.Length; s++)
        {
            bool isFinal = s == steps.Length - 1;
            List<XmlXPathNode> next = isFinal ? new List<XmlXPathNode>(Math.Max(4, current.Count)) : RentScratchList(Math.Max(4, current.Count));
            EvaluateSingleStep(current, steps[s], next);
            ReturnScratchList(current);
            current = next;
            if (current.Count == 0)
            {
                if (!isFinal)
                    ReturnScratchList(current);
                return Array.Empty<XmlXPathNode>();
            }
        }

        return current;
    }

    private IReadOnlyList<XmlXPathNode> EvaluateSteps(IReadOnlyList<XmlXPathNode> initial, XPathStep[] steps)
    {
        if (initial.Count == 1)
            return EvaluateStepsFromSingleNode(initial[0], steps);

        List<XmlXPathNode>? ownedScratch = null;
        IReadOnlyList<XmlXPathNode> current = initial;
        for (int s = 0; s < steps.Length; s++)
        {
            bool isFinal = s == steps.Length - 1;
            List<XmlXPathNode> next = isFinal ? new List<XmlXPathNode>(Math.Max(4, current.Count)) : RentScratchList(Math.Max(4, current.Count));
            EvaluateSingleStep(current, steps[s], next);
            if (ownedScratch is not null)
                ReturnScratchList(ownedScratch);
            ownedScratch = isFinal ? null : next;
            current = next;
            if (current.Count == 0)
            {
                if (ownedScratch is not null)
                    ReturnScratchList(ownedScratch);
                return Array.Empty<XmlXPathNode>();
            }
        }
        return current;
    }

    private void EvaluateFusedDescendantStep(XmlXPathNode origin, XPathStep step, List<XmlXPathNode> destination)
    {
        if (!ReferenceEquals(origin.OwnerDocument, _document))
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidType,
                "CXML_XPATH_DOCUMENT_MISMATCH",
                "XPath node belongs to a different XmlXPathDocument instance.");
        }

        if (origin.NamespaceOrdinal >= 0)
            return;

        int originOrder = origin.DocumentOrder;
        ref readonly XmlXPathDocument.NodeRecord originRec = ref _document.GetRecord(originOrder);
        if (originRec.Kind is not (XmlXPathNodeKind.Root or XmlXPathNodeKind.Element))
            return;

        if (step.Axis == XPathAxis.Child)
        {
            if (step.Predicates.Length == 0)
            {
                CollectAxisNodes(origin, XPathAxis.Descendant, step.NodeTest, destination);
                return;
            }

            List<XmlXPathNode> perOrigin = RentScratchList(8);
            try
            {
                int end = originRec.SubtreeEnd;
                for (int i = originOrder; i < end; i++)
                {
                    ref readonly XmlXPathDocument.NodeRecord rec = ref _document.GetRecord(i);
                    if (rec.Kind is not (XmlXPathNodeKind.Root or XmlXPathNodeKind.Element) || rec.FirstChild < 0)
                        continue;

                    perOrigin.Clear();
                    int child = rec.FirstChild;
                    while (child >= 0)
                    {
                        ChargeSteps(1);
                        var candidate = new XmlXPathNode(_document, child);
                        if (MatchesNodeTest(candidate, step.NodeTest, XmlXPathNodeKind.Element))
                        {
                            perOrigin.Add(candidate);
                            EnsureNodeSetLimit(perOrigin.Count);
                        }
                        child = _document.GetRecord(child).NextSibling;
                    }

                    if (perOrigin.Count > 0)
                        ApplyPredicatesAndAppend(ref perOrigin, step.Predicates, destination);

                    EnsureNodeSetLimit(destination.Count);
                }
            }
            finally
            {
                ReturnScratchList(perOrigin);
            }

            if (destination.Count > 1)
                DeduplicateAndSortInPlace(destination);
            return;
        }

        // Fused descendant-or-self::node()/attribute::T
        List<XmlXPathNode>? attrScratch = step.Predicates.Length > 0 ? RentScratchList(8) : null;
        try
        {
            int end = originRec.SubtreeEnd;
            for (int i = originOrder; i < end; i++)
            {
                ref readonly XmlXPathDocument.NodeRecord rec = ref _document.GetRecord(i);
                if (rec.Kind != XmlXPathNodeKind.Element || rec.AttributeCount == 0)
                    continue;

                int attrEnd = rec.FirstAttribute + rec.AttributeCount;
                if (attrScratch is null)
                {
                    for (int a = rec.FirstAttribute; a < attrEnd; a++)
                    {
                        ChargeSteps(1);
                        var candidate = new XmlXPathNode(_document, a);
                        if (MatchesNodeTest(candidate, step.NodeTest, XmlXPathNodeKind.Attribute))
                        {
                            destination.Add(candidate);
                            EnsureNodeSetLimit(destination.Count);
                        }
                    }
                }
                else
                {
                    attrScratch.Clear();
                    for (int a = rec.FirstAttribute; a < attrEnd; a++)
                    {
                        ChargeSteps(1);
                        var candidate = new XmlXPathNode(_document, a);
                        if (MatchesNodeTest(candidate, step.NodeTest, XmlXPathNodeKind.Attribute))
                        {
                            attrScratch.Add(candidate);
                            EnsureNodeSetLimit(attrScratch.Count);
                        }
                    }

                    if (attrScratch.Count > 0)
                        ApplyPredicatesAndAppend(ref attrScratch, step.Predicates, destination);

                    EnsureNodeSetLimit(destination.Count);
                }
            }
        }
        finally
        {
            if (attrScratch is not null)
                ReturnScratchList(attrScratch);
        }
    }

    private void EvaluateSingleStepFromNode(XmlXPathNode origin, XPathStep step, List<XmlXPathNode> destination)
    {
        if (step.Predicates.Length == 0)
        {
            CollectAxisNodes(origin, step.Axis, step.NodeTest, destination);
            if (step.IsReverseAxis && destination.Count > 1)
                destination.Reverse();
            return;
        }

        List<XmlXPathNode> perOrigin = RentScratchList(8);
        try
        {
            CollectAxisNodes(origin, step.Axis, step.NodeTest, perOrigin);
            if (perOrigin.Count > 0)
                ApplyPredicatesAndAppend(ref perOrigin, step.Predicates, destination);
        }
        finally
        {
            ReturnScratchList(perOrigin);
        }

        if (step.IsReverseAxis && destination.Count > 1)
            destination.Reverse();
    }

    private void EvaluateSingleStep(IReadOnlyList<XmlXPathNode> inputs, XPathStep step, List<XmlXPathNode> destination)
    {
        if (inputs.Count == 1)
        {
            EvaluateSingleStepFromNode(inputs[0], step, destination);
            return;
        }

        if (step.Predicates.Length == 0)
        {
            for (int i = 0; i < inputs.Count; i++)
            {
                CollectAxisNodes(inputs[i], step.Axis, step.NodeTest, destination);
                EnsureNodeSetLimit(destination.Count);
            }

            if (destination.Count > 1)
                DeduplicateAndSortInPlace(destination);
            return;
        }

        List<XmlXPathNode> perOrigin = RentScratchList(8);
        try
        {
            for (int i = 0; i < inputs.Count; i++)
            {
                perOrigin.Clear();
                CollectAxisNodes(inputs[i], step.Axis, step.NodeTest, perOrigin);
                if (perOrigin.Count > 0)
                    ApplyPredicatesAndAppend(ref perOrigin, step.Predicates, destination);
                EnsureNodeSetLimit(destination.Count);
            }
        }
        finally
        {
            ReturnScratchList(perOrigin);
        }

        if (destination.Count > 1)
            DeduplicateAndSortInPlace(destination);
    }

    private void ApplyPredicatesAndAppend(ref List<XmlXPathNode> candidates, XPathExpr[] predicates, List<XmlXPathNode> destination)
    {
        for (int p = 0; p < predicates.Length - 1 && candidates.Count > 0; p++)
        {
            List<XmlXPathNode> next = RentScratchList(candidates.Count);
            ApplyPredicate(candidates, predicates[p], next);
            ReturnScratchList(candidates);
            candidates = next;
        }

        if (candidates.Count > 0)
            ApplyPredicate(candidates, predicates[^1], destination);
    }

    private void ApplyPredicate(List<XmlXPathNode> candidates, XPathExpr predicate, List<XmlXPathNode> destination)
    {
        int total = candidates.Count;
        for (int i = 0; i < total; i++)
        {
            XmlXPathNode node = candidates[i];
            int pos = i + 1;
            XmlXPathValue predVal = Evaluate(predicate, node, pos, total);
            bool keep = predVal.Kind == XmlXPathValueKind.Number
                ? predVal.AsNumber() == pos
                : predVal.AsBoolean();
            if (keep)
                destination.Add(node);
        }
    }

    private void CollectAxisNodes(XmlXPathNode origin, XPathAxis axis, in XPathNodeTest test, List<XmlXPathNode> destination)
    {
        if (!ReferenceEquals(origin.OwnerDocument, _document))
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidType,
                "CXML_XPATH_DOCUMENT_MISMATCH",
                "XPath node belongs to a different XmlXPathDocument instance.");
        }

        int originOrder = origin.DocumentOrder;
        bool originIsNs = origin.NamespaceOrdinal >= 0;
        XmlXPathNodeKind principalKind = axis switch
        {
            XPathAxis.Attribute => XmlXPathNodeKind.Attribute,
            XPathAxis.Namespace => XmlXPathNodeKind.Namespace,
            _ => XmlXPathNodeKind.Element,
        };

        switch (axis)
        {
            case XPathAxis.Self:
                ChargeSteps(1);
                if (MatchesNodeTest(origin, test, principalKind))
                    destination.Add(origin);
                break;

            case XPathAxis.Parent:
                ChargeSteps(1);
                if (origin.Parent is { } parentNode && MatchesNodeTest(parentNode, test, principalKind))
                    destination.Add(parentNode);
                break;

            case XPathAxis.Child:
            {
                if (originIsNs)
                    break;
                int child = _document.GetRecord(originOrder).FirstChild;
                while (child >= 0)
                {
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, child);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                    child = _document.GetRecord(child).NextSibling;
                }
                break;
            }

            case XPathAxis.Attribute:
            {
                if (originIsNs || _document.GetRecord(originOrder).Kind != XmlXPathNodeKind.Element)
                    break;
                ref readonly XmlXPathDocument.NodeRecord rec = ref _document.GetRecord(originOrder);
                int end = rec.FirstAttribute + rec.AttributeCount;
                for (int a = rec.FirstAttribute; a < end; a++)
                {
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, a);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                }
                break;
            }

            case XPathAxis.Namespace:
            {
                if (originIsNs || _document.GetRecord(originOrder).Kind != XmlXPathNodeKind.Element)
                    break;
                int nsCount = _document.GetElementNamespaces(originOrder).Length;
                for (int n = 0; n < nsCount; n++)
                {
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, originOrder, n);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                }
                break;
            }

            case XPathAxis.Descendant:
            case XPathAxis.DescendantOrSelf:
            {
                if (axis == XPathAxis.DescendantOrSelf)
                {
                    ChargeSteps(1);
                    if (MatchesNodeTest(origin, test, principalKind))
                        destination.Add(origin);
                }

                if (originIsNs)
                    break;

                ref readonly XmlXPathDocument.NodeRecord rec = ref _document.GetRecord(originOrder);
                if (rec.Kind is not (XmlXPathNodeKind.Root or XmlXPathNodeKind.Element))
                    break;

                int start = originOrder + 1 + rec.AttributeCount;
                int end = rec.SubtreeEnd;
                for (int i = start; i < end; i++)
                {
                    ref readonly XmlXPathDocument.NodeRecord candRec = ref _document.GetRecord(i);
                    if (candRec.Kind == XmlXPathNodeKind.Attribute)
                        continue;
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, i);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                }
                break;
            }

            case XPathAxis.Ancestor:
            case XPathAxis.AncestorOrSelf:
            {
                // Reverse axis: emit closest ancestor first (position 1 = self or immediate parent).
                if (axis == XPathAxis.AncestorOrSelf)
                {
                    ChargeSteps(1);
                    if (MatchesNodeTest(origin, test, principalKind))
                        destination.Add(origin);
                }

                int anc = originIsNs ? originOrder : _document.GetRecord(originOrder).Parent;
                while (anc >= 0)
                {
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, anc);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                    anc = _document.GetRecord(anc).Parent;
                }
                break;
            }

            case XPathAxis.FollowingSibling:
            {
                // Attribute and namespace nodes have no siblings (XPath 1.0 §2.2).
                if (originIsNs || _document.GetRecord(originOrder).Kind == XmlXPathNodeKind.Attribute)
                    break;
                int sib = _document.GetRecord(originOrder).NextSibling;
                while (sib >= 0)
                {
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, sib);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                    sib = _document.GetRecord(sib).NextSibling;
                }
                break;
            }

            case XPathAxis.PrecedingSibling:
            {
                // Reverse axis: closest preceding sibling first.
                if (originIsNs || _document.GetRecord(originOrder).Kind == XmlXPathNodeKind.Attribute)
                    break;
                int sib = _document.GetRecord(originOrder).PreviousSibling;
                while (sib >= 0)
                {
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, sib);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                    sib = _document.GetRecord(sib).PreviousSibling;
                }
                break;
            }

            case XPathAxis.Following:
            {
                // All nodes after origin's subtree (excluding attributes and namespaces).
                // For an attribute/namespace node, its owner element's children follow it!
                int startScan;
                if (originIsNs || _document.GetRecord(originOrder).Kind == XmlXPathNodeKind.Attribute)
                {
                    int ownerOrder = originIsNs ? originOrder : _document.GetRecord(originOrder).Parent;
                    ref readonly XmlXPathDocument.NodeRecord ownerRec = ref _document.GetRecord(ownerOrder);
                    startScan = ownerOrder + 1 + ownerRec.AttributeCount;
                }
                else
                {
                    startScan = _document.GetRecord(originOrder).SubtreeEnd;
                }

                int total = _document.NodeCount;
                for (int i = startScan; i < total; i++)
                {
                    if (_document.GetRecord(i).Kind == XmlXPathNodeKind.Attribute)
                        continue;
                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, i);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                }
                break;
            }

            case XPathAxis.Preceding:
            {
                // Reverse axis: all nodes before origin, excluding ancestors, attributes, and namespaces.
                int limitOrder = originIsNs
                    ? originOrder
                    : (_document.GetRecord(originOrder).Kind == XmlXPathNodeKind.Attribute
                        ? _document.GetRecord(originOrder).Parent
                        : originOrder);

                for (int i = limitOrder - 1; i >= 1; i--)
                {
                    ref readonly XmlXPathDocument.NodeRecord rec = ref _document.GetRecord(i);
                    if (rec.Kind == XmlXPathNodeKind.Attribute)
                        continue;
                    // Skip ancestors (any element whose subtree encompasses limitOrder).
                    if (rec.Kind == XmlXPathNodeKind.Element && rec.SubtreeEnd > limitOrder)
                        continue;

                    ChargeSteps(1);
                    var candidate = new XmlXPathNode(_document, i);
                    if (MatchesNodeTest(candidate, test, principalKind))
                    {
                        destination.Add(candidate);
                        EnsureNodeSetLimit(destination.Count);
                    }
                }
                break;
            }
        }
    }

    private static bool MatchesNodeTest(XmlXPathNode node, in XPathNodeTest test, XmlXPathNodeKind principalKind)
    {
        switch (test.Kind)
        {
            case XPathNodeTestKind.AnyNode:
                return true;

            case XPathNodeTestKind.Text:
                return node.Kind == XmlXPathNodeKind.Text;

            case XPathNodeTestKind.Comment:
                return node.Kind == XmlXPathNodeKind.Comment;

            case XPathNodeTestKind.ProcessingInstruction:
                if (node.Kind != XmlXPathNodeKind.ProcessingInstruction)
                    return false;
                return test.PiTarget is null || string.Equals(node.LocalName, test.PiTarget, StringComparison.Ordinal);

            case XPathNodeTestKind.PrincipalWildcard:
                return node.Kind == principalKind;

            case XPathNodeTestKind.NamespaceWildcard:
                return node.Kind == principalKind &&
                    principalKind != XmlXPathNodeKind.Namespace &&
                    string.Equals(node.NamespaceUri, test.NamespaceUri, StringComparison.Ordinal);

            case XPathNodeTestKind.ExpandedName:
                if (node.Kind != principalKind)
                    return false;
                if (principalKind == XmlXPathNodeKind.Namespace)
                    return test.NamespaceUri.Length == 0 && string.Equals(node.LocalName, test.LocalName, StringComparison.Ordinal);
                return string.Equals(node.LocalName, test.LocalName, StringComparison.Ordinal) &&
                    string.Equals(node.NamespaceUri, test.NamespaceUri, StringComparison.Ordinal);

            default:
                return false;
        }
    }

    private readonly void DeduplicateAndSortInPlace(List<XmlXPathNode> nodes)
    {
        // Fast path: check if all non-namespace nodes can be deduplicated using a pooled bitset.
        bool hasNamespaceNodes = false;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].NamespaceOrdinal >= 0)
            {
                hasNamespaceNodes = true;
                break;
            }
        }

        if (!hasNamespaceNodes)
        {
            int wordCount = (_document.NodeCount + 63) >> 6;
            ulong[] bits = ArrayPool<ulong>.Shared.Rent(wordCount);
            try
            {
                Array.Clear(bits, 0, wordCount);
                int uniqueCount = 0;
                int minOrder = int.MaxValue;
                int maxOrder = -1;

                for (int i = 0; i < nodes.Count; i++)
                {
                    int ord = nodes[i].DocumentOrder;
                    int wordIdx = ord >> 6;
                    ulong mask = 1UL << (ord & 63);
                    if ((bits[wordIdx] & mask) == 0)
                    {
                        bits[wordIdx] |= mask;
                        uniqueCount++;
                        if (ord < minOrder) minOrder = ord;
                        if (ord > maxOrder) maxOrder = ord;
                    }
                }

                // If sparse, compact in-place and sort; if dense, emit straight from bitset in O(words)!
                if (uniqueCount <= 32 || uniqueCount * 4 < (maxOrder - minOrder + 1))
                {
                    if (uniqueCount < nodes.Count)
                    {
                        Array.Clear(bits, 0, wordCount);
                        int writeIdx = 0;
                        for (int i = 0; i < nodes.Count; i++)
                        {
                            int ord = nodes[i].DocumentOrder;
                            int wordIdx = ord >> 6;
                            ulong mask = 1UL << (ord & 63);
                            if ((bits[wordIdx] & mask) == 0)
                            {
                                bits[wordIdx] |= mask;
                                nodes[writeIdx++] = nodes[i];
                            }
                        }
                        nodes.RemoveRange(writeIdx, nodes.Count - writeIdx);
                    }
                    nodes.Sort(static (a, b) => a.CompareTo(b));
                    return;
                }

                nodes.Clear();
                int startWord = minOrder >> 6;
                int endWord = maxOrder >> 6;
                for (int w = startWord; w <= endWord; w++)
                {
                    ulong word = bits[w];
                    while (word != 0)
                    {
                        int tz = System.Numerics.BitOperations.TrailingZeroCount(word);
                        nodes.Add(new XmlXPathNode(_document, (w << 6) + tz));
                        word &= word - 1;
                    }
                }
                return;
            }
            finally
            {
                ArrayPool<ulong>.Shared.Return(bits, clearArray: true);
            }
        }

        // General path (includes Namespace nodes): sort then linear in-place dedup.
        nodes.Sort(static (a, b) => a.CompareTo(b));
        int dedupWrite = 1;
        XmlXPathNode prev = nodes[0];
        for (int i = 1; i < nodes.Count; i++)
        {
            if (!nodes[i].Equals(prev))
            {
                prev = nodes[i];
                nodes[dedupWrite++] = prev;
            }
        }
        if (dedupWrite < nodes.Count)
            nodes.RemoveRange(dedupWrite, nodes.Count - dedupWrite);
    }

    private readonly List<XmlXPathNode> MergeUnion(IReadOnlyList<XmlXPathNode> left, IReadOnlyList<XmlXPathNode> right)
    {
        int cap = Math.Min(left.Count + right.Count, _options.MaxResultNodes);
        var merged = new List<XmlXPathNode>(cap);
        int i = 0;
        int j = 0;
        while (i < left.Count && j < right.Count)
        {
            int cmp = left[i].CompareTo(right[j]);
            if (cmp < 0)
            {
                merged.Add(left[i++]);
            }
            else if (cmp > 0)
            {
                merged.Add(right[j++]);
            }
            else
            {
                merged.Add(left[i++]);
                j++;
            }
            EnsureNodeSetLimit(merged.Count);
        }
        while (i < left.Count)
        {
            merged.Add(left[i++]);
            EnsureNodeSetLimit(merged.Count);
        }
        while (j < right.Count)
        {
            merged.Add(right[j++]);
            EnsureNodeSetLimit(merged.Count);
        }
        return merged;
    }

    private XmlXPathValue EvaluateFunction(XPathFunctionCallExpr fn, XmlXPathNode contextNode, int position, int size)
    {
        // Extension functions take precedence when namespace-qualified.
        if (fn.NamespaceUri.Length > 0)
        {
            XmlXPathValue[] extArgs = EvaluateArgsArray(fn.Arguments, contextNode, position, size);
            if (_context.TryInvokeFunction(fn.NamespaceUri, fn.LocalName, extArgs, contextNode, out XmlXPathValue extResult))
                return extResult;
            throw XmlXPathException.Create(
                XmlXPathFailureKind.UnknownFunction,
                "CXML_XPATH_UNKNOWN_FUNCTION",
                $"Unknown XPath function '{{{fn.NamespaceUri}}}{fn.LocalName}()'.");
        }

        int argCount = fn.Arguments.Length;

        // Core W3C XPath 1.0 library (27 functions) + XSLT/Schematron current() — zero XmlXPathValue[] allocations.
        switch (fn.LocalName)
        {
            // --- Node-set functions (7) + current() ---
            case "last":
                RequireArgCount(fn.LocalName, argCount, 0, 0);
                return XmlXPathValue.FromNumber(size);

            case "position":
                RequireArgCount(fn.LocalName, argCount, 0, 0);
                return XmlXPathValue.FromNumber(position);

            case "count":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromNumber(Evaluate(fn.Arguments[0], contextNode, position, size).AsNodeSet().Count);

            case "id":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return EvaluateIdFunction(Evaluate(fn.Arguments[0], contextNode, position, size));

            case "local-name":
            {
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                if (!TryGetFirstNodeOrContext(fn.Arguments, contextNode, position, size, out XmlXPathNode target))
                    return XmlXPathValue.FromString(string.Empty);
                return XmlXPathValue.FromString(target.LocalName);
            }

            case "namespace-uri":
            {
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                if (!TryGetFirstNodeOrContext(fn.Arguments, contextNode, position, size, out XmlXPathNode target))
                    return XmlXPathValue.FromString(string.Empty);
                return XmlXPathValue.FromString(target.NamespaceUri);
            }

            case "name":
            {
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                if (!TryGetFirstNodeOrContext(fn.Arguments, contextNode, position, size, out XmlXPathNode target))
                    return XmlXPathValue.FromString(string.Empty);
                return XmlXPathValue.FromString(target.Name);
            }

            case "current":
                RequireArgCount(fn.LocalName, argCount, 0, 0);
                return XmlXPathValue.FromNode(_outerCurrentNode);

            // --- String functions (10) ---
            case "string":
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                return XmlXPathValue.FromString(argCount == 0
                    ? GetNodeStringValue(contextNode)
                    : ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size)));

            case "concat":
            {
                if (argCount < 2)
                {
                    throw XmlXPathException.Create(
                        XmlXPathFailureKind.InvalidArgumentCount,
                        "CXML_XPATH_INVALID_ARG_COUNT",
                        "Function 'concat' requires at least 2 arguments.");
                }
                if (argCount == 2)
                {
                    string s0 = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                    string s1 = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                    long totalLen = (long)s0.Length + s1.Length;
                    EnsureStringLengthLimit(totalLen);
                    if (s0.Length == 0)
                        return XmlXPathValue.FromString(s1);
                    if (s1.Length == 0)
                        return XmlXPathValue.FromString(s0);
                    ChargeStringChars(totalLen);
                    return XmlXPathValue.FromString(string.Concat(s0, s1));
                }
                if (argCount == 3)
                {
                    string s0 = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                    string s1 = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                    string s2 = ValueAsString(Evaluate(fn.Arguments[2], contextNode, position, size));
                    long totalLen = (long)s0.Length + s1.Length + s2.Length;
                    EnsureStringLengthLimit(totalLen);
                    int nonEmpty = (s0.Length > 0 ? 1 : 0) + (s1.Length > 0 ? 1 : 0) + (s2.Length > 0 ? 1 : 0);
                    if (nonEmpty == 0)
                        return XmlXPathValue.FromString(string.Empty);
                    if (nonEmpty == 1)
                        return XmlXPathValue.FromString(s0.Length > 0 ? s0 : s1.Length > 0 ? s1 : s2);
                    ChargeStringChars(totalLen);
                    return XmlXPathValue.FromString(string.Concat(s0, s1, s2));
                }
                var sb = new StringBuilder();
                long cumulativeLen = 0;
                for (int i = 0; i < argCount; i++)
                {
                    ChargeSteps(1);
                    string part = ValueAsString(Evaluate(fn.Arguments[i], contextNode, position, size));
                    cumulativeLen += part.Length;
                    EnsureCanAllocateStringChars(cumulativeLen);
                    sb.Append(part);
                }
                if (sb.Length == 0)
                    return XmlXPathValue.FromString(string.Empty);
                ChargeStringChars(sb.Length);
                return XmlXPathValue.FromString(sb.ToString());
            }

            case "starts-with":
            {
                RequireArgCount(fn.LocalName, argCount, 2, 2);
                string s0 = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                string s1 = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                return XmlXPathValue.FromBoolean(s0.StartsWith(s1, StringComparison.Ordinal));
            }

            case "contains":
            {
                RequireArgCount(fn.LocalName, argCount, 2, 2);
                string s0 = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                string s1 = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                return XmlXPathValue.FromBoolean(s0.Contains(s1, StringComparison.Ordinal));
            }

            case "substring-before":
            {
                RequireArgCount(fn.LocalName, argCount, 2, 2);
                string s = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                string needle = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                int idx = s.IndexOf(needle, StringComparison.Ordinal);
                if (idx <= 0)
                    return XmlXPathValue.FromString(string.Empty);
                ChargeStringChars(idx);
                return XmlXPathValue.FromString(s[..idx]);
            }

            case "substring-after":
            {
                RequireArgCount(fn.LocalName, argCount, 2, 2);
                string s = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                string needle = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                int idx = s.IndexOf(needle, StringComparison.Ordinal);
                if (idx < 0)
                    return XmlXPathValue.FromString(string.Empty);
                int after = idx + needle.Length;
                if (after == 0)
                {
                    EnsureStringLengthLimit(s.Length);
                    return XmlXPathValue.FromString(s);
                }
                if (after >= s.Length)
                    return XmlXPathValue.FromString(string.Empty);
                int len = s.Length - after;
                ChargeStringChars(len);
                return XmlXPathValue.FromString(s[after..]);
            }

            case "substring":
            {
                RequireArgCount(fn.LocalName, argCount, 2, 3);
                string s = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                double start = ValueAsNumber(Evaluate(fn.Arguments[1], contextNode, position, size));
                double? len = argCount == 3 ? ValueAsNumber(Evaluate(fn.Arguments[2], contextNode, position, size)) : null;
                return XmlXPathValue.FromString(EvaluateSubstring(s, start, len));
            }

            case "string-length":
            {
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                string s = argCount == 0
                    ? GetNodeStringValue(contextNode)
                    : ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                return XmlXPathValue.FromNumber(CountUnicodeScalars(s));
            }

            case "normalize-space":
            {
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                string s = argCount == 0
                    ? GetNodeStringValue(contextNode)
                    : ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                return XmlXPathValue.FromString(NormalizeSpace(s));
            }

            case "translate":
            {
                RequireArgCount(fn.LocalName, argCount, 3, 3);
                string s = ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size));
                string from = ValueAsString(Evaluate(fn.Arguments[1], contextNode, position, size));
                string to = ValueAsString(Evaluate(fn.Arguments[2], contextNode, position, size));
                return XmlXPathValue.FromString(EvaluateTranslate(s, from, to));
            }

            // --- Boolean functions (5) ---
            case "boolean":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromBoolean(Evaluate(fn.Arguments[0], contextNode, position, size).AsBoolean());

            case "not":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromBoolean(!Evaluate(fn.Arguments[0], contextNode, position, size).AsBoolean());

            case "true":
                RequireArgCount(fn.LocalName, argCount, 0, 0);
                return XmlXPathValue.FromBoolean(true);

            case "false":
                RequireArgCount(fn.LocalName, argCount, 0, 0);
                return XmlXPathValue.FromBoolean(false);

            case "lang":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromBoolean(EvaluateLang(contextNode, ValueAsString(Evaluate(fn.Arguments[0], contextNode, position, size))));

            // --- Number functions (5) ---
            case "number":
                RequireArgCount(fn.LocalName, argCount, 0, 1);
                return XmlXPathValue.FromNumber(argCount == 0
                    ? XmlXPathValue.StringToNumber(GetNodeStringValue(contextNode))
                    : ValueAsNumber(Evaluate(fn.Arguments[0], contextNode, position, size)));

            case "sum":
            {
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                IReadOnlyList<XmlXPathNode> nodes = Evaluate(fn.Arguments[0], contextNode, position, size).AsNodeSet();
                double total = 0.0;
                for (int i = 0; i < nodes.Count; i++)
                {
                    ChargeSteps(1);
                    total += XmlXPathValue.StringToNumber(GetNodeStringValue(nodes[i]));
                }
                return XmlXPathValue.FromNumber(total);
            }

            case "floor":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromNumber(Math.Floor(ValueAsNumber(Evaluate(fn.Arguments[0], contextNode, position, size))));

            case "ceiling":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromNumber(Math.Ceiling(ValueAsNumber(Evaluate(fn.Arguments[0], contextNode, position, size))));

            case "round":
                RequireArgCount(fn.LocalName, argCount, 1, 1);
                return XmlXPathValue.FromNumber(XPathRound(ValueAsNumber(Evaluate(fn.Arguments[0], contextNode, position, size))));

            default:
            {
                // Allow caller-registered unqualified extension functions such as XMLDSig here().
                XmlXPathValue[] customArgs = EvaluateArgsArray(fn.Arguments, contextNode, position, size);
                if (_context.TryInvokeFunction(string.Empty, fn.LocalName, customArgs, contextNode, out XmlXPathValue customResult))
                    return customResult;
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.UnknownFunction,
                    "CXML_XPATH_UNKNOWN_FUNCTION",
                    $"Unknown XPath function '{fn.LocalName}()'.");
            }
        }
    }

    private XmlXPathValue[] EvaluateArgsArray(XPathExpr[] argExprs, XmlXPathNode contextNode, int position, int size)
    {
        if (argExprs.Length == 0)
            return Array.Empty<XmlXPathValue>();

        var args = new XmlXPathValue[argExprs.Length];
        for (int i = 0; i < argExprs.Length; i++)
            args[i] = Evaluate(argExprs[i], contextNode, position, size);
        return args;
    }

    private XmlXPathValue EvaluateIdFunction(XmlXPathValue arg)
    {
        var matches = new List<XmlXPathNode>(4);
        if (arg.Kind == XmlXPathValueKind.NodeSet)
        {
            IReadOnlyList<XmlXPathNode> nodes = arg.AsNodeSet();
            for (int i = 0; i < nodes.Count; i++)
                CollectIdsFromString(GetNodeStringValue(nodes[i]), matches);
        }
        else
        {
            CollectIdsFromString(ValueAsString(arg), matches);
        }

        if (matches.Count == 0)
            return XmlXPathValue.FromNodeSet(Array.Empty<XmlXPathNode>());
        if (matches.Count > 1)
            DeduplicateAndSortInPlace(matches);
        return XmlXPathValue.FromNodeSet(matches);
    }

    private void CollectIdsFromString(string text, List<XmlXPathNode> destination)
    {
        ReadOnlySpan<char> span = text.AsSpan();
        foreach (Range range in span.SplitAny(XmlWhitespace.CharSearchValues))
        {
            ReadOnlySpan<char> token = span[range];
            if (token.IsEmpty)
                continue;
            ChargeSteps(1);
            if (_document.TryFindElementById(token, out int elemOrder))
            {
                destination.Add(new XmlXPathNode(_document, elemOrder));
                EnsureNodeSetLimit(destination.Count);
            }
        }
    }

    private bool TryGetFirstNodeOrContext(XPathExpr[] argExprs, XmlXPathNode contextNode, int position, int size, out XmlXPathNode target)
    {
        if (argExprs.Length == 0)
        {
            target = contextNode;
            return true;
        }
        IReadOnlyList<XmlXPathNode> nodes = Evaluate(argExprs[0], contextNode, position, size).AsNodeSet();
        if (nodes.Count == 0)
        {
            target = default;
            return false;
        }
        target = nodes[0];
        return true;
    }

    private static void RequireArgCount(string name, int actual, int min, int max)
    {
        if (actual < min || actual > max)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidArgumentCount,
                "CXML_XPATH_INVALID_ARG_COUNT",
                string.Create(CultureInfo.InvariantCulture, $"XPath function '{name}()' expects between {min} and {max} argument(s), got {actual}."));
        }
    }

    internal static double XPathRound(double num)
    {
        if (double.IsNaN(num) || double.IsInfinity(num) || num == 0.0)
            return num;
        if (num >= -0.5 && num < 0.0)
            return -0.0;
        double floor = Math.Floor(num);
        return (num - floor) >= 0.5 ? floor + 1.0 : floor;
    }

    private static int CountUnicodeScalars(string s)
    {
        ReadOnlySpan<char> span = s.AsSpan();
        int count = 0;
        while (!span.IsEmpty)
        {
            int idx = span.IndexOfAnyInRange('\uD800', '\uDFFF');
            if (idx < 0)
                return count + span.Length;

            count += idx + 1;
            int step = char.IsHighSurrogate(span[idx]) && idx + 1 < span.Length && char.IsLowSurrogate(span[idx + 1]) ? 2 : 1;
            span = span[(idx + step)..];
        }
        return count;
    }

    private string EvaluateSubstring(string s, double rawStart, double? rawLen)
    {
        if (s.Length == 0 || double.IsNaN(rawStart))
            return string.Empty;

        double start = XPathRound(rawStart);
        double endExclusive;
        if (rawLen.HasValue)
        {
            if (double.IsNaN(rawLen.Value))
                return string.Empty;
            double len = XPathRound(rawLen.Value);
            endExclusive = start + len;
            if (double.IsNaN(endExclusive))
                return string.Empty; // e.g., -Infinity + +Infinity
        }
        else
        {
            endExclusive = double.PositiveInfinity;
        }

        if (double.IsPositiveInfinity(start) || endExclusive <= 1.0)
            return string.Empty;

        ReadOnlySpan<char> span = s.AsSpan();
        if (span.IndexOfAnyInRange('\uD800', '\uDFFF') < 0)
        {
            int startIdx = start <= 1.0 ? 0 : (start - 1.0 >= s.Length ? s.Length : (int)(start - 1.0));
            int endIdx = double.IsPositiveInfinity(endExclusive) || endExclusive - 1.0 >= s.Length
                ? s.Length
                : (int)(endExclusive - 1.0);
            if (endIdx <= startIdx)
                return string.Empty;
            int outLen = endIdx - startIdx;
            EnsureStringLengthLimit(outLen);
            if (startIdx == 0 && endIdx == s.Length)
                return s;
            ChargeStringChars(outLen);
            return s.Substring(startIdx, outLen);
        }

        int pos = 1; // 1-based Unicode scalar index per XPath 1.0 §4.2
        int charStart = -1;
        int charEnd = s.Length;
        int offset = 0;
        int stepCounter = 0;
        while (offset < span.Length)
        {
            if ((stepCounter & 63) == 63)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                ChargeSteps(1);
            }
            stepCounter++;

            if (pos >= start && charStart < 0)
                charStart = offset;
            if (pos >= endExclusive)
            {
                charEnd = offset;
                break;
            }

            if (Rune.DecodeFromUtf16(span[offset..], out _, out int consumed) != OperationStatus.Done)
                consumed = 1;
            offset += consumed;
            pos++;
        }

        if (charStart < 0 || charEnd <= charStart)
            return string.Empty;
        int subLen = charEnd - charStart;
        EnsureStringLengthLimit(subLen);
        if (charStart == 0 && charEnd == s.Length)
            return s;
        ChargeStringChars(subLen);
        return s.Substring(charStart, subLen);
    }

    private string NormalizeSpace(string s)
    {
        string result = XmlWhitespace.Collapse(s);
        EnsureStringLengthLimit(result.Length);
        if (result.Length > 0 && !ReferenceEquals(result, s))
            ChargeStringChars(result.Length);
        return result;
    }

    private string EvaluateTranslate(string s, string from, string to)
    {
        _context.CancellationToken.ThrowIfCancellationRequested();

        if (s.Length == 0 || from.Length == 0)
        {
            EnsureStringLengthLimit(s.Length);
            return s;
        }

        ReadOnlySpan<char> sSpan = s.AsSpan();
        ReadOnlySpan<char> fromSpan = from.AsSpan();
        ReadOnlySpan<char> toSpan = to.AsSpan();

        if (sSpan.IndexOfAnyInRange('\uD800', '\uDFFF') < 0 &&
            fromSpan.IndexOfAnyInRange('\uD800', '\uDFFF') < 0 &&
            toSpan.IndexOfAnyInRange('\uD800', '\uDFFF') < 0)
        {
            return EvaluateTranslateBmp(s, sSpan, fromSpan, toSpan);
        }

        return EvaluateTranslateRunes(sSpan, fromSpan, toSpan);
    }

    private string EvaluateTranslateBmp(string s, ReadOnlySpan<char> sSpan, ReadOnlySpan<char> fromSpan, ReadOnlySpan<char> toSpan)
    {
        StackBuffer128<int> asciiMapStorage = default;
        Span<int> asciiMap = asciiMapStorage.AsSpan();
        asciiMap.Fill(-1);
        Dictionary<char, int>? nonAsciiMap = null;

        for (int i = 0; i < fromSpan.Length; i++)
        {
            if ((i & 63) == 63)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                ChargeSteps(1);
            }

            char fc = fromSpan[i];
            int mapped = i < toSpan.Length ? toSpan[i] : -2;
            if (fc < 128)
            {
                if (asciiMap[fc] == -1)
                    asciiMap[fc] = mapped;
            }
            else
            {
                nonAsciiMap ??= new Dictionary<char, int>();
                nonAsciiMap.TryAdd(fc, mapped);
            }
        }

        int maxLen = _options.MaxStringLength;
        int bufLen = Math.Min(sSpan.Length, maxLen);
        char[]? rented = bufLen > 256 ? ArrayPool<char>.Shared.Rent(bufLen) : null;
        StackBuffer256<char> destStorage = default;
        Span<char> dest = rented is not null ? rented.AsSpan(0, bufLen) : destStorage.AsSpan();
        try
        {
            int written = 0;
            bool changed = false;
            for (int i = 0; i < sSpan.Length; i++)
            {
                if ((i & 63) == 63)
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                    ChargeSteps(1);
                }

                char c = sSpan[i];
                int mapped;
                if (c < 128)
                    mapped = asciiMap[c];
                else if (nonAsciiMap is not null && nonAsciiMap.TryGetValue(c, out int val))
                    mapped = val;
                else
                    mapped = -1;

                if (mapped == -1)
                {
                    if (written >= maxLen)
                        ThrowStringLengthExceeded(maxLen);
                    dest[written++] = c;
                }
                else if (mapped >= 0)
                {
                    if (written >= maxLen)
                        ThrowStringLengthExceeded(maxLen);
                    char mc = (char)mapped;
                    dest[written++] = mc;
                    if (mc != c)
                        changed = true;
                }
                else
                {
                    changed = true;
                }
            }

            if (written == 0)
                return string.Empty;

            if (!changed && written == sSpan.Length)
                return s;

            ChargeStringChars(written);
            return new string(dest[..written]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    private string EvaluateTranslateRunes(ReadOnlySpan<char> sSpan, ReadOnlySpan<char> fromSpan, ReadOnlySpan<char> toSpan)
    {
        var runeMap = new Dictionary<int, int>();
        SpanRuneEnumerator fromEnum = fromSpan.EnumerateRunes();
        SpanRuneEnumerator toEnum = toSpan.EnumerateRunes();
        bool toHasMore = true;
        int fromIdx = 0;

        while (fromEnum.MoveNext())
        {
            if ((fromIdx & 63) == 63)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                ChargeSteps(1);
            }
            fromIdx++;

            int mapped = -1;
            if (toHasMore && toEnum.MoveNext())
                mapped = toEnum.Current.Value;
            else
                toHasMore = false;

            runeMap.TryAdd(fromEnum.Current.Value, mapped);
        }

        int maxLen = _options.MaxStringLength;
        char[]? rentedOut = null;
        StackBuffer256<char> outBufStorage = default;
        Span<char> outBuf = outBufStorage.AsSpan();
        int written = 0;
        int sIdx = 0;

        try
        {
            foreach (Rune r in sSpan.EnumerateRunes())
            {
                if ((sIdx & 63) == 63)
                {
                    _context.CancellationToken.ThrowIfCancellationRequested();
                    ChargeSteps(1);
                }
                sIdx++;

                Rune outRune;
                if (!runeMap.TryGetValue(r.Value, out int mapped))
                    outRune = r;
                else if (mapped < 0)
                    continue;
                else
                    outRune = new Rune(mapped);

                int needed = outRune.Utf16SequenceLength;
                if (written > maxLen - needed)
                    ThrowStringLengthExceeded(maxLen);

                if (written + needed > outBuf.Length)
                {
                    int newCap = (int)Math.Min(maxLen, Math.Max((long)outBuf.Length * 2, written + needed));
                    char[] next = ArrayPool<char>.Shared.Rent(newCap);
                    outBuf[..written].CopyTo(next);
                    if (rentedOut is not null)
                        ArrayPool<char>.Shared.Return(rentedOut, clearArray: true);
                    rentedOut = next;
                    outBuf = next;
                }

                written += outRune.EncodeToUtf16(outBuf[written..]);
            }

            if (written == 0)
                return string.Empty;

            ChargeStringChars(written);
            return new string(outBuf[..written]);
        }
        finally
        {
            if (rentedOut is not null)
                ArrayPool<char>.Shared.Return(rentedOut, clearArray: true);
        }
    }

    private static bool EvaluateLang(XmlXPathNode contextNode, string targetLang)
    {
        XmlXPathNode? cur = contextNode;
        while (cur is { } node)
        {
            if (node.Kind == XmlXPathNodeKind.Element &&
                node.TryGetElementView(out Dom.XmlElementView elem) &&
                elem.TryGetAttribute("lang", out string? xmlLang, XmlNamespaceContext.XmlNamespaceUri))
            {
                if (string.Equals(xmlLang, targetLang, StringComparison.OrdinalIgnoreCase))
                    return true;
                return xmlLang.Length > targetLang.Length &&
                    xmlLang.StartsWith(targetLang, StringComparison.OrdinalIgnoreCase) &&
                    xmlLang[targetLang.Length] == '-';
            }
            cur = node.Parent;
        }
        return false;
    }
}
