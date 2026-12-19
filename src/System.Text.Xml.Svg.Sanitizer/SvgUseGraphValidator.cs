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

    private readonly record struct EdgeKey(string TargetId, bool IsUseEdge);
    private readonly record struct ScopeFrame(int Depth, string ScopeId);

    private HashSet<string>? _seenIds;
    private Stack<ScopeFrame>? _scopeStack;
    private Dictionary<string, Dictionary<EdgeKey, int>>? _edges;
    private string _currentScope = RootScopeId;
    private int _depth;
    private bool _hasAnyUseEdge;

    public void RegisterIdAndPushScope(string? id, bool isDefsElement = false)
    {
        _depth++;

        if (string.IsNullOrEmpty(id))
        {
            if (isDefsElement)
            {
                (_scopeStack ??= new Stack<ScopeFrame>()).Push(new ScopeFrame(_depth, _currentScope));
                _currentScope = DefsScopeId;
            }
            return;
        }

        _seenIds ??= new HashSet<string>(StringComparer.Ordinal);
        if (!_seenIds.Add(id))
        {
            throw new SvgSanitizationException(
                SvgSanitizationFailureKind.DuplicateId,
                $"Duplicate element id '{id}' is not allowed.");
        }

        if (!isDefsElement && !ReferenceEquals(_currentScope, DefsScopeId))
            AddEdge(_currentScope, id, isUseEdge: false);

        (_scopeStack ??= new Stack<ScopeFrame>()).Push(new ScopeFrame(_depth, _currentScope));
        _currentScope = id;
    }

    public void PopScope()
    {
        if (_depth == 0)
            return;

        if (_scopeStack is not null &&
            _scopeStack.TryPeek(out ScopeFrame top) &&
            top.Depth == _depth)
        {
            _currentScope = top.ScopeId;
            _scopeStack.Pop();
        }

        _depth--;
    }

    public void RegisterUseReference(string targetId)
    {
        if (string.IsNullOrEmpty(targetId))
            return;

        _hasAnyUseEdge = true;
        AddEdge(_currentScope, targetId, isUseEdge: true);
    }

    private void AddEdge(string fromId, string toId, bool isUseEdge)
    {
        _edges ??= new Dictionary<string, Dictionary<EdgeKey, int>>(StringComparer.Ordinal);
        if (!_edges.TryGetValue(fromId, out Dictionary<EdgeKey, int>? map))
        {
            map = new Dictionary<EdgeKey, int>();
            _edges[fromId] = map;
        }

        // O(1) amortized edge coalescing to prevent quadratic DoS on documents with many unique IDs.
        var key = new EdgeKey(toId, isUseEdge);
        if (map.TryGetValue(key, out int existingCount))
            map[key] = existingCount + 1;
        else
            map[key] = 1;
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

        if (_edges is not null && _edges.TryGetValue(nodeId, out Dictionary<EdgeKey, int>? map))
        {
            foreach (KeyValuePair<EdgeKey, int> entry in map)
            {
                EdgeKey edge = entry.Key;
                int edgeCount = entry.Value;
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
                    contribution = SaturatingMultiply(edgeCount, perInstance, limit + 1);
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
