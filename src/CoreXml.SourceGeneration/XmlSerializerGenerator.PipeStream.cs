using System.Globalization;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool CanEmitTrySerializeAsyncPipe(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeAsyncPipe", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("CoreXml.Internal.PipeStreamingHelper") is null)
                return false;
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            if (ctx is not INamedTypeSymbol ctxType) return false;
            return ctxType.GetMembers("TrySerializeAsync").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 5);
        });

    private static bool IsPipeStreamableCollection(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type) =>
        TryClassifyFastCollection(coreAssembly, module, type, out _, out _);

    private static bool IsPipeStreamableDictionary(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type) =>
        TryClassifyFastDictionary(coreAssembly, module, type, out _, out _);

    private static bool IsPipeByteArrayType(IAssemblySymbol coreAssembly, ITypeSymbol type) =>
        UnwrapNullable(coreAssembly, type) is IArrayTypeSymbol arr && IsByteArray(arr);

    private static bool IsPipeArraySegmentByteType(IAssemblySymbol coreAssembly, ITypeSymbol type) =>
        UnwrapNullable(coreAssembly, type) is INamedTypeSymbol named && CoreAssemblyCache.Get(coreAssembly).IsArraySegmentByteType(named);

    private static bool IsPipeBigIntegerType(IAssemblySymbol coreAssembly, ITypeSymbol type) =>
        UnwrapNullable(coreAssembly, type) is INamedTypeSymbol named && CoreAssemblyCache.Get(coreAssembly).IsBigIntegerType(named);

    private static HashSet<INamedTypeSymbol> ComputeModelsWithNonReadOnlyStructGetter(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var result = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in writeModels)
        {
            if (activeUnionWritePlans is not null && activeUnionWritePlans.TryGetValue(m, out var up))
            {
                if (up.NeedsDefensiveCopy)
                    result.Add(m);
            }
            else if (!IsAbstractOrInterface(m) && HasNonReadOnlyStructGetter(coreAssembly, m))
            {
                result.Add(m);
            }
        }
        if (result.Count == 0)
            return result;
        bool changed = true;
        var next = new List<INamedTypeSymbol>();
        while (changed)
        {
            changed = false;
            foreach (var m in writeModels)
            {
                if (result.Contains(m)) continue;
                next.Clear();
                AddReferencedFastModels(coreAssembly, module, m, writeSet, activePolyWritePlans, next, contextPreserveInitOnly, contextPropertyNamingPolicy, isRead: false, activeUnionWritePlans);
                for (int i = 0; i < next.Count; i++)
                {
                    if (result.Contains(next[i]))
                    {
                        result.Add(m);
                        changed = true;
                        break;
                    }
                }
            }
        }
        return result;
    }

    private static HashSet<INamedTypeSymbol> ComputeStreamableModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        HashSet<INamedTypeSymbol> excludedModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var streamable = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        // Pass 1: models with direct collection members or byte[]/ArraySegment<byte>/BigInteger element/[XmlText] members.
        foreach (var m in writeModels)
        {
            if (IsAbstractOrInterface(m) || IsCSharpUnion(module, m) || qNameScopeModels.Contains(m) || excludedModels.Contains(m)) continue;
            var textMember = GetTextMember(coreAssembly, m);
            if (textMember is not null)
            {
                if (IsPipeByteArrayType(coreAssembly, textMember.Type) ||
                    (!IsNullableValueType(textMember.Type) &&
                     (IsPipeArraySegmentByteType(coreAssembly, textMember.Type) || IsPipeBigIntegerType(coreAssembly, textMember.Type))))
                {
                    streamable.Add(m);
                }
                continue;
            }
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter)
                    continue;
                if (elem.IsChoice || elem.HasComplexArrayRules)
                    continue;
                if (IsPipeStreamableCollection(coreAssembly, module, elem.Type) ||
                    IsPipeStreamableDictionary(coreAssembly, module, elem.Type) ||
                    IsPipeByteArrayType(coreAssembly, elem.Type) ||
                    IsPipeArraySegmentByteType(coreAssembly, elem.Type) ||
                    IsPipeBigIntegerType(coreAssembly, elem.Type))
                {
                    streamable.Add(m);
                    break;
                }
            }
        }

        // Pass 2: propagate to parent models that reference a streamable child element model.
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in writeModels)
            {
                if (IsAbstractOrInterface(m) || IsCSharpUnion(module, m) || streamable.Contains(m) || qNameScopeModels.Contains(m) || excludedModels.Contains(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter)
                        continue;
                    var t = UnwrapNullable(coreAssembly, elem.Type);
                    if (t is INamedTypeSymbol rawNested && writeSet.Contains(NormalizeTupleNamedType(rawNested)) && streamable.Contains(NormalizeTupleNamedType(rawNested)))
                    {
                        streamable.Add(m);
                        changed = true;
                        break;
                    }
                }
            }
        }

        return streamable;
    }

    private static void EmitPipeStreamSerializer(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        Dictionary<ITypeSymbol, int> rootRequests,
        HashSet<INamedTypeSymbol> modelsWithNonNullableImmutableArray,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        LeafConverterRegistry leafConverters,
        DictWritePlanTable dictWritePlans,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool canUsePropItem,
        bool canDictKeyPolicy,
        string editionCheck,
        string writeInteropCheck,
        bool canBufferWriter,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyWritePlans = null,
        HashSet<INamedTypeSymbol>? cyclicWriteModels = null,
        Dictionary<INamedTypeSymbol, string[]>? polyAttrConflicts = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionWritePlans = null,
        HashSet<INamedTypeSymbol>? unionCiCollisionWriteModels = null,
        HashSet<INamedTypeSymbol>? choiceOrArrayColModels = null)
    {
        bool hasPolyWrite = activePolyWritePlans is { Count: > 0 };
        bool hasUnionWrite = activeUnionWritePlans is { Count: > 0 };
        bool hasChoiceOrArrayCol = choiceOrArrayColModels is { Count: > 0 };
        bool hasPolyOrUnionOrChoice = hasPolyWrite || hasUnionWrite || hasChoiceOrArrayCol;
        var polyPlansNonNull = activePolyWritePlans ?? [with(SymbolEqualityComparer.Default)];
        var nonReadOnlyStructs = ComputeModelsWithNonReadOnlyStructGetter(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyWritePlans, activeUnionWritePlans);
        var streamable = ComputeStreamableModels(coreAssembly, module, writeModels, qNameScopeModels, nonReadOnlyStructs, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var flatModels = canBufferWriter
            ? writeModels.Where(m => !IsAbstractOrInterface(m) && !IsCSharpUnion(module, m) && !streamable.Contains(m) && !nonReadOnlyStructs.Contains(m) && !(hasPolyOrUnionOrChoice && qNameScopeModels.Contains(m)) &&
                CanEmitFlatSmallPipeCheck(coreAssembly, module, m, writeSet, streamable, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy, contextType)).ToList()
            : [];
        var flatSet = new HashSet<INamedTypeSymbol>(flatModels, SymbolEqualityComparer.Default);
        var polyPipeModels = canBufferWriter
            ? writeModels.Where(m => !streamable.Contains(m) && !flatSet.Contains(m) && !nonReadOnlyStructs.Contains(m) &&
                CanEmitPolySmallPipeCheck(coreAssembly, module, m, writeSet, polyPlansNonNull, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activeUnionWritePlans)).ToList()
            : [];
        if (streamable.Count == 0 && flatModels.Count == 0 && polyPipeModels.Count == 0)
            return;

        var streamableList = writeModels.Where(m => streamable.Contains(m)).ToList();

        bool needSegmentStreamHelper = false;
        bool needBigIntStreamHelper = false;
        foreach (var m in streamableList)
        {
            var tm = GetTextMember(coreAssembly, m);
            if (tm is not null)
            {
                if (!IsNullableValueType(tm.Type) && IsPipeArraySegmentByteType(coreAssembly, tm.Type)) needSegmentStreamHelper = true;
                if (!IsNullableValueType(tm.Type) && IsPipeBigIntegerType(coreAssembly, tm.Type)) needBigIntStreamHelper = true;
                continue;
            }
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter) continue;
                if (IsPipeArraySegmentByteType(coreAssembly, elem.Type)) needSegmentStreamHelper = true;
                if (IsPipeBigIntegerType(coreAssembly, elem.Type)) needBigIntStreamHelper = true;
            }
        }
        if (needSegmentStreamHelper)
            EmitPipeArraySegmentStreamingHelpers(w);
        if (needBigIntStreamHelper)
            EmitPipeBigIntegerStreamingHelpers(w, coreAssembly);

        foreach (var m in streamableList)
        {
            EmitPipeModelHelpers(w, coreAssembly, module, m, writeModels, writeSet, streamable, nsModels, qNameScopeModels, leafConverters, dictWritePlans, supportIndentation, supportsUtf8Literals, canUsePropItem, canDictKeyPolicy, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
        }

        foreach (var m in flatModels)
        {
            if (HasFlatRuntimeCheck(coreAssembly, module, m, writeSet, streamable, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy))
                EmitFlatSmallPipeHelper(w, coreAssembly, module, m, writeSet, streamable, contextPreserveInitOnly, contextPropertyNamingPolicy);
        }

        if (polyPipeModels.Count > 0)
        {
            var polyPipeHelperSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var queue = new Queue<INamedTypeSymbol>();
            foreach (var pm in polyPipeModels)
            {
                if (polyPipeHelperSet.Add(pm)) queue.Enqueue(pm);
            }
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                var refs = new List<INamedTypeSymbol>();
                AddReferencedFastModels(coreAssembly, module, cur, writeSet, activePolyWritePlans, refs, contextPreserveInitOnly, contextPropertyNamingPolicy, isRead: false, activeUnionWritePlans);
                for (int ri = 0; ri < refs.Count; ri++)
                {
                    if (polyPipeHelperSet.Add(refs[ri])) queue.Enqueue(refs[ri]);
                }
            }
            foreach (var m in writeModels)
            {
                if (polyPipeHelperSet.Contains(m))
                    EmitPolySmallPipeHelper(w, coreAssembly, module, m, writeSet, polyPlansNonNull, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionWritePlans);
            }
        }

        using (w.Method("public override bool TrySerializeAsync(global::System.Type type, global::System.Object? value, global::System.IO.Pipelines.PipeWriter destination, global::System.Threading.CancellationToken cancellationToken, out global::System.Threading.Tasks.Task? task)"))
        {
            w.WriteThrowIfNull("destination");
            w.WriteIndented("if (")
                .Append(editionCheck).Append(writeInteropCheck)
                .Append(supportIndentation ? "" : "Options.WriteIndented || ")
                .Append("Options.IgnoreReferenceCycles || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || ")
                .Append(canDictKeyPolicy ? "" : "Options.DictionaryKeyPolicy is not null || ");
            w.AppendLine("Options.MaxDepth != 64) { task = null; return false; }");
            if (streamableList.Count > 0)
            {
                w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
            }

            foreach (var m in streamableList)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                bool isStruct = m.TypeKind == TypeKind.Struct;
                bool emitNullableStruct = isStruct && !IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m);
                string typeCheck = emitNullableStruct ? $"type == typeof({full}) || type == typeof({full}?)" : $"type == typeof({full})";
                using (w.If(typeCheck))
                {
                    if (modelsWithNonNullableImmutableArray.Contains(m))
                        w.WriteLine("if (__ignoreDefault) { task = null; return false; }");
                    if (isStruct)
                    {
                        w.WriteLine($"if (value is not {full} __v) {{ task = null; return false; }}");
                    }
                    else
                    {
                        w.WriteLine($"var __v = value as {full};");
                        w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) {{ task = null; return false; }}");
                    }
                    if (CanEmitSmallPipeCheck(coreAssembly, module, m, writeSet, streamable, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType))
                    {
                        using (w.If($"!Options.WriteIndented && Options.DefaultBufferSize >= 4096"))
                        {
                            using (w.If("cancellationToken.IsCancellationRequested"))
                            {
                                w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken);");
                                w.WriteReturn("true");
                            }
                            using (w.Try())
                            {
                                string vArg = isStruct ? "in __v" : "__v";
                                using (w.If($"__IsSmallPipe_{simple}({vArg})"))
                                {
                                    w.WriteLine($"__WriteSmallPipe_{simple}(destination, {vArg}, __ignoreNull, __ignoreDefault);");
                                    w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                    w.WriteReturn("true");
                                }
                            }
                            using (w.Catch("global::System.OperationCanceledException __oce"))
                            {
                                w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(__oce.CancellationToken.IsCancellationRequested ? __oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new global::System.Threading.CancellationToken(true)));");
                                w.WriteReturn("true");
                            }
                            using (w.Catch("global::System.Exception __ex"))
                            {
                                w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                                w.WriteReturn("true");
                            }
                        }
                    }
                    w.WriteLine($"task = __SerializePipeRoot_{simple}(destination, __v, __ignoreNull, __ignoreDefault, cancellationToken);");
                    w.WriteReturn("true");
                }
            }

            foreach (var m in flatModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                bool isStruct = m.TypeKind == TypeKind.Struct;
                bool emitNullableStruct = isStruct && !IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m);
                bool hasCheck = HasFlatRuntimeCheck(coreAssembly, module, m, writeSet, streamable, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy);
                string typeCheck = emitNullableStruct ? $"type == typeof({full}) || type == typeof({full}?)" : $"type == typeof({full})";
                using (w.If(typeCheck))
                {
                    if (isStruct)
                    {
                        w.WriteLine($"if (value is not {full} __v) {{ task = null; return false; }}");
                    }
                    else
                    {
                        w.WriteLine($"var __v = value as {full};");
                        w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) {{ task = null; return false; }}");
                    }
                    using (w.If("!Options.WriteIndented && Options.DefaultBufferSize >= 4096"))
                    {
                        using (w.If("cancellationToken.IsCancellationRequested"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken);");
                            w.WriteReturn("true");
                        }
                        using (w.Try())
                        {
                            string vArg = isStruct ? "in __v" : "__v";
                            string condition = hasCheck
                                ? $"__IsSmallPipeFlat_{simple}({vArg}) && TrySerialize(type, value, destination)"
                                : "TrySerialize(type, value, destination)";
                            using (w.If(condition))
                            {
                                w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                w.WriteReturn("true");
                            }
                        }
                        using (w.Catch("global::System.OperationCanceledException __oce"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(__oce.CancellationToken.IsCancellationRequested ? __oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new global::System.Threading.CancellationToken(true)));");
                            w.WriteReturn("true");
                        }
                        using (w.Catch("global::System.Exception __ex"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                            w.WriteReturn("true");
                        }
                    }
                    w.WriteLine("task = null;");
                    w.WriteReturn("false");
                }
            }

            foreach (var m in polyPipeModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                bool isStruct = m.TypeKind == TypeKind.Struct;
                bool isPoly = polyPlansNonNull.ContainsKey(m);
                bool isUnion = activeUnionWritePlans is not null && activeUnionWritePlans.ContainsKey(m);
                bool emitNullableStruct = isStruct && !IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m);
                string typeCheck = emitNullableStruct ? $"type == typeof({full}) || type == typeof({full}?)" : $"type == typeof({full})";
                using (w.If(typeCheck))
                {
                    if (unionCiCollisionWriteModels is not null && unionCiCollisionWriteModels.Contains(m))
                        w.WriteLine("if (Options.PropertyNameCaseInsensitive) { task = null; return false; }");
                    if (polyAttrConflicts is not null && polyAttrConflicts.TryGetValue(m, out var ppConf))
                        EmitPolyAttrConflictCheck(w, ppConf, "{ task = null; return false; }");
                    if (isPoly || isUnion || isStruct)
                    {
                        w.WriteLine($"if (value is not {full} __v) {{ task = null; return false; }}");
                    }
                    else
                    {
                        w.WriteLine($"var __v = value as {full};");
                        w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) {{ task = null; return false; }}");
                    }
                    using (w.If("!Options.WriteIndented && Options.DefaultBufferSize >= 4096"))
                    {
                        using (w.If("cancellationToken.IsCancellationRequested"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken);");
                            w.WriteReturn("true");
                        }
                        using (w.Try())
                        {
                            w.WriteLine("int __rem = 16384;");
                            string checkCall = isUnion
                                ? $"__IsSmallPipeUnion_{simple}({(isStruct ? "in __v" : "__v")}, ref __rem, 0)"
                                : (isPoly
                                    ? $"__IsSmallPipePoly_{simple}(__v, ref __rem, 0)"
                                    : $"__IsSmallPipePolyConcrete_{simple}({(isStruct ? "in __v" : "__v")}, ref __rem, 0)");
                            using (w.If($"{checkCall} && TrySerialize(type, value, destination)"))
                            {
                                w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                w.WriteReturn("true");
                            }
                        }
                        using (w.Catch("global::System.OperationCanceledException __oce"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(__oce.CancellationToken.IsCancellationRequested ? __oce.CancellationToken : (cancellationToken.IsCancellationRequested ? cancellationToken : new global::System.Threading.CancellationToken(true)));");
                            w.WriteReturn("true");
                        }
                        using (w.Catch("global::System.Exception __ex"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                            w.WriteReturn("true");
                        }
                    }
                    w.WriteLine("task = null;");
                    w.WriteReturn("false");
                }
            }

            w.WriteLine("task = null;");
            w.WriteReturn("false");
        }
    }

    private static IEnumerable<FastMember> EnumerateAllFastMembers(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        foreach (var a in GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
            yield return a;
        var tm = GetFastTextMember(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (tm is { } textMember)
        {
            yield return textMember;
            yield break;
        }
        foreach (var e in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
            yield return e;
    }

    private static bool CanEmitFlatSmallPipeCheck(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        HashSet<INamedTypeSymbol> visiting,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        if (IsAbstractOrInterface(m) || !visiting.Add(m))
            return false;
        try
        {
            foreach (var member in EnumerateAllFastMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (member.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                    continue;
                if (member.IsLeafConverter || member.IsChoice || member.HasComplexArrayRules)
                    return false;
                var t = UnwrapNullable(coreAssembly, member.Type);
                if (IsFlatBoundedScalar(coreAssembly, t, contextType) ||
                    t.SpecialType == SpecialType.System_String ||
                    IsPipeByteArrayType(coreAssembly, member.Type) ||
                    IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                {
                    continue;
                }

                if (t is INamedTypeSymbol rawNested && writeSet.Contains(NormalizeTupleNamedType(rawNested)) && !streamable.Contains(NormalizeTupleNamedType(rawNested)))
                {
                    if (!CanEmitFlatSmallPipeCheck(coreAssembly, module, NormalizeTupleNamedType(rawNested), writeSet, streamable, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType))
                        return false;
                    continue;
                }

                return false;
            }
            return true;
        }
        finally
        {
            visiting.Remove(m);
        }
    }

    private static bool IsPipeVariableLengthExtendedScalar(IAssemblySymbol coreAssembly, ITypeSymbol unwrappedType)
    {
        if (unwrappedType is not INamedTypeSymbol named) return false;
        var cache = CoreAssemblyCache.Get(coreAssembly);
        return cache.IsVariableLengthExtendedFastScalar(named) || cache.IsVariableLengthModernOrQNameScalar(named);
    }

    private static bool IsFlatBoundedScalar(IAssemblySymbol coreAssembly, ITypeSymbol t, INamedTypeSymbol? contextType = null)
    {
        switch (t.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                return true;
        }

        if (t is not INamedTypeSymbol named)
            return false;
        if (named.TypeKind == TypeKind.Enum)
            return IsSmallBoundedFastEnum(coreAssembly, named, contextType);
        var cache = CoreAssemblyCache.Get(coreAssembly);
        return (cache.IsExtendedFastScalar(named) && !cache.IsVariableLengthExtendedFastScalar(named)) ||
               cache.IsFixedBoundedModernBclScalar(named);
    }

    private static bool IsSmallBoundedFastEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType, INamedTypeSymbol? contextType = null) =>
        TryAnalyzeFastEnum(coreAssembly, enumType, out var plan, contextType) &&
        plan is not null &&
        !plan.HasOversizedUlongMember &&
        plan.MaxEscapedUtf8Bytes <= MaxSmallBoundedEnumUtf8Bytes;

    private static bool ContainsLargeFastEnum(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> visiting,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        if (!visiting.Add(model))
            return false;
        try
        {
            foreach (var member in EnumerateAllFastMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (member.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || member.IsLeafConverter)
                    continue;
                var leaves = new List<ITypeSymbol>(1);
                CollectNestedFastLeafTypes(coreAssembly, module, member.Type, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    var leaf = UnwrapNullable(coreAssembly, leaves[li]);
                    if (leaf is INamedTypeSymbol leafEnum && leafEnum.TypeKind == TypeKind.Enum &&
                        !IsSmallBoundedFastEnum(coreAssembly, leafEnum, contextType))
                    {
                        return true;
                    }
                    if (leaf is INamedTypeSymbol rawLeafModel && writeSet.Contains(NormalizeTupleNamedType(rawLeafModel)) &&
                        ContainsLargeFastEnum(coreAssembly, module, NormalizeTupleNamedType(rawLeafModel), writeSet, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType))
                    {
                        return true;
                    }
                }
            }
            return false;
        }
        finally
        {
            visiting.Remove(model);
        }
    }

    private static void EmitPipeVariableLengthGuard(SourceWriter w, IAssemblySymbol coreAssembly, ITypeSymbol memberType, string propAccess, int idx)
    {
        var t = UnwrapNullable(coreAssembly, memberType);
        if (t is not INamedTypeSymbol named)
            return;
        var cache = CoreAssemblyCache.Get(coreAssembly);
        string suffix = idx.ToString(CultureInfo.InvariantCulture);
        if (cache.IsUriType(named))
        {
            w.WriteLine($"if ({propAccess} is {{ }} __pu{suffix} && __pu{suffix}.OriginalString.Length > 4096) return false;");
        }
        else if (cache.IsXmlHexBinaryType(named))
        {
            if (IsNullableValueType(memberType))
                w.WriteLine($"if ({propAccess} is {{ }} __ph{suffix} && __ph{suffix}.Bytes.Length > 2048) return false;");
            else
                w.WriteLine($"if ({propAccess}.Bytes.Length > 2048) return false;");
        }
        else if (cache.IsMemoryByteType(named) || cache.IsReadOnlyMemoryByteType(named))
        {
            if (IsNullableValueType(memberType))
                w.WriteLine($"if ({propAccess} is {{ }} __pm{suffix} && __pm{suffix}.Length > 3072) return false;");
            else
                w.WriteLine($"if ({propAccess}.Length > 3072) return false;");
        }
        else if (cache.IsArraySegmentByteType(named))
        {
            if (IsNullableValueType(memberType))
                w.WriteLine($"if ({propAccess} is {{ }} __pas{suffix} && __pas{suffix}.Count > 3072) return false;");
            else
                w.WriteLine($"if ({propAccess}.Count > 3072) return false;");
        }
        else if (cache.IsBigIntegerType(named))
        {
            if (IsNullableValueType(memberType))
                w.WriteLine($"if ({propAccess} is {{ }} __pbi{suffix} && __pbi{suffix}.GetBitLength() > 12000) return false;");
            else
                w.WriteLine($"if ({propAccess}.GetBitLength() > 12000) return false;");
        }
        else if (cache.IsTimeZoneInfoType(named))
        {
            w.WriteLine($"if ({propAccess} is {{ }} __ptz{suffix} && __ptz{suffix}.Id.Length > 128) return false;");
        }
        else if (cache.IsCultureInfoType(named))
        {
            w.WriteLine($"if ({propAccess} is {{ }} __pci{suffix} && __pci{suffix}.Name.Length > 128) return false;");
        }
        else if (cache.IsQualifiedNameType(named))
        {
            w.WriteLine($"if ({propAccess} is {{ }} __pqn{suffix} && (__pqn{suffix}.Name.Length > 1024 || __pqn{suffix}.Namespace.Length > 2048)) return false;");
        }
    }

    private static bool HasFlatRuntimeCheck(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        HashSet<INamedTypeSymbol> visiting,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        if (IsAbstractOrInterface(m) || !visiting.Add(m))
            return false;
        try
        {
            foreach (var member in EnumerateAllFastMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (member.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || member.IsLeafConverter)
                    continue;

                var t = UnwrapNullable(coreAssembly, member.Type);
                if (IsPipeByteArrayType(coreAssembly, member.Type) ||
                    t.SpecialType == SpecialType.System_String ||
                    IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                    return true;
                if (t is INamedTypeSymbol rawNested && writeSet.Contains(NormalizeTupleNamedType(rawNested)) && !streamable.Contains(NormalizeTupleNamedType(rawNested)) &&
                    HasFlatRuntimeCheck(coreAssembly, module, NormalizeTupleNamedType(rawNested), writeSet, streamable, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            visiting.Remove(m);
        }
    }

    private static void EmitFlatSmallPipeHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var simple = FastMethodName(m);
        string paramPrefix = m.TypeKind == TypeKind.Struct ? "in " : "";
        using (w.Method($"private static bool __IsSmallPipeFlat_{simple}({paramPrefix}{full} o)"))
        {
            int propIdx = 0;
            foreach (var member in EnumerateAllFastMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (member.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || member.IsLeafConverter)
                    continue;

                var propAccess = FormatFastMemberAccess(m, member, "o");
                var t = UnwrapNullable(coreAssembly, member.Type);
                if (IsPipeByteArrayType(coreAssembly, member.Type))
                {
                    w.WriteLine($"if ({propAccess} is {{ Length: > 3072 }}) return false;");
                }
                else if (t.SpecialType == SpecialType.System_String)
                {
                    w.WriteLine($"if ({propAccess} is {{ Length: > 4096 }}) return false;");
                }
                else if (IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                {
                    EmitPipeVariableLengthGuard(w, coreAssembly, member.Type, propAccess, propIdx++);
                }
                else if (t is INamedTypeSymbol rawNested && writeSet.Contains(NormalizeTupleNamedType(rawNested)) && !streamable.Contains(NormalizeTupleNamedType(rawNested)) &&
                    HasFlatRuntimeCheck(coreAssembly, module, NormalizeTupleNamedType(rawNested), writeSet, streamable, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    var nested = NormalizeTupleNamedType(rawNested);
                    var nestedSimple = FastMethodName(nested);
                    string fv = "__fl" + (propIdx++).ToString(CultureInfo.InvariantCulture);
                    if (nested.IsValueType && IsNullableValueType(member.Type))
                        w.WriteLine($"{{ var {fv} = {propAccess}; if ({fv}.HasValue) {{ var {fv}v = {fv}.Value; if (!__IsSmallPipeFlat_{nestedSimple}(in {fv}v)) return false; }} }}");
                    else if (nested.IsValueType)
                        w.WriteLine($"{{ var {fv} = {propAccess}; if (!__IsSmallPipeFlat_{nestedSimple}(in {fv})) return false; }}");
                    else
                        w.WriteLine($"if ({propAccess} is not null && !__IsSmallPipeFlat_{nestedSimple}({propAccess})) return false;");
                }
            }
            w.WriteReturn("true");
        }
    }

    private static bool CanEmitSmallPipeCheck(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        if (GetTextMember(coreAssembly, m) is not null)
            return false;
        if (ContainsLargeFastEnum(coreAssembly, module, m, writeSet, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy, contextType))
            return false;
        foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
        {
            if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                continue;
            if (elem.IsLeafConverter || elem.IsChoice || elem.HasComplexArrayRules)
                return false;
            var t = UnwrapNullable(coreAssembly, elem.Type);
            if (t is INamedTypeSymbol rawNested && streamable.Contains(NormalizeTupleNamedType(rawNested)))
                return false;
            if (TryClassifyFastDictionary(coreAssembly, module, elem.Type, out _, out _))
                return false;
            if (TryClassifyFastCollection(coreAssembly, module, elem.Type, out var colKind, out var itemType))
            {
                if (colKind is not (FastCollectionKind.Array or FastCollectionKind.ExactList or FastCollectionKind.ImmutableArray or FastCollectionKind.ObjectModelCollection or FastCollectionKind.HashSet or FastCollectionKind.FrozenSet))
                    return false;
                var unwrappedItem = UnwrapNullable(coreAssembly, itemType);
                if (IsByteArray(unwrappedItem) || IsPipeVariableLengthExtendedScalar(coreAssembly, unwrappedItem))
                    return false;
            }
        }
        return true;
    }

    private static void EmitPipeModelHelpers(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        LeafConverterRegistry leafConverters,
        DictWritePlanTable dictWritePlans,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool canUsePropItem,
        bool canDictKeyPolicy,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var simple = FastMethodName(m);
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        bool modelHasNs = nsModels.Contains(m);
        var rootNsArg = !modelHasNs ? "" : (rootNs.Length == 0 ? ", null" : ", " + Literal(rootNs));
        var textMember = GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var attrMembers = GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var elemMembers = textMember is not null
            ? []
            : GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);

        bool isModelStruct = m.TypeKind == TypeKind.Struct;
        string syncParamPrefix = isModelStruct ? "in " : "";

        // 1. Small-payload synchronous fast path (avoids async state machine for tiny orders/DTOs).
        if (CanEmitSmallPipeCheck(coreAssembly, module, m, writeSet, streamable, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType))
        {
            using (w.Method($"private static bool __IsSmallPipe_{simple}({syncParamPrefix}{full} o)"))
            {
                int varIdx = 0;
                foreach (var attr in attrMembers)
                {
                    if (attr.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                        continue;
                    var attrAccess = FormatFastMemberAccess(m, attr, "o");
                    var at = UnwrapNullable(coreAssembly, attr.Type);
                    if (at.SpecialType == SpecialType.System_String)
                        w.WriteLine($"if ({attrAccess} is {{ Length: > 4096 }}) return false;");
                    else if (IsPipeVariableLengthExtendedScalar(coreAssembly, at))
                        EmitPipeVariableLengthGuard(w, coreAssembly, attr.Type, attrAccess, varIdx++);
                }
                foreach (var elem in elemMembers)
                {
                    if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                        continue;
                    var propAccess = FormatFastMemberAccess(m, elem, "o");
                    var t = UnwrapNullable(coreAssembly, elem.Type);
                    if (TryClassifyFastCollection(coreAssembly, module, elem.Type, out var colKind, out _))
                    {
                        if (colKind == FastCollectionKind.ImmutableArray)
                        {
                            string scVar = "__sc" + (varIdx++).ToString(CultureInfo.InvariantCulture);
                            if (IsNullableValueType(elem.Type))
                                w.WriteLine($"if ({propAccess} is {{ }} {scVar} && ({scVar}.IsDefault || {scVar}.Length > 32)) return false;");
                            else
                                w.WriteLine($"{{ var {scVar} = {propAccess}; if ({scVar}.IsDefault || {scVar}.Length > 32) return false; }}");
                        }
                        else
                        {
                            var lenExpr = colKind == FastCollectionKind.Array ? "Length" : "Count";
                            w.WriteLine($"if ({propAccess} is {{ {lenExpr}: > 32 }}) return false;");
                        }
                    }
                    else if (IsPipeByteArrayType(coreAssembly, elem.Type))
                    {
                        w.WriteLine($"if ({propAccess} is {{ Length: > 3072 }}) return false;");
                    }
                    else if (t.SpecialType == SpecialType.System_String)
                    {
                        w.WriteLine($"if ({propAccess} is {{ Length: > 4096 }}) return false;");
                    }
                    else if (IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                    {
                        EmitPipeVariableLengthGuard(w, coreAssembly, elem.Type, propAccess, varIdx++);
                    }
                }
                w.WriteReturn("true");
            }

            using (w.Method($"private void __WriteSmallPipe_{simple}(global::System.IO.Pipelines.PipeWriter writer, {syncParamPrefix}{full} __v, bool __ignoreNull, bool __ignoreDefault)"))
            {
                string vArg = isModelStruct ? "in __v" : "__v";
                bool canAbort = CanEmitFastUtf8BufferAbortAndDispose(coreAssembly);
                w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(512));");
                if (canAbort)
                    w.WriteLine("bool __committed = false;");
                using (w.Try())
                {
                    if (HasAttributeProperties(coreAssembly, m))
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                        w.WriteLine($"AppendAttributes{simple}(ref sb, {vArg}, __ignoreDefault);");
                        if (rootNsSuffix.Length != 0)
                            w.WriteLine($"sb.Write({Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals)});");
                        w.WriteLine("int __tagEnd = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{simple}(ref sb, {vArg}{(supportIndentation ? ", 0" : "")}{rootNsArg}, __ignoreNull, __ignoreDefault);");
                        w.WriteLine($"if (sb.Length > __tagEnd + 1) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __tagEnd; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                    else
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + rootNsSuffix + ">", supportsUtf8Literals)});");
                        w.WriteLine("int __bodyC = sb.Length;");
                        w.WriteLine($"Serialize{simple}(ref sb, {vArg}{(supportIndentation ? ", 0" : "")}{rootNsArg}, __ignoreNull, __ignoreDefault);");
                        w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                    w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                    if (canAbort)
                        w.WriteLine("__committed = true;");
                }
                using (w.Finally())
                {
                    w.WriteLine(FastUtf8BufferCommitFinallyExpr(coreAssembly));
                }
            }
        }

        // 2. Open-prefix helper (writes "<Tag ...attrs... xmlns=..." without '>' so empty bodies self-close cleanly).
        using (w.Method($"private void __WritePipeOpenPrefix_{simple}(global::System.IO.Pipelines.PipeWriter writer, {syncParamPrefix}{full} o, global::System.ReadOnlySpan<byte> openPrefix, global::System.ReadOnlySpan<byte> nsDecl, bool ignoreDefault)"))
        {
            string oArg = isModelStruct ? "in o" : "o";
            bool canAbort = CanEmitFastUtf8BufferAbortAndDispose(coreAssembly);
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(256));");
            if (canAbort)
                w.WriteLine("bool __committed = false;");
            using (w.Try())
            {
                w.WriteLine("sb.Write(openPrefix);");
                if (HasAttributeProperties(coreAssembly, m))
                    w.WriteLine($"AppendAttributes{simple}(ref sb, {oArg}, ignoreDefault);");
                w.WriteLine("if (!nsDecl.IsEmpty) sb.Write(nsDecl);");
                w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                if (canAbort)
                    w.WriteLine("__committed = true;");
            }
            using (w.Finally())
            {
                w.WriteLine(FastUtf8BufferCommitFinallyExpr(coreAssembly));
            }
        }

        // 3. Partition element members into non-streaming slices and streaming members (collections, byte[], ArraySegment<byte>, BigInteger, nested streamable).
        var segments = new List<(bool IsStreaming, int StartIdx, int EndIdx)>();
        int cursor = 0;
        while (cursor < elemMembers.Length)
        {
            var elem = elemMembers[cursor];
            var t = UnwrapNullable(coreAssembly, elem.Type);
            bool isStreamProp = elem.WriteIgnoreMode != GenIgnoreWriteMode.AlwaysOmit && !elem.IsLeafConverter &&
                (IsPipeStreamableCollection(coreAssembly, module, elem.Type) ||
                 IsPipeStreamableDictionary(coreAssembly, module, elem.Type) ||
                 IsPipeByteArrayType(coreAssembly, elem.Type) ||
                 IsPipeArraySegmentByteType(coreAssembly, elem.Type) ||
                 IsPipeBigIntegerType(coreAssembly, elem.Type) ||
                 (t is INamedTypeSymbol rawNested && streamable.Contains(NormalizeTupleNamedType(rawNested))));
            if (isStreamProp)
            {
                segments.Add((true, cursor, cursor));
                cursor++;
            }
            else
            {
                int start = cursor;
                cursor++;
                while (cursor < elemMembers.Length)
                {
                    var ne = elemMembers[cursor];
                    var nt = UnwrapNullable(coreAssembly, ne.Type);
                    bool nextIsStream = ne.WriteIgnoreMode != GenIgnoreWriteMode.AlwaysOmit && !ne.IsLeafConverter &&
                        (IsPipeStreamableCollection(coreAssembly, module, ne.Type) ||
                         IsPipeStreamableDictionary(coreAssembly, module, ne.Type) ||
                         IsPipeByteArrayType(coreAssembly, ne.Type) ||
                         IsPipeArraySegmentByteType(coreAssembly, ne.Type) ||
                         IsPipeBigIntegerType(coreAssembly, ne.Type) ||
                         (nt is INamedTypeSymbol rawNn && streamable.Contains(NormalizeTupleNamedType(rawNn))));
                    if (nextIsStream) break;
                    cursor++;
                }
                segments.Add((false, start, cursor - 1));
            }
        }

        // Emit synchronous slice helpers for non-streaming element runs, and batch helpers for collection/dictionary members.
        for (int segIdx = 0; segIdx < segments.Count; segIdx++)
        {
            var (IsStreaming, StartIdx, EndIdx) = segments[segIdx];
            if (!IsStreaming)
            {
                EmitPipeNonStreamingSliceHelper(w, coreAssembly, module, m, writeModels, nsModels, qNameScopeModels, leafConverters, dictWritePlans, elemMembers, StartIdx, EndIdx, segIdx, supportIndentation, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
            }
            else
            {
                var elem = elemMembers[StartIdx];
                if (IsPipeStreamableCollection(coreAssembly, module, elem.Type))
                {
                    EmitPipeCollectionBatchHelper(w, coreAssembly, module, m, elem, StartIdx, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                }
                else if (IsPipeStreamableDictionary(coreAssembly, module, elem.Type) &&
                         dictWritePlans.TryGet(elem.Type, inQNameScope: false, out var dictPlan) && dictPlan is not null)
                {
                    EmitPipeDictionaryBatchHelper(w, coreAssembly, module, m, elem, StartIdx, dictPlan, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, canDictKeyPolicy, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                }
            }
        }

        // 4. Body async streaming method (shared by root and nested streamable occurrences).
        // Return codes: 0 = empty (self-close), 1 = opened (close tag), 2 = pipe completed early (abort).
        string depthParam = supportIndentation ? ", int depth" : "";
        string nsParam = modelHasNs ? ", string? parentNs" : "";

        using (w.Method($"private async global::System.Threading.Tasks.ValueTask<int> __SerializePipeBody_{simple}(global::System.IO.Pipelines.PipeWriter writer, {full} o{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold, global::System.Threading.CancellationToken ct)"))
        {
            if (textMember is { } tm)
            {
                var propAccess = FormatFastMemberAccess(m, tm, "o");
                if (IsPipeArraySegmentByteType(coreAssembly, tm.Type))
                {
                    w.WriteLine($"var __tx = {propAccess};");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                    using (w.If("__tx.Count > 0"))
                    {
                        using (w.If("await __WritePipeLargeSegmentBase64Async(writer, __tx, flushThreshold, ct).ConfigureAwait(false)"))
                        {
                            w.WriteReturn("2");
                        }
                    }
                    w.WriteReturn("1");
                }
                else if (IsPipeBigIntegerType(coreAssembly, tm.Type))
                {
                    w.WriteLine($"var __tx = {propAccess};");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                    using (w.If("await __WritePipeLargeBigIntAsync(writer, __tx, flushThreshold, ct).ConfigureAwait(false)"))
                    {
                        w.WriteReturn("2");
                    }
                    w.WriteReturn("1");
                }
                else
                {
                    // Root/element with [XmlText] byte[]
                    var memberName = tm.XmlName;
                    w.WriteLine($"var __tx = {propAccess};");
                    using (w.If("__tx is null"))
                    {
                        if (!tm.IsGetNullable)
                            w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{memberName}' does not allow a null getter result.")});");
                        w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(memberName)});");
                    }
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                    using (w.If("__tx.Length > 0"))
                    {
                        using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.WriteLargeBase64StreamingAsync(writer, __tx, flushThreshold, ct).ConfigureAwait(false)"))
                        {
                            w.WriteReturn("2");
                        }
                    }
                    w.WriteReturn("1");
                }
            }
            else
            {
                w.WriteLine("bool __opened = false;");
                for (int segIdx = 0; segIdx < segments.Count; segIdx++)
                {
                    var (IsStreaming, StartIdx, _) = segments[segIdx];
                    if (!IsStreaming)
                    {
                        string oArg = isModelStruct ? "in o" : "o";
                        w.WriteLine($"__WritePipeSlice_{simple}_{segIdx.ToString(CultureInfo.InvariantCulture)}(writer, {oArg}, ref __opened{(supportIndentation ? ", depth" : "")}{(modelHasNs ? ", parentNs" : "")}, ignoreNull, ignoreDefault);");
                        continue;
                    }

                    var elem = elemMembers[StartIdx];
                    var t = UnwrapNullable(coreAssembly, elem.Type);
                    if (IsPipeStreamableCollection(coreAssembly, module, elem.Type))
                    {
                        EmitPipeCollectionPropertyAsyncCalls(w, coreAssembly, module, m, elem, StartIdx, nsModels, supportIndentation, supportsUtf8Literals);
                    }
                    else if (IsPipeStreamableDictionary(coreAssembly, module, elem.Type))
                    {
                        EmitPipeDictionaryPropertyAsyncCalls(w, coreAssembly, module, m, elem, StartIdx, nsModels, supportIndentation, supportsUtf8Literals, canDictKeyPolicy);
                    }
                    else if (IsPipeByteArrayType(coreAssembly, elem.Type))
                    {
                        EmitPipeByteArrayPropertyAsyncCalls(w, m, elem, StartIdx, nsModels, supportIndentation, supportsUtf8Literals);
                    }
                    else if (IsPipeArraySegmentByteType(coreAssembly, elem.Type))
                    {
                        EmitPipeArraySegmentBytePropertyAsyncCalls(w, coreAssembly, m, elem, StartIdx, nsModels, supportIndentation, supportsUtf8Literals);
                    }
                    else if (IsPipeBigIntegerType(coreAssembly, elem.Type))
                    {
                        EmitPipeBigIntegerPropertyAsyncCalls(w, coreAssembly, m, elem, StartIdx, nsModels, supportIndentation, supportsUtf8Literals);
                    }
                    else if (t is INamedTypeSymbol rawNested && streamable.Contains(NormalizeTupleNamedType(rawNested)))
                    {
                        EmitPipeNestedStreamablePropertyAsyncCalls(w, coreAssembly, m, elem, NormalizeTupleNamedType(rawNested), StartIdx, nsModels, supportIndentation, supportsUtf8Literals);
                    }
                }

                w.WriteReturn("__opened ? 1 : 0");
            }
        }

        // 5. Root async entry method.
        using (w.Method($"private async global::System.Threading.Tasks.Task __SerializePipeRoot_{simple}(global::System.IO.Pipelines.PipeWriter writer, {full} o, bool ignoreNull, bool ignoreDefault, global::System.Threading.CancellationToken ct)"))
        {
            string oArg = isModelStruct ? "in o" : "o";
            w.WriteLine("int __flush = Options.DefaultBufferSize;");
            w.WriteLine($"__WritePipeOpenPrefix_{simple}(writer, {oArg}, {Utf8BytesExpr("<" + rootName, supportsUtf8Literals)}, {Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals)}, ignoreDefault);");
            w.WriteLine($"int __state = await __SerializePipeBody_{simple}(writer, o{(supportIndentation ? ", 0" : "")}{rootNsArg}, ignoreNull, ignoreDefault, __flush, ct).ConfigureAwait(false);");
            w.WriteLine("if (__state == 2) return;");
            w.WriteLine("ct.ThrowIfCancellationRequested();");
            using (w.If("__state == 1"))
            {
                if (supportIndentation && textMember is null)
                {
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, 0);");
                }
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
            }
            using (w.Else())
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            w.WriteLine("await global::CoreXml.Internal.PipeStreamingHelper.FlushFinalAsync(writer, ct).ConfigureAwait(false);");
        }
    }

    private static void EmitPipeNonStreamingSliceHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        LeafConverterRegistry leafConverters,
        DictWritePlanTable dictWritePlans,
        FastMember[] elemMembers,
        int startIdx,
        int endIdx,
        int segIdx,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool canUsePropItem,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var simple = FastMethodName(m);
        bool modelHasNs = nsModels.Contains(m);
        string depthParam = supportIndentation ? ", int depth" : "";
        string nsParam = modelHasNs ? ", string? parentNs" : "";
        string paramPrefix = m.TypeKind == TypeKind.Struct ? "in " : "";

        using (w.Method($"private void __WritePipeSlice_{simple}_{segIdx.ToString(CultureInfo.InvariantCulture)}(global::System.IO.Pipelines.PipeWriter writer, {paramPrefix}{full} o, ref bool opened{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault)"))
        {
            bool canAbort = CanEmitFastUtf8BufferAbortAndDispose(coreAssembly);
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(512));");
            if (canAbort)
                w.WriteLine("bool __committed = false;");
            using (w.Try())
            {
                w.WriteLine("int __start = 0;");
                using (w.If("!opened"))
                {
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteLine("__start = 1;");
                }
                if (supportIndentation)
                {
                    w.WriteLine("bool __wrote = false;");
                }
                int pipeModelIdx = writeModels.IndexOf(m);
                for (int i = startIdx; i <= endIdx; i++)
                {
                    EmitWriteProperty(w, coreAssembly, module, elemMembers[i], writeModels, nsModels, qNameScopeModels, leafConverters, dictWritePlans, m, pipeModelIdx, i, supportIndentation, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                }
                if (supportIndentation)
                {
                    w.WriteLine("_ = __wrote;");
                }
                using (w.If("sb.Length > __start"))
                {
                    w.WriteLine("opened = true;");
                    w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                    if (canAbort)
                        w.WriteLine("__committed = true;");
                }
            }
            using (w.Finally())
            {
                w.WriteLine(FastUtf8BufferCommitFinallyExpr(coreAssembly));
            }
        }
    }

    private static void EmitPipeCollectionBatchHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool canUsePropItem,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        var simple = FastMethodName(m);
        var t = UnwrapNullable(coreAssembly, member.Type);
        TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out var itemType);
        bool isIndexable = colKind is FastCollectionKind.Array or FastCollectionKind.ExactList or FastCollectionKind.ImmutableArray;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var colFull = FormatTypeNoTupleNames(t.WithNullableAnnotation(NullableAnnotation.NotAnnotated), includeNullable: true);
        var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
        bool isUnwrapped = member.IsUnwrapped;
        bool modelHasNs = nsModels.Contains(m);
        bool variesByOption = !isUnwrapped && canUsePropItem &&
            ((member.ArrayItemElementName is null && !string.Equals(member.XmlName, "Item", StringComparison.Ordinal)) ||
             (member.ArrayItemNamespace is null && member.Namespace.Length != 0));

        string depthParam = supportIndentation ? ", int depth" : "";
        string nsParam = isUnwrapped && modelHasNs ? ", string? parentNs" : "";

        string propIdxText = propIdx.ToString(CultureInfo.InvariantCulture);
        string sig = isIndexable
            ? $"private int __WritePipeBatch_{simple}_{propIdxText}(global::System.IO.Pipelines.PipeWriter writer, {colFull} col, int idx, int count{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold)"
            : $"private bool __WritePipeBatch_{simple}_{propIdxText}(global::System.IO.Pipelines.PipeWriter writer, global::System.Collections.Generic.IEnumerator<{itemFull}> en{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold)";

        bool canAbort = CanEmitFastUtf8BufferAbortAndDispose(coreAssembly);
        var memberCopy = member;
        void EmitBatchLoop(bool usePropNameAsItem)
        {
            if (isIndexable)
            {
                using (w.For("; idx < count; idx++"))
                {
                    w.WriteLine("var __it = col[idx];");
                    EmitPipeSingleCollectionItemBody(w, coreAssembly, module, m, memberCopy, itemType, itemNamed, isUnwrapped, usePropNameAsItem, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                    using (w.If("sb.Length >= flushThreshold"))
                    {
                        w.WriteLine("idx++;");
                        w.WriteLine("break;");
                    }
                }
                w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                if (canAbort)
                    w.WriteLine("__committed = true;");
                w.WriteReturn("idx");
            }
            else
            {
                w.WriteLine("bool __hasMore = true;");
                using (w.While("__hasMore"))
                {
                    w.WriteLine("var __it = en.Current;");
                    EmitPipeSingleCollectionItemBody(w, coreAssembly, module, m, memberCopy, itemType, itemNamed, isUnwrapped, usePropNameAsItem, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                    w.WriteLine("__hasMore = en.MoveNext();");
                    using (w.If("sb.Length >= flushThreshold"))
                    {
                        w.WriteLine("break;");
                    }
                }
                w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                if (canAbort)
                    w.WriteLine("__committed = true;");
                w.WriteReturn("__hasMore");
            }
        }

        using (w.Method(sig))
        {
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(flushThreshold));");
            if (canAbort)
                w.WriteLine("bool __committed = false;");
            using (w.Try())
            {
                if (variesByOption)
                {
                    using (w.If("Options.UseCollectionPropertyNameAsItemName"))
                    {
                        EmitBatchLoop(usePropNameAsItem: true);
                    }
                    using (w.Else())
                    {
                        EmitBatchLoop(usePropNameAsItem: false);
                    }
                }
                else
                {
                    EmitBatchLoop(usePropNameAsItem: false);
                }
            }
            using (w.Finally())
            {
                w.WriteLine(FastUtf8BufferCommitFinallyExpr(coreAssembly));
            }
        }
    }

    private static void EmitPipeSingleCollectionItemBody(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        in FastMember member,
        ITypeSymbol itemType,
        ITypeSymbol itemNamed,
        bool isUnwrapped,
        bool usePropNameAsItem,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        bool modelHasNs = nsModels.Contains(model);
        string itemDepthDeltaText = isUnwrapped ? "1" : "2";
        if (supportIndentation)
        {
            w.WriteLine($"if (Options.WriteIndented) AppendLayout(ref sb, depth + {itemDepthDeltaText});");
        }

        string itemName;
        string? itemNsOrNull;
        bool dynamicNs;
        bool emitStaticNsAttr;
        string nsAttrLiteral;

        if (isUnwrapped)
        {
            itemName = member.XmlName;
            itemNsOrNull = member.NamespaceOrNull;
            dynamicNs = modelHasNs;
            emitStaticNsAttr = false;
            nsAttrLiteral = dynamicNs ? " xmlns=\"" + (itemNsOrNull is null ? "" : EscapeXmlAttribute(itemNsOrNull)) + "\"" : "";
        }
        else
        {
            var propNs = member.Namespace;
            itemName = member.ArrayItemElementName ?? (usePropNameAsItem ? member.XmlName : "Item");
            var itemNsValue = member.ArrayItemNamespace ?? (usePropNameAsItem ? member.Namespace : "");
            itemNsOrNull = itemNsValue.Length == 0 ? null : itemNsValue;
            dynamicNs = false;
            emitStaticNsAttr = !string.Equals(itemNsValue, propNs, StringComparison.Ordinal);
            nsAttrLiteral = emitStaticNsAttr ? " xmlns=\"" + EscapeXmlAttribute(itemNsValue) + "\"" : "";
        }

        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true, contextType)))
        {
            EmitWriteScalarCollectionItem(w, coreAssembly, itemType, itemNamed, itemName, nsAttrLiteral, itemNsOrNull, dynamicNs, supportsUtf8Literals, contextType);
        }
        else if (itemNamed is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
        {
            var nn = NormalizeTupleNamedType(rawNn);
            bool itemIsStruct = nn.TypeKind == TypeKind.Struct;
            bool itemIsNullableVal = IsNullableValueType(itemType);
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            bool itemHasQNameAttrs = HasQNameAttribute(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemHasQNameText = HasQNameTextMember(coreAssembly, module, nn, contextPreserveInitOnly, contextPropertyNamingPolicy);
            bool itemInQNameScope = qNameScopeModels.Contains(nn);

            void EmitItemBody(string itemVar)
            {
                string argPrefix = itemIsStruct ? "in " : "";
                if (!itemIsStruct)
                {
                    var nnFull = ModelSymbolCache.Get(nn).FullyQualifiedName;
                    w.WriteLine($"global::System.Object? __idI = {itemVar};");
                    w.WriteLine($"if (__idI is not null && __idI.GetType() != typeof({nnFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                }
                if (itemInQNameScope)
                {
                    w.WriteLine("var __qIScope = new __QNameScope(Options.XmlEdition);");
                    if (itemHasQNameAttrs || itemHasQNameText)
                        w.WriteLine("int __qISyn = 0;");
                }
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)});");
                if (HasAttributeProperties(coreAssembly, nn))
                {
                    if (itemHasQNameAttrs)
                        w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {argPrefix}{itemVar}, {Literal(itemNsOrNull ?? "")}, ignoreDefault, ref __qIScope, ref __qISyn);");
                    else
                        w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, {argPrefix}{itemVar}, ignoreDefault);");
                }
                if (itemHasQNameText)
                {
                    string nsDeclSpan = dynamicNs
                        ? $"({NamespaceCondition(itemNsOrNull)} ? {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)} : global::System.ReadOnlySpan<byte>.Empty)"
                        : (emitStaticNsAttr ? Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals) : "global::System.ReadOnlySpan<byte>.Empty");
                    w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {argPrefix}{itemVar}, {nsDeclSpan}, {Literal(itemNsOrNull ?? "")}, ref __qIScope, ref __qISyn);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                }
                else
                {
                    if (dynamicNs)
                        w.WriteLine($"if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                    else if (emitStaticNsAttr)
                        w.WriteLine($"sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                    if (!itemHasText)
                        w.WriteLine("int __tei = sb.Length;");
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    var childDepthArg = supportIndentation ? $", depth + {itemDepthDeltaText}" : "";
                    var childNsArg = nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "";
                    var childQScopeArg = itemInQNameScope ? ", ref __qIScope" : "";
                    w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, {argPrefix}{itemVar}{childDepthArg}{childNsArg}, ignoreNull, ignoreDefault{childQScopeArg});");
                    if (itemHasText)
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine($"if (sb.Length > __tei + 1) sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                }
            }

            if (itemIsStruct && !itemIsNullableVal)
            {
                EmitItemBody("__it");
            }
            else if (itemIsStruct)
            {
                using (w.If("!__it.HasValue"))
                {
                    if (dynamicNs)
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    else
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttrLiteral + " />", supportsUtf8Literals)});");
                }
                using (w.Else())
                {
                    w.WriteLine("var __itv = __it.Value;");
                    EmitItemBody("__itv");
                }
            }
            else
            {
                using (w.If("__it is null"))
                {
                    if (dynamicNs)
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    else
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttrLiteral + " />", supportsUtf8Literals)});");
                }
                using (w.Else())
                {
                    EmitItemBody("__it");
                }
            }
        }
    }

    private static void EmitPipeNilElement(SourceWriter w, in FastMember member, string nsAttrLiteral,
        bool modelHasNs, bool supportIndentation, bool supportsUtf8Literals)
    {
        string? cond = ElementNullWriteCondition(member);
        if (cond is null) return;
        string xmlName = member.XmlName;
        string? childNs = member.NamespaceOrNull;
        using (w.ConditionalBlock(cond.Length > 0, $"if ({cond})"))
        {
            if (!member.IsGetNullable)
                w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{xmlName}' does not allow a null getter result.")});");
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
            }
        }
    }

    private static void EmitPipeUnwrappedNullCheck(SourceWriter w, in FastMember member)
    {
        string? cond = ElementNullWriteCondition(member);
        if (cond is not null && !member.IsGetNullable)
        {
            if (cond.Length > 0)
                w.WriteLine($"if (({cond}) && Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
            else
                w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{member.XmlName}' does not allow a null getter result.")});");
        }
        if (member.IsRequired)
        {
            w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(member.XmlName)});");
        }
    }

    private static void EmitPipeCollectionPropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        var simple = FastMethodName(m);
        var propAccess = FormatFastMemberAccess(m, member, "o");
        var xmlName = member.XmlName;
        var childNs = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(m);
        bool isUnwrapped = member.IsUnwrapped;
        TryClassifyFastCollection(coreAssembly, module, member.Type, out var colKind, out var itemType);
        bool isImm = colKind == FastCollectionKind.ImmutableArray;
        bool isNullableImm = isImm && IsNullableValueType(member.Type);
        bool isIndexable = colKind is FastCollectionKind.Array or FastCollectionKind.ExactList or FastCollectionKind.ImmutableArray;
        var itemFull = FormatTypeNoTupleNames(itemType, includeNullable: true);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";

        string propIdxText = propIdx.ToString(CultureInfo.InvariantCulture);
        string colVar = "__col" + propIdxText;
        string depthArg = supportIndentation ? ", depth" : "";
        string nsArg = isUnwrapped && modelHasNs ? ", parentNs" : "";

        void EmitIndexableBody(string sourceVar)
        {
            string lenProp = colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray ? "Length" : "Count";
            string countVar = "__cnt" + propIdxText;
            w.WriteLine($"int {countVar} = {sourceVar}.{lenProp};");
            using (w.If($"{countVar} == 0"))
            {
                if (!isUnwrapped)
                {
                    EmitPipeEnsureOpened(w, supportsUtf8Literals);
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                    if (modelHasNs)
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                        w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
                    }
                }
            }
            using (w.Else())
            {
                EmitPipeEnsureOpened(w, supportsUtf8Literals);
                if (!isUnwrapped)
                {
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                    if (modelHasNs)
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                        w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
                    }
                }

                string idxVar = "__idx" + propIdxText;
                w.WriteLine($"int {idxVar} = 0;");
                using (w.While($"{idxVar} < {countVar}"))
                {
                    w.WriteLine("ct.ThrowIfCancellationRequested();");
                    w.WriteLine($"{idxVar} = __WritePipeBatch_{simple}_{propIdxText}(writer, {sourceVar}, {idxVar}, {countVar}{depthArg}{nsArg}, ignoreNull, ignoreDefault, flushThreshold);");
                    using (w.If($"{idxVar} < {countVar}"))
                    {
                        using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                        {
                            w.WriteReturn("2");
                        }
                    }
                }

                if (!isUnwrapped)
                {
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                }
            }
        }

        if (isImm && !isNullableImm)
        {
            w.WriteLine($"var {colVar} = {propAccess};");
            w.WriteLine($"if ({colVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            EmitIndexableBody(colVar);
            return;
        }

        if (isNullableImm)
        {
            string rawVar = colVar + "Raw";
            w.WriteLine($"var {rawVar} = {propAccess};");
            using (w.If($"!{rawVar}.HasValue"))
            {
                if (isUnwrapped)
                    EmitPipeUnwrappedNullCheck(w, member);
                else
                    EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
            }
            using (w.Else())
            {
                w.WriteLine($"var {colVar} = {rawVar}.Value;");
                w.WriteLine($"if ({colVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                EmitIndexableBody(colVar);
            }
            return;
        }

        w.WriteLine($"var {colVar} = {propAccess};");
        using (w.If($"{colVar} is null"))
        {
            if (isUnwrapped)
                EmitPipeUnwrappedNullCheck(w, member);
            else
                EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
        }
        using (w.Else())
        {
            if (isIndexable)
            {
                EmitIndexableBody(colVar);
            }
            else
            {
                string enVar = "__en" + propIdxText;
                w.WriteLine($"using global::System.Collections.Generic.IEnumerator<{itemFull}> {enVar} = {colVar}.GetEnumerator();");
                using (w.If($"!{enVar}.MoveNext()"))
                {
                    if (!isUnwrapped)
                    {
                        EmitPipeEnsureOpened(w, supportsUtf8Literals);
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                        if (modelHasNs)
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                            w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
                        }
                        else
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
                        }
                    }
                }
                using (w.Else())
                {
                    EmitPipeEnsureOpened(w, supportsUtf8Literals);
                    if (!isUnwrapped)
                    {
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                        if (modelHasNs)
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                            w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                        }
                        else
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
                        }
                    }

                    string moreVar = "__more" + propIdxText;
                    w.WriteLine($"bool {moreVar} = true;");
                    using (w.While(moreVar))
                    {
                        w.WriteLine("ct.ThrowIfCancellationRequested();");
                        w.WriteLine($"{moreVar} = __WritePipeBatch_{simple}_{propIdxText}(writer, {enVar}{depthArg}{nsArg}, ignoreNull, ignoreDefault, flushThreshold);");
                        using (w.If(moreVar))
                        {
                            using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                            {
                                w.WriteReturn("2");
                            }
                        }
                    }

                    if (!isUnwrapped)
                    {
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    }
                }
            }
        }
    }

    private static void EmitPipeDictionaryBatchHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        DictWritePlan plan,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        HashSet<INamedTypeSymbol> qNameScopeModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool canDictKeyPolicy,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType)
    {
        var simple = FastMethodName(m);
        string propIdxText = propIdx.ToString(CultureInfo.InvariantCulture);
        string valFull = FormatTypeNoTupleNames(plan.ValueType, includeNullable: true);
        bool entryNeedsEmptyNs = member.Namespace.Length != 0;
        bool isInterfaceDict = plan.Kind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface;
        string depthParam = supportIndentation ? ", int dictDepth" : "";
        string nonGenParam = isInterfaceDict ? ", bool __isNonGenDict" : "";
        string seenKeysParam = canDictKeyPolicy ? ", ref global::System.Collections.Generic.HashSet<string>? __seenKeys" : "";
        string sig = $"private bool __WritePipeDictBatch_{simple}_{propIdxText}(global::System.IO.Pipelines.PipeWriter writer, global::System.Collections.Generic.IEnumerator<global::System.Collections.Generic.KeyValuePair<string, {valFull}>> en{depthParam}{nonGenParam}{seenKeysParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold)";

        using (w.Method(sig))
        {
            bool canAbort = CanEmitFastUtf8BufferAbortAndDispose(coreAssembly);
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(flushThreshold));");
            if (canAbort)
                w.WriteLine("bool __committed = false;");
            using (w.Try())
            {
                if (canDictKeyPolicy)
                    w.WriteLine("var __kp = Options.DictionaryKeyPolicy;");
                w.WriteLine("bool __hasMore = true;");
                using (w.While("__hasMore"))
                {
                    w.WriteLine("var __kv = en.Current;");
                    w.WriteLine("string __k = __kv.Key;");
                    if (canDictKeyPolicy)
                    {
                        if (isInterfaceDict)
                        {
                            w.WriteLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                            w.WriteLine("else if (__k is null) { if (__isNonGenDict) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                        }
                        else
                        {
                            w.WriteLine("if (__kp is not null) __k = __TransformDictKey(__k, __kp, ref __seenKeys);");
                        }
                    }
                    else if (isInterfaceDict)
                    {
                        w.WriteLine("if (__k is null) { if (__isNonGenDict) __k = string.Empty; else global::System.ArgumentNullException.ThrowIfNull(__k, \"key\"); }");
                    }
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 1);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<Entry key=\"", supportsUtf8Literals)});");
                    w.WriteLine("if (__k.Length != 0) AppendEscapedAttr(ref sb, __k);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr(entryNeedsEmptyNs ? "\" xmlns=\"\">" : "\">", supportsUtf8Literals)});");
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2);");
                    w.WriteLine("var __dv = __kv.Value;");

                    if (plan.InnerDictPlan is { } innerDict)
                    {
                        w.WriteLine($"if (__dv is null) sb.Write({Utf8BytesExpr("<Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
                        using (w.Else())
                        {
                            w.WriteLine($"sb.Write({Utf8BytesExpr("<Value", supportsUtf8Literals)});");
                            w.WriteLine("int __teV = sb.Length;");
                            w.WriteLine("sb.WriteByte((byte)'>');");
                            w.WriteLine($"__WriteDict_{innerDict.Id.ToString(CultureInfo.InvariantCulture)}(ref sb, __dv{(supportIndentation ? ", dictDepth + 2" : "")}, false, ignoreNull, ignoreDefault);");
                            if (supportIndentation)
                                w.WriteLine($"if (sb.Length > __teV + 1) {{ if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 2); sb.Write({Utf8BytesExpr("</Value>", supportsUtf8Literals)}); }}");
                            else
                                w.WriteLine($"if (sb.Length > __teV + 1) sb.Write({Utf8BytesExpr("</Value>", supportsUtf8Literals)});");
                            w.WriteLine($"else {{ sb.Length = __teV; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                        }
                    }
                    else if (TryClassifyFastCollection(coreAssembly, module, plan.ValueType, out var colKind, out var colItem))
                    {
                        DictWritePlanTable.EmitWriteDictNestedCollectionValue(w, plan.ValueType, colKind, colItem, coreAssembly, module, writeModels, nsModels, qNameScopeModels, callerInQNameScope: false, supportIndentation, callerHasDepth: supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                    }
                    else
                    {
                        var valUnwrapped = UnwrapNullable(coreAssembly, plan.ValueType);
                        if (IsByteArray(valUnwrapped) || (valUnwrapped is INamedTypeSymbol ns && IsWriteSupportedScalarOrEnum(coreAssembly, ns, extendedWriteScalars: true, contextType)))
                        {
                            w.WriteLine("var __it = __dv;");
                            EmitWriteScalarCollectionItem(w, coreAssembly, plan.ValueType, valUnwrapped, "Value", "", itemNsOrNull: null, dynamicNs: false, supportsUtf8Literals, contextType, inQNameScope: false);
                        }
                        else if (valUnwrapped is INamedTypeSymbol rawNn && IsFastEligibleModelKind(coreAssembly, module, NormalizeTupleNamedType(rawNn)) && writeModels.Contains(NormalizeTupleNamedType(rawNn)))
                        {
                            DictWritePlanTable.EmitWriteDictModelValue(w, NormalizeTupleNamedType(rawNn), IsNullableValueType(plan.ValueType), coreAssembly, module, nsModels, qNameScopeModels, callerInQNameScope: false, supportIndentation, callerHasDepth: supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, "Value", "dictDepth + 2", "__dv");
                        }
                    }

                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) AppendLayout(ref sb, dictDepth + 1);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</Entry>", supportsUtf8Literals)});");
                    w.WriteLine("__hasMore = en.MoveNext();");
                    using (w.If("sb.Length >= flushThreshold"))
                    {
                        w.WriteLine("break;");
                    }
                }
                w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                if (canAbort)
                    w.WriteLine("__committed = true;");
                w.WriteReturn("__hasMore");
            }
            using (w.Finally())
            {
                w.WriteLine(FastUtf8BufferCommitFinallyExpr(coreAssembly));
            }
        }
    }

    private static void EmitPipeDictionaryPropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool canDictKeyPolicy)
    {
        var simple = FastMethodName(m);
        var propAccess = FormatFastMemberAccess(m, member, "o");
        var xmlName = member.XmlName;
        var childNs = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(m);
        TryClassifyFastDictionary(coreAssembly, module, member.Type, out var dictKind, out var valType);
        bool isInterfaceDict = dictKind is FastDictionaryKind.DictionaryInterface or FastDictionaryKind.ReadOnlyDictionaryInterface;
        string valFull = FormatTypeNoTupleNames(valType, includeNullable: true);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";

        string propIdxText = propIdx.ToString(CultureInfo.InvariantCulture);
        string dictVar = "__dict" + propIdxText;
        string enVar = "__den" + propIdxText;
        string moreVar = "__dmore" + propIdxText;
        string seenVar = "__dseen" + propIdxText;
        string depthArg = supportIndentation ? ", depth + 1" : "";
        string nonGenArg = isInterfaceDict ? $", {dictVar} is global::System.Collections.IDictionary" : "";
        string seenArg = canDictKeyPolicy ? $", ref {seenVar}" : "";

        w.WriteLine($"var {dictVar} = {propAccess};");
        using (w.If($"{dictVar} is null"))
        {
            EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
        }
        using (w.Else())
        {
            w.WriteLine($"using global::System.Collections.Generic.IEnumerator<global::System.Collections.Generic.KeyValuePair<string, {valFull}>> {enVar} = {dictVar}.GetEnumerator();");
            using (w.If($"!{enVar}.MoveNext()"))
            {
                EmitPipeEnsureOpened(w, supportsUtf8Literals);
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                if (modelHasNs)
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                    w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
                }
            }
            using (w.Else())
            {
                EmitPipeEnsureOpened(w, supportsUtf8Literals);
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                if (modelHasNs)
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                    w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
                }

                if (canDictKeyPolicy)
                    w.WriteLine($"global::System.Collections.Generic.HashSet<string>? {seenVar} = null;");
                w.WriteLine($"bool {moreVar} = true;");
                using (w.While(moreVar))
                {
                    w.WriteLine("ct.ThrowIfCancellationRequested();");
                    w.WriteLine($"{moreVar} = __WritePipeDictBatch_{simple}_{propIdxText}(writer, {enVar}{depthArg}{nonGenArg}{seenArg}, ignoreNull, ignoreDefault, flushThreshold);");
                    using (w.If(moreVar))
                    {
                        using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                        {
                            w.WriteReturn("2");
                        }
                    }
                }

                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
            }
        }
    }

    private static void EmitPipeByteArrayPropertyAsyncCalls(
        SourceWriter w,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        var propAccess = FormatFastMemberAccess(m, member, "o");
        var xmlName = member.XmlName;
        var childNs = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(m);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
        string bVar = "__b" + propIdx.ToString(CultureInfo.InvariantCulture);

        w.WriteLine($"var {bVar} = {propAccess};");
        using (w.If($"{bVar} is null"))
        {
            EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
        }
        using (w.ElseIf($"{bVar}.Length == 0"))
        {
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
            }
        }
        using (w.Else())
        {
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
            }
            using (w.If($"await global::CoreXml.Internal.PipeStreamingHelper.WriteLargeBase64StreamingAsync(writer, {bVar}, flushThreshold, ct).ConfigureAwait(false)"))
            {
                w.WriteReturn("2");
            }
            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
        }
    }

    private static void EmitPipeNestedStreamablePropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        in FastMember member,
        INamedTypeSymbol nested,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        var propAccess = FormatFastMemberAccess(m, member, "o");
        var xmlName = member.XmlName;
        var childNs = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(m);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
        var nestedFull = ModelSymbolCache.Get(nested).FullyQualifiedName;
        var nestedSimple = FastMethodName(nested);
        bool nestedIsStruct = nested.TypeKind == TypeKind.Struct;
        bool nestedIsNullableVal = IsNullableValueType(member.Type);
        string mVar = "__nm" + propIdx.ToString(CultureInfo.InvariantCulture);

        void EmitNestedBody(string targetVar)
        {
            if (!nestedIsStruct)
                w.WriteLine($"if (((global::System.Object){targetVar}).GetType() != typeof({nestedFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            string nsDeclExpr = modelHasNs
                ? $"({NamespaceCondition(childNs)} ? {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)} : global::System.ReadOnlySpan<byte>.Empty)"
                : "global::System.ReadOnlySpan<byte>.Empty";
            string openArg = nestedIsStruct ? $"in {targetVar}" : targetVar;
            w.WriteLine($"__WritePipeOpenPrefix_{nestedSimple}(writer, {openArg}, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)}, {nsDeclExpr}, ignoreDefault);");
            string childDepthArg = supportIndentation ? ", depth + 1" : "";
            string childNsArg = nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "";
            string childStateVar = "__cs" + propIdx.ToString(CultureInfo.InvariantCulture);
            bool nestedHasText = GetTextMember(coreAssembly, nested) is not null;
            w.WriteLine($"int {childStateVar} = await __SerializePipeBody_{nestedSimple}(writer, {targetVar}{childDepthArg}{childNsArg}, ignoreNull, ignoreDefault, flushThreshold, ct).ConfigureAwait(false);");
            w.WriteLine($"if ({childStateVar} == 2) return 2;");
            using (w.If($"{childStateVar} == 1"))
            {
                if (supportIndentation && !nestedHasText)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
            }
            using (w.Else())
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
        }

        w.WriteLine($"var {mVar} = {propAccess};");
        if (nestedIsStruct && !nestedIsNullableVal)
        {
            EmitNestedBody(mVar);
        }
        else if (nestedIsStruct)
        {
            using (w.If($"!{mVar}.HasValue"))
            {
                EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
            }
            using (w.Else())
            {
                w.WriteLine($"var {mVar}v = {mVar}.Value;");
                EmitNestedBody(mVar + "v");
            }
        }
        else
        {
            using (w.If($"{mVar} is null"))
            {
                EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
            }
            using (w.Else())
            {
                EmitNestedBody(mVar);
            }
        }
    }

    private static void EmitPipeArraySegmentStreamingHelpers(SourceWriter w)
    {
        using (w.Method("private static int __WriteSegmentBase64ChunkSync(global::System.IO.Pipelines.PipeWriter writer, global::System.ArraySegment<byte> seg, int relOffset, int chunkLen)"))
        {
            w.WriteLine("int __maxEnc = global::System.Buffers.Text.Base64.GetMaxEncodedToUtf8Length(chunkLen);");
            w.WriteLine("global::System.Span<byte> __dst = writer.GetSpan(__maxEnc);");
            w.WriteLine("global::System.Buffers.OperationStatus __st = global::System.Buffers.Text.Base64.EncodeToUtf8(global::System.MemoryExtensions.AsSpan(seg, relOffset, chunkLen), __dst, out _, out int __written);");
            w.WriteLine("if (__st != global::System.Buffers.OperationStatus.Done) throw new global::System.InvalidOperationException(\"Failed to Base64-encode bytes.\");");
            w.WriteLine("writer.Advance(__written);");
            w.WriteReturn("__written");
        }

        using (w.Method("private static async global::System.Threading.Tasks.ValueTask<bool> __WritePipeLargeSegmentBase64Async(global::System.IO.Pipelines.PipeWriter writer, global::System.ArraySegment<byte> seg, int flushThreshold, global::System.Threading.CancellationToken ct)"))
        {
            w.WriteLine("int __offset = 0;");
            w.WriteLine("int __pending = 0;");
            using (w.While("__offset < seg.Count"))
            {
                w.WriteLine("ct.ThrowIfCancellationRequested();");
                w.WriteLine("int __rem = seg.Count - __offset;");
                w.WriteLine("int __chunk = __rem > 3072 ? 3072 : __rem;");
                w.WriteLine("__pending += __WriteSegmentBase64ChunkSync(writer, seg, __offset, __chunk);");
                w.WriteLine("__offset += __chunk;");
                using (w.If("__pending >= flushThreshold && __offset < seg.Count"))
                {
                    w.WriteLine("__pending = 0;");
                    using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                    {
                        w.WriteReturn("true");
                    }
                }
            }
            w.WriteReturn("false");
        }
    }

    private static void EmitPipeBigIntegerStreamingHelpers(SourceWriter w, IAssemblySymbol coreAssembly)
    {
        using (w.Method("private static void __WriteSmallBigIntSync(global::System.IO.Pipelines.PipeWriter writer, global::System.Numerics.BigInteger v)"))
        {
            bool canAbort = CanEmitFastUtf8BufferAbortAndDispose(coreAssembly);
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(256));");
            if (canAbort)
                w.WriteLine("bool __committed = false;");
            using (w.Try())
            {
                w.WriteLine("sb.WriteFormat(v);");
                w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                if (canAbort)
                    w.WriteLine("__committed = true;");
            }
            using (w.Finally())
            {
                w.WriteLine(FastUtf8BufferCommitFinallyExpr(coreAssembly));
            }
        }

        using (w.Method("private static int __WriteAsciiSliceSync(global::System.IO.Pipelines.PipeWriter writer, string s, int start, int len)"))
        {
            w.WriteLine("global::System.Span<byte> __dst = writer.GetSpan(len);");
            w.WriteLine("int __written = global::System.Text.Encoding.UTF8.GetBytes(global::System.MemoryExtensions.AsSpan(s, start, len), __dst);");
            w.WriteLine("writer.Advance(__written);");
            w.WriteReturn("__written");
        }

        using (w.Method("private static async global::System.Threading.Tasks.ValueTask<bool> __WritePipeLargeBigIntAsync(global::System.IO.Pipelines.PipeWriter writer, global::System.Numerics.BigInteger v, int flushThreshold, global::System.Threading.CancellationToken ct)"))
        {
            using (w.If("v.GetBitLength() <= 12000"))
            {
                w.WriteLine("__WriteSmallBigIntSync(writer, v);");
                w.WriteReturn("false");
            }
            w.WriteLine("string __s = v.ToString(global::System.Globalization.NumberFormatInfo.InvariantInfo);");
            w.WriteLine("int __offset = 0;");
            w.WriteLine("int __pending = 0;");
            using (w.While("__offset < __s.Length"))
            {
                w.WriteLine("ct.ThrowIfCancellationRequested();");
                w.WriteLine("int __rem = __s.Length - __offset;");
                w.WriteLine("int __chunk = __rem > 4096 ? 4096 : __rem;");
                w.WriteLine("__pending += __WriteAsciiSliceSync(writer, __s, __offset, __chunk);");
                w.WriteLine("__offset += __chunk;");
                using (w.If("__pending >= flushThreshold && __offset < __s.Length"))
                {
                    w.WriteLine("__pending = 0;");
                    using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                    {
                        w.WriteReturn("true");
                    }
                }
            }
            w.WriteReturn("false");
        }
    }

    private static void EmitPipeArraySegmentBytePropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        var propAccess = FormatFastMemberAccess(m, member, "o");
        var xmlName = member.XmlName;
        var childNs = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(m);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
        bool isNullable = IsNullableValueType(member.Type);
        var namedScalar = (INamedTypeSymbol)UnwrapNullable(coreAssembly, member.Type);
        string segVar = "__seg" + propIdx.ToString(CultureInfo.InvariantCulture);

        void EmitSegmentBody(string valVar)
        {
            using (w.If($"{valVar}.Count == 0"))
            {
                EmitPipeEnsureOpened(w, supportsUtf8Literals);
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                if (modelHasNs)
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                    w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
                }
            }
            using (w.Else())
            {
                EmitPipeEnsureOpened(w, supportsUtf8Literals);
                if (supportIndentation)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                if (modelHasNs)
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                    w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
                }
                using (w.If($"await __WritePipeLargeSegmentBase64Async(writer, {valVar}, flushThreshold, ct).ConfigureAwait(false)"))
                {
                    w.WriteReturn("2");
                }
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
            }
        }

        w.WriteLine($"var {segVar} = {propAccess};");
        if (isNullable)
        {
            using (w.If($"!{segVar}.HasValue"))
            {
                EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
            }
            using (w.Else())
            {
                string valVar = segVar + "V";
                w.WriteLine($"var {valVar} = {segVar}.Value;");
                string guard = WriteElementNonNullDefaultGuard(member, valVar, namedScalar, canBeNull: true);
                using (w.ConditionalBlock(guard.Length > 0, $"if ({guard})"))
                {
                    EmitSegmentBody(valVar);
                }
            }
        }
        else
        {
            string guard = WriteElementNonNullDefaultGuard(member, segVar, namedScalar, canBeNull: false);
            using (w.ConditionalBlock(guard.Length > 0, $"if ({guard})"))
            {
                EmitSegmentBody(segVar);
            }
        }
    }

    private static void EmitPipeBigIntegerPropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        in FastMember member,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        var propAccess = FormatFastMemberAccess(m, member, "o");
        var xmlName = member.XmlName;
        var childNs = member.NamespaceOrNull;
        bool modelHasNs = nsModels.Contains(m);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
        bool isNullable = IsNullableValueType(member.Type);
        var namedScalar = (INamedTypeSymbol)UnwrapNullable(coreAssembly, member.Type);
        string biVar = "__bi" + propIdx.ToString(CultureInfo.InvariantCulture);

        void EmitBigIntBody(string valVar)
        {
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
            }
            using (w.If($"await __WritePipeLargeBigIntAsync(writer, {valVar}, flushThreshold, ct).ConfigureAwait(false)"))
            {
                w.WriteReturn("2");
            }
            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
        }

        w.WriteLine($"var {biVar} = {propAccess};");
        if (isNullable)
        {
            using (w.If($"!{biVar}.HasValue"))
            {
                EmitPipeNilElement(w, member, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals);
            }
            using (w.Else())
            {
                string valVar = biVar + "V";
                w.WriteLine($"var {valVar} = {biVar}.Value;");
                string guard = WriteElementNonNullDefaultGuard(member, valVar, namedScalar, canBeNull: true);
                using (w.ConditionalBlock(guard.Length > 0, $"if ({guard})"))
                {
                    EmitBigIntBody(valVar);
                }
            }
        }
        else
        {
            string guard = WriteElementNonNullDefaultGuard(member, biVar, namedScalar, canBeNull: false);
            using (w.ConditionalBlock(guard.Length > 0, $"if ({guard})"))
            {
                EmitBigIntBody(biVar);
            }
        }
    }

    private static void EmitPipeEnsureOpened(SourceWriter w, bool supportsUtf8Literals)
    {
        using (w.If("!__opened"))
        {
            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
            w.WriteLine("__opened = true;");
        }
    }
}
