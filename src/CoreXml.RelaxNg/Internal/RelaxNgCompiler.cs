using System.Globalization;

namespace CoreXml.RelaxNg.Internal;

internal enum PatternNodeKind : byte
{
    NotAllowed = 0,
    Empty = 1,
    Text = 2,
    Element = 3,
    Attribute = 4,
    List = 5,
    Data = 6,
    DataExcept = 7,
    Value = 8,
    OneOrMore = 9,
    Choice = 10,
    Group = 11,
    Interleave = 12,
    After = 13,
    Ref = 14,
}

internal abstract class CompiledNameClass
{
    internal abstract bool Matches(string ns, string local);
    internal abstract bool IsInfinite { get; }
    internal abstract bool ContainsFiniteNameOutsideExcept();
    internal abstract bool Overlaps(CompiledNameClass other);
    internal abstract bool CoversAll();
    internal abstract bool CoversNamespace(string namespaceUri);
    internal abstract void CollectExactNames(List<(string Ns, string Local)> names);

    internal static CompiledNameClass FromAst(NameClassAst ast, int maxDepth = 128, int depth = 0)
    {
        if (depth > maxDepth)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Name class nesting depth exceeded limit ({maxDepth})."),
                RelaxNgErrorCode.LimitExceeded);
        }

        return ast switch
        {
            AnyNameClassAst any => new AnyNameClass(any.Except is null ? null : FromAst(any.Except, maxDepth, depth + 1)),
            NsNameClassAst ns => new NsNameClass(ns.NamespaceUri, ns.Except is null ? null : FromAst(ns.Except, maxDepth, depth + 1)),
            ExactNameClassAst ex => new ExactNameClass(ex.NamespaceUri, ex.LocalName),
            ChoiceNameClassAst ch => new ChoiceNameClass(FromAst(ch.Left, maxDepth, depth + 1), FromAst(ch.Right, maxDepth, depth + 1)),
            _ => throw new RelaxNgException($"Unsupported name class node {ast.GetType().Name}."),
        };
    }
}

internal sealed class AnyNameClass(CompiledNameClass? except) : CompiledNameClass
{
    internal CompiledNameClass? Except { get; } = except;
    internal override bool IsInfinite => true;
    internal override bool ContainsFiniteNameOutsideExcept() => false;
    internal override bool Matches(string ns, string local) => Except is null || !Except.Matches(ns, local);
    internal override bool CoversAll() => Except is null;
    internal override bool CoversNamespace(string namespaceUri) => Except is null;
    internal override bool Overlaps(CompiledNameClass other) =>
        other switch
        {
            ExactNameClass ex => Matches(ex.NamespaceUri, ex.LocalName),
            NsNameClass ns => Except is null || !Except.CoversNamespace(ns.NamespaceUri),
            ChoiceNameClass ch => Overlaps(ch.Left) || Overlaps(ch.Right),
            _ => true,
        };
    internal override void CollectExactNames(List<(string Ns, string Local)> names) { }
}

internal sealed class NsNameClass(string namespaceUri, CompiledNameClass? except) : CompiledNameClass
{
    internal string NamespaceUri { get; } = namespaceUri;
    internal CompiledNameClass? Except { get; } = except;
    internal override bool IsInfinite => true;
    internal override bool ContainsFiniteNameOutsideExcept() => false;
    internal override bool Matches(string ns, string local) =>
        string.Equals(ns, NamespaceUri, StringComparison.Ordinal) && (Except is null || !Except.Matches(ns, local));
    internal override bool CoversAll() => false;
    internal override bool CoversNamespace(string namespaceUri) =>
        string.Equals(NamespaceUri, namespaceUri, StringComparison.Ordinal) && Except is null;
    internal override bool Overlaps(CompiledNameClass other) =>
        other switch
        {
            ExactNameClass ex => Matches(ex.NamespaceUri, ex.LocalName),
            NsNameClass ns => string.Equals(NamespaceUri, ns.NamespaceUri, StringComparison.Ordinal),
            AnyNameClass any => any.Overlaps(this),
            ChoiceNameClass ch => Overlaps(ch.Left) || Overlaps(ch.Right),
            _ => false,
        };
    internal override void CollectExactNames(List<(string Ns, string Local)> names) { }
}

internal sealed class ExactNameClass(string namespaceUri, string localName) : CompiledNameClass
{
    internal string NamespaceUri { get; } = namespaceUri;
    internal string LocalName { get; } = localName;
    internal override bool IsInfinite => false;
    internal override bool ContainsFiniteNameOutsideExcept() => true;
    internal override bool Matches(string ns, string local) =>
        string.Equals(ns, NamespaceUri, StringComparison.Ordinal) && string.Equals(local, LocalName, StringComparison.Ordinal);
    internal override bool CoversAll() => false;
    internal override bool CoversNamespace(string namespaceUri) => false;
    internal override bool Overlaps(CompiledNameClass other) => other.Matches(NamespaceUri, LocalName);
    internal override void CollectExactNames(List<(string Ns, string Local)> names) => names.Add((NamespaceUri, LocalName));
}

internal sealed class ChoiceNameClass(CompiledNameClass left, CompiledNameClass right) : CompiledNameClass
{
    internal CompiledNameClass Left { get; } = left;
    internal CompiledNameClass Right { get; } = right;
    internal override bool IsInfinite => Left.IsInfinite || Right.IsInfinite;
    internal override bool ContainsFiniteNameOutsideExcept() => Left.ContainsFiniteNameOutsideExcept() || Right.ContainsFiniteNameOutsideExcept();
    internal override bool Matches(string ns, string local) => Left.Matches(ns, local) || Right.Matches(ns, local);
    internal override bool CoversAll() => Left.CoversAll() || Right.CoversAll();
    internal override bool CoversNamespace(string namespaceUri) => Left.CoversNamespace(namespaceUri) || Right.CoversNamespace(namespaceUri);
    internal override bool Overlaps(CompiledNameClass other) => Left.Overlaps(other) || Right.Overlaps(other);
    internal override void CollectExactNames(List<(string Ns, string Local)> names)
    {
        Left.CollectExactNames(names);
        Right.CollectExactNames(names);
    }
}

internal readonly struct PatternNode
{
    internal PatternNodeKind Kind { get; init; }
    internal int Child1 { get; init; }
    internal int Child2 { get; init; }
    internal bool Nullable { get; init; }
    internal int AuxIndex { get; init; } // NameClass index, Datatype index, Value index, or Ref target index
    internal int DefaultAttrIndex { get; init; } // -1 if none
}

internal sealed class ValueEntry(
    CompiledDatatype datatype,
    string lexical,
    DatatypeValue parsed,
    Dictionary<string, string>? prefixBindings)
{
    internal CompiledDatatype Datatype { get; } = datatype;
    internal string Lexical { get; } = lexical;
    internal DatatypeValue Parsed { get; } = parsed;
    internal Dictionary<string, string>? PrefixBindings { get; } = prefixBindings;
}

internal sealed record DefaultAttrEntry(string NamespaceUri, string LocalName, string Value);

internal sealed class CompiledRelaxNgGrammar
{
    internal const int NotAllowedId = 0;
    internal const int EmptyId = 1;
    internal const int TextId = 2;

    internal int StartPatternId { get; init; }
    internal PatternNode[] BaseNodes { get; init; } = [];
    internal CompiledNameClass[] NameClasses { get; init; } = [];
    internal CompiledDatatype[] Datatypes { get; init; } = [];
    internal ValueEntry[] Values { get; init; } = [];
    internal DefaultAttrEntry[] DefaultAttrs { get; init; } = [];
    internal int[] DefPatternIds { get; init; } = [];
    internal IReadOnlyList<RelaxNgDiagnostic> CompileDiagnostics { get; init; } = [];
}

internal static class RelaxNgCompiler
{
    internal static CompiledRelaxNgGrammar Compile(
        ReadOnlySpan<byte> utf8Schema,
        RelaxNgSyntax syntax,
        RelaxNgCompilationOptions options)
    {
        if (utf8Schema.Length > options.MaxSchemaBytes)
        {
            throw new RelaxNgException(
                string.Create(CultureInfo.InvariantCulture, $"Schema exceeds MaxSchemaBytes ({options.MaxSchemaBytes})."),
                RelaxNgErrorCode.LimitExceeded,
                options.BaseUri);
        }

        RelaxNgSyntax resolvedSyntax = syntax == RelaxNgSyntax.Auto ? DetectSyntax(utf8Schema) : syntax;
        var activeIncludes = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(options.BaseUri))
            activeIncludes.Add(options.BaseUri);

        int loadedDocuments = 1;
        long totalBytes = utf8Schema.Length;
        int patternCount = 0;

        PatternAst rootAst = resolvedSyntax == RelaxNgSyntax.Xml
            ? RelaxNgXmlParser.Parse(utf8Schema, options, options.BaseUri, activeIncludes, 0, ref loadedDocuments, ref totalBytes, ref patternCount)
            : RelaxNgCompactParser.Parse(RelaxNgCompactParser.DecodeUtf8(utf8Schema), options, options.BaseUri, activeIncludes, 0, ref loadedDocuments, ref totalBytes, ref patternCount);

        bool isCompact = resolvedSyntax == RelaxNgSyntax.Compact;
        var flattener = new GrammarFlattener(options, isCompact, activeIncludes);
        PatternAst simplifiedStart = flattener.Flatten(rootAst, ref loadedDocuments, ref totalBytes, ref patternCount);

        var checker = new RestrictionChecker(flattener.FlatDefines, options);
        HashSet<string> reachable = checker.Verify(simplifiedStart);

        var builder = new GraphBuilder(flattener.FlatDefines, reachable, options);
        return builder.Build(simplifiedStart);
    }

    private static RelaxNgSyntax DetectSyntax(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            utf8 = utf8[3..];
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                continue;
            return b == (byte)'<' ? RelaxNgSyntax.Xml : RelaxNgSyntax.Compact;
        }
        return RelaxNgSyntax.Compact;
    }

    private sealed class GrammarFlattener(RelaxNgCompilationOptions options, bool isCompact, HashSet<string> activeIncludes)
    {
        private readonly RelaxNgCompilationOptions _options = options;
        private readonly bool _isCompact = isCompact;
        private readonly HashSet<string> _activeIncludes = activeIncludes;
        private readonly List<Dictionary<string, string>> _scopeStack = [];
        private int _nextScopeId;

        internal Dictionary<string, PatternAst> FlatDefines { get; } = new(StringComparer.Ordinal);

        internal PatternAst Flatten(PatternAst root, ref int loadedDocuments, ref long totalBytes, ref int patternCount)
        {
            return ResolveRefs(SimplifySugar(ExpandGrammar(root, ref loadedDocuments, ref totalBytes, ref patternCount, depth: 0), depth: 0));
        }

        private PatternAst ExpandGrammar(PatternAst node, ref int loadedDocuments, ref long totalBytes, ref int patternCount, int depth)
        {
            if (depth > _options.MaxRecursionDepth)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema nesting exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }

            if (node is not GrammarPatternAst grammar)
                return node;

            string? currentBaseUri = grammar.EffectiveBaseUri ?? _options.BaseUri;
            (List<DefineAst> starts, List<DefineAst> defines) = MergeIncludes(grammar, currentBaseUri, depth, ref loadedDocuments, ref totalBytes, ref patternCount);

            if (starts.Count == 0)
                throw new RelaxNgException("RELAX NG <grammar> is missing a <start> definition.", RelaxNgErrorCode.SchemaCompileError, _options.BaseUri);

            int scopeId = _nextScopeId++;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var grouped = new Dictionary<string, List<DefineAst>>(StringComparer.Ordinal);

            for (int i = 0; i < defines.Count; i++)
            {
                DefineAst d = defines[i];
                if (!grouped.TryGetValue(d.Name, out List<DefineAst>? bucket))
                {
                    bucket = [];
                    grouped[d.Name] = bucket;
                    map[d.Name] = string.Create(CultureInfo.InvariantCulture, $"__s{scopeId}_{d.Name}");
                }
                bucket.Add(d);
            }

            _scopeStack.Add(map);
            try
            {
                foreach ((string name, List<DefineAst> bucket) in grouped)
                {
                    PatternAst combined = CombineDefines(bucket, $"define '{name}'");
                    FlatDefines[map[name]] = RewriteSubtree(combined, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                }

                PatternAst startCombined = CombineDefines(starts, "start");
                return RewriteSubtree(startCombined, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
            }
            finally
            {
                _scopeStack.RemoveAt(_scopeStack.Count - 1);
            }
        }

        private (List<DefineAst> Starts, List<DefineAst> Defines) MergeIncludes(
            GrammarPatternAst grammar,
            string? currentBaseUri,
            int depth,
            ref int loadedDocuments,
            ref long totalBytes,
            ref int patternCount)
        {
            var starts = new List<DefineAst>(grammar.Starts);
            var defines = new List<DefineAst>(grammar.Defines);
            string? effectiveBase = grammar.EffectiveBaseUri ?? currentBaseUri ?? _options.BaseUri;

            for (int i = 0; i < grammar.Includes.Count; i++)
            {
                IncludeAst inc = grammar.Includes[i];
                (GrammarPatternAst included, string effectiveUri) = _isCompact
                    ? RelaxNgCompactParser.ParseIncludedGrammar(inc.Href, inc.InheritedNamespace, effectiveBase, _options, _activeIncludes, depth, ref loadedDocuments, ref totalBytes, ref patternCount)
                    : RelaxNgXmlParser.ParseIncludedGrammar(inc.Href, inc.InheritedNamespace, effectiveBase, _options, _activeIncludes, depth, ref loadedDocuments, ref totalBytes, ref patternCount, inc.DatatypeLibrary);

                List<DefineAst> incStarts;
                List<DefineAst> incDefines;
                try
                {
                    (incStarts, incDefines) = MergeIncludes(included, effectiveUri, depth + 1, ref loadedDocuments, ref totalBytes, ref patternCount);
                }
                finally
                {
                    _activeIncludes.Remove(effectiveUri);
                }

                bool overridesStart = inc.StartOverrides.Count > 0;
                var overriddenNames = new HashSet<string>(StringComparer.Ordinal);
                for (int j = 0; j < inc.DefineOverrides.Count; j++)
                    overriddenNames.Add(inc.DefineOverrides[j].Name);

                if (!overridesStart)
                    starts.AddRange(incStarts);
                else
                    starts.AddRange(inc.StartOverrides);

                for (int j = 0; j < incDefines.Count; j++)
                {
                    if (!overriddenNames.Contains(incDefines[j].Name))
                        defines.Add(incDefines[j]);
                }
                defines.AddRange(inc.DefineOverrides);
            }

            return (starts, defines);
        }

        private PatternAst CombineDefines(List<DefineAst> defs, string label)
        {
            if (defs.Count == 1)
                return defs[0].Body;

            CombineKind kind = CombineKind.None;
            for (int i = 0; i < defs.Count; i++)
            {
                if (defs[i].Combine == CombineKind.None)
                    continue;
                if (kind == CombineKind.None)
                    kind = defs[i].Combine;
                else if (kind != defs[i].Combine)
                    throw new RelaxNgException($"Conflicting combine attributes for {label}.", RelaxNgErrorCode.SchemaCompileError, _options.BaseUri);
            }

            int noneCount = 0;
            for (int i = 0; i < defs.Count; i++)
            {
                if (defs[i].Combine == CombineKind.None)
                    noneCount++;
            }
            if (noneCount > 1 || (noneCount == 1 && kind == CombineKind.None))
                throw new RelaxNgException($"Multiple definitions for {label} require a consistent combine='choice' or combine='interleave'.", RelaxNgErrorCode.SchemaCompileError, _options.BaseUri);

            var bodies = new List<PatternAst>(defs.Count);
            for (int i = 0; i < defs.Count; i++)
                bodies.Add(defs[i].Body);

            return RelaxNgXmlTextHelpers.FoldBalanced(
                bodies,
                kind == CombineKind.Choice
                    ? static (l, r) => new ChoicePatternAst { Left = l, Right = r }
                    : static (l, r) => new InterleavePatternAst { Left = l, Right = r });
        }

        private PatternAst RewriteSubtree(PatternAst p, ref int loadedDocuments, ref long totalBytes, ref int patternCount, int depth)
        {
            if (depth > _options.MaxRecursionDepth * 2)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema rewrite depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }

            switch (p)
            {
                case RefPatternAst r:
                {
                    int targetScopeIdx = r.IsParent ? _scopeStack.Count - 2 : _scopeStack.Count - 1;
                    if (targetScopeIdx < 0)
                        throw new RelaxNgException($"<parentRef name='{r.Name}'/> has no enclosing <grammar>.", RelaxNgErrorCode.SchemaCompileError, _options.BaseUri);
                    if (!_scopeStack[targetScopeIdx].TryGetValue(r.Name, out string? flatName))
                        throw new RelaxNgException($"Unresolved reference to define '{r.Name}'.", RelaxNgErrorCode.SchemaCompileError, _options.BaseUri);
                    return new RefPatternAst { Name = flatName, Line = r.Line, Column = r.Column };
                }
                case GrammarPatternAst g:
                    return ExpandGrammar(g, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1);
                case ElementPatternAst e:
                    return new ElementPatternAst { NameClass = e.NameClass, Content = RewriteSubtree(e.Content, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case AttributePatternAst a:
                    return new AttributePatternAst { NameClass = a.NameClass, Content = RewriteSubtree(a.Content, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1), DefaultValue = a.DefaultValue };
                case GroupPatternAst grp:
                    return new GroupPatternAst { Left = RewriteSubtree(grp.Left, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1), Right = RewriteSubtree(grp.Right, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case InterleavePatternAst il:
                    return new InterleavePatternAst { Left = RewriteSubtree(il.Left, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1), Right = RewriteSubtree(il.Right, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case ChoicePatternAst ch:
                    return new ChoicePatternAst { Left = RewriteSubtree(ch.Left, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1), Right = RewriteSubtree(ch.Right, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case OneOrMorePatternAst o:
                    return new OneOrMorePatternAst { Child = RewriteSubtree(o.Child, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case ZeroOrMorePatternAst z:
                    return new ZeroOrMorePatternAst { Child = RewriteSubtree(z.Child, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case OptionalPatternAst opt:
                    return new OptionalPatternAst { Child = RewriteSubtree(opt.Child, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case ListPatternAst l:
                    return new ListPatternAst { Child = RewriteSubtree(l.Child, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case MixedPatternAst m:
                    return new MixedPatternAst { Child = RewriteSubtree(m.Child, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                case DataPatternAst d when d.Except is not null:
                {
                    var clone = new DataPatternAst { DatatypeLibrary = d.DatatypeLibrary, Type = d.Type, Except = RewriteSubtree(d.Except, ref loadedDocuments, ref totalBytes, ref patternCount, depth + 1) };
                    clone.Params.AddRange(d.Params);
                    return clone;
                }
                default:
                    return p;
            }
        }

        private PatternAst SimplifySugar(PatternAst p, int depth)
        {
            if (depth > _options.MaxRecursionDepth * 2)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema simplification depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }

            return p switch
            {
                OptionalPatternAst opt => new ChoicePatternAst { Left = SimplifySugar(opt.Child, depth + 1), Right = EmptyPatternAst.Instance },
                ZeroOrMorePatternAst z => new ChoicePatternAst { Left = new OneOrMorePatternAst { Child = SimplifySugar(z.Child, depth + 1) }, Right = EmptyPatternAst.Instance },
                MixedPatternAst m => new InterleavePatternAst { Left = SimplifySugar(m.Child, depth + 1), Right = TextPatternAst.Instance },
                ElementPatternAst e => new ElementPatternAst { NameClass = e.NameClass, Content = SimplifySugar(e.Content, depth + 1) },
                AttributePatternAst a => new AttributePatternAst { NameClass = a.NameClass, Content = SimplifySugar(a.Content, depth + 1), DefaultValue = a.DefaultValue },
                GroupPatternAst g => new GroupPatternAst { Left = SimplifySugar(g.Left, depth + 1), Right = SimplifySugar(g.Right, depth + 1) },
                InterleavePatternAst il => new InterleavePatternAst { Left = SimplifySugar(il.Left, depth + 1), Right = SimplifySugar(il.Right, depth + 1) },
                ChoicePatternAst c => new ChoicePatternAst { Left = SimplifySugar(c.Left, depth + 1), Right = SimplifySugar(c.Right, depth + 1) },
                OneOrMorePatternAst o => new OneOrMorePatternAst { Child = SimplifySugar(o.Child, depth + 1) },
                ListPatternAst l => new ListPatternAst { Child = SimplifySugar(l.Child, depth + 1) },
                DataPatternAst d when d.Except is not null => CloneDataExcept(d, SimplifySugar(d.Except, depth + 1)),
                _ => p,
            };
        }

        private static DataPatternAst CloneDataExcept(DataPatternAst d, PatternAst ex)
        {
            var clone = new DataPatternAst { DatatypeLibrary = d.DatatypeLibrary, Type = d.Type, Except = ex };
            clone.Params.AddRange(d.Params);
            return clone;
        }

        private PatternAst ResolveRefs(PatternAst start)
        {
            // Also simplify sugar on all flat defines
            foreach (string key in FlatDefines.Keys.ToArray())
                FlatDefines[key] = SimplifySugar(FlatDefines[key], depth: 0);
            return start;
        }
    }

    private sealed class RestrictionChecker(Dictionary<string, PatternAst> defines, RelaxNgCompilationOptions options)
    {
        private enum ContextFlags : byte
        {
            Start = 0,
            Element = 1,
            Attribute = 2,
            List = 3,
            DataExcept = 4,
        }

        private enum ContentType : byte
        {
            NotAllowed = 0,
            Empty = 1,
            Complex = 2,
            Simple = 3,
            Text = 4,
        }

        private readonly Dictionary<string, PatternAst> _defines = defines;
        private readonly RelaxNgCompilationOptions _options = options;
        private readonly HashSet<ElementPatternAst> _checkedElements = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<(string Name, ContextFlags Ctx, bool InOneOrMore), ContentType> _refCheckMemo = [];
        private int _steps;

        internal HashSet<string> Verify(PatternAst start)
        {
            // Compute defines reachable from <start> (ISO/IEC 19757-2 §4.18 strips unreachable defines before §7 checks)
            var reachable = new HashSet<string>(StringComparer.Ordinal);
            CollectReachable(start, reachable, new HashSet<PatternAst>(ReferenceEqualityComparer.Instance), depth: 0);

            // §7.1: Check unguarded recursion cycles (every cycle must pass through an <element>)
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var verifiedSafe = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in reachable)
                CheckUnguardedCycles(name, visiting, verifiedSafe);

            // Check structural path restrictions & content types starting at <start>
            _ = CheckNode(start, ContextFlags.Start, inOneOrMore: false, new HashSet<string>(StringComparer.Ordinal), depth: 0);
            return reachable;
        }

        private void CollectReachable(PatternAst p, HashSet<string> reachable, HashSet<PatternAst> visitedNodes, int depth)
        {
            Tick();
            if (depth > _options.MaxRecursionDepth * 2)
                throw new RelaxNgException(string.Create(CultureInfo.InvariantCulture, $"Schema depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."), RelaxNgErrorCode.LimitExceeded, _options.BaseUri);
            if (!visitedNodes.Add(p))
                return;

            switch (p)
            {
                case RefPatternAst r when reachable.Add(r.Name):
                    if (!_defines.TryGetValue(r.Name, out PatternAst? defPattern))
                    {
                        throw new RelaxNgException(
                            $"Reference to undefined RELAX NG define '{r.Name}'.",
                            RelaxNgErrorCode.SchemaCompileError,
                            _options.BaseUri);
                    }
                    CollectReachable(defPattern, reachable, visitedNodes, depth + 1);
                    break;
                case ElementPatternAst e:
                    CollectReachable(e.Content, reachable, visitedNodes, depth + 1);
                    break;
                case AttributePatternAst a:
                    CollectReachable(a.Content, reachable, visitedNodes, depth + 1);
                    break;
                case GroupPatternAst g:
                    CollectReachable(g.Left, reachable, visitedNodes, depth + 1);
                    CollectReachable(g.Right, reachable, visitedNodes, depth + 1);
                    break;
                case InterleavePatternAst il:
                    CollectReachable(il.Left, reachable, visitedNodes, depth + 1);
                    CollectReachable(il.Right, reachable, visitedNodes, depth + 1);
                    break;
                case ChoicePatternAst c:
                    CollectReachable(c.Left, reachable, visitedNodes, depth + 1);
                    CollectReachable(c.Right, reachable, visitedNodes, depth + 1);
                    break;
                case OneOrMorePatternAst o:
                    CollectReachable(o.Child, reachable, visitedNodes, depth + 1);
                    break;
                case ListPatternAst l:
                    CollectReachable(l.Child, reachable, visitedNodes, depth + 1);
                    break;
                case DataPatternAst d when d.Except is not null:
                    CollectReachable(d.Except, reachable, visitedNodes, depth + 1);
                    break;
            }
        }

        private void CheckUnguardedCycles(string defName, HashSet<string> visiting, HashSet<string> safe)
        {
            if (safe.Contains(defName))
                return;
            if (!visiting.Add(defName))
            {
                throw new RelaxNgException(
                    $"Unguarded recursion cycle detected involving define '{defName}' (ISO/IEC 19757-2 §7.1 requires every cycle to pass through an <element>).",
                    RelaxNgErrorCode.InvalidGrammarRestriction,
                    _options.BaseUri);
            }

            if (_defines.TryGetValue(defName, out PatternAst? body))
                WalkForUnguardedRefs(body, visiting, safe);

            visiting.Remove(defName);
            safe.Add(defName);
        }

        private void WalkForUnguardedRefs(PatternAst p, HashSet<string> visiting, HashSet<string> safe)
        {
            Tick();
            switch (p)
            {
                case ElementPatternAst:
                    // Crossing <element> guards recursion — stop this branch
                    return;
                case RefPatternAst r:
                    CheckUnguardedCycles(r.Name, visiting, safe);
                    return;
                case AttributePatternAst a:
                    WalkForUnguardedRefs(a.Content, visiting, safe);
                    return;
                case GroupPatternAst g:
                    WalkForUnguardedRefs(g.Left, visiting, safe);
                    WalkForUnguardedRefs(g.Right, visiting, safe);
                    return;
                case InterleavePatternAst il:
                    WalkForUnguardedRefs(il.Left, visiting, safe);
                    WalkForUnguardedRefs(il.Right, visiting, safe);
                    return;
                case ChoicePatternAst c:
                    WalkForUnguardedRefs(c.Left, visiting, safe);
                    WalkForUnguardedRefs(c.Right, visiting, safe);
                    return;
                case OneOrMorePatternAst o:
                    WalkForUnguardedRefs(o.Child, visiting, safe);
                    return;
                case ListPatternAst l:
                    WalkForUnguardedRefs(l.Child, visiting, safe);
                    return;
                case DataPatternAst d when d.Except is not null:
                    WalkForUnguardedRefs(d.Except, visiting, safe);
                    return;
            }
        }

        private ContentType CheckNode(PatternAst p, ContextFlags ctx, bool inOneOrMore, HashSet<string> activeRefs, int depth)
        {
            Tick();
            if (depth > _options.MaxRecursionDepth * 4)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema expansion depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }

            switch (p)
            {
                case NotAllowedPatternAst:
                    return ContentType.NotAllowed;

                case EmptyPatternAst:
                    if (ctx == ContextFlags.DataExcept)
                        throw Restriction("Pattern 'empty' is not allowed inside <data>/<except>.");
                    return ContentType.Empty;

                case TextPatternAst:
                    if (ctx is ContextFlags.Start or ContextFlags.List or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'text' is not allowed inside {ctx}.");
                    return ContentType.Text;

                case ElementPatternAst e:
                    if (ctx is ContextFlags.Attribute or ContextFlags.List or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'element' is not allowed inside {ctx}.");
                    if (_checkedElements.Add(e))
                    {
                        var nextRefs = new HashSet<string>(StringComparer.Ordinal);
                        _ = CheckNode(e.Content, ContextFlags.Element, inOneOrMore: false, nextRefs, depth + 1);
                    }
                    return ContentType.Complex;

                case AttributePatternAst a:
                    if (ctx is ContextFlags.Start or ContextFlags.Attribute or ContextFlags.List or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'attribute' is not allowed inside {ctx}.");
                    CompiledNameClass nc = CompiledNameClass.FromAst(a.NameClass);
                    if (inOneOrMore && (!nc.IsInfinite || nc.ContainsFiniteNameOutsideExcept()))
                        throw Restriction("An <attribute> with a finite name class outside <except> cannot appear inside <oneOrMore> (ISO/IEC 19757-2 §7.3).");
                    _ = CheckNode(a.Content, ContextFlags.Attribute, inOneOrMore: false, activeRefs, depth + 1);
                    return ContentType.Empty;

                case ListPatternAst l:
                    if (ctx is ContextFlags.Start or ContextFlags.List or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'list' is not allowed inside {ctx}.");
                    _ = CheckNode(l.Child, ContextFlags.List, inOneOrMore: false, activeRefs, depth + 1);
                    return ContentType.Simple;

                case DataPatternAst d:
                    if (ctx == ContextFlags.Start)
                        throw Restriction("Pattern 'data' is not allowed inside <start>.");
                    if (d.Except is not null)
                        _ = CheckNode(d.Except, ContextFlags.DataExcept, inOneOrMore: false, activeRefs, depth + 1);
                    return ContentType.Simple;

                case ValuePatternAst:
                    if (ctx == ContextFlags.Start)
                        throw Restriction("Pattern 'value' is not allowed inside <start>.");
                    return ContentType.Simple;

                case OneOrMorePatternAst o:
                {
                    if (ctx is ContextFlags.Start or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'oneOrMore' is not allowed inside {ctx}.");
                    ContentType ct = CheckNode(o.Child, ctx, inOneOrMore: true, activeRefs, depth + 1);
                    if (ctx != ContextFlags.List && ct == ContentType.Simple)
                        throw Restriction("Pattern 'oneOrMore' cannot directly wrap simple-type content outside <list> (ISO/IEC 19757-2 §7.2).");
                    return ct;
                }

                case GroupPatternAst g:
                {
                    if (ctx is ContextFlags.Start or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'group' is not allowed inside {ctx}.");
                    ContentType l = CheckNode(g.Left, ctx, inOneOrMore, activeRefs, depth + 1);
                    ContentType r = CheckNode(g.Right, ctx, inOneOrMore, activeRefs, depth + 1);
                    CheckNoDuplicateAttrs(g.Left, g.Right, depth);
                    return CombineSeqContentType(l, r, ctx);
                }

                case InterleavePatternAst il:
                {
                    if (ctx is ContextFlags.Start or ContextFlags.List or ContextFlags.DataExcept)
                        throw Restriction($"Pattern 'interleave' is not allowed inside {ctx}.");
                    ContentType l = CheckNode(il.Left, ctx, inOneOrMore, activeRefs, depth + 1);
                    ContentType r = CheckNode(il.Right, ctx, inOneOrMore, activeRefs, depth + 1);
                    CheckNoDuplicateAttrs(il.Left, il.Right, depth);
                    return CombineSeqContentType(l, r, ctx);
                }

                case ChoicePatternAst c:
                {
                    ContentType l = CheckNode(c.Left, ctx, inOneOrMore, activeRefs, depth + 1);
                    ContentType r = CheckNode(c.Right, ctx, inOneOrMore, activeRefs, depth + 1);
                    return l > r ? l : r;
                }

                case RefPatternAst r:
                {
                    if (ctx == ContextFlags.Element && activeRefs.Contains(r.Name))
                        return ContentType.Complex;
                    var key = (r.Name, ctx, inOneOrMore);
                    if (_refCheckMemo.TryGetValue(key, out ContentType memoCt))
                        return memoCt;
                    if (!activeRefs.Add(r.Name))
                        throw Restriction($"Unguarded cycle at ref '{r.Name}'.");
                    try
                    {
                        ContentType computed = CheckNode(_defines[r.Name], ctx, inOneOrMore, activeRefs, depth + 1);
                        _refCheckMemo[key] = computed;
                        return computed;
                    }
                    finally
                    {
                        activeRefs.Remove(r.Name);
                    }
                }

                default:
                    return ContentType.Empty;
            }
        }

        private ContentType CombineSeqContentType(ContentType left, ContentType right, ContextFlags ctx)
        {
            if (left == ContentType.NotAllowed || right == ContentType.NotAllowed)
                return ContentType.NotAllowed;
            if (ctx == ContextFlags.List)
                return ContentType.Simple;
            if (left == ContentType.Simple && right != ContentType.Empty)
                throw Restriction("Simple content cannot be grouped or interleaved with non-empty content (ISO/IEC 19757-2 §7.2).");
            if (right == ContentType.Simple && left != ContentType.Empty)
                throw Restriction("Simple content cannot be grouped or interleaved with non-empty content (ISO/IEC 19757-2 §7.2).");
            return left > right ? left : right;
        }

        private void CheckNoDuplicateAttrs(PatternAst left, PatternAst right, int depth)
        {
            var leftAttrs = new List<CompiledNameClass>();
            var rightAttrs = new List<CompiledNameClass>();
            CollectDirectAttributeNameClasses(left, leftAttrs, new HashSet<string>(StringComparer.Ordinal), depth);
            CollectDirectAttributeNameClasses(right, rightAttrs, new HashSet<string>(StringComparer.Ordinal), depth);
            if (leftAttrs.Count == 0 || rightAttrs.Count == 0)
                return;
            for (int i = 0; i < leftAttrs.Count; i++)
            {
                for (int j = 0; j < rightAttrs.Count; j++)
                {
                    if (leftAttrs[i].Overlaps(rightAttrs[j]))
                    {
                        throw Restriction("Overlapping attribute name classes in group or interleave (ISO/IEC 19757-2 §7.3).");
                    }
                }
            }
        }

        private void CollectDirectAttributeNameClasses(PatternAst p, List<CompiledNameClass> attrs, HashSet<string> seenRefs, int depth)
        {
            Tick();
            if (depth > _options.MaxRecursionDepth * 2)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Attribute restriction check exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }
            switch (p)
            {
                case ElementPatternAst:
                    return;
                case AttributePatternAst a:
                    attrs.Add(CompiledNameClass.FromAst(a.NameClass));
                    return;
                case GroupPatternAst g:
                    CollectDirectAttributeNameClasses(g.Left, attrs, seenRefs, depth + 1);
                    CollectDirectAttributeNameClasses(g.Right, attrs, seenRefs, depth + 1);
                    return;
                case InterleavePatternAst il:
                    CollectDirectAttributeNameClasses(il.Left, attrs, seenRefs, depth + 1);
                    CollectDirectAttributeNameClasses(il.Right, attrs, seenRefs, depth + 1);
                    return;
                case ChoicePatternAst c:
                    CollectDirectAttributeNameClasses(c.Left, attrs, seenRefs, depth + 1);
                    CollectDirectAttributeNameClasses(c.Right, attrs, seenRefs, depth + 1);
                    return;
                case OneOrMorePatternAst o:
                    CollectDirectAttributeNameClasses(o.Child, attrs, seenRefs, depth + 1);
                    return;
                case RefPatternAst r when seenRefs.Add(r.Name):
                    CollectDirectAttributeNameClasses(_defines[r.Name], attrs, seenRefs, depth + 1);
                    return;
            }
        }

        private void Tick()
        {
            _steps++;
            if (_steps > _options.MaxPatternExpansionSteps)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema verification exceeded MaxPatternExpansionSteps ({_options.MaxPatternExpansionSteps})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }
        }

        private RelaxNgException Restriction(string message) =>
            new(message, RelaxNgErrorCode.InvalidGrammarRestriction, _options.BaseUri);
    }

    private sealed class GraphBuilder(Dictionary<string, PatternAst> defines, HashSet<string> reachable, RelaxNgCompilationOptions options)
    {
        private readonly Dictionary<string, PatternAst> _defines = defines;
        private readonly HashSet<string> _reachable = reachable;
        private readonly RelaxNgCompilationOptions _options = options;
        private readonly List<PatternNode> _nodes =
        [
            new PatternNode { Kind = PatternNodeKind.NotAllowed, Nullable = false, DefaultAttrIndex = -1 }, // 0
            new PatternNode { Kind = PatternNodeKind.Empty, Nullable = true, DefaultAttrIndex = -1 },       // 1
            new PatternNode { Kind = PatternNodeKind.Text, Nullable = true, DefaultAttrIndex = -1 },        // 2
        ];
        private readonly Dictionary<(PatternNodeKind, int, int, int, int), int> _intern = [];
        private readonly Dictionary<(string Name, bool UnderElement), int> _refExpandMemo = [];
        private readonly List<CompiledNameClass> _nameClasses = [];
        private readonly List<CompiledDatatype> _datatypes = [];
        private readonly Dictionary<CompiledDatatype, int> _datatypeIntern = [];
        private readonly List<ValueEntry> _values = [];
        private readonly List<DefaultAttrEntry> _defaultAttrs = [];
        private readonly Dictionary<string, int> _defIndexMap = new(StringComparer.Ordinal);
        private readonly List<int> _defPatternIds = [];
        private int _steps;

        internal CompiledRelaxNgGrammar Build(PatternAst start)
        {
            // Assign stable indices only to reachable defines so dead defines cannot consume budgets.
            foreach (string name in _reachable)
            {
                _defIndexMap[name] = _defPatternIds.Count;
                _defPatternIds.Add(CompiledRelaxNgGrammar.NotAllowedId);
            }

            foreach (string name in _reachable)
            {
                int idx = _defIndexMap[name];
                _defPatternIds[idx] = InternAst(_defines[name], underElement: true, depth: 0);
            }

            int startId = InternAst(start, underElement: false, depth: 0);
            RecomputeNullabilityFixedPoint();
            var diagnostics = new List<RelaxNgDiagnostic>();
            if (_options.DetectAmbiguity)
                DetectAmbiguity(diagnostics);

            return new CompiledRelaxNgGrammar
            {
                StartPatternId = startId,
                BaseNodes = [.. _nodes],
                NameClasses = [.. _nameClasses],
                Datatypes = [.. _datatypes],
                Values = [.. _values],
                DefaultAttrs = [.. _defaultAttrs],
                DefPatternIds = [.. _defPatternIds],
                CompileDiagnostics = diagnostics,
            };
        }

        private void RecomputeNullabilityFixedPoint()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < _nodes.Count; i++)
                {
                    PatternNode n = _nodes[i];
                    bool next = n.Kind switch
                    {
                        PatternNodeKind.Empty or PatternNodeKind.Text => true,
                        PatternNodeKind.Choice => _nodes[n.Child1].Nullable || _nodes[n.Child2].Nullable,
                        PatternNodeKind.Group or PatternNodeKind.Interleave => _nodes[n.Child1].Nullable && _nodes[n.Child2].Nullable,
                        PatternNodeKind.OneOrMore => _nodes[n.Child1].Nullable,
                        PatternNodeKind.Ref => _nodes[_defPatternIds[n.AuxIndex]].Nullable,
                        _ => false,
                    };
                    if (next != n.Nullable)
                    {
                        _nodes[i] = new PatternNode
                        {
                            Kind = n.Kind,
                            Child1 = n.Child1,
                            Child2 = n.Child2,
                            AuxIndex = n.AuxIndex,
                            DefaultAttrIndex = n.DefaultAttrIndex,
                            Nullable = next,
                        };
                        changed = true;
                    }
                }
            }
        }

        private int InternAst(PatternAst ast, bool underElement, int depth)
        {
            _steps++;
            if (_steps > _options.MaxPatternExpansionSteps)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema compilation exceeded MaxPatternExpansionSteps ({_options.MaxPatternExpansionSteps})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }
            if (depth > _options.MaxRecursionDepth * 2)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Schema graph depth exceeded MaxRecursionDepth ({_options.MaxRecursionDepth})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }

            switch (ast)
            {
                case NotAllowedPatternAst: return CompiledRelaxNgGrammar.NotAllowedId;
                case EmptyPatternAst: return CompiledRelaxNgGrammar.EmptyId;
                case TextPatternAst: return CompiledRelaxNgGrammar.TextId;

                case ElementPatternAst e:
                {
                    int ncId = _nameClasses.Count;
                    _nameClasses.Add(CompiledNameClass.FromAst(e.NameClass));
                    int contentId = InternAst(e.Content, underElement: true, depth + 1);
                    return Intern(PatternNodeKind.Element, contentId, 0, ncId, -1, nullable: false);
                }

                case AttributePatternAst a:
                {
                    CompiledNameClass nc = CompiledNameClass.FromAst(a.NameClass);
                    int ncId = _nameClasses.Count;
                    _nameClasses.Add(nc);
                    int defaultAttrIdx = -1;
                    if (a.DefaultValue is not null && nc is ExactNameClass exact)
                    {
                        defaultAttrIdx = _defaultAttrs.Count;
                        _defaultAttrs.Add(new DefaultAttrEntry(exact.NamespaceUri, exact.LocalName, a.DefaultValue));
                    }
                    int contentId = InternAst(a.Content, underElement: true, depth + 1);
                    return Intern(PatternNodeKind.Attribute, contentId, 0, ncId, defaultAttrIdx, nullable: false);
                }

                case ListPatternAst l:
                {
                    int childId = InternAst(l.Child, underElement, depth + 1);
                    return Intern(PatternNodeKind.List, childId, 0, 0, -1, nullable: false);
                }

                case DataPatternAst d:
                {
                    int dtId = InternDatatype(d.DatatypeLibrary, d.Type, d.Params, d.Line, d.Column);
                    if (d.Except is null)
                        return Intern(PatternNodeKind.Data, 0, 0, dtId, -1, nullable: false);
                    int exId = InternAst(d.Except, underElement, depth + 1);
                    return Intern(PatternNodeKind.DataExcept, exId, 0, dtId, -1, nullable: false);
                }

                case ValuePatternAst v:
                {
                    int dtId = InternDatatype(v.DatatypeLibrary, v.Type, [], v.Line, v.Column);
                    CompiledDatatype dt = _datatypes[dtId];
                    Func<string, string?>? lookup = v.PrefixBindings is null
                        ? null
                        : p => v.PrefixBindings.TryGetValue(p, out string? u) ? u : null;
                    if (!dt.TryParse(v.LexicalValue, lookup, out DatatypeValue parsed))
                    {
                        throw new RelaxNgException(
                            $"Value '{v.LexicalValue}' is not valid for datatype '{v.Type}'.",
                            RelaxNgErrorCode.SchemaCompileError,
                            _options.BaseUri,
                            v.Line,
                            v.Column);
                    }
                    int valId = _values.Count;
                    _values.Add(new ValueEntry(dt, v.LexicalValue, parsed, v.PrefixBindings));
                    return Intern(PatternNodeKind.Value, 0, 0, valId, -1, nullable: false);
                }

                case OneOrMorePatternAst o:
                {
                    int c = InternAst(o.Child, underElement, depth + 1);
                    if (c is CompiledRelaxNgGrammar.NotAllowedId or CompiledRelaxNgGrammar.EmptyId)
                        return c;
                    return Intern(PatternNodeKind.OneOrMore, c, 0, 0, -1, _nodes[c].Nullable);
                }

                case ChoicePatternAst c:
                    return MakeChoice(InternAst(c.Left, underElement, depth + 1), InternAst(c.Right, underElement, depth + 1));

                case GroupPatternAst g:
                    return MakeGroup(InternAst(g.Left, underElement, depth + 1), InternAst(g.Right, underElement, depth + 1));

                case InterleavePatternAst il:
                    return MakeInterleave(InternAst(il.Left, underElement, depth + 1), InternAst(il.Right, underElement, depth + 1));

                case RefPatternAst r:
                {
                    int defIdx = _defIndexMap[r.Name];
                    // Expand non-element-guarded refs eagerly with memoization; keep Ref nodes only inside Element bodies.
                    if (underElement && ContainsElement(_defines[r.Name], new HashSet<string>(StringComparer.Ordinal)))
                        return Intern(PatternNodeKind.Ref, 0, 0, defIdx, -1, nullable: false);
                    var memoKey = (r.Name, underElement);
                    if (_refExpandMemo.TryGetValue(memoKey, out int cached))
                        return cached;
                    int expanded = InternAst(_defines[r.Name], underElement, depth + 1);
                    _refExpandMemo[memoKey] = expanded;
                    return expanded;
                }

                default:
                    throw new RelaxNgException($"Unsupported AST node '{ast.GetType().Name}'.", RelaxNgErrorCode.SchemaCompileError, _options.BaseUri);
            }
        }

        private bool ContainsElement(PatternAst p, HashSet<string> seen) => p switch
        {
            ElementPatternAst => true,
            GroupPatternAst g => ContainsElement(g.Left, seen) || ContainsElement(g.Right, seen),
            InterleavePatternAst il => ContainsElement(il.Left, seen) || ContainsElement(il.Right, seen),
            ChoicePatternAst c => ContainsElement(c.Left, seen) || ContainsElement(c.Right, seen),
            OneOrMorePatternAst o => ContainsElement(o.Child, seen),
            RefPatternAst r => seen.Add(r.Name) && ContainsElement(_defines[r.Name], seen),
            _ => false,
        };

        private int InternDatatype(string library, string typeName, IReadOnlyList<ParamAst> paramList, int line, int col)
        {
            CompiledDatatype dt = RelaxNgDatatypes.Compile(library, typeName, paramList, _options, line, col);
            if (_datatypeIntern.TryGetValue(dt, out int existing))
                return existing;
            int id = _datatypes.Count;
            _datatypes.Add(dt);
            _datatypeIntern[dt] = id;
            return id;
        }

        private int MakeChoice(int a, int b)
        {
            if (a == CompiledRelaxNgGrammar.NotAllowedId) return b;
            if (b == CompiledRelaxNgGrammar.NotAllowedId) return a;
            if (a == b) return a;
            if (a > b) (a, b) = (b, a);
            return Intern(PatternNodeKind.Choice, a, b, 0, -1, _nodes[a].Nullable || _nodes[b].Nullable);
        }

        private int MakeGroup(int a, int b)
        {
            if (a == CompiledRelaxNgGrammar.NotAllowedId || b == CompiledRelaxNgGrammar.NotAllowedId)
                return CompiledRelaxNgGrammar.NotAllowedId;
            if (a == CompiledRelaxNgGrammar.EmptyId) return b;
            if (b == CompiledRelaxNgGrammar.EmptyId) return a;
            return Intern(PatternNodeKind.Group, a, b, 0, -1, _nodes[a].Nullable && _nodes[b].Nullable);
        }

        private int MakeInterleave(int a, int b)
        {
            if (a == CompiledRelaxNgGrammar.NotAllowedId || b == CompiledRelaxNgGrammar.NotAllowedId)
                return CompiledRelaxNgGrammar.NotAllowedId;
            if (a == CompiledRelaxNgGrammar.EmptyId) return b;
            if (b == CompiledRelaxNgGrammar.EmptyId) return a;
            if (a > b) (a, b) = (b, a);
            return Intern(PatternNodeKind.Interleave, a, b, 0, -1, _nodes[a].Nullable && _nodes[b].Nullable);
        }

        private int Intern(PatternNodeKind kind, int c1, int c2, int aux, int defaultAttr, bool nullable)
        {
            var key = (kind, c1, c2, aux, defaultAttr);
            if (_intern.TryGetValue(key, out int id))
                return id;
            id = _nodes.Count;
            if (id > _options.MaxPatterns * 4)
            {
                throw new RelaxNgException(
                    string.Create(CultureInfo.InvariantCulture, $"Compiled pattern graph exceeded MaxPatterns ({_options.MaxPatterns})."),
                    RelaxNgErrorCode.LimitExceeded,
                    _options.BaseUri);
            }
            _nodes.Add(new PatternNode { Kind = kind, Child1 = c1, Child2 = c2, AuxIndex = aux, DefaultAttrIndex = defaultAttr, Nullable = nullable });
            _intern[key] = id;
            return id;
        }

        private void DetectAmbiguity(List<RelaxNgDiagnostic> diagnostics)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _nodes.Count; i++)
            {
                PatternNode node = _nodes[i];
                if (node.Kind is PatternNodeKind.Choice or PatternNodeKind.Interleave)
                {
                    var left = new List<CompiledNameClass>();
                    var right = new List<CompiledNameClass>();
                    CollectLeadingElements(node.Child1, left, []);
                    CollectLeadingElements(node.Child2, right, []);
                    CheckOverlap(left, right, node.Kind.ToString(), seen, diagnostics);
                }
                else if (node.Kind == PatternNodeKind.Group && IsNullable(node.Child1))
                {
                    var left = new List<CompiledNameClass>();
                    var right = new List<CompiledNameClass>();
                    CollectLeadingElements(node.Child1, left, []);
                    CollectLeadingElements(node.Child2, right, []);
                    CheckOverlap(left, right, "NullableGroup", seen, diagnostics);
                }
            }
        }

        private bool IsNullable(int id)
        {
            PatternNode n = _nodes[id];
            return n.Kind == PatternNodeKind.Ref ? _nodes[_defPatternIds[n.AuxIndex]].Nullable : n.Nullable;
        }

        private void CollectLeadingElements(int id, List<CompiledNameClass> result, HashSet<int> visited)
        {
            if (!visited.Add(id))
                return;
            PatternNode n = _nodes[id];
            switch (n.Kind)
            {
                case PatternNodeKind.Element:
                    result.Add(_nameClasses[n.AuxIndex]);
                    break;
                case PatternNodeKind.Ref:
                    CollectLeadingElements(_defPatternIds[n.AuxIndex], result, visited);
                    break;
                case PatternNodeKind.Choice:
                case PatternNodeKind.Interleave:
                    CollectLeadingElements(n.Child1, result, visited);
                    CollectLeadingElements(n.Child2, result, visited);
                    break;
                case PatternNodeKind.Group:
                    CollectLeadingElements(n.Child1, result, visited);
                    if (IsNullable(n.Child1))
                        CollectLeadingElements(n.Child2, result, visited);
                    break;
                case PatternNodeKind.OneOrMore:
                    CollectLeadingElements(n.Child1, result, visited);
                    break;
            }
        }

        private static void CheckOverlap(
            List<CompiledNameClass> left,
            List<CompiledNameClass> right,
            string kind,
            HashSet<string> seen,
            List<RelaxNgDiagnostic> diagnostics)
        {
            for (int i = 0; i < left.Count; i++)
            {
                for (int j = 0; j < right.Count; j++)
                {
                    if (left[i].Overlaps(right[j]))
                    {
                        string desc = FormatOverlap(left[i], right[j]);
                        string key = kind + ":" + desc;
                        if (seen.Add(key) && diagnostics.Count < 32)
                        {
                            diagnostics.Add(new RelaxNgDiagnostic(
                                RelaxNgSeverity.Warning,
                                RelaxNgErrorCode.AmbiguousGrammar,
                                $"Ambiguous {kind} content model: overlapping element name classes ({desc}).",
                                line: 0,
                                column: 0,
                                byteOffset: 0,
                                path: "/",
                                rule: "rng-ambiguity"));
                        }
                    }
                }
            }
        }

        private static string FormatOverlap(CompiledNameClass a, CompiledNameClass b) =>
            $"{FormatNameClass(a)} vs {FormatNameClass(b)}";

        private static string FormatNameClass(CompiledNameClass nc) => nc switch
        {
            ExactNameClass ex => ex.NamespaceUri.Length == 0 ? ex.LocalName : $"{{{ex.NamespaceUri}}}{ex.LocalName}",
            NsNameClass ns => $"{{{ns.NamespaceUri}}}*",
            AnyNameClass => "*",
            _ => "choice",
        };
    }
}
