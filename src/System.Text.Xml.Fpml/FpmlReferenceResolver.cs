using System.Globalization;
using System.Text.Xml.Dom;
using System.Text.Xml.Linking;

namespace System.Text.Xml.Fpml;

/// <summary>Summarizes the verified internal <c>id</c>/<c>href</c> graph of an FpML message.</summary>
public sealed record FpmlReferenceValidationResult(
    int IdCount,
    int ReferenceCount,
    int MaxDepthReached,
    int ExpandedTraversals);

/// <summary>
/// Bounded internal <c>id</c>/<c>href</c> resolver for FpML documents built on <see cref="XmlFragmentResolver"/>.
/// Rejects duplicate IDs, external/SSRF <c>href</c> targets, dangling fragments, cycles, excessive depth,
/// and adversarial diamond-DAG expansion.
/// </summary>
public sealed class FpmlReferenceGraph
{
    private readonly XmlFragmentResolver _fragmentResolver;
    private readonly FpmlReferenceValidationResult _validationSummary;

    /// <summary>Gets the number of unique element IDs indexed.</summary>
    public int IdCount => _fragmentResolver.IndexedIdCount;

    /// <summary>Gets the verified graph summary computed when this graph was constructed.</summary>
    public FpmlReferenceValidationResult Summary => _validationSummary;

    private FpmlReferenceGraph(XmlFragmentResolver fragmentResolver, FpmlReferenceValidationResult summary)
    {
        _fragmentResolver = fragmentResolver;
        _validationSummary = summary;
    }

    /// <summary>Indexes and validates every <c>id</c> and <c>href</c> reference in <paramref name="document"/>.</summary>
    public static FpmlReferenceGraph Build(XmlDocument document, FpmlLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        FpmlLimits effectiveLimits = limits is null ? FpmlLimits.Default.CloneValidated() : limits.CloneValidated();

        int maxGraphNodes = (int)Math.Min(int.MaxValue, Math.Max((long)effectiveLimits.MaxReferences * 8L, 2_000_000L));
        var linkOptions = new XmlLinkOptions
        {
            RejectDuplicateIds = true,
            AllowExternalLinks = false,
            MaxGraphNodes = maxGraphNodes,
            MaxLinkDepth = effectiveLimits.MaxReferenceDepth,
            MaxExpandedLinks = effectiveLimits.MaxExpandedReferences,
            CustomIdAttributes = [new XmlExpandedName("id", string.Empty)],
        };

        XmlFragmentResolver fragmentResolver;
        try
        {
            fragmentResolver = XmlFragmentResolver.BuildIdIndex(document, linkOptions);
        }
        catch (XmlLinkingException ex) when (ex.FailureKind == XmlLinkingFailureKind.DuplicateId)
        {
            throw new FpmlException(FpmlFailureKind.DuplicateId, "STX_FPML_DUP_ID", ex.Message, ex);
        }
        catch (XmlLinkingException ex)
        {
            throw new FpmlException(FpmlFailureKind.LimitExceeded, "STX_FPML_LINK_LIMIT", ex.Message, ex);
        }

        // Build directed dependency graph from nearest enclosing id-bearing element -> target id of href.
        var adjacency = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        int refCount = 0;

        foreach (XmlElementView elem in document.RootElement.EnumerateDescendants(includeSelf: true))
        {
            string? href = elem.GetAttribute("href");
            if (href is null)
                continue;

            refCount++;
            if (refCount > effectiveLimits.MaxReferences)
                throw new FpmlException(FpmlFailureKind.LimitExceeded, "STX_FPML_MAX_REFS", string.Create(CultureInfo.InvariantCulture, $"Exceeded MaxReferences ({effectiveLimits.MaxReferences})."));

            if (!FpmlGuards.IsSafeFragmentHref(href))
            {
                throw new FpmlException(
                    FpmlFailureKind.ExternalReferenceProhibited,
                    "STX_FPML_EXTERNAL_HREF",
                    $"External or invalid href '{href}' is prohibited in FpML documents (only internal '#id' fragments are allowed).");
            }

            string targetId = href[1..];
            if (!fragmentResolver.TryGetById(targetId, out _))
            {
                throw new FpmlException(
                    FpmlFailureKind.UnresolvedReference,
                    "STX_FPML_UNRESOLVED_HREF",
                    $"FpML href '{href}' does not match any indexed id attribute.");
            }

            // Find the nearest ancestor (including self) with an id attribute to form directed reference edges.
            string? sourceId = FindNearestId(elem);
            if (sourceId is not null)
            {
                if (!adjacency.TryGetValue(sourceId, out List<string>? targets))
                {
                    targets = [];
                    adjacency[sourceId] = targets;
                }
                targets.Add(targetId);
            }
        }

        // Run bounded iterative DFS for cycle detection, max depth, and diamond-DAG expansion caps.
        int maxDepthReached = 0;
        int expanded = 0;
        var activePath = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(string NodeId, int Depth, bool IsExit)>();

        foreach (string startId in adjacency.Keys)
        {
            activePath.Clear();
            stack.Clear();
            stack.Push((startId, 0, false));

            while (stack.Count > 0)
            {
                (string curr, int depth, bool isExit) = stack.Pop();
                if (isExit)
                {
                    activePath.Remove(curr);
                    continue;
                }

                if (!activePath.Add(curr))
                {
                    throw new FpmlException(
                        FpmlFailureKind.ReferenceCycle,
                        "STX_FPML_REF_CYCLE",
                        $"Cycle detected in FpML id/href reference graph at id '{curr}'.");
                }

                if (depth > maxDepthReached)
                    maxDepthReached = depth;

                if (depth > effectiveLimits.MaxReferenceDepth)
                {
                    throw new FpmlException(
                        FpmlFailureKind.ReferenceDepthExceeded,
                        "STX_FPML_REF_DEPTH",
                        string.Create(CultureInfo.InvariantCulture, $"FpML reference traversal exceeded MaxReferenceDepth ({effectiveLimits.MaxReferenceDepth})."));
                }

                stack.Push((curr, depth, true));
                if (adjacency.TryGetValue(curr, out List<string>? targets))
                {
                    for (int i = targets.Count - 1; i >= 0; i--)
                    {
                        string target = targets[i];
                        if (activePath.Contains(target))
                        {
                            throw new FpmlException(
                                FpmlFailureKind.ReferenceCycle,
                                "STX_FPML_REF_CYCLE",
                                $"Cycle detected in FpML id/href reference graph: '{curr}' -> '{target}'.");
                        }

                        int nextDepth = depth + 1;
                        if (nextDepth > maxDepthReached)
                            maxDepthReached = nextDepth;
                        if (nextDepth > effectiveLimits.MaxReferenceDepth)
                        {
                            throw new FpmlException(
                                FpmlFailureKind.ReferenceDepthExceeded,
                                "STX_FPML_REF_DEPTH",
                                string.Create(CultureInfo.InvariantCulture, $"FpML reference traversal exceeded MaxReferenceDepth ({effectiveLimits.MaxReferenceDepth})."));
                        }

                        // Only count non-leaf nodes (targets that themselves have outgoing references)
                        // toward diamond-DAG expansion caps so large shared-party non-diamond portfolios
                        // (e.g., 10,000 trades referencing #p1/#p2) pass cleanly while exponential diamonds fail closed.
                        if (!adjacency.ContainsKey(target))
                            continue;

                        expanded++;
                        if (expanded > effectiveLimits.MaxExpandedReferences)
                        {
                            throw new FpmlException(
                                FpmlFailureKind.DiamondDagLimitExceeded,
                                "STX_FPML_DIAMOND_LIMIT",
                                string.Create(CultureInfo.InvariantCulture, $"FpML reference traversal exceeded MaxExpandedReferences ({effectiveLimits.MaxExpandedReferences})."));
                        }

                        stack.Push((target, depth + 1, false));
                    }
                }
            }
        }

        var summary = new FpmlReferenceValidationResult(fragmentResolver.IndexedIdCount, refCount, maxDepthReached, expanded);
        return new FpmlReferenceGraph(fragmentResolver, summary);
    }

    /// <summary>Resolves an internal <c>#id</c> fragment to its target <see cref="XmlElementView"/>.</summary>
    public XmlElementView Resolve(string href)
    {
        ArgumentNullException.ThrowIfNull(href);
        if (!FpmlGuards.IsSafeFragmentHref(href))
        {
            throw new FpmlException(
                FpmlFailureKind.ExternalReferenceProhibited,
                "STX_FPML_EXTERNAL_HREF",
                $"External or invalid href '{href}' is prohibited.");
        }

        if (!_fragmentResolver.TryGetById(href[1..], out XmlElementView element))
        {
            throw new FpmlException(
                FpmlFailureKind.UnresolvedReference,
                "STX_FPML_UNRESOLVED_HREF",
                $"FpML href '{href}' did not match any indexed id.");
        }

        return element;
    }

    /// <summary>Attempts to resolve an internal <c>#id</c> fragment.</summary>
    public bool TryResolve(string href, out XmlElementView element)
    {
        element = default;
        if (!FpmlGuards.IsSafeFragmentHref(href))
            return false;
        return _fragmentResolver.TryGetById(href[1..], out element);
    }

    private static string? FindNearestId(XmlElementView element)
    {
        XmlElementView? current = element;
        while (current is { } el)
        {
            string? id = el.GetAttribute("id") ?? el.GetXmlId();
            if (!string.IsNullOrEmpty(id))
                return id;
            current = el.Parent;
        }
        return null;
    }
}
