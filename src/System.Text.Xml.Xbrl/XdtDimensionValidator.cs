using System.Text.Xml.Dom;
using System.Text.Xml.Linking;

namespace System.Text.Xml.Xbrl;

/// <summary>Describes an explicit or typed XBRL Dimensions 1.0 dimension.</summary>
public sealed record XdtDimensionDefinition(
    XmlExpandedName Name,
    bool IsTyped,
    IReadOnlySet<XmlExpandedName>? AllowedMembers = null,
    XmlExpandedName? DefaultMember = null,
    XmlExpandedName? TypedDomainElement = null);

/// <summary>Describes an XBRL Dimensions 1.0 hypercube (table definition).</summary>
public sealed record XdtHypercube(
    XmlExpandedName Name,
    bool Closed,
    IReadOnlyList<XmlExpandedName> Dimensions);

/// <summary>Links a primary item concept to an <c>all</c> or <c>notAll</c> hypercube.</summary>
public sealed record XdtPrimaryItemRule(
    XmlExpandedName Concept,
    bool IsAll,
    string ContextElement,
    XdtHypercube Hypercube);

/// <summary>Represents a single XDT 1.0 dimension validation finding.</summary>
public sealed record XdtValidationFinding(
    string Code,
    string ContextId,
    XmlExpandedName? FactName,
    XmlExpandedName? Dimension,
    string Message);

/// <summary>Aggregates the results of <see cref="XdtDimensionValidator.Validate"/>.</summary>
public sealed record XdtValidationResult(
    bool IsValid,
    IReadOnlyList<XdtValidationFinding> Findings);

/// <summary>Holds compiled XBRL Dimensions 1.0 definitions (dimensions, hypercubes, and primary item rules).</summary>
public sealed class XdtSchema
{
    /// <summary>Gets the declared dimensions indexed by expanded name.</summary>
    public IReadOnlyDictionary<XmlExpandedName, XdtDimensionDefinition> Dimensions { get; }

    /// <summary>Gets the declared hypercubes indexed by expanded name.</summary>
    public IReadOnlyDictionary<XmlExpandedName, XdtHypercube> Hypercubes { get; }

    /// <summary>Gets the <c>all</c> and <c>notAll</c> primary-item hypercube rules.</summary>
    public IReadOnlyList<XdtPrimaryItemRule> PrimaryItemRules { get; }

    /// <summary>Initializes a new <see cref="XdtSchema"/>.</summary>
    public XdtSchema(
        IReadOnlyDictionary<XmlExpandedName, XdtDimensionDefinition> dimensions,
        IReadOnlyDictionary<XmlExpandedName, XdtHypercube> hypercubes,
        IReadOnlyList<XdtPrimaryItemRule> primaryItemRules)
    {
        Dimensions = dimensions ?? throw new ArgumentNullException(nameof(dimensions));
        Hypercubes = hypercubes ?? throw new ArgumentNullException(nameof(hypercubes));
        PrimaryItemRules = primaryItemRules ?? throw new ArgumentNullException(nameof(primaryItemRules));
    }

    /// <summary>Constructs an <see cref="XdtSchema"/> from definition linkbases inside a loaded <see cref="XbrlDts"/>.</summary>
    public static XdtSchema FromDts(XbrlDts dts, XbrlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(dts);
        XbrlLimits effectiveLimits = limits is null ? XbrlLimits.Default.CloneValidated() : limits.CloneValidated();

        var dims = new Dictionary<XmlExpandedName, XdtDimensionDefinition>();
        var allowedMap = new Dictionary<XmlExpandedName, HashSet<XmlExpandedName>>();
        var defaultMap = new Dictionary<XmlExpandedName, XmlExpandedName>();
        var domainToDim = new Dictionary<XmlExpandedName, List<XmlExpandedName>>();
        var domainChildren = new Dictionary<XmlExpandedName, List<XmlExpandedName>>();
        var hcDims = new Dictionary<XmlExpandedName, HashSet<XmlExpandedName>>();
        var rawPrimaryRules = new List<(XmlExpandedName Concept, bool IsAll, string ContextElement, bool Closed, XmlExpandedName HypercubeName)>();

        foreach ((string uri, byte[] bytes) in dts.LinkbasePayloads)
        {
            using XmlDocument doc = XbrlGuards.ParseDocumentStrict(bytes, effectiveLimits, uri);
            foreach (XmlElementView ext in doc.RootElement.EnumerateElements("definitionLink", XbrlNamespaces.Link))
            {
                var labelToName = new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal);
                foreach (XmlElementView loc in ext.EnumerateElements("loc", XbrlNamespaces.Link))
                {
                    string? label = loc.GetAttribute("label", XbrlNamespaces.XLink);
                    string? href = loc.GetAttribute("href", XbrlNamespaces.XLink);
                    if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(href))
                        continue;

                    int hash = href.IndexOf('#', StringComparison.Ordinal);
                    string fragment = hash >= 0 ? href[(hash + 1)..] : href;
                    // Match concept by local fragment id or prefix_local fallback.
                    XmlExpandedName matched = ResolveConceptFragment(dts, fragment);
                    labelToName[label] = matched;
                }

                // Resolve arc overrides within this definitionLink via XLinkGraph semantics (priority + prohibition).
                var effectiveArcs = new Dictionary<(string From, string To, string ArcRole), (int Priority, int Order, bool Prohibited, string? ContextElement, bool Closed)>();
                int ord = 0;
                foreach (XmlElementView arc in ext.EnumerateElements("definitionArc", XbrlNamespaces.Link))
                {
                    string? from = arc.GetAttribute("from", XbrlNamespaces.XLink);
                    string? to = arc.GetAttribute("to", XbrlNamespaces.XLink);
                    string? arcrole = arc.GetAttribute("arcrole", XbrlNamespaces.XLink);
                    if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || string.IsNullOrEmpty(arcrole))
                        continue;

                    int prio = 0;
                    string? prioAttr = arc.GetAttribute("priority");
                    if (!string.IsNullOrEmpty(prioAttr) && int.TryParse(prioAttr, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int p))
                        prio = p;
                    bool prohibited = string.Equals(arc.GetAttribute("use"), "prohibited", StringComparison.Ordinal);
                    string ctxElem = arc.GetAttribute("contextElement", XbrlNamespaces.Xbrldt) ?? "segment";
                    bool closed = string.Equals(arc.GetAttribute("closed", XbrlNamespaces.Xbrldt), "true", StringComparison.Ordinal);

                    var key = (from, to, arcrole);
                    int myOrd = ord++;
                    if (!effectiveArcs.TryGetValue(key, out var existing) || prio > existing.Priority || (prio == existing.Priority && myOrd >= existing.Order))
                        effectiveArcs[key] = (prio, myOrd, prohibited, ctxElem, closed);
                }

                foreach (var kv in effectiveArcs)
                {
                    if (kv.Value.Prohibited) continue;
                    if (!labelToName.TryGetValue(kv.Key.From, out XmlExpandedName? fromName) ||
                        !labelToName.TryGetValue(kv.Key.To, out XmlExpandedName? toName))
                    {
                        continue;
                    }

                    switch (kv.Key.ArcRole)
                    {
                        case XbrlNamespaces.ArcRoleHypercubeDimension:
                            if (!hcDims.TryGetValue(fromName, out HashSet<XmlExpandedName>? set))
                            {
                                set = [];
                                hcDims[fromName] = set;
                            }
                            set.Add(toName);
                            dims.TryAdd(toName, new XdtDimensionDefinition(toName, IsTyped: false));
                            break;
                        case XbrlNamespaces.ArcRoleAll:
                            rawPrimaryRules.Add((fromName, true, kv.Value.ContextElement ?? "segment", kv.Value.Closed, toName));
                            break;
                        case XbrlNamespaces.ArcRoleNotAll:
                            rawPrimaryRules.Add((fromName, false, kv.Value.ContextElement ?? "segment", kv.Value.Closed, toName));
                            break;
                        case XbrlNamespaces.ArcRoleDimensionDomain:
                            if (!allowedMap.TryGetValue(fromName, out HashSet<XmlExpandedName>? mems))
                            {
                                mems = [];
                                allowedMap[fromName] = mems;
                            }
                            mems.Add(toName);
                            if (!domainToDim.TryGetValue(toName, out List<XmlExpandedName>? dimList))
                            {
                                dimList = [];
                                domainToDim[toName] = dimList;
                            }
                            dimList.Add(fromName);
                            break;
                        case XbrlNamespaces.ArcRoleDomainMember:
                            if (!domainChildren.TryGetValue(fromName, out List<XmlExpandedName>? ch))
                            {
                                ch = [];
                                domainChildren[fromName] = ch;
                            }
                            ch.Add(toName);
                            break;
                        case XbrlNamespaces.ArcRoleDimensionDefault:
                            defaultMap[fromName] = toName;
                            break;
                    }
                }
            }
        }

        // Expand domain-member hierarchies transitively with cycle guard.
        foreach (KeyValuePair<XmlExpandedName, List<XmlExpandedName>> kv in domainToDim)
        {
            var stack = new Stack<XmlExpandedName>();
            var visited = new HashSet<XmlExpandedName>();
            stack.Push(kv.Key);
            while (stack.Count > 0)
            {
                XmlExpandedName curr = stack.Pop();
                if (!visited.Add(curr)) continue;
                foreach (XmlExpandedName dimName in kv.Value)
                    allowedMap[dimName].Add(curr);
                if (domainChildren.TryGetValue(curr, out List<XmlExpandedName>? kids))
                {
                    foreach (XmlExpandedName k in kids)
                        stack.Push(k);
                }
            }
        }

        foreach (KeyValuePair<XmlExpandedName, HashSet<XmlExpandedName>> kv in allowedMap)
        {
            defaultMap.TryGetValue(kv.Key, out XmlExpandedName? defMem);
            dims[kv.Key] = new XdtDimensionDefinition(kv.Key, IsTyped: false, kv.Value, defMem);
        }

        var hypercubes = new Dictionary<XmlExpandedName, XdtHypercube>();
        var primaryRules = new List<XdtPrimaryItemRule>(rawPrimaryRules.Count);
        foreach (var r in rawPrimaryRules)
        {
            IReadOnlyList<XmlExpandedName> dList = hcDims.TryGetValue(r.HypercubeName, out HashSet<XmlExpandedName>? ds) ? ds.ToList() : [];
            var hc = new XdtHypercube(r.HypercubeName, r.Closed, dList);
            hypercubes[r.HypercubeName] = hc;
            primaryRules.Add(new XdtPrimaryItemRule(r.Concept, r.IsAll, r.ContextElement, hc));
        }

        return new XdtSchema(dims, hypercubes, primaryRules);
    }

    private static XmlExpandedName ResolveConceptFragment(XbrlDts dts, string fragment)
    {
        foreach (XmlExpandedName key in dts.Concepts.Keys)
        {
            if (string.Equals(key.Name, fragment, StringComparison.Ordinal) ||
                fragment.EndsWith("_" + key.Name, StringComparison.Ordinal))
            {
                return key;
            }
        }
        int underscore = fragment.IndexOf('_', StringComparison.Ordinal);
        return new XmlExpandedName(underscore >= 0 && underscore + 1 < fragment.Length ? fragment[(underscore + 1)..] : fragment, string.Empty);
    }
}

/// <summary>
/// Validates XBRL instance facts and contexts against XBRL Dimensions 1.0 explicit/typed dimension rules
/// and <c>all</c>/<c>notAll</c> hypercubes.
/// </summary>
public static class XdtDimensionValidator
{
    /// <summary>Validates <paramref name="instance"/> against <paramref name="schema"/>.</summary>
    public static XdtValidationResult Validate(XbrlInstance instance, XdtSchema schema)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(schema);

        var findings = new List<XdtValidationFinding>();

        // 1. Validate every context's individual dimensions (known, non-duplicate, explicit vs typed, domain membership).
        foreach (XbrlContext ctx in instance.Contexts.Values)
        {
            var seenDims = new HashSet<XmlExpandedName>();
            foreach (XbrlDimensionMember member in ctx.AllDimensions)
            {
                if (!seenDims.Add(member.Dimension))
                {
                    findings.Add(new XdtValidationFinding(
                        "STX_XDT_DUP_DIM",
                        ctx.Id,
                        null,
                        member.Dimension,
                        $"Context '{ctx.Id}' specifies dimension '{member.Dimension.Name}' more than once."));
                    continue;
                }

                if (!schema.Dimensions.TryGetValue(member.Dimension, out XdtDimensionDefinition? def))
                {
                    findings.Add(new XdtValidationFinding(
                        "STX_XDT_UNKNOWN_DIM",
                        ctx.Id,
                        null,
                        member.Dimension,
                        $"Context '{ctx.Id}' uses undeclared dimension '{member.Dimension.Name}'."));
                    continue;
                }

                if (def.IsTyped != member.IsTyped)
                {
                    findings.Add(new XdtValidationFinding(
                        "STX_XDT_DIM_KIND_MISMATCH",
                        ctx.Id,
                        null,
                        member.Dimension,
                        def.IsTyped
                            ? $"Dimension '{member.Dimension.Name}' is typed but received an explicit member."
                            : $"Dimension '{member.Dimension.Name}' is explicit but received a typed member."));
                    continue;
                }

                if (!def.IsTyped && member.ExplicitMember is { } explicitMem &&
                    def.AllowedMembers is not null && def.AllowedMembers.Count > 0 &&
                    !def.AllowedMembers.Contains(explicitMem))
                {
                    findings.Add(new XdtValidationFinding(
                        "STX_XDT_INVALID_MEMBER",
                        ctx.Id,
                        null,
                        member.Dimension,
                        $"Explicit member '{explicitMem.Name}' is not allowed for dimension '{member.Dimension.Name}'."));
                }
                else if (def.IsTyped)
                {
                    if (def.TypedDomainElement is { } expectedDom &&
                        (!string.Equals(member.TypedMemberElementName, expectedDom.Name, StringComparison.Ordinal) ||
                         (expectedDom.Namespace.Length > 0 && !string.Equals(member.TypedMemberNamespaceUri, expectedDom.Namespace, StringComparison.Ordinal))))
                    {
                        findings.Add(new XdtValidationFinding(
                            "STX_XDT_TYPED_DOMAIN",
                            ctx.Id,
                            null,
                            member.Dimension,
                            $"Typed dimension '{member.Dimension.Name}' expected domain element '{expectedDom.Name}', got '{member.TypedMemberElementName}'."));
                    }
                    else if (string.IsNullOrEmpty(member.TypedMemberElementName))
                    {
                        findings.Add(new XdtValidationFinding(
                            "STX_XDT_EMPTY_TYPED",
                            ctx.Id,
                            null,
                            member.Dimension,
                            $"Typed dimension '{member.Dimension.Name}' has empty typed member content."));
                    }
                }
            }
        }

        // 2. Validate each fact's context against matching all / notAll hypercubes.
        var rulesByConcept = new Dictionary<XmlExpandedName, List<XdtPrimaryItemRule>>();
        foreach (XdtPrimaryItemRule rule in schema.PrimaryItemRules)
        {
            if (!rulesByConcept.TryGetValue(rule.Concept, out List<XdtPrimaryItemRule>? list))
            {
                list = [];
                rulesByConcept[rule.Concept] = list;
            }
            list.Add(rule);
        }

        foreach (XbrlFact fact in instance.Facts)
        {
            if (fact.ContextRef is null || !instance.Contexts.TryGetValue(fact.ContextRef, out XbrlContext? ctx))
                continue;
            if (!rulesByConcept.TryGetValue(fact.Name, out List<XdtPrimaryItemRule>? rules))
                continue;

            var ctxDimSet = new HashSet<XmlExpandedName>();
            foreach (XbrlDimensionMember d in ctx.AllDimensions)
                ctxDimSet.Add(d.Dimension);

            var allRules = rules.Where(static r => r.IsAll).ToList();
            var notAllRules = rules.Where(static r => !r.IsAll).ToList();

            if (allRules.Count > 0)
            {
                bool matchedAnyAll = false;
                foreach (XdtPrimaryItemRule allRule in allRules)
                {
                    if (MatchesHypercube(allRule.Hypercube, ctxDimSet, schema.Dimensions, out _))
                    {
                        matchedAnyAll = true;
                        break;
                    }
                }

                if (!matchedAnyAll)
                {
                    XdtPrimaryItemRule primary = allRules[0];
                    _ = MatchesHypercube(primary.Hypercube, ctxDimSet, schema.Dimensions, out string reason);
                    findings.Add(new XdtValidationFinding(
                        "STX_XDT_ALL_HYPERCUBE",
                        ctx.Id,
                        fact.Name,
                        null,
                        $"Fact '{fact.Name.Name}' in context '{ctx.Id}' violates 'all' hypercube '{primary.Hypercube.Name.Name}': {reason}"));
                }
            }

            foreach (XdtPrimaryItemRule notAllRule in notAllRules)
            {
                if (MatchesHypercube(notAllRule.Hypercube, ctxDimSet, schema.Dimensions, out _))
                {
                    findings.Add(new XdtValidationFinding(
                        "STX_XDT_NOT_ALL_HYPERCUBE",
                        ctx.Id,
                        fact.Name,
                        null,
                        $"Fact '{fact.Name.Name}' in context '{ctx.Id}' is excluded by 'notAll' hypercube '{notAllRule.Hypercube.Name.Name}'."));
                }
            }
        }

        return new XdtValidationResult(findings.Count == 0, findings);
    }

    private static bool MatchesHypercube(
        XdtHypercube hypercube,
        HashSet<XmlExpandedName> contextDims,
        IReadOnlyDictionary<XmlExpandedName, XdtDimensionDefinition> definitions,
        out string reason)
    {
        reason = string.Empty;
        var hcDimSet = new HashSet<XmlExpandedName>(hypercube.Dimensions);

        if (hypercube.Closed)
        {
            foreach (XmlExpandedName present in contextDims)
            {
                if (!hcDimSet.Contains(present))
                {
                    reason = $"Unexpected dimension '{present.Name}' in closed hypercube.";
                    return false;
                }
            }
        }

        foreach (XmlExpandedName required in hypercube.Dimensions)
        {
            if (contextDims.Contains(required))
                continue;
            if (definitions.TryGetValue(required, out XdtDimensionDefinition? def) && def.DefaultMember is not null)
                continue;
            reason = $"Missing required dimension '{required.Name}'.";
            return false;
        }

        return true;
    }
}
