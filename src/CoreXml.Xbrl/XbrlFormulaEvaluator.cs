using CoreXml.Dom;
using CoreXml.XPath;
using CoreXml.XPath2;

namespace CoreXml.Xbrl;

/// <summary>Classifies an XBRL Formula 1.0 assertion.</summary>
public enum XbrlAssertionKind
{
    /// <summary>Value assertion evaluated over bound fact variables.</summary>
    Value = 0,

    /// <summary>Existence assertion evaluated over the count of matched facts.</summary>
    Existence = 1,

    /// <summary>Consistency assertion comparing an evaluated expression against a target fact.</summary>
    Consistency = 2,
}

/// <summary>Defines a Formula 1.0 assertion backed by an XPath 2.0 test expression.</summary>
public sealed record XbrlFormulaAssertion(
    string Id,
    XbrlAssertionKind Kind,
    string TestExpression,
    string Message,
    IReadOnlyDictionary<string, XmlExpandedName> FactVariables,
    XmlExpandedName? ConsistencyTargetConcept = null,
    decimal Tolerance = 0m);

/// <summary>Represents the outcome of evaluating a Formula 1.0 assertion.</summary>
public sealed record XbrlFormulaResult(
    string AssertionId,
    XbrlAssertionKind Kind,
    bool Passed,
    int EvaluatedCount,
    string Message,
    string? ContextRef = null);

/// <summary>
/// Evaluates a bounded XBRL Formula 1.0 subset (<c>valueAssertion</c>, <c>existenceAssertion</c>,
/// <c>consistencyAssertion</c>) via <see cref="XmlXPath2Expression"/> with exact <c>xs:decimal</c> variable binding.
/// </summary>
public static class XbrlFormulaEvaluator
{
    private static readonly XmlDocument s_emptyContextDoc = XmlDocument.Parse("<xbrl-eval/>"u8);

    /// <summary>Evaluates <paramref name="assertions"/> against <paramref name="instance"/>.</summary>
    public static IReadOnlyList<XbrlFormulaResult> Evaluate(
        XbrlInstance instance,
        IReadOnlyList<XbrlFormulaAssertion> assertions,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Options? xpathOptions = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(assertions);

        var results = new List<XbrlFormulaResult>(assertions.Count);
        XmlXPathDocument evalDoc = XmlXPathDocument.Create(s_emptyContextDoc);
        XmlXPath2Options opts = xpathOptions ?? XmlXPath2Options.Default;

        // Index facts by (concept, contextRef) and by concept for fast lookup.
        var factsByConceptAndContext = new Dictionary<(XmlExpandedName Concept, string ContextRef), List<XbrlFact>>();
        var factsByConcept = new Dictionary<XmlExpandedName, List<XbrlFact>>();
        for (int i = 0; i < instance.Facts.Count; i++)
        {
            XbrlFact f = instance.Facts[i];
            if (!factsByConcept.TryGetValue(f.Name, out List<XbrlFact>? byConcept))
            {
                byConcept = [];
                factsByConcept[f.Name] = byConcept;
            }
            byConcept.Add(f);

            if (f.ContextRef is not null)
            {
                var ck = (f.Name, f.ContextRef);
                if (!factsByConceptAndContext.TryGetValue(ck, out List<XbrlFact>? byCtx))
                {
                    byCtx = [];
                    factsByConceptAndContext[ck] = byCtx;
                }
                byCtx.Add(f);
            }
        }

        foreach (XbrlFormulaAssertion assertion in assertions)
        {
            XmlXPath2Expression expr = null!;
            try
            {
                expr = XmlXPath2Expression.Compile(assertion.TestExpression, namespaces, opts);
            }
            catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
            {
                XbrlGuards.ThrowScrubbed(XbrlFailureKind.FormulaError, "CXML_XBRL_FORMULA_COMPILE", "Failed to compile XBRL formula expression.");
            }

            switch (assertion.Kind)
            {
                case XbrlAssertionKind.Value:
                    EvaluateValueAssertion(assertion, expr, instance, factsByConceptAndContext, evalDoc, opts, results);
                    break;
                case XbrlAssertionKind.Existence:
                    EvaluateExistenceAssertion(assertion, expr, factsByConcept, evalDoc, opts, results);
                    break;
                case XbrlAssertionKind.Consistency:
                    EvaluateConsistencyAssertion(assertion, expr, instance, factsByConceptAndContext, evalDoc, opts, results);
                    break;
                default:
                    throw new XbrlException(XbrlFailureKind.FormulaError, "CXML_XBRL_FORMULA_KIND", $"Unsupported assertion kind '{assertion.Kind}'.");
            }
        }

        return results;
    }

    private static void EvaluateValueAssertion(
        XbrlFormulaAssertion assertion,
        XmlXPath2Expression expr,
        XbrlInstance instance,
        Dictionary<(XmlExpandedName Concept, string ContextRef), List<XbrlFact>> byConceptAndCtx,
        XmlXPathDocument evalDoc,
        XmlXPath2Options opts,
        List<XbrlFormulaResult> results)
    {
        int evaluated = 0;
        bool allPassed = true;
        string? failedCtx = null;

        foreach (string ctxId in instance.Contexts.Keys)
        {
            var ctx = new XmlXPath2Context { Options = opts };
            bool boundAll = true;
            foreach (KeyValuePair<string, XmlExpandedName> vb in assertion.FactVariables)
            {
                if (!byConceptAndCtx.TryGetValue((vb.Value, ctxId), out List<XbrlFact>? matched) || matched.Count == 0)
                {
                    boundAll = false;
                    break;
                }
                ctx.SetVariable(vb.Key, FactToXdm(matched[0]));
            }

            if (!boundAll)
                continue;

            evaluated++;
            bool passed = false;
            try
            {
                passed = expr.EvaluateBoolean(evalDoc.RootNode, ctx);
            }
            catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
            {
                XbrlGuards.ThrowScrubbed(XbrlFailureKind.FormulaError, "CXML_XBRL_FORMULA_EVAL", "Failed to evaluate XBRL formula expression.");
            }
            if (!passed && allPassed)
            {
                allPassed = false;
                failedCtx = ctxId;
            }
        }

        results.Add(new XbrlFormulaResult(assertion.Id, assertion.Kind, allPassed, evaluated, assertion.Message, failedCtx));
    }

    private static void EvaluateExistenceAssertion(
        XbrlFormulaAssertion assertion,
        XmlXPath2Expression expr,
        Dictionary<XmlExpandedName, List<XbrlFact>> byConcept,
        XmlXPathDocument evalDoc,
        XmlXPath2Options opts,
        List<XbrlFormulaResult> results)
    {
        int count = 0;
        var ctx = new XmlXPath2Context { Options = opts };
        foreach (KeyValuePair<string, XmlExpandedName> vb in assertion.FactVariables)
        {
            int c = byConcept.TryGetValue(vb.Value, out List<XbrlFact>? list) ? list.Count : 0;
            ctx.SetVariable(vb.Key, XdmSequence.Singleton(XdmItem.FromInteger(c)));
            count += c;
        }
        ctx.SetVariable("count", XdmSequence.Singleton(XdmItem.FromInteger(count)));
        bool passed = false;
        try
        {
            passed = expr.EvaluateBoolean(evalDoc.RootNode, ctx);
        }
        catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
        {
            XbrlGuards.ThrowScrubbed(XbrlFailureKind.FormulaError, "CXML_XBRL_FORMULA_EVAL", "Failed to evaluate XBRL formula expression.");
        }
        results.Add(new XbrlFormulaResult(assertion.Id, assertion.Kind, passed, count, assertion.Message));
    }

    private static void EvaluateConsistencyAssertion(
        XbrlFormulaAssertion assertion,
        XmlXPath2Expression expr,
        XbrlInstance instance,
        Dictionary<(XmlExpandedName Concept, string ContextRef), List<XbrlFact>> byConceptAndCtx,
        XmlXPathDocument evalDoc,
        XmlXPath2Options opts,
        List<XbrlFormulaResult> results)
    {
        if (assertion.ConsistencyTargetConcept is not { } targetConcept)
            throw new XbrlException(XbrlFailureKind.FormulaError, "CXML_XBRL_CONSISTENCY_TARGET", "Consistency assertion requires ConsistencyTargetConcept.");

        int evaluated = 0;
        bool allPassed = true;
        string? failedCtx = null;

        foreach (string ctxId in instance.Contexts.Keys)
        {
            if (!byConceptAndCtx.TryGetValue((targetConcept, ctxId), out List<XbrlFact>? targetFacts) || targetFacts.Count == 0)
                continue;
            XbrlFact targetFact = targetFacts[0];
            if (targetFact.DecimalValue is not decimal reported)
                continue;

            var ctx = new XmlXPath2Context { Options = opts };
            bool boundAll = true;
            foreach (KeyValuePair<string, XmlExpandedName> vb in assertion.FactVariables)
            {
                if (!byConceptAndCtx.TryGetValue((vb.Value, ctxId), out List<XbrlFact>? matched) || matched.Count == 0)
                {
                    boundAll = false;
                    break;
                }
                ctx.SetVariable(vb.Key, FactToXdm(matched[0]));
            }
            if (!boundAll) continue;

            evaluated++;
            bool exceedsTolerance = false;
            try
            {
                decimal computed = expr.EvaluateDecimal(evalDoc.RootNode, ctx);
                exceedsTolerance = Math.Abs(computed - reported) > assertion.Tolerance;
            }
            catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
            {
                XbrlGuards.ThrowScrubbed(XbrlFailureKind.FormulaError, "CXML_XBRL_FORMULA_EVAL", "Failed to evaluate XBRL formula expression.");
            }
            if (exceedsTolerance && allPassed)
            {
                allPassed = false;
                failedCtx = ctxId;
            }
        }

        results.Add(new XbrlFormulaResult(assertion.Id, assertion.Kind, allPassed, evaluated, assertion.Message, failedCtx));
    }

    private static XdmSequence FactToXdm(XbrlFact fact)
    {
        if (fact.IsNil)
            return XdmSequence.Empty;
        if (fact.DecimalValue is decimal d)
            return XdmSequence.Singleton(XdmItem.FromDecimal(d));
        return XdmSequence.Singleton(XdmItem.FromString(fact.RawValue));
    }
}

/// <summary>Defines a rule node along an XBRL Table Linkbase 1.0 axis.</summary>
public sealed record XbrlTableRuleNode(
    string Id,
    string Label,
    XmlExpandedName? Concept = null,
    string? PeriodFilter = null,
    IReadOnlyDictionary<XmlExpandedName, XmlExpandedName>? ExplicitDimensionFilters = null,
    string? ValueXPath2Expression = null);

/// <summary>Defines a rendered cell inside an <see cref="XbrlTableResult"/>.</summary>
public sealed record XbrlTableCell(
    string RowId,
    string ColumnId,
    string? RawValue,
    decimal? DecimalValue,
    string? FactId);

/// <summary>Represents a rendered 2D Table Linkbase 1.0 grid.</summary>
public sealed record XbrlTableResult(
    string TableId,
    IReadOnlyList<XbrlTableRuleNode> Rows,
    IReadOnlyList<XbrlTableRuleNode> Columns,
    IReadOnlyList<XbrlTableCell> Cells);

/// <summary>Renders a bounded XBRL Table Linkbase 1.0 2D projection from an <see cref="XbrlInstance"/> using <see cref="CoreXml.XPath2"/>.</summary>
public static class XbrlTableRenderer
{
    private static readonly XmlDocument s_emptyEvalDoc = XmlDocument.Parse("<table-eval/>"u8);

    /// <summary>Renders a 2D table for the specified row and column rule nodes.</summary>
    public static XbrlTableResult Render(
        string tableId,
        XbrlInstance instance,
        IReadOnlyList<XbrlTableRuleNode> rows,
        IReadOnlyList<XbrlTableRuleNode> columns,
        XmlNamespaceContext? namespaces = null,
        XmlXPath2Options? xpathOptions = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableId);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(columns);

        const long maxTableCells = 10_000_000L;
        long totalCells = (long)rows.Count * columns.Count;
        if (totalCells > maxTableCells)
            throw new XbrlException(XbrlFailureKind.LimitExceeded, "CXML_XBRL_TABLE_TOO_LARGE", "XBRL table cell count exceeds maximum bounded grid size.");

        XmlXPath2Options opts = xpathOptions ?? XmlXPath2Options.Default;
        XmlXPathDocument evalDoc = XmlXPathDocument.Create(s_emptyEvalDoc);
        var cells = new List<XbrlTableCell>((int)Math.Min(totalCells, 65_536L));
        var compiledExprCache = new Dictionary<string, XmlXPath2Expression>(StringComparer.Ordinal);

        foreach (XbrlTableRuleNode row in rows)
        {
            foreach (XbrlTableRuleNode col in columns)
            {
                XmlExpandedName? concept = row.Concept ?? col.Concept;
                string? periodFilter = col.PeriodFilter ?? row.PeriodFilter;
                string? exprStr = col.ValueXPath2Expression ?? row.ValueXPath2Expression;

                XbrlFact? matched = FindMatchingFact(instance, concept, periodFilter, row.ExplicitDimensionFilters, col.ExplicitDimensionFilters);
                if (exprStr is not null && matched is not null)
                {
                    if (!compiledExprCache.TryGetValue(exprStr, out XmlXPath2Expression? expr))
                    {
                        try
                        {
                            expr = XmlXPath2Expression.Compile(exprStr, namespaces, opts);
                        }
                        catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
                        {
                            XbrlGuards.ThrowScrubbed(XbrlFailureKind.FormulaError, "CXML_XBRL_TABLE_COMPILE", "Failed to compile XBRL table expression.");
                        }
                        compiledExprCache[exprStr] = expr;
                    }

                    var ctx = new XmlXPath2Context { Options = opts };
                    ctx.SetVariable("value", matched.DecimalValue is decimal dv ? XdmSequence.Singleton(XdmItem.FromDecimal(dv)) : XdmSequence.Singleton(XdmItem.FromString(matched.RawValue)));
                    XdmSequence seq = XdmSequence.Empty;
                    try
                    {
                        seq = expr.Evaluate(evalDoc.RootNode, ctx);
                    }
                    catch (Exception ex) when (ex is XmlXPathException or FormatException or OverflowException or DivideByZeroException or InvalidOperationException or ArgumentException)
                    {
                        XbrlGuards.ThrowScrubbed(XbrlFailureKind.FormulaError, "CXML_XBRL_TABLE_EVAL", "Failed to evaluate XBRL table expression.");
                    }
                    string? raw = seq.IsEmpty ? null : seq[0].StringValue;
                    decimal? dec = raw is not null && XmlScalar.TryParseExactDecimal(raw.AsSpan().Trim(), allowExponent: true, out decimal pd) ? pd : null;
                    cells.Add(new XbrlTableCell(row.Id, col.Id, raw, dec, matched.Id));
                }
                else
                {
                    cells.Add(new XbrlTableCell(row.Id, col.Id, matched?.RawValue, matched?.DecimalValue, matched?.Id));
                }
            }
        }

        return new XbrlTableResult(tableId, rows, columns, cells);
    }

    private static XbrlFact? FindMatchingFact(
        XbrlInstance instance,
        XmlExpandedName? concept,
        string? periodFilter,
        IReadOnlyDictionary<XmlExpandedName, XmlExpandedName>? rowDims,
        IReadOnlyDictionary<XmlExpandedName, XmlExpandedName>? colDims)
    {
        for (int i = 0; i < instance.Facts.Count; i++)
        {
            XbrlFact fact = instance.Facts[i];
            if (concept is { } c && fact.Name != c)
                continue;
            if (fact.ContextRef is null || !instance.Contexts.TryGetValue(fact.ContextRef, out XbrlContext? ctx))
                continue;
            if (periodFilter is not null && !string.Equals(ctx.Period.ToOimString(), periodFilter, StringComparison.Ordinal))
                continue;
            if (!MatchesDims(ctx, rowDims) || !MatchesDims(ctx, colDims))
                continue;
            return fact;
        }
        return null;
    }

    private static bool MatchesDims(XbrlContext ctx, IReadOnlyDictionary<XmlExpandedName, XmlExpandedName>? required)
    {
        if (required is null || required.Count == 0)
            return true;

        foreach (KeyValuePair<XmlExpandedName, XmlExpandedName> req in required)
        {
            bool found = false;
            foreach (XbrlDimensionMember dm in ctx.AllDimensions)
            {
                if (!dm.IsTyped && dm.Dimension == req.Key && dm.ExplicitMember == req.Value)
                {
                    found = true;
                    break;
                }
            }
            if (!found) return false;
        }
        return true;
    }
}
