using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

/// <summary>
/// Weakly-cached, compilation-scoped pure symbol facts for <see cref="INamedTypeSymbol"/> models.
/// Automatically reclaimed when Roslyn collects the owning <see cref="Compilation"/>.
/// </summary>
internal sealed class ModelSymbolCache
{
    private static readonly ConditionalWeakTable<INamedTypeSymbol, ModelSymbolCache> s_byType = new();

    private readonly INamedTypeSymbol _type;
    private readonly Lazy<IPropertySymbol[]> _allProperties;
    private readonly Lazy<IPropertySymbol[]> _publicReadableProperties;
    private readonly Lazy<string> _fullyQualifiedName;
    private readonly Lazy<string> _fastMethodName;
    private readonly Lazy<string> _safeHint;
    private readonly ConditionalWeakTable<IAssemblySymbol, ModelCoreFacts> _coreFacts = new();

    private ModelSymbolCache(INamedTypeSymbol type)
    {
        _type = type;
        _allProperties = new Lazy<IPropertySymbol[]>(ComputeAllProperties, LazyThreadSafetyMode.ExecutionAndPublication);
        _publicReadableProperties = new Lazy<IPropertySymbol[]>(ComputePublicReadableProperties, LazyThreadSafetyMode.ExecutionAndPublication);
        _fullyQualifiedName = new Lazy<string>(() => _type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), LazyThreadSafetyMode.ExecutionAndPublication);
        _fastMethodName = new Lazy<string>(ComputeFastMethodName, LazyThreadSafetyMode.ExecutionAndPublication);
        _safeHint = new Lazy<string>(ComputeSafeHint, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public static ModelSymbolCache Get(INamedTypeSymbol type) =>
        s_byType.GetValue(type, static t => new ModelSymbolCache(t));

    public IPropertySymbol[] AllProperties => _allProperties.Value;

    public IPropertySymbol[] Properties => _publicReadableProperties.Value;

    public string FullyQualifiedName => _fullyQualifiedName.Value;

    public string FastMethodName => _fastMethodName.Value;

    public string SafeHint => _safeHint.Value;

    public ModelCoreFacts GetCoreFacts(IAssemblySymbol coreAssembly) =>
        _coreFacts.GetValue(coreAssembly, core => ModelCoreFacts.Build(_type, this, core));

    private IPropertySymbol[] ComputeAllProperties()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<IPropertySymbol>();
        for (var t = _type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers())
            {
                if (member is IPropertySymbol p && seen.Add(p.Name))
                    list.Add(p);
            }
        }
        return list.ToArray();
    }

    private IPropertySymbol[] ComputePublicReadableProperties()
    {
        var all = AllProperties;
        var list = new List<IPropertySymbol>(all.Length);
        for (int i = 0; i < all.Length; i++)
        {
            var p = all[i];
            if (!p.IsStatic && !p.IsIndexer &&
                p.GetMethod is { DeclaredAccessibility: Accessibility.Public })
            {
                list.Add(p);
            }
        }
        return list.ToArray();
    }

    private string ComputeFastMethodName()
    {
        string fqn = FullyQualifiedName;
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

    private string ComputeSafeHint()
    {
        const string suffix = ".XmlSerializer.g.cs";
        string display = _type.ToDisplayString();

        // The SDK can write this hint as one filename. Preserve the original
        // uppercase hex encoding whenever it fits in a 255-byte component.
        if (display.Length <= (255 - suffix.Length) / 4)
        {
            HintByteBuffer128 bytesBuf = default;
            Span<byte> bytes = bytesBuf.AsSpan(display.Length * 2);
            Encoding.BigEndianUnicode.GetBytes(display.AsSpan(), bytes);
            return Convert.ToHexString(bytes) + suffix;
        }

        // H is outside the hex alphabet. Hash the complete ordinal identity,
        // including case and separators, independent of host byte order.
        var digest = SHA256.HashData(Encoding.BigEndianUnicode.GetBytes(display));
        return "H" + Convert.ToHexString(digest) + suffix;
    }

    private ref struct HintByteBuffer128
    {
        [InlineArray(128)]
        private struct Storage
        {
            private byte _element0;
        }

        private Storage _storage;

#pragma warning disable MA0102
        [UnscopedRef]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<byte> AsSpan(int length) => ((Span<byte>)_storage).Slice(0, length);
#pragma warning restore MA0102
    }
}

/// <summary>
/// Single-pass core-attribute and member summary for a model <see cref="INamedTypeSymbol"/>.
/// </summary>
internal sealed class ModelCoreFacts
{
    public string RootName { get; }
    public string RootNamespace { get; }
    public AttributeData? UnmappedAttribute { get; }
    public bool HasXmlInclude { get; }
    public bool HasXmlOnCallback { get; }
    public IFieldSymbol[] MappedFields { get; }
    public IFieldSymbol[] IncludedFields { get; }
    public IPropertySymbol[] ReadableProperties { get; }
    public ISymbol[] ExtensionDataMembers { get; }
    public ISymbol[] NamespaceDeclarationsMembers { get; }
    public ISymbol[] MixedContentMembers { get; }
    public IPropertySymbol[] WildcardMembers { get; }
    public bool HasIncludedMembers { get; }
    public IPropertySymbol? TextMember { get; }
    public bool HasAttributeProperties { get; }
    public bool HasStringAttribute { get; }
    public bool HasChoiceProperties { get; }

    private ModelCoreFacts(
        string rootName,
        string rootNamespace,
        AttributeData? unmappedAttribute,
        bool hasXmlInclude,
        bool hasXmlOnCallback,
        IFieldSymbol[] mappedFields,
        IFieldSymbol[] includedFields,
        IPropertySymbol[] readableProperties,
        ISymbol[] extensionDataMembers,
        ISymbol[] namespaceDeclarationsMembers,
        ISymbol[] mixedContentMembers,
        IPropertySymbol[] wildcardMembers,
        bool hasIncludedMembers,
        IPropertySymbol? textMember,
        bool hasAttributeProperties,
        bool hasStringAttribute,
        bool hasChoiceProperties)
    {
        RootName = rootName;
        RootNamespace = rootNamespace;
        UnmappedAttribute = unmappedAttribute;
        HasXmlInclude = hasXmlInclude;
        HasXmlOnCallback = hasXmlOnCallback;
        MappedFields = mappedFields;
        IncludedFields = includedFields;
        ReadableProperties = readableProperties;
        ExtensionDataMembers = extensionDataMembers;
        NamespaceDeclarationsMembers = namespaceDeclarationsMembers;
        MixedContentMembers = mixedContentMembers;
        WildcardMembers = wildcardMembers;
        HasIncludedMembers = hasIncludedMembers;
        TextMember = textMember;
        HasAttributeProperties = hasAttributeProperties;
        HasStringAttribute = hasStringAttribute;
        HasChoiceProperties = hasChoiceProperties;
    }

    public static ModelCoreFacts Build(INamedTypeSymbol model, ModelSymbolCache modelCache, IAssemblySymbol coreAssembly)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        var rootContract = core.GetType("CoreXml.Serialization.XmlRootAttribute");
        var includeContract = core.GetType("CoreXml.Serialization.XmlIncludeAttribute");
        var unmappedContract = core.GetType("CoreXml.Serialization.XmlUnmappedMemberHandlingAttribute");
        var elementContract = core.GetType("CoreXml.Serialization.XmlElementAttribute");
        var includeMemberContract = core.GetType("CoreXml.Serialization.XmlIncludeMemberAttribute");
        var extensionDataContract = core.GetType("CoreXml.Serialization.XmlExtensionDataAttribute");
        var nsDeclContract = core.GetType("CoreXml.Serialization.XmlNamespaceDeclarationsAttribute");

        AttributeData? rootAttr = null;
        AttributeData? includeAttr = null;
        AttributeData? unmappedAttr = null;

        bool firstType = true;
        for (INamedTypeSymbol? current = model; current is not null; current = current.BaseType)
        {
            var attrs = current.GetAttributes();
            for (int i = 0; i < attrs.Length; i++)
            {
                var attr = attrs[i];
                var attrClass = attr.AttributeClass;
                if (attrClass is null) continue;
                if (rootAttr is null && rootContract is not null && SymbolEqualityComparer.Default.Equals(attrClass, rootContract))
                    rootAttr = attr;
                if (includeAttr is null && includeContract is not null && SymbolEqualityComparer.Default.Equals(attrClass, includeContract))
                    includeAttr = attr;
                if (firstType && unmappedAttr is null && unmappedContract is not null && SymbolEqualityComparer.Default.Equals(attrClass, unmappedContract))
                    unmappedAttr = attr;
            }
            firstType = false;
            if (rootAttr is not null && includeAttr is not null)
                break;
        }

        string rootName = rootAttr is { ConstructorArguments.Length: > 0 } && rootAttr.ConstructorArguments[0].Value is string rn
            ? rn
            : model.Name;
        string rootNs = "";
        if (rootAttr is not null)
        {
            foreach (var arg in rootAttr.NamedArguments)
            {
                if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal))
                {
                    rootNs = arg.Value.Value as string ?? "";
                    break;
                }
            }
        }

        bool hasXmlOnCallback = false;
        var onSerializing = core.GetType("CoreXml.Serialization.IXmlOnSerializing");
        var onSerialized = core.GetType("CoreXml.Serialization.IXmlOnSerialized");
        var onDeserializing = core.GetType("CoreXml.Serialization.IXmlOnDeserializing");
        var onDeserialized = core.GetType("CoreXml.Serialization.IXmlOnDeserialized");
        foreach (var iface in model.AllInterfaces)
        {
            if ((onSerializing is not null && SymbolEqualityComparer.Default.Equals(iface, onSerializing)) ||
                (onSerialized is not null && SymbolEqualityComparer.Default.Equals(iface, onSerialized)) ||
                (onDeserializing is not null && SymbolEqualityComparer.Default.Equals(iface, onDeserializing)) ||
                (onDeserialized is not null && SymbolEqualityComparer.Default.Equals(iface, onDeserialized)))
            {
                hasXmlOnCallback = true;
                break;
            }
        }

        var mappedFieldsList = new List<IFieldSymbol>();
        var includedFieldsList = new List<IFieldSymbol>();
        var extensionDataList = new List<ISymbol>();
        var nsDeclList = new List<ISymbol>();
        var mixedContentList = new List<ISymbol>();
        var textContract = core.GetType("CoreXml.Serialization.XmlTextAttribute");
        var anyElementContract = core.GetType("CoreXml.Serialization.XmlAnyElementAttribute");
        var ignoreContract = core.GetType("CoreXml.Serialization.XmlIgnoreAttribute");
        if (elementContract is not null || includeMemberContract is not null || extensionDataContract is not null || nsDeclContract is not null || textContract is not null)
        {
            for (var t = model; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers())
                {
                    if (member is IFieldSymbol f)
                    {
                        bool hasExtData = false;
                        bool hasNsDecl = false;
                        bool hasIncludeMember = false;
                        bool hasElement = false;
                        var fAttrs = f.GetAttributes();
                        for (int i = 0; i < fAttrs.Length; i++)
                        {
                            var ac = fAttrs[i].AttributeClass;
                            if (extensionDataContract is not null && SymbolEqualityComparer.Default.Equals(ac, extensionDataContract))
                                hasExtData = true;
                            else if ((nsDeclContract is not null && SymbolEqualityComparer.Default.Equals(ac, nsDeclContract)) ||
                                     IsBclNamespaceDeclarationsAttr(ac))
                                hasNsDecl = true;
                            else if (includeMemberContract is not null && SymbolEqualityComparer.Default.Equals(ac, includeMemberContract))
                                hasIncludeMember = true;
                            else if (elementContract is not null && SymbolEqualityComparer.Default.Equals(ac, elementContract))
                                hasElement = true;
                        }
                        if (hasExtData)
                            extensionDataList.Add(f);
                        if (hasNsDecl)
                            nsDeclList.Add(f);
                        bool isMixedField = !f.IsStatic && !f.IsConst && (f.DeclaredAccessibility == Accessibility.Public || hasIncludeMember) &&
                            !IsAlwaysIgnored(f, ignoreContract) &&
                            IsMixedContentMemberSymbol(f, f.Type, textContract, elementContract, anyElementContract);
                        if (isMixedField)
                            mixedContentList.Add(f);
                        if (!hasExtData && !hasNsDecl && !isMixedField)
                        {
                            if (hasIncludeMember)
                                includedFieldsList.Add(f);
                            else if (hasElement)
                                mappedFieldsList.Add(f);
                        }
                    }
                }
            }
        }

        var publicProps = modelCache.Properties;
        var allProps = modelCache.AllProperties;
        var readableList = new List<IPropertySymbol>(allProps.Length);
        var seenPropSymbols = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var seenOverrides = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        bool hasIncludedMembers = includedFieldsList.Count > 0;
        var extensionDataPropSet = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var choiceIdContract = core.GetType("CoreXml.Serialization.XmlChoiceIdentifierAttribute");
        HashSet<string>? choiceIdentifierTargetNames = null;
        bool hasChoiceProperties = false;
        for (int i = 0; i < allProps.Length; i++)
        {
            var p = allProps[i];
            if (TryExtractChoiceIdentifierName(p, choiceIdContract, out string? targetName) &&
                !string.Equals(targetName, p.Name, StringComparison.Ordinal))
            {
                (choiceIdentifierTargetNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(targetName!);
                hasChoiceProperties = true;
            }
            if (!hasChoiceProperties && MemberHasChoiceElements(p, elementContract))
                hasChoiceProperties = true;
        }
        for (int i = 0; i < includedFieldsList.Count; i++)
        {
            var f = includedFieldsList[i];
            if (TryExtractChoiceIdentifierName(f, choiceIdContract, out string? targetName) &&
                !string.Equals(targetName, f.Name, StringComparison.Ordinal))
            {
                (choiceIdentifierTargetNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(targetName!);
                hasChoiceProperties = true;
            }
            if (!hasChoiceProperties && MemberHasChoiceElements(f, elementContract))
                hasChoiceProperties = true;
        }
        if (choiceIdentifierTargetNames is not null)
        {
            for (int i = 0; i < allProps.Length; i++)
            {
                if (choiceIdentifierTargetNames.Contains(allProps[i].Name))
                    extensionDataPropSet.Add(allProps[i]);
            }
            includedFieldsList.RemoveAll(f => choiceIdentifierTargetNames.Contains(f.Name));
            mappedFieldsList.RemoveAll(f => choiceIdentifierTargetNames.Contains(f.Name));
        }
        var anyElement = core.GetType("CoreXml.Serialization.XmlAnyElementAttribute");
        var anyAttribute = core.GetType("CoreXml.Serialization.XmlAnyAttributeAttribute");
        List<IPropertySymbol>? wildcardMembers = null;
        foreach (var property in allProps)
        {
            if (!property.IsStatic && !property.IsIndexer && !IsAlwaysIgnored(property, ignoreContract) &&
                (property.DeclaredAccessibility == Accessibility.Public || (includeMemberContract is not null && HasDirectAttr(property, includeMemberContract))) &&
                IsMixedContentMemberSymbol(property, property.Type, textContract, elementContract, anyElement))
            {
                mixedContentList.Add(property);
                extensionDataPropSet.Add(property);
                continue;
            }
            if ((anyElement is not null && HasDirectAttr(property, anyElement)) ||
                (anyAttribute is not null && HasDirectAttr(property, anyAttribute)))
            {
                (wildcardMembers ??= []).Add(property);
                extensionDataPropSet.Add(property);
            }
        }
        if (extensionDataContract is not null)
        {
            for (int i = 0; i < allProps.Length; i++)
            {
                var p = allProps[i];
                if (HasDirectAttr(p, extensionDataContract))
                {
                    extensionDataList.Add(p);
                    extensionDataPropSet.Add(p);
                }
            }
        }
        for (int i = 0; i < allProps.Length; i++)
        {
            var p = allProps[i];
            if ((nsDeclContract is not null && HasDirectAttr(p, nsDeclContract)) || HasBclNamespaceDeclarationsAttr(p))
            {
                nsDeclList.Add(p);
                extensionDataPropSet.Add(p);
            }
        }
        // Pass 1: match Reflection's BindingFlags.Public pass (any property with a public getter or public setter).
        for (int i = 0; i < allProps.Length; i++)
        {
            var p = allProps[i];
            if (p.IsStatic || p.IsIndexer || p.GetMethod is null || extensionDataPropSet.Contains(p))
                continue;
            bool hasPublicGet = p.GetMethod.DeclaredAccessibility == Accessibility.Public;
            bool hasPublicSet = p.SetMethod is { DeclaredAccessibility: Accessibility.Public };
            if (!hasPublicGet && !hasPublicSet)
                continue;
            bool isIncluded = includeMemberContract is not null && HasIncludeMemberAttr(p, includeMemberContract);
            if (!hasPublicGet && !isIncluded)
                continue;
            readableList.Add(p);
            seenPropSymbols.Add(p);
            for (var ov = p.OverriddenProperty; ov is not null; ov = ov.OverriddenProperty)
                seenOverrides.Add(ov);
            if (isIncluded)
                hasIncludedMembers = true;
        }
        // Pass 2: match Reflection's non-public declared-only pass (neither accessor public, opted in via [XmlIncludeMember]).
        if (includeMemberContract is not null)
        {
            for (var t = model; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers())
                {
                    if (member is not IPropertySymbol p || p.IsStatic || p.IsIndexer || p.GetMethod is null || extensionDataPropSet.Contains(p))
                        continue;
                    if (seenPropSymbols.Contains(p) || seenOverrides.Contains(p))
                        continue;
                    if (!HasIncludeMemberAttr(p, includeMemberContract))
                        continue;
                    readableList.Add(p);
                    seenPropSymbols.Add(p);
                    for (var ov = p.OverriddenProperty; ov is not null; ov = ov.OverriddenProperty)
                        seenOverrides.Add(ov);
                    hasIncludedMembers = true;
                }
            }
        }
        IPropertySymbol[] readableProps = readableList.Count == publicProps.Length && !hasIncludedMembers && extensionDataPropSet.Count == 0 ? publicProps : readableList.ToArray();

        IPropertySymbol? textMember = null;
        bool hasAttrProps = false;
        bool hasStringAttr = false;
        for (int i = 0; i < readableProps.Length; i++)
        {
            var p = readableProps[i];
            var pf = PropertyFactsCache.Get(p, coreAssembly);
            if (textMember is null && string.Equals(pf.Kind, "Text", StringComparison.Ordinal))
                textMember = p;
            if (string.Equals(pf.Kind, "Attribute", StringComparison.Ordinal))
            {
                hasAttrProps = true;
                var unwrapped = p.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n
                    ? n.TypeArguments[0]
                    : p.Type;
                if (unwrapped is INamedTypeSymbol { SpecialType: SpecialType.System_String })
                    hasStringAttr = true;
            }
        }

        return new ModelCoreFacts(
            rootName,
            rootNs,
            unmappedAttr,
            includeAttr is not null,
            hasXmlOnCallback,
            mappedFieldsList.Count == 0 ? [] : mappedFieldsList.ToArray(),
            includedFieldsList.Count == 0 ? [] : includedFieldsList.ToArray(),
            readableProps,
            extensionDataList.Count == 0 ? [] : extensionDataList.ToArray(),
            nsDeclList.Count == 0 ? [] : nsDeclList.ToArray(),
            mixedContentList.Count == 0 ? [] : mixedContentList.ToArray(),
            wildcardMembers?.ToArray() ?? [],
            hasIncludedMembers,
            textMember,
            hasAttrProps,
            hasStringAttr,
            hasChoiceProperties);

        static bool TryExtractChoiceIdentifierName(ISymbol member, INamedTypeSymbol? choiceIdType, out string? targetName)
        {
            targetName = null;
            foreach (var a in member.GetAttributes())
            {
                var ac = a.AttributeClass;
                if (ac is null) continue;
                if ((choiceIdType is not null && SymbolEqualityComparer.Default.Equals(ac, choiceIdType)) ||
                    IsBclXmlAttrCore(ac, "XmlChoiceIdentifierAttribute"))
                {
                    if (a.ConstructorArguments.Length == 1 && a.ConstructorArguments[0].Value is string s && !string.IsNullOrWhiteSpace(s))
                    {
                        targetName = s;
                        return true;
                    }
                    foreach (var na in a.NamedArguments)
                    {
                        if (string.Equals(na.Key, "MemberName", StringComparison.Ordinal) && na.Value.Value is string ns && !string.IsNullOrWhiteSpace(ns))
                        {
                            targetName = ns;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        static bool MemberHasChoiceElements(ISymbol member, INamedTypeSymbol? elemType)
        {
            int stxCount = 0;
            bool stxHasType = false;
            int bclCount = 0;
            bool bclHasType = false;
            foreach (var a in member.GetAttributes())
            {
                var ac = a.AttributeClass;
                if (ac is null) continue;
                if (elemType is not null && SymbolEqualityComparer.Default.Equals(ac, elemType))
                {
                    stxCount++;
                    if (HasTypeArg(a)) stxHasType = true;
                }
                else if (IsBclXmlAttrCore(ac, "XmlElementAttribute"))
                {
                    bclCount++;
                    if (HasTypeArg(a)) bclHasType = true;
                }
            }
            if (stxCount > 0) return stxCount > 1 || stxHasType;
            return bclCount > 1 || bclHasType;

            static bool HasTypeArg(AttributeData attr)
            {
                if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Value is ITypeSymbol) return true;
                if (attr.ConstructorArguments.Length == 2 && attr.ConstructorArguments[1].Value is ITypeSymbol) return true;
                foreach (var na in attr.NamedArguments)
                    if (string.Equals(na.Key, "Type", StringComparison.Ordinal) && na.Value.Value is ITypeSymbol) return true;
                return false;
            }
        }

        static bool IsBclXmlAttrCore(INamedTypeSymbol? attrClass, string metadataName) =>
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

        static bool IsAlwaysIgnored(ISymbol member, INamedTypeSymbol? ignoreType)
        {
            foreach (var a in member.GetAttributes())
            {
                var ac = a.AttributeClass;
                if (ac is null) continue;
                if (IsBclXmlAttrCore(ac, "XmlIgnoreAttribute"))
                    return true;
                if (ignoreType is not null && SymbolEqualityComparer.Default.Equals(ac, ignoreType))
                {
                    int cond = 1; // Always
                    foreach (var na in a.NamedArguments)
                    {
                        if (string.Equals(na.Key, "Condition", StringComparison.Ordinal) && na.Value.Value is int v)
                            cond = v;
                    }
                    if (cond == 1) return true;
                }
            }
            return false;
        }

        static bool IsMixedContentMemberSymbol(ISymbol member, ITypeSymbol memberType, INamedTypeSymbol? textType, INamedTypeSymbol? elemType, INamedTypeSymbol? anyElemType)
        {
            bool hasText = false;
            bool hasElement = false;
            bool hasAnyElement = false;
            foreach (var a in member.GetAttributes())
            {
                var ac = a.AttributeClass;
                if (ac is null) continue;
                if ((textType is not null && SymbolEqualityComparer.Default.Equals(ac, textType)) || IsBclXmlAttrCore(ac, "XmlTextAttribute"))
                    hasText = true;
                else if ((elemType is not null && SymbolEqualityComparer.Default.Equals(ac, elemType)) || IsBclXmlAttrCore(ac, "XmlElementAttribute"))
                    hasElement = true;
                else if ((anyElemType is not null && SymbolEqualityComparer.Default.Equals(ac, anyElemType)) || IsBclXmlAttrCore(ac, "XmlAnyElementAttribute"))
                    hasAnyElement = true;
            }
            if (!hasText) return false;
            if (IsMixedNodeListTypeSymbol(memberType)) return true;
            if (IsMixedObjectListTypeSymbol(memberType) && (hasElement || hasAnyElement)) return true;
            return false;
        }

        static bool IsMixedObjectListTypeSymbol(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol arr && arr.Rank == 1 && arr.ElementType.SpecialType == SpecialType.System_Object)
                return true;
            if (type is INamedTypeSymbol named && named.IsGenericType && named.TypeArguments.Length == 1 &&
                named.TypeArguments[0].SpecialType == SpecialType.System_Object)
            {
                string ns = named.ContainingNamespace?.ToDisplayString() ?? "";
                if (string.Equals(ns, "System.Collections.Generic", StringComparison.Ordinal) &&
                    named.MetadataName is "List`1" or "IList`1" or "ICollection`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1" or "IEnumerable`1")
                    return true;
            }
            return false;
        }

        static bool IsMixedNodeListTypeSymbol(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol arr && arr.Rank == 1 && IsXmlNodeSymbol(arr.ElementType))
                return true;
            if (type is INamedTypeSymbol named && named.IsGenericType && named.TypeArguments.Length == 1 &&
                IsXmlNodeSymbol(named.TypeArguments[0]))
            {
                string ns = named.ContainingNamespace?.ToDisplayString() ?? "";
                if (string.Equals(ns, "System.Collections.Generic", StringComparison.Ordinal) &&
                    named.MetadataName is "List`1" or "IList`1" or "ICollection`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1" or "IEnumerable`1")
                    return true;
            }
            return false;

            static bool IsXmlNodeSymbol(ITypeSymbol t) =>
                t is INamedTypeSymbol nt &&
                string.Equals(nt.MetadataName, "XmlNode", StringComparison.Ordinal) &&
                string.Equals(nt.ContainingNamespace?.ToDisplayString(), "CoreXml.Nodes", StringComparison.Ordinal);
        }

        static bool HasDirectAttr(ISymbol symbol, INamedTypeSymbol contract)
        {
            var attrs = symbol.GetAttributes();
            for (int i = 0; i < attrs.Length; i++)
                if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, contract))
                    return true;
            return false;
        }

        static bool IsBclNamespaceDeclarationsAttr(INamedTypeSymbol? attrClass) =>
            attrClass is { MetadataName: "XmlNamespaceDeclarationsAttribute",
                ContainingNamespace: { Name: "Serialization",
                    ContainingNamespace: { Name: "Xml",
                        ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } } };

        static bool HasBclNamespaceDeclarationsAttr(ISymbol symbol)
        {
            var attrs = symbol.GetAttributes();
            for (int i = 0; i < attrs.Length; i++)
                if (IsBclNamespaceDeclarationsAttr(attrs[i].AttributeClass))
                    return true;
            return false;
        }

        static bool HasIncludeMemberAttr(IPropertySymbol prop, INamedTypeSymbol contract)
        {
            for (IPropertySymbol? cur = prop; cur is not null; cur = cur.OverriddenProperty)
            {
                var attrs = cur.GetAttributes();
                for (int i = 0; i < attrs.Length; i++)
                {
                    if (SymbolEqualityComparer.Default.Equals(attrs[i].AttributeClass, contract))
                        return true;
                }
            }
            return false;
        }
    }
}

/// <summary>
/// Single-pass attribute and mapping facts for an <see cref="IPropertySymbol"/>, cached weakly on the property.
/// Eliminates 10–15 redundant <c>Find(coreAssembly, property, ...)</c> override-chain walks per property.
/// </summary>
internal readonly struct GeneratedArrayItemRule(
    string? elementName,
    string? namespaceUri,
    ITypeSymbol? itemType,
    bool isNullable,
    int nestingLevel)
{
    public string? ElementName { get; } = elementName;
    public string? NamespaceUri { get; } = namespaceUri;
    public ITypeSymbol? ItemType { get; } = itemType;
    public bool IsNullable { get; } = isNullable;
    public int NestingLevel { get; } = nestingLevel;
}

internal sealed class PropertyFacts
{
    public AttributeData? ElementAttr { get; }
    public AttributeData? AttributeAttr { get; }
    public AttributeData? TextAttr { get; }
    public AttributeData? IgnoreAttr { get; }
    public AttributeData? RequiredAttr { get; }
    public AttributeData? OrderAttr { get; }
    public AttributeData? ArrayItemAttr { get; }
    public AttributeData? CreationHandlingAttr { get; }

    public int? IgnoreCondition { get; }
    public int? CreationHandling { get; }
    public string? Kind { get; }
    public string MemberName { get; }
    public string Namespace { get; }
    public bool HasArrayItem { get; }
    public string? ArrayItemElementName { get; }
    public string? ArrayItemNamespace { get; }
    public bool HasArrayAttribute { get; }
    public bool HasDualArrayAttribute { get; }
    public string? ArrayElementName { get; }
    public bool ArrayIsNullable { get; }
    public GeneratedArrayItemRule[] ArrayItemRules { get; }
    public bool IsUnwrapped { get; }
    public int MappingAttributeCount { get; }
    public bool IsRequiredAttr => RequiredAttr is not null;
    public int Order { get; }

    private PropertyFacts(
        AttributeData? elementAttr,
        AttributeData? attributeAttr,
        AttributeData? textAttr,
        AttributeData? ignoreAttr,
        AttributeData? requiredAttr,
        AttributeData? orderAttr,
        AttributeData? arrayItemAttr,
        AttributeData? creationHandlingAttr,
        int? ignoreCondition,
        int? creationHandling,
        string? kind,
        string memberName,
        string ns,
        bool hasArrayItem,
        string? arrayItemElementName,
        string? arrayItemNamespace,
        bool hasArrayAttribute,
        bool hasDualArrayAttribute,
        string? arrayElementName,
        bool arrayIsNullable,
        GeneratedArrayItemRule[] arrayItemRules,
        bool isUnwrapped,
        int mappingAttributeCount,
        int order)
    {
        ElementAttr = elementAttr;
        AttributeAttr = attributeAttr;
        TextAttr = textAttr;
        IgnoreAttr = ignoreAttr;
        RequiredAttr = requiredAttr;
        OrderAttr = orderAttr;
        ArrayItemAttr = arrayItemAttr;
        CreationHandlingAttr = creationHandlingAttr;
        IgnoreCondition = ignoreCondition;
        CreationHandling = creationHandling;
        Kind = kind;
        MemberName = memberName;
        Namespace = ns;
        HasArrayItem = hasArrayItem;
        ArrayItemElementName = arrayItemElementName;
        ArrayItemNamespace = arrayItemNamespace;
        HasArrayAttribute = hasArrayAttribute;
        HasDualArrayAttribute = hasDualArrayAttribute;
        ArrayElementName = arrayElementName;
        ArrayIsNullable = arrayIsNullable;
        ArrayItemRules = arrayItemRules;
        IsUnwrapped = isUnwrapped;
        MappingAttributeCount = mappingAttributeCount;
        Order = order;
    }

    public static PropertyFacts Build(IPropertySymbol property, IAssemblySymbol coreAssembly)
    {
        var core = CoreAssemblyCache.Get(coreAssembly);
        var elementType = core.GetType("CoreXml.Serialization.XmlElementAttribute");
        var attrType = core.GetType("CoreXml.Serialization.XmlAttributeAttribute");
        var textType = core.GetType("CoreXml.Serialization.XmlTextAttribute");
        var ignoreType = core.GetType("CoreXml.Serialization.XmlIgnoreAttribute");
        var requiredType = core.GetType("CoreXml.Serialization.XmlRequiredAttribute");
        var orderType = core.GetType("CoreXml.Serialization.XmlPropertyOrderAttribute");
        var arrayType = core.GetType("CoreXml.Serialization.XmlArrayAttribute");
        var arrayItemType = core.GetType("CoreXml.Serialization.XmlArrayItemAttribute");
        var creationType = core.GetType("CoreXml.Serialization.XmlObjectCreationHandlingAttribute");

        AttributeData? elementAttr = null;
        AttributeData? attributeAttr = null;
        AttributeData? textAttr = null;
        AttributeData? ignoreAttr = null;
        AttributeData? requiredAttr = null;
        AttributeData? orderAttr = null;
        AttributeData? stxArrayAttr = null;
        AttributeData? bclArrayAttr = null;
        AttributeData? arrayItemAttr = null;
        List<GeneratedArrayItemRule>? stxArrayItemRulesList = null;
        List<GeneratedArrayItemRule>? bclArrayItemRulesList = null;
        AttributeData? creationAttr = null;

        for (IPropertySymbol? current = property; current is not null; current = current.OverriddenProperty)
        {
            var attrs = current.GetAttributes();
            bool collectedArrayItemsOnDerived = stxArrayItemRulesList is not null || bclArrayItemRulesList is not null;
            for (int i = 0; i < attrs.Length; i++)
            {
                var a = attrs[i];
                var cls = a.AttributeClass;
                if (cls is null) continue;
                if (elementAttr is null && elementType is not null && SymbolEqualityComparer.Default.Equals(cls, elementType))
                    elementAttr = a;
                else if (attributeAttr is null && attrType is not null && SymbolEqualityComparer.Default.Equals(cls, attrType))
                    attributeAttr = a;
                else if (textAttr is null &&
                         ((textType is not null && SymbolEqualityComparer.Default.Equals(cls, textType)) ||
                          IsBclXmlSerializationAttr(cls, "XmlTextAttribute")))
                    textAttr = a;
                else if (ignoreAttr is null && ignoreType is not null && SymbolEqualityComparer.Default.Equals(cls, ignoreType))
                    ignoreAttr = a;
                else if (requiredAttr is null && requiredType is not null && SymbolEqualityComparer.Default.Equals(cls, requiredType))
                    requiredAttr = a;
                else if (orderAttr is null && orderType is not null && SymbolEqualityComparer.Default.Equals(cls, orderType))
                    orderAttr = a;
                else if (stxArrayAttr is null && arrayType is not null && SymbolEqualityComparer.Default.Equals(cls, arrayType))
                    stxArrayAttr = a;
                else if (bclArrayAttr is null && IsBclXmlSerializationAttr(cls, "XmlArrayAttribute"))
                    bclArrayAttr = a;
                else if (!collectedArrayItemsOnDerived && arrayItemType is not null && SymbolEqualityComparer.Default.Equals(cls, arrayItemType))
                {
                    arrayItemAttr ??= a;
                    (stxArrayItemRulesList ??= new List<GeneratedArrayItemRule>(2)).Add(ParseArrayItemAttribute(a));
                }
                else if (!collectedArrayItemsOnDerived && IsBclXmlSerializationAttr(cls, "XmlArrayItemAttribute"))
                {
                    arrayItemAttr ??= a;
                    (bclArrayItemRulesList ??= new List<GeneratedArrayItemRule>(2)).Add(ParseArrayItemAttribute(a));
                }
                else if (creationAttr is null && creationType is not null && SymbolEqualityComparer.Default.Equals(cls, creationType))
                    creationAttr = a;
            }
        }

        int? ignoreCondition = null;
        if (ignoreAttr is not null)
        {
            bool foundCondition = false;
            foreach (var arg in ignoreAttr.NamedArguments)
            {
                if (string.Equals(arg.Key, "Condition", StringComparison.Ordinal))
                {
                    foundCondition = true;
                    ignoreCondition = arg.Value.Kind == TypedConstantKind.Enum &&
                        arg.Value.Value is int v &&
                        SymbolEqualityComparer.Default.Equals(arg.Value.Type, core.GetType("CoreXml.Serialization.XmlIgnoreCondition"))
                            ? v : -1;
                    break;
                }
            }
            if (!foundCondition)
                ignoreCondition = 1;
        }

        int? creationHandling = null;
        if (creationAttr is not null)
        {
            creationHandling = creationAttr.ConstructorArguments.Length == 1 &&
                creationAttr.ConstructorArguments[0] is { Kind: TypedConstantKind.Enum, Value: int cv } carg &&
                SymbolEqualityComparer.Default.Equals(carg.Type, core.GetType("CoreXml.Serialization.XmlObjectCreationHandling"))
                    ? cv : -1;
        }

        string? kind = ignoreCondition == 1
            ? null
            : textAttr is not null
                ? "Text"
                : attributeAttr is not null
                    ? "Attribute"
                    : "Element";

        bool hasArrayAttr = stxArrayAttr is not null || bclArrayAttr is not null;
        bool hasDualArrayAttr = stxArrayAttr is not null && bclArrayAttr is not null;
        AttributeData? arrayAttr = stxArrayAttr ?? bclArrayAttr;
        string? arrayElemName = null;
        string? arrayNs = null;
        bool arrayIsNullable = stxArrayAttr is not null || bclArrayAttr is null; // STX defaults true, BCL defaults false
        if (arrayAttr is not null)
        {
            if (arrayAttr.ConstructorArguments.Length == 1 && arrayAttr.ConstructorArguments[0].Value is string acName && acName.Length > 0)
                arrayElemName = acName;
            foreach (var arg in arrayAttr.NamedArguments)
            {
                if (string.Equals(arg.Key, "ElementName", StringComparison.Ordinal) && arg.Value.Value is string aen && aen.Length > 0)
                    arrayElemName = aen;
                else if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal))
                    arrayNs = arg.Value.Value as string;
                else if (string.Equals(arg.Key, "IsNullable", StringComparison.Ordinal) && arg.Value.Value is bool an)
                    arrayIsNullable = an;
            }
        }

        var nameSource = string.Equals(kind, "Attribute", StringComparison.Ordinal) ? attributeAttr : elementAttr;
        string memberName = nameSource is { ConstructorArguments.Length: > 0 } && nameSource.ConstructorArguments[0].Value is string mn
            ? mn
            : (string.Equals(kind, "Element", StringComparison.Ordinal) && arrayElemName is not null ? arrayElemName : property.Name);
        string ns = "";
        if (nameSource is not null)
        {
            foreach (var arg in nameSource.NamedArguments)
            {
                if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal))
                {
                    ns = arg.Value.Value as string ?? "";
                    break;
                }
            }
        }
        else if (string.Equals(kind, "Element", StringComparison.Ordinal) && arrayNs is not null)
        {
            ns = arrayNs;
        }

        List<GeneratedArrayItemRule>? activeArrayItemRulesList = stxArrayItemRulesList ?? bclArrayItemRulesList;
        GeneratedArrayItemRule[] arrayItemRules = activeArrayItemRulesList is null ? [] : activeArrayItemRulesList.ToArray();
        bool hasArrayItem = arrayItemRules.Length > 0;
        string? arrayItemElementName = null;
        string? arrayItemNs = null;
        for (int i = 0; i < arrayItemRules.Length; i++)
        {
            if (arrayItemRules[i].NestingLevel == 0 && arrayItemRules[i].ItemType is null)
            {
                arrayItemElementName = arrayItemRules[i].ElementName;
                arrayItemNs = arrayItemRules[i].NamespaceUri;
                break;
            }
        }

        bool isUnwrapped = false;
        if (elementAttr is not null)
        {
            foreach (var arg in elementAttr.NamedArguments)
            {
                if (string.Equals(arg.Key, "IsUnwrapped", StringComparison.Ordinal) && arg.Value.Value is true)
                {
                    isUnwrapped = true;
                    break;
                }
            }
        }

        int mappingCount = (elementAttr is not null ? 1 : 0) + (attributeAttr is not null ? 1 : 0) + (textAttr is not null ? 1 : 0) + (hasArrayAttr ? 1 : 0);
        int order = orderAttr is { ConstructorArguments.Length: 1 } && orderAttr.ConstructorArguments[0].Value is int ord ? ord : 0;

        return new PropertyFacts(
            elementAttr,
            attributeAttr,
            textAttr,
            ignoreAttr,
            requiredAttr,
            orderAttr,
            arrayItemAttr,
            creationAttr,
            ignoreCondition,
            creationHandling,
            kind,
            memberName,
            ns,
            hasArrayItem,
            arrayItemElementName,
            arrayItemNs,
            hasArrayAttr,
            hasDualArrayAttr,
            arrayElemName,
            arrayIsNullable,
            arrayItemRules,
            isUnwrapped,
            mappingCount,
            order);
    }

    internal static GeneratedArrayItemRule ParseArrayItemAttribute(AttributeData attr)
    {
        string? elemName = null;
        string? ns = null;
        ITypeSymbol? itemType = null;
        bool isNullable = true;
        int nestingLevel = 0;

        if (attr.ConstructorArguments.Length == 1)
        {
            if (attr.ConstructorArguments[0].Value is string s) elemName = s;
            else if (attr.ConstructorArguments[0].Value is ITypeSymbol t) itemType = t;
        }
        else if (attr.ConstructorArguments.Length == 2)
        {
            if (attr.ConstructorArguments[0].Value is string s) elemName = s;
            if (attr.ConstructorArguments[1].Value is ITypeSymbol t) itemType = t;
        }

        foreach (var arg in attr.NamedArguments)
        {
            if (string.Equals(arg.Key, "ElementName", StringComparison.Ordinal))
                elemName = arg.Value.Value as string;
            else if (string.Equals(arg.Key, "Namespace", StringComparison.Ordinal))
                ns = arg.Value.Value as string;
            else if (string.Equals(arg.Key, "Type", StringComparison.Ordinal))
                itemType = arg.Value.Value as ITypeSymbol;
            else if (string.Equals(arg.Key, "IsNullable", StringComparison.Ordinal) && arg.Value.Value is bool n)
                isNullable = n;
            else if (string.Equals(arg.Key, "NestingLevel", StringComparison.Ordinal) && arg.Value.Value is int lvl)
                nestingLevel = lvl;
        }

        if (elemName is { Length: 0 }) elemName = null;
        return new GeneratedArrayItemRule(elemName, ns, itemType, isNullable, nestingLevel);
    }

    private static bool IsBclXmlSerializationAttr(INamedTypeSymbol cls, string metadataName) =>
        string.Equals(cls.MetadataName, metadataName, StringComparison.Ordinal) &&
        cls.ContainingNamespace is
        {
            Name: "Serialization",
            ContainingNamespace:
            {
                Name: "Xml",
                ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
            }
        };
}

internal static class PropertyFactsCache
{
    private static readonly ConditionalWeakTable<IPropertySymbol, ConditionalWeakTable<IAssemblySymbol, PropertyFacts>> s_byProperty = new();

    public static PropertyFacts Get(IPropertySymbol property, IAssemblySymbol coreAssembly)
    {
        var byCore = s_byProperty.GetValue(property, static _ => new ConditionalWeakTable<IAssemblySymbol, PropertyFacts>());
        return byCore.GetValue(coreAssembly, core => PropertyFacts.Build(property, core));
    }
}
