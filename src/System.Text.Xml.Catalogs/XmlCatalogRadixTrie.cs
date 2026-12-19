using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace System.Text.Xml.Catalogs;

/// <summary>
/// Compact, immutable, flat-array compressed radix trie for zero-allocation OASIS XML Catalogs 1.1
/// prefix (<c>rewrite*</c>, <c>delegate*</c>) and reversed-character suffix (<c>*Suffix</c>) matching.
/// </summary>
internal sealed class XmlCatalogRadixTrie
{
    private const int LinearScanThreshold = 8;

    internal static XmlCatalogRadixTrie Empty { get; } = new([], [], [], string.Empty);

    private readonly Node[] _nodes;
    private readonly char[] _childChars;
    private readonly int[] _childNodes;
    private readonly string _edges;

    private XmlCatalogRadixTrie(Node[] nodes, char[] childChars, int[] childNodes, string edges)
    {
        _nodes = nodes;
        _childChars = childChars;
        _childNodes = childNodes;
        _edges = edges;
    }

    internal bool IsEmpty => _nodes.Length == 0;

    /// <summary>
    /// Matches the longest stored forward prefix of <paramref name="value"/> (ordinal).
    /// Returns <see langword="true"/> and the winning entry index in <paramref name="valueIndex"/> when matched.
    /// </summary>
    internal bool TryMatchLongest(ReadOnlySpan<char> value, out int valueIndex)
    {
        Node[] nodes = _nodes;
        if (nodes.Length == 0)
        {
            valueIndex = -1;
            return false;
        }

        int best = nodes[0].ValueCount > 0 ? nodes[0].ValueStart : -1;
        ReadOnlySpan<char> edges = _edges.AsSpan();
        int pos = 0;
        int nodeIdx = 0;

        while (pos < value.Length)
        {
            int childIdx = FindChild(nodes[nodeIdx], value[pos]);
            if (childIdx < 0)
                break;

            ref readonly Node child = ref nodes[childIdx];
            int edgeLen = child.EdgeLength;
            if (pos + edgeLen > value.Length)
                break;

            if (edgeLen > 1 && !value.Slice(pos + 1, edgeLen - 1).SequenceEqual(edges.Slice(child.EdgeStart + 1, edgeLen - 1)))
                break;

            pos += edgeLen;
            nodeIdx = childIdx;
            if (child.ValueCount > 0)
                best = child.ValueStart;
        }

        valueIndex = best;
        return best >= 0;
    }

    /// <summary>
    /// Matches the longest stored suffix of <paramref name="value"/> (ordinal) in a reversed-character trie.
    /// Returns <see langword="true"/> and the winning entry index in <paramref name="valueIndex"/> when matched.
    /// </summary>
    internal bool TryMatchLongestReversed(ReadOnlySpan<char> value, out int valueIndex)
    {
        Node[] nodes = _nodes;
        if (nodes.Length == 0)
        {
            valueIndex = -1;
            return false;
        }

        int best = nodes[0].ValueCount > 0 ? nodes[0].ValueStart : -1;
        ReadOnlySpan<char> edges = _edges.AsSpan();
        int pos = 0;
        int lastIdx = value.Length - 1;
        int nodeIdx = 0;

        while (pos < value.Length)
        {
            int childIdx = FindChild(nodes[nodeIdx], value[lastIdx - pos]);
            if (childIdx < 0)
                break;

            ref readonly Node child = ref nodes[childIdx];
            int edgeLen = child.EdgeLength;
            if (pos + edgeLen > value.Length)
                break;

            if (edgeLen > 1)
            {
                int edgeStart = child.EdgeStart;
                int valIdx = lastIdx - pos - 1;
                for (int j = 1; j < edgeLen; j++, valIdx--)
                {
                    if (value[valIdx] != edges[edgeStart + j])
                    {
                        valueIndex = best;
                        return best >= 0;
                    }
                }
            }

            pos += edgeLen;
            nodeIdx = childIdx;
            if (child.ValueCount > 0)
                best = child.ValueStart;
        }

        valueIndex = best;
        return best >= 0;
    }

    /// <summary>
    /// Finds the deepest terminal node whose stored forward prefix matches <paramref name="value"/>.
    /// Walk <see cref="GetTerminal"/> through <c>prevTerminal</c> links to iterate all matching prefixes
    /// in strict longest-to-shortest order, with document-order entries contiguous inside each terminal node.
    /// </summary>
    internal int FindLastTerminal(ReadOnlySpan<char> value)
    {
        Node[] nodes = _nodes;
        if (nodes.Length == 0)
            return -1;

        int lastTerminal = nodes[0].ValueCount > 0 ? 0 : -1;
        ReadOnlySpan<char> edges = _edges.AsSpan();
        int pos = 0;
        int nodeIdx = 0;

        while (pos < value.Length)
        {
            int childIdx = FindChild(nodes[nodeIdx], value[pos]);
            if (childIdx < 0)
                break;

            ref readonly Node child = ref nodes[childIdx];
            int edgeLen = child.EdgeLength;
            if (pos + edgeLen > value.Length)
                break;

            if (edgeLen > 1 && !value.Slice(pos + 1, edgeLen - 1).SequenceEqual(edges.Slice(child.EdgeStart + 1, edgeLen - 1)))
                break;

            pos += edgeLen;
            nodeIdx = childIdx;
            if (child.ValueCount > 0)
                lastTerminal = nodeIdx;
        }

        return lastTerminal;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void GetTerminal(int nodeIndex, out int valueStart, out int valueCount, out int prevTerminal)
    {
        ref readonly Node node = ref _nodes[nodeIndex];
        valueStart = node.ValueStart;
        valueCount = node.ValueCount;
        prevTerminal = node.PrevTerminal;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FindChild(in Node node, char c)
    {
        int count = node.ChildCount;
        if (count == 0)
            return -1;

        int first = node.FirstChild;
        char[] childChars = _childChars;
        if (count == 1)
            return childChars[first] == c ? _childNodes[first] : -1;

        if (count <= LinearScanThreshold)
        {
            int end = first + count;
            for (int i = first; i < end; i++)
            {
                char ch = childChars[i];
                if (ch == c)
                    return _childNodes[i];
                if (ch > c)
                    return -1;
            }

            return -1;
        }

        int lo = first;
        int hi = first + count - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            char midChar = childChars[mid];
            if (midChar == c)
                return _childNodes[mid];
            if (midChar < c)
                lo = mid + 1;
            else
                hi = mid - 1;
        }

        return -1;
    }

    /// <summary>
    /// Builds a compressed radix trie for first-match-wins entries (<c>rewrite*</c> or <c>*Suffix</c>).
    /// Entries must be supplied in document order; for duplicate keys, the first entry wins.
    /// </summary>
    internal static XmlCatalogRadixTrie BuildFirstMatch<T>(
        List<T> entries,
        Func<T, string> keySelector,
        bool reversed)
    {
        int count = entries.Count;
        if (count == 0)
            return Empty;

        var builder = new Builder(count, reversed, storeAllValues: false);
        for (int i = 0; i < count; i++)
            builder.Insert(keySelector(entries[i]), i);

        return builder.Freeze<int>(null, out _);
    }

    /// <summary>
    /// Builds a compressed radix trie for <c>delegate*</c> entries and packs matching entries contiguously
    /// per prefix in exact document order.
    /// </summary>
    internal static XmlCatalogRadixTrie BuildGrouped<T>(
        List<T> entries,
        Func<T, string> keySelector,
        out T[] packedEntries)
    {
        int count = entries.Count;
        if (count == 0)
        {
            packedEntries = [];
            return Empty;
        }

        var builder = new Builder(count, reversed: false, storeAllValues: true);
        for (int i = 0; i < count; i++)
            builder.Insert(keySelector(entries[i]), i);

        return builder.Freeze(entries, out packedEntries);
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly struct Node
    {
        internal readonly int EdgeStart;
        internal readonly int EdgeLength;
        internal readonly int FirstChild;
        internal readonly int ChildCount;
        internal readonly int ValueStart;
        internal readonly int ValueCount;
        internal readonly int PrevTerminal;

        internal Node(int edgeStart, int edgeLength, int firstChild, int childCount, int valueStart, int valueCount, int prevTerminal)
        {
            EdgeStart = edgeStart;
            EdgeLength = edgeLength;
            FirstChild = firstChild;
            ChildCount = childCount;
            ValueStart = valueStart;
            ValueCount = valueCount;
            PrevTerminal = prevTerminal;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct BuildNode
    {
        internal string Source;
        internal int SourceStart;
        internal int SourceLength;
        internal int FirstValue;
        internal int LastValue;
        internal int ValueCount;
    }

    private sealed class Builder
    {
        private readonly bool _reversed;
        private readonly bool _storeAllValues;
        private readonly List<BuildNode> _nodes;
        private readonly Dictionary<long, int> _childMap;
        private readonly int[]? _nextValue;

        internal Builder(int expectedEntries, bool reversed, bool storeAllValues)
        {
            _reversed = reversed;
            _storeAllValues = storeAllValues;
            _nodes = new List<BuildNode>(Math.Max(expectedEntries + 1, 4))
            {
                new()
                {
                    Source = string.Empty,
                    SourceStart = 0,
                    SourceLength = 0,
                    FirstValue = -1,
                    LastValue = -1,
                    ValueCount = 0,
                },
            };
            _childMap = new Dictionary<long, int>(Math.Max(expectedEntries, 4));
            if (storeAllValues)
            {
                _nextValue = new int[expectedEntries];
                Array.Fill(_nextValue, -1);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long MakeKey(int parentNode, char firstChar) => ((long)parentNode << 16) | firstChar;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private char CharAt(string s, int logicalIndex) => _reversed ? s[s.Length - 1 - logicalIndex] : s[logicalIndex];

        internal void Insert(string key, int entryIndex)
        {
            int keyLen = key.Length;
            if (keyLen == 0)
            {
                AttachValue(0, entryIndex);
                return;
            }

            int parent = 0;
            int pos = 0;

            while (pos < keyLen)
            {
                char first = CharAt(key, pos);
                long mapKey = MakeKey(parent, first);
                if (!_childMap.TryGetValue(mapKey, out int childIdx))
                {
                    int leafIdx = _nodes.Count;
                    _nodes.Add(new BuildNode
                    {
                        Source = key,
                        SourceStart = pos,
                        SourceLength = keyLen - pos,
                        FirstValue = entryIndex,
                        LastValue = entryIndex,
                        ValueCount = 1,
                    });
                    _childMap[mapKey] = leafIdx;
                    return;
                }

                BuildNode child = _nodes[childIdx];
                int childLen = child.SourceLength;
                int keyRemaining = keyLen - pos;
                int maxCommon = Math.Min(childLen, keyRemaining);
                int common = 1;
                while (common < maxCommon && CharAt(child.Source, child.SourceStart + common) == CharAt(key, pos + common))
                    common++;

                if (common == childLen)
                {
                    pos += common;
                    parent = childIdx;
                    if (pos == keyLen)
                    {
                        AttachValue(childIdx, entryIndex);
                        return;
                    }

                    continue;
                }

                // Split existing edge at 'common'.
                // Keep 'childIdx' as the lower node so all of its grandchildren remain valid in _childMap.
                int origStart = child.SourceStart;
                char lowerFirst = CharAt(child.Source, origStart + common);

                child.SourceStart = origStart + common;
                child.SourceLength = childLen - common;
                _nodes[childIdx] = child;

                int splitIdx = _nodes.Count;
                _nodes.Add(new BuildNode
                {
                    Source = child.Source,
                    SourceStart = origStart,
                    SourceLength = common,
                    FirstValue = -1,
                    LastValue = -1,
                    ValueCount = 0,
                });

                _childMap[mapKey] = splitIdx;
                _childMap[MakeKey(splitIdx, lowerFirst)] = childIdx;

                if (common == keyRemaining)
                {
                    AttachValue(splitIdx, entryIndex);
                    return;
                }

                char newLeafFirst = CharAt(key, pos + common);
                int newLeafIdx = _nodes.Count;
                _nodes.Add(new BuildNode
                {
                    Source = key,
                    SourceStart = pos + common,
                    SourceLength = keyRemaining - common,
                    FirstValue = entryIndex,
                    LastValue = entryIndex,
                    ValueCount = 1,
                });
                _childMap[MakeKey(splitIdx, newLeafFirst)] = newLeafIdx;
                return;
            }
        }

        private void AttachValue(int nodeIdx, int entryIndex)
        {
            BuildNode node = _nodes[nodeIdx];
            if (node.ValueCount == 0)
            {
                node.FirstValue = entryIndex;
                node.LastValue = entryIndex;
                node.ValueCount = 1;
                _nodes[nodeIdx] = node;
                return;
            }

            if (_storeAllValues)
            {
                _nextValue![node.LastValue] = entryIndex;
                node.LastValue = entryIndex;
                node.ValueCount++;
                _nodes[nodeIdx] = node;
            }
            // Otherwise first entry in document order wins; ignore duplicates.
        }

        internal XmlCatalogRadixTrie Freeze<T>(List<T>? sourceEntries, out T[] packedEntries)
        {
            int nodeCount = _nodes.Count;
            var childCounts = new int[nodeCount];
            int totalEdgeChars = 0;
            int totalPackedValues = 0;

            for (int i = 0; i < nodeCount; i++)
            {
                BuildNode bn = _nodes[i];
                totalEdgeChars += bn.SourceLength;
                if (_storeAllValues && bn.ValueCount > 0)
                    totalPackedValues += bn.ValueCount;
            }

            foreach (long key in _childMap.Keys)
            {
                int parent = (int)(key >> 16);
                childCounts[parent]++;
            }

            int totalChildren = _childMap.Count;
            var childChars = totalChildren == 0 ? [] : new char[totalChildren];
            var childNodes = totalChildren == 0 ? [] : new int[totalChildren];
            var firstChildren = new int[nodeCount];
            var writeOffsets = new int[nodeCount];

            int runningChild = 0;
            for (int i = 0; i < nodeCount; i++)
            {
                firstChildren[i] = runningChild;
                writeOffsets[i] = runningChild;
                runningChild += childCounts[i];
            }

            foreach (KeyValuePair<long, int> kv in _childMap)
            {
                int parent = (int)(kv.Key >> 16);
                char firstChar = (char)(kv.Key & 0xFFFF);
                int slot = writeOffsets[parent]++;
                childChars[slot] = firstChar;
                childNodes[slot] = kv.Value;
            }

            for (int i = 0; i < nodeCount; i++)
            {
                int cnt = childCounts[i];
                if (cnt > 1)
                {
                    int start = firstChildren[i];
                    childChars.AsSpan(start, cnt).Sort(childNodes.AsSpan(start, cnt));
                }
            }

            char[] edgeBuf = totalEdgeChars == 0 ? [] : new char[totalEdgeChars];
            int edgeCursor = 0;

            if (_storeAllValues && sourceEntries is not null)
                packedEntries = totalPackedValues == 0 ? [] : new T[totalPackedValues];
            else
                packedEntries = [];

            int packedCursor = 0;
            var nodes = new Node[nodeCount];

            for (int i = 0; i < nodeCount; i++)
            {
                BuildNode bn = _nodes[i];
                int edgeStart = edgeCursor;
                int edgeLen = bn.SourceLength;
                if (edgeLen > 0)
                {
                    if (_reversed)
                    {
                        string src = bn.Source;
                        int lastSrc = src.Length - 1 - bn.SourceStart;
                        for (int j = 0; j < edgeLen; j++)
                            edgeBuf[edgeCursor + j] = src[lastSrc - j];
                    }
                    else
                    {
                        bn.Source.AsSpan(bn.SourceStart, edgeLen).CopyTo(edgeBuf.AsSpan(edgeCursor, edgeLen));
                    }

                    edgeCursor += edgeLen;
                }

                int valStart = -1;
                int valCount = bn.ValueCount;
                if (valCount > 0)
                {
                    if (_storeAllValues && sourceEntries is not null)
                    {
                        valStart = packedCursor;
                        int cur = bn.FirstValue;
                        while (cur >= 0)
                        {
                            packedEntries[packedCursor++] = sourceEntries[cur];
                            cur = _nextValue![cur];
                        }
                    }
                    else
                    {
                        valStart = bn.FirstValue;
                    }
                }

                nodes[i] = new Node(edgeStart, edgeLen, firstChildren[i], childCounts[i], valStart, valCount, prevTerminal: -1);
            }

            // Populate PrevTerminal links iteratively (safe for arbitrary prefix depth).
            if (_storeAllValues)
            {
                var stack = new Stack<int>();
                stack.Push(0);
                while (stack.Count > 0)
                {
                    int parent = stack.Pop();
                    Node parentNode = nodes[parent];
                    int nextPrev = parentNode.ValueCount > 0 ? parent : parentNode.PrevTerminal;
                    int first = parentNode.FirstChild;
                    int cnt = parentNode.ChildCount;
                    for (int i = 0; i < cnt; i++)
                    {
                        int child = childNodes[first + i];
                        Node cn = nodes[child];
                        nodes[child] = new Node(cn.EdgeStart, cn.EdgeLength, cn.FirstChild, cn.ChildCount, cn.ValueStart, cn.ValueCount, nextPrev);
                        stack.Push(child);
                    }
                }
            }

            string edges = totalEdgeChars == 0 ? string.Empty : new string(edgeBuf);
            return new XmlCatalogRadixTrie(nodes, childChars, childNodes, edges);
        }
    }
}
