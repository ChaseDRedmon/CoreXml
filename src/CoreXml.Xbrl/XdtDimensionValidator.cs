using System.Collections.Frozen;
using System.Runtime.InteropServices;
using CoreXml.Dom;
using CoreXml.Linking;

namespace CoreXml.Xbrl;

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

    /// <summary>Constructs an <see cref="XdtSchema"/> from effective cross-linkbase definition arcs inside a loaded <see cref="XbrlDts"/>.</summary>
    public static XdtSchema FromDts(XbrlDts dts, XbrlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(dts);
        _ = limits?.CloneValidated();

        var dims = new Dictionary<XmlExpandedName, XdtDimensionDefinition>();
        var allowedMap = new Dictionary<XmlExpandedName, HashSet<XmlExpandedName>>();
        var defaultMap = new Dictionary<XmlExpandedName, XmlExpandedName>();
        var domainToDim = new Dictionary<XmlExpandedName, List<XmlExpandedName>>();
        var domainChildren = new Dictionary<XmlExpandedName, List<XmlExpandedName>>();
        var hcDims = new Dictionary<XmlExpandedName, HashSet<XmlExpandedName>>();
        var rawPrimaryRules = new List<(XmlExpandedName Concept, bool IsAll, string ContextElement, bool Closed, XmlExpandedName HypercubeName)>();

        // Index concept schema IDs and pre-register any typed dimensions declared via xbrldt:typedDomainRef.
        var conceptById = new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal);
        foreach (XbrlConceptInfo info in dts.Concepts.Values)
        {
            if (!string.IsNullOrEmpty(info.SchemaId))
                conceptById.TryAdd(info.SchemaId, info.Name);
        }

        foreach (XbrlConceptInfo info in dts.Concepts.Values)
        {
            if (!string.IsNullOrEmpty(info.TypedDomainRef))
            {
                XmlExpandedName domainElem = ResolveConceptHref(dts, conceptById, info.TypedDomainRef);
                dims[info.Name] = new XdtDimensionDefinition(info.Name, IsTyped: true, TypedDomainElement: domainElem);
            }
        }

        // Consume dts.EffectiveDefinitionArcs directly so cross-linkbase priority overrides and use="prohibited" apply.
        IReadOnlyList<XbrlResolvedDefinitionArc> effectiveArcs = dts.EffectiveDefinitionArcs;
        for (int i = 0; i < effectiveArcs.Count; i++)
        {
            XbrlResolvedDefinitionArc entry = effectiveArcs[i];
            XmlExpandedName fromName = ResolveConceptHref(dts, conceptById, entry.FromHref);
            XmlExpandedName toName = ResolveConceptHref(dts, conceptById, entry.ToHref);

            switch (entry.ArcRole)
            {
                case XbrlNamespaces.ArcRoleHypercubeDimension:
                    if (!hcDims.TryGetValue(fromName, out HashSet<XmlExpandedName>? set))
                    {
                        set = [];
                        hcDims[fromName] = set;
                    }
                    set.Add(toName);
                    if (!dims.ContainsKey(toName))
                    {
                        XbrlConceptInfo? dimInfo = dts.GetConcept(toName);
                        bool isTyped = !string.IsNullOrEmpty(dimInfo?.TypedDomainRef);
                        XmlExpandedName? typedDom = isTyped ? ResolveConceptHref(dts, conceptById, dimInfo!.TypedDomainRef!) : null;
                        dims[toName] = new XdtDimensionDefinition(toName, IsTyped: isTyped, TypedDomainElement: typedDom);
                    }
                    break;
                case XbrlNamespaces.ArcRoleAll:
                    rawPrimaryRules.Add((fromName, true, entry.ContextElement ?? "segment", entry.Closed, toName));
                    break;
                case XbrlNamespaces.ArcRoleNotAll:
                    rawPrimaryRules.Add((fromName, false, entry.ContextElement ?? "segment", entry.Closed, toName));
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

        // Expand domain-member hierarchies transitively with cycle guard (only across effective non-prohibited arcs).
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

        // Apply allowed members and defaults across ALL dimensions (including dimensions without dimension-domain arcs).
        foreach (KeyValuePair<XmlExpandedName, HashSet<XmlExpandedName>> kv in allowedMap)
        {
            if (dims.TryGetValue(kv.Key, out XdtDimensionDefinition? existing))
                dims[kv.Key] = existing with { AllowedMembers = kv.Value };
            else
                dims[kv.Key] = new XdtDimensionDefinition(kv.Key, IsTyped: false, AllowedMembers: kv.Value);
        }

        foreach (KeyValuePair<XmlExpandedName, XmlExpandedName> kv in defaultMap)
        {
            if (dims.TryGetValue(kv.Key, out XdtDimensionDefinition? existing))
                dims[kv.Key] = existing with { DefaultMember = kv.Value };
            else
                dims[kv.Key] = new XdtDimensionDefinition(kv.Key, IsTyped: false, DefaultMember: kv.Value);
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

    private static XmlExpandedName ResolveConceptHref(XbrlDts dts, Dictionary<string, XmlExpandedName> conceptById, string href)
    {
        int hash = href.IndexOf('#', StringComparison.Ordinal);
        string fragment = hash >= 0 ? href[(hash + 1)..] : href;
        if (conceptById.TryGetValue(fragment, out XmlExpandedName? exactById))
            return exactById;
        return ResolveConceptFragment(dts, fragment);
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
    private static readonly FrozenSet<XmlExpandedName> EmptyDimensionSet = FrozenSet<XmlExpandedName>.Empty;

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
                        "CXML_XDT_DUP_DIM",
                        ctx.Id,
                        null,
                        member.Dimension,
                        $"Context '{ctx.Id}' specifies dimension '{member.Dimension.Name}' more than once."));
                    continue;
                }

                if (!schema.Dimensions.TryGetValue(member.Dimension, out XdtDimensionDefinition? def))
                {
                    findings.Add(new XdtValidationFinding(
                        "CXML_XDT_UNKNOWN_DIM",
                        ctx.Id,
                        null,
                        member.Dimension,
                        $"Context '{ctx.Id}' uses undeclared dimension '{member.Dimension.Name}'."));
                    continue;
                }

                if (def.IsTyped != member.IsTyped)
                {
                    findings.Add(new XdtValidationFinding(
                        "CXML_XDT_DIM_KIND_MISMATCH",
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
                        "CXML_XDT_INVALID_MEMBER",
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
                            "CXML_XDT_TYPED_DOMAIN",
                            ctx.Id,
                            null,
                            member.Dimension,
                            $"Typed dimension '{member.Dimension.Name}' expected domain element '{expectedDom.Name}', got '{member.TypedMemberElementName}'."));
                    }
                    else if (string.IsNullOrEmpty(member.TypedMemberElementName))
                    {
                        findings.Add(new XdtValidationFinding(
                            "CXML_XDT_EMPTY_TYPED",
                            ctx.Id,
                            null,
                            member.Dimension,
                            $"Typed dimension '{member.Dimension.Name}' has empty typed member content."));
                    }
                }
            }
        }

        // 2. Validate each fact's context against matching all / notAll hypercubes.
        var rulesByConcept = new Dictionary<XmlExpandedName, (List<XdtPrimaryItemRule>? All, List<XdtPrimaryItemRule>? NotAll)>();
        foreach (XdtPrimaryItemRule rule in schema.PrimaryItemRules)
        {
            ref (List<XdtPrimaryItemRule>? All, List<XdtPrimaryItemRule>? NotAll) bucket =
                ref CollectionsMarshal.GetValueRefOrAddDefault(rulesByConcept, rule.Concept, out _);
            if (rule.IsAll)
                (bucket.All ??= []).Add(rule);
            else
                (bucket.NotAll ??= []).Add(rule);
        }

        var contextDimCache = new Dictionary<string, (IReadOnlySet<XmlExpandedName> Segment, IReadOnlySet<XmlExpandedName> Scenario)>(StringComparer.Ordinal);
        var hypercubeDimCache = new Dictionary<XdtHypercube, IReadOnlySet<XmlExpandedName>>(ReferenceEqualityComparer.Instance);

        foreach (XbrlFact fact in instance.Facts)
        {
            if (fact.ContextRef is null || !instance.Contexts.TryGetValue(fact.ContextRef, out XbrlContext? ctx))
                continue;
            if (!rulesByConcept.TryGetValue(fact.Name, out (List<XdtPrimaryItemRule>? All, List<XdtPrimaryItemRule>? NotAll) conceptRules))
                continue;

            ref (IReadOnlySet<XmlExpandedName> Segment, IReadOnlySet<XmlExpandedName> Scenario) dims =
                ref CollectionsMarshal.GetValueRefOrAddDefault(contextDimCache, ctx.Id, out bool dimsCached);
            if (!dimsCached)
            {
                IReadOnlySet<XmlExpandedName> segDims = EmptyDimensionSet;
                if (ctx.Entity.SegmentDimensions.Count > 0)
                {
                    var segSet = new HashSet<XmlExpandedName>(ctx.Entity.SegmentDimensions.Count);
                    foreach (XbrlDimensionMember d in ctx.Entity.SegmentDimensions)
                        segSet.Add(d.Dimension);
                    segDims = segSet;
                }

                IReadOnlySet<XmlExpandedName> scenDims = EmptyDimensionSet;
                if (ctx.ScenarioDimensions.Count > 0)
                {
                    var scenSet = new HashSet<XmlExpandedName>(ctx.ScenarioDimensions.Count);
                    foreach (XbrlDimensionMember d in ctx.ScenarioDimensions)
                        scenSet.Add(d.Dimension);
                    scenDims = scenSet;
                }

                dims = (segDims, scenDims);
            }

            if (conceptRules.All is { Count: > 0 } allRules)
            {
                bool matchedAnyAll = false;
                foreach (XdtPrimaryItemRule allRule in allRules)
                {
                    IReadOnlySet<XmlExpandedName> hcDimSet = GetOrBuildHypercubeDimensions(hypercubeDimCache, allRule.Hypercube);
                    if (MatchesHypercube(allRule, dims.Segment, dims.Scenario, hcDimSet, schema.Dimensions, out _))
                    {
                        matchedAnyAll = true;
                        break;
                    }
                }

                if (!matchedAnyAll)
                {
                    XdtPrimaryItemRule primary = allRules[0];
                    IReadOnlySet<XmlExpandedName> primaryHcDims = GetOrBuildHypercubeDimensions(hypercubeDimCache, primary.Hypercube);
                    _ = MatchesHypercube(primary, dims.Segment, dims.Scenario, primaryHcDims, schema.Dimensions, out string reason);
                    findings.Add(new XdtValidationFinding(
                        "CXML_XDT_ALL_HYPERCUBE",
                        ctx.Id,
                        fact.Name,
                        null,
                        $"Fact '{fact.Name.Name}' in context '{ctx.Id}' violates 'all' hypercube '{primary.Hypercube.Name.Name}': {reason}"));
                }
            }

            if (conceptRules.NotAll is { Count: > 0 } notAllRules)
            {
                foreach (XdtPrimaryItemRule notAllRule in notAllRules)
                {
                    IReadOnlySet<XmlExpandedName> hcDimSet = GetOrBuildHypercubeDimensions(hypercubeDimCache, notAllRule.Hypercube);
                    if (MatchesHypercube(notAllRule, dims.Segment, dims.Scenario, hcDimSet, schema.Dimensions, out _))
                    {
                        findings.Add(new XdtValidationFinding(
                            "CXML_XDT_NOT_ALL_HYPERCUBE",
                            ctx.Id,
                            fact.Name,
                            null,
                            $"Fact '{fact.Name.Name}' in context '{ctx.Id}' is excluded by 'notAll' hypercube '{notAllRule.Hypercube.Name.Name}'."));
                    }
                }
            }
        }

        return new XdtValidationResult(findings.Count == 0, findings);
    }

    private static IReadOnlySet<XmlExpandedName> GetOrBuildHypercubeDimensions(
        Dictionary<XdtHypercube, IReadOnlySet<XmlExpandedName>> cache,
        XdtHypercube hypercube)
    {
        if (hypercube.Dimensions.Count == 0)
            return EmptyDimensionSet;
        ref IReadOnlySet<XmlExpandedName>? cached = ref CollectionsMarshal.GetValueRefOrAddDefault(cache, hypercube, out bool exists);
        if (!exists)
            cached = new HashSet<XmlExpandedName>(hypercube.Dimensions);
        return cached!;
    }

    private static bool MatchesHypercube(
        XdtPrimaryItemRule rule,
        IReadOnlySet<XmlExpandedName> segmentDims,
        IReadOnlySet<XmlExpandedName> scenarioDims,
        IReadOnlySet<XmlExpandedName> hcDimSet,
        IReadOnlyDictionary<XmlExpandedName, XdtDimensionDefinition> definitions,
        out string reason)
    {
        reason = string.Empty;
        bool isScenario = string.Equals(rule.ContextElement, "scenario", StringComparison.Ordinal);
        IReadOnlySet<XmlExpandedName> targetDims = isScenario ? scenarioDims : segmentDims;
        IReadOnlySet<XmlExpandedName> otherDims = isScenario ? segmentDims : scenarioDims;
        XdtHypercube hypercube = rule.Hypercube;

        foreach (XmlExpandedName wrongContainerDim in otherDims)
        {
            if (hcDimSet.Contains(wrongContainerDim))
            {
                reason = $"Dimension '{wrongContainerDim.Name}' must appear in '{rule.ContextElement}', not '{(isScenario ? "segment" : "scenario")}'.";
                return false;
            }
        }

        if (hypercube.Closed)
        {
            foreach (XmlExpandedName present in targetDims)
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
            if (targetDims.Contains(required))
                continue;
            if (definitions.TryGetValue(required, out XdtDimensionDefinition? def) && def.DefaultMember is not null)
                continue;
            reason = $"Missing required dimension '{required.Name}' in '{rule.ContextElement}'.";
            return false;
        }

        return true;
    }
}
