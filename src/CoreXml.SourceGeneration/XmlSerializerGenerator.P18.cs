using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly DiagnosticDescriptor InvalidEnumWireName = new(
        "CXMLG010",
        "Invalid XML enum wire name",
        "Enum '{0}' has an invalid XML wire name: {1}",
        "CoreXml",
        DiagnosticSeverity.Error,
        true);

    private static string? ValidateEnumType(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        var stxEnumAttr = core.GetType("CoreXml.Serialization.XmlEnumAttribute");
        bool isFlags = false;
        foreach (var attr in enumType.GetAttributes())
        {
            if (BindingCache.HasMetadataName(attr.AttributeClass, "System", "FlagsAttribute"))
            {
                isFlags = true;
                break;
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in enumType.GetMembers())
        {
            if (member is not IFieldSymbol field || !field.IsStatic || !field.HasConstantValue)
                continue;

            AttributeData? stxAttr = null;
            AttributeData? bclAttr = null;
            foreach (var attr in field.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null) continue;
                if (stxEnumAttr is not null && SymbolEqualityComparer.Default.Equals(ac, stxEnumAttr))
                    stxAttr = attr;
                else if (IsBclXmlAttr(ac, "XmlEnumAttribute"))
                    bclAttr = attr;
            }

            if (stxAttr is not null && bclAttr is not null)
                return $"member '{field.Name}' cannot declare both CoreXml.Serialization.XmlEnumAttribute and System.Xml.Serialization.XmlEnumAttribute";

            string wireName = field.Name;
            AttributeData? active = stxAttr ?? bclAttr;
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

            for (int i = 0; i < wireName.Length; i++)
            {
                char c = wireName[i];
                if (isFlags && char.IsWhiteSpace(c))
                    return $"flags member '{field.Name}' cannot contain whitespace in [XmlEnum] wire name '{wireName}'";
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= wireName.Length || !char.IsLowSurrogate(wireName[i + 1]))
                        return $"member '{field.Name}' has an unpaired surrogate in [XmlEnum] wire name";
                    int scalar = char.ConvertToUtf32(c, wireName[++i]);
                    if (!IsValidXml10Char(scalar))
                        return $"member '{field.Name}' has an invalid XML character in [XmlEnum] wire name";
                }
                else if (char.IsLowSurrogate(c) || !IsValidXml10Char(c))
                {
                    return $"member '{field.Name}' has an invalid XML character in [XmlEnum] wire name";
                }
            }

            if (!seen.Add(wireName))
                return $"duplicate XML wire name '{wireName}' on member '{field.Name}'";
        }
        return null;
    }

    private static bool IsValidXml10Char(int scalar) =>
        scalar is 0x9 or 0xA or 0xD ||
        (scalar >= 0x20 && scalar <= 0xD7FF) ||
        (scalar >= 0xE000 && scalar <= 0xFFFD) ||
        (scalar >= 0x10000 && scalar <= 0x10FFFF);

    private static bool IsBclXmlAttr(INamedTypeSymbol? attrClass, string metadataName) =>
        attrClass is not null &&
        string.Equals(attrClass.MetadataName, metadataName, StringComparison.Ordinal) &&
        attrClass.ContainingNamespace is
        {
            Name: "Serialization",
            ContainingNamespace:
            {
                Name: "Xml",
                ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
            }
        };

    private static bool HasXmlEnumAttribute(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType)
    {
        var stxEnumAttr = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlEnumAttribute");
        foreach (var member in enumType.GetMembers())
        {
            if (member is not IFieldSymbol field || !field.IsStatic || !field.HasConstantValue)
                continue;
            foreach (var attr in field.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null) continue;
                if ((stxEnumAttr is not null && SymbolEqualityComparer.Default.Equals(ac, stxEnumAttr)) ||
                    IsBclXmlAttr(ac, "XmlEnumAttribute"))
                    return true;
            }
        }
        return false;
    }

    private static void CollectReachableEnums(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol type,
        SortedSet<string> enumTypes,
        HashSet<ITypeSymbol> visited)
    {
        ITypeSymbol unwrapped = UnwrapNullable(type);
        if (!visited.Add(unwrapped)) return;
        if (unwrapped is INamedTypeSymbol named)
        {
            if (named.TypeKind == TypeKind.Enum)
            {
                if (HasXmlEnumAttribute(coreAssembly, named))
                    enumTypes.Add(named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
                return;
            }
            if (TryCollection(module, named, out ITypeSymbol? colItem, out _) && colItem is not null)
            {
                INamedTypeSymbol concreteCol = CollectionType(module, named);
                if (concreteCol.TypeArguments.Length == 2)
                    CollectReachableEnums(coreAssembly, module, concreteCol.TypeArguments[0], enumTypes, visited);
                CollectReachableEnums(coreAssembly, module, colItem, enumTypes, visited);
                return;
            }
            if (TryAsyncEnumerable(module, named, out ITypeSymbol? asyncItem) && asyncItem is not null)
            {
                CollectReachableEnums(coreAssembly, module, asyncItem, enumTypes, visited);
                return;
            }
        }
        else if (unwrapped is IArrayTypeSymbol array)
        {
            CollectReachableEnums(coreAssembly, module, array.ElementType, enumTypes, visited);
        }
    }

    private static SortedSet<string> CollectRootTypeEnums(IAssemblySymbol coreAssembly, IModuleSymbol module, ITypeSymbol rootType)
    {
        var enumTypes = new SortedSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        CollectReachableEnums(coreAssembly, module, rootType, enumTypes, visited);
        return enumTypes;
    }

    private static SortedSet<string> CollectModelEnums(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model)
    {
        var enumTypes = new SortedSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        CollectReachableEnums(coreAssembly, module, model, enumTypes, visited);
        foreach (var prop in ReadableProperties(coreAssembly, model))
        {
            if (GetKind(coreAssembly, prop) is null) continue;
            CollectReachableEnums(coreAssembly, module, prop.Type, enumTypes, visited);
            var rules = PropertyFactsCache.Get(prop, coreAssembly).ArrayItemRules;
            for (int i = 0; i < rules.Length; i++)
            {
                if (rules[i].ItemType is { } ruleType)
                    CollectReachableEnums(coreAssembly, module, ruleType, enumTypes, visited);
            }
            if (TryAnalyzeChoice(coreAssembly, module, model, prop, prop.Type, out GeneratedChoicePlan? cPlan, out _) && cPlan is not null)
            {
                if (cPlan.IdentifierEnumType is { } idEnum)
                    CollectReachableEnums(coreAssembly, module, idEnum, enumTypes, visited);
                for (int bIdx = 0; bIdx < cPlan.Branches.Length; bIdx++)
                    CollectReachableEnums(coreAssembly, module, cPlan.Branches[bIdx].BranchType, enumTypes, visited);
            }
        }
        foreach (var field in AllMappedFields(coreAssembly, model))
        {
            CollectReachableEnums(coreAssembly, module, field.Type, enumTypes, visited);
            foreach (var rule in GetMemberArrayItemRules(coreAssembly, field))
            {
                if (rule.ItemType is { } ruleType)
                    CollectReachableEnums(coreAssembly, module, ruleType, enumTypes, visited);
            }
            if (TryAnalyzeChoice(coreAssembly, module, model, field, field.Type, out GeneratedChoicePlan? fcPlan, out _) && fcPlan is not null)
            {
                if (fcPlan.IdentifierEnumType is { } idEnum)
                    CollectReachableEnums(coreAssembly, module, idEnum, enumTypes, visited);
                for (int bIdx = 0; bIdx < fcPlan.Branches.Length; bIdx++)
                    CollectReachableEnums(coreAssembly, module, fcPlan.Branches[bIdx].BranchType, enumTypes, visited);
            }
        }
        return enumTypes;
    }

    private static bool TryGetDefaultValueAttribute(ISymbol member, out AttributeData? attr)
    {
        attr = null;
        foreach (var a in member.GetAttributes())
        {
            if (a.AttributeClass is { MetadataName: "DefaultValueAttribute",
                ContainingNamespace: { Name: "ComponentModel",
                    ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } })
            {
                attr = a;
                return true;
            }
        }
        return false;
    }

    private static bool HasDefaultValueAttr(ISymbol member) => TryGetDefaultValueAttribute(member, out _);

    private static string? TryFormatDefaultValueExpression(ISymbol member, ITypeSymbol memberType, out string? error)
    {
        error = null;
        if (!TryGetDefaultValueAttribute(member, out AttributeData? attr) || attr is null)
            return null;

        if (attr.ConstructorArguments.Length == 1)
        {
            TypedConstant arg = attr.ConstructorArguments[0];
            return FormatTypedConstantForMember(arg, memberType, member.Name, out error);
        }
        if (attr.ConstructorArguments.Length == 2 &&
            attr.ConstructorArguments[0].Kind == TypedConstantKind.Type &&
            attr.ConstructorArguments[0].Value is ITypeSymbol targetType &&
            attr.ConstructorArguments[1].Value is string strVal)
        {
            ITypeSymbol actual = UnwrapNullable(memberType);
            if (targetType.SpecialType == SpecialType.System_Decimal && actual.SpecialType == SpecialType.System_Decimal &&
                decimal.TryParse(strVal, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal dec))
            {
                return dec.ToString(CultureInfo.InvariantCulture) + "m";
            }
            if (actual.TypeKind == TypeKind.Enum && SymbolEqualityComparer.Default.Equals(targetType, actual))
            {
                return Literal(strVal);
            }
            error = $"[DefaultValue(typeof({targetType.Name}), \"{strVal}\")] on '{member.Name}' is not supported by source generation";
            return null;
        }
        error = $"[DefaultValue] on '{member.Name}' uses an unsupported constructor overload";
        return null;
    }

    private static string? FormatTypedConstantForMember(TypedConstant arg, ITypeSymbol memberType, string memberName, out string? error)
    {
        error = null;
        if (arg.IsNull)
        {
            bool isNonNullableValueType = memberType.IsValueType && memberType.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;
            if (isNonNullableValueType)
            {
                error = $"[DefaultValue(null)] cannot be used on non-nullable value type member '{memberName}'";
                return null;
            }
            return "null";
        }

        if (arg.Kind == TypedConstantKind.Enum && arg.Type is INamedTypeSymbol enumType)
        {
            string enumFqn = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (arg.Value is ulong ul)
                return "(" + enumFqn + ")(" + ul.ToString(CultureInfo.InvariantCulture) + "UL)";
            long rawVal = Convert.ToInt64(arg.Value, CultureInfo.InvariantCulture);
            return "(" + enumFqn + ")(" + rawVal.ToString(CultureInfo.InvariantCulture) + "L)";
        }

        if (arg.Kind == TypedConstantKind.Primitive)
        {
            return arg.Value switch
            {
                string s => Literal(s),
                bool b => b ? "true" : "false",
                char c => SymbolDisplay.FormatLiteral(c, quote: true),
                sbyte sb => "(sbyte)" + sb.ToString(CultureInfo.InvariantCulture),
                byte bt => "(byte)" + bt.ToString(CultureInfo.InvariantCulture),
                short sh => "(short)" + sh.ToString(CultureInfo.InvariantCulture),
                ushort us => "(ushort)" + us.ToString(CultureInfo.InvariantCulture),
                int i => i.ToString(CultureInfo.InvariantCulture),
                uint u => u.ToString(CultureInfo.InvariantCulture) + "U",
                long l => l.ToString(CultureInfo.InvariantCulture) + "L",
                ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
                float f => FormatFloatDefaultLiteral(f),
                double d => FormatDoubleDefaultLiteral(d),
                decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
                _ => InvalidDefault(memberName, out error)
            };
        }

        return InvalidDefault(memberName, out error);

        static string? InvalidDefault(string name, out string err)
        {
            err = $"[DefaultValue] on '{name}' must use a compile-time primitive, enum, or null constant";
            return null;
        }
    }

    private static string FormatFloatDefaultLiteral(float f) =>
        float.IsNaN(f) ? "float.NaN" :
        float.IsPositiveInfinity(f) ? "float.PositiveInfinity" :
        float.IsNegativeInfinity(f) ? "float.NegativeInfinity" :
        f.ToString("R", CultureInfo.InvariantCulture) + "f";

    private static string FormatDoubleDefaultLiteral(double d) =>
        double.IsNaN(d) ? "double.NaN" :
        double.IsPositiveInfinity(d) ? "double.PositiveInfinity" :
        double.IsNegativeInfinity(d) ? "double.NegativeInfinity" :
        d.ToString("R", CultureInfo.InvariantCulture) + "d";

    private static bool CanEmitExtendedArrayMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitExtendedArrayMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithCollectionNullability").OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

    private static bool CanEmitDefaultValueMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitDefaultValueMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithDefaultValue").OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

    private static bool HasComplexArrayRules(PropertyFacts pf)
    {
        if (!pf.ArrayIsNullable) return true;
        var rules = pf.ArrayItemRules;
        if (rules.Length > 1) return true;
        if (rules.Length == 1)
        {
            var r = rules[0];
            return r.ItemType is not null || !r.IsNullable || r.NestingLevel != 0;
        }
        return false;
    }

    private static bool HasLevel0TypedArrayItemRules(PropertyFacts pf)
    {
        bool hasTyped = false;
        bool hasUntyped = false;
        var rules = pf.ArrayItemRules;
        for (int i = 0; i < rules.Length; i++)
        {
            if (rules[i].NestingLevel != 0) continue;
            if (rules[i].ItemType is not null) hasTyped = true;
            else hasUntyped = true;
        }
        return hasTyped && !hasUntyped;
    }

    private static GeneratedArrayItemRule[] GetMemberArrayItemRules(IAssemblySymbol coreAssembly, ISymbol member)
    {
        var stxItemType = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlArrayItemAttribute");
        List<GeneratedArrayItemRule>? stxList = null;
        List<GeneratedArrayItemRule>? bclList = null;
        foreach (var attr in member.GetAttributes())
        {
            var ac = attr.AttributeClass;
            if (ac is null) continue;
            if (stxItemType is not null && SymbolEqualityComparer.Default.Equals(ac, stxItemType))
                (stxList ??= new List<GeneratedArrayItemRule>(2)).Add(PropertyFacts.ParseArrayItemAttribute(attr));
            else if (IsBclXmlAttr(ac, "XmlArrayItemAttribute"))
                (bclList ??= new List<GeneratedArrayItemRule>(2)).Add(PropertyFacts.ParseArrayItemAttribute(attr));
        }
        var active = stxList ?? bclList;
        return active is null ? [] : active.ToArray();
    }

    private static bool TryGetFieldArrayInfo(
        IAssemblySymbol coreAssembly,
        IFieldSymbol field,
        out string? elementName,
        out string? namespaceUri,
        out bool isNullable,
        out bool hasDual)
    {
        elementName = null;
        namespaceUri = null;
        isNullable = true;
        hasDual = false;
        var stxArrayType = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlArrayAttribute");
        AttributeData? stxAttr = null;
        AttributeData? bclAttr = null;
        foreach (var attr in field.GetAttributes())
        {
            var ac = attr.AttributeClass;
            if (ac is null) continue;
            if (stxArrayType is not null && SymbolEqualityComparer.Default.Equals(ac, stxArrayType))
                stxAttr ??= attr;
            else if (IsBclXmlAttr(ac, "XmlArrayAttribute"))
                bclAttr ??= attr;
        }
        hasDual = stxAttr is not null && bclAttr is not null;
        AttributeData? active = stxAttr ?? bclAttr;
        if (active is null)
            return false;
        isNullable = stxAttr is not null;
        if (active.ConstructorArguments.Length > 0 && active.ConstructorArguments[0].Value is string ctorName && ctorName.Length > 0)
            elementName = ctorName;
        foreach (var arg in active.NamedArguments)
        {
            if (string.Equals(arg.Key, "ElementName", StringComparison.Ordinal) && arg.Value.Value is string en && en.Length > 0)
                elementName = en;
            else if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal) && arg.Value.Value is string ns)
                namespaceUri = ns;
            else if (string.Equals(arg.Key, "IsNullable", StringComparison.Ordinal) && arg.Value.Value is bool b)
                isNullable = b;
        }
        return true;
    }

    private static bool GetFieldArrayNullability(IAssemblySymbol coreAssembly, IFieldSymbol field) =>
        TryGetFieldArrayInfo(coreAssembly, field, out _, out _, out bool isNullable, out _) ? isNullable : true;

    private static string? ValidateFieldArrayAndItemRules(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        IFieldSymbol f,
        DiagnosticBag diagnostics,
        HashSet<INamedTypeSymbol> validated,
        bool contextInferClosed,
        HashSet<INamedTypeSymbol>? closedGenericAllowed,
        bool preserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType = null)
    {
        bool hasArray = TryGetFieldArrayInfo(coreAssembly, f, out _, out _, out bool isNullable, out bool hasDual);
        if (hasDual)
            return $"field '{f.Name}' cannot declare both CoreXml.Serialization.XmlArrayAttribute and System.Xml.Serialization.XmlArrayAttribute";
        var rules = GetMemberArrayItemRules(coreAssembly, f);
        if (!hasArray && rules.Length == 0)
            return null;
        var unwrapped = UnwrapNullable(coreAssembly, f.Type);
        bool isSupportedCollection =
            (unwrapped is IArrayTypeSymbol arr && arr.IsSZArray && arr.ElementType.SpecialType != SpecialType.System_Byte)
            || (unwrapped is INamedTypeSymbol named &&
                ((TryCollection(module, named, out _, out _) && CollectionType(module, named).TypeArguments.Length == 1) ||
                 TryAsyncEnumerable(module, named, out _)));
        if (!isSupportedCollection)
            return $"field '{f.Name}' has XmlArray/XmlArrayItem on a non-collection field";
        if (!isNullable && !CanEmitExtendedArrayMetadata(coreAssembly))
            return $"field '{f.Name}' has XmlArray(IsNullable=false) on a core assembly without WithCollectionNullability";
        if (rules.Length > 0 && !CanEmitCollectionItemMetadata(coreAssembly))
            return $"field '{f.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";
        bool hasComplex = !isNullable || rules.Length > 1 ||
            (rules.Length == 1 && (rules[0].ItemType is not null || !rules[0].IsNullable || rules[0].NestingLevel != 0));
        if (hasComplex && !CanEmitExtendedArrayMetadata(coreAssembly))
            return $"field '{f.Name}' uses extended XmlArrayItem features on a core assembly without extended WithCollectionItem";
        for (int i = 0; i < rules.Length; i++)
        {
            var r = rules[i];
            if (r.NestingLevel < 0)
                return $"field '{f.Name}' has negative XmlArrayItem NestingLevel";
            if (r.ElementName is { Length: > 0 } && !XmlNameCharacters.IsNCName(r.ElementName))
                return $"field '{f.Name}' has an invalid XmlArrayItem ElementName '{r.ElementName}'";
            if (r.ItemType is not null)
            {
                if (!CanEmitType(binding, r.ItemType))
                    return $"field '{f.Name}' XmlArrayItem type '{r.ItemType}' cannot be emitted";
                if (!ValidateType(coreAssembly, module, binding, r.ItemType, diagnostics, validated, out string? itemReason,
                    contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                    return itemReason ?? $"field '{f.Name}' has unsupported XmlArrayItem type '{r.ItemType}'";
            }
        }
        return null;
    }

    private static string? ValidateArrayAndItemRules(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        (SemanticModel Model, int Position) binding,
        IPropertySymbol p,
        string kind,
        DiagnosticBag diagnostics,
        HashSet<INamedTypeSymbol> validated,
        bool contextInferClosed,
        HashSet<INamedTypeSymbol>? closedGenericAllowed,
        bool preserveInitOnly,
        int contextPropertyNamingPolicy,
        INamedTypeSymbol? contextType = null)
    {
        var pf = PropertyFactsCache.Get(p, coreAssembly);
        if (pf.HasDualArrayAttribute)
            return $"property '{p.Name}' cannot declare both CoreXml.Serialization.XmlArrayAttribute and System.Xml.Serialization.XmlArrayAttribute";

        bool hasArray = pf.HasArrayAttribute;
        var rules = pf.ArrayItemRules;
        if (!hasArray && rules.Length == 0)
            return null;

        if (pf.IsUnwrapped && (hasArray || rules.Length > 0))
            return $"property '{p.Name}' cannot combine IsUnwrapped with XmlArray/XmlArrayItem";

        if (!string.Equals(kind, "Element", StringComparison.Ordinal))
            return hasArray ? $"property '{p.Name}' has XmlArray on a non-element member" : null;

        var unwrapped = UnwrapNullable(coreAssembly, p.Type);
        bool isSupportedCollection =
            (unwrapped is IArrayTypeSymbol arr && arr.IsSZArray && arr.ElementType.SpecialType != SpecialType.System_Byte)
            || (unwrapped is INamedTypeSymbol named &&
                ((TryCollection(module, named, out _, out _) && CollectionType(module, named).TypeArguments.Length == 1) ||
                 TryAsyncEnumerable(module, named, out _)));
        if (!isSupportedCollection)
            return $"property '{p.Name}' has XmlArray/XmlArrayItem on a non-collection property";

        if (!pf.ArrayIsNullable && !CanEmitExtendedArrayMetadata(coreAssembly))
            return $"property '{p.Name}' has XmlArray(IsNullable=false) on a core assembly without WithCollectionNullability";

        if (rules.Length > 0 && !CanEmitCollectionItemMetadata(coreAssembly))
            return $"property '{p.Name}' has XmlArrayItem on a core assembly without WithCollectionItem";

        if (HasComplexArrayRules(pf) && !CanEmitExtendedArrayMetadata(coreAssembly))
            return $"property '{p.Name}' uses extended XmlArrayItem features on a core assembly without extended WithCollectionItem";

        var seenKey = new HashSet<(int Level, ITypeSymbol? Type)>(new LevelTypeComparer());
        var seenName = new HashSet<(int Level, string Name, string Ns)>();
        for (int i = 0; i < rules.Length; i++)
        {
            var r = rules[i];
            if (r.NestingLevel < 0)
                return $"property '{p.Name}' has negative XmlArrayItem NestingLevel";
            if (r.ElementName is { Length: > 0 } && !XmlNameCharacters.IsNCName(r.ElementName))
                return $"property '{p.Name}' has an invalid XmlArrayItem ElementName '{r.ElementName}'";
            if (r.NamespaceUri is { Length: > 0 } && (
                string.Equals(r.NamespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) ||
                string.Equals(r.NamespaceUri, "http://www.w3.org/XML/1998/namespace", StringComparison.Ordinal) ||
                r.NamespaceUri.Any(c => c < 0x20 || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF')))
                return $"property '{p.Name}' has an unsupported XmlArrayItem Namespace";
            if (!seenKey.Add((r.NestingLevel, r.ItemType)))
                return string.Create(CultureInfo.InvariantCulture, $"property '{p.Name}' has duplicate XmlArrayItem rule at nesting level {r.NestingLevel}");
            if (r.ElementName is { Length: > 0 } && !seenName.Add((r.NestingLevel, r.ElementName, r.NamespaceUri ?? string.Empty)))
                return string.Create(CultureInfo.InvariantCulture, $"property '{p.Name}' has duplicate XmlArrayItem element name '{r.ElementName}' at nesting level {r.NestingLevel}");
            if (r.ItemType is not null)
            {
                if (!CanEmitType(binding, r.ItemType))
                    return $"property '{p.Name}' XmlArrayItem type '{r.ItemType}' cannot be emitted";
                if (!ValidateType(coreAssembly, module, binding, r.ItemType, diagnostics, validated, out string? itemReason,
                    contextInferClosed, closedGenericAllowed, preserveInitOnly, contextPropertyNamingPolicy, contextType))
                    return itemReason ?? $"property '{p.Name}' has unsupported XmlArrayItem type '{r.ItemType}'";
            }
        }
        return null;
    }

    private sealed class LevelTypeComparer : IEqualityComparer<(int Level, ITypeSymbol? Type)>
    {
        public bool Equals((int Level, ITypeSymbol? Type) x, (int Level, ITypeSymbol? Type) y) =>
            x.Level == y.Level && SymbolEqualityComparer.Default.Equals(x.Type, y.Type);

        public int GetHashCode((int Level, ITypeSymbol? Type) obj) =>
            HashCode.Combine(obj.Level, obj.Type is null ? 0 : SymbolEqualityComparer.Default.GetHashCode(obj.Type));
    }

    private static void AppendPropertyArrayAndDefaultMetadata(StringBuilder b, IAssemblySymbol coreAssembly, IPropertySymbol p, string kind)
    {
        if (string.Equals(kind, "Element", StringComparison.Ordinal))
        {
            var pf = PropertyFactsCache.Get(p, coreAssembly);
            if (!pf.ArrayIsNullable && CanEmitExtendedArrayMetadata(coreAssembly))
                b.Append(".WithCollectionNullability(false)");
            var rules = pf.ArrayItemRules;
            if (rules.Length == 1 && !HasComplexArrayRules(pf))
            {
                if (CanEmitCollectionItemMetadata(coreAssembly))
                {
                    b.Append(".WithCollectionItem(")
                        .Append(rules[0].ElementName is null ? "null" : Literal(rules[0].ElementName!))
                        .Append(", ")
                        .Append(rules[0].NamespaceUri is null ? "null" : Literal(rules[0].NamespaceUri!))
                        .Append(')');
                }
            }
            else if (rules.Length > 0 && CanEmitExtendedArrayMetadata(coreAssembly))
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    var r = rules[i];
                    b.Append(".WithCollectionItem(")
                        .Append(r.ElementName is null ? "null" : Literal(r.ElementName))
                        .Append(", ")
                        .Append(r.NamespaceUri is null ? "null" : Literal(r.NamespaceUri))
                        .Append(", ");
                    if (r.ItemType is null) b.Append("null");
                    else b.Append("typeof(").Append(r.ItemType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(')');
                    b.Append(", ")
                        .Append(r.IsNullable ? "true" : "false")
                        .Append(", ")
                        .Append(r.NestingLevel.ToString(CultureInfo.InvariantCulture))
                        .Append(')');
                }
            }
        }
        if (CanEmitDefaultValueMetadata(coreAssembly) &&
            TryFormatDefaultValueExpression(p, p.Type, out _) is { } defaultExpr)
        {
            b.Append(".WithDefaultValue(").Append(defaultExpr).Append(')');
        }
    }

    private static void AppendFieldArrayAndDefaultMetadata(StringBuilder b, IAssemblySymbol coreAssembly, IFieldSymbol field)
    {
        if (!GetFieldArrayNullability(coreAssembly, field) && CanEmitExtendedArrayMetadata(coreAssembly))
            b.Append(".WithCollectionNullability(false)");
        var rules = GetMemberArrayItemRules(coreAssembly, field);
        if (rules.Length == 1 && rules[0].ItemType is null && rules[0].IsNullable && rules[0].NestingLevel == 0)
        {
            if (CanEmitCollectionItemMetadata(coreAssembly))
            {
                b.Append(".WithCollectionItem(")
                    .Append(rules[0].ElementName is null ? "null" : Literal(rules[0].ElementName!))
                    .Append(", ")
                    .Append(rules[0].NamespaceUri is null ? "null" : Literal(rules[0].NamespaceUri!))
                    .Append(')');
            }
        }
        else if (rules.Length > 0 && CanEmitExtendedArrayMetadata(coreAssembly))
        {
            for (int i = 0; i < rules.Length; i++)
            {
                var r = rules[i];
                b.Append(".WithCollectionItem(")
                    .Append(r.ElementName is null ? "null" : Literal(r.ElementName))
                    .Append(", ")
                    .Append(r.NamespaceUri is null ? "null" : Literal(r.NamespaceUri))
                    .Append(", ");
                    if (r.ItemType is null) b.Append("null");
                    else b.Append("typeof(").Append(r.ItemType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).Append(')');
                    b.Append(", ")
                    .Append(r.IsNullable ? "true" : "false")
                    .Append(", ")
                    .Append(r.NestingLevel.ToString(CultureInfo.InvariantCulture))
                    .Append(')');
            }
        }
        if (CanEmitDefaultValueMetadata(coreAssembly) &&
            TryFormatDefaultValueExpression(field, field.Type, out _) is { } defaultExpr)
        {
            b.Append(".WithDefaultValue(").Append(defaultExpr).Append(')');
        }
    }
}
