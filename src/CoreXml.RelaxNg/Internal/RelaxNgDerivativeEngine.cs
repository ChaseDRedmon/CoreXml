using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using CoreXml.Internal;

namespace CoreXml.RelaxNg.Internal;

/// <summary>
/// Hash-consed Brzozowski derivative validator implementing James Clark's RELAX NG validation algorithm
/// with strict per-validation state and step budgets. Holds zero <see langword="ref struct"/> fields so
/// async <see cref="Stream"/> and <see cref="PipeReader"/> validation loops suspend cleanly.
/// </summary>
internal sealed class RelaxNgDerivativeContext
{
    private enum OpKind : byte
    {
        StartTagOpen = 1,
        StartTagClose = 2,
        EndTag = 3,
    }

    internal const byte TextSensitivityNone = 0;
    internal const byte TextSensitivityCanMatch = 1;
    internal const byte TextSensitivityNeedsExact = 2;

    private readonly CompiledRelaxNgGrammar _grammar;
    private readonly RelaxNgValidationOptions _options;
    private readonly int _baseCount;
    private readonly List<PatternNode> _derivedNodes = [];
    private readonly Dictionary<(PatternNodeKind, int, int, int, int), int> _intern = [];
    private readonly Dictionary<(OpKind, int, string?, string?), int> _memo = [];
    private Dictionary<int, byte>? _textSensitivity;
    private HashSet<int>? _textSensitivityVisited;
    private List<int>? _choiceScratchList;
    private HashSet<int>? _choiceScratchVisited;
    private Stack<int>? _choiceScratchStack;
    private long _memoKeyBytes;
    private readonly long _maxMemoKeyBytes;
    private int _steps;
    private bool _limitExceeded;

    internal RelaxNgDerivativeContext(CompiledRelaxNgGrammar grammar, RelaxNgValidationOptions options)
    {
        _grammar = grammar;
        _options = options;
        _baseCount = grammar.BaseNodes.Length;
        _maxMemoKeyBytes = Math.Min(options.MaxDocumentBytes, 1_048_576);
    }

    internal bool LimitExceeded => _limitExceeded;

    internal PatternNode GetNode(int id)
    {
        if (id < _baseCount)
            return _grammar.BaseNodes[id];
        return _derivedNodes[id - _baseCount];
    }

    internal bool IsNullable(int id)
    {
        PatternNode node = GetNode(id);
        while (node.Kind == PatternNodeKind.Ref)
            node = GetNode(_grammar.DefPatternIds[node.AuxIndex]);
        return node.Nullable;
    }

    internal byte GetTextSensitivity(int p)
    {
        var cache = _textSensitivity;
        if (cache is not null && cache.TryGetValue(p, out byte cached))
            return cached;

        var visited = _textSensitivityVisited ??= [];
        visited.Clear();
        byte result = ComputeTextSensitivity(p, visited);
        if (_limitExceeded)
            return TextSensitivityNone;
        long maxCache = _options.MaxActiveDerivativeStates * 16L;
        cache ??= _textSensitivity = [];
        if (cache.Count < maxCache)
            cache[p] = result;
        return result;
    }

    private byte ComputeTextSensitivity(int p, HashSet<int> visited)
    {
        if (_limitExceeded || !CheckExecutionStack())
            return TextSensitivityNone;

        if (!visited.Add(p))
            return TextSensitivityNone;

        PatternNode node = GetNode(p);
        switch (node.Kind)
        {
            case PatternNodeKind.Text:
                return TextSensitivityCanMatch;

            case PatternNodeKind.Data:
            case PatternNodeKind.DataExcept:
            case PatternNodeKind.Value:
            case PatternNodeKind.List:
                return TextSensitivityCanMatch | TextSensitivityNeedsExact;

            case PatternNodeKind.Choice:
            case PatternNodeKind.Interleave:
            {
                byte left = ComputeTextSensitivity(node.Child1, visited);
                if (_limitExceeded)
                    return TextSensitivityNone;
                if (left == (TextSensitivityCanMatch | TextSensitivityNeedsExact))
                    return left;
                return (byte)(left | ComputeTextSensitivity(node.Child2, visited));
            }

            case PatternNodeKind.Group:
            {
                byte left = ComputeTextSensitivity(node.Child1, visited);
                if (_limitExceeded)
                    return TextSensitivityNone;
                if (left == (TextSensitivityCanMatch | TextSensitivityNeedsExact) || !IsNullable(node.Child1))
                    return left;
                return (byte)(left | ComputeTextSensitivity(node.Child2, visited));
            }

            case PatternNodeKind.After:
            case PatternNodeKind.OneOrMore:
                return ComputeTextSensitivity(node.Child1, visited);

            case PatternNodeKind.Ref:
                return ComputeTextSensitivity(_grammar.DefPatternIds[node.AuxIndex], visited);

            default:
                return TextSensitivityNone;
        }
    }

    internal int StartTagOpen(int p, string ns, string local)
    {
        if (_limitExceeded)
            return CompiledRelaxNgGrammar.NotAllowedId;

        var key = (OpKind.StartTagOpen, p, ns, local);
        if (_memo.TryGetValue(key, out int cached))
            return cached;

        if (!CheckExecutionStack() || !Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;

        PatternNode node = GetNode(p);
        int result;
        switch (node.Kind)
        {
            case PatternNodeKind.Choice:
                result = MakeChoice(StartTagOpen(node.Child1, ns, local), StartTagOpen(node.Child2, ns, local));
                break;

            case PatternNodeKind.Element:
                result = _grammar.NameClasses[node.AuxIndex].Matches(ns, local)
                    ? MakeAfter(node.Child1, CompiledRelaxNgGrammar.EmptyId)
                    : CompiledRelaxNgGrammar.NotAllowedId;
                break;

            case PatternNodeKind.Interleave:
            {
                int left = ApplyAfterFlipInterleave(StartTagOpen(node.Child1, ns, local), node.Child2, leftFirst: true);
                int right = ApplyAfterFlipInterleave(StartTagOpen(node.Child2, ns, local), node.Child1, leftFirst: false);
                result = MakeChoice(left, right);
                break;
            }

            case PatternNodeKind.Group:
            {
                int left = ApplyAfterGroup(StartTagOpen(node.Child1, ns, local), node.Child2);
                result = IsNullable(node.Child1)
                    ? MakeChoice(left, StartTagOpen(node.Child2, ns, local))
                    : left;
                break;
            }

            case PatternNodeKind.OneOrMore:
                result = ApplyAfterGroup(StartTagOpen(node.Child1, ns, local), MakeChoice(p, CompiledRelaxNgGrammar.EmptyId));
                break;

            case PatternNodeKind.After:
                result = ApplyAfterNest(StartTagOpen(node.Child1, ns, local), node.Child2);
                break;

            case PatternNodeKind.Ref:
                result = StartTagOpen(_grammar.DefPatternIds[node.AuxIndex], ns, local);
                break;

            default:
                result = CompiledRelaxNgGrammar.NotAllowedId;
                break;
        }

        if (!_limitExceeded)
            StoreMemo(key, result);
        return result;
    }

    private void StoreMemo((OpKind Op, int PatternId, string? Ns, string? Local) key, int result)
    {
        if (_memo.Count >= _options.MaxActiveDerivativeStates * 16)
            return;
        long keyBytes = ((long)(key.Ns?.Length ?? 0) + (key.Local?.Length ?? 0)) * 2L + 32L;
        if (_memoKeyBytes + keyBytes > _maxMemoKeyBytes)
            return;
        _memoKeyBytes += keyBytes;
        _memo[key] = result;
    }

    internal int AttDeriv(int p, string ns, string local, string value, Func<string, string?> prefixLookup)
    {
        if (_limitExceeded || !CheckExecutionStack())
            return CompiledRelaxNgGrammar.NotAllowedId;

        PatternNode node = GetNode(p);
        switch (node.Kind)
        {
            case PatternNodeKind.After:
                return MakeAfter(AttDeriv(node.Child1, ns, local, value, prefixLookup), node.Child2);

            case PatternNodeKind.Choice:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeChoice(
                    AttDeriv(node.Child1, ns, local, value, prefixLookup),
                    AttDeriv(node.Child2, ns, local, value, prefixLookup));

            case PatternNodeKind.Group:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeChoice(
                    MakeGroup(AttDeriv(node.Child1, ns, local, value, prefixLookup), node.Child2),
                    MakeGroup(node.Child1, AttDeriv(node.Child2, ns, local, value, prefixLookup)));

            case PatternNodeKind.Interleave:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeChoice(
                    MakeInterleave(AttDeriv(node.Child1, ns, local, value, prefixLookup), node.Child2),
                    MakeInterleave(node.Child1, AttDeriv(node.Child2, ns, local, value, prefixLookup)));

            case PatternNodeKind.OneOrMore:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeGroup(
                    AttDeriv(node.Child1, ns, local, value, prefixLookup),
                    MakeChoice(p, CompiledRelaxNgGrammar.EmptyId));

            case PatternNodeKind.Attribute:
                if (!_grammar.NameClasses[node.AuxIndex].Matches(ns, local))
                    return CompiledRelaxNgGrammar.NotAllowedId;
                return ValueMatch(node.Child1, value, prefixLookup)
                    ? CompiledRelaxNgGrammar.EmptyId
                    : CompiledRelaxNgGrammar.NotAllowedId;

            case PatternNodeKind.Ref:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return AttDeriv(_grammar.DefPatternIds[node.AuxIndex], ns, local, value, prefixLookup);

            default:
                return CompiledRelaxNgGrammar.NotAllowedId;
        }
    }

    internal int StartTagClose(int p)
    {
        if (_limitExceeded)
            return CompiledRelaxNgGrammar.NotAllowedId;

        var key = (OpKind.StartTagClose, p, (string?)null, (string?)null);
        if (_memo.TryGetValue(key, out int cached))
            return cached;

        if (!CheckExecutionStack() || !Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;

        PatternNode node = GetNode(p);
        int result;
        switch (node.Kind)
        {
            case PatternNodeKind.After:
            {
                int c1 = StartTagClose(node.Child1);
                result = c1 == node.Child1 ? p : MakeAfter(c1, node.Child2);
                break;
            }
            case PatternNodeKind.Choice:
            {
                int c1 = StartTagClose(node.Child1);
                int c2 = StartTagClose(node.Child2);
                result = c1 == node.Child1 && c2 == node.Child2 ? p : MakeChoice(c1, c2);
                break;
            }
            case PatternNodeKind.Group:
            {
                int c1 = StartTagClose(node.Child1);
                int c2 = StartTagClose(node.Child2);
                result = c1 == node.Child1 && c2 == node.Child2 ? p : MakeGroup(c1, c2);
                break;
            }
            case PatternNodeKind.Interleave:
            {
                int c1 = StartTagClose(node.Child1);
                int c2 = StartTagClose(node.Child2);
                result = c1 == node.Child1 && c2 == node.Child2 ? p : MakeInterleave(c1, c2);
                break;
            }
            case PatternNodeKind.OneOrMore:
            {
                int c1 = StartTagClose(node.Child1);
                result = c1 == node.Child1 ? p : MakeOneOrMore(c1);
                break;
            }
            case PatternNodeKind.Attribute:
                result = CompiledRelaxNgGrammar.NotAllowedId;
                break;
            case PatternNodeKind.Ref:
                result = StartTagClose(_grammar.DefPatternIds[node.AuxIndex]);
                break;
            default:
                result = p;
                break;
        }

        if (!_limitExceeded)
            StoreMemo(key, result);
        return result;
    }

    internal int ChildrenTextDeriv(int p, string text, bool isAllWhitespace, Func<string, string?> prefixLookup)
    {
        if (isAllWhitespace)
            return MakeChoice(p, TextDeriv(p, text, prefixLookup));
        return TextDeriv(p, text, prefixLookup);
    }

    internal int TextDeriv(int p, string text, Func<string, string?> prefixLookup)
    {
        if (_limitExceeded || !CheckExecutionStack())
            return CompiledRelaxNgGrammar.NotAllowedId;

        PatternNode node = GetNode(p);
        switch (node.Kind)
        {
            case PatternNodeKind.Choice:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeChoice(TextDeriv(node.Child1, text, prefixLookup), TextDeriv(node.Child2, text, prefixLookup));

            case PatternNodeKind.Interleave:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeChoice(
                    MakeInterleave(TextDeriv(node.Child1, text, prefixLookup), node.Child2),
                    MakeInterleave(node.Child1, TextDeriv(node.Child2, text, prefixLookup)));

            case PatternNodeKind.Group:
            {
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                int left = MakeGroup(TextDeriv(node.Child1, text, prefixLookup), node.Child2);
                return IsNullable(node.Child1)
                    ? MakeChoice(left, TextDeriv(node.Child2, text, prefixLookup))
                    : left;
            }

            case PatternNodeKind.After:
                return MakeAfter(TextDeriv(node.Child1, text, prefixLookup), node.Child2);

            case PatternNodeKind.OneOrMore:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return MakeGroup(TextDeriv(node.Child1, text, prefixLookup), MakeChoice(p, CompiledRelaxNgGrammar.EmptyId));

            case PatternNodeKind.Text:
                return CompiledRelaxNgGrammar.TextId;

            case PatternNodeKind.Value:
            {
                ValueEntry val = _grammar.Values[node.AuxIndex];
                return val.Datatype.ValueEquals(text, prefixLookup, val.Lexical, val.Parsed)
                    ? CompiledRelaxNgGrammar.EmptyId
                    : CompiledRelaxNgGrammar.NotAllowedId;
            }

            case PatternNodeKind.Data:
                return _grammar.Datatypes[node.AuxIndex].Allows(text, prefixLookup)
                    ? CompiledRelaxNgGrammar.EmptyId
                    : CompiledRelaxNgGrammar.NotAllowedId;

            case PatternNodeKind.DataExcept:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                if (!_grammar.Datatypes[node.AuxIndex].Allows(text, prefixLookup))
                    return CompiledRelaxNgGrammar.NotAllowedId;
                return IsNullable(TextDeriv(node.Child1, text, prefixLookup))
                    ? CompiledRelaxNgGrammar.NotAllowedId
                    : CompiledRelaxNgGrammar.EmptyId;

            case PatternNodeKind.List:
                return ListMatch(node.Child1, text, prefixLookup)
                    ? CompiledRelaxNgGrammar.EmptyId
                    : CompiledRelaxNgGrammar.NotAllowedId;

            case PatternNodeKind.Ref:
                if (!Tick()) return CompiledRelaxNgGrammar.NotAllowedId;
                return TextDeriv(_grammar.DefPatternIds[node.AuxIndex], text, prefixLookup);

            default:
                return CompiledRelaxNgGrammar.NotAllowedId;
        }
    }

    internal int EndTagDeriv(int p)
    {
        if (_limitExceeded)
            return CompiledRelaxNgGrammar.NotAllowedId;

        var key = (OpKind.EndTag, p, (string?)null, (string?)null);
        if (_memo.TryGetValue(key, out int cached))
            return cached;

        if (!CheckExecutionStack() || !Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;

        PatternNode node = GetNode(p);
        int result = node.Kind switch
        {
            PatternNodeKind.Choice => MakeChoice(EndTagDeriv(node.Child1), EndTagDeriv(node.Child2)),
            PatternNodeKind.After => IsNullable(node.Child1) ? node.Child2 : CompiledRelaxNgGrammar.NotAllowedId,
            _ => CompiledRelaxNgGrammar.NotAllowedId,
        };

        if (!_limitExceeded)
            StoreMemo(key, result);
        return result;
    }

    internal bool HasMatchingAttribute(int p, string ns, string local)
    {
        var visited = new HashSet<int>();
        return HasMatchingAttributeCore(p, ns, local, visited);
    }

    private bool HasMatchingAttributeCore(int p, string ns, string local, HashSet<int> visited)
    {
        if (_limitExceeded || !CheckExecutionStack())
            return false;
        if (!visited.Add(p))
            return false;
        PatternNode node = GetNode(p);
        return node.Kind switch
        {
            PatternNodeKind.After => HasMatchingAttributeCore(node.Child1, ns, local, visited),
            PatternNodeKind.Choice or PatternNodeKind.Group or PatternNodeKind.Interleave =>
                HasMatchingAttributeCore(node.Child1, ns, local, visited) || HasMatchingAttributeCore(node.Child2, ns, local, visited),
            PatternNodeKind.OneOrMore => HasMatchingAttributeCore(node.Child1, ns, local, visited),
            PatternNodeKind.Attribute => _grammar.NameClasses[node.AuxIndex].Matches(ns, local),
            PatternNodeKind.Ref => HasMatchingAttributeCore(_grammar.DefPatternIds[node.AuxIndex], ns, local, visited),
            _ => false,
        };
    }

    internal bool AllowsAnyText(int p)
    {
        var visited = new HashSet<int>();
        return AllowsAnyTextCore(p, visited);
    }

    private bool AllowsAnyTextCore(int p, HashSet<int> visited)
    {
        if (_limitExceeded || !CheckExecutionStack())
            return false;
        if (!visited.Add(p))
            return false;
        PatternNode node = GetNode(p);
        return node.Kind switch
        {
            PatternNodeKind.Text or PatternNodeKind.Data or PatternNodeKind.DataExcept or PatternNodeKind.Value or PatternNodeKind.List => true,
            PatternNodeKind.After or PatternNodeKind.OneOrMore => AllowsAnyTextCore(node.Child1, visited),
            PatternNodeKind.Choice or PatternNodeKind.Interleave =>
                AllowsAnyTextCore(node.Child1, visited) || AllowsAnyTextCore(node.Child2, visited),
            PatternNodeKind.Group =>
                AllowsAnyTextCore(node.Child1, visited) || (IsNullable(node.Child1) && AllowsAnyTextCore(node.Child2, visited)),
            PatternNodeKind.Ref => AllowsAnyTextCore(_grammar.DefPatternIds[node.AuxIndex], visited),
            _ => false,
        };
    }

    internal void CollectDefaultAttributes(int p, HashSet<(string Ns, string Local)> present, string path, List<RelaxNgDefaultAttribute> output)
    {
        var visited = new HashSet<int>();
        var emitted = new HashSet<(string Ns, string Local)>();
        CollectDefaultAttributesCore(p, present, emitted, path, output, visited);
    }

    private void CollectDefaultAttributesCore(
        int p,
        HashSet<(string Ns, string Local)> present,
        HashSet<(string Ns, string Local)> emitted,
        string path,
        List<RelaxNgDefaultAttribute> output,
        HashSet<int> visited)
    {
        if (_limitExceeded || !CheckExecutionStack())
            return;
        if (!visited.Add(p))
            return;
        PatternNode node = GetNode(p);
        switch (node.Kind)
        {
            case PatternNodeKind.After:
                CollectDefaultAttributesCore(node.Child1, present, emitted, path, output, visited);
                break;
            case PatternNodeKind.Choice:
            case PatternNodeKind.Group:
            case PatternNodeKind.Interleave:
                CollectDefaultAttributesCore(node.Child1, present, emitted, path, output, visited);
                CollectDefaultAttributesCore(node.Child2, present, emitted, path, output, visited);
                break;
            case PatternNodeKind.OneOrMore:
                CollectDefaultAttributesCore(node.Child1, present, emitted, path, output, visited);
                break;
            case PatternNodeKind.Ref:
                CollectDefaultAttributesCore(_grammar.DefPatternIds[node.AuxIndex], present, emitted, path, output, visited);
                break;
            case PatternNodeKind.Attribute when node.DefaultAttrIndex >= 0:
            {
                DefaultAttrEntry entry = _grammar.DefaultAttrs[node.DefaultAttrIndex];
                var key = (entry.NamespaceUri, entry.LocalName);
                if (!present.Contains(key) && emitted.Add(key))
                    output.Add(new RelaxNgDefaultAttribute(path, entry.NamespaceUri, entry.LocalName, entry.Value));
                break;
            }
        }
    }

    private bool ValueMatch(int patternId, string value, Func<string, string?> prefixLookup)
    {
        int after = TextDeriv(patternId, value, prefixLookup);
        if (IsNullable(after))
            return true;
        if (RelaxNgXmlTextHelpers.IsAllXmlWhitespace(value) && IsNullable(patternId))
            return true;
        return false;
    }

    private bool ListMatch(int itemPatternId, string text, Func<string, string?> prefixLookup)
    {
        string collapsed = RelaxNgXmlTextHelpers.CollapseXmlWhitespace(text);
        int cur = itemPatternId;
        if (collapsed.Length > 0)
        {
            int start = 0;
            while (start < collapsed.Length)
            {
                int rel = collapsed.AsSpan(start).IndexOf(' ');
                int space = rel < 0 ? -1 : start + rel;
                string token = space < 0 ? collapsed[start..] : collapsed[start..space];
                cur = TextDeriv(cur, token, prefixLookup);
                if (cur == CompiledRelaxNgGrammar.NotAllowedId)
                    return false;
                if (space < 0)
                    break;
                start = space + 1;
            }
        }
        return IsNullable(cur);
    }

    private int ApplyAfterGroup(int p, int tail)
    {
        if (!CheckExecutionStack() || !Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;
        PatternNode node = GetNode(p);
        return node.Kind switch
        {
            PatternNodeKind.After => MakeAfter(node.Child1, MakeGroup(node.Child2, tail)),
            PatternNodeKind.Choice => MakeChoice(ApplyAfterGroup(node.Child1, tail), ApplyAfterGroup(node.Child2, tail)),
            _ => CompiledRelaxNgGrammar.NotAllowedId,
        };
    }

    private int ApplyAfterNest(int p, int outerTail)
    {
        if (!CheckExecutionStack() || !Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;
        PatternNode node = GetNode(p);
        return node.Kind switch
        {
            PatternNodeKind.After => MakeAfter(node.Child1, MakeAfter(node.Child2, outerTail)),
            PatternNodeKind.Choice => MakeChoice(ApplyAfterNest(node.Child1, outerTail), ApplyAfterNest(node.Child2, outerTail)),
            _ => CompiledRelaxNgGrammar.NotAllowedId,
        };
    }

    private int ApplyAfterFlipInterleave(int p, int other, bool leftFirst)
    {
        if (!CheckExecutionStack() || !Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;
        PatternNode node = GetNode(p);
        return node.Kind switch
        {
            PatternNodeKind.After => MakeAfter(node.Child1, leftFirst ? MakeInterleave(node.Child2, other) : MakeInterleave(other, node.Child2)),
            PatternNodeKind.Choice => MakeChoice(ApplyAfterFlipInterleave(node.Child1, other, leftFirst), ApplyAfterFlipInterleave(node.Child2, other, leftFirst)),
            _ => CompiledRelaxNgGrammar.NotAllowedId,
        };
    }

    private int MakeChoice(int a, int b)
    {
        if (a == CompiledRelaxNgGrammar.NotAllowedId) return b;
        if (b == CompiledRelaxNgGrammar.NotAllowedId) return a;
        if (a == b) return a;
        // Flatten + deduplicate choice conjuncts when combining chains to prevent exponential growth
        if (GetNode(a).Kind == PatternNodeKind.Choice || GetNode(b).Kind == PatternNodeKind.Choice)
        {
            var items = _choiceScratchList ??= [with(8)];
            var visited = _choiceScratchVisited ??= [];
            items.Clear();
            visited.Clear();
            CollectChoiceItems(a, items, visited);
            CollectChoiceItems(b, items, visited);
            if (_limitExceeded)
                return CompiledRelaxNgGrammar.NotAllowedId;
            items.Sort();
            int uniqueCount = 0;
            int prev = -1;
            for (int i = 0; i < items.Count; i++)
            {
                int cur = items[i];
                if (cur == prev || cur == CompiledRelaxNgGrammar.NotAllowedId)
                    continue;
                prev = cur;
                items[uniqueCount++] = cur;
            }
            if (uniqueCount == 0)
                return CompiledRelaxNgGrammar.NotAllowedId;
            if (uniqueCount == 1)
                return items[0];
            return FoldBalancedChoice(items, 0, uniqueCount);
        }
        if (a > b) (a, b) = (b, a);
        return Intern(PatternNodeKind.Choice, a, b, 0, -1, IsNullable(a) || IsNullable(b));
    }

    private int FoldBalancedChoice(List<int> items, int start, int count)
    {
        if (count == 1)
            return items[start];
        if (!CheckExecutionStack())
            return CompiledRelaxNgGrammar.NotAllowedId;
        int mid = count >> 1;
        int left = FoldBalancedChoice(items, start, mid);
        if (_limitExceeded)
            return CompiledRelaxNgGrammar.NotAllowedId;
        int right = FoldBalancedChoice(items, start + mid, count - mid);
        if (_limitExceeded)
            return CompiledRelaxNgGrammar.NotAllowedId;
        return Intern(PatternNodeKind.Choice, left, right, 0, -1, IsNullable(left) || IsNullable(right));
    }

    private void CollectChoiceItems(int rootId, List<int> items, HashSet<int> visited)
    {
        Stack<int> work = _choiceScratchStack ??= new Stack<int>(16);
        work.Clear();
        work.Push(rootId);
        while (work.Count > 0)
        {
            int id = work.Pop();
            if (!Tick())
            {
                work.Clear();
                return;
            }
            if (!visited.Add(id))
                continue;
            PatternNode n = GetNode(id);
            if (n.Kind == PatternNodeKind.Choice)
            {
                work.Push(n.Child2);
                work.Push(n.Child1);
            }
            else if (id != CompiledRelaxNgGrammar.NotAllowedId)
            {
                items.Add(id);
            }
        }
    }

    private int MakeGroup(int a, int b)
    {
        if (a == CompiledRelaxNgGrammar.NotAllowedId || b == CompiledRelaxNgGrammar.NotAllowedId)
            return CompiledRelaxNgGrammar.NotAllowedId;
        if (a == CompiledRelaxNgGrammar.EmptyId) return b;
        if (b == CompiledRelaxNgGrammar.EmptyId) return a;
        return Intern(PatternNodeKind.Group, a, b, 0, -1, IsNullable(a) && IsNullable(b));
    }

    private int MakeInterleave(int a, int b)
    {
        if (a == CompiledRelaxNgGrammar.NotAllowedId || b == CompiledRelaxNgGrammar.NotAllowedId)
            return CompiledRelaxNgGrammar.NotAllowedId;
        if (a == CompiledRelaxNgGrammar.EmptyId) return b;
        if (b == CompiledRelaxNgGrammar.EmptyId) return a;
        if (a > b) (a, b) = (b, a);
        return Intern(PatternNodeKind.Interleave, a, b, 0, -1, IsNullable(a) && IsNullable(b));
    }

    private int MakeOneOrMore(int a)
    {
        if (a is CompiledRelaxNgGrammar.NotAllowedId or CompiledRelaxNgGrammar.EmptyId)
            return a;
        return Intern(PatternNodeKind.OneOrMore, a, 0, 0, -1, IsNullable(a));
    }

    private int MakeAfter(int a, int b)
    {
        if (a == CompiledRelaxNgGrammar.NotAllowedId || b == CompiledRelaxNgGrammar.NotAllowedId)
            return CompiledRelaxNgGrammar.NotAllowedId;
        return Intern(PatternNodeKind.After, a, b, 0, -1, nullable: false);
    }

    private int Intern(PatternNodeKind kind, int c1, int c2, int aux, int defaultAttr, bool nullable)
    {
        if (_limitExceeded)
            return CompiledRelaxNgGrammar.NotAllowedId;
        var key = (kind, c1, c2, aux, defaultAttr);
        if (_intern.TryGetValue(key, out int id))
            return id;
        if (_derivedNodes.Count >= _options.MaxActiveDerivativeStates)
        {
            _limitExceeded = true;
            return CompiledRelaxNgGrammar.NotAllowedId;
        }
        id = _baseCount + _derivedNodes.Count;
        _derivedNodes.Add(new PatternNode { Kind = kind, Child1 = c1, Child2 = c2, AuxIndex = aux, DefaultAttrIndex = defaultAttr, Nullable = nullable });
        _intern[key] = id;
        return id;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool CheckExecutionStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            _limitExceeded = true;
            return false;
        }
        return true;
    }

    private bool Tick()
    {
        if (_limitExceeded)
            return false;
        _steps++;
        if (_steps > _options.MaxDerivativeSteps)
        {
            _limitExceeded = true;
            return false;
        }
        return true;
    }
}

internal sealed class RelaxNgValidationState : IDisposable
{
    private const int StackCharThreshold = 256;
    private const int MaxFramePoolSize = 64;
    private const int MaxCachedNames = 4096;

    [StructLayout(LayoutKind.Auto)]
    private readonly struct StagedAttribute(int prefixOff, int prefixLen, int localOff, int localLen, int valOff, int valLen, long offset)
    {
        internal readonly int PrefixOffset = prefixOff;
        internal readonly int PrefixLength = prefixLen;
        internal readonly int LocalOffset = localOff;
        internal readonly int LocalLength = localLen;
        internal readonly int ValueOffset = valOff;
        internal readonly int ValueLength = valLen;
        internal readonly long Offset = offset;
    }

    private sealed class ElementFrame
    {
        internal string Name { get; set; } = string.Empty;
        internal int SiblingIndex { get; set; }
        internal int SavedPatternId { get; set; }
        internal bool SkipSubtree { get; set; }
        internal Dictionary<(string Ns, string Local), int>? ChildCounts { get; set; }
    }

    private readonly CompiledRelaxNgGrammar _grammar;
    private readonly RelaxNgValidationOptions _options;
    private readonly RelaxNgDerivativeContext _engine;
    private readonly Utf8XmlNamespaceResolver _namespaces = new();
    private readonly List<ElementFrame> _stack = [with(16)];
    private readonly List<ElementFrame> _framePool = [with(16)];
    private readonly List<StagedAttribute> _pendingAttrs = [with(8)];
    private readonly List<RelaxNgDiagnostic> _diagnostics = [];
    private readonly List<RelaxNgDefaultAttribute> _defaultAttrs = [];
    private readonly Utf8LineTracker _lineTracker = new();
    private readonly Dictionary<string, string> _nameCache = [with(StringComparer.Ordinal)];
    private readonly Func<string, string?> _prefixLookup;

    private byte[]? _elemNameBuf;
    private int _pendingElemPrefixLen;
    private int _pendingElemLocalLen;
    private byte[]? _attrArena;
    private int _attrArenaUsed;
    private byte[]? _textUtf8;
    private int _textUtf8Len;
    private int _textCharCount;
    private byte[]? _cachedNsUtf8;
    private int _cachedNsUtf8Len;
    private string? _cachedNsString;

    private int _patternId;
    private bool _inStartTag;
    private bool _rootSeen;
    private bool _truncated;
    private bool _textAllWhitespace = true;
    private bool _hasText;
    private long _pendingElemOffset;
    private long _currentTokenOffset;
    private long _chunkBaseOffset;
    private long _readerObservedBytes;
    private bool _hasByteSource;

    internal RelaxNgValidationState(CompiledRelaxNgGrammar grammar, RelaxNgValidationOptions options)
    {
        _grammar = grammar;
        _options = options;
        _engine = new RelaxNgDerivativeContext(grammar, options);
        _patternId = grammar.StartPatternId;
        _prefixLookup = LookupPrefixString;
    }

    internal bool ShouldStopEarly => _truncated;

    internal void MarkHasByteSource() => _hasByteSource = true;

    internal void AdvanceChunkLineInfo(ReadOnlySpan<byte> chunk)
    {
        if (_options.CollectLineInfo)
            _lineTracker.AdvanceChunk(chunk);
        _chunkBaseOffset += chunk.Length;
    }

    internal void ConsumeToken(ref Utf8XmlReader reader, ReadOnlySpan<byte> currentChunk, long baseOffset)
    {
        if (_truncated)
            return;

        if (_options.CancellationToken.IsCancellationRequested)
        {
            EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", BuildPath(), baseOffset + reader.BytesConsumed, "rng-cancelled", currentChunk);
            _truncated = true;
            return;
        }

        _currentTokenOffset = baseOffset + reader.BytesConsumed;
        if (!_hasByteSource)
        {
            long tokenBytes = reader.PrefixByteLength + reader.LocalNameByteLength +
                (reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length) + 1L;
            _readerObservedBytes += tokenBytes;
            if (_readerObservedBytes > _options.MaxDocumentBytes)
            {
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.LimitExceeded,
                    string.Create(CultureInfo.InvariantCulture, $"XML reader input exceeded MaxDocumentBytes ({_options.MaxDocumentBytes})."),
                    BuildPath(),
                    _currentTokenOffset,
                    "stx-limit-max-document-bytes",
                    currentChunk);
                _truncated = true;
                return;
            }
        }
        XmlTokenType token = reader.TokenType;

        if (_inStartTag && token != XmlTokenType.Attribute)
            CommitStartTag(currentChunk);

        if (_truncated)
            return;

        switch (token)
        {
            case XmlTokenType.XmlDeclaration:
                if (_options.ReaderOptions.Version != XmlVersion.Xml11 && IsXml11Declaration(ref reader))
                    RecordFatalError(RelaxNgErrorCode.XmlSyntaxError, "XML 1.1 declaration requires XmlVersion.Xml11.", _currentTokenOffset, "xml-version", currentChunk);
                break;
            case XmlTokenType.StartElement:
                BeginStartTag(ref reader, _currentTokenOffset, currentChunk);
                break;
            case XmlTokenType.Attribute:
                BufferAttribute(ref reader, _currentTokenOffset);
                break;
            case XmlTokenType.EndElement:
                EndElement(currentChunk);
                break;
            case XmlTokenType.Text:
            case XmlTokenType.CData:
                AppendText(ref reader, isWhitespaceToken: false, currentChunk);
                break;
            case XmlTokenType.Whitespace:
                AppendText(ref reader, isWhitespaceToken: true, currentChunk);
                break;
        }
    }

    private static bool IsXml11Declaration(ref Utf8XmlReader reader)
    {
        if (!reader.HasValueSequence)
            return IsXml11DeclarationData(reader.ValueSpan);

        var seqReader = new SequenceReader<byte>(reader.ValueSequence);
        if (!seqReader.IsNext("version"u8, advancePast: true))
            return false;
        while (seqReader.TryPeek(out byte b) && b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            seqReader.Advance(1);
        if (!seqReader.TryRead(out byte eq) || eq != (byte)'=')
            return false;
        while (seqReader.TryPeek(out byte b) && b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            seqReader.Advance(1);
        if (!seqReader.TryRead(out byte q) || q is not ((byte)'"' or (byte)'\''))
            return false;
        return seqReader.TryRead(out byte v0) && v0 == (byte)'1' &&
               seqReader.TryRead(out byte v1) && v1 == (byte)'.' &&
               seqReader.TryRead(out byte v2) && v2 == (byte)'1' &&
               seqReader.TryRead(out byte v3) && v3 == q;
    }

    private static bool IsXml11DeclarationData(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("version"u8))
            return false;
        int i = 7;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i >= data.Length || data[i] != (byte)'=')
            return false;
        i++;
        while (i < data.Length && data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            i++;
        if (i + 4 >= data.Length)
            return false;
        byte q = data[i];
        if (q is not ((byte)'"' or (byte)'\''))
            return false;
        return data[i + 1] == (byte)'1' && data[i + 2] == (byte)'.' && data[i + 3] == (byte)'1' && data[i + 4] == q;
    }

    internal void RecordFatalError(RelaxNgErrorCode code, string message, long byteOffset, string rule, ReadOnlySpan<byte> currentChunk)
    {
        EmitDiagnostic(RelaxNgSeverity.Error, code, message, BuildPath(), byteOffset, rule, currentChunk);
        _truncated = true;
    }

    internal RelaxNgValidationResult Complete()
    {
        if (!_truncated)
        {
            if (_inStartTag)
                CommitStartTag([]);
            if (!_truncated && (!_rootSeen || !(_patternId == CompiledRelaxNgGrammar.EmptyId || _engine.IsNullable(_patternId))))
            {
                if (_engine.LimitExceeded)
                    EmitLimitExceeded(0, []);
                else if (!_rootSeen)
                    EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.MissingRequiredElement, "XML document has no root element matching the RELAX NG start pattern.", "/", 0, "rng-start", []);
                else
                    EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.MissingRequiredElement, "XML document ended before satisfying the RELAX NG schema.", "/", _chunkBaseOffset, "rng-end", []);
            }
        }

        if (_diagnostics.Count == 0 && !_truncated && _defaultAttrs.Count == 0)
            return RelaxNgValidationResult.Valid;
        return new RelaxNgValidationResult(_diagnostics, _truncated, _defaultAttrs.Count == 0 ? [] : _defaultAttrs);
    }

    public void Dispose()
    {
        byte[]? elemNameBuf = _elemNameBuf;
        _elemNameBuf = null;
        byte[]? attrArena = _attrArena;
        _attrArena = null;
        byte[]? textUtf8 = _textUtf8;
        _textUtf8 = null;
        byte[]? cachedNsUtf8 = _cachedNsUtf8;
        _cachedNsUtf8 = null;
        _cachedNsUtf8Len = 0;
        _cachedNsString = null;

        try { _namespaces.Dispose(); }
        finally
        {
            try { if (elemNameBuf is not null) ZeroingArrayPool.Return(elemNameBuf); }
            finally
            {
                try { if (attrArena is not null) ZeroingArrayPool.Return(attrArena); }
                finally
                {
                    try { if (textUtf8 is not null) ZeroingArrayPool.Return(textUtf8); }
                    finally
                    {
                        if (cachedNsUtf8 is not null) ZeroingArrayPool.Return(cachedNsUtf8);
                    }
                }
            }
        }
    }

    private void BeginStartTag(ref Utf8XmlReader reader, long offset, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count >= _options.MaxDepth)
        {
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"XML element nesting depth exceeded MaxDepth ({_options.MaxDepth})."),
                BuildPath(),
                offset,
                "stx-limit-max-depth",
                currentChunk);
            _truncated = true;
            return;
        }

        FlushTextBeforeChildElement(currentChunk);
        if (_truncated)
            return;

        _namespaces.PushScope();
        _inStartTag = true;
        _pendingElemOffset = offset;
        _pendingAttrs.Clear();
        _attrArenaUsed = 0;

        int prefixLen = reader.PrefixByteLength;
        int localLen = reader.LocalNameByteLength;
        int total = prefixLen + localLen;
        EnsureByteCapacity(ref _elemNameBuf, total, 0, 128);
        if (prefixLen > 0 && (!reader.TryCopyPrefixTo(_elemNameBuf.AsSpan(0, prefixLen), out int pw) || pw != prefixLen))
            throw new InvalidOperationException("Failed to copy element prefix.");
        if (localLen > 0 && (!reader.TryCopyLocalNameTo(_elemNameBuf.AsSpan(prefixLen, localLen), out int lw) || lw != localLen))
            throw new InvalidOperationException("Failed to copy element local name.");

        _pendingElemPrefixLen = prefixLen;
        _pendingElemLocalLen = localLen;
    }

    private void BufferAttribute(ref Utf8XmlReader reader, long offset)
    {
        int prefixLen = reader.PrefixByteLength;
        int localLen = reader.LocalNameByteLength;

        if (prefixLen == 0 && reader.LocalNameEquals(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8))
        {
            _ = _namespaces.DeclareAttributeValue([], ref reader);
            return;
        }
        if (prefixLen == 5 && reader.PrefixEquals(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8))
        {
            byte[]? rented = localLen > StackCharThreshold ? ArrayPool<byte>.Shared.Rent(localLen) : null;
            StackBuffer256<byte> localBufStorage = default;
            Span<byte> localBuf = rented is not null ? rented.AsSpan(0, localLen) : localBufStorage.AsSpan(localLen);
            try
            {
                if (!reader.TryCopyLocalNameTo(localBuf, out int lw) || lw != localLen)
                    throw new InvalidOperationException("Failed to copy namespace prefix.");
                _ = _namespaces.DeclareAttributeValue(localBuf, ref reader);
            }
            finally
            {
                if (rented is not null)
                    ZeroingArrayPool.Return(rented);
                else
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(localBufStorage.AsSpan(localLen));
            }
            return;
        }

        int rawValLen = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        int needed = prefixLen + localLen + rawValLen;
        EnsureByteCapacity(ref _attrArena, _attrArenaUsed + needed, _attrArenaUsed, 512);
        byte[] arena = _attrArena!;
        int prefixOff = _attrArenaUsed;
        if (prefixLen > 0 && (!reader.TryCopyPrefixTo(arena.AsSpan(prefixOff, prefixLen), out int pw) || pw != prefixLen))
            throw new InvalidOperationException("Failed to copy attribute prefix.");
        int localOff = prefixOff + prefixLen;
        if (localLen > 0 && (!reader.TryCopyLocalNameTo(arena.AsSpan(localOff, localLen), out int lw2) || lw2 != localLen))
            throw new InvalidOperationException("Failed to copy attribute local name.");
        int valOff = localOff + localLen;
        int valWritten = 0;
        if (rawValLen > 0 && !reader.TryCopyValueTo(arena.AsSpan(valOff, rawValLen), out valWritten))
            throw new InvalidOperationException("Failed to copy attribute value.");
        _attrArenaUsed = valOff + valWritten;
        _pendingAttrs.Add(new StagedAttribute(prefixOff, prefixLen, localOff, localLen, valOff, valWritten, offset));
    }

    private void CommitStartTag(ReadOnlySpan<byte> currentChunk)
    {
        _inStartTag = false;
        _rootSeen = true;

        ReadOnlySpan<byte> prefixUtf8 = _pendingElemPrefixLen > 0 ? _elemNameBuf.AsSpan(0, _pendingElemPrefixLen) : default;
        ReadOnlySpan<byte> localUtf8 = _elemNameBuf.AsSpan(_pendingElemPrefixLen, _pendingElemLocalLen);
        bool bound = _namespaces.TryLookupNamespace(prefixUtf8, isAttribute: false, out ReadOnlySpan<byte> nsUtf8);
        string ns = bound ? LookupNamespaceCached(nsUtf8) : string.Empty;
        string local = DecodeCachedName(localUtf8);

        int siblingIndex = 1;
        bool parentSkipped = false;
        if (_stack.Count > 0)
        {
            ElementFrame parent = _stack[^1];
            parentSkipped = parent.SkipSubtree;
            parent.ChildCounts ??= [];
            ref int prev = ref CollectionsMarshal.GetValueRefOrAddDefault(parent.ChildCounts, (ns, local), out _);
            siblingIndex = ++prev;
        }

        ElementFrame frame = RentFrame(local, siblingIndex, _patternId, parentSkipped);
        _stack.Add(frame);

        if (!bound)
        {
            EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{Encoding.UTF8.GetString(prefixUtf8)}' on element '{local}'.", BuildPath(), _pendingElemOffset, "xml-ns-prefix", currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        if (parentSkipped)
            return;

        int opened = _engine.StartTagOpen(_patternId, ns, local);
        if (_engine.LimitExceeded)
        {
            EmitLimitExceeded(_pendingElemOffset, currentChunk);
            return;
        }

        if (opened == CompiledRelaxNgGrammar.NotAllowedId)
        {
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.UnexpectedElement,
                $"Element '{FormatName(ns, local)}' is not allowed here.",
                BuildPath(),
                _pendingElemOffset,
                "rng-start-tag-open",
                currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        int cur = opened;
        HashSet<(string Ns, string Local)>? presentAttrs = _options.CollectInfosetAnnotations ? [] : null;
        byte[]? arena = _attrArena;

        for (int i = 0; i < _pendingAttrs.Count; i++)
        {
            StagedAttribute attr = _pendingAttrs[i];
            ReadOnlySpan<byte> apfx = attr.PrefixLength > 0 ? arena.AsSpan(attr.PrefixOffset, attr.PrefixLength) : default;
            ReadOnlySpan<byte> aloc = arena.AsSpan(attr.LocalOffset, attr.LocalLength);
            bool aBound = _namespaces.TryLookupNamespace(apfx, isAttribute: true, out ReadOnlySpan<byte> aNsUtf8);
            string aLocal = DecodeCachedName(aloc);
            if (!aBound)
            {
                EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{Encoding.UTF8.GetString(apfx)}' on attribute '{aLocal}'.", BuildPath() + "/@" + aLocal, attr.Offset, "xml-ns-prefix", currentChunk);
                frame.SkipSubtree = true;
                return;
            }

            string aNs = LookupNamespaceCached(aNsUtf8);
            string aVal = attr.ValueLength > 0 ? Encoding.UTF8.GetString(arena.AsSpan(attr.ValueOffset, attr.ValueLength)) : string.Empty;
            presentAttrs?.Add((aNs, aLocal));

            int next = _engine.AttDeriv(cur, aNs, aLocal, aVal, _prefixLookup);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(attr.Offset, currentChunk);
                return;
            }
            if (next == CompiledRelaxNgGrammar.NotAllowedId)
            {
                bool knownAttr = _engine.HasMatchingAttribute(cur, aNs, aLocal);
                if (_engine.LimitExceeded)
                {
                    EmitLimitExceeded(attr.Offset, currentChunk);
                    return;
                }
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    knownAttr ? RelaxNgErrorCode.InvalidAttributeValue : RelaxNgErrorCode.UnexpectedAttribute,
                    knownAttr
                        ? $"Attribute '{FormatName(aNs, aLocal)}' value '{Truncate(aVal)}' does not satisfy the RELAX NG pattern."
                        : $"Attribute '{FormatName(aNs, aLocal)}' is not allowed on element '{FormatName(ns, local)}'.",
                    BuildPath() + "/@" + aLocal,
                    attr.Offset,
                    knownAttr ? "rng-attr-value" : "rng-attr-unexpected",
                    currentChunk);
                frame.SkipSubtree = true;
                return;
            }
            cur = next;
        }

        int closed = _engine.StartTagClose(cur);
        if (_engine.LimitExceeded)
        {
            EmitLimitExceeded(_pendingElemOffset, currentChunk);
            return;
        }
        if (closed == CompiledRelaxNgGrammar.NotAllowedId)
        {
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.MissingRequiredAttribute,
                $"Element '{FormatName(ns, local)}' is missing one or more required attributes.",
                BuildPath(),
                _pendingElemOffset,
                "rng-start-tag-close",
                currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        if (presentAttrs is not null)
        {
            _engine.CollectDefaultAttributes(cur, presentAttrs, BuildPath(), _defaultAttrs);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_pendingElemOffset, currentChunk);
                return;
            }
        }

        _patternId = closed;
    }

    private void AppendText(ref Utf8XmlReader reader, bool isWhitespaceToken, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0 || _stack[^1].SkipSubtree)
            return;

        if (!reader.ValueIsEscaped && !reader.HasValueSequence)
        {
            ReadOnlySpan<byte> span = reader.ValueSpan;
            if (span.IsEmpty)
                return;

            int charCount = Ascii.IsValid(span) ? span.Length : Encoding.UTF8.GetCharCount(span);
            if (charCount > _options.MaxElementTextChars - _textCharCount)
            {
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.LimitExceeded,
                    string.Create(CultureInfo.InvariantCulture, $"Element text length exceeded MaxElementTextChars ({_options.MaxElementTextChars})."),
                    BuildPath(),
                    _currentTokenOffset,
                    "stx-limit-element-text",
                    currentChunk);
                _truncated = true;
                return;
            }

            _hasText = true;
            _textCharCount += charCount;
            if (!isWhitespaceToken && _textAllWhitespace && !XmlWhitespace.IsAllXmlWhitespace(span))
                _textAllWhitespace = false;

            byte sensitivity = _engine.GetTextSensitivity(_patternId);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            if (sensitivity != RelaxNgDerivativeContext.TextSensitivityNone)
            {
                int newLen = checked(_textUtf8Len + span.Length);
                EnsureByteCapacity(ref _textUtf8, newLen, _textUtf8Len, 256);
                span.CopyTo(_textUtf8.AsSpan(_textUtf8Len, span.Length));
                _textUtf8Len = newLen;
            }
            return;
        }

        long byteLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (byteLen == 0)
            return;

        // Worst-case UTF-8 is 3 bytes per UTF-16 code unit (BMP 3B/1, astral 4B/2); guard allocation before decoding.
        if (byteLen > ((long)_options.MaxElementTextChars - _textCharCount) * 3L)
        {
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Element text length exceeded MaxElementTextChars ({_options.MaxElementTextChars})."),
                BuildPath(),
                _currentTokenOffset,
                "stx-limit-element-text",
                currentChunk);
            _truncated = true;
            return;
        }

        string chunk = reader.GetString();
        if (chunk.Length == 0)
            return;
        if (chunk.Length > _options.MaxElementTextChars - _textCharCount)
        {
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Element text length exceeded MaxElementTextChars ({_options.MaxElementTextChars})."),
                BuildPath(),
                _currentTokenOffset,
                "stx-limit-element-text",
                currentChunk);
            _truncated = true;
            return;
        }

        _hasText = true;
        _textCharCount += chunk.Length;
        if (!isWhitespaceToken && _textAllWhitespace && !RelaxNgXmlTextHelpers.IsAllXmlWhitespace(chunk))
            _textAllWhitespace = false;

        byte slowSensitivity = _engine.GetTextSensitivity(_patternId);
        if (_engine.LimitExceeded)
        {
            EmitLimitExceeded(_currentTokenOffset, currentChunk);
            return;
        }
        if (slowSensitivity != RelaxNgDerivativeContext.TextSensitivityNone)
        {
            int utf8Count = Encoding.UTF8.GetByteCount(chunk);
            int newLen = checked(_textUtf8Len + utf8Count);
            EnsureByteCapacity(ref _textUtf8, newLen, _textUtf8Len, 256);
            _textUtf8Len += Encoding.UTF8.GetBytes(chunk, _textUtf8.AsSpan(_textUtf8Len, utf8Count));
        }
    }

    private void FlushTextBeforeChildElement(ReadOnlySpan<byte> currentChunk)
    {
        if (!_hasText)
            return;

        bool allWs = _textAllWhitespace;
        int utf8Len = _textUtf8Len;
        _textUtf8Len = 0;
        _textCharCount = 0;
        _hasText = false;
        _textAllWhitespace = true;

        if (_stack.Count == 0 || _stack[^1].SkipSubtree)
            return;

        byte sensitivity = _engine.GetTextSensitivity(_patternId);
        if (_engine.LimitExceeded)
        {
            EmitLimitExceeded(_currentTokenOffset, currentChunk);
            return;
        }
        if (allWs && (sensitivity & RelaxNgDerivativeContext.TextSensitivityNeedsExact) == 0)
        {
            if ((sensitivity & RelaxNgDerivativeContext.TextSensitivityCanMatch) == 0)
                return;
            int wsNext = _engine.ChildrenTextDeriv(_patternId, string.Empty, isAllWhitespace: true, _prefixLookup);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            if (wsNext == CompiledRelaxNgGrammar.NotAllowedId)
            {
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    RelaxNgErrorCode.ContentNotAllowed,
                    "Text content is not allowed in this element.",
                    BuildPath(),
                    _currentTokenOffset,
                    "rng-text",
                    currentChunk);
                _stack[^1].SkipSubtree = true;
                return;
            }
            _patternId = wsNext;
            return;
        }

        if (!allWs && (sensitivity & RelaxNgDerivativeContext.TextSensitivityCanMatch) == 0)
        {
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.ContentNotAllowed,
                "Text content is not allowed in this element.",
                BuildPath(),
                _currentTokenOffset,
                "rng-text",
                currentChunk);
            _stack[^1].SkipSubtree = true;
            return;
        }

        if ((sensitivity & RelaxNgDerivativeContext.TextSensitivityNeedsExact) == 0)
        {
            int anyTextNext = _engine.ChildrenTextDeriv(_patternId, string.Empty, isAllWhitespace: false, _prefixLookup);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            if (anyTextNext == CompiledRelaxNgGrammar.NotAllowedId)
            {
                bool allowsText = _engine.AllowsAnyText(_patternId);
                if (_engine.LimitExceeded)
                {
                    EmitLimitExceeded(_currentTokenOffset, currentChunk);
                    return;
                }
                string badText = allowsText && utf8Len > 0 ? Encoding.UTF8.GetString(_textUtf8!, 0, utf8Len) : string.Empty;
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    allowsText ? RelaxNgErrorCode.InvalidTextContent : RelaxNgErrorCode.ContentNotAllowed,
                    allowsText
                        ? $"Text content '{Truncate(badText)}' is not valid here."
                        : "Text content is not allowed in this element.",
                    BuildPath(),
                    _currentTokenOffset,
                    "rng-text",
                    currentChunk);
                _stack[^1].SkipSubtree = true;
                return;
            }
            _patternId = anyTextNext;
            return;
        }

        string text = utf8Len == 0 ? string.Empty : Encoding.UTF8.GetString(_textUtf8!, 0, utf8Len);
        int next = _engine.ChildrenTextDeriv(_patternId, text, allWs, _prefixLookup);
        if (_engine.LimitExceeded)
        {
            EmitLimitExceeded(_currentTokenOffset, currentChunk);
            return;
        }
        if (next == CompiledRelaxNgGrammar.NotAllowedId)
        {
            bool allowsText = _engine.AllowsAnyText(_patternId);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            EmitDiagnostic(
                RelaxNgSeverity.Error,
                allowsText ? RelaxNgErrorCode.InvalidTextContent : RelaxNgErrorCode.ContentNotAllowed,
                allowsText
                    ? $"Text content '{Truncate(text)}' is not valid here."
                    : "Text content is not allowed in this element.",
                BuildPath(),
                _currentTokenOffset,
                "rng-text",
                currentChunk);
            _stack[^1].SkipSubtree = true;
            return;
        }
        _patternId = next;
    }

    private void EndElement(ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0)
            return;

        ElementFrame frame = _stack[^1];
        string frameName = frame.Name;
        int savedPatternId = frame.SavedPatternId;
        bool skipSubtree = frame.SkipSubtree;

        if (!skipSubtree)
        {
            bool allWs = !_hasText || _textAllWhitespace;
            int utf8Len = _hasText ? _textUtf8Len : 0;
            _textUtf8Len = 0;
            _textCharCount = 0;
            _hasText = false;
            _textAllWhitespace = true;

            byte sensitivity = _engine.GetTextSensitivity(_patternId);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            int afterText;
            string? decodedText = null;

            if (allWs && (sensitivity & RelaxNgDerivativeContext.TextSensitivityNeedsExact) == 0)
            {
                afterText = (sensitivity & RelaxNgDerivativeContext.TextSensitivityCanMatch) == 0
                    ? _patternId
                    : _engine.ChildrenTextDeriv(_patternId, string.Empty, isAllWhitespace: true, _prefixLookup);
            }
            else if (!allWs && (sensitivity & RelaxNgDerivativeContext.TextSensitivityCanMatch) == 0)
            {
                afterText = CompiledRelaxNgGrammar.NotAllowedId;
            }
            else if ((sensitivity & RelaxNgDerivativeContext.TextSensitivityNeedsExact) == 0)
            {
                afterText = _engine.ChildrenTextDeriv(_patternId, string.Empty, isAllWhitespace: false, _prefixLookup);
            }
            else
            {
                decodedText = utf8Len == 0 ? string.Empty : Encoding.UTF8.GetString(_textUtf8!, 0, utf8Len);
                afterText = _engine.ChildrenTextDeriv(_patternId, decodedText, allWs, _prefixLookup);
            }

            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            if (afterText == CompiledRelaxNgGrammar.NotAllowedId)
            {
                bool allowsText = _engine.AllowsAnyText(_patternId);
                if (_engine.LimitExceeded)
                {
                    EmitLimitExceeded(_currentTokenOffset, currentChunk);
                    return;
                }
                string badText = allowsText
                    ? (decodedText ?? (utf8Len == 0 ? string.Empty : Encoding.UTF8.GetString(_textUtf8!, 0, utf8Len)))
                    : string.Empty;
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    allowsText ? RelaxNgErrorCode.InvalidTextContent : RelaxNgErrorCode.ContentNotAllowed,
                    allowsText
                        ? $"Text content '{Truncate(badText)}' in element '{frameName}' is invalid."
                        : $"Text content is not allowed inside element '{frameName}'.",
                    BuildPath(),
                    _currentTokenOffset,
                    "rng-text",
                    currentChunk);
                _patternId = CompiledRelaxNgGrammar.NotAllowedId;
            }
            else
            {
                int ended = _engine.EndTagDeriv(afterText);
                if (_engine.LimitExceeded)
                {
                    EmitLimitExceeded(_currentTokenOffset, currentChunk);
                    return;
                }
                if (ended == CompiledRelaxNgGrammar.NotAllowedId)
                {
                    EmitDiagnostic(
                        RelaxNgSeverity.Error,
                        RelaxNgErrorCode.MissingRequiredElement,
                        $"Element '{frameName}' ended with incomplete or invalid content.",
                        BuildPath(),
                        _currentTokenOffset,
                        "rng-end-tag",
                        currentChunk);
                }
                else
                {
                    _patternId = ended;
                }
            }
        }
        else
        {
            _textUtf8Len = 0;
            _textCharCount = 0;
            _hasText = false;
            _textAllWhitespace = true;
            _patternId = savedPatternId;
        }

        _stack.RemoveAt(_stack.Count - 1);
        ReturnFrame(frame);
        _namespaces.PopScope();
    }

    private string? LookupPrefixString(string prefix)
    {
        if (prefix.Length == 0)
        {
            if (_namespaces.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> defaultNs))
                return LookupNamespaceCached(defaultNs);
            return null;
        }

        byte[]? rented = null;
        int maxBytes = prefix.Length <= 85 ? 256 : Encoding.UTF8.GetByteCount(prefix);
        StackBuffer256<byte> bufStorage = default;
        Span<byte> buf = maxBytes <= 256
            ? bufStorage.AsSpan()
            : (rented = ArrayPool<byte>.Shared.Rent(maxBytes)).AsSpan(0, maxBytes);
        try
        {
            if (Utf8.FromUtf16(prefix.AsSpan(), buf, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                return null;
            if (_namespaces.TryLookupNamespace(buf[..written], isAttribute: false, out ReadOnlySpan<byte> nsBytes))
                return LookupNamespaceCached(nsBytes);
            return null;
        }
        finally
        {
            if (rented is not null)
                ZeroingArrayPool.Return(rented);
        }
    }

    private string LookupNamespaceCached(ReadOnlySpan<byte> nsUtf8)
    {
        if (nsUtf8.IsEmpty)
            return string.Empty;
        if (_cachedNsString is not null && nsUtf8.SequenceEqual(_cachedNsUtf8.AsSpan(0, _cachedNsUtf8Len)))
            return _cachedNsString;

        string decoded = DecodeCachedName(nsUtf8);
        EnsureByteCapacity(ref _cachedNsUtf8, nsUtf8.Length, 0, 128);
        nsUtf8.CopyTo(_cachedNsUtf8);
        _cachedNsUtf8Len = nsUtf8.Length;
        _cachedNsString = decoded;
        return decoded;
    }

    private string DecodeCachedName(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
            return string.Empty;
        if (utf8.Length > StackCharThreshold)
            return Encoding.UTF8.GetString(utf8);

        StackBuffer256<char> charsStorage = default;
        Span<char> chars = charsStorage.AsSpan(StackCharThreshold);
        if (Utf8.ToUtf16(utf8, chars, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
            return Encoding.UTF8.GetString(utf8);

        ReadOnlySpan<char> span = chars[..written];
        var lookup = _nameCache.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(span, out string? cached))
            return cached;

        string created = new(span);
        if (_nameCache.Count < MaxCachedNames)
            _nameCache[created] = created;
        return created;
    }

    private ElementFrame RentFrame(string localName, int siblingIndex, int savedPatternId, bool skipSubtree)
    {
        if (_framePool.Count > 0)
        {
            int last = _framePool.Count - 1;
            ElementFrame f = _framePool[last];
            _framePool.RemoveAt(last);
            f.Name = localName;
            f.SiblingIndex = siblingIndex;
            f.SavedPatternId = savedPatternId;
            f.SkipSubtree = skipSubtree;
            return f;
        }

        return new ElementFrame
        {
            Name = localName,
            SiblingIndex = siblingIndex,
            SavedPatternId = savedPatternId,
            SkipSubtree = skipSubtree,
        };
    }

    private void ReturnFrame(ElementFrame frame)
    {
        if (_framePool.Count >= MaxFramePoolSize)
            return;
        frame.Name = string.Empty;
        frame.SiblingIndex = 0;
        frame.SavedPatternId = 0;
        frame.SkipSubtree = false;
        frame.ChildCounts?.Clear();
        _framePool.Add(frame);
    }

    private void EmitLimitExceeded(long offset, ReadOnlySpan<byte> currentChunk)
    {
        EmitDiagnostic(
            RelaxNgSeverity.Error,
            RelaxNgErrorCode.LimitExceeded,
            "RELAX NG derivative evaluation exceeded configured MaxActiveDerivativeStates or MaxDerivativeSteps limit.",
            BuildPath(),
            offset,
            "stx-limit-derivative",
            currentChunk);
        _truncated = true;
    }

    private void EmitDiagnostic(
        RelaxNgSeverity severity,
        RelaxNgErrorCode code,
        string message,
        string path,
        long byteOffset,
        string rule,
        ReadOnlySpan<byte> currentChunk)
    {
        int line = 0;
        int col = 0;
        if (_options.CollectLineInfo && _hasByteSource)
        {
            (line, col) = _lineTracker.CurrentPosition;
            long delta = byteOffset - _chunkBaseOffset;
            if (delta > 0 && delta <= currentChunk.Length)
            {
                ReadOnlySpan<byte> slice = currentChunk[..(int)delta];
                int lastNl = slice.LastIndexOf((byte)'\n');
                if (lastNl < 0)
                {
                    col += slice.Length;
                }
                else
                {
                    line += slice[..(lastNl + 1)].Count((byte)'\n');
                    col = slice.Length - lastNl;
                }
            }
        }

        _diagnostics.Add(new RelaxNgDiagnostic(severity, code, message, line, col, byteOffset, path, rule));
        if (_diagnostics.Count >= _options.MaxDiagnostics)
            _truncated = true;
    }

    private string BuildPath()
    {
        if (_stack.Count == 0)
            return "/";
        var sb = new StringBuilder(_stack.Count * 16);
        for (int i = 0; i < _stack.Count; i++)
        {
            sb.Append('/').Append(_stack[i].Name).Append('[').Append(_stack[i].SiblingIndex).Append(']');
        }
        return sb.ToString();
    }

    private static string FormatName(string ns, string local) =>
        ns.Length == 0 ? local : $"{{{ns}}}{local}";

    private static string Truncate(string s) => s.Length <= 64 ? s : string.Concat(s.AsSpan(0, 61), "...");

    private static void EnsureByteCapacity(ref byte[]? buffer, int required, int preserveBytes, int minRent)
    {
        if (buffer is not null && buffer.Length >= required)
            return;
        int nextSize = Math.Max(minRent, required);
        byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
        if (buffer is not null)
        {
            if (preserveBytes > 0)
                buffer.AsSpan(0, preserveBytes).CopyTo(grown);
            ZeroingArrayPool.Return(buffer);
        }
        buffer = grown;
    }
}

internal static class RelaxNgStreamingRunner
{
    private const int DefaultBufferSize = 16 * 1024;

    internal static RelaxNgValidationResult ValidateSpan(
        CompiledRelaxNgGrammar grammar,
        ReadOnlySpan<byte> utf8Xml,
        RelaxNgValidationOptions options)
    {
        if (utf8Xml.Length > options.MaxDocumentBytes)
            return CreateLimitResult(options.MaxDocumentBytes);
        if (options.CancellationToken.IsCancellationRequested)
            return CreateCancelledResult();

        using var state = new RelaxNgValidationState(grammar, options);
        state.MarkHasByteSource();
        var reader = new Utf8XmlReader(utf8Xml, isFinalBlock: true, new Utf8XmlReaderState(options.ReaderOptions));
        try
        {
            while (!state.ShouldStopEarly && reader.Read())
                state.ConsumeToken(ref reader, utf8Xml, baseOffset: 0);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            (RelaxNgErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalError(code, ex.Message, reader.BytesConsumed, rule, utf8Xml);
        }
        return state.Complete();
    }

    internal static RelaxNgValidationResult ValidateReader(
        CompiledRelaxNgGrammar grammar,
        ref Utf8XmlReader reader,
        RelaxNgValidationOptions options)
    {
        if (options.CancellationToken.IsCancellationRequested)
            return CreateCancelledResult();

        using var state = new RelaxNgValidationState(grammar, options);
        try
        {
            if (reader.TokenType != XmlTokenType.None)
                state.ConsumeToken(ref reader, [], baseOffset: 0);
            while (!state.ShouldStopEarly && reader.Read())
                state.ConsumeToken(ref reader, [], baseOffset: 0);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            (RelaxNgErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalError(code, ex.Message, reader.BytesConsumed, rule, []);
        }
        return state.Complete();
    }

    internal static RelaxNgValidationResult ValidateStream(
        CompiledRelaxNgGrammar grammar,
        Stream utf8Xml,
        RelaxNgValidationOptions options)
    {
        if (options.CancellationToken.IsCancellationRequested)
            return CreateCancelledResult();

        using var state = new RelaxNgValidationState(grammar, options);
        state.MarkHasByteSource();
        var readerState = new Utf8XmlReaderState(options.ReaderOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        int buffered = 0;
        long totalConsumed = 0;
        XmlStreamingRetryState retryState = default;

        try
        {
            while (!state.ShouldStopEarly)
            {
                if (options.CancellationToken.IsCancellationRequested)
                {
                    state.RecordFatalError(RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", totalConsumed, "rng-cancelled", buffer.AsSpan(0, buffered));
                    break;
                }

                if (buffered == buffer.Length)
                {
                    long maxBuffer = Math.Min(options.MaxDocumentBytes, Array.MaxLength);
                    if (buffer.Length >= maxBuffer)
                    {
                        string limitMessage = buffer.Length >= options.MaxDocumentBytes
                            ? "Single XML token exceeds MaxDocumentBytes."
                            : "Single XML token exceeds maximum supported buffer size.";
                        state.RecordFatalError(RelaxNgErrorCode.LimitExceeded, limitMessage, totalConsumed, "stx-limit-max-document-bytes", buffer.AsSpan(0, buffered));
                        break;
                    }
                    int nextSize = (int)Math.Min(maxBuffer, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    ZeroingArrayPool.Return(buffer);
                    buffer = grown;
                }

                int read = utf8Xml.Read(buffer, buffered, buffer.Length - buffered);
                bool isFinal = read == 0;
                buffered += read;

                if (totalConsumed + buffered > options.MaxDocumentBytes)
                {
                    state.RecordFatalError(
                        RelaxNgErrorCode.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                        totalConsumed + buffered,
                        "stx-limit-max-document-bytes",
                        buffer.AsSpan(0, buffered));
                    break;
                }

                if (retryState.ShouldDefer(buffer.AsSpan(0, buffered), isFinal))
                    continue;

                int consumed = ProcessChunk(buffer.AsSpan(0, buffered), isFinal, totalConsumed, ref readerState, state);
                if (consumed > 0)
                {
                    state.AdvanceChunkLineInfo(buffer.AsSpan(0, consumed));
                    totalConsumed += consumed;
                    int leftover = buffered - consumed;
                    if (leftover > 0)
                        buffer.AsSpan(consumed, leftover).CopyTo(buffer);
                    buffered = leftover;
                }
                retryState.UpdateAfterPass(buffer.AsSpan(0, buffered), madeProgress: consumed > 0, isFinal, options.MaxDocumentBytes - totalConsumed);

                if (isFinal)
                    break;
            }
        }
        finally
        {
            ZeroingArrayPool.Return(buffer);
        }

        return state.Complete();
    }

    internal static async ValueTask<RelaxNgValidationResult> ValidateStreamAsync(
        CompiledRelaxNgGrammar grammar,
        Stream utf8Xml,
        RelaxNgValidationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.CancellationToken.IsCancellationRequested)
            return CreateCancelledResult();

        using var linkedCts = cancellationToken.CanBeCanceled && options.CancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, options.CancellationToken)
            : null;
        CancellationToken ct = linkedCts?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : options.CancellationToken);

        using var state = new RelaxNgValidationState(grammar, options);
        state.MarkHasByteSource();
        var readerState = new Utf8XmlReaderState(options.ReaderOptions);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(DefaultBufferSize);
        int buffered = 0;
        long totalConsumed = 0;
        XmlStreamingRetryState retryState = default;

        try
        {
            while (!state.ShouldStopEarly)
            {
                if (options.CancellationToken.IsCancellationRequested)
                {
                    state.RecordFatalError(RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", totalConsumed, "rng-cancelled", buffer.AsSpan(0, buffered));
                    break;
                }

                if (buffered == buffer.Length)
                {
                    long maxBuffer = Math.Min(options.MaxDocumentBytes, Array.MaxLength);
                    if (buffer.Length >= maxBuffer)
                    {
                        string limitMessage = buffer.Length >= options.MaxDocumentBytes
                            ? "Single XML token exceeds MaxDocumentBytes."
                            : "Single XML token exceeds maximum supported buffer size.";
                        state.RecordFatalError(RelaxNgErrorCode.LimitExceeded, limitMessage, totalConsumed, "stx-limit-max-document-bytes", buffer.AsSpan(0, buffered));
                        break;
                    }
                    int nextSize = (int)Math.Min(maxBuffer, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    ZeroingArrayPool.Return(buffer);
                    buffer = grown;
                }

                int read;
                try
                {
                    read = await utf8Xml.ReadAsync(buffer.AsMemory(buffered, buffer.Length - buffered), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && options.CancellationToken.IsCancellationRequested)
                {
                    state.RecordFatalError(RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", totalConsumed, "rng-cancelled", buffer.AsSpan(0, buffered));
                    break;
                }
                bool isFinal = read == 0;
                buffered += read;

                if (totalConsumed + buffered > options.MaxDocumentBytes)
                {
                    state.RecordFatalError(
                        RelaxNgErrorCode.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                        totalConsumed + buffered,
                        "stx-limit-max-document-bytes",
                        buffer.AsSpan(0, buffered));
                    break;
                }

                if (retryState.ShouldDefer(buffer.AsSpan(0, buffered), isFinal))
                    continue;

                int consumed = ProcessChunkCore(buffer.AsSpan(0, buffered), isFinal, totalConsumed, ref readerState, state, cancellationToken);
                if (consumed > 0)
                {
                    state.AdvanceChunkLineInfo(buffer.AsSpan(0, consumed));
                    totalConsumed += consumed;
                    int leftover = buffered - consumed;
                    if (leftover > 0)
                        buffer.AsSpan(consumed, leftover).CopyTo(buffer);
                    buffered = leftover;
                }
                retryState.UpdateAfterPass(buffer.AsSpan(0, buffered), madeProgress: consumed > 0, isFinal, options.MaxDocumentBytes - totalConsumed);

                if (isFinal)
                    break;
            }
        }
        finally
        {
            ZeroingArrayPool.Return(buffer);
        }

        return state.Complete();
    }

    internal static async ValueTask<RelaxNgValidationResult> ValidatePipeReaderAsync(
        CompiledRelaxNgGrammar grammar,
        PipeReader utf8Xml,
        RelaxNgValidationOptions options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.CancellationToken.IsCancellationRequested)
            return CreateCancelledResult();

        using var linkedCts = cancellationToken.CanBeCanceled && options.CancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, options.CancellationToken)
            : null;
        CancellationToken ct = linkedCts?.Token ?? (cancellationToken.CanBeCanceled ? cancellationToken : options.CancellationToken);

        using var state = new RelaxNgValidationState(grammar, options);
        state.MarkHasByteSource();
        var readerState = new Utf8XmlReaderState(options.ReaderOptions);
        long totalConsumed = 0;
        XmlStreamingRetryState retryState = default;

        while (!state.ShouldStopEarly)
        {
            ReadResult result;
            try
            {
                result = await utf8Xml.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && options.CancellationToken.IsCancellationRequested)
            {
                state.RecordFatalError(RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", totalConsumed, "rng-cancelled", []);
                break;
            }
            ReadOnlySequence<byte> buffer = result.Buffer;
            bool readActive = true;
            try
            {
                if (result.IsCanceled)
                {
                    readActive = false;
                    utf8Xml.AdvanceTo(buffer.Start);
                    if (!cancellationToken.IsCancellationRequested && options.CancellationToken.IsCancellationRequested)
                    {
                        state.RecordFatalError(RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", totalConsumed, "rng-cancelled", []);
                        break;
                    }
                    throw new OperationCanceledException(cancellationToken);
                }

                bool isFinal = result.IsCompleted;

                if (totalConsumed + buffer.Length > options.MaxDocumentBytes)
                {
                    readActive = false;
                    utf8Xml.AdvanceTo(buffer.End);
                    state.RecordFatalError(
                        RelaxNgErrorCode.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                        totalConsumed + buffer.Length,
                        "stx-limit-max-document-bytes",
                        []);
                    break;
                }

                if (retryState.ShouldDefer(in buffer, isFinal))
                {
                    readActive = false;
                    utf8Xml.AdvanceTo(buffer.Start, buffer.End);
                    continue;
                }

                long consumed = ProcessSequenceChunk(buffer, isFinal, totalConsumed, ref readerState, state, cancellationToken);
                SequencePosition consumedPos = buffer.GetPosition(consumed);
                if (consumed > 0)
                {
                    foreach (ReadOnlyMemory<byte> seg in buffer.Slice(0, consumedPos))
                        state.AdvanceChunkLineInfo(seg.Span);
                    totalConsumed += consumed;
                }
                ReadOnlySequence<byte> remaining = consumed > 0 ? buffer.Slice(consumedPos) : buffer;
                retryState.UpdateAfterPass(in remaining, madeProgress: consumed > 0, isFinal, options.MaxDocumentBytes - totalConsumed);

                readActive = false;
                utf8Xml.AdvanceTo(consumedPos, buffer.End);
                if (isFinal)
                    break;
            }
            finally
            {
                if (readActive)
                    utf8Xml.AdvanceTo(buffer.Start);
            }
        }

        return state.Complete();
    }

    private static int ProcessChunk(
        ReadOnlySpan<byte> span,
        bool isFinal,
        long baseOffset,
        ref Utf8XmlReaderState readerState,
        RelaxNgValidationState state) =>
        ProcessChunkCore(span, isFinal, baseOffset, ref readerState, state, CancellationToken.None);

    private static int ProcessChunkCore(
        ReadOnlySpan<byte> span,
        bool isFinal,
        long baseOffset,
        ref Utf8XmlReaderState readerState,
        RelaxNgValidationState state,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new Utf8XmlReader(span, isFinal, readerState);
        try
        {
            while (!state.ShouldStopEarly && reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                state.ConsumeToken(ref reader, span, baseOffset);
            }
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            (RelaxNgErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalError(code, ex.Message, baseOffset + reader.BytesConsumed, rule, span);
        }
        readerState = reader.CurrentState;
        return (int)reader.BytesConsumed;
    }

    private static long ProcessSequenceChunk(
        ReadOnlySequence<byte> sequence,
        bool isFinal,
        long baseOffset,
        ref Utf8XmlReaderState readerState,
        RelaxNgValidationState state,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[]? rentedLinear = null;
        try
        {
            ReadOnlySpan<byte> singleSpan;
            if (sequence.IsSingleSegment)
            {
                singleSpan = sequence.FirstSpan;
            }
            else if (sequence.Length <= 256 * 1024)
            {
                rentedLinear = ArrayPool<byte>.Shared.Rent((int)sequence.Length);
                sequence.CopyTo(rentedLinear);
                singleSpan = rentedLinear.AsSpan(0, (int)sequence.Length);
            }
            else
            {
                singleSpan = [];
            }

            var reader = new Utf8XmlReader(sequence, isFinal, readerState);
            try
            {
                while (!state.ShouldStopEarly && reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    state.ConsumeToken(ref reader, singleSpan, baseOffset);
                }
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException or OverflowException)
            {
                (RelaxNgErrorCode code, string rule) = ClassifyReaderError(ex);
                state.RecordFatalError(code, ex.Message, baseOffset + reader.BytesConsumed, rule, singleSpan);
            }
            readerState = reader.CurrentState;
            return reader.BytesConsumed;
        }
        finally
        {
            if (rentedLinear is not null)
                ZeroingArrayPool.Return(rentedLinear);
        }
    }

    private static (RelaxNgErrorCode Code, string Rule) ClassifyReaderError(Exception ex)
    {
        if (ex is XmlProcessingException xpe &&
            xpe.FailureKind is XmlProcessingFailureKind.MaxDepthExceeded or XmlProcessingFailureKind.MaxNameLengthExceeded or XmlProcessingFailureKind.MaxAttributesExceeded or XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded)
        {
            return (RelaxNgErrorCode.LimitExceeded, "stx-limit-reader");
        }
        return (RelaxNgErrorCode.XmlSyntaxError, "xml-well-formed");
    }

    private static RelaxNgValidationResult CreateLimitResult(long maxBytes) =>
        new([
            new RelaxNgDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({maxBytes})."),
                line: 0,
                column: 0,
                byteOffset: 0,
                path: "/",
                rule: "stx-limit-max-document-bytes"),
        ]);

    private static RelaxNgValidationResult CreateCancelledResult() =>
        new([
            new RelaxNgDiagnostic(
                RelaxNgSeverity.Error,
                RelaxNgErrorCode.Cancelled,
                "RELAX NG validation was cancelled.",
                line: 0,
                column: 0,
                byteOffset: 0,
                path: "/",
                rule: "rng-cancelled"),
        ]);
}
