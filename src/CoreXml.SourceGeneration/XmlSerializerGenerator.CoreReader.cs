using System.Globalization;
using System.Text;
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
        return readModels.Where(m => eligible.Contains(m)).ToList();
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
        StringBuilder b,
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
        var corePolyAttrConflicts = ComputePolyAttrConflictMap(coreAssembly, module, coreReadModels, corePolyPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, coreUnionPlans);
        var modelIndexMap = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        for (int mi = 0; mi < allModels.Count; mi++)
            modelIndexMap[allModels[mi]] = mi;

        var coreReadEnums = CollectFastEnums(coreAssembly, module, coreReadModels, contextType, coreReadRoots, coreUnionPlans);
        var dictCoreReadPlans = DictCoreReadPlanTable.Build(coreAssembly, module, coreReadModels, coreReadRoots, contextPreserveInitOnly, contextPropertyNamingPolicy, coreUnionPlans);
        var arrayItemCoreReadPlans = ArrayItemPlanTable.Build(coreAssembly, module, coreReadModels, isRead: true, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy);
        bool anyReqCtor = coreReadModels.Exists(m => !IsAbstractOrInterface(m) && !coreUnionPlans.ContainsKey(m) && HasRequiredCtorParameter(coreAssembly, module, m, contextPreserveInitOnly));
        string reqCtorArg = anyReqCtor ? ", __respectReqCtor" : "";
        EmitCoreReadEnumHelpers(b, coreReadEnums);
        EmitCoreReaderSupportHelpers(b, coreAssembly, module, coreReadModels, coreReadRoots, dictCoreReadPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, hasPolyOrUnionRead, coreUnionPlans);
        if (hasPolyOrUnionRead)
            EmitCoreReadPolySupportHelpers(b);
        if (hasUnionRead)
            EmitCoreReadUnionSupportHelpers(b);
        if (arrayItemCoreReadPlans.Levels.Count > 0)
            EmitArrayItemCoreReadHelpers(b, arrayItemCoreReadPlans, coreAssembly, module, readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, anyReqCtor, contextType);
        foreach (var m in coreReadModels)
        {
            if (coreUnionPlans.TryGetValue(m, out var up))
            {
                EmitUnionCoreReadMethod(b, m, up, coreAssembly, module, readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, anyReqCtor, contextType);
                continue;
            }
            if (!IsAbstractOrInterface(m))
                EmitCoreReadModelMethod(b, coreAssembly, module, m, modelIndexMap[m], readSet, leafConverters, dictCoreReadPlans, canUsePropItem, anyReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
            if (corePolyPlans.TryGetValue(m, out var pp))
                EmitCoreReadPolyMethod(b, m, pp, coreAssembly, anyReqCtor);
        }
        dictCoreReadPlans.EmitHelpers(b, coreAssembly, module, readSet, anyReqCtor, contextType, corePolyPlans, coreUnionPlans);

        var w = new SourceWriter(b);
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
                .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "")
                .AppendLine("Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = null; return false; }");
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
                        EmitPolyAttrConflictCheck(b, confAttrs, "{ value = null; return false; }");
                    w.WriteIndented("if (!string.Equals(reader.LocalName, ")
                        .AppendLiteral(rootName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, ")
                        .AppendLiteral(rootNs).AppendLine(", global::System.StringComparison.Ordinal)) { value = null; return false; }");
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
                    if (isUnionRoot)
                        w.WriteLine($"value = __ReadCoreUnion_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    else if (isPolyRoot)
                        w.WriteLine($"value = __ReadCorePoly_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                    else
                        w.WriteLine($"value = __ReadCore_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteReturn("true");
                }
                if (m.TypeKind == TypeKind.Struct && !IsExplicitMetadataNullableRoot(coreAssembly, requests, m))
                {
                    using (w.If($"type == typeof({full}?)"))
                    {
                        if (ciCollisionModels.Contains(m))
                            w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                        if (corePolyAttrConflicts.TryGetValue(m, out var confAttrsN))
                            EmitPolyAttrConflictCheck(b, confAttrsN, "{ value = null; return false; }");
                        w.WriteIndented("if (!string.Equals(reader.LocalName, ")
                            .AppendLiteral(rootName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, ")
                            .AppendLiteral(rootNs).AppendLine(", global::System.StringComparison.Ordinal)) { value = null; return false; }");
                        string nilDiscCall = hasPolyOrUnionRead ? "__ValidateCoreNilDiscriminator(reader, false); " : "";
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }}");
                        if (isUnionRoot)
                            w.WriteLine($"value = __ReadCoreUnion_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                        else
                            w.WriteLine($"value = __ReadCore_{FastMethodName(m)}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                        w.WriteReturn("true");
                    }
                }
            }

            foreach (var rootType in coreReadRoots)
            {
                EmitCoreReadRootDispatch(b, coreAssembly, module, rootType, readSet, ciCollisionModels, dictCoreReadPlans, anyReqCtor, contextType, corePolyPlans, corePolyAttrConflicts, coreUnionPlans);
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

                using (w.Method($"private bool __TryDeserializeCoreReader_{simple}(global::CoreXml.CoreXmlReader reader, out {full} value)"))
                {
                    w.WriteThrowIfNull("reader");
                    w.WriteIndented("if (")
                        .Append(editionCheck).Append(readInteropCheck).Append(coreReaderDiscriminatorGuard)
                        .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "")
                        .AppendLine("Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = default; return false; }");
                    w.WriteLine("bool __disallowOpt = (int)Options.UnmappedMemberHandling == 1;");
                    w.WriteLine("bool __ignoreCase = Options.PropertyNameCaseInsensitive;");
                    if (ciCollisionModels.Contains(m))
                        w.WriteLine("if (__ignoreCase) { value = default; return false; }");
                    if (corePolyAttrConflicts.TryGetValue(m, out var confAttrsT))
                        EmitPolyAttrConflictCheck(b, confAttrsT, "{ value = default; return false; }");
                    w.WriteLine("bool __respectNullable = Options.RespectNullableAnnotations;");
                    w.WriteLine(canUsePropItem ? "bool __usePropItem = Options.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                    if (anyReqCtor)
                        w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = Options.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                    w.WriteIndented("if (!string.Equals(reader.LocalName, ")
                        .AppendLiteral(rootName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, ")
                        .AppendLiteral(rootNs).AppendLine(", global::System.StringComparison.Ordinal)) { value = default; return false; }");
                    if (isUnionRoot)
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ value = __ReadCoreNilUnion_{simple}(reader, __disallowOpt); return true; }}");
                        w.WriteLine($"value = __ReadCoreUnion_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    }
                    else
                    {
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(reader, typeof({full})); }}");
                        w.WriteLine($"value = __ReadCore_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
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
                            .Append(CanEmitXopResolverOptionGuard(coreAssembly) ? "reader.XopResolver is not null || " : "")
                            .AppendLine("Options.Converters.Count != 0 || Options.MaxDepth != 64 || reader.NodeType != global::CoreXml.CoreXmlNodeType.Element) { value = null; return false; }");
                        w.WriteLine("bool __disallowOpt = (int)Options.UnmappedMemberHandling == 1;");
                        w.WriteLine("bool __ignoreCase = Options.PropertyNameCaseInsensitive;");
                        if (ciCollisionModels.Contains(m))
                            w.WriteLine("if (__ignoreCase) { value = null; return false; }");
                        if (corePolyAttrConflicts.TryGetValue(m, out var confAttrsTn))
                            EmitPolyAttrConflictCheck(b, confAttrsTn, "{ value = null; return false; }");
                        w.WriteLine("bool __respectNullable = Options.RespectNullableAnnotations;");
                        w.WriteLine(canUsePropItem ? "bool __usePropItem = Options.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                        if (anyReqCtor)
                            w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = Options.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                        w.WriteIndented("if (!string.Equals(reader.LocalName, ")
                            .AppendLiteral(rootName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(reader.NamespaceURI, ")
                            .AppendLiteral(rootNs).AppendLine(", global::System.StringComparison.Ordinal)) { value = null; return false; }");
                        w.WriteLine($"if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {{ {nilDiscCall}__ValidateScalarAttrsCore(reader, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader); value = null; return true; }}");
                        if (isUnionRoot)
                            w.WriteLine($"value = __ReadCoreUnion_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                        else
                            w.WriteLine($"value = __ReadCore_{simple}(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                        w.WriteReturn("true");
                    }
                }
            }
        }
    }

    private static void EmitCoreReaderSupportHelpers(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> coreReadModels,
        List<ITypeSymbol> coreReadRoots,
        DictCoreReadPlanTable dictCoreReadPlans,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool hasPolyRead = false,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? coreUnionPlans = null)
    {
        b.AppendLine("private static void __ValidateScalarAttrsCore(global::CoreXml.CoreXmlReader r, bool disallowUnmapped) {");
        b.AppendLine("if (!disallowUnmapped || !r.HasAttributes) return;");
        b.AppendLine("if (r.MoveToFirstAttribute()) {");
        b.AppendLine("do {");
        b.AppendLine("string __ans = r.NamespaceURI;");
        b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
        b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
        b.AppendLine("} while (r.MoveToNextAttribute());");
        b.AppendLine("r.MoveToElement();");
        b.AppendLine("}");
        b.AppendLine("}");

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
            b.AppendLine(hasPolyRead
                ? "private T __ReadCoreNilItem<T>(global::CoreXml.CoreXmlReader r, bool disallowOpt, bool allowNull) {"
                : "private static T __ReadCoreNilItem<T>(global::CoreXml.CoreXmlReader r, bool disallowOpt, bool allowNull) {");
            if (hasPolyRead)
                b.AppendLine("__ValidateCoreNilDiscriminator(r, false);");
            b.AppendLine("__ValidateScalarAttrsCore(r, disallowOpt);");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
            b.AppendLine("if (!allowNull) global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(T));");
            b.AppendLine("return default!;");
            b.AppendLine("}");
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
            b.AppendLine("private static string __ReadStrictTextElementStringCore(global::CoreXml.CoreXmlReader r) {");
            b.AppendLine("bool __empty = r.IsEmptyElement;");
            b.AppendLine("r.ReadStartElement();");
            b.AppendLine("if (__empty) return string.Empty;");
            b.AppendLine("var __sb = new global::System.Text.StringBuilder();");
            b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
            b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) __sb.Append(r.Value);");
            b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("}");
            b.AppendLine("r.ReadEndElement();");
            b.AppendLine("return __sb.ToString();");
            b.AppendLine("}");
        }
        if (needStrictTextBase64)
        {
            b.AppendLine("private static byte[] __ReadStrictTextElementBase64Core(global::CoreXml.CoreXmlReader r) {");
            b.AppendLine("string __s = __ReadStrictTextElementStringCore(r);");
            b.AppendLine("return __s.Length == 0 ? global::System.Array.Empty<byte>() : global::System.Convert.FromBase64String(__s);");
            b.AppendLine("}");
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
            b.AppendLine("private void __ParseCoreQNameParts(global::CoreXml.CoreXmlReader r, string lexical, out string local, out string ns, out bool isEmpty) {");
            b.AppendLine("global::System.ReadOnlySpan<char> __tr = global::System.MemoryExtensions.Trim(global::System.MemoryExtensions.AsSpan(lexical), global::System.MemoryExtensions.AsSpan(\" \\t\\r\\n\"));");
            b.AppendLine("if (__tr.IsEmpty) { local = string.Empty; ns = string.Empty; isEmpty = true; return; }");
            b.AppendLine("isEmpty = false;");
            b.AppendLine("int __col = global::System.MemoryExtensions.IndexOf(__tr, ':');");
            b.AppendLine("if (__col >= 0) {");
            b.AppendLine("var __pfx = __tr[..__col];");
            b.AppendLine("var __loc = __tr[(__col + 1)..];");
            b.AppendLine("if (!global::CoreXml.XmlName.IsValidNCName(__pfx, Options.XmlEdition) || !global::CoreXml.XmlName.IsValidNCName(__loc, Options.XmlEdition)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The XML value is not a valid XML qualified name.\");");
            b.AppendLine("string __pfxStr = __pfx.ToString();");
            b.AppendLine("if (string.Equals(__pfxStr, \"xmlns\", global::System.StringComparison.Ordinal)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The reserved 'xmlns' prefix cannot be used in an XML qualified name.\");");
            b.AppendLine("string? __res = r.LookupNamespace(__pfxStr);");
            b.AppendLine("if (string.IsNullOrEmpty(__res)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Undeclared XML namespace prefix in qualified name.\");");
            b.AppendLine("ns = __res!;");
            b.AppendLine("local = __loc.ToString();");
            b.AppendLine("} else {");
            b.AppendLine("if (!global::CoreXml.XmlName.IsValidNCName(__tr, Options.XmlEdition)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The XML value is not a valid XML qualified name.\");");
            b.AppendLine("ns = r.LookupNamespace(string.Empty) ?? string.Empty;");
            b.AppendLine("local = __tr.Length == lexical.Length ? lexical : __tr.ToString();");
            b.AppendLine("}");
            b.AppendLine("}");
        }
        if (needQNameElem || needExpNameElem)
        {
            b.AppendLine("private void __ReadCoreQNameElemParts(global::CoreXml.CoreXmlReader r, out string local, out string ns, out bool isEmpty) {");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r);");
            b.AppendLine("bool __empty = r.IsEmptyElement;");
            b.AppendLine("r.ReadStartElement();");
            b.AppendLine("if (__empty) { local = string.Empty; ns = string.Empty; isEmpty = true; return; }");
            b.AppendLine("string? __first = null;");
            b.AppendLine("global::System.Text.StringBuilder? __sb = null;");
            b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.AppendLine("string __part = r.Value; if (__first is null) __first = __part; else (__sb ??= new global::System.Text.StringBuilder(__first)).Append(__part);");
            b.AppendLine("} else if (r.NodeType is not (global::CoreXml.CoreXmlNodeType.Comment or global::CoreXml.CoreXmlNodeType.ProcessingInstruction)) {");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A scalar element cannot contain child elements.\");");
            b.AppendLine("}");
            b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("}");
            b.AppendLine("__ParseCoreQNameParts(r, __sb is not null ? __sb.ToString() : (__first ?? string.Empty), out local, out ns, out isEmpty);");
            b.AppendLine("r.ReadEndElement();");
            b.AppendLine("}");
        }
        if (needQNameText || needExpNameText)
        {
            string skipQTextChild = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, depth + 1, 64);"
                : "r.Skip();";
            b.AppendLine("private void __ReadCoreQNameTextParts(global::CoreXml.CoreXmlReader r, int depth, bool disallowUnmapped, out string local, out string ns, out bool isEmpty) {");
            b.AppendLine("bool __empty = r.IsEmptyElement;");
            b.AppendLine("r.ReadStartElement();");
            b.AppendLine("if (__empty) { local = string.Empty; ns = string.Empty; isEmpty = true; return; }");
            b.AppendLine("string? __first = null;");
            b.AppendLine("global::System.Text.StringBuilder? __sb = null;");
            b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
            b.AppendLine("if (disallowUnmapped) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
            b.Append(skipQTextChild).AppendLine(" continue;");
            b.AppendLine("}");
            b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.AppendLine("string __part = r.Value; if (__first is null) __first = __part; else (__sb ??= new global::System.Text.StringBuilder(__first)).Append(__part);");
            b.AppendLine("}");
            b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("}");
            b.AppendLine("__ParseCoreQNameParts(r, __sb is not null ? __sb.ToString() : (__first ?? string.Empty), out local, out ns, out isEmpty);");
            b.AppendLine("r.ReadEndElement();");
            b.AppendLine("}");
        }
        if (needQNameParse)
        {
            b.AppendLine("private global::System.Xml.XmlQualifiedName __ParseCoreQualifiedName(global::CoreXml.CoreXmlReader r, string lexical) {");
            b.AppendLine("__ParseCoreQNameParts(r, lexical, out string __loc, out string __ns, out bool __empty);");
            b.AppendLine("return __empty ? global::System.Xml.XmlQualifiedName.Empty : new global::System.Xml.XmlQualifiedName(__loc, __ns);");
            b.AppendLine("}");
        }
        if (needExpNameParse)
        {
            b.AppendLine("private global::CoreXml.XmlExpandedName __ParseCoreExpandedName(global::CoreXml.CoreXmlReader r, string lexical) {");
            b.AppendLine("__ParseCoreQNameParts(r, lexical, out string __loc, out string __ns, out bool __empty);");
            b.AppendLine("return __empty ? new global::CoreXml.XmlExpandedName(string.Empty, string.Empty) : new global::CoreXml.XmlExpandedName(__loc, __ns);");
            b.AppendLine("}");
        }
        if (needQNameElem)
        {
            b.AppendLine("private global::System.Xml.XmlQualifiedName __ReadCoreQualifiedNameElem(global::CoreXml.CoreXmlReader r) {");
            b.AppendLine("__ReadCoreQNameElemParts(r, out string __loc, out string __ns, out bool __empty);");
            b.AppendLine("return __empty ? global::System.Xml.XmlQualifiedName.Empty : new global::System.Xml.XmlQualifiedName(__loc, __ns);");
            b.AppendLine("}");
        }
        if (needExpNameElem)
        {
            b.AppendLine("private global::CoreXml.XmlExpandedName __ReadCoreExpandedNameElem(global::CoreXml.CoreXmlReader r) {");
            b.AppendLine("__ReadCoreQNameElemParts(r, out string __loc, out string __ns, out bool __empty);");
            b.AppendLine("return __empty ? new global::CoreXml.XmlExpandedName(string.Empty, string.Empty) : new global::CoreXml.XmlExpandedName(__loc, __ns);");
            b.AppendLine("}");
        }
        if (needQNameText)
        {
            b.AppendLine("private global::System.Xml.XmlQualifiedName __ReadCoreQualifiedNameText(global::CoreXml.CoreXmlReader r, int depth, bool disallowUnmapped) {");
            b.AppendLine("__ReadCoreQNameTextParts(r, depth, disallowUnmapped, out string __loc, out string __ns, out bool __empty);");
            b.AppendLine("return __empty ? global::System.Xml.XmlQualifiedName.Empty : new global::System.Xml.XmlQualifiedName(__loc, __ns);");
            b.AppendLine("}");
        }
        if (needExpNameText)
        {
            b.AppendLine("private global::CoreXml.XmlExpandedName __ReadCoreExpandedNameText(global::CoreXml.CoreXmlReader r, int depth, bool disallowUnmapped) {");
            b.AppendLine("__ReadCoreQNameTextParts(r, depth, disallowUnmapped, out string __loc, out string __ns, out bool __empty);");
            b.AppendLine("return __empty ? new global::CoreXml.XmlExpandedName(string.Empty, string.Empty) : new global::CoreXml.XmlExpandedName(__loc, __ns);");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreReadRootDispatch(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> readSet,
        HashSet<INamedTypeSymbol> ciCollisionModels,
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
        b.Append("if (type == typeof(").Append(full).AppendLine(")) {");
        var rootLeaves = new List<ITypeSymbol>(1);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, rootLeaves);
        for (int li = 0; li < rootLeaves.Count; li++)
        {
            if (UnwrapNullable(coreAssembly, rootLeaves[li]) is INamedTypeSymbol rawLeafModel &&
                ciCollisionModels.Contains(NormalizeTupleNamedType(rawLeafModel)))
            {
                b.AppendLine("if (__ignoreCase) { value = null; return false; }");
                break;
            }
        }
        if (rootConflicts is not null)
            EmitPolyAttrConflictCheck(b, rootConflicts, "{ value = null; return false; }");
        b.Append("if (!string.Equals(reader.LocalName, ").Append(Literal(rootName))
            .AppendLine(", global::System.StringComparison.Ordinal) || reader.NamespaceURI.Length != 0) { value = null; return false; }");
        b.AppendLine("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(reader)) {");
        if (hasPolyRead)
            b.AppendLine("__ValidateCoreNilDiscriminator(reader, false);");
        b.AppendLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
        b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(reader);");
        if (canBeNull)
        {
            b.AppendLine("value = null; return true;");
        }
        else
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(reader, typeof(").Append(full).AppendLine("));");
        }
        b.AppendLine("}");

        if (TryClassifyFastCollection(coreAssembly, module, rootType, out var colKind, out var itemType))
        {
            string itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
            var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
            bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawItemModel &&
                IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawItemModel)) &&
                readSet.Contains(NormalizeTupleNamedType(rawItemModel));
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(reader, allowNil: true);");
            b.AppendLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
            b.Append("var __col = new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">();");
            b.AppendLine("bool __cEmpty = reader.IsEmptyElement;");
            b.AppendLine("reader.ReadStartElement();");
            b.AppendLine("if (!__cEmpty) {");
            b.AppendLine("while (reader.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("if (reader.EOF || reader.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unexpected end of XML.\");");
            b.AppendLine("if (reader.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
            string skipItemStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(reader, 1, 64);"
                : "reader.Skip();";
            b.Append("if (!string.Equals(reader.LocalName, \"Item\", global::System.StringComparison.Ordinal) || reader.NamespaceURI.Length != 0) { if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unmapped XML member '\" + reader.Name + \"' is disallowed.\"); ")
                .Append(skipItemStmt).AppendLine(" continue; }");
            if (!itemIsModel)
                b.AppendLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
            b.AppendLine("__col.Add(");
            EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "1", emitReqCtor, readerVar: "reader", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
            b.AppendLine(");");
            b.AppendLine("continue;");
            b.AppendLine("}");
            b.AppendLine("if (reader.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(reader.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unexpected text in a collection element.\");");
            b.AppendLine("}");
            b.AppendLine("if (!reader.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(reader, \"Unexpected end of XML.\");");
            b.AppendLine("}");
            b.AppendLine("reader.ReadEndElement();");
            b.AppendLine("}");
            b.Append("value = ").Append(FormatCoreMaterializeCollectionExpr("__col", colKind)).AppendLine(";");
            b.AppendLine("return true;");
        }
        else if (dictCoreReadPlans.TryGet(rootType, out var rootDictPlan) && rootDictPlan is not null)
        {
            b.Append("value = __ReadCoreDict_").Append(rootDictPlan.Id).Append("(reader, 0, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").AppendLine(");");
            b.AppendLine("return true;");
        }
        else
        {
            var unwrapped = UnwrapNullable(coreAssembly, rootType);
            b.AppendLine("__ValidateScalarAttrsCore(reader, __disallowOpt);");
            if (unwrapped.SpecialType == SpecialType.System_String)
                b.AppendLine("value = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(reader);");
            else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
                b.AppendLine("value = global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(reader);");
            else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
            {
                b.Append("value = ");
                EmitCoreReadDirectScalarExpr(b, coreAssembly, namedScalar, readerVar: "reader");
                b.AppendLine(";");
            }
            b.AppendLine("return true;");
        }
        b.AppendLine("}");
    }

    private static void EmitCoreReadModelMethod(
        StringBuilder b,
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
            EmitCoreReadParameterizedModelMethod(b, coreAssembly, module, m, modelIndex, plan, readSet, leafConverters, dictCoreReadPlans, canUsePropItem, emitReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
            return;
        }
        var metaProps = plan.UsesUnsafeInitSetters
            ? ReadableProperties(coreAssembly, m).Where(p => GetKind(coreAssembly, p) is not null).ToArray()
            : [];
        int? modelUnmapped = GetModelUnmappedHandling(coreAssembly, m);
        b.Append("private ").Append(full).Append(" __ReadCore_").Append(FastMethodName(m))
            .Append("(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
            .Append(emitReqCtor ? ", bool __respectReqCtor" : "")
            .Append(hasPolyRead ? ", bool __polyDispatched = false" : "")
            .Append(hasUnionRead ? ", string? __uDiscLocal = null, string? __uDiscNs = null" : "").AppendLine(") {");
        b.AppendLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
        if (hasPolyRead)
        {
            b.Append("if (!__polyDispatched) __ValidateCoreNonPolyAttrs(r, ").Append(Literal(GetFastRoot(coreAssembly, m))).Append(", ").Append(Literal(GetRootNamespace(coreAssembly, m))).AppendLine(");");
        }
        if (plan.UsesUnsafeConstructor)
            b.Append("var __res = ").Append(FormatUnsafeCtorCallName(modelIndex, m)).AppendLine("();");
        else if (m.TypeKind == TypeKind.Struct && plan.Constructor is { IsImplicitlyDeclared: true })
            b.Append("var __res = default(").Append(full).AppendLine(");");
        else
            b.Append("var __res = new ").Append(full).AppendLine("();");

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
        for (int w = 0; w < seenWords; w++)
        {
            b.Append("ulong __seen").Append(w.ToString(CultureInfo.InvariantCulture)).AppendLine(" = 0;");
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
            b.AppendLine("if (r.HasAttributes && r.MoveToFirstAttribute()) {");
            b.AppendLine("do {");
            b.AppendLine("string __ans = r.NamespaceURI;");
            b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
            b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
            if (hasUnionRead)
                b.AppendLine("if (__uDiscLocal is not null && string.Equals(r.LocalName, __uDiscLocal, global::System.StringComparison.Ordinal) && string.Equals(__ans, __uDiscNs, global::System.StringComparison.Ordinal)) continue;");
            if (hasPolyRead)
            {
                b.Append(hasUnionRead ? "if (__uDiscLocal is null && (" : "if (")
                    .Append("(__polyDispatched && __IsCoreConsumedDiscAttr(r.LocalName, __ans)) || (Options.UseXsiTypeDiscriminator && string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"type\", global::System.StringComparison.Ordinal)))")
                    .Append(hasUnionRead ? ")" : "")
                    .AppendLine(" continue;");
            }
            bool hasLanguage = Array.Exists(attrMembers, static a => a.IsXmlLanguage);
            b.AppendLine("int __ai = -1;");
            if (!hasLanguage) b.AppendLine("if (__ans.Length == 0) {");
            b.AppendLine("if (!__ignoreCase) {");
            b.AppendLine("switch (r.LocalName) {");
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var attr = attrMembers[i];
                b.Append("case ").Append(Literal(attr.XmlName));
                if (hasLanguage)
                {
                    if (attr.IsXmlLanguage)
                        b.Append(" when string.Equals(__ans, ").Append(Literal(ReservedXmlNamespace)).Append(", global::System.StringComparison.Ordinal)");
                    else
                        b.Append(" when __ans.Length == 0");
                }
                b.Append(": __ai = ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine("; break;");
            }
            b.AppendLine("}");
            b.AppendLine("} else {");
            b.AppendLine("string __aln = r.LocalName;");
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var attr = attrMembers[i];
                b.Append(i == 0 ? "if (" : "else if (");
                b.Append("string.Equals(__aln, ").Append(Literal(attr.XmlName)).Append(", global::System.StringComparison.OrdinalIgnoreCase)");
                if (hasLanguage)
                {
                    if (attr.IsXmlLanguage)
                        b.Append(" && string.Equals(__ans, ").Append(Literal(ReservedXmlNamespace)).Append(", global::System.StringComparison.Ordinal)");
                    else
                        b.Append(" && __ans.Length == 0");
                }
                b.Append(") __ai = ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            }
            b.AppendLine("}");
            if (!hasLanguage) b.AppendLine("}");
            b.AppendLine("switch (__ai) {");
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var attr = attrMembers[i];
                int word = i / 64;
                int bit = i % 64;
                string wordVar = "__seen" + word.ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + bit.ToString(CultureInfo.InvariantCulture) + ")";
                b.Append("case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                if (!attr.IsIgnoredWhenReading)
                {
                    var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, attr, modelIndex, plan, metaProps);
                    EmitCoreReadAttributeAssignment(b, coreAssembly, attr.Type, assignPrefix, assignSuffix);
                }
                b.AppendLine("break;");
            }
            if (modelUnmapped == 1)
                b.AppendLine("default: global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
            else if (modelUnmapped is null)
                b.AppendLine("default: if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
            b.AppendLine("}");
            b.AppendLine("} while (r.MoveToNextAttribute());");
            b.AppendLine("r.MoveToElement();");
            b.AppendLine("}");
        }
        else if (modelUnmapped == 1)
        {
            if (hasUnionRead)
                b.AppendLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, true, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, true, __polyDispatched);");
            else
                b.AppendLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, true, __polyDispatched);" : "__ValidateScalarAttrsCore(r, true);");
        }
        else if (modelUnmapped is null)
        {
            if (hasUnionRead)
                b.AppendLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, __disallowOpt, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);");
            else
                b.AppendLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);" : "__ValidateScalarAttrsCore(r, __disallowOpt);");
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
                b.Append(assignPrefix).Append("__ReadCoreQualifiedNameText(r, __depth, ").Append(disallowQTextArg).Append(')').AppendLine(assignSuffix);
            }
            else if (tt is INamedTypeSymbol eTextNamed && textCache.IsXmlExpandedNameType(eTextNamed))
            {
                b.Append(assignPrefix).Append("__ReadCoreExpandedNameText(r, __depth, ").Append(disallowQTextArg).Append(')').AppendLine(assignSuffix);
            }
            else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
            {
                b.Append(assignPrefix).Append(readBase64Expr).AppendLine(assignSuffix);
            }
            else if (!nullableVal && tt is INamedTypeSymbol memTextNamed && textCache.IsMemoryByteType(memTextNamed))
            {
                b.Append(assignPrefix).Append("new global::System.Memory<byte>(").Append(readBase64Expr).Append(')').AppendLine(assignSuffix);
            }
            else if (!nullableVal && tt is INamedTypeSymbol romTextNamed && textCache.IsReadOnlyMemoryByteType(romTextNamed))
            {
                b.Append(assignPrefix).Append("new global::System.ReadOnlyMemory<byte>(").Append(readBase64Expr).Append(')').AppendLine(assignSuffix);
            }
            else if (tt.SpecialType == SpecialType.System_String)
            {
                b.Append(assignPrefix).Append(readStringExpr).AppendLine(assignSuffix);
            }
            else
            {
                if (nullableVal)
                {
                    b.Append("string __tx = ").Append(readStringExpr).AppendLine(";");
                    b.Append("if (__tx.Length == 0) { ");
                    if (!tm.IsSetNullable)
                        b.Append("if (__respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ").Append(Literal($"Member '{tm.XmlName}' does not allow a null input.")).Append("); ");
                    b.Append(assignPrefix).Append("null!").Append(assignSuffix).AppendLine(" }");
                    b.Append("else ").Append(assignPrefix);
                    EmitCoreParseScalarExpr(b, coreAssembly, tt, "__tx");
                    b.AppendLine(assignSuffix);
                }
                else
                {
                    b.Append(assignPrefix);
                    EmitCoreParseScalarExpr(b, coreAssembly, tt, readStringExpr);
                    b.AppendLine(assignSuffix);
                }
            }
            EmitCoreReadRequiredChecks(b, requiredChecks);
            EmitCoreReadApplyDefaults(b, coreAssembly, m, modelIndex, plan, metaProps, defaultChecks);
            b.AppendLine("return __res;");
            b.AppendLine("}");
            return;
        }

        // 3. Elements
        b.AppendLine("bool __empty = r.IsEmptyElement;");
        b.AppendLine("r.ReadStartElement();");
        if (requiredChecks.Count == 0 && defaultChecks.Count == 0)
        {
            b.AppendLine("if (__empty) return __res;");
        }
        else
        {
            b.AppendLine("if (__empty) {");
            EmitCoreReadRequiredChecks(b, requiredChecks);
            EmitCoreReadApplyDefaults(b, coreAssembly, m, modelIndex, plan, metaProps, defaultChecks);
            b.AppendLine("return __res;");
            b.AppendLine("}");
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
                    b.Append("global::System.Collections.Generic.List<").Append(FormatTypeNoTupleNames(cItemType, includeNullable: true))
                        .Append(">? __chCol").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(" = null;");
                    if (chCp.IdentifierTarget is not null && CanWriteChoiceIdTarget(chCp.IdentifierTarget) && chCp.IdentifierEnumType is not null)
                    {
                        b.Append("global::System.Collections.Generic.List<").Append(FormatTypeNoTupleNames(chCp.IdentifierEnumType))
                            .Append(">? __chIdCol").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(" = null;");
                    }
                }
                continue;
            }
            if (!elem.IsUnwrapped) continue;
            if (!TryClassifyFastCollection(coreAssembly, module, elem.Type, out var colKind, out var itemType)) continue;
            unwrappedIndices.Add((i, elem, itemType, colKind));
            var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
            b.Append("global::System.Collections.Generic.List<").Append(itemFull).Append(">? __u").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(" = null;");
        }

        string skipChildStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
            ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
            : "r.Skip();";

        if (elemMembers.Length > 0)
            b.AppendLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");

        b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
        b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
        b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
        b.AppendLine("string __ln = r.LocalName;");
        b.AppendLine("string __ns = r.NamespaceURI;");

        bool firstBranch = true;
        for (int i = 0; i < elemMembers.Length; i++)
        {
            var elem = elemMembers[i];
            if (elem.IsChoice)
            {
                EmitChoiceCoreReadMember(b, m, modelIndex, elem, i, elemTrackIndex[i], plan, metaProps, coreAssembly, module, readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, emitReqCtor, contextType, firstBranch);
                firstBranch = false;
                continue;
            }
            string elemName = elem.XmlName;
            string elemNs = elem.Namespace;
            string suffix = i.ToString(CultureInfo.InvariantCulture);

            b.Append(firstBranch ? "if (" : "else if (");
            firstBranch = false;
            b.Append("string.Equals(__ln, ").Append(Literal(elemName)).Append(", __cmp) && string.Equals(__ns, ")
                .Append(Literal(elemNs)).AppendLine(", global::System.StringComparison.Ordinal)) {");

            if (elem.IsUnwrapped)
            {
                if (elemTrackIndex[i] >= 0)
                {
                    int trackIdx = elemTrackIndex[i];
                    string wordVar = "__seen" + (trackIdx / 64).ToString(CultureInfo.InvariantCulture);
                    string bitLit = "(1UL << " + (trackIdx % 64).ToString(CultureInfo.InvariantCulture) + ")";
                    b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                }
                if (elem.IsIgnoredWhenReading)
                {
                    b.AppendLine(skipChildStmt);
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
                        b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                    b.Append("(__u").Append(suffix).Append(" ??= new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">()).Add(");
                    EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "__depth + 1", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                    b.AppendLine(");");
                }
            }
            else
            {
                int trackIdx = elemTrackIndex[i];
                int word = trackIdx / 64;
                int bit = trackIdx % 64;
                string wordVar = "__seen" + word.ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + bit.ToString(CultureInfo.InvariantCulture) + ")";
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");

                if (elem.IsIgnoredWhenReading)
                {
                    b.AppendLine(skipChildStmt);
                }
                else
                {
                    var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, elem, modelIndex, plan, metaProps);
                    EmitCoreReadElementProperty(b, coreAssembly, module, m, elem, assignPrefix, assignSuffix, readSet, leafConverters, dictCoreReadPlans, canUsePropItem, emitReqCtor, suffix, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
                }
            }

            b.AppendLine("}");
        }

        string unknownElemStmt = modelUnmapped switch
        {
            1 => "global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");",
            0 => skipChildStmt,
            _ => "if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); " + skipChildStmt,
        };
        if (!firstBranch)
        {
            b.Append("else { ").Append(unknownElemStmt).AppendLine(" }");
        }
        else
        {
            b.AppendLine(unknownElemStmt);
        }

        b.AppendLine("continue;");
        b.AppendLine("}");
        b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
        b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");");
        b.AppendLine("}");
        b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
        b.AppendLine("}");
        b.AppendLine("r.ReadEndElement();");

        foreach (var (elemIndex, member, _, colKind) in unwrappedIndices)
        {
            string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
            b.Append("if (").Append(uVar).Append(" is not null) ").Append(assignPrefix)
                .Append(FormatCoreMaterializeCollectionExpr(uVar, colKind)).AppendLine(assignSuffix);
        }
        foreach (var (elemIndex, member, colKind) in choiceColIndices)
        {
            string cVar = "__chCol" + elemIndex.ToString(CultureInfo.InvariantCulture);
            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
            b.Append("if (").Append(cVar).Append(" is not null) { ").Append(assignPrefix)
                .Append(FormatCoreMaterializeCollectionExpr(cVar, colKind)).Append(assignSuffix);
            var cp = member.ChoicePlan!;
            if (cp.IdentifierTarget is { } idTarget && CanWriteChoiceIdTarget(idTarget) && cp.IdentifierEnumType is not null)
            {
                string idListVar = "__chIdCol" + elemIndex.ToString(CultureInfo.InvariantCulture);
                var (idPrefix, idSuffix) = FormatChoiceIdSetWrap(coreAssembly, m, modelIndex, member.Symbol, idTarget, "__res");
                string idExpr = string.Equals(cp.IdentifierFactoryKind, "Array", StringComparison.Ordinal)
                    ? idListVar + "!.ToArray()"
                    : idListVar + "!";
                b.Append(' ').Append(idPrefix).Append(idExpr).Append(idSuffix);
            }
            b.AppendLine(" }");
        }

        EmitCoreReadRequiredChecks(b, requiredChecks);
        EmitCoreReadApplyDefaults(b, coreAssembly, m, modelIndex, plan, metaProps, defaultChecks);
        b.AppendLine("return __res;");
        b.AppendLine("}");
    }

    private static void EmitCoreReadParameterizedModelMethod(
        StringBuilder b,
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

        b.Append("private ").Append(full).Append(" __ReadCore_").Append(FastMethodName(m))
            .Append("(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem")
            .Append(emitReqCtor ? ", bool __respectReqCtor" : "")
            .Append(hasPolyRead ? ", bool __polyDispatched = false" : "")
            .Append(hasUnionRead ? ", string? __uDiscLocal = null, string? __uDiscNs = null" : "").AppendLine(") {");
        b.AppendLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
        if (hasPolyRead)
        {
            b.Append("if (!__polyDispatched) __ValidateCoreNonPolyAttrs(r, ").Append(Literal(GetFastRoot(coreAssembly, m))).Append(", ").Append(Literal(GetRootNamespace(coreAssembly, m))).AppendLine(");");
        }

        int totalTracked = attrMembers.Length + elemMembers.Length;
        int seenWords = (totalTracked + 63) / 64;
        for (int w = 0; w < seenWords; w++)
            b.Append("ulong __seen").Append(w.ToString(CultureInfo.InvariantCulture)).AppendLine(" = 0;");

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
            b.Append(FormatTypeNoTupleNames(attr.Type, includeNullable: true)).Append(' ').Append(localVar).AppendLine(" = default!;");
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
            b.Append(FormatTypeNoTupleNames(tmDecl.Type, includeNullable: true)).Append(' ').Append(localVar).AppendLine(" = default!;");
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
            b.Append(FormatTypeNoTupleNames(elem.Type, includeNullable: true)).Append(' ').Append(localVar).AppendLine(" = default!;");
            if ((elem.IsUnwrapped || elem.ChoicePlan is { IsCollection: true }) && TryClassifyFastCollection(coreAssembly, module, elem.Type, out var ck, out var it))
            {
                unwrappedList.Add((i, elem, it, ck));
                b.Append("global::System.Collections.Generic.List<")
                    .Append(FormatTypeNoTupleNames(it, includeNullable: true))
                    .Append(">? __u").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(" = null;");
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
                b.AppendLine("ulong __ord = 0;");
            else
                b.Append("var __ord = new int[").Append(unboundMembers.Count.ToString(CultureInfo.InvariantCulture)).AppendLine("];");
            b.AppendLine("int __ordN = 0;");
        }
        bool trackUnwrappedOrder = unwrappedList.Count >= 2;
        bool packedUOrd = unwrappedList.Count <= 16;
        if (trackUnwrappedOrder)
        {
            if (packedUOrd)
                b.AppendLine("ulong __uOrd = 0;");
            else
                b.Append("var __uOrd = new int[").Append(unwrappedList.Count.ToString(CultureInfo.InvariantCulture)).AppendLine("];");
            b.AppendLine("int __uOrdN = 0;");
        }

        string FormatOrdPush(int uid) => packedOrd
            ? string.Create(CultureInfo.InvariantCulture, $"__ord |= ((ulong){uid} << (__ordN * 4)); __ordN++;")
            : string.Create(CultureInfo.InvariantCulture, $"__ord[__ordN++] = {uid};");

        // 1. Attributes
        if (attrMembers.Length > 0)
        {
            b.AppendLine("if (r.HasAttributes && r.MoveToFirstAttribute()) {");
            b.AppendLine("do {");
            b.AppendLine("string __ans = r.NamespaceURI;");
            b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
            b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal)) continue;");
            if (hasUnionRead)
                b.AppendLine("if (__uDiscLocal is not null && string.Equals(r.LocalName, __uDiscLocal, global::System.StringComparison.Ordinal) && string.Equals(__ans, __uDiscNs, global::System.StringComparison.Ordinal)) continue;");
            if (hasPolyRead)
            {
                b.Append(hasUnionRead ? "if (__uDiscLocal is null && (" : "if (")
                    .Append("(__polyDispatched && __IsCoreConsumedDiscAttr(r.LocalName, __ans)) || (Options.UseXsiTypeDiscriminator && string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"type\", global::System.StringComparison.Ordinal)))")
                    .Append(hasUnionRead ? ")" : "")
                    .AppendLine(" continue;");
            }
            bool hasLanguage = Array.Exists(attrMembers, static a => a.IsXmlLanguage);
            b.AppendLine("int __ai = -1;");
            if (!hasLanguage) b.AppendLine("if (__ans.Length == 0) {");
            b.AppendLine("if (!__ignoreCase) {");
            b.AppendLine("switch (r.LocalName) {");
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var attr = attrMembers[i];
                b.Append("case ").Append(Literal(attr.XmlName));
                if (hasLanguage)
                {
                    if (attr.IsXmlLanguage)
                        b.Append(" when string.Equals(__ans, ").Append(Literal(ReservedXmlNamespace)).Append(", global::System.StringComparison.Ordinal)");
                    else
                        b.Append(" when __ans.Length == 0");
                }
                b.Append(": __ai = ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine("; break;");
            }
            b.AppendLine("}");
            b.AppendLine("} else {");
            b.AppendLine("string __aln = r.LocalName;");
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var attr = attrMembers[i];
                b.Append(i == 0 ? "if (" : "else if (");
                b.Append("string.Equals(__aln, ").Append(Literal(attr.XmlName)).Append(", global::System.StringComparison.OrdinalIgnoreCase)");
                if (hasLanguage)
                {
                    if (attr.IsXmlLanguage)
                        b.Append(" && string.Equals(__ans, ").Append(Literal(ReservedXmlNamespace)).Append(", global::System.StringComparison.Ordinal)");
                    else
                        b.Append(" && __ans.Length == 0");
                }
                b.Append(") __ai = ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(";");
            }
            b.AppendLine("}");
            if (!hasLanguage) b.AppendLine("}");
            b.AppendLine("switch (__ai) {");
            for (int i = 0; i < attrMembers.Length; i++)
            {
                var attr = attrMembers[i];
                string wordVar = "__seen" + (i / 64).ToString(CultureInfo.InvariantCulture);
                string bitLit = "(1UL << " + (i % 64).ToString(CultureInfo.InvariantCulture) + ")";
                b.Append("case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                if (!attr.IsIgnoredWhenReading)
                {
                    EmitCoreReadAttributeAssignment(b, coreAssembly, attr.Type, string.Create(CultureInfo.InvariantCulture, $"__a{i} = "), ";");
                    if (unboundAttrIds[i] >= 0)
                        b.AppendLine(FormatOrdPush(unboundAttrIds[i]));
                }
                b.AppendLine("break;");
            }
            if (modelUnmapped == 1)
                b.AppendLine("default: global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
            else if (modelUnmapped is null)
                b.AppendLine("default: if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); break;");
            b.AppendLine("}");
            b.AppendLine("} while (r.MoveToNextAttribute());");
            b.AppendLine("r.MoveToElement();");
            b.AppendLine("}");
        }
        else if (modelUnmapped == 1)
        {
            if (hasUnionRead)
                b.AppendLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, true, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, true, __polyDispatched);");
            else
                b.AppendLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, true, __polyDispatched);" : "__ValidateScalarAttrsCore(r, true);");
        }
        else if (modelUnmapped is null)
        {
            if (hasUnionRead)
                b.AppendLine("if (__uDiscLocal is not null) __ValidateCoreUnionDiscAttrs(r, __disallowOpt, __uDiscLocal, __uDiscNs!); else __ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);");
            else
                b.AppendLine(hasPolyRead ? "__ValidateCorePolyDiscAttrs(r, __disallowOpt, __polyDispatched);" : "__ValidateScalarAttrsCore(r, __disallowOpt);");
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
                b.Append("__t0 = __ReadCoreQualifiedNameText(r, __depth, ").Append(disallowQTextArg).AppendLine(");");
            else if (tt is INamedTypeSymbol eTextNamed && textCache.IsXmlExpandedNameType(eTextNamed))
                b.Append("__t0 = __ReadCoreExpandedNameText(r, __depth, ").Append(disallowQTextArg).AppendLine(");");
            else if (tt is IArrayTypeSymbol textArr && IsByteArray(textArr))
                b.Append("__t0 = ").Append(readBase64Expr).AppendLine(";");
            else if (!nullableVal && tt is INamedTypeSymbol memTextNamed && textCache.IsMemoryByteType(memTextNamed))
                b.Append("__t0 = new global::System.Memory<byte>(").Append(readBase64Expr).AppendLine(");");
            else if (!nullableVal && tt is INamedTypeSymbol romTextNamed && textCache.IsReadOnlyMemoryByteType(romTextNamed))
                b.Append("__t0 = new global::System.ReadOnlyMemory<byte>(").Append(readBase64Expr).AppendLine(");");
            else if (tt.SpecialType == SpecialType.System_String)
                b.Append("__t0 = ").Append(readStringExpr).AppendLine(";");
            else if (nullableVal)
            {
                b.Append("string __tx = ").Append(readStringExpr).AppendLine(";");
                b.Append("if (__tx.Length == 0) { ");
                if (!tm.IsSetNullable)
                    b.Append("if (__respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ").Append(Literal($"Member '{tm.XmlName}' does not allow a null input.")).Append("); ");
                b.AppendLine("__t0 = null!; }");
                b.Append("else __t0 = ");
                EmitCoreParseScalarExpr(b, coreAssembly, tt, "__tx");
                b.AppendLine(";");
            }
            else
            {
                b.Append("__t0 = ");
                EmitCoreParseScalarExpr(b, coreAssembly, tt, readStringExpr);
                b.AppendLine(";");
            }
            if (unboundTextId >= 0)
                b.AppendLine(FormatOrdPush(unboundTextId));
        }
        else
        {
            string skipChildStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 1, 64);"
                : "r.Skip();";
            b.AppendLine("bool __empty = r.IsEmptyElement;");
            b.AppendLine("r.ReadStartElement();");
            b.AppendLine("if (!__empty) {");
            if (elemMembers.Length > 0)
                b.AppendLine("var __cmp = __ignoreCase ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal;");
            b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
            b.AppendLine("string __ln = r.LocalName;");
            b.AppendLine("string __ns = r.NamespaceURI;");

            bool firstBranch = true;
            for (int i = 0; i < elemMembers.Length; i++)
            {
                var elem = elemMembers[i];
                string elemName = elem.XmlName;
                string elemNs = elem.Namespace;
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
                        b.Append(firstBranch ? "if (" : "else if (");
                        firstBranch = false;
                        b.Append("string.Equals(__ln, ").Append(Literal(br.Name)).Append(", __cmp) && string.Equals(__ns, ")
                            .Append(Literal(br.NamespaceUri)).AppendLine(", global::System.StringComparison.Ordinal)) {");
                        if (elem.IsIgnoredWhenReading)
                        {
                            if (!cp.IsCollection)
                            {
                                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                                b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                            }
                            b.AppendLine(skipChildStmt);
                        }
                        else if (!cp.IsCollection)
                        {
                            b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                            b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                            string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);
                            b.Append(brFull).AppendLine(" __cv = default!;");
                            EmitCoreReadTypedValueIntoVar(b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv", "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"pcrch{i}_{bi}"), "");
                            if (!elem.IsSetNullable && (br.BranchType.IsReferenceType || IsNullableValueType(br.BranchType)))
                                b.Append("if (__cv is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ").Append(Literal($"Member '{elem.XmlName}' does not allow a null input.")).AppendLine(");");
                            b.Append("__e").Append(suffix).Append(" = (").Append(memberCastType).AppendLine(")__cv;");
                            if (unboundElemIds[i] >= 0)
                                b.AppendLine(FormatOrdPush(unboundElemIds[i]));
                        }
                        else
                        {
                            if (trackUnwrappedOrder)
                            {
                                int uSlot = unwrappedList.FindIndex(x => x.ElemIndex == i);
                                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).Append(") == 0) { ");
                                if (packedUOrd)
                                    b.Append("__uOrd |= ((ulong)").Append(uSlot.ToString(CultureInfo.InvariantCulture)).Append(" << (__uOrdN * 4)); __uOrdN++;");
                                else
                                    b.Append("__uOrd[__uOrdN++] = ").Append(uSlot.ToString(CultureInfo.InvariantCulture)).Append(';');
                                b.AppendLine(" }");
                            }
                            b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                            TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var cItemType);
                            string cItemFull = FormatTypeNoTupleNames(cItemType, includeNullable: true);
                            string brFull = FormatTypeNoTupleNames(br.BranchType, includeNullable: true);
                            b.Append(brFull).AppendLine(" __cv = default!;");
                            EmitCoreReadTypedValueIntoVar(b, coreAssembly, module, br.BranchType, allowNil: br.IsNullable, "__cv", "__depth + 1", "r", readSet, dictCoreReadPlans, corePolyPlans, coreUnionPlans, emitReqCtor, contextType, string.Create(CultureInfo.InvariantCulture, $"pcrchc{i}_{bi}"), "");
                            b.Append("(__u").Append(suffix).Append(" ??= new global::System.Collections.Generic.List<").Append(cItemFull).Append(">()).Add((").Append(cItemFull).AppendLine(")__cv);");
                        }
                        b.AppendLine("}");
                    }
                    continue;
                }

                b.Append(firstBranch ? "if (" : "else if (");
                firstBranch = false;
                b.Append("string.Equals(__ln, ").Append(Literal(elemName)).Append(", __cmp) && string.Equals(__ns, ")
                    .Append(Literal(elemNs)).AppendLine(", global::System.StringComparison.Ordinal)) {");

                if (elem.IsUnwrapped)
                {
                    if (elem.IsIgnoredWhenReading)
                    {
                        b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                        b.AppendLine(skipChildStmt);
                    }
                    else
                    {
                        if (trackUnwrappedOrder)
                        {
                            int uSlot = unwrappedList.FindIndex(x => x.ElemIndex == i);
                            b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).Append(") == 0) { ");
                            if (packedUOrd)
                                b.Append("__uOrd |= ((ulong)").Append(uSlot.ToString(CultureInfo.InvariantCulture)).Append(" << (__uOrdN * 4)); __uOrdN++;");
                            else
                                b.Append("__uOrd[__uOrdN++] = ").Append(uSlot.ToString(CultureInfo.InvariantCulture)).Append(';');
                            b.AppendLine(" }");
                        }
                        b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                        TryClassifyFastCollection(coreAssembly, module, elem.Type, out _, out var itemType);
                        var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
                        var itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
                        bool itemIsModel = itemUnwrapped is INamedTypeSymbol rawItemModel &&
                            IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawItemModel)) &&
                            readSet.Contains(NormalizeTupleNamedType(rawItemModel));
                        if (!itemIsModel)
                            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                        b.Append("(__u").Append(suffix).Append(" ??= new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">()).Add(");
                        EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "__depth + 1", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                        b.AppendLine(");");
                    }
                }
                else
                {
                    b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).AppendLine(") != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowDuplicateMember(r);");
                    b.Append(wordVar).Append(" |= ").Append(bitLit).AppendLine(";");
                    if (elem.IsIgnoredWhenReading)
                    {
                        b.AppendLine(skipChildStmt);
                    }
                    else
                    {
                        EmitCoreReadElementProperty(b, coreAssembly, module, m, elem, string.Create(CultureInfo.InvariantCulture, $"__e{i} = "), ";", readSet, leafConverters, dictCoreReadPlans, canUsePropItem, emitReqCtor, suffix, contextType, corePolyPlans, arrayItemCoreReadPlans, coreUnionPlans);
                        if (unboundElemIds[i] >= 0)
                            b.AppendLine(FormatOrdPush(unboundElemIds[i]));
                    }
                }
                b.AppendLine("}");
            }

            string unknownElemStmt = modelUnmapped switch
            {
                1 => "global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");",
                0 => skipChildStmt,
                _ => "if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); " + skipChildStmt,
            };
            if (!firstBranch)
                b.Append("else { ").Append(unknownElemStmt).AppendLine(" }");
            else
                b.AppendLine(unknownElemStmt);

            b.AppendLine("continue;");
            b.AppendLine("}");
            b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in an object element.\");");
            b.AppendLine("}");
            b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("}");
            b.AppendLine("r.ReadEndElement();");
            b.AppendLine("}");

            if (trackUnwrappedOrder)
            {
                b.AppendLine("for (int __uk = 0; __uk < __uOrdN; __uk++) {");
                if (packedUOrd)
                    b.AppendLine("int __us = (int)((__uOrd >> (__uk * 4)) & 0xFUL);");
                else
                    b.AppendLine("int __us = __uOrd[__uk];");
                b.AppendLine("switch (__us) {");
                for (int uIdx = 0; uIdx < unwrappedList.Count; uIdx++)
                {
                    var (elemIndex, _, _, colKind) = unwrappedList[uIdx];
                    string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
                    b.Append("case ").Append(uIdx.ToString(CultureInfo.InvariantCulture)).Append(": if (").Append(uVar).Append(" is not null) { __e")
                        .Append(elemIndex.ToString(CultureInfo.InvariantCulture)).Append(" = ")
                        .Append(FormatCoreMaterializeCollectionExpr(uVar, colKind)).Append("; ");
                    if (unboundElemIds[elemIndex] >= 0)
                        b.Append(FormatOrdPush(unboundElemIds[elemIndex])).Append(' ');
                    b.AppendLine("} break;");
                }
                b.AppendLine("}");
                b.AppendLine("}");
            }
            else if (unwrappedList.Count == 1)
            {
                var (elemIndex, _, _, colKind) = unwrappedList[0];
                string uVar = "__u" + elemIndex.ToString(CultureInfo.InvariantCulture);
                b.Append("if (").Append(uVar).Append(" is not null) { __e")
                    .Append(elemIndex.ToString(CultureInfo.InvariantCulture)).Append(" = ")
                    .Append(FormatCoreMaterializeCollectionExpr(uVar, colKind)).Append("; ");
                if (unboundElemIds[elemIndex] >= 0)
                    b.Append(FormatOrdPush(unboundElemIds[elemIndex])).Append(' ');
                b.AppendLine("}");
            }
        }

        // 3. Required member and required constructor parameter validation
        EmitCoreReadRequiredChecks(b, requiredChecks);
        if (reqCtorChecks.Count > 0)
        {
            b.AppendLine("if (__respectReqCtor) {");
            foreach (var (wordVar, bitLit, xmlName) in reqCtorChecks)
            {
                b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit)
                    .Append(") == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ")
                    .Append(Literal($"Required constructor parameter member '{xmlName}' is missing.")).AppendLine(");");
            }
            b.AppendLine("}");
        }

        // 4. Construct instance
        if (plan.UsesUnsafeConstructor)
            b.Append("var __res = ").Append(FormatUnsafeCtorCallName(modelIndex, m)).Append('(');
        else
            b.Append("var __res = new ").Append(full).Append('(');
        for (int cIdx = 0; cIdx < ctorInputParams.Length; cIdx++)
        {
            if (cIdx > 0) b.Append(", ");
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
                    b.Append(valExpr);
                else
                    b.Append('(').Append(seenExpr).Append(" ? ").Append(valExpr).Append(" : ").Append(defExpr).Append(')');
            }
            else
            {
                b.Append(FormatFastCtorDefault(param));
            }
        }
        b.Append(')');
        if (!plan.UsesUnsafeConstructor && plan.Initializers.Length > 0)
        {
            b.Append(" { ");
            for (int initIdx = 0; initIdx < plan.Initializers.Length; initIdx++)
            {
                if (initIdx > 0) b.Append(", ");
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
                b.Append(Escape(initProp.Name)).Append(" = ");
                if (seenExpr is null)
                    b.Append(valExpr);
                else
                    b.Append('(').Append(seenExpr).Append(" ? ").Append(valExpr).Append(" : ").Append(defExpr).Append(')');
            }
            b.Append(" }");
        }
        b.AppendLine(";");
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
                b.Append(FormatUnsafeAccessorCallTarget(modelIndex, "Set", metaIdx, initProp.ContainingType))
                    .Append('(').Append(recv).Append(", ").Append(seenExpr is null ? valExpr : "(" + seenExpr + " ? " + valExpr + " : " + defExpr + ")").AppendLine(");");
            }
        }

        // 5. Post-ctor unbound assignments in exact XML encounter order
        if (unboundMembers.Count > 0)
        {
            b.AppendLine("for (int __k = 0; __k < __ordN; __k++) {");
            if (packedOrd)
                b.AppendLine("int __slot = (int)((__ord >> (__k * 4)) & 0xFUL);");
            else
                b.AppendLine("int __slot = __ord[__k];");
            b.AppendLine("switch (__slot) {");
            for (int ui = 0; ui < unboundMembers.Count; ui++)
            {
                var (uid, member, localVar) = unboundMembers[ui];
                var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
                string bang = member.Type.IsReferenceType || IsNullableValueType(member.Type) ? "!" : "";
                b.Append("case ").Append(uid.ToString(CultureInfo.InvariantCulture)).Append(": ")
                    .Append(assignPrefix).Append(localVar).Append(bang).Append(assignSuffix).AppendLine(" break;");
            }
            b.AppendLine("}");
            b.AppendLine("}");
        }

        // 6. ApplyDefaultValuesOnRead for unseen unbound members
        EmitCoreReadApplyDefaults(b, coreAssembly, m, modelIndex, plan, metaProps, unboundDefaultChecks);
        b.AppendLine("return __res;");
        b.AppendLine("}");
    }

    private static void EmitCoreReadApplyDefaults(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        int modelIndex,
        FastReadConstructionPlan plan,
        IPropertySymbol[] metaProps,
        List<(string WordVar, string BitLit, FastMember Member)> defaultChecks)
    {
        if (defaultChecks.Count == 0) return;
        b.AppendLine("if (Options.ApplyDefaultValuesOnRead) {");
        foreach (var (wordVar, bitLit, member) in defaultChecks)
        {
            var (assignPrefix, assignSuffix) = FormatCoreAssignWrap(m, member, modelIndex, plan, metaProps);
            b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit).Append(") == 0) ")
                .Append(assignPrefix).Append(FormatFastDefaultAssignExpr(coreAssembly, member.Type, member.DefaultValue)).AppendLine(assignSuffix);
        }
        b.AppendLine("}");
    }

    private static void EmitCoreReadRequiredChecks(StringBuilder b, List<(string WordVar, string BitLit, string XmlName)> requiredChecks)
    {
        foreach (var (wordVar, bitLit, xmlName) in requiredChecks)
        {
            b.Append("if ((").Append(wordVar).Append(" & ").Append(bitLit)
                .Append(") == 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ")
                .Append(Literal($"Required member '{xmlName}' is missing.")).AppendLine(");");
        }
    }

    private static void EmitCoreReadAttributeAssignment(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol type, string assignPrefix, string assignSuffix)
    {
        var t = UnwrapNullable(coreAssembly, type);
        if (t.SpecialType == SpecialType.System_String)
        {
            b.Append(assignPrefix).Append("r.Value").AppendLine(assignSuffix);
            return;
        }
        if (t is INamedTypeSymbol qAttr)
        {
            var cache = CoreAssemblyCache.Get(coreAssembly);
            if (cache.IsXmlQualifiedNameType(qAttr))
            {
                b.Append(assignPrefix).Append("__ParseCoreQualifiedName(r, r.Value)").AppendLine(assignSuffix);
                return;
            }
            if (cache.IsXmlExpandedNameType(qAttr))
            {
                b.Append(assignPrefix).Append("__ParseCoreExpandedName(r, r.Value)").AppendLine(assignSuffix);
                return;
            }
        }
        b.Append(assignPrefix);
        EmitCoreParseScalarExpr(b, coreAssembly, t, "r.Value");
        b.AppendLine(assignSuffix);
    }

    private static void EmitCoreParseScalarExpr(StringBuilder b, IAssemblySymbol coreAssembly, ITypeSymbol scalarType, string textExpr)
    {
        if (scalarType is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
        {
            b.Append("__ParseEnum_").Append(FastMethodName(enumNamed)).Append('(').Append(textExpr).Append(')');
            return;
        }
        switch (scalarType.SpecialType)
        {
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.FastScalar.ParseBoolean(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Char:
                if (CoreAssemblyCache.Get(coreAssembly).CanEmitExtendedFastReadScalars)
                    b.Append("global::CoreXml.Internal.FastScalar.ParseChar(").Append(textExpr).Append(')');
                else
                    b.Append("(char)global::CoreXml.Internal.FastScalar.ParseUInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Byte:
                b.Append("global::CoreXml.Internal.FastScalar.ParseByte(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_SByte:
                b.Append("global::CoreXml.Internal.FastScalar.ParseSByte(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int16:
                b.Append("global::CoreXml.Internal.FastScalar.ParseInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt16:
                b.Append("global::CoreXml.Internal.FastScalar.ParseUInt16(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.FastScalar.ParseInt32(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt32:
                b.Append("global::CoreXml.Internal.FastScalar.ParseUInt32(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.FastScalar.ParseInt64(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_UInt64:
                b.Append("global::CoreXml.Internal.FastScalar.ParseUInt64(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Single:
                b.Append("global::CoreXml.Internal.FastScalar.ParseSingle(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Double:
                b.Append("global::CoreXml.Internal.FastScalar.ParseDouble(").Append(textExpr).Append(')');
                return;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.FastScalar.ParseDecimal(").Append(textExpr).Append(')');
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
                    b.Append("global::CoreXml.Internal.FastScalar.").Append(methodName).Append('(').Append(textExpr).Append(')');
                    return;
                }
            }
            if (cache.CanEmitExtendedFastReadScalars && cache.IsExtendedFastScalar(named))
            {
                if (cache.IsXmlHexBinaryType(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseHexBinary(").Append(textExpr).Append(')');
                    return;
                }
                if (cache.IsMemoryByteType(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseMemoryByte(").Append(textExpr).Append(')');
                    return;
                }
                if (cache.IsReadOnlyMemoryByteType(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseReadOnlyMemoryByte(").Append(textExpr).Append(')');
                    return;
                }
                if (cache.IsNet11ExtendedNumeric(named))
                {
                    b.Append("global::CoreXml.Internal.FastScalar.ParseExtendedNumeric<")
                        .Append(named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                        .Append(">(").Append(textExpr).Append(')');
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
                    b.Append("global::CoreXml.Internal.FastScalar.").Append(extMethodName).Append('(').Append(textExpr).Append(')');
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
                    b.Append("global::CoreXml.Internal.FastScalar.").Append(modernMethod).Append('(').Append(textExpr).Append(')');
                    return;
                }
            }
        }

        var actualFull = scalarType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        b.Append('(').Append(actualFull)
            .Append(")global::CoreXml.Internal.CoreXmlFastHelper.ParseScalar(").Append(textExpr).Append(", typeof(").Append(actualFull).Append("))");
    }

    private static void EmitCoreReadElementProperty(
        StringBuilder b,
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

        b.AppendLine("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)) {");
        if (isNonNullStructUnion)
        {
            b.Append(assignPrefix).Append("__ReadCoreNilUnion_").Append(FastMethodName(unwrappedNorm!)).Append("(r, __disallowOpt)").AppendLine(assignSuffix);
        }
        else if (member.HasComplexArrayRules && !member.ArrayIsNullable)
        {
            if (hasPolyRead) b.AppendLine("__ValidateCoreNilDiscriminator(r, false);");
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
            var typeFull = FormatTypeNoTupleNames(type, includeNullable: false);
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(").Append(typeFull).AppendLine("));");
        }
        else
        {
            if (hasPolyRead)
                b.AppendLine("__ValidateCoreNilDiscriminator(r, false);");
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
            if (canBeNull)
            {
                if (!member.IsSetNullable)
                    b.Append("if (__respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ").Append(Literal($"Member '{member.XmlName}' does not allow a null input.")).AppendLine(");");
                b.Append(assignPrefix).Append("null!").AppendLine(assignSuffix);
            }
            else
            {
                var typeFull = FormatTypeNoTupleNames(type, includeNullable: false);
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(").Append(typeFull).AppendLine("));");
            }
        }
        b.AppendLine("} else {");

        if (member.HasComplexArrayRules && arrayItemCoreReadPlans is not null && arrayItemCoreReadPlans.TryGet(model, member.Symbol, out var arrLevel) && arrLevel is not null)
        {
            b.Append(assignPrefix).Append("__ReadCoreArrLevel_").Append(arrLevel.Id)
                .Append("(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem")
                .Append(emitReqCtor ? ", __respectReqCtor" : "").Append(')').AppendLine(assignSuffix);
            b.AppendLine("}");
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
                b.Append(localType).Append(" __lc").Append(suffix)
                    .Append(" = global::CoreXml.Internal.FastConverterBridge.ReadCoreLeafWithConverter(r, ")
                    .Append(lcEntry.AccessExpr).AppendLine(", __depth + 1, Options);");
                if (canBeNull && !member.IsSetNullable)
                    b.Append("if (__lc").Append(suffix).Append(" is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ").Append(Literal($"Member '{member.XmlName}' does not allow a null input.")).AppendLine(");");
                b.Append(assignPrefix).Append("__lc").Append(suffix).Append(canBeNull ? "!" : "").AppendLine(assignSuffix);
            }
            else
            {
                b.Append("object? __lc").Append(suffix)
                    .Append(" = global::CoreXml.Internal.FastConverterBridge.ReadCoreLeafWithConverter(r, ")
                    .Append(lcEntry.AccessExpr).AppendLine(", __depth + 1, Options);");
                if (canBeNull)
                {
                    if (!member.IsSetNullable)
                        b.Append("if (__lc").Append(suffix).Append(" is null && __respectNullable) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, ").Append(Literal($"Member '{member.XmlName}' does not allow a null input.")).AppendLine(");");
                    if (nullableVal)
                        b.Append(assignPrefix).Append("(__lc").Append(suffix).Append(" is null ? default(").Append(fullType).Append(") : (").Append(unwrappedFull).Append(")__lc").Append(suffix).Append(')').AppendLine(assignSuffix);
                    else
                        b.Append(assignPrefix).Append('(').Append(fullType).Append(")__lc").Append(suffix).Append('!').AppendLine(assignSuffix);
                }
                else
                {
                    b.Append("if (__lc").Append(suffix).Append(" is null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(").Append(fullType).AppendLine("));");
                    b.Append(assignPrefix).Append('(').Append(fullType).Append(")__lc").Append(suffix).AppendLine(assignSuffix);
                }
            }
            b.AppendLine("}");
            return;
        }

        // Scalar element
        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append(assignPrefix).Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(r)").AppendLine(assignSuffix);
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append(assignPrefix).Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(r)").AppendLine(assignSuffix);
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
        {
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append(assignPrefix);
            EmitCoreReadDirectScalarExpr(b, coreAssembly, namedScalar);
            b.AppendLine(assignSuffix);
        }
        else if (unwrapped is INamedTypeSymbol rawNamedModel && readSet.Contains(NormalizeTupleNamedType(rawNamedModel)))
        {
            var namedModel = NormalizeTupleNamedType(rawNamedModel);
            if (coreUnionPlans is not null && coreUnionPlans.ContainsKey(namedModel))
                b.Append(assignPrefix).Append("__ReadCoreUnion_").Append(FastMethodName(namedModel)).Append("(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(')').AppendLine(assignSuffix);
            else if (corePolyPlans is not null && corePolyPlans.ContainsKey(namedModel))
                b.Append(assignPrefix).Append("__ReadCorePoly_").Append(FastMethodName(namedModel)).Append("(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(", false)").AppendLine(assignSuffix);
            else
                b.Append(assignPrefix).Append("__ReadCore_").Append(FastMethodName(namedModel)).Append("(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(')').AppendLine(assignSuffix);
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

            b.AppendLine("if (__depth + 1 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append("var __col").Append(suffix).Append(" = new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">();");
            b.Append("bool __cEmpty").Append(suffix).AppendLine(" = r.IsEmptyElement;");
            b.AppendLine("r.ReadStartElement();");
            b.Append("if (!__cEmpty").Append(suffix).AppendLine(") {");
            b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
            b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
            string skipItemStmt = CanEmitCoreReaderSkipBounded(coreAssembly)
                ? "global::CoreXml.Internal.CoreXmlFastHelper.SkipBounded(r, __depth + 2, 64);"
                : "r.Skip();";
            b.Append("if (!string.Equals(r.LocalName, ").Append(itemName).Append(", global::System.StringComparison.Ordinal) || !string.Equals(r.NamespaceURI, ").Append(itemNs)
                .Append(", global::System.StringComparison.Ordinal)) { if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); ").Append(skipItemStmt).AppendLine(" continue; }");
            if (!itemIsModel)
                b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.Append("__col").Append(suffix).AppendLine(".Add(");
            EmitCoreReadItemExpression(b, coreAssembly, itemType, readSet, "__depth + 2", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
            b.AppendLine(");");
            b.AppendLine("continue;");
            b.AppendLine("}");
            b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
            b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
            b.AppendLine("}");
            b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
            b.AppendLine("}");
            b.AppendLine("r.ReadEndElement();");
            b.AppendLine("}");
            b.Append(assignPrefix).Append(FormatCoreMaterializeCollectionExpr("__col" + suffix, colKind)).AppendLine(assignSuffix);
        }
        else if (dictCoreReadPlans.TryGet(type, out var dictPlan) && dictPlan is not null)
        {
            b.Append(assignPrefix).Append("__ReadCoreDict_").Append(dictPlan.Id)
                .Append("(r, __depth + 1, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(')').AppendLine(assignSuffix);
        }

        b.AppendLine("}");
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

    private static void EmitCoreReadItemExpression(
        StringBuilder b,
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
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(").Append(readerVar)
                .Append(") ? __ReadCoreNilUnion_").Append(FastMethodName(unwrappedNorm)).Append('(').Append(readerVar)
                .Append(", __disallowOpt) : ");
        }
        else
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(").Append(readerVar)
                .Append(") ? __ReadCoreNilItem<").Append(itemFull).Append(">(").Append(readerVar)
                .Append(", __disallowOpt, ").Append(canBeNull ? "true" : "false").Append(") : ");
        }

        if (unwrapped.SpecialType == SpecialType.System_String)
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(").Append(readerVar).Append(')');
        }
        else if (unwrapped is IArrayTypeSymbol arr && IsByteArray(arr))
        {
            b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(").Append(readerVar).Append(')');
        }
        else if (unwrapped is INamedTypeSymbol namedScalar && IsReadSupportedScalarOrEnum(coreAssembly, namedScalar, contextType))
        {
            EmitCoreReadDirectScalarExpr(b, coreAssembly, namedScalar, readerVar);
        }
        else if (unwrapped is INamedTypeSymbol rawNamedModel && readSet.Contains(NormalizeTupleNamedType(rawNamedModel)))
        {
            var namedModel = NormalizeTupleNamedType(rawNamedModel);
            if (itemIsUnion)
                b.Append("__ReadCoreUnion_").Append(FastMethodName(namedModel)).Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(')');
            else if (corePolyPlans is not null && corePolyPlans.ContainsKey(namedModel))
                b.Append("__ReadCorePoly_").Append(FastMethodName(namedModel)).Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(", false)");
            else
                b.Append("__ReadCore_").Append(FastMethodName(namedModel)).Append('(').Append(readerVar).Append(", ").Append(depthExpr).Append(", __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").Append(')');
        }
    }

    private static void EmitCoreReadDirectScalarExpr(StringBuilder b, IAssemblySymbol coreAssembly, INamedTypeSymbol namedScalar, string readerVar = "r")
    {
        if (namedScalar.TypeKind == TypeKind.Enum)
        {
            b.Append("__ParseEnum_").Append(FastMethodName(namedScalar)).Append("(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(").Append(readerVar).Append("))");
            return;
        }
        switch (namedScalar.SpecialType)
        {
            case SpecialType.System_Int32:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt32(").Append(readerVar).Append(')');
                return;
            case SpecialType.System_Int64:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementInt64(").Append(readerVar).Append(')');
                return;
            case SpecialType.System_Boolean:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBoolean(").Append(readerVar).Append(')');
                return;
            case SpecialType.System_Decimal:
                b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ReadElementDecimal(").Append(readerVar).Append(')');
                return;
        }
        var cache = CoreAssemblyCache.Get(coreAssembly);
        if (cache.IsMemoryByteType(namedScalar))
        {
            b.Append("new global::System.Memory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(").Append(readerVar).Append("))");
            return;
        }
        if (cache.IsReadOnlyMemoryByteType(namedScalar))
        {
            b.Append("new global::System.ReadOnlyMemory<byte>(global::CoreXml.Internal.CoreXmlFastHelper.ReadElementBase64(").Append(readerVar).Append("))");
            return;
        }
        if (cache.IsXmlQualifiedNameType(namedScalar))
        {
            b.Append("__ReadCoreQualifiedNameElem(").Append(readerVar).Append(')');
            return;
        }
        if (cache.IsXmlExpandedNameType(namedScalar))
        {
            b.Append("__ReadCoreExpandedNameElem(").Append(readerVar).Append(')');
            return;
        }
        EmitCoreParseScalarExpr(b, coreAssembly, namedScalar, "global::CoreXml.Internal.CoreXmlFastHelper.ReadElementString(" + readerVar + ")");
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
        private readonly Dictionary<string, DictCoreReadPlan> _byKey = new(StringComparer.Ordinal);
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
            StringBuilder b,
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
            b.AppendLine("private static string __ReadCoreDictEntryKey(global::CoreXml.CoreXmlReader r, bool disallowOpt) {");
            b.AppendLine("string? __key = null;");
            b.AppendLine("if (r.HasAttributes && r.MoveToFirstAttribute()) {");
            b.AppendLine("do {");
            b.AppendLine("string __ans = r.NamespaceURI;");
            b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2000/xmlns/\", global::System.StringComparison.Ordinal)) continue;");
            b.AppendLine("if (string.Equals(__ans, \"http://www.w3.org/2001/XMLSchema-instance\", global::System.StringComparison.Ordinal) && string.Equals(r.LocalName, \"nil\", global::System.StringComparison.Ordinal))");
            b.AppendLine("    global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"The xsi:nil attribute is not supported on this element.\");");
            b.AppendLine("if (__ans.Length == 0 && string.Equals(r.LocalName, \"key\", global::System.StringComparison.Ordinal)) { if (__key is not null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate 'key' attribute on dictionary entry.\"); __key = r.Value; continue; }");
            b.AppendLine("if (disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\");");
            b.AppendLine("} while (r.MoveToNextAttribute());");
            b.AppendLine("r.MoveToElement();");
            b.AppendLine("}");
            b.AppendLine("if (__key is null) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs a key attribute.\");");
            b.AppendLine("return __key!;");
            b.AppendLine("}");

            for (int i = 0; i < Plans.Count; i++)
                EmitHelper(b, Plans[i], coreAssembly, module, readSet, emitReqCtor, contextType, corePolyPlans, coreUnionPlans);
        }

        private static void EmitHelper(
            StringBuilder b,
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
            b.Append("private ").Append(plan.TargetDisplay).Append(" __ReadCoreDict_").Append(plan.Id)
                .Append("(global::CoreXml.CoreXmlReader r, int __depth, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem").Append(emitReqCtor ? ", bool __respectReqCtor" : "").AppendLine(") {");
            b.AppendLine("if (__depth >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
            b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
            b.AppendLine("bool __empty = r.IsEmptyElement;");
            b.AppendLine("r.ReadStartElement();");
            b.Append("if (__empty) return ").Append(FormatEmptyDictionaryExpr(plan.Kind, plan.ValueDisplay)).AppendLine(";");
            b.Append("var __dict = new global::System.Collections.Generic.Dictionary<string, ").Append(plan.ValueDisplay).AppendLine(">();");
            b.AppendLine("while (true) {");
            b.AppendLine("var __cn = r.MoveToContent();");
            b.AppendLine("if (__cn == global::CoreXml.CoreXmlNodeType.EndElement) break;");
            b.AppendLine("if (__cn != global::CoreXml.CoreXmlNodeType.Element) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Expected a collection item.\");");
            b.AppendLine("if (__depth + 1 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
            b.Append("if (!string.Equals(r.LocalName, \"Entry\", global::System.StringComparison.Ordinal) || r.NamespaceURI.Length != 0) { if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); ")
                .Append(skipEntryStmt).AppendLine(" continue; }");
            b.AppendLine("string __key = __ReadCoreDictEntryKey(r, __disallowOpt);");
            b.AppendLine("if (__dict.ContainsKey(__key)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Duplicate dictionary key.\");");
            b.AppendLine("if (r.IsEmptyElement) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs one Value element.\");");
            b.AppendLine("r.ReadStartElement();");
            b.AppendLine("var __vn = r.MoveToContent();");
            b.AppendLine("if (__vn != global::CoreXml.CoreXmlNodeType.Element || !string.Equals(r.LocalName, \"Value\", global::System.StringComparison.Ordinal) || r.NamespaceURI.Length != 0) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs one Value element.\");");
            b.AppendLine("if (__depth + 2 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");

            if (plan.InnerDictPlan is { } inner)
            {
                b.Append(plan.ValueDisplay).AppendLine(" __val = default!;");
                b.Append("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)) { ")
                    .Append(hasPolyRead ? "__ValidateCoreNilDiscriminator(r, false); " : "")
                    .AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt); global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r); __val = null!; }");
                b.Append("else __val = __ReadCoreDict_").Append(inner.Id).Append("(r, __depth + 2, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem").Append(emitReqCtor ? ", __respectReqCtor" : "").AppendLine(");");
                b.AppendLine("__dict.Add(__key, __val);");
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
                b.Append(plan.ValueDisplay).AppendLine(" __val = default!;");
                b.AppendLine("if (global::CoreXml.Internal.CoreXmlFastHelper.IsNilElement(r)) {");
                if (hasPolyRead)
                    b.AppendLine("__ValidateCoreNilDiscriminator(r, false);");
                b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ConsumeNilElement(r);");
                if (colCanBeNull)
                    b.AppendLine(IsNullableValueType(plan.ValueType) ? "__val = null;" : "__val = null!;");
                else
                    b.Append("global::CoreXml.Internal.CoreXmlFastHelper.ThrowNullCannotRepresent(r, typeof(").Append(colTypeFull).AppendLine("));");
                b.AppendLine("} else {");
                b.AppendLine("global::CoreXml.Internal.CoreXmlFastHelper.ValidateScalarAttributes(r, allowNil: true);");
                b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                b.Append("var __col = new global::System.Collections.Generic.List<").Append(itemFull).AppendLine(">();");
                b.AppendLine("bool __cEmpty = r.IsEmptyElement;");
                b.AppendLine("r.ReadStartElement();");
                b.AppendLine("if (!__cEmpty) {");
                b.AppendLine("while (r.NodeType != global::CoreXml.CoreXmlNodeType.EndElement) {");
                b.AppendLine("if (r.EOF || r.NodeType == global::CoreXml.CoreXmlNodeType.None) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                b.AppendLine("if (r.NodeType == global::CoreXml.CoreXmlNodeType.Element) {");
                b.AppendLine("if (__depth + 3 >= 64) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"XML depth exceeds the limit of 64.\");");
                b.Append("if (!string.Equals(r.LocalName, \"Item\", global::System.StringComparison.Ordinal) || r.NamespaceURI.Length != 0) { if (__disallowOpt) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unmapped XML member '\" + r.Name + \"' is disallowed.\"); ")
                    .Append(skipItemStmt).AppendLine(" continue; }");
                if (!itemIsModel)
                    b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                b.AppendLine("__col.Add(");
                EmitCoreReadItemExpression(b, coreAssembly, colItem, readSet, "__depth + 3", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                b.AppendLine(");");
                b.AppendLine("continue;");
                b.AppendLine("}");
                b.AppendLine("if (r.NodeType is global::CoreXml.CoreXmlNodeType.Text or global::CoreXml.CoreXmlNodeType.CDATA or global::CoreXml.CoreXmlNodeType.Whitespace or global::CoreXml.CoreXmlNodeType.SignificantWhitespace) {");
                b.AppendLine("if (!global::CoreXml.Internal.CoreXmlFastHelper.IsXmlWhitespaceOrEmpty(r.Value)) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected text in a collection element.\");");
                b.AppendLine("}");
                b.AppendLine("if (!r.Read()) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"Unexpected end of XML.\");");
                b.AppendLine("}");
                b.AppendLine("r.ReadEndElement();");
                b.AppendLine("}");
                b.Append("__val = ").Append(FormatCoreMaterializeCollectionExpr("__col", colKind)).AppendLine(";");
                b.AppendLine("}");
                b.AppendLine("__dict.Add(__key, __val);");
            }
            else
            {
                var valUnwrapped = UnwrapNullable(coreAssembly, plan.ValueType);
                bool valIsModel = valUnwrapped is INamedTypeSymbol rawVm &&
                    IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawVm)) &&
                    readSet.Contains(NormalizeTupleNamedType(rawVm));
                if (!valIsModel)
                    b.AppendLine("__ValidateScalarAttrsCore(r, __disallowOpt);");
                b.AppendLine("__dict.Add(__key,");
                EmitCoreReadItemExpression(b, coreAssembly, plan.ValueType, readSet, "__depth + 2", emitReqCtor, readerVar: "r", contextType: contextType, corePolyPlans: corePolyPlans, coreUnionPlans: coreUnionPlans);
                b.AppendLine(");");
            }

            b.AppendLine("var __en = r.MoveToContent();");
            b.AppendLine("if (__en != global::CoreXml.CoreXmlNodeType.EndElement) global::CoreXml.Internal.CoreXmlFastHelper.ThrowError(r, \"A dictionary entry needs exactly one Value.\");");
            b.AppendLine("r.ReadEndElement();");
            b.AppendLine("}");
            b.AppendLine("r.ReadEndElement();");
            b.Append("return ").Append(FormatMaterializeDictionaryExpr("__dict", plan.Kind)).AppendLine(";");
            b.AppendLine("}");
        }
    }
}
