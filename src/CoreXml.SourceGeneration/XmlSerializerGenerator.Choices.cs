using System.Globalization;
using System.Text;
using CoreXml.Internal;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly DiagnosticDescriptor AmbiguousChoice = new(
        "CXMLG011",
        "Ambiguous or invalid XML choice contract",
        "Type '{0}' has an ambiguous or invalid XML choice contract: {1}",
        "CoreXml",
        DiagnosticSeverity.Error,
        true);

    internal sealed class GeneratedChoiceBranch(
        string name,
        string namespaceUri,
        ITypeSymbol branchType,
        string? identifierMemberFqn,
        bool isUnwrapped)
    {
        public string Name { get; } = name;
        public string NamespaceUri { get; } = namespaceUri;
        public ITypeSymbol BranchType { get; } = branchType;
        public string? IdentifierMemberFqn { get; } = identifierMemberFqn;
        public bool IsUnwrapped { get; } = isUnwrapped;
        public bool IsNullable => !BranchType.IsValueType || IsNullableValueType(BranchType);
    }

    internal sealed class GeneratedChoicePlan(
        GeneratedChoiceBranch[] branches,
        bool isCollection,
        ISymbol? identifierTarget,
        ITypeSymbol? identifierType,
        INamedTypeSymbol? identifierEnumType,
        string? identifierFactoryKind)
    {
        public GeneratedChoiceBranch[] Branches { get; } = branches;
        public bool IsCollection { get; } = isCollection;
        public ISymbol? IdentifierTarget { get; } = identifierTarget;
        public ITypeSymbol? IdentifierType { get; } = identifierType;
        public INamedTypeSymbol? IdentifierEnumType { get; } = identifierEnumType;
        public string? IdentifierFactoryKind { get; } = identifierFactoryKind;
    }

    private static bool CanEmitChoiceMetadata(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitChoiceMetadata", static asm =>
        {
            var propInfo = CoreAssemblyCache.Get(asm).GetType("CoreXml.Serialization.Metadata.XmlPropertyInfo");
            if (propInfo is not INamedTypeSymbol propInfoType) return false;
            return propInfoType.GetMembers("WithChoice").OfType<IMethodSymbol>().Any(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public);
        });

    private static bool TryGetChoiceIdentifierMemberName(IAssemblySymbol coreAssembly, ISymbol member, out string? memberName, out string? error)
    {
        memberName = null;
        error = null;
        var stxChoiceId = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlChoiceIdentifierAttribute");
        AttributeData? stxAttr = null;
        AttributeData? bclAttr = null;
        foreach (var attr in member.GetAttributes())
        {
            var ac = attr.AttributeClass;
            if (ac is null) continue;
            if (stxChoiceId is not null && SymbolEqualityComparer.Default.Equals(ac, stxChoiceId))
                stxAttr ??= attr;
            else if (IsBclXmlAttr(ac, "XmlChoiceIdentifierAttribute"))
                bclAttr ??= attr;
        }
        if (stxAttr is not null && bclAttr is not null)
        {
            error = $"member '{member.Name}' cannot declare both CoreXml.Serialization.XmlChoiceIdentifierAttribute and System.Xml.Serialization.XmlChoiceIdentifierAttribute";
            return false;
        }
        AttributeData? active = stxAttr ?? bclAttr;
        if (active is null)
            return false;
        string? name = null;
        if (active.ConstructorArguments.Length == 1 && active.ConstructorArguments[0].Value is string ctorName)
            name = ctorName;
        foreach (var arg in active.NamedArguments)
        {
            if (string.Equals(arg.Key, "MemberName", StringComparison.Ordinal))
            {
                name = arg.Value.Value as string;
                break;
            }
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            error = $"[XmlChoiceIdentifier] on '{member.Name}' requires a non-empty MemberName";
            return false;
        }
        memberName = name;
        return true;
    }

    private static bool TryAnalyzeChoice(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        ISymbol member,
        ITypeSymbol memberType,
        out GeneratedChoicePlan? plan,
        out string? error)
    {
        plan = null;
        error = null;

        bool hasChoiceId = TryGetChoiceIdentifierMemberName(coreAssembly, member, out string? choiceIdName, out string? choiceIdErr);
        if (choiceIdErr is not null)
        {
            error = choiceIdErr;
            return false;
        }

        var stxElemType = CoreAssemblyCache.Get(coreAssembly).GetType(Element);
        List<AttributeData>? stxElems = null;
        List<AttributeData>? bclElems = null;
        foreach (var attr in member.GetAttributes())
        {
            var ac = attr.AttributeClass;
            if (ac is null) continue;
            if (stxElemType is not null && SymbolEqualityComparer.Default.Equals(ac, stxElemType))
                (stxElems ??= new List<AttributeData>(2)).Add(attr);
            else if (IsBclXmlAttr(ac, "XmlElementAttribute"))
                (bclElems ??= new List<AttributeData>(2)).Add(attr);
        }

        List<AttributeData>? activeElems = stxElems ?? bclElems;
        bool isStx = stxElems is not null;
        if (activeElems is null || activeElems.Count == 0)
        {
            if (hasChoiceId)
            {
                error = $"member '{member.Name}' declares [XmlChoiceIdentifier] without any [XmlElement] choice branches";
                return false;
            }
            return false;
        }

        bool firstHasType = ExtractElementType(activeElems[0]) is not null;
        bool isChoice = activeElems.Count > 1 || hasChoiceId || firstHasType;
        if (!isChoice)
            return false;

        // Check for conflicting attributes on the same member
        if (member is IPropertySymbol propSym)
        {
            var pf = PropertyFactsCache.Get(propSym, coreAssembly);
            if (!string.Equals(pf.Kind, "Element", StringComparison.Ordinal))
            {
                error = $"choice member '{member.Name}' must be an element member";
                return false;
            }
            if (pf.HasArrayAttribute || pf.ArrayItemRules.Length > 0)
            {
                error = $"choice member '{member.Name}' cannot combine [XmlArray] or [XmlArrayItem]";
                return false;
            }
            if (GetCreationHandling(coreAssembly, propSym) == 1)
            {
                error = $"choice member '{member.Name}' does not support XmlObjectCreationHandling.Populate";
                return false;
            }
        }
        else if (member is IFieldSymbol fieldSym)
        {
            if (TryGetFieldArrayInfo(coreAssembly, fieldSym, out _, out _, out _, out _) ||
                GetMemberArrayItemRules(coreAssembly, fieldSym).Length > 0)
            {
                error = $"choice field '{member.Name}' cannot combine [XmlArray] or [XmlArrayItem]";
                return false;
            }
        }

        if (FindDirectAttributeOrSubclass(coreAssembly, member, ConverterAttr) is not null)
        {
            error = $"choice member '{member.Name}' cannot combine a member-level [XmlConverter]";
            return false;
        }

        // Determine scalar vs collection choice (aligned with XmlChoiceInfo.TryGetCollectionItemTypeAotSafe)
        bool isCollection = TryGetChoiceCollectionItemType(module, memberType, out ITypeSymbol? colItemType);
        ITypeSymbol defaultItemType = isCollection ? colItemType! : memberType;

        // Resolve optional choice identifier target member
        ISymbol? idTarget = null;
        ITypeSymbol? idType = null;
        INamedTypeSymbol? idEnumType = null;
        string? idFactoryKind = null;
        Dictionary<string, string>? enumLookup = null;

        if (hasChoiceId)
        {
            idTarget = FindChoiceIdentifierTargetSymbol(model, choiceIdName!, out string? targetErr);
            if (targetErr is not null)
            {
                error = targetErr;
                return false;
            }
            if (idTarget is null)
            {
                error = $"[XmlChoiceIdentifier(\"{choiceIdName}\")] on '{member.Name}' does not match any instance property or field on '{model.Name}'";
                return false;
            }
            if (SymbolEqualityComparer.Default.Equals(idTarget, member))
            {
                error = $"member '{member.Name}' cannot reference itself as its [XmlChoiceIdentifier]";
                return false;
            }

            idType = idTarget is IPropertySymbol ip ? ip.Type : ((IFieldSymbol)idTarget).Type;
            if (isCollection)
            {
                if (idType is IArrayTypeSymbol idArr && idArr.IsSZArray && idArr.ElementType is INamedTypeSymbol arrEnum && arrEnum.TypeKind == TypeKind.Enum)
                {
                    idEnumType = arrEnum;
                    idFactoryKind = "Array";
                }
                else if (idType is INamedTypeSymbol idNamed && IsListCompatibleChoiceIdentifierCollection(module, idNamed, out INamedTypeSymbol? colEnum))
                {
                    idEnumType = colEnum;
                    idFactoryKind = "List";
                }
                else
                {
                    error = $"collection choice identifier '{idTarget.Name}' on '{model.Name}' must be an enum array, List<TEnum>, or IList/ICollection/IEnumerable/IReadOnlyList/IReadOnlyCollection<TEnum>";
                    return false;
                }
            }
            else
            {
                ITypeSymbol unwrappedId = UnwrapNullable(idType);
                if (unwrappedId is INamedTypeSymbol scalarEnum && scalarEnum.TypeKind == TypeKind.Enum)
                {
                    idEnumType = scalarEnum;
                    idFactoryKind = "Scalar";
                }
                else
                {
                    error = $"scalar choice identifier '{idTarget.Name}' on '{model.Name}' must be an enum or nullable enum type";
                    return false;
                }
            }

            enumLookup = BuildChoiceEnumSymbolLookup(coreAssembly, idEnumType!, out string? enumErr);
            if (enumErr is not null)
            {
                error = enumErr;
                return false;
            }
        }

        var branches = new GeneratedChoiceBranch[activeElems.Count];
        var seenNames = new HashSet<(string Name, string Ns)>();
        var seenTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        bool hasDuplicateRuntimeType = false;

        for (int i = 0; i < activeElems.Count; i++)
        {
            AttributeData attr = activeElems[i];
            ExtractElementDetails(attr, isStx, out string? explicitName, out string? ns, out ITypeSymbol? attrType, out bool isUnwrapped);
            if (!isCollection && isUnwrapped)
            {
                error = $"XmlElementAttribute.IsUnwrapped requires a supported non-dictionary collection on '{member.Name}'";
                return false;
            }
            ITypeSymbol branchType = attrType ?? defaultItemType;
            string branchName = ResolveSymbolChoiceBranchName(coreAssembly, explicitName, attrType, member.Name);
            string branchNs = ns ?? "";

            if (branchName.Length == 0 || !XmlNameCharacters.IsNCName(branchName))
            {
                error = $"choice branch '{branchName}' on '{member.Name}' is not a valid XML NCName";
                return false;
            }
            if (string.Equals(branchNs, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            {
                error = $"choice branch '{branchName}' on '{member.Name}' uses the reserved xmlns namespace";
                return false;
            }
            if (!seenNames.Add((branchName, branchNs)))
            {
                error = $"duplicate choice branch element '{{{branchNs}}}{branchName}' on '{member.Name}'";
                return false;
            }
            if (!IsSymbolAssignableTo(branchType, defaultItemType))
            {
                error = $"choice branch type '{branchType}' is not assignable to '{defaultItemType}' on '{member.Name}'";
                return false;
            }

            ITypeSymbol actualBranchType = UnwrapNullable(branchType);
            if (!seenTypes.Add(actualBranchType))
                hasDuplicateRuntimeType = true;

            string? idMemberFqn = null;
            if (enumLookup is not null)
            {
                if (branchNs.Length != 0 && enumLookup.TryGetValue(branchNs + ":" + branchName, out string? nsFqn))
                    idMemberFqn = nsFqn;
                else if (enumLookup.TryGetValue(branchName, out string? localFqn))
                    idMemberFqn = localFqn;
                else
                {
                    error = $"choice branch '{branchName}' on '{member.Name}' has no matching member on enum '{idEnumType!.Name}'";
                    return false;
                }
                if (!seenIds.Add(idMemberFqn))
                {
                    error = $"duplicate choice identifier enum member '{idMemberFqn}' on '{member.Name}'";
                    return false;
                }
            }

            branches[i] = new GeneratedChoiceBranch(branchName, branchNs, branchType, idMemberFqn, isUnwrapped);
        }

        if (hasDuplicateRuntimeType && !hasChoiceId)
        {
            error = $"member '{member.Name}' declares multiple choice branches with the same CLR type without [XmlChoiceIdentifier]";
            return false;
        }

        plan = new GeneratedChoicePlan(branches, isCollection, idTarget, idType, idEnumType, idFactoryKind);
        return true;
    }

    private static ITypeSymbol? ExtractElementType(AttributeData attr)
    {
        if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is ITypeSymbol t1)
            return t1;
        if (attr.ConstructorArguments.Length == 2 && attr.ConstructorArguments[1].Value is ITypeSymbol t2)
            return t2;
        foreach (var arg in attr.NamedArguments)
        {
            if (string.Equals(arg.Key, "Type", StringComparison.Ordinal) && arg.Value.Value is ITypeSymbol tn)
                return tn;
        }
        return null;
    }

    private static void ExtractElementDetails(
        AttributeData attr,
        bool isStx,
        out string? name,
        out string? ns,
        out ITypeSymbol? type,
        out bool isUnwrapped)
    {
        name = null;
        ns = null;
        type = null;
        isUnwrapped = false;

        if (attr.ConstructorArguments.Length == 1)
        {
            if (attr.ConstructorArguments[0].Value is string s) name = s;
            else if (attr.ConstructorArguments[0].Value is ITypeSymbol t) type = t;
        }
        else if (attr.ConstructorArguments.Length == 2)
        {
            if (attr.ConstructorArguments[0].Value is string s) name = s;
            if (attr.ConstructorArguments[1].Value is ITypeSymbol t) type = t;
        }

        foreach (var arg in attr.NamedArguments)
        {
            if ((!isStx && string.Equals(arg.Key, "ElementName", StringComparison.Ordinal)) && arg.Value.Value is string en)
                name = en;
            else if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal) && arg.Value.Value is string n)
                ns = n;
            else if (string.Equals(arg.Key, "Type", StringComparison.Ordinal) && arg.Value.Value is ITypeSymbol tn)
                type = tn;
            else if (isStx && string.Equals(arg.Key, "IsUnwrapped", StringComparison.Ordinal) && arg.Value.Value is true)
                isUnwrapped = true;
        }

        if (name is { Length: 0 }) name = null;
    }

    private static string ResolveSymbolChoiceBranchName(
        IAssemblySymbol coreAssembly,
        string? explicitName,
        ITypeSymbol? attrType,
        string fallbackMemberName)
    {
        if (explicitName is { Length: > 0 })
            return explicitName;
        if (attrType is not null)
        {
            ITypeSymbol actual = UnwrapNullable(attrType);
            if (actual is INamedTypeSymbol named)
            {
                if (Find(coreAssembly, named, Root)?.ConstructorArguments.FirstOrDefault().Value is string stxRoot && stxRoot.Length > 0)
                    return stxRoot;
                foreach (var a in named.GetAttributes())
                {
                    if (IsBclXmlAttr(a.AttributeClass, "XmlRootAttribute"))
                    {
                        if (a.ConstructorArguments.Length > 0 && a.ConstructorArguments[0].Value is string ctorRoot && ctorRoot.Length > 0)
                            return ctorRoot;
                        foreach (var na in a.NamedArguments)
                        {
                            if (string.Equals(na.Key, "ElementName", StringComparison.Ordinal) && na.Value.Value is string bclRoot && bclRoot.Length > 0)
                                return bclRoot;
                        }
                    }
                }
            }
            return XmlNameCharacters.EncodeLocalName(actual.Name);
        }
        return fallbackMemberName;
    }

    private static ISymbol? FindChoiceIdentifierTargetSymbol(INamedTypeSymbol model, string targetName, out string? error)
    {
        error = null;
        for (INamedTypeSymbol? current = model; current is not null; current = current.BaseType)
        {
            foreach (var m in current.GetMembers(targetName))
            {
                if (m is IPropertySymbol prop && !prop.IsStatic)
                {
                    if (prop.IsIndexer || prop.GetMethod is null)
                    {
                        error = $"choice identifier property '{targetName}' on '{model.Name}' must be a readable non-indexed instance property";
                        return null;
                    }
                    return prop;
                }
                if (m is IFieldSymbol field && !field.IsStatic)
                {
                    if (field.IsConst)
                    {
                        error = $"choice identifier field '{targetName}' on '{model.Name}' must be a non-constant instance field";
                        return null;
                    }
                    return field;
                }
            }
        }
        return null;
    }

    private static Dictionary<string, string> BuildChoiceEnumSymbolLookup(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType, out string? error)
    {
        error = null;
        var stxEnumAttr = CoreAssemblyCache.Get(coreAssembly).GetType("CoreXml.Serialization.XmlEnumAttribute");
        string enumFqn = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var member in enumType.GetMembers())
        {
            if (member is not IFieldSymbol field || !field.IsStatic || !field.HasConstantValue)
                continue;

            string wireName = field.Name;
            AttributeData? stxAttr = null;
            AttributeData? bclAttr = null;
            foreach (var attr in field.GetAttributes())
            {
                var ac = attr.AttributeClass;
                if (ac is null) continue;
                if (stxEnumAttr is not null && SymbolEqualityComparer.Default.Equals(ac, stxEnumAttr))
                    stxAttr ??= attr;
                else if (IsBclXmlAttr(ac, "XmlEnumAttribute"))
                    bclAttr ??= attr;
            }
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

            string fqn = enumFqn + "." + Escape(field.Name);
            if (!map.TryAdd(wireName, fqn))
            {
                error = $"duplicate choice identifier enum wire name '{wireName}' on '{enumType.Name}'";
                return map;
            }
            if (!string.Equals(wireName, field.Name, StringComparison.Ordinal))
                map.TryAdd(field.Name, fqn);
        }
        return map;
    }

    private static bool TryGetChoiceCollectionItemType(IModuleSymbol module, ITypeSymbol type, out ITypeSymbol? itemType)
    {
        itemType = null;
        if (type.SpecialType == SpecialType.System_String)
            return false;
        if (type is IArrayTypeSymbol arr && arr.IsSZArray && arr.ElementType.SpecialType != SpecialType.System_Byte)
        {
            itemType = arr.ElementType;
            return true;
        }
        if (type is INamedTypeSymbol named && named.TypeArguments.Length == 1)
        {
            var orig = named.OriginalDefinition;
            if (IsFrameworkType(module, orig, "System.Collections.Generic.List`1") ||
                IsFrameworkType(module, orig, "System.Collections.Generic.IList`1") ||
                IsFrameworkType(module, orig, "System.Collections.Generic.ICollection`1") ||
                IsFrameworkType(module, orig, "System.Collections.Generic.IEnumerable`1") ||
                IsFrameworkType(module, orig, "System.Collections.Generic.IReadOnlyList`1") ||
                IsFrameworkType(module, orig, "System.Collections.Generic.IReadOnlyCollection`1") ||
                IsFrameworkType(module, orig, "System.Collections.ObjectModel.Collection`1") ||
                IsFrameworkType(module, orig, "System.Collections.ObjectModel.ReadOnlyCollection`1"))
            {
                itemType = named.TypeArguments[0];
                return true;
            }
        }
        return false;
    }

    private static bool IsListCompatibleChoiceIdentifierCollection(IModuleSymbol module, INamedTypeSymbol named, out INamedTypeSymbol? enumType)
    {
        enumType = null;
        if (named.TypeArguments.Length != 1 || named.TypeArguments[0] is not INamedTypeSymbol arg || arg.TypeKind != TypeKind.Enum)
            return false;
        var orig = named.OriginalDefinition;
        if (IsFrameworkType(module, orig, "System.Collections.Generic.List`1") ||
            IsFrameworkType(module, orig, "System.Collections.Generic.IList`1") ||
            IsFrameworkType(module, orig, "System.Collections.Generic.ICollection`1") ||
            IsFrameworkType(module, orig, "System.Collections.Generic.IEnumerable`1") ||
            IsFrameworkType(module, orig, "System.Collections.Generic.IReadOnlyList`1") ||
            IsFrameworkType(module, orig, "System.Collections.Generic.IReadOnlyCollection`1"))
        {
            enumType = arg;
            return true;
        }
        return false;
    }

    private static void RootChoiceCollectionBuilder(IModuleSymbol module, ITypeSymbol memberType, SortedSet<string> collections)
    {
        if (memberType is INamedTypeSymbol named && TryGetChoiceCollectionItemType(module, named, out ITypeSymbol? item) && item is not null)
        {
            string itemFqn = item.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string prefix = IsFrameworkType(module, named.OriginalDefinition, "System.Collections.ObjectModel.Collection`1")
                ? "global::System.Collections.ObjectModel.Collection<"
                : "global::System.Collections.Generic.List<";
            collections.Add(prefix + itemFqn + ">");
            if (IsFrameworkType(module, named.OriginalDefinition, "System.Collections.ObjectModel.ReadOnlyCollection`1"))
                collections.Add(ReadOnlyCollectionPrefix + itemFqn + ">");
        }
    }

    private static bool IsSymbolAssignableTo(ITypeSymbol source, ITypeSymbol target)
    {
        if (target.SpecialType == SpecialType.System_Object)
            return true;
        if (SymbolEqualityComparer.Default.Equals(source, target))
            return true;
        bool sourceIsNullable = source is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        bool targetIsNullable = target is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        if (sourceIsNullable && !targetIsNullable && target.IsValueType)
            return false;
        ITypeSymbol actualSource = UnwrapNullable(source);
        ITypeSymbol actualTarget = UnwrapNullable(target);
        if (SymbolEqualityComparer.Default.Equals(actualSource, actualTarget))
            return true;
        if (actualTarget.TypeKind == TypeKind.Interface)
        {
            foreach (var iface in actualSource.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(iface, actualTarget))
                    return true;
            }
            return false;
        }
        for (INamedTypeSymbol? b = actualSource.BaseType; b is not null; b = b.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(b, actualTarget))
                return true;
        }
        return false;
    }

    private static bool NeedsUnsafeChoiceTargetGet(ISymbol target) => target switch
    {
        IPropertySymbol p => NeedsUnsafeGetter(p),
        IFieldSymbol f => NeedsUnsafeField(f),
        _ => false
    };

    private static bool NeedsUnsafeChoiceTargetSet(ISymbol target) => target switch
    {
        IPropertySymbol p => p.SetMethod is not null &&
            (p.SetMethod.DeclaredAccessibility != Accessibility.Public || p.SetMethod.IsInitOnly),
        IFieldSymbol f => !f.IsReadOnly && NeedsUnsafeField(f),
        _ => false
    };

    private static void CollectChoiceIdentifierUnsafeMemberNames(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int modelIndex,
        List<string> reserved)
    {
        var emitted = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var props = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        for (int i = 0; i < props.Length; i++)
        {
            if (string.Equals(GetKind(coreAssembly, props[i]), "Element", StringComparison.Ordinal) &&
                TryAnalyzeChoice(coreAssembly, module, model, props[i], props[i].Type, out GeneratedChoicePlan? plan, out _) &&
                plan?.IdentifierTarget is { } target && emitted.Add(target))
            {
                AddChoiceTargetReservedNames(modelIndex, "P", i, target, reserved);
            }
        }
        int? typeIgnoreCondition = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var fields = AllMappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            if (!IsExplicitlyIncludedField(coreAssembly, f) || GetFieldIgnoreCondition(coreAssembly, f, typeIgnoreCondition, out _) == 1)
                continue;
            if (TryAnalyzeChoice(coreAssembly, module, model, f, f.Type, out GeneratedChoicePlan? plan, out _) &&
                plan?.IdentifierTarget is { } target && emitted.Add(target))
            {
                AddChoiceTargetReservedNames(modelIndex, "F", i, target, reserved);
            }
        }
    }

    private static void AddChoiceTargetReservedNames(int modelIndex, string prefix, int memberIndex, ISymbol target, List<string> reserved)
    {
        string suffix = string.Create(CultureInfo.InvariantCulture, $"{modelIndex}_{prefix}{memberIndex}");
        if (target is IPropertySymbol prop)
        {
            if (NeedsUnsafeChoiceTargetGet(prop))
                reserved.Add("__XmlChoiceIdGet_" + suffix);
            if (NeedsUnsafeChoiceTargetSet(prop))
                reserved.Add("__XmlChoiceIdSet_" + suffix);
        }
        else if (target is IFieldSymbol field && NeedsUnsafeField(field))
        {
            reserved.Add("__XmlChoiceIdField_" + suffix);
        }
    }

    private static void EmitChoiceIdentifierUnsafeAccessors(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        int modelIndex,
        bool structural)
    {
        if (structural || IsCSharpUnion(module, model))
            return;
        var emitted = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var props = ReadableProperties(coreAssembly, model).Where(p => GetKind(coreAssembly, p) is not null).ToArray();
        for (int i = 0; i < props.Length; i++)
        {
            if (string.Equals(GetKind(coreAssembly, props[i]), "Element", StringComparison.Ordinal) &&
                TryAnalyzeChoice(coreAssembly, module, model, props[i], props[i].Type, out GeneratedChoicePlan? plan, out _) &&
                plan?.IdentifierTarget is { } target && emitted.Add(target))
            {
                EmitSingleChoiceTargetAccessor(b, modelIndex, "P", i, target);
            }
        }
        int? typeIgnoreCondition = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var fields = AllMappedFields(coreAssembly, model).OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            if (!IsExplicitlyIncludedField(coreAssembly, f) || GetFieldIgnoreCondition(coreAssembly, f, typeIgnoreCondition, out _) == 1)
                continue;
            if (TryAnalyzeChoice(coreAssembly, module, model, f, f.Type, out GeneratedChoicePlan? plan, out _) &&
                plan?.IdentifierTarget is { } target && emitted.Add(target))
            {
                EmitSingleChoiceTargetAccessor(b, modelIndex, "F", i, target);
            }
        }
    }

    private static void EmitSingleChoiceTargetAccessor(
        StringBuilder b,
        int modelIndex,
        string prefix,
        int memberIndex,
        ISymbol target)
    {
        string ownerType = target.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string refPrefix = target.ContainingType.IsValueType ? "ref " : "";
        if (target is IPropertySymbol prop)
        {
            string typeStr = prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (NeedsUnsafeChoiceTargetGet(prop))
            {
                b.Append("[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = ")
                    .Append(Literal("get_" + prop.Name))
                    .AppendLine(")]");
                b.Append("private static extern ").Append(typeStr).Append(" __XmlChoiceIdGet_").Append(modelIndex.ToString(CultureInfo.InvariantCulture))
                    .Append('_').Append(prefix).Append(memberIndex.ToString(CultureInfo.InvariantCulture))
                    .Append('(').Append(refPrefix).Append(ownerType).AppendLine(" target);");
            }
            if (NeedsUnsafeChoiceTargetSet(prop))
            {
                b.Append("[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = ")
                    .Append(Literal("set_" + prop.Name))
                    .AppendLine(")]");
                b.Append("private static extern void __XmlChoiceIdSet_").Append(modelIndex.ToString(CultureInfo.InvariantCulture))
                    .Append('_').Append(prefix).Append(memberIndex.ToString(CultureInfo.InvariantCulture))
                    .Append('(').Append(refPrefix).Append(ownerType).Append(" target, ").Append(typeStr).AppendLine(" value);");
            }
        }
        else if (target is IFieldSymbol field && NeedsUnsafeField(field))
        {
            string typeStr = field.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            b.Append("[global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = ")
                .Append(Literal(field.Name))
                .AppendLine(")]");
            b.Append("private static extern ref ").Append(typeStr).Append(" __XmlChoiceIdField_").Append(modelIndex.ToString(CultureInfo.InvariantCulture))
                .Append('_').Append(prefix).Append(memberIndex.ToString(CultureInfo.InvariantCulture))
                .Append('(').Append(refPrefix).Append(ownerType).AppendLine(" target);");
        }
    }

    private static void AppendChoiceMetadata(
        StringBuilder b,
        int modelIndex,
        string prefix,
        int memberIndex,
        GeneratedChoicePlan plan)
    {
        b.Append(".WithChoice(new global::CoreXml.Serialization.Metadata.XmlChoiceBranch[] { ");
        for (int i = 0; i < plan.Branches.Length; i++)
        {
            if (i > 0) b.Append(", ");
            var br = plan.Branches[i];
            b.Append("new global::CoreXml.Serialization.Metadata.XmlChoiceBranch(")
                .Append(Literal(br.Name)).Append(", typeof(")
                .Append(br.BranchType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .Append("), ").Append(Literal(br.NamespaceUri));
            if (br.IdentifierMemberFqn is not null)
                b.Append(", ").Append(br.IdentifierMemberFqn);
            b.Append(')');
        }
        b.Append(" }");

        if (plan.IdentifierTarget is { } target && plan.IdentifierEnumType is { } enumType && plan.IdentifierFactoryKind is { } factoryKind)
        {
            string enumFqn = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string ownerFqn = target.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string receiver = target.ContainingType.IsValueType
                ? StructReceiver(target.ContainingType, "o")
                : "((" + ownerFqn + ")o)";
            string unsafeArg = target.ContainingType.IsValueType
                ? "ref " + StructReceiver(target.ContainingType, "o")
                : receiver;
            string idCastType = plan.IdentifierType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
            string idxSuffix = modelIndex.ToString(CultureInfo.InvariantCulture) + "_" + prefix + memberIndex.ToString(CultureInfo.InvariantCulture);

            b.Append(", global::CoreXml.Serialization.Metadata.XmlChoiceIdentifierInfo.Create")
                .Append(factoryKind).Append('<').Append(enumFqn).Append(">(static o => ");

            if (target is IPropertySymbol prop)
            {
                if (NeedsUnsafeChoiceTargetGet(prop))
                    b.Append("__XmlChoiceIdGet_").Append(idxSuffix).Append('(').Append(unsafeArg).Append(')');
                else
                    b.Append(receiver).Append('.').Append(Escape(prop.Name));

                b.Append(", ");
                if (prop.SetMethod is null)
                {
                    b.Append("null");
                }
                else if (NeedsUnsafeChoiceTargetSet(prop))
                {
                    b.Append("static (o, v) => __XmlChoiceIdSet_").Append(idxSuffix).Append('(')
                        .Append(unsafeArg).Append(", (").Append(idCastType).Append(")v!)");
                }
                else
                {
                    b.Append("static (o, v) => ").Append(receiver).Append('.').Append(Escape(prop.Name))
                        .Append(" = (").Append(idCastType).Append(")v!");
                }
            }
            else if (target is IFieldSymbol field)
            {
                bool unsafeField = NeedsUnsafeField(field);
                if (unsafeField)
                    b.Append("__XmlChoiceIdField_").Append(idxSuffix).Append('(').Append(unsafeArg).Append(')');
                else
                    b.Append(receiver).Append('.').Append(Escape(field.Name));

                b.Append(", ");
                if (field.IsReadOnly)
                {
                    b.Append("null");
                }
                else if (unsafeField)
                {
                    b.Append("static (o, v) => __XmlChoiceIdField_").Append(idxSuffix).Append('(')
                        .Append(unsafeArg).Append(") = (").Append(idCastType).Append(")v!");
                }
                else
                {
                    b.Append("static (o, v) => ").Append(receiver).Append('.').Append(Escape(field.Name))
                        .Append(" = (").Append(idCastType).Append(")v!");
                }
            }
            b.Append(')');
        }
        b.Append(')');
    }
}
