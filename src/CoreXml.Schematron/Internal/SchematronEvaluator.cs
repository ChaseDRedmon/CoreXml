using System.Buffers;
using System.Globalization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Internal;
using CoreXml.XPath;

namespace CoreXml.Schematron.Internal;

internal static class SchematronEvaluator
{
    internal static SchematronReport Evaluate(
        CompiledSchematronSchema schema,
        XmlDocument document,
        SchematronValidationOptions options)
    {
        options.CancellationToken.ThrowIfCancellationRequested();

        string requestedPhase = string.IsNullOrEmpty(options.Phase) || string.Equals(options.Phase, "#DEFAULT", StringComparison.Ordinal)
            ? (schema.DefaultPhase ?? "#ALL")
            : options.Phase;

        CompiledPhase? activePhase = null;
        if (!string.Equals(requestedPhase, "#ALL", StringComparison.Ordinal))
        {
            if (!schema.Phases.TryGetValue(requestedPhase, out activePhase))
                throw new SchematronException("CXML_SCH_UNKNOWN_PHASE", $"Schematron phase '{requestedPhase}' is not defined in this schema.");
        }

        if (schema.QueryBinding is { } binding)
            return EvaluateWithQueryBinding(schema, binding, document, requestedPhase, activePhase, options);

        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(document);
        XmlXPathNode rootNode = xpathDoc.RootNode;
        var budget = new XmlXPathExecutionBudget(options.MaxXPathSteps);

        var schemaContext = new XmlXPathContext
        {
            Options = options.XPathOptions,
            Budget = budget,
            CancellationToken = options.CancellationToken,
        };

        // 1. Evaluate schema-level <let> variables
        EvaluateLetsIntoScope(schema.SchemaLets, rootNode, schemaContext);

        // 2. Evaluate phase-level <let> variables
        XmlXPathContext phaseContext = schemaContext;
        if (activePhase is { Lets.Length: > 0 })
        {
            phaseContext = schemaContext.CreateChildScope();
            EvaluateLetsIntoScope(activePhase.Lets, rootNode, phaseContext);
        }

        var findings = new List<SchematronFinding>();
        long rulesEvaluated = 0;
        long assertionsEvaluated = 0;
        long totalMessageChars = 0;
        bool truncated = false;

        int bitsetWords = Math.Max(1, (xpathDoc.NodeCount + 63) / 64);
        ulong[] firedBits = ArrayPool<ulong>.Shared.Rent(bitsetWords);
        HashSet<(int Order, string Prefix)>? firedNamespaces = null;
        try
        {
            for (int p = 0; p < schema.Patterns.Length && !truncated; p++)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                CompiledPattern pattern = schema.Patterns[p];
                if (activePhase is not null && (pattern.Id is null || !activePhase.ActivePatternIds.Contains(pattern.Id)))
                    continue;

                // Clear per-pattern fired-node bitset (strict ISO Schematron rule firing precedence)
                Array.Clear(firedBits, 0, bitsetWords);
                firedNamespaces?.Clear();

                // 3. Evaluate pattern-level <let> variables
                XmlXPathContext patternContext = pattern.Lets.Length > 0
                    ? phaseContext.CreateChildScope()
                    : phaseContext;
                if (pattern.Lets.Length > 0)
                    EvaluateLetsIntoScope(pattern.Lets, rootNode, patternContext);

                for (int r = 0; r < pattern.Rules.Length && !truncated; r++)
                {
                    options.CancellationToken.ThrowIfCancellationRequested();
                    CompiledRule rule = pattern.Rules[r];
                    if (rule.Assertions.Length == 0 && r == pattern.Rules.Length - 1)
                        continue;

                    IReadOnlyList<XmlXPathNode> matchedNodes = rule.ContextExpression.EvaluateNodeSet(rootNode, patternContext);

                    for (int n = 0; n < matchedNodes.Count && !truncated; n++)
                    {
                        options.CancellationToken.ThrowIfCancellationRequested();
                        XmlXPathNode node = matchedNodes[n];

                        // First matching rule in this pattern wins for this node!
                        if (node.Kind == XmlXPathNodeKind.Namespace)
                        {
                            firedNamespaces ??= [];
                            if (!firedNamespaces.Add((node.DocumentOrder, node.Name)))
                                continue;
                        }
                        else
                        {
                            int docOrder = node.DocumentOrder;
                            int wordIdx = docOrder >> 6;
                            ulong mask = 1UL << (docOrder & 63);
                            if ((firedBits[wordIdx] & mask) != 0)
                                continue;
                            firedBits[wordIdx] |= mask;
                        }

                        if (rulesEvaluated >= options.MaxEvaluatedRules)
                        {
                            truncated = true;
                            break;
                        }
                        rulesEvaluated++;

                        // 4. Evaluate rule-level <let> variables with current() bound to matched node only when variables exist
                        XmlXPathContext ruleContext = rule.Lets.Length > 0
                            ? patternContext.CreateChildScope(node)
                            : patternContext;
                        if (rule.Lets.Length > 0)
                            EvaluateLetsIntoScope(rule.Lets, node, ruleContext);

                        for (int a = 0; a < rule.Assertions.Length && !truncated; a++)
                        {
                            options.CancellationToken.ThrowIfCancellationRequested();
                            if (assertionsEvaluated >= options.MaxEvaluatedAssertions)
                            {
                                truncated = true;
                                break;
                            }
                            assertionsEvaluated++;

                            CompiledAssertion assertion = rule.Assertions[a];
                            bool passed = assertion.TestExpression.EvaluateBoolean(node, ruleContext);
                            bool triggered = assertion.IsReport ? passed : !passed;
                            if (!triggered)
                                continue;

                            if (findings.Count >= options.MaxFindings)
                            {
                                truncated = true;
                                break;
                            }

                            string rendered = RenderMessage(assertion, schema.Diagnostics, node, ruleContext, ref totalMessageChars);
                            string location = FormatSvrlLocation(node);
                            findings.Add(new SchematronFinding(
                                assertion.IsReport ? SchematronFindingKind.SuccessfulReport : SchematronFindingKind.FailedAssert,
                                assertion.Severity,
                                requestedPhase,
                                pattern.Id,
                                rule.Id,
                                rule.ContextText,
                                assertion.Id,
                                assertion.Role,
                                assertion.Flag,
                                assertion.TestText,
                                location,
                                rendered,
                                assertion.DiagnosticIds,
                                node.RawUtf8StartOffset));
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(firedBits, clearArray: true);
        }

        return new SchematronReport(
            requestedPhase,
            schema.Title,
            findings,
            rulesEvaluated,
            assertionsEvaluated,
            budget.StepsEvaluated,
            truncated);
    }

    private static SchematronReport EvaluateWithQueryBinding(
        CompiledSchematronSchema schema,
        ISchematronQueryBinding binding,
        XmlDocument document,
        string requestedPhase,
        CompiledPhase? activePhase,
        SchematronValidationOptions options)
    {
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(document);
        XmlXPathNode rootNode = xpathDoc.RootNode;
        var budget = new XmlXPathExecutionBudget(options.MaxXPathSteps);
        ISchematronQueryScope schemaScope = binding.CreateRootScope(xpathDoc, options, budget);

        EvaluateBoundLetsIntoScope(schema.SchemaLets, rootNode, schemaScope);

        ISchematronQueryScope phaseScope = schemaScope;
        if (activePhase is { Lets.Length: > 0 })
        {
            phaseScope = schemaScope.CreateChildScope();
            EvaluateBoundLetsIntoScope(activePhase.Lets, rootNode, phaseScope);
        }

        var findings = new List<SchematronFinding>();
        long rulesEvaluated = 0;
        long assertionsEvaluated = 0;
        long totalMessageChars = 0;
        bool truncated = false;

        int bitsetWords = Math.Max(1, (xpathDoc.NodeCount + 63) / 64);
        ulong[] firedBits = ArrayPool<ulong>.Shared.Rent(bitsetWords);
        HashSet<(int Order, string Prefix)>? firedNamespaces = null;
        HashSet<XmlXPathNode>? firedForeignNodes = null;
        try
        {
            for (int p = 0; p < schema.Patterns.Length && !truncated; p++)
            {
                options.CancellationToken.ThrowIfCancellationRequested();
                CompiledPattern pattern = schema.Patterns[p];
                if (activePhase is not null && (pattern.Id is null || !activePhase.ActivePatternIds.Contains(pattern.Id)))
                    continue;

                Array.Clear(firedBits, 0, bitsetWords);
                firedNamespaces?.Clear();
                firedForeignNodes?.Clear();

                ISchematronQueryScope patternScope = pattern.Lets.Length > 0
                    ? phaseScope.CreateChildScope()
                    : phaseScope;
                if (pattern.Lets.Length > 0)
                    EvaluateBoundLetsIntoScope(pattern.Lets, rootNode, patternScope);

                for (int r = 0; r < pattern.Rules.Length && !truncated; r++)
                {
                    options.CancellationToken.ThrowIfCancellationRequested();
                    CompiledRule rule = pattern.Rules[r];
                    if (rule.Assertions.Length == 0 && r == pattern.Rules.Length - 1)
                        continue;

                    IReadOnlyList<XmlXPathNode> matchedNodes = rule.BoundContextExpression!.EvaluateNodeSet(rootNode, patternScope);

                    for (int n = 0; n < matchedNodes.Count && !truncated; n++)
                    {
                        options.CancellationToken.ThrowIfCancellationRequested();
                        XmlXPathNode node = matchedNodes[n];

                        if (!ReferenceEquals(node.OwnerDocument, xpathDoc))
                        {
                            firedForeignNodes ??= [];
                            if (!firedForeignNodes.Add(node))
                                continue;
                        }
                        else if (node.Kind == XmlXPathNodeKind.Namespace)
                        {
                            firedNamespaces ??= [];
                            if (!firedNamespaces.Add((node.DocumentOrder, node.Name)))
                                continue;
                        }
                        else
                        {
                            int docOrder = node.DocumentOrder;
                            int wordIdx = docOrder >> 6;
                            ulong mask = 1UL << (docOrder & 63);
                            if ((firedBits[wordIdx] & mask) != 0)
                                continue;
                            firedBits[wordIdx] |= mask;
                        }

                        if (rulesEvaluated >= options.MaxEvaluatedRules)
                        {
                            truncated = true;
                            break;
                        }
                        rulesEvaluated++;

                        ISchematronQueryScope ruleScope = rule.Lets.Length > 0
                            ? patternScope.CreateChildScope(node)
                            : patternScope;
                        if (rule.Lets.Length > 0)
                            EvaluateBoundLetsIntoScope(rule.Lets, node, ruleScope);

                        for (int a = 0; a < rule.Assertions.Length && !truncated; a++)
                        {
                            options.CancellationToken.ThrowIfCancellationRequested();
                            if (assertionsEvaluated >= options.MaxEvaluatedAssertions)
                            {
                                truncated = true;
                                break;
                            }
                            assertionsEvaluated++;

                            CompiledAssertion assertion = rule.Assertions[a];
                            bool passed = assertion.BoundTestExpression!.EvaluateBoolean(node, ruleScope);
                            bool triggered = assertion.IsReport ? passed : !passed;
                            if (!triggered)
                                continue;

                            if (findings.Count >= options.MaxFindings)
                            {
                                truncated = true;
                                break;
                            }

                            string rendered = RenderBoundMessage(assertion, schema.Diagnostics, node, ruleScope, options.XPathOptions, ref totalMessageChars);
                            string location = FormatSvrlLocation(node);
                            findings.Add(new SchematronFinding(
                                assertion.IsReport ? SchematronFindingKind.SuccessfulReport : SchematronFindingKind.FailedAssert,
                                assertion.Severity,
                                requestedPhase,
                                pattern.Id,
                                rule.Id,
                                rule.ContextText,
                                assertion.Id,
                                assertion.Role,
                                assertion.Flag,
                                assertion.TestText,
                                location,
                                rendered,
                                assertion.DiagnosticIds,
                                node.RawUtf8StartOffset));
                        }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(firedBits, clearArray: true);
        }

        return new SchematronReport(
            requestedPhase,
            schema.Title,
            findings,
            rulesEvaluated,
            assertionsEvaluated,
            budget.StepsEvaluated,
            truncated);
    }

    private static void EvaluateBoundLetsIntoScope(CompiledLet[] lets, XmlXPathNode contextNode, ISchematronQueryScope scope)
    {
        for (int i = 0; i < lets.Length; i++)
        {
            object? val = lets[i].BoundExpression!.EvaluateVariable(contextNode, scope);
            scope.SetVariable(lets[i].Name, val);
        }
    }

    private static string RenderBoundMessage(
        CompiledAssertion assertion,
        Dictionary<string, CompiledDiagnostic> diagnostics,
        XmlXPathNode contextNode,
        ISchematronQueryScope scope,
        XmlXPathOptions xpathOptions,
        ref long totalMessageChars)
    {
        int maxLen = xpathOptions.MaxStringLength;
        long maxTotal = xpathOptions.MaxTotalStringChars;

        if (assertion.DiagnosticIds.Length == 0 &&
            assertion.MessageParts.Length == 1 &&
            assertion.MessageParts[0].Kind == MessagePartKind.Literal)
        {
            string collapsed = XmlWhitespace.Collapse(assertion.MessageParts[0].LiteralText ?? string.Empty);
            if (collapsed.Length > maxLen)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron message exceeded maximum string length of {maxLen}."));
            }
            if (collapsed.Length > maxTotal - totalMessageChars)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
            }
            totalMessageChars += collapsed.Length;
            return collapsed;
        }

        var sb = new StringBuilder(128);
        AppendBoundParts(sb, assertion.MessageParts, contextNode, scope, maxLen, maxTotal, ref totalMessageChars);

        if (assertion.DiagnosticIds.Length > 0)
        {
            for (int i = 0; i < assertion.DiagnosticIds.Length; i++)
            {
                if (diagnostics.TryGetValue(assertion.DiagnosticIds[i], out CompiledDiagnostic? diag))
                {
                    if (sb.Length > 0)
                    {
                        if ((long)sb.Length + 3 > maxLen)
                        {
                            throw new XmlXPathException(
                                XmlXPathFailureKind.LimitExceeded,
                                "CXML_XPATH_LIMIT_STRING_LENGTH",
                                string.Create(CultureInfo.InvariantCulture, $"Schematron message exceeded maximum string length of {maxLen}."));
                        }
                        if (3 > maxTotal - totalMessageChars)
                        {
                            throw new XmlXPathException(
                                XmlXPathFailureKind.LimitExceeded,
                                "CXML_XPATH_LIMIT_STRING_LENGTH",
                                string.Create(CultureInfo.InvariantCulture, $"Schematron evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
                        }
                        totalMessageChars += 3;
                        sb.Append(" | ");
                    }
                    AppendBoundParts(sb, diag.Parts, contextNode, scope, maxLen, maxTotal, ref totalMessageChars);
                }
            }
        }

        return sb.Length == 0 ? string.Empty : XmlWhitespace.Collapse(sb.ToString());
    }

    private static void AppendBoundParts(
        StringBuilder sb,
        CompiledMessagePart[] parts,
        XmlXPathNode node,
        ISchematronQueryScope scope,
        int maxLen,
        long maxTotal,
        ref long totalMessageChars)
    {
        for (int i = 0; i < parts.Length; i++)
        {
            ref readonly CompiledMessagePart part = ref parts[i];
            string? text = part.Kind switch
            {
                MessagePartKind.Literal => part.LiteralText,
                MessagePartKind.Name => part.BoundExpression is null ? node.Name : part.BoundExpression.EvaluateString(node, scope),
                MessagePartKind.ValueOf => part.BoundExpression!.EvaluateString(node, scope),
                _ => null,
            };

            if (string.IsNullOrEmpty(text))
                continue;

            if ((long)sb.Length + text.Length > maxLen)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron message exceeded maximum string length of {maxLen}."));
            }

            if (text.Length > maxTotal - totalMessageChars)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
            }

            totalMessageChars += text.Length;
            sb.Append(text);
        }
    }

    private static void EvaluateLetsIntoScope(CompiledLet[] lets, XmlXPathNode contextNode, XmlXPathContext scope)
    {
        for (int i = 0; i < lets.Length; i++)
        {
            XmlXPathValue val = lets[i].Expression.Evaluate(contextNode, scope);
            scope.SetVariable(lets[i].Name, val);
        }
    }

    private static string RenderMessage(
        CompiledAssertion assertion,
        Dictionary<string, CompiledDiagnostic> diagnostics,
        XmlXPathNode contextNode,
        XmlXPathContext context,
        ref long totalMessageChars)
    {
        int maxLen = context.Options.MaxStringLength;
        long maxTotal = context.Options.MaxTotalStringChars;

        if (assertion.DiagnosticIds.Length == 0 &&
            assertion.MessageParts.Length == 1 &&
            assertion.MessageParts[0].Kind == MessagePartKind.Literal)
        {
            string collapsed = XmlWhitespace.Collapse(assertion.MessageParts[0].LiteralText ?? string.Empty);
            if (collapsed.Length > maxLen)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron message exceeded maximum string length of {maxLen}."));
            }
            if (collapsed.Length > maxTotal - totalMessageChars)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
            }
            totalMessageChars += collapsed.Length;
            return collapsed;
        }

        var sb = new StringBuilder(128);
        AppendParts(sb, assertion.MessageParts, contextNode, context, ref totalMessageChars);

        if (assertion.DiagnosticIds.Length > 0)
        {
            for (int i = 0; i < assertion.DiagnosticIds.Length; i++)
            {
                if (diagnostics.TryGetValue(assertion.DiagnosticIds[i], out CompiledDiagnostic? diag))
                {
                    if (sb.Length > 0)
                    {
                        if ((long)sb.Length + 3 > maxLen)
                        {
                            throw new XmlXPathException(
                                XmlXPathFailureKind.LimitExceeded,
                                "CXML_XPATH_LIMIT_STRING_LENGTH",
                                string.Create(CultureInfo.InvariantCulture, $"Schematron message exceeded maximum string length of {maxLen}."));
                        }
                        if (3 > maxTotal - totalMessageChars)
                        {
                            throw new XmlXPathException(
                                XmlXPathFailureKind.LimitExceeded,
                                "CXML_XPATH_LIMIT_STRING_LENGTH",
                                string.Create(CultureInfo.InvariantCulture, $"Schematron evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
                        }
                        totalMessageChars += 3;
                        sb.Append(" | ");
                    }
                    AppendParts(sb, diag.Parts, contextNode, context, ref totalMessageChars);
                }
            }
        }

        return sb.Length == 0 ? string.Empty : XmlWhitespace.Collapse(sb.ToString());
    }

    private static void AppendParts(StringBuilder sb, CompiledMessagePart[] parts, XmlXPathNode node, XmlXPathContext context, ref long totalMessageChars)
    {
        int maxLen = context.Options.MaxStringLength;
        long maxTotal = context.Options.MaxTotalStringChars;

        for (int i = 0; i < parts.Length; i++)
        {
            ref readonly CompiledMessagePart part = ref parts[i];
            string? text = part.Kind switch
            {
                MessagePartKind.Literal => part.LiteralText,
                MessagePartKind.Name => part.Expression is null ? node.Name : part.Expression.EvaluateString(node, context),
                MessagePartKind.ValueOf => part.Expression!.EvaluateString(node, context),
                _ => null,
            };

            if (string.IsNullOrEmpty(text))
                continue;

            if ((long)sb.Length + text.Length > maxLen)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron message exceeded maximum string length of {maxLen}."));
            }

            if (text.Length > maxTotal - totalMessageChars)
            {
                throw new XmlXPathException(
                    XmlXPathFailureKind.LimitExceeded,
                    "CXML_XPATH_LIMIT_STRING_LENGTH",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron evaluation exceeded maximum cumulative string character limit of {maxTotal}."));
            }

            totalMessageChars += text.Length;
            sb.Append(text);
        }
    }

    private static string FormatSvrlLocation(XmlXPathNode node)
    {
        if (node.Kind == XmlXPathNodeKind.Root)
            return "/";

        StackBuffer128<int> stackPairsStorage = default;
        Span<int> stackPairs = stackPairsStorage.AsSpan(); // (DocumentOrder, SiblingPosition) for up to 64 levels
        int[]? rentedPairs = null;
        int pairCount = 0;

        try
        {
            Span<int> pairs = stackPairs;
            XmlXPathNode? cur = node;
            while (cur is { } n && n.Kind != XmlXPathNodeKind.Root)
            {
                int pos = 0;
                if (n.Kind == XmlXPathNodeKind.Element)
                {
                    pos = 1;
                    XmlXPathNode? sib = n.PreviousSibling;
                    while (sib is { } s)
                    {
                        if (s.Kind == XmlXPathNodeKind.Element &&
                            string.Equals(s.LocalName, n.LocalName, StringComparison.Ordinal) &&
                            string.Equals(s.NamespaceUri, n.NamespaceUri, StringComparison.Ordinal))
                        {
                            pos++;
                        }
                        sib = s.PreviousSibling;
                    }
                }

                if ((pairCount + 1) * 2 > pairs.Length)
                {
                    int newLen = pairs.Length * 2;
                    int[] grown = ArrayPool<int>.Shared.Rent(newLen);
                    pairs[..(pairCount * 2)].CopyTo(grown);
                    if (rentedPairs is not null)
                        ArrayPool<int>.Shared.Return(rentedPairs, clearArray: true);
                    rentedPairs = grown;
                    pairs = grown;
                }

                pairs[pairCount * 2] = n.DocumentOrder;
                pairs[pairCount * 2 + 1] = pos;
                pairCount++;
                cur = n.Parent;
            }

            if (pairCount == 0)
                return "/";

            XmlXPathDocument doc = node.OwnerDocument;
            var sb = new StringBuilder(pairCount * 16);
            for (int i = pairCount - 1; i >= 0; i--)
            {
                XmlXPathNode n = doc.GetNode(pairs[i * 2]);
                int pos = pairs[i * 2 + 1];
                switch (n.Kind)
                {
                    case XmlXPathNodeKind.Element:
                        if (n.NamespaceUri.Length == 0)
                        {
                            sb.Append(CultureInfo.InvariantCulture, $"/{n.LocalName}[{pos}]");
                        }
                        else
                        {
                            sb.Append("/*[local-name()=");
                            AppendXPathStringLiteral(sb, n.LocalName);
                            sb.Append(" and namespace-uri()=");
                            AppendXPathStringLiteral(sb, n.NamespaceUri);
                            sb.Append(CultureInfo.InvariantCulture, $"][{pos}]");
                        }
                        break;
                    case XmlXPathNodeKind.Attribute:
                        sb.Append("/@").Append(n.Name);
                        break;
                    case XmlXPathNodeKind.Text:
                        sb.Append("/text()");
                        break;
                    case XmlXPathNodeKind.Comment:
                        sb.Append("/comment()");
                        break;
                    case XmlXPathNodeKind.ProcessingInstruction:
                        sb.Append("/processing-instruction(");
                        AppendXPathStringLiteral(sb, n.LocalName);
                        sb.Append(')');
                        break;
                }
            }

            return sb.Length == 0 ? "/" : sb.ToString();
        }
        finally
        {
            if (rentedPairs is not null)
                ArrayPool<int>.Shared.Return(rentedPairs, clearArray: true);
        }
    }

    private static void AppendXPathStringLiteral(StringBuilder sb, string value)
    {
        if (!value.Contains('\'', StringComparison.Ordinal))
        {
            sb.Append('\'').Append(value).Append('\'');
            return;
        }

        if (!value.Contains('"', StringComparison.Ordinal))
        {
            sb.Append('"').Append(value).Append('"');
            return;
        }

        sb.Append("concat(");
        int i = 0;
        bool first = true;
        while (i < value.Length)
        {
            if (!first)
                sb.Append(", ");
            first = false;

            if (value[i] == '\'')
            {
                int start = i;
                while (i < value.Length && value[i] == '\'')
                    i++;
                sb.Append('"').Append(value.AsSpan(start, i - start)).Append('"');
            }
            else
            {
                int start = i;
                while (i < value.Length && value[i] != '\'')
                    i++;
                sb.Append('\'').Append(value.AsSpan(start, i - start)).Append('\'');
            }
        }
        sb.Append(')');
    }
}
