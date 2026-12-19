using System.Globalization;

namespace System.Text.Xml.Svg.Sanitizer;

/// <summary>
/// Tracks element <c>id</c> definitions, structural containment edges, and <c>&lt;use&gt;</c> reference edges
/// to defeat duplicate-<c>id</c> clobbering, cycles, and exponential DAG expansion bombs fail-closed.
/// </summary>
internal sealed class SvgUseGraphValidator
{
    private const string RootScopeId = "";
    private const string DefsScopeId = "\0defs";

    private readonly struct GraphEdge(string targetId, bool isUseEdge, int count)
    {
        public string TargetId { get; } = targetId;
        public bool IsUseEdge { get; } = isUseEdge;
        public int Count { get; } = count;
    }

    private readonly HashSet<string> _seenIds = new(StringComparer.Ordinal);
    private readonly Stack<string> _scopeStack = new();
    private Dictionary<string, List<GraphEdge>>? _edges;
    private bool _hasAnyUseEdge;

    public SvgUseGraphValidator()
    {
        _scopeStack.Push(RootScopeId);
    }

    public void RegisterIdAndPushScope(string? id, bool isDefsElement = false)
    {
        if (string.IsNullOrEmpty(id))
        {
            _scopeStack.Push(isDefsElement ? DefsScopeId : _scopeStack.Peek());
            return;
        }

        if (!_seenIds.Add(id))
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.DuplicateId,
                $"Duplicate element id '{id}' is not allowed.");
        }

        if (!isDefsElement)
        {
            string parentScope = _scopeStack.Peek();
            if (!string.Equals(parentScope, DefsScopeId, StringComparison.Ordinal))
                AddEdge(parentScope, id, isUseEdge: false);
        }
        _scopeStack.Push(id);
    }

    public void PopScope()
    {
        if (_scopeStack.Count > 1)
            _scopeStack.Pop();
    }

    public void RegisterUseReference(string targetId)
    {
        if (string.IsNullOrEmpty(targetId))
            return;

        _hasAnyUseEdge = true;
        string currentScope = _scopeStack.Peek();
        AddEdge(currentScope, targetId, isUseEdge: true);
    }

    private void AddEdge(string fromId, string toId, bool isUseEdge)
    {
        _edges ??= new Dictionary<string, List<GraphEdge>>(StringComparer.Ordinal);
        if (!_edges.TryGetValue(fromId, out List<GraphEdge>? list))
        {
            list = new List<GraphEdge>(4);
            _edges[fromId] = list;
        }

        // Coalesce repeated identical edges to keep graph memory bounded on large SVGs.
        for (int i = 0; i < list.Count; i++)
        {
            GraphEdge existing = list[i];
            if (existing.IsUseEdge == isUseEdge && string.Equals(existing.TargetId, toId, StringComparison.Ordinal))
            {
                list[i] = new GraphEdge(existing.TargetId, existing.IsUseEdge, existing.Count + 1);
                return;
            }
        }

        list.Add(new GraphEdge(toId, isUseEdge, 1));
    }

    public void Validate(
        int maxUseDepth,
        int maxExpandedUseInstances,
        out int expandedUseInstanceCount,
        out int maxObservedUseDepth)
    {
        expandedUseInstanceCount = 0;
        maxObservedUseDepth = 0;

        if (!_hasAnyUseEdge || _edges is null)
            return;

        // 0 = unvisited, 1 = visiting (on active stack), 2 = visited
        var state = new Dictionary<string, byte>(StringComparer.Ordinal);
        var memoDepth = new Dictionary<string, int>(StringComparer.Ordinal);
        var memoExpansion = new Dictionary<string, long>(StringComparer.Ordinal);

        // First validate from root scope so reported counts represent document expansion,
        // then check every other node so unreferenced bombs/cycles inside <defs> also fail closed.
        EvaluateNode(RootScopeId, maxUseDepth, maxExpandedUseInstances, state, memoDepth, memoExpansion,
            out int rootDepth, out long rootExpansion);
        maxObservedUseDepth = rootDepth;
        expandedUseInstanceCount = rootExpansion > int.MaxValue ? int.MaxValue : (int)rootExpansion;

        foreach (string node in _edges.Keys)
        {
            if (state.TryGetValue(node, out byte s) && s == 2)
                continue;

            EvaluateNode(node, maxUseDepth, maxExpandedUseInstances, state, memoDepth, memoExpansion,
                out int nodeDepth, out _);
            if (nodeDepth > maxObservedUseDepth)
                maxObservedUseDepth = nodeDepth;
        }
    }

    private void EvaluateNode(
        string nodeId,
        int maxUseDepth,
        int maxExpandedUseInstances,
        Dictionary<string, byte> state,
        Dictionary<string, int> memoDepth,
        Dictionary<string, long> memoExpansion,
        out int depth,
        out long expansion)
    {
        if (state.TryGetValue(nodeId, out byte existingState))
        {
            if (existingState == 1)
            {
                throw new SvgSanitizationException(
                    SvgSanitizationFailureKind.UseCycleDetected,
                    $"Cyclic <use> reference detected involving id '{nodeId}'.");
            }

            depth = memoDepth[nodeId];
            expansion = memoExpansion[nodeId];
            return;
        }

        state[nodeId] = 1;
        int bestDepth = 0;
        long totalExpansion = 0;
        long limit = maxExpandedUseInstances;

        if (_edges is not null && _edges.TryGetValue(nodeId, out List<GraphEdge>? list))
        {
            for (int i = 0; i < list.Count; i++)
            {
                GraphEdge edge = list[i];
                EvaluateNode(edge.TargetId, maxUseDepth, maxExpandedUseInstances, state, memoDepth, memoExpansion,
                    out int targetDepth, out long targetExpansion);

                int candidateDepth = edge.IsUseEdge ? checked(targetDepth + 1) : targetDepth;
                if (candidateDepth > bestDepth)
                    bestDepth = candidateDepth;

                if (bestDepth > maxUseDepth)
                {
                    throw new SvgSanitizationException(
                        SvgSanitizationFailureKind.UseExpansionLimitExceeded,
                        string.Create(CultureInfo.InvariantCulture,
                            $"<use> reference depth {bestDepth} exceeds maximum allowed depth {maxUseDepth}."));
                }

                long contribution;
                if (edge.IsUseEdge)
                {
                    // Saturating multiply to avoid overflow on adversarial DAG bombs.
                    long perInstance = targetExpansion == long.MaxValue ? long.MaxValue : targetExpansion + 1;
                    contribution = SaturatingMultiply(edge.Count, perInstance, limit + 1);
                }
                else
                {
                    contribution = targetExpansion;
                }

                totalExpansion = SaturatingAdd(totalExpansion, contribution, limit + 1);
                if (totalExpansion > limit)
                {
                    throw new SvgSanitizationException(
                        SvgSanitizationFailureKind.UseExpansionLimitExceeded,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Expanded <use> instance count exceeds maximum allowed limit {maxExpandedUseInstances}."));
                }
            }
        }

        state[nodeId] = 2;
        memoDepth[nodeId] = bestDepth;
        memoExpansion[nodeId] = totalExpansion;
        depth = bestDepth;
        expansion = totalExpansion;
    }

    private static long SaturatingAdd(long a, long b, long cap)
    {
        if (a >= cap || b >= cap)
            return cap;
        long sum = a + b;
        return sum > cap ? cap : sum;
    }

    private static long SaturatingMultiply(long count, long perInstance, long cap)
    {
        if (count <= 0 || perInstance <= 0)
            return 0;
        if (perInstance >= cap || count >= cap)
            return cap;
        if (count > cap / perInstance)
            return cap;
        return count * perInstance;
    }
}
