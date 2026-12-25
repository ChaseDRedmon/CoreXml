using System.Globalization;
using System.Runtime.InteropServices;
using CoreXml.XPath;

namespace CoreXml.XPath2.Internal;

[StructLayout(LayoutKind.Auto)]
internal readonly struct XPath2EvalFrame(XdmItem? contextItem, int position, int size, XPath2ScopeFrame? locals)
{
    internal XdmItem? ContextItem { get; } = contextItem;
    internal int Position { get; } = position;
    internal int Size { get; } = size;
    internal XPath2ScopeFrame? Locals { get; } = locals;

    internal XPath2EvalFrame WithLocals(XPath2ScopeFrame locals) => new(ContextItem, Position, Size, locals);
    internal XPath2EvalFrame WithContext(XdmItem item, int position, int size) => new(item, position, size, Locals);
}

internal readonly struct XPath2Evaluator(XPath2ExecutionState state)
{
    internal XPath2ExecutionState State => state;

    internal XdmSequence EvaluateRoot(XPath2Expr expr, XmlXPathNode contextNode)
    {
        var frame = new XPath2EvalFrame(XdmItem.FromNode(contextNode), position: 1, size: 1, locals: null);
        return Eval(expr, in frame);
    }

    internal XdmSequence Eval(XPath2Expr expr, in XPath2EvalFrame frame)
    {
        state.ChargeSteps();
        state.EnterDepth();
        try
        {
            return expr switch
            {
                XPath2EmptyExpr => XdmSequence.Empty,
                XPath2ContextItemExpr => frame.ContextItem is { } ci
                    ? XdmSequence.Singleton(ci)
                    : throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPDY0002", "Context item '.' is absent."),
                XPath2LiteralExpr lit => XdmSequence.Singleton(lit.Value),
                XPath2VarRefExpr varRef => ResolveVariable(varRef.Name, frame.Locals),
                XPath2SequenceExpr seq => EvalSequence(seq, in frame),
                XPath2UnaryExpr unary => EvalUnary(unary, in frame),
                XPath2BinaryExpr bin => EvalBinary(bin, in frame),
                XPath2IfExpr ifExpr => Eval(ifExpr.Condition, in frame).EffectiveBooleanValue()
                    ? Eval(ifExpr.ThenExpr, in frame)
                    : Eval(ifExpr.ElseExpr, in frame),
                XPath2ForExpr forExpr => EvalFor(forExpr, 0, in frame),
                XPath2LetExpr letExpr => EvalLet(letExpr, in frame),
                XPath2QuantifiedExpr quant => XdmSequence.Singleton(XdmItem.FromBoolean(EvalQuantified(quant, 0, in frame))),
                XPath2InstanceOfExpr inst => XdmSequence.Singleton(XdmItem.FromBoolean(XPath2TypeSystem.MatchesSequenceType(Eval(inst.Operand, in frame), inst.TargetType))),
                XPath2TreatAsExpr treat => EvalTreatAs(treat, in frame),
                XPath2CastExpr cast => EvalCast(cast, in frame),
                XPath2CastableExpr castable => XdmSequence.Singleton(XdmItem.FromBoolean(EvalCastable(castable, in frame))),
                XPath2FunctionCallExpr call => XPath2Functions.Invoke(this, call.Name, call.Arguments, in frame),
                XPath2FilterExpr filter => EvalFilter(filter, in frame),
                XPath2StepExpr step => EvalSingleStepFromContext(step, in frame),
                XPath2PathExpr path => EvalPath(path, in frame),
                _ => throw new InvalidOperationException($"Unsupported XPath 2.0 AST node: {expr.GetType().Name}."),
            };
        }
        finally
        {
            state.ExitDepth();
        }
    }

    private XdmSequence ResolveVariable(XPath2QNameRef name, XPath2ScopeFrame? locals)
    {
        if (locals is not null && locals.TryLookup(name.NamespaceUri, name.LocalName, out XdmSequence localVal))
            return localVal;
        if (state.Context.TryResolveVariable(name.NamespaceUri, name.LocalName, out XdmSequence ctxVal))
            return ctxVal;
        throw new XmlXPathException(
            XmlXPathFailureKind.UnknownVariable,
            "XPST0008",
            $"Variable '${(name.Prefix.Length > 0 ? name.Prefix + ":" : string.Empty)}{name.LocalName}' is not defined.");
    }

    private XdmSequence EvalSequence(XPath2SequenceExpr seq, in XPath2EvalFrame frame)
    {
        List<XdmItem> items = state.RentItemList();
        try
        {
            if (items.Capacity < seq.Items.Length)
                items.Capacity = Math.Min(seq.Items.Length, 1024);
            for (int i = 0; i < seq.Items.Length; i++)
            {
                XdmSequence part = Eval(seq.Items[i], in frame);
                state.CheckSequenceLength((long)items.Count + part.Count);
                for (int j = 0; j < part.Count; j++)
                    items.Add(part[j]);
            }
            return items.Count == 0 ? XdmSequence.Empty : items.Count == 1 ? XdmSequence.Singleton(items[0]) : XdmSequence.WrapOwned(items.ToArray());
        }
        finally
        {
            state.ReturnItemList(items);
        }
    }

    private XdmSequence EvalUnary(XPath2UnaryExpr unary, in XPath2EvalFrame frame)
    {
        XdmSequence seq = Eval(unary.Operand, in frame);
        if (seq.Count == 0)
            return XdmSequence.Empty;
        if (seq.Count != 1)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Unary operator requires a singleton operand.");

        XdmItem atom = seq[0].Atomize(state);
        XdmAtomicType t = atom.AtomicType!.Value;
        if (!unary.Negate)
        {
            if (t == XdmAtomicType.UntypedAtomic) return XdmSequence.Singleton(XdmItem.FromDouble(atom.AsDouble()));
            if (XdmItem.IsNumericType(t)) return XdmSequence.Singleton(atom);
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Unary '+' requires a numeric operand.");
        }

        try
        {
            return XdmSequence.Singleton(t switch
            {
                XdmAtomicType.Integer => atom.AsInteger() == long.MinValue
                    ? XdmItem.FromDecimal(-(decimal)long.MinValue)
                    : XdmItem.FromInteger(-atom.AsInteger()),
                XdmAtomicType.Decimal => XdmItem.FromDecimal(-atom.AsDecimal()),
                XdmAtomicType.Double => XdmItem.FromDouble(-atom.AsDouble()),
                XdmAtomicType.Float => XdmItem.FromFloat(-atom.AsFloat()),
                XdmAtomicType.UntypedAtomic => XdmItem.FromDouble(-atom.AsDouble()),
                _ => throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Unary '-' requires a numeric operand."),
            });
        }
        catch (OverflowException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex);
        }
    }

    private XdmSequence EvalBinary(XPath2BinaryExpr bin, in XPath2EvalFrame frame)
    {
        switch (bin.Op)
        {
            case XPath2BinaryOp.Or:
                if (Eval(bin.Left, in frame).EffectiveBooleanValue())
                    return XdmSequence.Singleton(XdmItem.FromBoolean(true));
                return XdmSequence.Singleton(XdmItem.FromBoolean(Eval(bin.Right, in frame).EffectiveBooleanValue()));

            case XPath2BinaryOp.And:
                if (!Eval(bin.Left, in frame).EffectiveBooleanValue())
                    return XdmSequence.Singleton(XdmItem.FromBoolean(false));
                return XdmSequence.Singleton(XdmItem.FromBoolean(Eval(bin.Right, in frame).EffectiveBooleanValue()));

            case XPath2BinaryOp.StringConcat:
            {
                XdmSequence lSeq = Eval(bin.Left, in frame);
                XdmSequence rSeq = Eval(bin.Right, in frame);
                string ls = lSeq.Count == 0 ? string.Empty : lSeq.Count == 1 ? lSeq[0].GetStringValue(state) : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "'||' operand cannot have more than one item.");
                string rs = rSeq.Count == 0 ? string.Empty : rSeq.Count == 1 ? rSeq[0].GetStringValue(state) : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "'||' operand cannot have more than one item.");
                state.CheckAndChargeString((long)ls.Length + rs.Length);
                return XdmSequence.Singleton(XdmItem.FromString(string.Concat(ls, rs)));
            }

            case XPath2BinaryOp.RangeTo:
            {
                XdmSequence lSeq = Eval(bin.Left, in frame);
                XdmSequence rSeq = Eval(bin.Right, in frame);
                if (lSeq.Count == 0 || rSeq.Count == 0)
                    return XdmSequence.Empty;
                if (lSeq.Count != 1 || rSeq.Count != 1)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Range operator 'to' requires singleton integer operands.");
                long start = lSeq[0].Atomize(state).AsInteger();
                long end = rSeq[0].Atomize(state).AsInteger();
                if (end < start)
                    return XdmSequence.Empty;

                // Overflow-safe length check BEFORE allocating!
                if ((ulong)(end - start) >= (ulong)state.Options.MaxSequenceLength)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.LimitExceeded,
                        "CXML_XPATH2_LIMIT_SEQUENCE_LENGTH",
                        string.Create(CultureInfo.InvariantCulture, $"Range '{start} to {end}' exceeds MaxSequenceLength ({state.Options.MaxSequenceLength})."));
                }

                int count = (int)(end - start + 1);
                state.ChargeSteps(count);
                var arr = new XdmItem[count];
                for (int i = 0; i < count; i++)
                    arr[i] = XdmItem.FromInteger(start + i);
                return XdmSequence.WrapOwned(arr);
            }

            case XPath2BinaryOp.Add:
            case XPath2BinaryOp.Sub:
            case XPath2BinaryOp.Mul:
            case XPath2BinaryOp.Div:
            case XPath2BinaryOp.IDiv:
            case XPath2BinaryOp.Mod:
                return XPath2TypeSystem.EvaluateArithmetic(bin.Op, Eval(bin.Left, in frame), Eval(bin.Right, in frame), state.Context.ImplicitTimezone, state);

            case >= XPath2BinaryOp.GenEq and <= XPath2BinaryOp.NodeAfter:
                return XPath2TypeSystem.EvaluateComparison(bin.Op, Eval(bin.Left, in frame), Eval(bin.Right, in frame), state.Context.ImplicitTimezone, state);

            case XPath2BinaryOp.Union:
            case XPath2BinaryOp.Intersect:
            case XPath2BinaryOp.Except:
                return EvalSetOp(bin.Op, Eval(bin.Left, in frame), Eval(bin.Right, in frame));

            case XPath2BinaryOp.SimpleMap:
            {
                XdmSequence lhs = Eval(bin.Left, in frame);
                if (lhs.Count == 0)
                    return XdmSequence.Empty;
                List<XdmItem> results = state.RentItemList();
                try
                {
                    for (int i = 0; i < lhs.Count; i++)
                    {
                        state.ChargeSteps();
                        XPath2EvalFrame childFrame = frame.WithContext(lhs[i], i + 1, lhs.Count);
                        XdmSequence mapped = Eval(bin.Right, in childFrame);
                        state.CheckSequenceLength((long)results.Count + mapped.Count);
                        for (int j = 0; j < mapped.Count; j++)
                            results.Add(mapped[j]);
                    }
                    return results.Count == 0 ? XdmSequence.Empty : results.Count == 1 ? XdmSequence.Singleton(results[0]) : XdmSequence.WrapOwned(results.ToArray());
                }
                finally
                {
                    state.ReturnItemList(results);
                }
            }

            default:
                throw new InvalidOperationException($"Unsupported binary op: {bin.Op}");
        }
    }

    private XdmSequence EvalSetOp(XPath2BinaryOp op, XdmSequence left, XdmSequence right)
    {
        IReadOnlyList<XmlXPathNode> ln = left.AsNodes();
        IReadOnlyList<XmlXPathNode> rn = right.AsNodes();

        List<XmlXPathNode> result = state.RentNodeList();
        try
        {
            switch (op)
            {
                case XPath2BinaryOp.Union:
                    for (int i = 0; i < ln.Count; i++) result.Add(ln[i]);
                    for (int i = 0; i < rn.Count; i++) result.Add(rn[i]);
                    break;

                case XPath2BinaryOp.Intersect:
                {
                    var rSet = new HashSet<XmlXPathNode>(rn);
                    for (int i = 0; i < ln.Count; i++)
                    {
                        if (rSet.Contains(ln[i]))
                            result.Add(ln[i]);
                    }
                    break;
                }

                case XPath2BinaryOp.Except:
                {
                    var rSet = new HashSet<XmlXPathNode>(rn);
                    for (int i = 0; i < ln.Count; i++)
                    {
                        if (!rSet.Contains(ln[i]))
                            result.Add(ln[i]);
                    }
                    break;
                }
            }

            if (result.Count == 0)
                return XdmSequence.Empty;

            DeduplicateAndSortNodes(result);
            state.CheckSequenceLength(result.Count);
            var items = new XdmItem[result.Count];
            for (int i = 0; i < items.Length; i++)
                items[i] = XdmItem.FromNode(result[i]);
            return XdmSequence.WrapOwned(items);
        }
        finally
        {
            state.ReturnNodeList(result);
        }
    }

    private XdmSequence EvalFor(XPath2ForExpr expr, int bindingIdx, in XPath2EvalFrame frame)
    {
        if (bindingIdx == expr.Bindings.Length)
            return Eval(expr.ReturnExpr, in frame);

        XPath2Binding binding = expr.Bindings[bindingIdx];
        XdmSequence domain = Eval(binding.Expression, in frame);
        if (domain.Count == 0)
            return XdmSequence.Empty;

        var childLocals = new XPath2ScopeFrame(frame.Locals, binding.Name.NamespaceUri, binding.Name.LocalName, XdmSequence.Empty);
        XPath2EvalFrame childFrame = frame.WithLocals(childLocals);
        if (domain.Count == 1)
        {
            state.ChargeSteps();
            state.EnterDepth();
            try
            {
                childLocals.SetValue(XdmSequence.Singleton(domain[0]));
                return EvalFor(expr, bindingIdx + 1, in childFrame);
            }
            finally
            {
                state.ExitDepth();
            }
        }

        state.EnterDepth();
        List<XdmItem> results = state.RentItemList();
        try
        {
            for (int i = 0; i < domain.Count; i++)
            {
                state.ChargeSteps();
                childLocals.SetValue(XdmSequence.Singleton(domain[i]));
                XdmSequence part = EvalFor(expr, bindingIdx + 1, in childFrame);
                state.CheckSequenceLength((long)results.Count + part.Count);
                for (int j = 0; j < part.Count; j++)
                    results.Add(part[j]);
            }
            return results.Count == 0 ? XdmSequence.Empty : results.Count == 1 ? XdmSequence.Singleton(results[0]) : XdmSequence.WrapOwned(results.ToArray());
        }
        finally
        {
            state.ReturnItemList(results);
            state.ExitDepth();
        }
    }

    private XdmSequence EvalLet(XPath2LetExpr expr, in XPath2EvalFrame frame)
    {
        XPath2ScopeFrame? locals = frame.Locals;
        for (int i = 0; i < expr.Bindings.Length; i++)
        {
            XPath2Binding b = expr.Bindings[i];
            XPath2EvalFrame evalFrame = locals is null ? frame : frame.WithLocals(locals);
            XdmSequence val = Eval(b.Expression, in evalFrame);
            locals = new XPath2ScopeFrame(locals, b.Name.NamespaceUri, b.Name.LocalName, val);
        }
        XPath2EvalFrame bodyFrame = locals is null ? frame : frame.WithLocals(locals);
        return Eval(expr.ReturnExpr, in bodyFrame);
    }

    private bool EvalQuantified(XPath2QuantifiedExpr expr, int bindingIdx, in XPath2EvalFrame frame)
    {
        if (bindingIdx == expr.Bindings.Length)
            return Eval(expr.SatisfiesExpr, in frame).EffectiveBooleanValue();

        XPath2Binding binding = expr.Bindings[bindingIdx];
        if (binding.Expression is XPath2StepExpr { Axis: XPath2Axis.Child, Predicates.Length: 0 } childStep &&
            frame.ContextItem is { IsNode: true } ctxItem)
        {
            state.ChargeSteps();
            state.EnterDepth();
            try
            {
                XPath2NodeTest test = childStep.NodeTest;
                XPath2ScopeFrame? streamLocals = null;
                XPath2EvalFrame streamFrame = default;
                long matched = 0;
                foreach (XmlXPathNode child in ctxItem.AsNode().EnumerateChildren())
                {
                    state.ChargeSteps();
                    if (!XPath2TypeSystem.MatchesNodeTest(child, in test, XPath2Axis.Child))
                        continue;

                    state.CheckSequenceLength(++matched);
                    state.ChargeSteps();
                    if (streamLocals is null)
                    {
                        streamLocals = new XPath2ScopeFrame(frame.Locals, binding.Name.NamespaceUri, binding.Name.LocalName, XdmSequence.Empty);
                        streamFrame = frame.WithLocals(streamLocals);
                    }
                    streamLocals.SetValue(XdmSequence.Singleton(XdmItem.FromNode(child)));
                    bool res = EvalQuantified(expr, bindingIdx + 1, in streamFrame);
                    if (expr.IsEvery && !res)
                        return false;
                    if (!expr.IsEvery && res)
                        return true;
                }
                return expr.IsEvery;
            }
            finally
            {
                state.ExitDepth();
            }
        }

        XdmSequence domain = Eval(binding.Expression, in frame);
        if (domain.Count == 0)
            return expr.IsEvery;

        var childLocals = new XPath2ScopeFrame(frame.Locals, binding.Name.NamespaceUri, binding.Name.LocalName, XdmSequence.Empty);
        XPath2EvalFrame childFrame = frame.WithLocals(childLocals);
        state.EnterDepth();
        try
        {
            for (int i = 0; i < domain.Count; i++)
            {
                state.ChargeSteps();
                childLocals.SetValue(XdmSequence.Singleton(domain[i]));
                bool res = EvalQuantified(expr, bindingIdx + 1, in childFrame);
                if (expr.IsEvery && !res)
                    return false;
                if (!expr.IsEvery && res)
                    return true;
            }
            return expr.IsEvery;
        }
        finally
        {
            state.ExitDepth();
        }
    }

    private XdmSequence EvalTreatAs(XPath2TreatAsExpr treat, in XPath2EvalFrame frame)
    {
        XdmSequence val = Eval(treat.Operand, in frame);
        if (!XPath2TypeSystem.MatchesSequenceType(val, treat.TargetType))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPDY0050", "Value does not match target sequence type in 'treat as'.");
        return val;
    }

    private XdmSequence EvalCast(XPath2CastExpr cast, in XPath2EvalFrame frame)
    {
        XdmSequence val = Eval(cast.Operand, in frame);
        if (val.Count == 0)
        {
            if (cast.TargetType.AllowEmpty)
                return XdmSequence.Empty;
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Empty sequence cannot be cast to non-optional atomic type.");
        }
        if (val.Count != 1)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "Cannot cast a sequence of more than one item.");
        return XdmSequence.Singleton(XPath2TypeSystem.CastAtomic(val[0], cast.TargetType.AtomicTarget, state));
    }

    private bool EvalCastable(XPath2CastableExpr castable, in XPath2EvalFrame frame)
    {
        XdmSequence val = Eval(castable.Operand, in frame);
        if (val.Count == 0)
            return castable.TargetType.AllowEmpty;
        if (val.Count != 1)
            return false;
        try
        {
            _ = XPath2TypeSystem.CastAtomic(val[0], castable.TargetType.AtomicTarget, state);
            return true;
        }
        catch (XmlXPathException ex) when (ex.FailureKind is XmlXPathFailureKind.InvalidType or XmlXPathFailureKind.UnknownNamespacePrefix)
        {
            return false;
        }
    }

    private XdmSequence EvalFilter(XPath2FilterExpr filter, in XPath2EvalFrame frame)
    {
        XdmSequence current = Eval(filter.Primary, in frame);
        return ApplyPredicates(current, filter.Predicates, frame.Locals, reverseAxis: false);
    }

    private XdmSequence EvalSingleStepFromContext(XPath2StepExpr step, in XPath2EvalFrame frame)
    {
        if (frame.ContextItem is not { IsNode: true } ci)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0020", "Axis step requires a node context item.");

        if (IsSingleNamedAttributeStep(step))
        {
            XPath2NodeTest test = step.NodeTest;
            return EvalSingleNamedAttribute(ci.AsNode(), in test);
        }

        List<XmlXPathNode> nodes = state.RentNodeList();
        try
        {
            CollectAxisNodes(ci.AsNode(), step.Axis, step.NodeTest, nodes);
            return ApplyStepPredicatesAndSort(nodes, step.Axis, step.Predicates, frame.Locals);
        }
        finally
        {
            state.ReturnNodeList(nodes);
        }
    }

    private static bool IsSingleNamedAttributeStep(XPath2StepExpr step) =>
        step.Axis == XPath2Axis.Attribute &&
        !step.NodeTest.IsKindTest &&
        !step.NodeTest.MatchAnyNamespace &&
        !step.NodeTest.MatchAnyLocalName &&
        step.Predicates.Length == 0;

    private XdmSequence EvalSingleNamedAttribute(XmlXPathNode context, in XPath2NodeTest test)
    {
        foreach (XmlXPathNode attr in context.EnumerateAttributes())
        {
            state.ChargeSteps();
            if (XPath2TypeSystem.MatchesNodeTest(attr, in test, XPath2Axis.Attribute))
                return XdmSequence.Singleton(XdmItem.FromNode(attr));
        }
        return XdmSequence.Empty;
    }

    private XdmSequence EvalPath(XPath2PathExpr path, in XPath2EvalFrame frame)
    {
        XdmSequence current;
        if (path.IsAbsolute)
        {
            if (frame.ContextItem is not { IsNode: true } ci)
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0020", "Absolute path expression requires a node context item.");
            XmlXPathNode root = GetDocumentRoot(ci.AsNode());
            current = XdmSequence.Singleton(XdmItem.FromNode(root));
        }
        else
        {
            current = frame.ContextItem is { } ci
                ? XdmSequence.Singleton(ci)
                : throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPDY0002", "Relative path requires a context item.");
        }

        for (int s = 0; s < path.Steps.Length; s++)
        {
            if (current.Count == 0)
                return XdmSequence.Empty;

            bool isLastStep = s == path.Steps.Length - 1;
            XPath2Expr stepExpr = path.Steps[s];

            if (stepExpr is XPath2StepExpr axisStep)
            {
                // Fuse '//step' (descendant-or-self::node()/child::X) without materializing all document nodes.
                bool fusedDescendantChild = false;
                XPath2Axis effectiveAxis = axisStep.Axis;
                XPath2NodeTest effectiveTest = axisStep.NodeTest;
                XPath2Expr[] effectivePreds = axisStep.Predicates;
                if (axisStep.Axis == XPath2Axis.DescendantOrSelf &&
                    axisStep.NodeTest.IsKindTest &&
                    axisStep.NodeTest.KindTest == XPath2KindTestKind.AnyNode &&
                    axisStep.Predicates.Length == 0 &&
                    s + 1 < path.Steps.Length &&
                    path.Steps[s + 1] is XPath2StepExpr { Axis: XPath2Axis.Child } nextChild)
                {
                    if (nextChild.Predicates.Length == 0)
                    {
                        effectiveAxis = XPath2Axis.Descendant;
                        effectiveTest = nextChild.NodeTest;
                        effectivePreds = nextChild.Predicates;
                    }
                    else
                    {
                        // Stream each ancestor container's matching children to preserve exact per-parent position()/last()
                        // without materializing all intermediate text/comment/PI nodes.
                        fusedDescendantChild = true;
                        effectiveAxis = XPath2Axis.Child;
                        effectiveTest = nextChild.NodeTest;
                        effectivePreds = nextChild.Predicates;
                    }
                    s++;
                }

                bool isSingleNamedAttr = !fusedDescendantChild &&
                    effectiveAxis == XPath2Axis.Attribute &&
                    !effectiveTest.IsKindTest &&
                    !effectiveTest.MatchAnyNamespace &&
                    !effectiveTest.MatchAnyLocalName &&
                    effectivePreds.Length == 0;

                if (isSingleNamedAttr && current.Count == 1)
                {
                    if (!current[0].IsNode)
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0019", "Intermediate step in path expression returned an atomic value.");
                    current = EvalSingleNamedAttribute(current[0].AsNode(), in effectiveTest);
                    continue;
                }

                bool singleSource = current.Count == 1;
                List<XmlXPathNode> stepNodes = state.RentNodeList();
                List<XmlXPathNode>? singleCandidates = null;
                try
                {
                    HashSet<XmlXPathNode>? visitedContainers = fusedDescendantChild && !singleSource ? [] : null;
                    HashSet<XmlXPathNode>? seenStepNodes = fusedDescendantChild && !singleSource ? [] : null;
                    for (int i = 0; i < current.Count; i++)
                    {
                        if (!current[i].IsNode)
                            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0019", "Intermediate step in path expression returned an atomic value.");

                        XmlXPathNode ctxNode = current[i].AsNode();
                        if (fusedDescendantChild)
                        {
                            CollectFusedDescendantChildWithPredicates(ctxNode, effectiveTest, effectivePreds, frame.Locals, visitedContainers, seenStepNodes, stepNodes);
                            continue;
                        }

                        if (isSingleNamedAttr)
                        {
                            foreach (XmlXPathNode attr in ctxNode.EnumerateAttributes())
                            {
                                state.ChargeSteps();
                                if (XPath2TypeSystem.MatchesNodeTest(attr, in effectiveTest, XPath2Axis.Attribute))
                                {
                                    AddBounded(stepNodes, attr);
                                    break;
                                }
                            }
                            continue;
                        }

                        if (singleSource && effectivePreds.Length == 0)
                        {
                            CollectAxisNodes(ctxNode, effectiveAxis, effectiveTest, stepNodes);
                            continue;
                        }

                        singleCandidates ??= state.RentNodeList();
                        singleCandidates.Clear();
                        CollectAxisNodes(ctxNode, effectiveAxis, effectiveTest, singleCandidates);

                        if (effectivePreds.Length > 0)
                        {
                            ApplyStepPredicatesInPlace(singleCandidates, effectiveAxis, effectivePreds, frame.Locals);
                            if (singleCandidates.Count > 0)
                            {
                                if (singleSource && singleCandidates.Count > 1)
                                    DeduplicateAndSortNodes(singleCandidates);
                                state.CheckSequenceLength((long)stepNodes.Count + singleCandidates.Count);
                                for (int j = 0; j < singleCandidates.Count; j++)
                                    stepNodes.Add(singleCandidates[j]);
                            }
                        }
                        else
                        {
                            state.CheckSequenceLength((long)stepNodes.Count + singleCandidates.Count);
                            for (int j = 0; j < singleCandidates.Count; j++)
                                stepNodes.Add(singleCandidates[j]);
                        }
                    }

                    if (stepNodes.Count == 0)
                        return XdmSequence.Empty;

                    if (stepNodes.Count == 1)
                    {
                        current = XdmSequence.Singleton(XdmItem.FromNode(stepNodes[0]));
                        continue;
                    }

                    if (!singleSource || fusedDescendantChild)
                        DeduplicateAndSortNodes(stepNodes);

                    var wrapped = new XdmItem[stepNodes.Count];
                    for (int i = 0; i < wrapped.Length; i++)
                        wrapped[i] = XdmItem.FromNode(stepNodes[i]);
                    current = XdmSequence.WrapOwned(wrapped);
                }
                finally
                {
                    if (singleCandidates is not null)
                        state.ReturnNodeList(singleCandidates);
                    state.ReturnNodeList(stepNodes);
                }
            }
            else
            {
                // FilterExpr / FunctionCall / Parenthesized step in XPath 2.0 path (e.g., item/xs:decimal(@amount))
                List<XmlXPathNode>? allNodes = null;
                List<XdmItem>? allAtomics = null;
                XdmItem[]? atomicArr = null;
                int atomicWrite = 0;
                bool sawNode = false;
                bool sawAtomic = false;
                bool handledSingleton = false;

                try
                {
                    for (int i = 0; i < current.Count; i++)
                    {
                        if (!current[i].IsNode)
                            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0019", "Context sequence before '/' step must contain only nodes.");

                        XPath2EvalFrame stepFrame = new(current[i], i + 1, current.Count, frame.Locals);
                        XdmSequence res = Eval(stepExpr, in stepFrame);
                        if (current.Count == 1 && res.Count <= 1)
                        {
                            if (res.Count == 1 && !res[0].IsNode && !isLastStep)
                                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0019", "Non-final path step cannot yield atomic values.");
                            current = res;
                            handledSingleton = true;
                            break;
                        }

                        if (!sawNode && allAtomics is null && res.Count == 1 && !res[0].IsNode)
                        {
                            if (!isLastStep)
                                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0019", "Non-final path step cannot yield atomic values.");
                            sawAtomic = true;
                            atomicArr ??= new XdmItem[current.Count];
                            if (atomicWrite < atomicArr.Length)
                            {
                                atomicArr[atomicWrite++] = res[0];
                                state.CheckSequenceLength(atomicWrite);
                                continue;
                            }
                        }

                        if (atomicArr is not null && allAtomics is null && res.Count > 0)
                        {
                            allAtomics = state.RentItemList();
                            for (int k = 0; k < atomicWrite; k++)
                                allAtomics.Add(atomicArr[k]);
                            atomicArr = null;
                        }

                        for (int j = 0; j < res.Count; j++)
                        {
                            XdmItem item = res[j];
                            if (item.IsNode)
                            {
                                sawNode = true;
                                allNodes ??= state.RentNodeList();
                                allNodes.Add(item.AsNode());
                                state.CheckSequenceLength(allNodes.Count);
                            }
                            else
                            {
                                if (!isLastStep)
                                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0019", "Non-final path step cannot yield atomic values.");
                                sawAtomic = true;
                                allAtomics ??= state.RentItemList();
                                allAtomics.Add(item);
                                state.CheckSequenceLength(allAtomics.Count);
                            }
                        }
                    }

                    if (handledSingleton)
                        continue;

                    if (sawNode && sawAtomic)
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0018", "Last step of a path expression cannot mix nodes and atomic values.");

                    if (sawNode)
                    {
                        if (allNodes!.Count == 1)
                        {
                            current = XdmSequence.Singleton(XdmItem.FromNode(allNodes[0]));
                        }
                        else
                        {
                            DeduplicateAndSortNodes(allNodes);
                            var items = new XdmItem[allNodes.Count];
                            for (int i = 0; i < items.Length; i++)
                                items[i] = XdmItem.FromNode(allNodes[i]);
                            current = XdmSequence.WrapOwned(items);
                        }
                    }
                    else if (atomicArr is not null)
                    {
                        current = atomicWrite == 0
                            ? XdmSequence.Empty
                            : atomicWrite == 1
                                ? XdmSequence.Singleton(atomicArr[0])
                                : atomicWrite == atomicArr.Length
                                    ? XdmSequence.WrapOwned(atomicArr)
                                    : XdmSequence.WrapOwned(atomicArr.AsSpan(0, atomicWrite).ToArray());
                    }
                    else
                    {
                        current = allAtomics is null || allAtomics.Count == 0
                            ? XdmSequence.Empty
                            : allAtomics.Count == 1
                                ? XdmSequence.Singleton(allAtomics[0])
                                : XdmSequence.WrapOwned(allAtomics.ToArray());
                    }
                }
                finally
                {
                    if (allNodes is not null)
                        state.ReturnNodeList(allNodes);
                    if (allAtomics is not null)
                        state.ReturnItemList(allAtomics);
                }
            }
        }

        return current;
    }

    private void ApplyStepPredicatesInPlace(List<XmlXPathNode> candidates, XPath2Axis axis, XPath2Expr[] predicates, XPath2ScopeFrame? locals)
    {
        if (candidates.Count == 0 || predicates.Length == 0)
            return;

        bool isReverse = XPath2AxisHelpers.IsReverseAxis(axis);
        for (int p = 0; p < predicates.Length; p++)
        {
            int size = candidates.Count;
            if (size == 0)
                return;

            XPath2Expr pred = predicates[p];
            int write = 0;
            for (int i = 0; i < size; i++)
            {
                state.ChargeSteps();
                int pos = isReverse ? size - i : i + 1;
                XPath2EvalFrame predFrame = new(XdmItem.FromNode(candidates[i]), pos, size, locals);
                XdmSequence res = Eval(pred, in predFrame);
                if (MatchesPredicateResult(res, pos))
                    candidates[write++] = candidates[i];
            }

            if (write == 0)
            {
                candidates.Clear();
                return;
            }
            if (write < size)
                candidates.RemoveRange(write, size - write);
        }
    }

    private XdmSequence ApplyStepPredicatesAndSort(List<XmlXPathNode> candidates, XPath2Axis axis, XPath2Expr[] predicates, XPath2ScopeFrame? locals)
    {
        if (candidates.Count == 0)
            return XdmSequence.Empty;

        ApplyStepPredicatesInPlace(candidates, axis, predicates, locals);
        if (candidates.Count == 0)
            return XdmSequence.Empty;

        if (candidates.Count == 1)
            return XdmSequence.Singleton(XdmItem.FromNode(candidates[0]));

        DeduplicateAndSortNodes(candidates);
        var finalItems = new XdmItem[candidates.Count];
        for (int i = 0; i < finalItems.Length; i++)
            finalItems[i] = XdmItem.FromNode(candidates[i]);
        return XdmSequence.WrapOwned(finalItems);
    }

    private XdmSequence ApplyPredicates(XdmSequence sequence, XPath2Expr[] predicates, XPath2ScopeFrame? locals, bool reverseAxis)
    {
        if (predicates.Length == 0 || sequence.Count == 0)
            return sequence;

        if (sequence.Count == 1)
        {
            for (int p = 0; p < predicates.Length; p++)
            {
                state.ChargeSteps();
                XPath2EvalFrame predFrame = new(sequence[0], 1, 1, locals);
                XdmSequence res = Eval(predicates[p], in predFrame);
                if (!MatchesPredicateResult(res, 1))
                    return XdmSequence.Empty;
            }
            return sequence;
        }

        List<XdmItem> buf = state.RentItemList();
        try
        {
            XPath2Expr firstPred = predicates[0];
            int size = sequence.Count;
            for (int i = 0; i < size; i++)
            {
                state.ChargeSteps();
                int pos = reverseAxis ? size - i : i + 1;
                XPath2EvalFrame predFrame = new(sequence[i], pos, size, locals);
                XdmSequence res = Eval(firstPred, in predFrame);
                if (MatchesPredicateResult(res, pos))
                    buf.Add(sequence[i]);
            }

            if (buf.Count == 0)
                return XdmSequence.Empty;

            for (int p = 1; p < predicates.Length; p++)
            {
                size = buf.Count;
                if (size == 0)
                    return XdmSequence.Empty;

                XPath2Expr pred = predicates[p];
                int write = 0;
                for (int i = 0; i < size; i++)
                {
                    state.ChargeSteps();
                    int pos = reverseAxis ? size - i : i + 1;
                    XPath2EvalFrame predFrame = new(buf[i], pos, size, locals);
                    XdmSequence res = Eval(pred, in predFrame);
                    if (MatchesPredicateResult(res, pos))
                        buf[write++] = buf[i];
                }

                if (write == 0)
                    return XdmSequence.Empty;
                if (write < size)
                    buf.RemoveRange(write, size - write);
            }

            return buf.Count == 1 ? XdmSequence.Singleton(buf[0]) : XdmSequence.WrapOwned(buf.ToArray());
        }
        finally
        {
            state.ReturnItemList(buf);
        }
    }

    private static bool MatchesPredicateResult(XdmSequence res, int pos)
    {
        if (res.Count == 1 && res[0].IsAtomic && XdmItem.IsNumericType(res[0].AtomicType!.Value))
        {
            XdmItem num = res[0];
            return num.AtomicType!.Value switch
            {
                XdmAtomicType.Integer => num.AsInteger() == pos,
                XdmAtomicType.Decimal => num.AsDecimal() == pos,
                XdmAtomicType.Double => num.AsDouble() == pos,
                XdmAtomicType.Float => num.AsFloat() == pos,
                _ => false,
            };
        }
        return res.EffectiveBooleanValue();
    }

    private void CollectAxisNodes(XmlXPathNode context, XPath2Axis axis, in XPath2NodeTest test, List<XmlXPathNode> output)
    {
        switch (axis)
        {
            case XPath2Axis.Self:
                state.ChargeSteps();
                if (XPath2TypeSystem.MatchesNodeTest(context, in test, axis))
                    output.Add(context);
                break;

            case XPath2Axis.Parent:
                state.ChargeSteps();
                if (context.Parent is { } parent && XPath2TypeSystem.MatchesNodeTest(parent, in test, axis))
                    output.Add(parent);
                break;

            case XPath2Axis.Child:
                foreach (XmlXPathNode child in context.EnumerateChildren())
                {
                    state.ChargeSteps();
                    if (XPath2TypeSystem.MatchesNodeTest(child, in test, axis))
                        AddBounded(output, child);
                }
                break;

            case XPath2Axis.Attribute:
                foreach (XmlXPathNode attr in context.EnumerateAttributes())
                {
                    state.ChargeSteps();
                    if (XPath2TypeSystem.MatchesNodeTest(attr, in test, axis))
                        AddBounded(output, attr);
                }
                break;

            case XPath2Axis.Namespace:
                foreach (XmlXPathNode ns in context.EnumerateNamespaces())
                {
                    state.ChargeSteps();
                    if (XPath2TypeSystem.MatchesNodeTest(ns, in test, axis))
                        AddBounded(output, ns);
                }
                break;

            case XPath2Axis.Descendant:
                CollectDescendantsIterative(context, includeSelf: false, in test, axis, output);
                break;

            case XPath2Axis.DescendantOrSelf:
                CollectDescendantsIterative(context, includeSelf: true, in test, axis, output);
                break;

            case XPath2Axis.Ancestor:
            {
                List<XmlXPathNode> anc = state.RentNodeList();
                try
                {
                    for (XmlXPathNode? cur = context.Parent; cur is { } a; cur = a.Parent)
                    {
                        state.ChargeSteps();
                        if (XPath2TypeSystem.MatchesNodeTest(a, in test, axis))
                            anc.Add(a);
                    }
                    anc.Reverse(); // Document order (predicate uses reverse AxisOrder)
                    for (int i = 0; i < anc.Count; i++)
                        AddBounded(output, anc[i]);
                }
                finally
                {
                    state.ReturnNodeList(anc);
                }
                break;
            }

            case XPath2Axis.AncestorOrSelf:
            {
                List<XmlXPathNode> anc = state.RentNodeList();
                try
                {
                    for (XmlXPathNode? cur = context; cur is { } a; cur = a.Parent)
                    {
                        state.ChargeSteps();
                        if (XPath2TypeSystem.MatchesNodeTest(a, in test, axis))
                            anc.Add(a);
                    }
                    anc.Reverse();
                    for (int i = 0; i < anc.Count; i++)
                        AddBounded(output, anc[i]);
                }
                finally
                {
                    state.ReturnNodeList(anc);
                }
                break;
            }

            case XPath2Axis.FollowingSibling:
                for (XmlXPathNode? cur = context.NextSibling; cur is { } s; cur = s.NextSibling)
                {
                    state.ChargeSteps();
                    if (XPath2TypeSystem.MatchesNodeTest(s, in test, axis))
                        AddBounded(output, s);
                }
                break;

            case XPath2Axis.PrecedingSibling:
            {
                List<XmlXPathNode> prev = state.RentNodeList();
                try
                {
                    for (XmlXPathNode? cur = context.PreviousSibling; cur is { } s; cur = s.PreviousSibling)
                    {
                        state.ChargeSteps();
                        if (XPath2TypeSystem.MatchesNodeTest(s, in test, axis))
                            prev.Add(s);
                    }
                    prev.Reverse();
                    for (int i = 0; i < prev.Count; i++)
                        AddBounded(output, prev[i]);
                }
                finally
                {
                    state.ReturnNodeList(prev);
                }
                break;
            }

            case XPath2Axis.Following:
            {
                XmlXPathNode? cur = context.Kind is XmlXPathNodeKind.Attribute or XmlXPathNodeKind.Namespace
                    ? context.Parent
                    : context;
                // Walk up ancestors collecting following-siblings and their subtrees.
                while (cur is { } n)
                {
                    if (n.Kind is XmlXPathNodeKind.Element && (context.Kind is XmlXPathNodeKind.Attribute or XmlXPathNodeKind.Namespace) && n.Equals(context.Parent!.Value))
                    {
                        // Children of the owning element follow its attributes/namespaces.
                        CollectDescendantsIterative(n, includeSelf: false, in test, axis, output);
                    }
                    for (XmlXPathNode? sib = n.NextSibling; sib is { } s; sib = s.NextSibling)
                        CollectDescendantsIterative(s, includeSelf: true, in test, axis, output);
                    cur = n.Parent;
                }
                break;
            }

            case XPath2Axis.Preceding:
            {
                List<XmlXPathNode> collected = state.RentNodeList();
                try
                {
                    XmlXPathNode? cur = context.Kind is XmlXPathNodeKind.Attribute or XmlXPathNodeKind.Namespace
                        ? context.Parent
                        : context;
                    while (cur is { } n)
                    {
                        for (XmlXPathNode? sib = n.PreviousSibling; sib is { } s; sib = s.PreviousSibling)
                            CollectDescendantsIterative(s, includeSelf: true, in test, axis, collected);
                        cur = n.Parent;
                    }
                    if (collected.Count > 1)
                        DeduplicateAndSortNodes(collected);
                    for (int i = 0; i < collected.Count; i++)
                        AddBounded(output, collected[i]);
                }
                finally
                {
                    state.ReturnNodeList(collected);
                }
                break;
            }
        }
    }

    private void CollectFusedDescendantChildWithPredicates(
        XmlXPathNode root,
        in XPath2NodeTest childTest,
        XPath2Expr[] predicates,
        XPath2ScopeFrame? locals,
        HashSet<XmlXPathNode>? visitedContainers,
        HashSet<XmlXPathNode>? seenOutput,
        List<XmlXPathNode> output)
    {
        List<XmlXPathNode> candidates = state.RentNodeList();
        try
        {
            XmlXPathNode cur = root;
            while (true)
            {
                state.ChargeSteps();
                if (cur.Kind is XmlXPathNodeKind.Root or XmlXPathNodeKind.Element)
                {
                    bool visitContainer = visitedContainers is null || visitedContainers.Add(cur);
                    if (visitContainer)
                    {
                        candidates.Clear();
                        foreach (XmlXPathNode ch in cur.EnumerateChildren())
                        {
                            state.ChargeSteps();
                            if (XPath2TypeSystem.MatchesNodeTest(ch, in childTest, XPath2Axis.Child))
                                AddBounded(candidates, ch);
                        }

                        if (candidates.Count > 0)
                        {
                            ApplyStepPredicatesInPlace(candidates, XPath2Axis.Child, predicates, locals);
                            for (int j = 0; j < candidates.Count; j++)
                            {
                                XmlXPathNode matched = candidates[j];
                                if (seenOutput is null || seenOutput.Add(matched))
                                    AddBounded(output, matched);
                            }
                        }

                        if (cur.FirstChild is { } firstChild)
                        {
                            cur = firstChild;
                            continue;
                        }
                    }
                }

                if (cur.Equals(root))
                    return;

                while (true)
                {
                    if (cur.NextSibling is { } next)
                    {
                        cur = next;
                        break;
                    }
                    if (cur.Parent is not { } p || p.Equals(root))
                        return;
                    cur = p;
                }
            }
        }
        finally
        {
            state.ReturnNodeList(candidates);
        }
    }

    private void CollectDescendantsIterative(XmlXPathNode root, bool includeSelf, in XPath2NodeTest test, XPath2Axis axis, List<XmlXPathNode> output)
    {
        if (includeSelf)
        {
            state.ChargeSteps();
            if (XPath2TypeSystem.MatchesNodeTest(root, in test, axis))
                AddBounded(output, root);
        }

        if (root.FirstChild is not { } first)
            return;

        // Iterative preorder traversal (zero CLR stack growth on deep documents).
        XmlXPathNode cur = first;
        while (true)
        {
            state.ChargeSteps();
            if (XPath2TypeSystem.MatchesNodeTest(cur, in test, axis))
                AddBounded(output, cur);

            if (cur.FirstChild is { } child)
            {
                cur = child;
                continue;
            }

            while (true)
            {
                if (cur.NextSibling is { } next)
                {
                    cur = next;
                    break;
                }
                if (cur.Parent is not { } p || p.Equals(root))
                    return;
                cur = p;
            }
        }
    }

    private void AddBounded(List<XmlXPathNode> output, XmlXPathNode node)
    {
        if (output.Count >= state.Options.MaxSequenceLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_SEQUENCE_LENGTH",
                string.Create(CultureInfo.InvariantCulture, $"XPath 2.0 node sequence exceeded MaxSequenceLength ({state.Options.MaxSequenceLength})."));
        }
        output.Add(node);
    }

    internal static XmlXPathNode GetDocumentRoot(XmlXPathNode node)
    {
        XmlXPathNode cur = node;
        while (cur.Parent is { } p)
            cur = p;
        return cur;
    }

    internal static void DeduplicateAndSortNodes(List<XmlXPathNode> nodes)
    {
        if (nodes.Count <= 1)
            return;

        nodes.Sort(static (a, b) => XPath2TypeSystem.CompareNodeOrder(a, b));
        int write = 1;
        for (int read = 1; read < nodes.Count; read++)
        {
            if (!nodes[read].Equals(nodes[write - 1]))
                nodes[write++] = nodes[read];
        }
        if (write < nodes.Count)
            nodes.RemoveRange(write, nodes.Count - write);
    }
}
