using System.Globalization;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool CanEmitTrySerializeCoreWriter(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeCoreWriter", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("CoreXml.Internal.CoreXmlFastHelper") is null)
                return false;
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var writer = core.GetType("CoreXml.CoreXmlWriter");
            if (ctx is not INamedTypeSymbol ctxType || writer is null) return false;
            return ctxType.GetMembers("TrySerialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[2].Type, writer));
        });

    private static void EmitCoreWriterSerializer(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        List<ITypeSymbol> fastWriteRoots,
        Dictionary<ITypeSymbol, int> rootRequests,
        HashSet<INamedTypeSymbol> modelsWithNonNullableImmutableArray,
        LeafConverterRegistry leafConverters,
        bool canUsePropItem,
        bool canDictKeyPolicy,
        string editionCheck,
        string writeInteropCheck,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
        HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
        Dictionary<INamedTypeSymbol, string[]>? polyAttrConflicts = null,
        Dictionary<INamedTypeSymbol, int>? modelIndexMap = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null,
        HashSet<INamedTypeSymbol>? unionCiCollisionWriteModels = null,
        HashSet<INamedTypeSymbol>? choiceOrArrayColModels = null)
    {
        if (!CoreAssemblyCache.Get(coreAssembly).CanEmitCoreLeafConverterBridge)
        {
            var leafWriteModels = ComputeModelsWithLeafConverters(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: activePolyWritePlans, unionPlans: activeUnionWritePlans);
            if (leafWriteModels.Count > 0)
            {
                writeModels = [.. writeModels.Where(m => !leafWriteModels.Contains(m))];
                var filteredSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
                fastWriteRoots = [.. fastWriteRoots.Where(rt =>
                {
                    var leaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, rt, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol itemNamed &&
                            leafWriteModels.Contains(itemNamed) && !filteredSet.Contains(itemNamed))
                            return false;
                    }
                    return true;
                })];
                if (writeModels.Count == 0 && fastWriteRoots.Count == 0)
                    return;
            }
        }
        var corePolyPlans = FilterActivePolyPlans(activePolyWritePlans, writeModels);
        var coreUnionPlans = FilterActiveUnionPlans(coreAssembly, module, activeUnionWritePlans, writeModels);
        bool hasPolyWrite = corePolyPlans.Count > 0;
        bool hasUnionWrite = coreUnionPlans.Count > 0;
        bool hasChoiceOrArrayCol = choiceOrArrayColModels is { Count: > 0 };
        var coreCyclic = cyclicWriteModels ?? [with(SymbolEqualityComparer.Default)];
        var corePolyAttrConflicts = polyAttrConflicts ?? [with(SymbolEqualityComparer.Default)];
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var qNameWriteModels = ComputeModelsUsingAnyQName(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: corePolyPlans, unionPlans: coreUnionPlans);
        bool anyQNameRoot = fastWriteRoots.Exists(rt => RootUsesAnyQName(coreAssembly, module, rt, qNameWriteModels));
        var coreWriteEnums = CollectFastEnums(coreAssembly, module, writeModels, contextType, fastWriteRoots, coreUnionPlans);
        var dictCoreWritePlans = DictCoreWritePlanTable.Build(coreAssembly, module, writeModels, fastWriteRoots, qNameWriteModels, contextPreserveInitOnly, contextPropertyNamingPolicy, coreCyclic, coreUnionPlans);
        var arrayItemCoreWritePlans = ArrayItemPlanTable.Build(coreAssembly, module, writeModels, isRead: false, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, qNameModels: qNameWriteModels, cyclicWriteModels: coreCyclic);
        EmitCoreWriteEnumHelpers(w, coreWriteEnums);
        EmitCoreWriteScalarFormatHelpers(w, coreAssembly, module, writeModels, fastWriteRoots, coreUnionPlans);
        if (qNameWriteModels.Count > 0 || anyQNameRoot)
            EmitCoreWriteQNameHelpers(w);
        if (hasPolyWrite || hasUnionWrite || hasChoiceOrArrayCol || coreCyclic.Count > 0)
            EmitCoreWritePolyHelpers(w);
        if (arrayItemCoreWritePlans.Levels.Count > 0)
            EmitArrayItemCoreWriteHelpers(w, arrayItemCoreWritePlans, coreAssembly, module, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType);
        foreach (var m in writeModels)
        {
            if (coreUnionPlans.TryGetValue(m, out var up))
            {
                EmitUnionCoreWriteMethod(w, m, up, coreAssembly, module, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                continue;
            }
            if (!IsAbstractOrInterface(m))
            {
                int mIdx = modelIndexMap is not null && modelIndexMap.TryGetValue(m, out int foundIdx) ? foundIdx : 0;
                EmitCoreWriteModelMethod(w, coreAssembly, module, m, mIdx, writeSet, qNameWriteModels, leafConverters, dictCoreWritePlans, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, corePolyPlans, coreCyclic, arrayItemCoreWritePlans, coreUnionPlans, choiceOrArrayColModels);
            }
            if (corePolyPlans.TryGetValue(m, out var pp))
                EmitCoreWritePolyMethod(w, m, pp, coreAssembly, qNameWriteModels, coreCyclic);
        }
        dictCoreWritePlans.EmitHelpers(w, coreAssembly, module, writeSet, qNameWriteModels, canDictKeyPolicy, contextType, corePolyPlans, coreCyclic, coreUnionPlans);

        bool canTypedFastPath = CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface;
        string coreExtraDiscGuard = (!hasPolyWrite && !hasUnionWrite && !writeInteropCheck.Contains("Options.UseXsiTypeDiscriminator", StringComparison.Ordinal) && ((activePolyWritePlans is { Count: > 0 }) || (activeUnionWritePlans is { Count: > 0 })))
            ? "Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null || "
            : "";
        string coreGuardExpr =
            editionCheck + writeInteropCheck + coreExtraDiscGuard +
            (CanEmitXopResolverOptionGuard(coreAssembly) ? "writer.XopResolver is not null || " : "") +
            "Options.WriteIndented || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || " +
            (canDictKeyPolicy ? "" : "Options.DictionaryKeyPolicy is not null || ") +
            "Options.MaxDepth != 64";

        if (canTypedFastPath)
        {
            foreach (var m in writeModels)
            {
                if (m.TypeKind != TypeKind.Struct) continue;
                var full = FormatTypeNoTupleNames(m);
                var simple = FastMethodName(m);
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                bool usesQName = qNameWriteModels.Contains(m);
                bool isCyclic = coreCyclic.Contains(m);
                bool isUnion = coreUnionPlans.ContainsKey(m);
                bool needsCycleGuard = isCyclic || (choiceOrArrayColModels is not null && choiceOrArrayColModels.Contains(m));
                bool hasUnionCi = unionCiCollisionWriteModels is not null && unionCiCollisionWriteModels.Contains(m);
                using (w.Method($"private bool __TrySerializeCoreWriter_{simple}(in {full} __v, global::CoreXml.CoreXmlWriter writer)"))
                {
                    w.WriteIf(coreGuardExpr, "return false;");
                    if (needsCycleGuard)
                        w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                    if (hasUnionCi)
                        w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                    if (corePolyAttrConflicts.TryGetValue(m, out var sConf))
                        EmitPolyAttrConflictCheck(w, sConf, "return false;");
                    if (usesQName)
                        w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                    w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                    w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
                    if (modelsWithNonNullableImmutableArray.Contains(m))
                        w.WriteLine("if (__ignoreDefault) return false;");
                    if (isCyclic)
                        w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                    if (isUnion)
                    {
                        w.WriteLine($"__WriteCoreUnion_{simple}(writer, {Literal(rootName)}, {Literal(rootNs)}, in __v, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                    }
                    else
                    {
                        w.WriteCall("writer.WriteStartElement", Literal(rootName), Literal(rootNs));
                        if (HasNonReadOnlyStructGetter(coreAssembly, m))
                        {
                            w.WriteLine("var __vc = __v;");
                            w.WriteLine($"__WriteCore_{simple}(writer, ref __vc, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                        }
                        else
                        {
                            w.WriteLine($"__WriteCore_{simple}(writer, in __v, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                        }
                        w.WriteCall("writer.WriteEndElement");
                    }
                    w.WriteReturn("true");
                }

                if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                {
                    using (w.Method($"private bool __TrySerializeCoreWriterNull_{simple}(in {full}? __nv, global::CoreXml.CoreXmlWriter writer)"))
                    {
                        w.WriteIf(coreGuardExpr, "return false;");
                        if (needsCycleGuard)
                            w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                        if (hasUnionCi)
                            w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                        if (corePolyAttrConflicts.TryGetValue(m, out var snConf))
                            EmitPolyAttrConflictCheck(w, snConf, "return false;");
                        w.WriteLine($"if (!__nv.HasValue) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {Literal(rootName)}, {Literal(rootNs)}); return true; }}");
                        w.WriteLine("var __v = __nv.Value;");
                        w.WriteReturn($"__TrySerializeCoreWriter_{simple}(in __v, writer)");
                    }
                }
            }
        }

        using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::CoreXml.CoreXmlWriter writer)"))
        {
            w.WriteThrowIfNull("writer");
            w.WriteIf(coreGuardExpr, "return false;");
            w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
            w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");

            foreach (var m in writeModels)
            {
                var full = FormatTypeNoTupleNames(m);
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                bool usesQName = qNameWriteModels.Contains(m);
                bool isCyclic = coreCyclic.Contains(m);
                bool needsCycleGuard = isCyclic || (choiceOrArrayColModels is not null && choiceOrArrayColModels.Contains(m));
                bool hasUnionCi = unionCiCollisionWriteModels is not null && unionCiCollisionWriteModels.Contains(m);
                bool isStruct = m.TypeKind == TypeKind.Struct;
                string valArg = StructWriteParamMod(coreAssembly, m) + "__v";
                if (coreUnionPlans.ContainsKey(m))
                {
                    using (w.If($"type == typeof({full})"))
                    {
                        if (needsCycleGuard)
                            w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                        if (hasUnionCi)
                            w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                        if (corePolyAttrConflicts.TryGetValue(m, out var uConf))
                            EmitPolyAttrConflictCheck(w, uConf, "return false;");
                        if (usesQName)
                            w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        if (!isStruct)
                            w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {Literal(rootName)}, {Literal(rootNs)}); return true; }}");
                        w.WriteLine($"if (value is not {full} __v) return false;");
                        if (isCyclic)
                            w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                        w.WriteLine($"__WriteCoreUnion_{FastMethodName(m)}(writer, {Literal(rootName)}, {Literal(rootNs)}, {(isStruct ? "in __v" : "__v")}, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                        w.WriteReturn("true");
                    }
                    if (isStruct && !IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                    {
                        using (w.If($"type == typeof({full}?)"))
                        {
                            if (needsCycleGuard)
                                w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                            if (hasUnionCi)
                                w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                            if (corePolyAttrConflicts.TryGetValue(m, out var unConf))
                                EmitPolyAttrConflictCheck(w, unConf, "return false;");
                            if (usesQName)
                                w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                            if (modelsWithNonNullableImmutableArray.Contains(m))
                                w.WriteLine("if (__ignoreDefault) return false;");
                            w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {Literal(rootName)}, {Literal(rootNs)}); return true; }}");
                            w.WriteLine($"if (value is not {full} __v) return false;");
                            if (isCyclic)
                                w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                            w.WriteLine($"__WriteCoreUnion_{FastMethodName(m)}(writer, {Literal(rootName)}, {Literal(rootNs)}, in __v, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                            w.WriteReturn("true");
                        }
                    }
                    continue;
                }
                if (corePolyPlans.TryGetValue(m, out var rootPolyPlan))
                {
                    using (w.If($"type == typeof({full})"))
                    {
                        if (needsCycleGuard)
                            w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                        if (hasUnionCi)
                            w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                        if (corePolyAttrConflicts.TryGetValue(m, out var pConf))
                            EmitPolyAttrConflictCheck(w, pConf, "return false;");
                        if (usesQName)
                            w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {Literal(rootName)}, {Literal(rootNs)}); return true; }}");
                        w.WriteLine($"if (value is not {full} __v) return false;");
                        EmitPolyWriteAllowlistCheck(w, m, rootPolyPlan, "__v", "return false;");
                        if (isCyclic)
                            w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                        w.WriteLine($"__WriteCorePoly_{FastMethodName(m)}(writer, {Literal(rootName)}, {Literal(rootNs)}, __v, 0, __ignoreNull, __ignoreDefault, true{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                        w.WriteReturn("true");
                    }
                    continue;
                }
                using (w.If($"type == typeof({full})"))
                {
                    if (needsCycleGuard)
                        w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                    if (hasUnionCi)
                        w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                    if (corePolyAttrConflicts.TryGetValue(m, out var cConf))
                        EmitPolyAttrConflictCheck(w, cConf, "return false;");
                    if (usesQName)
                        w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                    if (modelsWithNonNullableImmutableArray.Contains(m))
                        w.WriteLine("if (__ignoreDefault) return false;");
                    if (isStruct)
                    {
                        w.WriteLine($"if (value is not {full} __v) return false;");
                    }
                    else
                    {
                        w.WriteLine($"var __v = value as {full};");
                        w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) return false;");
                    }
                    if (isCyclic)
                        w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                    w.WriteCall("writer.WriteStartElement", Literal(rootName), Literal(rootNs));
                    w.WriteLine($"__WriteCore_{FastMethodName(m)}(writer, {valArg}, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                    w.WriteCall("writer.WriteEndElement");
                    w.WriteReturn("true");
                }
                if (isStruct && !IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                {
                    using (w.If($"type == typeof({full}?)"))
                    {
                        if (needsCycleGuard)
                            w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                        if (hasUnionCi)
                            w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                        if (corePolyAttrConflicts.TryGetValue(m, out var csConf))
                            EmitPolyAttrConflictCheck(w, csConf, "return false;");
                        if (usesQName)
                            w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {Literal(rootName)}, {Literal(rootNs)}); return true; }}");
                        w.WriteLine($"if (value is not {full} __v) return false;");
                        if (isCyclic)
                            w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                        w.WriteCall("writer.WriteStartElement", Literal(rootName), Literal(rootNs));
                        w.WriteLine($"__WriteCore_{FastMethodName(m)}(writer, {valArg}, 0, __ignoreNull, __ignoreDefault{(isCyclic ? ", ref __activeCycles" : "")}{(usesQName ? ", 0" : "")});");
                        w.WriteCall("writer.WriteEndElement");
                        w.WriteReturn("true");
                    }
                }
            }

            foreach (var rootType in fastWriteRoots)
            {
                EmitCoreWriteRootDispatch(w, coreAssembly, module, rootType, writeSet, qNameWriteModels, modelsWithNonNullableImmutableArray, dictCoreWritePlans, contextType, corePolyPlans, coreCyclic, corePolyAttrConflicts, coreUnionPlans, unionCiCollisionWriteModels, choiceOrArrayColModels);
            }

            w.WriteReturn("false");
        }
    }

    private static void EmitCoreWriteQNameHelpers(SourceWriter w)
    {
        using (w.Method("private static void __ValidateCoreQNameWrite(string localName, string ns, global::CoreXml.Xml10Edition edition)"))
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
                    using (w.IndentScope())
                        w.WriteLine("throw new global::System.ArgumentException(\"Namespace URI contains an unpaired surrogate character.\", \"ns\");");
                }
                using (w.ElseIf("char.IsLowSurrogate(__c) || (__c < 0x20 && __c is not ('\\t' or '\\n' or '\\r')) || __c is '\\uFFFE' or '\\uFFFF'"))
                {
                    w.WriteLine("throw new global::System.ArgumentException(\"Namespace URI contains an invalid XML character.\", \"ns\");");
                }
            }
        }
        using (w.Method("private static void __EnsureCoreQNamePrefix(global::CoreXml.CoreXmlWriter w, string ns, ref int synIdx)"))
        {
            w.WriteLine("if (ns.Length == 0 || w.LookupPrefix(ns) is not null) return;");
            w.WriteLine("synIdx = checked(synIdx + 1);");
            w.WriteLine("w.WriteAttributeString(\"xmlns\", \"q\" + synIdx.ToString(global::System.Globalization.CultureInfo.InvariantCulture), \"http://www.w3.org/2000/xmlns/\", ns);");
        }
        using (w.Method("private void __WriteCoreQNameElem(global::CoreXml.CoreXmlWriter w, string elemName, string elemNs, string localName, string ns, bool isEmpty, int qBaseSyn)"))
        {
            w.WriteCall("w.WriteStartElement", "elemName", "elemNs");
            using (w.If("!isEmpty"))
            {
                w.WriteLine("__ValidateCoreQNameWrite(localName, ns, Options.XmlEdition);");
                w.WriteLine("int __qLeaf = qBaseSyn;");
                w.WriteLine("__EnsureCoreQNamePrefix(w, ns, ref __qLeaf);");
                w.WriteCall("w.WriteQualifiedName", "localName", "ns");
            }
            w.WriteCall("w.WriteEndElement");
        }
        using (w.Method("private void __WriteCoreQNameAttr(global::CoreXml.CoreXmlWriter w, string attrName, string localName, string ns, bool isEmpty, ref int synIdx)"))
        {
            w.WriteLine("if (isEmpty) { w.WriteAttributeString(null, attrName, string.Empty, string.Empty); return; }");
            w.WriteLine("__ValidateCoreQNameWrite(localName, ns, Options.XmlEdition);");
            w.WriteLine("__EnsureCoreQNamePrefix(w, ns, ref synIdx);");
            w.WriteCall("w.WriteStartAttribute", "null", "attrName", "string.Empty");
            w.WriteCall("w.WriteQualifiedName", "localName", "ns");
            w.WriteCall("w.WriteEndAttribute");
        }
        using (w.Method("private void __WriteCoreQNameText(global::CoreXml.CoreXmlWriter w, string localName, string ns, bool isEmpty, ref int synIdx)"))
        {
            w.WriteLine("if (isEmpty) { w.WriteString(string.Empty); return; }");
            w.WriteLine("__ValidateCoreQNameWrite(localName, ns, Options.XmlEdition);");
            w.WriteLine("__EnsureCoreQNamePrefix(w, ns, ref synIdx);");
            w.WriteCall("w.WriteQualifiedName", "localName", "ns");
        }
    }

    private static void EmitCoreWriteRootDispatch(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        HashSet<INamedTypeSymbol> modelsWithNonNullableImmutableArray,
        DictCoreWritePlanTable dictCoreWritePlans,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        HashSet<INamedTypeSymbol>? coreCyclic = null,
        Dictionary<INamedTypeSymbol, string[]>? polyAttrConflicts = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null,
        HashSet<INamedTypeSymbol>? unionCiCollisionWriteModels = null,
        HashSet<INamedTypeSymbol>? choiceOrArrayColModels = null)
    {
        string full = FormatTypeNoTupleNames(rootType);
        string rootName = GetRootScalarOrCollectionWireName(coreAssembly, rootType);
        string rootLit = Literal(rootName);
        bool canBeNull = rootType.IsReferenceType || IsNullableValueType(rootType);
        bool rootUsesQName = RootUsesAnyQName(coreAssembly, module, rootType, qNameWriteModels);
        bool rootIsCyclic = coreCyclic is not null && RootContainsCyclicModel(coreAssembly, module, rootType, coreCyclic);
        bool rootNeedsCycleGuard = rootIsCyclic || (choiceOrArrayColModels is not null && RootReferencesAnyModelIn(coreAssembly, module, rootType, choiceOrArrayColModels));
        bool rootHasUnionCi = unionCiCollisionWriteModels is not null && RootReferencesAnyModelIn(coreAssembly, module, rootType, unionCiCollisionWriteModels);
        var rootConflicts = polyAttrConflicts is not null ? CollectRootEntryPolyAttrConflicts(coreAssembly, module, rootType, polyAttrConflicts) : null;
        using (w.If($"type == typeof({full})"))
        {
            if (rootNeedsCycleGuard)
                w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
            if (rootHasUnionCi)
                w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
            if (rootConflicts is not null)
                EmitPolyAttrConflictCheck(w, rootConflicts, "return false;");
            if (rootUsesQName)
                w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");

            if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
            {
                var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                if (itemUnwrapped is INamedTypeSymbol itemModel && modelsWithNonNullableImmutableArray.Contains(itemModel))
                    w.WriteLine("if (__ignoreDefault) return false;");

                using (w.If("value is null"))
                {
                    if (canBeNull)
                    {
                        w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {rootLit}, string.Empty);");
                        w.WriteReturn("true");
                    }
                    else
                    {
                        w.WriteReturn("false");
                    }
                }

                var unwrappedCol = UnwrapNullable(coreAssembly, rootType);
                string colFull = unwrappedCol.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedNullableFormat);
                w.WriteLine($"if (value is not {colFull} __vc) return false;");
                if (colKind == FastCollectionKind.ImmutableArray)
                    w.WriteLine("if (__vc.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                if (rootIsCyclic)
                    w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                w.WriteCall("writer.WriteStartElement", rootLit, "string.Empty");

                SourceWriter.BlockScope loopScope = colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray
                    ? w.For("int __i = 0; __i < __vc.Length; __i++")
                    : colKind == FastCollectionKind.ExactList
                        ? w.For("int __i = 0; __i < __vc.Count; __i++")
                        : w.ForEach("var __it in __vc");
                using (loopScope)
                {
                    if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray or FastCollectionKind.ExactList)
                        w.WriteLine("var __it = __vc[__i];");
                    EmitCoreWriteCollectionItem(w, coreAssembly, itemType, "__it", "\"Item\"", "string.Empty", writeSet, qNameWriteModels, "r",
                        depthExpr: "1", writerVar: "writer", ignoreNullVar: "__ignoreNull", ignoreDefaultVar: "__ignoreDefault", qBaseSynExpr: "0", contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
                }
                w.WriteCall("writer.WriteEndElement");
                w.WriteReturn("true");
            }
            else if (dictCoreWritePlans.TryGet(rootType, out var rootDictPlan) && rootDictPlan is not null)
            {
                var rootLeaves = new List<ITypeSymbol>(1);
                CollectNestedFastLeafTypes(coreAssembly, module, rootType, rootLeaves);
                for (int li = 0; li < rootLeaves.Count; li++)
                {
                    if (UnwrapNullable(coreAssembly, rootLeaves[li]) is INamedTypeSymbol leafModel &&
                        modelsWithNonNullableImmutableArray.Contains(leafModel))
                    {
                        w.WriteLine("if (__ignoreDefault) return false;");
                        break;
                    }
                }
                using (w.If("value is null"))
                {
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {rootLit}, string.Empty);");
                    w.WriteReturn("true");
                }
                w.WriteLine($"if (value is not {rootDictPlan.ParamDisplay} __vd) return false;");
                if (rootDictPlan.HasCyclicValue)
                    w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                w.WriteCall("writer.WriteStartElement", rootLit, "string.Empty");
                w.WriteLine($"__WriteCoreDict_{rootDictPlan.Id}(writer, __vd, 0, __ignoreNull, __ignoreDefault{(rootDictPlan.HasCyclicValue ? ", ref __activeCycles" : "")}{(rootDictPlan.UsesQName ? ", 0" : "")});");
                w.WriteCall("writer.WriteEndElement");
                w.WriteReturn("true");
            }
            else
            {
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                string unwrappedFull = FormatTypeNoTupleNames(unwrapped);
                var core = CoreAssemblyCache.Get(coreAssembly);
                using (w.If("value is null"))
                {
                    if (canBeNull)
                    {
                        w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {rootLit}, string.Empty);");
                        w.WriteReturn("true");
                    }
                    else
                    {
                        w.WriteReturn("false");
                    }
                }
                if (unwrapped is INamedTypeSymbol ipRoot && core.IsIPAddressType(ipRoot))
                {
                    w.WriteLine("if (value is not global::System.Net.IPAddress __sv || (value.GetType() != typeof(global::System.Net.IPAddress) && (!value.GetType().IsNested || value.GetType().DeclaringType != typeof(global::System.Net.IPAddress)))) return false;");
                }
                else
                {
                    w.WriteLine($"if (value.GetType() != typeof({unwrappedFull})) return false;");
                    w.WriteLine($"var __sv = ({unwrappedFull})value;");
                }

                if (unwrapped.SpecialType == SpecialType.System_String)
                {
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(writer, {rootLit}, string.Empty, __sv, ignoreNull: false);");
                }
                else if (unwrapped is INamedTypeSymbol uriRoot && core.IsUriType(uriRoot))
                {
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(writer, {rootLit}, string.Empty, __sv.OriginalString, ignoreNull: false);");
                }
                else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
                {
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(writer, {rootLit}, string.Empty, __sv, ignoreNull: false);");
                }
                else if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
                {
                    EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, "__sv", rootLit, "string.Empty", unwrappedFull, writerVar: "writer", qBaseSynExpr: "0");
                }
                w.WriteReturn("true");
            }
        }
    }

    private static void EmitCoreWriteModelMethod(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        int modelIndex,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        LeafConverterRegistry leafConverters,
        DictCoreWritePlanTable dictCoreWritePlans,
        bool canUsePropItem,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        HashSet<INamedTypeSymbol>? coreCyclic = null,
        ArrayItemPlanTable? arrayItemCoreWritePlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null,
        HashSet<INamedTypeSymbol>? choiceOrArrayColModels = null)
    {
        var full = FormatTypeNoTupleNames(m);
        string paramMod = StructWriteParamMod(coreAssembly, m);
        bool usesQName = qNameWriteModels.Contains(m);
        bool isCyclic = coreCyclic is not null && coreCyclic.Contains(m);
        var elemMembersForCycleCheck = GetTextMember(coreAssembly, m) is null
            ? GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy)
            : [];
        bool modelHasChoiceOrArrayCol = false;
        if (choiceOrArrayColModels is not null)
        {
            for (int ci = 0; ci < elemMembersForCycleCheck.Length; ci++)
            {
                var ce = elemMembersForCycleCheck[ci];
                if (ce.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit) continue;
                if ((ce.HasComplexArrayRules && arrayItemCoreWritePlans is not null && arrayItemCoreWritePlans.TryGet(m, ce.Symbol, out _)) ||
                    (ce.IsChoice && ce.ChoicePlan is { IsCollection: true } && !ce.Type.IsValueType))
                {
                    modelHasChoiceOrArrayCol = true;
                    break;
                }
            }
        }
        bool trackCycle = isCyclic && m.TypeKind == TypeKind.Class && HasNonScalarWriteMembers(coreAssembly, module, m, writeSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
        using (w.Method($"private void __WriteCore_{FastMethodName(m)}(global::CoreXml.CoreXmlWriter w, {paramMod}{full} v, int __depth, bool ignoreNull, bool ignoreDefault{(isCyclic ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")}{(usesQName ? ", int __qBaseSyn" : "")})"))
        {
            if (isCyclic)
                w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            if (!isCyclic && modelHasChoiceOrArrayCol)
                w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            if (trackCycle)
            {
                w.WriteLine("__PushCoreCycle(ref __activeCycles, v);");
                using (w.Try())
                {
                    EmitBody();
                }
                using (w.Finally())
                {
                    w.WriteLine("__PopCoreCycle(__activeCycles);");
                }
            }
            else
            {
                EmitBody();
            }

            void EmitBody()
            {
                if (usesQName)
                    w.WriteLine("int __qSyn = __qBaseSyn;");

                // 1. Attributes first (ordered by [XmlPropertyOrder], preserving declaration order on ties)
                var attrMembers = GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                for (int attrIdx = 0; attrIdx < attrMembers.Length; attrIdx++)
                {
                    var attr = attrMembers[attrIdx];
                    var propExpr = FormatFastMemberAccess(m, attr, "v");
                    if (attr.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                    {
                        w.WriteLine($"_ = {propExpr};");
                        continue;
                    }
                    var attrName = Literal(attr.XmlName);
                    var t = UnwrapNullable(coreAssembly, attr.Type);
                    bool canBeNull = attr.Type.IsReferenceType || IsNullableValueType(attr.Type);
                    bool isRequired = attr.IsRequired;
                    string attrLocal = "__a" + attrIdx.ToString(CultureInfo.InvariantCulture);
                    string nonNullGuard = WriteElementNonNullDefaultGuard(attr, attrLocal, t as INamedTypeSymbol, canBeNull);
                    string reqNullThrow = (!attr.IsGetNullable
                        ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{attr.XmlName}' does not allow a null getter result.") + "); "
                        : "") + "global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredAttributeNull(" + attrName + ");";

                    var coreCache = CoreAssemblyCache.Get(coreAssembly);
                    if (t.SpecialType == SpecialType.System_String)
                    {
                        w.WriteIndented($"if ({propExpr} is {{ }} {attrLocal}) {{ ");
                        if (nonNullGuard.Length > 0) w.Append($"if ({nonNullGuard}) ");
                        if (attr.IsXmlLanguage)
                        {
                            w.Append($"{{ global::CoreXml.Internal.FastWriteValidation.Validate({attrLocal}); w.WriteAttributeString(\"xml\", \"lang\", {Literal(ReservedXmlNamespace)}, {attrLocal}); }}");
                        }
                        else
                        {
                            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringAttribute(w, {attrName}, {attrLocal});");
                        }
                        w.AppendLine(" }");
                        if (isRequired)
                            w.WriteLine($"else {{ {reqNullThrow} }}");
                    }
                    else if (t is INamedTypeSymbol uriAttr && coreCache.IsUriType(uriAttr))
                    {
                        w.WriteIndented($"if ({propExpr} is {{ }} {attrLocal}) {{ ");
                        if (nonNullGuard.Length > 0) w.Append($"if ({nonNullGuard}) ");
                        w.AppendLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringAttribute(w, {attrName}, {attrLocal}.OriginalString); }}");
                        if (isRequired)
                            w.WriteLine($"else {{ {reqNullThrow} }}");
                    }
                    else if (t is INamedTypeSymbol qAttr && coreCache.IsQualifiedNameType(qAttr))
                    {
                        w.WriteIndented($"if ({propExpr} is {{ }} {attrLocal}) {{ ");
                        if (nonNullGuard.Length > 0) w.Append($"if ({nonNullGuard}) ");
                        w.AppendLine($"__WriteCoreQNameAttr(w, {attrName}, {attrLocal}.Name, {attrLocal}.Namespace, {attrLocal}.IsEmpty, ref __qSyn); }}");
                        if (isRequired)
                            w.WriteLine($"else {{ {reqNullThrow} }}");
                    }
                    else if (canBeNull)
                    {
                        w.WriteIndented($"if ({propExpr} is {{ }} {attrLocal}) {{ ");
                        if (nonNullGuard.Length > 0) w.Append($"if ({nonNullGuard}) ");
                        AppendCoreWriteFormattedAttribute(w, coreAssembly, t, attrName, attrLocal);
                        w.AppendLine(" }");
                        if (isRequired)
                            w.WriteLine($"else {{ {reqNullThrow} }}");
                    }
                    else
                    {
                        if (nonNullGuard.Length == 0)
                        {
                            w.WriteIndented("");
                            AppendCoreWriteFormattedAttribute(w, coreAssembly, t, attrName, propExpr);
                            w.AppendLine();
                        }
                        else
                        {
                            w.WriteLine($"var {attrLocal} = {propExpr};");
                            w.WriteIndented($"if ({nonNullGuard}) ");
                            AppendCoreWriteFormattedAttribute(w, coreAssembly, t, attrName, attrLocal);
                            w.AppendLine();
                        }
                    }
                }

                // 2. [XmlText] member (mutually exclusive with elements)
                var textMember = GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                if (textMember is { } tm)
                {
                    var propExpr = FormatFastMemberAccess(m, tm, "v");
                    var tt = UnwrapNullable(coreAssembly, tm.Type);
                    bool nullableVal = IsNullableValueType(tm.Type);
                    var textCache = CoreAssemblyCache.Get(coreAssembly);
                    string textMemberName = tm.XmlName;
                    string nullGetterThrow = !tm.IsGetNullable
                        ? "if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(" + Literal($"Member '{textMemberName}' does not allow a null getter result.") + "); "
                        : "";
                    if (tt.SpecialType == SpecialType.System_String)
                    {
                        w.WriteLine($"if ({propExpr} is {{ }} __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx);");
                        w.WriteLine($"else {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(textMemberName)}); }}");
                    }
                    else if (tt is INamedTypeSymbol textUri && textCache.IsUriType(textUri))
                    {
                        w.WriteLine($"if ({propExpr} is {{ }} __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx.OriginalString);");
                        w.WriteLine($"else {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(textMemberName)}); }}");
                    }
                    else if (tt is INamedTypeSymbol textQName && textCache.IsQualifiedNameType(textQName))
                    {
                        w.WriteLine($"if ({propExpr} is {{ }} __tx) __WriteCoreQNameText(w, __tx.Name, __tx.Namespace, __tx.IsEmpty, ref __qSyn);");
                        w.WriteLine($"else {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(textMemberName)}); }}");
                    }
                    else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
                    {
                        w.WriteLine($"if ({propExpr} is {{ }} __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextBase64(w, __tx);");
                        w.WriteLine($"else {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(textMemberName)}); }}");
                    }
                    else if (nullableVal)
                    {
                        if (tt is INamedTypeSymbol nullableEnumText && nullableEnumText.TypeKind == TypeKind.Enum &&
                            TryAnalyzeFastEnum(coreAssembly, nullableEnumText, out var enumTextPlan, contextType) &&
                            enumTextPlan is not null && enumTextPlan.CanFormatEmpty)
                        {
                            string emptyMsg = Literal($"Empty nullable text '{textMemberName}' would read as null; use an element member.");
                            w.WriteLine($"if ({propExpr} is {{ }} __tx) {{ string __txs = __FormatEnum_{FastMethodName(nullableEnumText)}(__tx); if (__txs.Length == 0) throw new global::CoreXml.XmlProcessingException({emptyMsg}); w.WriteString(__txs); }}");
                        }
                        else
                        {
                            string? emptyCond = TryGetEmptyValueScalarCondition(coreAssembly, tt, "__tx");
                            if (emptyCond is not null)
                            {
                                string emptyMsg = Literal($"Empty nullable text '{textMemberName}' would read as null; use an element member.");
                                w.WriteIndented($"if ({propExpr} is {{ }} __tx) {{ if ({emptyCond}) throw new global::CoreXml.XmlProcessingException({emptyMsg}); ");
                                AppendCoreWriteTextFormatted(w, coreAssembly, tt, "__tx");
                                w.AppendLine(" }");
                            }
                            else
                            {
                                w.WriteIndented($"if ({propExpr} is {{ }} __tx) ");
                                AppendCoreWriteTextFormatted(w, coreAssembly, tt, "__tx");
                                w.AppendLine();
                            }
                        }
                        if (tm.IsRequired)
                            w.WriteLine($"else {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(textMemberName)}); }}");
                        else if (nullGetterThrow.Length > 0)
                            w.WriteLine($"else {{ {nullGetterThrow}}}");
                    }
                    else if (!tt.IsValueType)
                    {
                        w.WriteIndented($"if ({propExpr} is {{ }} __tx) ");
                        AppendCoreWriteTextFormatted(w, coreAssembly, tt, "__tx");
                        w.AppendLine();
                        w.WriteLine($"else {{ {nullGetterThrow}global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(textMemberName)}); }}");
                    }
                    else if (tt is INamedTypeSymbol memText && (textCache.IsMemoryByteType(memText) || textCache.IsReadOnlyMemoryByteType(memText)))
                    {
                        w.WriteLine($"{{ var __tx = {propExpr}; w.WriteString(__tx.IsEmpty ? string.Empty : __FormatCore_Base64Memory(__tx)); }}");
                    }
                    else if (tt is INamedTypeSymbol segText && textCache.IsArraySegmentByteType(segText))
                    {
                        w.WriteLine($"{{ var __tx = {propExpr}; if (__tx.Count > 0) w.WriteBase64(__tx.Array!, __tx.Offset, __tx.Count); else w.WriteString(string.Empty); }}");
                    }
                    else
                    {
                        w.WriteIndented("");
                        AppendCoreWriteTextFormatted(w, coreAssembly, tt, propExpr);
                        w.AppendLine();
                    }
                    return;
                }

                // 3. Elements (ordered by [XmlPropertyOrder], preserving declaration order on ties; mapped fields follow properties)
                var elemMembers = GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool ownerHasActiveCycles = isCyclic || modelHasChoiceOrArrayCol;
                for (int i = 0; i < elemMembers.Length; i++)
                {
                    var elem = elemMembers[i];
                    string propExpr = FormatFastMemberAccess(m, elem, "v");
                    string suffix = (i + 1).ToString(CultureInfo.InvariantCulture);
                    EmitCoreWriteElementProperty(w, coreAssembly, module, m, modelIndex, elem, i, propExpr, writeSet, qNameWriteModels, leafConverters, dictCoreWritePlans, canUsePropItem, suffix, usesQName ? "__qSyn" : "0", contextType, corePolyPlans, coreCyclic, arrayItemCoreWritePlans, coreUnionPlans, ownerHasActiveCycles);
                }
            }
        }
    }

    private static void EmitCoreWriteNullElement(SourceWriter w, in FastMember member, string elemName, string elemNs, string writerVar = "w", bool checkCyclicChildDepth = false)
    {
        string? cond = ElementNullWriteCondition(member);
        if (cond is null) return;
        using (w.ConditionalBlock(cond.Length > 0, "if (" + cond + ")"))
        {
            if (!member.IsGetNullable)
                w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
            if (checkCyclicChildDepth)
                w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {elemName}, {elemNs});");
        }
    }

    private static void EmitCoreInvokeLeafConverterWrite(SourceWriter w, LeafConverterEntry lcEntry, string nonNullValExpr)
    {
        w.WriteLine($"global::CoreXml.Internal.FastConverterBridge.WriteCoreLeafWithConverter(w, {lcEntry.AccessExpr}, {nonNullValExpr}, __depth + 1, Options);");
    }

    private static void EmitCoreWriteElementProperty(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int modelIndex,
        in FastMember member,
        int memberIndex,
        string propExpr,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        LeafConverterRegistry leafConverters,
        DictCoreWritePlanTable dictCoreWritePlans,
        bool canUsePropItem,
        string suffix,
        string qBaseSynExpr,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        HashSet<INamedTypeSymbol>? coreCyclic = null,
        ArrayItemPlanTable? arrayItemCoreWritePlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null,
        bool ownerHasActiveCycles = false)
    {
        var writeMode = member.WriteIgnoreMode;
        if (writeMode == GenIgnoreWriteMode.AlwaysOmit)
        {
            w.WriteLine($"_ = {propExpr};");
            return;
        }
        if (member.IsChoice)
        {
            EmitChoiceCoreWriteMember(w, coreAssembly, module, model, modelIndex, member, memberIndex, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, ownerHasActiveCycles, qBaseSynExpr, contextType);
            return;
        }
        if (member.HasComplexArrayRules && arrayItemCoreWritePlans is not null && arrayItemCoreWritePlans.TryGet(model, member.Symbol, out var arrLevel) && arrLevel is not null)
        {
            EmitArrayItemCoreWriteMember(w, model, member, memberIndex, arrLevel, ownerHasActiveCycles, qBaseSynExpr);
            return;
        }
        var type = member.Type;
        var unwrapped = UnwrapNullable(coreAssembly, type);
        bool nullableVal = IsNullableValueType(type);
        bool canBeNull = nullableVal || !type.IsValueType;
        bool isUnwrapped = member.IsUnwrapped;
        string xmlName = member.XmlName;
        string elemName = Literal(xmlName);
        string elemNs = Literal(member.Namespace);
        bool isCyclic = coreCyclic is not null && coreCyclic.Contains(model);

        // Leaf [XmlConverter] element
        if (member.IsLeafConverter && leafConverters.TryGetForMember(member.Symbol, type, out var lcEntry) && lcEntry is not null)
        {
            string local = "__lc" + suffix;
            if (canBeNull)
            {
                using (w.If($"{propExpr} is {{ }} {local}"))
                {
                    string nonNullGuard = WriteElementNonNullDefaultGuard(member, local, unwrapped as INamedTypeSymbol, canBeNull: true);
                    using (w.ConditionalBlock(nonNullGuard.Length > 0, "if (" + nonNullGuard + ")"))
                    {
                        if (lcEntry.Meta.IsElementNodeConverter)
                        {
                            w.WriteLine($"global::CoreXml.Internal.FastConverterBridge.WriteCoreElementNode(w, {local}, {elemName}, {elemNs}, __depth + 1, Options);");
                        }
                        else
                        {
                            if (isCyclic)
                                w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                            w.WriteCall("w.WriteStartElement", elemName, elemNs);
                            EmitCoreInvokeLeafConverterWrite(w, lcEntry, local);
                            w.WriteCall("w.WriteEndElement");
                        }
                    }
                }
                using (w.Else())
                {
                    EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                }
            }
            else
            {
                string fullType = FormatTypeNoTupleNames(type);
                using (w.Block())
                {
                    w.WriteLine($"var {local} = {propExpr};");
                    string condExpr = "";
                    if (writeMode is GenIgnoreWriteMode.WhenWritingDefault or GenIgnoreWriteMode.Inherit)
                    {
                        string notDef = member.HasDefaultValue && !member.DefaultValue.IsNull
                            ? "!(" + member.DefaultValue.MatchCondition(local) + ")"
                            : "!global::System.Collections.Generic.EqualityComparer<" + fullType + ">.Default.Equals(default, " + local + ")";
                        condExpr = writeMode == GenIgnoreWriteMode.WhenWritingDefault ? notDef : "!ignoreDefault || " + notDef;
                    }
                    using (w.ConditionalBlock(condExpr.Length > 0, "if (" + condExpr + ")"))
                    {
                        if (lcEntry.Meta.IsElementNodeConverter)
                        {
                            w.WriteLine($"global::CoreXml.Internal.FastConverterBridge.WriteCoreElementNode(w, {local}, {elemName}, {elemNs}, __depth + 1, Options);");
                        }
                        else
                        {
                            if (isCyclic)
                                w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                            w.WriteCall("w.WriteStartElement", elemName, elemNs);
                            EmitCoreInvokeLeafConverterWrite(w, lcEntry, local);
                            w.WriteCall("w.WriteEndElement");
                        }
                    }
                }
            }
            return;
        }

        // Scalar element
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            if (!isCyclic && member.IsGetNullable && !member.HasDefaultValue)
            {
                bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
                bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;
                string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, {elemName}, {elemNs}, {propExpr}, {ignoreNullArg});");
            }
            else
            {
                string local = "__s" + suffix;
                string nonNullGuard = WriteElementNonNullDefaultGuard(member, local, unwrapped as INamedTypeSymbol, canBeNull: true);
                using (w.If($"{propExpr} is {{ }} {local}"))
                {
                    using (w.ConditionalBlock(nonNullGuard.Length > 0, "if (" + nonNullGuard + ")"))
                    {
                        if (isCyclic)
                            w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                        w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, {elemName}, {elemNs}, {local}, ignoreNull: false);");
                    }
                }
                using (w.Else())
                {
                    EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                }
            }
            return;
        }
        if (unwrapped is INamedTypeSymbol uriElem && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriElem))
        {
            if (!isCyclic && member.IsGetNullable && !member.HasDefaultValue)
            {
                bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
                bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;
                string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, {elemName}, {elemNs}, {propExpr}?.OriginalString, {ignoreNullArg});");
            }
            else
            {
                string local = "__s" + suffix;
                using (w.If($"{propExpr} is {{ }} {local}"))
                {
                    if (isCyclic)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, {elemName}, {elemNs}, {local}.OriginalString, ignoreNull: false);");
                }
                using (w.Else())
                {
                    EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                }
            }
            return;
        }
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            if (!isCyclic && member.IsGetNullable && !member.HasDefaultValue)
            {
                bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
                bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;
                string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, {elemName}, {elemNs}, {propExpr}, {ignoreNullArg});");
            }
            else
            {
                string local = "__s" + suffix;
                using (w.If($"{propExpr} is {{ }} {local}"))
                {
                    if (isCyclic)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, {elemName}, {elemNs}, {local}, ignoreNull: false);");
                }
                using (w.Else())
                {
                    EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                }
            }
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            EmitCoreWriteScalarValue(w, coreAssembly, namedScalar, nullableVal, propExpr, elemName, elemNs, suffix, member, qBaseSynExpr: qBaseSynExpr, checkCyclicChildDepth: isCyclic);
            return;
        }

        // Nested registered model
        if (unwrapped is INamedTypeSymbol rawNamedModel && writeSet.Contains(NormalizeTupleNamedType(rawNamedModel)))
        {
            INamedTypeSymbol namedModel = NormalizeTupleNamedType(rawNamedModel);
            var full = FormatTypeNoTupleNames(namedModel);
            bool nestedIsStruct = namedModel.TypeKind == TypeKind.Struct;
            bool nestedIsCyclic = coreCyclic is not null && coreCyclic.Contains(namedModel);
            bool nestedIsPoly = corePolyPlans is not null && corePolyPlans.ContainsKey(namedModel);
            bool nestedIsUnion = coreUnionPlans is not null && coreUnionPlans.ContainsKey(namedModel);
            string cycleArg = nestedIsCyclic ? ", ref __activeCycles" : "";
            string qArg = qNameWriteModels.Contains(namedModel) ? ", " + qBaseSynExpr : "";
            string argPrefix = StructWriteParamMod(coreAssembly, namedModel);
            if (nestedIsUnion)
            {
                if (nestedIsStruct && !nullableVal)
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var __m{suffix} = {propExpr};");
                        w.WriteLine($"__WriteCoreUnion_{FastMethodName(namedModel)}(w, {elemName}, {elemNs}, in __m{suffix}, __depth + 1, ignoreNull, ignoreDefault{cycleArg}{qArg});");
                    }
                }
                else
                {
                    using (w.If($"{propExpr} is {{ }} __m{suffix}"))
                    {
                        w.WriteLine($"__WriteCoreUnion_{FastMethodName(namedModel)}(w, {elemName}, {elemNs}, {(nestedIsStruct ? "in " : "")}__m{suffix}, __depth + 1, ignoreNull, ignoreDefault{cycleArg}{qArg});");
                    }
                    using (w.Else())
                    {
                        EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                    }
                }
                return;
            }
            if (nestedIsPoly)
            {
                using (w.If($"{propExpr} is {{ }} __m{suffix}"))
                {
                    using (w.If("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                    {
                        w.WriteLine($"__WriteCorePoly_{FastMethodName(namedModel)}(w, {elemName}, {elemNs}, __m{suffix}, __depth + 1, ignoreNull, ignoreDefault, false{cycleArg}{qArg});");
                    }
                    using (w.Else())
                    {
                        if (IsAbstractOrInterface(namedModel))
                        {
                            w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        }
                        else
                        {
                            w.WriteLine($"if (((global::System.Object)__m{suffix}).GetType() != typeof({full})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                            if (isCyclic)
                                w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                            w.WriteCall("w.WriteStartElement", elemName, elemNs);
                            w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}(w, __m{suffix}, __depth + 1, ignoreNull, ignoreDefault{cycleArg}{qArg});");
                            w.WriteCall("w.WriteEndElement");
                        }
                    }
                }
                using (w.Else())
                {
                    EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                }
                return;
            }
            if (nestedIsStruct && !nullableVal)
            {
                using (w.Block())
                {
                    w.WriteLine($"var __m{suffix} = {propExpr};");
                    if (isCyclic)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    w.WriteCall("w.WriteStartElement", elemName, elemNs);
                    w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}(w, {argPrefix}__m{suffix}, __depth + 1, ignoreNull, ignoreDefault{cycleArg}{qArg});");
                    w.WriteCall("w.WriteEndElement");
                }
            }
            else
            {
                using (w.If($"{propExpr} is {{ }} __m{suffix}"))
                {
                    if (!nestedIsStruct)
                        w.WriteLine($"if (((global::System.Object)__m{suffix}).GetType() != typeof({full})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    if (isCyclic)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    w.WriteCall("w.WriteStartElement", elemName, elemNs);
                    w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}(w, {argPrefix}__m{suffix}, __depth + 1, ignoreNull, ignoreDefault{cycleArg}{qArg});");
                    w.WriteCall("w.WriteEndElement");
                }
                using (w.Else())
                {
                    EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
                }
            }
            return;
        }

        // Dictionary property
        if (dictCoreWritePlans.TryGet(type, out var dictPlan) && dictPlan is not null)
        {
            using (w.If($"{propExpr} is {{ }} __d{suffix}"))
            {
                if (isCyclic)
                    w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                w.WriteCall("w.WriteStartElement", elemName, elemNs);
                w.WriteLine($"__WriteCoreDict_{dictPlan.Id}(w, __d{suffix}, __depth + 1, ignoreNull, ignoreDefault{(dictPlan.HasCyclicValue ? ", ref __activeCycles" : "")}{(dictPlan.UsesQName ? ", " + qBaseSynExpr : "")});");
                w.WriteCall("w.WriteEndElement");
            }
            using (w.Else())
            {
                EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
            }
            return;
        }

        // Collection (SZArray, List<T>, interfaces, Collection<T>, HashSet/ISet/IReadOnlySet, ImmutableArray<T>/ImmutableArray<T>?, ReadOnlyCollection<T>, FrozenSet<T>)
        if (!TryClassifyFastCollection(coreAssembly, module, type, out var colKind, out var itemType)) return;

        string itemName;
        string itemNs;
        if (isUnwrapped)
        {
            itemName = elemName;
            itemNs = elemNs;
        }
        else
        {
            itemName = member.ArrayItemElementName is { } explicitItemName
                ? Literal(explicitItemName)
                : (canUsePropItem && !string.Equals(xmlName, "Item", StringComparison.Ordinal)
                    ? "(Options.UseCollectionPropertyNameAsItemName ? " + elemName + " : \"Item\")"
                    : "\"Item\"");
            itemNs = member.ArrayItemNamespace is { } explicitItemNs
                ? Literal(explicitItemNs)
                : (canUsePropItem && member.Namespace.Length != 0
                    ? "(Options.UseCollectionPropertyNameAsItemName ? " + elemNs + " : string.Empty)"
                    : "string.Empty");
        }

        string itemDepth = isUnwrapped ? "__depth + 1" : "__depth + 2";
        if (colKind == FastCollectionKind.ImmutableArray && !nullableVal)
        {
            using (w.Block())
            {
                w.WriteLine($"var __c{suffix} = {propExpr};");
                w.WriteLine($"if (__c{suffix}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                if (!isUnwrapped)
                {
                    if (isCyclic)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    w.WriteCall("w.WriteStartElement", elemName, elemNs);
                }
                using (w.For($"int __i{suffix} = 0; __i{suffix} < __c{suffix}.Length; __i{suffix}++"))
                {
                    w.WriteLine($"var __it{suffix} = __c{suffix}[__i{suffix}];");
                    EmitCoreWriteCollectionItem(w, coreAssembly, itemType, "__it" + suffix, itemName, itemNs, writeSet, qNameWriteModels, suffix, depthExpr: itemDepth, qBaseSynExpr: qBaseSynExpr, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans, checkDepth: isCyclic);
                }
                if (!isUnwrapped)
                    w.WriteCall("w.WriteEndElement");
            }
            return;
        }

        using (w.If($"{propExpr} is {{ }} __c{suffix}"))
        {
            if (colKind == FastCollectionKind.ImmutableArray)
                w.WriteLine($"if (__c{suffix}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (!isUnwrapped)
            {
                if (isCyclic)
                    w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                w.WriteCall("w.WriteStartElement", elemName, elemNs);
            }

            SourceWriter.BlockScope loopScope = colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray
                ? w.For($"int __i{suffix} = 0; __i{suffix} < __c{suffix}.Length; __i{suffix}++")
                : colKind == FastCollectionKind.ExactList
                    ? w.For($"int __i{suffix} = 0; __i{suffix} < __c{suffix}.Count; __i{suffix}++")
                    : w.ForEach($"var __it{suffix} in __c{suffix}");
            using (loopScope)
            {
                if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray or FastCollectionKind.ExactList)
                    w.WriteLine($"var __it{suffix} = __c{suffix}[__i{suffix}];");
                EmitCoreWriteCollectionItem(w, coreAssembly, itemType, "__it" + suffix, itemName, itemNs, writeSet, qNameWriteModels, suffix, depthExpr: itemDepth, qBaseSynExpr: qBaseSynExpr, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans, checkDepth: isCyclic);
            }

            if (!isUnwrapped)
                w.WriteCall("w.WriteEndElement");
        }
        if (isUnwrapped)
        {
            string? nullCond = ElementNullWriteCondition(member);
            bool needNullableCheck = nullCond is not null && !member.IsGetNullable;
            if (needNullableCheck || member.IsRequired)
            {
                using (w.Else())
                {
                    if (needNullableCheck)
                    {
                        if (nullCond!.Length > 0)
                            w.WriteLine($"if ({nullCond} && Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                        else
                            w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
                    }
                    if (member.IsRequired)
                        w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
                }
            }
        }
        else
        {
            using (w.Else())
            {
                EmitCoreWriteNullElement(w, member, elemName, elemNs, checkCyclicChildDepth: isCyclic);
            }
        }
    }

    private static void EmitCoreWriteCollectionItem(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        string itemExpr,
        string itemName,
        string itemNs,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> qNameWriteModels,
        string suffix,
        string depthExpr = "__depth + 1",
        string writerVar = "w",
        string ignoreNullVar = "ignoreNull",
        string ignoreDefaultVar = "ignoreDefault",
        string qBaseSynExpr = "0",
        INamedTypeSymbol? contextType = null,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        HashSet<INamedTypeSymbol>? coreCyclic = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null,
        bool checkDepth = false)
    {
        if (checkDepth)
            w.WriteLine($"if ({depthExpr} >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        bool nullableVal = IsNullableValueType(itemType);

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement({writerVar}, {itemName}, {itemNs}, {itemExpr}, ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol uriItem && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriItem))
        {
            w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement({writerVar}, {itemName}, {itemNs}, {itemExpr}?.OriginalString, ignoreNull: false);");
            return;
        }
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element({writerVar}, {itemName}, {itemNs}, {itemExpr}, ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            EmitCoreWriteScalarValue(w, coreAssembly, namedScalar, nullableVal, itemExpr, itemName, itemNs, suffix + "i", GenIgnoreWriteMode.NeverIgnore, writerVar, qBaseSynExpr);
            return;
        }
        if (unwrapped is INamedTypeSymbol rawNamedModel && writeSet.Contains(NormalizeTupleNamedType(rawNamedModel)))
        {
            INamedTypeSymbol namedModel = NormalizeTupleNamedType(rawNamedModel);
            var full = FormatTypeNoTupleNames(namedModel);
            bool itemIsStruct = namedModel.TypeKind == TypeKind.Struct;
            bool itemIsCyclic = coreCyclic is not null && coreCyclic.Contains(namedModel);
            bool itemIsPoly = corePolyPlans is not null && corePolyPlans.ContainsKey(namedModel);
            bool itemIsUnion = coreUnionPlans is not null && coreUnionPlans.ContainsKey(namedModel);
            string cycleArg = itemIsCyclic ? ", ref __activeCycles" : "";
            string qArg = qNameWriteModels.Contains(namedModel) ? ", " + qBaseSynExpr : "";
            string argPrefix = StructWriteParamMod(coreAssembly, namedModel);
            if (itemIsUnion)
            {
                if (itemIsStruct && !nullableVal)
                {
                    using (w.Block())
                    {
                        w.WriteLine($"var __itVal{suffix} = {itemExpr};");
                        w.WriteLine($"__WriteCoreUnion_{FastMethodName(namedModel)}({writerVar}, {itemName}, {itemNs}, in __itVal{suffix}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                    }
                }
                else if (itemIsStruct)
                {
                    w.WriteLine($"if ({itemExpr} is {{ }} __itVal{suffix}) __WriteCoreUnion_{FastMethodName(namedModel)}({writerVar}, {itemName}, {itemNs}, in __itVal{suffix}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                    w.WriteLine($"else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {itemName}, {itemNs});");
                }
                else
                {
                    w.WriteLine($"if ({itemExpr} is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {itemName}, {itemNs});");
                    w.WriteLine($"else __WriteCoreUnion_{FastMethodName(namedModel)}({writerVar}, {itemName}, {itemNs}, {itemExpr}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                }
                return;
            }
            if (itemIsPoly)
            {
                w.WriteLine($"if ({itemExpr} is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {itemName}, {itemNs});");
                using (w.ElseIf("Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null"))
                {
                    w.WriteLine($"__WriteCorePoly_{FastMethodName(namedModel)}({writerVar}, {itemName}, {itemNs}, {itemExpr}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}, false{cycleArg}{qArg});");
                }
                using (w.Else())
                {
                    if (IsAbstractOrInterface(namedModel))
                    {
                        w.WriteLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    }
                    else
                    {
                        w.WriteLine($"if (((global::System.Object){itemExpr}).GetType() != typeof({full})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                        w.WriteCall(writerVar + ".WriteStartElement", itemName, itemNs);
                        w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}({writerVar}, {itemExpr}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                        w.WriteCall(writerVar + ".WriteEndElement");
                    }
                }
                return;
            }
            if (itemIsStruct && !nullableVal)
            {
                using (w.Block())
                {
                    w.WriteLine($"var __itVal{suffix} = {itemExpr};");
                    w.WriteCall(writerVar + ".WriteStartElement", itemName, itemNs);
                    w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}({writerVar}, {argPrefix}__itVal{suffix}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                    w.WriteCall(writerVar + ".WriteEndElement");
                }
            }
            else if (itemIsStruct)
            {
                using (w.If($"{itemExpr} is {{ }} __itVal{suffix}"))
                {
                    w.WriteCall(writerVar + ".WriteStartElement", itemName, itemNs);
                    w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}({writerVar}, {argPrefix}__itVal{suffix}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                    w.WriteCall(writerVar + ".WriteEndElement");
                }
                using (w.Else())
                {
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {itemName}, {itemNs});");
                }
            }
            else
            {
                w.WriteLine($"if ({itemExpr} is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {itemName}, {itemNs});");
                using (w.Else())
                {
                    w.WriteLine($"if (((global::System.Object){itemExpr}).GetType() != typeof({full})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    w.WriteCall(writerVar + ".WriteStartElement", itemName, itemNs);
                    w.WriteLine($"__WriteCore_{FastMethodName(namedModel)}({writerVar}, {itemExpr}, {depthExpr}, {ignoreNullVar}, {ignoreDefaultVar}{cycleArg}{qArg});");
                    w.WriteCall(writerVar + ".WriteEndElement");
                }
            }
        }
    }

    private static void EmitCoreWriteScalarValue(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        bool nullableVal,
        string expr,
        string elemName,
        string elemNs,
        string suffix,
        in FastMember member,
        string writerVar = "w",
        string qBaseSynExpr = "0",
        bool checkCyclicChildDepth = false)
    {
        var full = namedScalar.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (nullableVal || !namedScalar.IsValueType)
        {
            string local = "__s" + suffix;
            string nonNullGuard = WriteElementNonNullDefaultGuard(member, local, namedScalar, canBeNull: true);
            using (w.If($"{expr} is {{ }} {local}"))
            {
                using (w.ConditionalBlock(nonNullGuard.Length > 0, "if (" + nonNullGuard + ")"))
                {
                    if (checkCyclicChildDepth)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, local, elemName, elemNs, full, writerVar, qBaseSynExpr);
                }
            }
            using (w.Else())
            {
                EmitCoreWriteNullElement(w, member, elemName, elemNs, writerVar, checkCyclicChildDepth: checkCyclicChildDepth);
            }
            return;
        }

        string nonNullValLocal = "__s" + suffix;
        string condExpr = WriteElementNonNullDefaultGuard(member, nonNullValLocal, namedScalar, canBeNull: false);
        if (condExpr.Length > 0)
        {
            w.WriteLine($"var {nonNullValLocal} = {expr};");
            using (w.If(condExpr))
            {
                if (checkCyclicChildDepth)
                    w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, nonNullValLocal, elemName, elemNs, full, writerVar, qBaseSynExpr);
            }
        }
        else
        {
            if (checkCyclicChildDepth)
                w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, expr, elemName, elemNs, full, writerVar, qBaseSynExpr);
        }
    }

    private static void EmitCoreWriteScalarValue(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        bool nullableVal,
        string expr,
        string elemName,
        string elemNs,
        string suffix,
        GenIgnoreWriteMode writeMode,
        string writerVar = "w",
        string qBaseSynExpr = "0")
    {
        var full = namedScalar.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
        bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;

        if (nullableVal || !namedScalar.IsValueType)
        {
            using (w.If($"{expr} is {{ }} __s{suffix}"))
            {
                EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, "__s" + suffix, elemName, elemNs, full, writerVar, qBaseSynExpr);
            }
            if (!omitNull)
            {
                if (neverIgnore)
                    w.WriteLine($"else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {elemName}, {elemNs});");
                else
                    w.WriteLine($"else if (!ignoreNull) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement({writerVar}, {elemName}, {elemNs});");
            }
            return;
        }

        if (writeMode == GenIgnoreWriteMode.WhenWritingDefault)
        {
            string local = "__s" + suffix;
            w.WriteLine($"var {local} = {expr};");
            using (w.If(NonDefaultCondition(local, namedScalar)))
            {
                EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, local, elemName, elemNs, full, writerVar, qBaseSynExpr);
            }
        }
        else if (writeMode == GenIgnoreWriteMode.Inherit)
        {
            string local = "__s" + suffix;
            w.WriteLine($"var {local} = {expr};");
            using (w.If("!ignoreDefault || " + NonDefaultCondition(local, namedScalar)))
            {
                EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, local, elemName, elemNs, full, writerVar, qBaseSynExpr);
            }
        }
        else
        {
            EmitCoreWriteDirectScalar(w, coreAssembly, namedScalar, expr, elemName, elemNs, full, writerVar, qBaseSynExpr);
        }
    }

    private static void EmitCoreWriteScalarFormatHelpers(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        List<ITypeSymbol>? fastWriteRoots = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        var cache = CoreAssemblyCache.Get(coreAssembly);
        bool needSingle = false, needDouble = false, needDateTime = false, needDateTimeOffset = false,
             needTimeSpan = false, needHalf = false, needHexBinary = false, needBase64Mem = false, needExtNumeric = false,
             needRune = false, needComplex = false;

        void ScanType(ITypeSymbol raw)
        {
            var leaves = new List<ITypeSymbol>(1);
            CollectNestedFastLeafTypes(coreAssembly, module, raw, leaves);
            for (int li = 0; li < leaves.Count; li++)
            {
                var t = UnwrapNullable(coreAssembly, leaves[li]);
                if (t.SpecialType == SpecialType.System_Single) { needSingle = true; continue; }
                if (t.SpecialType == SpecialType.System_Double) { needDouble = true; continue; }
                if (t is not INamedTypeSymbol named) continue;
                if (cache.IsXmlHexBinaryType(named)) { needHexBinary = true; continue; }
                if (cache.IsMemoryByteType(named) || cache.IsReadOnlyMemoryByteType(named)) { needBase64Mem = true; continue; }
                if (cache.IsNet11ExtendedNumeric(named)) { needExtNumeric = true; continue; }
                if (cache.IsRuneType(named)) { needRune = true; continue; }
                if (cache.IsComplexType(named)) { needComplex = true; continue; }
                if (named.ContainingType is null &&
                    named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
                {
                    switch (named.MetadataName)
                    {
                        case "DateTime": needDateTime = true; break;
                        case "DateTimeOffset": needDateTimeOffset = true; break;
                        case "TimeSpan": needTimeSpan = true; break;
                        case "Half": needHalf = true; break;
                    }
                }
            }
        }

        foreach (var m in writeModels)
        {
            if (coreUnionPlans is not null && coreUnionPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                    ScanType(up.Cases[ci].NonNullCaseType);
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var p in ReadableProperties(coreAssembly, m))
            {
                if (GetKind(coreAssembly, p) is not null && !IsEligibleFastLeafConverterMember(coreAssembly, p, p.Type))
                    ScanType(p.Type);
            }
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly: false, contextPropertyNamingPolicy: 0))
            {
                if (elem.IsLeafConverter || (!elem.IsChoice && !elem.HasComplexArrayRules)) continue;
                var extraLeaves = new List<ITypeSymbol>(2);
                CollectFastMemberLeafTypes(coreAssembly, module, elem, extraLeaves);
                for (int eli = 0; eli < extraLeaves.Count; eli++) ScanType(extraLeaves[eli]);
            }
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, m, out _);
            foreach (var f in GetFastFieldsForModel(coreAssembly, m))
            {
                if ((IsGenericValueTupleMetadataName(m) || GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) != 1) &&
                    (IsGenericValueTupleMetadataName(m) || !IsEligibleFastLeafConverterMember(coreAssembly, f, f.Type)))
                    ScanType(f.Type);
            }
        }
        if (fastWriteRoots is not null)
        {
            foreach (var root in fastWriteRoots)
                ScanType(root);
        }

        string __fastBufZeroExpr = FastUtf8BufferZeroCtorExpr(coreAssembly, "__buf.AsSpan()");
        void EmitBufHelper(SourceWriter sw, string helperName, string paramType)
        {
            using (sw.Method($"private static string {helperName}({paramType} v)"))
            {
                sw.WriteLine("global::CoreXml.Internal.StackBuffer64<byte> __buf = default;");
                sw.WriteLine($"var __sb = {__fastBufZeroExpr};");
                sw.WriteLine("try { __sb.WriteFormat(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            }
        }

        bool canExtWrite = CanEmitExtendedWriteScalars(coreAssembly);
        bool canExtFastWrite = cache.CanEmitExtendedFastWriteScalars;
        if (needSingle && canExtWrite) EmitBufHelper(w, "__FormatCore_Single", "float");
        if (needDouble) EmitBufHelper(w, "__FormatCore_Double", "double");
        if (needDateTime && canExtWrite) EmitBufHelper(w, "__FormatCore_DateTime", "global::System.DateTime");
        if (needDateTimeOffset && canExtWrite) EmitBufHelper(w, "__FormatCore_DateTimeOffset", "global::System.DateTimeOffset");
        if (needTimeSpan && canExtWrite) EmitBufHelper(w, "__FormatCore_TimeSpan", "global::System.TimeSpan");
        if (needHalf && canExtFastWrite) EmitBufHelper(w, "__FormatCore_Half", "global::System.Half");
        if (needHexBinary)
        {
            using (w.Method("private static string __FormatCore_HexBinary(global::CoreXml.XmlHexBinary v)"))
            {
                w.WriteLine("string s = global::System.Convert.ToHexString(v.Bytes.Span);");
                w.WriteLine("if (global::System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager<byte, global::System.Buffers.MemoryManager<byte>>(v.Bytes, out var __mgr)) global::System.GC.KeepAlive(__mgr);");
                w.WriteReturn("s");
            }
        }
        if (needBase64Mem)
        {
            using (w.Method("private static string __FormatCore_Base64Memory(global::System.ReadOnlyMemory<byte> v)"))
            {
                w.WriteLine("string s = global::System.Convert.ToBase64String(v.Span);");
                w.WriteLine("if (global::System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager<byte, global::System.Buffers.MemoryManager<byte>>(v, out var __mgr)) global::System.GC.KeepAlive(__mgr);");
                w.WriteReturn("s");
            }
        }
        if (needExtNumeric && canExtFastWrite)
        {
            using (w.Method("private static string __FormatCore_ExtendedNumeric<T>(T v) where T : struct"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer64<byte> __buf = default;");
                w.WriteLine($"var __sb = {__fastBufZeroExpr};");
                w.WriteLine("try { __sb.WriteExtendedNumeric(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            }
        }
        if (needRune)
        {
            using (w.Method("private static string __FormatCore_Rune(global::System.Text.Rune v)"))
            {
                w.WriteLine("int __cp = v.Value;");
                w.WriteLine("if ((__cp < 0x20 && __cp is not (0x09 or 0x0A or 0x0D)) || __cp is 0xFFFE or 0xFFFF)");
                using (w.IndentScope())
                    w.WriteLine("throw new global::CoreXml.XmlProcessingException(\"The Rune value is not a valid XML 1.0 character.\");");
                w.WriteReturn("v.ToString()");
            }
        }
        if (needComplex && cache.CanEmitModernBclFastWriteScalars)
        {
            using (w.Method("private static string __FormatCore_Complex(global::System.Numerics.Complex v)"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer128<byte> __buf = default;");
                w.WriteLine($"var __sb = {__fastBufZeroExpr};");
                w.WriteLine("try { __sb.WriteFormat(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            }
        }
    }

    private static void EmitCoreWriteDirectScalar(SourceWriter w, IAssemblySymbol coreAssembly, INamedTypeSymbol namedScalar, string valExpr, string elemName, string elemNs, string full, string writerVar = "w", string qBaseSynExpr = "0")
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            w.WriteLine($"{{ string __es = __FormatEnum_{FastMethodName(namedScalar)}({valExpr}); {writerVar}.WriteStartElement({elemName}, {elemNs}); if (__es.Length > 0) {writerVar}.WriteString(__es); {writerVar}.WriteEndElement(); }}");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteInt32Element({writerVar}, {elemName}, {elemNs}, {valExpr});");
                return;
            case SpecialType.System_Int64:
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteInt64Element({writerVar}, {elemName}, {elemNs}, {valExpr});");
                return;
            case SpecialType.System_Boolean:
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteBooleanElement({writerVar}, {elemName}, {elemNs}, {valExpr});");
                return;
            case SpecialType.System_Decimal:
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteDecimalElement({writerVar}, {elemName}, {elemNs}, {valExpr});");
                return;
        }
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsXmlHexBinaryType(namedScalar))
        {
            w.WriteLine($"{{ var __hx = {valExpr}; {writerVar}.WriteStartElement({elemName}, {elemNs}); if (!__hx.Bytes.IsEmpty) {writerVar}.WriteString(__FormatCore_HexBinary(__hx)); {writerVar}.WriteEndElement(); }}");
            return;
        }
        if (cache.IsMemoryByteType(namedScalar) || cache.IsReadOnlyMemoryByteType(namedScalar))
        {
            w.WriteLine($"{{ var __bm = {valExpr}; {writerVar}.WriteStartElement({elemName}, {elemNs}); if (!__bm.IsEmpty) {writerVar}.WriteString(__FormatCore_Base64Memory(__bm)); {writerVar}.WriteEndElement(); }}");
            return;
        }
        if (cache.IsArraySegmentByteType(namedScalar))
        {
            w.WriteLine($"{{ var __as = {valExpr}; {writerVar}.WriteStartElement({elemName}, {elemNs}); if (__as.Count > 0) {writerVar}.WriteBase64(__as.Array!, __as.Offset, __as.Count); {writerVar}.WriteEndElement(); }}");
            return;
        }
        if (cache.IsCultureInfoType(namedScalar))
        {
            w.WriteLine($"{{ string __cs = {valExpr}.Name; {writerVar}.WriteStartElement({elemName}, {elemNs}); if (__cs.Length > 0) {writerVar}.WriteString(__cs); {writerVar}.WriteEndElement(); }}");
            return;
        }
        if (cache.IsTimeZoneInfoType(namedScalar))
        {
            w.WriteLine($"{{ string __ts = {valExpr}.Id; {writerVar}.WriteStartElement({elemName}, {elemNs}); if (__ts.Length > 0) {writerVar}.WriteString(__ts); {writerVar}.WriteEndElement(); }}");
            return;
        }
        if (cache.IsQualifiedNameType(namedScalar))
        {
            w.WriteLine($"{{ var __qn = {valExpr}; __WriteCoreQNameElem({writerVar}, {elemName}, {elemNs}, __qn.Name, __qn.Namespace, __qn.IsEmpty, {qBaseSynExpr}); }}");
            return;
        }
        if (TryDirectFormattedExpr(coreAssembly, namedScalar, valExpr) is { } directExpr)
        {
            w.WriteLine($"{writerVar}.WriteStartElement({elemName}, {elemNs}); {writerVar}.WriteString({directExpr}); {writerVar}.WriteEndElement();");
            return;
        }
        w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedElement({writerVar}, {elemName}, {elemNs}, {valExpr}, typeof({full}));");
    }

    private static string? TryDirectFormattedExpr(IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string valExpr)
    {
        bool canExtWrite = CanEmitExtendedWriteScalars(coreAssembly);
        var cache = CoreAssemblyCache.Get(coreAssembly);
        bool canExtFastWrite = cache.CanEmitExtendedFastWriteScalars;
        switch (scalarType.SpecialType)
        {
            case SpecialType.System_Boolean:
                return valExpr + " ? \"true\" : \"false\"";
            case SpecialType.System_Char:
                return "((int)" + valExpr + ").ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                return valExpr + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";
            case SpecialType.System_Single:
                return canExtWrite ? "__FormatCore_Single(" + valExpr + ")" : null;
            case SpecialType.System_Double:
                return "__FormatCore_Double(" + valExpr + ")";
            case SpecialType.System_Decimal:
                return valExpr + ".ToString(global::System.Globalization.NumberFormatInfo.InvariantInfo)";
        }
        if (scalarType is not INamedTypeSymbol named)
            return null;
        if (cache.IsXmlHexBinaryType(named))
            return "__FormatCore_HexBinary(" + valExpr + ")";
        if (cache.IsMemoryByteType(named) || cache.IsReadOnlyMemoryByteType(named))
            return "__FormatCore_Base64Memory(" + valExpr + ")";
        if (cache.IsArraySegmentByteType(named))
            return "global::System.Convert.ToBase64String(global::System.MemoryExtensions.AsSpan(" + valExpr + "))";
        if (cache.IsBigIntegerType(named))
            return valExpr + ".ToString(global::System.Globalization.NumberFormatInfo.InvariantInfo)";
        if (cache.IsRuneType(named))
            return "__FormatCore_Rune(" + valExpr + ")";
        if (cache.IsIPAddressType(named) || cache.IsIPNetworkType(named) || cache.IsIPEndPointType(named))
            return valExpr + ".ToString()";
        if (cache.IsTimeZoneInfoType(named))
            return valExpr + ".Id";
        if (cache.IsCultureInfoType(named))
            return valExpr + ".Name";
        if (cache.IsComplexType(named))
            return cache.CanEmitModernBclFastWriteScalars ? "__FormatCore_Complex(" + valExpr + ")" : null;
        if (cache.IsNet11ExtendedNumeric(named))
            return canExtFastWrite ? "__FormatCore_ExtendedNumeric(" + valExpr + ")" : null;
        if (named.ContainingType is null &&
            named.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return named.MetadataName switch
            {
                "Guid" => valExpr + ".ToString()",
                "DateTime" when canExtWrite => "__FormatCore_DateTime(" + valExpr + ")",
                "DateTimeOffset" when canExtWrite => "__FormatCore_DateTimeOffset(" + valExpr + ")",
                "TimeSpan" when canExtWrite => "__FormatCore_TimeSpan(" + valExpr + ")",
                "Half" when canExtFastWrite => "__FormatCore_Half(" + valExpr + ")",
                "Int128" or "UInt128" => valExpr + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)",
                "DateOnly" => valExpr + ".ToString(\"yyyy-MM-dd\", global::System.Globalization.CultureInfo.InvariantCulture)",
                "TimeOnly" => valExpr + ".ToString(\"HH:mm:ss.fffffff\", global::System.Globalization.CultureInfo.InvariantCulture)",
                "Version" => valExpr + ".ToString()",
                _ => null,
            };
        }
        return null;
    }

    private static void AppendCoreWriteFormattedAttribute(SourceWriter w, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string attrName, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumAttr && enumAttr.TypeKind == TypeKind.Enum)
        {
            w.Append($"w.WriteAttributeString(null, {attrName}, string.Empty, __FormatEnum_{FastMethodName(enumAttr)}({valExpr}));");
        }
        else if (TryDirectFormattedExpr(coreAssembly, scalarType, valExpr) is { } formattedExpr)
        {
            w.Append($"w.WriteAttributeString(null, {attrName}, string.Empty, {formattedExpr});");
        }
        else
        {
            var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedAttribute(w, {attrName}, {valExpr}, typeof({actualFull}));");
        }
    }

    private static void AppendCoreWriteTextFormatted(SourceWriter w, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumText && enumText.TypeKind == TypeKind.Enum)
        {
            w.Append($"w.WriteString(__FormatEnum_{FastMethodName(enumText)}({valExpr}));");
        }
        else if (scalarType is INamedTypeSymbol segText && CoreAssemblyCache.Get(coreAssembly).IsArraySegmentByteType(segText))
        {
            w.Append($"w.WriteBase64({valExpr}.Array!, {valExpr}.Offset, {valExpr}.Count);");
        }
        else if (TryDirectFormattedExpr(coreAssembly, scalarType, valExpr) is { } formattedExpr)
        {
            w.Append($"w.WriteString({formattedExpr});");
        }
        else
        {
            var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.WriteTextFormatted(w, {valExpr}, typeof({actualFull}));");
        }
    }

    private sealed class DictCoreWritePlan
    {
        public int Id { get; }
        public FastDictionaryKind Kind { get; }
        public ITypeSymbol ValueType { get; }
        public string ParamDisplay { get; }
        public bool UsesQName { get; }
        public bool HasCyclicValue { get; }
        public bool NeedsDepthCheck { get; set; }
        public DictCoreWritePlan? InnerDictPlan { get; }

        public DictCoreWritePlan(int id, FastDictionaryKind kind, ITypeSymbol valueType, string paramDisplay, bool usesQName, bool hasCyclicValue, bool needsDepthCheck, DictCoreWritePlan? innerDictPlan)
        {
            Id = id;
            Kind = kind;
            ValueType = valueType;
            ParamDisplay = paramDisplay;
            UsesQName = usesQName;
            HasCyclicValue = hasCyclicValue;
            NeedsDepthCheck = needsDepthCheck;
            InnerDictPlan = innerDictPlan;
        }
    }

    private sealed class DictCoreWritePlanTable
    {
        private readonly Dictionary<string, DictCoreWritePlan> _byKey = [with(StringComparer.Ordinal)];
        public List<DictCoreWritePlan> Plans { get; } = [];

        private static string KeyFor(ITypeSymbol dictType) =>
            FormatTypeNoTupleNames(dictType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), includeNullable: true);

        public bool TryGet(ITypeSymbol dictType, out DictCoreWritePlan? plan) =>
            _byKey.TryGetValue(KeyFor(dictType), out plan);

        public static DictCoreWritePlanTable Build(
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> writeModels,
            List<ITypeSymbol> fastWriteRoots,
            HashSet<INamedTypeSymbol> qNameWriteModels,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            HashSet<INamedTypeSymbol>? coreCyclic = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
        {
            var table = new DictCoreWritePlanTable();

            void MarkDepthCheck(DictCoreWritePlan p)
            {
                for (DictCoreWritePlan? cur = p; cur is not null && !cur.NeedsDepthCheck; cur = cur.InnerDictPlan)
                    cur.NeedsDepthCheck = true;
            }

            DictCoreWritePlan Register(ITypeSymbol dictType, bool ownerIsCyclic)
            {
                string key = KeyFor(dictType);
                if (table._byKey.TryGetValue(key, out var existing))
                {
                    if (ownerIsCyclic)
                        MarkDepthCheck(existing);
                    return existing;
                }
                TryClassifyFastDictionary(coreAssembly, module, dictType, out var kind, out var valType);
                bool hasCyclic = coreCyclic is not null && RootContainsCyclicModel(coreAssembly, module, dictType, coreCyclic);
                bool needsDepth = hasCyclic || ownerIsCyclic;
                DictCoreWritePlan? innerPlan = TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _)
                    ? Register(valType, needsDepth)
                    : null;
                bool usesQName = RootUsesAnyQName(coreAssembly, module, dictType, qNameWriteModels);
                var plan = new DictCoreWritePlan(table.Plans.Count, kind, valType, key, usesQName, hasCyclic, needsDepth, innerPlan);
                table._byKey[key] = plan;
                table.Plans.Add(plan);
                return plan;
            }

            void ScanTypeForDicts(ITypeSymbol t, bool ownerIsCyclic)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, t, out _, out _))
                    Register(t, ownerIsCyclic);
                else if (TryClassifyFastCollection(coreAssembly, module, t, out _, out var it))
                    ScanTypeForDicts(it, ownerIsCyclic);
            }

            foreach (var m in writeModels)
            {
                bool ownerIsCyclic = coreCyclic is not null && coreCyclic.Contains(m);
                if (coreUnionPlans is not null && coreUnionPlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        ScanTypeForDicts(up.Cases[ci].NonNullCaseType, ownerIsCyclic);
                    continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter) continue;
                    if (elem.ChoicePlan is { } cp)
                    {
                        for (int bi = 0; bi < cp.Branches.Length; bi++)
                            ScanTypeForDicts(cp.Branches[bi].BranchType, ownerIsCyclic);
                    }
                    else
                    {
                        ScanTypeForDicts(elem.Type, ownerIsCyclic);
                        for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                            if (elem.ArrayItemRules[ri].ItemType is { } rt) ScanTypeForDicts(rt, ownerIsCyclic);
                    }
                }
            }
            foreach (var rootType in fastWriteRoots)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out _))
                    Register(rootType, ownerIsCyclic: false);
            }
            return table;
        }

        public void EmitHelpers(
            SourceWriter w,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> writeSet,
            HashSet<INamedTypeSymbol> qNameWriteModels,
            bool canDictKeyPolicy,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
            HashSet<INamedTypeSymbol>? coreCyclic = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
        {
            for (int i = 0; i < Plans.Count; i++)
                EmitHelper(w, Plans[i], coreAssembly, module, writeSet, qNameWriteModels, canDictKeyPolicy, contextType, corePolyPlans, coreCyclic, coreUnionPlans);
        }

        private static void EmitHelper(
            SourceWriter w,
            DictCoreWritePlan plan,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> writeSet,
            HashSet<INamedTypeSymbol> qNameWriteModels,
            bool canDictKeyPolicy,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
            HashSet<INamedTypeSymbol>? coreCyclic = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
        {
            using (w.Method($"private void __WriteCoreDict_{plan.Id.ToString(CultureInfo.InvariantCulture)}(global::CoreXml.CoreXmlWriter w, {plan.ParamDisplay} __dict, int __depth, bool ignoreNull, bool ignoreDefault{(plan.HasCyclicValue ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")}{(plan.UsesQName ? ", int __qBaseSyn" : "")})"))
            {
                if (plan.NeedsDepthCheck)
                    w.WriteLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                if (canDictKeyPolicy)
                {
                    w.WriteLine("var __kp = Options.DictionaryKeyPolicy;");
                    w.WriteLine("global::System.Collections.Generic.HashSet<string>? __seenKeys = null;");
                }
                using (w.ForEach("var __kv in __dict"))
                {
                    w.WriteLine("string __k = __kv.Key;");
                    if (canDictKeyPolicy)
                    {
                        if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
                        {
                            w.WriteLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                            w.WriteLine("else if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                        }
                        else
                        {
                            w.WriteLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                        }
                    }
                    else if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
                    {
                        w.WriteLine("if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                    }
                    if (plan.NeedsDepthCheck)
                        w.WriteLine("if (__depth + 1 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                    w.WriteCall("w.WriteStartElement", "\"Entry\"", "string.Empty");
                    w.WriteCall("w.WriteAttributeString", "null", "\"key\"", "string.Empty", "__k");
                    w.WriteLine("var __dv = __kv.Value;");

                    string qSynArg = plan.UsesQName ? "__qBaseSyn" : "0";
                    if (plan.InnerDictPlan is { } inner)
                    {
                        if (plan.NeedsDepthCheck)
                            w.WriteLine("if (__depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                        w.WriteLine("if (__dv is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, \"Value\", string.Empty);");
                        using (w.Else())
                        {
                            w.WriteCall("w.WriteStartElement", "\"Value\"", "string.Empty");
                            w.WriteLine($"__WriteCoreDict_{inner.Id}(w, __dv, __depth + 2, ignoreNull, ignoreDefault{(inner.HasCyclicValue ? ", ref __activeCycles" : "")}{(inner.UsesQName ? ", " + qSynArg : "")});");
                            w.WriteCall("w.WriteEndElement");
                        }
                    }
                    else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
                    {
                        bool isImm = colKind == FastCollectionKind.ImmutableArray;
                        bool isNullableImm = isImm && IsNullableValueType(plan.ValueType);
                        if (isImm && !isNullableImm)
                        {
                            w.WriteLine("if (__dv.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                            if (plan.NeedsDepthCheck)
                                w.WriteLine("if (__depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                            w.WriteCall("w.WriteStartElement", "\"Value\"", "string.Empty");
                            using (w.For("int __ci = 0; __ci < __dv.Length; __ci++"))
                            {
                                w.WriteLine("var __cit = __dv[__ci];");
                                EmitCoreWriteCollectionItem(w, coreAssembly, colItem, "__cit", "\"Item\"", "string.Empty", writeSet, qNameWriteModels, "d", depthExpr: "__depth + 3", qBaseSynExpr: qSynArg, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans, checkDepth: plan.NeedsDepthCheck);
                            }
                            w.WriteCall("w.WriteEndElement");
                        }
                        else
                        {
                            using (w.If("__dv is { } __cv"))
                            {
                                if (isImm)
                                    w.WriteLine("if (__cv.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                                if (plan.NeedsDepthCheck)
                                    w.WriteLine("if (__depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                                w.WriteCall("w.WriteStartElement", "\"Value\"", "string.Empty");
                                SourceWriter.BlockScope loopScope = colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray
                                    ? w.For("int __ci = 0; __ci < __cv.Length; __ci++")
                                    : colKind == FastCollectionKind.ExactList
                                        ? w.For("int __ci = 0; __ci < __cv.Count; __ci++")
                                        : w.ForEach("var __cit in __cv");
                                using (loopScope)
                                {
                                    if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray or FastCollectionKind.ExactList)
                                        w.WriteLine("var __cit = __cv[__ci];");
                                    EmitCoreWriteCollectionItem(w, coreAssembly, colItem, "__cit", "\"Item\"", "string.Empty", writeSet, qNameWriteModels, "d", depthExpr: "__depth + 3", qBaseSynExpr: qSynArg, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans, checkDepth: plan.NeedsDepthCheck);
                                }
                                w.WriteCall("w.WriteEndElement");
                            }
                            using (w.Else())
                            {
                                if (plan.NeedsDepthCheck)
                                    w.WriteLine("if (__depth + 2 >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
                                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, \"Value\", string.Empty);");
                            }
                        }
                    }
                    else
                    {
                        EmitCoreWriteCollectionItem(w, coreAssembly, plan.ValueType, "__dv", "\"Value\"", "string.Empty", writeSet, qNameWriteModels, "d", depthExpr: "__depth + 2", qBaseSynExpr: qSynArg, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans, checkDepth: plan.NeedsDepthCheck);
                    }
                    w.WriteCall("w.WriteEndElement");
                }
            }
        }
    }
}
