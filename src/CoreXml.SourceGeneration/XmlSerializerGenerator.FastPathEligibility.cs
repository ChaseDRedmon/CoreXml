using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private const int MaxClosedGenericNestingDepth = 16;
    private const int MaxSmallBoundedEnumUtf8Bytes = 256;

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

        public FastReadConstructionPlan(
            FastReadConstructionKind kind,
            IMethodSymbol? constructor,
            IPropertySymbol[] initializers,
            bool usesUnsafeConstructor)
        {
            Kind = kind;
            Constructor = constructor;
            Initializers = initializers;
            UsesUnsafeConstructor = usesUnsafeConstructor;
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
            bool isXmlLanguage)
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
        string xmlName = ResolveGeneratedPropertyName(coreAssembly, model, property, contextPropertyNamingPolicy);
        string ns = GetNamespace(coreAssembly, property);
        int order = Find(coreAssembly, property, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0;
        int? effCond = GetEffectivePropertyIgnoreCondition(coreAssembly, model, property, isText, isRequired, typeIgnoreCondition);
        var writeMode = ComputeGenIgnoreWriteMode(isRequired, effCond);
        bool isUnwrapped = string.Equals(kind, "Element", StringComparison.Ordinal) && IsUnwrappedElement(coreAssembly, property);
        bool hasArrayItem = GetArrayItem(coreAssembly, property, out string? itemName, out string? itemNs);
        bool isXmlLang = string.Equals(kind, "Attribute", StringComparison.Ordinal) &&
            property.Type.SpecialType == SpecialType.System_String &&
            string.Equals(xmlName, "lang", StringComparison.Ordinal) &&
            string.Equals(ns, ReservedXmlNamespace, StringComparison.Ordinal);
        return new FastMember(
            property, property.Type, kind, xmlName, ns, order, effCond, writeMode,
            isRequired, isUnwrapped, hasArrayItem, itemName, itemNs, isXmlLang);
    }

    private static FastMember BuildFastFieldMember(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        IFieldSymbol field,
        int? typeIgnoreCondition,
        int contextPropertyNamingPolicy)
    {
        string xmlName = ResolveGeneratedFieldName(coreAssembly, model, field, isIncluded: false, contextPropertyNamingPolicy);
        string ns = FieldNamespace(coreAssembly, field);
        int? effCond = GetFieldIgnoreCondition(coreAssembly, field, typeIgnoreCondition, out _);
        var writeMode = ComputeGenIgnoreWriteMode(isRequired: false, effCond);
        bool hasArrayItem = GetFieldArrayItem(coreAssembly, field, out string? itemName, out string? itemNs);
        return new FastMember(
            field, field.Type, "Element", xmlName, ns, 0, effCond, writeMode,
            isRequired: false, isUnwrapped: false, hasArrayItem, itemName, itemNs, isXmlLanguage: false);
    }

    private static FastMember[] GetFastAttributeMembers(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var props = Properties(model);
        var list = new List<FastMember>();
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            if (string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
                list.Add(BuildFastPropertyMember(coreAssembly, module, model, p, "Attribute", typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy));
        }
        return list.Count <= 1 ? list.ToArray() : list.OrderBy(static m => m.Order).ToArray();
    }

    private static FastMember[] GetFastElementMembers(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool contextPreserveInitOnly,
        int contextPropertyNamingPolicy)
    {
        int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, model, out _);
        var props = Properties(model);
        var fields = MappedFields(coreAssembly, model);
        var list = new List<FastMember>(props.Length + fields.Length);
        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            if (string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                list.Add(BuildFastPropertyMember(coreAssembly, module, model, p, "Element", typeIgnore, contextPreserveInitOnly, contextPropertyNamingPolicy));
        }
        if (fields.Length > 0)
        {
            var sortedFields = fields.Length == 1 ? fields : fields.OrderBy(static f => f.Name, StringComparer.Ordinal).ToArray();
            for (int i = 0; i < sortedFields.Length; i++)
            {
                var f = sortedFields[i];
                if (GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1)
                    continue;
                list.Add(BuildFastFieldMember(coreAssembly, model, f, typeIgnore, contextPropertyNamingPolicy));
            }
        }
        return list.Count <= 1 ? list.ToArray() : list.OrderBy(static m => m.Order).ToArray();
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
        return IsReadSupportedScalar(coreAssembly, named) &&
            IsWriteSupportedScalar(coreAssembly, named, CanEmitExtendedWriteScalars(coreAssembly));
    }

    private static bool IsSupportedRootCollection(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        INamedTypeSymbol? contextType,
        out FastCollectionKind colKind,
        out ITypeSymbol itemType)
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
        if (IsReadSupportedScalar(coreAssembly, itemNamed) &&
            IsWriteSupportedScalar(coreAssembly, itemNamed, CanEmitExtendedWriteScalars(coreAssembly)))
            return true;
        if (itemNamed.TypeKind == TypeKind.Class &&
            itemNamed.SpecialType != SpecialType.System_Object &&
            !IsScalar(coreAssembly, itemNamed) &&
            !TryCollection(module, itemNamed, out _, out _) &&
            !TryAsyncEnumerable(module, itemNamed, out _) &&
            !IsOpenGeneric(itemNamed))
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
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        visited.Add(rootDef);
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
        foreach (var pr in Properties(model))
        {
            if (GetKind(coreAssembly, pr) is null)
                continue;
            if (IsEffectivelyRequired(coreAssembly, module, model, pr, contextPreserveInitOnly))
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
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        var scalarCtor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        if (scalarCtor is not null)
        {
            if (contextPreserveInitOnly)
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            if (scalarCtor.DeclaredAccessibility != Accessibility.Public || scalarCtor.IsVararg || IsObsolete(scalarCtor))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            if (scalarCtor.Parameters.Any(IsByRefParameter))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            if (NeedsUnsafeConstructorAccessor(model, scalarCtor, preserveInitOnly: false))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

            var initializers = Initializers(coreAssembly, model, scalarCtor, preserveInitOnly: false);
            for (int i = 0; i < initializers.Length; i++)
            {
                if (NeedsUnsafeInitializerSetter(initializers[i]) || IsShadowedByDerivedMember(model, initializers[i]))
                    return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
            }
            return new FastReadConstructionPlan(FastReadConstructionKind.ScalarCtorOrInitializer, scalarCtor, initializers, false);
        }

        if (model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null))
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        var zero = model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsObsolete(c));
        if (zero is null)
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        bool hasRequired = AllProperties(model).Any(p => p.IsRequired);
        bool hasInitOnly = Properties(model).Any(p => GetKind(coreAssembly, p) is not null && p.SetMethod?.IsInitOnly == true);

        if (!hasRequired && !hasInitOnly)
            return new FastReadConstructionPlan(FastReadConstructionKind.DirectParameterless, zero, [], false);

        if (!contextPreserveInitOnly)
            return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);

        bool useUnsafeCtor = NeedsUnsafeConstructorAccessor(model, zero, preserveInitOnly: true);
        // Verify every required property is a mapped readable property with a public setter (init or set).
        var mappedSet = new HashSet<IPropertySymbol>(
            Properties(model).Where(p => GetKind(coreAssembly, p) is not null),
            SymbolEqualityComparer.Default);
        foreach (var p in AllProperties(model))
        {
            if (p.IsRequired && (!mappedSet.Contains(p) || p.SetMethod is not { DeclaredAccessibility: Accessibility.Public }))
                return new FastReadConstructionPlan(FastReadConstructionKind.Unsupported, null, [], false);
        }
        return new FastReadConstructionPlan(FastReadConstructionKind.PreserveInitOnlyUnsafe, zero, [], useUnsafeCtor);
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
            members.ToArray());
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
        IEnumerable<ITypeSymbol>? rootEntries = null)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var result = new List<FastEnumPlan>();

        void TryAdd(ITypeSymbol type)
        {
            var t = UnwrapNullable(coreAssembly, type);
            if (TryClassifyFastCollection(coreAssembly, module, type, out _, out var itemType))
                t = UnwrapNullable(coreAssembly, itemType);

            if (t is INamedTypeSymbol named && named.TypeKind == TypeKind.Enum && seen.Add(named) &&
                TryAnalyzeFastEnum(coreAssembly, named, out var plan, contextType) && plan is not null)
            {
                result.Add(plan);
            }
        }

        foreach (var m in models)
        {
            foreach (var p in Properties(m))
            {
                if (GetKind(coreAssembly, p) is null)
                    continue;
                TryAdd(p.Type);
            }
            int? typeIgnore = GetTypeIgnoreCondition(coreAssembly, m, out _);
            foreach (var f in MappedFields(coreAssembly, m))
            {
                if (GetFieldIgnoreCondition(coreAssembly, f, typeIgnore, out _) == 1)
                    continue;
                TryAdd(f.Type);
            }
        }
        if (rootEntries is not null)
        {
            foreach (var root in rootEntries)
                TryAdd(root);
        }
        return result;
    }

    private static void EmitFastWriteEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums, bool supportsUtf8Literals)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);

            if (plan.HasOversizedUlongMember)
            {
                b.Append("private static void __WriteEnumUtf8_").Append(simple)
                    .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full)
                    .AppendLine(" __v) => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                continue;
            }

            if (!plan.IsFlags)
            {
                EmitOrdinaryFastWriteEnumHelper(b, plan, full, simple, underlyingKw, "__WriteEnumUtf8_", isAttribute: false, supportsUtf8Literals);
                if (plan.HasAttrSpecificEscapes)
                    EmitOrdinaryFastWriteEnumHelper(b, plan, full, simple, underlyingKw, "__WriteEnumAttrUtf8_", isAttribute: true, supportsUtf8Literals);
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
                b.Append("private static readonly long[] __EnumFlagVals_").Append(simple).Append(" = new long[] { ");
                for (int m = 0; m < nonZero.Count; m++)
                {
                    if (m > 0) b.Append(", ");
                    b.Append(FormatInt64Literal(nonZero[m].RawValue));
                }
                b.AppendLine(" };");

                EmitFlagsUtf8BlobTable(b, simple, "Text", nonZero, isAttribute: false, supportsUtf8Literals);
                if (plan.HasAttrSpecificEscapes)
                    EmitFlagsUtf8BlobTable(b, simple, "Attr", nonZero, isAttribute: true, supportsUtf8Literals);
            }

            EmitFlagsFastWriteEnumHelper(b, plan, full, simple, underlyingKw, "__WriteEnumUtf8_", "Text", nonZero.Count, isAttribute: false, supportsUtf8Literals);
            if (plan.HasAttrSpecificEscapes)
                EmitFlagsFastWriteEnumHelper(b, plan, full, simple, underlyingKw, "__WriteEnumAttrUtf8_", "Attr", nonZero.Count, isAttribute: true, supportsUtf8Literals);
        }
    }

    private static void EmitOrdinaryFastWriteEnumHelper(
        StringBuilder b,
        FastEnumPlan plan,
        string full,
        string simple,
        string underlyingKw,
        string methodPrefix,
        bool isAttribute,
        bool supportsUtf8Literals)
    {
        b.Append("private static void ").Append(methodPrefix).Append(simple)
            .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full).AppendLine(" __v) {");
        if (plan.Members.Length > 0)
        {
            b.AppendLine("switch (__v) {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                if (!mem.IsPrimaryValue)
                    continue;
                string escaped = isAttribute ? mem.AttrEscapedWireName : mem.TextEscapedWireName;
                b.Append("case ").Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)).Append(": ");
                if (escaped.Length > 0)
                    b.Append("sb.Write(").Append(EnumUtf8BytesExpr(escaped, supportsUtf8Literals)).Append("); ");
                b.AppendLine("return;");
            }
            b.AppendLine("}");
        }
        if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
            b.AppendLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
        b.Append("throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
            .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
            .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
        b.AppendLine("}");
    }

    private static void EmitFlagsUtf8BlobTable(
        StringBuilder b,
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
            b.Append("private static global::System.ReadOnlySpan<byte> __EnumFlag").Append(kindTag).Append("Blob_").Append(simple)
                .Append(" => ").Append(EnumUtf8BytesExpr(concat.ToString(), supportsUtf8Literals: true)).AppendLine(";");
        }
        else
        {
            byte[] raw = Encoding.UTF8.GetBytes(concat.ToString());
            b.Append("private static readonly byte[] __EnumFlag").Append(kindTag).Append("Blob_").Append(simple)
                .Append(" = ");
            if (raw.Length == 0)
                b.AppendLine("global::System.Array.Empty<byte>();");
            else
                b.Append("new byte[] { ").AppendJoin(", ", raw).AppendLine(" };");
        }

        b.Append("private static readonly int[] __EnumFlag").Append(kindTag).Append("Off_").Append(simple)
            .Append(" = new int[] { ");
        for (int m = 0; m < offsets.Length; m++)
        {
            if (m > 0) b.Append(", ");
            b.Append(offsets[m].ToString(CultureInfo.InvariantCulture));
        }
        b.AppendLine(" };");
    }

    private static void EmitFlagsFastWriteEnumHelper(
        StringBuilder b,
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
        b.Append("private static void ").Append(methodPrefix).Append(simple)
            .Append("(ref global::CoreXml.Internal.FastUtf8Buffer sb, ").Append(full).AppendLine(" __v) {");
        if (plan.Members.Length > 0)
        {
            b.AppendLine("switch (__v) {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                if (!mem.IsPrimaryValue)
                    continue;
                string escaped = isAttribute ? mem.AttrEscapedWireName : mem.TextEscapedWireName;
                b.Append("case ").Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue)).Append(": ");
                if (escaped.Length > 0)
                    b.Append("sb.Write(").Append(EnumUtf8BytesExpr(escaped, supportsUtf8Literals)).Append("); ");
                b.AppendLine("return;");
            }
            b.AppendLine("}");
        }
        if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
            b.AppendLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
        b.Append("long __bits = ");
        if (plan.UnderlyingSpecialType == SpecialType.System_Int64)
            b.AppendLine("(long)__v;");
        else
            b.Append("(long)(").Append(underlyingKw).AppendLine(")__v;");
        b.AppendLine("if (__bits == 0L) return;");
        if (nonZeroCount == 0)
        {
            b.Append("throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
            b.AppendLine("}");
            return;
        }
        b.Append("long[] __vals = __EnumFlagVals_").Append(simple).AppendLine(";");
        b.AppendLine("long __covered = 0L;");
        b.AppendLine("for (int __i = 0; __i < __vals.Length; __i++) { long __bit = __vals[__i]; if ((__bits & __bit) == __bit) __covered |= __bit; }");
        b.Append("if (__covered != __bits) throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
            .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
            .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
        b.Append("global::System.ReadOnlySpan<byte> __blob = __EnumFlag").Append(kindTag).Append("Blob_").Append(simple).AppendLine(";");
        b.Append("int[] __off = __EnumFlag").Append(kindTag).Append("Off_").Append(simple).AppendLine(";");
        b.AppendLine("bool __any = false;");
        b.AppendLine("for (int __i = 0; __i < __vals.Length; __i++) {");
        b.AppendLine("long __bit = __vals[__i];");
        b.AppendLine("if ((__bits & __bit) == __bit) {");
        b.AppendLine("if (__any) sb.WriteByte((byte)' ');");
        b.AppendLine("__any = true;");
        b.AppendLine("sb.Write(__blob.Slice(__off[__i], __off[__i + 1] - __off[__i]));");
        b.AppendLine("}");
        b.AppendLine("}");
        b.AppendLine("}");
    }

    private static void EmitCoreWriteEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);

            if (plan.HasOversizedUlongMember)
            {
                b.Append("private static string __FormatEnum_").Append(simple).Append('(').Append(full)
                    .AppendLine(" __v) => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                continue;
            }

            if (!plan.IsFlags)
            {
                if (plan.Members.Length == 0)
                {
                    b.Append("private static string __FormatEnum_").Append(simple).Append('(').Append(full).AppendLine(" __v) {");
                    if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                        b.AppendLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                    b.Append("throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                        .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                        .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
                    b.AppendLine("}");
                    continue;
                }
                b.Append("private static string __FormatEnum_").Append(simple).Append('(').Append(full).AppendLine(" __v) => __v switch {");
                for (int m = 0; m < plan.Members.Length; m++)
                {
                    var mem = plan.Members[m];
                    if (!mem.IsPrimaryValue)
                        continue;
                    b.Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                        .Append(" => ").Append(Literal(mem.WireName)).AppendLine(",");
                }
                if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                    b.AppendLine("_ when (ulong)__v > (ulong)long.MaxValue => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\"),");
                b.Append("_ => throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                    .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                    .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\")");
                b.AppendLine("};");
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
                b.Append("private static readonly string[] __EnumFlagNames_").Append(simple).Append(" = new string[] { ");
                for (int m = 0; m < nonZero.Count; m++)
                {
                    if (m > 0) b.Append(", ");
                    b.Append(Literal(nonZero[m].WireName));
                }
                b.AppendLine(" };");
            }

            b.Append("private static string __FormatEnum_").Append(simple).Append('(').Append(full).AppendLine(" __v) {");
            if (plan.Members.Length > 0)
            {
                b.AppendLine("switch (__v) {");
                for (int m = 0; m < plan.Members.Length; m++)
                {
                    var mem = plan.Members[m];
                    if (!mem.IsPrimaryValue)
                        continue;
                    b.Append("case ").Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                        .Append(": return ").Append(Literal(mem.WireName)).AppendLine(";");
                }
                b.AppendLine("}");
            }
            if (plan.UnderlyingSpecialType == SpecialType.System_UInt64)
                b.AppendLine("if ((ulong)__v > (ulong)long.MaxValue) throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
            b.Append("long __bits = ");
            if (plan.UnderlyingSpecialType == SpecialType.System_Int64)
                b.AppendLine("(long)__v;");
            else
                b.Append("(long)(").Append(underlyingKw).AppendLine(")__v;");
            b.AppendLine("if (__bits == 0L) return string.Empty;");
            if (nonZero.Count == 0)
            {
                b.Append("throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                    .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                    .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
                b.AppendLine("}");
                continue;
            }
            b.Append("long[] __vals = __EnumFlagVals_").Append(simple).AppendLine(";");
            b.AppendLine("long __covered = 0L;");
            b.AppendLine("for (int __i = 0; __i < __vals.Length; __i++) { long __bit = __vals[__i]; if ((__bits & __bit) == __bit) __covered |= __bit; }");
            b.Append("if (__covered != __bits) throw new global::System.InvalidOperationException(\"Instance validation error: '\" + ((")
                .Append(underlyingKw).Append(")__v).ToString(global::System.Globalization.CultureInfo.InvariantCulture) + \"' is not a valid value for ")
                .Append(EscapeForDoubleQuotedString(plan.WriteDisplay)).AppendLine(".\");");
            b.Append("string[] __names = __EnumFlagNames_").Append(simple).AppendLine(";");
            b.AppendLine("var __sb = new global::System.Text.StringBuilder();");
            b.AppendLine("bool __any = false;");
            b.AppendLine("for (int __i = 0; __i < __vals.Length; __i++) {");
            b.AppendLine("long __bit = __vals[__i];");
            b.AppendLine("if ((__bits & __bit) == __bit) {");
            b.AppendLine("if (__any) __sb.Append(' ');");
            b.AppendLine("__any = true;");
            b.AppendLine("__sb.Append(__names[__i]);");
            b.AppendLine("}");
            b.AppendLine("}");
            b.AppendLine("return __sb.ToString();");
            b.AppendLine("}");
        }
    }

    private static void EmitFastReadEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums, bool supportsUtf8Literals)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            string underlyingKw = FormatEnumUnderlyingKeyword(plan.UnderlyingSpecialType);

            b.Append("private static bool __TryParseEnum_").Append(simple)
                .Append("(string __s, out ").Append(full).AppendLine(" __v) {");
            if (plan.HasOversizedUlongMember)
            {
                b.AppendLine("__v = default; return false;");
                b.AppendLine("}");
                continue;
            }
            if (!plan.IsFlags)
            {
                if (plan.Members.Length == 0)
                {
                    b.AppendLine("__v = default; return false;");
                    b.AppendLine("}");
                    continue;
                }
                b.AppendLine("switch (__s) {");
                for (int m = 0; m < plan.Members.Length; m++)
                {
                    var mem = plan.Members[m];
                    b.Append("case ").Append(Literal(mem.WireName)).Append(": __v = ")
                        .Append(FormatEnumCaseConstant(plan.EnumType, plan.UnderlyingSpecialType, mem.RawValue))
                        .AppendLine("; return true;");
                }
                b.AppendLine("default: __v = default; return false;");
                b.AppendLine("}");
                b.AppendLine("}");
                continue;
            }

            b.AppendLine("global::System.ReadOnlySpan<char> __input = global::System.MemoryExtensions.TrimStart(global::System.MemoryExtensions.AsSpan(__s));");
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
                b.AppendLine("if (!__input.IsEmpty) { __v = default; return false; }");
                b.AppendLine("__v = default; return true;");
                b.AppendLine("}");
                continue;
            }
            b.AppendLine("long __bits = 0L;");
            b.AppendLine("while (!__input.IsEmpty) {");
            b.AppendLine("int __end = global::System.MemoryExtensions.IndexOfAnyExceptInRange(__input, '!', '~');");
            b.AppendLine("if (__end < 0) __end = __input.Length;");
            b.AppendLine("else { while (__end < __input.Length && !char.IsWhiteSpace(__input[__end])) __end++; }");
            b.AppendLine("global::System.ReadOnlySpan<char> __tok = __input.Slice(0, __end);");
            b.AppendLine(supportsUtf8Literals ? "switch (__tok) {" : "switch (__tok.ToString()) {");
            for (int m = 0; m < plan.Members.Length; m++)
            {
                var mem = plan.Members[m];
                if (mem.WireName.Length == 0)
                    continue;
                b.Append("case ").Append(Literal(mem.WireName)).Append(": __bits |= ")
                    .Append(FormatInt64Literal(mem.RawValue)).AppendLine("; break;");
            }
            b.AppendLine("default: __v = default; return false;");
            b.AppendLine("}");
            b.AppendLine("__input = global::System.MemoryExtensions.TrimStart(__input.Slice(__end));");
            b.AppendLine("}");
            b.Append("__v = (").Append(full).Append(")unchecked((").Append(underlyingKw).AppendLine(")__bits);");
            b.AppendLine("return true;");
            b.AppendLine("}");
        }
    }

    private static void EmitCoreReadEnumHelpers(StringBuilder b, IReadOnlyList<FastEnumPlan> enums)
    {
        for (int i = 0; i < enums.Count; i++)
        {
            var plan = enums[i];
            string full = plan.EnumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string simple = FastMethodName(plan.EnumType);
            if (plan.HasOversizedUlongMember)
            {
                b.Append("private static ").Append(full).Append(" __ParseEnum_").Append(simple)
                    .AppendLine("(string __s) => throw new global::System.OverflowException(\"Value was either too large or too small for an Int64.\");");
                continue;
            }
            string errorTypeDisplay = plan.IsFlags ? "global::" + plan.WriteDisplay : plan.ShortName;
            b.Append("private static ").Append(full).Append(" __ParseEnum_").Append(simple)
                .Append("(string __s) => __TryParseEnum_").Append(simple)
                .Append("(__s, out var __v) ? __v : throw new global::System.InvalidOperationException(\"Instance validation error: XML value is not a valid value for ")
                .Append(EscapeForDoubleQuotedString(errorTypeDisplay))
                .AppendLine(".\", new global::CoreXml.XmlProcessingException(\"Invalid XML enumeration value.\"));");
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
}
