using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using CoreXml.XPath;

namespace CoreXml.XPath2.Internal;

internal static class XPath2Functions
{
    private const int MaxCachedRegexes = 128;
    private static readonly ConcurrentDictionary<(string Pattern, RegexOptions Options, TimeSpan Timeout), Regex> s_regexCache = new();
    private static int s_regexCacheCount;

    private static XmlXPathException CreateXPathException(XmlXPathFailureKind kind, string code, string message) =>
        new(kind, code, message);

    internal static XdmSequence Invoke(
        XPath2Evaluator evaluator,
        XPath2QNameRef name,
        XPath2Expr[] argExprs,
        in XPath2EvalFrame frame)
    {
        XPath2ExecutionState state = evaluator.State;

        // xs:* constructor functions
        if (string.Equals(name.NamespaceUri, XPath2Namespaces.Xs, StringComparison.Ordinal))
        {
            RequireArgCount(name.LocalName, argExprs.Length, 1, 1);
            if (!XPath2TypeSystem.TryParseAtomicTarget(name.LocalName, out XPath2AtomicTarget target))
                throw new XmlXPathException(XmlXPathFailureKind.UnknownFunction, "XPST0017", $"Unknown constructor function 'xs:{name.LocalName}()'.");
            XdmSequence arg = evaluator.Eval(argExprs[0], in frame);
            if (arg.Count == 0) return XdmSequence.Empty;
            if (arg.Count != 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", $"Constructor 'xs:{name.LocalName}()' expects at most one item.");
            return XdmSequence.Singleton(XPath2TypeSystem.CastAtomic(arg[0], target, state));
        }

        // Standard fn:* functions (and ISO Schematron current() / XSLT document())
        if (string.Equals(name.NamespaceUri, XPath2Namespaces.Fn, StringComparison.Ordinal))
        {
            if (TryInvokeBuiltIn(evaluator, name.LocalName, argExprs, in frame, out XdmSequence builtInResult))
                return builtInResult;
        }

        // Custom registered functions
        var evaluatedArgs = new XdmSequence[argExprs.Length];
        for (int i = 0; i < argExprs.Length; i++)
            evaluatedArgs[i] = evaluator.Eval(argExprs[i], in frame);

        XmlXPathNode ctxNode = frame.ContextItem is { IsNode: true } n ? n.AsNode() : state.CurrentNode;
        if (state.Context.TryInvokeFunction(name.NamespaceUri, name.LocalName, evaluatedArgs, ctxNode, out XdmSequence customResult))
            return customResult;

        throw new XmlXPathException(
            XmlXPathFailureKind.UnknownFunction,
            "XPST0017",
            $"Unknown XPath 2.0 function '{(name.Prefix.Length > 0 ? name.Prefix + ":" : string.Empty)}{name.LocalName}' with {argExprs.Length} argument(s).");
    }

    private static bool TryInvokeBuiltIn(
        XPath2Evaluator evaluator,
        string fn,
        XPath2Expr[] argExprs,
        in XPath2EvalFrame frame,
        out XdmSequence result)
    {
        XPath2ExecutionState state = evaluator.State;
        result = XdmSequence.Empty;

        switch (fn)
        {
            // Context functions
            case "position":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromInteger(frame.Position));
                return true;
            case "last":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromInteger(frame.Size));
                return true;
            case "current":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromNode(state.CurrentNode));
                return true;

            // Boolean functions
            case "true":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(true));
                return true;
            case "false":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(false));
                return true;
            case "boolean":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(evaluator.Eval(argExprs[0], in frame).EffectiveBooleanValue()));
                return true;
            case "not":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(!evaluator.Eval(argExprs[0], in frame).EffectiveBooleanValue()));
                return true;

            // Sequence functions
            case "empty":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(evaluator.Eval(argExprs[0], in frame).Count == 0));
                return true;
            case "exists":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(evaluator.Eval(argExprs[0], in frame).Count > 0));
                return true;
            case "count":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = XdmSequence.Singleton(XdmItem.FromInteger(evaluator.Eval(argExprs[0], in frame).Count));
                return true;
            case "zero-or-one":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count > 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0003", "fn:zero-or-one received more than one item.");
                result = seq;
                return true;
            }
            case "one-or-more":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0004", "fn:one-or-more received an empty sequence.");
                result = seq;
                return true;
            }
            case "exactly-one":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count != 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0005", "fn:exactly-one requires exactly one item.");
                result = seq;
                return true;
            }
            case "unordered":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = evaluator.Eval(argExprs[0], in frame);
                return true;
            case "reverse":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count <= 1) { result = seq; return true; }
                state.CheckSequenceLength(seq.Count);
                var arr = new XdmItem[seq.Count];
                for (int i = 0; i < arr.Length; i++)
                    arr[i] = seq[arr.Length - 1 - i];
                result = XdmSequence.WrapOwned(arr);
                return true;
            }
            case "subsequence":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                double startD = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state).AsDouble();
                double lenD = argExprs.Length == 3
                    ? RequireSingle(evaluator.Eval(argExprs[2], in frame), fn).Atomize(state).AsDouble()
                    : double.PositiveInfinity;
                if (double.IsNaN(startD) || double.IsPositiveInfinity(startD) || (argExprs.Length == 3 && (double.IsNaN(lenD) || double.IsNegativeInfinity(lenD))))
                    return true;
                double roundedStart = double.IsNegativeInfinity(startD) ? double.NegativeInfinity : Math.Floor(startD + 0.5);
                double roundedEnd = ! (argExprs.Length == 3) || double.IsPositiveInfinity(lenD)
                    ? double.PositiveInfinity
                    : roundedStart + Math.Floor(lenD + 0.5);
                if (double.IsNaN(roundedEnd) || roundedEnd <= 1.0)
                    return true;
                long start = double.IsNegativeInfinity(roundedStart) || roundedStart < 1.0 ? 1 : roundedStart > seq.Count ? seq.Count + 1L : (long)roundedStart;
                long endExcl = double.IsPositiveInfinity(roundedEnd) || roundedEnd > seq.Count + 1.0 ? seq.Count + 1L : (long)roundedEnd;
                if (endExcl <= start || start > seq.Count)
                    return true;
                int count = (int)(endExcl - start);
                state.CheckSequenceLength(count);
                var arr = new XdmItem[count];
                for (int i = 0; i < count; i++)
                    arr[i] = seq[(int)(start - 1 + i)];
                result = XdmSequence.WrapOwned(arr);
                return true;
            }
            case "remove":
            {
                RequireArgCount(fn, argExprs.Length, 2, 2);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                long pos = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state).AsInteger();
                if (pos < 1 || pos > seq.Count) { result = seq; return true; }
                state.CheckSequenceLength(seq.Count - 1);
                var arr = new XdmItem[seq.Count - 1];
                int w = 0;
                for (int i = 0; i < seq.Count; i++)
                {
                    if (i + 1 != pos)
                        arr[w++] = seq[i];
                }
                result = XdmSequence.WrapOwned(arr);
                return true;
            }
            case "insert-before":
            {
                RequireArgCount(fn, argExprs.Length, 3, 3);
                XdmSequence target = evaluator.Eval(argExprs[0], in frame);
                long pos = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state).AsInteger();
                XdmSequence inserts = evaluator.Eval(argExprs[2], in frame);
                state.CheckSequenceLength((long)target.Count + inserts.Count);
                if (target.Count == 0) { result = inserts; return true; }
                if (inserts.Count == 0) { result = target; return true; }
                int insertIdx = pos < 1 ? 0 : pos > target.Count ? target.Count : (int)(pos - 1);
                var arr = new XdmItem[target.Count + inserts.Count];
                int w = 0;
                for (int i = 0; i < insertIdx; i++) arr[w++] = target[i];
                for (int i = 0; i < inserts.Count; i++) arr[w++] = inserts[i];
                for (int i = insertIdx; i < target.Count; i++) arr[w++] = target[i];
                result = XdmSequence.WrapOwned(arr);
                return true;
            }
            case "distinct-values":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                if (argExprs.Length == 2) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state));
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                var tracker = new DistinctValueTracker(state);
                var distinct = new List<XdmItem>(Math.Min(seq.Count, 16));
                for (int i = 0; i < seq.Count; i++)
                {
                    state.ChargeSteps();
                    XdmItem atom = seq[i].Atomize(state);
                    if (tracker.TryAdd(atom))
                    {
                        state.CheckSequenceLength(distinct.Count + 1L);
                        distinct.Add(atom);
                    }
                }
                result = distinct.Count == 0 ? XdmSequence.Empty : distinct.Count == 1 ? XdmSequence.Singleton(distinct[0]) : XdmSequence.WrapOwned([.. distinct]);
                return true;
            }
            case "index-of":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                XdmItem search = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state);
                var indices = new List<XdmItem>();
                for (int i = 0; i < seq.Count; i++)
                {
                    state.ChargeSteps();
                    XdmItem atom = seq[i].Atomize(state);
                    // Per W3C F&O §15.1.3, untypedAtomic compares as xs:string in index-of unless matched via DeepEqualAtomics with string promotion.
                    XdmItem a = atom.AtomicType == XdmAtomicType.UntypedAtomic ? XdmItem.FromString(atom.StringValue) : atom;
                    XdmItem s = search.AtomicType == XdmAtomicType.UntypedAtomic ? XdmItem.FromString(search.StringValue) : search;
                    if (XdmItem.DeepEqualAtomics(a, s, state.Context.ImplicitTimezone) &&
                        !(a.AtomicType == XdmAtomicType.Double && double.IsNaN(a.AsDouble())) &&
                        !(a.AtomicType == XdmAtomicType.Float && float.IsNaN(a.AsFloat())))
                    {
                        state.CheckSequenceLength(indices.Count + 1L);
                        indices.Add(XdmItem.FromInteger(i + 1));
                    }
                }
                result = indices.Count == 0 ? XdmSequence.Empty : indices.Count == 1 ? XdmSequence.Singleton(indices[0]) : XdmSequence.WrapOwned([.. indices]);
                return true;
            }
            case "deep-equal":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                XdmSequence a = evaluator.Eval(argExprs[0], in frame);
                XdmSequence b = evaluator.Eval(argExprs[1], in frame);
                bool eq = a.Count == b.Count;
                if (eq)
                {
                    for (int i = 0; i < a.Count; i++)
                    {
                        state.ChargeSteps();
                        if (!a[i].DeepEquals(b[i], state))
                        {
                            eq = false;
                            break;
                        }
                    }
                }
                result = XdmSequence.Singleton(XdmItem.FromBoolean(eq));
                return true;
            }

            // Aggregates (preserving exact xs:decimal!)
            case "sum":
                RequireArgCount(fn, argExprs.Length, 1, 2);
                result = EvalSum(evaluator.Eval(argExprs[0], in frame), argExprs.Length == 2 ? evaluator.Eval(argExprs[1], in frame) : XdmSequence.Singleton(XdmItem.FromInteger(0)), state);
                return true;
            case "avg":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = EvalAvg(evaluator.Eval(argExprs[0], in frame), state);
                return true;
            case "min":
                RequireArgCount(fn, argExprs.Length, 1, 2);
                if (argExprs.Length == 2) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state));
                result = EvalMinMax(evaluator.Eval(argExprs[0], in frame), isMax: false, state);
                return true;
            case "max":
                RequireArgCount(fn, argExprs.Length, 1, 2);
                if (argExprs.Length == 2) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state));
                result = EvalMinMax(evaluator.Eval(argExprs[0], in frame), isMax: true, state);
                return true;

            // Numeric functions
            case "number":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) { result = XdmSequence.Singleton(XdmItem.FromDouble(double.NaN)); return true; }
                if (seq.Count != 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:number() expects at most one item.");
                try { result = XdmSequence.Singleton(XdmItem.FromDouble(seq[0].Atomize(state).AsDouble())); }
                catch (XmlXPathException ex) when (string.Equals(ex.FailureCode, "FORG0001", StringComparison.Ordinal))
                { result = XdmSequence.Singleton(XdmItem.FromDouble(double.NaN)); }
                return true;
            }
            case "abs":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = EvalNumericUnary(evaluator.Eval(argExprs[0], in frame), fn, state, static (t, x) => t switch
                {
                    XdmAtomicType.Integer => x.AsInteger() == long.MinValue ? XdmItem.FromDecimal(-(decimal)long.MinValue) : XdmItem.FromInteger(Math.Abs(x.AsInteger())),
                    XdmAtomicType.Decimal => XdmItem.FromDecimal(Math.Abs(x.AsDecimal())),
                    XdmAtomicType.Float => XdmItem.FromFloat(MathF.Abs(x.AsFloat())),
                    _ => XdmItem.FromDouble(Math.Abs(x.AsDouble())),
                });
                return true;
            case "ceiling":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = EvalNumericUnary(evaluator.Eval(argExprs[0], in frame), fn, state, static (t, x) => t switch
                {
                    XdmAtomicType.Integer => x,
                    XdmAtomicType.Decimal => XdmItem.FromDecimal(decimal.Ceiling(x.AsDecimal())),
                    XdmAtomicType.Float => XdmItem.FromFloat(MathF.Ceiling(x.AsFloat())),
                    _ => XdmItem.FromDouble(Math.Ceiling(x.AsDouble())),
                });
                return true;
            case "floor":
                RequireArgCount(fn, argExprs.Length, 1, 1);
                result = EvalNumericUnary(evaluator.Eval(argExprs[0], in frame), fn, state, static (t, x) => t switch
                {
                    XdmAtomicType.Integer => x,
                    XdmAtomicType.Decimal => XdmItem.FromDecimal(decimal.Floor(x.AsDecimal())),
                    XdmAtomicType.Float => XdmItem.FromFloat(MathF.Floor(x.AsFloat())),
                    _ => XdmItem.FromDouble(Math.Floor(x.AsDouble())),
                });
                return true;
            case "round":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence val = evaluator.Eval(argExprs[0], in frame);
                if (val.Count == 0) return true;
                long precision = argExprs.Length == 2 ? RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state).AsInteger() : 0;
                result = XdmSequence.Singleton(RoundHalfToPositiveInfinity(RequireSingle(val, fn).Atomize(state), precision));
                return true;
            }
            case "round-half-to-even":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence val = evaluator.Eval(argExprs[0], in frame);
                if (val.Count == 0) return true;
                long precision = argExprs.Length == 2 ? RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state).AsInteger() : 0;
                result = XdmSequence.Singleton(RoundHalfToEven(RequireSingle(val, fn).Atomize(state), precision));
                return true;
            }

            // String functions
            case "string":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) { result = XdmSequence.Singleton(XdmItem.FromString(string.Empty)); return true; }
                if (seq.Count != 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:string() expects at most one item.");
                result = XdmSequence.Singleton(XdmItem.FromString(seq[0].GetStringValue(state)));
                return true;
            }
            case "concat":
            {
                RequireArgCount(fn, argExprs.Length, 2, int.MaxValue);
                var sb = new StringBuilder(64);
                for (int i = 0; i < argExprs.Length; i++)
                {
                    XdmSequence part = evaluator.Eval(argExprs[i], in frame);
                    if (part.Count == 0) continue;
                    if (part.Count != 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:concat() arguments must be at most one item.");
                    string s = part[0].GetStringValue(state);
                    state.EnsureStringLengthOnly((long)sb.Length + s.Length);
                    state.CheckAndChargeString(s.Length);
                    sb.Append(s);
                }
                result = XdmSequence.Singleton(XdmItem.FromString(sb.ToString()));
                return true;
            }
            case "string-join":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                string sep = argExprs.Length == 2 ? OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state) : string.Empty;
                if (seq.Count == 0) { result = XdmSequence.Singleton(XdmItem.FromString(string.Empty)); return true; }
                var sb = new StringBuilder(Math.Min(seq.Count * 8, 1024));
                long totalAdded = 0;
                for (int i = 0; i < seq.Count; i++)
                {
                    state.ChargeSteps();
                    string part = seq[i].GetStringValue(state);
                    long stepAdd = (i > 0 ? sep.Length : 0L) + part.Length;
                    state.EnsureStringLengthOnly(totalAdded + stepAdd);
                    totalAdded += stepAdd;
                    if (i > 0) sb.Append(sep);
                    sb.Append(part);
                }
                state.CheckAndChargeString(totalAdded);
                result = XdmSequence.Singleton(XdmItem.FromString(sb.ToString()));
                return true;
            }
            case "substring":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                string src = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                double startD = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).Atomize(state).AsDouble();
                double lenD = argExprs.Length == 3 ? RequireSingle(evaluator.Eval(argExprs[2], in frame), fn).Atomize(state).AsDouble() : double.PositiveInfinity;
                string sub = EvalSubstring(src, startD, lenD, argExprs.Length == 3);
                state.CheckAndChargeString(sub.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(sub));
                return true;
            }
            case "string-length":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                string src = argExprs.Length == 0 ? ContextItemString(in frame, state) : OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                result = XdmSequence.Singleton(XdmItem.FromInteger(CountRunes(src)));
                return true;
            }
            case "normalize-space":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                string src = argExprs.Length == 0 ? ContextItemString(in frame, state) : OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string collapsed = XmlWhitespace.Collapse(src);
                state.CheckAndChargeString(collapsed.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(collapsed));
                return true;
            }
            case "normalize-unicode":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                string src = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                state.EnsureStringLengthOnly(src.Length);
                string form = argExprs.Length == 2 ? OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state).Trim().ToUpperInvariant() : "NFC";
                string normalized;
                try
                {
                    normalized = form switch
                    {
                        "" => src,
                        "NFC" => src.Normalize(NormalizationForm.FormC),
                        "NFD" => src.Normalize(NormalizationForm.FormD),
                        "NFKC" => src.Normalize(NormalizationForm.FormKC),
                        "NFKD" => src.Normalize(NormalizationForm.FormKD),
                        _ => throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOCH0003", $"Unsupported normalization form '{form}'."),
                    };
                }
                catch (ArgumentException)
                {
                    throw CreateXPathException(XmlXPathFailureKind.InvalidExpression, "FOCH0003", "Input string contains invalid Unicode surrogate code units for normalization.");
                }
                state.CheckAndChargeString(normalized.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(normalized));
                return true;
            }
            case "upper-case":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                string raw = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                state.EnsureStringLengthOnly(raw.Length);
                string src = raw.ToUpperInvariant();
                state.CheckAndChargeString(src.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(src));
                return true;
            }
            case "lower-case":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                string raw = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                state.EnsureStringLengthOnly(raw.Length);
                string src = raw.ToLowerInvariant();
                state.CheckAndChargeString(src.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(src));
                return true;
            }
            case "translate":
            {
                RequireArgCount(fn, argExprs.Length, 3, 3);
                string src = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string map = OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state);
                string trans = OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state);
                string outStr = EvalTranslate(src, map, trans, state);
                result = XdmSequence.Singleton(XdmItem.FromString(outStr));
                return true;
            }
            case "contains":
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                result = XdmSequence.Singleton(XdmItem.FromBoolean(
                    OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state)
                        .Contains(OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state), StringComparison.Ordinal)));
                return true;
            case "starts-with":
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                result = XdmSequence.Singleton(XdmItem.FromBoolean(
                    OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state)
                        .StartsWith(OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state), StringComparison.Ordinal)));
                return true;
            case "ends-with":
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                result = XdmSequence.Singleton(XdmItem.FromBoolean(
                    OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state)
                        .EndsWith(OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state), StringComparison.Ordinal)));
                return true;
            case "substring-before":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                string s = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string needle = OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state);
                int idx = s.IndexOf(needle, StringComparison.Ordinal);
                string sub = idx <= 0 ? string.Empty : s[..idx];
                if (sub.Length > 0) state.CheckAndChargeString(sub.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(sub));
                return true;
            }
            case "substring-after":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                string s = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string needle = OptionalSingleString(evaluator.Eval(argExprs[1], in frame), fn, state);
                int idx = s.IndexOf(needle, StringComparison.Ordinal);
                string sub = idx < 0 ? string.Empty : s[(idx + needle.Length)..];
                if (sub.Length > 0) state.CheckAndChargeString(sub.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(sub));
                return true;
            }
            case "compare":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                if (argExprs.Length == 3) ValidateCollation(OptionalSingleString(evaluator.Eval(argExprs[2], in frame), fn, state));
                XdmSequence a = evaluator.Eval(argExprs[0], in frame);
                XdmSequence b = evaluator.Eval(argExprs[1], in frame);
                if (a.Count == 0 || b.Count == 0) return true;
                int cmp = string.CompareOrdinal(RequireSingle(a, fn).GetStringValue(state), RequireSingle(b, fn).GetStringValue(state));
                result = XdmSequence.Singleton(XdmItem.FromInteger(cmp < 0 ? -1 : cmp > 0 ? 1 : 0));
                return true;
            }
            case "codepoints-to-string":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                state.EnsureStringLengthOnly(seq.Count);
                var sb = new StringBuilder(Math.Min(seq.Count, Math.Min(4096, state.Options.MaxStringLength)));
                for (int i = 0; i < seq.Count; i++)
                {
                    state.ChargeSteps();
                    long cp = seq[i].Atomize(state).AsInteger();
                    if (cp < 0 || cp > 0x10FFFF || !Rune.TryCreate((int)cp, out Rune rune) || !IsValidXmlChar((int)cp))
                        throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOCH0001", string.Create(CultureInfo.InvariantCulture, $"Invalid XML Unicode code point {cp}."));
                    state.EnsureStringLengthOnly(sb.Length + rune.Utf16SequenceLength);
                    sb.Append(rune);
                }
                state.CheckAndChargeString(sb.Length);
                result = XdmSequence.Singleton(XdmItem.FromString(sb.ToString()));
                return true;
            }
            case "string-to-codepoints":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                string s = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                if (s.Length == 0) return true;
                state.CheckSequenceLength(((long)s.Length + 1) / 2);
                var items = new List<XdmItem>(Math.Min(s.Length, 4096));
                foreach (Rune r in s.EnumerateRunes())
                {
                    state.ChargeSteps();
                    state.CheckSequenceLength(items.Count + 1L);
                    items.Add(XdmItem.FromInteger(r.Value));
                }
                result = XdmSequence.WrapOwned([.. items]);
                return true;
            }
            case "encode-for-uri":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                string s = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string encoded = EncodeForUri(s, state);
                result = XdmSequence.Singleton(XdmItem.FromString(encoded));
                return true;
            }

            // Regex functions (strictly RegexOptions.NonBacktracking | RegexOptions.CultureInvariant!)
            case "matches":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                string input = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string pattern = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).GetStringValue(state);
                string flags = argExprs.Length == 3 ? RequireSingle(evaluator.Eval(argExprs[2], in frame), fn).GetStringValue(state) : string.Empty;
                Regex rx = CompileNonBacktrackingRegex(pattern, flags, state.Options);
                try
                {
                    result = XdmSequence.Singleton(XdmItem.FromBoolean(rx.IsMatch(input)));
                }
                catch (RegexMatchTimeoutException ex)
                {
                    throw new XmlXPathException(XmlXPathFailureKind.LimitExceeded, "CXML_XPATH2_REGEX_TIMEOUT", "Regex evaluation timed out.", innerException: ex);
                }
                return true;
            }
            case "replace":
            {
                RequireArgCount(fn, argExprs.Length, 3, 4);
                string input = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string pattern = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).GetStringValue(state);
                string replacement = RequireSingle(evaluator.Eval(argExprs[2], in frame), fn).GetStringValue(state);
                string flags = argExprs.Length == 4 ? RequireSingle(evaluator.Eval(argExprs[3], in frame), fn).GetStringValue(state) : string.Empty;
                result = XdmSequence.Singleton(XdmItem.FromString(EvalRegexReplace(input, pattern, replacement, flags, state)));
                return true;
            }
            case "tokenize":
            {
                RequireArgCount(fn, argExprs.Length, 2, 3);
                string input = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string pattern = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).GetStringValue(state);
                string flags = argExprs.Length == 3 ? RequireSingle(evaluator.Eval(argExprs[2], in frame), fn).GetStringValue(state) : string.Empty;
                result = EvalRegexTokenize(input, pattern, flags, state);
                return true;
            }

            // Current date/time & component extractors & timezone adjustment
            case "current-dateTime":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromDateTime(XdmDateTime.FromDateTimeOffset(state.CurrentDateTime)));
                return true;
            case "current-date":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromDate(XdmDateTime.FromDateTimeOffset(state.CurrentDateTime).Date));
                return true;
            case "current-time":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromTime(XdmDateTime.FromDateTimeOffset(state.CurrentDateTime).Time));
                return true;
            case "implicit-timezone":
                RequireArgCount(fn, argExprs.Length, 0, 0);
                result = XdmSequence.Singleton(XdmItem.FromDuration(XdmDuration.FromTimeSpan(state.Context.ImplicitTimezone)));
                return true;
            case "dateTime":
            {
                RequireArgCount(fn, argExprs.Length, 2, 2);
                XdmSequence dSeq = evaluator.Eval(argExprs[0], in frame);
                XdmSequence tSeq = evaluator.Eval(argExprs[1], in frame);
                if (dSeq.Count == 0 || tSeq.Count == 0) return true;
                XdmDate d = RequireSingle(dSeq, fn).AsDate();
                XdmTime t = RequireSingle(tSeq, fn).AsTime();
                TimeSpan? tz;
                if (d.TimezoneOffset is not null && t.TimezoneOffset is not null && d.TimezoneOffset != t.TimezoneOffset)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FORG0008", "Date and time have conflicting timezones.");
                tz = d.TimezoneOffset ?? t.TimezoneOffset;
                result = XdmSequence.Singleton(XdmItem.FromDateTime(new XdmDateTime(d.Year, d.Month, d.Day, t.Hour, t.Minute, t.Second, tz)));
                return true;
            }
            case "year-from-dateTime":
                return ExtractDateTime(evaluator, argExprs, in frame, fn, static dt => XdmItem.FromInteger(dt.Year), out result);
            case "month-from-dateTime":
                return ExtractDateTime(evaluator, argExprs, in frame, fn, static dt => XdmItem.FromInteger(dt.Month), out result);
            case "day-from-dateTime":
                return ExtractDateTime(evaluator, argExprs, in frame, fn, static dt => XdmItem.FromInteger(dt.Day), out result);
            case "hours-from-dateTime":
                return ExtractDateTime(evaluator, argExprs, in frame, fn, static dt => XdmItem.FromInteger(dt.Hour), out result);
            case "minutes-from-dateTime":
                return ExtractDateTime(evaluator, argExprs, in frame, fn, static dt => XdmItem.FromInteger(dt.Minute), out result);
            case "seconds-from-dateTime":
                return ExtractDateTime(evaluator, argExprs, in frame, fn, static dt => XdmItem.FromDecimal(dt.Second), out result);
            case "timezone-from-dateTime":
                return ExtractDateTimeOpt(evaluator, argExprs, in frame, fn, static dt => dt.TimezoneOffset is { } tz ? XdmItem.FromDuration(XdmDuration.FromTimeSpan(tz)) : null, out result);
            case "year-from-date":
                return ExtractDate(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Year), out result);
            case "month-from-date":
                return ExtractDate(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Month), out result);
            case "day-from-date":
                return ExtractDate(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Day), out result);
            case "timezone-from-date":
                return ExtractDateOpt(evaluator, argExprs, in frame, fn, static d => d.TimezoneOffset is { } tz ? XdmItem.FromDuration(XdmDuration.FromTimeSpan(tz)) : null, out result);
            case "hours-from-time":
                return ExtractTime(evaluator, argExprs, in frame, fn, static t => XdmItem.FromInteger(t.Hour), out result);
            case "minutes-from-time":
                return ExtractTime(evaluator, argExprs, in frame, fn, static t => XdmItem.FromInteger(t.Minute), out result);
            case "seconds-from-time":
                return ExtractTime(evaluator, argExprs, in frame, fn, static t => XdmItem.FromDecimal(t.Second), out result);
            case "timezone-from-time":
                return ExtractTimeOpt(evaluator, argExprs, in frame, fn, static t => t.TimezoneOffset is { } tz ? XdmItem.FromDuration(XdmDuration.FromTimeSpan(tz)) : null, out result);
            case "years-from-duration":
                return ExtractDuration(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Years), out result);
            case "months-from-duration":
                return ExtractDuration(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Months), out result);
            case "days-from-duration":
                return ExtractDuration(evaluator, argExprs, in frame, fn, static d =>
                {
                    try { return XdmItem.FromInteger(d.Days); }
                    catch (OverflowException) { throw CreateXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", "Duration days component overflows xs:integer."); }
                }, out result);
            case "hours-from-duration":
                return ExtractDuration(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Hours), out result);
            case "minutes-from-duration":
                return ExtractDuration(evaluator, argExprs, in frame, fn, static d => XdmItem.FromInteger(d.Minutes), out result);
            case "seconds-from-duration":
                return ExtractDuration(evaluator, argExprs, in frame, fn, static d => XdmItem.FromDecimal(d.Seconds), out result);
            case "adjust-dateTime-to-timezone":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                XdmDateTime dt = RequireSingle(seq, fn).AsDateTime();
                TimeSpan? targetTz = ResolveTargetTimezone(evaluator, argExprs, in frame, state, fn);
                try { result = XdmSequence.Singleton(XdmItem.FromDateTime(dt.AdjustTimezone(targetTz))); }
                catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0001", ex.Message, innerException: ex); }
                return true;
            }
            case "adjust-date-to-timezone":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                XdmDate d = RequireSingle(seq, fn).AsDate();
                TimeSpan? targetTz = ResolveTargetTimezone(evaluator, argExprs, in frame, state, fn);
                try { result = XdmSequence.Singleton(XdmItem.FromDate(d.AdjustTimezone(targetTz))); }
                catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0001", ex.Message, innerException: ex); }
                return true;
            }
            case "adjust-time-to-timezone":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                XdmTime t = RequireSingle(seq, fn).AsTime();
                TimeSpan? targetTz = ResolveTargetTimezone(evaluator, argExprs, in frame, state, fn);
                try { result = XdmSequence.Singleton(XdmItem.FromTime(t.AdjustTimezone(targetTz))); }
                catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0001", ex.Message, innerException: ex); }
                return true;
            }

            // Node / QName / Error functions
            case "name":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                result = XdmSequence.Singleton(XdmItem.FromString(seq.Count == 0 ? string.Empty : RequireSingle(seq, fn).AsNode().Name));
                return true;
            }
            case "local-name":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                result = XdmSequence.Singleton(XdmItem.FromString(seq.Count == 0 ? string.Empty : RequireSingle(seq, fn).AsNode().LocalName));
                return true;
            }
            case "namespace-uri":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                result = XdmSequence.Singleton(XdmItem.FromAnyUri(seq.Count == 0 ? string.Empty : RequireSingle(seq, fn).AsNode().NamespaceUri));
                return true;
            }
            case "root":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                result = XdmSequence.Singleton(XdmItem.FromNode(XPath2Evaluator.GetDocumentRoot(RequireSingle(seq, fn).AsNode())));
                return true;
            }
            case "base-uri":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                string? baseUri = ComputeBaseUri(RequireSingle(seq, fn).AsNode(), state);
                if (baseUri is not null)
                    result = XdmSequence.Singleton(XdmItem.FromAnyUri(baseUri));
                return true;
            }
            case "node-name":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                XmlXPathNode n = RequireSingle(seq, fn).AsNode();
                if (n.LocalName.Length == 0) return true;
                result = XdmSequence.Singleton(XdmItem.FromQName(new XdmQName(n.LocalName, n.NamespaceUri, n.Prefix)));
                return true;
            }
            case "data":
            {
                RequireArgCount(fn, argExprs.Length, 0, 1);
                XdmSequence seq = argExprs.Length == 0 ? ContextItemSeq(in frame) : evaluator.Eval(argExprs[0], in frame);
                result = seq.Atomize(state);
                return true;
            }
            case "id":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                XdmSequence idsSeq = evaluator.Eval(argExprs[0], in frame);
                XmlXPathNode targetNode = argExprs.Length == 2
                    ? RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).AsNode()
                    : RequireNodeContext(in frame, fn);
                result = EvalIdLookup(idsSeq, targetNode, state);
                return true;
            }
            case "lang":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                string testLang = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                XmlXPathNode node = argExprs.Length == 2
                    ? RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).AsNode()
                    : RequireNodeContext(in frame, fn);
                result = XdmSequence.Singleton(XdmItem.FromBoolean(MatchesXmlLang(node, testLang, state)));
                return true;
            }
            case "QName":
            {
                RequireArgCount(fn, argExprs.Length, 2, 2);
                string uri = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                string qname = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).GetStringValue(state);
                result = XdmSequence.Singleton(XdmItem.FromQName(ParseQName(uri, qname)));
                return true;
            }
            case "prefix-from-QName":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                string p = RequireSingle(seq, fn).AsQName().Prefix;
                if (p.Length > 0) result = XdmSequence.Singleton(XdmItem.FromString(p));
                return true;
            }
            case "local-name-from-QName":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                result = XdmSequence.Singleton(XdmItem.FromString(RequireSingle(seq, fn).AsQName().LocalName));
                return true;
            }
            case "namespace-uri-from-QName":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence seq = evaluator.Eval(argExprs[0], in frame);
                if (seq.Count == 0) return true;
                result = XdmSequence.Singleton(XdmItem.FromAnyUri(RequireSingle(seq, fn).AsQName().NamespaceUri));
                return true;
            }
            case "resolve-QName":
            {
                RequireArgCount(fn, argExprs.Length, 2, 2);
                XdmSequence qSeq = evaluator.Eval(argExprs[0], in frame);
                if (qSeq.Count == 0) return true;
                string lexical = RequireSingle(qSeq, fn).GetStringValue(state).Trim();
                XmlXPathNode elem = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).AsNode();
                result = XdmSequence.Singleton(XdmItem.FromQName(ResolveQNameOnElement(lexical, elem, state)));
                return true;
            }
            case "in-scope-prefixes":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XmlXPathNode elem = RequireSingle(evaluator.Eval(argExprs[0], in frame), fn).AsNode();
                if (elem.Kind != XmlXPathNodeKind.Element)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:in-scope-prefixes() requires an element node.");
                var prefixes = new List<XdmItem>(8);
                foreach (XmlXPathNode ns in elem.EnumerateNamespaces())
                {
                    state.ChargeSteps();
                    state.CheckSequenceLength(prefixes.Count + 1L);
                    prefixes.Add(XdmItem.FromString(ns.LocalName));
                }
                result = prefixes.Count == 0 ? XdmSequence.Empty : XdmSequence.WrapOwned([.. prefixes]);
                return true;
            }
            case "namespace-uri-for-prefix":
            {
                RequireArgCount(fn, argExprs.Length, 2, 2);
                string prefix = OptionalSingleString(evaluator.Eval(argExprs[0], in frame), fn, state);
                XmlXPathNode elem = RequireSingle(evaluator.Eval(argExprs[1], in frame), fn).AsNode();
                if (elem.Kind != XmlXPathNodeKind.Element)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:namespace-uri-for-prefix() second argument must be an element node.");
                foreach (XmlXPathNode ns in elem.EnumerateNamespaces())
                {
                    if (string.Equals(ns.LocalName, prefix, StringComparison.Ordinal))
                    {
                        string nsUri = XdmItem.GetNodeStringValue(ns, state);
                        if (nsUri.Length > 0)
                            result = XdmSequence.Singleton(XdmItem.FromAnyUri(nsUri));
                        return true;
                    }
                }
                return true;
            }
            case "error":
            {
                RequireArgCount(fn, argExprs.Length, 0, 3);
                string code = argExprs.Length >= 1 && evaluator.Eval(argExprs[0], in frame) is { Count: 1 } codeSeq
                    ? codeSeq[0].GetStringValue(state)
                    : "FOER0000";
                if (string.IsNullOrWhiteSpace(code))
                    code = "FOER0000";
                string desc = argExprs.Length >= 2 && evaluator.Eval(argExprs[1], in frame) is { Count: 1 } descSeq
                    ? descSeq[0].GetStringValue(state)
                    : "XPath 2.0 fn:error() invoked.";
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, code, desc);
            }

            // Fail-closed external document access (requires explicit IXmlXPath2DocumentResolver)
            case "doc":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence uriSeq = evaluator.Eval(argExprs[0], in frame);
                if (state.Context.DocumentResolver is null)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.LimitExceeded,
                        "CXML_XPATH2_EXTERNAL_DOCUMENT_DENIED",
                        "fn:doc() is denied by default. Supply an explicit IXmlXPath2DocumentResolver.");
                }
                if (uriSeq.Count == 0) return true;
                string uri = RequireSingle(uriSeq, fn).GetStringValue(state);
                string? baseUri = frame.ContextItem is { IsNode: true } cn ? ComputeBaseUri(cn.AsNode(), state) : null;
                XmlXPathNode root = state.ResolveExternalDocument(uri, baseUri, allowMissingReturnNull: false);
                result = XdmSequence.Singleton(XdmItem.FromNode(root));
                return true;
            }
            case "doc-available":
            {
                RequireArgCount(fn, argExprs.Length, 1, 1);
                XdmSequence uriSeq = evaluator.Eval(argExprs[0], in frame);
                if (state.Context.DocumentResolver is null)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.LimitExceeded,
                        "CXML_XPATH2_EXTERNAL_DOCUMENT_DENIED",
                        "fn:doc-available() is denied by default. Supply an explicit IXmlXPath2DocumentResolver.");
                }
                if (uriSeq.Count == 0)
                {
                    result = XdmSequence.Singleton(XdmItem.FromBoolean(false));
                    return true;
                }
                string uri = RequireSingle(uriSeq, fn).GetStringValue(state);
                string? baseUri = frame.ContextItem is { IsNode: true } cn ? ComputeBaseUri(cn.AsNode(), state) : null;
                bool available;
                try
                {
                    available = state.Context.DocumentResolver.ResolveDocument(uri, baseUri) is not null;
                }
                catch (XmlXPathException ex) when (ex.FailureKind == XmlXPathFailureKind.LimitExceeded)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Per W3C F&O §15.5.5, fn:doc-available returns false when document retrieval/parsing fails.
                    available = false;
                }
                result = XdmSequence.Singleton(XdmItem.FromBoolean(available));
                return true;
            }
            case "document":
            {
                RequireArgCount(fn, argExprs.Length, 1, 2);
                if (state.Context.DocumentResolver is null)
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.LimitExceeded,
                        "CXML_XPATH2_EXTERNAL_DOCUMENT_DENIED",
                        "document() is denied by default. Supply an explicit IXmlXPath2DocumentResolver.");
                }
                XdmSequence uriSeq = evaluator.Eval(argExprs[0], in frame);
                state.CheckSequenceLength(uriSeq.Count);
                string? baseUri = argExprs.Length == 2 && evaluator.Eval(argExprs[1], in frame) is { Count: 1 } bSeq
                    ? ComputeBaseUri(bSeq[0].AsNode(), state)
                    : (frame.ContextItem is { IsNode: true } cn ? ComputeBaseUri(cn.AsNode(), state) : null);
                var docs = new List<XmlXPathNode>(Math.Min(uriSeq.Count, 16));
                for (int i = 0; i < uriSeq.Count; i++)
                {
                    state.ChargeSteps();
                    string uri = uriSeq[i].GetStringValue(state);
                    XmlXPathNode root = state.ResolveExternalDocument(uri, baseUri, allowMissingReturnNull: false);
                    docs.Add(root);
                }
                if (docs.Count > 1) XPath2Evaluator.DeduplicateAndSortNodes(docs);
                var items = new XdmItem[docs.Count];
                for (int i = 0; i < items.Length; i++) items[i] = XdmItem.FromNode(docs[i]);
                result = docs.Count == 0 ? XdmSequence.Empty : XdmSequence.WrapOwned(items);
                return true;
            }

            default:
                return false;
        }
    }

    private static Regex CompileNonBacktrackingRegex(string pattern, string flags, XmlXPath2Options options)
    {
        if (pattern.Length > options.MaxRegexPatternLength)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_REGEX_PATTERN",
                string.Create(CultureInfo.InvariantCulture, $"Regex pattern length ({pattern.Length}) exceeded MaxRegexPatternLength ({options.MaxRegexPatternLength})."));
        }

        RegexOptions rxOpts = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
        for (int i = 0; i < flags.Length; i++)
        {
            rxOpts |= flags[i] switch
            {
                's' => RegexOptions.Singleline,
                'm' => RegexOptions.Multiline,
                'i' => RegexOptions.IgnoreCase,
                'x' => RegexOptions.IgnorePatternWhitespace,
                _ => throw new XmlXPathException(
                    XmlXPathFailureKind.InvalidExpression,
                    "FORX0001",
                    $"Unsupported regex flag '{flags[i]}'."),
            };
        }

        var key = (pattern, rxOpts, options.RegexMatchTimeout);
        if (s_regexCache.TryGetValue(key, out Regex? cached))
            return cached;

        // Reject backreferences, lookarounds, atomic groups, and conditional constructs explicitly
        // before passing to RegexOptions.NonBacktracking (fail closed, never fall back to backtracking).
        ValidatePatternNoBackreferencesOrLookarounds(pattern, rxOpts);

        Regex compiled;
        try
        {
            compiled = new Regex(pattern, rxOpts, options.RegexMatchTimeout);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidExpression,
                "CXML_XPATH2_UNSUPPORTED_REGEX",
                "Regex pattern is invalid or unsupported under NonBacktracking mode.",
                innerException: ex);
        }

        if (Interlocked.Increment(ref s_regexCacheCount) <= MaxCachedRegexes)
        {
            if (!s_regexCache.TryAdd(key, compiled))
                Interlocked.Decrement(ref s_regexCacheCount);
        }
        else
        {
            Interlocked.Decrement(ref s_regexCacheCount);
        }

        return compiled;
    }

    private const int MaxQuantifierBound = 10_000;

    [StructLayout(LayoutKind.Auto)]
    private struct RegexGroupFrame
    {
        public long CompletedBranchesSum;
        public long CurrentBranchSum;
        public long LastAtom;
        public bool SavedIgnoreWs;
    }

    private static void ValidatePatternNoBackreferencesOrLookarounds(string pattern, RegexOptions options)
    {
        bool ignoreWs = options.HasFlag(RegexOptions.IgnorePatternWhitespace);
        var groupStack = new List<RegexGroupFrame>(4) { default };
        int pos = 0;
        while (pos < pattern.Length)
        {
            char c = pattern[pos++];
            if (c == '\\')
            {
                if (pos >= pattern.Length)
                    break;
                char next = pattern[pos++];
                if ((uint)(next - '1') <= 8 || next == 'k')
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "CXML_XPATH2_UNSUPPORTED_REGEX",
                        "Regex backreferences are forbidden in linear-time NonBacktracking mode.");
                }
                if (next == 'c')
                {
                    if (pos < pattern.Length)
                        pos++;
                }
                else if (next is 'p' or 'P' && pos < pattern.Length && pattern[pos] == '{')
                {
                    int closeBrace = pattern.AsSpan(pos + 1).IndexOf('}');
                    pos = closeBrace >= 0 ? pos + 1 + closeBrace + 1 : pattern.Length;
                }
                else if (next == 'x')
                {
                    for (int h = 0; h < 2 && pos < pattern.Length && char.IsAsciiHexDigit(pattern[pos]); h++)
                        pos++;
                }
                else if (next == 'u')
                {
                    for (int h = 0; h < 4 && pos < pattern.Length && char.IsAsciiHexDigit(pattern[pos]); h++)
                        pos++;
                }
                RecordRegexAtom(groupStack, 1L);
                continue;
            }

            if (ignoreWs)
            {
                if (c == '#')
                {
                    int nl = pattern.AsSpan(pos).IndexOf('\n');
                    pos = nl >= 0 ? pos + nl + 1 : pattern.Length;
                    continue;
                }

                if (c is ' ' or '\t' or '\n' or '\r' or '\f' or '\v')
                    continue;
            }

            if (c == '[')
            {
                SkipCharClass(pattern, ref pos);
                RecordRegexAtom(groupStack, 1L);
                continue;
            }

            if (c == '|')
            {
                RegexGroupFrame frame = groupStack[^1];
                frame.CompletedBranchesSum = SaturatingAdd(frame.CompletedBranchesSum, frame.CurrentBranchSum);
                frame.CurrentBranchSum = 0;
                frame.LastAtom = 0;
                groupStack[^1] = frame;
                continue;
            }

            if (c == ')')
            {
                if (groupStack.Count > 1)
                {
                    RegexGroupFrame closed = groupStack[^1];
                    groupStack.RemoveAt(groupStack.Count - 1);
                    ignoreWs = closed.SavedIgnoreWs;
                    long groupCost = Math.Max(1L, SaturatingAdd(closed.CompletedBranchesSum, closed.CurrentBranchSum));
                    RecordRegexAtom(groupStack, groupCost);
                }
                continue;
            }

            if (c == '(')
            {
                if (pos + 1 < pattern.Length && pattern[pos] == '?' && pattern[pos + 1] == '#')
                {
                    int closeComment = pattern.AsSpan(pos + 2).IndexOf(')');
                    pos = closeComment >= 0 ? pos + 2 + closeComment + 1 : pattern.Length;
                    continue;
                }

                groupStack.Add(new RegexGroupFrame { SavedIgnoreWs = ignoreWs });
                if (pos < pattern.Length && pattern[pos] == '?')
                {
                    pos++;
                    if (pos < pattern.Length)
                    {
                        char kind = pattern[pos];
                        if (kind is '=' or '!' or '>' or '(')
                        {
                            throw new XmlXPathException(
                                XmlXPathFailureKind.InvalidExpression,
                                "CXML_XPATH2_UNSUPPORTED_REGEX",
                                "Regex lookarounds, atomic groups, and conditional constructs are forbidden in linear-time NonBacktracking mode.");
                        }
                        if (kind == '<')
                        {
                            if (pos + 1 < pattern.Length && pattern[pos + 1] is '=' or '!')
                            {
                                throw new XmlXPathException(
                                    XmlXPathFailureKind.InvalidExpression,
                                    "CXML_XPATH2_UNSUPPORTED_REGEX",
                                    "Regex lookbehinds are forbidden in linear-time NonBacktracking mode.");
                            }
                            int closeAngle = pattern.AsSpan(pos + 1).IndexOf('>');
                            pos = closeAngle >= 0 ? pos + 1 + closeAngle + 1 : pattern.Length;
                        }
                        else if (kind == '\'')
                        {
                            int closeQuote = pattern.AsSpan(pos + 1).IndexOf('\'');
                            pos = closeQuote >= 0 ? pos + 1 + closeQuote + 1 : pattern.Length;
                        }
                        else
                        {
                            ScanInlineOptions(pattern, ref pos, ref ignoreWs);
                            if (pos < pattern.Length)
                            {
                                if (pattern[pos] == ')')
                                {
                                    pos++;
                                    groupStack.RemoveAt(groupStack.Count - 1);
                                }
                                else if (pattern[pos] == '(')
                                {
                                    throw new XmlXPathException(
                                        XmlXPathFailureKind.InvalidExpression,
                                        "CXML_XPATH2_UNSUPPORTED_REGEX",
                                        "Regex conditional constructs are forbidden in linear-time NonBacktracking mode.");
                                }
                                else if (pattern[pos] == ':')
                                {
                                    pos++;
                                }
                            }
                        }
                    }
                }
                continue;
            }

            if (c is '?' or '*' or '+')
                continue;

            if (c == '{')
            {
                int qPos = pos;
                if (TryParseQuantifierBound(pattern, ref qPos, out long minBound))
                {
                    bool exceeded = minBound > MaxQuantifierBound;
                    long effectiveBound = minBound;
                    bool validQuantifier = true;
                    if (qPos < pattern.Length && pattern[qPos] == ',')
                    {
                        qPos++;
                        if (qPos < pattern.Length && pattern[qPos] != '}')
                        {
                            if (!TryParseQuantifierBound(pattern, ref qPos, out long maxBound))
                            {
                                validQuantifier = false;
                            }
                            else
                            {
                                if (maxBound > MaxQuantifierBound)
                                    exceeded = true;
                                if (maxBound > effectiveBound)
                                    effectiveBound = maxBound;
                            }
                        }
                    }

                    if (validQuantifier && qPos < pattern.Length && pattern[qPos] == '}')
                    {
                        if (exceeded)
                        {
                            throw new XmlXPathException(
                                XmlXPathFailureKind.LimitExceeded,
                                "CXML_XPATH2_LIMIT_REGEX_QUANTIFIER",
                                string.Create(CultureInfo.InvariantCulture, $"Regex quantifier bound exceeds maximum ({MaxQuantifierBound})."));
                        }

                        ApplyRegexQuantifier(groupStack, Math.Max(1L, effectiveBound));
                        pos = qPos + 1;
                        continue;
                    }
                }
            }

            RecordRegexAtom(groupStack, 1L);
        }
    }

    private static void RecordRegexAtom(List<RegexGroupFrame> groupStack, long atomCost)
    {
        RegexGroupFrame frame = groupStack[^1];
        frame.LastAtom = atomCost;
        frame.CurrentBranchSum = SaturatingAdd(frame.CurrentBranchSum, atomCost);
        if (SaturatingAdd(frame.CompletedBranchesSum, frame.CurrentBranchSum) > MaxQuantifierBound)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_REGEX_QUANTIFIER",
                string.Create(CultureInfo.InvariantCulture, $"Regex effective quantifier repetition count exceeds maximum ({MaxQuantifierBound})."));
        }
        groupStack[^1] = frame;
    }

    private static void ApplyRegexQuantifier(List<RegexGroupFrame> groupStack, long bound)
    {
        RegexGroupFrame frame = groupStack[^1];
        long prevAtom = frame.LastAtom > 0 ? frame.LastAtom : 1L;
        long multiplied = SaturatingMultiply(prevAtom, bound);
        long baseWithoutPrev = frame.LastAtom > 0 ? frame.CurrentBranchSum - frame.LastAtom : frame.CurrentBranchSum;
        long newBranchSum = SaturatingAdd(baseWithoutPrev, multiplied);
        long newTotal = SaturatingAdd(frame.CompletedBranchesSum, newBranchSum);
        if (multiplied > MaxQuantifierBound || newTotal > MaxQuantifierBound)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.LimitExceeded,
                "CXML_XPATH2_LIMIT_REGEX_QUANTIFIER",
                string.Create(CultureInfo.InvariantCulture, $"Regex nested quantifier repetition count exceeds maximum ({MaxQuantifierBound})."));
        }

        frame.LastAtom = multiplied;
        frame.CurrentBranchSum = newBranchSum;
        groupStack[^1] = frame;
    }

    private static long SaturatingAdd(long a, long b)
    {
        if (a > MaxQuantifierBound || b > MaxQuantifierBound)
            return MaxQuantifierBound + 1L;
        long sum = a + b;
        return sum > MaxQuantifierBound ? MaxQuantifierBound + 1L : sum;
    }

    private static long SaturatingMultiply(long a, long b)
    {
        if (a <= 0 || b <= 0)
            return 0;
        if (a > MaxQuantifierBound || b > MaxQuantifierBound || a > MaxQuantifierBound / b)
            return MaxQuantifierBound + 1L;
        return a * b;
    }

    private static void ScanInlineOptions(string pattern, ref int pos, ref bool ignoreWs)
    {
        bool negate = false;
        while (pos < pattern.Length)
        {
            char c = pattern[pos];
            if (c == '-')
            {
                negate = true;
            }
            else if (c == '+')
            {
                negate = false;
            }
            else
            {
                char lower = (char)(c | 0x20);
                if (lower is not ('i' or 'm' or 'n' or 's' or 'x'))
                    return;
                if (lower == 'x')
                    ignoreWs = !negate;
            }
            pos++;
        }
    }

    private static void SkipCharClass(string pattern, ref int pos)
    {
        int depth = 1;
        bool isFirst = true;
        bool inRange = false;
        if (pos < pattern.Length && pattern[pos] == '^')
            pos++;

        while (pos < pattern.Length && depth > 0)
        {
            bool wasEscape = false;
            char ch = pattern[pos++];
            if (ch == ']')
            {
                if (!isFirst)
                {
                    depth--;
                    isFirst = false;
                    inRange = false;
                    continue;
                }
            }
            else if (ch == '\\' && pos < pattern.Length)
            {
                char esc = pattern[pos++];
                switch (esc)
                {
                    case 'D':
                    case 'd':
                    case 'S':
                    case 's':
                    case 'W':
                    case 'w':
                        isFirst = false;
                        continue;
                    case 'P':
                    case 'p':
                        if (pos < pattern.Length && pattern[pos] == '{')
                        {
                            int closeBrace = pattern.AsSpan(pos + 1).IndexOf('}');
                            pos = closeBrace >= 0 ? pos + 1 + closeBrace + 1 : pattern.Length;
                        }
                        isFirst = false;
                        continue;
                    case '-':
                        inRange = false;
                        isFirst = false;
                        continue;
                    case 'c':
                        if (pos < pattern.Length)
                            pos++;
                        wasEscape = true;
                        break;
                    default:
                        wasEscape = true;
                        break;
                }
            }

            if (inRange)
            {
                inRange = false;
                if (ch == '[' && !wasEscape && !isFirst)
                {
                    depth++;
                    if (pos < pattern.Length && pattern[pos] == '^')
                        pos++;
                    isFirst = true;
                    inRange = false;
                    continue;
                }
            }
            else if (pos + 1 < pattern.Length && pattern[pos] == '-' && pattern[pos + 1] != ']')
            {
                inRange = true;
                pos++;
            }
            else if (pos < pattern.Length && ch == '-' && !wasEscape && pattern[pos] == '[' && !isFirst)
            {
                pos++;
                depth++;
                if (pos < pattern.Length && pattern[pos] == '^')
                    pos++;
                isFirst = true;
                inRange = false;
                continue;
            }

            isFirst = false;
        }
    }

    private static bool TryParseQuantifierBound(string pattern, ref int pos, out long value)
    {
        value = 0;
        int start = pos;
        while (pos < pattern.Length && pattern[pos] is >= '0' and <= '9')
        {
            int digit = pattern[pos] - '0';
            if (value <= MaxQuantifierBound)
                value = (value * 10) + digit;
            pos++;
        }
        return pos > start;
    }

    private static string EvalRegexReplace(string input, string pattern, string replacement, string flags, XPath2ExecutionState state)
    {
        ValidateReplacementNoCaptureRefs(replacement);
        Regex rx = CompileNonBacktrackingRegex(pattern, flags, state.Options);

        // Zero-length match check per W3C F&O FORX0003
        try
        {
            if (rx.IsMatch(string.Empty))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FORX0003", "Pattern in fn:replace() must not match the zero-length string.");

            var sb = new StringBuilder(Math.Min(input.Length + 16, Math.Max(16, state.Options.MaxStringLength)));
            int lastPos = 0;
            long totalLen = 0;

            foreach (ValueMatch m in rx.EnumerateMatches(input))
            {
                state.ChargeSteps();
                if (m.Length == 0)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FORX0003", "Pattern in fn:replace() matched a zero-length string.");

                ReadOnlySpan<char> prefix = input.AsSpan(lastPos, m.Index - lastPos);
                totalLen += prefix.Length;
                state.EnsureStringLengthOnly(totalLen);
                sb.Append(prefix);

                AppendExpandedReplacement(sb, replacement, input.AsSpan(m.Index, m.Length), ref totalLen, state);
                lastPos = m.Index + m.Length;
            }

            ReadOnlySpan<char> tail = input.AsSpan(lastPos);
            totalLen += tail.Length;
            state.CheckAndChargeString(totalLen);
            sb.Append(tail);
            return sb.ToString();
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.LimitExceeded, "CXML_XPATH2_REGEX_TIMEOUT", "Regex replace timed out.", innerException: ex);
        }
    }

    private static void ValidateReplacementNoCaptureRefs(string replacement)
    {
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c == '\\')
            {
                if (i + 1 >= replacement.Length || (replacement[i + 1] != '\\' && replacement[i + 1] != '$'))
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FORX0004", "Invalid escape sequence in fn:replace() replacement string.");
                i++;
                continue;
            }
            if (c == '$')
            {
                if (i + 1 >= replacement.Length || (uint)(replacement[i + 1] - '0') > 9)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FORX0004", "Invalid '$' reference in fn:replace() replacement string.");
                if (replacement[i + 1] != '0')
                {
                    throw new XmlXPathException(
                        XmlXPathFailureKind.InvalidExpression,
                        "CXML_XPATH2_UNSUPPORTED_REGEX",
                        "Capture-group backreferences ($1..$9) in fn:replace() are rejected under NonBacktracking mode.");
                }
                i++;
            }
        }
    }

    private static void AppendExpandedReplacement(StringBuilder sb, string replacement, ReadOnlySpan<char> wholeMatch, ref long totalLen, XPath2ExecutionState state)
    {
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c == '\\')
            {
                totalLen++;
                state.EnsureStringLengthOnly(totalLen);
                sb.Append(replacement[++i]);
            }
            else if (c == '$')
            {
                i++; // '0'
                totalLen += wholeMatch.Length;
                state.EnsureStringLengthOnly(totalLen);
                sb.Append(wholeMatch);
            }
            else
            {
                totalLen++;
                state.EnsureStringLengthOnly(totalLen);
                sb.Append(c);
            }
        }
    }

    private static XdmSequence EvalRegexTokenize(string input, string pattern, string flags, XPath2ExecutionState state)
    {
        Regex rx = CompileNonBacktrackingRegex(pattern, flags, state.Options);
        try
        {
            if (rx.IsMatch(string.Empty))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FORX0003", "Pattern in fn:tokenize() must not match the zero-length string.");

            if (input.Length == 0)
                return XdmSequence.Empty;

            var tokens = new List<XdmItem>(8);
            int lastPos = 0;

            foreach (ValueMatch m in rx.EnumerateMatches(input))
            {
                state.ChargeSteps();
                if (m.Length == 0)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FORX0003", "Pattern in fn:tokenize() matched a zero-length string.");

                state.CheckSequenceLength(tokens.Count + 1L);
                string tok = input[lastPos..m.Index];
                state.CheckAndChargeString(tok.Length);
                tokens.Add(XdmItem.FromString(tok));
                lastPos = m.Index + m.Length;
            }

            state.CheckSequenceLength(tokens.Count + 1L);
            string last = input[lastPos..];
            state.CheckAndChargeString(last.Length);
            tokens.Add(XdmItem.FromString(last));

            return tokens.Count == 1 ? XdmSequence.Singleton(tokens[0]) : XdmSequence.WrapOwned([.. tokens]);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new XmlXPathException(XmlXPathFailureKind.LimitExceeded, "CXML_XPATH2_REGEX_TIMEOUT", "Regex tokenize timed out.", innerException: ex);
        }
    }

    private static XdmSequence EvalSum(XdmSequence seq, XdmSequence zero, XPath2ExecutionState state)
    {
        if (seq.Count == 0)
            return zero;

        XdmItem acc = NormalizeNumericOrDuration(seq[0].Atomize(state));
        XdmAtomicType accType = acc.AtomicType!.Value;
        int i = 1;

        if (accType == XdmAtomicType.Integer && i < seq.Count)
        {
            long intAcc = acc.AsInteger();
            bool overflowed = false;
            for (; i < seq.Count; i++)
            {
                XdmItem cur = seq[i];
                if (cur.IsNode || cur.AtomicType != XdmAtomicType.Integer)
                    break;
                state.ChargeSteps();
                long next = cur.AsInteger();
                try
                {
                    intAcc = checked(intAcc + next);
                }
                catch (OverflowException)
                {
                    acc = XdmItem.FromDecimal((decimal)intAcc + next);
                    accType = XdmAtomicType.Decimal;
                    i++;
                    overflowed = true;
                    break;
                }
            }
            if (!overflowed)
            {
                acc = XdmItem.FromInteger(intAcc);
                if (i < seq.Count && !seq[i].IsNode && seq[i].AtomicType == XdmAtomicType.Decimal)
                    accType = XdmAtomicType.Decimal;
            }
        }

        if (accType == XdmAtomicType.Decimal && i < seq.Count)
        {
            decimal decAcc = acc.AsDecimal();
            for (; i < seq.Count; i++)
            {
                XdmItem cur = seq[i];
                if (cur.IsNode)
                    break;
                XdmAtomicType ct = cur.AtomicType!.Value;
                if (ct == XdmAtomicType.Decimal)
                {
                    state.ChargeSteps();
                    try { decAcc += cur.AsDecimal(); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                }
                else if (ct == XdmAtomicType.Integer)
                {
                    state.ChargeSteps();
                    try { decAcc += cur.AsInteger(); }
                    catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
                }
                else
                {
                    break;
                }
            }
            acc = XdmItem.FromDecimal(decAcc);
        }

        for (; i < seq.Count; i++)
        {
            state.ChargeSteps();
            XdmItem next = NormalizeNumericOrDuration(seq[i].Atomize(state));
            XdmSequence summed = XPath2TypeSystem.EvaluateArithmetic(XPath2BinaryOp.Add, XdmSequence.Singleton(acc), XdmSequence.Singleton(next), state.Context.ImplicitTimezone, state);
            acc = summed[0];
        }
        return XdmSequence.Singleton(acc);
    }

    private static XdmSequence EvalAvg(XdmSequence seq, XPath2ExecutionState state)
    {
        if (seq.Count == 0)
            return XdmSequence.Empty;

        XdmSequence total = EvalSum(seq, XdmSequence.Empty, state);
        return XPath2TypeSystem.EvaluateArithmetic(XPath2BinaryOp.Div, total, XdmSequence.Singleton(XdmItem.FromInteger(seq.Count)), state.Context.ImplicitTimezone, state);
    }

    private static XdmItem NormalizeNumericOrDuration(XdmItem item) =>
        item.AtomicType == XdmAtomicType.UntypedAtomic ? XdmItem.FromDouble(item.AsDouble()) : item;

    private static XdmSequence EvalMinMax(XdmSequence seq, bool isMax, XPath2ExecutionState state)
    {
        if (seq.Count == 0)
            return XdmSequence.Empty;

        XdmItem best = seq[0].Atomize(state);
        if (best.AtomicType == XdmAtomicType.UntypedAtomic)
            best = XdmItem.FromString(best.StringValue);

        for (int i = 1; i < seq.Count; i++)
        {
            state.ChargeSteps();
            XdmItem cur = seq[i].Atomize(state);
            if (cur.AtomicType == XdmAtomicType.UntypedAtomic)
                cur = XdmItem.FromString(cur.StringValue);

            if ((cur.AtomicType == XdmAtomicType.Double && double.IsNaN(cur.AsDouble())) ||
                (cur.AtomicType == XdmAtomicType.Float && float.IsNaN(cur.AsFloat())))
            {
                return XdmSequence.Singleton(cur);
            }
            if ((best.AtomicType == XdmAtomicType.Double && double.IsNaN(best.AsDouble())) ||
                (best.AtomicType == XdmAtomicType.Float && float.IsNaN(best.AsFloat())))
            {
                return XdmSequence.Singleton(best);
            }

            int cmp = XPath2TypeSystem.CompareAtomicsForAggregate(cur, best, state.Context.ImplicitTimezone);
            if (isMax ? cmp > 0 : cmp < 0)
                best = cur;
        }
        return XdmSequence.Singleton(best);
    }

    private static XdmSequence EvalNumericUnary(XdmSequence seq, string fn, XPath2ExecutionState state, Func<XdmAtomicType, XdmItem, XdmItem> op)
    {
        if (seq.Count == 0) return XdmSequence.Empty;
        XdmItem atom = RequireSingle(seq, fn).Atomize(state);
        if (atom.AtomicType == XdmAtomicType.UntypedAtomic)
            atom = XdmItem.FromDouble(atom.AsDouble());
        XdmAtomicType t = atom.AtomicType!.Value;
        if (!XdmItem.IsNumericType(t))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", $"fn:{fn}() requires a numeric argument.");
        return XdmSequence.Singleton(op(t, atom));
    }

    private static XdmItem RoundHalfToEven(XdmItem atom, long precision)
    {
        if (atom.AtomicType == XdmAtomicType.UntypedAtomic)
            atom = XdmItem.FromDouble(atom.AsDouble());
        XdmAtomicType t = atom.AtomicType!.Value;
        if (t is XdmAtomicType.Decimal or XdmAtomicType.Integer)
        {
            decimal d = atom.AsDecimal();
            if (precision >= 0)
            {
                if (t == XdmAtomicType.Integer)
                    return atom;
                int clamped = precision > 28 ? 28 : (int)precision;
                return XdmItem.FromDecimal(Math.Round(d, clamped, MidpointRounding.ToEven));
            }
            if (precision < -29)
                return t == XdmAtomicType.Integer ? XdmItem.FromInteger(0) : XdmItem.FromDecimal(0m);
            if (precision == -29)
            {
                const decimal half1e29 = 50_000_000_000_000_000_000_000_000_000m;
                if (Math.Abs(d) > half1e29)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", "round-half-to-even overflowed xs:decimal range.");
                return t == XdmAtomicType.Integer ? XdmItem.FromInteger(0) : XdmItem.FromDecimal(0m);
            }
            try
            {
                decimal scale = Pow10Decimal((int)-precision);
                decimal scaled = checked(Math.Round(d / scale, 0, MidpointRounding.ToEven) * scale);
                return t == XdmAtomicType.Integer ? XdmItem.FromInteger(checked((long)scaled)) : XdmItem.FromDecimal(scaled);
            }
            catch (OverflowException ex)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex);
            }
        }
        if (t == XdmAtomicType.Float)
        {
            float f = atom.AsFloat();
            if (float.IsNaN(f) || float.IsInfinity(f) || f == 0f || precision > 38) return atom;
            if (precision < -45) return XdmItem.FromFloat(f < 0f ? -0.0f : 0.0f);
            double dScale = Math.Pow(10.0, precision);
            double scaled = f * dScale;
            if (double.IsInfinity(scaled)) return atom;
            double rounded = Math.Round(scaled, 0, MidpointRounding.ToEven) / dScale;
            return XdmItem.FromFloat(double.IsNaN(rounded) ? atom.AsFloat() : (float)rounded);
        }
        if (t == XdmAtomicType.Double)
        {
            double d = atom.AsDouble();
            if (double.IsNaN(d) || double.IsInfinity(d) || d == 0.0 || precision > 308) return atom;
            if (precision < -324) return XdmItem.FromDouble(d < 0.0 ? -0.0 : 0.0);
            if (precision >= 0 && precision <= 15)
                return XdmItem.FromDouble(Math.Round(d, (int)precision, MidpointRounding.ToEven));
            double scale = Math.Pow(10.0, precision);
            double scaled = d * scale;
            if (double.IsInfinity(scaled) || double.IsInfinity(scale)) return atom;
            double rounded = Math.Round(scaled, 0, MidpointRounding.ToEven) / scale;
            return XdmItem.FromDouble(double.IsNaN(rounded) ? d : rounded);
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:round-half-to-even() requires a numeric argument.");
    }

    private static XdmItem RoundHalfToPositiveInfinity(XdmItem atom, long precision)
    {
        if (atom.AtomicType == XdmAtomicType.UntypedAtomic)
            atom = XdmItem.FromDouble(atom.AsDouble());
        XdmAtomicType t = atom.AtomicType!.Value;
        if (t is XdmAtomicType.Decimal or XdmAtomicType.Integer)
        {
            decimal d = atom.AsDecimal();
            if (precision == 0)
            {
                if (t == XdmAtomicType.Integer) return atom;
                try { return XdmItem.FromDecimal(decimal.Floor(checked(d + 0.5m))); }
                catch (OverflowException ex) { throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex); }
            }
            if (precision > 0)
            {
                if (t == XdmAtomicType.Integer || precision > 28 || decimal.Truncate(d) == d)
                    return atom;
                try
                {
                    decimal scale = Pow10Decimal((int)precision);
                    decimal scaled = checked(d * scale);
                    return XdmItem.FromDecimal(decimal.Floor(checked(scaled + 0.5m)) / scale);
                }
                catch (OverflowException ex)
                {
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex);
                }
            }
            if (precision < -29)
                return t == XdmAtomicType.Integer ? XdmItem.FromInteger(0) : XdmItem.FromDecimal(0m);
            if (precision == -29)
            {
                const decimal half1e29 = 50_000_000_000_000_000_000_000_000_000m;
                if (d >= half1e29 || d < -half1e29)
                    throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", "round overflowed xs:decimal range.");
                return t == XdmAtomicType.Integer ? XdmItem.FromInteger(0) : XdmItem.FromDecimal(0m);
            }
            try
            {
                decimal negScale = Pow10Decimal((int)-precision);
                decimal nr = checked(decimal.Floor(d / negScale + 0.5m) * negScale);
                return t == XdmAtomicType.Integer ? XdmItem.FromInteger(checked((long)nr)) : XdmItem.FromDecimal(nr);
            }
            catch (OverflowException ex)
            {
                throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FOAR0002", ex.Message, innerException: ex);
            }
        }
        if (t == XdmAtomicType.Double)
        {
            double d = atom.AsDouble();
            if (double.IsNaN(d) || double.IsInfinity(d) || d == 0.0 || precision > 308) return atom;
            if (precision < -324) return XdmItem.FromDouble(d < 0.0 ? -0.0 : 0.0);
            double scale = precision == 0 ? 1.0 : Math.Pow(10.0, precision);
            if (double.IsInfinity(scale)) return atom;
            double shifted = d * scale;
            if (double.IsInfinity(shifted)) return atom;
            double rounded = shifted is >= -0.5 and < 0.0 ? -0.0 : Math.Floor(shifted + 0.5);
            double res = precision == 0 ? rounded : rounded / scale;
            return XdmItem.FromDouble(double.IsNaN(res) ? d : res);
        }
        if (t == XdmAtomicType.Float)
        {
            float f = atom.AsFloat();
            if (float.IsNaN(f) || float.IsInfinity(f) || f == 0.0f || precision > 38) return atom;
            if (precision < -45) return XdmItem.FromFloat(f < 0.0f ? -0.0f : 0.0f);
            double scale = precision == 0 ? 1.0 : Math.Pow(10.0, precision);
            if (double.IsInfinity(scale)) return atom;
            double shifted = f * scale;
            if (double.IsInfinity(shifted)) return atom;
            double rounded = shifted is >= -0.5 and < 0.0 ? -0.0 : Math.Floor(shifted + 0.5);
            double res = precision == 0 ? rounded : rounded / scale;
            return XdmItem.FromFloat(double.IsNaN(res) ? f : (float)res);
        }
        throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:round() requires a numeric argument.");
    }

    private static decimal Pow10Decimal(int exp)
    {
        decimal result = 1m;
        for (int i = 0; i < exp; i++)
            result *= 10m;
        return result;
    }

    private static string EvalSubstring(string src, double startD, double lenD, bool hasLen)
    {
        if (src.Length == 0 || double.IsNaN(startD) || (hasLen && double.IsNaN(lenD)))
            return string.Empty;
        if (double.IsPositiveInfinity(startD))
            return string.Empty;

        double roundedStart = double.IsNegativeInfinity(startD) ? double.NegativeInfinity : Math.Floor(startD + 0.5);
        double roundedEnd = !hasLen || double.IsPositiveInfinity(lenD)
            ? double.PositiveInfinity
            : double.IsNegativeInfinity(lenD)
                ? double.NegativeInfinity
                : roundedStart + Math.Floor(lenD + 0.5);

        if (roundedEnd <= 1.0)
            return string.Empty;

        int start1 = double.IsNegativeInfinity(roundedStart) || roundedStart < 1.0 ? 1 : (int)Math.Min(roundedStart, int.MaxValue);
        int endExcl1 = double.IsPositiveInfinity(roundedEnd) ? int.MaxValue : (int)Math.Min(roundedEnd, int.MaxValue);

        int runeIdx = 1;
        int charStart = -1;
        int charEnd = src.Length;
        int pos = 0;
        while (pos < src.Length)
        {
            if (runeIdx == start1)
                charStart = pos;
            if (runeIdx == endExcl1)
            {
                charEnd = pos;
                break;
            }
            pos += Rune.TryGetRuneAt(src, pos, out Rune r) ? r.Utf16SequenceLength : 1;
            runeIdx++;
        }

        if (charStart < 0 || charStart >= charEnd)
            return string.Empty;
        return src[charStart..charEnd];
    }

    private static int CountRunes(string s)
    {
        if (s.Length == 0) return 0;
        int count = 0;
        int i = 0;
        while (i < s.Length)
        {
            i += Rune.TryGetRuneAt(s, i, out Rune r) ? r.Utf16SequenceLength : 1;
            count++;
        }
        return count;
    }

    private static string EvalTranslate(string src, string map, string trans, XPath2ExecutionState state)
    {
        if (src.Length == 0 || map.Length == 0)
        {
            state.EnsureStringLengthOnly(src.Length);
            state.CheckAndChargeString(src.Length);
            return src;
        }

        var transRunes = new List<Rune>(Math.Min(trans.Length, 32));
        foreach (Rune r in trans.EnumerateRunes())
        {
            state.ChargeSteps();
            transRunes.Add(r);
        }

        var mapTable = new Dictionary<Rune, Rune?>();
        int idx = 0;
        foreach (Rune r in map.EnumerateRunes())
        {
            state.ChargeSteps();
            mapTable.TryAdd(r, idx < transRunes.Count ? transRunes[idx] : null);
            idx++;
        }

        var sb = new StringBuilder(Math.Min(src.Length, Math.Max(16, state.Options.MaxStringLength)));
        long outLen = 0;
        foreach (Rune r in src.EnumerateRunes())
        {
            state.ChargeSteps();
            if (mapTable.TryGetValue(r, out Rune? mapped))
            {
                if (mapped is { } mr)
                {
                    outLen += mr.Utf16SequenceLength;
                    state.EnsureStringLengthOnly(outLen);
                    sb.Append(mr);
                }
            }
            else
            {
                outLen += r.Utf16SequenceLength;
                state.EnsureStringLengthOnly(outLen);
                sb.Append(r);
            }
        }
        state.CheckAndChargeString(outLen);
        return sb.ToString();
    }

    private static string EncodeForUri(string input, XPath2ExecutionState state)
    {
        if (input.Length == 0) return string.Empty;
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        var sb = new StringBuilder(utf8.Length);
        ReadOnlySpan<char> hex = "0123456789ABCDEF";
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if ((b is >= (byte)'A' and <= (byte)'Z') ||
                (b is >= (byte)'a' and <= (byte)'z') ||
                (b is >= (byte)'0' and <= (byte)'9') ||
                b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                state.EnsureStringLengthOnly(sb.Length + 1L);
                sb.Append((char)b);
            }
            else
            {
                state.EnsureStringLengthOnly(sb.Length + 3L);
                sb.Append('%').Append(hex[b >> 4]).Append(hex[b & 0x0F]);
            }
        }
        state.CheckAndChargeString(sb.Length);
        return sb.ToString();
    }

    private static XdmSequence EvalIdLookup(XdmSequence idsSeq, XmlXPathNode targetNode, XPath2ExecutionState state)
    {
        XmlXPathDocument doc = targetNode.OwnerDocument;
        var orders = new List<int>();
        for (int i = 0; i < idsSeq.Count; i++)
        {
            string raw = idsSeq[i].GetStringValue(state);
            foreach (Range r in raw.AsSpan().SplitAny(XmlWhitespace.CharSearchValues))
            {
                ReadOnlySpan<char> tok = raw.AsSpan(r);
                if (tok.IsEmpty) continue;
                if (XPath2ExecutionState.TryFindElementsById(doc, tok.ToString(), state.CancellationToken, out List<int>? found) && found is not null)
                {
                    for (int k = 0; k < found.Count; k++)
                    {
                        state.ChargeSteps();
                        state.CheckSequenceLength(orders.Count + 1L);
                        orders.Add(found[k]);
                    }
                }
            }
        }
        if (orders.Count == 0)
            return XdmSequence.Empty;

        orders.Sort();
        var items = new List<XdmItem>(Math.Min(orders.Count, 4096));
        int prev = -1;
        for (int i = 0; i < orders.Count; i++)
        {
            if (orders[i] != prev)
            {
                prev = orders[i];
                items.Add(XdmItem.FromNode(doc.GetNode(prev)));
            }
        }
        return items.Count == 1 ? XdmSequence.Singleton(items[0]) : XdmSequence.WrapOwned([.. items]);
    }

    private static bool MatchesXmlLang(XmlXPathNode node, string testLang, XPath2ExecutionState state)
    {
        XmlXPathNode? cur = node;
        while (cur is { } n)
        {
            if (n.Kind == XmlXPathNodeKind.Element)
            {
                foreach (XmlXPathNode attr in n.EnumerateAttributes())
                {
                    if (string.Equals(attr.LocalName, "lang", StringComparison.Ordinal) &&
                        string.Equals(attr.NamespaceUri, XPath2Namespaces.Xml, StringComparison.Ordinal))
                    {
                        string val = XdmItem.GetNodeStringValue(attr, state);
                        if (string.Equals(val, testLang, StringComparison.OrdinalIgnoreCase))
                            return true;
                        return val.StartsWith(testLang, StringComparison.OrdinalIgnoreCase) &&
                               val.Length > testLang.Length &&
                               val[testLang.Length] == '-';
                    }
                }
            }
            cur = n.Parent;
        }
        return false;
    }

    private static string? ComputeBaseUri(XmlXPathNode node, XPath2ExecutionState state)
    {
        var chain = new List<string>();
        XmlXPathNode? cur = node.Kind == XmlXPathNodeKind.Element ? node : node.Parent;
        while (cur is { } n)
        {
            if (n.Kind == XmlXPathNodeKind.Element)
            {
                foreach (XmlXPathNode attr in n.EnumerateAttributes())
                {
                    if (string.Equals(attr.LocalName, "base", StringComparison.Ordinal) &&
                        string.Equals(attr.NamespaceUri, XPath2Namespaces.Xml, StringComparison.Ordinal))
                    {
                        chain.Add(XdmItem.GetNodeStringValue(attr, state));
                        break;
                    }
                }
            }
            cur = n.Parent;
        }
        if (chain.Count == 0)
            return null;

        Uri? current = null;
        string raw = chain[^1];
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            if (Uri.TryCreate(chain[i], UriKind.Absolute, out Uri? abs))
            {
                current = abs;
                raw = abs.OriginalString;
            }
            else if (current is not null && Uri.TryCreate(current, chain[i], out Uri? combined))
            {
                current = combined;
                raw = combined.OriginalString;
            }
            else
            {
                raw = chain[i];
            }
        }
        return raw;
    }

    private static XdmQName ParseQName(string uri, string qname)
    {
        ReadOnlySpan<char> s = qname.AsSpan();
        int colon = s.IndexOf(':');
        if (colon < 0)
        {
            if (!XmlName.IsValidNCName(qname))
                throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOCA0002", $"Invalid QName '{qname}'.");
            return new XdmQName(qname, uri, string.Empty);
        }
        string prefix = s[..colon].ToString();
        string local = s[(colon + 1)..].ToString();
        if (uri.Length == 0 || !XmlName.IsValidNCName(prefix) || !XmlName.IsValidNCName(local))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOCA0002", $"Invalid prefixed QName '{qname}' for URI '{uri}'.");
        return new XdmQName(local, uri, prefix);
    }

    private static XdmQName ResolveQNameOnElement(string lexical, XmlXPathNode elem, XPath2ExecutionState state)
    {
        if (elem.Kind != XmlXPathNodeKind.Element)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", "fn:resolve-QName() second argument must be an element node.");
        int colon = lexical.IndexOf(':', StringComparison.Ordinal);
        string prefix = colon < 0 ? string.Empty : lexical[..colon];
        string local = colon < 0 ? lexical : lexical[(colon + 1)..];
        if (!XmlName.IsValidNCName(local) || (prefix.Length > 0 && !XmlName.IsValidNCName(prefix)))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOCA0002", $"Invalid lexical QName '{lexical}'.");
        if (string.Equals(prefix, "xml", StringComparison.Ordinal))
            return new XdmQName(local, XPath2Namespaces.Xml, prefix);
        foreach (XmlXPathNode ns in elem.EnumerateNamespaces())
        {
            if (string.Equals(ns.LocalName, prefix, StringComparison.Ordinal))
                return new XdmQName(local, XdmItem.GetNodeStringValue(ns, state), prefix);
        }
        if (prefix.Length == 0)
            return new XdmQName(local);
        throw new XmlXPathException(XmlXPathFailureKind.UnknownNamespacePrefix, "FONS0004", $"Prefix '{prefix}' is not in scope on element '{elem.Name}'.");
    }

    private static TimeSpan? ResolveTargetTimezone(XPath2Evaluator evaluator, XPath2Expr[] argExprs, in XPath2EvalFrame frame, XPath2ExecutionState state, string fn)
    {
        if (argExprs.Length == 1)
            return state.Context.ImplicitTimezone;
        XdmSequence tzSeq = evaluator.Eval(argExprs[1], in frame);
        if (tzSeq.Count == 0)
            return null;
        XdmItem tzItem = RequireSingle(tzSeq, fn);
        if (!tzItem.IsAtomic || tzItem.AtomicType != XdmAtomicType.DayTimeDuration)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", $"Function '{fn}()' timezone argument must be xs:dayTimeDuration.");
        XdmDuration dur = tzItem.AsDuration();
        if (Math.Abs(dur.TotalSeconds) > 14 * 3600m || dur.TotalSeconds % 60m != 0m)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "FODT0003", "Timezone offset must be a whole number of minutes between -14:00 and +14:00.");
        return TimeSpan.FromMinutes((double)(dur.TotalSeconds / 60m));
    }

    private static bool ExtractDateTime(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmDateTime, XdmItem> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : XdmSequence.Singleton(selector(RequireSingle(seq, fn).AsDateTime()));
        return true;
    }

    private static bool ExtractDateTimeOpt(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmDateTime, XdmItem?> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : (selector(RequireSingle(seq, fn).AsDateTime()) is { } item ? XdmSequence.Singleton(item) : XdmSequence.Empty);
        return true;
    }

    private static bool ExtractDate(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmDate, XdmItem> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : XdmSequence.Singleton(selector(RequireSingle(seq, fn).AsDate()));
        return true;
    }

    private static bool ExtractDateOpt(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmDate, XdmItem?> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : (selector(RequireSingle(seq, fn).AsDate()) is { } item ? XdmSequence.Singleton(item) : XdmSequence.Empty);
        return true;
    }

    private static bool ExtractTime(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmTime, XdmItem> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : XdmSequence.Singleton(selector(RequireSingle(seq, fn).AsTime()));
        return true;
    }

    private static bool ExtractTimeOpt(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmTime, XdmItem?> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : (selector(RequireSingle(seq, fn).AsTime()) is { } item ? XdmSequence.Singleton(item) : XdmSequence.Empty);
        return true;
    }

    private static bool ExtractDuration(XPath2Evaluator eval, XPath2Expr[] args, in XPath2EvalFrame frame, string fn, Func<XdmDuration, XdmItem> selector, out XdmSequence result)
    {
        RequireArgCount(fn, args.Length, 1, 1);
        XdmSequence seq = eval.Eval(args[0], in frame);
        result = seq.Count == 0 ? XdmSequence.Empty : XdmSequence.Singleton(selector(RequireSingle(seq, fn).AsDuration()));
        return true;
    }

    private static bool IsValidXmlChar(int cp) =>
        cp is 0x9 or 0xA or 0xD or (>= 0x20 and <= 0xD7FF) or (>= 0xE000 and <= 0xFFFD) or (>= 0x10000 and <= 0x10FFFF);

    private static void ValidateCollation(string collation)
    {
        if (collation.Length > 0 && !string.Equals(collation, XPath2Namespaces.CodepointCollation, StringComparison.Ordinal))
            throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "FOCH0002", $"Unsupported collation '{collation}'.");
    }

    private static void RequireArgCount(string fn, int actual, int min, int max)
    {
        if (actual < min || actual > max)
        {
            throw new XmlXPathException(
                XmlXPathFailureKind.InvalidArgumentCount,
                "XPST0017",
                string.Create(CultureInfo.InvariantCulture, $"Function '{fn}()' expects between {min} and {max} arguments, got {actual}."));
        }
    }

    private static XdmItem RequireSingle(XdmSequence seq, string fn)
    {
        if (seq.Count != 1)
            throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", string.Create(CultureInfo.InvariantCulture, $"Function '{fn}()' requires a singleton argument, got {seq.Count} items."));
        return seq[0];
    }

    private static string OptionalSingleString(XdmSequence seq, string fn, XPath2ExecutionState state)
    {
        if (seq.Count == 0) return string.Empty;
        if (seq.Count != 1) throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", $"Function '{fn}()' expects at most one item.");
        return seq[0].GetStringValue(state);
    }

    private static XdmSequence ContextItemSeq(in XPath2EvalFrame frame) =>
        frame.ContextItem is { } ci
            ? XdmSequence.Singleton(ci)
            : throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPDY0002", "Context item is absent.");

    private static string ContextItemString(in XPath2EvalFrame frame, XPath2ExecutionState state) =>
        frame.ContextItem is { } ci
            ? ci.GetStringValue(state)
            : throw new XmlXPathException(XmlXPathFailureKind.InvalidExpression, "XPDY0002", "Context item is absent.");

    private sealed class DistinctValueTracker(XPath2ExecutionState state)
    {
        private HashSet<XdmItem>? _nonNumeric;
        private HashSet<decimal>? _exactDecimals;
        private HashSet<long>? _doubleFromDouble;
        private HashSet<long>? _doubleFromAnyNumeric;
        private HashSet<int>? _floatFromFloat;
        private HashSet<int>? _floatFromDecInt;

        public bool TryAdd(XdmItem item)
        {
            XdmAtomicType t = item.AtomicType!.Value;
            if (!XdmItem.IsNumericType(t))
                return (_nonNumeric ??= [with(new DistinctValueComparer(state))]).Add(item);

            long doubleBits = XdmItem.NormalizeDoubleHashBits(item.AsDouble());
            if (t == XdmAtomicType.Double)
            {
                if (_doubleFromAnyNumeric is not null && _doubleFromAnyNumeric.Contains(doubleBits))
                    return false;
                (_doubleFromDouble ??= []).Add(doubleBits);
                (_doubleFromAnyNumeric ??= []).Add(doubleBits);
                return true;
            }

            if (t == XdmAtomicType.Float)
            {
                int floatBits = XdmItem.NormalizeFloatHashBits(item.AsFloat());
                if ((_doubleFromDouble is not null && _doubleFromDouble.Contains(doubleBits)) ||
                    (_floatFromFloat is not null && _floatFromFloat.Contains(floatBits)) ||
                    (_floatFromDecInt is not null && _floatFromDecInt.Contains(floatBits)))
                {
                    return false;
                }
                (_floatFromFloat ??= []).Add(floatBits);
                (_doubleFromAnyNumeric ??= []).Add(doubleBits);
                return true;
            }

            // Decimal or Integer
            decimal dec = item.AsDecimal();
            int decAsFloatBits = XdmItem.NormalizeFloatHashBits(item.AsFloat());
            if ((_exactDecimals is not null && _exactDecimals.Contains(dec)) ||
                (_doubleFromDouble is not null && _doubleFromDouble.Contains(doubleBits)) ||
                (_floatFromFloat is not null && _floatFromFloat.Contains(decAsFloatBits)))
            {
                return false;
            }
            (_exactDecimals ??= []).Add(dec);
            (_floatFromDecInt ??= []).Add(decAsFloatBits);
            (_doubleFromAnyNumeric ??= []).Add(doubleBits);
            return true;
        }
    }

    private sealed class DistinctValueComparer(XPath2ExecutionState state) : IEqualityComparer<XdmItem>
    {
        public bool Equals(XdmItem x, XdmItem y)
        {
            state.ChargeSteps();
            return XdmItem.DeepEqualAtomics(x, y, state.Context.ImplicitTimezone);
        }

        public int GetHashCode(XdmItem obj)
        {
            XdmAtomicType t = obj.AtomicType!.Value;
            if (XdmItem.IsStringLike(t))
                return HashCode.Combine(2, StringComparer.Ordinal.GetHashCode(obj.StringValue));
            if (t == XdmAtomicType.Boolean)
                return HashCode.Combine(3, obj.AsBoolean());
            if (t == XdmAtomicType.Date)
            {
                XdmDate dt = obj.AsDate();
                decimal secs = XdmTemporalHelpers.ToEpochSecondsUtc(dt.Year, dt.Month, dt.Day, 0, 0, 0m, dt.TimezoneOffset, state.Context.ImplicitTimezone);
                return HashCode.Combine(4, secs);
            }
            if (t == XdmAtomicType.DateTime)
            {
                XdmDateTime dt = obj.AsDateTime();
                decimal secs = XdmTemporalHelpers.ToEpochSecondsUtc(dt.Year, dt.Month, dt.Day, dt.Hour, dt.Minute, dt.Second, dt.TimezoneOffset, state.Context.ImplicitTimezone);
                return HashCode.Combine(5, secs);
            }
            if (t == XdmAtomicType.Time)
            {
                XdmTime tm = obj.AsTime();
                decimal secs = XdmTemporalHelpers.ToEpochSecondsUtc(1972, 12, 31, tm.Hour, tm.Minute, tm.Second, tm.TimezoneOffset, state.Context.ImplicitTimezone);
                return HashCode.Combine(6, secs);
            }
            if (XdmItem.IsDurationType(t))
                return HashCode.Combine(7, obj.AsDuration());
            if (t == XdmAtomicType.QName)
                return HashCode.Combine(8, obj.AsQName());
            return obj.GetHashCode();
        }
    }

    private static XmlXPathNode RequireNodeContext(in XPath2EvalFrame frame, string fn) =>
        frame.ContextItem is { IsNode: true } ci
            ? ci.AsNode()
            : throw new XmlXPathException(XmlXPathFailureKind.InvalidType, "XPTY0004", $"Function '{fn}()' requires a node context item.");
}
