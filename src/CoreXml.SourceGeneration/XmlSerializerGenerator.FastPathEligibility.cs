using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const int MaxClosedGenericNestingDepth = 16;
    private const int MaxSmallBoundedEnumUtf8Bytes = 256;
    private const int MaxNestedFastDictionaryValueDepth = 4;

    private static void CollectNestedFastLeafTypes(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        List<ITypeSymbol> leaves,
        int depth = 0)
    {
        if (depth <= MaxNestedFastDictionaryValueDepth + 2)
        {
            if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            {
                CollectNestedFastLeafTypes(coreAssembly, module, itemType, leaves, depth + 1);
                return;
            }
            if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out var valueType))
            {
                CollectNestedFastLeafTypes(coreAssembly, module, valueType, leaves, depth + 1);
                return;
            }
        }
        leaves.Add(type);
    }

    private static bool TypeContainsFastDictionary(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        int depth = 0)
    {
        if (depth > MaxNestedFastDictionaryValueDepth + 2)
            return false;
        if (TryClassifyFastDictionary(coreAssembly, module, type, out _, out _))
            return true;
        if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
            return TypeContainsFastDictionary(coreAssembly, module, itemType, depth + 1);
        return false;
    }

    private static bool HasComplexArrayItemRules(GeneratedArrayItemRule[] rules)
    {
        if (rules.Length > 1) return true;
        if (rules.Length == 1)
        {
            var r = rules[0];
            return r.ItemType is not null || !r.IsNullable || r.NestingLevel != 0;
        }
        return false;
    }

    private static void CollectFastMemberLeafTypes(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        in FastMember elem,
        List<ITypeSymbol> leaves)
    {
        if (elem.ChoicePlan is { } cp)
        {
            for (int bi = 0; bi < cp.Branches.Length; bi++)
                CollectNestedFastLeafTypes(coreAssembly, module, cp.Branches[bi].BranchType, leaves);
            return;
        }
        if (elem.ArrayItemRules.Length > 0)
        {
            bool hasTypedLevel0 = false;
            bool hasUntypedLevel0 = false;
            for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
            {
                var r = elem.ArrayItemRules[ri];
                if (r.NestingLevel == 0)
                {
                    if (r.ItemType is not null) hasTypedLevel0 = true;
                    else hasUntypedLevel0 = true;
                }
                if (r.ItemType is { } rt)
                    CollectNestedFastLeafTypes(coreAssembly, module, rt, leaves);
            }
            if (!hasTypedLevel0 || hasUntypedLevel0)
                CollectNestedFastLeafTypes(coreAssembly, module, elem.Type, leaves);
            return;
        }
        CollectNestedFastLeafTypes(coreAssembly, module, elem.Type, leaves);
    }

    private static bool MemberContainsFastDictionary(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        in FastMember elem)
    {
        if (elem.ChoicePlan is { } cp)
        {
            for (int bi = 0; bi < cp.Branches.Length; bi++)
            {
                if (TypeContainsFastDictionary(coreAssembly, module, cp.Branches[bi].BranchType))
                    return true;
            }
            return false;
        }
        if (elem.ArrayItemRules.Length > 0)
        {
            for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
            {
                if (elem.ArrayItemRules[ri].ItemType is { } rt && TypeContainsFastDictionary(coreAssembly, module, rt))
                    return true;
            }
        }
        return TypeContainsFastDictionary(coreAssembly, module, elem.Type);
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithDictionaries(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    if (TypeContainsFastDictionary(coreAssembly, module, up.Cases[ci].NonNullCaseType))
                    {
                        set.Add(m);
                        break;
                    }
                }
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || elem.IsLeafConverter)
                    continue;
                if (MemberContainsFastDictionary(coreAssembly, module, elem))
                {
                    set.Add(m);
                    break;
                }
            }
        }
        return PropagateModelGraphFlag(coreAssembly, module, models, set, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
    }

    private static bool RootHasDictionary(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> dictModels)
    {
        if (TypeContainsFastDictionary(coreAssembly, module, rootType))
            return true;
        var leaves = new List<ITypeSymbol>();
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol named && dictModels.Contains(named))
                return true;
        }
        return false;
    }

    private static readonly System.Buffers.SearchValues<char> s_xmlTextEscapeChars = System.Buffers.SearchValues.Create("&<>\r");

    private enum FastReadConstructionKind
    {
        Unsupported = 0,
        DirectParameterless = 1,
        PreserveInitOnlyUnsafe = 2,
        ScalarCtorOrInitializer = 3,
    }

    private readonly struct FastReadConstructionPlan
    {
        public FastReadConstructionKind Kind { get; }
        public IMethodSymbol? Constructor { get; }
        public IPropertySymbol[] Initializers { get; }
        public bool UsesUnsafeConstructor { get; }
        public bool UsesUnsafeInitSetters { get; }

        public FastReadConstructionPlan(
            FastReadConstructionKind kind,
            IMethodSymbol? constructor,
            IPropertySymbol[] initializers,
            bool usesUnsafeConstructor,
            bool usesUnsafeInitSetters = false)
        {
            Kind = kind;
            Constructor = constructor;
            Initializers = initializers;
            UsesUnsafeConstructor = usesUnsafeConstructor;
            UsesUnsafeInitSetters = usesUnsafeInitSetters;
        }
    }

    private sealed class FastEnumMember
    {
        public string WireName { get; }
        public string TextEscapedWireName { get; }
        public string AttrEscapedWireName { get; }
        public long RawValue { get; }
        public bool IsPrimaryValue { get; }

        public FastEnumMember(
            string wireName,
            string textEscapedWireName,
            string attrEscapedWireName,
            long rawValue,
            bool isPrimaryValue)
        {
            WireName = wireName;
            TextEscapedWireName = textEscapedWireName;
            AttrEscapedWireName = attrEscapedWireName;
            RawValue = rawValue;
            IsPrimaryValue = isPrimaryValue;
        }
    }

    private sealed class FastEnumPlan
    {
        public INamedTypeSymbol EnumType { get; }
        public SpecialType UnderlyingSpecialType { get; }
        public string WriteDisplay { get; }
        public string ShortName { get; }
        public bool IsFlags { get; }
        public bool HasOversizedUlongMember { get; }
        public bool HasZeroMember { get; }
        public bool HasEmptyWireName { get; }
        public long? EmptyWireMemberValue { get; }
        public bool HasAttrSpecificEscapes { get; }
        public int MaxEscapedUtf8Bytes { get; }
        public FastEnumMember[] Members { get; }

        public bool CanFormatEmpty => !HasOversizedUlongMember && ((IsFlags && !HasZeroMember) || HasEmptyWireName);
        public bool AcceptsEmptyOnRead => !HasOversizedUlongMember && (IsFlags || HasEmptyWireName);

        public FastEnumPlan(
            INamedTypeSymbol enumType,
            SpecialType underlyingSpecialType,
            string writeDisplay,
            string shortName,
            bool isFlags,
            bool hasOversizedUlongMember,
            bool hasZeroMember,
            bool hasEmptyWireName,
            long? emptyWireMemberValue,
            bool hasAttrSpecificEscapes,
            int maxEscapedUtf8Bytes,
            FastEnumMember[] members)
        {
            EnumType = enumType;
            UnderlyingSpecialType = underlyingSpecialType;
            WriteDisplay = writeDisplay;
            ShortName = shortName;
            IsFlags = isFlags;
            HasOversizedUlongMember = hasOversizedUlongMember;
            HasZeroMember = hasZeroMember;
            HasEmptyWireName = hasEmptyWireName;
            EmptyWireMemberValue = emptyWireMemberValue;
            HasAttrSpecificEscapes = hasAttrSpecificEscapes;
            MaxEscapedUtf8Bytes = maxEscapedUtf8Bytes;
            Members = members;
        }
    }

    private enum GenIgnoreWriteMode : byte
    {
        Inherit = 0,
        NeverIgnore = 1,
        WhenWritingNull = 2,
        WhenWritingDefault = 3,
        AlwaysOmit = 4,
    }

    private readonly struct FastDefaultValuePlan
    {
        public bool HasDefault { get; }
        public bool IsNull { get; }
        public string LiteralExpr { get; }
        public string AssignExpr { get; }
        public string BoxedExpr { get; }
        public bool IsString { get; }
        public bool UseEquals { get; }

        public FastDefaultValuePlan(
            bool hasDefault,
            bool isNull,
            string literalExpr,
            string assignExpr,
            string boxedExpr,
            bool isString = false,
            bool useEquals = false)
        {
            HasDefault = hasDefault;
            IsNull = isNull;
            LiteralExpr = literalExpr;
            AssignExpr = assignExpr;
            BoxedExpr = boxedExpr;
            IsString = isString;
            UseEquals = useEquals;
        }

        public string MatchCondition(string nonNullExpr)
        {
            if (IsNull) return "false";
            if (IsString) return "string.Equals(" + nonNullExpr + ", " + LiteralExpr + ", global::System.StringComparison.Ordinal)";
            if (UseEquals) return nonNullExpr + ".Equals(" + LiteralExpr + ")";
            return nonNullExpr + " == " + LiteralExpr;
        }
    }

    private static bool TryResolveFastDefaultValue(
        IAssemblySymbol coreAssembly,
        ISymbol member,
        ITypeSymbol memberType,
        out FastDefaultValuePlan plan)
    {
        plan = default;
        if (!TryGetDefaultValueAttribute(member, out AttributeData? attr) || attr is null)
            return true;

        ITypeSymbol actual = UnwrapNullable(coreAssembly, memberType);
        bool isNullableVal = IsNullableValueType(memberType);
        bool canBeNull = memberType.IsReferenceType || isNullableVal;

        if (attr.ConstructorArguments.Length == 1)
        {
            TypedConstant arg = attr.ConstructorArguments[0];
            if (arg.IsNull)
            {
                if (!canBeNull)
                    return false;
                plan = new FastDefaultValuePlan(hasDefault: true, isNull: true, literalExpr: "null", assignExpr: "null!", boxedExpr: "null");
                return true;
            }
            if (arg.Kind == TypedConstantKind.Enum && arg.Type is INamedTypeSymbol argEnum && arg.Value is not null)
            {
                if (actual is INamedTypeSymbol actualEnum && actualEnum.TypeKind == TypeKind.Enum &&
                    SymbolEqualityComparer.Default.Equals(argEnum, actualEnum) &&
                    actualEnum.EnumUnderlyingType is { } underlying)
                {
                    string lit = FormatTypedEnumConstant(actualEnum, underlying.SpecialType, arg.Value);
                    plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: "(object)" + lit);
                    return true;
                }
                return false;
            }
            if (arg.Kind == TypedConstantKind.Primitive && arg.Value is not null)
            {
                if (actual.SpecialType == SpecialType.System_String)
                {
                    if (arg.Value is string s)
                    {
                        string lit = Literal(s);
                        plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: lit, isString: true);
                        return true;
                    }
                    return false;
                }
                if (actual.SpecialType == SpecialType.System_Boolean)
                {
                    if (arg.Value is bool flag)
                    {
                        string lit = flag ? "true" : "false";
                        plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: lit);
                        return true;
                    }
                    return false;
                }
                if (actual.SpecialType == SpecialType.System_Char)
                {
                    if (arg.Value is char ch)
                    {
                        string lit = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(ch, quote: true);
                        plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: lit);
                        return true;
                    }
                    return false;
                }
                if (actual is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum &&
                    enumNamed.EnumUnderlyingType is { } enumUnderlying &&
                    arg.Value is sbyte or byte or short or ushort or int or uint or long or ulong)
                {
                    if (!TryConvertNumericConstant(arg.Value, enumUnderlying.SpecialType, out object? convertedEnumRaw) || convertedEnumRaw is null)
                        return false;
                    string lit = FormatTypedEnumConstant(enumNamed, enumUnderlying.SpecialType, convertedEnumRaw);
                    plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: "(object)" + lit);
                    return true;
                }
                if (arg.Value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal &&
                    TryFormatNumericDefaultLiteral(arg.Value, actual.SpecialType, out string? numLit, out bool useEquals) &&
                    numLit is not null)
                {
                    plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: numLit, assignExpr: numLit, boxedExpr: "(object)" + numLit, useEquals: useEquals);
                    return true;
                }
            }
            return false;
        }

        if (attr.ConstructorArguments.Length == 2 &&
            attr.ConstructorArguments[0].Kind == TypedConstantKind.Type &&
            attr.ConstructorArguments[0].Value is ITypeSymbol targetType &&
            attr.ConstructorArguments[1].Value is string strVal)
        {
            if (targetType.SpecialType == SpecialType.System_Decimal && actual.SpecialType == SpecialType.System_Decimal &&
                decimal.TryParse(strVal, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal dec))
            {
                string lit = dec.ToString(CultureInfo.InvariantCulture) + "m";
                plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: "(object)" + lit);
                return true;
            }
            if (actual is INamedTypeSymbol enumNamed && actual.TypeKind == TypeKind.Enum &&
                SymbolEqualityComparer.Default.Equals(targetType, actual) &&
                TryAnalyzeFastEnum(coreAssembly, enumNamed, out var enumPlan) &&
                enumPlan is not null && !enumPlan.IsFlags && !enumPlan.HasOversizedUlongMember)
            {
                for (int i = 0; i < enumPlan.Members.Length; i++)
                {
                    if (string.Equals(enumPlan.Members[i].WireName, strVal, StringComparison.Ordinal))
                    {
                        string lit = FormatEnumCaseConstant(enumPlan.EnumType, enumPlan.UnderlyingSpecialType, enumPlan.Members[i].RawValue);
                        plan = new FastDefaultValuePlan(hasDefault: true, isNull: false, literalExpr: lit, assignExpr: lit, boxedExpr: "(object)" + lit);
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static string FormatTypedEnumConstant(INamedTypeSymbol enumType, SpecialType underlying, object rawObj)
    {
        string full = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (underlying == SpecialType.System_UInt64)
            return "(" + full + ")(" + Convert.ToUInt64(rawObj, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "UL)";
        long rawVal = Convert.ToInt64(rawObj, CultureInfo.InvariantCulture);
        return FormatEnumCaseConstant(enumType, underlying, rawVal);
    }

    private static bool TryConvertNumericConstant(object rawValue, SpecialType targetType, out object? converted)
    {
        converted = null;
        Type? clrType = targetType switch
        {
            SpecialType.System_SByte => typeof(sbyte),
            SpecialType.System_Byte => typeof(byte),
            SpecialType.System_Int16 => typeof(short),
            SpecialType.System_UInt16 => typeof(ushort),
            SpecialType.System_Int32 => typeof(int),
            SpecialType.System_UInt32 => typeof(uint),
            SpecialType.System_Int64 => typeof(long),
            SpecialType.System_UInt64 => typeof(ulong),
            SpecialType.System_Single => typeof(float),
            SpecialType.System_Double => typeof(double),
            SpecialType.System_Decimal => typeof(decimal),
            _ => null,
        };
        if (clrType is null)
            return false;
        try
        {
            converted = Convert.ChangeType(rawValue, clrType, CultureInfo.InvariantCulture);
            return converted is not null;
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private static bool TryFormatNumericDefaultLiteral(object rawValue, SpecialType targetType, out string? literal, out bool useEquals)
    {
        literal = null;
        useEquals = false;
        if (!TryConvertNumericConstant(rawValue, targetType, out object? converted) || converted is null)
            return false;
        switch (targetType)
        {
            case SpecialType.System_SByte:
                literal = "(sbyte)(" + ((sbyte)converted).ToString(CultureInfo.InvariantCulture) + ")";
                return true;
            case SpecialType.System_Byte:
                literal = "(byte)(" + ((byte)converted).ToString(CultureInfo.InvariantCulture) + ")";
                return true;
            case SpecialType.System_Int16:
                literal = "(short)(" + ((short)converted).ToString(CultureInfo.InvariantCulture) + ")";
                return true;
            case SpecialType.System_UInt16:
                literal = "(ushort)(" + ((ushort)converted).ToString(CultureInfo.InvariantCulture) + ")";
                return true;
            case SpecialType.System_Int32:
                int iv = (int)converted;
                literal = iv == int.MinValue ? "int.MinValue" : iv.ToString(CultureInfo.InvariantCulture);
                return true;
            case SpecialType.System_UInt32:
                literal = ((uint)converted).ToString(CultureInfo.InvariantCulture) + "U";
                return true;
            case SpecialType.System_Int64:
                long lv = (long)converted;
                literal = lv == long.MinValue ? "long.MinValue" : lv.ToString(CultureInfo.InvariantCulture) + "L";
                return true;
            case SpecialType.System_UInt64:
                literal = ((ulong)converted).ToString(CultureInfo.InvariantCulture) + "UL";
                return true;
            case SpecialType.System_Single:
                useEquals = true;
                literal = FormatFloatDefaultLiteral((float)converted);
                return true;
            case SpecialType.System_Double:
                useEquals = true;
                literal = FormatDoubleDefaultLiteral((double)converted);
                return true;
            case SpecialType.System_Decimal:
                literal = ((decimal)converted).ToString(CultureInfo.InvariantCulture) + "m";
                return true;
            default:
                return false;
        }
    }

    private readonly struct FastMember
    {
        public ISymbol Symbol { get; }
        public IPropertySymbol? Property => Symbol as IPropertySymbol;
        public IFieldSymbol? Field => Symbol as IFieldSymbol;
        public bool IsField => Symbol is IFieldSymbol;
        public ITypeSymbol Type { get; }
        public string Name => Symbol.Name;
        public INamedTypeSymbol ContainingType => Symbol.ContainingType;
        public string Kind { get; }
        public string XmlName { get; }
        public string Namespace { get; }
        public int Order { get; }
        public int? EffectiveIgnoreCondition { get; }
        public GenIgnoreWriteMode WriteIgnoreMode { get; }
        public bool IsRequired { get; }
        public bool IsUnwrapped { get; }
        public bool HasArrayItem { get; }
        public string? ArrayItemElementName { get; }
        public string? ArrayItemNamespace { get; }
        public bool IsXmlLanguage { get; }
        public bool IsGetNullable { get; }
        public bool IsSetNullable { get; }
        public bool IsLeafConverter { get; }
        public FastDefaultValuePlan DefaultValue { get; }
        public GeneratedChoicePlan? ChoicePlan { get; }
        public GeneratedArrayItemRule[] ArrayItemRules { get; }
        public bool ArrayIsNullable { get; }
        public bool IsChoice => ChoicePlan is not null;
        public bool HasComplexArrayRules => !ArrayIsNullable || HasComplexArrayItemRules(ArrayItemRules);
        public bool HasDefaultValue => DefaultValue.HasDefault;
        public string FastAttrName => IsXmlLanguage ? "xml:lang" : XmlName;
        public string? NamespaceOrNull => Namespace.Length == 0 ? null : Namespace;
        public bool IsIgnoredWhenReading => EffectiveIgnoreCondition == 5;

        public FastMember(
            ISymbol symbol,
            ITypeSymbol type,
            string kind,
            string xmlName,
            string ns,
            int order,
            int? effectiveIgnoreCondition,
            GenIgnoreWriteMode writeIgnoreMode,
            bool isRequired,
            bool isUnwrapped,
            bool hasArrayItem,
            string? arrayItemElementName,
            string? arrayItemNamespace,
            bool isXmlLanguage,
            bool isGetNullable,
            bool isSetNullable,
            bool isLeafConverter,
            FastDefaultValuePlan defaultValue,
            GeneratedChoicePlan? choicePlan = null,
            GeneratedArrayItemRule[]? arrayItemRules = null,
            bool arrayIsNullable = true)
        {
            Symbol = symbol;
            Type = type;
            Kind = kind;
            XmlName = xmlName;
            Namespace = ns;
            Order = order;
            EffectiveIgnoreCondition = effectiveIgnoreCondition;
            WriteIgnoreMode = writeIgnoreMode;
            IsRequired = isRequired;
            IsUnwrapped = isUnwrapped;
            HasArrayItem = hasArrayItem;
            ArrayItemElementName = arrayItemElementName;
            ArrayItemNamespace = arrayItemNamespace;
            IsXmlLanguage = isXmlLanguage;
            IsGetNullable = isGetNullable;
            IsSetNullable = isSetNullable;
            IsLeafConverter = isLeafConverter;
            DefaultValue = defaultValue;
            ChoicePlan = choicePlan;
            ArrayItemRules = arrayItemRules ?? [];
            ArrayIsNullable = arrayIsNullable;
        }
    }

    private static GenIgnoreWriteMode ComputeGenIgnoreWriteMode(bool isRequired, int? effCond)
    {
        if (isRequired || effCond is 0 or 5)
            return GenIgnoreWriteMode.NeverIgnore;
        return effCond switch
        {
            4 => GenIgnoreWriteMode.AlwaysOmit,
            3 => GenIgnoreWriteMode.WhenWritingNull,
            2 => GenIgnoreWriteMode.WhenWritingDefault,
            _ => GenIgnoreWriteMode.Inherit,
        };
    }

    private static FastMember BuildFastPropertyMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        IPropertySymbol property,
        string kind,
        int? typeIgnoreCondition,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        bool isText = string.Equals(kind, "Text", StringComparison.Ordinal);
        bool isRequired = IsEffectivelyRequired(coreAssembly, module, model, property, contextPreserveInitOnly);
        GeneratedChoicePlan? choicePlan = null;
        if (string.Equals(kind, "Element", StringComparison.Ordinal))
            TryAnalyzeChoice(coreAssembly, module, model, property, property.Type, out choicePlan, out _);
        string xmlName = choicePlan is not null ? choicePlan.Branches[0].Name : ResolveGeneratedPropertyName(coreAssembly, model, property, contextPropertyNamingPolicy);
        string ns = choicePlan is not null ? choicePlan.Branches[0].NamespaceUri : GetNamespace(coreAssembly, property);
        int order = Find(coreAssembly, property, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0;
        int? effCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, property, isText, isRequired, typeIgnoreCondition);
        var writeMode = ComputeGenIgnoreWriteMode(isRequired, effCond);
        bool isUnwrapped = choicePlan is not null
            ? choicePlan.IsCollection
            : (string.Equals(kind, "Element", StringComparison.Ordinal) && IsUnwrappedElement(coreAssembly, property));
        var pf = PropertyFactsCache.Get(property, coreAssembly);
        string? itemName = null;
        string? itemNs = null;
        bool hasArrayItem = choicePlan is null && GetArrayItem(coreAssembly, property, out itemName, out itemNs);
        GeneratedArrayItemRule[] arrayItemRules = choicePlan is null && string.Equals(kind, "Element", StringComparison.Ordinal) ? pf.ArrayItemRules : [];
        bool arrayIsNullable = choicePlan is not null || !string.Equals(kind, "Element", StringComparison.Ordinal) || pf.ArrayIsNullable;
        bool isXmlLang = string.Equals(kind, "Attribute", StringComparison.Ordinal) &&
            property.Type.SpecialType == SpecialType.System_String &&
            string.Equals(xmlName, "lang", StringComparison.Ordinal) &&
            string.Equals(ns, ReservedXmlNamespace, StringComparison.Ordinal);
        bool isGetNullable = MemberNullable(property, property.Type, output: true, model);
        var scalarCtor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        IParameterSymbol? ctorParam = scalarCtor is null
            ? null
            : GetInputParameters(scalarCtor).FirstOrDefault(a =>
                string.Equals(a.Name, property.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(a.Type, property.Type));
        bool isSetNullable = ctorParam is null
            ? MemberNullable(property, property.Type, output: false, model)
            : MemberNullable(ctorParam, ctorParam.Type, output: false, model);
        bool isLeafConv = choicePlan is null &&
            CoreAssemblyCache.Get(coreAssembly).CanEmitLeafConverterBridge &&
            string.Equals(kind, "Element", StringComparison.Ordinal) &&
            !isUnwrapped &&
            !hasArrayItem &&
            arrayItemRules.Length == 0 &&
            arrayIsNullable &&
            IsEligibleFastLeafConverterMember(coreAssembly, property, property.Type);
        _ = TryResolveFastDefaultValue(coreAssembly, property, property.Type, out var defPlan);
        return new FastMember(
            property, property.Type, kind, xmlName, ns, order, effCond, writeMode,
            isRequired, isUnwrapped, hasArrayItem, itemName, itemNs, isXmlLang,
            isGetNullable, isSetNullable, isLeafConv, defPlan, choicePlan, arrayItemRules, arrayIsNullable);
    }

    private static FastMember BuildFastFieldMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        IFieldSymbol field,
        int? typeIgnoreCondition,
        int contextPropertyNamingPolicy,
        bool isIncluded = false,
        bool isValueTuple = false)
    {
        GeneratedChoicePlan? choicePlan = null;
        if (!isValueTuple && isIncluded)
            TryAnalyzeChoice(coreAssembly, module, model, field, field.Type, out choicePlan, out _);
        string xmlName = choicePlan is not null
            ? choicePlan.Branches[0].Name
            : ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded: isIncluded || isValueTuple, contextPropertyNamingPolicy);
        string ns = choicePlan is not null
            ? choicePlan.Branches[0].NamespaceUri
            : (isValueTuple ? "" : (isIncluded ? IncludedFieldNamespace(coreAssembly, field) : FieldNamespace(coreAssembly, field)));
        int? effCond = isValueTuple ? null : GetFieldIgnoreCondition(coreAssembly, field, typeIgnoreCondition, out _);
        var writeMode = ComputeGenIgnoreWriteMode(isRequired: false, effCond);
        string? itemName = null;
        string? itemNs = null;
        bool hasArrayItem = !isValueTuple && choicePlan is null && GetFieldArrayItem(coreAssembly, field, out itemName, out itemNs);
        GeneratedArrayItemRule[] arrayItemRules = (!isValueTuple && choicePlan is null) ? GetMemberArrayItemRules(coreAssembly, field) : [];
        bool arrayIsNullable = isValueTuple || choicePlan is not null || GetFieldArrayNullability(coreAssembly, field);
        bool isGetNullable = MemberNullable(field, field.Type, output: true, model);
        bool isSetNullable = MemberNullable(field, field.Type, output: false, model);
        bool isLeafConv = !isValueTuple &&
            choicePlan is null &&
            CoreAssemblyCache.Get(coreAssembly).CanEmitLeafConverterBridge &&
            !hasArrayItem &&
            arrayItemRules.Length == 0 &&
            arrayIsNullable &&
            IsEligibleFastLeafConverterMember(coreAssembly, field, field.Type);
        FastDefaultValuePlan defPlan = default;
        if (!isValueTuple)
            _ = TryResolveFastDefaultValue(coreAssembly, field, field.Type, out defPlan);
        return new FastMember(
            field, field.Type, "Element", xmlName, ns, 0, effCond, writeMode,
            isRequired: false, isUnwrapped: choicePlan is { IsCollection: true }, hasArrayItem, itemName, itemNs, isXmlLanguage: false,
            isGetNullable, isSetNullable, isLeafConv, defPlan, choicePlan, arrayItemRules, arrayIsNullable);
    }

    private static bool ModelHasDirectCaseInsensitiveCollision(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
            return UnionHasDirectCaseInsensitiveCollision(coreAssembly, module, up, contextPreserveInitOnly, contextPropertyNamingPolicy);
        var attrs = GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (attrs.Length > 1)
        {
            for (int i = 0; i < attrs.Length; i++)
            {
                for (int j = i + 1; j < attrs.Length; j++)
                {
                    if (string.Equals(attrs[i].Namespace, attrs[j].Namespace, StringComparison.Ordinal) &&
                        string.Equals(attrs[i].XmlName, attrs[j].XmlName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }
        var elems = GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        if (elems.Length > 0)
        {
            var seenByNs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            for (int i = 0; i < elems.Length; i++)
            {
                if (elems[i].ChoicePlan is { } cp)
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        var br = cp.Branches[bi];
                        if (!seenByNs.TryGetValue(br.NamespaceUri, out var nsSet))
                        {
                            nsSet = [with(StringComparer.OrdinalIgnoreCase)];
                            seenByNs[br.NamespaceUri] = nsSet;
                        }
                        if (!nsSet.Add(br.Name))
                            return true;
                    }
                }
                else
                {
                    if (!seenByNs.TryGetValue(elems[i].Namespace, out var nsSet))
                    {
                        nsSet = [with(StringComparer.OrdinalIgnoreCase)];
                        seenByNs[elems[i].Namespace] = nsSet;
                    }
                    if (!nsSet.Add(elems[i].XmlName))
                        return true;
                }
            }
        }
        return false;
    }

    private static HashSet<INamedTypeSymbol> PropagateModelGraphFlag(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        HashSet<INamedTypeSymbol> flagged,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool skipWhenReading = false,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var modelSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in models)
            {
                if (flagged.Contains(m)) continue;
                if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
                {
                    var leaves = new List<ITypeSymbol>(up.Cases.Length);
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, leaves[li]) is INamedTypeSymbol rawCaseModel)
                        {
                            INamedTypeSymbol caseModel = NormalizeTupleNamedType(rawCaseModel);
                            if (modelSet.Contains(caseModel) && flagged.Contains(caseModel))
                            {
                                flagged.Add(m);
                                changed = true;
                                break;
                            }
                        }
                    }
                    continue;
                }
                if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
                {
                    bool matchedPoly = false;
                    for (int di = 0; di < pp.DerivedEntries.Length; di++)
                    {
                        var dm = pp.DerivedEntries[di].DerivedType;
                        if (modelSet.Contains(dm) && flagged.Contains(dm))
                        {
                            flagged.Add(m);
                            changed = true;
                            matchedPoly = true;
                            break;
                        }
                    }
                    if (matchedPoly) continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (skipWhenReading && elem.IsIgnoredWhenReading) continue;
                    if (elem.IsLeafConverter) continue;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                    bool matched = false;
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        ITypeSymbol child = UnwrapNullable(coreAssembly, leaves[li]);
                        if (child is INamedTypeSymbol rawChildModel)
                        {
                            INamedTypeSymbol childModel = NormalizeTupleNamedType(rawChildModel);
                            if (modelSet.Contains(childModel) && flagged.Contains(childModel))
                            {
                                flagged.Add(m);
                                changed = true;
                                matched = true;
                                break;
                            }
                        }
                    }
                    if (matched) break;
                }
            }
        }
        return flagged;
    }

    private static HashSet<INamedTypeSymbol> ComputeCaseInsensitiveCollisionModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (IsAbstractOrInterface(m) && (unionPlans is null || !unionPlans.ContainsKey(m))) continue;
            if (ModelHasDirectCaseInsensitiveCollision(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy, unionPlans))
                set.Add(m);
        }
        return PropagateModelGraphFlag(coreAssembly, module, models, set, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
    }

    private static HashSet<INamedTypeSymbol> ComputeXmlLanguageModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            foreach (var a in GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (a.IsXmlLanguage)
                {
                    set.Add(m);
                    break;
                }
            }
        }
        return PropagateModelGraphFlag(coreAssembly, module, models, set, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans: polyPlans, unionPlans: unionPlans);
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithLeafConverters(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool skipWhenReading = false,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (skipWhenReading && elem.IsIgnoredWhenReading) continue;
                if (elem.IsLeafConverter)
                {
                    set.Add(m);
                    break;
                }
            }
        }
        return PropagateModelGraphFlag(coreAssembly, module, models, set, contextPreserveInitOnly, contextPropertyNamingPolicy, skipWhenReading, polyPlans, unionPlans);
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsWithDefaultValues(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool skipWhenReading = false,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            foreach (var a in GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (skipWhenReading && a.IsIgnoredWhenReading) continue;
                if (a.HasDefaultValue) { set.Add(m); break; }
            }
            if (set.Contains(m)) continue;
            foreach (var e in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (skipWhenReading && e.IsIgnoredWhenReading) continue;
                if (e.HasDefaultValue) { set.Add(m); break; }
            }
        }
        return PropagateModelGraphFlag(coreAssembly, module, models, set, contextPreserveInitOnly, contextPropertyNamingPolicy, skipWhenReading, polyPlans, unionPlans);
    }

    private sealed class LeafConverterEntry
    {
        public string FieldName { get; }
        public LeafConverterMeta Meta { get; }
        public string AccessExpr => FieldName + ".Value";

        public LeafConverterEntry(string fieldName, LeafConverterMeta meta)
        {
            FieldName = fieldName;
            Meta = meta;
        }
    }

    private sealed class LeafConverterRegistry
    {
        private readonly IAssemblySymbol _coreAssembly;
        private readonly Dictionary<ISymbol, LeafConverterEntry> _byMember = [with(SymbolEqualityComparer.Default)];
        private readonly Dictionary<ITypeSymbol, LeafConverterEntry> _byType = [with(SymbolEqualityComparer.Default)];
        public List<LeafConverterEntry> Entries { get; } = [];

        public LeafConverterRegistry(IAssemblySymbol coreAssembly) => _coreAssembly = coreAssembly;

        public void RegisterModels(
            IModuleSymbol module,
            (SemanticModel Model, int Position) binding,
            IEnumerable<INamedTypeSymbol> models,
            bool contextPreserveInitOnly,
            int contextPropertyNamingPolicy,
            Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
        {
            var visitedModels = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var m in models)
            {
                if (!visitedModels.Add(m) || IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
                foreach (var elem in GetFastElementMembers(_coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (!elem.IsLeafConverter) continue;
                    if (!TryAnalyzeLeafConverterMeta(_coreAssembly, binding, elem.Symbol, elem.Type, out var meta))
                        continue;
                    if (meta.IsMemberLevel)
                    {
                        if (!_byMember.ContainsKey(elem.Symbol))
                        {
                            var entry = new LeafConverterEntry(string.Create(CultureInfo.InvariantCulture, $"__xmlInfoLC{Entries.Count}"), meta);
                            _byMember[elem.Symbol] = entry;
                            Entries.Add(entry);
                        }
                    }
                    else
                    {
                        if (!_byType.ContainsKey(meta.UnwrappedTargetType))
                        {
                            var entry = new LeafConverterEntry(string.Create(CultureInfo.InvariantCulture, $"__xmlInfoTC{Entries.Count}"), meta);
                            _byType[meta.UnwrappedTargetType] = entry;
                            Entries.Add(entry);
                        }
                    }
                }
            }
        }

        public bool TryGetForMember(ISymbol member, ITypeSymbol memberType, out LeafConverterEntry? entry)
        {
            if (_byMember.TryGetValue(member, out entry))
                return true;
            return _byType.TryGetValue(UnwrapNullable(_coreAssembly, memberType), out entry);
        }

        public bool TryGetMemberDirect(ISymbol member, out LeafConverterEntry? entry) =>
            _byMember.TryGetValue(member, out entry);

        public bool TryGetTypeDirect(ITypeSymbol type, out LeafConverterEntry? entry) =>
            _byType.TryGetValue(UnwrapNullable(_coreAssembly, type), out entry);

        public void EmitFields(SourceWriter w)
        {
            for (int i = 0; i < Entries.Count; i++)
            {
                var entry = Entries[i];
                string fieldType = entry.Meta.IsFactory
                    ? "global::CoreXml.Serialization.XmlConverter"
                    : entry.Meta.ConcreteConverterTypeFqn!;
                w.WriteLine($"private static readonly global::System.Lazy<{fieldType}> {entry.FieldName} = new(static () => {entry.Meta.InstantiationExpr});");
            }
        }
    }

    private static List<INamedTypeSymbol> FilterLeafConverterFastModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        List<INamedTypeSymbol> models,
        bool isRead,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null,
        Dictionary<INamedTypeSymbol, string>? bailoutReasons = null)
    {
        if (models.Count == 0)
            return models;
        var initialSet = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        var allowed = new HashSet<INamedTypeSymbol>(models, SymbolEqualityComparer.Default);
        bool changed = false;
        foreach (var m in models)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            foreach (var e in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (isRead ? e.IsIgnoredWhenReading : e.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                    continue;
                if (!e.IsLeafConverter) continue;
                if (!TryAnalyzeLeafConverterMeta(coreAssembly, binding, e.Symbol, e.Type, out _))
                {
                    allowed.Remove(m);
                    if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                        bailoutReasons[m] = $"member '{e.Symbol.Name}' uses an unsupported leaf XmlConverter binding";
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
            foreach (var m in allowed.ToArray())
            {
                bool removed = false;
                if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
                {
                    var uLeaves = new List<ITypeSymbol>(up.Cases.Length);
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                    for (int li = 0; li < uLeaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawNm)
                        {
                            INamedTypeSymbol nm = NormalizeTupleNamedType(rawNm);
                            if (initialSet.Contains(nm) && !allowed.Contains(nm))
                            {
                                allowed.Remove(m);
                                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                                    bailoutReasons[m] = FormatCascadedBailoutReason(nm, bailoutReasons);
                                changed = true;
                                removed = true;
                                break;
                            }
                        }
                    }
                    continue;
                }
                if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
                {
                    for (int di = 0; di < pp.DerivedEntries.Length; di++)
                    {
                        var dm = pp.DerivedEntries[di].DerivedType;
                        if (initialSet.Contains(dm) && !allowed.Contains(dm))
                        {
                            allowed.Remove(m);
                            if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                                bailoutReasons[m] = FormatCascadedBailoutReason(dm, bailoutReasons);
                            changed = true;
                            removed = true;
                            break;
                        }
                    }
                    if (removed) continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var e in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (isRead ? e.IsIgnoredWhenReading : e.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                        continue;
                    if (e.IsLeafConverter) continue;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, e, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        ITypeSymbol child = UnwrapNullable(coreAssembly, leaves[li]);
                        if (child is INamedTypeSymbol rawNm)
                        {
                            INamedTypeSymbol nm = NormalizeTupleNamedType(rawNm);
                            if (initialSet.Contains(nm) && !allowed.Contains(nm))
                            {
                                allowed.Remove(m);
                                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                                    bailoutReasons[m] = FormatCascadedBailoutReason(nm, bailoutReasons);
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

    private static FastMember[] GetFastAttributeMembers(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var props = ReadableProperties(coreAssembly, model);
        var list = new List<FastMember>();
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            if (string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
                list.Add(BuildFastPropertyMember(coreAssembly, module, model, p, "Attribute", typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy));
        }
        return list.Count <= 1 ? [.. list] : [.. list.OrderBy(static m => m.Order)];
    }

    private static FastMember[] GetFastElementMembers(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        if (IsGenericValueTupleMetadataName(model))
        {
            var vtFields = GetValueTupleFields(model);
            var vtList = new FastMember[vtFields.Length];
            for (int i = 0; i < vtFields.Length; i++)
                vtList[i] = BuildFastFieldMember(coreAssembly, module, model, vtFields[i], typeIgnoreCondition: null, contextPropertyNamingPolicy, isIncluded: true, isValueTuple: true);
            return vtList;
        }
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var props = ReadableProperties(coreAssembly, model);
        var fields = AllMappedFields(coreAssembly, model);
        var list = new List<FastMember>(props.Length + fields.Length);
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            if (string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                list.Add(BuildFastPropertyMember(coreAssembly, module, model, p, "Element", typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy));
        }
        if (fields.Length > 0)
        {
            var sortedFields = fields.Length == 1 ? fields : [.. fields.OrderBy(static f => f.Name, StringComparer.Ordinal)];
            for (int i = 0; i < sortedFields.Length; i++)
            {
                var f = sortedFields[i];
                if (GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1)
                    continue;
                list.Add(BuildFastFieldMember(coreAssembly, module, model, f, typeIgnore, contextPropertyNamingPolicy, isIncluded: IsExplicitlyIncludedField(coreAssembly, f)));
            }
        }
        return list.Count <= 1 ? [.. list] : [.. list.OrderBy(static m => m.Order)];
    }

    private static FastMember? GetFastTextMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var textProp = GetTextMember(coreAssembly, model);
        if (textProp is null) return null;
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        return BuildFastPropertyMember(coreAssembly, module, model, textProp, "Text", typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy);
    }

    private static bool IsShadowedByDerivedField(INamedTypeSymbol model, IFieldSymbol field)
    {
        if (SymbolEqualityComparer.Default.Equals(field.ContainingType, model))
            return false;
        for (INamedTypeSymbol? cur = model;
             cur is not null && !SymbolEqualityComparer.Default.Equals(cur, field.ContainingType);
             cur = cur.BaseType)
        {
            if (cur.GetMembers(field.Name).Length > 0)
                return true;
        }
        return false;
    }

    private static string FormatFastMemberAccess(INamedTypeSymbol model, in FastMember member, string receiverExpr)
    {
        if (member.Property is { } prop)
            return FormatFastPropertyAccess(model, prop, receiverExpr);
        var field = member.Field!;
        string escaped = Escape(field.Name);
        if (!IsShadowedByDerivedField(model, field))
            return receiverExpr + "." + escaped;
        string declaring = field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return "((" + declaring + ")" + receiverExpr + ")." + escaped;
    }

    private static int? GetModelUnmappedHandling(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        var attr = UnmappedAttribute(model, coreAssembly);
        if (attr is { ConstructorArguments.Length: 1 } && attr.ConstructorArguments[0].Value is int policy && policy is 0 or 1)
            return policy;
        return null;
    }

    private static bool IsAccessibleTypeTree(ITypeSymbol type, INamedTypeSymbol? contextType)
    {
        if (contextType is null || contextType.DeclaredAccessibility == Accessibility.Public)
            return IsPubliclyVisibleTypeTree(type);
        return IsPubliclyAccessibleOrSameAssemblyTypeTree(type, contextType.ContainingAssembly);
    }

    private static bool IsPubliclyAccessibleOrSameAssemblyTypeTree(ITypeSymbol type, IAssemblySymbol consumerAssembly)
    {
        if (type is IArrayTypeSymbol array)
            return IsPubliclyAccessibleOrSameAssemblyTypeTree(array.ElementType, consumerAssembly);
        if (type is not INamedTypeSymbol named)
            return false;
        for (INamedTypeSymbol? cur = named; cur is not null; cur = cur.ContainingType)
        {
            if (cur.IsFileLocal)
                return false;
            bool accessible = cur.DeclaredAccessibility == Accessibility.Public ||
                (cur.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedOrInternal &&
                 SymbolEqualityComparer.Default.Equals(cur.ContainingAssembly, consumerAssembly));
            if (!accessible)
                return false;
            var args = cur.TypeArguments;
            for (int i = 0; i < args.Length; i++)
            {
                if (!IsPubliclyAccessibleOrSameAssemblyTypeTree(args[i], consumerAssembly))
                    return false;
            }
        }
        return true;
    }

    private static string GetRootScalarOrCollectionWireName(IAssemblySymbol coreAssembly, ITypeSymbol rootType)
    {
        ITypeSymbol unwrapped = UnwrapNullable(coreAssembly, rootType);
        if (unwrapped is IArrayTypeSymbol)
            return "Array";
        if (IsNullableValueType(rootType) && unwrapped is INamedTypeSymbol nsNamed &&
            !IsScalar(coreAssembly, nsNamed) &&
            !nsNamed.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            return GetPolymorphicOrGenericRoot(coreAssembly, nsNamed);
        return CoreXml.Internal.XmlNameCharacters.EncodeLocalName(unwrapped.Name);
    }

    private static string FastTypeMethodName(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
            return FastMethodName(named);
        string fqn = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var sb = new StringBuilder(fqn.Length + 16);
        for (int i = 0; i < fqn.Length; i++)
        {
            char c = fqn[i];
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
            else
                sb.Append('_').Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        if (sb.Length == 0 || char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        return sb.ToString();
    }

    private static bool IsSupportedRootScalar(IAssemblySymbol coreAssembly, ITypeSymbol rootType, INamedTypeSymbol? contextType)
    {
        if (rootType is IArrayTypeSymbol arr)
            return IsByteArray(arr);
        if (!IsAccessibleTypeTree(rootType, contextType))
            return false;
        ITypeSymbol unwrapped = UnwrapNullable(coreAssembly, rootType);
        if (unwrapped is not INamedTypeSymbol named)
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, named, ConverterAttr) is not null)
            return false;
        if (named.TypeKind == TypeKind.Enum)
            return !named.IsGenericType && IsAccessibleTypeTree(named, contextType);
        return IsScalar(coreAssembly, named);
    }

    private static bool IsSupportedRootCollection(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        INamedTypeSymbol? contextType,
        out FastCollectionKind colKind,
        out ITypeSymbol itemType,
        bool contextInferClosed = false)
    {
        colKind = FastCollectionKind.None;
        itemType = null!;
        if (!IsAccessibleTypeTree(rootType, contextType))
            return false;
        if (!TryClassifyFastCollection(coreAssembly, module, rootType, out colKind, out itemType))
            return false;
        ITypeSymbol itemUnwrapped = UnwrapNullable(coreAssembly, itemType);
        if (IsByteArray(itemUnwrapped))
            return true;
        if (itemUnwrapped is not INamedTypeSymbol itemNamed)
            return false;
        if (!IsAccessibleTypeTree(itemType, contextType))
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, itemNamed, ConverterAttr) is not null)
            return true;
        if (itemNamed.TypeKind == TypeKind.Enum)
            return !itemNamed.IsGenericType;
        if (IsScalar(coreAssembly, itemNamed))
            return true;
        if (itemNamed.TypeKind == TypeKind.Interface &&
            !IsOpenGeneric(itemNamed) &&
            IsPolymorphicCandidate(coreAssembly, module, itemNamed, contextInferClosed))
            return true;
        if (itemNamed.TypeKind == TypeKind.Class &&
            itemNamed.SpecialType != SpecialType.System_Object &&
            !IsScalar(coreAssembly, itemNamed) &&
            !TryCollection(module, itemNamed, out _, out _) &&
            !TryAsyncEnumerable(module, itemNamed, out _) &&
            !IsOpenGeneric(itemNamed))
            return true;
        if (itemNamed.TypeKind == TypeKind.Struct &&
            (IsCSharpUnion(module, itemNamed) || IsSupportedStructModel(coreAssembly, module, NormalizeTupleNamedType(itemNamed))))
            return true;
        return false;
    }

    private static bool IsSupportedRootDictionary(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        INamedTypeSymbol? contextType,
        out FastDictionaryKind dictKind,
        out ITypeSymbol valueType,
        bool contextInferClosed = false)
    {
        dictKind = FastDictionaryKind.None;
        valueType = null!;
        if (!IsAccessibleTypeTree(rootType, contextType))
            return false;
        if (!TryClassifyFastDictionary(coreAssembly, module, rootType, out dictKind, out valueType))
            return false;
        return IsSupportedRootDictionaryValue(coreAssembly, module, valueType, contextType, depth: 0, contextInferClosed);
    }

    private static bool IsSupportedRootDictionaryValue(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol valType,
        INamedTypeSymbol? contextType,
        int depth,
        bool contextInferClosed = false)
    {
        if (!IsAccessibleTypeTree(valType, contextType))
            return false;
        ITypeSymbol valUnwrapped = UnwrapNullable(coreAssembly, valType);
        if (IsByteArray(valUnwrapped))
            return true;
        if (TryClassifyFastCollection(coreAssembly, module, valType, out _, out var colItem))
            return depth < MaxNestedFastDictionaryValueDepth && IsSupportedRootDictionaryValue(coreAssembly, module, colItem, contextType, depth + 1, contextInferClosed);
        if (TryClassifyFastDictionary(coreAssembly, module, valType, out _, out var innerVal))
            return depth < MaxNestedFastDictionaryValueDepth && IsSupportedRootDictionaryValue(coreAssembly, module, innerVal, contextType, depth + 1, contextInferClosed);
        if (valUnwrapped is not INamedTypeSymbol valNamed)
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, valNamed, ConverterAttr) is not null)
            return true;
        if (valNamed.TypeKind == TypeKind.Enum)
            return !valNamed.IsGenericType;
        if (IsScalar(coreAssembly, valNamed))
            return true;
        if (valNamed.TypeKind == TypeKind.Interface &&
            !IsOpenGeneric(valNamed) &&
            IsPolymorphicCandidate(coreAssembly, module, valNamed, contextInferClosed))
            return true;
        if (valNamed.TypeKind == TypeKind.Class &&
            valNamed.SpecialType != SpecialType.System_Object &&
            !IsScalar(coreAssembly, valNamed) &&
            !TryCollection(module, valNamed, out _, out _) &&
            !TryAsyncEnumerable(module, valNamed, out _) &&
            !IsOpenGeneric(valNamed))
            return true;
        if (valNamed.TypeKind == TypeKind.Struct &&
            (IsCSharpUnion(module, valNamed) || IsSupportedStructModel(coreAssembly, module, NormalizeTupleNamedType(valNamed))))
            return true;
        return false;
    }

    private static string SynthesizeAutoRootPropertyName(ITypeSymbol rootType, HashSet<string> occupied)
    {
        if (rootType is INamedTypeSymbol named)
            return named.IsGenericType ? SynthesizeAutoPropertyName(named, occupied) : named.Name;

        var sb = new StringBuilder();
        AppendRootTypeToken(sb, rootType);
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

        static void AppendRootTypeToken(StringBuilder builder, ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol arr)
            {
                AppendRootTypeToken(builder, arr.ElementType);
                builder.Append("Array");
                return;
            }
            builder.Append(type.Name);
            if (type is INamedTypeSymbol nt && nt.IsGenericType)
            {
                for (int i = 0; i < nt.TypeArguments.Length; i++)
                {
                    builder.Append('_');
                    AppendRootTypeToken(builder, nt.TypeArguments[i]);
                }
            }
        }
    }

    private static string GetFastRoot(IAssemblySymbol coreAssembly, INamedTypeSymbol model) =>
        GetPolymorphicOrGenericRoot(coreAssembly, model);

    private static bool IsPubliclyVisibleTypeTree(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
            return IsPubliclyVisibleTypeTree(array.ElementType);
        if (type is not INamedTypeSymbol named)
            return false;
        for (INamedTypeSymbol? cur = named; cur is not null; cur = cur.ContainingType)
        {
            if (cur.DeclaredAccessibility != Accessibility.Public)
                return false;
            var args = cur.TypeArguments;
            for (int i = 0; i < args.Length; i++)
            {
                if (!IsPubliclyVisibleTypeTree(args[i]))
                    return false;
            }
        }
        return true;
    }

    private static int GenericNestingDepth(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
            return 1 + GenericNestingDepth(array.ElementType);
        if (type is not INamedTypeSymbol named)
            return 0;
        var allArgs = CollectAllTypeArguments(named);
        if (allArgs.Count == 0)
            return 0;
        int maxChild = 0;
        for (int i = 0; i < allArgs.Count; i++)
        {
            int d = GenericNestingDepth(allArgs[i]);
            if (d > maxChild)
                maxChild = d;
        }
        return 1 + maxChild;
    }

    /// <summary>
    /// Detects non-regular / potentially infinitely growing generic definitions (for example
    /// <c>Growing&lt;T&gt; -&gt; Growing&lt;List&lt;T&gt;&gt;</c> or <c>Outer&lt;T&gt;.Nested -&gt; Outer&lt;List&lt;T&gt;&gt;.Nested</c>
    /// or mutual cycles <c>A&lt;T&gt; -&gt; B&lt;List&lt;T&gt;&gt; -&gt; A&lt;U&gt;</c>) without expanding closed instantiations.
    /// </summary>
    private static bool IsNonRegularGeneric(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model)
    {
        if (!model.IsGenericType)
            return false;
        if (GenericNestingDepth(model) > MaxClosedGenericNestingDepth)
            return true;

        var rootDef = model.OriginalDefinition;
        var edges = new Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol Target, bool IsGrowing)>>(SymbolEqualityComparer.Default);
        var queue = new Queue<INamedTypeSymbol>();
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)
        {
            rootDef
        };
        queue.Enqueue(rootDef);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            var list = new List<(INamedTypeSymbol Target, bool IsGrowing)>();
            edges[cur] = list;

            foreach (var p in ReadableProperties(coreAssembly, cur))
            {
                if (GetKind(coreAssembly, p) is null)
                    continue;
                CollectGenericEdges(module, p.Type, list, visited, queue);
                var pf = PropertyFactsCache.Get(p, coreAssembly);
                for (int r = 0; r < pf.ArrayItemRules.Length; r++)
                {
                    if (pf.ArrayItemRules[r].ItemType is { } ruleType)
                        CollectGenericEdges(module, ruleType, list, visited, queue);
                }
                if (TryAnalyzeChoice(coreAssembly, module, cur, p, p.Type, out GeneratedChoicePlan? choicePlan, out _) && choicePlan is not null)
                {
                    for (int bIdx = 0; bIdx < choicePlan.Branches.Length; bIdx++)
                        CollectGenericEdges(module, choicePlan.Branches[bIdx].BranchType, list, visited, queue);
                }
            }
            foreach (var f in AllMappedFields(coreAssembly, cur))
            {
                CollectGenericEdges(module, f.Type, list, visited, queue);
                foreach (var rule in GetMemberArrayItemRules(coreAssembly, f))
                {
                    if (rule.ItemType is { } ruleType)
                        CollectGenericEdges(module, ruleType, list, visited, queue);
                }
                if (IsExplicitlyIncludedField(coreAssembly, f) &&
                    TryAnalyzeChoice(coreAssembly, module, cur, f, f.Type, out GeneratedChoicePlan? fChoicePlan, out _) && fChoicePlan is not null)
                {
                    for (int bIdx = 0; bIdx < fChoicePlan.Branches.Length; bIdx++)
                        CollectGenericEdges(module, fChoicePlan.Branches[bIdx].BranchType, list, visited, queue);
                }
            }
            var mixedMembers = ModelSymbolCache.Get(cur).GetCoreFacts(coreAssembly).MixedContentMembers;
            for (int mIdx = 0; mIdx < mixedMembers.Length; mIdx++)
            {
                if (TryExtractMixedContentBranches(coreAssembly, mixedMembers[mIdx], out var mixedBranches, out _, out _))
                {
                    for (int bIdx = 0; bIdx < mixedBranches.Length; bIdx++)
                        CollectGenericEdges(module, mixedBranches[bIdx].BranchType, list, visited, queue);
                }
            }

            // Traverse polymorphic derived types ([XmlDerivedType], [XmlInclude], closed hierarchies) so
            // growing cycles routed through an abstract/polymorphic generic base cannot escape detection.
            var coreCache = CoreAssemblyCache.Get(coreAssembly);
            var derivedAttr = coreCache.GetType(DerivedTypeAttributeName);
            var includeAttr = coreCache.GetType(Include);
            var curAttrs = cur.GetAttributes();
            for (int aIdx = 0; aIdx < curAttrs.Length; aIdx++)
            {
                var ac = curAttrs[aIdx].AttributeClass;
                if (ac is null) continue;
                bool isPolyAttr = (derivedAttr is not null && SymbolEqualityComparer.Default.Equals(ac, derivedAttr)) ||
                                  (includeAttr is not null && SymbolEqualityComparer.Default.Equals(ac, includeAttr));
                if (!isPolyAttr || curAttrs[aIdx].ConstructorArguments.Length == 0 ||
                    curAttrs[aIdx].ConstructorArguments[0].Value is not INamedTypeSymbol rawDerived)
                    continue;

                if (rawDerived.IsUnboundGenericType)
                {
                    var targetDef = rawDerived.OriginalDefinition;
                    list.Add((targetDef, false));
                    if (visited.Add(targetDef))
                        queue.Enqueue(targetDef);
                }
                else if (rawDerived.IsGenericType)
                {
                    CollectGenericEdges(module, rawDerived, list, visited, queue);
                }
            }
            if (TryGetClosedDerivedSymbols(module, cur, out INamedTypeSymbol[]? closedDerived) && closedDerived is not null)
            {
                for (int dIdx = 0; dIdx < closedDerived.Length; dIdx++)
                {
                    var cd = closedDerived[dIdx];
                    if (cd.IsGenericType)
                    {
                        var targetDef = cd.OriginalDefinition;
                        list.Add((targetDef, false));
                        if (visited.Add(targetDef))
                            queue.Enqueue(targetDef);
                    }
                }
            }

            // Traverse generic C# [Union] single-parameter case constructors.
            if (IsCSharpUnion(module, cur))
            {
                var ctors = cur.InstanceConstructors;
                for (int cIdx = 0; cIdx < ctors.Length; cIdx++)
                {
                    var ctor = ctors[cIdx];
                    if (ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length == 1)
                        CollectGenericEdges(module, ctor.Parameters[0].Type, list, visited, queue);
                }
            }
        }

        // A growing edge (u -> v) causes unbounded expansion iff v can reach u in the generic definition graph.
        foreach (var kvp in edges)
        {
            var u = kvp.Key;
            var targets = kvp.Value;
            for (int i = 0; i < targets.Count; i++)
            {
                if (!targets[i].IsGrowing)
                    continue;
                if (CanReachGenericDef(targets[i].Target, u, edges))
                    return true;
            }
        }
        return false;

        static void CollectGenericEdges(
            IModuleSymbol module,
            ITypeSymbol type,
            List<(INamedTypeSymbol Target, bool IsGrowing)> list,
            HashSet<INamedTypeSymbol> visited,
            Queue<INamedTypeSymbol> queue)
        {
            if (type is IArrayTypeSymbol arr)
            {
                CollectGenericEdges(module, arr.ElementType, list, visited, queue);
                return;
            }
            if (type is not INamedTypeSymbol nt)
                return;

            var allArgs = CollectAllTypeArguments(nt);
            if (nt.IsGenericType && IsOpenGeneric(nt))
            {
                bool isFrameworkWrapper =
                    nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
                    TryCollection(module, nt, out _, out _) ||
                    TryAsyncEnumerable(module, nt, out _);
                if (!isFrameworkWrapper)
                {
                    bool isGrowing = false;
                    for (int i = 0; i < allArgs.Count; i++)
                    {
                        ITypeSymbol arg = allArgs[i];
                        if (arg is not ITypeParameterSymbol && IsOpenGeneric(arg))
                            isGrowing = true;
                    }
                    var targetDef = nt.OriginalDefinition;
                    list.Add((targetDef, isGrowing));
                    if (visited.Add(targetDef))
                        queue.Enqueue(targetDef);
                }
            }

            for (int i = 0; i < allArgs.Count; i++)
                CollectGenericEdges(module, allArgs[i], list, visited, queue);
        }

        static bool CanReachGenericDef(
            INamedTypeSymbol start,
            INamedTypeSymbol goal,
            Dictionary<INamedTypeSymbol, List<(INamedTypeSymbol Target, bool IsGrowing)>> edges)
        {
            if (SymbolEqualityComparer.Default.Equals(start, goal))
                return true;
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default) { start };
            var stack = new Stack<INamedTypeSymbol>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!edges.TryGetValue(node, out var next))
                    continue;
                for (int i = 0; i < next.Count; i++)
                {
                    var target = next[i].Target;
                    if (SymbolEqualityComparer.Default.Equals(target, goal))
                        return true;
                    if (seen.Add(target))
                        stack.Push(target);
                }
            }
            return false;
        }
    }

    private static bool IsShadowedByDerivedMember(INamedTypeSymbol model, IPropertySymbol property)
    {
        if (SymbolEqualityComparer.Default.Equals(property.ContainingType, model))
            return false;
        for (INamedTypeSymbol? cur = model;
             cur is not null && !SymbolEqualityComparer.Default.Equals(cur, property.ContainingType);
             cur = cur.BaseType)
        {
            if (cur.GetMembers(property.Name).Length > 0)
                return true;
        }
        return false;
    }

    private static string FormatFastPropertyAccess(INamedTypeSymbol model, IPropertySymbol property, string receiverExpr)
    {
        string escaped = Escape(property.Name);
        if (!IsShadowedByDerivedMember(model, property))
            return receiverExpr + "." + escaped;
        string declaring = property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return "((" + declaring + ")" + receiverExpr + ")." + escaped;
    }

    private static bool IsEffectivelyRequired(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        IPropertySymbol property,
        bool contextPreserveInitOnly)
    {
        if (Find(coreAssembly, property, Required) is not null)
            return true;
        if (!property.IsRequired)
            return false;
        if (contextPreserveInitOnly)
            return true;
        var ctor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        return ctor is not null && !SetsRequiredMembers(ctor);
    }

    private static bool HasEffectiveRequiredMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly)
    {
        foreach (var pr in ReadableProperties(coreAssembly, model))
        {
            if (GetKind(coreAssembly, pr) is null)
                continue;
            if (IsEffectivelyRequired(coreAssembly, module, model, pr, contextPreserveInitOnly))
                return true;
        }
        return false;
    }

    private static bool HasRequiredCtorParameter(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly)
    {
        var plan = AnalyzeFastReadConstruction(coreAssembly, module, model, contextPreserveInitOnly);
        if (plan.Kind != FastReadConstructionKind.ScalarCtorOrInitializer || plan.Constructor is null)
            return false;
        var textProp = GetTextMember(coreAssembly, model);
        var inputParams = GetInputParameters(plan.Constructor);
        for (int i = 0; i < inputParams.Length; i++)
        {
            var param = inputParams[i];
            if (param.HasExplicitDefaultValue)
                continue;
            if (textProp is not null &&
                string.Equals(textProp.Name, param.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(textProp.Type, param.Type))
                continue;
            return true;
        }
        return false;
    }

    private static bool IsRequiredCtorParamProperty(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        ISymbol? member,
        bool contextPreserveInitOnly)
    {
        if (member is null)
            return false;
        ITypeSymbol? memberType = member switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => null
        };
        if (memberType is null)
            return false;
        var plan = AnalyzeFastReadConstruction(coreAssembly, module, model, contextPreserveInitOnly);
        if (plan.Kind != FastReadConstructionKind.ScalarCtorOrInitializer || plan.Constructor is null)
            return false;
        var inputParams = GetInputParameters(plan.Constructor);
        for (int i = 0; i < inputParams.Length; i++)
        {
            var param = inputParams[i];
            if (!param.HasExplicitDefaultValue &&
                string.Equals(member.Name, param.Name, StringComparison.OrdinalIgnoreCase) &&
                SymbolEqualityComparer.Default.Equals(memberType, param.Type))
                return true;
        }
        return false;
    }

    private static FastReadConstructionPlan AnalyzeFastReadConstruction(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly)
    {
        if (AllFields(model).Any(f => f.IsRequired))
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);

        var scalarCtor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        if (scalarCtor is not null)
        {
            if (scalarCtor.IsVararg || IsObsolete(scalarCtor))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);
            if (scalarCtor.Parameters.Any(IsByRefParameter))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);

            bool useUnsafeCtor = NeedsUnsafeConstructorAccessor(model, scalarCtor, contextPreserveInitOnly);
            var initializers = IsGenericValueTupleType(module, model) ? [] : Initializers(coreAssembly, model, scalarCtor, contextPreserveInitOnly);
            for (int i = 0; i < initializers.Length; i++)
            {
                if (NeedsUnsafeInitializerSetter(initializers[i]) || IsShadowedByDerivedMember(model, initializers[i]))
                    return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);
            }
            if (contextPreserveInitOnly)
            {
                var mappedSet = new HashSet<IPropertySymbol>(
                    ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null),
                    SymbolEqualityComparer.Default);
                foreach (var p in AllProperties(model))
                {
                    if (p.IsRequired && !ConstructorBound(scalarCtor, p) &&
                        (!mappedSet.Contains(p) || p.SetMethod is not { DeclaredAccessibility: Accessibility.Public }))
                        return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);
                }
            }
            return new FastReadConstructionPlan(
                FastReadConstructionKind.ScalarCtorOrInitializer,
                scalarCtor,
                initializers,
                useUnsafeCtor,
                usesUnsafeInitSetters: contextPreserveInitOnly);
        }

        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null))
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);

        var zero = GetDirectZeroOrOutConstructor(coreAssembly, model);
        if (zero is null || zero.Parameters.Length != 0 || zero.DeclaredAccessibility != Accessibility.Public || zero.IsVararg || IsObsolete(zero))
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);

        bool hasRequired = AllProperties(model).Any(p => p.IsRequired);
        bool hasInitOnly = ReadableProperties(coreAssembly, model).Any(p => GetKind(coreAssembly, p) is not null && p.SetMethod?.IsInitOnly == true);

        if (!hasRequired && !hasInitOnly)
            return new FastReadConstructionPlan(FastReadConstructionKind.DirectParameterless, zero, [], false, false);

        if (!contextPreserveInitOnly)
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);

        bool useUnsafeZeroCtor = NeedsUnsafeConstructorAccessor(model, zero, preserveInitOnly: true);
        // Verify every required property is a mapped readable property with a public setter (init or set).
        var mappedZeroSet = new HashSet<IPropertySymbol>(
            ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null),
            SymbolEqualityComparer.Default);
        foreach (var p in AllProperties(model))
        {
            if (p.IsRequired && (!mappedZeroSet.Contains(p) || p.SetMethod is not { DeclaredAccessibility: Accessibility.Public }))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false, false);
        }
        return new FastReadConstructionPlan(FastReadConstructionKind.PreserveInitOnlyUnsafe, zero, [], useUnsafeZeroCtor, usesUnsafeInitSetters: true);
    }

    private static string EscapeXmlText(string s)
    {
        int first = s.AsSpan().IndexOfAny(s_xmlTextEscapeChars);
        if (first < 0)
            return s;

        ReadOnlySpan<char> src = s.AsSpan();
        int extra = 0;
        for (int i = first; i < src.Length; i++)
        {
            extra += src[i] switch
            {
                '&' or '\r' => 4,
                '<' or '>' => 3,
                _ => 0,
            };
        }

        return string.Create(src.Length + extra, (s, first), static (dst, state) =>
        {
            ReadOnlySpan<char> input = state.s.AsSpan();
            input[..state.first].CopyTo(dst);
            int w = state.first;
            for (int i = state.first; i < input.Length; i++)
            {
                switch (input[i])
                {
                    case '&': "&amp;".CopyTo(dst[w..]); w += 5; break;
                    case '<': "&lt;".CopyTo(dst[w..]); w += 4; break;
                    case '>': "&gt;".CopyTo(dst[w..]); w += 4; break;
                    case '\r': "&#xD;".CopyTo(dst[w..]); w += 5; break;
                    default: dst[w++] = input[i]; break;
                }
            }
        });
    }

    private static string EnumUtf8BytesExpr(string value, bool supportsUtf8Literals)
    {
        if (value.Length == 0)
            return "global::System.ReadOnlySpan<byte>.Empty";
        if (!supportsUtf8Literals)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            return "new byte[] { " + string.Join(", ", bytes) + " }";
        }
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\r': sb.Append("\\r"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c >= 0x20 && c <= 0x7E)
                    {
                        sb.Append(c);
                    }
                    else if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        int scalar = char.ConvertToUtf32(c, value[++i]);
                        sb.Append("\\U").Append(scalar.ToString("X8", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    break;
            }
        }
        sb.Append("\"u8");
        return sb.ToString();
    }

    private static string FormatInt64Literal(long rawValue) =>
        rawValue == long.MinValue ? "long.MinValue" : rawValue.ToString(CultureInfo.InvariantCulture) + "L";

    private static bool TryAnalyzeFastEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType, out FastEnumPlan? plan, INamedTypeSymbol? contextType = null)
    {
        plan = null;
        if (enumType.TypeKind != TypeKind.Enum || enumType.IsGenericType || !IsAccessibleTypeTree(enumType, contextType))
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, enumType, ConverterAttr) is not null)
            return false;
        bool isFlags = false;
        foreach (var attr in enumType.GetAttributes())
        {
            if (BindingCache.HasMetadataName(attr.AttributeClass, "System", "FlagsAttribute"))
            {
                isFlags = true;
                break;
            }
        }
        if (enumType.EnumUnderlyingType is not { } underlying)
            return false;
        SpecialType underlyingSpecial = underlying.SpecialType;
        if (underlyingSpecial is not (SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64))
            return false;

        if (ValidateEnumType(coreAssembly, enumType) is not null)
            return false;

        var stxEnumAttr = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlEnumAttribute");
        var members = new List<FastEnumMember>();
        var seenValues = new HashSet<long>();
        bool hasOversizedUlong = false;
        bool hasZeroMember = false;
        bool hasEmptyWireName = false;
        long? emptyWireMemberValue = null;
        bool hasAttrSpecificEscapes = false;
        long maxSingleAttrUtf8 = 0;
        long sumNonZeroAttrUtf8 = 0;
        int nonZeroCount = 0;

        foreach (var member in enumType.GetMembers())
        {
            if (member is not IFieldSymbol field || !field.IsStatic || !field.HasConstantValue ||
                field.DeclaredAccessibility != Accessibility.Public)
                continue;

            object? rawObj = field.ConstantValue;
            if (rawObj is null)
                return false;

            long rawInt64;
            if (underlyingSpecial == SpecialType.System_UInt64)
            {
                ulong ul = Convert.ToUInt64(rawObj, CultureInfo.InvariantCulture);
                if (ul > long.MaxValue)
                {
                    hasOversizedUlong = true;
                    rawInt64 = 0;
                }
                else
                {
                    rawInt64 = (long)ul;
                }
            }
            else
            {
                rawInt64 = Convert.ToInt64(rawObj, CultureInfo.InvariantCulture);
            }

            string wireName = field.Name;
            AttributeData? active = null;
            foreach (var attr in field.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null) continue;
                if ((stxEnumAttr is not null && SymbolEqualityComparer.Default.Equals(ac, stxEnumAttr)) ||
                    IsBclXmlAttr(ac, "XmlEnumAttribute"))
                {
                    active = attr;
                    break;
                }
            }
            if (active is not null)
            {
                string? overrideName = null;
                if (active.ConstructorArguments.Length == 1 && active.ConstructorArguments[0].Value is string ctorName)
                    overrideName = ctorName;
                foreach (var arg in active.NamedArguments)
                {
                    if (string.Equals(arg.Key, "Name", StringComparison.Ordinal))
                    {
                        overrideName = arg.Value.Value as string;
                        break;
                    }
                }
                if (overrideName is not null)
                    wireName = overrideName;
            }

            if (hasOversizedUlong)
                continue;

            string textEscaped = EscapeXmlText(wireName);
            string attrEscaped = EscapeXmlAttribute(wireName);
            if (!string.Equals(textEscaped, attrEscaped, StringComparison.Ordinal))
                hasAttrSpecificEscapes = true;

            if (rawInt64 == 0)
                hasZeroMember = true;
            if (wireName.Length == 0)
            {
                hasEmptyWireName = true;
                emptyWireMemberValue ??= rawInt64;
            }

            int attrUtf8Len = Encoding.UTF8.GetByteCount(attrEscaped);
            if (attrUtf8Len > maxSingleAttrUtf8)
                maxSingleAttrUtf8 = attrUtf8Len;
            if (rawInt64 != 0)
            {
                sumNonZeroAttrUtf8 += attrUtf8Len + (nonZeroCount > 0 ? 1 : 0);
                nonZeroCount++;
            }

            bool isPrimary = seenValues.Add(rawInt64);
            members.Add(new FastEnumMember(wireName, textEscaped, attrEscaped, rawInt64, isPrimary));
        }

        string writeDisplay = BuildClrEnumWriteDisplay(enumType);
        if (hasOversizedUlong)
        {
            plan = new FastEnumPlan(
                enumType,
                underlyingSpecial,
                writeDisplay,
                enumType.MetadataName,
                isFlags,
                hasOversizedUlongMember: true,
                hasZeroMember: false,
                hasEmptyWireName: false,
                emptyWireMemberValue: null,
                hasAttrSpecificEscapes: false,
                maxEscapedUtf8Bytes: int.MaxValue,
                members: []);
            return true;
        }

        long worstCaseBytes = isFlags ? Math.Max(maxSingleAttrUtf8, sumNonZeroAttrUtf8) : maxSingleAttrUtf8;
        int maxEscapedUtf8Bytes = (int)Math.Min(worstCaseBytes, int.MaxValue / 2);

        plan = new FastEnumPlan(
            enumType,
            underlyingSpecial,
            writeDisplay,
            enumType.MetadataName,
            isFlags,
            hasOversizedUlongMember: false,
            hasZeroMember,
            hasEmptyWireName,
            emptyWireMemberValue,
            hasAttrSpecificEscapes,
            maxEscapedUtf8Bytes,
            [.. members]);
        return true;
    }

    private static string BuildClrEnumWriteDisplay(INamedTypeSymbol enumType)
    {
        var parts = new List<string>();
        for (INamedTypeSymbol? cur = enumType; cur is not null; cur = cur.ContainingType)
            parts.Add(cur.MetadataName);
        for (INamespaceSymbol? ns = enumType.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            parts.Add(ns.MetadataName);
        parts.Reverse();
        return string.Join('.', parts);
    }

    private static string FormatEnumUnderlyingKeyword(SpecialType underlying) => underlying switch
    {
        SpecialType.System_SByte => "sbyte",
        SpecialType.System_Byte => "byte",
        SpecialType.System_Int16 => "short",
        SpecialType.System_UInt16 => "ushort",
        SpecialType.System_Int32 => "int",
        SpecialType.System_UInt32 => "uint",
        SpecialType.System_Int64 => "long",
        SpecialType.System_UInt64 => "ulong",
        _ => "long"
    };

    private static string FormatEnumCaseConstant(INamedTypeSymbol enumType, SpecialType underlying, long rawValue)
    {
        string full = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string num = underlying switch
        {
            SpecialType.System_SByte => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_Byte => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_Int16 => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_UInt16 => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_Int32 => rawValue.ToString(CultureInfo.InvariantCulture),
            SpecialType.System_UInt32 => ((uint)rawValue).ToString(CultureInfo.InvariantCulture) + "U",
            SpecialType.System_Int64 => rawValue == long.MinValue ? "long.MinValue" : rawValue.ToString(CultureInfo.InvariantCulture) + "L",
            SpecialType.System_UInt64 => ((ulong)rawValue).ToString(CultureInfo.InvariantCulture) + "UL",
            _ => rawValue.ToString(CultureInfo.InvariantCulture)
        };
        return "(" + full + ")(" + num + ")";
    }

    private static List<FastEnumPlan> CollectFastEnums(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        IEnumerable<INamedTypeSymbol> models,
        INamedTypeSymbol? contextType = null,
        IEnumerable<ITypeSymbol>? rootEntries = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var result = new List<FastEnumPlan>();

        void TryAdd(ITypeSymbol type)
        {
            var leaves = new List<ITypeSymbol>(1);
            CollectNestedFastLeafTypes(coreAssembly, module, type, leaves);
            for (int li = 0; li < leaves.Count; li++)
            {
                var t = UnwrapNullable(coreAssembly, leaves[li]);
                if (t is INamedTypeSymbol named && named.TypeKind == TypeKind.Enum && seen.Add(named) &&
                    TryAnalyzeFastEnum(coreAssembly, named, out var plan, contextType) && plan is not null)
                {
                    result.Add(plan);
                }
            }
        }

        foreach (var m in models)
        {
            if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                    TryAdd(up.Cases[ci].NonNullCaseType);
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            foreach (var p in ReadableProperties(coreAssembly, m))
            {
                string? kind = GetKind(coreAssembly, p);
                if (kind is null)
                    continue;
                if (string.Equals(kind, "Element", StringComparison.Ordinal) &&
                    TryAnalyzeChoice(coreAssembly, module, m, p, p.Type, out var cp, out _) && cp is not null)
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                        TryAdd(cp.Branches[bi].BranchType);
                    continue;
                }
                if (FindDirectAttributeOrSubclass(coreAssembly, p, ConverterAttr) is not null ||
                    (string.Equals(kind, "Element", StringComparison.Ordinal) && IsEligibleFastLeafConverterMember(coreAssembly, p, p.Type)))
                    continue;
                TryAdd(p.Type);
                if (string.Equals(kind, "Element", StringComparison.Ordinal))
                {
                    var rules = PropertyFactsCache.Get(p, coreAssembly).ArrayItemRules;
                    for (int ri = 0; ri < rules.Length; ri++)
                    {
                        if (rules[ri].ItemType is { } rt)
                            TryAdd(rt);
                    }
                }
            }
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, m, out _);
            foreach (var f in GetFastFieldsForModel(coreAssembly, m))
            {
                if (!IsGenericValueTupleMetadataName(m) && GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1)
                    continue;
                if (!IsGenericValueTupleMetadataName(m) && IsExplicitlyIncludedField(coreAssembly, f) &&
                    TryAnalyzeChoice(coreAssembly, module, m, f, f.Type, out var fcp, out _) && fcp is not null)
                {
                    for (int bi = 0; bi < fcp.Branches.Length; bi++)
                        TryAdd(fcp.Branches[bi].BranchType);
                    if (fcp.IdentifierEnumType is { } fIdEnum)
                        TryAdd(fIdEnum);
                    continue;
                }
                if (!IsGenericValueTupleMetadataName(m) &&
                    (FindDirectAttributeOrSubclass(coreAssembly, f, ConverterAttr) is not null ||
                     IsEligibleFastLeafConverterMember(coreAssembly, f, f.Type)))
                    continue;
                TryAdd(f.Type);
                if (!IsGenericValueTupleMetadataName(m))
                {
                    var rules = GetMemberArrayItemRules(coreAssembly, f);
                    for (int ri = 0; ri < rules.Length; ri++)
                    {
                        if (rules[ri].ItemType is { } rt)
                            TryAdd(rt);
                    }
                }
            }
        }
        if (rootEntries is not null)
        {
            foreach (var root in rootEntries)
                TryAdd(root);
        }
        return result;
    }

    private static void EmitFastWriteEnumHelpers(SourceWriter w, IReadOnlyList<FastEnumPlan> enums, bool supportsUtf8Literals)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);

            if (plan.HasOversizedUlongMember)
            {
                w.WriteLine($"private static void __WriteEnumUtf8_{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {full} __v) => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                continue;
            }

            if (!plan.IsFlags)
            {
                EmitOrdinaryFastWriteEnumHelper(w, plan, full, simple, underlyingKw, "__WriteEnumUtf8_", isAttribute: false, supportsUtf8Literals);
                if (plan.HasAttrSpecificEscapes)
                    EmitOrdinaryFastWriteEnumHelper(w, plan, full, simple, underlyingKw, "__WriteEnumAttrUtf8_", isAttribute: true, supportsUtf8Literals);
                continue;
            }

            var nonZero = new List<FastEnumMember>(plan.Members.Length);
            for (int m = 0; m < plan.Members.Length; m++)
            {
                if (plan.Members[m].RawValue != 0)
                    nonZero.Add(plan.Members[m]);
            }

            if (nonZero.Count > 0)
            {
                w.WriteIndented($"private static readonly long[] __EnumFlagVals_{simple} = new long[] {{ ");
                for (int m = 0; m < nonZero.Count; m++)
                {
                    if (m > 0) w.Append(", ");
                    w.Append(FormatInt64Literal(nonZero[m].RawValue));
                }
                w.AppendLine(" };");

                EmitFlagsUtf8BlobTable(w, simple, "Text", nonZero, isAttribute: false, supportsUtf8Literals);
                if (plan.HasAttrSpecificEscapes)
                    EmitFlagsUtf8BlobTable(w, simple, "Attr", nonZero, isAttribute: true, supportsUtf8Literals);
            }

            EmitFlagsFastWriteEnumHelper(w, plan, full, simple, underlyingKw, "__WriteEnumUtf8_", "Text", nonZero.Count, isAttribute: false, supportsUtf8Literals);
            if (plan.HasAttrSpecificEscapes)
                EmitFlagsFastWriteEnumHelper(w, plan, full, simple, underlyingKw, "__WriteEnumAttrUtf8_", "Attr", nonZero.Count, isAttribute: true, supportsUtf8Literals);
        }
    }

    private static void EmitOrdinaryFastWriteEnumHelper(
        SourceWriter w,
        FastEnumPlan plan,
        string full,
        string simple,
        string underlyingKw,
        string methodPrefix,
        bool isAttribute,
        bool supportsUtf8Literals)
    {
        using (w.Method($"private static void {methodPrefix}{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {full} __v)"))
        {
            if (plan.Members.Length > 0)
            {
                using (w.Switch("__v"))
                {
                    for (int m = 0; m < plan.Members.Length; m++)
                    {
                        var mem = plan.Members[m];
                        if (!mem.IsPrimaryValue)
                            continue;
                        string escaped = isAttribute ? mem.AttrEscapedWireName : mem.TextEscapedWireName;
                        w.WriteIndented($"case {FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)}: ");
                        if (escaped.Length > 0)
                            w.Append($"sb.Write({EnumUtf8BytesExpr(escaped, supportsUtf8Literals)}); ");
                        w.AppendLine("return;");
                    }
                }
            }
            if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                w.WriteLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
            w.WriteLine($"throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\");");
        }
    }

    private static void EmitFlagsUtf8BlobTable(
        SourceWriter w,
        string simple,
        string kindTag,
        List<FastEnumMember> nonZero,
        bool isAttribute,
        bool supportsUtf8Literals)
    {
        var concat = new StringBuilder();
        var offsets = new int[nonZero.Count + 1];
        int bytePos = 0;
        for (int m = 0; m < nonZero.Count; m++)
        {
            offsets[m] = bytePos;
            string escaped = isAttribute ? nonZero[m].AttrEscapedWireName : nonZero[m].TextEscapedWireName;
            concat.Append(escaped);
            bytePos += Encoding.UTF8.GetByteCount(escaped);
        }
        offsets[nonZero.Count] = bytePos;

        if (supportsUtf8Literals)
        {
            w.WriteLine($"private static global::System.ReadOnlySpan<byte> __EnumFlag{kindTag}Blob_{simple} => {EnumUtf8BytesExpr(concat.ToString(), supportsUtf8Literals: true)};");
        }
        else
        {
            byte[] raw = Encoding.UTF8.GetBytes(concat.ToString());
            if (raw.Length == 0)
            {
                w.WriteLine($"private static readonly byte[] __EnumFlag{kindTag}Blob_{simple} = global::System.Array.Empty<byte>();");
            }
            else
            {
                w.WriteIndented($"private static readonly byte[] __EnumFlag{kindTag}Blob_{simple} = new byte[] {{ ");
                for (int ri = 0; ri < raw.Length; ri++)
                {
                    if (ri > 0) w.Append(", ");
                    w.Append(raw[ri]);
                }
                w.AppendLine(" };");
            }
        }

        w.WriteIndented($"private static readonly int[] __EnumFlag{kindTag}Off_{simple} = new int[] {{ ");
        for (int m = 0; m < offsets.Length; m++)
        {
            if (m > 0) w.Append(", ");
            w.Append(offsets[m]);
        }
        w.AppendLine(" };");
    }

    private static void EmitFlagsFastWriteEnumHelper(
        SourceWriter w,
        FastEnumPlan plan,
        string full,
        string simple,
        string underlyingKw,
        string methodPrefix,
        string kindTag,
        int nonZeroCount,
        bool isAttribute,
        bool supportsUtf8Literals)
    {
        using (w.Method($"private static void {methodPrefix}{simple}(ref global::CoreXml.Internal.FastUtf8Buffer sb, {full} __v)"))
        {
            if (plan.Members.Length > 0)
            {
                using (w.Switch("__v"))
                {
                    for (int m = 0; m < plan.Members.Length; m++)
                    {
                        var mem = plan.Members[m];
                        if (!mem.IsPrimaryValue)
                            continue;
                        string escaped = isAttribute ? mem.AttrEscapedWireName : mem.TextEscapedWireName;
                        w.WriteIndented($"case {FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)}: ");
                        if (escaped.Length > 0)
                            w.Append($"sb.Write({EnumUtf8BytesExpr(escaped, supportsUtf8Literals)}); ");
                        w.AppendLine("return;");
                    }
                }
            }
            if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                w.WriteLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
            if (plan.UnderlyingSpecialType == SpecialType.System_Int64)
                w.WriteLine("long __bits = (long)__v;");
            else
                w.WriteLine($"long __bits = (long)({underlyingKw})__v;");
            w.WriteLine("if (__bits == 0L) return;");
            if (nonZeroCount == 0)
            {
                w.WriteLine($"throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\");");
                return;
            }
            w.WriteLine($"long[] __vals = __EnumFlagVals_{simple};");
            w.WriteLine("long __covered = 0L;");
            w.WriteLine("for (int __i = 0; __i < __vals.Length; __i++) { long __bit = __vals[__i]; if ((__bits & __bit) == __bit) __covered |= __bit; }");
            w.WriteLine($"if (__covered != __bits) throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\");");
            w.WriteLine($"global::System.ReadOnlySpan<byte> __blob = __EnumFlag{kindTag}Blob_{simple};");
            w.WriteLine($"int[] __off = __EnumFlag{kindTag}Off_{simple};");
            w.WriteLine("bool __any = false;");
            using (w.For("int __i = 0; __i < __vals.Length; __i++"))
            {
                w.WriteLine("long __bit = __vals[__i];");
                using (w.If("(__bits & __bit) == __bit"))
                {
                    w.WriteLine("if (__any) sb.WriteByte((byte)' ');");
                    w.WriteLine("__any = true;");
                    w.WriteLine("sb.Write(__blob.Slice(__off[__i], __off[__i + 1] - __off[__i]));");
                }
            }
        }
    }

    private static void EmitCoreWriteEnumHelpers(SourceWriter w, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);

            if (plan.HasOversizedUlongMember)
            {
                w.WriteLine($"private static string __FormatEnum_{simple}({full} __v) => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                continue;
            }

            if (!plan.IsFlags)
            {
                if (plan.Members.Length == 0)
                {
                    using (w.Method($"private static string __FormatEnum_{simple}({full} __v)"))
                    {
                        if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                            w.WriteLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                        w.WriteLine($"throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\");");
                    }
                    continue;
                }
                using (w.Block($"private static string __FormatEnum_{simple}({full} __v) => __v switch", ";"))
                {
                    for (int m = 0; m < plan.Members.Length; m++)
                    {
                        var mem = plan.Members[m];
                        if (!mem.IsPrimaryValue)
                            continue;
                        w.WriteLine($"{FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)} => {Literal(mem.WireName)},");
                    }
                    if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                        w.WriteLine("_ when (ulong)__v > (ulong)long.MaxValue => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\"),");
                    w.WriteLine($"_ => throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\")");
                }
                continue;
            }

            var nonZero = new List<FastEnumMember>(plan.Members.Length);
            for (int m = 0; m < plan.Members.Length; m++)
            {
                if (plan.Members[m].RawValue != 0)
                    nonZero.Add(plan.Members[m]);
            }

            if (nonZero.Count > 0)
            {
                w.WriteIndented($"private static readonly string[] __EnumFlagNames_{simple} = new string[] {{ ");
                for (int m = 0; m < nonZero.Count; m++)
                {
                    if (m > 0) w.Append(", ");
                    w.Append(Literal(nonZero[m].WireName));
                }
                w.AppendLine(" };");
            }

            using (w.Method($"private static string __FormatEnum_{simple}({full} __v)"))
            {
                if (plan.Members.Length > 0)
                {
                    using (w.Switch("__v"))
                    {
                        for (int m = 0; m < plan.Members.Length; m++)
                        {
                            var mem = plan.Members[m];
                            if (!mem.IsPrimaryValue)
                                continue;
                            w.WriteLine($"case {FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)}: return {Literal(mem.WireName)};");
                        }
                    }
                }
                if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                    w.WriteLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                if (plan.UnderlyingSpecialType == SpecialType.System_Int64)
                    w.WriteLine("long __bits = (long)__v;");
                else
                    w.WriteLine($"long __bits = (long)({underlyingKw})__v;");
                w.WriteLine("if (__bits == 0L) return string.Empty;");
                if (nonZero.Count == 0)
                {
                    w.WriteLine($"throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\");");
                    continue;
                }
                w.WriteLine($"long[] __vals = __EnumFlagVals_{simple};");
                w.WriteLine("long __covered = 0L;");
                w.WriteLine("for (int __i = 0; __i < __vals.Length; __i++) { long __bit = __vals[__i]; if ((__bits & __bit) == __bit) __covered |= __bit; }");
                w.WriteLine($"if (__covered != __bits) throw new global::System.InvalidOperationException(\"Instance validation error: '\" + (({underlyingKw})__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for {EscapeForDoubleQuotedString(plan.WriteDisplay)}.\");");
                w.WriteLine($"string[] __names = __EnumFlagNames_{simple};");
                w.WriteLine("var __sb = new global::System.Text.StringBuilder();");
                w.WriteLine("bool __any = false;");
                using (w.For("int __i = 0; __i < __vals.Length; __i++"))
                {
                    w.WriteLine("long __bit = __vals[__i];");
                    using (w.If("(__bits & __bit) == __bit"))
                    {
                        w.WriteLine("if (__any) __sb.Append(' ');");
                        w.WriteLine("__any = true;");
                        w.WriteLine("__sb.Append(__names[__i]);");
                    }
                }
                w.WriteReturn("__sb.ToString()");
            }
        }
    }

    private static void EmitFastReadEnumHelpers(SourceWriter w, IReadOnlyList<FastEnumPlan> enums, bool supportsUtf8Literals)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);

            using (w.Method($"private static bool __TryParseEnum_{simple}(string __s, out {full} __v)"))
            {
                if (plan.HasOversizedUlongMember)
                {
                    w.WriteLine("__v = default; return false;");
                    continue;
                }
                if (!plan.IsFlags)
                {
                    if (plan.Members.Length == 0)
                    {
                        w.WriteLine("__v = default; return false;");
                        continue;
                    }
                    using (w.Switch("__s"))
                    {
                        for (int m = 0; m < plan.Members.Length; m++)
                        {
                            var mem = plan.Members[m];
                            w.WriteLine($"case {Literal(mem.WireName)}: __v = {FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)}; return true;");
                        }
                        w.WriteLine("default: __v = default; return false;");
                    }
                    continue;
                }

                w.WriteLine("global::System.ReadOnlySpan<char> __input = global::System.MemoryExtensions.TrimStart(global::System.MemoryExtensions.AsSpan(__s));");
                bool hasNonEmptyTokenMember = false;
                for (int m = 0; m < plan.Members.Length; m++)
                {
                    if (plan.Members[m].WireName.Length > 0)
                    {
                        hasNonEmptyTokenMember = true;
                        break;
                    }
                }
                if (!hasNonEmptyTokenMember)
                {
                    w.WriteLine("if (!__input.IsEmpty) { __v = default; return false; }");
                    w.WriteLine("__v = default; return true;");
                    continue;
                }
                w.WriteLine("long __bits = 0L;");
                using (w.While("!__input.IsEmpty"))
                {
                    w.WriteLine("int __end = global::System.MemoryExtensions.IndexOfAnyExceptInRange(__input, '!', '~');");
                    w.WriteLine("if (__end < 0) __end = __input.Length;");
                    w.WriteLine("else { while (__end < __input.Length && !char.IsWhiteSpace(__input[__end])) __end++; }");
                    w.WriteLine("global::System.ReadOnlySpan<char> __tok = __input.Slice(0, __end);");
                    using (w.Switch(supportsUtf8Literals ? "__tok" : "__tok.ToString()"))
                    {
                        for (int m = 0; m < plan.Members.Length; m++)
                        {
                            var mem = plan.Members[m];
                            if (mem.WireName.Length == 0)
                                continue;
                            w.WriteLine($"case {Literal(mem.WireName)}: __bits |= {FormatInt64Literal(mem.RawValue)}; break;");
                        }
                        w.WriteLine("default: __v = default; return false;");
                    }
                    w.WriteLine("__input = global::System.MemoryExtensions.TrimStart(__input.Slice(__end));");
                }
                w.WriteLine($"__v = ({full})unchecked(({underlyingKw})__bits);");
                w.WriteReturn("true");
            }
        }
    }

    private static void EmitCoreReadEnumHelpers(SourceWriter w, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            if (plan.HasOversizedUlongMember)
            {
                w.WriteLine($"private static {full} __ParseEnum_{simple}(string __s) => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                continue;
            }
            string errorTypeDisplay = plan.IsFlags ? "global::" + plan.WriteDisplay : plan.ShortName;
            w.WriteLine($"private static {full} __ParseEnum_{simple}(string __s) => __TryParseEnum_{simple}(__s, out var __v) ? __v : throw new global::System.InvalidOperationException(\"Instance validation error: XML value is not a valid value for {EscapeForDoubleQuotedString(errorTypeDisplay)}.\", new global::CoreXml.XmlProcessingException(\"Invalid XML enumeration value.\"));");
        }
    }

    private static string EscapeForDoubleQuotedString(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    private static bool IsFastEligibleEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol named, INamedTypeSymbol? contextType = null) =>
        named.TypeKind == TypeKind.Enum && TryAnalyzeFastEnum(coreAssembly, named, out _, contextType);

    private static bool IsWriteSupportedScalarOrEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol named, bool extendedWriteScalars, INamedTypeSymbol? contextType = null) =>
        IsWriteSupportedScalar(coreAssembly, named, extendedWriteScalars) || IsFastEligibleEnum(coreAssembly, named, contextType);

    private static bool IsReadSupportedScalarOrEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol named, INamedTypeSymbol? contextType = null) =>
        IsReadSupportedScalar(coreAssembly, named) || IsFastEligibleEnum(coreAssembly, named, contextType);

    private static bool IsQNameSymbol(IAssemblySymbol coreAssembly, ITypeSymbol type) =>
        UnwrapNullable(coreAssembly, type) is INamedTypeSymbol named &&
        CoreAssemblyCache.Get(coreAssembly).IsQualifiedNameType(named);

    private static bool HasQNameAttribute(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        foreach (var a in GetFastAttributeMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
        {
            if (a.WriteIgnoreMode != GenIgnoreWriteMode.AlwaysOmit && IsQNameSymbol(coreAssembly, a.Type))
                return true;
        }
        return false;
    }

    private static bool HasQNameTextMember(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        var tm = GetFastTextMember(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy);
        return tm is { } textMember && IsQNameSymbol(coreAssembly, textMember.Type);
    }

    private static bool ModelHasNonEmptyChildElementNamespaces(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> visiting,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        if (!visiting.Add(model))
            return false;
        try
        {
            if (unionPlans is not null && unionPlans.TryGetValue(model, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    if (up.Cases[ci].XmlNamespace.Length != 0)
                        return true;
                    var uLeaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                    for (int li = 0; li < uLeaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawChild)
                        {
                            var childModel = NormalizeTupleNamedType(rawChild);
                            if (writeSet.Contains(childModel) &&
                                ModelHasNonEmptyChildElementNamespaces(coreAssembly, module, childModel, writeSet, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans))
                                return true;
                        }
                    }
                }
                return false;
            }
            if (polyPlans is not null && polyPlans.TryGetValue(model, out var pp))
            {
                for (int di = 0; di < pp.DerivedEntries.Length; di++)
                {
                    var dm = pp.DerivedEntries[di].DerivedType;
                    if (writeSet.Contains(dm) &&
                        ModelHasNonEmptyChildElementNamespaces(coreAssembly, module, dm, writeSet, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans))
                        return true;
                }
            }
            if (IsAbstractOrInterface(model))
                return false;
            foreach (var elem in GetFastElementMembers(coreAssembly, module, model, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (elem.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit)
                    continue;
                if (elem.Namespace.Length != 0 || !string.IsNullOrEmpty(elem.ArrayItemNamespace))
                    return true;
                if (elem.ChoicePlan is { } cp)
                {
                    for (int bi = 0; bi < cp.Branches.Length; bi++)
                    {
                        if (cp.Branches[bi].NamespaceUri.Length != 0)
                            return true;
                    }
                }
                for (int ri = 0; ri < elem.ArrayItemRules.Length; ri++)
                {
                    if (!string.IsNullOrEmpty(elem.ArrayItemRules[ri].NamespaceUri))
                        return true;
                }
                if (elem.IsLeafConverter)
                    return true; // converter may emit namespaced elements colliding with synthetic q1
                var leaves = new List<ITypeSymbol>(1);
                CollectFastMemberLeafTypes(coreAssembly, module, elem, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    ITypeSymbol child = UnwrapNullable(coreAssembly, leaves[li]);
                    if (child is INamedTypeSymbol rawChildModel)
                    {
                        INamedTypeSymbol childModel = NormalizeTupleNamedType(rawChildModel);
                        if (writeSet.Contains(childModel) &&
                            ModelHasNonEmptyChildElementNamespaces(coreAssembly, module, childModel, writeSet, visiting, contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans))
                        {
                            return true;
                        }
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

    private static List<INamedTypeSymbol> FilterQNameCollisionWriteModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null,
        Dictionary<INamedTypeSymbol, string>? bailoutReasons = null)
    {
        if (writeModels.Count == 0)
            return writeModels;
        var initialSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var allowed = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        bool changed = false;
        foreach (var m in writeModels)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            if (HasQNameAttribute(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy) &&
                ModelHasNonEmptyChildElementNamespaces(coreAssembly, module, m, initialSet, [with(SymbolEqualityComparer.Default)], contextPreserveInitOnly, contextPropertyNamingPolicy, polyPlans, unionPlans))
            {
                allowed.Remove(m);
                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                    bailoutReasons[m] = "combines XmlQualifiedName attribute with non-empty child element namespaces";
                changed = true;
            }
        }
        if (!changed)
            return writeModels;

        while (changed)
        {
            changed = false;
            foreach (var m in allowed.ToArray())
            {
                bool removed = false;
                if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
                {
                    var uLeaves = new List<ITypeSymbol>(up.Cases.Length);
                    for (int ci = 0; ci < up.Cases.Length; ci++)
                        CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                    for (int li = 0; li < uLeaves.Count; li++)
                    {
                        if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawNm)
                        {
                            INamedTypeSymbol nm = NormalizeTupleNamedType(rawNm);
                            if (initialSet.Contains(nm) && !allowed.Contains(nm))
                            {
                                allowed.Remove(m);
                                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                                    bailoutReasons[m] = FormatCascadedBailoutReason(nm, bailoutReasons);
                                changed = true;
                                removed = true;
                                break;
                            }
                        }
                    }
                    continue;
                }
                if (polyPlans is not null && polyPlans.TryGetValue(m, out var pp))
                {
                    for (int di = 0; di < pp.DerivedEntries.Length; di++)
                    {
                        var dm = pp.DerivedEntries[di].DerivedType;
                        if (initialSet.Contains(dm) && !allowed.Contains(dm))
                        {
                            allowed.Remove(m);
                            if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                                bailoutReasons[m] = FormatCascadedBailoutReason(dm, bailoutReasons);
                            changed = true;
                            removed = true;
                            break;
                        }
                    }
                    if (removed) continue;
                }
                if (IsAbstractOrInterface(m)) continue;
                foreach (var e in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (e.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || e.IsLeafConverter)
                        continue;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, e, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        ITypeSymbol child = UnwrapNullable(coreAssembly, leaves[li]);
                        if (child is INamedTypeSymbol rawNm)
                        {
                            INamedTypeSymbol nm = NormalizeTupleNamedType(rawNm);
                            if (initialSet.Contains(nm) && !allowed.Contains(nm))
                            {
                                allowed.Remove(m);
                                if (bailoutReasons is not null && !bailoutReasons.ContainsKey(m))
                                    bailoutReasons[m] = FormatCascadedBailoutReason(nm, bailoutReasons);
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
        return [.. writeModels.Where(m => allowed.Contains(m))];
    }

    private static HashSet<INamedTypeSymbol> ComputeQNameScopeModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var scopeModels = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var queue = new Queue<INamedTypeSymbol>();

        foreach (var m in writeModels)
        {
            if (IsAbstractOrInterface(m) || (unionPlans is not null && unionPlans.ContainsKey(m))) continue;
            if (HasQNameAttribute(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy) ||
                HasQNameTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (scopeModels.Add(m))
                    queue.Enqueue(m);
            }
        }

        // Propagate downward: any model reachable inside a model with QName attributes inherits active synthetic qN bindings.
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (unionPlans is not null && unionPlans.TryGetValue(cur, out var up))
            {
                var uLeaves = new List<ITypeSymbol>(up.Cases.Length);
                for (int ci = 0; ci < up.Cases.Length; ci++)
                    CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                for (int li = 0; li < uLeaves.Count; li++)
                {
                    if (UnwrapNullable(coreAssembly, uLeaves[li]) is INamedTypeSymbol rawNm)
                    {
                        INamedTypeSymbol nm = NormalizeTupleNamedType(rawNm);
                        if (writeSet.Contains(nm) && scopeModels.Add(nm))
                            queue.Enqueue(nm);
                    }
                }
                continue;
            }
            if (polyPlans is not null && polyPlans.TryGetValue(cur, out var pp))
            {
                for (int di = 0; di < pp.DerivedEntries.Length; di++)
                {
                    var dm = pp.DerivedEntries[di].DerivedType;
                    if (writeSet.Contains(dm) && scopeModels.Add(dm))
                        queue.Enqueue(dm);
                }
            }
            if (IsAbstractOrInterface(cur) || GetTextMember(coreAssembly, cur) is not null)
                continue;
            foreach (var e in GetFastElementMembers(coreAssembly, module, cur, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (e.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit || e.IsLeafConverter)
                    continue;
                var leaves = new List<ITypeSymbol>(1);
                CollectFastMemberLeafTypes(coreAssembly, module, e, leaves);
                for (int li = 0; li < leaves.Count; li++)
                {
                    ITypeSymbol child = UnwrapNullable(coreAssembly, leaves[li]);
                    if (child is INamedTypeSymbol rawNm)
                    {
                        INamedTypeSymbol nm = NormalizeTupleNamedType(rawNm);
                        if (writeSet.Contains(nm) && scopeModels.Add(nm))
                            queue.Enqueue(nm);
                    }
                }
            }
        }

        return scopeModels;
    }

    private static HashSet<INamedTypeSymbol> ComputeModelsUsingAnyQName(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> models,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy,
        bool skipWhenReading = false,
        Dictionary<INamedTypeSymbol, PolymorphicPlan>? polyPlans = null,
        Dictionary<INamedTypeSymbol, UnionPlanSpec>? unionPlans = null)
    {
        var set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var m in models)
        {
            if (unionPlans is not null && unionPlans.TryGetValue(m, out var up))
            {
                for (int ci = 0; ci < up.Cases.Length; ci++)
                {
                    var uLeaves = new List<ITypeSymbol>(1);
                    CollectNestedFastLeafTypes(coreAssembly, module, up.Cases[ci].NonNullCaseType, uLeaves);
                    bool found = false;
                    for (int li = 0; li < uLeaves.Count; li++)
                    {
                        if (IsQNameSymbol(coreAssembly, uLeaves[li])) { found = true; break; }
                    }
                    if (found) { set.Add(m); break; }
                }
                continue;
            }
            if (IsAbstractOrInterface(m)) continue;
            bool direct = false;
            foreach (var a in GetFastAttributeMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
            {
                if (skipWhenReading ? a.IsIgnoredWhenReading : a.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit) continue;
                if (IsQNameSymbol(coreAssembly, a.Type)) { direct = true; break; }
            }
            if (!direct && GetFastTextMember(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy) is { } tm &&
                IsQNameSymbol(coreAssembly, tm.Type))
            {
                direct = true;
            }
            if (!direct)
            {
                foreach (var e in GetFastElementMembers(coreAssembly, module, m, contextPreserveInitOnly, contextPropertyNamingPolicy))
                {
                    if (skipWhenReading ? e.IsIgnoredWhenReading : e.WriteIgnoreMode == GenIgnoreWriteMode.AlwaysOmit) continue;
                    if (e.IsLeafConverter) continue;
                    var leaves = new List<ITypeSymbol>(1);
                    CollectFastMemberLeafTypes(coreAssembly, module, e, leaves);
                    for (int li = 0; li < leaves.Count; li++)
                    {
                        if (IsQNameSymbol(coreAssembly, leaves[li])) { direct = true; break; }
                    }
                    if (direct) break;
                }
            }
            if (direct) set.Add(m);
        }
        return PropagateModelGraphFlag(coreAssembly, module, models, set, contextPreserveInitOnly, contextPropertyNamingPolicy, skipWhenReading, polyPlans, unionPlans);
    }

    private static bool RootUsesAnyQName(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        HashSet<INamedTypeSymbol> qNameModels)
    {
        var leaves = new List<ITypeSymbol>(1);
        CollectNestedFastLeafTypes(coreAssembly, module, rootType, leaves);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (IsQNameSymbol(coreAssembly, leaves[i])) return true;
            if (UnwrapNullable(coreAssembly, leaves[i]) is INamedTypeSymbol leafNamed && qNameModels.Contains(leafNamed))
                return true;
        }
        return false;
    }
}
