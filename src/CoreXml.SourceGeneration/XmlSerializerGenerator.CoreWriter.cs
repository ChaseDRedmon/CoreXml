using System.Globalization;
using System.Text;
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
        StringBuilder b,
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
                writeModels = writeModels.Where(m => !leafWriteModels.Contains(m)).ToList();
                var filteredSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
                fastWriteRoots = fastWriteRoots.Where(rt =>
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
                }).ToList();
                if (writeModels.Count == 0 && fastWriteRoots.Count == 0)
                    return;
            }
        }
        var corePolyPlans = FilterActivePolyPlans(activePolyWritePlans, writeModels);
        var coreUnionPlans = FilterActiveUnionPlans(coreAssembly, module, activeUnionWritePlans, writeModels);
        bool hasPolyWrite = corePolyPlans.Count > 0;
        bool hasUnionWrite = coreUnionPlans.Count > 0;
        bool hasChoiceOrArrayCol = choiceOrArrayColModels is { Count: > 0 };
        var coreCyclic = cyclicWriteModels ?? new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var corePolyAttrConflicts = polyAttrConflicts ?? new Dictionary<INamedTypeSymbol, string[]>(SymbolEqualityComparer.Default);
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var qNameWriteModels = ComputeModelsUsingAnyQName(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: corePolyPlans, unionPlans: coreUnionPlans);
        bool anyQNameRoot = fastWriteRoots.Exists(rt => RootUsesAnyQName(coreAssembly, module, rt, qNameWriteModels));
        var coreWriteEnums = CollectFastEnums(coreAssembly, module, writeModels, contextType, fastWriteRoots, coreUnionPlans);
        var dictCoreWritePlans = DictCoreWritePlanTable.Build(coreAssembly, module, writeModels, fastWriteRoots, qNameWriteModels, contextPreserveInitOnly, contextPropertyNamingPolicy, coreCyclic, coreUnionPlans);
        var arrayItemCoreWritePlans = ArrayItemPlanTable.Build(coreAssembly, module, writeModels, isRead: false, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, qNameModels: qNameWriteModels, cyclicWriteModels: coreCyclic);
        EmitCoreWriteEnumHelpers(b, coreWriteEnums);
        EmitCoreWriteScalarFormatHelpers(b, coreAssembly, module, writeModels, fastWriteRoots, coreUnionPlans);
        if (qNameWriteModels.Count > 0 || anyQNameRoot)
            EmitCoreWriteQNameHelpers(b);
        if (hasPolyWrite || hasUnionWrite || hasChoiceOrArrayCol)
            EmitCoreWritePolyHelpers(b);
        if (arrayItemCoreWritePlans.Levels.Count > 0)
            EmitArrayItemCoreWriteHelpers(b, arrayItemCoreWritePlans, coreAssembly, module, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextType);
        foreach (var m in writeModels)
        {
            if (coreUnionPlans.TryGetValue(m, out var up))
            {
                EmitUnionCoreWriteMethod(b, m, up, coreAssembly, module, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                continue;
            }
            if (!IsAbstractOrInterface(m))
            {
                int mIdx = modelIndexMap is not null && modelIndexMap.TryGetValue(m, out int foundIdx) ? foundIdx : 0;
                EmitCoreWriteModelMethod(b, coreAssembly, module, m, mIdx, writeSet, qNameWriteModels, leafConverters, dictCoreWritePlans, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, corePolyPlans, coreCyclic, arrayItemCoreWritePlans, coreUnionPlans, choiceOrArrayColModels);
            }
            if (corePolyPlans.TryGetValue(m, out var pp))
                EmitCoreWritePolyMethod(b, m, pp, coreAssembly, qNameWriteModels, coreCyclic);
        }
        dictCoreWritePlans.EmitHelpers(b, coreAssembly, module, writeSet, qNameWriteModels, canDictKeyPolicy, contextType, corePolyPlans, coreCyclic, coreUnionPlans);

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
                b.Append("private bool __TrySerializeCoreWriter_").Append(simple)
                    .Append("(in ").Append(full).AppendLine(" __v, global::CoreXml.CoreXmlWriter writer) {");
                b.Append("if (").Append(coreGuardExpr).AppendLine(") return false;");
                if (needsCycleGuard)
                    b.AppendLine("if (Options.IgnoreReferenceCycles) return false;");
                if (hasUnionCi)
                    b.AppendLine("if (Options.PropertyNameCaseInsensitive) return false;");
                if (corePolyAttrConflicts.TryGetValue(m, out var sConf))
                    EmitPolyAttrConflictCheck(b, sConf, "return false;");
                if (usesQName)
                    b.AppendLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                b.AppendLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                b.AppendLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
                if (modelsWithNonNullableImmutableArray.Contains(m))
                    b.AppendLine("if (__ignoreDefault) return false;");
                if (isCyclic)
                    b.AppendLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                if (isUnion)
                {
                    b.Append("__WriteCoreUnion_").Append(simple).Append("(writer, ").Append(Literal(rootName)).Append(", ").Append(Literal(rootNs))
                        .Append(", in __v, 0, __ignoreNull, __ignoreDefault")
                        .Append(isCyclic ? ", ref __activeCycles" : "")
                        .Append(usesQName ? ", 0" : "").AppendLine(");");
                }
                else
                {
                    b.Append("writer.WriteStartElement(").Append(Literal(rootName)).Append(", ").Append(Literal(rootNs)).AppendLine(");");
                    if (HasNonReadOnlyStructGetter(coreAssembly, m))
                    {
                        b.AppendLine("var __vc = __v;");
                        b.Append("__WriteCore_").Append(simple).Append("(writer, ref __vc, 0, __ignoreNull, __ignoreDefault")
                            .Append(isCyclic ? ", ref __activeCycles" : "")
                            .Append(usesQName ? ", 0" : "").AppendLine(");");
                    }
                    else
                    {
                        b.Append("__WriteCore_").Append(simple).Append("(writer, in __v, 0, __ignoreNull, __ignoreDefault")
                            .Append(isCyclic ? ", ref __activeCycles" : "")
                            .Append(usesQName ? ", 0" : "").AppendLine(");");
                    }
                    b.AppendLine("writer.WriteEndElement();");
                }
                b.AppendLine("return true; }");

                if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                {
                    b.Append("private bool __TrySerializeCoreWriterNull_").Append(simple)
                        .Append("(in ").Append(full).AppendLine("? __nv, global::CoreXml.CoreXmlWriter writer) {");
                    b.Append("if (").Append(coreGuardExpr).AppendLine(") return false;");
                    if (needsCycleGuard)
                        b.AppendLine("if (Options.IgnoreReferenceCycles) return false;");
                    if (hasUnionCi)
                        b.AppendLine("if (Options.PropertyNameCaseInsensitive) return false;");
                    if (corePolyAttrConflicts.TryGetValue(m, out var snConf))
                        EmitPolyAttrConflictCheck(b, snConf, "return false;");
                    b.Append("if (!__nv.HasValue) { global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, ")
                        .Append(Literal(rootName)).Append(", ").Append(Literal(rootNs)).AppendLine("); return true; }");
                    b.AppendLine("var __v = __nv.Value;");
                    b.Append("return __TrySerializeCoreWriter_").Append(simple).AppendLine("(in __v, writer); }");
                }
            }
        }

        var w = new SourceWriter(b);
        using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::CoreXml.CoreXmlWriter writer)"))
        {
            w.WriteThrowIfNull("writer");
            w.WriteIndented("if (").Append(coreGuardExpr).AppendLine(") return false;");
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
                            EmitPolyAttrConflictCheck(b, uConf, "return false;");
                        if (usesQName)
                            w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        if (!isStruct)
                            w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {SourceWriter.Literal(rootName)}, {SourceWriter.Literal(rootNs)}); return true; }}");
                        w.WriteLine($"if (value is not {full} __v) return false;");
                        if (isCyclic)
                            w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                        b.Append("__WriteCoreUnion_").Append(FastMethodName(m)).Append("(writer, ").Append(Literal(rootName)).Append(", ").Append(Literal(rootNs))
                            .Append(", ").Append(isStruct ? "in __v" : "__v").Append(", 0, __ignoreNull, __ignoreDefault")
                            .Append(isCyclic ? ", ref __activeCycles" : "")
                            .Append(usesQName ? ", 0" : "").AppendLine(");");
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
                                EmitPolyAttrConflictCheck(b, unConf, "return false;");
                            if (usesQName)
                                w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                            if (modelsWithNonNullableImmutableArray.Contains(m))
                                w.WriteLine("if (__ignoreDefault) return false;");
                            w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {SourceWriter.Literal(rootName)}, {SourceWriter.Literal(rootNs)}); return true; }}");
                            w.WriteLine($"if (value is not {full} __v) return false;");
                            if (isCyclic)
                                w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                            b.Append("__WriteCoreUnion_").Append(FastMethodName(m)).Append("(writer, ").Append(Literal(rootName)).Append(", ").Append(Literal(rootNs))
                                .Append(", in __v, 0, __ignoreNull, __ignoreDefault")
                                .Append(isCyclic ? ", ref __activeCycles" : "")
                                .Append(usesQName ? ", 0" : "").AppendLine(");");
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
                            EmitPolyAttrConflictCheck(b, pConf, "return false;");
                        if (usesQName)
                            w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {SourceWriter.Literal(rootName)}, {SourceWriter.Literal(rootNs)}); return true; }}");
                        w.WriteLine($"if (value is not {full} __v) return false;");
                        EmitPolyWriteAllowlistCheck(b, m, rootPolyPlan, "__v", "return false;");
                        if (isCyclic)
                            w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                        b.Append("__WriteCorePoly_").Append(FastMethodName(m)).Append("(writer, ").Append(Literal(rootName)).Append(", ").Append(Literal(rootNs))
                            .Append(", __v, 0, __ignoreNull, __ignoreDefault, true")
                            .Append(isCyclic ? ", ref __activeCycles" : "")
                            .Append(usesQName ? ", 0" : "").AppendLine(");");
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
                        EmitPolyAttrConflictCheck(b, cConf, "return false;");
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
                    w.WriteCall("writer.WriteStartElement", SourceWriter.Literal(rootName), SourceWriter.Literal(rootNs));
                    b.Append("__WriteCore_").Append(FastMethodName(m)).Append("(writer, ").Append(valArg).Append(", 0, __ignoreNull, __ignoreDefault")
                        .Append(isCyclic ? ", ref __activeCycles" : "")
                        .Append(usesQName ? ", 0" : "").AppendLine(");");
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
                            EmitPolyAttrConflictCheck(b, csConf, "return false;");
                        if (usesQName)
                            w.WriteLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        w.WriteLine($"if (value is null) {{ global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, {SourceWriter.Literal(rootName)}, {SourceWriter.Literal(rootNs)}); return true; }}");
                        w.WriteLine($"if (value is not {full} __v) return false;");
                        if (isCyclic)
                            w.WriteLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
                        w.WriteCall("writer.WriteStartElement", SourceWriter.Literal(rootName), SourceWriter.Literal(rootNs));
                        b.Append("__WriteCore_").Append(FastMethodName(m)).Append("(writer, ").Append(valArg).Append(", 0, __ignoreNull, __ignoreDefault")
                            .Append(isCyclic ? ", ref __activeCycles" : "")
                            .Append(usesQName ? ", 0" : "").AppendLine(");");
                        w.WriteCall("writer.WriteEndElement");
                        w.WriteReturn("true");
                    }
                }
            }

            foreach (var rootType in fastWriteRoots)
            {
                EmitCoreWriteRootDispatch(b, coreAssembly, module, rootType, writeSet, qNameWriteModels, modelsWithNonNullableImmutableArray, dictCoreWritePlans, contextType, corePolyPlans, coreCyclic, corePolyAttrConflicts, coreUnionPlans, unionCiCollisionWriteModels, choiceOrArrayColModels);
            }

            w.WriteReturn("false");
        }
    }

    private static void EmitCoreWriteQNameHelpers(StringBuilder b)
    {
        b.AppendLine("private static void __ValidateCoreQNameWrite(string localName, string ns, global::CoreXml.Xml10Edition edition) {");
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
        b.AppendLine("private static void __EnsureCoreQNamePrefix(global::CoreXml.CoreXmlWriter w, string ns, ref int synIdx) {");
        b.AppendLine("    if (ns.Length == 0 || w.LookupPrefix(ns) is not null) return;");
        b.AppendLine("    synIdx = checked(synIdx + 1);");
        b.AppendLine("    w.WriteAttributeString(\"xmlns\", \"q\" + synIdx.ToString(global::System.Globalization.CultureInfo.InvariantCulture), \"http://www.w3.org/2000/xmlns/\", ns);");
        b.AppendLine("}");
        b.AppendLine("private void __WriteCoreQNameElem(global::CoreXml.CoreXmlWriter w, string elemName, string elemNs, string localName, string ns, bool isEmpty, int qBaseSyn) {");
        b.AppendLine("    w.WriteStartElement(elemName, elemNs);");
        b.AppendLine("    if (!isEmpty) {");
        b.AppendLine("        __ValidateCoreQNameWrite(localName, ns, Options.XmlEdition);");
        b.AppendLine("        int __qLeaf = qBaseSyn;");
        b.AppendLine("        __EnsureCoreQNamePrefix(w, ns, ref __qLeaf);");
        b.AppendLine("        w.WriteQualifiedName(localName, ns);");
        b.AppendLine("    }");
        b.AppendLine("    w.WriteEndElement();");
        b.AppendLine("}");
        b.AppendLine("private void __WriteCoreQNameAttr(global::CoreXml.CoreXmlWriter w, string attrName, string localName, string ns, bool isEmpty, ref int synIdx) {");
        b.AppendLine("    if (isEmpty) { w.WriteAttributeString(null, attrName, string.Empty, string.Empty); return; }");
        b.AppendLine("    __ValidateCoreQNameWrite(localName, ns, Options.XmlEdition);");
        b.AppendLine("    __EnsureCoreQNamePrefix(w, ns, ref synIdx);");
        b.AppendLine("    w.WriteStartAttribute(null, attrName, string.Empty);");
        b.AppendLine("    w.WriteQualifiedName(localName, ns);");
        b.AppendLine("    w.WriteEndAttribute();");
        b.AppendLine("}");
        b.AppendLine("private void __WriteCoreQNameText(global::CoreXml.CoreXmlWriter w, string localName, string ns, bool isEmpty, ref int synIdx) {");
        b.AppendLine("    if (isEmpty) { w.WriteString(string.Empty); return; }");
        b.AppendLine("    __ValidateCoreQNameWrite(localName, ns, Options.XmlEdition);");
        b.AppendLine("    __EnsureCoreQNamePrefix(w, ns, ref synIdx);");
        b.AppendLine("    w.WriteQualifiedName(localName, ns);");
        b.AppendLine("}");
    }

    private static void EmitCoreWriteRootDispatch(
        StringBuilder b,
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
        b.Append("if (type == typeof(").Append(full).AppendLine(")) {");
        if (rootNeedsCycleGuard)
            b.AppendLine("if (Options.IgnoreReferenceCycles) return false;");
        if (rootHasUnionCi)
            b.AppendLine("if (Options.PropertyNameCaseInsensitive) return false;");
        if (rootConflicts is not null)
            EmitPolyAttrConflictCheck(b, rootConflicts, "return false;");
        if (rootUsesQName)
            b.AppendLine("if (writer.WriteState is not (global::CoreXml.CoreXmlWriteState.Start or global::CoreXml.CoreXmlWriteState.Prolog)) return false;");

        if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
        {
            var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
            if (itemUnwrapped is INamedTypeSymbol itemModel && modelsWithNonNullableImmutableArray.Contains(itemModel))
                b.AppendLine("if (__ignoreDefault) return false;");

            b.AppendLine("if (value is null) {");
            if (canBeNull)
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, ").Append(rootLit).AppendLine(", string.Empty); return true;");
            else
                b.AppendLine("return false;");
            b.AppendLine("}");

            var unwrappedCol = UnwrapNullable(coreAssembly, rootType);
            string colFull = unwrappedCol.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedNullableFormat);
            b.Append("if (value is not ").Append(colFull).AppendLine(" __vc) return false;");
            if (colKind == FastCollectionKind.ImmutableArray)
                b.AppendLine("if (__vc.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (rootIsCyclic)
                b.AppendLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            b.Append("writer.WriteStartElement(").Append(rootLit).AppendLine(", string.Empty);");

            if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
            {
                b.AppendLine("for (int __i = 0; __i < __vc.Length; __i++) {");
                b.AppendLine("var __it = __vc[__i];");
            }
            else if (colKind == FastCollectionKind.ExactList)
            {
                b.AppendLine("for (int __i = 0; __i < __vc.Count; __i++) {");
                b.AppendLine("var __it = __vc[__i];");
            }
            else
            {
                b.AppendLine("foreach (var __it in __vc) {");
            }

            EmitCoreWriteCollectionItem(b, coreAssembly, itemType, "__it", "\"Item\"", "string.Empty", writeSet, qNameWriteModels, "r",
                depthExpr: "1", writerVar: "writer", ignoreNullVar: "__ignoreNull", ignoreDefaultVar: "__ignoreDefault", qBaseSynExpr: "0", contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
            b.AppendLine("}");
            b.AppendLine("writer.WriteEndElement();");
            b.AppendLine("return true;");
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
                    b.AppendLine("if (__ignoreDefault) return false;");
                    break;
                }
            }
            b.AppendLine("if (value is null) {");
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, ").Append(rootLit).AppendLine(", string.Empty); return true;");
            b.AppendLine("}");
            b.Append("if (value is not ").Append(rootDictPlan.ParamDisplay).AppendLine(" __vd) return false;");
            if (rootDictPlan.HasCyclicValue)
                b.AppendLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
            b.Append("writer.WriteStartElement(").Append(rootLit).AppendLine(", string.Empty);");
            b.Append("__WriteCoreDict_").Append(rootDictPlan.Id).Append("(writer, __vd, 0, __ignoreNull, __ignoreDefault")
                .Append(rootDictPlan.HasCyclicValue ? ", ref __activeCycles" : "")
                .Append(rootDictPlan.UsesQName ? ", 0" : "").AppendLine(");");
            b.AppendLine("writer.WriteEndElement();");
            b.AppendLine("return true;");
        }
        else
        {
            var unwrapped = UnwrapNullable(coreAssembly, rootType);
            string unwrappedFull = FormatTypeNoTupleNames(unwrapped);
            var core = CoreAssemblyCache.Get(coreAssembly);
            b.AppendLine("if (value is null) {");
            if (canBeNull)
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(writer, ").Append(rootLit).AppendLine(", string.Empty); return true;");
            else
                b.AppendLine("return false;");
            b.AppendLine("}");
            if (unwrapped is INamedTypeSymbol ipRoot && core.IsIPAddressType(ipRoot))
            {
                b.AppendLine("if (value is not global::System.Net.IPAddress __sv || (value.GetType() != typeof(global::System.Net.IPAddress) && (!value.GetType().IsNested || value.GetType().DeclaringType != typeof(global::System.Net.IPAddress)))) return false;");
            }
            else
            {
                b.Append("if (value.GetType() != typeof(").Append(unwrappedFull).AppendLine(")) return false;");
                b.Append("var __sv = (").Append(unwrappedFull).AppendLine(")value;");
            }

            if (unwrapped.SpecialType == SpecialType.System_String)
            {
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(writer, ").Append(rootLit).AppendLine(", string.Empty, __sv, ignoreNull: false);");
            }
            else if (unwrapped is INamedTypeSymbol uriRoot && core.IsUriType(uriRoot))
            {
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(writer, ").Append(rootLit).AppendLine(", string.Empty, __sv.OriginalString, ignoreNull: false);");
            }
            else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
            {
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(writer, ").Append(rootLit).AppendLine(", string.Empty, __sv, ignoreNull: false);");
            }
            else if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
            {
                EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, "__sv", rootLit, "string.Empty", unwrappedFull, writerVar: "writer", qBaseSynExpr: "0");
            }
            b.AppendLine("return true;");
        }
        b.AppendLine("}");
    }

    private static void EmitCoreWriteModelMethod(
        StringBuilder b,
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
        b.Append("private void __WriteCore_").Append(FastMethodName(m))
            .Append("(global::CoreXml.CoreXmlWriter w, ").Append(paramMod).Append(full).Append(" v, int __depth, bool ignoreNull, bool ignoreDefault")
            .Append(isCyclic ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")
            .Append(usesQName ? ", int __qBaseSyn" : "").AppendLine(") {");
        if (isCyclic)
            b.AppendLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
        if (!isCyclic && modelHasChoiceOrArrayCol)
            b.AppendLine("global::System.Collections.Generic.List<object>? __activeCycles = null;");
        if (trackCycle)
        {
            b.AppendLine("__PushCoreCycle(ref __activeCycles, v);");
            b.AppendLine("try {");
        }
        if (usesQName)
            b.AppendLine("int __qSyn = __qBaseSyn;");

        // 1. Attributes first (ordered by [XmlPropertyOrder], preserving declaration order on ties)
        var attrMembers = GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
        for (int attrIdx = 0; attrIdx < attrMembers.Length; attrIdx++)
        {
            var attr = attrMembers[attrIdx];
            var propExpr = FormatFastMemberAccess(m, attr, "v");
            if (attr.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
            {
                b.Append("_ = ").Append(propExpr).AppendLine(";");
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
            string guardCond = nonNullGuard.Length > 0 ? " && (" + nonNullGuard + ")" : "";
            if (t.SpecialType == SpecialType.System_String)
            {
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(attrLocal).Append(") { ");
                if (nonNullGuard.Length > 0) b.Append("if (").Append(nonNullGuard).Append(") ");
                if (attr.IsXmlLanguage)
                {
                    b.Append("{ global::CoreXml.Internal.FastWriteValidation.Validate(").Append(attrLocal).Append("); ");
                    b.Append("w.WriteAttributeString(\"xml\", \"lang\", ").Append(Literal(ReservedXmlNamespace))
                        .Append(", ").Append(attrLocal).Append("); }");
                }
                else
                {
                    b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringAttribute(w, ")
                        .Append(attrName).Append(", ").Append(attrLocal).Append(");");
                }
                b.AppendLine(" }");
                if (isRequired)
                    b.Append("else { ").Append(reqNullThrow).AppendLine(" }");
            }
            else if (t is INamedTypeSymbol uriAttr && coreCache.IsUriType(uriAttr))
            {
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(attrLocal).Append(") { ");
                if (nonNullGuard.Length > 0) b.Append("if (").Append(nonNullGuard).Append(") ");
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringAttribute(w, ")
                    .Append(attrName).Append(", ").Append(attrLocal).AppendLine(".OriginalString); }");
                if (isRequired)
                    b.Append("else { ").Append(reqNullThrow).AppendLine(" }");
            }
            else if (t is INamedTypeSymbol qAttr && coreCache.IsQualifiedNameType(qAttr))
            {
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(attrLocal).Append(") { ");
                if (nonNullGuard.Length > 0) b.Append("if (").Append(nonNullGuard).Append(") ");
                b.Append("__WriteCoreQNameAttr(w, ").Append(attrName).Append(", ").Append(attrLocal).Append(".Name, ").Append(attrLocal).Append(".Namespace, ").Append(attrLocal).AppendLine(".IsEmpty, ref __qSyn); }");
                if (isRequired)
                    b.Append("else { ").Append(reqNullThrow).AppendLine(" }");
            }
            else if (canBeNull)
            {
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(attrLocal).Append(") { ");
                if (nonNullGuard.Length > 0) b.Append("if (").Append(nonNullGuard).Append(") ");
                EmitCoreWriteFormattedAttribute(b, coreAssembly, t, attrName, attrLocal);
                b.AppendLine(" }");
                if (isRequired)
                    b.Append("else { ").Append(reqNullThrow).AppendLine(" }");
            }
            else
            {
                if (nonNullGuard.Length == 0)
                {
                    EmitCoreWriteFormattedAttribute(b, coreAssembly, t, attrName, propExpr);
                    b.AppendLine();
                }
                else
                {
                    b.Append("var ").Append(attrLocal).Append(" = ").Append(propExpr).AppendLine(";");
                    b.Append("if (").Append(nonNullGuard).Append(") ");
                    EmitCoreWriteFormattedAttribute(b, coreAssembly, t, attrName, attrLocal);
                    b.AppendLine();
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
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx);");
                b.Append("else { ").Append(nullGetterThrow).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine("); }");
            }
            else if (tt is INamedTypeSymbol textUri && textCache.IsUriType(textUri))
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextString(w, __tx.OriginalString);");
                b.Append("else { ").Append(nullGetterThrow).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine("); }");
            }
            else if (tt is INamedTypeSymbol textQName && textCache.IsQualifiedNameType(textQName))
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) __WriteCoreQNameText(w, __tx.Name, __tx.Namespace, __tx.IsEmpty, ref __qSyn);");
                b.Append("else { ").Append(nullGetterThrow).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine("); }");
            }
            else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
            {
                b.Append("if (").Append(propExpr).AppendLine(" is { } __tx) global::CoreXml.Internal.CoreXmlFastHelper.WriteTextBase64(w, __tx);");
                b.Append("else { ").Append(nullGetterThrow).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine("); }");
            }
            else if (nullableVal)
            {
                if (tt is INamedTypeSymbol nullableEnumText && nullableEnumText.TypeKind == TypeKind.Enum &&
                    TryAnalyzeFastEnum(coreAssembly, nullableEnumText, out var enumTextPlan, contextType) &&
                    enumTextPlan is not null && enumTextPlan.CanFormatEmpty)
                {
                    string emptyMsg = Literal($"Empty nullable text '{textMemberName}' would read as null; use an element member.");
                    b.Append("if (").Append(propExpr).Append(" is { } __tx) { string __txs = __FormatEnum_")
                        .Append(FastMethodName(nullableEnumText)).Append("(__tx); if (__txs.Length == 0) throw new global::CoreXml.XmlProcessingException(")
                        .Append(emptyMsg).AppendLine("); w.WriteString(__txs); }");
                }
                else
                {
                    string? emptyCond = TryGetEmptyValueScalarCondition(coreAssembly, tt, "__tx");
                    if (emptyCond is not null)
                    {
                        string emptyMsg = Literal($"Empty nullable text '{textMemberName}' would read as null; use an element member.");
                        b.Append("if (").Append(propExpr).Append(" is { } __tx) { if (").Append(emptyCond)
                            .Append(") throw new global::CoreXml.XmlProcessingException(").Append(emptyMsg).Append("); ");
                        EmitCoreWriteTextFormatted(b, coreAssembly, tt, "__tx");
                        b.AppendLine(" }");
                    }
                    else
                    {
                        b.Append("if (").Append(propExpr).Append(" is { } __tx) ");
                        EmitCoreWriteTextFormatted(b, coreAssembly, tt, "__tx");
                        b.AppendLine();
                    }
                }
                if (tm.IsRequired)
                    b.Append("else { ").Append(nullGetterThrow).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine("); }");
                else if (nullGetterThrow.Length > 0)
                    b.Append("else { ").Append(nullGetterThrow).AppendLine("}");
            }
            else if (!tt.IsValueType)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __tx) ");
                EmitCoreWriteTextFormatted(b, coreAssembly, tt, "__tx");
                b.AppendLine();
                b.Append("else { ").Append(nullGetterThrow).Append("global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember(").Append(Literal(textMemberName)).AppendLine("); }");
            }
            else if (tt is INamedTypeSymbol memText && (textCache.IsMemoryByteType(memText) || textCache.IsReadOnlyMemoryByteType(memText)))
            {
                b.Append("{ var __tx = ").Append(propExpr).AppendLine("; w.WriteString(__tx.IsEmpty ? string.Empty : __FormatCore_Base64Memory(__tx)); }");
            }
            else if (tt is INamedTypeSymbol segText && textCache.IsArraySegmentByteType(segText))
            {
                b.Append("{ var __tx = ").Append(propExpr).AppendLine("; if (__tx.Count > 0) w.WriteBase64(__tx.Array!, __tx.Offset, __tx.Count); else w.WriteString(string.Empty); }");
            }
            else
            {
                EmitCoreWriteTextFormatted(b, coreAssembly, tt, propExpr);
                b.AppendLine();
            }
            b.AppendLine("}");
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
            EmitCoreWriteElementProperty(b, coreAssembly, module, m, modelIndex, elem, i, propExpr, writeSet, qNameWriteModels, leafConverters, dictCoreWritePlans, canUsePropItem, suffix, usesQName ? "__qSyn" : "0", contextType, corePolyPlans, coreCyclic, arrayItemCoreWritePlans, coreUnionPlans, ownerHasActiveCycles);
        }

        if (trackCycle)
            b.AppendLine("} finally { __PopCoreCycle(__activeCycles); }");
        b.AppendLine("}");
    }

    private static void EmitCoreWriteNullElement(StringBuilder b, in FastMember member, string elemName, string elemNs, string writerVar = "w")
    {
        string? cond = ElementNullWriteCondition(member);
        if (cond is null) return;
        if (cond.Length > 0)
            b.Append("if (").Append(cond).AppendLine(") {");
        if (!member.IsGetNullable)
            b.Append("if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException(")
                .Append(Literal($"Member '{member.XmlName}' does not allow a null getter result.")).AppendLine(");");
        b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
        if (cond.Length > 0)
            b.AppendLine("}");
    }

    private static void EmitCoreInvokeLeafConverterWrite(StringBuilder b, LeafConverterEntry lcEntry, string nonNullValExpr)
    {
        b.Append("global::CoreXml.Internal.FastConverterBridge.WriteCoreLeafWithConverter(w, ")
            .Append(lcEntry.AccessExpr).Append(", ").Append(nonNullValExpr).AppendLine(", __depth + 1, Options);");
    }

    private static void EmitCoreWriteElementProperty(
        StringBuilder b,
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
            b.Append("_ = ").Append(propExpr).AppendLine(";");
            return;
        }
        if (member.IsChoice)
        {
            EmitChoiceCoreWriteMember(b, coreAssembly, module, model, modelIndex, member, memberIndex, writeSet, qNameWriteModels, dictCoreWritePlans, corePolyPlans, coreUnionPlans, coreCyclic, ownerHasActiveCycles, qBaseSynExpr, contextType);
            return;
        }
        if (member.HasComplexArrayRules && arrayItemCoreWritePlans is not null && arrayItemCoreWritePlans.TryGet(model, member.Symbol, out var arrLevel) && arrLevel is not null)
        {
            EmitArrayItemCoreWriteMember(b, model, member, memberIndex, arrLevel, ownerHasActiveCycles, qBaseSynExpr);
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

        // Leaf [XmlConverter] element
        if (member.IsLeafConverter && leafConverters.TryGetForMember(member.Symbol, type, out var lcEntry) && lcEntry is not null)
        {
            string local = "__lc" + suffix;
            if (canBeNull)
            {
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(local).AppendLine(") {");
                string nonNullGuard = WriteElementNonNullDefaultGuard(member, local, unwrapped as INamedTypeSymbol, canBeNull: true);
                if (nonNullGuard.Length > 0)
                    b.Append("if (").Append(nonNullGuard).AppendLine(") {");
                b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
                EmitCoreInvokeLeafConverterWrite(b, lcEntry, local);
                b.AppendLine("w.WriteEndElement();");
                if (nonNullGuard.Length > 0)
                    b.AppendLine("}");
                b.AppendLine("} else {");
                EmitCoreWriteNullElement(b, member, elemName, elemNs);
                b.AppendLine("}");
            }
            else
            {
                string fullType = FormatTypeNoTupleNames(type);
                b.Append("{ var ").Append(local).Append(" = ").Append(propExpr).AppendLine(";");
                string condExpr = "";
                if (writeMode is GenIgnoreWriteMode.WhenWritingDefault or GenIgnoreWriteMode.Inherit)
                {
                    string notDef = member.HasDefaultValue && !member.DefaultValue.IsNull
                        ? "!(" + member.DefaultValue.MatchCondition(local) + ")"
                        : "!global::System.Collections.Generic.EqualityComparer<" + fullType + ">.Default.Equals(default, " + local + ")";
                    condExpr = writeMode == GenIgnoreWriteMode.WhenWritingDefault ? notDef : "!ignoreDefault || " + notDef;
                }
                if (condExpr.Length > 0)
                    b.Append("if (").Append(condExpr).AppendLine(") {");
                b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
                EmitCoreInvokeLeafConverterWrite(b, lcEntry, local);
                b.AppendLine("w.WriteEndElement();");
                if (condExpr.Length > 0)
                    b.AppendLine("}");
                b.AppendLine("}");
            }
            return;
        }

        // Scalar element
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            if (member.IsGetNullable && !member.HasDefaultValue)
            {
                bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
                bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;
                string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append(", ").Append(ignoreNullArg).AppendLine(");");
            }
            else
            {
                string local = "__s" + suffix;
                string nonNullGuard = WriteElementNonNullDefaultGuard(member, local, unwrapped as INamedTypeSymbol, canBeNull: true);
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(local).AppendLine(") {");
                if (nonNullGuard.Length > 0) b.Append("if (").Append(nonNullGuard).Append(") ");
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(local).AppendLine(", ignoreNull: false);");
                b.AppendLine("} else {");
                EmitCoreWriteNullElement(b, member, elemName, elemNs);
                b.AppendLine("}");
            }
            return;
        }
        if (unwrapped is INamedTypeSymbol uriElem && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriElem))
        {
            if (member.IsGetNullable && !member.HasDefaultValue)
            {
                bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
                bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;
                string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append("?.OriginalString, ").Append(ignoreNullArg).AppendLine(");");
            }
            else
            {
                string local = "__s" + suffix;
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(local).Append(") global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(w, ")
                    .Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(local).AppendLine(".OriginalString, ignoreNull: false);");
                b.AppendLine("else {");
                EmitCoreWriteNullElement(b, member, elemName, elemNs);
                b.AppendLine("}");
            }
            return;
        }
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            if (member.IsGetNullable && !member.HasDefaultValue)
            {
                bool neverIgnore = writeMode == GenIgnoreWriteMode.NeverIgnore;
                bool omitNull = writeMode is GenIgnoreWriteMode.WhenWritingNull or GenIgnoreWriteMode.WhenWritingDefault;
                string ignoreNullArg = neverIgnore ? "false" : omitNull ? "true" : "ignoreNull";
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(propExpr).Append(", ").Append(ignoreNullArg).AppendLine(");");
            }
            else
            {
                string local = "__s" + suffix;
                b.Append("if (").Append(propExpr).Append(" is { } ").Append(local).Append(") global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(w, ")
                    .Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(local).AppendLine(", ignoreNull: false);");
                b.AppendLine("else {");
                EmitCoreWriteNullElement(b, member, elemName, elemNs);
                b.AppendLine("}");
            }
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            EmitCoreWriteScalarValue(b, coreAssembly, namedScalar, nullableVal, propExpr, elemName, elemNs, suffix, member, qBaseSynExpr: qBaseSynExpr);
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
                    b.Append("{ var __m").Append(suffix).Append(" = ").Append(propExpr).AppendLine(";");
                    b.Append("__WriteCoreUnion_").Append(FastMethodName(namedModel)).Append("(w, ").Append(elemName).Append(", ").Append(elemNs)
                        .Append(", in __m").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault").Append(cycleArg).Append(qArg).AppendLine(");");
                    b.AppendLine("}");
                }
                else
                {
                    b.Append("if (").Append(propExpr).Append(" is { } __m").Append(suffix).AppendLine(") {");
                    b.Append("__WriteCoreUnion_").Append(FastMethodName(namedModel)).Append("(w, ").Append(elemName).Append(", ").Append(elemNs)
                        .Append(", ").Append(nestedIsStruct ? "in " : "").Append("__m").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault").Append(cycleArg).Append(qArg).AppendLine(");");
                    b.AppendLine("} else {");
                    EmitCoreWriteNullElement(b, member, elemName, elemNs);
                    b.AppendLine("}");
                }
                return;
            }
            if (nestedIsPoly)
            {
                b.Append("if (").Append(propExpr).Append(" is { } __m").Append(suffix).AppendLine(") {");
                b.AppendLine("if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                b.Append("__WriteCorePoly_").Append(FastMethodName(namedModel)).Append("(w, ").Append(elemName).Append(", ").Append(elemNs)
                    .Append(", __m").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault, false").Append(cycleArg).Append(qArg).AppendLine(");");
                b.AppendLine("} else {");
                if (IsAbstractOrInterface(namedModel))
                {
                    b.AppendLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                else
                {
                    b.Append("if (((global::System.Object)__m").Append(suffix).Append(").GetType() != typeof(").Append(full).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
                    b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append("(w, __m").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault").Append(cycleArg).Append(qArg).AppendLine(");");
                    b.AppendLine("w.WriteEndElement();");
                }
                b.AppendLine("}");
                b.AppendLine("} else {");
                EmitCoreWriteNullElement(b, member, elemName, elemNs);
                b.AppendLine("}");
                return;
            }
            if (nestedIsStruct && !nullableVal)
            {
                b.Append("{ var __m").Append(suffix).Append(" = ").Append(propExpr).AppendLine(";");
                b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
                b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append("(w, ").Append(argPrefix).Append("__m").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault")
                    .Append(cycleArg).Append(qArg).AppendLine(");");
                b.AppendLine("w.WriteEndElement();");
                b.AppendLine("}");
            }
            else
            {
                b.Append("if (").Append(propExpr).Append(" is { } __m").Append(suffix).AppendLine(") {");
                if (!nestedIsStruct)
                    b.Append("if (((global::System.Object)__m").Append(suffix).Append(").GetType() != typeof(").Append(full).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
                b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append("(w, ").Append(argPrefix).Append("__m").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault")
                    .Append(cycleArg).Append(qArg).AppendLine(");");
                b.AppendLine("w.WriteEndElement();");
                b.AppendLine("} else {");
                EmitCoreWriteNullElement(b, member, elemName, elemNs);
                b.AppendLine("}");
            }
            return;
        }

        // Dictionary property
        if (dictCoreWritePlans.TryGet(type, out var dictPlan) && dictPlan is not null)
        {
            b.Append("if (").Append(propExpr).Append(" is { } __d").Append(suffix).AppendLine(") {");
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            b.Append("__WriteCoreDict_").Append(dictPlan.Id).Append("(w, __d").Append(suffix).Append(", __depth + 1, ignoreNull, ignoreDefault")
                .Append(dictPlan.HasCyclicValue ? ", ref __activeCycles" : "")
                .Append(dictPlan.UsesQName ? ", " + qBaseSynExpr : "").AppendLine(");");
            b.AppendLine("w.WriteEndElement();");
            b.AppendLine("} else {");
            EmitCoreWriteNullElement(b, member, elemName, elemNs);
            b.AppendLine("}");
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

        if (colKind == FastCollectionKind.ImmutableArray && !nullableVal)
        {
            b.Append("{ var __c").Append(suffix).Append(" = ").Append(propExpr).AppendLine(";");
            b.Append("if (__c").Append(suffix).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            if (!isUnwrapped)
                b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Length; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
            EmitCoreWriteCollectionItem(b, coreAssembly, itemType, "__it" + suffix, itemName, itemNs, writeSet, qNameWriteModels, suffix, depthExpr: isUnwrapped ? "__depth + 1" : "__depth + 2", qBaseSynExpr: qBaseSynExpr, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
            b.AppendLine("}");
            if (!isUnwrapped)
                b.AppendLine("w.WriteEndElement();");
            b.AppendLine("}");
            return;
        }

        b.Append("if (").Append(propExpr).Append(" is { } __c").Append(suffix).AppendLine(") {");
        if (colKind == FastCollectionKind.ImmutableArray)
            b.Append("if (__c").Append(suffix).AppendLine(".IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
        if (!isUnwrapped)
        {
            b.Append("w.WriteStartElement(").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
        }

        if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
        {
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Length; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
        }
        else if (colKind == FastCollectionKind.ExactList)
        {
            b.Append("for (int __i").Append(suffix).Append(" = 0; __i").Append(suffix).Append(" < __c").Append(suffix).Append(".Count; __i").Append(suffix).AppendLine("++) {");
            b.Append("var __it").Append(suffix).Append(" = __c").Append(suffix).Append("[__i").Append(suffix).AppendLine("];");
        }
        else
        {
            b.Append("foreach (var __it").Append(suffix).Append(" in __c").Append(suffix).AppendLine(") {");
        }

        EmitCoreWriteCollectionItem(b, coreAssembly, itemType, "__it" + suffix, itemName, itemNs, writeSet, qNameWriteModels, suffix, depthExpr: isUnwrapped ? "__depth + 1" : "__depth + 2", qBaseSynExpr: qBaseSynExpr, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
        b.AppendLine("}");

        if (!isUnwrapped)
        {
            b.AppendLine("w.WriteEndElement();");
        }
        if (isUnwrapped)
        {
            b.Append('}');
            EmitUnwrappedNullGuard(b, member);
            b.AppendLine();
        }
        else
        {
            b.AppendLine("} else {");
            EmitCoreWriteNullElement(b, member, elemName, elemNs);
            b.AppendLine("}");
        }
    }

    private static void EmitCoreWriteCollectionItem(
        StringBuilder b,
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
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        bool nullableVal = IsNullableValueType(itemType);

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine(", ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol uriItem && CoreAssemblyCache.Get(coreAssembly).IsUriType(uriItem))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteStringElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine("?.OriginalString, ignoreNull: false);");
            return;
        }
        if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBase64Element(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).Append(", ").Append(itemExpr).AppendLine(", ignoreNull: false);");
            return;
        }
        if (unwrapped is INamedTypeSymbol namedScalar && IsWriteSupportedScalarOrEnum(coreAssembly, namedScalar, extendedWriteScalars: true, contextType))
        {
            EmitCoreWriteScalarValue(b, coreAssembly, namedScalar, nullableVal, itemExpr, itemName, itemNs, suffix + "i", GenIgnoreWriteMode.NeverIgnore, writerVar, qBaseSynExpr);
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
                    b.Append("{ var __itVal").Append(suffix).Append(" = ").Append(itemExpr).AppendLine(";");
                    b.Append("__WriteCoreUnion_").Append(FastMethodName(namedModel)).Append('(').Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs)
                        .Append(", in __itVal").Append(suffix).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                        .Append(cycleArg).Append(qArg).AppendLine(");");
                    b.AppendLine("}");
                }
                else if (itemIsStruct)
                {
                    b.Append("if (").Append(itemExpr).Append(" is { } __itVal").Append(suffix).Append(") __WriteCoreUnion_").Append(FastMethodName(namedModel))
                        .Append('(').Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs)
                        .Append(", in __itVal").Append(suffix).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                        .Append(cycleArg).Append(qArg).AppendLine(");");
                    b.Append("else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                }
                else
                {
                    b.Append("if (").Append(itemExpr).Append(" is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                    b.Append("else __WriteCoreUnion_").Append(FastMethodName(namedModel))
                        .Append('(').Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs)
                        .Append(", ").Append(itemExpr).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                        .Append(cycleArg).Append(qArg).AppendLine(");");
                }
                return;
            }
            if (itemIsPoly)
            {
                b.Append("if (").Append(itemExpr).Append(" is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                b.AppendLine("else if (Options.UseXsiTypeDiscriminator || Options.TypeDiscriminatorAttribute is not null) {");
                b.Append("__WriteCorePoly_").Append(FastMethodName(namedModel)).Append('(').Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs)
                    .Append(", ").Append(itemExpr).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar).Append(", false")
                    .Append(cycleArg).Append(qArg).AppendLine(");");
                b.AppendLine("} else {");
                if (IsAbstractOrInterface(namedModel))
                {
                    b.AppendLine("global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                else
                {
                    b.Append("if (((global::System.Object)").Append(itemExpr).Append(").GetType() != typeof(").Append(full).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                    b.Append(writerVar).Append(".WriteStartElement(").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                    b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append('(').Append(writerVar).Append(", ").Append(itemExpr).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                        .Append(cycleArg).Append(qArg).AppendLine(");");
                    b.Append(writerVar).AppendLine(".WriteEndElement();");
                }
                b.AppendLine("}");
                return;
            }
            if (itemIsStruct && !nullableVal)
            {
                b.Append("{ var __itVal").Append(suffix).Append(" = ").Append(itemExpr).AppendLine(";");
                b.Append(writerVar).Append(".WriteStartElement(").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append('(').Append(writerVar).Append(", ").Append(argPrefix).Append("__itVal").Append(suffix).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                    .Append(cycleArg).Append(qArg).AppendLine(");");
                b.Append(writerVar).AppendLine(".WriteEndElement();");
                b.AppendLine("}");
            }
            else if (itemIsStruct)
            {
                b.Append("if (").Append(itemExpr).Append(" is { } __itVal").Append(suffix).AppendLine(") {");
                b.Append(writerVar).Append(".WriteStartElement(").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append('(').Append(writerVar).Append(", ").Append(argPrefix).Append("__itVal").Append(suffix).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                    .Append(cycleArg).Append(qArg).AppendLine(");");
                b.Append(writerVar).AppendLine(".WriteEndElement();");
                b.Append("} else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
            }
            else
            {
                b.Append("if (").Append(itemExpr).Append(" is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                b.AppendLine("else {");
                b.Append("if (((global::System.Object)").Append(itemExpr).Append(").GetType() != typeof(").Append(full).AppendLine(")) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                b.Append(writerVar).Append(".WriteStartElement(").Append(itemName).Append(", ").Append(itemNs).AppendLine(");");
                b.Append("__WriteCore_").Append(FastMethodName(namedModel)).Append('(').Append(writerVar).Append(", ").Append(itemExpr).Append(", ").Append(depthExpr).Append(", ").Append(ignoreNullVar).Append(", ").Append(ignoreDefaultVar)
                    .Append(cycleArg).Append(qArg).AppendLine(");");
                b.Append(writerVar).AppendLine(".WriteEndElement();");
                b.AppendLine("}");
            }
        }
    }

    private static void EmitCoreWriteScalarValue(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol namedScalar,
        bool nullableVal,
        string expr,
        string elemName,
        string elemNs,
        string suffix,
        in FastMember member,
        string writerVar = "w",
        string qBaseSynExpr = "0")
    {
        var full = namedScalar.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (nullableVal || !namedScalar.IsValueType)
        {
            string local = "__s" + suffix;
            string nonNullGuard = WriteElementNonNullDefaultGuard(member, local, namedScalar, canBeNull: true);
            b.Append("if (").Append(expr).Append(" is { } ").Append(local).AppendLine(") {");
            if (nonNullGuard.Length > 0)
                b.Append("if (").Append(nonNullGuard).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, local, elemName, elemNs, full, writerVar, qBaseSynExpr);
            if (nonNullGuard.Length > 0)
                b.AppendLine("}");
            b.AppendLine("} else {");
            EmitCoreWriteNullElement(b, member, elemName, elemNs, writerVar);
            b.AppendLine("}");
            return;
        }

        string nonNullValLocal = "__s" + suffix;
        string condExpr = WriteElementNonNullDefaultGuard(member, nonNullValLocal, namedScalar, canBeNull: false);
        if (condExpr.Length > 0)
        {
            b.Append("var ").Append(nonNullValLocal).Append(" = ").Append(expr).AppendLine(";");
            b.Append("if (").Append(condExpr).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, nonNullValLocal, elemName, elemNs, full, writerVar, qBaseSynExpr);
            b.AppendLine("}");
        }
        else
        {
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, expr, elemName, elemNs, full, writerVar, qBaseSynExpr);
        }
    }

    private static void EmitCoreWriteScalarValue(
        StringBuilder b,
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
        string nilGuard = neverIgnore ? "else " : "else if (!ignoreNull) ";

        if (nullableVal || !namedScalar.IsValueType)
        {
            b.Append("if (").Append(expr).Append(" is { } __s").Append(suffix).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, "__s" + suffix, elemName, elemNs, full, writerVar, qBaseSynExpr);
            if (!omitNull)
            {
                b.Append("} ").Append(nilGuard).Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).AppendLine(");");
            }
            else
            {
                b.AppendLine("}");
            }
            return;
        }

        if (writeMode == GenIgnoreWriteMode.WhenWritingDefault)
        {
            string local = "__s" + suffix;
            b.Append("var ").Append(local).Append(" = ").Append(expr).AppendLine(";");
            b.Append("if (").Append(NonDefaultCondition(local, namedScalar)).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, local, elemName, elemNs, full, writerVar, qBaseSynExpr);
            b.AppendLine("}");
        }
        else if (writeMode == GenIgnoreWriteMode.Inherit)
        {
            string local = "__s" + suffix;
            b.Append("var ").Append(local).Append(" = ").Append(expr).AppendLine(";");
            b.Append("if (!ignoreDefault || ").Append(NonDefaultCondition(local, namedScalar)).AppendLine(") {");
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, local, elemName, elemNs, full, writerVar, qBaseSynExpr);
            b.AppendLine("}");
        }
        else
        {
            EmitCoreWriteDirectScalar(b, coreAssembly, namedScalar, expr, elemName, elemNs, full, writerVar, qBaseSynExpr);
        }
    }

    private static void EmitCoreWriteScalarFormatHelpers(
        StringBuilder b,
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

        static void EmitBufHelper(StringBuilder sb, string helperName, string paramType)
        {
            sb.Append("private static string ").Append(helperName).Append('(').Append(paramType).AppendLine(" v) {");
            sb.AppendLine("global::CoreXml.Internal.StackBuffer64<byte> __buf = default;");
            sb.AppendLine("var __sb = new global::CoreXml.Internal.FastUtf8Buffer(__buf.AsSpan());");
            sb.AppendLine("try { __sb.WriteFormat(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            sb.AppendLine("}");
        }

        bool canExtWrite = CanEmitExtendedWriteScalars(coreAssembly);
        bool canExtFastWrite = cache.CanEmitExtendedFastWriteScalars;
        if (needSingle && canExtWrite) EmitBufHelper(b, "__FormatCore_Single", "float");
        if (needDouble) EmitBufHelper(b, "__FormatCore_Double", "double");
        if (needDateTime && canExtWrite) EmitBufHelper(b, "__FormatCore_DateTime", "global::System.DateTime");
        if (needDateTimeOffset && canExtWrite) EmitBufHelper(b, "__FormatCore_DateTimeOffset", "global::System.DateTimeOffset");
        if (needTimeSpan && canExtWrite) EmitBufHelper(b, "__FormatCore_TimeSpan", "global::System.TimeSpan");
        if (needHalf && canExtFastWrite) EmitBufHelper(b, "__FormatCore_Half", "global::System.Half");
        if (needHexBinary)
        {
            b.AppendLine("private static string __FormatCore_HexBinary(global::CoreXml.XmlHexBinary v) {");
            b.AppendLine("string s = global::System.Convert.ToHexString(v.Bytes.Span);");
            b.AppendLine("if (global::System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager<byte, global::System.Buffers.MemoryManager<byte>>(v.Bytes, out var __mgr)) global::System.GC.KeepAlive(__mgr);");
            b.AppendLine("return s;");
            b.AppendLine("}");
        }
        if (needBase64Mem)
        {
            b.AppendLine("private static string __FormatCore_Base64Memory(global::System.ReadOnlyMemory<byte> v) {");
            b.AppendLine("string s = global::System.Convert.ToBase64String(v.Span);");
            b.AppendLine("if (global::System.Runtime.InteropServices.MemoryMarshal.TryGetMemoryManager<byte, global::System.Buffers.MemoryManager<byte>>(v, out var __mgr)) global::System.GC.KeepAlive(__mgr);");
            b.AppendLine("return s;");
            b.AppendLine("}");
        }
        if (needExtNumeric && canExtFastWrite)
        {
            b.AppendLine("private static string __FormatCore_ExtendedNumeric<T>(T v) where T : struct {");
            b.AppendLine("global::CoreXml.Internal.StackBuffer64<byte> __buf = default;");
            b.AppendLine("var __sb = new global::CoreXml.Internal.FastUtf8Buffer(__buf.AsSpan());");
            b.AppendLine("try { __sb.WriteExtendedNumeric(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            b.AppendLine("}");
        }
        if (needRune)
        {
            b.AppendLine("private static string __FormatCore_Rune(global::System.Text.Rune v) {");
            b.AppendLine("int __cp = v.Value;");
            b.AppendLine("if ((__cp < 0x20 && __cp is not (0x09 or 0x0A or 0x0D)) || __cp is 0xFFFE or 0xFFFF)");
            b.AppendLine("    throw new global::CoreXml.XmlProcessingException(\"The Rune value is not a valid XML 1.0 character.\");");
            b.AppendLine("return v.ToString();");
            b.AppendLine("}");
        }
        if (needComplex && cache.CanEmitModernBclFastWriteScalars)
        {
            b.AppendLine("private static string __FormatCore_Complex(global::System.Numerics.Complex v) {");
            b.AppendLine("global::CoreXml.Internal.StackBuffer128<byte> __buf = default;");
            b.AppendLine("var __sb = new global::CoreXml.Internal.FastUtf8Buffer(__buf.AsSpan());");
            b.AppendLine("try { __sb.WriteFormat(v); return __sb.ToUtf16String(); } finally { __sb.Dispose(); }");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreWriteDirectScalar(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol namedScalar, string valExpr, string elemName, string elemNs, string full, string writerVar = "w", string qBaseSynExpr = "0")
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append("{ string __es = __FormatEnum_").Append(FastMethodName(namedScalar)).Append('(').Append(valExpr)
                .Append("); ").Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); if (__es.Length > 0) ").Append(writerVar).Append(".WriteString(__es); ").Append(writerVar).AppendLine(".WriteEndElement(); }");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteInt32Element(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteInt64Element(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteBooleanElement(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteDecimalElement(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).AppendLine(");");
                return;
        }
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsXmlHexBinaryType(namedScalar))
        {
            b.Append("{ var __hx = ").Append(valExpr).Append("; ").Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); if (!__hx.Bytes.IsEmpty) ").Append(writerVar).Append(".WriteString(__FormatCore_HexBinary(__hx)); ").Append(writerVar).AppendLine(".WriteEndElement(); }");
            return;
        }
        if (cache.IsMemoryByteType(namedScalar) || cache.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append("{ var __bm = ").Append(valExpr).Append("; ").Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); if (!__bm.IsEmpty) ").Append(writerVar).Append(".WriteString(__FormatCore_Base64Memory(__bm)); ").Append(writerVar).AppendLine(".WriteEndElement(); }");
            return;
        }
        if (cache.IsArraySegmentByteType(namedScalar))
        {
            b.Append("{ var __as = ").Append(valExpr).Append("; ").Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); if (__as.Count > 0) ").Append(writerVar).Append(".WriteBase64(__as.Array!, __as.Offset, __as.Count); ").Append(writerVar).AppendLine(".WriteEndElement(); }");
            return;
        }
        if (cache.IsCultureInfoType(namedScalar))
        {
            b.Append("{ string __cs = ").Append(valExpr).Append(".Name; ").Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); if (__cs.Length > 0) ").Append(writerVar).Append(".WriteString(__cs); ").Append(writerVar).AppendLine(".WriteEndElement(); }");
            return;
        }
        if (cache.IsTimeZoneInfoType(namedScalar))
        {
            b.Append("{ string __ts = ").Append(valExpr).Append(".Id; ").Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); if (__ts.Length > 0) ").Append(writerVar).Append(".WriteString(__ts); ").Append(writerVar).AppendLine(".WriteEndElement(); }");
            return;
        }
        if (cache.IsQualifiedNameType(namedScalar))
        {
            b.Append("{ var __qn = ").Append(valExpr).Append("; __WriteCoreQNameElem(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs)
                .Append(", __qn.Name, __qn.Namespace, __qn.IsEmpty, ").Append(qBaseSynExpr).AppendLine("); }");
            return;
        }
        if (TryDirectFormattedExpr(coreAssembly, namedScalar, valExpr) is { } directExpr)
        {
            b.Append(writerVar).Append(".WriteStartElement(").Append(elemName).Append(", ").Append(elemNs)
                .Append("); ").Append(writerVar).Append(".WriteString(").Append(directExpr).Append("); ").Append(writerVar).AppendLine(".WriteEndElement();");
            return;
        }
        b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedElement(").Append(writerVar).Append(", ").Append(elemName).Append(", ").Append(elemNs).Append(", ").Append(valExpr).Append(", typeof(").Append(full).AppendLine("));");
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

    private static void EmitCoreWriteFormattedAttribute(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string attrName, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumAttr && enumAttr.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteAttributeString(null, ").Append(attrName).Append(", string.Empty, __FormatEnum_")
                .Append(FastMethodName(enumAttr)).Append('(').Append(valExpr).Append("));");
        }
        else if (TryDirectFormattedExpr(coreAssembly, scalarType, valExpr) is { } formattedExpr)
        {
            b.Append("w.WriteAttributeString(null, ").Append(attrName).Append(", string.Empty, ").Append(formattedExpr).Append(");");
        }
        else
        {
            var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteFormattedAttribute(w, ")
                .Append(attrName).Append(", ").Append(valExpr).Append(", typeof(").Append(actualFull).Append("));");
        }
    }

    private static void EmitCoreWriteTextFormatted(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string valExpr)
    {
        if (scalarType is INamedTypeSymbol enumText && enumText.TypeKind == TypeKind.Enum)
        {
            b.Append("w.WriteString(__FormatEnum_").Append(FastMethodName(enumText)).Append('(').Append(valExpr).Append("));");
        }
        else if (scalarType is INamedTypeSymbol segText && CoreAssemblyCache.Get(coreAssembly).IsArraySegmentByteType(segText))
        {
            b.Append("w.WriteBase64(").Append(valExpr).Append(".Array!, ").Append(valExpr).Append(".Offset, ").Append(valExpr).Append(".Count);");
        }
        else if (TryDirectFormattedExpr(coreAssembly, scalarType, valExpr) is { } formattedExpr)
        {
            b.Append("w.WriteString(").Append(formattedExpr).Append(");");
        }
        else
        {
            var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.WriteTextFormatted(w, ")
                .Append(valExpr).Append(", typeof(").Append(actualFull).Append("));");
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
        public DictCoreWritePlan? InnerDictPlan { get; }

        public DictCoreWritePlan(int id, FastDictionaryKind kind, ITypeSymbol valueType, string paramDisplay, bool usesQName, bool hasCyclicValue, DictCoreWritePlan? innerDictPlan)
        {
            Id = id;
            Kind = kind;
            ValueType = valueType;
            ParamDisplay = paramDisplay;
            UsesQName = usesQName;
            HasCyclicValue = hasCyclicValue;
            InnerDictPlan = innerDictPlan;
        }
    }

    private sealed class DictCoreWritePlanTable
    {
        private readonly Dictionary<string, DictCoreWritePlan> _byKey = new(StringComparer.Ordinal);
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

            DictCoreWritePlan Register(ITypeSymbol dictType)
            {
                string key = KeyFor(dictType);
                if (table._byKey.TryGetValue(key, out var existing))
                    return existing;
                TryClassifyFastDictionary(coreAssembly, module, dictType, out var kind, out var valType);
                DictCoreWritePlan? innerPlan = TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _)
                    ? Register(valType)
                    : null;
                bool usesQName = RootUsesAnyQName(coreAssembly, module, dictType, qNameWriteModels);
                bool hasCyclic = coreCyclic is not null && RootContainsCyclicModel(coreAssembly, module, dictType, coreCyclic);
                var plan = new DictCoreWritePlan(table.Plans.Count, kind, valType, key, usesQName, hasCyclic, innerPlan);
                table._byKey[key] = plan;
                table.Plans.Add(plan);
                return plan;
            }

            void ScanTypeForDicts(ITypeSymbol t)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, t, out _, out _))
                    Register(t);
                else if (TryClassifyFastCollection(coreAssembly, module, t, out _, out var it))
                    ScanTypeForDicts(it);
            }

            foreach (var m in writeModels)
            {
                if (coreUnionPlans is not null && coreUnionPlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        ScanTypeForDicts(up.Cases[ci].NonNullCaseType);
                    continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter) continue;
                    if (elem.ChoicePlan is { } cp)
                    {
                        for (int bi = 0; bi < cp.Branches.Length; bi++)
                            ScanTypeForDicts(cp.Branches[bi].BranchType);
                    }
                    else
                    {
                        ScanTypeForDicts(elem.Type);
                        for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                            if (elem.ArrayItemRules[ri].ItemType is { } rt) ScanTypeForDicts(rt);
                    }
                }
            }
            foreach (var rootType in fastWriteRoots)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out _))
                    Register(rootType);
            }
            return table;
        }

        public void EmitHelpers(
            StringBuilder b,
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
                EmitHelper(b, Plans[i], coreAssembly, module, writeSet, qNameWriteModels, canDictKeyPolicy, contextType, corePolyPlans, coreCyclic, coreUnionPlans);
        }

        private static void EmitHelper(
            StringBuilder b,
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
            b.Append("private void __WriteCoreDict_").Append(plan.Id)
                .Append("(global::CoreXml.CoreXmlWriter w, ").Append(plan.ParamDisplay)
                .Append(" __dict, int __depth, bool ignoreNull, bool ignoreDefault")
                .Append(plan.HasCyclicValue ? ", ref global::System.Collections.Generic.List<object>? __activeCycles" : "")
                .Append(plan.UsesQName ? ", int __qBaseSyn" : "").AppendLine(") {");
            if (plan.HasCyclicValue)
                b.AppendLine("if (__depth >= 64) throw new global::CoreXml.XmlProcessingException(\"XML depth exceeds the limit of 64.\");");
            if (canDictKeyPolicy)
            {
                b.AppendLine("var __kp = Options.DictionaryKeyPolicy;");
                b.AppendLine("global::System.Collections.Generic.HashSet<string>? __seenKeys = null;");
            }
            b.AppendLine("foreach (var __kv in __dict) {");
            b.AppendLine("string __k = __kv.Key;");
            if (canDictKeyPolicy)
            {
                if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
                {
                    b.AppendLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                    b.AppendLine("else if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                }
                else
                {
                    b.AppendLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                }
            }
            else if (plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface)
            {
                b.AppendLine("if (__k is null) { if (__dict is global::System.Collections.IDictionary) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
            }
            b.AppendLine("w.WriteStartElement(\"Entry\", string.Empty);");
            b.AppendLine("w.WriteAttributeString(null, \"key\", string.Empty, __k);");
            b.AppendLine("var __dv = __kv.Value;");

            string qSynArg = plan.UsesQName ? "__qBaseSyn" : "0";
            if (plan.InnerDictPlan is { } inner)
            {
                b.AppendLine("if (__dv is null) global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, \"Value\", string.Empty);");
                b.AppendLine("else {");
                b.AppendLine("w.WriteStartElement(\"Value\", string.Empty);");
                b.Append("__WriteCoreDict_").Append(inner.Id).Append("(w, __dv, __depth + 2, ignoreNull, ignoreDefault")
                    .Append(inner.HasCyclicValue ? ", ref __activeCycles" : "")
                    .Append(inner.UsesQName ? ", " + qSynArg : "").AppendLine(");");
                b.AppendLine("w.WriteEndElement();");
                b.AppendLine("}");
            }
            else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
            {
                bool isImm = colKind == FastCollectionKind.ImmutableArray;
                bool isNullableImm = isImm && IsNullableValueType(plan.ValueType);
                if (isImm && !isNullableImm)
                {
                    b.AppendLine("if (__dv.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    b.AppendLine("w.WriteStartElement(\"Value\", string.Empty);");
                    b.AppendLine("for (int __ci = 0; __ci < __dv.Length; __ci++) { var __cit = __dv[__ci];");
                    EmitCoreWriteCollectionItem(b, coreAssembly, colItem, "__cit", "\"Item\"", "string.Empty", writeSet, qNameWriteModels, "d", depthExpr: "__depth + 3", qBaseSynExpr: qSynArg, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
                    b.AppendLine("}");
                    b.AppendLine("w.WriteEndElement();");
                }
                else
                {
                    b.AppendLine("if (__dv is { } __cv) {");
                    if (isImm)
                        b.AppendLine("if (__cv.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                    b.AppendLine("w.WriteStartElement(\"Value\", string.Empty);");
                    if (colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray)
                        b.AppendLine("for (int __ci = 0; __ci < __cv.Length; __ci++) { var __cit = __cv[__ci];");
                    else if (colKind == FastCollectionKind.ExactList)
                        b.AppendLine("for (int __ci = 0; __ci < __cv.Count; __ci++) { var __cit = __cv[__ci];");
                    else
                        b.AppendLine("foreach (var __cit in __cv) {");
                    EmitCoreWriteCollectionItem(b, coreAssembly, colItem, "__cit", "\"Item\"", "string.Empty", writeSet, qNameWriteModels, "d", depthExpr: "__depth + 3", qBaseSynExpr: qSynArg, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
                    b.AppendLine("}");
                    b.AppendLine("w.WriteEndElement();");
                    b.AppendLine("} else global::CoreXml.Internal.CoreXmlFastHelper.WriteNilElement(w, \"Value\", string.Empty);");
                }
            }
            else
            {
                EmitCoreWriteCollectionItem(b, coreAssembly, plan.ValueType, "__dv", "\"Value\"", "string.Empty", writeSet, qNameWriteModels, "d", depthExpr: "__depth + 2", qBaseSynExpr: qSynArg, contextType: contextType, corePolyPlans: corePolyPlans, coreCyclic: coreCyclic, coreUnionPlans: coreUnionPlans);
            }
            b.AppendLine("w.WriteEndElement();");
            b.AppendLine("}");
            b.AppendLine("}");
        }
    }
}
