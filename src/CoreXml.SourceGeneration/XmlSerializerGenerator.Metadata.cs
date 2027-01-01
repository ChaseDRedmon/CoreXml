using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool CanEmitFusedValidatedEscape(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFusedValidatedEscape", static asm =>
        {
            var cache = CoreAssemblyCache.Get(asm);
            if (cache.GetType("CoreXml.Internal.FastXmlEscape") is not INamedTypeSymbol escapeType) return false;
            if (cache.GetType("CoreXml.Internal.FastUtf8Buffer") is not INamedTypeSymbol bufferType) return false;

            static bool HasExactSignature(INamedTypeSymbol owner, string name, INamedTypeSymbol buffer) =>
                owner.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
                    m.IsStatic &&
                    m.DeclaredAccessibility == Accessibility.Public &&
                    !m.IsGenericMethod &&
                    m.ReturnsVoid &&
                    m.Parameters.Length == 2 &&
                    m.Parameters[0].RefKind == RefKind.Ref &&
                    SymbolEqualityComparer.Default.Equals(m.Parameters[0].Type, buffer) &&
                    m.Parameters[1].RefKind == RefKind.None &&
                    m.Parameters[1].Type.SpecialType == SpecialType.System_String);

            return HasExactSignature(escapeType, "WriteValidatedText", bufferType) &&
                   HasExactSignature(escapeType, "WriteValidatedAttribute", bufferType);
        });

    private static bool GeneratesOptionsConstructor(INamedTypeSymbol contextType, CancellationToken cancellationToken)
    {
        var optionsType = contextType.BaseType!.GetMembers("Options").OfType<IPropertySymbol>().Single().Type;
        bool ownsOptionsConstructor = contextType.InstanceConstructors.Any(c => c.Parameters.Length == 1 &&
            c.Parameters[0].RefKind == RefKind.None && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, optionsType));
        // A primary constructor requires this(...), which cannot forward different options to the base.
        return !ownsOptionsConstructor && !contextType.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) is ClassDeclarationSyntax { ParameterList: not null });
    }

    private static bool CanEmitFastUtf8BufferZeroCtor(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFastUtf8BufferZeroCtor", static asm =>
        {
            if (CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer") is not INamedTypeSymbol bufferType) return false;
            return bufferType.InstanceConstructors.Any(c =>
                c.DeclaredAccessibility == Accessibility.Public &&
                c.Parameters.Length == 2 &&
                c.Parameters[0].RefKind == RefKind.None &&
                c.Parameters[1].RefKind == RefKind.None &&
                c.Parameters[1].Type.SpecialType == SpecialType.System_Boolean);
        });

    private static bool CanEmitFastUtf8BufferAbortAndDispose(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitFastUtf8BufferAbortAndDispose", static asm =>
        {
            if (CoreAssemblyCache.Get(asm).GetType("CoreXml.Internal.FastUtf8Buffer") is not INamedTypeSymbol bufferType) return false;
            return bufferType.GetMembers("AbortAndDispose").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic &&
                m.DeclaredAccessibility == Accessibility.Public &&
                !m.IsGenericMethod &&
                m.ReturnsVoid &&
                m.Parameters.Length == 0);
        });

    private static string FastUtf8BufferZeroCtorExpr(IAssemblySymbol coreAssembly, string spanExpr) =>
        CanEmitFastUtf8BufferZeroCtor(coreAssembly)
            ? $"new global::CoreXml.Internal.FastUtf8Buffer({spanExpr}, zeroInitialBufferOnDispose: true)"
            : $"new global::CoreXml.Internal.FastUtf8Buffer({spanExpr})";

    private static string FastUtf8BufferCommitFinallyExpr(IAssemblySymbol coreAssembly) =>
        CanEmitFastUtf8BufferAbortAndDispose(coreAssembly)
            ? "if (__committed) sb.Dispose(); else sb.AbortAndDispose();"
            : "sb.Dispose();";

    private static bool CanEmitUnionClassifiersOptionGuard(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).CanEmitUnionClassifiersOptionGuard;

    private static string Generate(IAssemblySymbol coreAssembly, IModuleSymbol module, Compilation compilation, (SemanticModel Model, int Position) binding, bool contextInferClosed, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, INamedTypeSymbol contextType, List<INamedTypeSymbol> models, List<ITypeSymbol> rootEntries, string[] names, string defaults, Dictionary<INamedTypeSymbol, SortedSet<string>> collections, Dictionary<ITypeSymbol, SortedSet<string>> rootCollections, Dictionary<INamedTypeSymbol, bool> structuralRequests, Dictionary<INamedTypeSymbol, string> handlers, List<INamedTypeSymbol> readModels, List<INamedTypeSymbol> writeModels, List<ITypeSymbol> fastReadRoots, List<ITypeSymbol> fastWriteRoots, Dictionary<ITypeSymbol, int> rootRequests, bool supportsUtf8Literals, string? editionGuard, Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null, Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null, CancellationToken cancellationToken = default)
    {
        string memberAccess = contextType.DeclaredAccessibility == Accessibility.Public ? "public " : "internal ";
        var w = new SourceWriter();
        w.WriteLine("// <auto-generated/>");
        w.WriteLine("#nullable enable");
        var ns = contextType.ContainingNamespace.IsGlobalNamespace ? null : contextType.ContainingNamespace.ToDisplayString();
        var activePolyReadPlans = FilterActivePolyPlans(polyPlans, readModels);
        var activePolyWritePlans = FilterActivePolyPlans(polyPlans, writeModels);
        var activeUnionReadPlans = FilterActiveUnionPlans(coreAssembly, module, unionPlans, readModels);
        var activeUnionWritePlans = FilterActiveUnionPlans(coreAssembly, module, unionPlans, writeModels);
        bool hasPolyRead = activePolyReadPlans.Count > 0;
        bool hasPolyWrite = activePolyWritePlans.Count > 0;
        bool hasUnionRead = activeUnionReadPlans.Count > 0;
        bool hasUnionWrite = activeUnionWritePlans.Count > 0;
        bool hasPolyOrUnionRead = hasPolyRead || hasUnionRead;
        bool hasPolyOrUnionWrite = hasPolyWrite || hasUnionWrite;
        var cyclicWriteModels = FilterCyclesAndComputeCyclicWriteModels(
            coreAssembly, module, new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default),
            activePolyWritePlans, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionWritePlans);
        var choiceOrArrayColModels = ComputeModelsWithChoiceOrComplexArrayCollection(coreAssembly, module, writeModels, activePolyWritePlans, activeUnionWritePlans, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var unionCiCollisionWriteModels = ComputeUnionCiCollisionWriteModels(coreAssembly, module, writeModels, activePolyWritePlans, activeUnionWritePlans, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var modelIndexMap = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        for (int mi = 0; mi < models.Count; mi++)
            modelIndexMap[models[mi]] = mi;
        bool canTypedFastPath = CoreAssemblyCache.Get(coreAssembly).CanEmitTypedFastPathInterface;
        var typedFastPathStructs = new List<INamedTypeSymbol>();
        if (canTypedFastPath)
        {
            var seenTypedStructs = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var m in readModels)
                if (m.TypeKind == TypeKind.Struct && seenTypedStructs.Add(m)) typedFastPathStructs.Add(m);
            foreach (var m in writeModels)
                if (m.TypeKind == TypeKind.Struct && seenTypedStructs.Add(m)) typedFastPathStructs.Add(m);
        }
        var headerSb = new StringBuilder("partial class ").Append(Escape(contextType.Name));
        if (typedFastPathStructs.Count > 0)
        {
            headerSb.Append(" : ");
            bool firstIface = true;
            foreach (var m in typedFastPathStructs)
            {
                string fullStruct = ModelSymbolCache.Get(m).FullyQualifiedName;
                if (!firstIface) headerSb.Append(", ");
                firstIface = false;
                headerSb.Append("global::CoreXml.Internal.IXmlTypedFastPath<").Append(fullStruct).Append('>');
                if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                    headerSb.Append(", global::CoreXml.Internal.IXmlTypedFastPath<").Append(fullStruct).Append("?>");
            }
        }
        using (w.Namespace(ns))
        using (w.TypeDeclaration(headerSb.ToString()))
        {
        if (GeneratesOptionsConstructor(contextType, cancellationToken))
        {
            if (contextType.InstanceConstructors.Single(c => c.Parameters.Length == 0).IsImplicitlyDeclared)
                w.WriteLine($"{memberAccess}{Escape(contextType.Name)}() {{ }}");
            w.WriteSummary("Binds and freezes supplied options; null uses lazy defaults. Does not call a user zero-argument constructor.");
            w.WriteLine($"{memberAccess}{Escape(contextType.Name)}(global::CoreXml.XmlSerializerOptions? options) : base(options) {{ }}");
        }
        if (defaults.Length != 0)
            w.WriteLine($"protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions {{ {defaults} }};");
        string fullContext = contextType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        w.WriteLine("// No initializer: a user partial static initializer may access Default first.");
        w.WriteLine($"private static global::System.Lazy<{fullContext}>? __xmlInfoDefault;");
        w.WriteLine($"{memberAccess}static {fullContext} Default => global::System.Threading.LazyInitializer.EnsureInitialized(ref __xmlInfoDefault, static () => new global::System.Lazy<{fullContext}>(static () => new {fullContext}())).Value;");
        var leafConverters = new LeafConverterRegistry(coreAssembly);
        leafConverters.RegisterModels(module, binding, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy);
        leafConverters.RegisterModels(module, binding, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy);
        leafConverters.EmitFields(w);
        for (var i = 0; i < models.Count; i++)
        {
            string infoType = "global::CoreXml.Serialization.Metadata.XmlTypeInfo<" + FormatTypeNoTupleNames(models[i]) + ">";
            bool hasPoly = !(structuralRequests.TryGetValue(models[i], out bool structural) && structural) &&
                IsPolymorphicCandidate(coreAssembly, module, models[i], contextInferClosed);
            EmitModelUnsafeAccessors(w, i, coreAssembly, module, models[i], structural, contextPreserveInitOnly);
            EmitChoiceIdentifierUnsafeAccessors(w, coreAssembly, module, models[i], i, structural);
            // The field is reached by both the typed metadata getter and GetTypeInfo.
            if (collections[models[i]].Count != 0)
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency({Literal(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{i}Collections"))})");
            EmitCollectionDynamicDependencies(w, collections[models[i]]);
            foreach (var enumFqn in CollectModelEnums(coreAssembly, module, models[i]))
            {
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields, typeof({enumFqn}))");
            }
            if (hasPoly)
            {
                bool blockBody = !(models[i].IsAbstract || models[i].TypeKind == TypeKind.Interface) &&
                    ScalarConstructor(coreAssembly, module, models[i], out _, contextPreserveInitOnly) is not null;
                w.WriteLine($"private static readonly global::System.Lazy<{infoType}> __xmlInfo{i} = new(__xmlInfo{i}Create);");
                w.WriteIndented($"private static {infoType} __xmlInfo{i}{(blockBody ? "Create() " : "Create() => ")}");
                AppendTypeInfo(w, i, models[i], coreAssembly, module, compilation, binding, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, models, structural,
                    handlers.TryGetValue(models[i], out string? handler) ? handler : null, leafConverters);
                w.AppendLine(blockBody ? "" : ";");
            }
            else
            {
                w.WriteIndented($"private static readonly global::System.Lazy<{infoType}> __xmlInfo{i} = new(() => ");
                AppendTypeInfo(w, i, models[i], coreAssembly, module, compilation, binding, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, models, structural,
                    handlers.TryGetValue(models[i], out string? handler) ? handler : null, leafConverters);
                w.AppendLine(");");
            }
            w.WriteLine($"{memberAccess}{infoType} {Escape(names[i])} => __xmlInfo{i}.Value;");
            if (collections[models[i]].Count != 0)
            {
                // Root closed constructor/Add/factory code edges as well as metadata; this helper is never invoked.
                using (w.Method($"private static void __xmlInfo{i.ToString(CultureInfo.InvariantCulture)}Collections()"))
                    EmitCollectionRootingBody(w, collections[models[i]]);
            }
        }
        for (var j = 0; j < rootEntries.Count; j++)
        {
            int entryIdx = models.Count + j;
            var rootType = rootEntries[j];
            string fullRoot = FormatTypeNoTupleNames(rootType, includeNullable: false);
            string infoType = "global::CoreXml.Serialization.Metadata.XmlTypeInfo<" + fullRoot + ">";
            string rootName = GetRootScalarOrCollectionWireName(coreAssembly, rootType);
            string rootEntryNs = IsSupportedRootNullableStruct(coreAssembly, module, rootType, contextType, out var underlyingRootStruct) && underlyingRootStruct is not null
                ? GetRootNamespace(coreAssembly, underlyingRootStruct)
                : "";
            var rootCols = rootCollections.TryGetValue(rootType, out var rcs) ? rcs : null;
            if (rootCols is { Count: > 0 })
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency({Literal(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{entryIdx}Collections"))})");
            if (rootCols is not null)
                EmitCollectionDynamicDependencies(w, rootCols);
            foreach (var enumFqn in CollectRootTypeEnums(coreAssembly, module, rootType))
            {
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields, typeof({enumFqn}))");
            }
            w.WriteLine($"private static readonly global::System.Lazy<{infoType}> __xmlInfo{entryIdx} = new(() => new {infoType}({Literal(rootName)}, null, global::System.Array.Empty<global::CoreXml.Serialization.Metadata.XmlPropertyInfo>(), {Literal(rootEntryNs)}));");
            w.WriteLine($"{memberAccess}{infoType} {Escape(names[entryIdx])} => __xmlInfo{entryIdx}.Value;");
            if (rootCols is { Count: > 0 })
            {
                using (w.Method($"private static void __xmlInfo{entryIdx.ToString(CultureInfo.InvariantCulture)}Collections()"))
                    EmitCollectionRootingBody(w, rootCols);
            }
        }
        string editionCheck = editionGuard ?? "";
        bool canUsePropItem = CanEmitCollectionItemOptionGuard(coreAssembly);
        bool canRespectReqCtor = CanEmitRespectRequiredConstructorParametersOptionGuard(coreAssembly);
        bool canCaseInsensitiveFastRead = CoreAssemblyCache.Get(coreAssembly).CanEmitCaseInsensitiveFastRead;
        bool canGuardXsiType = CanEmitXsiTypeDiscriminatorOptionGuard(coreAssembly);
        bool canGuardTypeDisc = CanEmitTypeDiscriminatorAttributeOptionGuard(coreAssembly);
        bool canGuardNamespaces = CanEmitNamespacesOptionGuard(coreAssembly);
        bool canGuardRefHandler = CanEmitReferenceHandlerOptionGuard(coreAssembly);
        bool canGuardXopResolver = CanEmitXopResolverOptionGuard(coreAssembly);
        bool canGuardXmlVersion = CanEmitXmlVersionOptionGuard(coreAssembly);
        var readModelSetAfterFilter = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        var writeModelSetAfterFilter = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        fastReadRoots = ComputeFastReadRootEntries(coreAssembly, module, fastReadRoots, rootRequests, readModelSetAfterFilter, contextType);
        fastWriteRoots = ComputeFastWriteRootEntries(coreAssembly, module, fastWriteRoots, rootRequests, writeModelSetAfterFilter, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
        bool readXsiSensitive = HasFastXsiTypeSensitiveModel(coreAssembly, module, readModels, fastReadRoots);
        bool writeXsiSensitive = HasFastXsiTypeSensitiveModel(coreAssembly, module, writeModels, fastWriteRoots);
        string readInteropCheck =
            (canGuardXmlVersion ? "Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || " : "") +
            (canGuardRefHandler ? "Options.ReferenceHandler is not null || " : "") +
            (canGuardXopResolver ? "Options.XopResolver is not null || " : "") +
            (hasUnionRead && CanEmitUnionClassifiersOptionGuard(coreAssembly) ? "Options.UnionClassifiers.Count != 0 || " : "") +
            (!hasPolyOrUnionRead && canGuardXsiType && readXsiSensitive ? "Options.UseXsiTypeDiscriminator || " : "") +
            (!hasPolyOrUnionRead && canGuardTypeDisc && readXsiSensitive ? "Options.TypeDiscriminatorAttribute is not null || " : "") +
            (hasPolyOrUnionRead ? "(Options.TypeDiscriminatorAttribute is { } __rtda && Options.XmlEdition == global::CoreXml.Xml10Edition.Fourth && !global::CoreXml.XmlName.IsValidNCName(__rtda.Name, global::CoreXml.Xml10Edition.Fourth)) || " : "");
        string writeInteropCheck =
            (canGuardXmlVersion ? "Options.XmlVersion != global::CoreXml.XmlVersion.Xml10 || " : "") +
            (canGuardRefHandler ? "Options.ReferenceHandler is not null || " : "") +
            (canGuardXopResolver ? "Options.XopResolver is not null || " : "") +
            (canGuardNamespaces ? "Options.Namespaces is { Count: > 0 } || " : "") +
            (hasUnionWrite && CanEmitUnionClassifiersOptionGuard(coreAssembly) ? "Options.UnionClassifiers.Count != 0 || " : "") +
            (!hasPolyOrUnionWrite && canGuardXsiType && writeXsiSensitive ? "Options.UseXsiTypeDiscriminator || " : "") +
            (!hasPolyOrUnionWrite && canGuardTypeDisc && writeXsiSensitive ? "Options.TypeDiscriminatorAttribute is not null || " : "") +
            (hasPolyOrUnionWrite ? "(Options.TypeDiscriminatorAttribute is { } __wtda && Options.XmlEdition == global::CoreXml.Xml10Edition.Fourth && !global::CoreXml.XmlName.IsValidNCName(__wtda.Name, global::CoreXml.Xml10Edition.Fourth)) || " : "");
        HashSet<INamedTypeSymbol>? coreReadModelSet = null;
        if (readModels.Count > 0 || fastReadRoots.Count > 0)
        {
            var canSkipElement = CanEmitTrySkipElement(coreAssembly);
            var canConsumeNilBody = CanEmitTryConsumeNilElementBody(coreAssembly);
            var canFastScalars = CanEmitFastScalarReads(coreAssembly);
            var canPendingBuffer = CanEmitPendingBuffer(coreAssembly);
            var canResolveTag = CanEmitResolveElementTag(coreAssembly);
            var structModels = ComputeStructPendingModels(coreAssembly, module, readModels, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyReadPlans, activeUnionReadPlans);
            var hasBuffers = ComputeModelsWithBuffers(coreAssembly, module, readModels, structModels, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyReadPlans, activeUnionReadPlans);
            var nullableStructColItems = ComputeNullableStructCollectionItemModels(coreAssembly, module, readModels, fastReadRoots, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionReadPlans);
            var nsModels = ComputeNamespaceModels(coreAssembly, module, readModels, activePolyReadPlans, activeUnionReadPlans);
            var ciCollisionModels = ComputeCaseInsensitiveCollisionModels(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyReadPlans, activeUnionReadPlans);
            var xmlLangModels = ComputeXmlLanguageModels(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyReadPlans, activeUnionReadPlans);
            var leafConvReadModels = ComputeModelsWithLeafConverters(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, skipWhenReading: true, polyPlans: activePolyReadPlans, unionPlans: activeUnionReadPlans);
            var defaultValReadModels = ComputeModelsWithDefaultValues(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, skipWhenReading: true, polyPlans: activePolyReadPlans, unionPlans: activeUnionReadPlans);
            var readPolyAttrConflicts = ComputePolyAttrConflictMap(coreAssembly, module, readModels, activePolyReadPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionReadPlans);
            var readEnums = CollectFastEnums(coreAssembly, module, readModels, contextType, fastReadRoots, activeUnionReadPlans);
            var dictReadPlans = DictReadPlanTable.Build(coreAssembly, module, readModels, fastReadRoots, structModels, hasBuffers, leafConvReadModels, defaultValReadModels, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, activeUnionReadPlans);
            var arrayItemReadPlans = ArrayItemPlanTable.Build(coreAssembly, module, readModels, isRead: true, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, structModels, hasBuffers, readModelSetAfterFilter, canPendingBuffer, leafConvReadModels, defaultValReadModels);
            EmitFastReadEnumHelpers(w, readEnums, supportsUtf8Literals);
            EmitFastReadCollectionHelpers(w, coreAssembly, module, readModels, fastReadRoots, rootEntries, rootRequests, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, activeUnionReadPlans);
            if (hasPolyOrUnionRead)
            {
                EmitPolyReadSupportHelpers(w, supportsUtf8Literals);
                EmitPolyAttrNameTables(w, coreAssembly, module, readModels, activePolyReadPlans, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionReadPlans);
            }
            bool anyReqCtor = readModels.Exists(m => !IsAbstractOrInterface(m) && !activeUnionReadPlans.ContainsKey(m) && HasRequiredCtorParameter(coreAssembly, module, m, contextPreserveInitOnly));
            string reqCtorArg = anyReqCtor ? ", __respectReqCtor" : "";
            if (arrayItemReadPlans.Levels.Count > 0)
            {
                EmitArrayItemFastReadHelpers(w, arrayItemReadPlans, coreAssembly, module, readModels, structModels, hasBuffers, leafConvReadModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, anyReqCtor, contextPreserveInitOnly, contextType);
            }
            foreach (var m in readModels)
            {
                if (activeUnionReadPlans.TryGetValue(m, out var up))
                {
                    EmitUnionPendingType(w, m, up, coreAssembly, module, readModels, structModels, hasBuffers, nullableStructColItems, dictReadPlans, canPendingBuffer, contextType, activePolyReadPlans);
                    EmitUnionReadMethod(w, m, up, coreAssembly, module, readModels, structModels, hasBuffers, dictReadPlans, arrayItemReadPlans, activePolyReadPlans, activeUnionReadPlans, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, anyReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                    EmitUnionMaterializeMethod(w, m, up, coreAssembly, module, readModels, structModels, leafConvReadModels, defaultValReadModels, dictReadPlans, activePolyReadPlans, activeUnionReadPlans, canPendingBuffer, contextType);
                    continue;
                }
                if (!IsAbstractOrInterface(m))
                {
                    EmitPendingClass(w, m, coreAssembly, module, readModels, structModels, hasBuffers, nullableStructColItems, dictReadPlans, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, arrayItemReadPlans);
                    EmitReadMethod(w, m, coreAssembly, module, readModels, structModels, hasBuffers, nsModels, dictReadPlans, supportsUtf8Literals, canSkipElement, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, canCaseInsensitiveFastRead, canUsePropItem, anyReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                    EmitMaterialize(w, m, modelIndexMap[m], coreAssembly, module, readModels, structModels, leafConvReadModels, defaultValReadModels, leafConverters, dictReadPlans, canPendingBuffer, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, arrayItemReadPlans, activeUnionReadPlans);
                }
                if (activePolyReadPlans.TryGetValue(m, out var pp))
                {
                    EmitPolyPendingClass(w, m, pp, structModels, hasBuffers);
                    EmitPolyReadMethod(w, m, pp, coreAssembly, module, structModels, hasBuffers, anyReqCtor, contextPreserveInitOnly, contextPropertyNamingPolicy);
                    EmitPolyMaterializeMethod(w, m, pp, structModels, leafConvReadModels, defaultValReadModels);
                }
            }
            dictReadPlans.EmitHelpers(w, coreAssembly, module, readModels, structModels, hasBuffers, leafConvReadModels, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, anyReqCtor, contextPreserveInitOnly, contextType, activePolyReadPlans, activeUnionReadPlans);

            void EmitRootReadModelBody(INamedTypeSymbol m, bool isNullableRoot, string failReturnStmt)
            {
                bool isPolyRoot = activePolyReadPlans.ContainsKey(m);
                bool needsDispose = hasBuffers.Contains(m);
                var simple = FastMethodName(m);
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                string xmlArg = leafConvReadModels.Contains(m) ? ", xml" : "";
                bool wrapBudget = CoreAssemblyCache.Get(coreAssembly).CanEmitElementNodeFastBridge && leafConvReadModels.Contains(m);
                void EmitRootMatStmt(string matStmt)
                {
                    if (wrapBudget)
                    {
                        using (w.Block())
                        {
                            w.WriteLine("long __prevBudget = global::CoreXml.Internal.FastConverterBridge.BeginElementNodeBudget(Options.MaxCharactersInDocument);");
                            using (w.Try())
                                w.WriteLine(matStmt);
                            using (w.Finally())
                                w.WriteLine("global::CoreXml.Internal.FastConverterBridge.EndElementNodeBudget(__prevBudget);");
                        }
                    }
                    else
                    {
                        w.WriteLine(matStmt);
                    }
                }
                if (ciCollisionModels.Contains(m) || xmlLangModels.Contains(m))
                    w.WriteIf("__ignoreCase", failReturnStmt);
                if (readPolyAttrConflicts.TryGetValue(m, out var confAttrs))
                    EmitPolyAttrConflictCheck(w, confAttrs, failReturnStmt);
                if (activeUnionReadPlans.TryGetValue(m, out var rootUnionPlan))
                {
                    w.WriteLine("var r = new global::CoreXml.Internal.FastXmlReader(xml);");
                    w.WriteLine("var __root = r.SkipRootOpenTag();");
                    if (canResolveTag)
                    {
                        string nsCheck = rootNs.Length == 0 ? "__rootNs != null" : $"!string.Equals(__rootNs, {Literal(rootNs)}, global::System.StringComparison.Ordinal)";
                        w.WriteIf($"!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !{TagEqualsExpr("__rootLocal", rootName, supportsUtf8Literals)} || r.StructuralError || {nsCheck}", failReturnStmt);
                    }
                    else
                    {
                        string nsCheck = rootNs.Length == 0 ? "r.NamespaceUri != null" : $"!string.Equals(r.NamespaceUri, {Literal(rootNs)}, global::System.StringComparison.Ordinal)";
                        w.WriteIf($"!{TagEqualsExpr("__root", rootName, supportsUtf8Literals)} || r.StructuralError || r.HasNamespacePrefix || {nsCheck}", failReturnStmt);
                    }
                    using (w.If("r.IsNilElement()"))
                    {
                        string nilBodyCheck = canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing";
                        w.WriteIf($"r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null)) || {nilBodyCheck} || !r.AtDocumentEnd()", failReturnStmt);
                        if (isNullableRoot || m.TypeKind != TypeKind.Struct)
                        {
                            w.WriteLine("value = null; return true;");
                        }
                        else
                        {
                            string uFull = FormatTypeNoTupleNames(m);
                            if (rootUnionPlan.FirstNullableCase is { } fn)
                                w.WriteLine($"value = new {uFull}(({FormatTypeNoTupleNames(fn.CaseType, includeNullable: true)}){(IsNullableValueType(fn.CaseType) ? "null" : "null!")}); return true;");
                            else
                                w.WriteLine($"value = default({uFull}); return true;");
                        }
                    }
                    if (structModels.Contains(m))
                    {
                        if (needsDispose)
                        {
                            w.WriteLine($"Pending{simple} __p = default;");
                            using (w.Try())
                            {
                            w.WriteIf($"!ReadUnion{simple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out __p)", failReturnStmt);
                            w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                            EmitRootMatStmt($"value = MaterializeUnion{simple}(in __p{xmlArg});");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("__p.Dispose();");
                    }
                    else
                    {
                        w.WriteIf($"!ReadUnion{simple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, out var __p)", failReturnStmt);
                        w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                        EmitRootMatStmt($"value = MaterializeUnion{simple}(in __p{xmlArg});");
                        w.WriteReturn("true");
                    }
                }
                else
                {
                    w.WriteLine($"var __p = ReadUnion{simple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg});");
                    w.WriteIf("__p is null", failReturnStmt);
                    if (needsDispose)
                    {
                        using (w.Try())
                        {
                            w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                            EmitRootMatStmt($"value = MaterializeUnion{simple}(__p{xmlArg});");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("__p.Dispose();");
                    }
                    else
                    {
                        w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                        EmitRootMatStmt($"value = MaterializeUnion{simple}(__p{xmlArg});");
                        w.WriteReturn("true");
                    }
                }
                return;
            }
            if (isPolyRoot)
            {
                w.WriteLine("var r = new global::CoreXml.Internal.FastXmlReader(xml);");
                w.WriteLine("var __root = r.SkipRootOpenTag();");
                if (canResolveTag)
                {
                    string nsCheck = rootNs.Length == 0 ? "__rootNs != null" : $"!string.Equals(__rootNs, {Literal(rootNs)}, global::System.StringComparison.Ordinal)";
                    w.WriteIf($"!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !{TagEqualsExpr("__rootLocal", rootName, supportsUtf8Literals)} || r.StructuralError || {nsCheck}", failReturnStmt);
                }
                else
                {
                    string nsCheck = rootNs.Length == 0 ? "r.NamespaceUri != null" : $"!string.Equals(r.NamespaceUri, {Literal(rootNs)}, global::System.StringComparison.Ordinal)";
                    w.WriteIf($"!{TagEqualsExpr("__root", rootName, supportsUtf8Literals)} || r.StructuralError || r.HasNamespacePrefix || {nsCheck}", failReturnStmt);
                }
                using (w.If("r.IsNilElement()"))
                {
                    string nilBodyCheck = canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing";
                    w.WriteIf($"r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, true) || (__disallowOpt && r.HasOtherAttributes(true, false, global::System.ReadOnlySpan<byte>.Empty, null)) || {nilBodyCheck} || !r.AtDocumentEnd()", failReturnStmt);
                    w.WriteLine("value = null; return true;");
                }
                w.WriteLine($"var __p = ReadPoly{simple}(ref r, in __pctx, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}, true);");
                w.WriteIf("__p is null", failReturnStmt);
                if (needsDispose)
                {
                    using (w.Try())
                    {
                        w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                        EmitRootMatStmt($"value = MaterializePoly{simple}(__p{xmlArg});");
                        w.WriteReturn("true");
                    }
                    using (w.Finally())
                        w.WriteLine("__p.Dispose();");
                }
                else
                {
                    w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                    EmitRootMatStmt($"value = MaterializePoly{simple}(__p{xmlArg});");
                    w.WriteReturn("true");
                }
                return;
            }
                bool rootHasAttrs = HasAttributeProperties(coreAssembly, m);
                bool rootHasText = GetTextMember(coreAssembly, m) is not null;
                bool rootAttrSelfClose = rootHasAttrs && !rootHasText;
                bool rootAllowEmptySelfClose = !rootHasAttrs && !rootHasText && !HasEffectiveRequiredMember(coreAssembly, module, m, contextPreserveInitOnly);
                bool isStructPending = structModels.Contains(m);
                string polyPctxArg = hasPolyOrUnionRead ? ", in __pctx" : "";
                string polyPreValArg = hasPolyOrUnionRead ? ", false" : "";
                if (isNullableRoot)
                {
                    string rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                    w.WriteLine($"if (global::System.MemoryExtensions.SequenceEqual<byte>(xml, {Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)})) {{ value = null; return true; }}");
                }
                w.WriteLine("var r = new global::CoreXml.Internal.FastXmlReader(xml);");
                w.WriteLine("var __root = r.SkipRootOpenTag();");
                if (canResolveTag)
                {
                    string nsCheck = rootNs.Length == 0 ? "__rootNs != null" : $"!string.Equals(__rootNs, {Literal(rootNs)}, global::System.StringComparison.Ordinal)";
                    w.WriteIf($"!r.TryResolveElementTag(__root, out var __rootLocal, out var __rootNs) || !{TagEqualsExpr("__rootLocal", rootName, supportsUtf8Literals)} || r.StructuralError || {nsCheck}", failReturnStmt);
                }
                else
                {
                    string nsCheck = rootNs.Length == 0 ? "r.NamespaceUri != null" : $"!string.Equals(r.NamespaceUri, {Literal(rootNs)}, global::System.StringComparison.Ordinal)";
                    w.WriteIf($"!{TagEqualsExpr("__root", rootName, supportsUtf8Literals)} || r.StructuralError || r.HasNamespacePrefix || {nsCheck}", failReturnStmt);
                }
                if (isNullableRoot)
                {
                    string nilDiscGuard = hasPolyOrUnionRead
                        ? "r.HasForbiddenNilDiscriminator(__pctx.UseXsiType, __pctx.CustomLocalUtf8, __pctx.CustomNs, false) || "
                        : (canGuardXsiType ? "Options.UseXsiTypeDiscriminator || " : "") +
                          (canGuardTypeDisc ? "Options.TypeDiscriminatorAttribute is not null || " : "") +
                          (canGuardRefHandler ? "Options.ReferenceHandler is not null || " : "");
                    string nilBodyCheck = canConsumeNilBody ? "!r.TryConsumeNilElementBody()" : "!r.IsSelfClosing";
                    using (w.If("r.IsNilElement()"))
                    {
                        w.WriteIf($"{nilDiscGuard}__disallowOpt || {nilBodyCheck} || !r.AtDocumentEnd()", failReturnStmt);
                        w.WriteLine("value = null; return true;");
                    }
                }
                else
                {
                    w.WriteIf("r.IsNilElement()", failReturnStmt);
                }
                if (!rootHasAttrs)
                    w.WriteIf("r.HasAttributes", failReturnStmt);
                if (rootAllowEmptySelfClose)
                {
                    using (w.If("r.IsSelfClosing"))
                    {
                        if (HasRequiredCtorParameter(coreAssembly, module, m, contextPreserveInitOnly))
                            w.WriteIf("__respectReqCtor", failReturnStmt);
                        w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                        if (isStructPending)
                        {
                            w.WriteLine($"Pending{simple} __ep = default;");
                            EmitRootMatStmt($"value = Materialize{simple}(in __ep{xmlArg});");
                        }
                        else
                        {
                            w.WriteLine($"var __ep = new Pending{simple}();");
                            EmitRootMatStmt($"value = Materialize{simple}(__ep{xmlArg});");
                        }
                        w.WriteReturn("true");
                    }
                }
                else if (!rootAttrSelfClose)
                {
                    w.WriteIf("r.IsSelfClosing", failReturnStmt);
                }

                if (isStructPending)
                {
                    if (needsDispose)
                    {
                        w.WriteLine($"Pending{simple} __p = default;");
                        using (w.Try())
                        {
                            w.WriteIf($"!Read{simple}(ref r{polyPctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{polyPreValArg}, out __p)", failReturnStmt);
                            w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                            EmitRootMatStmt($"value = Materialize{simple}(in __p{xmlArg});");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("__p.Dispose();");
                    }
                    else
                    {
                        w.WriteIf($"!Read{simple}(ref r{polyPctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{polyPreValArg}, out var __p)", failReturnStmt);
                        w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                        EmitRootMatStmt($"value = Materialize{simple}(in __p{xmlArg});");
                        w.WriteReturn("true");
                    }
                }
                else
                {
                    w.WriteLine($"var __p = Read{simple}(ref r{polyPctxArg}, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{reqCtorArg}{polyPreValArg});");
                    w.WriteIf("__p is null", failReturnStmt);
                    if (needsDispose)
                    {
                        using (w.Try())
                        {
                            w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                            EmitRootMatStmt($"value = Materialize{simple}(__p{xmlArg});");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("__p.Dispose();");
                    }
                    else
                    {
                        w.WriteIf("!r.AtDocumentEnd()", failReturnStmt);
                        EmitRootMatStmt($"value = Materialize{simple}(__p{xmlArg});");
                        w.WriteReturn("true");
                    }
                }
            }

            string readEditionOpts = editionCheck.Replace("Options.", "__opts.", StringComparison.Ordinal);
            string readInteropOpts = readInteropCheck.Replace("Options.", "__opts.", StringComparison.Ordinal);
            int nonStructReadCount = 0;
            foreach (var m in readModels)
                if (m.TypeKind != TypeKind.Struct) nonStructReadCount++;
            bool hasMultipleReadEntries = readModels.Count + fastReadRoots.Count > 1;
            bool extractPerModelFrames = nonStructReadCount + fastReadRoots.Count > 1;
            string helperExtraParams = (anyReqCtor ? ", bool __respectReqCtor" : "") + (hasPolyOrUnionRead ? ", in __PolyReadCtx __pctx" : "");
            string helperExtraArgs = (anyReqCtor ? ", __respectReqCtor" : "") + (hasPolyOrUnionRead ? ", in __pctx" : "");

            foreach (var m in readModels)
            {
                if (m.TypeKind != TypeKind.Struct) continue;
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                if (hasMultipleReadEntries)
                    w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
                using (w.Method($"private bool __TryDeserializeTyped_{simple}(global::System.ReadOnlySpan<byte> xml, out {full} value)"))
                {
                    w.WriteLine("var __opts = Options;");
                    w.WriteLine($"if ({readEditionOpts}{readInteropOpts}{(canCaseInsensitiveFastRead ? "" : "__opts.PropertyNameCaseInsensitive || ")}__opts.Converters.Count != 0 || __opts.MaxDepth != 64 || xml.Length > __opts.MaxCharactersInDocument) {{ value = default; return false; }}");
                    w.WriteLine("bool __disallowOpt = (int)__opts.UnmappedMemberHandling == 1;");
                    w.WriteLine(canCaseInsensitiveFastRead ? "bool __ignoreCase = __opts.PropertyNameCaseInsensitive;" : "const bool __ignoreCase = false;");
                    w.WriteLine("bool __respectNullable = __opts.RespectNullableAnnotations;");
                    w.WriteLine(canUsePropItem ? "bool __usePropItem = __opts.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                    if (anyReqCtor)
                        w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = __opts.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                    if (hasPolyOrUnionRead)
                        w.WriteLine("var __pctx = new __PolyReadCtx(__opts);");
                    EmitRootReadModelBody(m, isNullableRoot: false, "{ value = default; return false; }");
                }

                if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                {
                    if (hasMultipleReadEntries)
                        w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
                    using (w.Method($"private bool __TryDeserializeTypedNull_{simple}(global::System.ReadOnlySpan<byte> xml, out {full}? value)"))
                    {
                        w.WriteLine("var __opts = Options;");
                        w.WriteLine($"if ({readEditionOpts}{readInteropOpts}{(canCaseInsensitiveFastRead ? "" : "__opts.PropertyNameCaseInsensitive || ")}__opts.Converters.Count != 0 || __opts.MaxDepth != 64 || xml.Length > __opts.MaxCharactersInDocument) {{ value = null; return false; }}");
                        w.WriteLine("bool __disallowOpt = (int)__opts.UnmappedMemberHandling == 1;");
                        w.WriteLine(canCaseInsensitiveFastRead ? "bool __ignoreCase = __opts.PropertyNameCaseInsensitive;" : "const bool __ignoreCase = false;");
                        w.WriteLine("bool __respectNullable = __opts.RespectNullableAnnotations;");
                        w.WriteLine(canUsePropItem ? "bool __usePropItem = __opts.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                        if (anyReqCtor)
                            w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = __opts.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                        if (hasPolyOrUnionRead)
                            w.WriteLine("var __pctx = new __PolyReadCtx(__opts);");
                        EmitRootReadModelBody(m, isNullableRoot: true, "{ value = null; return false; }");
                    }
                }
            }

            if (extractPerModelFrames)
            {
                foreach (var m in readModels)
                {
                    if (m.TypeKind == TypeKind.Struct) continue;
                    var simple = FastMethodName(m);
                    w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
                    using (w.Method($"private bool __TryDeserializeModel_{simple}(global::System.ReadOnlySpan<byte> xml, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{helperExtraParams}, out object? value)"))
                        EmitRootReadModelBody(m, isNullableRoot: false, "{ value = null; return false; }");
                }
                for (int ri = 0; ri < fastReadRoots.Count; ri++)
                {
                    var rootType = fastReadRoots[ri];
                    w.WriteAttribute("global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)");
                    using (w.Method($"private bool __TryDeserializeRoot_{ri.ToString(CultureInfo.InvariantCulture)}(global::System.ReadOnlySpan<byte> xml, bool __disallowOpt, bool __ignoreCase, bool __respectNullable, bool __usePropItem{helperExtraParams}, out object? value)"))
                        EmitFastReadRootEntryDispatch(w, coreAssembly, module, rootType, readModels, structModels, hasBuffers, ciCollisionModels, xmlLangModels, leafConvReadModels, dictReadPlans, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, anyReqCtor, contextPreserveInitOnly, contextType, activePolyReadPlans, readPolyAttrConflicts, activeUnionReadPlans, emitTypeCheck: false);
                }
            }

            if (CanEmitSupportsFastDeserialize(coreAssembly))
                w.WriteLine("protected override bool SupportsFastDeserialize() => true;");
            using (w.Method("public override bool TryDeserialize(global::System.Type type, global::System.ReadOnlySpan<byte> xml, out object? value)"))
            {
                w.WriteLine("var __opts = Options;");
                w.WriteLine($"if ({readEditionOpts}{readInteropOpts}{(canCaseInsensitiveFastRead ? "" : "__opts.PropertyNameCaseInsensitive || ")}__opts.Converters.Count != 0 || __opts.MaxDepth != 64 || xml.Length > __opts.MaxCharactersInDocument) {{ value = null; return false; }}");
                if (readModels.Exists(m => m.TypeKind != TypeKind.Struct) || fastReadRoots.Count > 0)
                {
                    w.WriteLine("bool __disallowOpt = (int)__opts.UnmappedMemberHandling == 1;");
                    w.WriteLine(canCaseInsensitiveFastRead ? "bool __ignoreCase = __opts.PropertyNameCaseInsensitive;" : "const bool __ignoreCase = false;");
                    w.WriteLine("bool __respectNullable = __opts.RespectNullableAnnotations;");
                    w.WriteLine(canUsePropItem ? "bool __usePropItem = __opts.UseCollectionPropertyNameAsItemName;" : "const bool __usePropItem = false;");
                    if (anyReqCtor)
                        w.WriteLine(canRespectReqCtor ? "bool __respectReqCtor = __opts.RespectRequiredConstructorParameters;" : "const bool __respectReqCtor = false;");
                    if (hasPolyOrUnionRead)
                        w.WriteLine("var __pctx = new __PolyReadCtx(__opts);");
                }
                foreach (var m in readModels)
                {
                    var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                    var simple = FastMethodName(m);
                    if (m.TypeKind == TypeKind.Struct)
                    {
                        w.WriteLine($"if (type == typeof({full})) {{ if (__TryDeserializeTyped_{simple}(xml, out var __tv)) {{ value = __tv; return true; }} value = null; return false; }}");
                        if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                            w.WriteLine($"if (type == typeof({full}?)) {{ if (__TryDeserializeTypedNull_{simple}(xml, out var __tv)) {{ value = __tv; return true; }} value = null; return false; }}");
                        continue;
                    }
                    if (extractPerModelFrames)
                    {
                        w.WriteLine($"if (type == typeof({full})) return __TryDeserializeModel_{simple}(xml, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{helperExtraArgs}, out value);");
                    }
                    else
                    {
                        using (w.If($"type == typeof({full})"))
                            EmitRootReadModelBody(m, isNullableRoot: false, "{ value = null; return false; }");
                    }
                }
                for (int ri = 0; ri < fastReadRoots.Count; ri++)
                {
                    var rootType = fastReadRoots[ri];
                    if (extractPerModelFrames)
                    {
                        string rootFull = FormatTypeNoTupleNames(rootType, includeNullable: false);
                        w.WriteLine($"if (type == typeof({rootFull})) return __TryDeserializeRoot_{ri.ToString(CultureInfo.InvariantCulture)}(xml, __disallowOpt, __ignoreCase, __respectNullable, __usePropItem{helperExtraArgs}, out value);");
                    }
                    else
                    {
                        EmitFastReadRootEntryDispatch(w, coreAssembly, module, rootType, readModels, structModels, hasBuffers, ciCollisionModels, xmlLangModels, leafConvReadModels, dictReadPlans, supportsUtf8Literals, canConsumeNilBody, canFastScalars, canPendingBuffer, canResolveTag, anyReqCtor, contextPreserveInitOnly, contextType, activePolyReadPlans, readPolyAttrConflicts, activeUnionReadPlans);
                    }
                }
                w.WriteLine("value = null;");
                w.WriteReturn("false");
            }
            if (CanEmitTryDeserializeCoreReader(coreAssembly))
            {
                coreReadModelSet = new HashSet<INamedTypeSymbol>(
                    ComputeCoreReaderEligibleModels(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, activeUnionReadPlans),
                    SymbolEqualityComparer.Default);
                EmitCoreReaderDeserializer(w, coreAssembly, module, models, readModels, rootEntries, rootRequests, leafConverters, canUsePropItem, editionCheck, readInteropCheck, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, activeUnionReadPlans);
            }
        }
        bool emitStreamingOverloadsForTyped = false;
        bool canDictKeyPolicyForTyped = false;
        HashSet<INamedTypeSymbol>? dictWriteModelsForTyped = null;
        if (writeModels.Count > 0 || fastWriteRoots.Count > 0)
        {
            var supportIndentation = CanEmitIndentation(coreAssembly);
            bool fusedValidatedEscape = CanEmitFusedValidatedEscape(coreAssembly);
            using (w.Method("private static void AppendEscaped(ref global::CoreXml.Internal.FastUtf8Buffer sb, string? value)"))
            {
                w.WriteLine("if (value is null) return;");
                if (fusedValidatedEscape)
                {
                    w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteValidatedText(ref sb, value);");
                }
                else
                {
                    w.WriteLine("global::CoreXml.Internal.FastWriteValidation.Validate(value);");
                    w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteText(ref sb, value);");
                }
            }
            if (supportIndentation)
            {
                using (w.Method("private void AppendLayout(ref global::CoreXml.Internal.FastUtf8Buffer sb, int depth)"))
                {
                    w.WriteLine("if (Options.IndentSize == 0 || depth == 0) { sb.WriteNewLine(Options.NewLine); return; }");
                    w.WriteLine("sb.WriteNewLineAndIndent(Options.NewLine, Options.IndentCharacter, depth * Options.IndentSize);");
                }
            }
            var nsModels = ComputeNamespaceModels(coreAssembly, module, writeModels, activePolyWritePlans, activeUnionWritePlans);
            var baseQNameScopeModels = ComputeQNameScopeModels(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyWritePlans, activeUnionWritePlans);
            var qNameScopeModels = ComputePolyWriteScopeModels(coreAssembly, module, writeModels, activePolyWritePlans, baseQNameScopeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionWritePlans, choiceOrArrayColModels, cyclicWriteModels);
            var writePolyAttrConflicts = ComputePolyAttrConflictMap(coreAssembly, module, writeModels, activePolyWritePlans, contextPreserveInitOnly, contextPropertyNamingPolicy, activeUnionWritePlans);
            var dictWritePlans = DictWritePlanTable.Build(coreAssembly, module, writeModels, fastWriteRoots, qNameScopeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
            var arrayItemWritePlans = ArrayItemPlanTable.Build(coreAssembly, module, writeModels, isRead: false, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, qNameScopeModels: qNameScopeModels, cyclicWriteModels: cyclicWriteModels, supportIndentation: supportIndentation);
            bool canDictKeyPolicy = CoreAssemblyCache.Get(coreAssembly).CanEmitDictionaryKeyPolicyFastWrite;
            canDictKeyPolicyForTyped = canDictKeyPolicy;
            if (writeModels.Exists(m => !IsAbstractOrInterface(m) && !activeUnionWritePlans.ContainsKey(m) && HasEscapedAttribute(coreAssembly, m)) || dictWritePlans.Plans.Count > 0 || hasUnionWrite)
            {
                using (w.Method("private static void AppendEscapedAttr(ref global::CoreXml.Internal.FastUtf8Buffer sb, string? value)"))
                {
                    w.WriteLine("if (value is null) return;");
                    if (fusedValidatedEscape)
                    {
                        w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteValidatedAttribute(ref sb, value);");
                    }
                    else
                    {
                        w.WriteLine("global::CoreXml.Internal.FastWriteValidation.Validate(value);");
                        w.WriteLine("global::CoreXml.Internal.FastXmlEscape.WriteAttribute(ref sb, value);");
                    }
                }
            }
            var modelsWithNonNullableImmutableArray = ComputeModelsWithNonNullableImmutableArray(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyWritePlans, activeUnionWritePlans);
            var writeEnums = CollectFastEnums(coreAssembly, module, writeModels, contextType, fastWriteRoots, activeUnionWritePlans);
            EmitFastWriteEnumHelpers(w, writeEnums, supportsUtf8Literals);
            if (qNameScopeModels.Count > 0)
            {
                if (hasPolyOrUnionWrite || choiceOrArrayColModels.Count > 0 || cyclicWriteModels.Count > 0)
                    EmitPolyWriteScopeHelpers(w, supportsUtf8Literals);
                else
                    EmitQNameWriteScopeHelpers(w, supportsUtf8Literals);
            }
            if (hasUnionWrite)
            {
                bool hasIUnionStruct = activeUnionWritePlans.Values.Any(static p => p.ImplementsIUnion && !p.HasPublicValueProperty && p.UnionType.TypeKind == TypeKind.Struct);
                EmitUnionWriteSupportHelpers(w, hasIUnionStruct, supportsUtf8Literals);
            }
            if (arrayItemWritePlans.Levels.Count > 0)
            {
                EmitArrayItemFastWriteHelpers(w, arrayItemWritePlans, coreAssembly, module, writeModelSetAfterFilter, nsModels, qNameScopeModels, dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
            }
            foreach (var m in writeModels)
            {
                if (activeUnionWritePlans.TryGetValue(m, out var up))
                {
                    EmitUnionWriteMethod(w, m, up, coreAssembly, module, writeModelSetAfterFilter, nsModels, qNameScopeModels, dictWritePlans, activePolyWritePlans, activeUnionWritePlans, cyclicWriteModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                    continue;
                }
                if (!IsAbstractOrInterface(m))
                {
                    EmitWriteAttributes(w, coreAssembly, module, m, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType);
                    EmitWriteMethod(w, m, modelIndexMap[m], coreAssembly, module, writeModels, nsModels, qNameScopeModels, leafConverters, dictWritePlans, supportIndentation, supportsUtf8Literals, canUsePropItem, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans, arrayItemWritePlans);
                }
                if (activePolyWritePlans.TryGetValue(m, out var pp))
                {
                    EmitPolyWriteMethod(w, m, pp, coreAssembly, module, nsModels, qNameScopeModels, cyclicWriteModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly, contextPropertyNamingPolicy);
                }
            }
            dictWritePlans.EmitHelpers(w, coreAssembly, module, writeModels, nsModels, qNameScopeModels, supportIndentation, supportsUtf8Literals, canDictKeyPolicy, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, activeUnionWritePlans);
            bool canBufferWriter = CanEmitTrySerializeBufferWriter(coreAssembly);
            bool canStream = CanEmitTrySerializeStream(coreAssembly);
            bool canString = CanEmitTrySerializeToString(coreAssembly);
            bool emitStreamingOverloads = canBufferWriter || canStream || canString;
            emitStreamingOverloadsForTyped = emitStreamingOverloads;
            string dictKeyPolicyGuard = canDictKeyPolicy ? "" : "Options.DictionaryKeyPolicy is not null || ";

            void EmitRootModelWriteBody(INamedTypeSymbol m, string vVar, string failRet)
            {
                if (activeUnionWritePlans.ContainsKey(m))
                {
                    var uRootName = GetFastRoot(coreAssembly, m);
                    var uRootNs = GetRootNamespace(coreAssembly, m);
                    w.WriteLine("var __qScope = new __QNameScope(Options.XmlEdition);");
                    w.WriteLine($"__WriteUnion_{FastMethodName(m)}(ref sb, {(m.TypeKind == TypeKind.Struct ? "in " : "")}{vVar}, {Utf8BytesExpr(uRootName, supportsUtf8Literals)}, {(uRootNs.Length == 0 ? "null" : Literal(uRootNs))}, null, true, 0, __ignoreNull, __ignoreDefault, ref __qScope);");
                    w.WriteIf("__qScope.DeclinedCollision", failRet);
                    return;
                }
                string argPrefix = StructWriteParamMod(coreAssembly, m);
                if (HasNonReadOnlyStructGetter(coreAssembly, m))
                {
                    w.WriteLine($"var __vc = {vVar};");
                    vVar = "__vc";
                }
                var rootName = GetFastRoot(coreAssembly, m);
                var rootNs = GetRootNamespace(coreAssembly, m);
                var rootNsArg = !nsModels.Contains(m) ? "" : (rootNs.Length == 0 ? ", null" : ", " + Literal(rootNs));
                var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                var rootTextFastMember = GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                var rootTextMember = rootTextFastMember?.Property;
                bool hasQNameAttrs = HasQNameAttribute(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool hasQNameText = HasQNameTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy);
                bool inQNameScope = qNameScopeModels.Contains(m);
                string qScopeArg = inQNameScope ? ", ref __qScope" : "";
                string depthArg = (supportIndentation || cyclicWriteModels.Contains(m)) ? ", 0" : "";
                if (inQNameScope)
                {
                    w.WriteLine("var __qScope = new __QNameScope(Options.XmlEdition);");
                    if (hasQNameAttrs || hasQNameText)
                        w.WriteLine("int __qSyn = 0;");
                }
                if (hasQNameText)
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                    if (HasAttributeProperties(coreAssembly, m))
                    {
                        if (hasQNameAttrs)
                            w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {argPrefix}{vVar}, {Literal(rootNs)}, __ignoreDefault, ref __qScope, ref __qSyn);");
                        else
                            w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {argPrefix}{vVar}, __ignoreDefault);");
                    }
                    string nsSuffixSpan = rootNsSuffix.Length == 0 ? "global::System.ReadOnlySpan<byte>.Empty" : Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals);
                    w.WriteLine($"Serialize{FastMethodName(m)}(ref sb, {argPrefix}{vVar}, {nsSuffixSpan}, {Literal(rootNs)}, ref __qScope, ref __qSyn);");
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                }
                else if (rootTextFastMember is { } rtm && rootTextMember is not null && IsNullableValueType(rootTextMember.Type) && !rtm.IsRequired)
                {
                    using (w.If($"{FormatFastPropertyAccess(m, rootTextMember, vVar)} is not null"))
                    {
                        EmitRootOpenTag(w, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault", hasQNameAttrs, vVar);
                        w.WriteLine($"Serialize{FastMethodName(m)}(ref sb, {argPrefix}{vVar}{depthArg}{rootNsArg}, __ignoreNull, __ignoreDefault{qScopeArg});");
                        EmitRootCloseTag(w, coreAssembly, m, supportsUtf8Literals);
                    }
                    using (w.Else())
                    {
                        if (!rtm.IsGetNullable)
                            w.WriteLine($"if (Options.RespectNullableAnnotations) throw new global::CoreXml.XmlProcessingException({Literal($"Member '{rtm.XmlName}' does not allow a null getter result.")});");
                        EmitRootSelfCloseTag(w, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault", hasQNameAttrs, vVar);
                    }
                }
                else if (HasAttributeProperties(coreAssembly, m))
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                    if (hasQNameAttrs)
                        w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {argPrefix}{vVar}, {Literal(rootNs)}, __ignoreDefault, ref __qScope, ref __qSyn);");
                    else
                        w.WriteLine($"AppendAttributes{FastMethodName(m)}(ref sb, {argPrefix}{vVar}, __ignoreDefault);");
                    if (rootNsSuffix.Length != 0)
                        w.WriteLine($"sb.Write({Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals)});");
                    if (GetTextMember(coreAssembly, m) is not null)
                    {
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{FastMethodName(m)}(ref sb, {argPrefix}{vVar}{depthArg}{rootNsArg}, __ignoreNull, __ignoreDefault{qScopeArg});");
                        w.WriteLine($"sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine("int __tagEnd = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{FastMethodName(m)}(ref sb, {argPrefix}{vVar}{depthArg}{rootNsArg}, __ignoreNull, __ignoreDefault{qScopeArg});");
                        if ((hasPolyOrUnionWrite || choiceOrArrayColModels.Count > 0) && inQNameScope)
                            w.WriteIf("__qScope.DeclinedCollision", failRet);
                        w.WriteLine($"if (sb.Length > __tagEnd + 1) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __tagEnd; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                }
                else if (GetTextMember(coreAssembly, m) is not null)
                {
                    EmitRootOpenTag(w, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault", false, vVar);
                    w.WriteLine($"Serialize{FastMethodName(m)}(ref sb, {argPrefix}{vVar}{depthArg}{rootNsArg}, __ignoreNull, __ignoreDefault{qScopeArg});");
                    EmitRootCloseTag(w, coreAssembly, m, supportsUtf8Literals);
                }
                else
                {
                    EmitRootOpenTag(w, coreAssembly, m, supportsUtf8Literals, "__ignoreDefault", false, vVar);
                    w.WriteLine("int __bodyC = sb.Length;");
                    w.WriteLine($"Serialize{FastMethodName(m)}(ref sb, {argPrefix}{vVar}{depthArg}{rootNsArg}, __ignoreNull, __ignoreDefault{qScopeArg});");
                    if ((hasPolyOrUnionWrite || choiceOrArrayColModels.Count > 0) && inQNameScope)
                        w.WriteIf("__qScope.DeclinedCollision", failRet);
                    w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                }
            }

            if (emitStreamingOverloads)
            {
                foreach (var m in writeModels)
                {
                    if (m.TypeKind != TypeKind.Struct) continue;
                    var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                    var simple = FastMethodName(m);
                    var rootName = GetFastRoot(coreAssembly, m);
                    var rootNs = GetRootNamespace(coreAssembly, m);
                    var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                    using (w.Method($"private bool __TrySerializeTypedCore_{simple}(in {full} __v, ref global::CoreXml.Internal.FastUtf8Buffer sb)"))
                    {
                        w.WriteLine($"if ({editionCheck}{writeInteropCheck}{(supportIndentation ? "" : "Options.WriteIndented || ")}Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || {dictKeyPolicyGuard}Options.MaxDepth != 64) return false;");
                        if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                            w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                        if (unionCiCollisionWriteModels.Contains(m))
                            w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                        if (writePolyAttrConflicts.TryGetValue(m, out var wStructConf))
                            EmitPolyAttrConflictCheck(w, wStructConf, "return false;");
                        w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                        w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine("if (__ignoreDefault) return false;");
                        EmitRootModelWriteBody(m, "__v", "return false;");
                        w.WriteReturn("true");
                    }

                    if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                    {
                        using (w.Method($"private bool __TrySerializeTypedNullCore_{simple}(in {full}? __nv, ref global::CoreXml.Internal.FastUtf8Buffer sb)"))
                        {
                            w.WriteLine($"if ({editionCheck}{writeInteropCheck}{(supportIndentation ? "" : "Options.WriteIndented || ")}Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || {dictKeyPolicyGuard}Options.MaxDepth != 64) return false;");
                            if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                                w.WriteLine("if (Options.IgnoreReferenceCycles) return false;");
                            if (unionCiCollisionWriteModels.Contains(m))
                                w.WriteLine("if (Options.PropertyNameCaseInsensitive) return false;");
                            if (writePolyAttrConflicts.TryGetValue(m, out var wStructNullConf))
                                EmitPolyAttrConflictCheck(w, wStructNullConf, "return false;");
                            w.WriteLine($"if (!__nv.HasValue) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); return true; }}");
                            w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                            w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
                            if (modelsWithNonNullableImmutableArray.Contains(m))
                                w.WriteLine("if (__ignoreDefault) return false;");
                            w.WriteLine("var __v = __nv.Value;");
                            EmitRootModelWriteBody(m, "__v", "return false;");
                            w.WriteReturn("true");
                        }
                    }
                }
            }

            using (emitStreamingOverloads
                ? w.Method("private bool __TrySerializeCore(global::System.Type type, global::System.Object? value, ref global::CoreXml.Internal.FastUtf8Buffer sb)")
                : w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes)"))
            {
                if (emitStreamingOverloads)
                    w.WriteLine($"if ({editionCheck}{writeInteropCheck}{(supportIndentation ? "" : "Options.WriteIndented || ")}Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || {dictKeyPolicyGuard}Options.MaxDepth != 64) return false;");
                else
                    w.WriteLine($"if ({editionCheck}{writeInteropCheck}{(supportIndentation ? "" : "Options.WriteIndented || ")}Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || {dictKeyPolicyGuard}Options.MaxDepth != 64) {{ bytes = null; return false; }}");
                w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
                string writeFailRet = emitStreamingOverloads ? "return false;" : "{ bytes = null; return false; }";
                foreach (var m in writeModels)
                {
                    var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                    bool isModelStruct = m.TypeKind == TypeKind.Struct;
                    if (isModelStruct)
                    {
                        var rootName = GetFastRoot(coreAssembly, m);
                        var rootNs = GetRootNamespace(coreAssembly, m);
                        var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                        using (w.If($"type == typeof({full})"))
                        {
                            if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                                w.WriteIf("Options.IgnoreReferenceCycles", writeFailRet);
                            if (unionCiCollisionWriteModels.Contains(m))
                                w.WriteIf("Options.PropertyNameCaseInsensitive", writeFailRet);
                            if (writePolyAttrConflicts.TryGetValue(m, out var wConfS))
                                EmitPolyAttrConflictCheck(w, wConfS, writeFailRet);
                            if (modelsWithNonNullableImmutableArray.Contains(m))
                                w.WriteLine(emitStreamingOverloads ? "if (__ignoreDefault) return false;" : "if (__ignoreDefault) { bytes = null; return false; }");
                            if (emitStreamingOverloads)
                            {
                                w.WriteLine($"if (value is not {full} __v) return false;");
                                EmitRootModelWriteBody(m, "__v", "return false;");
                                w.WriteReturn("true");
                            }
                            else
                            {
                                w.WriteLine($"if (value is not {full} __v) {{ bytes = null; return false; }}");
                                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                                using (w.Try())
                                {
                                    EmitRootModelWriteBody(m, "__v", "{ bytes = null; return false; }");
                                    w.WriteLine("bytes = sb.ToArray();");
                                    w.WriteReturn("true");
                                }
                                using (w.Finally())
                                    w.WriteLine("sb.Dispose();");
                            }
                        }

                        if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                        {
                            using (w.If($"type == typeof({full}?)"))
                            {
                                if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                                    w.WriteIf("Options.IgnoreReferenceCycles", writeFailRet);
                                if (unionCiCollisionWriteModels.Contains(m))
                                    w.WriteIf("Options.PropertyNameCaseInsensitive", writeFailRet);
                                if (writePolyAttrConflicts.TryGetValue(m, out var wConfSn))
                                    EmitPolyAttrConflictCheck(w, wConfSn, writeFailRet);
                                if (emitStreamingOverloads)
                                {
                                    w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); return true; }}");
                                    if (modelsWithNonNullableImmutableArray.Contains(m))
                                        w.WriteLine("if (__ignoreDefault) return false;");
                                    w.WriteLine($"if (value is not {full} __v) return false;");
                                    EmitRootModelWriteBody(m, "__v", "return false;");
                                    w.WriteReturn("true");
                                }
                                else
                                {
                                    w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                                    w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                                    using (w.Try())
                                    {
                                        w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); bytes = sb.ToArray(); return true; }}");
                                        if (modelsWithNonNullableImmutableArray.Contains(m))
                                            w.WriteLine("if (__ignoreDefault) { bytes = null; return false; }");
                                        w.WriteLine($"if (value is not {full} __v) {{ bytes = null; return false; }}");
                                        EmitRootModelWriteBody(m, "__v", "{ bytes = null; return false; }");
                                        w.WriteLine("bytes = sb.ToArray();");
                                        w.WriteReturn("true");
                                    }
                                    using (w.Finally())
                                        w.WriteLine("sb.Dispose();");
                                }
                            }
                        }
                        continue;
                    }

                    if (activeUnionWritePlans.ContainsKey(m))
                    {
                        var rootName = GetFastRoot(coreAssembly, m);
                        var rootNs = GetRootNamespace(coreAssembly, m);
                        var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                        using (w.If($"type == typeof({full})"))
                        {
                            if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                                w.WriteIf("Options.IgnoreReferenceCycles", writeFailRet);
                            if (unionCiCollisionWriteModels.Contains(m))
                                w.WriteIf("Options.PropertyNameCaseInsensitive", writeFailRet);
                            if (writePolyAttrConflicts.TryGetValue(m, out var wConfU))
                                EmitPolyAttrConflictCheck(w, wConfU, writeFailRet);
                            if (modelsWithNonNullableImmutableArray.Contains(m))
                                w.WriteIf("__ignoreDefault", writeFailRet);
                            if (emitStreamingOverloads)
                            {
                                w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); return true; }}");
                                w.WriteLine($"if (value is not {full} __v) return false;");
                                EmitRootModelWriteBody(m, "__v", "return false;");
                                w.WriteReturn("true");
                            }
                            else
                            {
                                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                                using (w.Try())
                                {
                                    w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); bytes = sb.ToArray(); return true; }}");
                                    w.WriteLine($"if (value is not {full} __v) {{ bytes = null; return false; }}");
                                    EmitRootModelWriteBody(m, "__v", "{ bytes = null; return false; }");
                                    w.WriteLine("bytes = sb.ToArray(); return true;");
                                }
                                using (w.Finally())
                                    w.WriteLine("sb.Dispose();");
                            }
                        }
                        continue;
                    }

                    if (activePolyWritePlans.TryGetValue(m, out var rootPolyPlan))
                    {
                        var rootName = GetFastRoot(coreAssembly, m);
                        var rootNs = GetRootNamespace(coreAssembly, m);
                        var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
                        using (w.If($"type == typeof({full})"))
                        {
                            if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                                w.WriteIf("Options.IgnoreReferenceCycles", writeFailRet);
                            if (unionCiCollisionWriteModels.Contains(m))
                                w.WriteIf("Options.PropertyNameCaseInsensitive", writeFailRet);
                            if (writePolyAttrConflicts.TryGetValue(m, out var wConfP))
                                EmitPolyAttrConflictCheck(w, wConfP, writeFailRet);
                            if (modelsWithNonNullableImmutableArray.Contains(m))
                                w.WriteIf("__ignoreDefault", writeFailRet);
                            if (emitStreamingOverloads)
                            {
                                w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); return true; }}");
                                w.WriteLine($"if (value is not {full} __v) return false;");
                                EmitPolyWriteAllowlistCheck(w, m, rootPolyPlan, "__v", "return false;");
                                w.WriteLine("var __qScope = new __QNameScope(Options.XmlEdition);");
                                w.WriteLine($"__WritePoly_{FastMethodName(m)}(ref sb, __v, {Utf8BytesExpr(rootName, supportsUtf8Literals)}, {(rootNs.Length == 0 ? "null" : Literal(rootNs))}, null, true, 0, __ignoreNull, __ignoreDefault, ref __qScope);");
                                w.WriteLine("if (__qScope.DeclinedCollision) return false;");
                                w.WriteReturn("true");
                            }
                            else
                            {
                                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                                using (w.Try())
                                {
                                    w.WriteLine($"if (value is null) {{ sb.Write({Utf8BytesExpr("<" + rootName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + rootNsSuffix + " />", supportsUtf8Literals)}); bytes = sb.ToArray(); return true; }}");
                                    w.WriteLine($"if (value is not {full} __v) {{ bytes = null; return false; }}");
                                    EmitPolyWriteAllowlistCheck(w, m, rootPolyPlan, "__v", "{ bytes = null; return false; }");
                                    w.WriteLine("var __qScope = new __QNameScope(Options.XmlEdition);");
                                    w.WriteLine($"__WritePoly_{FastMethodName(m)}(ref sb, __v, {Utf8BytesExpr(rootName, supportsUtf8Literals)}, {(rootNs.Length == 0 ? "null" : Literal(rootNs))}, null, true, 0, __ignoreNull, __ignoreDefault, ref __qScope);");
                                    w.WriteLine("if (__qScope.DeclinedCollision) { bytes = null; return false; }");
                                    w.WriteLine("bytes = sb.ToArray(); return true;");
                                }
                                using (w.Finally())
                                    w.WriteLine("sb.Dispose();");
                            }
                        }
                        continue;
                    }

                    using (w.If($"type == typeof({full})"))
                    {
                        if (cyclicWriteModels.Contains(m) || choiceOrArrayColModels.Contains(m))
                            w.WriteIf("Options.IgnoreReferenceCycles", writeFailRet);
                        if (unionCiCollisionWriteModels.Contains(m))
                            w.WriteIf("Options.PropertyNameCaseInsensitive", writeFailRet);
                        if (writePolyAttrConflicts.TryGetValue(m, out var wConfC))
                            EmitPolyAttrConflictCheck(w, wConfC, writeFailRet);
                        if (modelsWithNonNullableImmutableArray.Contains(m))
                            w.WriteLine(emitStreamingOverloads ? "if (__ignoreDefault) return false;" : "if (__ignoreDefault) { bytes = null; return false; }");
                        w.WriteLine($"var __v = value as {full};");
                        if (emitStreamingOverloads)
                        {
                            w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) return false;");
                            EmitRootModelWriteBody(m, "__v", writeFailRet);
                            w.WriteReturn("true");
                        }
                        else
                        {
                            w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) {{ bytes = null; return false; }}");
                            w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                            w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                            using (w.Try())
                            {
                                EmitRootModelWriteBody(m, "__v", writeFailRet);
                                w.WriteLine("bytes = sb.ToArray();");
                                w.WriteReturn("true");
                            }
                            using (w.Finally())
                                w.WriteLine("sb.Dispose();");
                        }
                    }
                }
                foreach (var rootType in fastWriteRoots)
                {
                    EmitFastWriteRootEntryDispatch(w, coreAssembly, module, rootType, writeModels, modelsWithNonNullableImmutableArray, nsModels, qNameScopeModels, dictWritePlans, supportIndentation, supportsUtf8Literals, emitStreamingOverloads, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, writePolyAttrConflicts, activeUnionWritePlans, unionCiCollisionWriteModels, choiceOrArrayColModels);
                }
                if (emitStreamingOverloads)
                {
                    w.WriteReturn("false");
                }
                else
                {
                    w.WriteLine("bytes = null;");
                    w.WriteReturn("false");
                }
            }
            if (emitStreamingOverloads)
            {
                using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, out byte[]? bytes)"))
                {
                    w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                    w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                    using (w.Try())
                    {
                        w.WriteLine("if (!__TrySerializeCore(type, value, ref sb)) { bytes = null; return false; }");
                        w.WriteLine("bytes = sb.ToArray();");
                        w.WriteReturn("true");
                    }
                    using (w.Finally())
                        w.WriteLine("sb.Dispose();");
                }
                if (canBufferWriter)
                {
                    using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.Buffers.IBufferWriter<byte> destination)"))
                    {
                        w.WriteThrowIfNull("destination");
                        w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                        w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                        using (w.Try())
                        {
                            w.WriteLine("if (!__TrySerializeCore(type, value, ref sb)) return false;");
                            w.WriteLine("sb.CopyTo(destination);");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("sb.Dispose();");
                    }
                }
                if (canStream)
                {
                    using (w.Method("public override bool TrySerialize(global::System.Type type, global::System.Object? value, global::System.IO.Stream destination)"))
                    {
                        w.WriteThrowIfNull("destination");
                        if (canDictKeyPolicy)
                        {
                            var dictWriteModels = ComputeModelsWithDictionaries(coreAssembly, module, writeModels, contextPreserveInitOnly, contextPropertyNamingPolicy, activePolyWritePlans, activeUnionWritePlans);
                            dictWriteModelsForTyped = dictWriteModels;
                            var streamPolicyGuardTypes = new List<string>();
                            foreach (var dm in writeModels)
                            {
                                if (!dictWriteModels.Contains(dm)) continue;
                                string dmFull = ModelSymbolCache.Get(dm).FullyQualifiedName;
                                streamPolicyGuardTypes.Add(dmFull);
                                if (dm.TypeKind == TypeKind.Struct && !IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, dm))
                                    streamPolicyGuardTypes.Add(dmFull + "?");
                            }
                            foreach (var dr in fastWriteRoots)
                                if (RootHasDictionary(coreAssembly, module, dr, dictWriteModels)) streamPolicyGuardTypes.Add(FormatTypeNoTupleNames(dr, includeNullable: false));
                            if (streamPolicyGuardTypes.Count > 0)
                            {
                                w.WriteIndented("if (Options.DictionaryKeyPolicy is not null && (");
                                for (int di = 0; di < streamPolicyGuardTypes.Count; di++)
                                {
                                    if (di > 0) w.Append(" || ");
                                    w.Append($"type == typeof({streamPolicyGuardTypes[di]})");
                                }
                                w.AppendLine(")) return false;");
                            }
                        }
                        w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                        w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                        using (w.Try())
                        {
                            w.WriteLine("if (!__TrySerializeCore(type, value, ref sb)) return false;");
                            w.WriteLine("destination.Write(sb.WrittenSpan);");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("sb.Dispose();");
                    }
                }
                if (canString)
                {
                    using (w.Method("public override bool TrySerializeToString(global::System.Type type, global::System.Object? value, out string? xml)"))
                    {
                        w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                        w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                        using (w.Try())
                        {
                            w.WriteLine("if (!__TrySerializeCore(type, value, ref sb)) { xml = null; return false; }");
                            w.WriteLine("xml = sb.ToUtf16String();");
                            w.WriteReturn("true");
                        }
                        using (w.Finally())
                            w.WriteLine("sb.Dispose();");
                    }
                }
                if (CanEmitTrySerializeCoreWriter(coreAssembly))
                {
                    EmitCoreWriterSerializer(w, coreAssembly, module, writeModels, fastWriteRoots, rootRequests, modelsWithNonNullableImmutableArray, leafConverters, canUsePropItem, canDictKeyPolicy, editionCheck, writeInteropCheck, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, writePolyAttrConflicts, modelIndexMap, activeUnionWritePlans, unionCiCollisionWriteModels, choiceOrArrayColModels);
                }
                if (CanEmitTrySerializeAsyncPipe(coreAssembly))
                {
                    EmitPipeStreamSerializer(w, coreAssembly, module, writeModels, rootRequests, modelsWithNonNullableImmutableArray, nsModels, qNameScopeModels, leafConverters, dictWritePlans, supportIndentation, supportsUtf8Literals, canUsePropItem, canDictKeyPolicy, editionCheck, writeInteropCheck, canBufferWriter, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyWritePlans, cyclicWriteModels, writePolyAttrConflicts, activeUnionWritePlans, unionCiCollisionWriteModels, choiceOrArrayColModels);
                }
            }
        }
        if (canTypedFastPath && typedFastPathStructs.Count > 0)
        {
            bool canCoreWriter = CanEmitTrySerializeCoreWriter(coreAssembly);
            foreach (var m in typedFastPathStructs)
            {
                string full = ModelSymbolCache.Get(m).FullyQualifiedName;
                string simple = FastMethodName(m);
                bool inWrite = writeModelSetAfterFilter.Contains(m) && emitStreamingOverloadsForTyped;
                bool inRead = readModelSetAfterFilter.Contains(m);
                bool inCoreWriter = inWrite && canCoreWriter;
                bool inCoreReader = inRead && coreReadModelSet is not null && coreReadModelSet.Contains(m);
                bool hasDictForStream = inWrite && canDictKeyPolicyForTyped && dictWriteModelsForTyped is not null && dictWriteModelsForTyped.Contains(m);

                EmitXmlTypedFastPathImpl(w, coreAssembly, full, simple, isNullable: false, inWrite, inRead, inCoreWriter, inCoreReader, hasDictForStream);
                if (!IsExplicitMetadataNullableRoot(coreAssembly, rootRequests, m))
                    EmitXmlTypedFastPathImpl(w, coreAssembly, full, simple, isNullable: true, inWrite, inRead, inCoreWriter, inCoreReader, hasDictForStream);
            }
        }
        using (w.Method("public override global::CoreXml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type)"))
        {
            for (var i = 0; i < models.Count; i++)
                w.WriteLine($"if (type == typeof({FormatTypeNoTupleNames(models[i])})) return __xmlInfo{i}.Value;");
            for (var j = 0; j < rootEntries.Count; j++)
                w.WriteLine($"if (type == typeof({FormatTypeNoTupleNames(rootEntries[j], includeNullable: false)})) return __xmlInfo{models.Count + j}.Value;");
            w.WriteReturn("null");
        }
        }
        w.Builder.Replace("\r\n", "\n");
        return w.ToString();
    }

    private static void EmitXmlTypedFastPathImpl(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        string full,
        string simple,
        bool isNullable,
        bool inWrite,
        bool inRead,
        bool inCoreWriter,
        bool inCoreReader,
        bool hasDictForStream)
    {
        string targetType = isNullable ? full + "?" : full;
        string iface = "global::CoreXml.Internal.IXmlTypedFastPath<" + targetType + ">";
        string writeCoreMethod = isNullable ? "__TrySerializeTypedNullCore_" + simple : "__TrySerializeTypedCore_" + simple;
        string readMethod = isNullable ? "__TryDeserializeTypedNull_" + simple : "__TryDeserializeTyped_" + simple;
        string coreWriteMethod = isNullable ? "__TrySerializeCoreWriterNull_" + simple : "__TrySerializeCoreWriter_" + simple;
        string coreReadMethod = isNullable ? "__TryDeserializeCoreReaderNull_" + simple : "__TryDeserializeCoreReader_" + simple;

        if (inWrite)
        {
            using (w.Method($"bool {iface}.TrySerialize(in {targetType} value, out byte[]? bytes)"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine($"if (!{writeCoreMethod}(in value, ref sb)) {{ bytes = null; return false; }}");
                    w.WriteLine("bytes = sb.ToArray(); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }

            using (w.Method($"bool {iface}.TrySerialize(in {targetType} value, global::System.Buffers.IBufferWriter<byte> destination)"))
            {
                w.WriteThrowIfNull("destination");
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine($"if (!{writeCoreMethod}(in value, ref sb)) return false;");
                    w.WriteLine("sb.CopyTo(destination); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }

            using (w.Method($"bool {iface}.TrySerialize(in {targetType} value, global::System.IO.Stream destination)"))
            {
                w.WriteThrowIfNull("destination");
                if (hasDictForStream)
                    w.WriteLine("if (Options.DictionaryKeyPolicy is not null) return false;");
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine($"if (!{writeCoreMethod}(in value, ref sb)) return false;");
                    w.WriteLine("destination.Write(sb.WrittenSpan); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }

            using (w.Method($"bool {iface}.TrySerializeToString(in {targetType} value, out string? xml)"))
            {
                w.WriteLine("global::CoreXml.Internal.StackBuffer512<byte> __init = default;");
                w.WriteLine($"var sb = {FastUtf8BufferZeroCtorExpr(coreAssembly, "__init.AsSpan()")};");
                using (w.Try())
                {
                    w.WriteLine($"if (!{writeCoreMethod}(in value, ref sb)) {{ xml = null; return false; }}");
                    w.WriteLine("xml = sb.ToUtf16String(); return true;");
                }
                using (w.Finally())
                    w.WriteLine("sb.Dispose();");
            }
        }
        else
        {
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, out byte[]? bytes) {{ bytes = null; return false; }}");
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::System.Buffers.IBufferWriter<byte> destination) => false;");
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::System.IO.Stream destination) => false;");
            w.WriteLine($"bool {iface}.TrySerializeToString(in {targetType} value, out string? xml) {{ xml = null; return false; }}");
        }

        if (inCoreWriter)
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::CoreXml.CoreXmlWriter writer) => {coreWriteMethod}(in value, writer);");
        else
            w.WriteLine($"bool {iface}.TrySerialize(in {targetType} value, global::CoreXml.CoreXmlWriter writer) => false;");

        w.WriteLine($"bool {iface}.SupportsFastDeserialize => {(inRead ? "true;" : "false;")}");

        if (inRead)
            w.WriteLine($"bool {iface}.TryDeserialize(global::System.ReadOnlySpan<byte> xml, out {targetType} value) => {readMethod}(xml, out value);");
        else
            w.WriteLine($"bool {iface}.TryDeserialize(global::System.ReadOnlySpan<byte> xml, out {targetType} value) {{ value = default; return false; }}");

        if (inCoreReader)
            w.WriteLine($"bool {iface}.TryDeserialize(global::CoreXml.CoreXmlReader reader, out {targetType} value) => {coreReadMethod}(reader, out value);");
        else
            w.WriteLine($"bool {iface}.TryDeserialize(global::CoreXml.CoreXmlReader reader, out {targetType} value) {{ value = default; return false; }}");
    }

    private static void AppendValueTupleTypeInfo(SourceWriter w, INamedTypeSymbol model, IAssemblySymbol coreAssembly, int contextPropertyNamingPolicy)
    {
        model = NormalizeTupleNamedType(model);
        string full = ModelSymbolCache.Get(model).FullyQualifiedName;
        var fields = GetValueTupleFields(model);
        string rootLiteral = Literal(GetPolymorphicOrGenericRoot(coreAssembly, model));
        w.Append("{ var __members = new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {");
        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            string fieldXmlName = ResolveGeneratedFieldName(coreAssembly, model, f, isIncluded: true, contextPropertyNamingPolicy);
            string ft = FormatTypeNoTupleNames(f.Type, includeNullable: false);
            w.AppendLine($"new global::CoreXml.Serialization.Metadata.XmlPropertyInfo({Literal(fieldXmlName)}, typeof({ft}), static o => (({full})o).{Escape(f.Name)}, null, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, \"\", false, 0, null, {(MemberNullable(f, f.Type, output: true, model) ? "true" : "false")}, {(MemberNullable(f, f.Type, output: false, model) ? "true" : "false")}),");
        }
        w.Append($"}}; return new global::CoreXml.Serialization.Metadata.XmlTypeInfo<{full}>({rootLiteral}, null, __members, {Literal(GetRootNamespace(coreAssembly, model))}, null, null, null, null, null, static args => new {full}(");
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0) w.Append(", ");
            string castT = FormatTypeNoTupleNames(fields[i].Type, includeNullable: false);
            w.Append($"({castT})args[{i}]!");
        }
        w.Append("), __members, new object?[] {");
        for (int i = 0; i < fields.Length; i++)
        {
            if (i > 0) w.Append(", ");
            w.Append($"default({FormatTypeNoTupleNames(fields[i].Type, includeNullable: false)})");
        }
        w.Append("}, __members); }");
    }

    private static void AppendTypeInfo(SourceWriter w, int modelIndex, INamedTypeSymbol model, IAssemblySymbol coreAssembly, IModuleSymbol module, Compilation compilation, (SemanticModel Model, int Position) binding, bool contextInferClosed, bool contextPreserveInitOnly, int contextPropertyNamingPolicy, List<INamedTypeSymbol> models, bool structural, string? handler, LeafConverterRegistry? leafConverters = null)
    {
        if (!structural && IsCSharpUnion(module, model))
        {
            AppendUnionTypeInfo(w, model, coreAssembly, module);
            return;
        }
        if (!structural && IsGenericValueTupleType(module, model))
        {
            AppendValueTupleTypeInfo(w, model, coreAssembly, contextPropertyNamingPolicy);
            return;
        }
        string? typeConvExpr = ResolveConverterInstantiationExpression(coreAssembly, binding, model, model, out bool hasTypeConverter, out _);
        if (hasTypeConverter && typeConvExpr is not null)
        {
            if (leafConverters is not null && leafConverters.TryGetTypeDirect(model, out var tcEntry) && tcEntry is not null)
                typeConvExpr = tcEntry.AccessExpr;
            string fullType = FormatTypeNoTupleNames(model);
            string converterRootName = Find(coreAssembly, model, Root)?.ConstructorArguments.FirstOrDefault().Value is string explicitRoot
                ? explicitRoot
                : CoreXml.Internal.XmlNameCharacters.EncodeLocalName(model.Name);
            string rootLit = Literal(converterRootName);
            w.Append($"new global::CoreXml.Serialization.Metadata.XmlTypeInfo<{fullType}>({rootLit}, null, global::System.Array.Empty<global::CoreXml.Serialization.Metadata.XmlPropertyInfo>(), {Literal(GetRootNamespace(coreAssembly, model))}).WithConverter({typeConvExpr})");
            return;
        }
        PolymorphicPlan? polyPlan = null;
        if (!structural && IsPolymorphicCandidate(coreAssembly, module, model, contextInferClosed))
            TryAnalyzePolymorphism(coreAssembly, module, compilation, model, contextInferClosed, out polyPlan, out _, out _);
        AppendConcreteBaseTypeInfo(w, modelIndex, model, coreAssembly, module, structural, polyPlan is not null ? null : handler, polyPlan, compilation, binding, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, models, leafConverters);
    }

    private static void AppendConcreteBaseTypeInfo(
        SourceWriter w,
        int modelIndex,
        INamedTypeSymbol model,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        bool structural,
        string? handler,
        PolymorphicPlan? polyPlan = null,
        Compilation? compilation = null,
        (SemanticModel Model, int Position)? binding = null,
        bool contextInferClosed = false,
        bool contextPreserveInitOnly = false,
        int contextPropertyNamingPolicy = 0,
        List<INamedTypeSymbol>? models = null,
        LeafConverterRegistry? leafConverters = null)
    {
        var full = FormatTypeNoTupleNames(model);
        bool isAbstractOrInterface = model.IsAbstract || model.TypeKind == TypeKind.Interface;
        var constructor = structural || isAbstractOrInterface ? null : ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        bool keywordRequired = constructor is not null && !SetsRequiredMembers(constructor);
        int? typeIgnoreCondition = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var properties = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        string rootLiteral = Literal(GetPolymorphicOrGenericRoot(coreAssembly, model));
        if (constructor is not null)
        {
            w.Append("{ var __members = new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {");
        }
        else
        {
            w.Append($"new global::CoreXml.Serialization.Metadata.XmlTypeInfo<{full}>({rootLiteral}, ");
            if (isAbstractOrInterface)
            {
                w.Append("null");
            }
            else if (structural)
            {
                w.Append($"static () => default({full})");
            }
            else
            {
                IMethodSymbol? directCtor = GetDirectZeroOrOutConstructor(coreAssembly, model);
                if (directCtor is not null)
                {
                    bool useUnsafeCtor = NeedsUnsafeConstructorAccessor(model, directCtor, contextPreserveInitOnly);
                    EmitZeroOrOutOnlyFactoryExpression(w, modelIndex, model, directCtor, useUnsafeCtor);
                }
                else
                {
                    w.Append($"static () => new {full}()");
                }
            }
            w.Append(", new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {");
        }
        IParameterSymbol[] ctorInputParams = constructor is null ? [] : GetInputParameters(constructor);
        for (int pIdx = 0; pIdx < properties.Length; pIdx++)
        {
            var p = properties[pIdx];
            var kind = GetKind(coreAssembly, p)!;
            GeneratedChoicePlan? propChoicePlan = null;
            if (string.Equals(kind, "Element", StringComparison.Ordinal))
                TryAnalyzeChoice(coreAssembly, module, model, p, p.Type, out propChoicePlan, out _);
            var name = propChoicePlan is not null ? propChoicePlan.Branches[0].Name : ResolveGeneratedPropertyName(coreAssembly, model, p, contextPropertyNamingPolicy);
            var nsValue = propChoicePlan is not null ? propChoicePlan.Branches[0].NamespaceUri : GetNamespace(coreAssembly, p);
            var pt = FormatTypeNoTupleNames(p.Type, includeNullable: false);
            var castType = FormatTypeForNonNullableGenericOwner(p.OriginalDefinition.Type, p.Type, p.ContainingType);
            var prop = Escape(p.Name);
            var declaringType = FormatTypeNoTupleNames(p.ContainingType);
            var parameter = ctorInputParams.FirstOrDefault(a => string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(a.Type, p.Type));
            bool inputNullable = parameter is null ? MemberNullable(p, p.Type, output: false, model) : MemberNullable(parameter, parameter.Type, output: false, model);
            bool useUnboxGet = structural || (p.ContainingType.IsValueType && p.GetMethod is { IsReadOnly: false });
            string receiverExpr = useUnboxGet ? StructReceiver(p.ContainingType, "o") : "((" + declaringType + ")o)";
            string access = receiverExpr + "." + prop;
            bool unsafeGet = NeedsUnsafeGetter(p);
            string getExpr = unsafeGet
                ? FormatUnsafeAccessorCallTarget(modelIndex, "Get", pIdx, p.ContainingType) + "(" + (p.ContainingType.IsValueType ? "ref " + StructReceiver(p.ContainingType, "o") : receiverExpr) + ")"
                : access;
            bool bound = ConstructorBound(constructor, p);
            bool canSetSlot = GetCreationHandling(coreAssembly, p) != 1 && !bound && HasWritableSetter(coreAssembly, p) &&
                (!p.SetMethod!.IsInitOnly || contextPreserveInitOnly);
            string setExpr;
            if (!canSetSlot)
            {
                setExpr = "null";
            }
            else if (NeedsUnsafeSetterForPropertySlot(p, contextPreserveInitOnly, bound))
            {
                string targetArg = p.ContainingType.IsValueType ? "ref " + StructReceiver(p.ContainingType, "o") : receiverExpr;
                setExpr = "static (o,v) => " + FormatUnsafeAccessorCallTarget(modelIndex, "Set", pIdx, p.ContainingType) + "(" + targetArg + ", (" + castType + ")v!)";
            }
            else
            {
                string setAccess = p.ContainingType.IsValueType ? StructReceiver(p.ContainingType, "o") + "." + prop : access;
                setExpr = "static (o,v) => " + setAccess + " = (" + castType + ")v!";
            }
            bool propRequired = Find(coreAssembly, p, Required) is not null || (keywordRequired && p.IsRequired) || (contextPreserveInitOnly && p.IsRequired);
            w.Append($"new global::CoreXml.Serialization.Metadata.XmlPropertyInfo({Literal(name)}, typeof({pt}), static o => {getExpr}, {setExpr}, global::CoreXml.Serialization.Metadata.XmlMemberKind.{kind}, {Literal(nsValue)}, {(propRequired ? "true" : "false")}, {(Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)}, null, {(MemberNullable(p, p.Type, output: true, model) ? "true" : "false")}, {(inputNullable ? "true" : "false")}");
            int? effCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, p, string.Equals(kind, "Text", StringComparison.Ordinal), propRequired, typeIgnoreCondition);
            if (effCond is { } condition) w.Append($", {ConditionLiteral(condition)}");
            else if (GetCreationHandling(coreAssembly, p) is not null) w.Append(", null");
            if (GetCreationHandling(coreAssembly, p) is { } creation) w.Append($", {CreationLiteral(creation)}");
            w.Append(')');
            if (propChoicePlan is not null && CanEmitChoiceMetadata(coreAssembly))
            {
                AppendChoiceMetadata(w, modelIndex, "P", pIdx, propChoicePlan);
                if (CanEmitDefaultValueMetadata(coreAssembly) && TryFormatDefaultValueExpression(p, p.Type, out _) is { } choiceDefExpr)
                    w.Append($".WithDefaultValue({choiceDefExpr})");
            }
            else
            {
                AppendPropertyArrayAndDefaultMetadata(w, coreAssembly, p, kind);
                if (string.Equals(kind, "Element", StringComparison.Ordinal) && IsUnwrappedElement(coreAssembly, p) && CanEmitUnwrappedCollectionMetadata(coreAssembly))
                    w.Append(".WithUnwrappedCollection()");
                if (string.Equals(kind, "Element", StringComparison.Ordinal) && TryAsyncEnumerable(module, p.Type, out var asyncPropItem))
                    w.Append($".WithAsyncEnumerable<{FormatTypeNoTupleNames(asyncPropItem!)}>()");
                if (leafConverters is not null && leafConverters.TryGetMemberDirect(p, out var propLcEntry) && propLcEntry is not null)
                    w.Append($".WithConverter({propLcEntry.AccessExpr})");
                else if (binding is { } bnd && ResolveConverterInstantiationExpression(coreAssembly, bnd, p, p.Type, out _, out _) is { } propConvExpr)
                    w.Append($".WithConverter({propConvExpr})");
            }
            w.AppendLine(",");
        }
        var allFields = AllMappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        for (int fIdx = 0; fIdx < allFields.Length; fIdx++)
        {
            var field = allFields[fIdx];
            int? fieldIgnoreCond = GetFieldIgnoreCondition(coreAssembly, field, typeIgnoreCondition, out _);
            if (fieldIgnoreCond == 1) continue;
            bool isIncluded = IsExplicitlyIncludedField(coreAssembly, field);
            GeneratedChoicePlan? fieldChoicePlan = null;
            if (isIncluded)
                TryAnalyzeChoice(coreAssembly, module, model, field, field.Type, out fieldChoicePlan, out _);
            string fieldXmlName = fieldChoicePlan is not null ? fieldChoicePlan.Branches[0].Name : ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded, contextPropertyNamingPolicy);
            string fieldXmlNs = fieldChoicePlan is not null ? fieldChoicePlan.Branches[0].NamespaceUri : (isIncluded ? IncludedFieldNamespace(coreAssembly, field) : FieldNamespace(coreAssembly, field));
            string targetExpr = "((" + FormatTypeNoTupleNames(field.ContainingType) + ")o)";
            bool useUnsafeField = isIncluded && NeedsUnsafeField(field);
            string fieldAccess = useUnsafeField
                ? FormatUnsafeAccessorCallTarget(modelIndex, "Field", fIdx, field.ContainingType) + "(" + (field.ContainingType.IsValueType ? "ref " + StructReceiver(field.ContainingType, "o") : targetExpr) + ")"
                : targetExpr + "." + Escape(field.Name);
            string fieldSetAccess = useUnsafeField
                ? fieldAccess
                : (field.ContainingType.IsValueType ? StructReceiver(field.ContainingType, "o") + "." + Escape(field.Name) : fieldAccess);
            string fieldTypeFull = FormatTypeNoTupleNames(field.Type, includeNullable: false);
            string fieldCastType = FormatTypeForNonNullableGenericOwner(field.OriginalDefinition.Type, field.Type, field.ContainingType);
            string fieldSetExpr = field.IsReadOnly
                ? "null"
                : "static (o,v) => " + fieldSetAccess + " = (" + fieldCastType + ")v!";
            w.Append($"new global::CoreXml.Serialization.Metadata.XmlPropertyInfo({Literal(fieldXmlName)}, typeof({fieldTypeFull}), static o => {fieldAccess}, {fieldSetExpr}, global::CoreXml.Serialization.Metadata.XmlMemberKind.Element, {Literal(fieldXmlNs)}, false, 0, null, {(MemberNullable(field, field.Type, output: true, model) ? "true" : "false")}, {(MemberNullable(field, field.Type, output: false, model) ? "true" : "false")}");
            if (fieldIgnoreCond is { } fCond) w.Append($", {ConditionLiteral(fCond)}");
            w.Append(')');
            if (fieldChoicePlan is not null && CanEmitChoiceMetadata(coreAssembly))
            {
                AppendChoiceMetadata(w, modelIndex, "F", fIdx, fieldChoicePlan);
                if (CanEmitDefaultValueMetadata(coreAssembly) && TryFormatDefaultValueExpression(field, field.Type, out _) is { } fChoiceDefExpr)
                    w.Append($".WithDefaultValue({fChoiceDefExpr})");
            }
            else
            {
                AppendFieldArrayAndDefaultMetadata(w, coreAssembly, field);
                if (TryAsyncEnumerable(module, field.Type, out var asyncFieldItem))
                    w.Append($".WithAsyncEnumerable<{FormatTypeNoTupleNames(asyncFieldItem!)}>()");
                if (leafConverters is not null && leafConverters.TryGetMemberDirect(field, out var fieldLcEntry) && fieldLcEntry is not null)
                    w.Append($".WithConverter({fieldLcEntry.AccessExpr})");
                else if (binding is { } fbnd && ResolveConverterInstantiationExpression(coreAssembly, fbnd, field, field.Type, out _, out _) is { } fieldConvExpr)
                    w.Append($".WithConverter({fieldConvExpr})");
            }
            w.AppendLine(",");
        }
        if (constructor is not null)
            w.Append($"}}; return new global::CoreXml.Serialization.Metadata.XmlTypeInfo<{full}>({rootLiteral}, null, __members, ");
        else w.Append("}, ");
        w.Append(Literal(GetRootNamespace(coreAssembly, model)));
        if (handler is not null) w.Append($", {handler}");
        var unmapped = UnmappedAttribute(model, coreAssembly);
        if (!IsScalar(coreAssembly, model) && !TryCollection(module, model, out _, out var unsupported) && !unsupported)
        {
            var callbacks = s_xmlOnCallbackNames.Select(name =>
            {
                var contract = coreAssembly.GetTypeByMetadataName("CoreXml.Serialization.IXmlOn" + name);
                return (Name: name, Implemented: model.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, contract)));
            }).ToArray();
            if (constructor is not null || callbacks.Any(c => c.Implemented) || unmapped is not null)
                foreach (var (Name, Implemented) in callbacks)
                    w.Append($", {(Implemented ? "static o => ((global::CoreXml.Serialization.IXmlOn" + Name + ")o).On" + Name + "()" : "null")}");
        }
        if (unmapped is not null)
            w.Append($", global::CoreXml.XmlUnmappedMemberHandling.{((int)unmapped.ConstructorArguments[0].Value! == 0 ? "Skip" : "Disallow")}");
        else if (constructor is not null) w.Append(", null");
        if (constructor is not null)
        {
            var initializers = Initializers(coreAssembly, model, constructor, contextPreserveInitOnly);
            bool useUnsafeCtor = NeedsUnsafeConstructorAccessor(model, constructor, contextPreserveInitOnly);
            w.Append(", ");
            EmitParameterizedCreatorLambda(w, modelIndex, model, constructor, initializers, properties, useUnsafeCtor);
            w.Append(", new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {");
            foreach (var parameter in ctorInputParams)
                w.Append($"__members[{Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) && SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))}],");
            foreach (var initializer in initializers)
                w.Append($"__members[{Array.FindIndex(properties, p => SymbolEqualityComparer.Default.Equals(p, initializer))}],");
            w.Append("}, new object?[] {");
            w.Append(string.Join(", ", ctorInputParams.Select(ConstructorDefault)
                .Concat(initializers.Select(p => "default(" + FormatTypeNoTupleNames(p.Type, includeNullable: false) + ")"))));
            w.Append("}, new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {");
            foreach (var parameter in ctorInputParams.Where(p => !p.HasExplicitDefaultValue))
                w.Append($"__members[{Array.FindIndex(properties, p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) && SymbolEqualityComparer.Default.Equals(p.Type, parameter.Type))}],");
            w.Append('}');
        }
        w.Append(')');
        var extMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).ExtensionDataMembers;
        if (extMembers.Length == 1)
            AppendWithExtensionData(w, modelIndex, extMembers[0]);
        var nsMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).NamespaceDeclarationsMembers;
        if (nsMembers.Length == 1)
            AppendWithNamespaceDeclarations(w, modelIndex, nsMembers[0]);
        var mixedMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers;
        if (mixedMembers.Length == 1)
            AppendWithMixedContent(w, coreAssembly, modelIndex, mixedMembers[0]);
        AppendWildcardMembers(w, coreAssembly, model);
        if (polyPlan is not null && compilation is not null && models is not null)
            AppendPolymorphicDerivedTypes(w, polyPlan, coreAssembly, module, compilation, binding, contextInferClosed, contextPreserveInitOnly, contextPropertyNamingPolicy, models);
        if (constructor is not null) w.Append("; }");
    }

    private static bool MemberNullable(ISymbol member, ITypeSymbol type, bool output, INamedTypeSymbol? ownerType = null)
    {
        if (!type.IsReferenceType && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) return false;
        IEnumerable<AttributeData> attributes = member.GetAttributes();
        if (member is IPropertySymbol property)
        {
            if (output ? property.GetMethod is null : property.SetMethod is null) return true;
            attributes = attributes.Concat(output ? property.GetMethod!.GetReturnTypeAttributes() : property.SetMethod!.Parameters.Last().GetAttributes());
        }
        // C# moves property flow attributes onto accessor parameters when emitting PE metadata.
        string notNullName = output ? "NotNullAttribute" : "DisallowNullAttribute";
        string maybeNullName = output ? "MaybeNullAttribute" : "AllowNullAttribute";
        bool sawMaybeNull = false;
        foreach (var a in attributes)
        {
            if (BindingCache.HasMetadataName(a.AttributeClass, "System.Diagnostics.CodeAnalysis", notNullName)) return false;
            if (BindingCache.HasMetadataName(a.AttributeClass, "System.Diagnostics.CodeAnalysis", maybeNullName)) sawMaybeNull = true;
        }
        if (sawMaybeNull) return true;

        // Closed generic models share one XmlTypeInfo<Box<T>> across Box<string> and Box<string?> call sites.
        // Inspect the member's uninstantiated type on ownerType.OriginalDefinition so call-site type-argument
        // nullability never leaks into the shared type metadata, matching CLR/Reflection deterministically.
        if (ownerType is { IsGenericType: true })
        {
            ITypeSymbol? uninstantiated = TryGetUninstantiatedMemberType(ownerType, member);
            if (uninstantiated is not null)
            {
                if (uninstantiated is ITypeParameterSymbol uninstTp)
                {
                    if (uninstantiated.NullableAnnotation == NullableAnnotation.Annotated)
                        return true;
                    return !IsNonNullableTypeParameter(uninstTp);
                }
                return uninstantiated.NullableAnnotation != NullableAnnotation.NotAnnotated;
            }
        }

        if (type.NullableAnnotation == NullableAnnotation.NotAnnotated) return false;
        if (type.NullableAnnotation == NullableAnnotation.Annotated) return true;
        ITypeSymbol? originalType = member.OriginalDefinition switch
        {
            IPropertySymbol origProp => origProp.Type,
            IFieldSymbol origField => origField.Type,
            IParameterSymbol origParam => origParam.Type,
            _ => null
        };
        if (originalType is ITypeParameterSymbol tp)
        {
            if (originalType.NullableAnnotation == NullableAnnotation.Annotated)
                return true;
            if (IsNonNullableTypeParameter(tp))
                return false;
        }
        return true;
    }

    private static ITypeSymbol? TryGetUninstantiatedMemberType(INamedTypeSymbol ownerType, ISymbol member)
    {
        if (member is IParameterSymbol)
            return ((IParameterSymbol)member.OriginalDefinition).Type;

        INamedTypeSymbol? memberDeclOrig = member.ContainingType?.OriginalDefinition;
        if (memberDeclOrig is null)
            return null;

        for (INamedTypeSymbol? cur = ownerType.OriginalDefinition; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, memberDeclOrig))
            {
                foreach (ISymbol candidate in cur.GetMembers(member.Name))
                {
                    if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, member.OriginalDefinition))
                    {
                        return candidate switch
                        {
                            IPropertySymbol prop => prop.Type,
                            IFieldSymbol field => field.Type,
                            _ => null
                        };
                    }
                }
                break;
            }
        }
        return null;
    }

    private static bool IsNonNullableTypeParameter(ITypeParameterSymbol tp) =>
        IsNonNullableTypeParameterCore(tp, visited: null);

    private static List<INamedTypeSymbol> FilterAnnotatedGenericFastModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null,
        Dictionary<INamedTypeSymbol, string>? bailoutReasons = null)
    {
        if (models.Count == 0)
            return models;
        var allowed = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        bool changed = false;
        foreach (var model in models)
        {
            if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    if (HasAnnotatedGenericModelType(module, up.Cases[ci].CaseType))
                    {
                        allowed.Remove(model);
                        if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                            bailoutReasons[model] = "union case uses an XML-annotated generic model type";
                        changed = true;
                        break;
                    }
                }
                continue;
            }
            if (IsAbstractOrInterface(model)) continue;
            foreach (var p in Properties(model))
            {
                if (GetKind(coreAssembly, p) is null)
                    continue;
                if (HasAnnotatedGenericModelType(module, p.Type))
                {
                    allowed.Remove(model);
                    if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                        bailoutReasons[model] = $"property '{p.Name}' uses an XML-annotated generic model type";
                    changed = true;
                    break;
                }
            }
            if (!allowed.Contains(model)) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly: false, contextPropertyNamingPolicy: 0))
            {
                if (!elem.IsChoice && !elem.HasComplexArrayRules) continue;
                var extraLeaves = new List<ITypeSymbol>(2);
                CollectFastMemberLeafTypes(coreAssembly, module, elem, extraLeaves);
                bool hit = false;
                for (int li = 0; li < extraLeaves.Count; li++)
                {
                    if (HasAnnotatedGenericModelType(module, extraLeaves[li])) { hit = true; break; }
                }
                if (hit)
                {
                    allowed.Remove(model);
                    if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                        bailoutReasons[model] = $"member '{elem.Symbol.Name}' uses an XML-annotated generic model type";
                    changed = true;
                    break;
                }
            }
            if (!allowed.Contains(model)) continue;
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
            foreach (var f in GetFastFieldsForModel(coreAssembly, model))
            {
                if (!IsGenericValueTupleMetadataName(model) && GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1)
                    continue;
                if (HasAnnotatedGenericModelType(module, f.Type))
                {
                    allowed.Remove(model);
                    if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                        bailoutReasons[model] = $"field '{f.Name}' uses an XML-annotated generic model type";
                    changed = true;
                    break;
                }
            }
        }
        if (!changed)
            return models;

        while (changed)
        {
            changed = false;
            foreach (var model in allowed.ToArray())
            {
                bool removed = false;
                if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
                {
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                    {
                        var leaves = new List<ITypeSymbol>(1);
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                        for (int li = 0; li < leaves.Count; li++)
                        {
                            if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawNm)
                            {
                                var nm = NormalizeTupleNamedType(rawNm);
                                if (IsFastEligibleModelKind(coreAssembly, module, nm) &&
                                    !IsReadSupportedScalarOrEnum(coreAssembly, nm) && !allowed.Contains(nm))
                                {
                                    allowed.Remove(model);
                                    if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                                        bailoutReasons[model] = FormatCascadedBailoutReason(nm, bailoutReasons);
                                    changed = true;
                                    removed = true;
                                    break;
                                }
                            }
                        }
                        if (removed) break;
                    }
                    continue;
                }
                if (polyPlans is not null && polyPlans.TryGetValue(model, out var pp))
                {
                    for (int pi = 0; pi < pp.DerivedEntries.Length; pi++)
                    {
                        var derivedType = pp.DerivedEntries[pi].DerivedType;
                        if (!allowed.Contains(derivedType))
                        {
                            allowed.Remove(model);
                            if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                                bailoutReasons[model] = FormatCascadedBailoutReason(derivedType, bailoutReasons);
                            changed = true;
                            removed = true;
                            break;
                        }
                    }
                    if (removed) continue;
                }
                if (IsAbstractOrInterface(model)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly: false, contextPropertyNamingPolicy: 0))
                {
                    if (elem.IsLeafConverter) continue;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        var nested = UnwrapNullable(coreAssembly, leaves[li]);
                        if (nested is INamedTypeSymbol rawNm)
                        {
                            var nm = NormalizeTupleNamedType(rawNm);
                            if (IsFastEligibleModelKind(coreAssembly, module, nm) &&
                                !IsReadSupportedScalarOrEnum(coreAssembly, nm) && !allowed.Contains(nm))
                            {
                                allowed.Remove(model);
                                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(model))
                                    bailoutReasons[model] = FormatCascadedBailoutReason(nm, bailoutReasons);
                                changed = true;
                                removed = true;
                                break;
                            }
                        }
                    }
                    if (removed) break;
                }
            }
        }
        return [.. models.Where(m => allowed.Contains(m))];
    }

    private static int FindTopLevelComma(string text, int startIndex)
    {
        int depth = 0;
        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '<') depth++;
            else if (c == '>') depth--;
            else if (c == ',' && depth == 0) return i;
        }
        return -1;
    }

    private static void EmitCollectionDynamicDependencies(SourceWriter w, IEnumerable<string> collectionSet)
    {
        foreach (var collection in collectionSet)
        {
            if (collection.StartsWith(ImmutableSortedSetPrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableArrayPrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableListPrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableHashSetPrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableQueuePrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableStackPrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableDictionaryPrefix, StringComparison.Ordinal) ||
                collection.StartsWith(ImmutableSortedDictionaryPrefix, StringComparison.Ordinal)) continue;
            if (collection.StartsWith(FrozenSetPrefix, StringComparison.Ordinal))
            {
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties, typeof({collection}))");
                continue;
            }
            if (collection.StartsWith(FrozenDictionaryPrefix, StringComparison.Ordinal))
            {
                int argStart = FrozenDictionaryPrefix.Length;
                int argLen = collection.Length - argStart;
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties, typeof({collection}))");
                w.WriteLine($"[global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties, typeof(global::System.Collections.Generic.KeyValuePair<{collection.AsSpan(argStart, argLen)}))]");
                continue;
            }
            if (collection.StartsWith(ReadOnlyCollectionPrefix, StringComparison.Ordinal))
            {
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties, typeof({collection}))");
                continue;
            }
            w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof({collection}))");
            if (collection.StartsWith("global::System.Collections.Generic.LinkedList<", StringComparison.Ordinal))
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"AddLast\", typeof({collection}))");
            if (collection.StartsWith("global::System.Collections.Generic.HashSet<", StringComparison.Ordinal) ||
                collection.StartsWith("global::System.Collections.Generic.SortedSet<", StringComparison.Ordinal))
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Add\", typeof({collection}))");
            if (collection.StartsWith("global::System.Collections.Generic.Queue<", StringComparison.Ordinal))
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Enqueue\", typeof({collection}))");
            if (collection.StartsWith("global::System.Collections.Generic.Stack<", StringComparison.Ordinal))
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Push\", typeof({collection}))");
            if (collection.StartsWith("global::System.Collections.Concurrent.ConcurrentQueue<", StringComparison.Ordinal))
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Enqueue\", typeof({collection}))");
            if (collection.StartsWith("global::System.Collections.Concurrent.ConcurrentStack<", StringComparison.Ordinal))
                w.WriteAttribute($"global::System.Diagnostics.CodeAnalysis.DynamicDependency(\"Push\", typeof({collection}))");
        }
    }

    private static void EmitCollectionRootingBody(SourceWriter w, IEnumerable<string> collectionSet)
    {
        foreach (var collection in collectionSet)
        {
            var immutablePrefix = collection.StartsWith(ImmutableSortedSetPrefix, StringComparison.Ordinal) ? ImmutableSortedSetPrefix :
                collection.StartsWith(ImmutableArrayPrefix, StringComparison.Ordinal) ? ImmutableArrayPrefix :
                collection.StartsWith(ImmutableListPrefix, StringComparison.Ordinal) ? ImmutableListPrefix :
                collection.StartsWith(ImmutableHashSetPrefix, StringComparison.Ordinal) ? ImmutableHashSetPrefix :
                collection.StartsWith(ImmutableQueuePrefix, StringComparison.Ordinal) ? ImmutableQueuePrefix :
                collection.StartsWith(ImmutableStackPrefix, StringComparison.Ordinal) ? ImmutableStackPrefix : null;
            if (immutablePrefix is not null)
            {
                int argStart = immutablePrefix.Length;
                int argLen = collection.Length - argStart;
                var args = collection.AsSpan(argStart, argLen);
                w.WriteLine($"{immutablePrefix.AsSpan(0, argStart - 1)}.CreateRange<{args}(new global::System.Collections.Generic.List<{args}());");
                continue;
            }
            var dictionaryPrefix = collection.StartsWith(ImmutableSortedDictionaryPrefix, StringComparison.Ordinal) ? ImmutableSortedDictionaryPrefix :
                collection.StartsWith(ImmutableDictionaryPrefix, StringComparison.Ordinal) ? ImmutableDictionaryPrefix : null;
            if (dictionaryPrefix is not null)
            {
                int argStart = dictionaryPrefix.Length;
                int argLen = collection.Length - argStart;
                var args = collection.AsSpan(argStart, argLen);
                string dictType = string.Equals(dictionaryPrefix, ImmutableSortedDictionaryPrefix, StringComparison.Ordinal) ? "SortedDictionary" : "Dictionary";
                w.WriteLine($"{dictionaryPrefix.AsSpan(0, argStart - 1)}.CreateRange<{args}(new global::System.Collections.Generic.{dictType}<{args}());");
                continue;
            }
            if (collection.StartsWith(FrozenSetPrefix, StringComparison.Ordinal))
            {
                int argStart = FrozenSetPrefix.Length;
                int argLen = collection.Length - argStart;
                var args = collection.AsSpan(argStart, argLen);
                w.WriteLine($"_ = {collection}.Empty;");
                w.WriteLine($"global::System.Collections.Frozen.FrozenSet.ToFrozenSet<{args}(new global::System.Collections.Generic.List<{args}(), default(global::System.Collections.Generic.IEqualityComparer<{args}));");
                continue;
            }
            if (collection.StartsWith(FrozenDictionaryPrefix, StringComparison.Ordinal))
            {
                int argStart = FrozenDictionaryPrefix.Length;
                int argLen = collection.Length - argStart;
                var args = collection.AsSpan(argStart, argLen);
                int comma = FindTopLevelComma(collection, argStart);
                string keyType = comma > argStart ? collection[argStart..comma].Trim() : "string";
                w.WriteLine($"_ = {collection}.Empty;");
                w.WriteLine($"foreach (var __p in (global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<{args}>)global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary<{args}(new global::System.Collections.Generic.Dictionary<{args}(), default(global::System.Collections.Generic.IEqualityComparer<{keyType}>))) {{ _ = __p.Key; _ = __p.Value; }}");
                continue;
            }
            if (collection.StartsWith(ReadOnlyCollectionPrefix, StringComparison.Ordinal))
            {
                int argStart = ReadOnlyCollectionPrefix.Length;
                int argLen = collection.Length - argStart;
                w.WriteLine($"_ = {collection}.Empty;");
                w.WriteLine($"_ = new {collection}(new global::System.Collections.Generic.List<{collection.AsSpan(argStart, argLen)}());");
                continue;
            }
            string callSuffix = collection.StartsWith("global::System.Collections.Generic.LinkedList<", StringComparison.Ordinal) ? "().AddLast(value: default!);"
                : (collection.StartsWith("global::System.Collections.Generic.HashSet<", StringComparison.Ordinal) || collection.StartsWith("global::System.Collections.Generic.SortedSet<", StringComparison.Ordinal)) ? "().Add(default!);"
                : collection.StartsWith("global::System.Collections.Generic.Queue<", StringComparison.Ordinal) ? "().Enqueue(default!);"
                : collection.StartsWith("global::System.Collections.Generic.Stack<", StringComparison.Ordinal) ? "().Push(default!);"
                : collection.StartsWith("global::System.Collections.Concurrent.ConcurrentQueue<", StringComparison.Ordinal) ? "().Enqueue(default!);"
                : collection.StartsWith("global::System.Collections.Concurrent.ConcurrentStack<", StringComparison.Ordinal) ? "().Push(default!);"
                : "();";
            w.WriteLine($"new {collection}{callSuffix}");
        }
    }

    private static void EmitFastReadCollectionHelpers(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> readModels,
        List<ITypeSymbol> fastReadRoots,
        List<ITypeSymbol> rootEntries,
        Dictionary<ITypeSymbol, int> rootRequests,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? activePolyReadPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? activeUnionReadPlans = null)
    {
        bool needCollection = false;
        bool needHashSet = false;
        bool needImmutableArray = false;
        bool needAsImmutableArray = false;
        bool needReadOnlyCollection = false;
        bool needFrozenSet = false;
        bool needFrozenDictionary = false;
        bool needImmutableDictionary = false;
        var readSet = new HashSet<INamedTypeSymbol>(readModels, SymbolEqualityComparer.Default);
        HashSet<INamedTypeSymbol>? coreReadSet = CanEmitTryDeserializeCoreReader(coreAssembly)
            ? new HashSet<INamedTypeSymbol>(ComputeCoreReaderEligibleModels(coreAssembly, module, readModels, contextPreserveInitOnly, contextPropertyNamingPolicy, contextType, activePolyReadPlans, activeUnionReadPlans), SymbolEqualityComparer.Default)
            : null;
        var coreReadRoots = coreReadSet is not null
            ? ComputeCoreReadRootEntries(coreAssembly, module, rootEntries, rootRequests, coreReadSet, contextType)
            : [];

        void ScanCollection(ITypeSymbol type, bool inCoreReader, bool needsMatSeq, int depth = 0, bool forceListToImm = false)
        {
            if (depth > MaxNestedFastDictionaryValueDepth + 5)
                return;
            if (TryClassifyFastDictionary(coreAssembly, module, type, out var dictKind, out var dictValType))
            {
                if (dictKind == FastDictionaryKind.FrozenDictionary)
                    needFrozenDictionary = true;
                else if (dictKind == FastDictionaryKind.ImmutableDictionary)
                    needImmutableDictionary = true;
                ScanCollection(dictValType, inCoreReader, needsMatSeq, depth + 1, forceListToImm);
                return;
            }
            if (!TryClassifyFastCollection(coreAssembly, module, type, out var colKind, out var itemType))
                return;
            if (colKind == FastCollectionKind.ObjectModelCollection)
                needCollection = true;
            else if (colKind == FastCollectionKind.HashSet)
                needHashSet = true;
            else if (colKind == FastCollectionKind.ReadOnlyCollection)
                needReadOnlyCollection = true;
            else if (colKind == FastCollectionKind.FrozenSet)
                needFrozenSet = true;
            else if (colKind == FastCollectionKind.ImmutableArray)
            {
                var itemNamed = UnwrapNullable(coreAssembly, itemType);
                var itemNorm = itemNamed is INamedTypeSymbol rawNn ? NormalizeTupleNamedType(rawNn) : null;
                bool isNestedPending = itemNorm is not null && IsFastEligibleModelKind(coreAssembly, module, itemNorm) && readSet.Contains(itemNorm);
                if (isNestedPending && !forceListToImm)
                    needAsImmutableArray = true;
                if (!isNestedPending || inCoreReader || needsMatSeq || forceListToImm)
                    needImmutableArray = true;
            }
            ScanCollection(itemType, inCoreReader, needsMatSeq, depth + 1, forceListToImm);
        }

        foreach (var m in readModels)
        {
            if (activeUnionReadPlans is not null && activeUnionReadPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                    ScanCollection(up.Cases[ci].NonNullCaseType, inCoreReader: true, needsMatSeq: false, forceListToImm: true);
                continue;
            }
            if (IsAbstractOrInterface(m))
                continue;
            bool inCore = coreReadSet is not null && coreReadSet.Contains(m);
            bool modelNeedsMatSeq = ModelNeedsInterleavedMatSeq(coreAssembly, module, m, readSet, contextPreserveInitOnly, contextPropertyNamingPolicy);
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.IsIgnoredWhenReading || elem.IsLeafConverter)
                    continue;
                if (elem.ChoicePlan is { } cp)
                {
                    if (cp.IsCollection)
                        ScanCollection(elem.Type, inCore, modelNeedsMatSeq, forceListToImm: true);
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                        ScanCollection(cp.Branches[bi].BranchType, inCore, modelNeedsMatSeq, forceListToImm: true);
                    continue;
                }
                if (elem.HasComplexArrayRules)
                {
                    ScanCollection(elem.Type, inCore, modelNeedsMatSeq, forceListToImm: true);
                    for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                        if (elem.ArrayItemRules[ri].ItemType is { } rt)
                            ScanCollection(rt, inCore, modelNeedsMatSeq, forceListToImm: true);
                    continue;
                }
                ScanCollection(elem.Type, inCore, modelNeedsMatSeq);
            }
        }
        var coreReadRootSet = new HashSet<ITypeSymbol>(coreReadRoots, SymbolEqualityComparer.Default);
        foreach (var rootType in fastReadRoots)
            ScanCollection(rootType, coreReadRootSet.Contains(rootType), needsMatSeq: false);
        foreach (var rootType in coreReadRoots)
            ScanCollection(rootType, inCoreReader: true, needsMatSeq: false);

        if (needCollection)
            w.WriteLine("private static global::System.Collections.ObjectModel.Collection<T> __ToCollection<T>(global::System.Collections.Generic.List<T> items) => new(items);");
        if (needHashSet)
            w.WriteLine("private static global::System.Collections.Generic.HashSet<T> __ToHashSet<T>(global::System.Collections.Generic.List<T> items) => new(items);");
        if (needReadOnlyCollection)
            w.WriteLine("private static global::System.Collections.ObjectModel.ReadOnlyCollection<T> __ToReadOnlyCollection<T>(global::System.Collections.Generic.List<T> items) => items.Count == 0 ? global::System.Collections.ObjectModel.ReadOnlyCollection<T>.Empty : new(items);");
        if (needFrozenSet)
            w.WriteLine("private static global::System.Collections.Frozen.FrozenSet<T> __ToFrozenSet<T>(global::System.Collections.Generic.List<T> items) => items.Count == 0 ? global::System.Collections.Frozen.FrozenSet<T>.Empty : global::System.Collections.Frozen.FrozenSet.ToFrozenSet(items);");
        if (needFrozenDictionary)
            w.WriteLine("private static global::System.Collections.Frozen.FrozenDictionary<string, T> __ToFrozenDictionary<T>(global::System.Collections.Generic.Dictionary<string, T> items) => items.Count == 0 ? global::System.Collections.Frozen.FrozenDictionary<string, T>.Empty : global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(items);");
        if (needImmutableDictionary)
            w.WriteLine("private static global::System.Collections.Immutable.ImmutableDictionary<string, T> __ToImmutableDictionary<T>(global::System.Collections.Generic.Dictionary<string, T> items) => items.Count == 0 ? global::System.Collections.Immutable.ImmutableDictionary<string, T>.Empty : global::System.Collections.Immutable.ImmutableDictionary.CreateRange(items);");
        if (needImmutableArray || needAsImmutableArray)
        {
            bool useMarshal = CanUseImmutableCollectionsMarshal(module);
            if (needImmutableArray)
            {
                w.WriteLine(useMarshal
                    ? "private static global::System.Collections.Immutable.ImmutableArray<T> __ToImmutableArray<T>(global::System.Collections.Generic.List<T> items) => items.Count == 0 ? global::System.Collections.Immutable.ImmutableArray<T>.Empty : global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(items.ToArray());"
                    : "private static global::System.Collections.Immutable.ImmutableArray<T> __ToImmutableArray<T>(global::System.Collections.Generic.List<T> items) => items.Count == 0 ? global::System.Collections.Immutable.ImmutableArray<T>.Empty : global::System.Collections.Immutable.ImmutableArray.CreateRange(items);");
            }
            if (needAsImmutableArray)
            {
                w.WriteLine(useMarshal
                    ? "private static global::System.Collections.Immutable.ImmutableArray<T> __AsImmutableArray<T>(T[] items) => items.Length == 0 ? global::System.Collections.Immutable.ImmutableArray<T>.Empty : global::System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(items);"
                    : "private static global::System.Collections.Immutable.ImmutableArray<T> __AsImmutableArray<T>(T[] items) => items.Length == 0 ? global::System.Collections.Immutable.ImmutableArray<T>.Empty : global::System.Collections.Immutable.ImmutableArray.CreateRange(items);");
            }
        }
    }

    private static bool HasAnnotatedGenericModelType(IModuleSymbol module, ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr)
            return HasAnnotatedGenericModelType(module, arr.ElementType);
        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            bool isCollection = TryClassifyNamedCollectionType(module, named, out _) ||
                TryClassifyNamedDictionaryType(module, named, out _);
            var typeArgs = named.TypeArguments;
            var anns = named.TypeArgumentNullableAnnotations;
            for (int i = 0; i < typeArgs.Length; i++)
            {
                ITypeSymbol arg = typeArgs[i];
                NullableAnnotation ann = i < anns.Length ? anns[i] : arg.NullableAnnotation;
                if (!isCollection && arg.IsReferenceType && ann == NullableAnnotation.Annotated)
                    return true;
                if (HasAnnotatedGenericModelType(module, arg))
                    return true;
            }
        }
        return false;
    }

    private static bool IsNonNullableTypeParameterCore(ITypeParameterSymbol tp, HashSet<ITypeParameterSymbol>? visited)
    {
        if (tp.HasNotNullConstraint || tp.HasValueTypeConstraint)
            return true;
        if (tp.HasReferenceTypeConstraint && tp.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated)
            return true;

        var constraints = tp.ConstraintTypes;
        if (constraints.Length == 0)
            return false;

        visited ??= [with(SymbolEqualityComparer.Default)];
        if (!visited.Add(tp))
            return false;

        var annotations = tp.ConstraintNullableAnnotations;
        for (int i = 0; i < constraints.Length; i++)
        {
            ITypeSymbol constraint = constraints[i];
            NullableAnnotation ann = i < annotations.Length ? annotations[i] : constraint.NullableAnnotation;
            if (constraint is ITypeParameterSymbol constraintTp)
            {
                if (ann != NullableAnnotation.Annotated && IsNonNullableTypeParameterCore(constraintTp, visited))
                    return true;
            }
            else if (constraint.IsValueType || ann == NullableAnnotation.NotAnnotated)
            {
                return true;
            }
        }

        return false;
    }

    private static string? ConstructorDefault(IParameterSymbol parameter)
    {
        string type = FormatTypeNoTupleNames(parameter.Type, includeNullable: false);
        if (!parameter.HasExplicitDefaultValue || parameter.ExplicitDefaultValue is null) return "default(" + type + ")";
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string? value = parameter.ExplicitDefaultValue switch
        {
            string text => Literal(text),
            char character => SymbolDisplay.FormatLiteral(character, true),
            bool flag => flag ? "true" : "false",
            float number => "global::System.BitConverter.Int32BitsToSingle(" + BitConverter.SingleToInt32Bits(number).ToString(culture) + ")",
            double number => "global::System.BitConverter.Int64BitsToDouble(" + BitConverter.DoubleToInt64Bits(number).ToString(culture) + "L)",
            decimal number => Decimal(number),
            DateTime date when date.Kind == DateTimeKind.Unspecified => "new global::System.DateTime(" + date.Ticks.ToString(culture) + "L)",
            sbyte or byte or short or ushort or int or uint or long or ulong => Convert.ToString(parameter.ExplicitDefaultValue, culture),
            _ => null
        };
        return value is null ? null : "(" + type + ")(" + value + ")";

        string Decimal(decimal number)
        {
            var bits = decimal.GetBits(number);
            return "new decimal(" + string.Join(", ", bits.Take(3).Select(n => n.ToString(culture))) + ", " +
                (bits[3] < 0 ? "true" : "false") + ", (byte)" + ((bits[3] >> 16) & 255).ToString(culture) + ")";
        }
    }

    private static AttributeData? UnmappedAttribute(INamedTypeSymbol model, IAssemblySymbol coreAssembly) =>
        ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).UnmappedAttribute;

    private static int? GetCreationHandling(IAssemblySymbol coreAssembly, IPropertySymbol property) =>
        PropertyFactsCache.Get(property, coreAssembly).CreationHandling;

    private static string CreationLiteral(int value) =>
        "global::CoreXml.Serialization.XmlObjectCreationHandling." + (value == 0 ? "Replace" : "Populate");

    private static int? GetIgnoreCondition(IAssemblySymbol coreAssembly, IPropertySymbol property) =>
        PropertyFactsCache.Get(property, coreAssembly).IgnoreCondition;

    private static string ConditionLiteral(int condition) => "global::CoreXml.Serialization.XmlIgnoreCondition." + (condition switch
    {
        0 => "Never",
        1 => "Always",
        2 => "WhenWritingDefault",
        3 => "WhenWritingNull",
        4 => "WhenWriting",
        5 => "WhenReading",
        _ => throw new ArgumentOutOfRangeException(nameof(condition))
    });

    private static string? GetKind(IAssemblySymbol coreAssembly, IPropertySymbol p) =>
        PropertyFactsCache.Get(p, coreAssembly).Kind;

    private static AttributeData? Find(IAssemblySymbol coreAssembly, ISymbol symbol, string name)
    {
        if (symbol is IPropertySymbol prop)
        {
            var pf = PropertyFactsCache.Get(prop, coreAssembly);
            if (string.Equals(name, Element, StringComparison.Ordinal)) return pf.ElementAttr;
            if (string.Equals(name, Attribute, StringComparison.Ordinal)) return pf.AttributeAttr;
            if (string.Equals(name, Text, StringComparison.Ordinal)) return pf.TextAttr;
            if (string.Equals(name, Ignore, StringComparison.Ordinal)) return pf.IgnoreAttr;
            if (string.Equals(name, Required, StringComparison.Ordinal)) return pf.RequiredAttr;
            if (string.Equals(name, PropertyOrder, StringComparison.Ordinal)) return pf.OrderAttr;
            if (string.Equals(name, ArrayItem, StringComparison.Ordinal)) return pf.ArrayItemAttr;
            if (string.Equals(name, "CoreXml.Serialization.XmlObjectCreationHandlingAttribute", StringComparison.Ordinal)) return pf.CreationHandlingAttr;
        }
        var contract = CoreAssemblyCache.Get(coreAssembly).GetType(name);
        if (contract is null) return null;
        for (ISymbol? current = symbol; current is not null; current = current switch
        {
            IPropertySymbol { OverriddenProperty: not null } property => property.OverriddenProperty,
            INamedTypeSymbol { BaseType: not null } type => type.BaseType,
            _ => null
        })
            if (current.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, contract)) is { } attribute) return attribute;
        return null;
    }

    private static string GetRoot(IAssemblySymbol coreAssembly, INamedTypeSymbol t) =>
        ModelSymbolCache.Get(t).GetCoreFacts(coreAssembly).RootName;

    private static string GetRootNamespace(IAssemblySymbol coreAssembly, INamedTypeSymbol t) =>
        ModelSymbolCache.Get(t).GetCoreFacts(coreAssembly).RootNamespace;

    private static string GetMemberName(IAssemblySymbol coreAssembly, IPropertySymbol p) =>
        PropertyFactsCache.Get(p, coreAssembly).MemberName;

    private static string GetNamespace(IAssemblySymbol coreAssembly, IPropertySymbol p) =>
        PropertyFactsCache.Get(p, coreAssembly).Namespace;

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, true);
    private static string SafeHint(INamedTypeSymbol type) => ModelSymbolCache.Get(type).SafeHint;
    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
