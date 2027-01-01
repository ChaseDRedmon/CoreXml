using System.Globalization;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string DefaultPolyDiscriminatorNamespace = "urn:system-text-xml:polymorphism:v1";

    private static bool IsAbstractOrInterface(INamedTypeSymbol model) =>
        model.IsAbstract || model.TypeKind == TypeKind.Interface;

    private static Dictionary<INamedTypeSymbol, PolymorphicPlan> BuildPolymorphicPlanMap(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, bool> structuralRequests,
        bool contextInferClosed)
    {
        var map = new Dictionary<INamedTypeSymbol, PolymorphicPlan>(SymbolEqualityComparer.Default);
        for (int i = 0; i < models.Count; i++)
        {
            INamedTypeSymbol m = models[i];
            if (structuralRequests.TryGetValue(m, out bool structural) && structural)
                continue;
            if (!IsPolymorphicCandidate(coreAssembly, module, m, contextInferClosed))
                continue;
            if (TryAnalyzePolymorphism(coreAssembly, module, compilation, m, contextInferClosed, out PolymorphicPlan? plan, out _, out _) &&
                plan is { DerivedEntries.Length: > 0 })
            {
                map[m] = plan;
            }
        }
        return map;
    }

    private static bool IsPolymorphicBaseShellEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        INamedTypeSymbol? contextType)
    {
        if (IsCSharpUnion(module, model)) return false;
        if (model.TypeKind is not (TypeKind.Class or TypeKind.Interface)) return false;
        if (model.SpecialType == SpecialType.System_Object) return false;
        if (IsOpenGeneric(model) || !IsAccessibleTypeTree(model, contextType)) return false;
        if (model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable)) return false;
        if (IsUnsupportedFastNamespace(GetRootNamespace(coreAssembly, model))) return false;
        if (HasXmlOnCallback(coreAssembly, model)) return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null) return false;
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (facts.ExtensionDataMembers.Length > 0 ||
            facts.NamespaceDeclarationsMembers.Length > 0 ||
            facts.MixedContentMembers.Length > 0 ||
            facts.WildcardMembers.Length > 0)
            return false;
        return true;
    }

    private static Dictionary<INamedTypeSymbol, PolymorphicPlan> FilterActivePolyPlans(
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans,
        IEnumerable<INamedTypeSymbol> activeModels)
    {
        var result = new Dictionary<INamedTypeSymbol, PolymorphicPlan>(SymbolEqualityComparer.Default);
        if (polyPlans is null || polyPlans.Count == 0)
            return result;
        var activeSet = new HashSet<INamedTypeSymbol>(activeModels, SymbolEqualityComparer.Default);
        foreach (var kv in polyPlans)
        {
            if (!activeSet.Contains(kv.Key)) continue;
            bool allDerivedActive = true;
            for (int i = 0; i < kv.Value.DerivedEntries.Length; i++)
            {
                if (!activeSet.Contains(kv.Value.DerivedEntries[i].DerivedType))
                {
                    allDerivedActive = false;
                    break;
                }
            }
            if (allDerivedActive)
                result[kv.Key] = kv.Value;
        }
        return result;
    }

    private static void AddReferencedFastModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> scopeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans,
        List<INamedTypeSymbol> targets,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool isRead,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
        {
            for (int ci = 0; ci < up.Cases.Length; ci++)
            {
                var uLeaves = new List<ITypeSymbol>(1);
                CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                for (int li = 0; li < uLeaves.Count; li++)
                {
                    if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawChild)
                    {
                        var child = NormalizeTupleNamedType(rawChild);
                        if (scopeSet.Contains(child))
                            targets.Add(child);
                    }
                }
            }
            return;
        }
        if (polyPlans is not null && polyPlans.TryGetValue(model, out var pp))
        {
            for (int i = 0; i < pp.DerivedEntries.Length; i++)
            {
                var d = pp.DerivedEntries[i].DerivedType;
                if (scopeSet.Contains(d))
                    targets.Add(d);
            }
        }
        if (IsAbstractOrInterface(model))
            return;
        if (GetTextMember(coreAssembly, model) is not null)
            return;
        foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
        {
            if (isRead ? elem.IsIgnoredWhenReading : elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                continue;
            if (elem.IsLeafConverter)
                continue;
            var leaves = new List<ITypeSymbol>(1);
            CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
            for (int li = 0; li < leaves.Count; li++)
            {
                if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawChild)
                {
                    var child = NormalizeTupleNamedType(rawChild);
                    if (scopeSet.Contains(child))
                        targets.Add(child);
                }
            }
        }
    }

    /// <summary>
    /// Removes pure non-polymorphic/non-union cycles (preserving existing non-polymorphic fallback behavior)
    /// and identifies all write-supported models that participate in or can reach a polymorphic or union cycle.
    /// </summary>
    private static HashSet<INamedTypeSymbol> FilterCyclesAndComputeCyclicWriteModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> supported,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        bool IsCycleAnchor(INamedTypeSymbol m) =>
            (polyPlans is not null && polyPlans.ContainsKey(m)) ||
            (unionPlans is not null && unionPlans.ContainsKey(m));

        // 1. Detect and prune pure non-polymorphic/non-union cycles.
        var nonPolyState = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        var inNonPolyCycle = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        bool DfsNonPoly(INamedTypeSymbol u)
        {
            if (nonPolyState.TryGetValue(u, out int st))
                return st == 1;
            nonPolyState[u] = 1;
            var next = new List<INamedTypeSymbol>();
            AddReferencedFastModels(coreAssembly, module, u, supported, polyPlans: null, next, contextPreserveInitOnly, contextPropertyNamingPolicy, isRead: false, unionPlans: null);
            bool bad = false;
            for (int i = 0; i < next.Count; i++)
            {
                var v = next[i];
                if (IsCycleAnchor(v)) continue;
                if (DfsNonPoly(v))
                    bad = true;
            }
            nonPolyState[u] = 2;
            if (bad)
                inNonPolyCycle.Add(u);
            return bad;
        }

        foreach (var m in supported)
        {
            if (!IsCycleAnchor(m) && !nonPolyState.ContainsKey(m))
                DfsNonPoly(m);
        }

        if (inNonPolyCycle.Count > 0)
        {
            foreach (var bad in inNonPolyCycle)
                supported.Remove(bad);

            // Fixed-point prune anything referencing a removed model.
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var m in supported.ToArray())
                {
                    bool keep = true;
                    if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
                    {
                        for (int ci = 0; ci < up.Cases.Length && keep; ci++)
                        {
                            var uLeaves = new List<ITypeSymbol>(1);
                            CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                            for (int li = 0; li < uLeaves.Count; li++)
                            {
                                if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawChild)
                                {
                                    var child = NormalizeTupleNamedType(rawChild);
                                    if (IsFastEligibleModelKind(coreAssembly, module, child) &&
                                        !IsWriteSupportedScalarOrEnum(coreAssembly, child, extendedWriteScalars: true) &&
                                        !supported.Contains(child))
                                    {
                                        keep = false;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    else if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
                    {
                        for (int i = 0; i < pp.DerivedEntries.Length; i++)
                        {
                            if (!supported.Contains(pp.DerivedEntries[i].DerivedType))
                            {
                                keep = false;
                                break;
                            }
                        }
                    }
                    if (keep && !IsAbstractOrInterface(m) && (unionPlans is null || !unionPlans.ContainsKey(m)) && GetTextMember(coreAssembly, m) is null)
                    {
                        foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                        {
                            if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter)
                                continue;
                            var leaves = new List<ITypeSymbol>(1);
                            CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                            for (int li = 0; li < leaves.Count; li++)
                            {
                                if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawChild)
                                {
                                    var child = NormalizeTupleNamedType(rawChild);
                                    if (IsFastEligibleModelKind(coreAssembly, module, child) &&
                                        !IsWriteSupportedScalarOrEnum(coreAssembly, child, extendedWriteScalars: true) &&
                                        !supported.Contains(child))
                                    {
                                        keep = false;
                                        break;
                                    }
                                }
                            }
                            if (!keep) break;
                        }
                    }
                    if (!keep)
                    {
                        supported.Remove(m);
                        changed = true;
                    }
                }
            }
        }

        // 2. Find all remaining models that can reach ANY cycle (all remaining cycles pass through a polymorphic base or C# union).
        var fullEdges = new Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
        foreach (var m in supported)
        {
            var list = new List<INamedTypeSymbol>();
            AddReferencedFastModels(coreAssembly, module, m, supported, polyPlans, list, contextPreserveInitOnly, contextPropertyNamingPolicy, isRead: false, unionPlans: unionPlans);
            fullEdges[m] = list;
        }

        var cyclic = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var state = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);

        bool DfsFull(INamedTypeSymbol u)
        {
            if (state.TryGetValue(u, out int st))
                return st == 1 || cyclic.Contains(u);
            state[u] = 1;
            bool reachesCycle = false;
            var next = fullEdges[u];
            for (int i = 0; i < next.Count; i++)
            {
                if (DfsFull(next[i]))
                    reachesCycle = true;
            }
            state[u] = 2;
            if (reachesCycle)
                cyclic.Add(u);
            return reachesCycle;
        }

        foreach (var m in supported)
        {
            if (!state.ContainsKey(m))
                DfsFull(m);
        }

        // Propagate cyclic upward until fixpoint (handles DAG diamonds into cycles).
        bool propChanged = true;
        while (propChanged)
        {
            propChanged = false;
            foreach (var m in supported)
            {
                if (cyclic.Contains(m)) continue;
                var next = fullEdges[m];
                for (int i = 0; i < next.Count; i++)
                {
                    if (cyclic.Contains(next[i]))
                    {
                        cyclic.Add(m);
                        propChanged = true;
                        break;
                    }
                }
            }
        }

        return cyclic;
    }

    private static HashSet<INamedTypeSymbol> ComputePolyWriteScopeModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyPlans,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionPlans = null,
        HashSet<INamedTypeSymbol>? choiceOrArrayColModels = null)
    {
        bool hasUnions = activeUnionPlans is { Count: > 0 };
        bool hasChoiceOrArrayCols = choiceOrArrayColModels is { Count: > 0 };
        if (activePolyPlans.Count == 0 && !hasUnions && !hasChoiceOrArrayCols)
            return qNameScopeModels;

        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var scope = new HashSet<INamedTypeSymbol>(qNameScopeModels, SymbolEqualityComparer.Default);
        foreach (var polyModel in activePolyPlans.Keys)
        {
            if (writeSet.Contains(polyModel))
                scope.Add(polyModel);
        }
        if (activeUnionPlans is not null)
        {
            foreach (var unionModel in activeUnionPlans.Keys)
            {
                if (writeSet.Contains(unionModel))
                    scope.Add(unionModel);
            }
        }
        if (choiceOrArrayColModels is not null)
        {
            foreach (var cm in choiceOrArrayColModels)
            {
                if (writeSet.Contains(cm))
                    scope.Add(cm);
            }
        }

        // Propagate both upward (ancestors referencing polymorphic/union/choice-col models) and downward (derived types & descendants).
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < writeModels.Count; i++)
            {
                var m = writeModels[i];
                var refs = new List<INamedTypeSymbol>();
                AddReferencedFastModels(coreAssembly, module, m, writeSet, activePolyPlans, refs, contextPreserveInitOnly, contextPropertyNamingPolicy, isRead: false, unionPlans: activeUnionPlans);
                bool mIn = scope.Contains(m);
                for (int r = 0; r < refs.Count; r++)
                {
                    var child = refs[r];
                    if (mIn)
                    {
                        if (scope.Add(child))
                            changed = true;
                    }
                    else if (scope.Contains(child))
                    {
                        if (scope.Add(m))
                            changed = true;
                        mIn = true;
                    }
                }
            }
        }
        return scope;
    }

    private static Dictionary<INamedTypeSymbol, string[]> ComputePolyAttrConflictMap(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyPlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionPlans = null)
    {
        var result = new Dictionary<INamedTypeSymbol, string[]>(SymbolEqualityComparer.Default);
        if (activePolyPlans.Count == 0)
            return result;

        var modelSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        var directPolyAttrs = new Dictionary<INamedTypeSymbol, HashSet<string>>(SymbolEqualityComparer.Default);

        void CollectUnqualifiedAttrs(INamedTypeSymbol concrete, HashSet<string> target)
        {
            if (IsAbstractOrInterface(concrete)) return;
            foreach (var a in GetFastAttributeMembers(coreAssembly, module, concrete, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (a.Namespace.Length == 0 && !a.IsXmlLanguage)
                    target.Add(a.XmlName);
            }
        }

        foreach (var kv in activePolyPlans)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            CollectUnqualifiedAttrs(kv.Key, set);
            foreach (var entry in kv.Value.DerivedEntries)
                CollectUnqualifiedAttrs(entry.DerivedType, set);
            if (set.Count > 0)
                directPolyAttrs[kv.Key] = set;
        }

        if (directPolyAttrs.Count == 0)
            return result;

        var propagated = new Dictionary<INamedTypeSymbol, HashSet<string>>(SymbolEqualityComparer.Default);
        foreach (var kv in directPolyAttrs)
            propagated[kv.Key] = new HashSet<string>(kv.Value, StringComparer.Ordinal);

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < models.Count; i++)
            {
                var m = models[i];
                var refs = new List<INamedTypeSymbol>();
                AddReferencedFastModels(coreAssembly, module, m, modelSet, activePolyPlans, refs, contextPreserveInitOnly, contextPropertyNamingPolicy, isRead: false, unionPlans: activeUnionPlans);
                for (int r = 0; r < refs.Count; r++)
                {
                    if (!propagated.TryGetValue(refs[r], out var childAttrs))
                        continue;
                    if (!propagated.TryGetValue(m, out var myAttrs))
                    {
                        myAttrs = [with(StringComparer.Ordinal)];
                        propagated[m] = myAttrs;
                    }
                    foreach (var name in childAttrs)
                    {
                        if (myAttrs.Add(name))
                            changed = true;
                    }
                }
            }
        }

        foreach (var kv in propagated)
        {
            var arr = kv.Value.ToArray();
            Array.Sort(arr, StringComparer.Ordinal);
            result[kv.Key] = arr;
        }
        return result;
    }

    private static string[]? CollectRootEntryPolyAttrConflicts(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        Dictionary<INamedTypeSymbol, string[]> polyAttrConflicts)
    {
        if (polyAttrConflicts.Count == 0)
            return null;
        HashSet<string>? combined = null;
        var leaves = new List<ITypeSymbol>(1);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol rawLeaf &&
                polyAttrConflicts.TryGetValue(NormalizeTupleNamedType(rawLeaf), out var attrs))
            {
                combined ??= [with(StringComparer.Ordinal)];
                for (int a = 0; a < attrs.Length; a++)
                    combined.Add(attrs[a]);
            }
        }
        if (combined is null || combined.Count == 0)
            return null;
        var arr = combined.ToArray();
        Array.Sort(arr, StringComparer.Ordinal);
        return arr;
    }

    private static void EmitPolyAttrConflictCheck(SourceWriter w, string[]? conflictAttrNames, string failStmt)
    {
        if (conflictAttrNames is null || conflictAttrNames.Length == 0)
            return;
        using (w.If("Options.TypeDiscriminatorAttribute is { Namespace.Length: 0 } __da"))
        {
            w.WriteLine("var __dcmp = Options.PropertyNameCaseInsensitive ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
            w.WriteIndented("if (");
            for (int i = 0; i < conflictAttrNames.Length; i++)
            {
                if (i > 0) w.Append(" || ");
                w.Append($"string.Equals(__da.Name, {Literal(conflictAttrNames[i])}, __dcmp)");
            }
            w.AppendLine($") {failStmt}");
        }
    }

    private static bool RootContainsCyclicModel(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> cyclicWriteModels)
    {
        if (cyclicWriteModels.Count == 0)
            return false;
        var leaves = new List<ITypeSymbol>(1);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol rawLeaf &&
                cyclicWriteModels.Contains(NormalizeTupleNamedType(rawLeaf)))
                return true;
        }
        return false;
    }

    private static bool RootUsesPolyWriteScope(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> polyWriteScopeModels)
    {
        if (polyWriteScopeModels.Count == 0)
            return false;
        var leaves = new List<ITypeSymbol>(1);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol rawLeaf &&
                polyWriteScopeModels.Contains(NormalizeTupleNamedType(rawLeaf)))
                return true;
        }
        return false;
    }

    private static void EmitPolyWriteScopeHelpers(SourceWriter w, bool supportsUtf8Literals)
    {
        string xmlnsPfx = Utf8BytesExpr(" xmlns:", supportsUtf8Literals);
        string eqQuote = Utf8BytesExpr("=\"", supportsUtf8Literals);
        string xsiTypePfx = Utf8BytesExpr(" xsi:type=\"", supportsUtf8Literals);
        string xmlnsXsi = Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals);
        string xsiNil = Utf8BytesExpr(" xsi:nil=\"true\"", supportsUtf8Literals);
        string xmlnsDefaultPfx = Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals);
        string selfClose = Utf8BytesExpr(" />", supportsUtf8Literals);

        using (w.TypeDeclaration("private struct __QNameScope"))
        {
            w.WriteLine("public readonly global::CoreXml.Xml10Edition Edition;");
            w.WriteLine("private global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<string, string>>? _syn;");
            w.WriteLine("public bool XsiInScope;");
            w.WriteLine("public int HistoryCount;");
            w.WriteLine("public bool DeclinedCollision;");
            w.WriteLine("private global::System.Collections.Generic.List<object>? _activeCycles;");
            w.WriteLine("public __QNameScope(global::CoreXml.Xml10Edition edition) { Edition = edition; _syn = null; XsiInScope = false; HistoryCount = 1; DeclinedCollision = false; _activeCycles = null; }");
            w.WriteLine("public readonly bool HasSyntheticBindings => _syn is { Count: > 0 };");
            w.WriteLine("public readonly int Count => _syn?.Count ?? 0;");
            w.WriteLine("public readonly void Restore(int saved) { if (_syn is not null && _syn.Count > saved) _syn.RemoveRange(saved, _syn.Count - saved); }");
            using (w.Method("public void PushCycle(object inst)"))
            {
                using (w.If("_activeCycles is { } list"))
                {
                    w.WriteLine("for (int i = 0; i < list.Count; i++) if (object.ReferenceEquals(list[i], inst)) throw new global::CoreXml.XmlProcessingException(\"A reference cycle was detected.\");");
                }
                w.WriteLine("(_activeCycles ??= new()).Add(inst);");
            }
            w.WriteLine("public readonly void PopCycle() { if (_activeCycles is { Count: > 0 } list) list.RemoveAt(list.Count - 1); }");
            using (w.Method("public readonly string? TryLookup(string ns, string defaultNs)"))
            {
                w.WriteLine("if (ns.Length == 0) return string.Empty;");
                w.WriteLine("if (string.Equals(ns, \"http://www.w3.org/XML/1998/namespace\", global::System.StringComparison.Ordinal)) return \"xml\";");
                using (w.If("_syn is { Count: > 0 } s"))
                {
                    using (w.For("int i = s.Count - 1; i >= 0; i--"))
                    {
                        using (w.If("string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)"))
                        {
                            w.WriteLine("string cand = s[i].Key; bool shadowed = false;");
                            w.WriteLine("for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
                            w.WriteLine("if (!shadowed) return cand;");
                        }
                    }
                }
                w.WriteReturn("defaultNs.Length != 0 && string.Equals(ns, defaultNs, global::System.StringComparison.Ordinal) ? string.Empty : null");
            }
            using (w.Method("public readonly string? TryLookupNonEmpty(string ns)"))
            {
                w.WriteLine("if (ns.Length == 0) return null;");
                w.WriteLine("if (string.Equals(ns, \"http://www.w3.org/XML/1998/namespace\", global::System.StringComparison.Ordinal)) return \"xml\";");
                using (w.If("_syn is { Count: > 0 } s"))
                {
                    using (w.For("int i = s.Count - 1; i >= 0; i--"))
                    {
                        using (w.If("s[i].Key.Length != 0 && string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)"))
                        {
                            w.WriteLine("string cand = s[i].Key; bool shadowed = false;");
                            w.WriteLine("for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
                            w.WriteLine("if (!shadowed) return cand;");
                        }
                    }
                }
                w.WriteReturn("null");
            }
            using (w.Method("public readonly bool IsPrefixBound(string cand)"))
            {
                using (w.If("_syn is { Count: > 0 } s"))
                {
                    w.WriteLine("for (int i = s.Count - 1; i >= 0; i--) if (string.Equals(s[i].Key, cand, global::System.StringComparison.Ordinal)) return true;");
                }
                w.WriteReturn("false");
            }
            using (w.Method("public readonly string Alloc(ref int idx)"))
            {
                using (w.While("true"))
                {
                    w.WriteLine("idx = checked(idx + 1);");
                    w.WriteLine("string cand = \"q\" + idx.ToString(global::System.Globalization.CultureInfo.InvariantCulture);");
                    w.WriteLine("if (!IsPrefixBound(cand)) return cand;");
                }
            }
            using (w.Method("public readonly string AllocNative()"))
            {
                w.WriteLine("string stem = \"p\" + HistoryCount.ToString(global::System.Globalization.CultureInfo.InvariantCulture);");
                w.WriteLine("string cand = stem;");
                w.WriteLine("int suffix = 0;");
                w.WriteLine("while (IsPrefixBound(cand)) { cand = stem + suffix.ToString(global::System.Globalization.CultureInfo.InvariantCulture); suffix = checked(suffix + 1); }");
                w.WriteReturn("cand");
            }
            w.WriteLine("public void Push(string pfx, string ns) { (_syn ??= new()).Add(new(pfx, ns)); HistoryCount++; }");
        }

        using (w.Method("private static void __WriteNilScoped(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string? childNs, string? parentNs, in __QNameScope scope)"))
        {
            w.WriteLine("string? __dp = !string.IsNullOrEmpty(childNs) && scope.HasSyntheticBindings ? scope.TryLookupNonEmpty(childNs!) : null;");
            w.WriteLine("sb.WriteByte((byte)'<');");
            w.WriteLine("if (__dp is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dp); sb.WriteByte((byte)':'); }");
            w.WriteLine("sb.Write(nameUtf8);");
            w.WriteLine($"sb.Write({xsiNil});");
            w.WriteLine($"if (!scope.XsiInScope) sb.Write({xmlnsXsi});");
            w.WriteLine($"if (__dp is null && !string.Equals(childNs ?? string.Empty, parentNs ?? string.Empty, global::System.StringComparison.Ordinal)) {{ sb.Write({xmlnsDefaultPfx}); if (!string.IsNullOrEmpty(childNs)) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, childNs!); sb.WriteByte((byte)'\"'); }}");
            w.WriteLine($"sb.Write({selfClose});");
        }

        using (w.Method("private static void __WritePolyDiscAttrs(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::CoreXml.XmlSerializerOptions options, global::System.ReadOnlySpan<byte> tokenUtf8, string derivedNs, global::System.ReadOnlySpan<byte> derivedNsEscUtf8, string elemNs, string elemDefaultNs, ref __QNameScope scope, out bool emitDeferredXsi, out string? deferredDiscPfx, out string? deferredDiscNs)"))
        {
            w.WriteLine("emitDeferredXsi = false; deferredDiscPfx = null; deferredDiscNs = null;");
            using (w.If("options.UseXsiTypeDiscriminator"))
            {
                w.WriteLine("string? __valPfx = null;");
                using (w.If("derivedNs.Length != 0"))
                {
                    w.WriteLine("string? __ex = scope.TryLookup(derivedNs, elemDefaultNs);");
                    w.WriteLine("if (__ex is not null) { if (__ex.Length != 0) __valPfx = __ex; }");
                    using (w.ElseIf("!string.Equals(derivedNs, elemNs, global::System.StringComparison.Ordinal)"))
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr(" xmlns:d2p1=\"", supportsUtf8Literals)});");
                        w.WriteLine("sb.Write(derivedNsEscUtf8); sb.WriteByte((byte)'\"');");
                        w.WriteLine("scope.Push(\"d2p1\", derivedNs);");
                        w.WriteLine("__valPfx = \"d2p1\";");
                    }
                }
                w.WriteLine($"sb.Write({xsiTypePfx});");
                w.WriteLine("if (__valPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __valPfx); sb.WriteByte((byte)':'); }");
                w.WriteLine("sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
                w.WriteLine("if (!scope.XsiInScope) { emitDeferredXsi = true; scope.XsiInScope = true; scope.HistoryCount++; }");
                w.WriteReturn();
            }
            w.WriteLine("var __da = options.TypeDiscriminatorAttribute;");
            w.WriteLine("string __discLocal = __da is not null ? __da.Name : \"type\";");
            w.WriteLine($"string __discNs = __da is not null ? __da.Namespace : {Literal(DefaultPolyDiscriminatorNamespace)};");
            using (w.If("__discNs.Length == 0"))
            {
                w.WriteLine($"sb.WriteByte((byte)' '); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discLocal); sb.Write({eqQuote}); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
                w.WriteReturn();
            }
            w.WriteLine("string? __discPfx = scope.TryLookupNonEmpty(__discNs);");
            w.WriteLine("if (__discPfx is null) { __discPfx = scope.AllocNative(); scope.Push(__discPfx, __discNs); deferredDiscPfx = __discPfx; deferredDiscNs = __discNs; }");
            w.WriteLine($"sb.WriteByte((byte)' '); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discPfx); sb.WriteByte((byte)':'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discLocal); sb.Write({eqQuote}); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        }

        using (w.Method("private static void __WriteDeferredPolyDecls(ref global::CoreXml.Internal.FastUtf8Buffer sb, bool emitDeferredXsi, string? deferredDiscPfx, string? deferredDiscNs, global::System.ReadOnlySpan<byte> nsDecl, bool includeNsDecl)"))
        {
            w.WriteLine($"if (emitDeferredXsi) sb.Write({xmlnsXsi});");
            using (w.If("deferredDiscPfx is not null"))
            {
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, deferredDiscPfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, deferredDiscNs!); sb.WriteByte((byte)'\"');");
            }
            w.WriteLine("if (includeNsDecl && !nsDecl.IsEmpty) sb.Write(nsDecl);");
        }

        using (w.Method("private static void __ValidateQNameWrite(string localName, string ns, global::CoreXml.Xml10Edition edition)"))
        {
            w.WriteLine("if (localName.Length == 0) throw new global::System.ArgumentException(\"A qualified name with a non-empty namespace must have a non-empty local name.\", \"localName\");");
            w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(localName, edition)) throw new global::System.ArgumentException(\"'\" + localName + \"' is not a valid XML NCName.\", \"localName\");");
            w.WriteLine("if (string.Equals(ns, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) throw new global::System.ArgumentException(\"The reserved xmlns namespace URI cannot qualify an XML qualified name.\", \"ns\");");
            using (w.For("int __i = 0; __i < ns.Length; __i++"))
            {
                w.WriteLine("char __c = ns[__i];");
                using (w.If("char.IsHighSurrogate(__c)"))
                {
                    w.WriteLine("if (__i + 1 >= ns.Length || !char.IsLowSurrogate(ns[++__i]))");
                    w.WriteLine("    throw new global::System.ArgumentException(\"Namespace URI contains an unpaired surrogate character.\", \"ns\");");
                }
                using (w.ElseIf("char.IsLowSurrogate(__c) || (__c < 0x20 && __c is not ('\\t' or '\\n' or '\\r')) || __c is '\\uFFFE' or '\\uFFFF'"))
                {
                    w.WriteLine("throw new global::System.ArgumentException(\"Namespace URI contains an invalid XML character.\", \"ns\");");
                }
            }
        }

        using (w.Method("private static void __WriteQNameAttrInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> attrPrefix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx)"))
        {
            w.WriteLine("if (isEmpty) { sb.Write(attrPrefix); sb.WriteByte((byte)'\"'); return; }");
            w.WriteLine("__ValidateQNameWrite(localName, ns, scope.Edition);");
            w.WriteLine("string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
            using (w.If("__pfx is null"))
            {
                w.WriteLine("__pfx = scope.Alloc(ref synIdx);");
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
                w.WriteLine("scope.Push(__pfx, ns);");
            }
            w.WriteLine("sb.Write(attrPrefix);");
            w.WriteLine("if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
            w.WriteLine("sb.WriteByte((byte)'\"');");
        }

        using (w.Method("private static void __WriteQNameElemInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> openPrefix, global::System.ReadOnlySpan<byte> nsDecl, global::System.ReadOnlySpan<byte> closeTag, global::System.ReadOnlySpan<byte> emptyTag, string localName, string ns, bool isEmpty, string elemDefaultNs, in __QNameScope scope)"))
        {
            w.WriteLine("if (isEmpty) { sb.Write(emptyTag); return; }");
            w.WriteLine("__ValidateQNameWrite(localName, ns, scope.Edition);");
            w.WriteLine("string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
            w.WriteLine("string? __synPfx = null;");
            w.WriteLine("if (__pfx is null) { int __si = 0; __pfx = scope.Alloc(ref __si); __synPfx = __pfx; }");
            w.WriteLine("sb.Write(openPrefix);");
            using (w.If("__synPfx is not null"))
            {
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __synPfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
            }
            w.WriteLine("if (!nsDecl.IsEmpty) sb.Write(nsDecl);");
            w.WriteLine("sb.WriteByte((byte)'>');");
            w.WriteLine("if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
            w.WriteLine("sb.Write(closeTag);");
        }

        using (w.Method("private static void __WriteQNameTextInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nsSuffix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx)"))
        {
            w.WriteLine("if (isEmpty) { if (!nsSuffix.IsEmpty) sb.Write(nsSuffix); sb.WriteByte((byte)'>'); return; }");
            w.WriteLine("__ValidateQNameWrite(localName, ns, scope.Edition);");
            w.WriteLine("string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
            using (w.If("__pfx is null"))
            {
                w.WriteLine("__pfx = scope.Alloc(ref synIdx);");
                w.WriteLine($"sb.Write({xmlnsPfx}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write({eqQuote}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
                w.WriteLine("scope.Push(__pfx, ns);");
            }
            w.WriteLine("if (!nsSuffix.IsEmpty) sb.Write(nsSuffix);");
            w.WriteLine("sb.WriteByte((byte)'>');");
            w.WriteLine("if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
            w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        }
    }

    private static bool HasNonScalarWriteMembers(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> writeSet,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        if (IsAbstractOrInterface(model) || IsCSharpUnion(module, model) || GetTextMember(coreAssembly, model) is not null)
            return false;
        foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
        {
            if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                continue;
            if (elem.IsLeafConverter || elem.IsChoice || elem.HasComplexArrayRules)
                return true;
            if (TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out _) ||
                TryClassifyFastDictionary(coreAssembly, module, elem.Type, out _, out _))
                return true;
            if (UnwrapNullable(coreAssembly, elem.Type) is INamedTypeSymbol rawChild &&
                writeSet.Contains(NormalizeTupleNamedType(rawChild)))
                return true;
        }
        return false;
    }

    private static void EmitPolyWriteAllowlistCheck(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        string valVar,
        string failStmt)
    {
        w.WriteLine($"var __rt = ((global::System.Object){valVar}).GetType();");
        w.WriteIndented("if (");
        bool first = true;
        if (!IsAbstractOrInterface(baseModel))
        {
            w.Append($"__rt != typeof({FormatTypeNoTupleNames(baseModel)})");
            first = false;
        }
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            if (!first) w.Append(" && ");
            first = false;
            w.Append($"__rt != typeof({FormatTypeNoTupleNames(plan.DerivedEntries[i].DerivedType)})");
        }
        w.AppendLine($") {failStmt}");
    }

    private static void EmitPolyWriteMethod(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        HashSet<INamedTypeSymbol> cyclicWriteModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        string baseFull = FormatTypeNoTupleNames(baseModel);
        string baseSimple = FastMethodName(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);

        using (w.Method($"private void __WritePoly_{baseSimple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {baseFull} o, global::System.ReadOnlySpan<byte> __nameUtf8, string? __elemNs, string? __parentNs, bool __isRoot, int __depth, bool ignoreNull, bool ignoreDefault, ref __QNameScope __qScope)"))
        {
            w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            w.WriteLine("var __rt = ((global::System.Object)o).GetType();");
            using (w.If("!__isRoot && !Options.UseXsiTypeDiscriminator && Options.TypeDiscriminatorAttribute is null"))
            {
                if (hasConcreteBase)
                    w.WriteLine($"if (__rt != typeof({baseFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                else
                    w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
            }
            w.WriteLine("int __savedSyn = __qScope.Count;");
            w.WriteLine("bool __savedXsi = __qScope.XsiInScope;");
            w.WriteLine("int __savedHist = __qScope.HistoryCount;");
            w.WriteLine("if (!__isRoot) __qScope.HistoryCount++;");
            using (w.Try())
            {
                w.WriteLine("string __eNs = __elemNs ?? string.Empty;");
                w.WriteLine("string __pNs = __parentNs ?? string.Empty;");
                w.WriteLine("string? __dynPfx = !__isRoot && __eNs.Length != 0 && __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(__eNs) : null;");
                w.WriteLine("bool __includeNsDecl = __dynPfx is null && (__isRoot ? __eNs.Length != 0 : !string.Equals(__eNs, __pNs, global::System.StringComparison.Ordinal));");
                w.WriteLine("string __elemDefaultNs = __dynPfx is not null ? __pNs : __eNs;");
                w.WriteLine("string? __nsDeclStr = __includeNsDecl ? __eNs : null;");

                void EmitOpenTag()
                {
                    w.WriteLine("sb.WriteByte((byte)'<');");
                    w.WriteLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
                    w.WriteLine("sb.Write(__nameUtf8);");
                }

                void EmitCloseTag()
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</", supportsUtf8Literals)});");
                    w.WriteLine("if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
                    w.WriteLine("sb.Write(__nameUtf8); sb.WriteByte((byte)'>');");
                }

                void EmitWriteDecls(string emitXsiVar, string discPfxVar, string discNsVar)
                {
                    w.WriteLine($"if ({emitXsiVar}) sb.Write({Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)});");
                    w.WriteLine($"if ({discPfxVar} is not null) {{ sb.Write({Utf8BytesExpr(" xmlns:", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, {discPfxVar}); sb.Write({Utf8BytesExpr("=\"", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, {discNsVar}!); sb.WriteByte((byte)'\"'); }}");
                    w.WriteLine($"if (__nsDeclStr is not null) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }}");
                }

                void EmitConcreteBranch(INamedTypeSymbol target, string? token, bool isFirst)
                {
                    string targetFull = FormatTypeNoTupleNames(target);
                    string targetSimple = FastMethodName(target);
                    bool hasAttrs = HasAttributeProperties(coreAssembly, target);
                    bool hasQNameAttrs = HasQNameAttribute(coreAssembly, module, target, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    var textFastMember = GetFastTextMember(coreAssembly, module, target, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    var textProp = textFastMember?.Property;
                    bool hasQNameText = HasQNameTextMember(coreAssembly, module, target, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    bool targetHasNs = nsModels.Contains(target);
                    bool targetInScope = qNameScopeModels.Contains(target);
                    string targetNsArg = targetHasNs ? ", (__elemDefaultNs.Length == 0 ? null : __elemDefaultNs)" : "";
                    string targetDepthArg = (supportIndentation || cyclicWriteModels.Contains(target)) ? ", __depth" : "";
                    string targetScopeArg = targetInScope ? ", ref __qScope" : "";

                    string cond = $"__rt == typeof({targetFull})";
                    using (isFirst ? w.If(cond) : w.ElseIf(cond))
                    {
                        w.WriteLine($"var __dv = ({targetFull})o;");
                        EmitOpenTag();

                        if (token is not null)
                        {
                            string derivedNs = GetRootNamespace(coreAssembly, target);
                            string derivedNsEsc = EscapeXmlAttribute(derivedNs);
                            string derivedNsEscExpr = derivedNsEsc.Length == 0 ? "global::System.ReadOnlySpan<byte>.Empty" : Utf8BytesExpr(derivedNsEsc, supportsUtf8Literals);
                            w.WriteLine($"__WritePolyDiscAttrs(ref sb, Options, {Utf8BytesExpr(token, supportsUtf8Literals)}, {Literal(derivedNs)}, {derivedNsEscExpr}, __eNs, __elemDefaultNs, ref __qScope, out bool __emXsi, out string? __dPfx, out string? __dNs);");
                        }

                        if (hasQNameAttrs || hasQNameText)
                            w.WriteLine("int __qSyn = 0;");

                        if (hasAttrs)
                        {
                            if (hasQNameAttrs)
                                w.WriteLine($"AppendAttributes{targetSimple}(ref sb, __dv, __elemDefaultNs, ignoreDefault, ref __qScope, ref __qSyn);");
                            else
                                w.WriteLine($"AppendAttributes{targetSimple}(ref sb, __dv, ignoreDefault);");
                        }

                        if (hasQNameText && textFastMember is { } qtm)
                        {
                            string propAccess = FormatFastMemberAccess(target, qtm, "__dv");
                            string nullThrow = !qtm.IsGetNullable
                                ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{qtm.XmlName}' does not allow a null getter result.") + "); "
                                : "";
                            w.WriteLine($"var __qtx = {propAccess}; if (__qtx is null) {{ {nullThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(qtm.XmlName)}); }}");
                            using (w.If("__qtx.IsEmpty"))
                            {
                                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                                else w.WriteLine($"if (__nsDeclStr is not null) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }}");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                            }
                            using (w.Else())
                            {
                                w.WriteLine("__ValidateQNameWrite(__qtx.Name, __qtx.Namespace, __qScope.Edition);");
                                w.WriteLine("string? __qpfx = __qScope.TryLookup(__qtx.Namespace, __elemDefaultNs);");
                                using (w.If("__qpfx is null"))
                                {
                                    w.WriteLine("__qpfx = __qScope.Alloc(ref __qSyn);");
                                    w.WriteLine($"sb.Write({Utf8BytesExpr(" xmlns:", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qpfx); sb.Write({Utf8BytesExpr("=\"", supportsUtf8Literals)}); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __qtx.Namespace); sb.WriteByte((byte)'\"');");
                                    w.WriteLine("__qScope.Push(__qpfx, __qtx.Namespace);");
                                }
                                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                                else w.WriteLine($"if (__nsDeclStr is not null) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }}");
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteLine("if (__qpfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qpfx); sb.WriteByte((byte)':'); }");
                                w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qtx.Name);");
                            }
                            EmitCloseTag();
                        }
                        else if (textFastMember is { } ntm && textProp is not null && IsNullableValueType(textProp.Type) && !ntm.IsRequired)
                        {
                            if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                            else w.WriteLine($"if (__nsDeclStr is not null) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }}");
                            using (w.If($"{FormatFastPropertyAccess(target, textProp, "__dv")} is not null"))
                            {
                                w.WriteLine("sb.WriteByte((byte)'>');");
                                w.WriteLine($"Serialize{targetSimple}(ref sb, __dv{targetDepthArg}{targetNsArg}, ignoreNull, ignoreDefault{targetScopeArg});");
                                EmitCloseTag();
                            }
                            using (w.Else())
                            {
                                if (!ntm.IsGetNullable)
                                    w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{ntm.XmlName}' does not allow a null getter result.")});");
                                w.WriteLine($"sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                            }
                        }
                        else if (textProp is not null)
                        {
                            if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                            else w.WriteLine($"if (__nsDeclStr is not null) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }}");
                            w.WriteLine("sb.WriteByte((byte)'>');");
                            w.WriteLine($"Serialize{targetSimple}(ref sb, __dv{targetDepthArg}{targetNsArg}, ignoreNull, ignoreDefault{targetScopeArg});");
                            EmitCloseTag();
                        }
                        else
                        {
                            if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                            else w.WriteLine($"if (__nsDeclStr is not null) {{ sb.Write({Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)}); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }}");
                            w.WriteLine("int __tagEnd = sb.Length;");
                            w.WriteLine("sb.WriteByte((byte)'>');");
                            w.WriteLine($"Serialize{targetSimple}(ref sb, __dv{targetDepthArg}{targetNsArg}, ignoreNull, ignoreDefault{targetScopeArg});");
                            w.WriteLine("if (__qScope.DeclinedCollision) return;");
                            using (w.If("sb.Length > __tagEnd + 1"))
                            {
                                EmitCloseTag();
                            }
                            using (w.Else())
                            {
                                w.WriteLine($"sb.Length = __tagEnd; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                            }
                        }
                    }
                }

                bool firstBranch = true;
                if (hasConcreteBase)
                {
                    EmitConcreteBranch(baseModel, token: null, isFirst: true);
                    firstBranch = false;
                }
                for (int i = 0; i < plan.DerivedEntries.Length; i++)
                {
                    EmitConcreteBranch(plan.DerivedEntries[i].DerivedType, plan.DerivedEntries[i].Token, isFirst: firstBranch);
                    firstBranch = false;
                }
                using (w.Else())
                {
                    w.WriteLine("throw new global::System.NotSupportedException(__isRoot ? \"Runtime root type is not explicitly registered.\" : \"Runtime type is not explicitly registered.\");");
                }
            }
            using (w.Finally())
            {
                w.WriteLine("__qScope.Restore(__savedSyn);");
                w.WriteLine("__qScope.XsiInScope = __savedXsi;");
                w.WriteLine("__qScope.HistoryCount = __savedHist;");
            }
        }
    }

    // -------------------------------------------------------------------------
    // CoreXmlWriter Polymorphic Helpers & Dispatch
    // -------------------------------------------------------------------------

    private static void EmitCoreWritePolyHelpers(SourceWriter w)
    {
        using (w.Method("private void __WriteCorePolyDisc(global::CoreXml.CoreXmlWriter w, string token, string derivedNs, string elemNs)"))
        {
            using (w.If("Options.UseXsiTypeDiscriminator"))
            {
                using (w.If("derivedNs.Length != 0"))
                {
                    w.WriteLine("string? __pfx = w.LookupPrefix(derivedNs);");
                    using (w.If("__pfx is not null"))
                    {
                        w.WriteLine("w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", __pfx.Length == 0 ? token : __pfx + \":\" + token);");
                        w.WriteReturn();
                    }
                    using (w.If("!string.Equals(derivedNs, elemNs, global::System.StringComparison.Ordinal)"))
                    {
                        w.WriteLine("w.WriteAttributeString(\"xmlns\", \"d2p1\", \"http://www.w3.org/2000/xmlns/\", derivedNs);");
                        w.WriteLine("w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", \"d2p1:\" + token);");
                        w.WriteReturn();
                    }
                }
                w.WriteLine("w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", token);");
                w.WriteReturn();
            }
            w.WriteLine("var __da = Options.TypeDiscriminatorAttribute;");
            w.WriteLine($"string __discLocal = __da is not null ? __da.Name : \"type\"; string __discNs = __da is not null ? __da.Namespace : {Literal(DefaultPolyDiscriminatorNamespace)};");
            w.WriteLine("w.WriteAttributeString(__discLocal, __discNs, token);");
        }
        using (w.Method("private static void __PushCoreCycle(ref global::System.Collections.Generic.List<object>? active, object inst)"))
        {
            using (w.If("active is not null"))
            {
                w.WriteLine("for (int i = 0; i < active.Count; i++) if (object.ReferenceEquals(active[i], inst)) throw new global::CoreXml.XmlProcessingException(\"A reference cycle was detected.\");");
            }
            w.WriteLine("(active ??= new()).Add(inst);");
        }
        using (w.Method("private static void __PopCoreCycle(global::System.Collections.Generic.List<object>? active)"))
        {
            w.WriteLine("if (active is { Count: > 0 }) active.RemoveAt(active.Count - 1);");
        }
    }

    private static void EmitCoreWritePolyMethod(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        IAssemblySymbol coreAssembly,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        HashSet<INamedTypeSymbol> cyclicWriteModels)
    {
        string baseFull = FormatTypeNoTupleNames(baseModel);
        string baseSimple = FastMethodName(baseModel);
        bool isCyclic = cyclicWriteModels.Contains(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);
        bool baseUsesQName = qNameWriteModels.Contains(baseModel);
        string cycleParam = isCyclic ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "";
        string qParam = baseUsesQName ? ", int __qBaseSyn" : "";

        using (w.Method($"private void __WriteCorePoly_{baseSimple}(global::CoreXml.CoreXmlWriter w, string __elemName, string __elemNs, {baseFull} o, int __depth, bool ignoreNull, bool ignoreDefault, bool __isRoot{cycleParam}{qParam})"))
        {
            w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            w.WriteLine("var __rt = ((global::System.Object)o).GetType();");
            using (w.If("!__isRoot && !Options.UseXsiTypeDiscriminator && Options.TypeDiscriminatorAttribute is null"))
            {
                if (hasConcreteBase)
                    w.WriteLine($"if (__rt != typeof({baseFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                else
                    w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
            }

            void EmitBranch(INamedTypeSymbol target, string? token, bool isFirst)
            {
                string targetFull = FormatTypeNoTupleNames(target);
                string targetSimple = FastMethodName(target);
                bool targetUsesQName = qNameWriteModels.Contains(target);
                bool targetIsCyclic = cyclicWriteModels.Contains(target);
                string cond = $"__rt == typeof({targetFull})";
                using (isFirst ? w.If(cond) : w.ElseIf(cond))
                {
                    w.WriteLine("w.WriteStartElement(__elemName, __elemNs);");
                    if (token is not null)
                    {
                        string derivedNs = GetRootNamespace(coreAssembly, target);
                        w.WriteLine($"__WriteCorePolyDisc(w, {Literal(token)}, {Literal(derivedNs)}, __elemNs);");
                    }
                    string targetCycleArg = targetIsCyclic ? ", ref __activeCycles" : "";
                    string targetQArg = targetUsesQName ? ", " + (baseUsesQName ? "__qBaseSyn" : "0") : "";
                    w.WriteLine($"__WriteCore_{targetSimple}(w, ({targetFull})o, __depth, ignoreNull, ignoreDefault{targetCycleArg}{targetQArg});");
                    w.WriteLine("w.WriteEndElement();");
                }
            }

            bool firstBranch = true;
            if (hasConcreteBase)
            {
                EmitBranch(baseModel, token: null, isFirst: true);
                firstBranch = false;
            }
            for (int i = 0; i < plan.DerivedEntries.Length; i++)
            {
                EmitBranch(plan.DerivedEntries[i].DerivedType, plan.DerivedEntries[i].Token, isFirst: firstBranch);
                firstBranch = false;
            }
            using (w.Else())
            {
                w.WriteLine("throw new global::System.NotSupportedException(__isRoot ? \"Runtime root type is not explicitly registered.\" : \"Runtime type is not explicitly registered.\");");
            }
        }
    }

    // -------------------------------------------------------------------------
    // Bounded Small-Payload Pipe Check for Polymorphic Models
    // -------------------------------------------------------------------------

    private static bool CanEmitPolySmallPipeCheck(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyPlans,
        HashSet<INamedTypeSymbol> visiting,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionPlans = null)
    {
        if (!visiting.Add(model))
            return true; // Cyclic edge: allowed via runtime depth + budget bound!
        try
        {
            if (activeUnionPlans is not null && activeUnionPlans.TryGetValue(model, out var up))
            {
                if (up.NeedsDefensiveCopy)
                    return false;
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    var uLeaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                    for (int li = 0; li < uLeaves.Count; li++)
                    {
                        var leaf = UnwrapNullable(coreAssembly, uLeaves[li]);
                        if (IsFlatBoundedScalar(coreAssembly, leaf, contextType) ||
                            leaf.SpecialType == SpecialType.System_String ||
                            IsPipeByteArrayType(coreAssembly, uLeaves[li]) ||
                            IsPipeVariableLengthExtendedScalar(coreAssembly, leaf))
                            continue;
                        if (leaf is INamedTypeSymbol rawNested)
                        {
                            var nested = NormalizeTupleNamedType(rawNested);
                            if (writeSet.Contains(nested) &&
                                CanEmitPolySmallPipeCheck(coreAssembly, module, nested, writeSet, activePolyPlans, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activeUnionPlans))
                                continue;
                        }
                        return false;
                    }
                }
                return true;
            }
            if (activePolyPlans.TryGetValue(model, out var pp))
            {
                for (int i = 0; i < pp.DerivedEntries.Length; i++)
                {
                    if (!CanEmitPolySmallPipeCheck(coreAssembly, module, pp.DerivedEntries[i].DerivedType, writeSet, activePolyPlans, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activeUnionPlans))
                        return false;
                }
            }
            if (IsAbstractOrInterface(model))
                return true;

            foreach (var member in EnumerateAllFastMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (member.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                    continue;
                if (member.IsLeafConverter)
                    return false;
                var leaves = new List<ITypeSymbol>(1);
                CollectFastMemberLeafTypes(coreAssembly, module, member, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    var leaf = UnwrapNullable(coreAssembly, leaves[li]);
                    if (leaf.SpecialType == SpecialType.System_Object && (member.IsChoice || member.HasComplexArrayRules))
                        continue;
                    if (IsFlatBoundedScalar(coreAssembly, leaf, contextType) ||
                        leaf.SpecialType == SpecialType.System_String ||
                        IsPipeByteArrayType(coreAssembly, leaves[li]) ||
                        IsPipeVariableLengthExtendedScalar(coreAssembly, leaf))
                    {
                        continue;
                    }
                    if (leaf is INamedTypeSymbol rawNested)
                    {
                        var nested = NormalizeTupleNamedType(rawNested);
                        if (writeSet.Contains(nested) &&
                            CanEmitPolySmallPipeCheck(coreAssembly, module, nested, writeSet, activePolyPlans, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activeUnionPlans))
                        {
                            continue;
                        }
                    }
                    return false;
                }
            }
            return true;
        }
        finally
        {
            visiting.Remove(model);
        }
    }

    private static void EmitPolySmallPipeHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyPlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionPlans = null)
    {
        if (activeUnionPlans is not null && activeUnionPlans.TryGetValue(m, out var up))
        {
            EmitUnionSmallPipeHelper(w, coreAssembly, module, m, up, writeSet, activePolyPlans, activeUnionPlans);
            return;
        }
        var full = FormatTypeNoTupleNames(m);
        var simple = FastMethodName(m);
        bool isPoly = activePolyPlans.TryGetValue(m, out var pp);
        bool isStruct = m.TypeKind == TypeKind.Struct;
        string paramMod = isStruct ? "in " : "";

        // Concrete helper for non-abstract models
        if (!IsAbstractOrInterface(m))
        {
            using (w.Method($"private static bool __IsSmallPipePolyConcrete_{simple}({paramMod}{full} o, ref int __rem, int __d)"))
            {
                w.WriteLine("if (__d > 32 || (__rem -= 64) <= 0) return false;");
                int idx = 0;
                foreach (var member in EnumerateAllFastMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (member.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || member.IsLeafConverter)
                        continue;
                    var propAccess = FormatFastMemberAccess(m, member, "o");
                    if (member.IsChoice)
                        EmitChoicePipeMemberCheck(w, coreAssembly, module, member, propAccess, writeSet, activePolyPlans, activeUnionPlans, ref idx);
                    else if (member.HasComplexArrayRules)
                        EmitComplexArrayPipeMemberCheck(w, coreAssembly, module, member.Type, member.ArrayItemRules, 0, propAccess, writeSet, activePolyPlans, activeUnionPlans, ref idx);
                    else
                        EmitPolyPipeMemberCheck(w, coreAssembly, module, member.Type, propAccess, writeSet, activePolyPlans, ref idx, activeUnionPlans);
                }
                w.WriteReturn("true");
            }
        }

        // Polymorphic dispatch helper for polymorphic bases
        if (isPoly && pp is not null)
        {
            using (w.Method($"private static bool __IsSmallPipePoly_{simple}({full} o, ref int __rem, int __d)"))
            {
                w.WriteLine("if (__d > 32 || (__rem -= 128) <= 0) return false;");
                w.WriteLine("var __rt = ((global::System.Object)o).GetType();");
                bool first = true;
                if (!IsAbstractOrInterface(m))
                {
                    w.WriteLine($"if (__rt == typeof({full})) return __IsSmallPipePolyConcrete_{simple}(o, ref __rem, __d);");
                    first = false;
                }
                for (int i = 0; i < pp.DerivedEntries.Length; i++)
                {
                    var d = pp.DerivedEntries[i].DerivedType;
                    string dFull = FormatTypeNoTupleNames(d);
                    string dSimple = FastMethodName(d);
                    w.WriteLine($"{(first ? "if" : "else if")} (__rt == typeof({dFull})) return __IsSmallPipePolyConcrete_{dSimple}(({dFull})o, ref __rem, __d);");
                    first = false;
                }
                w.WriteReturn("false");
            }
        }
    }

    private static void EmitPolyPipeMemberCheck(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol memberType,
        string expr,
        HashSet<INamedTypeSymbol> writeSet,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyPlans,
        ref int idx,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionPlans = null)
    {
        var t = UnwrapNullable(coreAssembly, memberType);
        if (IsPipeByteArrayType(coreAssembly, memberType))
        {
            w.WriteLine($"if ({expr} is {{ Length: > 3072 }}) return false;");
            return;
        }
        if (t.SpecialType == SpecialType.System_String)
        {
            string sv = "__ps" + (idx++).ToString(CultureInfo.InvariantCulture);
            w.WriteLine($"if ({expr} is {{ }} {sv}) {{ if ({sv}.Length > 4096 || (__rem -= {sv}.Length) <= 0) return false; }}");
            return;
        }
        if (IsPipeVariableLengthExtendedScalar(coreAssembly, t))
        {
            EmitPipeVariableLengthGuard(w, coreAssembly, memberType, expr, idx++);
            return;
        }
        if (TryClassifyFastCollection(coreAssembly, module, memberType, out var colKind, out var itemType))
        {
            string id = (idx++).ToString(CultureInfo.InvariantCulture);
            string cv = "__pc" + id;
            string iv = "__pi" + id;
            if (colKind == FastCollectionKind.ImmutableArray)
            {
                if (IsNullableValueType(memberType))
                    w.WriteLine($"if ({expr} is {{ }} {cv}) {{ if ({cv}.IsDefault || {cv}.Length > 32) return false; foreach (var {iv} in {cv}) {{");
                else
                    w.WriteLine($"{{ var {cv} = {expr}; if ({cv}.IsDefault || {cv}.Length > 32) return false; foreach (var {iv} in {cv}) {{");
            }
            else if (colKind is FastCollectionKind.Array)
            {
                w.WriteLine($"if ({expr} is {{ }} {cv}) {{ if ({cv}.Length > 32) return false; foreach (var {iv} in {cv}) {{");
            }
            else if (colKind is FastCollectionKind.ExactList or FastCollectionKind.ObjectModelCollection or FastCollectionKind.ReadOnlyCollection or FastCollectionKind.FrozenSet)
            {
                w.WriteLine($"if ({expr} is {{ }} {cv}) {{ if ({cv}.Count > 32) return false; foreach (var {iv} in {cv}) {{");
            }
            else
            {
                w.WriteLine($"if ({expr} is {{ }} {cv}) {{ int {cv}n = 0; foreach (var {iv} in {cv}) {{ if (++{cv}n > 32) return false;");
            }
            EmitPolyPipeMemberCheck(w, coreAssembly, module, itemType, iv, writeSet, activePolyPlans, ref idx, activeUnionPlans);
            w.WriteLine("} }");
            return;
        }
        if (TryClassifyFastDictionary(coreAssembly, module, memberType, out _, out var valType))
        {
            string id = (idx++).ToString(CultureInfo.InvariantCulture);
            string dv = "__pd" + id;
            string kv = "__pkv" + id;
            w.WriteLine($"if ({expr} is {{ }} {dv}) {{ if ({dv}.Count > 32) return false; foreach (var {kv} in {dv}) {{ if ({kv}.Key is {{ Length: > 256 }}) return false;");
            EmitPolyPipeMemberCheck(w, coreAssembly, module, valType, kv + ".Value", writeSet, activePolyPlans, ref idx, activeUnionPlans);
            w.WriteLine("} }");
            return;
        }
        if (t is INamedTypeSymbol rawNested)
        {
            var nested = NormalizeTupleNamedType(rawNested);
            if (!writeSet.Contains(nested))
                return;
            string nSimple = FastMethodName(nested);
            string nv = "__pn" + (idx++).ToString(CultureInfo.InvariantCulture);
            if (activeUnionPlans is not null && activeUnionPlans.ContainsKey(nested))
            {
                if (nested.TypeKind == TypeKind.Struct && IsNullableValueType(memberType))
                    w.WriteLine($"if ({expr} is {{ }} {nv}) {{ if (!__IsSmallPipeUnion_{nSimple}(in {nv}, ref __rem, __d + 1)) return false; }}");
                else if (nested.TypeKind == TypeKind.Struct)
                    w.WriteLine($"{{ var {nv} = {expr}; if (!__IsSmallPipeUnion_{nSimple}(in {nv}, ref __rem, __d + 1)) return false; }}");
                else
                    w.WriteLine($"if ({expr} is {{ }} {nv} && !__IsSmallPipeUnion_{nSimple}({nv}, ref __rem, __d + 1)) return false;");
            }
            else if (activePolyPlans.ContainsKey(nested))
            {
                w.WriteLine($"if ({expr} is {{ }} {nv} && !__IsSmallPipePoly_{nSimple}({nv}, ref __rem, __d + 1)) return false;");
            }
            else if (nested.TypeKind == TypeKind.Struct && IsNullableValueType(memberType))
            {
                w.WriteLine($"if ({expr} is {{ }} {nv}) {{ if (!__IsSmallPipePolyConcrete_{nSimple}(in {nv}, ref __rem, __d + 1)) return false; }}");
            }
            else if (nested.TypeKind == TypeKind.Struct)
            {
                w.WriteLine($"{{ var {nv} = {expr}; if (!__IsSmallPipePolyConcrete_{nSimple}(in {nv}, ref __rem, __d + 1)) return false; }}");
            }
            else
            {
                string nFull = FormatTypeNoTupleNames(nested);
                w.WriteLine($"if ({expr} is {{ }} {nv}) {{ if (((global::System.Object){nv}).GetType() != typeof({nFull}) || !__IsSmallPipePolyConcrete_{nSimple}({nv}, ref __rem, __d + 1)) return false; }}");
            }
        }
    }

    // -------------------------------------------------------------------------
    // FastRead Polymorphic Helpers, PendingPoly<B>, ReadPoly<B>, MaterializePoly<B>
    // -------------------------------------------------------------------------

    private static void EmitPolyReadSupportHelpers(SourceWriter w, bool supportsUtf8Literals)
    {
        string typeBytes = Utf8BytesExpr("type", supportsUtf8Literals);
        using (w.TypeDeclaration("private readonly struct __PolyReadCtx"))
        {
            w.WriteLine("public readonly bool UseXsiType;");
            w.WriteLine("public readonly bool UsesNested;");
            w.WriteLine("public readonly byte[]? CustomLocalUtf8;");
            w.WriteLine("public readonly string? CustomNs;");
            using (w.Method("public __PolyReadCtx(global::CoreXml.XmlSerializerOptions options)"))
            {
                w.WriteLine("UseXsiType = options.UseXsiTypeDiscriminator;");
                w.WriteLine("var da = options.TypeDiscriminatorAttribute;");
                w.WriteLine("UsesNested = UseXsiType || da is not null;");
                w.WriteLine("CustomLocalUtf8 = da is not null ? global::System.Text.Encoding.UTF8.GetBytes(da.Name) : null;");
                w.WriteLine("CustomNs = da?.Namespace;");
            }
            w.WriteLine($"public global::System.ReadOnlySpan<byte> DiscLocalUtf8 => UseXsiType ? global::System.ReadOnlySpan<byte>.Empty : (CustomLocalUtf8 is not null ? (global::System.ReadOnlySpan<byte>)CustomLocalUtf8 : {typeBytes});");
            w.WriteLine($"public string DiscNs => UseXsiType ? string.Empty : (CustomNs ?? {Literal(DefaultPolyDiscriminatorNamespace)});");
        }
    }

    private static void EmitPolyAttrNameTables(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        Dictionary<INamedTypeSymbol, PolymorphicPlan> activePolyReadPlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var polyBranches = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var kv in activePolyReadPlans)
        {
            if (!IsAbstractOrInterface(kv.Key))
                polyBranches.Add(kv.Key);
            for (int i = 0; i < kv.Value.DerivedEntries.Length; i++)
                polyBranches.Add(kv.Value.DerivedEntries[i].DerivedType);
        }
        if (activeUnionReadPlans is not null)
        {
            foreach (var kv in activeUnionReadPlans)
            {
                if (kv.Value.Representation != 1) continue;
                for (int ci = 0; ci < kv.Value.Cases.Length; ci++)
                {
                    if (UnwrapNullable(coreAssembly, kv.Value.Cases[ci].NonNullCaseType) is INamedTypeSymbol rawCase &&
                        !IsAbstractOrInterface(rawCase) && !IsScalar(coreAssembly, rawCase) && rawCase.TypeKind != TypeKind.Enum)
                    {
                        polyBranches.Add(NormalizeTupleNamedType(rawCase));
                    }
                }
            }
        }
        foreach (var m in readModels)
        {
            if (!polyBranches.Contains(m) || IsAbstractOrInterface(m))
                continue;
            var attrs = GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
            if (attrs.Length == 0)
                continue;
            var unqualified = new List<string>(attrs.Length);
            for (int i = 0; i < attrs.Length; i++)
            {
                if (!attrs[i].IsXmlLanguage)
                    unqualified.Add(attrs[i].XmlName);
            }
            w.WriteIndented($"private static readonly string[] __PolyAttrNames_{FastMethodName(m)} = ");
            if (unqualified.Count == 0)
            {
                w.AppendLine("global::System.Array.Empty<string>();");
            }
            else
            {
                w.Append("new string[] { ");
                for (int i = 0; i < unqualified.Count; i++)
                {
                    if (i > 0) w.Append(", ");
                    w.Append(Literal(unqualified[i]));
                }
                w.AppendLine(" };");
            }
        }
    }

    private static void EmitPolyPendingClass(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers)
    {
        string simple = FastMethodName(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);
        bool needsDispose = hasBuffers.Contains(baseModel);

        using (w.TypeDeclaration($"private sealed class PendingPoly{simple}"))
        {
            w.WriteLine("public int Kind;");
            if (hasConcreteBase)
            {
                string bPending = "Pending" + simple;
                w.WriteLine($"public {bPending}{(structModels.Contains(baseModel) ? " P0;" : "? P0;")}");
            }
            for (int i = 0; i < plan.DerivedEntries.Length; i++)
            {
                var d = plan.DerivedEntries[i].DerivedType;
                string dPending = "Pending" + FastMethodName(d);
                w.WriteLine($"public {dPending}{(structModels.Contains(d) ? "" : "?")} P{i + 1};");
            }
            if (needsDispose)
            {
                using (w.Method("public void Dispose()"))
                {
                    using (w.Switch("Kind"))
                    {
                        if (hasConcreteBase && hasBuffers.Contains(baseModel))
                            w.WriteLine($"case 0: {(structModels.Contains(baseModel) ? "P0.Dispose();" : "P0?.Dispose();")} break;");
                        for (int i = 0; i < plan.DerivedEntries.Length; i++)
                        {
                            var d = plan.DerivedEntries[i].DerivedType;
                            if (!hasBuffers.Contains(d)) continue;
                            string slotStr = (i + 1).ToString(CultureInfo.InvariantCulture);
                            w.WriteLine($"case {slotStr}: {(structModels.Contains(d) ? $"P{slotStr}.Dispose();" : $"P{slotStr}?.Dispose();")} break;");
                        }
                    }
                }
            }
        }
    }

    private static void EmitPolyReadMethod(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        string baseSimple = FastMethodName(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";

        using (w.Method($"private static PendingPoly{baseSimple}? ReadPoly{baseSimple}(ref global::CoreXml.Internal.FastXmlReader r, in __PolyReadCtx __pctx, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam}, bool __isRoot)"))
        {
            w.WriteLine("if (r.StructuralError) return null;");
            using (w.If("!__isRoot && !__pctx.UsesNested"))
            {
                if (hasConcreteBase)
                    EmitPolyConcreteBranchRead(w, baseModel, baseSimple, slot: 0, coreAssembly, module, structModels, hasBuffers, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, consumedDisc: false);
                else
                    w.WriteReturn("null");
            }
            w.WriteLine("int __kind = -1;");
            w.WriteLine("bool __found;");
            using (w.If("__pctx.UseXsiType"))
            {
                w.WriteLine("if (!r.TryReadXsiTypeDiscriminator(out __found, out string? __loc, out string? __ns)) return null;");
                using (w.If("!__found"))
                {
                    if (hasConcreteBase) w.WriteLine("__kind = 0;");
                    else w.WriteReturn("null");
                }
                using (w.Else())
                {
                    w.WriteLine("string __elemNs = r.CurrentElementNamespaceUri() ?? string.Empty;");
                    string baseRootName = GetFastRoot(coreAssembly, baseModel);
                    string baseRootNs = GetRootNamespace(coreAssembly, baseModel);
                    bool baseNameMatchesDerived = false;
                    using (w.Switch("__loc"))
                    {
                        for (int i = 0; i < plan.DerivedEntries.Length; i++)
                        {
                            var entry = plan.DerivedEntries[i];
                            string dNs = GetRootNamespace(coreAssembly, entry.DerivedType);
                            int slot = i + 1;
                            w.WriteIndented($"case {Literal(entry.Token)}: ");
                            if (dNs.Length == 0)
                            {
                                if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                                    baseNameMatchesDerived = true;
                                w.Append($"__kind = {slot}; ");
                            }
                            else
                            {
                                w.Append($"if (__ns is null || string.Equals(__ns, {Literal(dNs)}, global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) __kind = {slot}; ");
                                if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                                {
                                    baseNameMatchesDerived = true;
                                    if (baseRootNs.Length == 0)
                                        w.Append("else __kind = 0; ");
                                    else
                                        w.Append($"else if (__ns is null || string.Equals(__ns, {Literal(baseRootNs)}, global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) __kind = 0; ");
                                }
                            }
                            w.AppendLine("break;");
                        }
                        if (hasConcreteBase && !baseNameMatchesDerived)
                        {
                            w.WriteIndented($"case {Literal(baseRootName)}: ");
                            if (baseRootNs.Length == 0)
                                w.Append("__kind = 0; ");
                            else
                                w.Append($"if (__ns is null || string.Equals(__ns, {Literal(baseRootNs)}, global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) __kind = 0; ");
                            w.AppendLine("break;");
                        }
                    }
                    w.WriteLine("if (__kind < 0) return null;");
                }
            }
            using (w.Else())
            {
                w.WriteLine("if (!r.TryReadCustomDiscriminator(__pctx.DiscLocalUtf8, __pctx.DiscNs, __pctx.CustomLocalUtf8 is not null, out __found, out string? __tok)) return null;");
                using (w.If("!__found"))
                {
                    if (hasConcreteBase) w.WriteLine("__kind = 0;");
                    else w.WriteReturn("null");
                }
                using (w.Else())
                {
                    using (w.Switch("__tok"))
                    {
                        for (int i = 0; i < plan.DerivedEntries.Length; i++)
                            w.WriteLine($"case {Literal(plan.DerivedEntries[i].Token)}: __kind = {i + 1}; break;");
                    }
                    w.WriteLine("if (__kind < 0) return null;");
                }
            }
            using (w.Switch("__kind"))
            {
                if (hasConcreteBase)
                {
                    using (w.Case("0"))
                    using (w.Block())
                    {
                        EmitPolyConcreteBranchRead(w, baseModel, baseSimple, slot: 0, coreAssembly, module, structModels, hasBuffers, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, consumedDisc: true);
                    }
                }
                for (int i = 0; i < plan.DerivedEntries.Length; i++)
                {
                    int slot = i + 1;
                    using (w.Case(slot.ToString(CultureInfo.InvariantCulture)))
                    using (w.Block())
                    {
                        EmitPolyConcreteBranchRead(w, plan.DerivedEntries[i].DerivedType, baseSimple, slot, coreAssembly, module, structModels, hasBuffers, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, consumedDisc: true);
                    }
                }
                w.WriteLine("default: return null;");
            }
        }
    }

    private static void EmitPolyConcreteBranchRead(
        SourceWriter w,
        INamedTypeSymbol target,
        string baseSimple,
        int slot,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool consumedDisc)
    {
        string targetSimple = FastMethodName(target);
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        var attrs = GetFastAttributeMembers(coreAssembly, module, target, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var textMember = GetFastTextMember(coreAssembly, module, target, contextPreserveInitOnly, contextPropertyNamingPolicy);
        int? modelUnmapped = GetModelUnmappedHandling(coreAssembly, target);
        bool hasXmlLang = Array.Exists(attrs, static a => a.IsXmlLanguage);
        bool isStructPending = structModels.Contains(target);

        if (consumedDisc)
        {
            string allowXsiExpr = "__found && __pctx.UseXsiType";
            string allowDiscLocal = "__found ? __pctx.DiscLocalUtf8 : global::System.ReadOnlySpan<byte>.Empty";
            string allowDiscNs = "__found ? __pctx.DiscNs : null";
            string xmlLangLit = hasXmlLang ? "true" : "false";
            if (attrs.Length == 0)
            {
                if (modelUnmapped == 1)
                    w.WriteLine($"if (r.HasOtherAttributes(false, {allowXsiExpr}, {allowDiscLocal}, {allowDiscNs})) return null;");
                else if (modelUnmapped is null)
                    w.WriteLine($"if (__disallowOpt && r.HasOtherAttributes(false, {allowXsiExpr}, {allowDiscLocal}, {allowDiscNs})) return null;");
            }
            else
            {
                if (modelUnmapped == 1)
                    w.WriteLine($"if (r.HasUnmappedAttributes(__PolyAttrNames_{targetSimple}, __ignoreCase, {xmlLangLit}, {allowXsiExpr}, {allowDiscLocal}, {allowDiscNs})) return null;");
                else if (modelUnmapped is null)
                    w.WriteLine($"if (__disallowOpt && r.HasUnmappedAttributes(__PolyAttrNames_{targetSimple}, __ignoreCase, {xmlLangLit}, {allowXsiExpr}, {allowDiscLocal}, {allowDiscNs})) return null;");
            }
        }
        else
        {
            if (attrs.Length == 0)
                w.WriteLine("if (r.HasAttributes) return null;");
        }

        if (attrs.Length == 0 && textMember is null)
        {
            if (!HasEffectiveRequiredMember(coreAssembly, module, target, contextPreserveInitOnly))
            {
                using (w.If("r.IsSelfClosing"))
                {
                    if (HasRequiredCtorParameter(coreAssembly, module, target, contextPreserveInitOnly))
                        w.WriteLine("if (__respectReqCtor) return null;");
                    string initProp = !isStructPending ? $", P{slot.ToString(CultureInfo.InvariantCulture)} = new Pending{targetSimple}()" : "";
                    w.WriteLine($"var __ep = new PendingPoly{baseSimple} {{ Kind = {slot}{initProp} }};");
                    w.WriteReturn("__ep");
                }
            }
            else
            {
                w.WriteLine("if (r.IsSelfClosing) return null;");
            }
        }
        else if (textMember is not null)
        {
            w.WriteLine("if (r.IsSelfClosing) return null;");
        }

        string preValArg = consumedDisc ? ", true" : ", false";
        bool targetHasBuffers = hasBuffers.Contains(target);
        if (isStructPending && targetHasBuffers)
        {
            w.WriteLine($"Pending{targetSimple} __bp = default;");
            using (w.Try())
            {
                w.WriteLine($"if (!Read{targetSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValArg}, out __bp)) return null;");
                w.WriteLine($"return new PendingPoly{baseSimple} {{ Kind = {slot}, P{slot} = __bp }};");
            }
            using (w.Catch())
            {
                w.WriteLine("__bp.Dispose(); throw;");
            }
        }
        else if (isStructPending)
        {
            w.WriteLine($"if (!Read{targetSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValArg}, out var __bp)) return null;");
            w.WriteLine($"return new PendingPoly{baseSimple} {{ Kind = {slot}, P{slot} = __bp }};");
        }
        else
        {
            w.WriteLine($"var __bp = Read{targetSimple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{preValArg});");
            w.WriteLine("if (__bp is null) return null;");
            if (targetHasBuffers)
                w.WriteLine($"try {{ return new PendingPoly{baseSimple} {{ Kind = {slot}, P{slot} = __bp }}; }} catch {{ __bp.Dispose(); throw; }}");
            else
                w.WriteLine($"return new PendingPoly{baseSimple} {{ Kind = {slot}, P{slot} = __bp }};");
        }
    }

    private static void EmitPolyMaterializeMethod(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> leafConvModels,
        HashSet<INamedTypeSymbol> defaultValModels)
    {
        string baseFull = FormatTypeNoTupleNames(baseModel);
        string baseSimple = FastMethodName(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);
        bool needsXml = leafConvModels.Contains(baseModel);
        bool needsInstance = needsXml || defaultValModels.Contains(baseModel);
        string mods = needsInstance ? "private " : "private static ";
        string xmlParam = needsXml ? ", global::System.ReadOnlySpan<byte> __xml" : "";

        using (w.Method($"{mods}{baseFull} MaterializePoly{baseSimple}(PendingPoly{baseSimple} p{xmlParam})"))
        {
            using (w.Switch("p.Kind"))
            {
                if (hasConcreteBase)
                {
                    string xmlArg = leafConvModels.Contains(baseModel) ? ", __xml" : "";
                    string arg = structModels.Contains(baseModel) ? "in p.P0" : "p.P0!";
                    w.WriteLine($"case 0: return Materialize{baseSimple}({arg}{xmlArg});");
                }
                for (int i = 0; i < plan.DerivedEntries.Length; i++)
                {
                    var d = plan.DerivedEntries[i].DerivedType;
                    string slotStr = (i + 1).ToString(CultureInfo.InvariantCulture);
                    string dSimple = FastMethodName(d);
                    string xmlArg = leafConvModels.Contains(d) ? ", __xml" : "";
                    string arg = structModels.Contains(d) ? $"in p.P{slotStr}" : $"p.P{slotStr}!";
                    w.WriteLine($"case {slotStr}: return Materialize{dSimple}({arg}{xmlArg});");
                }
                w.WriteLine("default: throw new global::System.InvalidOperationException(\"Invalid polymorphic pending state.\");");
            }
        }
    }

    // -------------------------------------------------------------------------
    // CoreXmlReader Polymorphic Helpers & Dispatch
    // -------------------------------------------------------------------------

    private static void EmitCoreReadPolySupportHelpers(SourceWriter w)
    {
        string defaultDiscNsLit = Literal(DefaultPolyDiscriminatorNamespace);
        using (w.Method("private void __ValidateCoreNilDiscriminator(global::CoreXml.CoreXmlReader r, bool isPolymorphicRoot)"))
        {
            using (w.If("Options.TypeDiscriminatorAttribute is { } __da"))
            {
                w.WriteLine("if (r.GetAttribute(\"type\", \"http://www.w3.org/2001/XMLSchema-instance\") is not null ||");
                w.WriteLine($"    (!(string.Equals(__da.Name, \"type\", global::System.StringComparison.Ordinal) && string.Equals(__da.Namespace, {defaultDiscNsLit}, global::System.StringComparison.Ordinal)) && r.GetAttribute(\"type\", {defaultDiscNsLit}) is not null))");
                w.WriteLine("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The element carries a different discriminator than the configured attribute.\");");
            }
            using (w.If("isPolymorphicRoot || Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
            {
                w.WriteLine("string __dl; string __dn;");
                w.WriteLine("if (Options.UseXsiTypeDiscriminator) { __dl = \"type\"; __dn = \"http://www.w3.org/2001/XMLSchema-instance\"; }");
                w.WriteLine($"else if (Options.TypeDiscriminatorAttribute is {{ }} __da2) {{ __dl = __da2.Name; __dn = __da2.Namespace; }} else {{ __dl = \"type\"; __dn = {defaultDiscNsLit}; }}");
                w.WriteLine("if (r.GetAttribute(__dl, __dn) is not null)");
                w.WriteLine("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, isPolymorphicRoot ? \"A nil root cannot carry a discriminator.\" : \"A nil element cannot carry a discriminator.\");");
            }
        }

        using (w.Method("private static bool __MatchesCoreExpandedType(global::CoreXml.CoreXmlReader r, string token, string targetName, string targetNs)"))
        {
            w.WriteLine("if (token.Length == 0) return false;");
            w.WriteLine("var __locSpan = global::System.MemoryExtensions.AsSpan(token); string? __ns = null;");
            w.WriteLine("int __col = token.IndexOf(':', global::System.StringComparison.Ordinal);");
            using (w.If("__col >= 0"))
            {
                w.WriteLine("if (__col == 0 || __col == token.Length - 1) return false;");
                w.WriteLine("var __pfxSpan = global::System.MemoryExtensions.AsSpan(token, 0, __col);");
                w.WriteLine("__locSpan = global::System.MemoryExtensions.AsSpan(token, __col + 1);");
                w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(__pfxSpan, global::CoreXml.Xml10Edition.Fourth) || !global::CoreXml.XmlName.IsValidNCName(__locSpan, global::CoreXml.Xml10Edition.Fourth)) return false;");
                w.WriteLine("__ns = r.LookupNamespace(token.Substring(0, __col));");
                w.WriteLine("if (__ns is null) return false;");
            }
            using (w.Else())
            {
                w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(__locSpan, global::CoreXml.Xml10Edition.Fourth)) return false;");
            }
            w.WriteReturn("global::System.MemoryExtensions.SequenceEqual(__locSpan, global::System.MemoryExtensions.AsSpan(targetName)) && (__ns is null || targetNs.Length == 0 || string.Equals(__ns, targetNs, global::System.StringComparison.Ordinal) || string.Equals(__ns, r.NamespaceURI, global::System.StringComparison.Ordinal))");
        }

        using (w.Method("private bool __IsCoreConsumedDiscAttr(string attrLocal, string attrNs)"))
        {
            w.WriteLine("if (Options.UseXsiTypeDiscriminator)");
            w.WriteLine("    return string.Equals(attrLocal, \"type\", global::System.StringComparison.Ordinal) && string.Equals(attrNs, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal);");
            w.WriteLine("if (Options.TypeDiscriminatorAttribute is { } __da)");
            w.WriteLine("    return string.Equals(attrLocal, __da.Name, global::System.StringComparison.Ordinal) && string.Equals(attrNs, __da.Namespace, global::System.StringComparison.Ordinal);");
            w.WriteReturn($"string.Equals(attrLocal, \"type\", global::System.StringComparison.Ordinal) && string.Equals(attrNs, {defaultDiscNsLit}, global::System.StringComparison.Ordinal)");
        }

        using (w.Method("private void __ValidateCoreNonPolyAttrs(global::CoreXml.CoreXmlReader r, string expectedName, string expectedNs)"))
        {
            w.WriteLine("if (!r.HasAttributes) return;");
            using (w.If("Options.UseXsiTypeDiscriminator"))
            {
                w.WriteLine("string? __xt = r.GetAttribute(\"type\", \"http://www.w3.org/2001/XMLSchema-instance\");");
                w.WriteLine("if (__xt is not null && !__MatchesCoreExpandedType(r, __xt, expectedName, expectedNs))");
                w.WriteLine("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
            }
        }

        using (w.Method("private void __ValidateCorePolyDiscAttrs(global::CoreXml.CoreXmlReader r, bool disallowUnmapped, bool consumedDisc)"))
        {
            w.WriteLine("if (!disallowUnmapped || !r.HasAttributes) return;");
            using (w.If("r.MoveToFirstAttribute()"))
            {
                using (w.DoWhile("r.MoveToNextAttribute()"))
                {
                    w.WriteLine("string __ans = r.NamespaceURI;");
                    w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("if ((consumedDisc && __IsCoreConsumedDiscAttr(r.LocalName, __ans)) || (Options.UseXsiTypeDiscriminator && string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"type\", global::System.StringComparison.Ordinal))) continue;");
                    w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
                }
                w.WriteLine("r.MoveToElement();");
            }
        }
    }

    private static void EmitCoreReadPolyMethod(
        SourceWriter w,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        IAssemblySymbol coreAssembly,
        bool emitReqCtor)
    {
        string baseFull = FormatTypeNoTupleNames(baseModel);
        string baseSimple = FastMethodName(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);
        string reqCtorParam = emitReqCtor ? ", bool __respectReqCtor" : "";
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";
        string defaultDiscNsLit = Literal(DefaultPolyDiscriminatorNamespace);

        using (w.Method($"private {baseFull} __ReadCorePoly_{baseSimple}(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{reqCtorParam}, bool __isRoot)"))
        {
            w.WriteLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            using (w.If("!__isRoot && !Options.UseXsiTypeDiscriminator && Options.TypeDiscriminatorAttribute is null"))
            {
                if (hasConcreteBase)
                    w.WriteLine($"return __ReadCore_{baseSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                else
                    w.WriteLine("throw new global::System.NotSupportedException(\"Nested polymorphism requires UseXsiTypeDiscriminator or TypeDiscriminatorAttribute.\");");
            }
            using (w.If("Options.TypeDiscriminatorAttribute is { } __daAlt"))
            {
                w.WriteLine("if (r.GetAttribute(\"type\", \"http://www.w3.org/2001/XMLSchema-instance\") is not null ||");
                w.WriteLine($"    (!(string.Equals(__daAlt.Name, \"type\", global::System.StringComparison.Ordinal) && string.Equals(__daAlt.Namespace, {defaultDiscNsLit}, global::System.StringComparison.Ordinal)) && r.GetAttribute(\"type\", {defaultDiscNsLit}) is not null))");
                w.WriteLine("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The element carries a different discriminator than the configured attribute.\");");
            }
            w.WriteLine("string __discLocal; string __discNs;");
            w.WriteLine("if (Options.UseXsiTypeDiscriminator) { __discLocal = \"type\"; __discNs = \"http://www.w3.org/2001/XMLSchema-instance\"; }");
            w.WriteLine($"else if (Options.TypeDiscriminatorAttribute is {{ }} __da) {{ __discLocal = __da.Name; __discNs = __da.Namespace; }} else {{ __discLocal = \"type\"; __discNs = {defaultDiscNsLit}; }}");
            w.WriteLine("string? __tok = r.GetAttribute(__discLocal, __discNs);");
            using (w.If("__tok is null"))
            {
                if (hasConcreteBase)
                {
                    w.WriteLine($"return __ReadCore_{baseSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, false);");
                }
                else
                {
                    w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, __isRoot ? \"An abstract root requires a discriminator.\" : \"An abstract element requires a discriminator.\");");
                    w.WriteReturn("default!");
                }
            }
            w.WriteLine("if (__tok.Length == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
            using (w.If("!Options.UseXsiTypeDiscriminator"))
            {
                w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(global::System.MemoryExtensions.AsSpan(__tok), global::CoreXml.Xml10Edition.Fourth)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
                using (w.Switch("__tok"))
                {
                    for (int i = 0; i < plan.DerivedEntries.Length; i++)
                    {
                        var entry = plan.DerivedEntries[i];
                        w.WriteLine($"case {Literal(entry.Token)}: return __ReadCore_{FastMethodName(entry.DerivedType)}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                    }
                    w.WriteLine("default: global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\"); return default!;");
                }
            }
            w.WriteLine("var __locSpan = global::System.MemoryExtensions.AsSpan(__tok); string? __ns = null;");
            w.WriteLine("int __col = __tok.IndexOf(':', global::System.StringComparison.Ordinal);");
            using (w.If("__col >= 0"))
            {
                w.WriteLine("if (__col == 0 || __col == __tok.Length - 1) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
                w.WriteLine("var __pfxSpan = global::System.MemoryExtensions.AsSpan(__tok, 0, __col);");
                w.WriteLine("__locSpan = global::System.MemoryExtensions.AsSpan(__tok, __col + 1);");
                w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(__pfxSpan, global::CoreXml.Xml10Edition.Fourth) || !global::CoreXml.XmlName.IsValidNCName(__locSpan, global::CoreXml.Xml10Edition.Fourth)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
                w.WriteLine("__ns = r.LookupNamespace(__tok.Substring(0, __col));");
                w.WriteLine("if (__ns is null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
            }
            using (w.Else())
            {
                w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(__locSpan, global::CoreXml.Xml10Edition.Fourth)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
            }
            w.WriteLine("string __elemNs = r.NamespaceURI;");
            string baseRootName = GetFastRoot(coreAssembly, baseModel);
            string baseRootNs = GetRootNamespace(coreAssembly, baseModel);
            bool baseMatched = false;
            bool firstBranch = true;
            for (int i = 0; i < plan.DerivedEntries.Length; i++)
            {
                var entry = plan.DerivedEntries[i];
                string dNs = GetRootNamespace(coreAssembly, entry.DerivedType);
                string dSimple = FastMethodName(entry.DerivedType);
                string cond = $"global::System.MemoryExtensions.SequenceEqual(__locSpan, global::System.MemoryExtensions.AsSpan({Literal(entry.Token)}))";
                using (firstBranch ? w.If(cond) : w.ElseIf(cond))
                {
                    if (dNs.Length == 0)
                    {
                        if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                            baseMatched = true;
                        w.WriteLine($"return __ReadCore_{dSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                    }
                    else
                    {
                        w.WriteLine($"if (__ns is null || string.Equals(__ns, {Literal(dNs)}, global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) return __ReadCore_{dSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                        if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                        {
                            baseMatched = true;
                            if (baseRootNs.Length == 0)
                                w.WriteLine($"return __ReadCore_{baseSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                            else
                                w.WriteLine($"if (__ns is null || string.Equals(__ns, {Literal(baseRootNs)}, global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) return __ReadCore_{baseSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                        }
                    }
                }
                firstBranch = false;
            }
            if (hasConcreteBase && !baseMatched)
            {
                string cond = $"global::System.MemoryExtensions.SequenceEqual(__locSpan, global::System.MemoryExtensions.AsSpan({Literal(baseRootName)}))";
                using (firstBranch ? w.If(cond) : w.ElseIf(cond))
                {
                    if (baseRootNs.Length == 0)
                        w.WriteLine($"return __ReadCore_{baseSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                    else
                        w.WriteLine($"if (__ns is null || string.Equals(__ns, {Literal(baseRootNs)}, global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) return __ReadCore_{baseSimple}(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                }
            }
            w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
            w.WriteReturn("default!");
        }
    }
}
