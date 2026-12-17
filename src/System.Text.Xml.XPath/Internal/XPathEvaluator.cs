using System.Buffers;
using System.Globalization;
using System.Text;

namespace System.Text.Xml.XPath.Internal;

/// <summary>Bounded W3C XPath 1.0 evaluator supporting all 13 axes, 27 core functions, <c>current()</c>, and custom resolvers.</summary>
internal struct XPathEvaluator
{
    private readonly XmlXPathDocument _document;
    private readonly XmlXPathContext _context;
    private readonly XmlXPathOptions _options;
    private readonly XmlXPathNode _outerCurrentNode;
    private long _localSteps;
    private int _depth;

    public XPathEvaluator(XmlXPathDocument document, XmlXPathContext context, XmlXPathNode outerCurrentNode)
    {
        _document = document;
        _context = context;
        _options = context.Options;
        _outerCurrentNode = context.CurrentNode ?? outerCurrentNode;
        _localSteps = 0;
        _depth = 0;
    }

    public XmlXPathValue Evaluate(XPathExpr expr, XmlXPathNode contextNode, int position, int size)
    {
        _depth++;
        if (_depth > _options.MaxEvaluationDepth)
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.LimitExceeded,
                "STX_XPATH_LIMIT_EVAL_DEPTH",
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
                        "STX_XPATH_UNKNOWN_VARIABLE",
                        $"XPath variable '${varExpr.LocalName}' is not defined in the evaluation context.");

                case XPathNegateExpr neg:
                    return XmlXPathValue.FromNumber(-Evaluate(neg.Operand, contextNode, position, size).AsNumber());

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
                        "STX_XPATH_UNSUPPORTED_EXPR",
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
                "STX_XPATH_LIMIT_STEPS",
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
                "STX_XPATH_LIMIT_NODES",
                string.Create(CultureInfo.InvariantCulture, $"XPath node-set exceeded maximum node limit of {_options.MaxResultNodes}."));
        }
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
                return XmlXPathValue.FromNumber(left.AsNumber() + right.AsNumber());
            case XPathBinaryOperator.Subtract:
                return XmlXPathValue.FromNumber(left.AsNumber() - right.AsNumber());
            case XPathBinaryOperator.Multiply:
                return XmlXPathValue.FromNumber(left.AsNumber() * right.AsNumber());
            case XPathBinaryOperator.Divide:
                return XmlXPathValue.FromNumber(left.AsNumber() / right.AsNumber());
            case XPathBinaryOperator.Modulo:
                return XmlXPathValue.FromNumber(left.AsNumber() % right.AsNumber());
            case XPathBinaryOperator.Equal:
            case XPathBinaryOperator.NotEqual:
            case XPathBinaryOperator.LessThan:
            case XPathBinaryOperator.LessOrEqual:
            case XPathBinaryOperator.GreaterThan:
            case XPathBinaryOperator.GreaterOrEqual:
                return XmlXPathValue.FromBoolean(CompareValues(left, right, bin.Operator));
            default:
                throw XmlXPathException.Create(XmlXPathFailureKind.InvalidExpression, "STX_XPATH_INVALID_OP", "Unsupported binary operator.");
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
                for (int i = 0; i < lNodes.Count; i++)
                {
                    string ls = lNodes[i].StringValue;
                    for (int j = 0; j < rNodes.Count; j++)
                    {
                        ChargeSteps(1);
                        bool eq = string.Equals(ls, rNodes[j].StringValue, StringComparison.Ordinal);
                        if (op == XPathBinaryOperator.Equal ? eq : !eq)
                            return true;
                    }
                }
                return false;
            }

            // Relational node-set vs node-set: compare numeric values.
            for (int i = 0; i < lNodes.Count; i++)
            {
                double ln = XmlXPathValue.StringToNumber(lNodes[i].StringValue);
                if (double.IsNaN(ln))
                    continue;
                for (int j = 0; j < rNodes.Count; j++)
                {
                    ChargeSteps(1);
                    double rn = XmlXPathValue.StringToNumber(rNodes[j].StringValue);
                    if (CompareNumbers(ln, rn, op))
                        return true;
                }
            }
            return false;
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
                double ln = XmlXPathValue.StringToNumber(nodes[i].StringValue);
                if (CompareNumbers(ln, rn, op))
                    return true;
            }
            return false;
        }

        // Scalar is String
        string rs = scalar.AsString();
        if (op is XPathBinaryOperator.Equal or XPathBinaryOperator.NotEqual)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                ChargeSteps(1);
                bool eq = string.Equals(nodes[i].StringValue, rs, StringComparison.Ordinal);
                if (op == XPathBinaryOperator.Equal ? eq : !eq)
                    return true;
            }
            return false;
        }

        double rnum = XmlXPathValue.StringToNumber(rs);
        for (int i = 0; i < nodes.Count; i++)
        {
            ChargeSteps(1);
            double lnum = XmlXPathValue.StringToNumber(nodes[i].StringValue);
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
            var list = new List<XmlXPathNode>(current);
            for (int p = 0; p < filter.Predicates.Length && list.Count > 0; p++)
                list = ApplyPredicate(list, filter.Predicates[p]);
            current = list;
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

        return EvaluateSteps([startNode], loc.Steps);
    }

    private IReadOnlyList<XmlXPathNode> EvaluateSteps(IReadOnlyList<XmlXPathNode> initial, XPathStep[] steps)
    {
        IReadOnlyList<XmlXPathNode> current = initial;
        for (int s = 0; s < steps.Length && current.Count > 0; s++)
            current = EvaluateSingleStep(current, steps[s]);
        return current;
    }

    private List<XmlXPathNode> EvaluateSingleStep(IReadOnlyList<XmlXPathNode> inputs, XPathStep step)
    {
        var stepMatches = new List<XmlXPathNode>(Math.Max(4, inputs.Count));
        var perOrigin = new List<XmlXPathNode>(8);

        for (int i = 0; i < inputs.Count; i++)
        {
            perOrigin.Clear();
            CollectAxisNodes(inputs[i], step.Axis, step.NodeTest, perOrigin);

            // Evaluate predicates per-parent (XPath 1.0 §2.4: S1/S2[1] evaluates [1] relative to each node in S1!).
            if (step.Predicates.Length > 0 && perOrigin.Count > 0)
            {
                List<XmlXPathNode> filtered = perOrigin;
                for (int p = 0; p < step.Predicates.Length && filtered.Count > 0; p++)
                    filtered = ApplyPredicate(filtered, step.Predicates[p]);

                for (int k = 0; k < filtered.Count; k++)
                    stepMatches.Add(filtered[k]);
            }
            else
            {
                for (int k = 0; k < perOrigin.Count; k++)
                    stepMatches.Add(perOrigin[k]);
            }

            EnsureNodeSetLimit(stepMatches.Count);
        }

        if (stepMatches.Count <= 1)
            return stepMatches;

        // Deduplicate and normalize to W3C XPath 1.0 forward document order.
        return DeduplicateAndSort(stepMatches);
    }

    private List<XmlXPathNode> ApplyPredicate(List<XmlXPathNode> candidates, XPathExpr predicate)
    {
        int total = candidates.Count;
        var kept = new List<XmlXPathNode>(total);
        for (int i = 0; i < total; i++)
        {
            XmlXPathNode node = candidates[i];
            int pos = i + 1;
            XmlXPathValue predVal = Evaluate(predicate, node, pos, total);
            bool keep = predVal.Kind == XmlXPathValueKind.Number
                ? predVal.AsNumber() == pos
                : predVal.AsBoolean();
            if (keep)
                kept.Add(node);
        }
        return kept;
    }

    private void CollectAxisNodes(XmlXPathNode origin, XPathAxis axis, in XPathNodeTest test, List<XmlXPathNode> destination)
    {
        if (!ReferenceEquals(origin.OwnerDocument, _document))
        {
            throw XmlXPathException.Create(
                XmlXPathFailureKind.InvalidType,
                "STX_XPATH_DOCUMENT_MISMATCH",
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

    private readonly List<XmlXPathNode> DeduplicateAndSort(List<XmlXPathNode> nodes)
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

                // If sparse, sort unique entries directly; if dense, emit straight from bitset in O(words)!
                if (uniqueCount <= 32 || uniqueCount * 4 < (maxOrder - minOrder + 1))
                {
                    var result = new List<XmlXPathNode>(uniqueCount);
                    Array.Clear(bits, 0, wordCount);
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        int ord = nodes[i].DocumentOrder;
                        int wordIdx = ord >> 6;
                        ulong mask = 1UL << (ord & 63);
                        if ((bits[wordIdx] & mask) == 0)
                        {
                            bits[wordIdx] |= mask;
                            result.Add(nodes[i]);
                        }
                    }
                    result.Sort(static (a, b) => a.CompareTo(b));
                    return result;
                }

                var denseResult = new List<XmlXPathNode>(uniqueCount);
                int startWord = minOrder >> 6;
                int endWord = maxOrder >> 6;
                for (int w = startWord; w <= endWord; w++)
                {
                    ulong word = bits[w];
                    while (word != 0)
                    {
                        int tz = System.Numerics.BitOperations.TrailingZeroCount(word);
                        denseResult.Add(new XmlXPathNode(_document, (w << 6) + tz));
                        word &= word - 1;
                    }
                }
                return denseResult;
            }
            finally
            {
                ArrayPool<ulong>.Shared.Return(bits);
            }
        }

        // General path (includes Namespace nodes): sort then linear dedup.
        nodes.Sort(static (a, b) => a.CompareTo(b));
        var dedup = new List<XmlXPathNode>(nodes.Count);
        XmlXPathNode prev = nodes[0];
        dedup.Add(prev);
        for (int i = 1; i < nodes.Count; i++)
        {
            if (!nodes[i].Equals(prev))
            {
                prev = nodes[i];
                dedup.Add(prev);
            }
        }
        return dedup;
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
        // Evaluate arguments left-to-right.
        XmlXPathValue[] args = fn.Arguments.Length == 0
            ? Array.Empty<XmlXPathValue>()
            : new XmlXPathValue[fn.Arguments.Length];

        for (int i = 0; i < fn.Arguments.Length; i++)
            args[i] = Evaluate(fn.Arguments[i], contextNode, position, size);

        // Extension functions take precedence when namespace-qualified, or as fallback for non-core unqualified functions.
        if (fn.NamespaceUri.Length > 0)
        {
            if (_context.TryInvokeFunction(fn.NamespaceUri, fn.LocalName, args, contextNode, out XmlXPathValue extResult))
                return extResult;
            throw XmlXPathException.Create(
                XmlXPathFailureKind.UnknownFunction,
                "STX_XPATH_UNKNOWN_FUNCTION",
                $"Unknown XPath function '{{{fn.NamespaceUri}}}{fn.LocalName}()'.");
        }

        // Core W3C XPath 1.0 library (27 functions) + XSLT/Schematron current().
        switch (fn.LocalName)
        {
            // --- Node-set functions (7) + current() ---
            case "last":
                RequireArgCount(fn.LocalName, args.Length, 0, 0);
                return XmlXPathValue.FromNumber(size);

            case "position":
                RequireArgCount(fn.LocalName, args.Length, 0, 0);
                return XmlXPathValue.FromNumber(position);

            case "count":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromNumber(args[0].AsNodeSet().Count);

            case "id":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return EvaluateIdFunction(args[0]);

            case "local-name":
            {
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                if (!TryGetFirstNodeOrContext(args, contextNode, out XmlXPathNode target))
                    return XmlXPathValue.FromString(string.Empty);
                return XmlXPathValue.FromString(target.LocalName);
            }

            case "namespace-uri":
            {
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                if (!TryGetFirstNodeOrContext(args, contextNode, out XmlXPathNode target))
                    return XmlXPathValue.FromString(string.Empty);
                return XmlXPathValue.FromString(target.NamespaceUri);
            }

            case "name":
            {
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                if (!TryGetFirstNodeOrContext(args, contextNode, out XmlXPathNode target))
                    return XmlXPathValue.FromString(string.Empty);
                return XmlXPathValue.FromString(target.Name);
            }

            case "current":
                RequireArgCount(fn.LocalName, args.Length, 0, 0);
                return XmlXPathValue.FromNode(_outerCurrentNode);

            // --- String functions (10) ---
            case "string":
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                return XmlXPathValue.FromString(args.Length == 0 ? contextNode.StringValue : args[0].AsString());

            case "concat":
            {
                if (args.Length < 2)
                {
                    throw XmlXPathException.Create(
                        XmlXPathFailureKind.InvalidArgumentCount,
                        "STX_XPATH_INVALID_ARG_COUNT",
                        "Function 'concat' requires at least 2 arguments.");
                }
                var sb = new StringBuilder();
                for (int i = 0; i < args.Length; i++)
                    sb.Append(args[i].AsString());
                return XmlXPathValue.FromString(sb.ToString());
            }

            case "starts-with":
                RequireArgCount(fn.LocalName, args.Length, 2, 2);
                return XmlXPathValue.FromBoolean(args[0].AsString().StartsWith(args[1].AsString(), StringComparison.Ordinal));

            case "contains":
                RequireArgCount(fn.LocalName, args.Length, 2, 2);
                return XmlXPathValue.FromBoolean(args[0].AsString().Contains(args[1].AsString(), StringComparison.Ordinal));

            case "substring-before":
            {
                RequireArgCount(fn.LocalName, args.Length, 2, 2);
                string s = args[0].AsString();
                string needle = args[1].AsString();
                int idx = s.IndexOf(needle, StringComparison.Ordinal);
                return XmlXPathValue.FromString(idx < 0 ? string.Empty : s.Substring(0, idx));
            }

            case "substring-after":
            {
                RequireArgCount(fn.LocalName, args.Length, 2, 2);
                string s = args[0].AsString();
                string needle = args[1].AsString();
                int idx = s.IndexOf(needle, StringComparison.Ordinal);
                return XmlXPathValue.FromString(idx < 0 ? string.Empty : s.Substring(idx + needle.Length));
            }

            case "substring":
                RequireArgCount(fn.LocalName, args.Length, 2, 3);
                return XmlXPathValue.FromString(EvaluateSubstring(
                    args[0].AsString(),
                    args[1].AsNumber(),
                    args.Length == 3 ? args[2].AsNumber() : null));

            case "string-length":
            {
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                string s = args.Length == 0 ? contextNode.StringValue : args[0].AsString();
                return XmlXPathValue.FromNumber(CountUnicodeScalars(s));
            }

            case "normalize-space":
            {
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                string s = args.Length == 0 ? contextNode.StringValue : args[0].AsString();
                return XmlXPathValue.FromString(NormalizeSpace(s));
            }

            case "translate":
                RequireArgCount(fn.LocalName, args.Length, 3, 3);
                return XmlXPathValue.FromString(EvaluateTranslate(args[0].AsString(), args[1].AsString(), args[2].AsString()));

            // --- Boolean functions (5) ---
            case "boolean":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromBoolean(args[0].AsBoolean());

            case "not":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromBoolean(!args[0].AsBoolean());

            case "true":
                RequireArgCount(fn.LocalName, args.Length, 0, 0);
                return XmlXPathValue.FromBoolean(true);

            case "false":
                RequireArgCount(fn.LocalName, args.Length, 0, 0);
                return XmlXPathValue.FromBoolean(false);

            case "lang":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromBoolean(EvaluateLang(contextNode, args[0].AsString()));

            // --- Number functions (5) ---
            case "number":
                RequireArgCount(fn.LocalName, args.Length, 0, 1);
                return XmlXPathValue.FromNumber(args.Length == 0
                    ? XmlXPathValue.StringToNumber(contextNode.StringValue)
                    : args[0].AsNumber());

            case "sum":
            {
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                IReadOnlyList<XmlXPathNode> nodes = args[0].AsNodeSet();
                double total = 0.0;
                for (int i = 0; i < nodes.Count; i++)
                {
                    ChargeSteps(1);
                    total += XmlXPathValue.StringToNumber(nodes[i].StringValue);
                }
                return XmlXPathValue.FromNumber(total);
            }

            case "floor":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromNumber(Math.Floor(args[0].AsNumber()));

            case "ceiling":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromNumber(Math.Ceiling(args[0].AsNumber()));

            case "round":
                RequireArgCount(fn.LocalName, args.Length, 1, 1);
                return XmlXPathValue.FromNumber(XPathRound(args[0].AsNumber()));

            default:
                // Allow caller-registered unqualified extension functions such as XMLDSig here().
                if (_context.TryInvokeFunction(string.Empty, fn.LocalName, args, contextNode, out XmlXPathValue customResult))
                    return customResult;
                throw XmlXPathException.Create(
                    XmlXPathFailureKind.UnknownFunction,
                    "STX_XPATH_UNKNOWN_FUNCTION",
                    $"Unknown XPath function '{fn.LocalName}()'.");
        }
    }

    private XmlXPathValue EvaluateIdFunction(XmlXPathValue arg)
    {
        var matches = new List<XmlXPathNode>(4);
        if (arg.Kind == XmlXPathValueKind.NodeSet)
        {
            IReadOnlyList<XmlXPathNode> nodes = arg.AsNodeSet();
            for (int i = 0; i < nodes.Count; i++)
                CollectIdsFromString(nodes[i].StringValue, matches);
        }
        else
        {
            CollectIdsFromString(arg.AsString(), matches);
        }

        if (matches.Count <= 1)
            return XmlXPathValue.FromNodeSet(matches);

        return XmlXPathValue.FromNodeSet(DeduplicateAndSort(matches));
    }

    private void CollectIdsFromString(string text, List<XmlXPathNode> destination)
    {
        ReadOnlySpan<char> span = text.AsSpan();
        int i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && XmlXPathValue.IsXmlWhitespace(span[i]))
                i++;
            if (i >= span.Length)
                break;
            int start = i;
            while (i < span.Length && !XmlXPathValue.IsXmlWhitespace(span[i]))
                i++;
            string token = text.Substring(start, i - start);
            ChargeSteps(1);
            if (_document.TryFindElementById(token, out int elemOrder))
            {
                destination.Add(new XmlXPathNode(_document, elemOrder));
                EnsureNodeSetLimit(destination.Count);
            }
        }
    }

    private static bool TryGetFirstNodeOrContext(XmlXPathValue[] args, XmlXPathNode contextNode, out XmlXPathNode target)
    {
        if (args.Length == 0)
        {
            target = contextNode;
            return true;
        }
        IReadOnlyList<XmlXPathNode> nodes = args[0].AsNodeSet();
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
                "STX_XPATH_INVALID_ARG_COUNT",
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
        int count = 0;
        foreach (Rune _ in s.EnumerateRunes())
            count++;
        return count;
    }

    private static string EvaluateSubstring(string s, double rawStart, double? rawLen)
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

        var sb = new StringBuilder();
        Span<char> runeBuf = stackalloc char[2];
        int pos = 1; // 1-based Unicode scalar index per XPath 1.0 §4.2
        foreach (Rune rune in s.EnumerateRunes())
        {
            if (pos >= start && pos < endExclusive)
            {
                int written = rune.EncodeToUtf16(runeBuf);
                sb.Append(runeBuf[..written]);
            }
            pos++;
            if (pos >= endExclusive)
                break;
        }
        return sb.ToString();
    }

    private static string NormalizeSpace(string s)
    {
        ReadOnlySpan<char> trimmed = XmlXPathValue.TrimXmlWhitespace(s.AsSpan());
        if (trimmed.IsEmpty)
            return string.Empty;

        var sb = new StringBuilder(trimmed.Length);
        bool prevSpace = false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (XmlXPathValue.IsXmlWhitespace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string EvaluateTranslate(string s, string from, string to)
    {
        if (s.Length == 0 || from.Length == 0)
            return s;

        var fromRunes = new List<Rune>(from.Length);
        foreach (Rune r in from.EnumerateRunes())
            fromRunes.Add(r);

        var toRunes = new List<Rune>(to.Length);
        foreach (Rune r in to.EnumerateRunes())
            toRunes.Add(r);

        var sb = new StringBuilder(s.Length);
        Span<char> runeBuf = stackalloc char[2];
        foreach (Rune r in s.EnumerateRunes())
        {
            int idx = fromRunes.IndexOf(r);
            if (idx < 0)
            {
                int written = r.EncodeToUtf16(runeBuf);
                sb.Append(runeBuf[..written]);
            }
            else if (idx < toRunes.Count)
            {
                int written = toRunes[idx].EncodeToUtf16(runeBuf);
                sb.Append(runeBuf[..written]);
            }
            // Else: character in 'from' with no corresponding char in 'to' is deleted.
        }
        return sb.ToString();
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
