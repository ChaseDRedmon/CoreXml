using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using System.Text;

namespace System.Text.Xml.RelaxNg.Internal;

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

    private readonly CompiledRelaxNgGrammar _grammar;
    private readonly RelaxNgValidationOptions _options;
    private readonly int _baseCount;
    private readonly List<PatternNode> _derivedNodes = [];
    private readonly Dictionary<(PatternNodeKind, int, int, int, int), int> _intern = [];
    private readonly Dictionary<(OpKind, int, string?, string?), int> _memo = [];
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
        return node.Kind == PatternNodeKind.Ref ? IsNullable(_grammar.DefPatternIds[node.AuxIndex]) : node.Nullable;
    }

    internal int StartTagOpen(int p, string ns, string local)
    {
        var key = (OpKind.StartTagOpen, p, ns, local);
        if (_memo.TryGetValue(key, out int cached))
            return cached;

        if (!Tick())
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
        if (_limitExceeded)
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
        var key = (OpKind.StartTagClose, p, (string?)null, (string?)null);
        if (_memo.TryGetValue(key, out int cached))
            return cached;

        if (!Tick())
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
        if (_limitExceeded)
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
        var key = (OpKind.EndTag, p, (string?)null, (string?)null);
        if (_memo.TryGetValue(key, out int cached))
            return cached;

        if (!Tick())
            return CompiledRelaxNgGrammar.NotAllowedId;

        PatternNode node = GetNode(p);
        int result = node.Kind switch
        {
            PatternNodeKind.Choice => MakeChoice(EndTagDeriv(node.Child1), EndTagDeriv(node.Child2)),
            PatternNodeKind.After => IsNullable(node.Child1) ? node.Child2 : CompiledRelaxNgGrammar.NotAllowedId,
            _ => CompiledRelaxNgGrammar.NotAllowedId,
        };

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
        if (!visited.Add(p))
            return false;
        PatternNode node = GetNode(p);
        return node.Kind switch
        {
            PatternNodeKind.Text or PatternNodeKind.Data or PatternNodeKind.DataExcept or PatternNodeKind.Value or PatternNodeKind.List => true,
            PatternNodeKind.After or PatternNodeKind.OneOrMore => AllowsAnyTextCore(node.Child1, visited),
            PatternNodeKind.Choice or PatternNodeKind.Group or PatternNodeKind.Interleave =>
                AllowsAnyTextCore(node.Child1, visited) || AllowsAnyTextCore(node.Child2, visited),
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
        if (!Tick())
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
        if (!Tick())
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
        if (!Tick())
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
            var items = new List<int>(8);
            var visited = new HashSet<int>();
            CollectChoiceItems(a, items, visited);
            CollectChoiceItems(b, items, visited);
            if (_limitExceeded)
                return CompiledRelaxNgGrammar.NotAllowedId;
            items.Sort();
            int acc = CompiledRelaxNgGrammar.NotAllowedId;
            int prev = -1;
            for (int i = 0; i < items.Count; i++)
            {
                int cur = items[i];
                if (cur == prev || cur == CompiledRelaxNgGrammar.NotAllowedId)
                    continue;
                prev = cur;
                acc = acc == CompiledRelaxNgGrammar.NotAllowedId
                    ? cur
                    : Intern(PatternNodeKind.Choice, acc, cur, 0, -1, IsNullable(acc) || IsNullable(cur));
            }
            return acc;
        }
        if (a > b) (a, b) = (b, a);
        return Intern(PatternNodeKind.Choice, a, b, 0, -1, IsNullable(a) || IsNullable(b));
    }

    private void CollectChoiceItems(int id, List<int> items, HashSet<int> visited)
    {
        if (!Tick() || !visited.Add(id))
            return;
        PatternNode n = GetNode(id);
        if (n.Kind == PatternNodeKind.Choice)
        {
            CollectChoiceItems(n.Child1, items, visited);
            CollectChoiceItems(n.Child2, items, visited);
        }
        else if (id != CompiledRelaxNgGrammar.NotAllowedId)
        {
            items.Add(id);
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
        internal Dictionary<string, int>? ChildCounts { get; set; }
    }

    private readonly CompiledRelaxNgGrammar _grammar;
    private readonly RelaxNgValidationOptions _options;
    private readonly RelaxNgDerivativeContext _engine;
    private readonly Utf8XmlNamespaceResolver _namespaces = new();
    private readonly List<ElementFrame> _stack = new(16);
    private readonly List<StagedAttribute> _pendingAttrs = new(8);
    private readonly List<RelaxNgDiagnostic> _diagnostics = [];
    private readonly List<RelaxNgDefaultAttribute> _defaultAttrs = [];
    private readonly Utf8LineTracker _lineTracker = new();
    private readonly StringBuilder _textBuffer = new();
    private readonly Func<string, string?> _prefixLookup;

    private byte[]? _elemNameBuf;
    private int _pendingElemPrefixLen;
    private int _pendingElemLocalLen;
    private byte[]? _attrArena;
    private int _attrArenaUsed;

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
                CommitStartTag(ReadOnlySpan<byte>.Empty);
            if (!_truncated && (!_rootSeen || !(_patternId == CompiledRelaxNgGrammar.EmptyId || _engine.IsNullable(_patternId))))
            {
                if (_engine.LimitExceeded)
                    EmitLimitExceeded(0, ReadOnlySpan<byte>.Empty);
                else if (!_rootSeen)
                    EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.MissingRequiredElement, "XML document has no root element matching the RELAX NG start pattern.", "/", 0, "rng-start", ReadOnlySpan<byte>.Empty);
                else
                    EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.MissingRequiredElement, "XML document ended before satisfying the RELAX NG schema.", "/", _chunkBaseOffset, "rng-end", ReadOnlySpan<byte>.Empty);
            }
        }

        if (_diagnostics.Count == 0 && !_truncated && _defaultAttrs.Count == 0)
            return RelaxNgValidationResult.Valid;
        return new RelaxNgValidationResult(_diagnostics, _truncated, _defaultAttrs.Count == 0 ? [] : _defaultAttrs);
    }

    public void Dispose()
    {
        _namespaces.Dispose();
        if (_elemNameBuf is not null)
        {
            ArrayPool<byte>.Shared.Return(_elemNameBuf);
            _elemNameBuf = null;
        }
        if (_attrArena is not null)
        {
            ArrayPool<byte>.Shared.Return(_attrArena);
            _attrArena = null;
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

        if (prefixLen == 0 && localLen == 5)
        {
            Span<byte> buf = stackalloc byte[5];
            if (reader.TryCopyLocalNameTo(buf, out int w) && w == 5 && buf.SequenceEqual(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8))
            {
                _ = _namespaces.DeclareAttributeValue(ReadOnlySpan<byte>.Empty, ref reader);
                return;
            }
        }
        else if (prefixLen == 5)
        {
            Span<byte> buf = stackalloc byte[5];
            if (reader.TryCopyPrefixTo(buf, out int w) && w == 5 && buf.SequenceEqual(Utf8XmlNamespaceResolver.XmlnsPrefixUtf8))
            {
                byte[]? rented = localLen > StackCharThreshold ? ArrayPool<byte>.Shared.Rent(localLen) : null;
                Span<byte> localBuf = rented is not null ? rented.AsSpan(0, localLen) : stackalloc byte[localLen];
                try
                {
                    if (!reader.TryCopyLocalNameTo(localBuf, out int lw) || lw != localLen)
                        throw new InvalidOperationException("Failed to copy namespace prefix.");
                    _ = _namespaces.DeclareAttributeValue(localBuf, ref reader);
                }
                finally
                {
                    if (rented is not null)
                        ArrayPool<byte>.Shared.Return(rented);
                }
                return;
            }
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
        string ns = bound ? Encoding.UTF8.GetString(nsUtf8) : string.Empty;
        string local = Encoding.UTF8.GetString(localUtf8);
        string displayName = ns.Length == 0 ? local : $"{{{ns}}}{local}";

        int siblingIndex = 1;
        if (_stack.Count > 0)
        {
            ElementFrame parent = _stack[^1];
            parent.ChildCounts ??= new Dictionary<string, int>(StringComparer.Ordinal);
            parent.ChildCounts.TryGetValue(displayName, out int prev);
            siblingIndex = prev + 1;
            parent.ChildCounts[displayName] = siblingIndex;
        }

        bool parentSkipped = _stack.Count > 0 && _stack[^1].SkipSubtree;
        var frame = new ElementFrame
        {
            Name = local,
            SiblingIndex = siblingIndex,
            SavedPatternId = _patternId,
            SkipSubtree = parentSkipped,
        };
        _stack.Add(frame);

        if (!bound)
        {
            EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{Encoding.UTF8.GetString(prefixUtf8)}' on element '{local}'.", BuildPath(), _pendingElemOffset, "xml-ns-prefix", currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        if (parentSkipped)
            return;

        string currentPath = BuildPath();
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
                $"Element '{displayName}' is not allowed here.",
                currentPath,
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
            string aLocal = Encoding.UTF8.GetString(aloc);
            if (!aBound)
            {
                EmitDiagnostic(RelaxNgSeverity.Error, RelaxNgErrorCode.XmlSyntaxError, $"Unbound XML namespace prefix '{Encoding.UTF8.GetString(apfx)}' on attribute '{aLocal}'.", currentPath + "/@" + aLocal, attr.Offset, "xml-ns-prefix", currentChunk);
                frame.SkipSubtree = true;
                return;
            }

            string aNs = Encoding.UTF8.GetString(aNsUtf8);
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
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    knownAttr ? RelaxNgErrorCode.InvalidAttributeValue : RelaxNgErrorCode.UnexpectedAttribute,
                    knownAttr
                        ? $"Attribute '{FormatName(aNs, aLocal)}' value '{aVal}' does not satisfy the RELAX NG pattern."
                        : $"Attribute '{FormatName(aNs, aLocal)}' is not allowed on element '{displayName}'.",
                    currentPath + "/@" + aLocal,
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
                $"Element '{displayName}' is missing one or more required attributes.",
                currentPath,
                _pendingElemOffset,
                "rng-start-tag-close",
                currentChunk);
            frame.SkipSubtree = true;
            return;
        }

        if (presentAttrs is not null)
            _engine.CollectDefaultAttributes(cur, presentAttrs, currentPath, _defaultAttrs);

        _patternId = closed;
    }

    private void AppendText(ref Utf8XmlReader reader, bool isWhitespaceToken, ReadOnlySpan<byte> currentChunk)
    {
        if (_stack.Count == 0 || _stack[^1].SkipSubtree)
            return;

        long byteLen = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (byteLen == 0)
            return;

        // Worst-case UTF-8 is 3 bytes per UTF-16 code unit (BMP 3B/1, astral 4B/2); guard allocation before decoding.
        if (byteLen > ((long)_options.MaxElementTextChars - _textBuffer.Length) * 3L)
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
        if ((long)_textBuffer.Length + chunk.Length > _options.MaxElementTextChars)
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
        if (!isWhitespaceToken && _textAllWhitespace && !RelaxNgXmlTextHelpers.IsAllXmlWhitespace(chunk))
            _textAllWhitespace = false;
        _textBuffer.Append(chunk);
    }

    private void FlushTextBeforeChildElement(ReadOnlySpan<byte> currentChunk)
    {
        if (!_hasText)
            return;

        string text = _textBuffer.ToString();
        bool allWs = _textAllWhitespace;
        _textBuffer.Clear();
        _hasText = false;
        _textAllWhitespace = true;

        if (_stack.Count == 0 || _stack[^1].SkipSubtree)
            return;

        int next = _engine.ChildrenTextDeriv(_patternId, text, allWs, _prefixLookup);
        if (_engine.LimitExceeded)
        {
            EmitLimitExceeded(_currentTokenOffset, currentChunk);
            return;
        }
        if (next == CompiledRelaxNgGrammar.NotAllowedId)
        {
            bool allowsText = _engine.AllowsAnyText(_patternId);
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
        string path = BuildPath();

        if (!frame.SkipSubtree)
        {
            string text = _hasText ? _textBuffer.ToString() : string.Empty;
            bool allWs = !_hasText || _textAllWhitespace;
            _textBuffer.Clear();
            _hasText = false;
            _textAllWhitespace = true;

            int afterText = _engine.ChildrenTextDeriv(_patternId, text, allWs, _prefixLookup);
            if (_engine.LimitExceeded)
            {
                EmitLimitExceeded(_currentTokenOffset, currentChunk);
                return;
            }
            if (afterText == CompiledRelaxNgGrammar.NotAllowedId)
            {
                bool allowsText = _engine.AllowsAnyText(_patternId);
                EmitDiagnostic(
                    RelaxNgSeverity.Error,
                    allowsText ? RelaxNgErrorCode.InvalidTextContent : RelaxNgErrorCode.ContentNotAllowed,
                    allowsText
                        ? $"Text content '{Truncate(text)}' in element '{frame.Name}' is invalid."
                        : $"Text content is not allowed inside element '{frame.Name}'.",
                    path,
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
                        $"Element '{frame.Name}' ended with incomplete or invalid content.",
                        path,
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
            _textBuffer.Clear();
            _hasText = false;
            _textAllWhitespace = true;
            _patternId = frame.SavedPatternId;
        }

        _stack.RemoveAt(_stack.Count - 1);
        _namespaces.PopScope();
    }

    private string? LookupPrefixString(string prefix)
    {
        ReadOnlySpan<byte> prefixBytes = prefix.Length == 0 ? default : Encoding.UTF8.GetBytes(prefix);
        if (_namespaces.TryLookupNamespace(prefixBytes, isAttribute: false, out ReadOnlySpan<byte> nsBytes))
            return Encoding.UTF8.GetString(nsBytes);
        return null;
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
            ArrayPool<byte>.Shared.Return(buffer);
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
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
                state.ConsumeToken(ref reader, ReadOnlySpan<byte>.Empty, baseOffset: 0);
            while (!state.ShouldStopEarly && reader.Read())
                state.ConsumeToken(ref reader, ReadOnlySpan<byte>.Empty, baseOffset: 0);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
        {
            (RelaxNgErrorCode code, string rule) = ClassifyReaderError(ex);
            state.RecordFatalError(code, ex.Message, reader.BytesConsumed, rule, ReadOnlySpan<byte>.Empty);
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
                    if (buffer.Length >= options.MaxDocumentBytes)
                    {
                        state.RecordFatalError(RelaxNgErrorCode.LimitExceeded, "Single XML token exceeds MaxDocumentBytes.", totalConsumed, "stx-limit-max-document-bytes", buffer.AsSpan(0, buffered));
                        break;
                    }
                    int nextSize = (int)Math.Min(options.MaxDocumentBytes, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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

                if (isFinal)
                    break;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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
                    if (buffer.Length >= options.MaxDocumentBytes)
                    {
                        state.RecordFatalError(RelaxNgErrorCode.LimitExceeded, "Single XML token exceeds MaxDocumentBytes.", totalConsumed, "stx-limit-max-document-bytes", buffer.AsSpan(0, buffered));
                        break;
                    }
                    int nextSize = (int)Math.Min(options.MaxDocumentBytes, (long)buffer.Length * 2);
                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, buffered).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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

                if (isFinal)
                    break;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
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

        while (!state.ShouldStopEarly)
        {
            ReadResult result;
            try
            {
                result = await utf8Xml.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && options.CancellationToken.IsCancellationRequested)
            {
                state.RecordFatalError(RelaxNgErrorCode.Cancelled, "RELAX NG validation was cancelled.", totalConsumed, "rng-cancelled", ReadOnlySpan<byte>.Empty);
                break;
            }
            ReadOnlySequence<byte> buffer = result.Buffer;
            bool isFinal = result.IsCompleted;

            if (totalConsumed + buffer.Length > options.MaxDocumentBytes)
            {
                utf8Xml.AdvanceTo(buffer.End);
                state.RecordFatalError(
                    RelaxNgErrorCode.LimitExceeded,
                    string.Create(CultureInfo.InvariantCulture, $"XML document exceeded MaxDocumentBytes ({options.MaxDocumentBytes})."),
                    totalConsumed + buffer.Length,
                    "stx-limit-max-document-bytes",
                    ReadOnlySpan<byte>.Empty);
                break;
            }

            long consumed = ProcessSequenceChunk(buffer, isFinal, totalConsumed, ref readerState, state);
            SequencePosition consumedPos = buffer.GetPosition(consumed);
            if (consumed > 0)
            {
                foreach (ReadOnlyMemory<byte> seg in buffer.Slice(0, consumedPos))
                    state.AdvanceChunkLineInfo(seg.Span);
                totalConsumed += consumed;
            }

            utf8Xml.AdvanceTo(consumedPos, buffer.End);
            if (isFinal)
                break;
        }

        return state.Complete();
    }

    private static int ProcessChunk(
        ReadOnlySpan<byte> span,
        bool isFinal,
        long baseOffset,
        ref Utf8XmlReaderState readerState,
        RelaxNgValidationState state)
    {
        var reader = new Utf8XmlReader(span, isFinal, readerState);
        try
        {
            while (!state.ShouldStopEarly && reader.Read())
                state.ConsumeToken(ref reader, span, baseOffset);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
        RelaxNgValidationState state)
    {
        byte[]? rentedLinear = null;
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
            singleSpan = ReadOnlySpan<byte>.Empty;
        }

        try
        {
            var reader = new Utf8XmlReader(sequence, isFinal, readerState);
            try
            {
                while (!state.ShouldStopEarly && reader.Read())
                    state.ConsumeToken(ref reader, singleSpan, baseOffset);
            }
            catch (Exception ex) when (ex is XmlProcessingException or FormatException or InvalidOperationException)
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
                ArrayPool<byte>.Shared.Return(rentedLinear);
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
