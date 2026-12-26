using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string PolymorphicAttributeName = "CoreXml.Serialization.XmlPolymorphicAttribute";
    private const string DerivedTypeAttributeName = "CoreXml.Serialization.XmlDerivedTypeAttribute";
    private const string RuntimeIsClosedTypeAttribute = "System.Runtime.CompilerServices.IsClosedTypeAttribute";

    private static readonly PropertyInfo? s_typeSymbolIsClosedProperty =
        typeof(ITypeSymbol).GetProperty("IsClosed", BindingFlags.Instance | BindingFlags.Public);

    private static readonly MethodInfo? s_typeSymbolGetClosedDerivedTypeInfoMethod =
        typeof(ITypeSymbol).GetMethod("GetClosedDerivedTypeInfo", BindingFlags.Instance | BindingFlags.Public, null, [typeof(CancellationToken)], null);

    private static readonly PropertyInfo? s_closedDerivedTypesProperty =
        s_typeSymbolGetClosedDerivedTypeInfoMethod?.ReturnType.GetProperty("ClosedDerivedTypes", BindingFlags.Instance | BindingFlags.Public);

    private sealed class PolymorphicDerivedEntry
    {
        public PolymorphicDerivedEntry(INamedTypeSymbol derivedType, string token)
        {
            DerivedType = derivedType;
            Token = token;
        }

        public INamedTypeSymbol DerivedType { get; }
        public string Token { get; }
    }

    private sealed class PolymorphicPlan
    {
        public PolymorphicPlan(
            INamedTypeSymbol baseType,
            PolymorphicDerivedEntry[] derivedEntries,
            bool warnRedundantClosedInference)
        {
            BaseType = baseType;
            DerivedEntries = derivedEntries;
            WarnRedundantClosedInference = warnRedundantClosedInference;
        }

        public INamedTypeSymbol BaseType { get; }
        public PolymorphicDerivedEntry[] DerivedEntries { get; }
        public bool WarnRedundantClosedInference { get; }
    }

    private static bool ContextInfersClosedPolymorphism(AttributeData[] settings) =>
        settings.SelectMany(s => s.NamedArguments)
            .Any(a => string.Equals(a.Key, "InferClosedTypePolymorphism", StringComparison.Ordinal) && a.Value.Value is true);

    private static bool? GetPerTypeInferClosed(IAssemblySymbol coreAssembly, INamedTypeSymbol type)
    {
        INamedTypeSymbol? attrType = CoreAssemblyCache.Get(coreAssembly).GetType(PolymorphicAttributeName);
        if (attrType is null)
            return null;

        AttributeData? polyAttr = null;
        var attrs = type.GetAttributes();
        for (int i = 0; i < attrs.Length; i++)
        {
            if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, attrType))
            {
                polyAttr = attrs[i];
                break;
            }
        }
        if (polyAttr is null)
            return null;

        foreach (KeyValuePair<string, TypedConstant> arg in polyAttr.NamedArguments)
        {
            if (string.Equals(arg.Key, "InferClosedTypePolymorphism", StringComparison.Ordinal) &&
                arg.Value.Value is bool flag)
            {
                return flag;
            }
        }
        return null;
    }

    private static AttributeData[] GetExplicitDerivedAttributes(IAssemblySymbol coreAssembly, INamedTypeSymbol type, string metadataName)
    {
        INamedTypeSymbol? attrType = CoreAssemblyCache.Get(coreAssembly).GetType(metadataName);
        if (attrType is null)
            return Array.Empty<AttributeData>();

        var attrs = type.GetAttributes();
        List<AttributeData>? matches = null;
        for (int i = 0; i < attrs.Length; i++)
        {
            if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, attrType))
            {
                matches ??= new List<AttributeData>();
                matches.Add(attrs[i]);
            }
        }
        return matches is null ? Array.Empty<AttributeData>() : matches.ToArray();
    }

    private static bool TryGetClosedDerivedSymbols(
        IModuleSymbol module,
        INamedTypeSymbol type,
        out INamedTypeSymbol[]? directDerived)
    {
        directDerived = null;
        INamedTypeSymbol target = type.IsGenericType ? type.OriginalDefinition : type;

        // 1. Roslyn 5.12+ (.NET 11 SDK) native compiler symbol API for C# 15 `closed` hierarchies.
        if (s_typeSymbolIsClosedProperty is not null &&
            s_typeSymbolGetClosedDerivedTypeInfoMethod is not null &&
            s_closedDerivedTypesProperty is not null)
        {
            if (s_typeSymbolIsClosedProperty.GetValue(target) is true)
            {
                object? info = s_typeSymbolGetClosedDerivedTypeInfoMethod.Invoke(target, [CancellationToken.None]);
                if (info is not null &&
                    s_closedDerivedTypesProperty.GetValue(info) is ImmutableArray<INamedTypeSymbol> symbols &&
                    !symbols.IsDefault)
                {
                    directDerived = symbols.ToArray();
                    return true;
                }
                directDerived = Array.Empty<INamedTypeSymbol>();
                return true;
            }
        }

        // 2. Metadata fallback: [System.Runtime.CompilerServices.IsClosedTypeAttribute(DerivedTypes = ...)]
        //    on PE symbols (works on both Roslyn 5.6 and Roslyn 5.12).
        INamedTypeSymbol? closedAttrSymbol = ModuleTypeCache.Get(module).GetUniqueFrameworkType(RuntimeIsClosedTypeAttribute);
        var attrs = target.GetAttributes();
        for (int i = 0; i < attrs.Length; i++)
        {
            AttributeData attr = attrs[i];
            bool matches = closedAttrSymbol is not null
                ? SymbolEqualityComparer.Default.Equals(attr.AttributeClass, closedAttrSymbol)
                : BindingCache.HasFullMetadataName(attr.AttributeClass, RuntimeIsClosedTypeAttribute);
            if (!matches)
                continue;

            foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
            {
                if (!string.Equals(named.Key, "DerivedTypes", StringComparison.Ordinal))
                    continue;
                if (named.Value.Kind == TypedConstantKind.Array && !named.Value.Values.IsDefault)
                {
                    var list = new List<INamedTypeSymbol>(named.Value.Values.Length);
                    foreach (TypedConstant item in named.Value.Values)
                    {
                        if (item.Value is INamedTypeSymbol nt)
                            list.Add(nt);
                    }
                    directDerived = list.ToArray();
                    return true;
                }
            }

            directDerived = Array.Empty<INamedTypeSymbol>();
            return true;
        }

        return false;
    }

    private static bool IsPolymorphicCandidate(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextInferClosed)
    {
        if (IsCSharpUnion(module, model))
            return false;

        bool? perTypeInfer = GetPerTypeInferClosed(coreAssembly, model);
        if (perTypeInfer == true)
            return true;

        if (GetExplicitDerivedAttributes(coreAssembly, model, DerivedTypeAttributeName).Length > 0 ||
            GetExplicitDerivedAttributes(coreAssembly, model, Include).Length > 0)
            return true;

        if (perTypeInfer == false)
            return false;

        return contextInferClosed && TryGetClosedDerivedSymbols(module, model, out _);
    }

    // The compilation identifies its source module and its uniquely resolved STX assembly.
    // Keep both inference policies separate even when contexts register the same model.
    private static readonly ConditionalWeakTable<Compilation, ConcurrentDictionary<INamedTypeSymbol, PolymorphismResult>>
        s_plansWithInference = new(), s_plansWithoutInference = new();

    private readonly record struct PolymorphismResult(bool Success, PolymorphicPlan? Plan,
        DiagnosticDescriptor? ErrorDescriptor, string? ErrorReason);

    private static bool TryAnalyzePolymorphism(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        INamedTypeSymbol baseType,
        bool contextInferClosed,
        out PolymorphicPlan? plan,
        out DiagnosticDescriptor? errorDescriptor,
        out string? errorReason)
    {
        var tables = contextInferClosed ? s_plansWithInference : s_plansWithoutInference;
        var plans = tables.GetValue(compilation, static _ => new(SymbolEqualityComparer.Default));
        var result = plans.GetOrAdd(baseType, static (model, args) =>
        {
            bool success = ComputePolymorphism(args.coreAssembly, args.module, args.compilation, model,
                args.contextInferClosed, out var computed, out var descriptor, out var reason);
            return new PolymorphismResult(success, computed, descriptor, reason);
        }, (coreAssembly, module, compilation, contextInferClosed));

        plan = result.Plan;
        errorDescriptor = result.ErrorDescriptor;
        errorReason = result.ErrorReason;
        return result.Success;
    }

    private static bool ComputePolymorphism(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        INamedTypeSymbol baseType,
        bool contextInferClosed,
        out PolymorphicPlan? plan,
        out DiagnosticDescriptor? errorDescriptor,
        out string? errorReason)
    {
        plan = null;
        errorDescriptor = null;
        errorReason = null;

        AttributeData[] derivedAttrs = GetExplicitDerivedAttributes(coreAssembly, baseType, DerivedTypeAttributeName);
        AttributeData[] includeAttrs = GetExplicitDerivedAttributes(coreAssembly, baseType, Include);
        bool hasExplicit = derivedAttrs.Length > 0 || includeAttrs.Length > 0;
        bool? perTypeInfer = GetPerTypeInferClosed(coreAssembly, baseType);
        bool effectiveInfer = perTypeInfer ?? contextInferClosed;

        bool isClosed = false;
        INamedTypeSymbol[]? closedDirect = null;
        if (perTypeInfer == true || (effectiveInfer && !hasExplicit))
            isClosed = TryGetClosedDerivedSymbols(module, baseType, out closedDirect);

        if (perTypeInfer == true && !isClosed)
        {
            errorDescriptor = InvalidClosedHierarchy;
            errorReason = $"'{baseType}' specifies XmlPolymorphicAttribute.InferClosedTypePolymorphism = true, but '{baseType}' is not a C# closed type";
            return false;
        }

        bool useClosedInference = effectiveInfer && !hasExplicit && isClosed;
        if (!hasExplicit && !useClosedInference)
            return true; // Not polymorphic

        if (IsOpenGeneric(baseType))
        {
            errorDescriptor = UnsupportedModel;
            errorReason = "open generic polymorphic base types are not supported; register a closed generic instantiation";
            return false;
        }

        bool warnRedundant = perTypeInfer == true && hasExplicit;
        var registrations = new List<(INamedTypeSymbol TargetType, string? ExplicitToken, bool IsFromInclude)>();

        if (hasExplicit)
        {
            foreach (AttributeData attr in derivedAttrs)
            {
                if (attr.ConstructorArguments.Length == 0 || attr.ConstructorArguments[0].Value is not INamedTypeSymbol rawTarget)
                {
                    errorDescriptor = UnsupportedModel;
                    errorReason = "XmlDerivedType requires a non-null named derived type";
                    return false;
                }
                string? explicitToken = attr.ConstructorArguments.Length >= 2 ? attr.ConstructorArguments[1].Value as string : null;
                if (!TryResolveExplicitDerivedSymbol(compilation, baseType, rawTarget, out INamedTypeSymbol? bound, out errorDescriptor, out errorReason))
                    return false;
                registrations.Add((bound!, explicitToken, IsFromInclude: false));
            }

            foreach (AttributeData attr in includeAttrs)
            {
                if (attr.ConstructorArguments.Length == 0 || attr.ConstructorArguments[0].Value is not INamedTypeSymbol rawTarget)
                {
                    errorDescriptor = UnsupportedModel;
                    errorReason = "XmlInclude requires a non-null named derived type";
                    return false;
                }
                if (!TryResolveExplicitDerivedSymbol(compilation, baseType, rawTarget, out INamedTypeSymbol? bound, out errorDescriptor, out errorReason))
                    return false;
                registrations.Add((bound!, null, IsFromInclude: true));
            }
        }
        else
        {
            if (closedDirect is not { Length: > 0 })
            {
                if (baseType.IsAbstract)
                {
                    errorDescriptor = InvalidClosedHierarchy;
                    errorReason = $"closed hierarchy '{baseType}' declares no concrete derived types";
                    return false;
                }
                return true;
            }

            var inferred = new List<INamedTypeSymbol>(closedDirect.Length);
            var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            if (!TryWalkClosedDerivedSymbols(module, compilation, baseType, closedDirect, inferred, visited, out errorDescriptor, out errorReason))
                return false;

            if (inferred.Count == 0)
            {
                if (baseType.IsAbstract)
                {
                    errorDescriptor = InvalidClosedHierarchy;
                    errorReason = $"closed hierarchy '{baseType}' has no assignable concrete derived types";
                    return false;
                }
                return true;
            }

            foreach (INamedTypeSymbol t in inferred)
                registrations.Add((t, GetDefaultDerivedDiscriminatorToken(coreAssembly, t), IsFromInclude: false));
        }

        var finalEntries = new List<PolymorphicDerivedEntry>();
        var seenTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var seenTokens = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (targetType, explicitToken, isFromInclude) in registrations)
        {
            bool addedAny = false;
            if (!targetType.IsAbstract)
            {
                string token = explicitToken
                    ?? (isFromInclude && !targetType.IsGenericType
                        ? GetRoot(coreAssembly, targetType)
                        : GetDefaultDerivedDiscriminatorToken(coreAssembly, targetType));

                if (token.Length == 0 || !XmlNameCharacters.IsFourthEditionNCName(token))
                {
                    errorDescriptor = useClosedInference ? InvalidClosedHierarchy : UnsupportedModel;
                    errorReason = $"polymorphic discriminator token '{token}' for derived type '{targetType}' is not a valid XML NCName";
                    return false;
                }

                if (!seenTokens.Add(token))
                {
                    errorDescriptor = useClosedInference ? InvalidClosedHierarchy : UnsupportedModel;
                    errorReason = $"duplicate XML discriminator token '{token}' on polymorphic base '{baseType}'";
                    return false;
                }

                if (!seenTypes.Add(targetType))
                {
                    errorDescriptor = UnsupportedModel;
                    errorReason = $"duplicate derived type '{targetType}' on polymorphic base '{baseType}'";
                    return false;
                }

                finalEntries.Add(new PolymorphicDerivedEntry(targetType, token));
                addedAny = true;
            }

            // Pull transitive derived types from intermediate polymorphic branches (matches ReflectionXmlTypeInfoResolver).
            if (IsPolymorphicCandidate(coreAssembly, module, targetType, contextInferClosed))
            {
                if (!TryAnalyzePolymorphism(coreAssembly, module, compilation, targetType, contextInferClosed, out PolymorphicPlan? nestedPlan, out errorDescriptor, out errorReason))
                    return false;
                if (nestedPlan is not null)
                {
                    foreach (PolymorphicDerivedEntry nested in nestedPlan.DerivedEntries)
                    {
                        if (seenTypes.Add(nested.DerivedType))
                        {
                            if (!seenTokens.Add(nested.Token))
                            {
                                errorDescriptor = useClosedInference ? InvalidClosedHierarchy : UnsupportedModel;
                                errorReason = $"duplicate XML discriminator token '{nested.Token}' on polymorphic base '{baseType}'";
                                return false;
                            }
                            finalEntries.Add(nested);
                            addedAny = true;
                        }
                    }
                }
            }

            if (targetType.IsAbstract && !addedAny)
            {
                errorDescriptor = useClosedInference ? InvalidClosedHierarchy : UnsupportedModel;
                errorReason = $"abstract derived type '{targetType}' has no concrete polymorphic derived types";
                return false;
            }
        }

        if (finalEntries.Count == 0)
        {
            errorDescriptor = useClosedInference ? InvalidClosedHierarchy : UnsupportedModel;
            errorReason = $"polymorphic base '{baseType}' registers no concrete derived types";
            return false;
        }

        plan = new PolymorphicPlan(baseType, finalEntries.ToArray(), warnRedundant);
        return true;
    }

    private static bool TryWalkClosedDerivedSymbols(
        IModuleSymbol module,
        Compilation compilation,
        INamedTypeSymbol baseType,
        INamedTypeSymbol[] candidates,
        List<INamedTypeSymbol> results,
        HashSet<INamedTypeSymbol> visited,
        out DiagnosticDescriptor? errorDescriptor,
        out string? errorReason)
    {
        errorDescriptor = null;
        errorReason = null;

        for (int i = 0; i < candidates.Length; i++)
        {
            INamedTypeSymbol candidate = candidates[i];
            INamedTypeSymbol def = candidate.IsGenericType ? candidate.OriginalDefinition : candidate;
            if (!visited.Add(def))
                continue;

            if (TryGetClosedDerivedSymbols(module, def, out INamedTypeSymbol[]? nestedDerived))
            {
                if (nestedDerived is { Length: > 0 } &&
                    !TryWalkClosedDerivedSymbols(module, compilation, baseType, nestedDerived, results, visited, out errorDescriptor, out errorReason))
                {
                    return false;
                }
                continue;
            }

            if (candidate.IsAbstract)
            {
                errorDescriptor = InvalidClosedHierarchy;
                errorReason = $"closed hierarchy '{baseType}' cannot infer abstract non-closed descendant '{candidate}'";
                return false;
            }

            if (!IsPubliclyVisible(candidate))
            {
                errorDescriptor = InvalidClosedHierarchy;
                errorReason = $"inferred closed hierarchy derived type '{candidate}' is not publicly accessible for base '{baseType}'";
                return false;
            }

            if (IsOpenGenericDefinition(candidate))
            {
                if (!baseType.IsGenericType)
                {
                    errorDescriptor = InvalidOpenGenericDerived;
                    errorReason = $"open generic derived type '{candidate}' cannot be bound to non-generic base type '{baseType}'";
                    return false;
                }

                if (!TryBindOpenGenericDerivedSymbol(compilation, baseType, candidate.OriginalDefinition, out INamedTypeSymbol? closed, out string? bindReason))
                {
                    errorDescriptor = InvalidOpenGenericDerived;
                    errorReason = $"cannot bind open generic derived type '{candidate}' to '{baseType}': {bindReason}";
                    return false;
                }

                results.Add(closed!);
            }
            else if (IsStrictlyDerivedSymbol(compilation, baseType, candidate))
            {
                results.Add(candidate);
            }
            else if (!baseType.IsGenericType)
            {
                errorDescriptor = InvalidClosedHierarchy;
                errorReason = $"inferred derived type '{candidate}' is not assignable to '{baseType}'";
                return false;
            }
        }

        return true;
    }

    private static bool TryResolveExplicitDerivedSymbol(
        Compilation compilation,
        INamedTypeSymbol baseType,
        INamedTypeSymbol rawTarget,
        out INamedTypeSymbol? resolved,
        out DiagnosticDescriptor? errorDescriptor,
        out string? errorReason)
    {
        resolved = null;
        errorDescriptor = null;
        errorReason = null;

        if (IsOpenGenericDefinition(rawTarget))
        {
            if (!TryBindOpenGenericDerivedSymbol(compilation, baseType, rawTarget.OriginalDefinition, out INamedTypeSymbol? closed, out string? bindReason))
            {
                errorDescriptor = InvalidOpenGenericDerived;
                errorReason = $"cannot bind open generic derived type '{rawTarget}' to '{baseType}': {bindReason}";
                return false;
            }
            resolved = closed;
            return true;
        }

        if (!IsStrictlyDerivedSymbol(compilation, baseType, rawTarget))
        {
            errorDescriptor = UnsupportedModel;
            errorReason = $"derived type '{rawTarget}' must derive from or implement '{baseType}'";
            return false;
        }

        resolved = rawTarget;
        return true;
    }

    private static bool IsOpenGenericDefinition(INamedTypeSymbol symbol) =>
        symbol.IsGenericType && (symbol.IsUnboundGenericType || symbol.TypeArguments.All(t => t.TypeKind == TypeKind.TypeParameter));

    private static bool IsStrictlyDerivedSymbol(Compilation compilation, INamedTypeSymbol baseType, INamedTypeSymbol candidate)
    {
        if (SymbolEqualityComparer.Default.Equals(baseType, candidate))
            return false;

        if (baseType.TypeKind == TypeKind.Interface)
        {
            if (candidate.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, baseType)))
                return true;

            if (compilation is CSharpCompilation csComp)
            {
                Conversion conv = csComp.ClassifyConversion(candidate, baseType);
                return conv.IsImplicit && conv.IsReference;
            }

            var common = compilation.ClassifyCommonConversion(candidate, baseType);
            return common.IsImplicit && common.IsReference;
        }

        for (INamedTypeSymbol? current = candidate.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
                return true;
        }
        return false;
    }

    private static bool TryBindOpenGenericDerivedSymbol(
        Compilation compilation,
        INamedTypeSymbol baseType,
        INamedTypeSymbol openDerivedDef,
        out INamedTypeSymbol? closedDerived,
        out string? failureReason)
    {
        closedDerived = null;
        failureReason = null;

        if (!baseType.IsGenericType)
        {
            failureReason = $"base type '{baseType}' is not generic";
            return false;
        }

        INamedTypeSymbol baseDef = baseType.OriginalDefinition;
        if (SymbolEqualityComparer.Default.Equals(openDerivedDef, baseDef))
        {
            failureReason = $"'{openDerivedDef}' must strictly derive from '{baseDef}'";
            return false;
        }

        ImmutableArray<ITypeSymbol> baseArgs = baseType.TypeArguments;

        var matchingBases = new List<INamedTypeSymbol>();
        if (baseDef.TypeKind == TypeKind.Interface)
        {
            foreach (INamedTypeSymbol iface in openDerivedDef.AllInterfaces)
            {
                if (iface.IsGenericType && SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, baseDef))
                    matchingBases.Add(iface);
            }
        }
        else
        {
            for (INamedTypeSymbol? current = openDerivedDef.BaseType; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseDef))
                {
                    matchingBases.Add(current);
                    break;
                }
            }
        }

        if (matchingBases.Count == 0)
        {
            failureReason = $"'{openDerivedDef}' does not derive from or implement '{baseDef}'";
            return false;
        }

        ImmutableArray<ITypeParameterSymbol> derivedParams = openDerivedDef.TypeParameters;
        var referencedParams = new HashSet<ITypeParameterSymbol>(SymbolEqualityComparer.Default);
        for (int i = 0; i < matchingBases.Count; i++)
        {
            foreach (ITypeSymbol arg in matchingBases[i].TypeArguments)
                CollectReferencedTypeParameters(arg, referencedParams);
        }

        for (int i = 0; i < derivedParams.Length; i++)
        {
            if (!referencedParams.Contains(derivedParams[i]))
            {
                failureReason = $"type parameter '{derivedParams[i].Name}' cannot be inferred from '{baseType}'";
                return false;
            }
        }

        ITypeSymbol[]? resolvedArgs = null;
        Dictionary<ITypeParameterSymbol, ITypeSymbol>? resolvedMap = null;
        int matchCount = 0;

        for (int i = 0; i < matchingBases.Count; i++)
        {
            ImmutableArray<ITypeSymbol> patternArgs = matchingBases[i].TypeArguments;
            if (patternArgs.Length != baseArgs.Length)
                continue;

            var substitution = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            bool unified = true;
            for (int j = 0; j < patternArgs.Length; j++)
            {
                if (!TryUnifyTypeSymbol(patternArgs[j], baseArgs[j], substitution))
                {
                    unified = false;
                    break;
                }
            }

            if (!unified)
                continue;

            var candidateArgs = new ITypeSymbol[derivedParams.Length];
            bool allBound = true;
            for (int k = 0; k < derivedParams.Length; k++)
            {
                if (!substitution.TryGetValue(derivedParams[k], out ITypeSymbol? bound))
                {
                    allBound = false;
                    break;
                }
                candidateArgs[k] = bound;
            }

            if (allBound)
            {
                matchCount++;
                if (matchCount > 1)
                {
                    failureReason = $"multiple ambiguous generic bindings match '{baseType}'";
                    return false;
                }
                resolvedArgs = candidateArgs;
                resolvedMap = substitution;
            }
        }

        if (matchCount == 0 || resolvedArgs is null || resolvedMap is null)
        {
            failureReason = $"generic type arguments of '{baseType}' do not match '{openDerivedDef}'";
            return false;
        }

        // Verify all generic constraints before constructing the closed type.
        for (int i = 0; i < derivedParams.Length; i++)
        {
            if (!SatisfiesConstraints(compilation, derivedParams[i], resolvedArgs[i], resolvedMap, out string? constraintError))
            {
                failureReason = constraintError;
                return false;
            }
        }

        INamedTypeSymbol constructed = openDerivedDef.Construct(resolvedArgs);
        if (!IsStrictlyDerivedSymbol(compilation, baseType, constructed))
        {
            failureReason = $"resolved type '{constructed}' does not strictly derive from '{baseType}'";
            return false;
        }

        closedDerived = constructed;
        return true;
    }

    private static void CollectReferencedTypeParameters(ITypeSymbol pattern, HashSet<ITypeParameterSymbol> referenced)
    {
        if (pattern is ITypeParameterSymbol tp)
        {
            referenced.Add(tp);
            return;
        }
        if (pattern is IArrayTypeSymbol array)
        {
            CollectReferencedTypeParameters(array.ElementType, referenced);
            return;
        }
        if (pattern is INamedTypeSymbol named && named.IsGenericType)
        {
            for (int i = 0; i < named.TypeArguments.Length; i++)
                CollectReferencedTypeParameters(named.TypeArguments[i], referenced);
        }
    }

    private static bool TryUnifyTypeSymbol(
        ITypeSymbol pattern,
        ITypeSymbol target,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution)
    {
        if (pattern is ITypeParameterSymbol tp)
        {
            if (substitution.TryGetValue(tp, out ITypeSymbol? existing))
                return SymbolEqualityComparer.Default.Equals(existing, target);
            substitution[tp] = target;
            return true;
        }

        if (pattern is IArrayTypeSymbol pArr)
        {
            if (target is not IArrayTypeSymbol tArr ||
                pArr.Rank != tArr.Rank ||
                pArr.IsSZArray != tArr.IsSZArray)
            {
                return false;
            }
            return TryUnifyTypeSymbol(pArr.ElementType, tArr.ElementType, substitution);
        }

        if (pattern is INamedTypeSymbol pNamed && pNamed.IsGenericType)
        {
            if (target is not INamedTypeSymbol tNamed ||
                !tNamed.IsGenericType ||
                !SymbolEqualityComparer.Default.Equals(pNamed.OriginalDefinition, tNamed.OriginalDefinition) ||
                pNamed.TypeArguments.Length != tNamed.TypeArguments.Length)
            {
                return false;
            }

            for (int i = 0; i < pNamed.TypeArguments.Length; i++)
            {
                if (!TryUnifyTypeSymbol(pNamed.TypeArguments[i], tNamed.TypeArguments[i], substitution))
                    return false;
            }
            return true;
        }

        return SymbolEqualityComparer.Default.Equals(pattern, target);
    }

    private static bool SatisfiesConstraints(
        Compilation compilation,
        ITypeParameterSymbol typeParam,
        ITypeSymbol argument,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution,
        out string? error)
    {
        error = null;
        bool isNullableValue = argument is INamedTypeSymbol n && n.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

        if (typeParam.HasUnmanagedTypeConstraint && (!argument.IsUnmanagedType || isNullableValue))
        {
            error = $"type argument '{argument}' does not satisfy 'unmanaged' constraint on '{typeParam.Name}'";
            return false;
        }

        if (typeParam.HasValueTypeConstraint && (!argument.IsValueType || isNullableValue))
        {
            error = $"type argument '{argument}' does not satisfy 'struct' constraint on '{typeParam.Name}'";
            return false;
        }

        if (typeParam.HasReferenceTypeConstraint && !argument.IsReferenceType)
        {
            error = $"type argument '{argument}' does not satisfy 'class' constraint on '{typeParam.Name}'";
            return false;
        }

        if (typeParam.HasNotNullConstraint && isNullableValue)
        {
            error = $"type argument '{argument}' does not satisfy 'notnull' constraint on '{typeParam.Name}'";
            return false;
        }

        if (typeParam.HasConstructorConstraint)
        {
            bool hasCtor;
            if (argument.IsValueType)
            {
                if (argument is INamedTypeSymbol structType)
                {
                    IMethodSymbol? explicitParameterless = structType.InstanceConstructors.FirstOrDefault(
                        c => c.Parameters.Length == 0 && !c.IsImplicitlyDeclared);
                    hasCtor = explicitParameterless is null || explicitParameterless.DeclaredAccessibility == Accessibility.Public;
                }
                else
                {
                    hasCtor = true;
                }
            }
            else
            {
                hasCtor = argument is INamedTypeSymbol nt && !nt.IsAbstract &&
                    nt.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0 && !c.IsVararg);
            }
            if (!hasCtor)
            {
                error = $"type argument '{argument}' does not satisfy 'new()' constraint on '{typeParam.Name}'";
                return false;
            }
        }

        foreach (ITypeSymbol rawConstraint in typeParam.ConstraintTypes)
        {
            if (SubstituteTypeParameters(compilation, rawConstraint, substitution) is not { } substituted)
            {
                error = $"cannot bind constraint '{rawConstraint}' on '{typeParam.Name}'";
                return false;
            }
            bool ok = SymbolEqualityComparer.Default.Equals(argument, substituted);
            if (!ok)
            {
                if (isNullableValue)
                {
                    // Per C# §8.4.5 and CLR MakeGenericType, Nullable<S> never satisfies interface, ValueType, or Enum constraints.
                    ok = substituted.SpecialType == SpecialType.System_Object;
                }
                else if (compilation is CSharpCompilation csComp)
                {
                    Conversion conv = csComp.ClassifyConversion(argument, substituted);
                    ok = conv.IsIdentity || (conv.IsImplicit && (conv.IsReference || conv.IsBoxing));
                }
                else
                {
                    var common = compilation.ClassifyCommonConversion(argument, substituted);
                    ok = common.IsIdentity || common.IsReference || (common.IsImplicit && argument.IsValueType);
                }
            }
            if (!ok)
            {
                error = $"type argument '{argument}' does not satisfy constraint '{substituted}' on '{typeParam.Name}'";
                return false;
            }
        }

        return true;
    }

    private static INamedTypeSymbol? RebindNestedType(INamedTypeSymbol containing, INamedTypeSymbol definition)
    {
        var matches = containing.GetTypeMembers(definition.Name, definition.Arity);
        return matches.Length == 1 && SymbolEqualityComparer.Default.Equals(matches[0].OriginalDefinition, definition)
            ? matches[0] : null;
    }

    private static ITypeSymbol? SubstituteTypeParameters(
        Compilation compilation,
        ITypeSymbol type,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution)
    {
        if (type is ITypeParameterSymbol tp && substitution.TryGetValue(tp, out ITypeSymbol? bound))
            return bound;
        if (type is IArrayTypeSymbol arr)
        {
            ITypeSymbol? elem = SubstituteTypeParameters(compilation, arr.ElementType, substitution);
            if (elem is null) return null;
            if (SymbolEqualityComparer.Default.Equals(elem, arr.ElementType))
                return arr;
            return arr.IsSZArray
                ? compilation.CreateArrayTypeSymbol(elem)
                : compilation.CreateArrayTypeSymbol(elem, arr.Rank);
        }
        if (type is INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } named)
        {
            INamedTypeSymbol? rebound = null;
            if (named.ContainingType is { IsGenericType: true } parent)
            {
                if (SubstituteTypeParameters(compilation, parent, substitution) is not INamedTypeSymbol containing)
                    return null;
                if (!SymbolEqualityComparer.Default.Equals(parent, containing))
                {
                    rebound = RebindNestedType(containing, named.OriginalDefinition);
                    if (rebound is null || named.Arity == 0) return rebound;
                }
            }
            var args = named.TypeArguments;
            ITypeSymbol[]? newArgs = null;
            for (int i = 0; i < args.Length; i++)
            {
                ITypeSymbol? argument = SubstituteTypeParameters(compilation, args[i], substitution);
                if (argument is null) return null;
                if (!SymbolEqualityComparer.Default.Equals(argument, args[i]))
                    (newArgs ??= args.ToArray())[i] = argument;
            }
            if (newArgs is null && rebound is null) return named;
            // ConstructedFrom preserves a closed parent when only the local arguments change.
            return (rebound ?? named.ConstructedFrom).Construct(newArgs ?? args.ToArray());
        }
        return type;
    }

    private static string? ValidatePolymorphicContractSymbol(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol target,
        bool derived,
        IMethodSymbol? parameterized)
    {
        bool validKind = derived
            ? target.TypeKind == TypeKind.Class && !target.IsAbstract
            : target.TypeKind is TypeKind.Class or TypeKind.Interface;
        if (!validKind ||
            IsCSharpUnion(module, target) ||
            target.SpecialType == SpecialType.System_Object ||
            IsScalar(coreAssembly, target) ||
            target.SpecialType == SpecialType.System_Collections_IEnumerable ||
            target.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            parameterized is not null)
        {
            return "root polymorphism requires unwrapped ordinary parameterless class contracts";
        }

        foreach (IPropertySymbol prop in ReadableProperties(coreAssembly, target))
        {
            if (string.Equals(GetKind(coreAssembly, prop), "Attribute", StringComparison.Ordinal) &&
                string.Equals(GetMemberName(coreAssembly, prop), "type", StringComparison.Ordinal) &&
                string.Equals(GetNamespace(coreAssembly, prop), "urn:system-text-xml:polymorphism:v1", StringComparison.Ordinal))
            {
                return "the root discriminator conflicts with a mapped attribute";
            }
        }

        return null;
    }

    private static string GetDefaultDerivedDiscriminatorToken(IAssemblySymbol coreAssembly, INamedTypeSymbol derivedType)
    {
        INamedTypeSymbol? rootAttrType = CoreAssemblyCache.Get(coreAssembly).GetType(Root);
        if (rootAttrType is not null)
        {
            var attrs = derivedType.GetAttributes();
            for (int i = 0; i < attrs.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, rootAttrType) &&
                    attrs[i].ConstructorArguments.FirstOrDefault().Value is string explicitName &&
                    explicitName.Length > 0)
                {
                    return explicitName;
                }
            }
        }
        return XmlNameCharacters.EncodeLocalName(derivedType.Name);
    }

    private static string GetPolymorphicOrGenericRoot(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        model = NormalizeTupleNamedType(model);
        AttributeData? root = Find(coreAssembly, model, Root);
        if (root?.ConstructorArguments.FirstOrDefault().Value is string explicitName)
            return explicitName;
        if (IsWellKnownTupleOrPairMetadataName(model))
            return model.Name;
        return model.IsGenericType ? XmlNameCharacters.EncodeLocalName(model.MetadataName) : model.Name;
    }

    private static void AddPolymorphicDerivedModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        INamedTypeSymbol model,
        bool contextInferClosed,
        List<INamedTypeSymbol> models,
        Dictionary<INamedTypeSymbol, SortedSet<string>> collections,
        HashSet<INamedTypeSymbol> closedGenericAllowed,
        INamedTypeSymbol? contextType = null)
    {
        if (!TryAnalyzePolymorphism(coreAssembly, module, compilation, model, contextInferClosed, out PolymorphicPlan? plan, out _, out _) || plan is null)
            return;

        foreach (PolymorphicDerivedEntry entry in plan.DerivedEntries)
        {
            if (entry.DerivedType.IsGenericType)
                closedGenericAllowed.Add(entry.DerivedType);
            AddModel(coreAssembly, module, compilation, entry.DerivedType, contextInferClosed, models, collections, closedGenericAllowed, contextType);
        }
    }

    private static void AppendPolymorphicDerivedTypes(
        StringBuilder b,
        PolymorphicPlan plan,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        Compilation compilation,
        (SemanticModel Model, int Position)? binding,
        bool contextInferClosed,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        List<INamedTypeSymbol> models)
    {
        b.AppendLine(".WithDerivedTypes(new global::System.Collections.Generic.KeyValuePair<string, global::CoreXml.Serialization.Metadata.XmlTypeInfo>[] {");
        for (int i = 0; i < plan.DerivedEntries.Length; i++)
        {
            PolymorphicDerivedEntry entry = plan.DerivedEntries[i];
            b.Append("new(").Append(Literal(entry.Token)).Append(", ");
            int idx = models.FindIndex(m => SymbolEqualityComparer.Default.Equals(m, entry.DerivedType));
            bool nestedPoly = IsPolymorphicCandidate(coreAssembly, module, entry.DerivedType, contextInferClosed) &&
                TryAnalyzePolymorphism(coreAssembly, module, compilation, entry.DerivedType, contextInferClosed, out PolymorphicPlan? np, out _, out _) &&
                np is not null;
            if (idx >= 0 && !nestedPoly)
            {
                b.Append("__xmlInfo").Append(idx).Append(".Value");
            }
            else
            {
                bool inlineBlock = !(entry.DerivedType.IsAbstract || entry.DerivedType.TypeKind == TypeKind.Interface) &&
                    ScalarConstructor(coreAssembly, module, entry.DerivedType, out _, contextPreserveInitOnly) is not null;
                if (inlineBlock)
                {
                    b.Append("((global::System.Func<global::CoreXml.Serialization.Metadata.XmlTypeInfo<")
                        .Append(entry.DerivedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                        .Append(">>)(() => ");
                }
                AppendConcreteBaseTypeInfo(b, idx, entry.DerivedType, coreAssembly, module, structural: false, handler: null, binding: binding, contextPreserveInitOnly: contextPreserveInitOnly, contextPropertyNamingPolicy: contextPropertyNamingPolicy);
                if (inlineBlock)
                    b.Append("))()");
            }
            b.AppendLine("),");
        }
        b.Append("})");
    }

    private static string SynthesizeAutoPropertyName(INamedTypeSymbol model, HashSet<string> occupied)
    {
        string baseName = model.Name;
        if (!occupied.Contains(baseName) && !occupied.Contains("get_" + baseName))
            return baseName;

        var sb = new StringBuilder(baseName);
        AppendTypeArgSuffix(sb, model);
        string candidate = sb.ToString();
        if (!occupied.Contains(candidate) && !occupied.Contains("get_" + candidate))
            return candidate;

        int suffix = 2;
        while (occupied.Contains(string.Create(CultureInfo.InvariantCulture, $"{candidate}_{suffix}")) ||
               occupied.Contains(string.Create(CultureInfo.InvariantCulture, $"get_{candidate}_{suffix}")))
        {
            suffix++;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{candidate}_{suffix}");

        static void AppendTypeArgSuffix(StringBuilder builder, ITypeSymbol type)
        {
            if (type is INamedTypeSymbol rawNt && rawNt.IsTupleType && rawNt.TupleUnderlyingType is { } tu)
                type = tu;
            if (type is INamedTypeSymbol nt && nt.IsGenericType)
            {
                for (int i = 0; i < nt.TypeArguments.Length; i++)
                {
                    builder.Append('_');
                    ITypeSymbol arg = nt.TypeArguments[i];
                    if (arg is INamedTypeSymbol argNt && argNt.IsTupleType && argNt.TupleUnderlyingType is { } argTu)
                        arg = argTu;
                    if (arg is IArrayTypeSymbol arr)
                    {
                        AppendArrayToken(builder, arr);
                    }
                    else
                    {
                        builder.Append(arg.Name);
                        if (arg is INamedTypeSymbol nestedNamed && nestedNamed.IsGenericType)
                            AppendTypeArgSuffix(builder, nestedNamed);
                    }
                }
            }

            static void AppendArrayToken(StringBuilder builder, IArrayTypeSymbol arr)
            {
                if (arr.ElementType is IArrayTypeSymbol inner)
                    AppendArrayToken(builder, inner);
                else
                {
                    builder.Append(arr.ElementType.Name);
                    if (arr.ElementType is INamedTypeSymbol nestedNamed && nestedNamed.IsGenericType)
                        AppendTypeArgSuffix(builder, nestedNamed);
                }
                builder.Append("Array");
            }
        }
    }
}
