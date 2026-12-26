using System.Globalization;
using System.Text;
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
                        myAttrs = new HashSet<string>(StringComparer.Ordinal);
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
                combined ??= new HashSet<string>(StringComparer.Ordinal);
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

    private static void EmitPolyAttrConflictCheck(StringBuilder b, string[]? conflictAttrNames, string failStmt, string indent = "")
    {
        if (conflictAttrNames is null || conflictAttrNames.Length == 0)
            return;
        b.Append(indent).AppendLine("if (Options.TypeDiscriminatorAttribute is { Namespace.Length: 0 } __da) {");
        b.Append(indent).AppendLine("    var __dcmp = Options.PropertyNameCaseInsensitive ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
        b.Append(indent).Append("    if (");
        for (int i = 0; i < conflictAttrNames.Length; i++)
        {
            if (i > 0) b.Append(" || ");
            b.Append("string.Equals(__da.Name, ").Append(Literal(conflictAttrNames[i])).Append(", __dcmp)");
        }
        b.Append(") ").AppendLine(failStmt);
        b.Append(indent).AppendLine("}");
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

    private static void EmitPolyWriteScopeHelpers(StringBuilder b, bool supportsUtf8Literals)
    {
        string xmlnsPfx = Utf8BytesExpr(" xmlns:", supportsUtf8Literals);
        string eqQuote = Utf8BytesExpr("=\"", supportsUtf8Literals);
        string xsiTypePfx = Utf8BytesExpr(" xsi:type=\"", supportsUtf8Literals);
        string xmlnsXsi = Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals);
        string xsiNil = Utf8BytesExpr(" xsi:nil=\"true\"", supportsUtf8Literals);
        string xmlnsDefaultPfx = Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals);
        string selfClose = Utf8BytesExpr(" />", supportsUtf8Literals);

        b.AppendLine("private struct __QNameScope {");
        b.AppendLine("    public readonly global::CoreXml.Xml10Edition Edition;");
        b.AppendLine("    private global::System.Collections.Generic.List<global::System.Collections.Generic.KeyValuePair<string, string>>? _syn;");
        b.AppendLine("    public bool XsiInScope;");
        b.AppendLine("    public int HistoryCount;");
        b.AppendLine("    public bool DeclinedCollision;");
        b.AppendLine("    private global::System.Collections.Generic.List<object>? _activeCycles;");
        b.AppendLine("    public __QNameScope(global::CoreXml.Xml10Edition edition) { Edition = edition; _syn = null; XsiInScope = false; HistoryCount = 1; DeclinedCollision = false; _activeCycles = null; }");
        b.AppendLine("    public readonly bool HasSyntheticBindings => _syn is { Count: > 0 };");
        b.AppendLine("    public readonly int Count => _syn?.Count ?? 0;");
        b.AppendLine("    public readonly void Restore(int saved) { if (_syn is not null && _syn.Count > saved) _syn.RemoveRange(saved, _syn.Count - saved); }");
        b.AppendLine("    public void PushCycle(object inst) {");
        b.AppendLine("        if (_activeCycles is { } list) {");
        b.AppendLine("            for (int i = 0; i < list.Count; i++) if (object.ReferenceEquals(list[i], inst)) throw new global::CoreXml.XmlProcessingException(\"A reference cycle was detected.\");");
        b.AppendLine("        }");
        b.AppendLine("        (_activeCycles ??= new()).Add(inst);");
        b.AppendLine("    }");
        b.AppendLine("    public readonly void PopCycle() { if (_activeCycles is { Count: > 0 } list) list.RemoveAt(list.Count - 1); }");
        b.AppendLine("    public readonly string? TryLookup(string ns, string defaultNs) {");
        b.AppendLine("        if (ns.Length == 0) return string.Empty;");
        b.AppendLine("        if (string.Equals(ns, \"http://www.w3.org/XML/1998/namespace\", global::System.StringComparison.Ordinal)) return \"xml\";");
        b.AppendLine("        if (_syn is { Count: > 0 } s) {");
        b.AppendLine("            for (int i = s.Count - 1; i >= 0; i--) {");
        b.AppendLine("                if (string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)) {");
        b.AppendLine("                    string cand = s[i].Key; bool shadowed = false;");
        b.AppendLine("                    for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
        b.AppendLine("                    if (!shadowed) return cand;");
        b.AppendLine("                }");
        b.AppendLine("            }");
        b.AppendLine("        }");
        b.AppendLine("        return defaultNs.Length != 0 && string.Equals(ns, defaultNs, global::System.StringComparison.Ordinal) ? string.Empty : null;");
        b.AppendLine("    }");
        b.AppendLine("    public readonly string? TryLookupNonEmpty(string ns) {");
        b.AppendLine("        if (ns.Length == 0) return null;");
        b.AppendLine("        if (string.Equals(ns, \"http://www.w3.org/XML/1998/namespace\", global::System.StringComparison.Ordinal)) return \"xml\";");
        b.AppendLine("        if (_syn is { Count: > 0 } s) {");
        b.AppendLine("            for (int i = s.Count - 1; i >= 0; i--) {");
        b.AppendLine("                if (s[i].Key.Length != 0 && string.Equals(s[i].Value, ns, global::System.StringComparison.Ordinal)) {");
        b.AppendLine("                    string cand = s[i].Key; bool shadowed = false;");
        b.AppendLine("                    for (int j = s.Count - 1; j > i; j--) if (string.Equals(s[j].Key, cand, global::System.StringComparison.Ordinal)) { shadowed = true; break; }");
        b.AppendLine("                    if (!shadowed) return cand;");
        b.AppendLine("                }");
        b.AppendLine("            }");
        b.AppendLine("        }");
        b.AppendLine("        return null;");
        b.AppendLine("    }");
        b.AppendLine("    public readonly bool IsPrefixBound(string cand) {");
        b.AppendLine("        if (_syn is { Count: > 0 } s) {");
        b.AppendLine("            for (int i = s.Count - 1; i >= 0; i--) if (string.Equals(s[i].Key, cand, global::System.StringComparison.Ordinal)) return true;");
        b.AppendLine("        }");
        b.AppendLine("        return false;");
        b.AppendLine("    }");
        b.AppendLine("    public readonly string Alloc(ref int idx) {");
        b.AppendLine("        while (true) {");
        b.AppendLine("            idx = checked(idx + 1);");
        b.AppendLine("            string cand = \"q\" + idx.ToString(global::System.Globalization.CultureInfo.InvariantCulture);");
        b.AppendLine("            if (!IsPrefixBound(cand)) return cand;");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.AppendLine("    public readonly string AllocNative() {");
        b.AppendLine("        string stem = \"p\" + HistoryCount.ToString(global::System.Globalization.CultureInfo.InvariantCulture);");
        b.AppendLine("        string cand = stem;");
        b.AppendLine("        int suffix = 0;");
        b.AppendLine("        while (IsPrefixBound(cand)) { cand = stem + suffix.ToString(global::System.Globalization.CultureInfo.InvariantCulture); suffix = checked(suffix + 1); }");
        b.AppendLine("        return cand;");
        b.AppendLine("    }");
        b.AppendLine("    public void Push(string pfx, string ns) { (_syn ??= new()).Add(new(pfx, ns)); HistoryCount++; }");
        b.AppendLine("}");

        b.AppendLine("private static void __WriteNilScoped(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nameUtf8, string? childNs, string? parentNs, in __QNameScope scope) {");
        b.AppendLine("    string? __dp = !string.IsNullOrEmpty(childNs) && scope.HasSyntheticBindings ? scope.TryLookupNonEmpty(childNs!) : null;");
        b.AppendLine("    sb.WriteByte((byte)'<');");
        b.AppendLine("    if (__dp is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dp); sb.WriteByte((byte)':'); }");
        b.AppendLine("    sb.Write(nameUtf8);");
        b.Append("    sb.Write(").Append(xsiNil).AppendLine(");");
        b.Append("    if (!scope.XsiInScope) sb.Write(").Append(xmlnsXsi).AppendLine(");");
        b.Append("    if (__dp is null && !string.Equals(childNs ?? string.Empty, parentNs ?? string.Empty, global::System.StringComparison.Ordinal)) { sb.Write(")
            .Append(xmlnsDefaultPfx).AppendLine("); if (!string.IsNullOrEmpty(childNs)) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, childNs!); sb.WriteByte((byte)'\"'); }");
        b.Append("    sb.Write(").Append(selfClose).AppendLine(");");
        b.AppendLine("}");

        b.AppendLine("private static void __WritePolyDiscAttrs(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::CoreXml.XmlSerializerOptions options, global::System.ReadOnlySpan<byte> tokenUtf8, string derivedNs, global::System.ReadOnlySpan<byte> derivedNsEscUtf8, string elemNs, string elemDefaultNs, ref __QNameScope scope, out bool emitDeferredXsi, out string? deferredDiscPfx, out string? deferredDiscNs) {");
        b.AppendLine("    emitDeferredXsi = false; deferredDiscPfx = null; deferredDiscNs = null;");
        b.AppendLine("    if (options.UseXsiTypeDiscriminator) {");
        b.AppendLine("        string? __valPfx = null;");
        b.AppendLine("        if (derivedNs.Length != 0) {");
        b.AppendLine("            string? __ex = scope.TryLookup(derivedNs, elemDefaultNs);");
        b.AppendLine("            if (__ex is not null) { if (__ex.Length != 0) __valPfx = __ex; }");
        b.AppendLine("            else if (!string.Equals(derivedNs, elemNs, global::System.StringComparison.Ordinal)) {");
        b.Append("                sb.Write(").Append(Utf8BytesExpr(" xmlns:d2p1=\"", supportsUtf8Literals)).AppendLine(");");
        b.AppendLine("                sb.Write(derivedNsEscUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("                scope.Push(\"d2p1\", derivedNs);");
        b.AppendLine("                __valPfx = \"d2p1\";");
        b.AppendLine("            }");
        b.AppendLine("        }");
        b.Append("        sb.Write(").Append(xsiTypePfx).AppendLine(");");
        b.AppendLine("        if (__valPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __valPfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("        sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("        if (!scope.XsiInScope) { emitDeferredXsi = true; scope.XsiInScope = true; scope.HistoryCount++; }");
        b.AppendLine("        return;");
        b.AppendLine("    }");
        b.AppendLine("    var __da = options.TypeDiscriminatorAttribute;");
        b.AppendLine("    string __discLocal = __da is not null ? __da.Name : \"type\";");
        b.Append("    string __discNs = __da is not null ? __da.Namespace : ").Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine(";");
        b.AppendLine("    if (__discNs.Length == 0) {");
        b.Append("        sb.WriteByte((byte)' '); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discLocal); sb.Write(").Append(eqQuote).AppendLine("); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("        return;");
        b.AppendLine("    }");
        b.AppendLine("    string? __discPfx = scope.TryLookupNonEmpty(__discNs);");
        b.AppendLine("    if (__discPfx is null) { __discPfx = scope.AllocNative(); scope.Push(__discPfx, __discNs); deferredDiscPfx = __discPfx; deferredDiscNs = __discNs; }");
        b.Append("    sb.WriteByte((byte)' '); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discPfx); sb.WriteByte((byte)':'); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __discLocal); sb.Write(").Append(eqQuote).AppendLine("); sb.Write(tokenUtf8); sb.WriteByte((byte)'\"');");
        b.AppendLine("}");

        b.AppendLine("private static void __WriteDeferredPolyDecls(ref global::CoreXml.Internal.FastUtf8Buffer sb, bool emitDeferredXsi, string? deferredDiscPfx, string? deferredDiscNs, global::System.ReadOnlySpan<byte> nsDecl, bool includeNsDecl) {");
        b.Append("    if (emitDeferredXsi) sb.Write(").Append(xmlnsXsi).AppendLine(");");
        b.AppendLine("    if (deferredDiscPfx is not null) {");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, deferredDiscPfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, deferredDiscNs!); sb.WriteByte((byte)'\"');");
        b.AppendLine("    }");
        b.AppendLine("    if (includeNsDecl && !nsDecl.IsEmpty) sb.Write(nsDecl);");
        b.AppendLine("}");

        b.AppendLine("private static void __ValidateQNameWrite(string localName, string ns, global::CoreXml.Xml10Edition edition) {");
        b.AppendLine("    if (localName.Length == 0) throw new global::System.ArgumentException(\"A qualified name with a non-empty namespace must have a non-empty local name.\", \"localName\");");
        b.AppendLine("    if (!global::CoreXml.XmlName.IsValidNCName(localName, edition)) throw new global::System.ArgumentException(\"'\" + localName + \"' is not a valid XML NCName.\", \"localName\");");
        b.AppendLine("    if (string.Equals(ns, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) throw new global::System.ArgumentException(\"The reserved xmlns namespace URI cannot qualify an XML qualified name.\", \"ns\");");
        b.AppendLine("    for (int __i = 0; __i < ns.Length; __i++) {");
        b.AppendLine("        char __c = ns[__i];");
        b.AppendLine("        if (char.IsHighSurrogate(__c)) {");
        b.AppendLine("            if (__i + 1 >= ns.Length || !char.IsLowSurrogate(ns[++__i]))");
        b.AppendLine("                throw new global::System.ArgumentException(\"Namespace URI contains an unpaired surrogate character.\", \"ns\");");
        b.AppendLine("        } else if (char.IsLowSurrogate(__c) || (__c < 0x20 && __c is not ('\\t' or '\\n' or '\\r')) || __c is '\\uFFFE' or '\\uFFFF') {");
        b.AppendLine("            throw new global::System.ArgumentException(\"Namespace URI contains an invalid XML character.\", \"ns\");");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.AppendLine("}");
        b.AppendLine("private static void __WriteQNameAttrInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> attrPrefix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx) {");
        b.AppendLine("    if (isEmpty) { sb.Write(attrPrefix); sb.WriteByte((byte)'\"'); return; }");
        b.AppendLine("    __ValidateQNameWrite(localName, ns, scope.Edition);");
        b.AppendLine("    string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
        b.AppendLine("    if (__pfx is null) {");
        b.AppendLine("        __pfx = scope.Alloc(ref synIdx);");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
        b.AppendLine("        scope.Push(__pfx, ns);");
        b.AppendLine("    }");
        b.AppendLine("    sb.Write(attrPrefix);");
        b.AppendLine("    if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        b.AppendLine("    sb.WriteByte((byte)'\"');");
        b.AppendLine("}");
        b.AppendLine("private static void __WriteQNameElemInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> openPrefix, global::System.ReadOnlySpan<byte> nsDecl, global::System.ReadOnlySpan<byte> closeTag, global::System.ReadOnlySpan<byte> emptyTag, string localName, string ns, bool isEmpty, string elemDefaultNs, in __QNameScope scope) {");
        b.AppendLine("    if (isEmpty) { sb.Write(emptyTag); return; }");
        b.AppendLine("    __ValidateQNameWrite(localName, ns, scope.Edition);");
        b.AppendLine("    string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
        b.AppendLine("    string? __synPfx = null;");
        b.AppendLine("    if (__pfx is null) { int __si = 0; __pfx = scope.Alloc(ref __si); __synPfx = __pfx; }");
        b.AppendLine("    sb.Write(openPrefix);");
        b.AppendLine("    if (__synPfx is not null) {");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __synPfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
        b.AppendLine("    }");
        b.AppendLine("    if (!nsDecl.IsEmpty) sb.Write(nsDecl);");
        b.AppendLine("    sb.WriteByte((byte)'>');");
        b.AppendLine("    if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        b.AppendLine("    sb.Write(closeTag);");
        b.AppendLine("}");
        b.AppendLine("private static void __WriteQNameTextInScope(ref global::CoreXml.Internal.FastUtf8Buffer sb, global::System.ReadOnlySpan<byte> nsSuffix, string localName, string ns, bool isEmpty, string elemDefaultNs, ref __QNameScope scope, ref int synIdx) {");
        b.AppendLine("    if (isEmpty) { if (!nsSuffix.IsEmpty) sb.Write(nsSuffix); sb.WriteByte((byte)'>'); return; }");
        b.AppendLine("    __ValidateQNameWrite(localName, ns, scope.Edition);");
        b.AppendLine("    string? __pfx = scope.TryLookup(ns, elemDefaultNs);");
        b.AppendLine("    if (__pfx is null) {");
        b.AppendLine("        __pfx = scope.Alloc(ref synIdx);");
        b.Append("        sb.Write(").Append(xmlnsPfx).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.Write(").Append(eqQuote).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ns); sb.WriteByte((byte)'\"');");
        b.AppendLine("        scope.Push(__pfx, ns);");
        b.AppendLine("    }");
        b.AppendLine("    if (!nsSuffix.IsEmpty) sb.Write(nsSuffix);");
        b.AppendLine("    sb.WriteByte((byte)'>');");
        b.AppendLine("    if (__pfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __pfx); sb.WriteByte((byte)':'); }");
        b.AppendLine("    global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, localName);");
        b.AppendLine("}");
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
        StringBuilder b,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        string valVar,
        string failStmt,
        string indent = "")
    {
        b.Append(indent).Append("var __rt = ((global::System.Object)").Append(valVar).AppendLine(").GetType();");
        b.Append(indent).Append("if (");
        bool first = true;
        if (!IsAbstractOrInterface(baseModel))
        {
            b.Append("__rt != typeof(").Append(FormatTypeNoTupleNames(baseModel)).Append(')');
            first = false;
        }
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            if (!first) b.Append(" && ");
            first = false;
            b.Append("__rt != typeof(").Append(FormatTypeNoTupleNames(plan.DerivedEntries[i].DerivedType)).Append(')');
        }
        b.Append(") ").AppendLine(failStmt);
    }

    private static void EmitPolyWriteMethod(
        StringBuilder b,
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

        b.Append("private void __WritePoly_").Append(baseSimple)
            .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(baseFull)
            .Append(" o, global::System.ReadOnlySpan<byte> __nameUtf8, string? __elemNs, string? __parentNs, bool __isRoot, int __depth, bool ignoreNull, bool ignoreDefault, ref __QNameScope __qScope) {");
        b.AppendLine();
        b.AppendLine("    if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        b.AppendLine("    var __rt = ((global::System.Object)o).GetType();");
        b.AppendLine("    if (!__isRoot && !Options.UseXsiTypeDiscriminator && Options.TypeDiscriminatorAttribute is null) {");
        if (hasConcreteBase)
            b.Append("        if (__rt != typeof(").Append(baseFull).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
        else
            b.AppendLine("        global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
        b.AppendLine("    }");
        b.AppendLine("    int __savedSyn = __qScope.Count;");
        b.AppendLine("    bool __savedXsi = __qScope.XsiInScope;");
        b.AppendLine("    int __savedHist = __qScope.HistoryCount;");
        b.AppendLine("    if (!__isRoot) __qScope.HistoryCount++;");
        b.AppendLine("    try {");
        b.AppendLine("        string __eNs = __elemNs ?? string.Empty;");
        b.AppendLine("        string __pNs = __parentNs ?? string.Empty;");
        b.AppendLine("        string? __dynPfx = !__isRoot && __eNs.Length != 0 && __qScope.HasSyntheticBindings ? __qScope.TryLookupNonEmpty(__eNs) : null;");
        b.AppendLine("        bool __includeNsDecl = __dynPfx is null && (__isRoot ? __eNs.Length != 0 : !string.Equals(__eNs, __pNs, global::System.StringComparison.Ordinal));");
        b.AppendLine("        string __elemDefaultNs = __dynPfx is not null ? __pNs : __eNs;");
        b.AppendLine("        string? __nsDeclStr = __includeNsDecl ? __eNs : null;");

        void EmitOpenTag()
        {
            b.AppendLine("            sb.WriteByte((byte)'<');");
            b.AppendLine("            if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
            b.AppendLine("            sb.Write(__nameUtf8);");
        }

        void EmitCloseTag()
        {
            b.Append("            sb.Write(").Append(Utf8BytesExpr("</", supportsUtf8Literals)).AppendLine(");");
            b.AppendLine("            if (__dynPfx is not null) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __dynPfx); sb.WriteByte((byte)':'); }");
            b.AppendLine("            sb.Write(__nameUtf8); sb.WriteByte((byte)'>');");
        }

        void EmitWriteDecls(string emitXsiVar, string discPfxVar, string discNsVar)
        {
            b.Append("            if (").Append(emitXsiVar).Append(") sb.Write(").Append(Utf8BytesExpr(" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)).AppendLine(");");
            b.Append("            if (").Append(discPfxVar).Append(" is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns:", supportsUtf8Literals))
                .Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, ").Append(discPfxVar).Append("); sb.Write(")
                .Append(Utf8BytesExpr("=\"", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, ")
                .Append(discNsVar).AppendLine("!); sb.WriteByte((byte)'\"'); }");
            b.Append("            if (__nsDeclStr is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals))
                .AppendLine("); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }");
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

            b.Append(isFirst ? "        if (" : "        else if (")
                .Append("__rt == typeof(").Append(targetFull).AppendLine(")) {");
            b.Append("            var __dv = (").Append(targetFull).AppendLine(")o;");
            EmitOpenTag();

            if (token is not null)
            {
                string derivedNs = GetRootNamespace(coreAssembly, target);
                string derivedNsEsc = EscapeXmlAttribute(derivedNs);
                b.Append("            __WritePolyDiscAttrs(ref sb, Options, ")
                    .Append(Utf8BytesExpr(token, supportsUtf8Literals)).Append(", ")
                    .Append(Literal(derivedNs)).Append(", ")
                    .Append(derivedNsEsc.Length == 0 ? "global::System.ReadOnlySpan<byte>.Empty" : Utf8BytesExpr(derivedNsEsc, supportsUtf8Literals))
                    .AppendLine(", __eNs, __elemDefaultNs, ref __qScope, out bool __emXsi, out string? __dPfx, out string? __dNs);");
            }

            if (hasQNameAttrs || hasQNameText)
                b.AppendLine("            int __qSyn = 0;");

            if (hasAttrs)
            {
                if (hasQNameAttrs)
                    b.Append("            AppendAttributes").Append(targetSimple).AppendLine("(ref sb, __dv, __elemDefaultNs, ignoreDefault, ref __qScope, ref __qSyn);");
                else
                    b.Append("            AppendAttributes").Append(targetSimple).AppendLine("(ref sb, __dv, ignoreDefault);");
            }

            if (hasQNameText && textFastMember is { } qtm)
            {
                string propAccess = FormatFastMemberAccess(target, qtm, "__dv");
                string nullThrow = !qtm.IsGetNullable
                    ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{qtm.XmlName}' does not allow a null getter result.") + "); "
                    : "";
                b.Append("            var __qtx = ").Append(propAccess).Append("; if (__qtx is null) { ").Append(nullThrow)
                    .Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(qtm.XmlName)).AppendLine("); }");
                b.AppendLine("            if (__qtx.IsEmpty) {");
                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                else b.Append("                if (__nsDeclStr is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }");
                b.AppendLine("                sb.WriteByte((byte)'>');");
                b.AppendLine("            } else {");
                b.AppendLine("                __ValidateQNameWrite(__qtx.Name, __qtx.Namespace, __qScope.Edition);");
                b.AppendLine("                string? __qpfx = __qScope.TryLookup(__qtx.Namespace, __elemDefaultNs);");
                b.AppendLine("                if (__qpfx is null) {");
                b.AppendLine("                    __qpfx = __qScope.Alloc(ref __qSyn);");
                b.Append("                    sb.Write(").Append(Utf8BytesExpr(" xmlns:", supportsUtf8Literals)).Append("); global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qpfx); sb.Write(").Append(Utf8BytesExpr("=\"", supportsUtf8Literals)).AppendLine("); global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __qtx.Namespace); sb.WriteByte((byte)'\"');");
                b.AppendLine("                    __qScope.Push(__qpfx, __qtx.Namespace);");
                b.AppendLine("                }");
                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                else b.Append("                if (__nsDeclStr is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }");
                b.AppendLine("                sb.WriteByte((byte)'>');");
                b.AppendLine("                if (__qpfx.Length != 0) { global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qpfx); sb.WriteByte((byte)':'); }");
                b.AppendLine("                global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, __qtx.Name);");
                b.AppendLine("            }");
                EmitCloseTag();
            }
            else if (textFastMember is { } ntm && textProp is not null && IsNullableValueType(textProp.Type) && !ntm.IsRequired)
            {
                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                else b.Append("            if (__nsDeclStr is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }");
                b.Append("            if (").Append(FormatFastPropertyAccess(target, textProp, "__dv")).AppendLine(" is not null) {");
                b.AppendLine("                sb.WriteByte((byte)'>');");
                b.Append("                Serialize").Append(targetSimple).Append("(ref sb, __dv").Append(targetDepthArg).Append(targetNsArg).Append(", ignoreNull, ignoreDefault").Append(targetScopeArg).AppendLine(");");
                EmitCloseTag();
                b.AppendLine("            } else {");
                if (!ntm.IsGetNullable)
                    b.Append("                if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(").Append(Literal($"Member '{ntm.XmlName}' does not allow a null getter result.")).AppendLine(");");
                b.Append("                sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("            }");
            }
            else if (textProp is not null)
            {
                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                else b.Append("            if (__nsDeclStr is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }");
                b.AppendLine("            sb.WriteByte((byte)'>');");
                b.Append("            Serialize").Append(targetSimple).Append("(ref sb, __dv").Append(targetDepthArg).Append(targetNsArg).Append(", ignoreNull, ignoreDefault").Append(targetScopeArg).AppendLine(");");
                EmitCloseTag();
            }
            else
            {
                if (token is not null) EmitWriteDecls("__emXsi", "__dPfx", "__dNs");
                else b.Append("            if (__nsDeclStr is not null) { sb.Write(").Append(Utf8BytesExpr(" xmlns=\"", supportsUtf8Literals)).AppendLine("); if (__nsDeclStr.Length != 0) global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, __nsDeclStr); sb.WriteByte((byte)'\"'); }");
                b.AppendLine("            int __tagEnd = sb.Length;");
                b.AppendLine("            sb.WriteByte((byte)'>');");
                b.Append("            Serialize").Append(targetSimple).Append("(ref sb, __dv").Append(targetDepthArg).Append(targetNsArg).Append(", ignoreNull, ignoreDefault").Append(targetScopeArg).AppendLine(");");
                b.AppendLine("            if (__qScope.DeclinedCollision) return;");
                b.AppendLine("            if (sb.Length > __tagEnd + 1) {");
                EmitCloseTag();
                b.AppendLine("            } else {");
                b.Append("                sb.Length = __tagEnd; sb.Write(").Append(Utf8BytesExpr(" />", supportsUtf8Literals)).AppendLine(");");
                b.AppendLine("            }");
            }
            b.AppendLine("        }");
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
        b.AppendLine("        else { throw new global::System.NotSupportedException(__isRoot ? \"Runtime root type is not explicitly registered.\" : \"Runtime type is not explicitly registered.\"); }");
        b.AppendLine("    } finally {");
        b.AppendLine("        __qScope.Restore(__savedSyn);");
        b.AppendLine("        __qScope.XsiInScope = __savedXsi;");
        b.AppendLine("        __qScope.HistoryCount = __savedHist;");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    // -------------------------------------------------------------------------
    // CoreXmlWriter Polymorphic Helpers & Dispatch
    // -------------------------------------------------------------------------

    private static void EmitCoreWritePolyHelpers(StringBuilder b)
    {
        b.AppendLine("private void __WriteCorePolyDisc(global::CoreXml.CoreXmlWriter w, string token, string derivedNs, string elemNs) {");
        b.AppendLine("    if (Options.UseXsiTypeDiscriminator) {");
        b.AppendLine("        if (derivedNs.Length != 0) {");
        b.AppendLine("            string? __pfx = w.LookupPrefix(derivedNs);");
        b.AppendLine("            if (__pfx is not null) {");
        b.AppendLine("                w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", __pfx.Length == 0 ? token : __pfx + \":\" + token);");
        b.AppendLine("                return;");
        b.AppendLine("            }");
        b.AppendLine("            if (!string.Equals(derivedNs, elemNs, global::System.StringComparison.Ordinal)) {");
        b.AppendLine("                w.WriteAttributeString(\"xmlns\", \"d2p1\", \"http://www.w3.org/2000/xmlns/\", derivedNs);");
        b.AppendLine("                w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", \"d2p1:\" + token);");
        b.AppendLine("                return;");
        b.AppendLine("            }");
        b.AppendLine("        }");
        b.AppendLine("        w.WriteAttributeString(\"xsi\", \"type\", \"http://www.w3.org/2001/XMLSchema-instance\", token);");
        b.AppendLine("        return;");
        b.AppendLine("    }");
        b.AppendLine("    var __da = Options.TypeDiscriminatorAttribute;");
        b.Append("    string __discLocal = __da is not null ? __da.Name : \"type\"; string __discNs = __da is not null ? __da.Namespace : ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine(";");
        b.AppendLine("    w.WriteAttributeString(__discLocal, __discNs, token);");
        b.AppendLine("}");
        b.AppendLine("private static void __PushCoreCycle(ref global::System.Collections.Generic.List<object>? active, object inst) {");
        b.AppendLine("    if (active is not null) {");
        b.AppendLine("        for (int i = 0; i < active.Count; i++) if (object.ReferenceEquals(active[i], inst)) throw new global::CoreXml.XmlProcessingException(\"A reference cycle was detected.\");");
        b.AppendLine("    }");
        b.AppendLine("    (active ??= new()).Add(inst);");
        b.AppendLine("}");
        b.AppendLine("private static void __PopCoreCycle(global::System.Collections.Generic.List<object>? active) {");
        b.AppendLine("    if (active is { Count: > 0 }) active.RemoveAt(active.Count - 1);");
        b.AppendLine("}");
    }

    private static void EmitCoreWritePolyMethod(
        StringBuilder b,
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

        b.Append("private void __WriteCorePoly_").Append(baseSimple)
            .Append("(global::CoreXml.CoreXmlWriter w, string __elemName, string __elemNs, ").Append(baseFull)
            .Append(" o, int __depth, bool ignoreNull, bool ignoreDefault, bool __isRoot")
            .Append(isCyclic ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")
            .Append(baseUsesQName ? ", int __qBaseSyn" : "")
            .AppendLine(") {");
        b.AppendLine("    if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        b.AppendLine("    var __rt = ((global::System.Object)o).GetType();");
        b.AppendLine("    if (!__isRoot && !Options.UseXsiTypeDiscriminator && Options.TypeDiscriminatorAttribute is null) {");
        if (hasConcreteBase)
            b.Append("        if (__rt != typeof(").Append(baseFull).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
        else
            b.AppendLine("        global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
        b.AppendLine("    }");

        void EmitBranch(INamedTypeSymbol target, string? token, bool isFirst)
        {
            string targetFull = FormatTypeNoTupleNames(target);
            string targetSimple = FastMethodName(target);
            bool targetUsesQName = qNameWriteModels.Contains(target);
            bool targetIsCyclic = cyclicWriteModels.Contains(target);
            b.Append(isFirst ? "    if (" : "    else if (")
                .Append("__rt == typeof(").Append(targetFull).AppendLine(")) {");
            b.AppendLine("        w.WriteStartElement(__elemName, __elemNs);");
            if (token is not null)
            {
                string derivedNs = GetRootNamespace(coreAssembly, target);
                b.Append("        __WriteCorePolyDisc(w, ").Append(Literal(token)).Append(", ").Append(Literal(derivedNs)).AppendLine(", __elemNs);");
            }
            b.Append("        __WriteCore_").Append(targetSimple).Append("(w, (").Append(targetFull).Append(")o, __depth, ignoreNull, ignoreDefault")
                .Append(targetIsCyclic ? ", ref __activeCycles" : "")
                .Append(targetUsesQName ? ", " + (baseUsesQName ? "__qBaseSyn" : "0") : "")
                .AppendLine(");");
            b.AppendLine("        w.WriteEndElement();");
            b.AppendLine("    }");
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
        b.AppendLine("    else { throw new global::System.NotSupportedException(__isRoot ? \"Runtime root type is not explicitly registered.\" : \"Runtime type is not explicitly registered.\"); }");
        b.AppendLine("}");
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

    private static void EmitPolyReadSupportHelpers(StringBuilder b, bool supportsUtf8Literals)
    {
        string typeBytes = Utf8BytesExpr("type", supportsUtf8Literals);
        b.AppendLine("private readonly struct __PolyReadCtx {");
        b.AppendLine("    public readonly bool UseXsiType;");
        b.AppendLine("    public readonly bool UsesNested;");
        b.AppendLine("    public readonly byte[]? CustomLocalUtf8;");
        b.AppendLine("    public readonly string? CustomNs;");
        b.AppendLine("    public __PolyReadCtx(global::CoreXml.XmlSerializerOptions options) {");
        b.AppendLine("        UseXsiType = options.UseXsiTypeDiscriminator;");
        b.AppendLine("        var da = options.TypeDiscriminatorAttribute;");
        b.AppendLine("        UsesNested = UseXsiType || da is not null;");
        b.AppendLine("        CustomLocalUtf8 = da is not null ? global::System.Text.Encoding.UTF8.GetBytes(da.Name) : null;");
        b.AppendLine("        CustomNs = da?.Namespace;");
        b.AppendLine("    }");
        b.Append("    public global::System.ReadOnlySpan<byte> DiscLocalUtf8 => UseXsiType ? global::System.ReadOnlySpan<byte>.Empty : (CustomLocalUtf8 is not null ? (global::System.ReadOnlySpan<byte>)CustomLocalUtf8 : ").Append(typeBytes).AppendLine(");");
        b.Append("    public string DiscNs => UseXsiType ? string.Empty : (CustomNs ?? ").Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine(");");
        b.AppendLine("}");
    }

    private static void EmitPolyAttrNameTables(
        StringBuilder b,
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
            b.Append("private static readonly string[] __PolyAttrNames_").Append(FastMethodName(m)).Append(" = ");
            if (unqualified.Count == 0)
            {
                b.AppendLine("global::System.Array.Empty<string>();");
            }
            else
            {
                b.Append("new string[] { ");
                for (int i = 0; i < unqualified.Count; i++)
                {
                    if (i > 0) b.Append(", ");
                    b.Append(Literal(unqualified[i]));
                }
                b.AppendLine(" };");
            }
        }
    }

    private static void EmitPolyPendingClass(
        StringBuilder b,
        INamedTypeSymbol baseModel,
        PolymorphicPlan plan,
        HashSet<INamedTypeSymbol> structModels,
        HashSet<INamedTypeSymbol> hasBuffers)
    {
        string simple = FastMethodName(baseModel);
        bool hasConcreteBase = !IsAbstractOrInterface(baseModel);
        bool needsDispose = hasBuffers.Contains(baseModel);

        b.Append("private sealed class PendingPoly").Append(simple).AppendLine(" {");
        b.AppendLine("    public int Kind;");
        if (hasConcreteBase)
        {
            string bPending = "Pending" + simple;
            b.Append("    public ").Append(bPending).Append(structModels.Contains(baseModel) ? " P0;" : "? P0;").AppendLine();
        }
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            var d = plan.DerivedEntries[i].DerivedType;
            string dPending = "Pending" + FastMethodName(d);
            b.Append("    public ").Append(dPending).Append(structModels.Contains(d) ? "" : "?").Append(" P").Append(i + 1).AppendLine(";");
        }
        if (needsDispose)
        {
            b.AppendLine("    public void Dispose() {");
            b.AppendLine("        switch (Kind) {");
            if (hasConcreteBase && hasBuffers.Contains(baseModel))
            {
                b.Append("            case 0: ").Append(structModels.Contains(baseModel) ? "P0.Dispose();" : "P0?.Dispose();").AppendLine(" break;");
            }
            for (int i = 0; i < plan.DerivedEntries.Length; i++)
            {
                var d = plan.DerivedEntries[i].DerivedType;
                if (!hasBuffers.Contains(d)) continue;
                string slotStr = (i + 1).ToString(CultureInfo.InvariantCulture);
                b.Append("            case ").Append(slotStr).Append(": ")
                    .Append(structModels.Contains(d) ? "P" + slotStr + ".Dispose();" : "P" + slotStr + "?.Dispose();").AppendLine(" break;");
            }
            b.AppendLine("        }");
            b.AppendLine("    }");
        }
        b.AppendLine("}");
    }

    private static void EmitPolyReadMethod(
        StringBuilder b,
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
        string reqCtorArg = emitReqCtor ? ", __respectReqCtor" : "";

        b.Append("private static PendingPoly").Append(baseSimple).Append("? ReadPoly").Append(baseSimple)
            .Append("(ref global::CoreXml.Internal.FastXmlReader r, in __PolyReadCtx __pctx, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
            .Append(reqCtorParam).AppendLine(", bool __isRoot) {");
        b.AppendLine("    if (r.StructuralError) return null;");
        b.AppendLine("    if (!__isRoot && !__pctx.UsesNested) {");
        if (hasConcreteBase)
        {
            EmitPolyConcreteBranchRead(b, baseModel, baseSimple, slot: 0, coreAssembly, module, structModels, hasBuffers, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, consumedDisc: false, indent: "        ");
        }
        else
        {
            b.AppendLine("        return null;");
        }
        b.AppendLine("    }");
        b.AppendLine("    int __kind = -1;");
        b.AppendLine("    bool __found;");
        b.AppendLine("    if (__pctx.UseXsiType) {");
        b.AppendLine("        if (!r.TryReadXsiTypeDiscriminator(out __found, out string? __loc, out string? __ns)) return null;");
        b.AppendLine("        if (!__found) {");
        if (hasConcreteBase) b.AppendLine("            __kind = 0;");
        else b.AppendLine("            return null;");
        b.AppendLine("        } else {");
        b.AppendLine("            string __elemNs = r.CurrentElementNamespaceUri() ?? string.Empty;");
        string baseRootName = GetFastRoot(coreAssembly, baseModel);
        string baseRootNs = GetRootNamespace(coreAssembly, baseModel);
        bool baseNameMatchesDerived = false;
        b.AppendLine("            switch (__loc) {");
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            var entry = plan.DerivedEntries[i];
            string dNs = GetRootNamespace(coreAssembly, entry.DerivedType);
            int slot = i + 1;
            b.Append("                case ").Append(Literal(entry.Token)).Append(": ");
            if (dNs.Length == 0)
            {
                if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                    baseNameMatchesDerived = true;
                b.Append("__kind = ").Append(slot).Append("; ");
            }
            else
            {
                b.Append("if (__ns is null || string.Equals(__ns, ").Append(Literal(dNs))
                    .Append(", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) __kind = ").Append(slot).Append("; ");
                if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                {
                    baseNameMatchesDerived = true;
                    if (baseRootNs.Length == 0)
                        b.Append("else __kind = 0; ");
                    else
                        b.Append("else if (__ns is null || string.Equals(__ns, ").Append(Literal(baseRootNs))
                            .Append(", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) __kind = 0; ");
                }
            }
            b.AppendLine("break;");
        }
        if (hasConcreteBase && !baseNameMatchesDerived)
        {
            b.Append("                case ").Append(Literal(baseRootName)).Append(": ");
            if (baseRootNs.Length == 0)
                b.Append("__kind = 0; ");
            else
                b.Append("if (__ns is null || string.Equals(__ns, ").Append(Literal(baseRootNs))
                    .Append(", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) __kind = 0; ");
            b.AppendLine("break;");
        }
        b.AppendLine("            }");
        b.AppendLine("            if (__kind < 0) return null;");
        b.AppendLine("        }");
        b.AppendLine("    } else {");
        b.AppendLine("        if (!r.TryReadCustomDiscriminator(__pctx.DiscLocalUtf8, __pctx.DiscNs, __pctx.CustomLocalUtf8 is not null, out __found, out string? __tok)) return null;");
        b.AppendLine("        if (!__found) {");
        if (hasConcreteBase) b.AppendLine("            __kind = 0;");
        else b.AppendLine("            return null;");
        b.AppendLine("        } else {");
        b.AppendLine("            switch (__tok) {");
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            b.Append("                case ").Append(Literal(plan.DerivedEntries[i].Token))
                .Append(": __kind = ").Append(i + 1).AppendLine("; break;");
        }
        b.AppendLine("            }");
        b.AppendLine("            if (__kind < 0) return null;");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.AppendLine("    switch (__kind) {");
        if (hasConcreteBase)
        {
            b.AppendLine("        case 0: {");
            EmitPolyConcreteBranchRead(b, baseModel, baseSimple, slot: 0, coreAssembly, module, structModels, hasBuffers, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, consumedDisc: true, indent: "            ");
            b.AppendLine("        }");
        }
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            int slot = i + 1;
            b.Append("        case ").Append(slot).AppendLine(": {");
            EmitPolyConcreteBranchRead(b, plan.DerivedEntries[i].DerivedType, baseSimple, slot, coreAssembly, module, structModels, hasBuffers, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, consumedDisc: true, indent: "            ");
            b.AppendLine("        }");
        }
        b.AppendLine("        default: return null;");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static void EmitPolyConcreteBranchRead(
        StringBuilder b,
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
        bool consumedDisc,
        string indent)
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
            if (attrs.Length == 0)
            {
                if (modelUnmapped == 1)
                    b.Append(indent).Append("if (r.HasOtherAttributes(false, ").Append(allowXsiExpr).Append(", ").Append(allowDiscLocal).Append(", ").Append(allowDiscNs).AppendLine(")) return null;");
                else if (modelUnmapped is null)
                    b.Append(indent).Append("if (__disallowOpt && r.HasOtherAttributes(false, ").Append(allowXsiExpr).Append(", ").Append(allowDiscLocal).Append(", ").Append(allowDiscNs).AppendLine(")) return null;");
            }
            else
            {
                if (modelUnmapped == 1)
                    b.Append(indent).Append("if (r.HasUnmappedAttributes(__PolyAttrNames_").Append(targetSimple).Append(", __ignoreCase, ").Append(hasXmlLang ? "true" : "false").Append(", ").Append(allowXsiExpr).Append(", ").Append(allowDiscLocal).Append(", ").Append(allowDiscNs).AppendLine(")) return null;");
                else if (modelUnmapped is null)
                    b.Append(indent).Append("if (__disallowOpt && r.HasUnmappedAttributes(__PolyAttrNames_").Append(targetSimple).Append(", __ignoreCase, ").Append(hasXmlLang ? "true" : "false").Append(", ").Append(allowXsiExpr).Append(", ").Append(allowDiscLocal).Append(", ").Append(allowDiscNs).AppendLine(")) return null;");
            }
        }
        else
        {
            // Non-polymorphic concrete base read at nested position when !UsesNested:
            if (attrs.Length == 0)
                b.Append(indent).AppendLine("if (r.HasAttributes) return null;");
        }

        if (attrs.Length == 0 && textMember is null)
        {
            if (!HasEffectiveRequiredMember(coreAssembly, module, target, contextPreserveInitOnly))
            {
                b.Append(indent).AppendLine("if (r.IsSelfClosing) {");
                if (HasRequiredCtorParameter(coreAssembly, module, target, contextPreserveInitOnly))
                    b.Append(indent).AppendLine("    if (__respectReqCtor) return null;");
                b.Append(indent).Append("    var __ep = new PendingPoly").Append(baseSimple).Append(" { Kind = ").Append(slot);
                if (!isStructPending)
                    b.Append(", P").Append(slot).Append(" = new Pending").Append(targetSimple).Append("()");
                b.AppendLine(" };");
                b.Append(indent).AppendLine("    return __ep;");
                b.Append(indent).AppendLine("}");
            }
            else
            {
                b.Append(indent).AppendLine("if (r.IsSelfClosing) return null;");
            }
        }
        else if (textMember is not null)
        {
            b.Append(indent).AppendLine("if (r.IsSelfClosing) return null;");
        }

        string preValArg = consumedDisc ? ", true" : ", false";
        bool targetHasBuffers = hasBuffers.Contains(target);
        if (isStructPending && targetHasBuffers)
        {
            b.Append(indent).Append("Pending").Append(targetSimple).AppendLine(" __bp = default;");
            b.Append(indent).AppendLine("try {");
            b.Append(indent).Append("    if (!Read").Append(targetSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(preValArg).AppendLine(", out __bp)) return null;");
            b.Append(indent).Append("    return new PendingPoly").Append(baseSimple).Append(" { Kind = ").Append(slot).Append(", P").Append(slot).AppendLine(" = __bp };");
            b.Append(indent).AppendLine("} catch { __bp.Dispose(); throw; }");
        }
        else if (isStructPending)
        {
            b.Append(indent).Append("if (!Read").Append(targetSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(preValArg).AppendLine(", out var __bp)) return null;");
            b.Append(indent).Append("return new PendingPoly").Append(baseSimple).Append(" { Kind = ").Append(slot).Append(", P").Append(slot).AppendLine(" = __bp };");
        }
        else
        {
            b.Append(indent).Append("var __bp = Read").Append(targetSimple).Append("(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(preValArg).AppendLine(");");
            b.Append(indent).AppendLine("if (__bp is null) return null;");
            if (targetHasBuffers)
            {
                b.Append(indent).Append("try { return new PendingPoly").Append(baseSimple).Append(" { Kind = ").Append(slot).Append(", P").Append(slot).AppendLine(" = __bp }; } catch { __bp.Dispose(); throw; }");
            }
            else
            {
                b.Append(indent).Append("return new PendingPoly").Append(baseSimple).Append(" { Kind = ").Append(slot).Append(", P").Append(slot).AppendLine(" = __bp };");
            }
        }
    }

    private static void EmitPolyMaterializeMethod(
        StringBuilder b,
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

        b.Append(needsInstance ? "private " : "private static ").Append(baseFull)
            .Append(" MaterializePoly").Append(baseSimple).Append("(PendingPoly").Append(baseSimple).Append(" p")
            .Append(needsXml ? ", global::System.ReadOnlySpan<byte> __xml" : "").AppendLine(") {");
        b.AppendLine("    switch (p.Kind) {");
        if (hasConcreteBase)
        {
            string xmlArg = leafConvModels.Contains(baseModel) ? ", __xml" : "";
            string arg = structModels.Contains(baseModel) ? "in p.P0" : "p.P0!";
            b.Append("        case 0: return Materialize").Append(baseSimple).Append('(').Append(arg).Append(xmlArg).AppendLine(");");
        }
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            var d = plan.DerivedEntries[i].DerivedType;
            string slotStr = (i + 1).ToString(CultureInfo.InvariantCulture);
            string dSimple = FastMethodName(d);
            string xmlArg = leafConvModels.Contains(d) ? ", __xml" : "";
            string arg = structModels.Contains(d) ? "in p.P" + slotStr : "p.P" + slotStr + "!";
            b.Append("        case ").Append(slotStr).Append(": return Materialize").Append(dSimple).Append('(').Append(arg).Append(xmlArg).AppendLine(");");
        }
        b.AppendLine("        default: throw new global::System.InvalidOperationException(\"Invalid polymorphic pending state.\");");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    // -------------------------------------------------------------------------
    // CoreXmlReader Polymorphic Helpers & Dispatch
    // -------------------------------------------------------------------------

    private static void EmitCoreReadPolySupportHelpers(StringBuilder b)
    {
        b.AppendLine("private void __ValidateCoreNilDiscriminator(global::CoreXml.CoreXmlReader r, bool isPolymorphicRoot) {");
        b.AppendLine("    if (Options.TypeDiscriminatorAttribute is { } __da) {");
        b.AppendLine("        if (r.GetAttribute(\"type\", \"http://www.w3.org/2001/XMLSchema-instance\") is not null ||");
        b.Append("            (!(string.Equals(__da.Name, \"type\", global::System.StringComparison.Ordinal) && string.Equals(__da.Namespace, ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).Append(", global::System.StringComparison.Ordinal)) && r.GetAttribute(\"type\", ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine(") is not null))");
        b.AppendLine("            global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The element carries a different discriminator than the configured attribute.\");");
        b.AppendLine("    }");
        b.AppendLine("    if (isPolymorphicRoot || Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
        b.AppendLine("        string __dl; string __dn;");
        b.AppendLine("        if (Options.UseXsiTypeDiscriminator) { __dl = \"type\"; __dn = \"http://www.w3.org/2001/XMLSchema-instance\"; }");
        b.Append("        else if (Options.TypeDiscriminatorAttribute is { } __da2) { __dl = __da2.Name; __dn = __da2.Namespace; } else { __dl = \"type\"; __dn = ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine("; }");
        b.AppendLine("        if (r.GetAttribute(__dl, __dn) is not null)");
        b.AppendLine("            global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, isPolymorphicRoot ? \"A nil root cannot carry a discriminator.\" : \"A nil element cannot carry a discriminator.\");");
        b.AppendLine("    }");
        b.AppendLine("}");

        b.AppendLine("private static bool __MatchesCoreExpandedType(global::CoreXml.CoreXmlReader r, string token, string targetName, string targetNs) {");
        b.AppendLine("    if (token.Length == 0) return false;");
        b.AppendLine("    string __loc = token; string? __ns = null;");
        b.AppendLine("    int __col = token.IndexOf(':', global::System.StringComparison.Ordinal);");
        b.AppendLine("    if (__col >= 0) {");
        b.AppendLine("        if (__col == 0 || __col == token.Length - 1) return false;");
        b.AppendLine("        var __pfxSpan = global::System.MemoryExtensions.AsSpan(token, 0, __col);");
        b.AppendLine("        var __locSpan = global::System.MemoryExtensions.AsSpan(token, __col + 1);");
        b.AppendLine("        if (!global::CoreXml.XmlName.IsValidNCName(__pfxSpan, global::CoreXml.Xml10Edition.Fourth) || !global::CoreXml.XmlName.IsValidNCName(__locSpan, global::CoreXml.Xml10Edition.Fourth)) return false;");
        b.AppendLine("        __ns = r.LookupNamespace(token.Substring(0, __col));");
        b.AppendLine("        if (__ns is null) return false;");
        b.AppendLine("        __loc = token.Substring(__col + 1);");
        b.AppendLine("    } else {");
        b.AppendLine("        if (!global::CoreXml.XmlName.IsValidNCName(global::System.MemoryExtensions.AsSpan(token), global::CoreXml.Xml10Edition.Fourth)) return false;");
        b.AppendLine("    }");
        b.AppendLine("    return string.Equals(__loc, targetName, global::System.StringComparison.Ordinal) && (__ns is null || targetNs.Length == 0 || string.Equals(__ns, targetNs, global::System.StringComparison.Ordinal) || string.Equals(__ns, r.NamespaceURI, global::System.StringComparison.Ordinal));");
        b.AppendLine("}");

        b.AppendLine("private bool __IsCoreConsumedDiscAttr(string attrLocal, string attrNs) {");
        b.AppendLine("    if (Options.UseXsiTypeDiscriminator)");
        b.AppendLine("        return string.Equals(attrLocal, \"type\", global::System.StringComparison.Ordinal) && string.Equals(attrNs, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal);");
        b.AppendLine("    if (Options.TypeDiscriminatorAttribute is { } __da)");
        b.AppendLine("        return string.Equals(attrLocal, __da.Name, global::System.StringComparison.Ordinal) && string.Equals(attrNs, __da.Namespace, global::System.StringComparison.Ordinal);");
        b.Append("    return string.Equals(attrLocal, \"type\", global::System.StringComparison.Ordinal) && string.Equals(attrNs, ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine(", global::System.StringComparison.Ordinal);");
        b.AppendLine("}");

        b.AppendLine("private void __ValidateCoreNonPolyAttrs(global::CoreXml.CoreXmlReader r, string expectedName, string expectedNs) {");
        b.AppendLine("    if (!r.HasAttributes) return;");
        b.AppendLine("    if (Options.UseXsiTypeDiscriminator) {");
        b.AppendLine("        string? __xt = r.GetAttribute(\"type\", \"http://www.w3.org/2001/XMLSchema-instance\");");
        b.AppendLine("        if (__xt is not null && !__MatchesCoreExpandedType(r, __xt, expectedName, expectedNs))");
        b.AppendLine("            global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("    }");
        b.AppendLine("}");

        b.AppendLine("private void __ValidateCorePolyDiscAttrs(global::CoreXml.CoreXmlReader r, bool disallowUnmapped, bool consumedDisc) {");
        b.AppendLine("    if (!disallowUnmapped || !r.HasAttributes) return;");
        b.AppendLine("    if (r.MoveToFirstAttribute()) {");
        b.AppendLine("        do {");
        b.AppendLine("            string __ans = r.NamespaceURI;");
        b.AppendLine("            if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("            if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("            if ((consumedDisc && __IsCoreConsumedDiscAttr(r.LocalName, __ans)) || (Options.UseXsiTypeDiscriminator && string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"type\", global::System.StringComparison.Ordinal))) continue;");
        b.AppendLine("            global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
        b.AppendLine("        } while (r.MoveToNextAttribute());");
        b.AppendLine("        r.MoveToElement();");
        b.AppendLine("    }");
        b.AppendLine("}");
    }

    private static void EmitCoreReadPolyMethod(
        StringBuilder b,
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

        b.Append("private ").Append(baseFull).Append(" __ReadCorePoly_").Append(baseSimple)
            .Append("(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
            .Append(reqCtorParam).AppendLine(", bool __isRoot) {");
        b.AppendLine("    if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
        b.AppendLine("    if (!__isRoot && !Options.UseXsiTypeDiscriminator && Options.TypeDiscriminatorAttribute is null) {");
        if (hasConcreteBase)
        {
            b.Append("        return __ReadCore_").Append(baseSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", false);");
        }
        else
        {
            b.AppendLine("        throw new global::System.NotSupportedException(\"Nested polymorphism requires UseXsiTypeDiscriminator or TypeDiscriminatorAttribute.\");");
        }
        b.AppendLine("    }");
        b.AppendLine("    if (Options.TypeDiscriminatorAttribute is { } __daAlt) {");
        b.AppendLine("        if (r.GetAttribute(\"type\", \"http://www.w3.org/2001/XMLSchema-instance\") is not null ||");
        b.Append("            (!(string.Equals(__daAlt.Name, \"type\", global::System.StringComparison.Ordinal) && string.Equals(__daAlt.Namespace, ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).Append(", global::System.StringComparison.Ordinal)) && r.GetAttribute(\"type\", ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine(") is not null))");
        b.AppendLine("            global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The element carries a different discriminator than the configured attribute.\");");
        b.AppendLine("    }");
        b.AppendLine("    string __discLocal; string __discNs;");
        b.AppendLine("    if (Options.UseXsiTypeDiscriminator) { __discLocal = \"type\"; __discNs = \"http://www.w3.org/2001/XMLSchema-instance\"; }");
        b.Append("    else if (Options.TypeDiscriminatorAttribute is { } __da) { __discLocal = __da.Name; __discNs = __da.Namespace; } else { __discLocal = \"type\"; __discNs = ")
            .Append(Literal(DefaultPolyDiscriminatorNamespace)).AppendLine("; }");
        b.AppendLine("    string? __tok = r.GetAttribute(__discLocal, __discNs);");
        b.AppendLine("    if (__tok is null) {");
        if (hasConcreteBase)
        {
            b.Append("        return __ReadCore_").Append(baseSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", false);");
        }
        else
        {
            b.AppendLine("        global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, __isRoot ? \"An abstract root requires a discriminator.\" : \"An abstract element requires a discriminator.\");");
            b.AppendLine("        return default!;");
        }
        b.AppendLine("    }");
        b.AppendLine("    if (__tok.Length == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("    if (!Options.UseXsiTypeDiscriminator) {");
        b.AppendLine("        if (!global::CoreXml.XmlName.IsValidNCName(global::System.MemoryExtensions.AsSpan(__tok), global::CoreXml.Xml10Edition.Fourth)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("        switch (__tok) {");
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            var entry = plan.DerivedEntries[i];
            b.Append("            case ").Append(Literal(entry.Token)).Append(": return __ReadCore_")
                .Append(FastMethodName(entry.DerivedType)).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", true);");
        }
        b.AppendLine("            default: global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\"); return default!;");
        b.AppendLine("        }");
        b.AppendLine("    }");
        b.AppendLine("    string __loc = __tok; string? __ns = null;");
        b.AppendLine("    int __col = __tok.IndexOf(':', global::System.StringComparison.Ordinal);");
        b.AppendLine("    if (__col >= 0) {");
        b.AppendLine("        if (__col == 0 || __col == __tok.Length - 1) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("        var __pfxSpan = global::System.MemoryExtensions.AsSpan(__tok, 0, __col);");
        b.AppendLine("        var __locSpan = global::System.MemoryExtensions.AsSpan(__tok, __col + 1);");
        b.AppendLine("        if (!global::CoreXml.XmlName.IsValidNCName(__pfxSpan, global::CoreXml.Xml10Edition.Fourth) || !global::CoreXml.XmlName.IsValidNCName(__locSpan, global::CoreXml.Xml10Edition.Fourth)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("        __ns = r.LookupNamespace(__tok.Substring(0, __col));");
        b.AppendLine("        if (__ns is null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("        __loc = __tok.Substring(__col + 1);");
        b.AppendLine("    } else {");
        b.AppendLine("        if (!global::CoreXml.XmlName.IsValidNCName(global::System.MemoryExtensions.AsSpan(__tok), global::CoreXml.Xml10Edition.Fourth)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("    }");
        b.AppendLine("    string __elemNs = r.NamespaceURI;");
        string baseRootName = GetFastRoot(coreAssembly, baseModel);
        string baseRootNs = GetRootNamespace(coreAssembly, baseModel);
        bool baseMatched = false;
        b.AppendLine("    switch (__loc) {");
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            var entry = plan.DerivedEntries[i];
            string dNs = GetRootNamespace(coreAssembly, entry.DerivedType);
            string dSimple = FastMethodName(entry.DerivedType);
            b.Append("        case ").Append(Literal(entry.Token)).Append(": ");
            if (dNs.Length == 0)
            {
                if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                    baseMatched = true;
                b.Append("return __ReadCore_").Append(dSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", true);");
            }
            else
            {
                b.Append("if (__ns is null || string.Equals(__ns, ").Append(Literal(dNs))
                    .Append(", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) return __ReadCore_")
                    .Append(dSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(", true); ");
                if (hasConcreteBase && string.Equals(entry.Token, baseRootName, StringComparison.Ordinal))
                {
                    baseMatched = true;
                    if (baseRootNs.Length == 0)
                        b.Append("return __ReadCore_").Append(baseSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(", true); ");
                    else
                        b.Append("if (__ns is null || string.Equals(__ns, ").Append(Literal(baseRootNs))
                            .Append(", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) return __ReadCore_")
                            .Append(baseSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).Append(", true); ");
                }
                b.AppendLine("break;");
            }
        }
        if (hasConcreteBase && !baseMatched)
        {
            b.Append("        case ").Append(Literal(baseRootName)).Append(": ");
            if (baseRootNs.Length == 0)
                b.Append("return __ReadCore_").Append(baseSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", true);");
            else
                b.Append("if (__ns is null || string.Equals(__ns, ").Append(Literal(baseRootNs))
                    .Append(", global::System.StringComparison.Ordinal) || string.Equals(__ns, __elemNs, global::System.StringComparison.Ordinal)) return __ReadCore_")
                    .Append(baseSimple).Append("(r, __depth, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(reqCtorArg).AppendLine(", true); break;");
        }
        b.AppendLine("    }");
        b.AppendLine("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unknown root discriminator.\");");
        b.AppendLine("    return default!;");
        b.AppendLine("}");
    }
}
