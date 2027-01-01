using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Dom;
using CoreXml.XPath;

namespace CoreXml.Schematron.Internal;

internal static class SchematronCompiler
{
    internal const string SchematronNamespace = "http://purl.oclc.org/dsdl/schematron";
    internal const int MaxExpandedParamLength = 1_048_576;
    internal const long MaxTotalExpandedChars = 16L * 1024 * 1024;

    private sealed class RawMessagePart
    {
        internal MessagePartKind Kind { get; init; }
        internal string Text { get; init; } = string.Empty; // literal, @path, or @select
    }

    private sealed class RawAssertion
    {
        internal bool IsReport { get; init; }
        internal string? Id { get; init; }
        internal string? Role { get; init; }
        internal string? Flag { get; init; }
        internal string Test { get; init; } = string.Empty;
        internal string[] DiagnosticIds { get; init; } = [];
        internal List<RawMessagePart> MessageParts { get; } = [];
    }

    private sealed class RawRule
    {
        internal string? Id { get; init; }
        internal bool IsAbstract { get; init; }
        internal string? Context { get; init; }
        internal List<(string Name, string Value)> Lets { get; } = [];
        internal List<string> ExtendsRuleIds { get; } = [];
        internal List<RawAssertion> Assertions { get; } = [];
    }

    private sealed class RawPattern
    {
        internal string? Id { get; init; }
        internal bool IsAbstract { get; init; }
        internal string? IsA { get; init; }
        internal Dictionary<string, string> Params { get; } = [with(StringComparer.Ordinal)];
        internal List<(string Name, string Value)> Lets { get; } = [];
        internal List<RawRule> Rules { get; } = [];
    }

    private sealed class RawPhase
    {
        internal string Id { get; init; } = string.Empty;
        internal HashSet<string> ActivePatterns { get; } = [with(StringComparer.Ordinal)];
        internal List<(string Name, string Value)> Lets { get; } = [];
    }

    private sealed class RawDiagnostic
    {
        internal string Id { get; init; } = string.Empty;
        internal List<RawMessagePart> Parts { get; } = [];
    }

    private sealed class RawSchema
    {
        internal string? Title { get; set; }
        internal string? DefaultPhase { get; set; }
        internal Dictionary<string, string> Namespaces { get; } = [with(StringComparer.Ordinal)];
        internal List<(string Name, string Value)> SchemaLets { get; } = [];
        internal List<RawPhase> Phases { get; } = [];
        internal List<RawPattern> Patterns { get; } = [];
        internal Dictionary<string, RawPattern> AbstractPatterns { get; } = [with(StringComparer.Ordinal)];
        internal Dictionary<string, RawRule> AbstractRules { get; } = [with(StringComparer.Ordinal)];
        internal Dictionary<string, RawDiagnostic> Diagnostics { get; } = [with(StringComparer.Ordinal)];
    }

    internal static CompiledSchematronSchema Compile(XmlDocument doc, SchematronCompilationOptions options, long initialSchemaBytes = 0)
    {
        XmlElementView root = doc.RootElement;
        if (!string.Equals(root.NamespaceUri, SchematronNamespace, StringComparison.Ordinal) ||
            !string.Equals(root.LocalName, "schema", StringComparison.Ordinal))
        {
            throw new SchematronException(
                "CXML_SCH_INVALID_ROOT",
                $"Expected Schematron root element '{{{SchematronNamespace}}}schema', found '{{{root.NamespaceUri}}}{root.LocalName}'.");
        }

        string? queryBinding = root.GetAttribute("queryBinding");
        ISchematronQueryBinding? activeBinding = ResolveQueryBinding(queryBinding, options.QueryBinding);

        var raw = new RawSchema
        {
            DefaultPhase = root.GetAttribute("defaultPhase"),
        };

        var activeIncludes = new HashSet<string>(StringComparer.Ordinal);
        int totalIncludes = 0;
        long totalSchemaBytes = initialSchemaBytes;
        ParseSchemaChildren(root, raw, options, includeDepth: 0, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);

        // Build namespace context
        XmlNamespaceContext nsContext;
        try
        {
            nsContext = new XmlNamespaceContext(raw.Namespaces);
        }
        catch (ArgumentException ex)
        {
            throw new SchematronException("CXML_SCH_INVALID_NS", $"Invalid Schematron <ns> declaration: {ex.Message}", ex);
        }

        // Compile schema-level <let>
        CompiledLet[] schemaLets = CompileLets(raw.SchemaLets, nsContext, options.XPathOptions, activeBinding);

        // Compile diagnostics
        long remainingExpandedChars = MaxTotalExpandedChars;
        var compiledDiagnostics = new Dictionary<string, CompiledDiagnostic>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, RawDiagnostic> kv in raw.Diagnostics)
        {
            compiledDiagnostics[kv.Key] = new CompiledDiagnostic
            {
                Id = kv.Key,
                Parts = CompileMessageParts(kv.Value.Parts, nsContext, options.XPathOptions, paramMap: null, activeBinding, ref remainingExpandedChars),
            };
        }

        // Compile phases
        var compiledPhases = new Dictionary<string, CompiledPhase>(StringComparer.Ordinal);
        var phaseNames = new string[raw.Phases.Count];
        for (int i = 0; i < raw.Phases.Count; i++)
        {
            RawPhase rp = raw.Phases[i];
            ref CompiledPhase? slot = ref CollectionsMarshal.GetValueRefOrAddDefault(compiledPhases, rp.Id, out bool exists);
            if (exists)
                throw new SchematronException("CXML_SCH_DUPLICATE_PHASE", $"Duplicate Schematron phase id '{rp.Id}'.");
            phaseNames[i] = rp.Id;
            slot = new CompiledPhase
            {
                Id = rp.Id,
                ActivePatternIds = rp.ActivePatterns,
                Lets = CompileLets(rp.Lets, nsContext, options.XPathOptions, activeBinding),
            };
        }

        // Instantiate concrete patterns (including abstract pattern is-a expansion) & flatten abstract rules
        int ruleCount = 0;
        int assertionCount = 0;
        var compiledPatterns = new List<CompiledPattern>(raw.Patterns.Count);

        for (int i = 0; i < raw.Patterns.Count; i++)
        {
            RawPattern rp = raw.Patterns[i];
            if (rp.IsAbstract)
                continue;

            if (compiledPatterns.Count >= options.MaxPatterns)
            {
                throw new SchematronException(
                    "CXML_SCH_LIMIT_PATTERNS",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron pattern count exceeded MaxPatterns ({options.MaxPatterns})."));
            }

            RawPattern effective = rp;
            Dictionary<string, string>? paramMap = null;
            if (!string.IsNullOrEmpty(rp.IsA))
            {
                if (!raw.AbstractPatterns.TryGetValue(rp.IsA, out RawPattern? abstractPat))
                    throw new SchematronException("CXML_SCH_UNKNOWN_ABSTRACT_PATTERN", $"Pattern '{rp.Id}' references unknown abstract pattern '{rp.IsA}'.");
                effective = abstractPat;
                paramMap = rp.Params;
            }

            // Combine concrete + abstract pattern lets
            var patternLetsRaw = new List<(string Name, string Value)>();
            for (int l = 0; l < effective.Lets.Count; l++)
                patternLetsRaw.Add((effective.Lets[l].Name, SubstituteParams(effective.Lets[l].Value, paramMap, MaxExpandedParamLength, ref remainingExpandedChars)));
            if (!ReferenceEquals(effective, rp))
            {
                for (int l = 0; l < rp.Lets.Count; l++)
                    patternLetsRaw.Add((rp.Lets[l].Name, rp.Lets[l].Value));
            }
            CompiledLet[] compiledPatternLets = CompileLets(patternLetsRaw, nsContext, options.XPathOptions, activeBinding);

            // Compile concrete rules in this pattern (flattening <extends rule="..."/>)
            var compiledRules = new List<CompiledRule>(effective.Rules.Count);
            for (int r = 0; r < effective.Rules.Count; r++)
            {
                RawRule rawRule = effective.Rules[r];
                if (rawRule.IsAbstract)
                    continue;

                if (++ruleCount > options.MaxRules)
                {
                    throw new SchematronException(
                        "CXML_SCH_LIMIT_RULES",
                        string.Create(CultureInfo.InvariantCulture, $"Schematron rule count exceeded MaxRules ({options.MaxRules})."));
                }

                string rawContext = SubstituteParams(rawRule.Context ?? string.Empty, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                if (string.IsNullOrWhiteSpace(rawContext))
                    throw new SchematronException("CXML_SCH_MISSING_CONTEXT", $"Concrete rule '{rawRule.Id}' in pattern '{rp.Id}' is missing required @context.");

                var flatLets = new List<(string Name, string Value)>();
                var flatAssertions = new List<RawAssertion>();
                var visiting = new HashSet<string>(StringComparer.Ordinal);
                int expansionSteps = 0;
                int maxExpansionSteps = Math.Max(options.MaxAssertions, 1024);
                FlattenRule(
                    rawRule,
                    raw.AbstractRules,
                    paramMap,
                    flatLets,
                    flatAssertions,
                    visiting,
                    depth: 0,
                    options.MaxAbstractExpansionDepth,
                    ref assertionCount,
                    options.MaxAssertions,
                    ref expansionSteps,
                    maxExpansionSteps,
                    ref remainingExpandedChars);

                XmlXPathExpression contextExpr = null!;
                ISchematronCompiledExpression? boundContextExpr = null;
                if (activeBinding is null)
                {
                    string rewrittenContext = RewriteMatchPatternToXPath(rawContext);
                    contextExpr = CompileXPath(rewrittenContext, nsContext, options.XPathOptions, "rule/@context");
                }
                else
                {
                    boundContextExpr = CompileBoundContextPattern(activeBinding, rawContext, nsContext, options.XPathOptions);
                }

                CompiledLet[] compiledRuleLets = CompileLets(flatLets, nsContext, options.XPathOptions, activeBinding);
                var compiledAssertions = new CompiledAssertion[flatAssertions.Count];
                for (int a = 0; a < flatAssertions.Count; a++)
                {
                    RawAssertion ra = flatAssertions[a];
                    string testExprText = SubstituteParams(ra.Test, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                    if (string.IsNullOrWhiteSpace(testExprText))
                        throw new SchematronException("CXML_SCH_MISSING_TEST", "Schematron assert/report is missing required @test.");

                    string? assertId = ra.Id is null ? null : SubstituteParams(ra.Id, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                    string? assertRole = ra.Role is null ? null : SubstituteParams(ra.Role, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                    string? assertFlag = ra.Flag is null ? null : SubstituteParams(ra.Flag, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                    string[] assertDiagIds = ra.DiagnosticIds;
                    if (paramMap is { Count: > 0 } && assertDiagIds.Length > 0)
                    {
                        var subDiags = new string[assertDiagIds.Length];
                        for (int d = 0; d < assertDiagIds.Length; d++)
                            subDiags[d] = SubstituteParams(assertDiagIds[d], paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                        assertDiagIds = subDiags;
                    }

                    string site = ra.IsReport ? "report/@test" : "assert/@test";
                    XmlXPathExpression testExpr = null!;
                    ISchematronCompiledExpression? boundTestExpr = null;
                    if (activeBinding is null)
                        testExpr = CompileXPath(testExprText, nsContext, options.XPathOptions, site);
                    else
                        boundTestExpr = CompileBoundExpression(activeBinding, testExprText, nsContext, options.XPathOptions, site);

                    compiledAssertions[a] = new CompiledAssertion
                    {
                        IsReport = ra.IsReport,
                        Id = assertId,
                        Role = assertRole,
                        Flag = assertFlag,
                        Severity = ResolveSeverity(ra.IsReport, assertRole, assertFlag),
                        TestText = testExprText,
                        TestExpression = testExpr,
                        BoundTestExpression = boundTestExpr,
                        MessageParts = CompileMessageParts(ra.MessageParts, nsContext, options.XPathOptions, paramMap, activeBinding, ref remainingExpandedChars),
                        DiagnosticIds = assertDiagIds,
                    };
                }

                compiledRules.Add(new CompiledRule
                {
                    Id = rawRule.Id is null ? null : SubstituteParams(rawRule.Id, paramMap, MaxExpandedParamLength, ref remainingExpandedChars),
                    ContextText = rawContext,
                    ContextExpression = contextExpr,
                    BoundContextExpression = boundContextExpr,
                    Lets = compiledRuleLets,
                    Assertions = compiledAssertions,
                });
            }

            compiledPatterns.Add(new CompiledPattern
            {
                Id = rp.Id,
                Lets = compiledPatternLets,
                Rules = [.. compiledRules],
            });
        }

        return new CompiledSchematronSchema
        {
            Title = raw.Title,
            DefaultPhase = raw.DefaultPhase,
            Namespaces = nsContext,
            SchemaLets = schemaLets,
            Phases = compiledPhases,
            PhaseNames = phaseNames,
            Patterns = [.. compiledPatterns],
            Diagnostics = compiledDiagnostics,
            QueryBinding = activeBinding,
        };
    }

    private static ISchematronQueryBinding? ResolveQueryBinding(string? queryBinding, ISchematronQueryBinding? suppliedBinding)
    {
        if (string.IsNullOrWhiteSpace(queryBinding))
            return null;
        string trimmed = queryBinding.Trim();
        if (IsXPath1Binding(trimmed))
            return null;

        // XSLT 2.0 / 3.0 query bindings unconditionally fail closed even if a custom provider is supplied.
        if (IsForbiddenXsltBinding(trimmed))
        {
            throw new SchematronException(
                "CXML_SCH_UNSUPPORTED_QUERY_BINDING",
                $"Unsupported Schematron queryBinding '{trimmed}'. XSLT 2.0/3.0 query bindings are rejected.");
        }

        if (suppliedBinding is not null && suppliedBinding.SupportsQueryBinding(trimmed))
            return suppliedBinding;

        throw new SchematronException(
            "CXML_SCH_UNSUPPORTED_QUERY_BINDING",
            $"Unsupported Schematron queryBinding '{trimmed}'. Supply a matching ISchematronQueryBinding in SchematronCompilationOptions.QueryBinding (for example via UseXPath2()).");
    }

    private static bool IsXPath1Binding(string trimmed) =>
        string.Equals(trimmed, "xslt", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "xslt1", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "xpath", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "xpath1", StringComparison.OrdinalIgnoreCase);

    private static bool IsForbiddenXsltBinding(string trimmed) =>
        string.Equals(trimmed, "xslt2", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "xslt2.0", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "xslt3", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(trimmed, "xslt3.0", StringComparison.OrdinalIgnoreCase);

    private static void ValidateIncludedQueryBinding(string? includedQueryBinding, ISchematronQueryBinding? activeBinding)
    {
        if (string.IsNullOrWhiteSpace(includedQueryBinding))
            return;
        string trimmed = includedQueryBinding.Trim();
        if (IsForbiddenXsltBinding(trimmed))
        {
            throw new SchematronException(
                "CXML_SCH_UNSUPPORTED_QUERY_BINDING",
                $"Unsupported included Schematron queryBinding '{trimmed}'. XSLT 2.0/3.0 query bindings are rejected.");
        }

        if (activeBinding is null)
        {
            if (!IsXPath1Binding(trimmed))
            {
                throw new SchematronException(
                    "CXML_SCH_UNSUPPORTED_QUERY_BINDING",
                    $"Included Schematron queryBinding '{trimmed}' is incompatible with the root XPath 1.0 schema.");
            }
            return;
        }

        if (!IsXPath1Binding(trimmed) && !activeBinding.SupportsQueryBinding(trimmed))
        {
            throw new SchematronException(
                "CXML_SCH_UNSUPPORTED_QUERY_BINDING",
                $"Included Schematron queryBinding '{trimmed}' is not supported by the active query binding.");
        }
    }

    private static void ParseSchemaChildren(
        XmlElementView container,
        RawSchema raw,
        SchematronCompilationOptions options,
        int includeDepth,
        HashSet<string> activeIncludes,
        ref int totalIncludes,
        ref long totalSchemaBytes,
        ISchematronQueryBinding? activeBinding)
    {
        foreach (XmlElementView child in container.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                continue;

            switch (child.LocalName)
            {
                case "title":
                    raw.Title ??= child.GetInnerText().Trim();
                    break;
                case "ns":
                {
                    string? prefix = child.GetAttribute("prefix");
                    string? uri = child.GetAttribute("uri");
                    if (string.IsNullOrWhiteSpace(prefix) || string.IsNullOrWhiteSpace(uri))
                        throw new SchematronException("CXML_SCH_INVALID_NS", "Schematron <ns> requires non-empty @prefix and @uri.");
                    raw.Namespaces[prefix] = uri;
                    break;
                }
                case "let":
                    raw.SchemaLets.Add(ParseLet(child));
                    break;
                case "phase":
                    raw.Phases.Add(ParsePhase(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding));
                    break;
                case "pattern":
                {
                    RawPattern pat = ParsePattern(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    raw.Patterns.Add(pat);
                    if (pat.IsAbstract)
                    {
                        if (string.IsNullOrWhiteSpace(pat.Id))
                            throw new SchematronException("CXML_SCH_INVALID_ABSTRACT_PATTERN", "Abstract <pattern abstract='true'> requires an @id.");
                        raw.AbstractPatterns[pat.Id] = pat;
                    }
                    break;
                }
                case "diagnostics":
                    ParseDiagnostics(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    break;
                case "include":
                    ProcessInclude(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding, targetPattern: null, targetRule: null, targetPhase: null, inDiagnostics: false);
                    break;
            }
        }
    }

    private static RawPhase ParsePhase(
        XmlElementView el,
        RawSchema raw,
        SchematronCompilationOptions options,
        int includeDepth,
        HashSet<string> activeIncludes,
        ref int totalIncludes,
        ref long totalSchemaBytes,
        ISchematronQueryBinding? activeBinding)
    {
        string? id = el.GetAttribute("id");
        if (string.IsNullOrWhiteSpace(id))
            throw new SchematronException("CXML_SCH_INVALID_PHASE", "Schematron <phase> requires a non-empty @id attribute.");
        var phase = new RawPhase { Id = id };
        foreach (XmlElementView child in el.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                continue;
            if (string.Equals(child.LocalName, "active", StringComparison.Ordinal))
            {
                string? patId = child.GetAttribute("pattern");
                if (!string.IsNullOrWhiteSpace(patId))
                    phase.ActivePatterns.Add(patId);
            }
            else if (string.Equals(child.LocalName, "let", StringComparison.Ordinal))
            {
                phase.Lets.Add(ParseLet(child));
            }
            else if (string.Equals(child.LocalName, "include", StringComparison.Ordinal))
            {
                ProcessInclude(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding, targetPattern: null, targetRule: null, targetPhase: phase, inDiagnostics: false);
            }
        }
        return phase;
    }

    private static RawPattern ParsePattern(
        XmlElementView el,
        RawSchema raw,
        SchematronCompilationOptions options,
        int includeDepth,
        HashSet<string> activeIncludes,
        ref int totalIncludes,
        ref long totalSchemaBytes,
        ISchematronQueryBinding? activeBinding)
    {
        var pat = new RawPattern
        {
            Id = el.GetAttribute("id"),
            IsAbstract = string.Equals(el.GetAttribute("abstract"), "true", StringComparison.Ordinal),
            IsA = el.GetAttribute("is-a"),
        };

        foreach (XmlElementView child in el.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                continue;

            switch (child.LocalName)
            {
                case "param":
                {
                    string? name = child.GetAttribute("name");
                    string? value = child.GetAttribute("value");
                    if (string.IsNullOrWhiteSpace(name) || value is null)
                        throw new SchematronException("CXML_SCH_INVALID_PARAM", "Schematron <param> requires @name and @value.");
                    pat.Params[name] = value;
                    break;
                }
                case "let":
                    pat.Lets.Add(ParseLet(child));
                    break;
                case "rule":
                {
                    RawRule rule = ParseRule(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    pat.Rules.Add(rule);
                    if (rule.IsAbstract)
                    {
                        if (string.IsNullOrWhiteSpace(rule.Id))
                            throw new SchematronException("CXML_SCH_INVALID_ABSTRACT_RULE", "Abstract <rule abstract='true'> requires an @id.");
                        raw.AbstractRules[rule.Id] = rule;
                    }
                    break;
                }
                case "include":
                    ProcessInclude(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding, targetPattern: pat, targetRule: null, targetPhase: null, inDiagnostics: false);
                    break;
            }
        }

        return pat;
    }

    private static RawRule ParseRule(
        XmlElementView el,
        RawSchema raw,
        SchematronCompilationOptions options,
        int includeDepth,
        HashSet<string> activeIncludes,
        ref int totalIncludes,
        ref long totalSchemaBytes,
        ISchematronQueryBinding? activeBinding)
    {
        var rule = new RawRule
        {
            Id = el.GetAttribute("id"),
            IsAbstract = string.Equals(el.GetAttribute("abstract"), "true", StringComparison.Ordinal),
            Context = el.GetAttribute("context"),
        };

        foreach (XmlElementView child in el.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                continue;

            switch (child.LocalName)
            {
                case "let":
                    rule.Lets.Add(ParseLet(child));
                    break;
                case "extends":
                {
                    string? target = child.GetAttribute("rule");
                    if (string.IsNullOrWhiteSpace(target))
                        throw new SchematronException("CXML_SCH_INVALID_EXTENDS", "Schematron <extends> requires a @rule attribute.");
                    rule.ExtendsRuleIds.Add(target);
                    break;
                }
                case "assert":
                    rule.Assertions.Add(ParseAssertion(child, isReport: false));
                    break;
                case "report":
                    rule.Assertions.Add(ParseAssertion(child, isReport: true));
                    break;
                case "include":
                    ProcessInclude(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding, targetPattern: null, targetRule: rule, targetPhase: null, inDiagnostics: false);
                    break;
            }
        }

        return rule;
    }

    private static RawAssertion ParseAssertion(XmlElementView el, bool isReport)
    {
        string test = el.GetAttribute("test") ?? string.Empty;
        string? diagAttr = el.GetAttribute("diagnostics");
        string[] diagIds = SplitDiagnosticsIds(diagAttr);

        var ra = new RawAssertion
        {
            IsReport = isReport,
            Id = el.GetAttribute("id"),
            Role = el.GetAttribute("role"),
            Flag = el.GetAttribute("flag"),
            Test = test,
            DiagnosticIds = diagIds,
        };
        ParseMessageNodes(el, ra.MessageParts);
        return ra;
    }

    private static void ParseDiagnostics(
        XmlElementView diagnosticsEl,
        RawSchema raw,
        SchematronCompilationOptions options,
        int includeDepth,
        HashSet<string> activeIncludes,
        ref int totalIncludes,
        ref long totalSchemaBytes,
        ISchematronQueryBinding? activeBinding)
    {
        foreach (XmlElementView child in diagnosticsEl.EnumerateElements())
        {
            if (!string.Equals(child.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                continue;

            if (string.Equals(child.LocalName, "include", StringComparison.Ordinal))
            {
                ProcessInclude(child, raw, options, includeDepth, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding, targetPattern: null, targetRule: null, targetPhase: null, inDiagnostics: true);
                continue;
            }

            if (!string.Equals(child.LocalName, "diagnostic", StringComparison.Ordinal))
                continue;

            string? id = child.GetAttribute("id");
            if (string.IsNullOrWhiteSpace(id))
                throw new SchematronException("CXML_SCH_INVALID_DIAGNOSTIC", "Schematron <diagnostic> requires a non-empty @id attribute.");
            var diag = new RawDiagnostic { Id = id };
            ParseMessageNodes(child, diag.Parts);
            raw.Diagnostics[id] = diag;
        }
    }

    private const int MaxMessageElementDepth = 64;

    private static void ParseMessageNodes(XmlElementView container, List<RawMessagePart> destination, int depth = 0)
    {
        if (depth > MaxMessageElementDepth)
        {
            throw new SchematronException(
                "CXML_SCH_LIMIT_MESSAGE_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"Schematron message markup nesting depth exceeded maximum allowed depth ({MaxMessageElementDepth})."));
        }

        foreach (XmlNodeView node in container.EnumerateNodes())
        {
            if (node.Kind is XmlDomNodeKind.Text or XmlDomNodeKind.CData or XmlDomNodeKind.Whitespace)
            {
                destination.Add(new RawMessagePart { Kind = MessagePartKind.Literal, Text = node.Value });
            }
            else if (node.Kind == XmlDomNodeKind.Element)
            {
                XmlElementView childEl = node.AsElement();
                if (string.Equals(childEl.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                {
                    if (string.Equals(childEl.LocalName, "name", StringComparison.Ordinal))
                    {
                        destination.Add(new RawMessagePart { Kind = MessagePartKind.Name, Text = childEl.GetAttribute("path") ?? string.Empty });
                        continue;
                    }
                    if (string.Equals(childEl.LocalName, "value-of", StringComparison.Ordinal))
                    {
                        string? select = childEl.GetAttribute("select");
                        if (string.IsNullOrWhiteSpace(select))
                            throw new SchematronException("CXML_SCH_INVALID_VALUE_OF", "Schematron <value-of> requires a non-empty @select attribute.");
                        destination.Add(new RawMessagePart { Kind = MessagePartKind.ValueOf, Text = select });
                        continue;
                    }
                }
                // Flatten nested markup like <emph>, <span>, <dir>
                ParseMessageNodes(childEl, destination, depth + 1);
            }
        }
    }

    private static void ProcessInclude(
        XmlElementView includeEl,
        RawSchema raw,
        SchematronCompilationOptions options,
        int includeDepth,
        HashSet<string> activeIncludes,
        ref int totalIncludes,
        ref long totalSchemaBytes,
        ISchematronQueryBinding? activeBinding,
        RawPattern? targetPattern,
        RawRule? targetRule,
        RawPhase? targetPhase,
        bool inDiagnostics)
    {
        string? href = includeEl.GetAttribute("href");
        if (string.IsNullOrWhiteSpace(href))
            throw new SchematronException("CXML_SCH_INVALID_INCLUDE", "Schematron <include> requires a non-empty @href attribute.");

        if (options.IncludeResolver is null)
        {
            throw new SchematronException(
                "CXML_SCH_INCLUDE_DISABLED",
                $"Schematron <include href='{href}'/> is disabled by default. Supply an explicit ISchematronIncludeResolver in SchematronCompilationOptions.");
        }

        if (includeDepth >= options.MaxIncludeDepth)
        {
            throw new SchematronException(
                "CXML_SCH_INCLUDE_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"Schematron <include> depth exceeded MaxIncludeDepth ({options.MaxIncludeDepth})."));
        }

        int maxTotalIncludes = Math.Max(options.MaxPatterns, 256);
        if (++totalIncludes > maxTotalIncludes)
        {
            throw new SchematronException(
                "CXML_SCH_INCLUDE_LIMIT",
                string.Create(CultureInfo.InvariantCulture, $"Total Schematron <include> count exceeded limit ({maxTotalIncludes})."));
        }

        if (!activeIncludes.Add(href))
            throw new SchematronException("CXML_SCH_INCLUDE_CYCLE", $"Circular Schematron <include> detected for '{href}'.");

        try
        {
            ReadOnlyMemory<byte>? bytes = options.IncludeResolver.ResolveInclude(href) ?? throw new SchematronException("CXML_SCH_INCLUDE_NOT_FOUND", $"Schematron <include href='{href}'/> could not be resolved.");
            if (bytes.Value.Length > options.MaxTotalSchemaBytes - totalSchemaBytes)
            {
                throw new SchematronException(
                    "CXML_SCH_LIMIT_SCHEMA_BYTES",
                    string.Create(CultureInfo.InvariantCulture, $"Total Schematron schema bytes exceeded MaxTotalSchemaBytes ({options.MaxTotalSchemaBytes})."));
            }
            totalSchemaBytes += bytes.Value.Length;

            using XmlDocument includedDoc = ParseIncludedDocument(bytes.Value.Span, options.MaxTotalSchemaBytes);
            XmlElementView incRoot = includedDoc.RootElement;
            if (!string.Equals(incRoot.NamespaceUri, SchematronNamespace, StringComparison.Ordinal))
                return;

            if (targetRule is not null)
            {
                switch (incRoot.LocalName)
                {
                    case "assert": targetRule.Assertions.Add(ParseAssertion(incRoot, isReport: false)); break;
                    case "report": targetRule.Assertions.Add(ParseAssertion(incRoot, isReport: true)); break;
                    case "let": targetRule.Lets.Add(ParseLet(incRoot)); break;
                }
                return;
            }

            if (targetPhase is not null)
            {
                if (string.Equals(incRoot.LocalName, "active", StringComparison.Ordinal) &&
                    incRoot.GetAttribute("pattern") is { Length: > 0 } pId)
                {
                    targetPhase.ActivePatterns.Add(pId);
                }
                else if (string.Equals(incRoot.LocalName, "let", StringComparison.Ordinal))
                {
                    targetPhase.Lets.Add(ParseLet(incRoot));
                }
                return;
            }

            if (inDiagnostics)
            {
                if (string.Equals(incRoot.LocalName, "diagnostic", StringComparison.Ordinal))
                {
                    string? diagId = incRoot.GetAttribute("id");
                    if (string.IsNullOrWhiteSpace(diagId))
                        throw new SchematronException("CXML_SCH_INVALID_DIAGNOSTIC", "Included Schematron <diagnostic> requires a non-empty @id.");
                    var diag = new RawDiagnostic { Id = diagId };
                    ParseMessageNodes(incRoot, diag.Parts);
                    raw.Diagnostics[diagId] = diag;
                }
                return;
            }

            if (targetPattern is not null)
            {
                if (string.Equals(incRoot.LocalName, "rule", StringComparison.Ordinal))
                {
                    RawRule rule = ParseRule(incRoot, raw, options, includeDepth + 1, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    targetPattern.Rules.Add(rule);
                    if (rule.IsAbstract)
                    {
                        if (string.IsNullOrWhiteSpace(rule.Id))
                            throw new SchematronException("CXML_SCH_INVALID_ABSTRACT_RULE", "Included abstract <rule abstract='true'> requires an @id.");
                        raw.AbstractRules[rule.Id] = rule;
                    }
                }
                return;
            }

            switch (incRoot.LocalName)
            {
                case "schema":
                    ValidateIncludedQueryBinding(incRoot.GetAttribute("queryBinding"), activeBinding);
                    ParseSchemaChildren(incRoot, raw, options, includeDepth + 1, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    break;
                case "pattern":
                {
                    RawPattern pat = ParsePattern(incRoot, raw, options, includeDepth + 1, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    raw.Patterns.Add(pat);
                    if (pat.IsAbstract)
                    {
                        if (string.IsNullOrWhiteSpace(pat.Id))
                            throw new SchematronException("CXML_SCH_INVALID_ABSTRACT_PATTERN", "Included abstract <pattern abstract='true'> requires an @id.");
                        raw.AbstractPatterns[pat.Id] = pat;
                    }
                    break;
                }
                case "phase":
                    raw.Phases.Add(ParsePhase(incRoot, raw, options, includeDepth + 1, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding));
                    break;
                case "diagnostics":
                    ParseDiagnostics(incRoot, raw, options, includeDepth + 1, activeIncludes, ref totalIncludes, ref totalSchemaBytes, activeBinding);
                    break;
            }
        }
        finally
        {
            activeIncludes.Remove(href);
        }
    }

    private static (string Name, string Value) ParseLet(XmlElementView el)
    {
        string? name = el.GetAttribute("name");
        string? value = el.GetAttribute("value");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value))
            throw new SchematronException("CXML_SCH_INVALID_LET", "Schematron <let> requires non-empty @name and @value.");
        return (name.Trim(), value);
    }

    private static void FlattenRule(
        RawRule rule,
        Dictionary<string, RawRule> abstractRules,
        Dictionary<string, string>? paramMap,
        List<(string Name, string Value)> flatLets,
        List<RawAssertion> flatAssertions,
        HashSet<string> visiting,
        int depth,
        int maxDepth,
        ref int totalAssertions,
        int maxAssertions,
        ref int expansionSteps,
        int maxExpansionSteps,
        ref long remainingExpandedChars)
    {
        if (depth > maxDepth)
        {
            throw new SchematronException(
                "CXML_SCH_ABSTRACT_RULE_DEPTH",
                string.Create(CultureInfo.InvariantCulture, $"Abstract rule <extends> nesting exceeded MaxAbstractExpansionDepth ({maxDepth})."));
        }

        if (++expansionSteps > maxExpansionSteps)
        {
            throw new SchematronException(
                "CXML_SCH_LIMIT_ASSERTIONS",
                string.Create(CultureInfo.InvariantCulture, $"Abstract rule <extends> expansion exceeded step limit ({maxExpansionSteps})."));
        }

        // First include extended abstract rules
        for (int i = 0; i < rule.ExtendsRuleIds.Count; i++)
        {
            string extId = SubstituteParams(rule.ExtendsRuleIds[i], paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
            if (!abstractRules.TryGetValue(extId, out RawRule? target))
                throw new SchematronException("CXML_SCH_UNKNOWN_ABSTRACT_RULE", $"Rule <extends rule='{extId}'/> references an unknown abstract rule.");
            if (!visiting.Add(extId))
                throw new SchematronException("CXML_SCH_ABSTRACT_RULE_CYCLE", $"Circular abstract rule <extends> detected involving '{extId}'.");

            FlattenRule(
                target,
                abstractRules,
                paramMap,
                flatLets,
                flatAssertions,
                visiting,
                depth + 1,
                maxDepth,
                ref totalAssertions,
                maxAssertions,
                ref expansionSteps,
                maxExpansionSteps,
                ref remainingExpandedChars);
            visiting.Remove(extId);
        }

        for (int i = 0; i < rule.Lets.Count; i++)
            flatLets.Add((rule.Lets[i].Name, SubstituteParams(rule.Lets[i].Value, paramMap, MaxExpandedParamLength, ref remainingExpandedChars)));

        for (int i = 0; i < rule.Assertions.Count; i++)
        {
            if (++totalAssertions > maxAssertions)
            {
                throw new SchematronException(
                    "CXML_SCH_LIMIT_ASSERTIONS",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron assertion count exceeded MaxAssertions ({maxAssertions})."));
            }
            flatAssertions.Add(rule.Assertions[i]);
        }
    }

    /// <summary>
    /// Single-pass NCName-boundary <c>$param</c> substitution per ISO Schematron §5.4.11
    /// (substitutes even inside string literals, never rescans replacement values).
    /// </summary>
    internal static string SubstituteParams(string input, Dictionary<string, string>? paramMap)
    {
        long remaining = MaxTotalExpandedChars;
        return SubstituteParams(input, paramMap, MaxExpandedParamLength, ref remaining);
    }

    internal static string SubstituteParams(
        string input,
        Dictionary<string, string>? paramMap,
        int maxOutputLength,
        ref long remainingExpandedChars)
    {
        if (paramMap is null || paramMap.Count == 0 || !input.Contains('$', StringComparison.Ordinal))
            return input;

        StringBuilder? sb = null;
        int copiedUpTo = 0;
        int i = 0;
        while (i < input.Length)
        {
            int relDollar = input.AsSpan(i).IndexOf('$');
            if (relDollar < 0)
                break;
            int dollar = i + relDollar;

            int nameStart = dollar + 1;
            int nameEnd = nameStart;
            if (nameEnd < input.Length && IsParamNameStart(input[nameEnd]))
            {
                nameEnd++;
                while (nameEnd < input.Length && IsParamNameChar(input[nameEnd]))
                    nameEnd++;
            }

            if (nameEnd > nameStart)
            {
                string paramName = input[nameStart..nameEnd];
                if (paramMap.TryGetValue(paramName, out string? replacement))
                {
                    int literalLen = dollar - copiedUpTo;
                    long deltaLen = (long)literalLen + replacement.Length;
                    long projectedLen = (sb?.Length ?? 0L) + deltaLen;
                    if (projectedLen > maxOutputLength || deltaLen > remainingExpandedChars)
                    {
                        throw new SchematronException(
                            "CXML_SCH_LIMIT_EXPANSION",
                            string.Create(CultureInfo.InvariantCulture, $"Schematron parameter expansion exceeded limit ({maxOutputLength} chars per value / {MaxTotalExpandedChars} chars total)."));
                    }
                    remainingExpandedChars -= deltaLen;
                    sb ??= new StringBuilder((int)Math.Min(Math.Max(input.Length + 16L, projectedLen), maxOutputLength));
                    sb.Append(input, copiedUpTo, literalLen);
                    sb.Append(replacement);
                    copiedUpTo = nameEnd;
                    i = nameEnd;
                    continue;
                }
            }

            i = dollar + 1;
        }

        if (sb is null)
            return input;

        int tailLen = input.Length - copiedUpTo;
        if (tailLen > 0)
        {
            if ((long)sb.Length + tailLen > maxOutputLength || tailLen > remainingExpandedChars)
            {
                throw new SchematronException(
                    "CXML_SCH_LIMIT_EXPANSION",
                    string.Create(CultureInfo.InvariantCulture, $"Schematron parameter expansion exceeded limit ({maxOutputLength} chars per value / {MaxTotalExpandedChars} chars total)."));
            }
            remainingExpandedChars -= tailLen;
            sb.Append(input, copiedUpTo, tailLen);
        }
        return sb.ToString();
    }

    private static bool IsParamNameStart(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';
    private static bool IsParamNameChar(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-' or '.';

    /// <summary>
    /// Rewrites an ISO Schematron / XSLT 1.0 match pattern into a standard XPath 1.0 expression
    /// evaluated from the document root.
    /// </summary>
    internal static string RewriteMatchPatternToXPath(string pattern)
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

    private static string[] SplitDiagnosticsIds(string? diagAttr)
    {
        if (string.IsNullOrWhiteSpace(diagAttr))
            return [];

        ReadOnlySpan<char> span = diagAttr.AsSpan();
        int count = 0;
        foreach (Range r in span.SplitAny(XmlWhitespace.CharSearchValues))
        {
            if (!span[r].IsEmpty)
                count++;
        }
        if (count == 0)
            return [];

        var result = new string[count];
        int idx = 0;
        foreach (Range r in span.SplitAny(XmlWhitespace.CharSearchValues))
        {
            ReadOnlySpan<char> token = span[r];
            if (!token.IsEmpty)
                result[idx++] = token.Length == diagAttr.Length ? diagAttr : token.ToString();
        }
        return result;
    }

    private static string RewriteSingleBranch(string rawBranch)
    {
        string b = rawBranch.Trim();
        if (b.Length == 0)
            throw new SchematronException("CXML_SCH_INVALID_CONTEXT", "Empty union branch in Schematron rule @context.");
        if (string.Equals(b, "/", StringComparison.Ordinal))
            return "/";
        if (b[0] == '/')
            return b; // Already absolute (/... or //...)
        if (b.StartsWith("id(", StringComparison.Ordinal))
            return b; // XSLT 1.0 §5.2 IdKeyPattern
        if (CanRewriteFirstStepAsDescendant(b, out string stripped))
            return "/descendant::" + stripped;
        return "/descendant-or-self::node()/" + b;
    }

    private static bool CanRewriteFirstStepAsDescendant(string branch, out string stripped)
    {
        ReadOnlySpan<char> span = branch.AsSpan();
        if (span.StartsWith("child::", StringComparison.Ordinal))
            span = span[7..];

        if (span.IsEmpty || span[0] is '@' or '.' or '[')
        {
            stripped = string.Empty;
            return false;
        }

        // Inspect only the first step (up to first '/' outside brackets/quotes).
        char quote = '\0';
        int depthBracket = 0;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '[')
            {
                // Predicates on the first step could be positional (e.g. a[1]) which differ between
                // /descendant-or-self::node()/a[1] and /descendant::a[1]; let XPathEvaluator fuse instead.
                stripped = string.Empty;
                return false;
            }
            else if (c == ':' && i + 1 < span.Length && span[i + 1] == ':')
            {
                // Explicit non-child axis in first step (e.g., attribute::, self::, descendant-or-self::)
                stripped = string.Empty;
                return false;
            }
            else if (c == '/' && depthBracket == 0)
            {
                break;
            }
        }

        stripped = span.Length == branch.Length ? branch : span.ToString();
        return true;
    }

    private static List<string> SplitTopLevelUnion(string pattern)
    {
        var result = new List<string>(2);
        int depthParen = 0;
        int depthBracket = 0;
        char quote = '\0';
        int start = 0;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '(') depthParen++;
            else if (c == ')') depthParen--;
            else if (c == '[') depthBracket++;
            else if (c == ']') depthBracket--;
            else if (c == '|' && depthParen == 0 && depthBracket == 0)
            {
                result.Add(pattern[start..i]);
                start = i + 1;
            }
        }
        result.Add(pattern[start..]);
        return result;
    }

    private static CompiledLet[] CompileLets(
        List<(string Name, string Value)> rawLets,
        XmlNamespaceContext ns,
        XmlXPathOptions xpathOpts,
        ISchematronQueryBinding? activeBinding)
    {
        if (rawLets.Count == 0)
            return [];
        var result = new CompiledLet[rawLets.Count];
        for (int i = 0; i < rawLets.Count; i++)
        {
            if (activeBinding is null)
            {
                result[i] = new CompiledLet
                {
                    Name = rawLets[i].Name,
                    Expression = CompileXPath(rawLets[i].Value, ns, xpathOpts, "let/@value"),
                };
            }
            else
            {
                result[i] = new CompiledLet
                {
                    Name = rawLets[i].Name,
                    BoundExpression = CompileBoundExpression(activeBinding, rawLets[i].Value, ns, xpathOpts, "let/@value"),
                };
            }
        }
        return result;
    }

    private static CompiledMessagePart[] CompileMessageParts(
        List<RawMessagePart> rawParts,
        XmlNamespaceContext ns,
        XmlXPathOptions xpathOpts,
        Dictionary<string, string>? paramMap,
        ISchematronQueryBinding? activeBinding,
        ref long remainingExpandedChars)
    {
        if (rawParts.Count == 0)
            return [];
        var compiled = new CompiledMessagePart[rawParts.Count];
        for (int i = 0; i < rawParts.Count; i++)
        {
            RawMessagePart rp = rawParts[i];
            switch (rp.Kind)
            {
                case MessagePartKind.Literal:
                    compiled[i] = new CompiledMessagePart
                    {
                        Kind = MessagePartKind.Literal,
                        LiteralText = SubstituteParams(rp.Text, paramMap, MaxExpandedParamLength, ref remainingExpandedChars),
                    };
                    break;
                case MessagePartKind.Name:
                {
                    string path = SubstituteParams(rp.Text, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        compiled[i] = new CompiledMessagePart { Kind = MessagePartKind.Name };
                    }
                    else if (activeBinding is null)
                    {
                        compiled[i] = new CompiledMessagePart
                        {
                            Kind = MessagePartKind.Name,
                            Expression = CompileXPath($"name({path})", ns, xpathOpts, "name/@path"),
                        };
                    }
                    else
                    {
                        compiled[i] = new CompiledMessagePart
                        {
                            Kind = MessagePartKind.Name,
                            BoundExpression = CompileBoundExpression(activeBinding, $"name({path})", ns, xpathOpts, "name/@path"),
                        };
                    }
                    break;
                }
                case MessagePartKind.ValueOf:
                {
                    string select = SubstituteParams(rp.Text, paramMap, MaxExpandedParamLength, ref remainingExpandedChars);
                    if (activeBinding is null)
                    {
                        compiled[i] = new CompiledMessagePart
                        {
                            Kind = MessagePartKind.ValueOf,
                            Expression = CompileXPath(select, ns, xpathOpts, "value-of/@select"),
                        };
                    }
                    else
                    {
                        compiled[i] = new CompiledMessagePart
                        {
                            Kind = MessagePartKind.ValueOf,
                            BoundExpression = CompileBoundExpression(activeBinding, select, ns, xpathOpts, "value-of/@select"),
                        };
                    }
                    break;
                }
            }
        }
        return compiled;
    }

    private static ISchematronCompiledExpression CompileBoundContextPattern(
        ISchematronQueryBinding binding,
        string rawContext,
        XmlNamespaceContext ns,
        XmlXPathOptions xpathOpts)
    {
        if (string.IsNullOrWhiteSpace(rawContext))
            throw new SchematronException("CXML_SCH_INVALID_CONTEXT", "Empty context pattern in rule/@context.");
        try
        {
            return binding.CompileContextPattern(rawContext, ns, xpathOpts);
        }
        catch (SchematronException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlXPathException or ArgumentException)
        {
            throw new SchematronException(
                "CXML_SCH_INVALID_XPATH",
                $"Invalid expression in rule/@context ('{rawContext}'): {ex.Message}",
                ex);
        }
    }

    private static ISchematronCompiledExpression CompileBoundExpression(
        ISchematronQueryBinding binding,
        string expr,
        XmlNamespaceContext ns,
        XmlXPathOptions xpathOpts,
        string site)
    {
        if (string.IsNullOrWhiteSpace(expr))
            throw new SchematronException("CXML_SCH_INVALID_XPATH", $"Empty expression in {site}.");
        try
        {
            return binding.Compile(expr, ns, xpathOpts, site);
        }
        catch (SchematronException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlXPathException or ArgumentException)
        {
            throw new SchematronException(
                "CXML_SCH_INVALID_XPATH",
                $"Invalid expression in {site} ('{expr}'): {ex.Message}",
                ex);
        }
    }

    private static XmlXPathExpression CompileXPath(string expr, XmlNamespaceContext ns, XmlXPathOptions xpathOpts, string site)
    {
        if (string.IsNullOrWhiteSpace(expr))
            throw new SchematronException("CXML_SCH_INVALID_XPATH", $"Empty XPath 1.0 expression in {site}.");
        try
        {
            return XmlXPathExpression.Compile(expr, ns, xpathOpts);
        }
        catch (Exception ex) when (ex is XmlXPathException or ArgumentException)
        {
            throw new SchematronException(
                "CXML_SCH_INVALID_XPATH",
                $"Invalid XPath 1.0 expression in {site} ('{expr}'): {ex.Message}",
                ex);
        }
    }

    private static SchematronSeverity ResolveSeverity(bool isReport, string? role, string? flag)
    {
        string? token = !string.IsNullOrWhiteSpace(role) ? role.Trim() : flag?.Trim();
        if (!string.IsNullOrEmpty(token))
        {
            if (string.Equals(token, "error", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "fatal", StringComparison.OrdinalIgnoreCase))
                return SchematronSeverity.Error;
            if (string.Equals(token, "warn", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "warning", StringComparison.OrdinalIgnoreCase))
                return SchematronSeverity.Warning;
            if (string.Equals(token, "info", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "information", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(token, "hint", StringComparison.OrdinalIgnoreCase))
                return SchematronSeverity.Information;
        }
        return isReport ? SchematronSeverity.Information : SchematronSeverity.Error;
    }

    private static XmlDocument ParseIncludedDocument(ReadOnlySpan<byte> utf8Bytes, long maxBytes)
    {
        int cappedMax = (int)Math.Min(maxBytes, int.MaxValue);
        try
        {
            return XmlDocument.Parse(utf8Bytes, new XmlDocumentOptions { MaxDocumentBytes = cappedMax });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new SchematronException("CXML_SCH_XML_SYNTAX", "Malformed included Schematron XML document.", ex);
        }
    }
}
