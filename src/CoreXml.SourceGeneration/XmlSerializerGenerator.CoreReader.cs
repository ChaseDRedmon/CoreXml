using System.Globalization;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly SymbolDisplayFormat s_fullyQualifiedNullableFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static bool CanEmitTryDeserializeCoreReader(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTryDeserializeCoreReader", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("CoreXml.Internal.CoreXmlFastHelper") is null)
                return false;
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            var reader = core.GetType("CoreXml.CoreXmlReader");
            if (ctx is not INamedTypeSymbol ctxType || reader is null) return false;
            return ctxType.GetMembers("TryDeserialize").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 3 &&
                SymbolEqualityComparer.Default.Equals(m.Parameters[1].Type, reader));
        });

    private static bool CanEmitCoreReaderSkipBounded(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitCoreReaderSkipBounded", static asm =>
        {
            var helper = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.CoreXmlFastHelper");
            if (helper is not INamedTypeSymbol helperType) return false;
            return helperType.GetMembers("SkipBounded").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 3);
        });

    private static bool CanEmitCoreReaderBoundedText(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitCoreReaderBoundedText", static asm =>
        {
            var helper = CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.CoreXmlFastHelper");
            if (helper is not INamedTypeSymbol helperType) return false;
            return helperType.GetMembers("ReadTextElementString").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 3) &&
                helperType.GetMembers("ReadTextElementBase64").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == 3);
        });

    private static List<INamedTypeSymbol> ComputeCoreReaderEligibleModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy = 0,
        INamedTypeSymbol? contextType = null,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        bool canCoreLeafBridge = CoreAssemblyCache.Get(coreAssembly).CanEmitCoreLeafConverterBridge;
        var eligible = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in readModels)
        {
            if (activeUnionReadPlans is not null && activeUnionReadPlans.ContainsKey(m))
            {
                eligible.Add(m);
                continue;
            }
            if (IsAbstractOrInterface(m))
            {
                if (activePolyReadPlans is not null && activePolyReadPlans.ContainsKey(m))
                    eligible.Add(m);
                continue;
            }
            var plan = AnalyzeFastReadConstruction(coreAssembly, module, m, contextPreserveInitOnly);
            if (plan.Kind is FastReadConstructionKind.DirectParameterless or FastReadConstructionKind.PreserveInitOnlyUnsafe or FastReadConstructionKind.ScalarCtorOrInitializer)
                eligible.Add(m);
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in eligible.ToArray())
            {
                bool ok = true;
                if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(m, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                    {
                        var leaves = new List<ITypeSymbol>(1);
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                        for (int li = 0; li < leaves.Count; li++)
                        {
                            if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawChildNamed)
                            {
                                var childNamed = NormalizeTupleNamedType(rawChildNamed);
                                if (IsFastEligibleModelKind(coreAssembly, module, childNamed) &&
                                    !IsReadSupportedScalarOrEnum(coreAssembly, childNamed, contextType) && !eligible.Contains(childNamed))
                                {
                                    ok = false;
                                    break;
                                }
                            }
                        }
                        if (!ok) break;
                    }
                    if (!ok)
                    {
                        eligible.Remove(m);
                        changed = true;
                    }
                    continue;
                }
                if (activePolyReadPlans is not null && activePolyReadPlans.TryGetValue(m, out var pp))
                {
                    for (int pi = 0; pi < pp.DerivedEntries.Length; pi++)
                    {
                        if (!eligible.Contains(pp.DerivedEntries[pi].DerivedType))
                        {
                            ok = false;
                            break;
                        }
                    }
                }
                if (ok && !IsAbstractOrInterface(m))
                {
                    foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                    {
                        if (elem.IsIgnoredWhenReading)
                            continue;
                        if (elem.IsLeafConverter)
                        {
                            if (!canCoreLeafBridge)
                            {
                                ok = false;
                                break;
                            }
                            continue;
                        }
                        var leaves = new List<ITypeSymbol>(1);
                        CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                        for (int li = 0; li < leaves.Count; li++)
                        {
                            var childType = UnwrapNullable(coreAssembly, leaves[li]);
                            if (childType is INamedTypeSymbol rawChildNamed)
                            {
                                var childNamed = NormalizeTupleNamedType(rawChildNamed);
                                if (IsFastEligibleModelKind(coreAssembly, module, childNamed) &&
                                    !IsReadSupportedScalarOrEnum(coreAssembly, childNamed, contextType) && !eligible.Contains(childNamed))
                                {
                                    ok = false;
                                    break;
                                }
                            }
                        }
                        if (!ok) break;
                    }
                }
                if (!ok)
                {
                    eligible.Remove(m);
                    changed = true;
                }
            }
        }
        return [.. readModels.Where(m => eligible.Contains(m))];
    }

    private static List<ITypeSymbol> ComputeCoreReadRootEntries(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<ITypeSymbol> rootEntries,
        Dictionary<ITypeSymbol, int> requests,
        HashSet<INamedTypeSymbol> coreReadModelSet,
        INamedTypeSymbol? contextType)
    {
        var result = new List<ITypeSymbol>();
        foreach (var rootType in rootEntries)
        {
            if (requests.TryGetValue(rootType, out int mode) && mode != 0)
                continue;
            if (HasAnnotatedGenericModelType(module, rootType))
                continue;
            if (TryClassifyFastCollection(coreAssembly, module, rootType, out _, out var itemType))
            {
                var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                if (IsByteArray(itemUnwrapped))
                {
                    result.Add(rootType);
                }
                else if (itemUnwrapped is INamedTypeSymbol rawItemNamed)
                {
                    var itemNamed = NormalizeTupleNamedType(rawItemNamed);
                    if (IsReadSupportedScalarOrEnum(coreAssembly, itemNamed, contextType) ||
                        (IsFastEligibleModelKind(coreAssembly, module, itemNamed) && coreReadModelSet.Contains(itemNamed)))
                    {
                        result.Add(rootType);
                    }
                }
            }
            else if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out var dictValType))
            {
                if (IsCoreReadRootDictionaryValueEligible(coreAssembly, module, dictValType, coreReadModelSet, depth: 0, contextType))
                    result.Add(rootType);
            }
            else
            {
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                if (IsByteArray(unwrapped))
                {
                    result.Add(rootType);
                }
                else if (unwrapped is INamedTypeSymbol named && IsReadSupportedScalarOrEnum(coreAssembly, named, contextType))
                {
                    result.Add(rootType);
                }
            }
        }
        return result;
    }

    private static bool IsCoreReadRootDictionaryValueEligible(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valType,
        HashSet<INamedTypeSymbol> coreReadModelSet,
        int depth,
        INamedTypeSymbol? contextType)
    {
        if (depth > MaxNestedFastDictionaryValueDepth)
            return false;
        if (TryClassifyFastCollection(coreAssembly, module, valType, out _, out var colItem))
        {
            var colItemUnwrapped = UnwrapNullable(coreAssembly, colItem);
            if (IsByteArray(colItemUnwrapped)) return true;
            return colItemUnwrapped is INamedTypeSymbol rawCn &&
                (IsReadSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawCn), contextType) ||
                 (IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawCn)) && coreReadModelSet.Contains(NormalizeTupleNamedType(rawCn))));
        }
        if (TryClassifyFastDictionary(coreAssembly, module, valType, out _, out var innerVal))
            return IsCoreReadRootDictionaryValueEligible(coreAssembly, module, innerVal, coreReadModelSet, depth + 1, contextType);
        var unwrapped = UnwrapNullable(coreAssembly, valType);
        if (IsByteArray(unwrapped)) return true;
        return unwrapped is INamedTypeSymbol rawNamed &&
            (IsReadSupportedScalarOrEnum(coreAssembly, NormalizeTupleNamedType(rawNamed), contextType) ||
             (IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNamed)) && coreReadModelSet.Contains(NormalizeTupleNamedType(rawNamed))));
    }

    private static (string Prefix, string Suffix) FormatCoreAssignWrap(
        INamedTypeSymbol m,
        in FastMember member,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps)
    {
        if (member.Property is { } p && plan.UsesUnsafeInitSetters && p.SetMethod?.IsInitOnly == true)
        {
            int metaIdx = Array.FindIndex(metaProps, q => SymbolEqualityComparer.Default.Equals(q, p));
            string recv = p.ContainingType.IsValueType ? "ref __res" : "__res";
            return (FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, p.ContainingType) + "(" + recv + ", ", ");");
        }
        return (FormatFastMemberAccess(m, member, "__res") + " = ", ";");
    }

    private static void EmitCoreReaderDeserializer(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> allModels,
        List<INamedTypeSymbol> readModels,
        List<ITypeSymbol> rootEntries,
        Dictionary<ITypeSymbol, int> requests,
        LeafConverterRegistry leafConverters,
        bool canUsePropItem,
        string editionCheck,
        string readInteropCheck,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        var coreReadModels = ComputeCoreReaderEligibleModels(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, activeUnionReadPlans);
        var corePolyPlans = FilterActivePolyPlans(activePolyReadPlans, coreReadModels);
        var coreUnionPlans = FilterActiveUnionPlans(coreAssembly, module, activeUnionReadPlans, coreReadModels);
        bool hasPolyRead = corePolyPlans.Count > 0;
        bool hasUnionRead = coreUnionPlans.Count > 0;
        bool hasPolyOrUnionRead = hasPolyRead || hasUnionRead;
        var readSet = new HashSet<INamedTypeSymbol>(coreReadModels, SymbolEqualityComparer.Default);
        var coreReadRoots = ComputeCoreReadRootEntries(coreAssembly, module, rootEntries, requests, readSet, contextType);
        if (coreReadModels.Count == 0 && coreReadRoots.Count == 0)
            return;

        var ciCollisionModels = ComputeCaseInsensitiveCollisionModels(coreAssembly, module, coreReadModels, contextPreserveInitOnly, contextPropertyNamingPolicy, corePolyPlans, coreUnionPlans);
        var coreLeafConvModels = ComputeModelsWithLeafConverters(coreAssembly, module, coreReadModels, contextPreserveInitOnly, contextPropertyNamingPolicy, skipWhenReading: true, corePolyPlans, coreUnionPlans);
        bool canElementNodeBudget = CoreAssemblyCache.Get(coreAssembly).CanEmitElementNodeFastBridge;
        var corePolyAttrConflicts = ComputePolyAttrConflictMap(coreAssembly, module, coreReadModels, corePolyPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, coreUnionPlans);
        var modelIndexMap = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        for (int mi = 0; mi < allModels.Count; mi++)
            modelIndexMap[allModels[mi]] = mi;

        var coreReadEnums = CollectFastEnums(coreAssembly, module, coreReadModels, contextType, coreReadRoots, coreUnionPlans);
        var dictCoreReadPlans = DictCoreReadPlanTable.Build(coreAssembly, module, coreReadModels, coreReadRoots, contextPreserveInitOnly, contextPropertyNamingPolicy, coreUnionPlans);
        var arrayItemCoreReadPlans = ArrayItemPlanTable.Build(coreAssembly, module, coreReadModels, isRead: true, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy);
        bool anyReqCtor = coreReadModels.Exists(m => !IsAbstractOrInterface(m) && !coreUnionPlans.ContainsKey(m) && HasRequiredCtorParameter(coreAssembly, module, m, contextPreserveInitOnly));
        string reqCtorArg = anyReqCtor ? ", __respectReqCtor" : "";
        bool canSpanLookup = CanEmitCoreReaderSpanLookupNamespace(coreAssembly);
        EmitCoreReadEnumHelpers(w, coreReadEnums);
        EmitCoreReaderSupportHelpers(w, coreAssembly, module, coreReadModels, coreReadRoots, dictCoreReadPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, hasPolyOrUnionRead, coreUnionPlans, canSpanLookup);
        if (hasPolyOrUnionRead)
            EmitCoreReadPolySupportHelpers(w, canSpanLookup);
        if (hasUnionRead)
            EmitCoreReadUnionSupportHelpers(w);
        if (arrayItemCoreReadPlans.Levels.Count > 0)
            EmitArrayItemCoreReadHelpers(w, arrayItemCoreReadPlans, coreAssembly, module, readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, anyReqCtor, contextType);
        foreach (var m in coreReadModels)
        {
            if (coreUnionPlans.TryGetValue(m, out var up))
            {
                EmitUnionCoreReadMethod(w, m, up, coreAssembly, module, readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, anyReqCtor, contextType);
                continue;
            }
            if (!IsAbstractOrInterface(m))
                EmitCoreReadModelMethod(w, coreAssembly, module, m, modelIndexMap[m], readSet, leafConverters, dictCoreReadPlans, canUsePropItem, anyReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
            if (corePolyPlans.TryGetValue(m, out var pp))
                EmitCoreReadPolyMethod(w, m, pp, coreAssembly, anyReqCtor, canSpanLookup);
        }
        dictCoreReadPlans.EmitHelpers(w, coreAssembly, module, readSet, anyReqCtor, contextType, corePolyPlans, coreUnionPlans);

        bool hasXsiGuard = readInteropCheck.Contains("Options.UseXsiTypeDiscriminator", StringComparison.Ordinal);
        bool hasCustomDiscGuard = readInteropCheck.Contains("Options.TypeDiscriminatorAttribute", StringComparison.Ordinal);
        bool canRespectReqCtor = CanEmitRespectRequiredConstructorParametersOptionGuard(coreAssembly);
        string coreReaderDiscriminatorGuard = hasPolyOrUnionRead
            ? ""
            : (!hasXsiGuard && CanEmitXsiTypeDiscriminatorOptionGuard(coreAssembly) ? "Options.UseXsiTypeDiscriminator || " : "") +
              (!hasCustomDiscGuard && CanEmitTypeDiscriminatorAttributeOptionGuard(coreAssembly) ? "Options.TypeDiscriminatorAttribute is not null || " : "");
        using (w.Method("public override bool TryDeserialize(global::System.Type type, global::CoreXml.CoreXmlReader reader, out object? value)"))
        {
            w.WriteThrowIfNull("reader");
            w.WriteIndented("if (")
                .Append(editionCheck).Append(readInteropCheck).Append(coreReaderDiscriminatorGuard)
                .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "");
            w.AppendLine("Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = null; return false; }");
            w.WriteLine("bool __disallowOpt = (int)Options.UnmappedMemberHandling == 1;");
            w.WriteLine("bool __ignoreCase = Options.PropertyNameCaseInsensitive;");
            w.WriteLine("bool __respectNullable = Options.RespectNullableAnnotations;");
            w.WriteLine(canUsePropItem ? "bool __usePropItem = Options.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
            if (anyReqCtor)
                w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = Options.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");

            foreach (var m in coreReadModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                bool isPolyRoot = corePolyPlans.ContainsKey(m);
                bool isUnionRoot = coreUnionPlans.ContainsKey(m);
                using (w.If($"type == typeof({full})"))
                {
                    if (ciCollisionModels.Contains(m))
                        w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                    if (corePolyAttrConflicts.TryGetValue(m, out var confAttrs))
                        EmitPolyAttrConflictCheck(w, confAttrs, "{ value = null; return false; }");
                    w.WriteLine($"if (!string.Equals(reader.LocalName, {Literal(rootName)}, global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, {Literal(rootNs)}, global::System.StringComparison.Ordinal)) {{ value = null; return false; }}");
                    string nilDiscCall = hasPolyOrUnionRead ? $"__ValidateCoreNilDiscriminator(reader, {(isPolyRoot ? "true" : "false")}); " : "";
                    if (isUnionRoot && m.TypeKind == TypeKind.Struct)
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ value = __ReadCoreNilUnion_{FastMethodName(m)}(reader, __disallowOpt); return true; }}");
                    }
                    else if (m.TypeKind == TypeKind.Struct)
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(reader, typeof({full})); }}");
                    }
                    else
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }}");
                    }
                    void EmitCoreRootCall(string callStmt, bool needsBudget)
                    {
                        if (needsBudget)
                        {
                            using (w.Block())
                            {
                                w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                                using (w.Try())
                                    w.WriteLine(callStmt);
                                using (w.Finally())
                                    w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                            }
                        }
                        else
                        {
                            w.WriteLine(callStmt);
                        }
                    }
                    bool wrapBudget = canElementNodeBudget && coreLeafConvModels.Contains(m);
                    if (isUnionRoot)
                        EmitCoreRootCall($"value = __ReadCoreUnion_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});", wrapBudget);
                    else if (isPolyRoot)
                        EmitCoreRootCall($"value = __ReadCorePoly_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);", wrapBudget);
                    else
                        EmitCoreRootCall($"value = __ReadCore_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});", wrapBudget);
                    w.WriteReturn("true");
                }
                if (m.TypeKind == TypeKind.Struct && !IsExplicitMetadataNullableRoot(coreAssembly, requests, m))
                {
                    using (w.If($"type == typeof({full}?)"))
                    {
                        if (ciCollisionModels.Contains(m))
                            w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                        if (corePolyAttrConflicts.TryGetValue(m, out var confAttrsN))
                            EmitPolyAttrConflictCheck(w, confAttrsN, "{ value = null; return false; }");
                        w.WriteLine($"if (!string.Equals(reader.LocalName, {Literal(rootName)}, global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, {Literal(rootNs)}, global::System.StringComparison.Ordinal)) {{ value = null; return false; }}");
                        string nilDiscCall = hasPolyOrUnionRead ? "__ValidateCoreNilDiscriminator(reader, false); " : "";
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }}");
                        bool wrapBudgetN = canElementNodeBudget && coreLeafConvModels.Contains(m);
                        string callStmtN = isUnionRoot
                            ? $"value = __ReadCoreUnion_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});"
                            : $"value = __ReadCore_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});";
                        if (wrapBudgetN)
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                                w.WriteLine(callStmtN);
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                        else
                        {
                            w.WriteLine(callStmtN);
                        }
                        w.WriteReturn("true");
                    }
                }
            }

            foreach (var rootType in coreReadRoots)
            {
                EmitCoreReadRootDispatch(w, coreAssembly, module, rootType, readSet, ciCollisionModels, coreLeafConvModels, canElementNodeBudget, dictCoreReadPlans, anyReqCtor, contextType, corePolyPlans, corePolyAttrConflicts, coreUnionPlans);
            }

            w.WriteLine("value = null;");
            w.WriteReturn("false");
        }

        if (CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface)
        {
            foreach (var m in coreReadModels)
            {
                if (m.TypeKind != TypeKind.Struct) continue;
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                bool isUnionRoot = coreUnionPlans.ContainsKey(m);
                string nilDiscCall = hasPolyOrUnionRead ? "__ValidateCoreNilDiscriminator(reader, false); " : "";
                bool wrapBudgetT = canElementNodeBudget && coreLeafConvModels.Contains(m);

                using (w.Method($"private bool __TryDeserializeCoreReader_{simple}(global::CoreXml.CoreXmlReader reader, out {full} value)"))
                {
                    w.WriteThrowIfNull("reader");
                    w.WriteIndented("if (")
                        .Append(editionCheck).Append(readInteropCheck).Append(coreReaderDiscriminatorGuard)
                        .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "");
                    w.AppendLine("Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = default; return false; }");
                    w.WriteLine("bool __disallowOpt = (int)Options.UnmappedMemberHandling == 1;");
                    w.WriteLine("bool __ignoreCase = Options.PropertyNameCaseInsensitive;");
                    if (ciCollisionModels.Contains(m))
                        w.WriteLine("if (__ignoreCase) { value = default; return false; }");
                    if (corePolyAttrConflicts.TryGetValue(m, out var confAttrsT))
                        EmitPolyAttrConflictCheck(w, confAttrsT, "{ value = default; return false; }");
                    w.WriteLine("bool __respectNullable = Options.RespectNullableAnnotations;");
                    w.WriteLine(canUsePropItem ? "bool __usePropItem = Options.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                    if (anyReqCtor)
                        w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = Options.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                    w.WriteLine($"if (!string.Equals(reader.LocalName, {Literal(rootName)}, global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, {Literal(rootNs)}, global::System.StringComparison.Ordinal)) {{ value = default; return false; }}");
                    if (isUnionRoot)
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ value = __ReadCoreNilUnion_{simple}(reader, __disallowOpt); return true; }}");
                        if (wrapBudgetT)
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                                w.WriteLine($"value = __ReadCoreUnion_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                        else
                        {
                            w.WriteLine($"value = __ReadCoreUnion_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                        }
                    }
                    else
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(reader, typeof({full})); }}");
                        if (wrapBudgetT)
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                                w.WriteLine($"value = __ReadCore_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                        else
                        {
                            w.WriteLine($"value = __ReadCore_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                        }
                    }
                    w.WriteReturn("true");
                }

                if (!IsExplicitMetadataNullableRoot(coreAssembly, requests, m))
                {
                    using (w.Method($"private bool __TryDeserializeCoreReaderNull_{simple}(global::CoreXml.CoreXmlReader reader, out {full}? value)"))
                    {
                        w.WriteThrowIfNull("reader");
                        w.WriteIndented("if (")
                            .Append(editionCheck).Append(readInteropCheck).Append(coreReaderDiscriminatorGuard)
                            .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "");
                        w.AppendLine("Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = null; return false; }");
                        w.WriteLine("bool __disallowOpt = (int)Options.UnmappedMemberHandling == 1;");
                        w.WriteLine("bool __ignoreCase = Options.PropertyNameCaseInsensitive;");
                        if (ciCollisionModels.Contains(m))
                            w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                        if (corePolyAttrConflicts.TryGetValue(m, out var confAttrsTn))
                            EmitPolyAttrConflictCheck(w, confAttrsTn, "{ value = null; return false; }");
                        w.WriteLine("bool __respectNullable = Options.RespectNullableAnnotations;");
                        w.WriteLine(canUsePropItem ? "bool __usePropItem = Options.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                        if (anyReqCtor)
                            w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = Options.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                        w.WriteLine($"if (!string.Equals(reader.LocalName, {Literal(rootName)}, global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, {Literal(rootNs)}, global::System.StringComparison.Ordinal)) {{ value = null; return false; }}");
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }}");
                        string callStmtTn = isUnionRoot
                            ? $"value = __ReadCoreUnion_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});"
                            : $"value = __ReadCore_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});";
                        if (wrapBudgetT)
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                                w.WriteLine(callStmtTn);
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                        else
                        {
                            w.WriteLine(callStmtTn);
                        }
                        w.WriteReturn("true");
                    }
                }
            }
        }
    }

    private static void EmitCoreReaderSupportHelpers(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> coreReadModels,
        List<ITypeSymbol> coreReadRoots,
        DictCoreReadPlanTable dictCoreReadPlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool hasPolyRead = false,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null,
        bool canSpanLookup = false)
    {
        using (w.Method("private static void __ValidateScalarAttrsCore(global::CoreXml.CoreXmlReader r, bool disallowUnmapped)"))
        {
            w.WriteLine("if (!disallowUnmapped || !r.HasAttributes) return;");
            using (w.If("r.MoveToFirstAttribute()"))
            {
                using (w.DoWhile("r.MoveToNextAttribute()"))
                {
                    w.WriteLine("string __ans = r.NamespaceURI;");
                    w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
                    w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
                }
                w.WriteCall("r.MoveToElement");
            }
        }

        bool needNilItemHelper = coreReadRoots.Exists(rt => TryClassifyFastCollection(coreAssembly, module, rt, out _, out _)) ||
            dictCoreReadPlans.Plans.Count > 0 ||
            (coreUnionPlans is { Count: > 0 });
        if (!needNilItemHelper)
        {
            foreach (var m in coreReadModels)
            {
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (!elem.IsIgnoredWhenReading && !elem.IsLeafConverter && TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out _))
                    {
                        needNilItemHelper = true;
                        break;
                    }
                }
                if (needNilItemHelper) break;
            }
        }
        if (needNilItemHelper)
        {
            string nilMethodSig = hasPolyRead
                ? "private T __ReadCoreNilItem<T>(global::CoreXml.CoreXmlReader r, bool disallowOpt, bool allowNull)"
                : "private static T __ReadCoreNilItem<T>(global::CoreXml.CoreXmlReader r, bool disallowOpt, bool allowNull)";
            using (w.Method(nilMethodSig))
            {
                if (hasPolyRead)
                    w.WriteLine("__ValidateCoreNilDiscriminator(r, false);");
                w.WriteLine("__ValidateScalarAttrsCore(r, disallowOpt);");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
                w.WriteLine("if (!allowNull) global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(T));");
                w.WriteReturn("default!");
            }
        }

        bool needStrictTextString = false;
        bool needStrictTextBase64 = false;
        foreach (var m in coreReadModels)
        {
            if (IsAbstractOrInterface(m)) continue;
            if (GetModelUnmappedHandling(coreAssembly, m) == 0) continue;
            var tm = GetTextMember(coreAssembly, m);
            if (tm is null) continue;
            var tt = UnwrapNullable(coreAssembly, tm.Type);
            var cache = CoreAssemblyCache.Get(coreAssembly);
            bool nullableVal = IsNullableValueType(tm.Type);
            if ((tt is IArrayTypeSymbol arr && IsByteArray(arr)) ||
                (!nullableVal && tt is INamedTypeSymbol nm && (cache.IsMemoryByteType(nm) || cache.IsReadOnlyMemoryByteType(nm))))
                needStrictTextBase64 = true;
            else if (tt is INamedTypeSymbol qn && cache.IsQualifiedNameType(qn))
                continue;
            else
                needStrictTextString = true;
        }
        if (needStrictTextString || needStrictTextBase64)
        {
            using (w.Method("private static string __ReadStrictTextElementStringCore(global::CoreXml.CoreXmlReader r)"))
            {
                w.WriteLine("bool __empty = r.IsEmptyElement;");
                w.WriteCall("r.ReadStartElement");
                w.WriteLine("if (__empty) return string.Empty;");
                w.WriteLine("var __sb = new global::System.Text.StringBuilder();");
                using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                {
                    w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    w.WriteLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
                    w.WriteLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) __sb.Append(r.Value);");
                    w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                }
                w.WriteCall("r.ReadEndElement");
                w.WriteReturn("__sb.ToString()");
            }
        }
        if (needStrictTextBase64)
        {
            using (w.Method("private static byte[] __ReadStrictTextElementBase64Core(global::CoreXml.CoreXmlReader r)"))
            {
                w.WriteLine("string __s = __ReadStrictTextElementStringCore(r);");
                w.WriteReturn("__s.Length == 0 ? global::System.Array.Empty<byte>() : global::System.Convert.FromBase64String(__s)");
            }
        }

        var qCache = CoreAssemblyCache.Get(coreAssembly);
        bool needQNameParse = false, needQNameElem = false, needQNameText = false;
        bool needExpNameParse = false, needExpNameElem = false, needExpNameText = false;
        foreach (var m in coreReadModels)
        {
            if (coreUnionPlans is not null && coreUnionPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    var leaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol en)
                        {
                            if (qCache.IsXmlQualifiedNameType(en)) needQNameElem = true;
                            else if (qCache.IsXmlExpandedNameType(en)) needExpNameElem = true;
                        }
                    }
                }
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var attr in GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (attr.IsIgnoredWhenReading) continue;
                var at = UnwrapNullable(coreAssembly, attr.Type);
                if (at is INamedTypeSymbol an)
                {
                    if (qCache.IsXmlQualifiedNameType(an)) needQNameParse = true;
                    else if (qCache.IsXmlExpandedNameType(an)) needExpNameParse = true;
                }
            }
            var tm = GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
            if (tm is { } qtm)
            {
                var tt = UnwrapNullable(coreAssembly, qtm.Type);
                if (tt is INamedTypeSymbol tn)
                {
                    if (qCache.IsXmlQualifiedNameType(tn)) needQNameText = true;
                    else if (qCache.IsXmlExpandedNameType(tn)) needExpNameText = true;
                }
                continue;
            }
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
                var leaves = new List<ITypeSymbol>(1);
                CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol en)
                    {
                        if (qCache.IsXmlQualifiedNameType(en)) needQNameElem = true;
                        else if (qCache.IsXmlExpandedNameType(en)) needExpNameElem = true;
                    }
                }
            }
        }
        foreach (var rt in coreReadRoots)
        {
            var leaves = new List<ITypeSymbol>(1);
            CollectNestedFastLeafTypes(coreAssembly, module, rt, leaves);
            for (int li = 0; li < leaves.Count; li++)
            {
                if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol en)
                {
                    if (qCache.IsXmlQualifiedNameType(en)) needQNameElem = true;
                    else if (qCache.IsXmlExpandedNameType(en)) needExpNameElem = true;
                }
            }
        }
        bool needAnyQNameCore = needQNameParse || needQNameElem || needQNameText || needExpNameParse || needExpNameElem || needExpNameText;
        if (needAnyQNameCore)
        {
            using (w.Method("private void __ParseCoreQNameParts(global::CoreXml.CoreXmlReader r, string lexical, out string local, out string ns, out bool isEmpty)"))
            {
                w.WriteLine("global::System.ReadOnlySpan<char> __tr = global::System.MemoryExtensions.Trim(global::System.MemoryExtensions.AsSpan(lexical), global::System.MemoryExtensions.AsSpan(\" \\t\\r\\n\"));");
                w.WriteLine("if (__tr.IsEmpty) { local = string.Empty; ns = string.Empty; isEmpty = true; return; }");
                w.WriteLine("isEmpty = false;");
                w.WriteLine("int __col = global::System.MemoryExtensions.IndexOf(__tr, ':');");
                using (w.If("__col >= 0"))
                {
                    w.WriteLine("var __pfx = __tr[..__col];");
                    w.WriteLine("var __loc = __tr[(__col + 1)..];");
                    w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(__pfx, Options.XmlEdition) || !global::CoreXml.XmlName.IsValidNCName(__loc, Options.XmlEdition)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The XML value is not a valid XML qualified name.\");");
                    if (canSpanLookup)
                    {
                        w.WriteLine("if (global::System.MemoryExtensions.SequenceEqual(__pfx, global::System.MemoryExtensions.AsSpan(\"xmlns\"))) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The reserved 'xmlns' prefix cannot be used in an XML qualified name.\");");
                        w.WriteLine("string? __res = global::CoreXml.Internal.CoreXmlFastHelper.LookupNamespace(r, __pfx);");
                    }
                    else
                    {
                        w.WriteLine("string __pfxStr = __pfx.ToString();");
                        w.WriteLine("if (string.Equals(__pfxStr, \"xmlns\", global::System.StringComparison.Ordinal)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The reserved 'xmlns' prefix cannot be used in an XML qualified name.\");");
                        w.WriteLine("string? __res = r.LookupNamespace(__pfxStr);");
                    }
                    w.WriteLine("if (string.IsNullOrEmpty(__res)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Undeclared XML namespace prefix in qualified name.\");");
                    w.WriteLine("ns = __res!;");
                    w.WriteLine("local = __loc.ToString();");
                }
                using (w.Else())
                {
                    w.WriteLine("if (!global::CoreXml.XmlName.IsValidNCName(__tr, Options.XmlEdition)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The XML value is not a valid XML qualified name.\");");
                    w.WriteLine("ns = r.LookupNamespace(string.Empty) ?? string.Empty;");
                    w.WriteLine("local = __tr.Length == lexical.Length ? lexical : __tr.ToString();");
                }
            }
        }
        if (needQNameElem || needExpNameElem)
        {
            using (w.Method("private void __ReadCoreQNameElemParts(global::CoreXml.CoreXmlReader r, out string local, out string ns, out bool isEmpty)"))
            {
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r);");
                w.WriteLine("bool __empty = r.IsEmptyElement;");
                w.WriteCall("r.ReadStartElement");
                w.WriteLine("if (__empty) { local = string.Empty; ns = string.Empty; isEmpty = true; return; }");
                w.WriteLine("string? __first = null;");
                w.WriteLine("global::System.Text.StringBuilder? __sb = null;");
                using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                {
                    w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                    {
                        w.WriteLine("string __part = r.Value; if (__first is null) __first = __part; else (__sb ??= new global::System.Text.StringBuilder(__first)).Append(__part);");
                    }
                    using (w.ElseIf("r.NodeType is not (global::CoreXml.CoreXmlNodeType.Comment or global::CoreXml.CoreXmlNodeType.ProcessingInstruction)"))
                    {
                        w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A scalar element cannot contain child elements.\");");
                    }
                    w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                }
                w.WriteLine("__ParseCoreQNameParts(r, __sb is not null ? __sb.ToString() : (__first ?? string.Empty), out local, out ns, out isEmpty);");
                w.WriteCall("r.ReadEndElement");
            }
        }
        if (needQNameText || needExpNameText)
        {
            string skipQTextChild = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, depth + 1, 64);"
                : "r.Skip();";
            using (w.Method("private void __ReadCoreQNameTextParts(global::CoreXml.CoreXmlReader r, int depth, bool disallowUnmapped, out string local, out string ns, out bool isEmpty)"))
            {
                w.WriteLine("bool __empty = r.IsEmptyElement;");
                w.WriteCall("r.ReadStartElement");
                w.WriteLine("if (__empty) { local = string.Empty; ns = string.Empty; isEmpty = true; return; }");
                w.WriteLine("string? __first = null;");
                w.WriteLine("global::System.Text.StringBuilder? __sb = null;");
                using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                {
                    w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    using (w.If("r.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                    {
                        w.WriteLine("if (disallowUnmapped) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
                        w.WriteLine(skipQTextChild);
                        w.WriteLine("continue;");
                    }
                    using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                    {
                        w.WriteLine("string __part = r.Value; if (__first is null) __first = __part; else (__sb ??= new global::System.Text.StringBuilder(__first)).Append(__part);");
                    }
                    w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                }
                w.WriteLine("__ParseCoreQNameParts(r, __sb is not null ? __sb.ToString() : (__first ?? string.Empty), out local, out ns, out isEmpty);");
                w.WriteCall("r.ReadEndElement");
            }
        }
        if (needQNameParse)
        {
            using (w.Method("private global::System.Xml.XmlQualifiedName __ParseCoreQualifiedName(global::CoreXml.CoreXmlReader r, string lexical)"))
            {
                w.WriteLine("__ParseCoreQNameParts(r, lexical, out string __loc, out string __ns, out bool __empty);");
                w.WriteReturn("__empty ? global::System.Xml.XmlQualifiedName.Empty : new global::System.Xml.XmlQualifiedName(__loc, __ns)");
            }
        }
        if (needExpNameParse)
        {
            using (w.Method("private global::CoreXml.XmlExpandedName __ParseCoreExpandedName(global::CoreXml.CoreXmlReader r, string lexical)"))
            {
                w.WriteLine("__ParseCoreQNameParts(r, lexical, out string __loc, out string __ns, out bool __empty);");
                w.WriteReturn("__empty ? new global::CoreXml.XmlExpandedName(string.Empty, string.Empty) : new global::CoreXml.XmlExpandedName(__loc, __ns)");
            }
        }
        if (needQNameElem)
        {
            using (w.Method("private global::System.Xml.XmlQualifiedName __ReadCoreQualifiedNameElem(global::CoreXml.CoreXmlReader r)"))
            {
                w.WriteLine("__ReadCoreQNameElemParts(r, out string __loc, out string __ns, out bool __empty);");
                w.WriteReturn("__empty ? global::System.Xml.XmlQualifiedName.Empty : new global::System.Xml.XmlQualifiedName(__loc, __ns)");
            }
        }
        if (needExpNameElem)
        {
            using (w.Method("private global::CoreXml.XmlExpandedName __ReadCoreExpandedNameElem(global::CoreXml.CoreXmlReader r)"))
            {
                w.WriteLine("__ReadCoreQNameElemParts(r, out string __loc, out string __ns, out bool __empty);");
                w.WriteReturn("__empty ? new global::CoreXml.XmlExpandedName(string.Empty, string.Empty) : new global::CoreXml.XmlExpandedName(__loc, __ns)");
            }
        }
        if (needQNameText)
        {
            using (w.Method("private global::System.Xml.XmlQualifiedName __ReadCoreQualifiedNameText(global::CoreXml.CoreXmlReader r, int depth, bool disallowUnmapped)"))
            {
                w.WriteLine("__ReadCoreQNameTextParts(r, depth, disallowUnmapped, out string __loc, out string __ns, out bool __empty);");
                w.WriteReturn("__empty ? global::System.Xml.XmlQualifiedName.Empty : new global::System.Xml.XmlQualifiedName(__loc, __ns)");
            }
        }
        if (needExpNameText)
        {
            using (w.Method("private global::CoreXml.XmlExpandedName __ReadCoreExpandedNameText(global::CoreXml.CoreXmlReader r, int depth, bool disallowUnmapped)"))
            {
                w.WriteLine("__ReadCoreQNameTextParts(r, depth, disallowUnmapped, out string __loc, out string __ns, out bool __empty);");
                w.WriteReturn("__empty ? new global::CoreXml.XmlExpandedName(string.Empty, string.Empty) : new global::CoreXml.XmlExpandedName(__loc, __ns)");
            }
        }
    }

    private static void EmitCoreReadRootDispatch(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> readSet,
        HashSet<INamedTypeSymbol> ciCollisionModels,
        HashSet<INamedTypeSymbol> coreLeafConvModels,
        bool canElementNodeBudget,
        DictCoreReadPlanTable dictCoreReadPlans,
        bool emitReqCtor,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        Dictionary<INamedTypeSymbol, string[]>? polyAttrConflicts = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        bool hasPolyRead = (corePolyPlans is { Count: > 0 }) || (coreUnionPlans is { Count: > 0 });
        string full = FormatTypeNoTupleNames(rootType, includeNullable: false);
        string rootName = GetRootScalarOrCollectionWireName(coreAssembly, rootType);
        bool canBeNull = rootType.IsReferenceType || IsNullableValueType(rootType);
        var rootConflicts = polyAttrConflicts is not null ? CollectRootEntryPolyAttrConflicts(coreAssembly, module, rootType, polyAttrConflicts) : null;
        using (w.If($"type == typeof({full})"))
        {
            var rootLeaves = new List<ITypeSymbol>(1);
            CollectNestedFastLeafTypes(coreAssembly, module, rootType, rootLeaves);
            bool rootHasLeafConv = false;
            bool checkedCi = false;
            for (int li = 0; li < rootLeaves.Count; li++)
            {
                if (UnwrapNullable(coreAssembly, rootLeaves[li]) is INamedTypeSymbol rawLeafModel)
                {
                    var normLeaf = NormalizeTupleNamedType(rawLeafModel);
                    if (!checkedCi && ciCollisionModels.Contains(normLeaf))
                    {
                        w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                        checkedCi = true;
                    }
                    if (coreLeafConvModels.Contains(normLeaf))
                        rootHasLeafConv = true;
                }
            }
            bool wrapRootBudget = canElementNodeBudget && rootHasLeafConv;
            if (rootConflicts is not null)
                EmitPolyAttrConflictCheck(w, rootConflicts, "{ value = null; return false; }");
            w.WriteLine($"if (!string.Equals(reader.LocalName, {Literal(rootName)}, global::System.StringComparison.Ordinal) || reader.NamespaceURI.Length != 0) {{ value = null; return false; }}");
            using (w.If("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)"))
            {
                if (hasPolyRead)
                    w.WriteLine("__ValidateCoreNilDiscriminator(reader, false);");
                w.WriteLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader);");
                if (canBeNull)
                {
                    w.WriteLine("value = null;");
                    w.WriteReturn("true");
                }
                else
                {
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(reader, typeof({full}));");
                }
            }

            if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
            {
                string itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
                var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawItemModel &&
                    IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawItemModel)) &&
                    readSet.Contains(NormalizeTupleNamedType(rawItemModel));
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);");
                w.WriteLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
                w.WriteLine($"var __col = new global::System.Collections.Generic.List<{itemFull}>();");
                w.WriteLine("bool __cEmpty = reader.IsEmptyElement;");
                w.WriteCall("reader.ReadStartElement");
                using (w.If("!__cEmpty"))
                {
                    if (wrapRootBudget)
                        w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                    using (wrapRootBudget ? w.Try() : SourceWriter.BlockScope.NoOp)
                    {
                        using (w.While("reader.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                        {
                            w.WriteLine("if (reader.EOF || reader.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unexpected end of XML.\");");
                            using (w.If("reader.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                            {
                                string skipItemStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                                    ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(reader, 1, 64);"
                                    : "reader.Skip();";
                                w.WriteLine($"if (!string.Equals(reader.LocalName, \"Item\", global::System.StringComparison.Ordinal) || reader.NamespaceURI.Length != 0) {{ if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unmapped XML member '\" + reader.Name + \"' is disallowed.\"); {skipItemStmt} continue; }}");
                                if (!itemIsModel)
                                    w.WriteLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
                                w.WriteIndented("__col.Add(");
                                AppendCoreReadItemExpression(w, coreAssembly, itemType, readSet, "1", emitReqCtor, readerVar: "reader", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                                w.AppendLine(");");
                                w.WriteLine("continue;");
                            }
                            using (w.If("reader.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                            {
                                w.WriteLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unexpected text in a collection element.\");");
                            }
                            w.WriteLine("if (!reader.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unexpected end of XML.\");");
                        }
                        w.WriteCall("reader.ReadEndElement");
                    }
                    if (wrapRootBudget)
                    {
                        using (w.Finally())
                            w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                    }
                }
                w.WriteLine($"value = {FormatCoreMaterializeCollectionExpr("__col", colKind)};");
                w.WriteReturn("true");
            }
            else if (dictCoreReadPlans.TryGet(rootType, out var rootDictPlan) && rootDictPlan is not null)
            {
                if (wrapRootBudget)
                {
                    w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                    using (w.Try())
                        w.WriteLine($"value = __ReadCoreDict_{rootDictPlan.Id}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")});");
                    using (w.Finally())
                        w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                }
                else
                {
                    w.WriteLine($"value = __ReadCoreDict_{rootDictPlan.Id}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")});");
                }
                w.WriteReturn("true");
            }
            else
            {
                var unwrapped = UnwrapNullable(coreAssembly, rootType);
                w.WriteLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
                if (unwrapped.SpecialType == SpecialType.System_String)
                    w.WriteLine("value = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(reader);");
                else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
                    w.WriteLine("value = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(reader);");
                else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
                {
                    w.WriteIndented("value = ");
                    AppendCoreReadDirectScalarExpr(w, coreAssembly, namedScalar, readerVar: "reader");
                    w.AppendLine(";");
                }
                w.WriteReturn("true");
            }
        }
    }

    private static void EmitCoreReadModelMethod(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        int modelIndex,
        HashSet<INamedTypeSymbol> readSet,
        LeafConverterRegistry leafConverters,
        DictCoreReadPlanTable dictCoreReadPlans,
        bool canUsePropItem,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        ArrayItemPlanTable? arrayItemCoreReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        bool hasUnionRead = coreUnionPlans is { Count: > 0 };
        bool hasPolyRead = (corePolyPlans is { Count: > 0 }) || hasUnionRead;
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var plan = AnalyzeFastReadConstruction(coreAssembly, module, m, contextPreserveInitOnly);
        if (plan.Kind == FastReadConstructionKind.ScalarCtorOrInitializer && plan.Constructor is not null)
        {
            EmitCoreReadParameterizedModelMethod(w, coreAssembly, module, m, modelIndex, plan, readSet, leafConverters, dictCoreReadPlans, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
            return;
        }
        var metaProps = plan.UsesUnsafeInitSetters
            ? ReadableProperties(coreAssembly, m).Where(p => GetKind(coreAssembly, p) is not null).ToArray()
            : [];
        int? modelUnmapped = GetModelUnmappedHandling(coreAssembly, m);
        using (w.Method($"private {full} __ReadCore_{FastMethodName(m)}(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{(emitReqCtor ? ", bool __respectReqCtor" : "")}{(hasPolyRead ? ", bool __polyDispatched = false" : "")}{(hasUnionRead ? ", string? __uDiscLocal = null, string? __uDiscNs = null" : "")})"))
        {
            w.WriteLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            if (hasPolyRead)
            {
                w.WriteLine($"if (!__polyDispatched) __ValidateCoreNonPolyAttrs(r, {Literal(GetFastRoot(coreAssembly, m))}, {Literal(GetRootNamespace(coreAssembly, m))});");
            }
            if (plan.UsesUnsafeConstructor)
                w.WriteLine($"var __res = {FormatUnsafeCtorCallName(modelIndex, m)}();");
            else if (m.TypeKind == TypeKind.Struct && plan.Constructor is { IsImplicitlyDeclared: true })
                w.WriteLine($"var __res = default({full});");
            else
                w.WriteLine($"var __res = new {full}();");

            var attrMembers = GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
            var textMember = GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
            var elemMembers = textMember is not null
                ? []
                : GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);

            int totalTracked = attrMembers.Length;
            for (int i = 0; i < elemMembers.Length; i++)
            {
                if (!elemMembers[i].IsUnwrapped || elemMembers[i].IsRequired || (elemMembers[i].HasDefaultValue && !elemMembers[i].IsIgnoredWhenReading))
                    totalTracked++;
            }
            int seenWords = (totalTracked + 63) / 64;
            for (int sw = 0; sw < seenWords; sw++)
            {
                w.WriteLine($"ulong __seen{sw} = 0;");
            }

            var requiredChecks = new List<(string WordVar, string BitLit, string XmlName)>();
            var defaultChecks = new List<(string WordVar, string BitLit, FastMember Member)>();
            for (int i = 0; i < attrMembers.Length; i++)
            {
                string wordVar = "__seen" + (i / 64).ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + (i % 64).ToString(CultureInfo.InvariantCulture) + ")";
                if (attrMembers[i].IsRequired)
                    requiredChecks.Add((wordVar, bitLit, attrMembers[i].XmlName));
                if (attrMembers[i].HasDefaultValue && !attrMembers[i].IsIgnoredWhenReading)
                    defaultChecks.Add((wordVar, bitLit, attrMembers[i]));
            }
            var elemTrackIndex = new int[elemMembers.Length];
            int nextTrack = attrMembers.Length;
            for (int i = 0; i < elemMembers.Length; i++)
            {
                bool isUnwrapped = elemMembers[i].IsUnwrapped;
                bool isRequired = elemMembers[i].IsRequired;
                bool hasDefault = elemMembers[i].HasDefaultValue && !elemMembers[i].IsIgnoredWhenReading;
                if (!isUnwrapped || isRequired || hasDefault)
                {
                    int trackIdx = nextTrack++;
                    elemTrackIndex[i] = trackIdx;
                    string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                    string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                    if (isRequired)
                        requiredChecks.Add((wordVar, bitLit, elemMembers[i].XmlName));
                    if (hasDefault)
                        defaultChecks.Add((wordVar, bitLit, elemMembers[i]));
                }
                else
                {
                    elemTrackIndex[i] = -1;
                }
            }

            // 1. Attributes
            if (attrMembers.Length > 0)
            {
                using (w.If("r.HasAttributes && r.MoveToFirstAttribute()"))
                {
                    using (w.DoWhile("r.MoveToNextAttribute()"))
                    {
                        w.WriteLine("string __ans = r.NamespaceURI;");
                        w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
                        w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
                        if (hasUnionRead)
                            w.WriteLine("if (__uDiscLocal is not null && string.Equals(r.LocalName, __uDiscLocal, global::System.StringComparison.Ordinal) && string.Equals(__ans, __uDiscNs, global::System.StringComparison.Ordinal)) continue;");
                        if (hasPolyRead)
                        {
                            w.WriteLine($"{(hasUnionRead ? "if (__uDiscLocal is null && (" : "if (")}(__polyDispatched && __IsCoreConsumedDiscAttr(r.LocalName, __ans)) || (Options.UseXsiTypeDiscriminator && string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"type\", global::System.StringComparison.Ordinal))){(hasUnionRead ? ")" : "")} continue;");
                        }
                        bool hasLanguage = Array.Exists(attrMembers, static a => a.IsXmlLanguage);
                        w.WriteLine("int __ai = -1;");
                        using (w.ConditionalBlock(!hasLanguage, "if (__ans.Length == 0)"))
                        {
                            using (w.If("!__ignoreCase"))
                            {
                                using (w.Switch("r.LocalName"))
                                {
                                    for (int i = 0; i < attrMembers.Length; i++)
                                    {
                                        var attr = attrMembers[i];
                                        string whenClause = !hasLanguage
                                            ? ""
                                            : attr.IsXmlLanguage
                                                ? $" when string.Equals(__ans, {Literal(ReservedXmlNamespace)}, global::System.StringComparison.Ordinal)"
                                                : " when __ans.Length == 0";
                                        w.WriteLine($"case {Literal(attr.XmlName)}{whenClause}: __ai = {i}; break;");
                                    }
                                }
                            }
                            using (w.Else())
                            {
                                w.WriteLine("string __aln = r.LocalName;");
                                for (int i = 0; i < attrMembers.Length; i++)
                                {
                                    var attr = attrMembers[i];
                                    string nsCond = !hasLanguage
                                        ? ""
                                        : attr.IsXmlLanguage
                                            ? $" && string.Equals(__ans, {Literal(ReservedXmlNamespace)}, global::System.StringComparison.Ordinal)"
                                            : " && __ans.Length == 0";
                                    w.WriteLine($"{(i == 0 ? "if" : "else if")} (string.Equals(__aln, {Literal(attr.XmlName)}, global::System.StringComparison.OrdinalIgnoreCase){nsCond}) __ai = {i};");
                                }
                            }
                        }
                        using (w.Switch("__ai"))
                        {
                            for (int i = 0; i < attrMembers.Length; i++)
                            {
                                var attr = attrMembers[i];
                                string wordVar = "__seen" + (i / 64).ToString(CultureInfo.InvariantCulture);
                                string bitLit = "(1UL << " + (i % 64).ToString(CultureInfo.InvariantCulture) + ")";
                                using (w.Case(i.ToString(CultureInfo.InvariantCulture)))
                                {
                                    w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                    w.WriteLine($"{wordVar} |= {bitLit};");
                                    if (!attr.IsIgnoredWhenReading)
                                    {
                                        var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, attr, modelIndex, plan, metaProps);
                                        EmitCoreReadAttributeAssignment(w, coreAssembly, attr.Type, assignPrefix, assignSuffix);
                                    }
                                    w.WriteLine("break;");
                                }
                            }
                            if (modelUnmapped == 1)
                                w.WriteLine("default: global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
                            else if (modelUnmapped is null)
                                w.WriteLine("default: if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
                        }
                    }
                    w.WriteCall("r.MoveToElement");
                }
            }
            else if (modelUnmapped == 1)
            {
                if (hasUnionRead)
                    w.WriteLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, true, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, true, __polyDispatched);");
                else
                    w.WriteLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, true, __polyDispatched);" : "__ValidateScalarAttrsCore(r, true);");
            }
            else if (modelUnmapped is null)
            {
                if (hasUnionRead)
                    w.WriteLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, __disallowOpt, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);");
                else
                    w.WriteLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);" : "__ValidateScalarAttrsCore(r, __disallowOpt);");
            }

            // 2. [XmlText]
            if (textMember is { } tm)
            {
                var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, tm, modelIndex, plan, metaProps);
                var tt = UnwrapNullable(coreAssembly, tm.Type);
                bool nullableVal = IsNullableValueType(tm.Type);
                bool canBoundedText = CanEmitCoreReaderBoundedText(coreAssembly);
                string textArgs = canBoundedText ? "(r, __depth, 64)" : "(r)";
                string readStringExpr = modelUnmapped switch
                {
                    1 => "__ReadStrictTextElementStringCore(r)",
                    0 => "global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString" + textArgs,
                    _ => "(__disallowOpt ? __ReadStrictTextElementStringCore(r) : global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString" + textArgs + ")",
                };
                string readBase64Expr = modelUnmapped switch
                {
                    1 => "__ReadStrictTextElementBase64Core(r)",
                    0 => "global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64" + textArgs,
                    _ => "(__disallowOpt ? __ReadStrictTextElementBase64Core(r) : global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64" + textArgs + ")",
                };

                var textCache = CoreAssemblyCache.Get(coreAssembly);
                string disallowQTextArg = modelUnmapped switch
                {
                    1 => "true",
                    0 => "false",
                    _ => "__disallowOpt",
                };
                if (tt is INamedTypeSymbol qTextNamed && textCache.IsXmlQualifiedNameType(qTextNamed))
                {
                    w.WriteLine($"{assignPrefix}__ReadCoreQualifiedNameText(r, __depth, {disallowQTextArg}){assignSuffix}");
                }
                else if (tt is INamedTypeSymbol eTextNamed && textCache.IsXmlExpandedNameType(eTextNamed))
                {
                    w.WriteLine($"{assignPrefix}__ReadCoreExpandedNameText(r, __depth, {disallowQTextArg}){assignSuffix}");
                }
                else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
                {
                    w.WriteLine($"{assignPrefix}{readBase64Expr}{assignSuffix}");
                }
                else if (!nullableVal && tt is INamedTypeSymbol memTextNamed && textCache.IsMemoryByteType(memTextNamed))
                {
                    w.WriteLine($"{assignPrefix}new global::System.Memory<byte>({readBase64Expr}){assignSuffix}");
                }
                else if (!nullableVal && tt is INamedTypeSymbol romTextNamed && textCache.IsReadOnlyMemoryByteType(romTextNamed))
                {
                    w.WriteLine($"{assignPrefix}new global::System.ReadOnlyMemory<byte>({readBase64Expr}){assignSuffix}");
                }
                else if (tt.SpecialType == SpecialType.System_String)
                {
                    w.WriteLine($"{assignPrefix}{readStringExpr}{assignSuffix}");
                }
                else if (nullableVal)
                {
                    w.WriteLine($"string __tx = {readStringExpr};");
                    using (w.If("__tx.Length == 0"))
                    {
                        if (!tm.IsSetNullable)
                            w.WriteLine($"if (__respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Member '{tm.XmlName}' does not allow a null input.")});");
                        w.WriteLine($"{assignPrefix}null!{assignSuffix}");
                    }
                    using (w.Else())
                    {
                        w.WriteIndented(assignPrefix);
                        AppendCoreParseScalarExpr(w, coreAssembly, tt, "__tx");
                        w.AppendLine(assignSuffix);
                    }
                }
                else
                {
                    w.WriteIndented(assignPrefix);
                    AppendCoreParseScalarExpr(w, coreAssembly, tt, readStringExpr);
                    w.AppendLine(assignSuffix);
                }
                EmitCoreReadRequiredChecks(w, requiredChecks);
                EmitCoreReadApplyDefaults(w, coreAssembly, m, modelIndex, plan, metaProps, defaultChecks);
                w.WriteReturn("__res");
                return;
            }

            // 3. Elements
            w.WriteLine("bool __empty = r.IsEmptyElement;");
            w.WriteCall("r.ReadStartElement");
            if (requiredChecks.Count == 0 && defaultChecks.Count == 0)
            {
                w.WriteLine("if (__empty) return __res;");
            }
            else
            {
                using (w.If("__empty"))
                {
                    EmitCoreReadRequiredChecks(w, requiredChecks);
                    EmitCoreReadApplyDefaults(w, coreAssembly, m, modelIndex, plan, metaProps, defaultChecks);
                    w.WriteReturn("__res");
                }
            }

            // Declare accumulators for unwrapped collections and choice collections
            var unwrappedIndices = new List<(int ElemIndex, FastMember Member, ITypeSymbol ItemType, FastCollectionKind CollectionKind)>();
            var choiceColIndices = new List<(int ElemIndex, FastMember Member, FastCollectionKind CollectionKind)>();
            for (int i = 0; i < elemMembers.Length; i++)
            {
                var elem = elemMembers[i];
                if (elem.IsIgnoredWhenReading) continue;
                if (elem.ChoicePlan is { IsCollection: true } chCp)
                {
                    if (TryClassifyFastCollection(coreAssembly, module, elem.Type, out var cColKind, out var cItemType))
                    {
                        choiceColIndices.Add((i, elem, cColKind));
                        w.WriteLine($"global::System.Collections.Generic.List<{FormatTypeNoTupleNames(cItemType, includeNullable: true)}>? __chCol{i} = null;");
                        if (chCp.IdentifierTarget is not null && CanWriteChoiceIdTarget(chCp.IdentifierTarget) && chCp.IdentifierEnumType is not null)
                        {
                            w.WriteLine($"global::System.Collections.Generic.List<{FormatTypeNoTupleNames(chCp.IdentifierEnumType)}>? __chIdCol{i} = null;");
                        }
                    }
                    continue;
                }
                if (!elem.IsUnwrapped) continue;
                if (!TryClassifyFastCollection(coreAssembly, module, elem.Type, out var colKind, out var itemType)) continue;
                unwrappedIndices.Add((i, elem, itemType, colKind));
                var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
                w.WriteLine($"global::System.Collections.Generic.List<{itemFull}>? __u{i} = null;");
            }

            string skipChildStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
                : "r.Skip();";

            if (elemMembers.Length > 0)
                w.WriteLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");

            using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
            {
                w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                using (w.If("r.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                {
                    w.WriteLine("string __ln = r.LocalName;");
                    w.WriteLine("string __ns = r.NamespaceURI;");

                    void EmitNonChoiceElementBranch(int i, bool isFirstInChain, bool emitContinue)
                    {
                        var elem = elemMembers[i];
                        string elemName = elem.XmlName;
                        string elemNs = elem.Namespace;
                        string suffix = i.ToString(CultureInfo.InvariantCulture);
                        string cond = $"string.Equals(__ln, {Literal(elemName)}, __cmp) && string.Equals(__ns, {Literal(elemNs)}, global::System.StringComparison.Ordinal)";
                        using (isFirstInChain ? w.If(cond) : w.ElseIf(cond))
                        {
                            if (elem.IsUnwrapped)
                            {
                                if (elemTrackIndex[i] >= 0)
                                {
                                    int trackIdx = elemTrackIndex[i];
                                    string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                                    string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                                    w.WriteLine($"{wordVar} |= {bitLit};");
                                }
                                if (elem.IsIgnoredWhenReading)
                                {
                                    w.WriteLine(skipChildStmt);
                                }
                                else
                                {
                                    TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var itemType);
                                    var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
                                    var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                                    bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawItemModel &&
                                        IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawItemModel)) &&
                                        readSet.Contains(NormalizeTupleNamedType(rawItemModel));
                                    if (!itemIsModel)
                                        w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                                    w.WriteIndented($"(__u{suffix} ??= new global::System.Collections.Generic.List<{itemFull}>()).Add(");
                                    AppendCoreReadItemExpression(w, coreAssembly, itemType, readSet, "__depth + 1", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                                    w.AppendLine(");");
                                }
                            }
                            else
                            {
                                int trackIdx = elemTrackIndex[i];
                                string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                                string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                                w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                w.WriteLine($"{wordVar} |= {bitLit};");

                                if (elem.IsIgnoredWhenReading)
                                {
                                    w.WriteLine(skipChildStmt);
                                }
                                else
                                {
                                    var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, elem, modelIndex, plan, metaProps);
                                    EmitCoreReadElementProperty(w, coreAssembly, module, m, elem, assignPrefix, assignSuffix, readSet, leafConverters, dictCoreReadPlans, canUsePropItem, emitReqCtor, suffix, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
                                }
                            }
                            if (emitContinue)
                                w.WriteLine("continue;");
                        }
                    }

                    string unknownElemStmt = modelUnmapped switch
                    {
                        1 => "global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");",
                        0 => skipChildStmt,
                        _ => "if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); " + skipChildStmt,
                    };

                    bool hasAnyChoice = false;
                    for (int i = 0; i < elemMembers.Length; i++)
                    {
                        if (elemMembers[i].IsChoice) { hasAnyChoice = true; break; }
                    }
                    SortedDictionary<int, List<int>>? lenGroups = null;
                    if (!hasAnyChoice && elemMembers.Length >= 4)
                    {
                        lenGroups = [];
                        for (int i = 0; i < elemMembers.Length; i++)
                        {
                            int len = elemMembers[i].XmlName.Length;
                            if (!lenGroups.TryGetValue(len, out var bucket))
                            {
                                bucket = [];
                                lenGroups[len] = bucket;
                            }
                            bucket.Add(i);
                        }
                    }

                    if (lenGroups is { Count: >= 2 })
                    {
                        using (w.Switch("__ln.Length"))
                        {
                            foreach (var kv in lenGroups)
                            {
                                w.WriteLine($"case {kv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                using (w.IndentScope())
                                {
                                    for (int bi = 0; bi < kv.Value.Count; bi++)
                                        EmitNonChoiceElementBranch(kv.Value[bi], isFirstInChain: bi == 0, emitContinue: true);
                                    w.WriteLine("break;");
                                }
                            }
                        }
                        w.WriteLine(unknownElemStmt);
                    }
                    else
                    {
                        bool firstBranch = true;
                        for (int i = 0; i < elemMembers.Length; i++)
                        {
                            var elem = elemMembers[i];
                            if (elem.IsChoice)
                            {
                                EmitChoiceCoreReadMember(w, m, modelIndex, elem, i, elemTrackIndex[i], plan, metaProps, coreAssembly, module, readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, emitReqCtor, contextType, firstBranch);
                                firstBranch = false;
                                continue;
                            }
                            EmitNonChoiceElementBranch(i, firstBranch, emitContinue: false);
                            firstBranch = false;
                        }

                        if (!firstBranch)
                        {
                            using (w.Else())
                                w.WriteLine(unknownElemStmt);
                        }
                        else
                        {
                            w.WriteLine(unknownElemStmt);
                        }
                    }

                    w.WriteLine("continue;");
                }
                using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                {
                    w.WriteLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");");
                }
                w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            }
            w.WriteCall("r.ReadEndElement");

            foreach (var (elemIndex, member, _, colKind) in unwrappedIndices)
            {
                string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
                var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
                w.WriteLine($"if ({uVar} is not null) {assignPrefix}{FormatCoreMaterializeCollectionExpr(uVar, colKind)}{assignSuffix}");
            }
            foreach (var (elemIndex, member, colKind) in choiceColIndices)
            {
                string cVar = "__chCol" + elemIndex.ToString(CultureInfo.InvariantCulture);
                var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
                using (w.If($"{cVar} is not null"))
                {
                    w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr(cVar, colKind)}{assignSuffix}");
                    var cp = member.ChoicePlan!;
                    if (cp.IdentifierTarget is { } idTarget && CanWriteChoiceIdTarget(idTarget) && cp.IdentifierEnumType is not null)
                    {
                        string idListVar = "__chIdCol" + elemIndex.ToString(CultureInfo.InvariantCulture);
                        var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, m, modelIndex, member.Symbol, idTarget, "__res");
                        string idExpr = string.Equals(cp.IdentifierFactoryKind, "Array", StringComparison.Ordinal)
                            ? idListVar + "!.ToArray()"
                            : idListVar + "!";
                        w.WriteLine($"{idPrefix}{idExpr}{idSuffix}");
                    }
                }
            }

            EmitCoreReadRequiredChecks(w, requiredChecks);
            EmitCoreReadApplyDefaults(w, coreAssembly, m, modelIndex, plan, metaProps, defaultChecks);
            w.WriteReturn("__res");
        }
    }

    private static void EmitCoreReadParameterizedModelMethod(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        int modelIndex,
        FastReadConstructionPlan plan,
        HashSet<INamedTypeSymbol> readSet,
        LeafConverterRegistry leafConverters,
        DictCoreReadPlanTable dictCoreReadPlans,
        bool canUsePropItem,
        bool emitReqCtor,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        ArrayItemPlanTable? arrayItemCoreReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        bool hasUnionRead = coreUnionPlans is { Count: > 0 };
        bool hasPolyRead = (corePolyPlans is { Count: > 0 }) || hasUnionRead;
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var ctor = plan.Constructor!;
        var ctorInputParams = GetInputParameters(ctor);
        var metaProps = (plan.UsesUnsafeInitSetters || (plan.UsesUnsafeConstructor && plan.Initializers.Length > 0))
            ? ReadableProperties(coreAssembly, m).Where(p => GetKind(coreAssembly, p) is not null).ToArray()
            : [];
        int? modelUnmapped = GetModelUnmappedHandling(coreAssembly, m);

        var attrMembers = GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var textMember = GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var elemMembers = textMember is not null
            ? []
            : GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);

        var ctorOrInitProps = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        for (int cIdx = 0; cIdx < ctorInputParams.Length; cIdx++)
        {
            var cp = ctorInputParams[cIdx];
            for (int i = 0; i < attrMembers.Length; i++)
            {
                if (attrMembers[i].Symbol is { } asy &&
                    string.Equals(asy.Name, cp.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(attrMembers[i].Type, cp.Type))
                {
                    ctorOrInitProps.Add(asy);
                }
            }
            if (textMember is { Symbol: { } tsy } tmBind &&
                string.Equals(tsy.Name, cp.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(tmBind.Type, cp.Type))
            {
                ctorOrInitProps.Add(tsy);
            }
            for (int i = 0; i < elemMembers.Length; i++)
            {
                if (elemMembers[i].Symbol is { } esy &&
                    string.Equals(esy.Name, cp.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(elemMembers[i].Type, cp.Type))
                {
                    ctorOrInitProps.Add(esy);
                }
            }
        }
        for (int initIdx = 0; initIdx < plan.Initializers.Length; initIdx++)
            ctorOrInitProps.Add(plan.Initializers[initIdx]);

        using (w.Method($"private {full} __ReadCore_{FastMethodName(m)}(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{(emitReqCtor ? ", bool __respectReqCtor" : "")}{(hasPolyRead ? ", bool __polyDispatched = false" : "")}{(hasUnionRead ? ", string? __uDiscLocal = null, string? __uDiscNs = null" : "")})"))
        {
            w.WriteLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            if (hasPolyRead)
            {
                w.WriteLine($"if (!__polyDispatched) __ValidateCoreNonPolyAttrs(r, {Literal(GetFastRoot(coreAssembly, m))}, {Literal(GetRootNamespace(coreAssembly, m))});");
            }

            int totalTracked = attrMembers.Length + elemMembers.Length;
            int seenWords = (totalTracked + 63) / 64;
            for (int sw = 0; sw < seenWords; sw++)
                w.WriteLine($"ulong __seen{sw} = 0;");

            var unboundAttrIds = new int[attrMembers.Length];
            var unboundElemIds = new int[elemMembers.Length];
            int unboundTextId = -1;
            var unboundMembers = new List<(int Id, FastMember Member, string LocalVar)>();
            var requiredChecks = new List<(string WordVar, string BitLit, string XmlName)>();
            var reqCtorChecks = new List<(string WordVar, string BitLit, string XmlName)>();
            var unboundDefaultChecks = new List<(string WordVar, string BitLit, FastMember Member)>();
            var localLookup = new Dictionary<ISymbol, (string LocalExpr, string? SeenExpr, FastMember Member)>(SymbolEqualityComparer.Default);

            for (int i = 0; i < attrMembers.Length; i++)
            {
                unboundAttrIds[i] = -1;
                string wordVar = "__seen" + (i / 64).ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + (i % 64).ToString(CultureInfo.InvariantCulture) + ")";
                var attr = attrMembers[i];
                if (attr.IsRequired)
                    requiredChecks.Add((wordVar, bitLit, attr.XmlName));
                else if (IsRequiredCtorParamProperty(coreAssembly, module, m, attr.Symbol, contextPreserveInitOnly))
                    reqCtorChecks.Add((wordVar, bitLit, attr.XmlName));
                if (attr.IsIgnoredWhenReading)
                    continue;

                string localVar = "__a" + i.ToString(CultureInfo.InvariantCulture);
                w.WriteLine($"{FormatTypeNoTupleNames(attr.Type, includeNullable: true)} {localVar} = default!;");
                if (attr.Symbol is { } asy)
                {
                    localLookup[asy] = (localVar, "(" + wordVar + " & " + bitLit + ") != 0", attr);
                    if (!ctorOrInitProps.Contains(asy))
                    {
                        int uid = unboundMembers.Count;
                        unboundAttrIds[i] = uid;
                        unboundMembers.Add((uid, attr, localVar));
                        if (attr.HasDefaultValue)
                            unboundDefaultChecks.Add((wordVar, bitLit, attr));
                    }
                }
            }

            if (textMember is { } tmDecl)
            {
                string localVar = "__t0";
                w.WriteLine($"{FormatTypeNoTupleNames(tmDecl.Type, includeNullable: true)} {localVar} = default!;");
                if (tmDecl.Symbol is { } tsy)
                {
                    localLookup[tsy] = (localVar, null, tmDecl);
                    if (!ctorOrInitProps.Contains(tsy))
                    {
                        unboundTextId = unboundMembers.Count;
                        unboundMembers.Add((unboundTextId, tmDecl, localVar));
                    }
                }
            }

            var unwrappedList = new List<(int ElemIndex, FastMember Member, ITypeSymbol ItemType, FastCollectionKind CollectionKind)>();
            for (int i = 0; i < elemMembers.Length; i++)
            {
                unboundElemIds[i] = -1;
                int trackIdx = attrMembers.Length + i;
                string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                var elem = elemMembers[i];
                if (elem.IsRequired)
                    requiredChecks.Add((wordVar, bitLit, elem.XmlName));
                else if (IsRequiredCtorParamProperty(coreAssembly, module, m, elem.Symbol, contextPreserveInitOnly))
                    reqCtorChecks.Add((wordVar, bitLit, elem.XmlName));
                if (elem.IsIgnoredWhenReading)
                    continue;

                string localVar = "__e" + i.ToString(CultureInfo.InvariantCulture);
                w.WriteLine($"{FormatTypeNoTupleNames(elem.Type, includeNullable: true)} {localVar} = default!;");
                if ((elem.IsUnwrapped || elem.ChoicePlan is { IsCollection: true }) && TryClassifyFastCollection(coreAssembly, module, elem.Type, out var ck, out var it))
                {
                    unwrappedList.Add((i, elem, it, ck));
                    w.WriteLine($"global::System.Collections.Generic.List<{FormatTypeNoTupleNames(it, includeNullable: true)}>? __u{i} = null;");
                }

                if (elem.Symbol is { } esy)
                {
                    localLookup[esy] = (localVar, "(" + wordVar + " & " + bitLit + ") != 0", elem);
                    if (!ctorOrInitProps.Contains(esy))
                    {
                        int uid = unboundMembers.Count;
                        unboundElemIds[i] = uid;
                        unboundMembers.Add((uid, elem, localVar));
                        if (elem.HasDefaultValue)
                            unboundDefaultChecks.Add((wordVar, bitLit, elem));
                    }
                }
            }

            bool packedOrd = unboundMembers.Count <= 16;
            if (unboundMembers.Count > 0)
            {
                if (packedOrd)
                    w.WriteLine("ulong __ord = 0;");
                else
                    w.WriteLine($"var __ord = new int[{unboundMembers.Count}];");
                w.WriteLine("int __ordN = 0;");
            }
            bool trackUnwrappedOrder = unwrappedList.Count >= 2;
            bool packedUOrd = unwrappedList.Count <= 16;
            if (trackUnwrappedOrder)
            {
                if (packedUOrd)
                    w.WriteLine("ulong __uOrd = 0;");
                else
                    w.WriteLine($"var __uOrd = new int[{unwrappedList.Count}];");
                w.WriteLine("int __uOrdN = 0;");
            }

            string FormatOrdPush(int uid) => packedOrd
                ? string.Create(CultureInfo.InvariantCulture, $"__ord |= ((ulong){uid} << (__ordN * 4)); __ordN++;")
                : string.Create(CultureInfo.InvariantCulture, $"__ord[__ordN++] = {uid};");

            // 1. Attributes
            if (attrMembers.Length > 0)
            {
                using (w.If("r.HasAttributes && r.MoveToFirstAttribute()"))
                {
                    using (w.DoWhile("r.MoveToNextAttribute()"))
                    {
                        w.WriteLine("string __ans = r.NamespaceURI;");
                        w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
                        w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
                        if (hasUnionRead)
                            w.WriteLine("if (__uDiscLocal is not null && string.Equals(r.LocalName, __uDiscLocal, global::System.StringComparison.Ordinal) && string.Equals(__ans, __uDiscNs, global::System.StringComparison.Ordinal)) continue;");
                        if (hasPolyRead)
                        {
                            w.WriteLine($"{(hasUnionRead ? "if (__uDiscLocal is null && (" : "if (")}(__polyDispatched && __IsCoreConsumedDiscAttr(r.LocalName, __ans)) || (Options.UseXsiTypeDiscriminator && string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"type\", global::System.StringComparison.Ordinal))){(hasUnionRead ? ")" : "")} continue;");
                        }
                        bool hasLanguage = Array.Exists(attrMembers, static a => a.IsXmlLanguage);
                        w.WriteLine("int __ai = -1;");
                        using (w.ConditionalBlock(!hasLanguage, "if (__ans.Length == 0)"))
                        {
                            using (w.If("!__ignoreCase"))
                            {
                                using (w.Switch("r.LocalName"))
                                {
                                    for (int i = 0; i < attrMembers.Length; i++)
                                    {
                                        var attr = attrMembers[i];
                                        string whenClause = !hasLanguage
                                            ? ""
                                            : attr.IsXmlLanguage
                                                ? $" when string.Equals(__ans, {Literal(ReservedXmlNamespace)}, global::System.StringComparison.Ordinal)"
                                                : " when __ans.Length == 0";
                                        w.WriteLine($"case {Literal(attr.XmlName)}{whenClause}: __ai = {i}; break;");
                                    }
                                }
                            }
                            using (w.Else())
                            {
                                w.WriteLine("string __aln = r.LocalName;");
                                for (int i = 0; i < attrMembers.Length; i++)
                                {
                                    var attr = attrMembers[i];
                                    string nsCond = !hasLanguage
                                        ? ""
                                        : attr.IsXmlLanguage
                                            ? $" && string.Equals(__ans, {Literal(ReservedXmlNamespace)}, global::System.StringComparison.Ordinal)"
                                            : " && __ans.Length == 0";
                                    w.WriteLine($"{(i == 0 ? "if" : "else if")} (string.Equals(__aln, {Literal(attr.XmlName)}, global::System.StringComparison.OrdinalIgnoreCase){nsCond}) __ai = {i};");
                                }
                            }
                        }
                        using (w.Switch("__ai"))
                        {
                            for (int i = 0; i < attrMembers.Length; i++)
                            {
                                var attr = attrMembers[i];
                                string wordVar = "__seen" + (i / 64).ToString(CultureInfo.InvariantCulture);
                                string bitLit = "(1UL << " + (i % 64).ToString(CultureInfo.InvariantCulture) + ")";
                                using (w.Case(i.ToString(CultureInfo.InvariantCulture)))
                                {
                                    w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                    w.WriteLine($"{wordVar} |= {bitLit};");
                                    if (!attr.IsIgnoredWhenReading)
                                    {
                                        EmitCoreReadAttributeAssignment(w, coreAssembly, attr.Type, string.Create(CultureInfo.InvariantCulture, $"__a{i} = "), ";");
                                        if (unboundAttrIds[i] >= 0)
                                            w.WriteLine(FormatOrdPush(unboundAttrIds[i]));
                                    }
                                    w.WriteLine("break;");
                                }
                            }
                            if (modelUnmapped == 1)
                                w.WriteLine("default: global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
                            else if (modelUnmapped is null)
                                w.WriteLine("default: if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
                        }
                    }
                    w.WriteCall("r.MoveToElement");
                }
            }
            else if (modelUnmapped == 1)
            {
                if (hasUnionRead)
                    w.WriteLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, true, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, true, __polyDispatched);");
                else
                    w.WriteLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, true, __polyDispatched);" : "__ValidateScalarAttrsCore(r, true);");
            }
            else if (modelUnmapped is null)
            {
                if (hasUnionRead)
                    w.WriteLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, __disallowOpt, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);");
                else
                    w.WriteLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);" : "__ValidateScalarAttrsCore(r, __disallowOpt);");
            }

            // 2. [XmlText] or Elements
            if (textMember is { } tm)
            {
                var tt = UnwrapNullable(coreAssembly, tm.Type);
                bool nullableVal = IsNullableValueType(tm.Type);
                bool canBoundedText = CanEmitCoreReaderBoundedText(coreAssembly);
                string textArgs = canBoundedText ? "(r, __depth, 64)" : "(r)";
                string readStringExpr = modelUnmapped switch
                {
                    1 => "__ReadStrictTextElementStringCore(r)",
                    0 => "global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString" + textArgs,
                    _ => "(__disallowOpt ? __ReadStrictTextElementStringCore(r) : global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementString" + textArgs + ")",
                };
                string readBase64Expr = modelUnmapped switch
                {
                    1 => "__ReadStrictTextElementBase64Core(r)",
                    0 => "global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64" + textArgs,
                    _ => "(__disallowOpt ? __ReadStrictTextElementBase64Core(r) : global::CoreXml.Internal.CoreXmlFastHelper.ReadTextElementBase64" + textArgs + ")",
                };
                var textCache = CoreAssemblyCache.Get(coreAssembly);
                string disallowQTextArg = modelUnmapped switch
                {
                    1 => "true",
                    0 => "false",
                    _ => "__disallowOpt",
                };
                if (tt is INamedTypeSymbol qTextNamed && textCache.IsXmlQualifiedNameType(qTextNamed))
                    w.WriteLine($"__t0 = __ReadCoreQualifiedNameText(r, __depth, {disallowQTextArg});");
                else if (tt is INamedTypeSymbol eTextNamed && textCache.IsXmlExpandedNameType(eTextNamed))
                    w.WriteLine($"__t0 = __ReadCoreExpandedNameText(r, __depth, {disallowQTextArg});");
                else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
                    w.WriteLine($"__t0 = {readBase64Expr};");
                else if (!nullableVal && tt is INamedTypeSymbol memTextNamed && textCache.IsMemoryByteType(memTextNamed))
                    w.WriteLine($"__t0 = new global::System.Memory<byte>({readBase64Expr});");
                else if (!nullableVal && tt is INamedTypeSymbol romTextNamed && textCache.IsReadOnlyMemoryByteType(romTextNamed))
                    w.WriteLine($"__t0 = new global::System.ReadOnlyMemory<byte>({readBase64Expr});");
                else if (tt.SpecialType == SpecialType.System_String)
                    w.WriteLine($"__t0 = {readStringExpr};");
                else if (nullableVal)
                {
                    w.WriteLine($"string __tx = {readStringExpr};");
                    using (w.If("__tx.Length == 0"))
                    {
                        if (!tm.IsSetNullable)
                            w.WriteLine($"if (__respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Member '{tm.XmlName}' does not allow a null input.")});");
                        w.WriteLine("__t0 = null!;");
                    }
                    using (w.Else())
                    {
                        w.WriteIndented("__t0 = ");
                        AppendCoreParseScalarExpr(w, coreAssembly, tt, "__tx");
                        w.AppendLine(";");
                    }
                }
                else
                {
                    w.WriteIndented("__t0 = ");
                    AppendCoreParseScalarExpr(w, coreAssembly, tt, readStringExpr);
                    w.AppendLine(";");
                }
                if (unboundTextId >= 0)
                    w.WriteLine(FormatOrdPush(unboundTextId));
            }
            else
            {
                string skipChildStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                    ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
                    : "r.Skip();";
                w.WriteLine("bool __empty = r.IsEmptyElement;");
                w.WriteCall("r.ReadStartElement");
                using (w.If("!__empty"))
                {
                    if (elemMembers.Length > 0)
                        w.WriteLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
                    using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                    {
                        w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                        using (w.If("r.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                        {
                            w.WriteLine("string __ln = r.LocalName;");
                            w.WriteLine("string __ns = r.NamespaceURI;");

                            void EmitParamNonChoiceBranch(int i, bool isFirstInChain, bool emitContinue)
                            {
                                var elem = elemMembers[i];
                                string elemName = elem.XmlName;
                                string elemNs = elem.Namespace;
                                string suffix = i.ToString(CultureInfo.InvariantCulture);
                                int trackIdx = attrMembers.Length + i;
                                string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                                string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                                string cond = $"string.Equals(__ln, {Literal(elemName)}, __cmp) && string.Equals(__ns, {Literal(elemNs)}, global::System.StringComparison.Ordinal)";
                                using (isFirstInChain ? w.If(cond) : w.ElseIf(cond))
                                {
                                    if (elem.IsUnwrapped)
                                    {
                                        if (elem.IsIgnoredWhenReading)
                                        {
                                            w.WriteLine($"{wordVar} |= {bitLit};");
                                            w.WriteLine(skipChildStmt);
                                        }
                                        else
                                        {
                                            if (trackUnwrappedOrder)
                                            {
                                                int uSlot = unwrappedList.FindIndex(x => x.ElemIndex == i);
                                                string uSlotText = uSlot.ToString(CultureInfo.InvariantCulture);
                                                string ordPush = packedUOrd
                                                    ? $"__uOrd |= ((ulong){uSlotText} << (__uOrdN * 4)); __uOrdN++;"
                                                    : $"__uOrd[__uOrdN++] = {uSlotText};";
                                                w.WriteLine($"if (({wordVar} & {bitLit}) == 0) {{ {ordPush} }}");
                                            }
                                            w.WriteLine($"{wordVar} |= {bitLit};");
                                            TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var itemType);
                                            var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
                                            var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                                            bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawItemModel &&
                                                IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawItemModel)) &&
                                                readSet.Contains(NormalizeTupleNamedType(rawItemModel));
                                            if (!itemIsModel)
                                                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                                            w.WriteIndented($"(__u{suffix} ??= new global::System.Collections.Generic.List<{itemFull}>()).Add(");
                                            AppendCoreReadItemExpression(w, coreAssembly, itemType, readSet, "__depth + 1", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                                            w.AppendLine(");");
                                        }
                                    }
                                    else
                                    {
                                        w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                        w.WriteLine($"{wordVar} |= {bitLit};");
                                        if (elem.IsIgnoredWhenReading)
                                        {
                                            w.WriteLine(skipChildStmt);
                                        }
                                        else
                                        {
                                            EmitCoreReadElementProperty(w, coreAssembly, module, m, elem, string.Create(CultureInfo.InvariantCulture, $"__e{i} = "), ";", readSet, leafConverters, dictCoreReadPlans, canUsePropItem, emitReqCtor, suffix, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
                                            if (unboundElemIds[i] >= 0)
                                                w.WriteLine(FormatOrdPush(unboundElemIds[i]));
                                        }
                                    }
                                    if (emitContinue)
                                        w.WriteLine("continue;");
                                }
                            }

                            string unknownElemStmt = modelUnmapped switch
                            {
                                1 => "global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");",
                                0 => skipChildStmt,
                                _ => "if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); " + skipChildStmt,
                            };

                            bool hasAnyParamChoice = false;
                            for (int i = 0; i < elemMembers.Length; i++)
                            {
                                if (elemMembers[i].IsChoice) { hasAnyParamChoice = true; break; }
                            }
                            SortedDictionary<int, List<int>>? paramLenGroups = null;
                            if (!hasAnyParamChoice && elemMembers.Length >= 4)
                            {
                                paramLenGroups = [];
                                for (int i = 0; i < elemMembers.Length; i++)
                                {
                                    int len = elemMembers[i].XmlName.Length;
                                    if (!paramLenGroups.TryGetValue(len, out var bucket))
                                    {
                                        bucket = [];
                                        paramLenGroups[len] = bucket;
                                    }
                                    bucket.Add(i);
                                }
                            }

                            if (paramLenGroups is { Count: >= 2 })
                            {
                                using (w.Switch("__ln.Length"))
                                {
                                    foreach (var kv in paramLenGroups)
                                    {
                                        w.WriteLine($"case {kv.Key.ToString(CultureInfo.InvariantCulture)}:");
                                        using (w.IndentScope())
                                        {
                                            for (int bi = 0; bi < kv.Value.Count; bi++)
                                                EmitParamNonChoiceBranch(kv.Value[bi], isFirstInChain: bi == 0, emitContinue: true);
                                            w.WriteLine("break;");
                                        }
                                    }
                                }
                                w.WriteLine(unknownElemStmt);
                            }
                            else
                            {
                                bool firstBranch = true;
                                for (int i = 0; i < elemMembers.Length; i++)
                                {
                                    var elem = elemMembers[i];
                                    string suffix = i.ToString(CultureInfo.InvariantCulture);
                                    int trackIdx = attrMembers.Length + i;
                                    string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                                    string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";

                                    if (elem.IsChoice)
                                    {
                                        var cp = elem.ChoicePlan!;
                                        string memberCastType = FormatTypeNoTupleNames(elem.Type, includeNullable: true);
                                        for (int bi = 0; bi < cp.Branches.Length; bi++)
                                        {
                                            var br = cp.Branches[bi];
                                            string brCond = $"string.Equals(__ln, {Literal(br.Name)}, __cmp) && string.Equals(__ns, {Literal(br.NamespaceUri)}, global::System.StringComparison.Ordinal)";
                                            using (firstBranch ? w.If(brCond) : w.ElseIf(brCond))
                                            {
                                                firstBranch = false;
                                                if (elem.IsIgnoredWhenReading)
                                                {
                                                    if (!cp.IsCollection)
                                                    {
                                                        w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                                        w.WriteLine($"{wordVar} |= {bitLit};");
                                                    }
                                                    w.WriteLine(skipChildStmt);
                                                }
                                                else if (!cp.IsCollection)
                                                {
                                                    w.WriteLine($"if (({wordVar} & {bitLit}) != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                                    w.WriteLine($"{wordVar} |= {bitLit};");
                                                    string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);
                                                    w.WriteLine($"{brFull} __cv = default!;");
                                                    EmitCoreReadTypedValueIntoVar(w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv", "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"pcrch{i}_{bi}"));
                                                    if (!elem.IsSetNullable && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                                                        w.WriteLine($"if (__cv is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Member '{elem.XmlName}' does not allow a null input.")});");
                                                    w.WriteLine($"__e{suffix} = ({memberCastType})__cv;");
                                                    if (unboundElemIds[i] >= 0)
                                                        w.WriteLine(FormatOrdPush(unboundElemIds[i]));
                                                }
                                                else
                                                {
                                                    if (trackUnwrappedOrder)
                                                    {
                                                        int uSlot = unwrappedList.FindIndex(x => x.ElemIndex == i);
                                                        string uSlotText = uSlot.ToString(CultureInfo.InvariantCulture);
                                                        string ordPush = packedUOrd
                                                            ? $"__uOrd |= ((ulong){uSlotText} << (__uOrdN * 4)); __uOrdN++;"
                                                            : $"__uOrd[__uOrdN++] = {uSlotText};";
                                                        w.WriteLine($"if (({wordVar} & {bitLit}) == 0) {{ {ordPush} }}");
                                                    }
                                                    w.WriteLine($"{wordVar} |= {bitLit};");
                                                    TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var cItemType);
                                                    string cItemFull = FormatTypeNoTupleNames(cItemType, includeNullable: true);
                                                    string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);
                                                    w.WriteLine($"{brFull} __cv = default!;");
                                                    EmitCoreReadTypedValueIntoVar(w, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv", "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"pcrchc{i}_{bi}"));
                                                    w.WriteLine($"(__u{suffix} ??= new global::System.Collections.Generic.List<{cItemFull}>()).Add(({cItemFull})__cv);");
                                                }
                                            }
                                        }
                                        continue;
                                    }

                                    EmitParamNonChoiceBranch(i, firstBranch, emitContinue: false);
                                    firstBranch = false;
                                }

                                if (!firstBranch)
                                {
                                    using (w.Else())
                                        w.WriteLine(unknownElemStmt);
                                }
                                else
                                {
                                    w.WriteLine(unknownElemStmt);
                                }
                            }

                            w.WriteLine("continue;");
                        }
                        using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                        {
                            w.WriteLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");");
                        }
                        w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    }
                    w.WriteCall("r.ReadEndElement");
                }

                if (trackUnwrappedOrder)
                {
                    using (w.For("int __uk = 0; __uk < __uOrdN; __uk++"))
                    {
                        if (packedUOrd)
                            w.WriteLine("int __us = (int)((__uOrd >> (__uk * 4)) & 0xFUL);");
                        else
                            w.WriteLine("int __us = __uOrd[__uk];");
                        using (w.Switch("__us"))
                        {
                            for (int uIdx = 0; uIdx < unwrappedList.Count; uIdx++)
                            {
                                var (elemIndex, _, _, colKind) = unwrappedList[uIdx];
                                string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
                                string pushTail = unboundElemIds[elemIndex] >= 0 ? FormatOrdPush(unboundElemIds[elemIndex]) + " " : "";
                                w.WriteLine($"case {uIdx}: if ({uVar} is not null) {{ __e{elemIndex} = {FormatCoreMaterializeCollectionExpr(uVar, colKind)}; {pushTail}}} break;");
                            }
                        }
                    }
                }
                else if (unwrappedList.Count == 1)
                {
                    var (elemIndex, _, _, colKind) = unwrappedList[0];
                    string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
                    string pushTail = unboundElemIds[elemIndex] >= 0 ? " " + FormatOrdPush(unboundElemIds[elemIndex]) : "";
                    w.WriteLine($"if ({uVar} is not null) {{ __e{elemIndex} = {FormatCoreMaterializeCollectionExpr(uVar, colKind)};{pushTail} }}");
                }
            }

            // 3. Required member and required constructor parameter validation
            EmitCoreReadRequiredChecks(w, requiredChecks);
            if (reqCtorChecks.Count > 0)
            {
                using (w.If("__respectReqCtor"))
                {
                    foreach (var (wordVar, bitLit, xmlName) in reqCtorChecks)
                    {
                        w.WriteLine($"if (({wordVar} & {bitLit}) == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Required constructor parameter member '{xmlName}' is missing.")});");
                    }
                }
            }

            // 4. Construct instance
            w.WriteIndented(plan.UsesUnsafeConstructor
                ? $"var __res = {FormatUnsafeCtorCallName(modelIndex, m)}("
                : $"var __res = new {full}(");
            for (int cIdx = 0; cIdx < ctorInputParams.Length; cIdx++)
            {
                if (cIdx > 0) w.Append(", ");
                var param = ctorInputParams[cIdx];
                ISymbol? match = null;
                foreach (var kv in localLookup)
                {
                    var kType = kv.Key is IPropertySymbol kp ? kp.Type : ((IFieldSymbol)kv.Key).Type;
                    if (string.Equals(kv.Key.Name, param.Name, StringComparison.OrdinalIgnoreCase) &&
                        SymbolEqualityComparer.Default.Equals(kType, param.Type))
                    {
                        match = kv.Key;
                        break;
                    }
                }
                if (match is not null)
                {
                    var (rawValExpr, seenExpr, matchedMember) = localLookup[match];
                    bool paramBang = param.Type.IsReferenceType || IsNullableValueType(param.Type);
                    string valExpr = paramBang && !rawValExpr.EndsWith('!')
                        ? rawValExpr + "!"
                        : rawValExpr;
                    string defExpr = FormatFastCtorDefault(param);
                    if (matchedMember.HasDefaultValue && !matchedMember.IsIgnoredWhenReading)
                    {
                        string dvExpr = FormatFastDefaultAssignExpr(coreAssembly, param.Type, matchedMember.DefaultValue);
                        if (paramBang && !dvExpr.EndsWith('!')) dvExpr += "!";
                        defExpr = "(Options.ApplyDefaultValuesOnRead ? " + dvExpr + " : " + defExpr + ")";
                    }
                    if (seenExpr is null)
                        w.Append(valExpr);
                    else
                        w.Append($"({seenExpr} ? {valExpr} : {defExpr})");
                }
                else
                {
                    w.Append(FormatFastCtorDefault(param));
                }
            }
            w.Append(')');
            if (!plan.UsesUnsafeConstructor && plan.Initializers.Length > 0)
            {
                w.Append(" { ");
                for (int initIdx = 0; initIdx < plan.Initializers.Length; initIdx++)
                {
                    if (initIdx > 0) w.Append(", ");
                    var initProp = plan.Initializers[initIdx];
                    var (rawValExpr, seenExpr, matchedMember) = localLookup[initProp];
                    bool initBang = initProp.Type.IsReferenceType || IsNullableValueType(initProp.Type);
                    string valExpr = initBang && !rawValExpr.EndsWith('!')
                        ? rawValExpr + "!"
                        : rawValExpr;
                    string initTypeDisplay = FormatTypeNoTupleNames(initProp.Type, includeNullable: true);
                    string defExpr = "default(" + initTypeDisplay + ")" + (initBang ? "!" : "");
                    if (matchedMember.HasDefaultValue && !matchedMember.IsIgnoredWhenReading)
                    {
                        string dvExpr = FormatFastDefaultAssignExpr(coreAssembly, initProp.Type, matchedMember.DefaultValue);
                        if (initBang && !dvExpr.EndsWith('!')) dvExpr += "!";
                        defExpr = "(Options.ApplyDefaultValuesOnRead ? " + dvExpr + " : " + defExpr + ")";
                    }
                    w.Append($"{Escape(initProp.Name)} = ");
                    if (seenExpr is null)
                        w.Append(valExpr);
                    else
                        w.Append($"({seenExpr} ? {valExpr} : {defExpr})");
                }
                w.Append(" }");
            }
            w.AppendLine(";");
            if (plan.UsesUnsafeConstructor && plan.Initializers.Length > 0)
            {
                for (int initIdx = 0; initIdx < plan.Initializers.Length; initIdx++)
                {
                    var initProp = plan.Initializers[initIdx];
                    var (rawValExpr, seenExpr, matchedMember) = localLookup[initProp];
                    bool initBang = initProp.Type.IsReferenceType || IsNullableValueType(initProp.Type);
                    string valExpr = initBang && !rawValExpr.EndsWith('!')
                        ? rawValExpr + "!"
                        : rawValExpr;
                    string initTypeDisplay = FormatTypeNoTupleNames(initProp.Type, includeNullable: true);
                    string defExpr = "default(" + initTypeDisplay + ")" + (initBang ? "!" : "");
                    if (matchedMember.HasDefaultValue && !matchedMember.IsIgnoredWhenReading)
                    {
                        string dvExpr = FormatFastDefaultAssignExpr(coreAssembly, initProp.Type, matchedMember.DefaultValue);
                        if (initBang && !dvExpr.EndsWith('!')) dvExpr += "!";
                        defExpr = "(Options.ApplyDefaultValuesOnRead ? " + dvExpr + " : " + defExpr + ")";
                    }
                    int metaIdx = Array.FindIndex(metaProps, q => SymbolEqualityComparer.Default.Equals(q, initProp));
                    string recv = initProp.ContainingType.IsValueType ? "ref __res" : "__res";
                    string initArg = seenExpr is null ? valExpr : "(" + seenExpr + " ? " + valExpr + " : " + defExpr + ")";
                    w.WriteLine($"{FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, initProp.ContainingType)}({recv}, {initArg});");
                }
            }

            // 5. Post-ctor unbound assignments in exact XML encounter order
            if (unboundMembers.Count > 0)
            {
                using (w.For("int __k = 0; __k < __ordN; __k++"))
                {
                    if (packedOrd)
                        w.WriteLine("int __slot = (int)((__ord >> (__k * 4)) & 0xFUL);");
                    else
                        w.WriteLine("int __slot = __ord[__k];");
                    using (w.Switch("__slot"))
                    {
                        for (int ui = 0; ui < unboundMembers.Count; ui++)
                        {
                            var (uid, member, localVar) = unboundMembers[ui];
                            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
                            string bang = member.Type.IsReferenceType || IsNullableValueType(member.Type) ? "!" : "";
                            w.WriteLine($"case {uid}: {assignPrefix}{localVar}{bang}{assignSuffix} break;");
                        }
                    }
                }
            }

            // 6. ApplyDefaultValuesOnRead for unseen unbound members
            EmitCoreReadApplyDefaults(w, coreAssembly, m, modelIndex, plan, metaProps, unboundDefaultChecks);
            w.WriteReturn("__res");
        }
    }

    private static void EmitCoreReadApplyDefaults(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps,
        List<(string WordVar, string BitLit, FastMember Member)> defaultChecks)
    {
        if (defaultChecks.Count == 0) return;
        using (w.If("Options.ApplyDefaultValuesOnRead"))
        {
            foreach (var (wordVar, bitLit, member) in defaultChecks)
            {
                var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
                w.WriteLine($"if (({wordVar} & {bitLit}) == 0) {assignPrefix}{FormatFastDefaultAssignExpr(coreAssembly, member.Type, member.DefaultValue)}{assignSuffix}");
            }
        }
    }

    private static void EmitCoreReadRequiredChecks(SourceWriter w, List<(string WordVar, string BitLit, string XmlName)> requiredChecks)
    {
        foreach (var (wordVar, bitLit, xmlName) in requiredChecks)
        {
            w.WriteLine($"if (({wordVar} & {bitLit}) == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Required member '{xmlName}' is missing.")});");
        }
    }

    private static void EmitCoreReadAttributeAssignment(SourceWriter w, IAssemblySymbol coreAssembly, ITypeSymbol type, string assignPrefix, string assignSuffix)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t.SpecialType == SpecialType.System_String)
        {
            w.WriteLine($"{assignPrefix}r.Value{assignSuffix}");
            return;
        }
        if (t is INamedTypeSymbol qAttr)
        {
            var cache = CoreAssemblyCache.Get(coreAssembly);
            if (cache.IsXmlQualifiedNameType(qAttr))
            {
                w.WriteLine($"{assignPrefix}__ParseCoreQualifiedName(r, r.Value){assignSuffix}");
                return;
            }
            if (cache.IsXmlExpandedNameType(qAttr))
            {
                w.WriteLine($"{assignPrefix}__ParseCoreExpandedName(r, r.Value){assignSuffix}");
                return;
            }
        }
        w.WriteIndented(assignPrefix);
        AppendCoreParseScalarExpr(w, coreAssembly, t, "r.Value");
        w.AppendLine(assignSuffix);
    }

    private static void AppendCoreParseScalarExpr(SourceWriter w, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string textExpr)
    {
        if (scalarType is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
        {
            w.Append($"__ParseEnum_{FastMethodName(enumNamed)}({textExpr})");
            return;
        }
        switch (scalarType.SpecialType)
        {
            case SpecialType.System_Boolean:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseBoolean({textExpr})");
                return;
            case SpecialType.System_Char:
                if (CoreAssemblyCache.Get(coreAssembly).CanEmitExtendedFastReadScalars)
                    w.Append($"global::CoreXml.Internal.FastScalar.ParseChar({textExpr})");
                else
                    w.Append($"(char)global::CoreXml.Internal.FastScalar.ParseUInt16({textExpr})");
                return;
            case SpecialType.System_Byte:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseByte({textExpr})");
                return;
            case SpecialType.System_SByte:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseSByte({textExpr})");
                return;
            case SpecialType.System_Int16:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseInt16({textExpr})");
                return;
            case SpecialType.System_UInt16:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseUInt16({textExpr})");
                return;
            case SpecialType.System_Int32:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseInt32({textExpr})");
                return;
            case SpecialType.System_UInt32:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseUInt32({textExpr})");
                return;
            case SpecialType.System_Int64:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseInt64({textExpr})");
                return;
            case SpecialType.System_UInt64:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseUInt64({textExpr})");
                return;
            case SpecialType.System_Single:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseSingle({textExpr})");
                return;
            case SpecialType.System_Double:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseDouble({textExpr})");
                return;
            case SpecialType.System_Decimal:
                w.Append($"global::CoreXml.Internal.FastScalar.ParseDecimal({textExpr})");
                return;
        }

        if (scalarType is INamedTypeSymbol named)
        {
            var cache = CoreAssemblyCache.Get(coreAssembly);
            if (cache.IsBaseExtendedFastScalar(named))
            {
                string? methodName = named.MetadataName switch
                {
                    "DateTime" => "ParseDateTime",
                    "DateTimeOffset" => "ParseDateTimeOffset",
                    "TimeSpan" => "ParseTimeSpan",
                    "Guid" => "ParseGuid",
                    _ => null,
                };
                if (methodName is not null)
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.{methodName}({textExpr})");
                    return;
                }
            }
            if (cache.CanEmitExtendedFastReadScalars && cache.IsExtendedFastScalar(named))
            {
                if (cache.IsXmlHexBinaryType(named))
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.ParseHexBinary({textExpr})");
                    return;
                }
                if (cache.IsMemoryByteType(named))
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.ParseMemoryByte({textExpr})");
                    return;
                }
                if (cache.IsReadOnlyMemoryByteType(named))
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.ParseReadOnlyMemoryByte({textExpr})");
                    return;
                }
                if (cache.IsNet11ExtendedNumeric(named))
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.ParseExtendedNumeric<{named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}>({textExpr})");
                    return;
                }
                string? extMethodName = named.MetadataName switch
                {
                    "Half" => "ParseHalf",
                    "Int128" => "ParseInt128",
                    "UInt128" => "ParseUInt128",
                    "DateOnly" => "ParseDateOnly",
                    "TimeOnly" => "ParseTimeOnly",
                    "Uri" => "ParseUri",
                    "Version" => "ParseVersion",
                    _ => null,
                };
                if (extMethodName is not null)
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.{extMethodName}({textExpr})");
                    return;
                }
            }
            if (cache.CanEmitModernBclFastReadScalars && cache.IsModernBclScalar(named))
            {
                string? modernMethod =
                    cache.IsBigIntegerType(named) ? "ParseBigInteger" :
                    cache.IsRuneType(named) ? "ParseRune" :
                    cache.IsIPAddressType(named) ? "ParseIPAddress" :
                    cache.IsIPNetworkType(named) ? "ParseIPNetwork" :
                    cache.IsIPEndPointType(named) ? "ParseIPEndPoint" :
                    cache.IsTimeZoneInfoType(named) ? "ParseTimeZoneInfo" :
                    cache.IsCultureInfoType(named) ? "ParseCultureInfo" :
                    cache.IsComplexType(named) ? "ParseComplex" :
                    cache.IsArraySegmentByteType(named) ? "ParseArraySegmentByte" : null;
                if (modernMethod is not null)
                {
                    w.Append($"global::CoreXml.Internal.FastScalar.{modernMethod}({textExpr})");
                    return;
                }
            }
        }

        var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        w.Append($"({actualFull})global::CoreXml.Internal.CoreXmlFastHelper.ParseScalar({textExpr}, typeof({actualFull}))");
    }

    private static void EmitCoreReadElementProperty(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        in FastMember member,
        string assignPrefix,
        string assignSuffix,
        HashSet<INamedTypeSymbol> readSet,
        LeafConverterRegistry leafConverters,
        DictCoreReadPlanTable dictCoreReadPlans,
        bool canUsePropItem,
        bool emitReqCtor,
        string suffix,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        ArrayItemPlanTable? arrayItemCoreReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        bool hasPolyRead = (corePolyPlans is { Count: > 0 }) || (coreUnionPlans is { Count: > 0 });
        var type = member.Type;
        var unwrapped = UnwrapNullable(coreAssembly, type);
        bool nullableVal = IsNullableValueType(type);
        bool canBeNull = nullableVal || !type.IsValueType;
        INamedTypeSymbol? unwrappedNorm = unwrapped is INamedTypeSymbol rawUnw ? NormalizeTupleNamedType(rawUnw) : null;
        bool isUnionElem = unwrappedNorm is not null && coreUnionPlans is not null && coreUnionPlans.ContainsKey(unwrappedNorm);
        bool isNonNullStructUnion = isUnionElem && unwrappedNorm!.TypeKind == TypeKind.Struct && !nullableVal;

        using (w.If("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)"))
        {
            if (isNonNullStructUnion)
            {
                w.WriteLine($"{assignPrefix}__ReadCoreNilUnion_{FastMethodName(unwrappedNorm!)}(r, __disallowOpt){assignSuffix}");
            }
            else if (member.HasComplexArrayRules && !member.ArrayIsNullable)
            {
                if (hasPolyRead) w.WriteLine("__ValidateCoreNilDiscriminator(r, false);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
                var typeFull = FormatTypeNoTupleNames(type, includeNullable: false);
                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof({typeFull}));");
            }
            else
            {
                if (hasPolyRead)
                    w.WriteLine("__ValidateCoreNilDiscriminator(r, false);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
                if (canBeNull)
                {
                    if (!member.IsSetNullable)
                        w.WriteLine($"if (__respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Member '{member.XmlName}' does not allow a null input.")});");
                    w.WriteLine($"{assignPrefix}null!{assignSuffix}");
                }
                else
                {
                    var typeFull = FormatTypeNoTupleNames(type, includeNullable: false);
                    w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof({typeFull}));");
                }
            }
        }
        using (w.Else())
        {
            if (member.HasComplexArrayRules && arrayItemCoreReadPlans is not null && arrayItemCoreReadPlans.TryGet(model, member.Symbol, out var arrLevel) && arrLevel is not null)
            {
                w.WriteLine($"{assignPrefix}__ReadCoreArrLevel_{arrLevel.Id}(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")}){assignSuffix}");
                return;
            }

            // Leaf [XmlConverter] element
            if (member.IsLeafConverter && leafConverters.TryGetForMember(member.Symbol, type, out var lcEntry) && lcEntry is not null)
            {
                string fullType = FormatTypeNoTupleNames(type);
                string unwrappedFull = FormatTypeNoTupleNames(unwrapped);
                if (!lcEntry.Meta.IsFactory)
                {
                    string localType = canBeNull
                        ? (nullableVal ? fullType : fullType + "?")
                        : fullType;
                    w.WriteLine($"{localType} __lc{suffix} = global::CoreXml.Internal.FastConverterBridge.ReadCoreLeafWithConverter(r, {lcEntry.AccessExpr}, __depth + 1, Options);");
                    if (canBeNull && !member.IsSetNullable)
                        w.WriteLine($"if (__lc{suffix} is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Member '{member.XmlName}' does not allow a null input.")});");
                    w.WriteLine($"{assignPrefix}__lc{suffix}{(canBeNull ? "!" : "")}{assignSuffix}");
                }
                else
                {
                    w.WriteLine($"object? __lc{suffix} = global::CoreXml.Internal.FastConverterBridge.ReadCoreLeafWithConverter(r, {lcEntry.AccessExpr}, __depth + 1, Options);");
                    if (canBeNull)
                    {
                        if (!member.IsSetNullable)
                            w.WriteLine($"if (__lc{suffix} is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, {Literal($"Member '{member.XmlName}' does not allow a null input.")});");
                        if (nullableVal)
                            w.WriteLine($"{assignPrefix}(__lc{suffix} is null ? default({fullType}) : ({unwrappedFull})__lc{suffix}){assignSuffix}");
                        else
                            w.WriteLine($"{assignPrefix}({fullType})__lc{suffix}!{assignSuffix}");
                    }
                    else
                    {
                        w.WriteLine($"if (__lc{suffix} is null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof({fullType}));");
                        w.WriteLine($"{assignPrefix}({fullType})__lc{suffix}{assignSuffix}");
                    }
                }
                return;
            }

            // Scalar element
            if (unwrapped.SpecialType == SpecialType.System_String)
            {
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine($"{assignPrefix}global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r){assignSuffix}");
            }
            else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
            {
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine($"{assignPrefix}global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r){assignSuffix}");
            }
            else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
            {
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteIndented(assignPrefix);
                AppendCoreReadDirectScalarExpr(w, coreAssembly, namedScalar);
                w.AppendLine(assignSuffix);
            }
            else if (unwrapped is INamedTypeSymbol rawNamedModel && readSet.Contains(NormalizeTupleNamedType(rawNamedModel)))
            {
                var namedModel = NormalizeTupleNamedType(rawNamedModel);
                if (coreUnionPlans is not null && coreUnionPlans.ContainsKey(namedModel))
                    w.WriteLine($"{assignPrefix}__ReadCoreUnion_{FastMethodName(namedModel)}(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")}){assignSuffix}");
                else if (corePolyPlans is not null && corePolyPlans.ContainsKey(namedModel))
                    w.WriteLine($"{assignPrefix}__ReadCorePoly_{FastMethodName(namedModel)}(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")}, false){assignSuffix}");
                else
                    w.WriteLine($"{assignPrefix}__ReadCore_{FastMethodName(namedModel)}(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")}){assignSuffix}");
            }
            else if (TryClassifyFastCollection(coreAssembly, module, type, out var colKind, out var itemType))
            {
                // Wrapped collection
                string itemName = member.ArrayItemElementName is { } explicitItemName
                    ? Literal(explicitItemName)
                    : (canUsePropItem && !string.Equals(member.XmlName, "Item", StringComparison.Ordinal)
                        ? "(__usePropItem ? " + Literal(member.XmlName) + " : \"Item\")"
                        : "\"Item\"");
                string itemNs = member.ArrayItemNamespace is { } explicitItemNs
                    ? Literal(explicitItemNs)
                    : (canUsePropItem && member.Namespace.Length != 0
                        ? "(__usePropItem ? " + Literal(member.Namespace) + " : string.Empty)"
                        : "string.Empty");
                var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
                var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawItemModel &&
                    IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawItemModel)) &&
                    readSet.Contains(NormalizeTupleNamedType(rawItemModel));

                w.WriteLine("if (__depth + 1 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine($"var __col{suffix} = new global::System.Collections.Generic.List<{itemFull}>();");
                w.WriteLine($"bool __cEmpty{suffix} = r.IsEmptyElement;");
                w.WriteCall("r.ReadStartElement");
                using (w.If("!__cEmpty" + suffix))
                {
                    using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                    {
                        w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                        using (w.If("r.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                        {
                            string skipItemStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 2, 64);"
                                : "r.Skip();";
                            w.WriteLine($"if (!string.Equals(r.LocalName, {itemName}, global::System.StringComparison.Ordinal) || !string.Equals(r.NamespaceURI, {itemNs}, global::System.StringComparison.Ordinal)) {{ if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); {skipItemStmt} continue; }}");
                            if (!itemIsModel)
                                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                            w.WriteIndented($"__col{suffix}.Add(");
                            AppendCoreReadItemExpression(w, coreAssembly, itemType, readSet, "__depth + 2", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                            w.AppendLine(");");
                            w.WriteLine("continue;");
                        }
                        using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                        {
                            w.WriteLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
                        }
                        w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                    }
                    w.WriteCall("r.ReadEndElement");
                }
                w.WriteLine($"{assignPrefix}{FormatCoreMaterializeCollectionExpr("__col" + suffix, colKind)}{assignSuffix}");
            }
            else if (dictCoreReadPlans.TryGet(type, out var dictPlan) && dictPlan is not null)
            {
                w.WriteLine($"{assignPrefix}__ReadCoreDict_{dictPlan.Id}(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")}){assignSuffix}");
            }
        }
    }

    private static string FormatCoreMaterializeCollectionExpr(string listVar, FastCollectionKind colKind) => colKind switch
    {
        FastCollectionKind.Array => listVar + ".ToArray()",
        FastCollectionKind.ExactList or FastCollectionKind.ListInterface => listVar,
        FastCollectionKind.ObjectModelCollection => "__ToCollection(" + listVar + ")",
        FastCollectionKind.HashSet => "__ToHashSet(" + listVar + ")",
        FastCollectionKind.ImmutableArray => "__ToImmutableArray(" + listVar + ")",
        FastCollectionKind.ReadOnlyCollection => "__ToReadOnlyCollection(" + listVar + ")",
        FastCollectionKind.FrozenSet => "__ToFrozenSet(" + listVar + ")",
        _ => listVar,
    };

    private static void AppendCoreReadItemExpression(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        ITypeSymbol itemType,
        HashSet<INamedTypeSymbol> readSet,
        string depthExpr,
        bool emitReqCtor,
        string readerVar = "r",
        INamedTypeSymbol? contextType = null,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        var unwrapped = UnwrapNullable(coreAssembly, itemType);
        bool canBeNull = IsNullableValueType(itemType) || !itemType.IsValueType;
        var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
        INamedTypeSymbol? unwrappedNorm = unwrapped is INamedTypeSymbol rawUnw ? NormalizeTupleNamedType(rawUnw) : null;
        bool itemIsUnion = unwrappedNorm is not null && coreUnionPlans is not null && coreUnionPlans.ContainsKey(unwrappedNorm);

        if (itemIsUnion && !canBeNull && unwrappedNorm!.TypeKind == TypeKind.Struct)
        {
            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement({readerVar}) ? __ReadCoreNilUnion_{FastMethodName(unwrappedNorm)}({readerVar}, __disallowOpt) : ");
        }
        else
        {
            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement({readerVar}) ? __ReadCoreNilItem<{itemFull}>({readerVar}, __disallowOpt, {(canBeNull ? "true" : "false")}) : ");
        }

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString({readerVar})");
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64({readerVar})");
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
        {
            AppendCoreReadDirectScalarExpr(w, coreAssembly, namedScalar, readerVar);
        }
        else if (unwrapped is INamedTypeSymbol rawNamedModel && readSet.Contains(NormalizeTupleNamedType(rawNamedModel)))
        {
            var namedModel = NormalizeTupleNamedType(rawNamedModel);
            if (itemIsUnion)
                w.Append($"__ReadCoreUnion_{FastMethodName(namedModel)}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")})");
            else if (corePolyPlans is not null && corePolyPlans.ContainsKey(namedModel))
                w.Append($"__ReadCorePoly_{FastMethodName(namedModel)}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")}, false)");
            else
                w.Append($"__ReadCore_{FastMethodName(namedModel)}({readerVar}, {depthExpr}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")})");
        }
    }

    private static void AppendCoreReadDirectScalarExpr(SourceWriter w, IAssemblySymbol coreAssembly, INamedTypeSymbol namedScalar, string readerVar = "r")
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            w.Append($"__ParseEnum_{FastMethodName(namedScalar)}(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString({readerVar}))");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt32({readerVar})");
                return;
            case SpecialType.System_Int64:
                w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt64({readerVar})");
                return;
            case SpecialType.System_Boolean:
                w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBoolean({readerVar})");
                return;
            case SpecialType.System_Decimal:
                w.Append($"global::CoreXml.Internal.CoreXmlFastHelper.ReadElementDecimal({readerVar})");
                return;
        }
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsMemoryByteType(namedScalar))
        {
            w.Append($"new global::System.Memory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64({readerVar}))");
            return;
        }
        if (cache.IsReadOnlyMemoryByteType(namedScalar))
        {
            w.Append($"new global::System.ReadOnlyMemory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64({readerVar}))");
            return;
        }
        if (cache.IsXmlQualifiedNameType(namedScalar))
        {
            w.Append($"__ReadCoreQualifiedNameElem({readerVar})");
            return;
        }
        if (cache.IsXmlExpandedNameType(namedScalar))
        {
            w.Append($"__ReadCoreExpandedNameElem({readerVar})");
            return;
        }
        AppendCoreParseScalarExpr(w, coreAssembly, namedScalar, "global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(" + readerVar + ")");
    }

    private sealed class DictCoreReadPlan
    {
        public int Id { get; }
        public FastDictionaryKind Kind { get; }
        public ITypeSymbol ValueType { get; }
        public string TargetDisplay { get; }
        public string ValueDisplay { get; }
        public DictCoreReadPlan? InnerDictPlan { get; }

        public DictCoreReadPlan(int id, FastDictionaryKind kind, ITypeSymbol valueType, string targetDisplay, string valueDisplay, DictCoreReadPlan? innerDictPlan)
        {
            Id = id;
            Kind = kind;
            ValueType = valueType;
            TargetDisplay = targetDisplay;
            ValueDisplay = valueDisplay;
            InnerDictPlan = innerDictPlan;
        }
    }

    private sealed class DictCoreReadPlanTable
    {
        private readonly Dictionary<string, DictCoreReadPlan> _byKey = [with(StringComparer.Ordinal)];
        public List<DictCoreReadPlan> Plans { get; } = [];

        private static string KeyFor(ITypeSymbol dictType) =>
            FormatTypeNoTupleNames(dictType.WithNullableAnnotation(NullableAnnotation.NotAnnotated), includeNullable: true);

        public bool TryGet(ITypeSymbol dictType, out DictCoreReadPlan? plan) =>
            _byKey.TryGetValue(KeyFor(dictType), out plan);

        public static DictCoreReadPlanTable Build(
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            List<INamedTypeSymbol> coreReadModels,
            List<ITypeSymbol> coreReadRoots,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
        {
            var table = new DictCoreReadPlanTable();

            DictCoreReadPlan Register(ITypeSymbol dictType)
            {
                string key = KeyFor(dictType);
                if (table._byKey.TryGetValue(key, out var existing))
                    return existing;
                TryClassifyFastDictionary(coreAssembly, module, dictType, out var kind, out var valType);
                DictCoreReadPlan? inner = TryClassifyFastDictionary(coreAssembly, module, valType, out _, out _)
                    ? Register(valType)
                    : null;
                string valDisplay = FormatTypeNoTupleNames(valType, includeNullable: true);
                var plan = new DictCoreReadPlan(table.Plans.Count, kind, valType, key, valDisplay, inner);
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

            foreach (var m in coreReadModels)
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
                    if (elem.IsIgnoredWhenReading || elem.IsLeafConverter) continue;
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
            foreach (var rootType in coreReadRoots)
            {
                if (TryClassifyFastDictionary(coreAssembly, module, rootType, out _, out _))
                    Register(rootType);
            }
            return table;
        }

        public void EmitHelpers(
            SourceWriter w,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> readSet,
            bool emitReqCtor,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
        {
            if (Plans.Count == 0)
                return;
            using (w.Method("private static string __ReadCoreDictEntryKey(global::CoreXml.CoreXmlReader r, bool disallowOpt)"))
            {
                w.WriteLine("string? __key = null;");
                using (w.If("r.HasAttributes && r.MoveToFirstAttribute()"))
                {
                    using (w.DoWhile("r.MoveToNextAttribute()"))
                    {
                        w.WriteLine("string __ans = r.NamespaceURI;");
                        w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
                        w.WriteLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal))");
                        using (w.IndentScope())
                            w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The xsi:nil attribute is not supported on this element.\");");
                        w.WriteLine("if (__ans.Length == 0 && string.Equals(r.LocalName, \"key\", global::System.StringComparison.Ordinal)) { if (__key is not null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate 'key' attribute on dictionary entry.\"); __key = r.Value; continue; }");
                        w.WriteLine("if (disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
                    }
                    w.WriteCall("r.MoveToElement");
                }
                w.WriteLine("if (__key is null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs a key attribute.\");");
                w.WriteReturn("__key!");
            }

            for (int i = 0; i < Plans.Count; i++)
                EmitHelper(w, Plans[i], coreAssembly, module, readSet, emitReqCtor, contextType, corePolyPlans, coreUnionPlans);
        }

        private static void EmitHelper(
            SourceWriter w,
            DictCoreReadPlan plan,
            IAssemblySymbol coreAssembly,
            IModuleSymbol module,
            HashSet<INamedTypeSymbol> readSet,
            bool emitReqCtor,
            INamedTypeSymbol? contextType,
            Dictionary<INamedTypeSymbol, PolymorphicPlan>? corePolyPlans = null,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
        {
            bool hasPolyRead = (corePolyPlans is { Count: > 0 }) || (coreUnionPlans is { Count: > 0 });
            string skipEntryStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
                : "r.Skip();";
            string skipItemStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 3, 64);"
                : "r.Skip();";
            using (w.Method($"private {plan.TargetDisplay} __ReadCoreDict_{plan.Id.ToString(CultureInfo.InvariantCulture)}(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{(emitReqCtor ? ", bool __respectReqCtor" : "")})"))
            {
                w.WriteLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                w.WriteLine("bool __empty = r.IsEmptyElement;");
                w.WriteCall("r.ReadStartElement");
                w.WriteLine($"if (__empty) return {FormatEmptyDictionaryExpr(plan.Kind, plan.ValueDisplay)};");
                w.WriteLine($"var __dict = new global::System.Collections.Generic.Dictionary<string, {plan.ValueDisplay}>();");
                using (w.While("true"))
                {
                    w.WriteLine("var __cn = r.MoveToContent();");
                    w.WriteLine("if (__cn == global::CoreXml.CoreXmlNodeType.EndElement) break;");
                    w.WriteLine("if (__cn != global::CoreXml.CoreXmlNodeType.Element) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Expected a collection item.\");");
                    w.WriteLine("if (__depth + 1 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                    w.WriteLine($"if (!string.Equals(r.LocalName, \"Entry\", global::System.StringComparison.Ordinal) || r.NamespaceURI.Length != 0) {{ if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); {skipEntryStmt} continue; }}");
                    w.WriteLine("string __key = __ReadCoreDictEntryKey(r, __disallowOpt);");
                    w.WriteLine("if (__dict.ContainsKey(__key)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate dictionary key.\");");
                    w.WriteLine("if (r.IsEmptyElement) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs one Value element.\");");
                    w.WriteCall("r.ReadStartElement");
                    w.WriteLine("var __vn = r.MoveToContent();");
                    w.WriteLine("if (__vn != global::CoreXml.CoreXmlNodeType.Element || !string.Equals(r.LocalName, \"Value\", global::System.StringComparison.Ordinal) || r.NamespaceURI.Length != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs one Value element.\");");
                    w.WriteLine("if (__depth + 2 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");

                    if (plan.InnerDictPlan is { } inner)
                    {
                        w.WriteLine($"{plan.ValueDisplay} __val = default!;");
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)) {{ {(hasPolyRead ? "__ValidateCoreNilDiscriminator(r, false); " : "")}__ValidateScalarAttrsCore(r, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r); __val = null!; }}");
                        w.WriteLine($"else __val = __ReadCoreDict_{inner.Id}(r, __depth + 2, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{(emitReqCtor ? ", __respectReqCtor" : "")});");
                        w.WriteLine("__dict.Add(__key, __val);");
                    }
                    else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
                    {
                        string itemFull = FormatTypeNoTupleNames(colItem, includeNullable: true);
                        var itemUnwrapped = UnwrapNullable(coreAssembly, colItem);
                        bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawIm &&
                            IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawIm)) &&
                            readSet.Contains(NormalizeTupleNamedType(rawIm));
                        bool colCanBeNull = plan.ValueType.IsReferenceType || IsNullableValueType(plan.ValueType);
                        string colTypeFull = FormatTypeNoTupleNames(plan.ValueType, includeNullable: false);
                        w.WriteLine($"{plan.ValueDisplay} __val = default!;");
                        using (w.If("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)"))
                        {
                            if (hasPolyRead)
                                w.WriteLine("__ValidateCoreNilDiscriminator(r, false);");
                            w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                            w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
                            if (colCanBeNull)
                                w.WriteLine(IsNullableValueType(plan.ValueType) ? "__val = null;" : "__val = null!;");
                            else
                                w.WriteLine($"global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof({colTypeFull}));");
                        }
                        using (w.Else())
                        {
                            w.WriteLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                            w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                            w.WriteLine($"var __col = new global::System.Collections.Generic.List<{itemFull}>();");
                            w.WriteLine("bool __cEmpty = r.IsEmptyElement;");
                            w.WriteCall("r.ReadStartElement");
                            using (w.If("!__cEmpty"))
                            {
                                using (w.While("r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement"))
                                {
                                    w.WriteLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                                    using (w.If("r.NodeType == global::CoreXml.CoreXmlNodeType.Element"))
                                    {
                                        w.WriteLine("if (__depth + 3 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                                        w.WriteLine($"if (!string.Equals(r.LocalName, \"Item\", global::System.StringComparison.Ordinal) || r.NamespaceURI.Length != 0) {{ if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); {skipItemStmt} continue; }}");
                                        if (!itemIsModel)
                                            w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                                        w.WriteIndented("__col.Add(");
                                        AppendCoreReadItemExpression(w, coreAssembly, colItem, readSet, "__depth + 3", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                                        w.AppendLine(");");
                                        w.WriteLine("continue;");
                                    }
                                    using (w.If("r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace"))
                                    {
                                        w.WriteLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
                                    }
                                    w.WriteLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                                }
                                w.WriteCall("r.ReadEndElement");
                            }
                            w.WriteLine($"__val = {FormatCoreMaterializeCollectionExpr("__col", colKind)};");
                        }
                        w.WriteLine("__dict.Add(__key, __val);");
                    }
                    else
                    {
                        var valUnwrapped = UnwrapNullable(coreAssembly, plan.ValueType);
                        bool valIsModel = valUnwrapped is INamedTypeSymbol rawVm &&
                            IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawVm)) &&
                            readSet.Contains(NormalizeTupleNamedType(rawVm));
                        if (!valIsModel)
                            w.WriteLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                        w.WriteIndented("__dict.Add(__key, ");
                        AppendCoreReadItemExpression(w, coreAssembly, plan.ValueType, readSet, "__depth + 2", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                        w.AppendLine(");");
                    }

                    w.WriteLine("var __en = r.MoveToContent();");
                    w.WriteLine("if (__en != global::CoreXml.CoreXmlNodeType.EndElement) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs exactly one Value.\");");
                    w.WriteCall("r.ReadEndElement");
                }
                w.WriteCall("r.ReadEndElement");
                w.WriteReturn(FormatMaterializeDictionaryExpr("__dict", plan.Kind));
            }
        }
    }
}
