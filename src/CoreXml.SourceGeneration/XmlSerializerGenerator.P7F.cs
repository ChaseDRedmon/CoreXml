using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const string NamingPolicyAttr = "CoreXml.Serialization.XmlNamingPolicyAttribute";
    private const string ConverterAttr = "CoreXml.Serialization.XmlConverterAttribute";
    private const string ExtensionDataAttr = "CoreXml.Serialization.XmlExtensionDataAttribute";

    private static bool IsExtendedNumericType(IModuleSymbol module, ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        if (type is not INamedTypeSymbol named) return false;
        return IsFrameworkType(module, named, "System.Numerics.BFloat16")
            || IsFrameworkType(module, named, "System.Numerics.Decimal32")
            || IsFrameworkType(module, named, "System.Numerics.Decimal64")
            || IsFrameworkType(module, named, "System.Numerics.Decimal128");
    }

    private static bool IsQualifiedNameType(IAssemblySymbol coreAssembly, ITypeSymbol type) =>
        type is INamedTypeSymbol named && CoreAssemblyCache.Get(coreAssembly).IsQualifiedNameType(named);

    private static bool IsQualifiedNameType(IModuleSymbol module, ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || named.ContainingType is not null || named.Arity != 0) return false;
        var coreSerializer = ModuleTypeCache.Get(module).GetUniqueFrameworkType("CoreXml.XmlSerializer");
        if (coreSerializer is not null)
            return CoreAssemblyCache.Get(coreSerializer.ContainingAssembly).IsQualifiedNameType(named);
        return IsFrameworkType(module, named, "System.Xml.XmlQualifiedName");
    }

    private static bool IsSupportedDictionaryKeyType(IModuleSymbol module, ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_String || IsExtendedNumericType(module, type) || IsQualifiedNameType(module, type);

    private static string ConvertKnownNamingPolicy(int knownPolicy, string name) => knownPolicy switch
    {
        1 => CoreXml.Internal.XmlNamingPolicyHelpers.ConvertCamelCase(name),
        2 => CoreXml.Internal.XmlNamingPolicyHelpers.ConvertSeparatorCase(name, CoreXml.Internal.XmlNamingWordCasing.LowerCase, '_'),
        3 => CoreXml.Internal.XmlNamingPolicyHelpers.ConvertSeparatorCase(name, CoreXml.Internal.XmlNamingWordCasing.UpperCase, '_'),
        4 => CoreXml.Internal.XmlNamingPolicyHelpers.ConvertSeparatorCase(name, CoreXml.Internal.XmlNamingWordCasing.LowerCase, '-'),
        5 => CoreXml.Internal.XmlNamingPolicyHelpers.ConvertSeparatorCase(name, CoreXml.Internal.XmlNamingWordCasing.UpperCase, '-'),
        6 => CoreXml.Internal.XmlNamingPolicyHelpers.ConvertSeparatorCase(name, CoreXml.Internal.XmlNamingWordCasing.PascalCase, separator: null),
        _ => name
    };

    private static AttributeData? FindDirectAttributeOrSubclass(IAssemblySymbol coreAssembly, ISymbol symbol, string metadataName)
    {
        var contract = CoreAssemblyCache.Get(coreAssembly).GetType(metadataName);
        if (contract is null) return null;
        foreach (var attr in symbol.GetAttributes())
        {
            for (INamedTypeSymbol? cur = attr.AttributeClass; cur is not null; cur = cur.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(cur, contract))
                    return attr;
            }
        }
        return null;
    }

    private static int? GetKnownNamingPolicyAttribute(IAssemblySymbol coreAssembly, ISymbol symbol, out string? error)
    {
        error = null;
        AttributeData? attr = FindDirectAttributeOrSubclass(coreAssembly, symbol, NamingPolicyAttr);
        if (attr is null) return null;
        var baseContract = CoreAssemblyCache.Get(coreAssembly).GetType(NamingPolicyAttr);
        if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, baseContract))
        {
            error = $"custom XmlNamingPolicyAttribute subclass '{attr.AttributeClass?.ToDisplayString()}' is not supported by compile-time source generation";
            return null;
        }
        if (attr.ConstructorArguments.Length != 1 || attr.ConstructorArguments[0].Value is not int val || val is < 1 or > 6)
        {
            error = $"XmlNamingPolicyAttribute on '{symbol.Name}' requires a valid XmlKnownNamingPolicy value (CamelCase through PascalCase)";
            return null;
        }
        return val;
    }

    private static int? GetTypeIgnoreCondition(IAssemblySymbol coreAssembly, INamedTypeSymbol model, out string? error)
    {
        error = null;
        var contract = CoreAssemblyCache.Get(coreAssembly).GetType(Ignore);
        if (contract is null) return null;
        AttributeData? attr = model.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, contract));
        if (attr is null) return null;
        var named = attr.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Condition", StringComparison.Ordinal));
        int cond = named.Key is null ? 1 : (named.Value.Value is int v ? v : -1);
        if (cond is not (0 or 1 or 2 or 3 or 4 or 5))
        {
            error = $"type '{model.Name}' has an invalid XmlIgnore condition";
            return null;
        }
        if (cond == 1)
        {
            error = $"type '{model.Name}' cannot specify XmlIgnoreCondition.Always at the type level";
            return null;
        }
        return cond;
    }

    private static int? GetEffectivePropertyIgnoreCondition(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        IPropertySymbol property,
        bool isText,
        bool isRequired,
        int? typeIgnoreCondition)
    {
        int? memberCond = GetIgnoreCondition(coreAssembly, property);
        if (memberCond is not null) return memberCond;
        if (typeIgnoreCondition is not { } typeCond) return null;
        bool canBeNull = property.Type.IsReferenceType || property.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        if ((typeCond == 3 && !canBeNull) || isText || (isRequired && typeCond == 5))
            return 0;
        return typeCond;
    }

    private static int? GetFieldIgnoreCondition(IAssemblySymbol coreAssembly, IFieldSymbol field, int? typeIgnoreCondition, out string? error)
    {
        error = null;
        var contract = CoreAssemblyCache.Get(coreAssembly).GetType(Ignore);
        AttributeData? attr = contract is null ? null : field.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, contract));
        int? memberCond = null;
        if (attr is not null)
        {
            var named = attr.NamedArguments.FirstOrDefault(a => string.Equals(a.Key, "Condition", StringComparison.Ordinal));
            int cond = named.Key is null ? 1 : (named.Value.Value is int v ? v : -1);
            if (cond is not (0 or 1 or 2 or 3 or 4 or 5))
            {
                error = $"field '{field.Name}' has an invalid XmlIgnore condition";
                return null;
            }
            memberCond = cond;
        }
        if (memberCond is not null) return memberCond;
        if (typeIgnoreCondition is not { } typeCond) return null;
        bool canBeNull = field.Type.IsReferenceType || field.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
        return typeCond == 3 && !canBeNull ? 0 : typeCond;
    }

    private static string ResolveGeneratedPropertyName(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        IPropertySymbol property,
        int contextPropertyNamingPolicy)
    {
        if (Find(coreAssembly, property, Element)?.ConstructorArguments.FirstOrDefault().Value is string elemName)
            return elemName;
        if (Find(coreAssembly, property, Attribute)?.ConstructorArguments.FirstOrDefault().Value is string attrName)
            return attrName;
        if (PropertyFactsCache.Get(property, coreAssembly).ArrayElementName is { Length: > 0 } arrayName)
            return arrayName;
        if (Find(coreAssembly, property, Text) is not null)
            return property.Name;
        int? policy = GetKnownNamingPolicyAttribute(coreAssembly, property, out _)
            ?? GetKnownNamingPolicyAttribute(coreAssembly, model, out _)
            ?? (contextPropertyNamingPolicy != 0 ? contextPropertyNamingPolicy : null);
        return policy is { } p ? ConvertKnownNamingPolicy(p, property.Name) : property.Name;
    }

    private static string ResolveGeneratedFieldName(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        IFieldSymbol field,
        bool isIncluded,
        int contextPropertyNamingPolicy)
    {
        if (Find(coreAssembly, field, Element)?.ConstructorArguments.FirstOrDefault().Value is string elemName)
            return elemName;
        if (TryGetFieldArrayInfo(coreAssembly, field, out string? arrName, out _, out _, out _) && arrName is { Length: > 0 })
            return arrName;
        if (!isIncluded)
            return FieldName(coreAssembly, field);
        int? policy = GetKnownNamingPolicyAttribute(coreAssembly, field, out _)
            ?? GetKnownNamingPolicyAttribute(coreAssembly, model, out _)
            ?? (contextPropertyNamingPolicy != 0 ? contextPropertyNamingPolicy : null);
        return policy is { } p ? ConvertKnownNamingPolicy(p, field.Name) : field.Name;
    }

    private static bool TypeTreeHasP7FConverterOrNumeric(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type, int depth = 0, bool allowExtendedNumerics = false)
    {
        if (depth > 8) return false;
        if (!allowExtendedNumerics && IsExtendedNumericType(module, type)) return true;
        ITypeSymbol unwrapped = UnwrapNullable(type);
        if (unwrapped is INamedTypeSymbol unwrappedNamed && FindDirectAttributeOrSubclass(coreAssembly, unwrappedNamed, ConverterAttr) is not null)
            return true;
        if (type is IArrayTypeSymbol array)
            return TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, array.ElementType, depth + 1, allowExtendedNumerics);
        if (TryCollection(module, type, out ITypeSymbol? item, out _))
        {
            if (type is INamedTypeSymbol colNamed)
            {
                INamedTypeSymbol concreteCol = CollectionType(module, colNamed);
                if (concreteCol.TypeArguments.Length == 2 &&
                    (IsExtendedNumericType(module, concreteCol.TypeArguments[0]) || IsQualifiedNameType(coreAssembly, concreteCol.TypeArguments[0])))
                    return true;
            }
            if (item is not null && TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, item, depth + 1, allowExtendedNumerics))
                return true;
        }
        if (TryAsyncEnumerable(module, type, out _))
            return true;
        return false;
    }

    private static bool IsDisallowedFastLeafConverterType(IAssemblySymbol coreAssembly, INamedTypeSymbol converterType)
    {
        var cache = CoreAssemblyCache.Get(coreAssembly);
        var nodeConv = cache.GetType("CoreXml.Nodes.XmlElementNodeConverter");
        if (nodeConv is not null && SymbolEqualityComparer.Default.Equals(converterType, nodeConv))
            return !cache.CanEmitElementNodeFastBridge;
        var dcRefAware = cache.GetType("CoreXml.Internal.IDataContractReferenceAwareConverter");
        if (dcRefAware is not null && converterType.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, dcRefAware)))
            return true;
        return false;
    }

    private static bool TryGetFastLeafConverterSource(
        IAssemblySymbol coreAssembly,
        ISymbol member,
        ITypeSymbol memberType,
        out ISymbol? converterSource,
        out bool isMemberLevel)
    {
        converterSource = null;
        isMemberLevel = false;
        var baseContract = CoreAssemblyCache.Get(coreAssembly).GetType(ConverterAttr);
        if (baseContract is null)
            return false;

        AttributeData? attr = FindDirectAttributeOrSubclass(coreAssembly, member, ConverterAttr);
        if (attr is not null)
        {
            isMemberLevel = true;
            converterSource = member;
        }
        else if (UnwrapNullable(coreAssembly, memberType) is INamedTypeSymbol unwrappedNamed &&
                 FindDirectAttributeOrSubclass(coreAssembly, unwrappedNamed, ConverterAttr) is { } typeAttr)
        {
            attr = typeAttr;
            isMemberLevel = false;
            converterSource = unwrappedNamed;
        }
        else
        {
            return false;
        }

        if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, baseContract))
            return false;
        if (attr.ConstructorArguments.Length != 1 || attr.ConstructorArguments[0].Value is not INamedTypeSymbol rawConverterType)
            return false;
        if (IsDisallowedFastLeafConverterType(coreAssembly, rawConverterType))
            return false;
        return true;
    }

    private static bool IsEligibleFastLeafConverterMember(IAssemblySymbol coreAssembly, ISymbol member, ITypeSymbol memberType) =>
        TryGetFastLeafConverterSource(coreAssembly, member, memberType, out _, out _);

    private readonly struct LeafConverterMeta
    {
        public string InstantiationExpr { get; }
        public bool IsFactory { get; }
        public bool IsMemberLevel { get; }
        public bool IsElementNodeConverter { get; }
        public string? ConcreteConverterTypeFqn { get; }
        public bool ConvertedTargetIsNullableValueType { get; }
        public ITypeSymbol TargetType { get; }
        public ITypeSymbol UnwrappedTargetType { get; }

        public LeafConverterMeta(
            string instantiationExpr,
            bool isFactory,
            bool isMemberLevel,
            bool isElementNodeConverter,
            string? concreteConverterTypeFqn,
            bool convertedTargetIsNullableValueType,
            ITypeSymbol targetType,
            ITypeSymbol unwrappedTargetType)
        {
            InstantiationExpr = instantiationExpr;
            IsFactory = isFactory;
            IsMemberLevel = isMemberLevel;
            IsElementNodeConverter = isElementNodeConverter;
            ConcreteConverterTypeFqn = concreteConverterTypeFqn;
            ConvertedTargetIsNullableValueType = convertedTargetIsNullableValueType;
            TargetType = targetType;
            UnwrappedTargetType = unwrappedTargetType;
        }
    }

    private static bool TryAnalyzeLeafConverterMeta(
        IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding,
        ISymbol member,
        ITypeSymbol memberType,
        out LeafConverterMeta meta)
    {
        meta = default;
        if (!TryGetFastLeafConverterSource(coreAssembly, member, memberType, out ISymbol? convSource, out bool isMemberLevel) ||
            convSource is null)
        {
            return false;
        }
        ITypeSymbol resolveTarget = isMemberLevel ? memberType : UnwrapNullable(coreAssembly, memberType);
        string? expr = ResolveConverterInstantiationCore(
            coreAssembly, binding, convSource, resolveTarget,
            out _, out string? error, out bool isFactory, out INamedTypeSymbol? closedConverterType, out ITypeSymbol? convertedTypeArg);
        if (expr is null || error is not null || closedConverterType is null)
            return false;
        if (IsDisallowedFastLeafConverterType(coreAssembly, closedConverterType))
            return false;
        if (!CanEmitType(binding, memberType))
            return false;
        string? concreteFqn = isFactory
            ? null
            : closedConverterType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool targetIsNullableVal = convertedTypeArg is not null && IsNullableValueType(convertedTypeArg);
        var nodeConvType = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Nodes.XmlElementNodeConverter");
        bool isElementNodeConv = nodeConvType is not null && SymbolEqualityComparer.Default.Equals(closedConverterType, nodeConvType);
        meta = new LeafConverterMeta(
            expr,
            isFactory,
            isMemberLevel,
            isElementNodeConv,
            concreteFqn,
            targetIsNullableVal,
            memberType,
            UnwrapNullable(coreAssembly, memberType));
        return true;
    }

    private static bool HasAnyP7FFeature(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int contextPropertyNamingPolicy,
        bool allowExtendedNumerics = false,
        bool allowFastNamingAndIgnore = false,
        bool allowLeafConverters = false,
        bool allowFastDefaultValues = false,
        bool allowChoices = false,
        bool allowComplexArrayRules = false)
    {
        if (!allowFastNamingAndIgnore && contextPropertyNamingPolicy != 0) return true;
        if (TryAsyncEnumerable(module, model, out _)) return true;
        if (FindDirectAttributeOrSubclass(coreAssembly, model, NamingPolicyAttr) is not null &&
            (!allowFastNamingAndIgnore || GetKnownNamingPolicyAttribute(coreAssembly, model, out _) is null)) return true;
        if (!allowFastNamingAndIgnore && GetTypeIgnoreCondition(coreAssembly, model, out _) is not null) return true;
        if (FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null) return true;
        if (ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).ExtensionDataMembers.Length > 0) return true;
        if (ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).NamespaceDeclarationsMembers.Length > 0) return true;
        if (ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).MixedContentMembers.Length > 0) return true;
        if (ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).WildcardMembers.Length > 0) return true;
        if (!allowChoices && ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasChoiceProperties) return true;
        foreach (var p in ReadableProperties(coreAssembly, model))
        {
            if (FindDirectAttributeOrSubclass(coreAssembly, p, NamingPolicyAttr) is not null &&
                (!allowFastNamingAndIgnore || GetKnownNamingPolicyAttribute(coreAssembly, p, out _) is null)) return true;
            var pf = PropertyFactsCache.Get(p, coreAssembly);
            if (!allowComplexArrayRules && HasComplexArrayRules(pf)) return true;
            GeneratedChoicePlan? pChoicePlan = null;
            bool isChoiceProp = allowChoices && string.Equals(pf.Kind, "Element", StringComparison.Ordinal) &&
                TryAnalyzeChoice(coreAssembly, module, model, p, p.Type, out pChoicePlan, out _) && pChoicePlan is not null;
            bool isLeafConv = !isChoiceProp && allowLeafConverters &&
                string.Equals(pf.Kind, "Element", StringComparison.Ordinal) &&
                !pf.IsUnwrapped &&
                !pf.HasArrayItem &&
                !TryAsyncEnumerable(module, p.Type, out _) &&
                IsEligibleFastLeafConverterMember(coreAssembly, p, p.Type);
            if (FindDirectAttributeOrSubclass(coreAssembly, p, ConverterAttr) is not null && !isLeafConv) return true;
            if (HasDefaultValueAttr(p) && (!allowFastDefaultValues || !TryResolveFastDefaultValue(coreAssembly, p, p.Type, out _))) return true;
            if (!isLeafConv && !isChoiceProp && TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, p.Type, allowExtendedNumerics: allowExtendedNumerics)) return true;
            if (isChoiceProp && pChoicePlan is not null)
            {
                for (int bi = 0; bi < pChoicePlan.Branches.Length; bi++)
                {
                    if (TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, pChoicePlan.Branches[bi].BranchType, allowExtendedNumerics: allowExtendedNumerics))
                        return true;
                }
            }
            if (allowComplexArrayRules && pf.ArrayItemRules.Length > 0)
            {
                for (int ri = 0; ri < pf.ArrayItemRules.Length; ri++)
                {
                    if (pf.ArrayItemRules[ri].ItemType is { } rItem &&
                        TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, rItem, allowExtendedNumerics: allowExtendedNumerics))
                        return true;
                }
            }
        }
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        foreach (var f in AllMappedFields(coreAssembly, model))
        {
            if (GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1) continue;
            if (FindDirectAttributeOrSubclass(coreAssembly, f, NamingPolicyAttr) is not null &&
                (!allowFastNamingAndIgnore || GetKnownNamingPolicyAttribute(coreAssembly, f, out _) is null)) return true;
            if (!allowFastNamingAndIgnore && FindDirectAttributeOrSubclass(coreAssembly, f, Ignore) is not null) return true;
            if (!allowComplexArrayRules && !GetFieldArrayNullability(coreAssembly, f)) return true;
            var fRules = GetMemberArrayItemRules(coreAssembly, f);
            if (!allowComplexArrayRules && (fRules.Length > 1 || (fRules.Length == 1 && (fRules[0].ItemType is not null || !fRules[0].IsNullable || fRules[0].NestingLevel != 0)))) return true;
            GeneratedChoicePlan? fChoicePlan = null;
            bool isChoiceField = allowChoices && IsExplicitlyIncludedField(coreAssembly, f) &&
                TryAnalyzeChoice(coreAssembly, module, model, f, f.Type, out fChoicePlan, out _) && fChoicePlan is not null;
            bool isFieldLeafConv = !isChoiceField && allowLeafConverters &&
                fRules.Length == 0 &&
                !TryAsyncEnumerable(module, f.Type, out _) &&
                IsEligibleFastLeafConverterMember(coreAssembly, f, f.Type);
            if (FindDirectAttributeOrSubclass(coreAssembly, f, ConverterAttr) is not null && !isFieldLeafConv) return true;
            if (HasDefaultValueAttr(f) && (!allowFastDefaultValues || !TryResolveFastDefaultValue(coreAssembly, f, f.Type, out _))) return true;
            if (!isFieldLeafConv && !isChoiceField && TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, f.Type, allowExtendedNumerics: allowExtendedNumerics)) return true;
            if (isChoiceField && fChoicePlan is not null)
            {
                for (int bi = 0; bi < fChoicePlan.Branches.Length; bi++)
                {
                    if (TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, fChoicePlan.Branches[bi].BranchType, allowExtendedNumerics: allowExtendedNumerics))
                        return true;
                }
            }
            if (allowComplexArrayRules && fRules.Length > 0)
            {
                for (int ri = 0; ri < fRules.Length; ri++)
                {
                    if (fRules[ri].ItemType is { } rItem &&
                        TypeTreeHasP7FConverterOrNumeric(coreAssembly, module, rItem, allowExtendedNumerics: allowExtendedNumerics))
                        return true;
                }
            }
        }
        return false;
    }

    private static string? ResolveConverterInstantiationExpression(
        IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding,
        ISymbol targetSymbol,
        ITypeSymbol targetType,
        out bool hasConverter,
        out string? error) =>
        ResolveConverterInstantiationCore(coreAssembly, binding, targetSymbol, targetType, out hasConverter, out error, out _, out _, out _);

    private static string? ResolveConverterInstantiationCore(
        IAssemblySymbol coreAssembly,
        (SemanticModel Model, int Position) binding,
        ISymbol targetSymbol,
        ITypeSymbol targetType,
        out bool hasConverter,
        out string? error,
        out bool isFactory,
        out INamedTypeSymbol? closedConverterType,
        out ITypeSymbol? convertedTypeArg)
    {
        hasConverter = false;
        error = null;
        isFactory = false;
        closedConverterType = null;
        convertedTypeArg = null;
        AttributeData? attr = FindDirectAttributeOrSubclass(coreAssembly, targetSymbol, ConverterAttr);
        if (attr is null) return null;
        hasConverter = true;

        var baseContract = CoreAssemblyCache.Get(coreAssembly).GetType(ConverterAttr);
        if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, baseContract))
        {
            error = $"custom XmlConverterAttribute subclass '{attr.AttributeClass?.ToDisplayString()}' is not supported by compile-time source generation";
            return null;
        }

        if (attr.ConstructorArguments.Length != 1 || attr.ConstructorArguments[0].Value is not INamedTypeSymbol rawConverterType)
        {
            error = $"XmlConverterAttribute on '{targetSymbol.Name}' requires a valid converter Type";
            return null;
        }

        INamedTypeSymbol converterType = rawConverterType;
        ITypeSymbol effectiveTarget = UnwrapNullable(targetType);
        if (converterType.IsUnboundGenericType)
        {
            INamedTypeSymbol openDef = converterType.OriginalDefinition;
            // Reflection's GetGenericArguments includes enclosing types, outermost first.
            int arity = 0;
            for (INamedTypeSymbol? current = openDef; current is not null; current = current.ContainingType)
                arity += current.Arity;
            ReadOnlySpan<ITypeSymbol> targetArgs = effectiveTarget switch
            {
                INamedTypeSymbol { ContainingType: null } target => target.TypeArguments.AsSpan(),
                INamedTypeSymbol nested => CollectionsMarshal.AsSpan(CollectAllTypeArguments(nested)),
                _ => default
            };
            if (targetArgs.IsEmpty || arity != targetArgs.Length)
            {
                error = $"open generic converter '{openDef.ToDisplayString()}' arity does not match '{targetType.ToDisplayString()}'";
                return null;
            }
            var argMap = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            if (ConstructConverterType(openDef, targetArgs, argMap) is not { } closed)
            {
                error = $"open generic converter '{openDef.ToDisplayString()}' cannot be constructed for '{targetType.ToDisplayString()}'";
                return null;
            }
            foreach (var (parameter, argument) in argMap)
            {
                if (!SatisfiesConstraints(binding.Model.Compilation, parameter, argument, argMap, out string? constraintError))
                {
                    error = $"open generic converter '{openDef.ToDisplayString()}' constraints are not satisfied by '{targetType.ToDisplayString()}': {constraintError}";
                    return null;
                }
            }
            converterType = closed;
        }

        if (converterType.IsAbstract || converterType.TypeKind != TypeKind.Class || !IsPubliclyAccessibleOrSameAssembly(converterType, binding.Model.Compilation.Assembly))
        {
            error = $"converter '{converterType.ToDisplayString()}' must be an accessible concrete class";
            return null;
        }
        IMethodSymbol? ctor = converterType.InstanceConstructors.FirstOrDefault(c =>
            c.Parameters.Length == 0 && !c.IsVararg && !IsErrorObsolete(c) &&
            (c.DeclaredAccessibility == Accessibility.Public ||
             (c.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal &&
              SymbolEqualityComparer.Default.Equals(converterType.ContainingAssembly, binding.Model.Compilation.Assembly))));
        if (ctor is null || !CanEmitType(binding, converterType))
        {
            error = $"converter '{converterType.ToDisplayString()}' requires an accessible parameterless constructor";
            return null;
        }

        var converterBase = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlConverter`1");
        var factoryBase = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlConverterFactory");
        for (INamedTypeSymbol? cur = converterType; cur is not null; cur = cur.BaseType)
        {
            if (factoryBase is not null && SymbolEqualityComparer.Default.Equals(cur, factoryBase))
            {
                isFactory = true;
                break;
            }
            if (converterBase is not null && cur.IsGenericType && SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, converterBase))
            {
                convertedTypeArg = cur.TypeArguments[0];
                break;
            }
        }

        closedConverterType = converterType;
        string fullConv = converterType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (isFactory)
        {
            string targetFqn = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return "((global::System.Func<global::CoreXml.Serialization.XmlConverter>)(() => { " +
                "var __f = (global::CoreXml.Serialization.XmlConverterFactory)new " + fullConv + "(); " +
                "global::System.Type __t = typeof(" + targetFqn + "); " +
                "global::System.Type? __u = global::System.Nullable.GetUnderlyingType(__t); " +
                "global::System.Type? __r = __f.CanConvert(__t) ? __t : (__u is not null && __f.CanConvert(__u) ? __u : null); " +
                "if (__r is null) throw new global::System.InvalidOperationException(\"Converter factory '\" + __f.GetType() + \"' cannot convert '\" + __t + \"'.\"); " +
                "var __c = __f.CreateConverter(__r, Default.Options); " +
                "if (__c is null || __c is global::CoreXml.Serialization.XmlConverterFactory || __c.Type != __r) " +
                "throw new global::System.InvalidOperationException(\"Converter factory '\" + __f.GetType() + \"' returned an invalid converter for '\" + __r + \"'.\"); " +
                "return __c; }))()";
        }
        if (convertedTypeArg is null)
        {
            error = $"converter '{converterType.ToDisplayString()}' must derive from XmlConverter<T> or XmlConverterFactory";
            return null;
        }

        if (!SymbolEqualityComparer.Default.Equals(convertedTypeArg, targetType) &&
            !SymbolEqualityComparer.Default.Equals(convertedTypeArg, effectiveTarget))
        {
            error = $"converter '{converterType.ToDisplayString()}' converts '{convertedTypeArg.ToDisplayString()}', not '{targetType.ToDisplayString()}'";
            return null;
        }

        return "new " + fullConv + "()";
    }

    private static INamedTypeSymbol? ConstructConverterType(
        INamedTypeSymbol definition,
        ReadOnlySpan<ITypeSymbol> arguments,
        Dictionary<ITypeParameterSymbol, ITypeSymbol> argMap)
    {
        int offset = arguments.Length - definition.Arity;
        if (definition.ContainingType is { } parent)
        {
            // Rebind even a non-generic leaf so its base type sees the closed parent.
            INamedTypeSymbol? containing = ConstructConverterType(parent, arguments[..offset], argMap);
            if (containing is null || RebindNestedType(containing, definition) is not { } rebound)
                return null;
            definition = rebound;
        }
        // Use rebound parameters so constraints can refer to types nested in the closed parent.
        for (int i = 0; i < definition.Arity; i++)
            argMap.Add(definition.TypeParameters[i], arguments[offset + i]);
        return definition.Arity == 0 ? definition : definition.Construct(arguments[offset..].ToArray());
    }

    private static bool IsPubliclyAccessibleOrSameAssembly(INamedTypeSymbol type, IAssemblySymbol consumerAssembly)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (cur.DeclaredAccessibility == Accessibility.Public) continue;
            if (cur.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal &&
                SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, consumerAssembly)) continue;
            return false;
        }
        return true;
    }

    private static bool IsSupportedExtensionDataType(IModuleSymbol module, ITypeSymbol type, out bool isReadOnlyTarget)
    {
        isReadOnlyTarget = false;
        if (type is not INamedTypeSymbol named) return false;
        if (IsFrameworkType(module, named, "System.Xml.Linq.XElement"))
            return true;
        if (!named.IsGenericType) return false;
        if (named.TypeArguments.Length == 1 && named.TypeArguments[0] is INamedTypeSymbol elemNamed && IsFrameworkType(module, elemNamed, "System.Xml.Linq.XElement"))
        {
            if (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IList`1") ||
                IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.List`1"))
                return true;
            if (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IReadOnlyList`1"))
            {
                isReadOnlyTarget = true;
                return true;
            }
        }
        if (named.TypeArguments.Length == 2)
        {
            bool isDict = IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IDictionary`2") ||
                          IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.Dictionary`2");
            bool isRoDict = IsFrameworkType(module, named.OriginalDefinition, "System.Collections.Generic.IReadOnlyDictionary`2");
            if (!isDict && !isRoDict) return false;
            isReadOnlyTarget = isRoDict;
            ITypeSymbol key = named.TypeArguments[0];
            ITypeSymbol val = named.TypeArguments[1];
            bool keyIsString = key.SpecialType == SpecialType.System_String;
            bool keyIsXName = key is INamedTypeSymbol kn && IsFrameworkType(module, kn, "System.Xml.Linq.XName");
            bool valIsObject = val.SpecialType == SpecialType.System_Object;
            bool valIsString = val.SpecialType == SpecialType.System_String;
            bool valIsXElement = val is INamedTypeSymbol vn && IsFrameworkType(module, vn, "System.Xml.Linq.XElement");
            if (keyIsString && (valIsObject || valIsString || valIsXElement)) return true;
            if (keyIsXName && valIsXElement) return true;
        }
        return false;
    }

    private static string? ValidateExtensionDataMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model,
        out ISymbol? extMember)
    {
        extMember = null;
        ISymbol[] extMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).ExtensionDataMembers;
        if (extMembers.Length == 0) return null;
        if (extMembers.Length > 1)
            return $"type '{model.Name}' cannot declare more than one [XmlExtensionData] member";
        extMember = extMembers[0];
        if (UnmappedAttribute(model, coreAssembly) is { } unmapped && unmapped.ConstructorArguments.Length > 0 &&
            unmapped.ConstructorArguments[0].Value is int uVal && uVal == 1)
            return $"type '{model.Name}' cannot combine [XmlExtensionData] with XmlUnmappedMemberHandling.Disallow";

        ITypeSymbol memberType;
        bool hasWritableSetter;
        if (extMember is IPropertySymbol prop)
        {
            if (prop.IsStatic || prop.IsIndexer || prop.GetMethod is null || IsErrorObsolete(prop) || IsErrorObsolete(prop.GetMethod))
                return $"[XmlExtensionData] property '{prop.Name}' must be a readable non-static non-indexed instance property";
            memberType = prop.Type;
            hasWritableSetter = prop.SetMethod is not null && !IsErrorObsolete(prop.SetMethod);
            if ((prop.GetMethod.DeclaredAccessibility != Accessibility.Public ||
                 (hasWritableSetter && (prop.SetMethod!.DeclaredAccessibility != Accessibility.Public || prop.SetMethod.IsInitOnly))) &&
                !CanEmitUnsafeAccessors(module, binding))
                return $"non-public [XmlExtensionData] property '{prop.Name}' requires UnsafeAccessorAttribute";
        }
        else if (extMember is IFieldSymbol field)
        {
            if (field.IsStatic || field.IsConst || field.IsVolatile || IsErrorObsolete(field))
                return $"[XmlExtensionData] field '{field.Name}' must be a non-static non-const instance field";
            memberType = field.Type;
            hasWritableSetter = !field.IsReadOnly;
            if (field.DeclaredAccessibility != Accessibility.Public && !CanEmitUnsafeAccessors(module, binding))
                return $"non-public [XmlExtensionData] field '{field.Name}' requires UnsafeAccessorAttribute";
        }
        else
        {
            return $"[XmlExtensionData] member '{extMember.Name}' is unsupported";
        }

        if (!IsSupportedExtensionDataType(module, memberType, out bool isReadOnlyTarget))
            return $"[XmlExtensionData] member '{extMember.Name}' type '{memberType.ToDisplayString()}' is unsupported";
        if (isReadOnlyTarget && !hasWritableSetter)
            return $"read-only [XmlExtensionData] member '{extMember.Name}' requires a writable setter";
        if (!CanEmitType(binding, memberType))
            return $"[XmlExtensionData] member '{extMember.Name}' type cannot be emitted";
        return null;
    }

    private static bool NeedsUnsafeExtensionDataGetter(ISymbol extMember) =>
        extMember is IPropertySymbol p && p.GetMethod is { DeclaredAccessibility: not Accessibility.Public };

    private static bool NeedsUnsafeExtensionDataSetter(ISymbol extMember) =>
        extMember is IPropertySymbol p && p.SetMethod is { } s && !IsErrorObsolete(s) && (s.DeclaredAccessibility != Accessibility.Public || s.IsInitOnly);

    private static bool NeedsUnsafeExtensionDataField(ISymbol extMember) =>
        extMember is IFieldSymbol f && f.DeclaredAccessibility != Accessibility.Public;

    private static void EmitExtensionDataUnsafeAccessors(SourceWriter w, int modelIndex, ISymbol extMember)
    {
        if (extMember is IPropertySymbol prop)
        {
            if (NeedsUnsafeExtensionDataGetter(prop))
                EmitUnsafePropertyGetterDecl(w, modelIndex, 999990, prop);
            if (NeedsUnsafeExtensionDataSetter(prop))
                EmitUnsafePropertySetterDecl(w, modelIndex, 999990, prop);
        }
        else if (extMember is IFieldSymbol field && NeedsUnsafeExtensionDataField(field))
        {
            EmitUnsafeFieldDecl(w, modelIndex, 999990, field);
        }
    }

    private static void CollectExtensionDataUnsafeMemberNames(ISymbol extMember, int modelIndex, List<string> reserved)
    {
        if (extMember is IPropertySymbol prop)
        {
            if (NeedsUnsafeExtensionDataGetter(prop))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Get999990"));
            if (NeedsUnsafeExtensionDataSetter(prop))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Set999990"));
        }
        else if (extMember is IFieldSymbol field && NeedsUnsafeExtensionDataField(field))
        {
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Field999990"));
        }
    }

    private static void AppendWithExtensionData(SourceWriter w, int modelIndex, ISymbol extMember)
    {
        if (extMember is IPropertySymbol prop)
        {
            string declaring = FormatTypeNoTupleNames(prop.ContainingType);
            bool isValueType = prop.ContainingType.IsValueType;
            string receiver = isValueType && prop.GetMethod is { IsReadOnly: false }
                ? StructReceiver(prop.ContainingType, "o")
                : "((" + declaring + ")o)";
            string unsafeTarget = isValueType ? "ref " + StructReceiver(prop.ContainingType, "o") : "((" + declaring + ")o)";
            string propTypeFull = FormatTypeNoTupleNames(prop.Type, includeNullable: false);
            string propCastType = FormatTypeForNonNullableGenericOwner(prop.OriginalDefinition.Type, prop.Type, prop.ContainingType);
            string getExpr = NeedsUnsafeExtensionDataGetter(prop)
                ? FormatUnsafeAccessorCallTarget(modelIndex, "Get", 999990, prop.ContainingType) + "(" + unsafeTarget + ")"
                : receiver + "." + Escape(prop.Name);
            string setExpr = prop.SetMethod is null || IsErrorObsolete(prop.SetMethod)
                ? "null"
                : NeedsUnsafeExtensionDataSetter(prop)
                    ? "static (o,v) => " + FormatUnsafeAccessorCallTarget(modelIndex, "Set", 999990, prop.ContainingType) + "(" + unsafeTarget + ", (" + propCastType + ")v!)"
                    : "static (o,v) => " + (isValueType ? StructReceiver(prop.ContainingType, "o") : "((" + declaring + ")o)") + "." + Escape(prop.Name) + " = (" + propCastType + ")v!";
            w.Append($".WithExtensionData(typeof({propTypeFull}), static o => {getExpr}, {setExpr})");
        }
        else if (extMember is IFieldSymbol field)
        {
            string declaring = FormatTypeNoTupleNames(field.ContainingType);
            bool isValueType = field.ContainingType.IsValueType;
            string receiver = "((" + declaring + ")o)";
            string unsafeTarget = isValueType ? "ref " + StructReceiver(field.ContainingType, "o") : receiver;
            string fieldTypeFull = FormatTypeNoTupleNames(field.Type, includeNullable: false);
            string fieldCastType = FormatTypeForNonNullableGenericOwner(field.OriginalDefinition.Type, field.Type, field.ContainingType);
            string fieldAccess = NeedsUnsafeExtensionDataField(field)
                ? FormatUnsafeAccessorCallTarget(modelIndex, "Field", 999990, field.ContainingType) + "(" + unsafeTarget + ")"
                : receiver + "." + Escape(field.Name);
            string fieldSetAccess = NeedsUnsafeExtensionDataField(field)
                ? fieldAccess
                : (isValueType ? StructReceiver(field.ContainingType, "o") + "." + Escape(field.Name) : fieldAccess);
            string setExpr = field.IsReadOnly
                ? "null"
                : "static (o,v) => " + fieldSetAccess + " = (" + fieldCastType + ")v!";
            w.Append($".WithExtensionData(typeof({fieldTypeFull}), static o => {fieldAccess}, {setExpr})");
        }
    }

    private static bool IsSupportedNamespaceDeclarationsType(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named) return false;
        var stxNs = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlSerializerNamespaces");
        if (stxNs is not null && SymbolEqualityComparer.Default.Equals(named, stxNs))
            return true;
        if (string.Equals(named.MetadataName, "XmlSerializerNamespaces", StringComparison.Ordinal) &&
            named.ContainingNamespace is { Name: "Serialization",
                ContainingNamespace: { Name: "Xml",
                    ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } })
            return true;
        if (named.TypeArguments.Length == 2 &&
            named.TypeArguments[0].SpecialType == SpecialType.System_String &&
            named.TypeArguments[1].SpecialType == SpecialType.System_String)
        {
            string? orig = named.OriginalDefinition?.ToDisplayString();
            if (orig is "System.Collections.Generic.Dictionary<TKey, TValue>" or
                "System.Collections.Generic.IDictionary<TKey, TValue>" or
                "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>")
                return true;
        }
        return false;
    }

    private static bool HasConflictingNamespaceDeclarationsAttributes(IAssemblySymbol coreAssembly, ISymbol member)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        foreach (var attr in member.GetAttributes())
        {
            var ac = attr.AttributeClass;
            if (ac is null) continue;
            if (SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlElementAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlAttributeAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlTextAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlRequiredAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlExtensionDataAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlAnyElementAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlAnyAttributeAttribute")) ||
                SymbolEqualityComparer.Default.Equals(ac, core.GetType("CoreXml.Serialization.XmlIgnoreAttribute")))
                return true;
        }
        return false;
    }

    private static string? ValidateNamespaceDeclarationsMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        INamedTypeSymbol model,
        out ISymbol? nsMember)
    {
        nsMember = null;
        ISymbol[] nsMembers = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).NamespaceDeclarationsMembers;
        if (nsMembers.Length == 0) return null;
        if (model.TypeKind != TypeKind.Class)
            return $"[XmlNamespaceDeclarations] on '{model.Name}' is only supported on reference types";
        if (nsMembers.Length > 1)
            return $"type '{model.Name}' cannot declare more than one [XmlNamespaceDeclarations] member";
        nsMember = nsMembers[0];
        if (HasConflictingNamespaceDeclarationsAttributes(coreAssembly, nsMember))
            return $"[XmlNamespaceDeclarations] member '{nsMember.Name}' on '{model.Name}' cannot be combined with other XML mapping attributes";

        ITypeSymbol memberType;
        if (nsMember is IPropertySymbol prop)
        {
            if (prop.IsStatic || prop.IsIndexer || IsErrorObsolete(prop))
                return $"[XmlNamespaceDeclarations] property '{prop.Name}' must be a non-static non-indexed instance property";
            bool hasGet = prop.GetMethod is not null && !IsErrorObsolete(prop.GetMethod);
            bool hasSet = prop.SetMethod is not null && !IsErrorObsolete(prop.SetMethod);
            if (!hasGet && !hasSet)
                return $"[XmlNamespaceDeclarations] property '{prop.Name}' requires a getter or setter";
            memberType = prop.Type;
            if (((hasGet && prop.GetMethod!.DeclaredAccessibility != Accessibility.Public) ||
                 (hasSet && (prop.SetMethod!.DeclaredAccessibility != Accessibility.Public || prop.SetMethod.IsInitOnly))) &&
                !CanEmitUnsafeAccessors(module, binding))
                return $"non-public [XmlNamespaceDeclarations] property '{prop.Name}' requires UnsafeAccessorAttribute";
        }
        else if (nsMember is IFieldSymbol field)
        {
            if (field.IsStatic || field.IsConst || field.IsVolatile || IsErrorObsolete(field))
                return $"[XmlNamespaceDeclarations] field '{field.Name}' must be a non-static non-const instance field";
            memberType = field.Type;
            if (field.DeclaredAccessibility != Accessibility.Public && !CanEmitUnsafeAccessors(module, binding))
                return $"non-public [XmlNamespaceDeclarations] field '{field.Name}' requires UnsafeAccessorAttribute";
        }
        else
        {
            return $"[XmlNamespaceDeclarations] member '{nsMember.Name}' is unsupported";
        }

        if (!IsSupportedNamespaceDeclarationsType(coreAssembly, module, memberType))
            return $"[XmlNamespaceDeclarations] member '{nsMember.Name}' type '{memberType.ToDisplayString()}' is unsupported";
        if (!CanEmitType(binding, memberType))
            return $"[XmlNamespaceDeclarations] member '{nsMember.Name}' type cannot be emitted";
        return null;
    }

    private static void EmitNamespaceDeclarationsUnsafeAccessors(SourceWriter w, int modelIndex, ISymbol nsMember)
    {
        if (nsMember is IPropertySymbol prop)
        {
            if (NeedsUnsafeExtensionDataGetter(prop))
                EmitUnsafePropertyGetterDecl(w, modelIndex, 999991, prop);
            if (NeedsUnsafeExtensionDataSetter(prop))
                EmitUnsafePropertySetterDecl(w, modelIndex, 999991, prop);
        }
        else if (nsMember is IFieldSymbol field && NeedsUnsafeExtensionDataField(field))
        {
            EmitUnsafeFieldDecl(w, modelIndex, 999991, field);
        }
    }

    private static void CollectNamespaceDeclarationsUnsafeMemberNames(ISymbol nsMember, int modelIndex, List<string> reserved)
    {
        if (nsMember is IPropertySymbol prop)
        {
            if (NeedsUnsafeExtensionDataGetter(prop))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Get999991"));
            if (NeedsUnsafeExtensionDataSetter(prop))
                reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Set999991"));
        }
        else if (nsMember is IFieldSymbol field && NeedsUnsafeExtensionDataField(field))
        {
            reserved.Add(string.Create(CultureInfo.InvariantCulture, $"__xmlInfo{modelIndex}Field999991"));
        }
    }

    private static void AppendWithNamespaceDeclarations(SourceWriter w, int modelIndex, ISymbol nsMember)
    {
        var format = SymbolDisplayFormat.FullyQualifiedFormat;
        var castFormat = format.WithMiscellaneousOptions(format.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        if (nsMember is IPropertySymbol prop)
        {
            string declaring = prop.ContainingType.ToDisplayString(format);
            string receiver = "((" + declaring + ")o)";
            string getExpr = prop.GetMethod is null || IsErrorObsolete(prop.GetMethod)
                ? "null"
                : NeedsUnsafeExtensionDataGetter(prop)
                    ? "static o => " + FormatUnsafeAccessorCallTarget(modelIndex, "Get", 999991, prop.ContainingType) + "(" + receiver + ")"
                    : "static o => " + receiver + "." + Escape(prop.Name);
            string setExpr = prop.SetMethod is null || IsErrorObsolete(prop.SetMethod)
                ? "null"
                : NeedsUnsafeExtensionDataSetter(prop)
                    ? "static (o,v) => " + FormatUnsafeAccessorCallTarget(modelIndex, "Set", 999991, prop.ContainingType) + "(" + receiver + ", (" + prop.Type.ToDisplayString(castFormat) + ")v!)"
                    : "static (o,v) => " + receiver + "." + Escape(prop.Name) + " = (" + prop.Type.ToDisplayString(castFormat) + ")v!";
            w.Append($".WithNamespaceDeclarations(typeof({prop.Type.ToDisplayString(format)}), {getExpr}, {setExpr})");
        }
        else if (nsMember is IFieldSymbol field)
        {
            string declaring = field.ContainingType.ToDisplayString(format);
            string receiver = "((" + declaring + ")o)";
            string fieldAccess = NeedsUnsafeExtensionDataField(field)
                ? FormatUnsafeAccessorCallTarget(modelIndex, "Field", 999991, field.ContainingType) + "(" + receiver + ")"
                : receiver + "." + Escape(field.Name);
            string setExpr = field.IsReadOnly
                ? "null"
                : "static (o,v) => " + fieldAccess + " = (" + field.Type.ToDisplayString(castFormat) + ")v!";
            w.Append($".WithNamespaceDeclarations(typeof({field.Type.ToDisplayString(format)}), static o => {fieldAccess}, {setExpr})");
        }
    }
}
