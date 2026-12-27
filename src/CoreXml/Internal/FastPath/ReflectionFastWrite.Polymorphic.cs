using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Internal;

internal static partial class ReflectionFastWrite
{
    private static readonly byte[] s_xsiTypeAttrPrefix = " xsi:type=\""u8.ToArray();
    private static readonly byte[] s_xmlnsXsiDecl = Encoding.UTF8.GetBytes(" xmlns:xsi=\"" + XsiNamespace + "\"");
    private static readonly byte[] s_xsiNilAttr = " xsi:nil=\"true\""u8.ToArray();

    internal sealed class FastPolymorphicWriteEntry
    {
        internal readonly Type DerivedType;
        internal readonly string Token;
        internal readonly byte[] TokenUtf8;
        internal readonly string DerivedNamespace;
        internal readonly byte[] DerivedNamespaceEscapedUtf8;
        internal readonly FastWritePlan DerivedPlan;

        internal FastPolymorphicWriteEntry(
            Type derivedType,
            string token,
            string derivedNamespace,
            FastWritePlan derivedPlan)
        {
            DerivedType = derivedType;
            Token = token;
            TokenUtf8 = Encoding.UTF8.GetBytes(token);
            DerivedNamespace = derivedNamespace;
            DerivedNamespaceEscapedUtf8 = derivedNamespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(EscapeAttr(derivedNamespace));
            DerivedPlan = derivedPlan;
        }
    }

    internal sealed class FastPolymorphicWriteTable
    {
        internal readonly Type BaseType;
        internal readonly FastWritePlan? BasePlan;
        internal readonly FastDiscriminatorMode Mode;
        internal readonly string DiscriminatorLocal;
        internal readonly byte[] DiscriminatorLocalUtf8;
        internal readonly string DiscriminatorNamespace;
        internal readonly byte[] DiscriminatorNamespaceEscapedUtf8;
        internal readonly FastPolymorphicWriteEntry[] Entries;
        internal readonly Dictionary<Type, FastPolymorphicWriteEntry>? TypeMap;

        internal FastPolymorphicWriteTable(
            Type baseType,
            FastWritePlan? basePlan,
            FastDiscriminatorMode mode,
            string discriminatorLocal,
            string discriminatorNamespace,
            FastPolymorphicWriteEntry[] entries)
        {
            BaseType = baseType;
            BasePlan = basePlan;
            Mode = mode;
            DiscriminatorLocal = discriminatorLocal;
            DiscriminatorLocalUtf8 = Encoding.UTF8.GetBytes(discriminatorLocal);
            DiscriminatorNamespace = discriminatorNamespace;
            DiscriminatorNamespaceEscapedUtf8 = discriminatorNamespace.Length == 0 ? [] : Encoding.UTF8.GetBytes(EscapeAttr(discriminatorNamespace));
            Entries = entries;
            if (entries.Length > 8)
            {
                var map = new Dictionary<Type, FastPolymorphicWriteEntry>(entries.Length);
                for (int i = 0; i < entries.Length; i++)
                    map[entries[i].DerivedType] = entries[i];
                TypeMap = map;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal FastPolymorphicWriteEntry? FindDerived(Type runtimeType)
        {
            if (TypeMap is not null)
                return TypeMap.TryGetValue(runtimeType, out FastPolymorphicWriteEntry? e) ? e : null;
            FastPolymorphicWriteEntry[] entries = Entries;
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].DerivedType == runtimeType)
                    return entries[i];
            }
            return null;
        }
    }

    private sealed class PlanWriteBuildSession(
        PrefixBindingTable? prefixes,
        bool useDataContractEnums,
        bool useDataContractDateTimeOffset,
        bool optionsScoped)
    {
        internal readonly PrefixBindingTable? Prefixes = prefixes;
        internal readonly bool UseDataContractEnums = useDataContractEnums;
        internal readonly bool UseDataContractDateTimeOffset = useDataContractDateTimeOffset;
        internal readonly bool OptionsScoped = optionsScoped;
        internal readonly Dictionary<(Type Type, string BodyDefaultNs, bool XsiPrebound), FastWritePlan> InProgress = [];
        internal readonly Dictionary<(Type Type, string BodyDefaultNs, bool XsiPrebound), FastWritePlan> Completed = [];
        internal readonly Dictionary<(Type Type, string BodyDefaultNs, bool XsiPrebound), FastWritePlan> PolyInProgress = [];
        internal readonly Dictionary<(Type Type, string BodyDefaultNs, bool XsiPrebound), FastWritePlan> PolyCompleted = [];
        internal readonly Dictionary<(Type Type, string BodyDefaultNs, bool XsiPrebound), FastWritePlan> UnionInProgress = [];
        internal readonly Dictionary<(Type Type, string BodyDefaultNs, bool XsiPrebound), FastWritePlan> UnionCompleted = [];
        internal readonly List<FastWritePlan> AllPlans = [];
        internal bool HasCycles;
        internal int PolymorphicDepth;
        internal int UnionDepth;

        internal void PropagateCycles()
        {
            if (!HasCycles || AllPlans.Count == 0)
                return;

            bool changed;
            do
            {
                changed = false;
                for (int idx = 0; idx < AllPlans.Count; idx++)
                {
                    FastWritePlan p = AllPlans[idx];
                    if (p.PolymorphicTable is { } table)
                    {
                        if (table.BasePlan is { } bp)
                            changed |= PropagateWriteFlags(p, bp);
                        FastPolymorphicWriteEntry[] entries = table.Entries;
                        for (int i = 0; i < entries.Length; i++)
                            changed |= PropagateWriteFlags(p, entries[i].DerivedPlan);
                    }
                    if (p.UnionTable is { } unionTable)
                    {
                        changed |= PropagateUnionWriteFlags(p, unionTable, PropagateWriteFlags);
                    }
                    FastWriteProp[] elems = p.Elements;
                    for (int i = 0; i < elems.Length; i++)
                    {
                        FastWriteProp e = elems[i];
                        if (e.ChildPlan is { } cp)
                            changed |= PropagateWriteFlags(p, cp);
                        for (FastWriteProp? cur = e.ValueProp; cur is not null; cur = cur.ValueProp)
                        {
                            if (cur.ChildPlan is { } vcp)
                                changed |= PropagateWriteFlags(p, vcp);
                        }
                        if (e.ChoiceInfo is not null || e.ArrayItemLevel is not null)
                            changed |= PropagateChoiceAndRuleWriteFlags(p, e, PropagateWriteFlags);
                    }
                }
            } while (changed);
        }

        private static bool PropagateWriteFlags(FastWritePlan parent, FastWritePlan child)
        {
            bool changed = false;
            if (parent.ValidForFourthEdition && !child.ValidForFourthEdition) { parent.ValidForFourthEdition = false; changed = true; }
            if (!parent.HasNamespaces && child.HasNamespaces) { parent.HasNamespaces = true; changed = true; }
            if (!parent.HasNestedChildren && child.HasNestedChildren) { parent.HasNestedChildren = true; changed = true; }
            if (!parent.HasCollections && child.HasCollections) { parent.HasCollections = true; changed = true; }
            if (!parent.HasDictionaries && child.HasDictionaries) { parent.HasDictionaries = true; changed = true; }
            if (!parent.HasTextProp && child.HasTextProp) { parent.HasTextProp = true; changed = true; }
            if (parent.AllAutoProperties && !child.AllAutoProperties) { parent.AllAutoProperties = false; changed = true; }
            if (!parent.HasRequiredAttributes && child.HasRequiredAttributes) { parent.HasRequiredAttributes = true; changed = true; }
            if (!parent.HasExplicitNeverIgnoreCondition && child.HasExplicitNeverIgnoreCondition) { parent.HasExplicitNeverIgnoreCondition = true; changed = true; }
            if (!parent.HasDateTimeOffset && child.HasDateTimeOffset) { parent.HasDateTimeOffset = true; changed = true; }
            if (!parent.HasEnums && child.HasEnums) { parent.HasEnums = true; changed = true; }
            if (!parent.HasIsReference && child.HasIsReference) { parent.HasIsReference = true; changed = true; }
            if (!parent.HasImmutableArray && child.HasImmutableArray) { parent.HasImmutableArray = true; changed = true; }
            if (!parent.HasNonNullableStructProperty && child.HasNonNullableStructProperty) { parent.HasNonNullableStructProperty = true; changed = true; }
            if (!parent.HasLeafConverters && child.HasLeafConverters) { parent.HasLeafConverters = true; changed = true; }
            if (!parent.HasDefaultValues && child.HasDefaultValues) { parent.HasDefaultValues = true; changed = true; }
            if (!parent.HasQNameAttributes && child.HasQNameAttributes) { parent.HasQNameAttributes = true; changed = true; }
            if (!parent.HasNonEmptyChildElementNamespaces && child.HasNonEmptyChildElementNamespaces) { parent.HasNonEmptyChildElementNamespaces = true; changed = true; }
            if (!parent.HasPolymorphismInGraph && child.HasPolymorphismInGraph) { parent.HasPolymorphismInGraph = true; changed = true; }
            if (!parent.HasUnionInGraph && child.HasUnionInGraph) { parent.HasUnionInGraph = true; changed = true; }
            if (!parent.HasChoiceOrArrayItemRules && child.HasChoiceOrArrayItemRules) { parent.HasChoiceOrArrayItemRules = true; changed = true; }
            if (!parent.IsCyclicGraph && child.IsCyclicGraph) { parent.IsCyclicGraph = true; changed = true; }
            if (!parent.HasDiscriminatorCaseInsensitiveCollision && child.HasDiscriminatorCaseInsensitiveCollision) { parent.HasDiscriminatorCaseInsensitiveCollision = true; changed = true; }
            return changed;
        }
    }

    // -------------------------------------------------------------------------
    // Polymorphic Write Plan Builder
    // -------------------------------------------------------------------------

    [RequiresUnreferencedCode("Nested XML contracts may reflect over members removed by trimming.")]
    [RequiresDynamicCode("XML collection construction and nested contracts may require runtime code generation.")]
    private static FastWritePlan? BuildPolymorphicWritePlan(
        XmlTypeInfo polyInfo,
        XmlSerializerOptions options,
        bool allowNested,
        PlanWriteBuildSession session,
        string bodyDefaultNs,
        bool isDocumentRoot,
        bool xsiPrebound)
    {
        XmlTypeInfo? baseInfo = polyInfo.PolymorphicBase;
        IReadOnlyDictionary<string, XmlTypeInfo>? derivedMap = polyInfo.DerivedTypes;
        if (baseInfo is null || derivedMap is null || derivedMap.Count == 0)
            return null;

        Type baseType = baseInfo.Type;
        if (baseType == typeof(object) || baseType.ContainsGenericParameters)
            return null;
        if (!ReflectionFastCommon.IsEligibleFastTypeInfoCore(baseInfo, checkSerializeHandler: true, checkCallbacks: true, allowPolymorphic: false))
            return null;
        if (!ReflectionFastCommon.TryHasNoRootConverter(baseType, options, baseInfo))
            return null;

        string rootName = baseInfo.RootName.Name;
        string rootNs = baseInfo.RootName.Namespace;
        if (!ReflectionFastCommon.IsSafeName(rootName, out bool valid4e) || !ReflectionFastCommon.IsSafeNamespace(rootNs))
            return null;
        if (session.Prefixes is not null)
            valid4e &= session.Prefixes.ValidForFourthEdition;

        FastDiscriminatorMode mode = ReflectionFastCommon.GetDiscriminatorMode(options);
        string discLocal = ReflectionFastCommon.GetDiscriminatorLocalName(options);
        string discNs = ReflectionFastCommon.GetDiscriminatorNamespace(options);
        if (!ReflectionFastCommon.IsSafeName(discLocal, out bool discLocal4e) || !ReflectionFastCommon.IsSafeNamespace(discNs))
            return null;
        valid4e &= discLocal4e;

        bool hasCiDiscCollision = false;
        if (ReflectionFastCommon.HasPolymorphicContractConflict(baseInfo, options, out bool baseCiConflict))
            return null;
        hasCiDiscCollision |= baseCiConflict;

        foreach (KeyValuePair<string, XmlTypeInfo> kvp in derivedMap)
        {
            if (ReflectionFastCommon.HasPolymorphicContractConflict(kvp.Value, options, out bool derivedCiConflict))
                return null;
            hasCiDiscCollision |= derivedCiConflict;
            if (!ReflectionFastCommon.IsSafeName(kvp.Key, out bool tok4e) || !ReflectionFastCommon.IsSafeNamespace(kvp.Value.RootName.Namespace))
                return null;
            valid4e &= tok4e;
        }

        var polyKey = (baseType, bodyDefaultNs, xsiPrebound);
        if (session.PolyInProgress.TryGetValue(polyKey, out FastWritePlan? existingCycle))
        {
            session.HasCycles = true;
            existingCycle.IsCyclicGraph = true;
            return existingCycle;
        }
        if (session.PolyCompleted.TryGetValue(polyKey, out FastWritePlan? done))
            return done;
        if (xsiPrebound && session.PolyInProgress.TryGetValue((baseType, bodyDefaultNs, false), out FastWritePlan? outerFalseCycle))
        {
            // Safe directional cycle reuse: a cyclic plan built with xsiPrebound=false runs
            // interpreted and checks scope.XsiInScope dynamically, whereas reusing xsiPrebound=true
            // at an xsiPrebound=false site would drop required xmlns:xsi declarations.
            session.HasCycles = true;
            outerFalseCycle.IsCyclicGraph = true;
            return outerFalseCycle;
        }

        var polyPlan = new FastWritePlan(
            baseType,
            rootName,
            rootNs,
            bodyDefaultNs,
            valid4e,
            requiredMaxDepth: 1,
            hasNamespaces: rootNs.Length != 0 || session.Prefixes is not null || discNs.Length != 0,
            hasNestedChildren: false,
            hasCollections: false,
            hasDictionaries: false,
            hasTextProp: false,
            allAutoProperties: true,
            hasRequiredAttributes: false,
            hasExplicitNeverIgnoreCondition: false,
            hasDateTimeOffset: false,
            useDataContractDateTimeOffset: session.UseDataContractDateTimeOffset,
            hasEnums: false,
            useDataContractEnums: session.UseDataContractEnums,
            hasIsReference: baseInfo.IsReference,
            hasImmutableArray: false,
            hasNonNullableStructProperty: false,
            hasLeafConverters: false,
            hasDefaultValues: false,
            hasQNameAttributes: false,
            hasNonEmptyChildElementNamespaces: false,
            options,
            textProp: null,
            attributes: [],
            elements: [],
            stringElements: [],
            literals: [],
            childPlans: [],
            rootPrefixes: isDocumentRoot ? session.Prefixes : null,
            activeRootPrefixes: session.Prefixes,
            xsiPrebound: xsiPrebound,
            hasPolymorphismInGraph: true,
            hasDiscriminatorCaseInsensitiveCollision: hasCiDiscCollision);

        session.PolyInProgress.Add(polyKey, polyPlan);
        session.PolymorphicDepth++;
        try
        {
            FastWritePlan? basePlan = null;
            if (!baseType.IsAbstract && !baseType.IsInterface)
            {
                basePlan = BuildConcretePlanCore(baseInfo, options, allowNested, session, bodyDefaultNs, isRoot: isDocumentRoot, xsiPrebound, registerInSession: false);
                if (basePlan is null)
                    return null;
                session.AllPlans.Add(basePlan);
            }

            bool derivedXsiPrebound = xsiPrebound || mode == FastDiscriminatorMode.XsiType;
            var entries = new FastPolymorphicWriteEntry[derivedMap.Count];
            int entryIdx = 0;
            foreach (KeyValuePair<string, XmlTypeInfo> kvp in derivedMap)
            {
                XmlTypeInfo derivedInfo = kvp.Value;
                FastWritePlan? derivedPlan = BuildConcretePlanCore(
                    derivedInfo, options, allowNested, session, bodyDefaultNs, isRoot: false, derivedXsiPrebound, registerInSession: true);
                if (derivedPlan is null)
                    return null;
                entries[entryIdx++] = new FastPolymorphicWriteEntry(derivedInfo.Type, kvp.Key, derivedInfo.RootName.Namespace, derivedPlan);
            }

            var table = new FastPolymorphicWriteTable(baseType, basePlan, mode, discLocal, discNs, entries);
            polyPlan.FinalizePolymorphicTable(table, valid4e, hasCiDiscCollision);

            session.PolyCompleted[polyKey] = polyPlan;
            session.AllPlans.Add(polyPlan);
            return polyPlan;
        }
        finally
        {
            session.PolymorphicDepth--;
            session.PolyInProgress.Remove(polyKey);
        }
    }

    // -------------------------------------------------------------------------
    // Dynamic Scope & Prefix Helpers
    // -------------------------------------------------------------------------

    private static bool TryWritePolymorphicRoot(FastWritePlan polyPlan, object value, XmlSerializerOptions options, ref FastUtf8Buffer sb)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;
        var scope = new QNameWriteScope(
            polyPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: polyPlan.XsiPrebound,
            historyCount: polyPlan.ActiveRootPrefixes?.History.Length ?? 1);

        WritePolymorphicElementToBuffer(
            polyPlan,
            value,
            openPrefix: polyPlan.RootOpenPrefix,
            hoistedNsPrefix: polyPlan.RootHoistedNsPrefix,
            nsDecl: polyPlan.RootNsSuffix,
            closeTag: polyPlan.RootCloseTag,
            elemNs: polyPlan.RootNamespace,
            elemDefaultNs: polyPlan.BodyDefaultNamespace,
            includeNsDecl: polyPlan.RootNsSuffix.Length != 0,
            isRoot: true,
            depth: 0,
            options: options,
            indented: indented,
            ignoreNull: ignoreNull,
            ignoreDefault: ignoreDefault,
            ref sb,
            ref scope);
        return !scope.DeclinedCollision && !sb.Declined;
    }

    /// <summary>
    /// Transitively detects whether any reachable plan under a synthetic namespace-binding scope
    /// (cross-namespace <c>xsi:type</c>, namespaced custom/default discriminator, or QName attribute)
    /// contains complex/prefixed descendants that can trigger <see cref="QNameWriteScope.DeclinedCollision"/>.
    /// Used to keep compiled body writers, compact root collection/dictionary writers, and chunked
    /// streaming writers from ever emitting partial XML on collision decline.
    /// </summary>
    internal static bool HasPolymorphicDeclinableCollisionRisk(FastWritePlan root)
    {
        if (!root.HasPolymorphismInGraph && !root.HasUnionInGraph)
            return false;
        HashSet<(FastWritePlan Plan, bool UnderSyntheticScope)>? visited = null;
        return Walk(root, underSyntheticScope: false, ref visited);

        static bool Walk(FastWritePlan current, bool underSyntheticScope, ref HashSet<(FastWritePlan Plan, bool UnderSyntheticScope)>? visited)
        {
            visited ??= [];
            if (!visited.Add((current, underSyntheticScope)))
                return false;

            if (underSyntheticScope && current.HasQNameAttributes && current.HasNonEmptyChildElementNamespaces)
                return true;

            if (current.PolymorphicTable is { } table)
            {
                if (table.BasePlan is { } bp && Walk(bp, underSyntheticScope, ref visited))
                    return true;
                bool discCanBind = table.Mode != FastDiscriminatorMode.XsiType && table.DiscriminatorNamespace.Length != 0;
                FastPolymorphicWriteEntry[] entries = table.Entries;
                for (int i = 0; i < entries.Length; i++)
                {
                    FastPolymorphicWriteEntry entry = entries[i];
                    bool derivedUnderSynthetic = underSyntheticScope || discCanBind ||
                        (table.Mode == FastDiscriminatorMode.XsiType && entry.DerivedNamespace.Length != 0);
                    if (Walk(entry.DerivedPlan, derivedUnderSynthetic, ref visited))
                        return true;
                }
                return false;
            }

            if (current.UnionTable is { } unionTable)
            {
                bool discCanBind = unionTable.Representation == XmlUnionRepresentation.DiscriminatorAttribute &&
                    !unionTable.UseXsiType && unionTable.DiscriminatorNamespace.Length != 0;
                bool unionUnderSynthetic = underSyntheticScope || discCanBind;
                if (unionTable.IsFSharp)
                {
                    FastFSharpUnionWriteCase[] fsCases = unionTable.FSharpCases;
                    for (int i = 0; i < fsCases.Length; i++)
                    {
                        if (unionUnderSynthetic && fsCases[i].HasPrefix && string.Equals(fsCases[i].CasePrefix, "d2p1", StringComparison.Ordinal))
                            return true;
                        FastFSharpUnionWriteField[] fields = fsCases[i].ElemFields;
                        for (int f = 0; f < fields.Length; f++)
                        {
                            if (fields[f].ElementProp is { } fep && WalkProp(fep, unionUnderSynthetic, ref visited))
                                return true;
                        }
                    }
                }
                else
                {
                    FastUnionWriteCase[] csCases = unionTable.CSharpCases;
                    for (int i = 0; i < csCases.Length; i++)
                    {
                        if (csCases[i].TaggedElementProp is { } tp && WalkProp(tp, unionUnderSynthetic, ref visited))
                            return true;
                        if (csCases[i].DirectChildPlan is { } dp && Walk(dp, unionUnderSynthetic, ref visited))
                            return true;
                    }
                }
                return false;
            }

            FastWriteProp[] elems = current.Elements;
            for (int i = 0; i < elems.Length; i++)
            {
                if (WalkProp(elems[i], underSyntheticScope, ref visited))
                    return true;
            }
            return false;
        }

        static bool WalkProp(FastWriteProp ep, bool underSyntheticScope, ref HashSet<(FastWritePlan Plan, bool UnderSyntheticScope)>? visited)
        {
            if (underSyntheticScope)
            {
                if ((ep.HasPrefix && string.Equals(ep.PropPrefix, "d2p1", StringComparison.Ordinal)) ||
                    (ep.ItemHasPrefix && string.Equals(ep.ItemPrefix, "d2p1", StringComparison.Ordinal)))
                {
                    return true;
                }
                if (ep.Kind is not (FastPropKind.ScalarElement or FastPropKind.NestedElement or FastPropKind.ChoiceElement or FastPropKind.ChoiceCollection) &&
                    (ep.NamespaceUri.Length != 0 || ep.ItemNamespace.Length != 0))
                {
                    return true;
                }
            }
            if (ep.ChildPlan is { } cp && Walk(cp, underSyntheticScope, ref visited))
                return true;
            for (FastWriteProp? cur = ep.ValueProp; cur is not null; cur = cur.ValueProp)
            {
                if (WalkProp(cur, underSyntheticScope, ref visited))
                    return true;
            }
            if (ep.ChoiceInfo is { } choice)
            {
                FastWriteChoiceBranch[] branches = choice.Branches;
                for (int b = 0; b < branches.Length; b++)
                {
                    if (WalkProp(branches[b].ElementProp, underSyntheticScope, ref visited))
                        return true;
                }
            }
            if (ep.ArrayItemLevel is { } level)
            {
                if (WalkArrayItemLevel(level, underSyntheticScope, ref visited))
                    return true;
            }
            return false;
        }

        static bool WalkArrayItemLevel(FastWriteArrayItemLevel level, bool underSyntheticScope, ref HashSet<(FastWritePlan Plan, bool UnderSyntheticScope)>? visited)
        {
            FastWriteArrayItemBranch[] branches = level.Branches;
            for (int b = 0; b < branches.Length; b++)
            {
                if (WalkProp(branches[b].ElementProp, underSyntheticScope, ref visited))
                    return true;
            }
            return false;
        }
    }

    internal static bool HasPolymorphicDeclinableCollisionRisk(FastWriteProp rootProp)
    {
        if (rootProp.ChildPlan is { } cp && HasPolymorphicDeclinableCollisionRisk(cp))
            return true;
        for (FastWriteProp? cur = rootProp.ValueProp; cur is not null; cur = cur.ValueProp)
        {
            if (cur.ChildPlan is { } vcp && HasPolymorphicDeclinableCollisionRisk(vcp))
                return true;
        }
        return false;
    }

    private static void ResolvePolymorphicWriteTarget(
        FastPolymorphicWriteTable table,
        object value,
        bool isRoot,
        out FastWritePlan selectedPlan,
        out FastPolymorphicWriteEntry? derivedEntry)
    {
        Type runtimeType = value.GetType();
        if (runtimeType == table.BaseType && table.BasePlan is { } basePlan)
        {
            selectedPlan = basePlan;
            derivedEntry = null;
            return;
        }
        derivedEntry = table.FindDerived(runtimeType) ?? throw new NotSupportedException(isRoot ? "Runtime root type is not explicitly registered." : "Runtime type is not explicitly registered.");
        selectedPlan = derivedEntry.DerivedPlan;
    }

    private static void WritePolymorphicElementToBuffer(
        FastWritePlan polyPlan,
        object value,
        byte[] openPrefix,
        byte[] hoistedNsPrefix,
        byte[] nsDecl,
        byte[] closeTag,
        string elemNs,
        string elemDefaultNs,
        bool includeNsDecl,
        bool isRoot,
        int depth,
        XmlSerializerOptions? options,
        bool indented,
        bool ignoreNull,
        bool ignoreDefault,
        ref FastUtf8Buffer sb,
        ref QNameWriteScope scope)
    {
        if (options is not null && depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        FastPolymorphicWriteTable table = polyPlan.PolymorphicTable!;
        ResolvePolymorphicWriteTarget(table, value, isRoot, out FastWritePlan selectedPlan, out FastPolymorphicWriteEntry? entry);

        int savedSyn = scope.SyntheticCount;
        bool savedXsi = scope.XsiInScope;
        int savedHistory = scope.HistoryCount;
        if (!isRoot)
            scope.HistoryCount++;

        try
        {
            int attrSynIdx = 0;
            bool emitDeferredXsi = false;
            string? deferredDiscPrefix = null;

            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0)
                sb.WriteBytes(hoistedNsPrefix);

            if (entry is not null)
            {
                WritePolymorphicDiscriminatorAttrs(
                    table, entry, elemNs, elemDefaultNs, isRoot, ref sb, ref scope,
                    out emitDeferredXsi, out deferredDiscPrefix);
            }

            bool respectNullable = options is not null && options.RespectNullableAnnotations;
            if (selectedPlan.HasAttributes)
            {
                WriteAttributes(selectedPlan, value, ref sb, elemDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
                if (scope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            }

            if (selectedPlan.TextProp is { } tp)
            {
                if (ReflectionFastCommon.IsQualifiedNameScalar(tp.Scalar))
                {
                    if (WriteQualifiedNameTextPropWithDeferredDeclsOrSelfClose(
                            tp, value, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8,
                            nsDecl, includeNsDecl, elemDefaultNs, ref sb, respectNullable, ref scope, ref attrSynIdx))
                    {
                        sb.WriteBytes(closeTag);
                    }
                    return;
                }
                WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);
                if (WriteTextPropOrSelfClose(tp, value, ref sb, respectNullable))
                    sb.WriteBytes(closeTag);
                return;
            }

            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);

            if (selectedPlan.Elements.Length == 0)
            {
                sb.Write(" />"u8);
                return;
            }

            int tagEnd = sb.Length;
            sb.WriteByte((byte)'>');
            WriteBodyDispatch(selectedPlan, value, ref sb, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, ref scope);
            if (scope.DeclinedCollision || sb.Declined) { sb.Declined = true; return; }
            if (sb.Length > tagEnd + 1) sb.WriteBytes(closeTag);
            else { sb.Length = tagEnd; sb.Write(" />"u8); }
        }
        finally
        {
            scope.RestoreSyntheticCount(savedSyn);
            scope.XsiInScope = savedXsi;
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WritePolymorphicDiscriminatorAttrs(
        FastPolymorphicWriteTable table,
        FastPolymorphicWriteEntry entry,
        string elemNs,
        string elemDefaultNs,
        bool isRoot,
        ref FastUtf8Buffer sb,
        ref QNameWriteScope scope,
        out bool emitDeferredXsi,
        out string? deferredDiscPrefix)
    {
        emitDeferredXsi = false;
        deferredDiscPrefix = null;

        if (table.Mode == FastDiscriminatorMode.XsiType)
        {
            string? valuePrefix = null;
            if (entry.DerivedNamespace.Length != 0)
            {
                string? existingPrefix = scope.TryLookupPrefix(entry.DerivedNamespace, elemDefaultNs);
                if (existingPrefix is not null)
                {
                    if (existingPrefix.Length != 0)
                        valuePrefix = existingPrefix;
                }
                else if (!string.Equals(entry.DerivedNamespace, elemNs, StringComparison.Ordinal))
                {
                    string allocated = scope.AllocateD2PPrefix(isRoot);
                    sb.Write(" xmlns:"u8);
                    sb.WriteUtf8Name(allocated);
                    sb.Write("=\""u8);
                    sb.WriteBytes(entry.DerivedNamespaceEscapedUtf8);
                    sb.WriteByte((byte)'"');
                    scope.PushSyntheticBinding(allocated, entry.DerivedNamespace);
                    valuePrefix = allocated;
                }
            }

            sb.WriteBytes(s_xsiTypeAttrPrefix);
            if (valuePrefix is not null)
            {
                sb.WriteUtf8Name(valuePrefix);
                sb.WriteByte((byte)':');
            }
            sb.WriteBytes(entry.TokenUtf8);
            sb.WriteByte((byte)'"');

            if (!scope.XsiInScope)
            {
                emitDeferredXsi = true;
                scope.XsiInScope = true;
                scope.HistoryCount++;
            }
            return;
        }

        // Custom or default root-only ({urn:system-text-xml:polymorphism:v1}type)
        if (table.DiscriminatorNamespace.Length == 0)
        {
            sb.WriteByte((byte)' ');
            sb.WriteBytes(table.DiscriminatorLocalUtf8);
            sb.Write("=\""u8);
            sb.WriteBytes(entry.TokenUtf8);
            sb.WriteByte((byte)'"');
            return;
        }

        string? discPrefix = scope.TryLookupNonEmptyPrefix(table.DiscriminatorNamespace);
        if (discPrefix is null)
        {
            discPrefix = scope.AllocateNativePrefix();
            scope.PushSyntheticBinding(discPrefix, table.DiscriminatorNamespace);
            deferredDiscPrefix = discPrefix;
        }

        sb.WriteByte((byte)' ');
        sb.WriteUtf8Name(discPrefix);
        sb.WriteByte((byte)':');
        sb.WriteBytes(table.DiscriminatorLocalUtf8);
        sb.Write("=\""u8);
        sb.WriteBytes(entry.TokenUtf8);
        sb.WriteByte((byte)'"');
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDeferredPolymorphicDecls(
        ref FastUtf8Buffer sb,
        bool emitDeferredXsi,
        string? deferredDiscPrefix,
        byte[] discNsEscapedUtf8,
        byte[] nsDecl,
        bool includeNsDecl)
    {
        if (emitDeferredXsi)
            sb.WriteBytes(s_xmlnsXsiDecl);
        if (deferredDiscPrefix is not null)
        {
            sb.Write(" xmlns:"u8);
            sb.WriteUtf8Name(deferredDiscPrefix);
            sb.Write("=\""u8);
            sb.WriteBytes(discNsEscapedUtf8);
            sb.WriteByte((byte)'"');
        }
        if (includeNsDecl)
            sb.WriteBytes(nsDecl);
    }

    private static bool WriteQualifiedNameTextPropWithDeferredDeclsOrSelfClose(
        FastWriteAttr tp,
        object instance,
        bool emitDeferredXsi,
        string? deferredDiscPrefix,
        byte[] discNsEscapedUtf8,
        byte[] nsDecl,
        bool includeNsDecl,
        string elemDefaultNs,
        ref FastUtf8Buffer sb,
        bool respectNullable,
        ref QNameWriteScope scope,
        ref int attrSynIdx)
    {
        object? val = tp.Getter(instance);
        if (tp.IgnoreMode == FastMemberIgnoreMode.AlwaysOmit)
        {
            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, discNsEscapedUtf8, nsDecl, includeNsDecl);
            sb.Write(" />"u8);
            return false;
        }
        if (val is null)
        {
            if (respectNullable && !tp.IsGetNullable)
                ThrowHelper.ThrowXmlProcessingException($"Member '{tp.Name}' does not allow a null getter result.");
            XmlThrowHelper.ThrowNullTextMember(tp.Name);
        }
        if (!tp.IsPureDirect && !tp.ActualType.IsInstanceOfType(val))
            ThrowHelper.ThrowValueNotAssignable(tp.PropertyType);

        UnpackQualifiedName(val, out string localName, out string ns, out bool isEmpty);
        if (isEmpty)
        {
            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, discNsEscapedUtf8, nsDecl, includeNsDecl);
            sb.WriteByte((byte)'>');
            return true;
        }

        FastUtf8Buffer.ValidateQualifiedNameForWrite(localName, ns, scope.Edition);
        string? pfx = scope.TryLookupPrefix(ns, elemDefaultNs);
        if (pfx is null)
        {
            pfx = scope.AllocateSyntheticPrefix(ref attrSynIdx);
            sb.Write(" xmlns:"u8);
            sb.WriteUtf8Name(pfx);
            sb.Write("=\""u8);
            FastXmlEscape.WriteAttribute(ref sb, ns);
            sb.WriteByte((byte)'"');
            scope.PushSyntheticBinding(pfx, ns);
        }
        WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, discNsEscapedUtf8, nsDecl, includeNsDecl);
        sb.WriteByte((byte)'>');
        if (pfx.Length != 0)
        {
            sb.WriteUtf8Name(pfx);
            sb.WriteByte((byte)':');
        }
        sb.WriteUtf8Name(localName);
        return true;
    }

    // -------------------------------------------------------------------------
    // Dynamic Prefix & Nil Helpers (for cross-namespace derived d2p1 & xsi-in-scope)
    // -------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteNilTagScoped(ref FastUtf8Buffer sb, FastWriteProp p, bool sameNs, ref QNameWriteScope scope)
    {
        if (scope.HasSyntheticBindings && p.HasPrefix && scope.IsPrefixShadowed(p.PropPrefix, p.NamespaceUri))
        {
            scope.DeclinedCollision = true;
            sb.Declined = true;
            return;
        }
        if (scope.HasSyntheticBindings && !p.HasPrefix && p.NamespaceUri.Length != 0 &&
            scope.TryLookupNonEmptyPrefix(p.NamespaceUri) is { } dynPfx)
        {
            sb.WriteByte((byte)'<');
            sb.WriteUtf8Name(dynPfx);
            sb.WriteByte((byte)':');
            sb.WriteUtf8Name(p.Name);
            sb.WriteBytes(s_xsiNilAttr);
            if (!p.XsiPrebound && !scope.XsiInScope)
                sb.WriteBytes(s_xmlnsXsiDecl);
            sb.Write(" />"u8);
            return;
        }
        if (p.XsiPrebound || !scope.XsiInScope)
        {
            sb.WriteBytes(sameNs ? p.NilTag : p.NilWithNsTag);
            return;
        }
        sb.WriteBytes(p.OpenPrefix);
        sb.WriteBytes(s_xsiNilAttr);
        if (!sameNs) sb.WriteBytes(p.NsDecl);
        sb.Write(" />"u8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteItemNilTagScoped(ref FastUtf8Buffer sb, FastWriteProp p, bool itemSameNs, ref QNameWriteScope scope)
    {
        if (scope.HasSyntheticBindings && p.ItemHasPrefix && scope.IsPrefixShadowed(p.ItemPrefix, p.ItemNamespace))
        {
            scope.DeclinedCollision = true;
            sb.Declined = true;
            return;
        }
        if (scope.HasSyntheticBindings && !p.ItemHasPrefix && p.ItemNamespace.Length != 0 &&
            scope.TryLookupNonEmptyPrefix(p.ItemNamespace) is { } dynPfx)
        {
            sb.WriteByte((byte)'<');
            sb.WriteUtf8Name(dynPfx);
            sb.WriteByte((byte)':');
            sb.WriteUtf8Name(p.ItemName);
            sb.WriteBytes(s_xsiNilAttr);
            if (!p.XsiPrebound && !scope.XsiInScope)
                sb.WriteBytes(s_xmlnsXsiDecl);
            sb.Write(" />"u8);
            return;
        }
        if (p.XsiPrebound || !scope.XsiInScope)
        {
            sb.WriteBytes(itemSameNs ? p.ItemNilTag : p.ItemNilWithNsTag);
            return;
        }
        sb.WriteBytes(p.ItemOpenPrefix);
        sb.WriteBytes(s_xsiNilAttr);
        if (!itemSameNs) sb.WriteBytes(p.ItemNsDecl);
        sb.Write(" />"u8);
    }

    private static void WriteDynamicPrefixedScalarElement(
        FastWriteProp p, string dynPfx, object member, ref FastUtf8Buffer sb, ref QNameWriteScope scope,
        string parentNs, int depth, XmlSerializerOptions? options, bool indented)
    {
        byte[] openPrefix = Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name);
        byte[] closeTag = Encoding.UTF8.GetBytes("</" + dynPfx + ":" + p.Name + ">");
        if (ReflectionFastCommon.IsQualifiedNameScalar(p.Scalar))
        {
            byte[] emptyTag = Encoding.UTF8.GetBytes("<" + dynPfx + ":" + p.Name + " />");
            WriteQualifiedNameElementToBuffer(
                ref sb, member, openPrefix, [], closeTag, emptyTag, emptyTag, sameNs: true, parentNs, ref scope);
            return;
        }
        if (p.Scalar == FastScalarKind.DataContractDateTimeOffset)
        {
            sb.WriteBytes(openPrefix);
            sb.WriteByte((byte)'>');
            DataContractFastHelper.WriteDataContractDateTimeOffset(ref sb, (DateTimeOffset)member, parentNs, indented, options, depth);
            sb.WriteBytes(closeTag);
            return;
        }
        if (!ReflectionFastCommon.IsVariableLengthScalar(p.Scalar))
        {
            sb.WriteBytes(openPrefix);
            sb.WriteByte((byte)'>');
            WriteScalarValue(p.Scalar, member, ref sb);
            sb.WriteBytes(closeTag);
            return;
        }
        sb.WriteBytes(openPrefix);
        int tagEnd = sb.Length;
        sb.WriteByte((byte)'>');
        int bodyPos = sb.Length;
        WriteScalarValue(p.Scalar, member, ref sb);
        if (sb.Length > bodyPos)
        {
            sb.WriteBytes(closeTag);
        }
        else
        {
            sb.Length = tagEnd;
            sb.Write(" />"u8);
        }
    }

    // -------------------------------------------------------------------------
    // CoreXmlWriter Polymorphic Support
    // -------------------------------------------------------------------------

    private static void WritePolymorphicToCoreWriter(
        FastWritePlan polyPlan, string elemName, string elemNs, object value,
        CoreXmlWriter writer, int depth, XmlSerializerOptions? options,
        bool ignoreNull, bool ignoreDefault, bool legacyIgnoreNull,
        ref List<object>? activeCycles)
    {
        if (options is not null && depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        FastPolymorphicWriteTable table = polyPlan.PolymorphicTable!;
        ResolvePolymorphicWriteTarget(table, value, isRoot: depth == 0, out FastWritePlan selectedPlan, out FastPolymorphicWriteEntry? entry);

        bool trackCycle = (polyPlan.IsCyclicGraph || selectedPlan.IsCyclicGraph) && !selectedPlan.Type.IsValueType && selectedPlan.HasNonScalarMembers;
        if (trackCycle)
        {
            if (activeCycles is not null)
            {
                for (int i = 0; i < activeCycles.Count; i++)
                {
                    if (ReferenceEquals(activeCycles[i], value))
                        ThrowHelper.ThrowXmlProcessingException("A reference cycle was detected.");
                }
            }
            (activeCycles ??= []).Add(value);
        }

        try
        {
            writer.WriteStartElement(elemName, elemNs);
            if (entry is not null)
                WritePolymorphicDiscriminatorToCoreWriter(writer, table, entry, elemNs, isRoot: depth == 0, options?.FrozenNamespaces);

            bool indented = options is { WriteIndented: true };
            bool canUseCompiled = !indented && !polyPlan.IsCyclicGraph && !selectedPlan.IsCyclicGraph &&
                (options is null || (!options.RespectNullableAnnotations && options.XmlEdition == Xml10Edition.Fifth)) &&
                !selectedPlan.HasDefaultValues && !selectedPlan.HasLeafConverters &&
                (!legacyIgnoreNull || selectedPlan.AllAutoProperties);
            if (canUseCompiled)
            {
                CompiledCoreBodyWriter? compiled = selectedPlan.CompiledCoreWriter;
                if (compiled is null &&
                    Volatile.Read(ref selectedPlan.CoreWriterCompilationState) != CompilationCompleted &&
                    RuntimeFeature.IsDynamicCodeSupported &&
                    Interlocked.Increment(ref selectedPlan.CoreWriterHitCount) >= 2)
                {
                    compiled = TryEnsureCompiledCoreWriter(selectedPlan);
                }
                if (compiled is not null)
                {
                    compiled(selectedPlan, value, writer, ignoreNull, ignoreDefault);
                    writer.WriteEndElement();
                    return;
                }
            }

            bool wroteChild = WriteBodyToCoreWriterInterpreted(selectedPlan, value, writer, depth, options, ignoreNull, ignoreDefault, legacyIgnoreNull, ref activeCycles);
            if (indented && wroteChild)
                XmlSerializer.WriteLayoutForSlot(writer, depth, options!);
            writer.WriteEndElement();
        }
        finally
        {
            if (trackCycle)
                activeCycles!.RemoveAt(activeCycles.Count - 1);
        }
    }

    private static void WritePolymorphicDiscriminatorToCoreWriter(
        CoreXmlWriter writer,
        FastPolymorphicWriteTable table,
        FastPolymorphicWriteEntry entry,
        string elemNs,
        bool isRoot,
        XmlSerializerNamespaces? optionsNs)
    {
        if (table.Mode != FastDiscriminatorMode.XsiType)
        {
            writer.WriteAttributeString(table.DiscriminatorLocal, table.DiscriminatorNamespace, entry.Token);
            return;
        }

        if (entry.DerivedNamespace.Length != 0)
        {
            string? prefix = writer.LookupPrefix(entry.DerivedNamespace);
            if (prefix is not null)
            {
                if (prefix.Length == 0)
                    writer.WriteAttributeString("xsi", "type", XsiNamespace, entry.Token);
                else
                    writer.WriteAttributeString("xsi", "type", XsiNamespace, string.Concat(prefix, ":", entry.Token));
                return;
            }
            if (!string.Equals(entry.DerivedNamespace, elemNs, StringComparison.Ordinal))
            {
                string allocated = "d2p1";
                if (isRoot && optionsNs is not null)
                {
                    for (int i = 1; ; i++)
                    {
                        string candidate = i == 1 ? "d2p1" : string.Create(CultureInfo.InvariantCulture, $"d2p{i}");
                        if (!optionsNs.TryGetNamespace(candidate, out _))
                        {
                            allocated = candidate;
                            break;
                        }
                    }
                }
                writer.WriteAttributeString("xmlns", allocated, ReflectionFastCommon.XmlnsNamespace, entry.DerivedNamespace);
                writer.WriteAttributeString("xsi", "type", XsiNamespace, string.Concat(allocated, ":", entry.Token));
                return;
            }
        }
        writer.WriteAttributeString("xsi", "type", XsiNamespace, entry.Token);
    }

    // -------------------------------------------------------------------------
    // Chunked Streaming Async Polymorphic Support
    // -------------------------------------------------------------------------

    private static async ValueTask WritePolymorphicStreamingRootAsync(
        FastWritePlan polyPlan, object value, XmlSerializerOptions options,
        XmlSerializer.StreamingBufferSink sink, CancellationToken cancellationToken)
    {
        bool ignoreNull = options.IgnoreNullValues || options.DefaultIgnoreCondition != XmlIgnoreCondition.Never;
        bool ignoreDefault = options.DefaultIgnoreCondition == XmlIgnoreCondition.WhenWritingDefault;
        bool indented = options.WriteIndented;

        using var stage = new StreamingStage(sink, options.DefaultBufferSize);
        var scope = new QNameWriteScope(
            polyPlan.ActiveRootPrefixes,
            options.XmlEdition,
            xsiInScope: polyPlan.XsiPrebound,
            historyCount: polyPlan.ActiveRootPrefixes?.History.Length ?? 1);

        await WritePolymorphicElementStreamingAsync(
            stage, polyPlan, value,
            openPrefix: polyPlan.RootOpenPrefix,
            hoistedNsPrefix: polyPlan.RootHoistedNsPrefix,
            nsDecl: polyPlan.RootNsSuffix,
            closeTag: polyPlan.RootCloseTag,
            elemNs: polyPlan.RootNamespace,
            elemDefaultNs: polyPlan.BodyDefaultNamespace,
            includeNsDecl: polyPlan.RootNsSuffix.Length != 0,
            isRoot: true,
            depth: 0,
            options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);

        if (stage.Sink.IsCompleted) return;
        cancellationToken.ThrowIfCancellationRequested();
        await stage.FlushFinalAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async ValueTask WritePolymorphicElementStreamingAsync(
        StreamingStage stage, FastWritePlan polyPlan, object value,
        byte[] openPrefix, byte[] hoistedNsPrefix, byte[] nsDecl, byte[] closeTag,
        string elemNs, string elemDefaultNs, bool includeNsDecl, bool isRoot,
        int depth, XmlSerializerOptions options, bool indented, bool ignoreNull, bool ignoreDefault,
        QNameWriteScope scope, CancellationToken cancellationToken)
    {
        if (depth >= options.MaxDepth)
            ThrowHelper.ThrowXmlProcessingException(string.Create(CultureInfo.InvariantCulture, $"XML depth exceeds the limit of {options.MaxDepth}."));

        FastPolymorphicWriteTable table = polyPlan.PolymorphicTable!;
        ResolvePolymorphicWriteTarget(table, value, isRoot, out FastWritePlan selectedPlan, out FastPolymorphicWriteEntry? entry);

        int savedSyn = scope.SyntheticCount;
        bool savedXsi = scope.XsiInScope;
        int savedHistory = scope.HistoryCount;
        if (!isRoot)
            scope.HistoryCount++;

        try
        {
            WritePolymorphicStartTagToStage(
                stage, table, entry, selectedPlan, value,
                openPrefix, hoistedNsPrefix, nsDecl, includeNsDecl, elemNs, elemDefaultNs, isRoot,
                ignoreDefault, options.RespectNullableAnnotations, ref scope);

            bool wrote = await WriteBodyStreamingAsync(
                stage, selectedPlan, value, elemDefaultNs, depth, options, indented, ignoreNull, ignoreDefault, scope, cancellationToken).ConfigureAwait(false);
            if (stage.Sink.IsCompleted) return;
            cancellationToken.ThrowIfCancellationRequested();

            if (wrote)
            {
                if (indented) WriteLayoutToStage(stage, options, depth);
                stage.WriteBytes(closeTag);
            }
            else
            {
                stage.WriteSpan(" />"u8);
            }
        }
        finally
        {
            scope.RestoreSyntheticCount(savedSyn);
            scope.XsiInScope = savedXsi;
            scope.HistoryCount = savedHistory;
        }
    }

    private static void WritePolymorphicStartTagToStage(
        StreamingStage stage,
        FastPolymorphicWriteTable table,
        FastPolymorphicWriteEntry? entry,
        FastWritePlan selectedPlan,
        object value,
        byte[] openPrefix,
        byte[] hoistedNsPrefix,
        byte[] nsDecl,
        bool includeNsDecl,
        string elemNs,
        string elemDefaultNs,
        bool isRoot,
        bool ignoreDefault,
        bool respectNullable,
        ref QNameWriteScope scope)
    {
        var sb = new FastUtf8Buffer(stage.RemainingSpan);
        try
        {
            int attrSynIdx = 0;
            bool emitDeferredXsi = false;
            string? deferredDiscPrefix = null;
            sb.WriteBytes(openPrefix);
            if (hoistedNsPrefix.Length != 0)
                sb.WriteBytes(hoistedNsPrefix);
            if (entry is not null)
            {
                WritePolymorphicDiscriminatorAttrs(
                    table, entry, elemNs, elemDefaultNs, isRoot, ref sb, ref scope,
                    out emitDeferredXsi, out deferredDiscPrefix);
            }
            if (selectedPlan.HasAttributes)
                WriteAttributes(selectedPlan, value, ref sb, elemDefaultNs, ignoreDefault, respectNullable, ref scope, ref attrSynIdx);
            WriteDeferredPolymorphicDecls(ref sb, emitDeferredXsi, deferredDiscPrefix, table.DiscriminatorNamespaceEscapedUtf8, nsDecl, includeNsDecl);
            stage.CommitFrom(ref sb);
        }
        finally
        {
            sb.Dispose();
        }
    }

    // -------------------------------------------------------------------------
    // Budget Estimation for Polymorphic Values (Fail-Closed Without Touching Getters)
    // -------------------------------------------------------------------------

    private static bool EstimatePolymorphicWithinBudget(FastWritePlan polyPlan, object instance, ref int remaining, int budgetDepth)
    {
        if (budgetDepth > 64)
            return false;
        FastPolymorphicWriteTable table = polyPlan.PolymorphicTable!;
        Type rt = instance.GetType();
        FastWritePlan? targetPlan;
        int discOverhead = 0;
        if (rt == table.BaseType && table.BasePlan is { } basePlan)
        {
            targetPlan = basePlan;
        }
        else
        {
            FastPolymorphicWriteEntry? entry = table.FindDerived(rt);
            if (entry is null)
                return false; // Unregistered subtype -> fail-closed without evaluating getters!
            targetPlan = entry.DerivedPlan;
            discOverhead = 128 +
                entry.TokenUtf8.Length +
                entry.DerivedNamespaceEscapedUtf8.Length +
                table.DiscriminatorLocalUtf8.Length +
                table.DiscriminatorNamespaceEscapedUtf8.Length;
        }
        if (discOverhead > remaining)
            return false;
        remaining -= discOverhead;
        return EstimateWithinBudget(targetPlan, instance, ref remaining, budgetDepth + 1);
    }
}
