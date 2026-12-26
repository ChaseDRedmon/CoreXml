using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using CoreXml.Internal;

namespace CoreXml.Serialization.Metadata;

/// <summary>Reflection-backed public-property contracts. Prefer generated contexts for static models.</summary>
public sealed partial class ReflectionXmlTypeInfoResolver : IXmlTypeInfoResolver, IOptionsAwareXmlTypeInfoResolver
{
    [RequiresUnreferencedCode("Reflection-based XML contracts may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML contracts may require runtime code generation.")]
    public ReflectionXmlTypeInfoResolver() { }

    public static ReflectionXmlTypeInfoResolver Instance
    {
        [RequiresUnreferencedCode("Reflection-based XML contracts may reference members removed by trimming.")]
        [RequiresDynamicCode("Reflection-based XML contracts may require runtime code generation.")]
        get;
    } = CreateInstance();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public Instance getter warns when obtaining the shared reflection resolver.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The public Instance getter warns when obtaining the shared reflection resolver.")]
    private static ReflectionXmlTypeInfoResolver CreateInstance() => new();

    /// <remarks>Trimming and dynamic-code warnings are reported when obtaining this resolver through its constructor or Instance.
    /// The shared resolver interface remains usable by generated and manually supplied metadata without those warnings.</remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    public XmlTypeInfo? GetTypeInfo(Type type) => GetTypeInfoCore(type);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    internal static XmlTypeInfo? GetTypeInfoWithOptions(Type type, XmlSerializerOptions options) =>
        GetTypeInfoCore(type, options.InferClosedTypePolymorphism, options.PreserveInitOnlyPropertyDefaults, options.PropertyNamingPolicy, options);

    XmlTypeInfo? IOptionsAwareXmlTypeInfoResolver.GetTypeInfo(Type type, XmlSerializerOptions options) => GetTypeInfoWithOptions(type, options);

    [RequiresUnreferencedCode("Reflection-based XML contracts may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML contracts may require runtime code generation.")]
    private static XmlTypeInfo? GetTypeInfoCore(Type type) =>
        GetTypeInfoCore(type, inferClosedTypePolymorphism: false, preserveInitOnlyPropertyDefaults: false, propertyNamingPolicy: null, options: null);

    [RequiresUnreferencedCode("Reflection-based XML contracts may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based XML contracts may require runtime code generation.")]
    private static XmlTypeInfo? GetTypeInfoCore(
        Type type,
        bool inferClosedTypePolymorphism,
        bool preserveInitOnlyPropertyDefaults = false,
        XmlNamingPolicy? propertyNamingPolicy = null,
        XmlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        XmlSerializerOptions.VerifyReflectionContractDiscoveryEnabled();
        if (Internal.Platform.UnionCompat.IsCSharpUnionType(type))
            return CSharpUnionMetadataBuilder.Build(type);
        if (FSharpUnionSupport.IsFSharpUnion(type))
            return FSharpUnionSupport.Build(type);
        var typeIgnoreAttr = type.GetCustomAttribute<XmlIgnoreAttribute>(inherit: false);
        XmlIgnoreCondition? typeIgnoreCondition = null;
        if (typeIgnoreAttr is not null)
        {
            if (!Enum.IsDefined(typeIgnoreAttr.Condition))
                throw new InvalidOperationException($"Invalid XmlIgnore condition on type '{type}'.");
            if (typeIgnoreAttr.Condition == XmlIgnoreCondition.Always)
                throw new InvalidOperationException($"Type '{type}' cannot specify XmlIgnoreCondition.Always at the type level.");
            typeIgnoreCondition = typeIgnoreAttr.Condition;
        }
        XmlNamingPolicy? typeNamingPolicy = type.GetCustomAttribute<XmlNamingPolicyAttribute>(inherit: false)?.NamingPolicy;
        XmlConverter? typeConverter = XmlConverterResolver.ResolveForType(type, options ?? XmlSerializerOptions.Default);
        var polymorphicAttr = type.GetCustomAttribute<XmlPolymorphicAttribute>(inherit: false);
        var derivedAttrs = type.GetCustomAttributes<XmlDerivedTypeAttribute>(inherit: false).ToArray();
        var includes = type.GetCustomAttributes<XmlIncludeAttribute>(inherit: false).ToArray();
        bool hasExplicitRegistrations = derivedAttrs.Length > 0 || includes.Length > 0;
        bool? perTypeInfer = polymorphicAttr?.InferClosedTypePolymorphismOrNull;
        bool effectiveInfer = perTypeInfer ?? inferClosedTypePolymorphism;
        bool isClosed = false;
        Type[]? closedDirectDerived = null;
        if (perTypeInfer == true || (effectiveInfer && !hasExplicitRegistrations))
            isClosed = Internal.Platform.ClosedHierarchyCompat.TryGetClosedDerivedTypes(type, out closedDirectDerived);
        if (perTypeInfer == true && !isClosed)
            throw new InvalidOperationException($"Type '{type}' specifies XmlPolymorphicAttribute.InferClosedTypePolymorphism = true, but '{type}' is not a C# closed type.");
        bool useClosedInference = effectiveInfer && !hasExplicitRegistrations && isClosed;
        bool hasPolymorphism = hasExplicitRegistrations || useClosedInference;
        bool isSupportedStruct = XmlTypeInfo.IsSupportedStructType(type);
        bool allowedKind = type.IsClass || isSupportedStruct || (type.IsInterface && hasPolymorphism) || typeConverter is not null;
        if (!allowedKind || !type.IsVisible || type == typeof(object) || (type.IsAbstract && !hasPolymorphism && typeConverter is null) || type.ContainsGenericParameters ||
            (type.IsAbstract && typeConverter is null && (Scalar.IsSupported(type) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type))))
            throw new NotSupportedException($"'{type}' is not a supported concrete object contract.");
        var root = type.GetCustomAttribute<XmlRootAttribute>();
        if (typeConverter is not null && (type.IsValueType || type.IsInterface || type.IsAbstract || type.IsEnum || typeConverter is Nodes.XmlElementNodeConverter))
        {
            var converterOnlyInfo = new XmlTypeInfo(type, root?.Name ?? ResolveDefaultRootName(type),
                null, Array.Empty<XmlPropertyInfo>(), root?.Namespace ?? "");
            return converterOnlyInfo.WithConverter(typeConverter);
        }
        if (IsGenericValueTupleType(type))
            return BuildValueTupleTypeInfo(type, typeNamingPolicy, propertyNamingPolicy, options);
        var members = DiscoverProperties(type, out PropertyInfo? extensionDataProperty, out PropertyInfo? namespaceDeclarationsProperty, out PropertyInfo? mixedContentProperty, out var wildcards);
        FieldInfo? extensionDataField = null;
        FieldInfo? namespaceDeclarationsField = null;
        FieldInfo? mixedContentField = null;
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var f in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                bool isExtData = f.IsDefined(typeof(XmlExtensionDataAttribute), inherit: false);
                bool isNsDecl = IsNamespaceDeclarationsMember(f);
                bool isMixed = !f.IsStatic && !f.IsLiteral && (f.IsPublic || f.IsDefined(typeof(XmlIncludeMemberAttribute), inherit: false)) &&
                    IsMixedContentCandidate(f, f.FieldType);
                if (isExtData && isNsDecl)
                    throw new InvalidOperationException($"Field '{f.Name}' on '{type}' cannot combine [XmlNamespaceDeclarations] with [XmlExtensionData].");
                if (isExtData)
                {
                    if (f.IsStatic || f.IsLiteral)
                        throw new InvalidOperationException($"[XmlExtensionData] field '{f.Name}' on '{type}' must be a non-static instance field.");
                    if (extensionDataProperty is not null || extensionDataField is not null)
                        throw new InvalidOperationException($"Type '{type}' cannot declare more than one [XmlExtensionData] member.");
                    extensionDataField = f;
                }
                if (isNsDecl)
                {
                    if (f.IsStatic || f.IsLiteral)
                        throw new InvalidOperationException($"[XmlNamespaceDeclarations] field '{f.Name}' on '{type}' must be a non-static instance field.");
                    ValidateNoConflictingNamespaceDeclarationsAttributes(f, type);
                    if (namespaceDeclarationsProperty is not null || namespaceDeclarationsField is not null)
                        throw new InvalidOperationException($"Type '{type}' cannot declare more than one [XmlNamespaceDeclarations] member.");
                    namespaceDeclarationsField = f;
                }
                if (isMixed)
                {
                    if (mixedContentProperty is not null || mixedContentField is not null)
                        throw new InvalidOperationException($"Type '{type}' cannot declare more than one mixed-content member.");
                    mixedContentField = f;
                }
            }
        }
        for (var current = type; current is not null; current = current.BaseType)
            foreach (var property in current.GetProperties(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if ((property.GetMethod?.IsPublic != true || property.GetMethod.IsStatic || property.GetIndexParameters().Length != 0) &&
                    Attribute.IsDefined(property, typeof(XmlObjectCreationHandlingAttribute)))
                    throw new NotSupportedException("Creation policy requires a public instance nonindexed getter.");
        var marked = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(c => c.IsDefined(typeof(XmlConstructorAttribute), inherit: false)).Take(2).ToArray();
        if (marked.Length > 1) throw new InvalidOperationException("Only one instance constructor may have XmlConstructor.");
        var selected = marked.SingleOrDefault();
        if (selected is not null && (IsUserErrorObsolete(selected) ||
            selected.CallingConvention.HasFlag(CallingConventions.VarArgs)))
            throw new NotSupportedException("XmlConstructor requires a supported constructor.");
        ConstructorInfo? zeroOrOutOnly = null;
        if (!type.IsAbstract)
        {
            if (selected is not null)
            {
                if (selected.GetParameters().All(IsOutParameter))
                    zeroOrOutOnly = selected;
            }
            else
            {
                zeroOrOutOnly = type.GetConstructor(Type.EmptyTypes);
                if (zeroOrOutOnly is null)
                {
                    var publicCtors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public).Take(2).ToArray();
                    if (publicCtors.Length == 1 &&
                        !IsUserErrorObsolete(publicCtors[0]) &&
                        !publicCtors[0].CallingConvention.HasFlag(CallingConventions.VarArgs) &&
                        publicCtors[0].GetParameters().Length > 0 &&
                        publicCtors[0].GetParameters().All(IsOutParameter))
                    {
                        zeroOrOutOnly = publicCtors[0];
                    }
                }
            }
        }
        var legacyFields = new List<FieldInfo>();
        var includedFields = new List<FieldInfo>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var f in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (f.IsDefined(typeof(XmlExtensionDataAttribute), inherit: false) || f == mixedContentField)
                    continue;
                bool hasIncludeMember = f.IsDefined(typeof(XmlIncludeMemberAttribute), inherit: false);
                bool hasXmlElement = f.IsDefined(typeof(XmlElementAttribute), inherit: false);
                if (hasIncludeMember)
                    includedFields.Add(f);
                else if (hasXmlElement)
                    legacyFields.Add(f);
            }
        }
        DiscoverChoiceIdentifierTargets(type, members, includedFields, out var choiceToTarget, out var excludedChoiceTargets);
        var constructor = zeroOrOutOnly;
        int[] parameterIndices = []; PropertyInfo[] initializers = [];
        // Marked zero and public zero without mapped INIT (or when PreserveInitOnlyPropertyDefaults is true) keep the direct factory and lifecycle.
        PropertyInfo[] effectiveMembers = excludedChoiceTargets.Count == 0
            ? members
            : members.Where(p => !excludedChoiceTargets.Contains(GetMemberIdentity(p))).ToArray();
        List<FieldInfo> effectiveIncludedFields = excludedChoiceTargets.Count == 0
            ? includedFields
            : includedFields.Where(f => !excludedChoiceTargets.Contains(GetMemberIdentity(f))).ToList();
        bool hasUnsupportedParameterizedFeatures =
            extensionDataProperty is not null || extensionDataField is not null ||
            namespaceDeclarationsProperty is not null || namespaceDeclarationsField is not null ||
            mixedContentProperty is not null || mixedContentField is not null ||
            wildcards is not null ||
            choiceToTarget.Count > 0;
        bool needsLegacyInitPlan = !preserveInitOnlyPropertyDefaults && selected is null &&
            effectiveMembers.Any(p => HasReadableGetter(p) && p.GetIndexParameters().Length == 0 && IsInitOnly(p) && GetIgnoreCondition(p) != XmlIgnoreCondition.Always);
        bool hasNonPublicParameterlessCtor = type.IsValueType &&
            type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, binder: null, Type.EmptyTypes, modifiers: null) is not null;
        bool useImplicitStructInit = false;
        var parameterized = type.IsAbstract || hasUnsupportedParameterizedFeatures ? null : constructor is null || needsLegacyInitPlan
            ? ParameterizedConstructor(type, effectiveMembers, effectiveIncludedFields, selected, preserveInitOnlyPropertyDefaults, hasNonPublicParameterlessCtor, out parameterIndices, out initializers, out useImplicitStructInit) : null;
        bool hasParameterizedPlan = parameterized is not null || useImplicitStructInit;
        if (hasParameterizedPlan) constructor = null;
        bool hasImplicitStructFactory = type.IsValueType && !hasNonPublicParameterlessCtor && selected is null && constructor is null && !hasParameterizedPlan;
        for (var current = type; current is not null; current = current.BaseType)
            if (current.GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Any(m => m.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute)) &&
                    !(preserveInitOnlyPropertyDefaults && (constructor is not null || hasImplicitStructFactory || parameterized is not null) &&
                      m is PropertyInfo rp && HasReadableGetter(rp) && HasWritableSetter(rp) &&
                      rp.GetIndexParameters().Length == 0 && GetIgnoreCondition(rp) != XmlIgnoreCondition.Always) &&
                    (parameterized?.IsDefined(typeof(SetsRequiredMembersAttribute), inherit: false) != true ||
                     m is not PropertyInfo p || !HasReadableGetter(p) || !HasWritableSetter(p) ||
                     p.GetIndexParameters().Length != 0 || GetIgnoreCondition(p) == XmlIgnoreCondition.Always ||
                     !IsSupportedParameterizedMemberType(p.PropertyType))))
                throw new NotSupportedException("C# required members need a supported parameterized constructor with SetsRequiredMembers.");
        if (selected is not null && constructor is null && parameterized is null)
            throw new NotSupportedException("The XmlConstructor argument plan is not a supported parameterized contract.");
        if (legacyFields.Count != 0 && (type.IsNested || type.IsGenericType || type.BaseType != typeof(object) ||
            constructor is null || constructor.CallingConvention.HasFlag(CallingConventions.VarArgs) ||
            constructor.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true ||
            parameterized is not null || typeof(System.Collections.IEnumerable).IsAssignableFrom(type) || legacyFields.Exists(f => f.DeclaringType != type || !f.IsPublic ||
                f.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true ||
                f.IsStatic || f.IsLiteral || f.IsInitOnly || f.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute)) ||
                f.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsVolatile)) || !Scalar.IsSupported(f.FieldType))))
            throw new NotSupportedException("XmlElement fields require declared public writable nonvolatile nonrequired scalars on a flat ordinary class with parameterless activation.");
        if (includedFields.Exists(f => f.IsStatic || f.IsLiteral || f.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true ||
            f.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute)) ||
            f.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsVolatile))))
            throw new NotSupportedException("XmlIncludeMember fields must be non-static, non-const, non-volatile, non-required, and not Obsolete(error: true).");
        var properties = new List<XmlPropertyInfo>();
        var nullableContext = new NullabilityInfoContext();
        var constructorParameters = parameterized?.GetParameters().Where(p => !IsOutParameter(p)).ToArray() ?? [];
        foreach (var p in members)
        {
            if (excludedChoiceTargets.Contains(GetMemberIdentity(p))) continue;
            bool explicitlyIncluded = IsExplicitlyIncluded(p);
            if (!HasReadableGetter(p) || p.GetIndexParameters().Length != 0) continue;
            if (explicitlyIncluded && (p.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true ||
                p.GetMethod!.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true ||
                p.GetMethod!.ReturnType.IsByRef))
                throw new NotSupportedException($"Explicitly included property '{p.Name}' is unsupported.");
            var memberIgnoreCondition = GetIgnoreCondition(p);
            bool canBeNull = !p.PropertyType.IsValueType || Nullable.GetUnderlyingType(p.PropertyType) is not null;
            bool isCSharpRequired = preserveInitOnlyPropertyDefaults && p.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute));
            bool required = p.IsDefined(typeof(XmlRequiredAttribute)) || isCSharpRequired;
            choiceToTarget.TryGetValue(GetMemberIdentity(p), out MemberInfo? choiceTarget);
            string? choiceIdMemberName = choiceTarget?.Name;
            bool isChoice = TryExtractChoiceElements(p, choiceIdMemberName, out ChoiceElementSpec[] choiceSpecs, out XmlElementAttribute? element);
            var attribute = p.GetCustomAttribute<XmlAttributeAttribute>();
            var stxArray = p.GetCustomAttribute<XmlArrayAttribute>();
            var bclArray = p.GetCustomAttribute<System.Xml.Serialization.XmlArrayAttribute>();
            if (stxArray is not null && bclArray is not null)
                throw new InvalidOperationException($"Property '{p.Name}' cannot declare both CoreXml.Serialization.XmlArrayAttribute and System.Xml.Serialization.XmlArrayAttribute.");
            bool hasArrayAttr = stxArray is not null || bclArray is not null;
            string? arrayElementName = stxArray is not null
                ? (string.IsNullOrEmpty(stxArray.ElementName) ? null : stxArray.ElementName)
                : bclArray is not null
                    ? (string.IsNullOrEmpty(bclArray.ElementName) ? null : bclArray.ElementName)
                    : null;
            string? arrayNamespace = stxArray is not null ? stxArray.Namespace : bclArray?.Namespace;
            bool arrayIsNullable = stxArray is not null ? stxArray.IsNullable : (bclArray is not null ? bclArray.IsNullable : true);
            var stxArrayItems = p.GetCustomAttributes<XmlArrayItemAttribute>().ToArray();
            var bclArrayItems = p.GetCustomAttributes<System.Xml.Serialization.XmlArrayItemAttribute>().ToArray();
            bool hasArrayItems = stxArrayItems.Length > 0 || bclArrayItems.Length > 0;
            bool text = TryGetXmlTextAttribute(p, out _);
            XmlIgnoreCondition? ignoreCondition = memberIgnoreCondition;
            if (ignoreCondition is null && typeIgnoreCondition is { } typeCond)
            {
                if ((typeCond == XmlIgnoreCondition.WhenWritingNull && !canBeNull) ||
                    text ||
                    (required && typeCond == XmlIgnoreCondition.WhenReading))
                {
                    ignoreCondition = XmlIgnoreCondition.Never;
                }
                else
                {
                    ignoreCondition = typeCond;
                }
            }
            bool ignored = ignoreCondition == XmlIgnoreCondition.Always;
            if (ignored && required) throw new InvalidOperationException($"Conflicting XmlIgnore and XmlRequired on property '{p.Name}'.");
            var creation = p.GetCustomAttribute<XmlObjectCreationHandlingAttribute>()?.Handling ?? XmlObjectCreationHandling.Replace;
            if (ignored && creation == XmlObjectCreationHandling.Populate)
                throw new NotSupportedException("An ignored property cannot request Populate.");
            if (ignored) continue;
            if (((element is not null || isChoice) ? 1 : 0) + (attribute is null ? 0 : 1) + (text ? 1 : 0) + (hasArrayAttr ? 1 : 0) > 1 ||
                (hasArrayItems && (attribute is not null || text || element?.IsUnwrapped == true || isChoice)))
                throw new InvalidOperationException($"Conflicting XML mapping on '{p.Name}'.");
            if (p.PropertyType.IsByRef || p.GetMethod!.ReturnType.IsByRef ||
                p.PropertyType.IsByRefLike || p.PropertyType.IsPointer || p.PropertyType.IsFunctionPointer)
                throw new NotSupportedException($"Property '{p.Name}' on '{type}' has unsupported type '{p.PropertyType}'.");
            bool bound = hasParameterizedPlan && parameterIndices.Contains(properties.Count);
            bool isInitOnly = IsInitOnly(p);
            bool hasWritableSet = HasWritableSetter(p);
            if (!bound && isInitOnly && !(preserveInitOnlyPropertyDefaults && hasWritableSet))
                throw new NotSupportedException($"Init-only property '{p.Name}' needs constructor binding (not yet supported).");
            var nullable = nullableContext.Create(p);
            var parameter = constructorParameters.FirstOrDefault(a => GetParameterElementType(a) == p.PropertyType &&
                string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            var getInvoker = MethodInvoker.Create(p.GetMethod!);
            Func<object, object?> get = o =>
            {
                try { return getInvoker.Invoke(o); }
                catch (Exception ex) { throw new TargetInvocationException(ex); }
            };
            Action<object, object?>? set = null;
            if (creation != XmlObjectCreationHandling.Populate && !bound && hasWritableSet)
            {
                if (explicitlyIncluded && p.SetMethod!.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true)
                    throw new NotSupportedException($"Explicitly included property '{p.Name}' has an Obsolete(error: true) setter.");
                var setInvoker = MethodInvoker.Create(p.SetMethod!);
                set = (o, v) =>
                {
                    try { setInvoker.Invoke(o, v); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
            }
            string memberName = isChoice
                ? ResolveChoiceBranchName(choiceSpecs[0], p.Name)
                : element?.Name is { Length: > 0 } explicitElemName
                    ? explicitElemName
                    : attribute?.Name ?? arrayElementName ?? (text ? p.Name : ResolveImplicitMemberName(p, typeNamingPolicy, propertyNamingPolicy));
            string memberNs = isChoice
                ? choiceSpecs[0].Namespace
                : element?.Namespace ?? attribute?.Namespace ?? arrayNamespace ?? "";
            var propertyInfo = new XmlPropertyInfo(memberName, p.PropertyType,
                get, set,
                attribute is not null ? XmlMemberKind.Attribute : text ? XmlMemberKind.Text : XmlMemberKind.Element,
                memberNs, required, p.GetCustomAttribute<XmlPropertyOrderAttribute>()?.Order ?? 0, null,
                canBeNull && nullable?.ReadState != NullabilityState.NotNull,
                canBeNull && (parameter is null ? nullable?.WriteState : nullableContext.Create(parameter).WriteState) != NullabilityState.NotNull, ignoreCondition, creation);
            propertyInfo.ClrProperty = p;
            if (isChoice)
            {
                propertyInfo = ApplyChoiceMetadata(propertyInfo, p, p.PropertyType, choiceSpecs, choiceTarget);
            }
            else
            {
                if (hasArrayAttr && !arrayIsNullable)
                    propertyInfo = propertyInfo.WithCollectionNullability(false);
                propertyInfo = ApplyArrayItems(propertyInfo, stxArrayItems, bclArrayItems);
            }
            if (p.GetCustomAttribute<System.ComponentModel.DefaultValueAttribute>(inherit: false) is { } defaultAttr)
                propertyInfo = propertyInfo.WithDefaultValue(defaultAttr.Value);
            if (!isChoice && element?.IsUnwrapped == true)
            {
                var shape = CollectionShape.Inspect(p.PropertyType);
                if (shape.ItemType is null || shape.IsDictionary)
                    throw new NotSupportedException($"XmlElementAttribute.IsUnwrapped requires a supported non-dictionary collection type on '{p.Name}'.");
                propertyInfo = propertyInfo.WithUnwrappedCollection();
            }
            XmlConverter? memberConverter = XmlConverterResolver.ResolveForMember(p, p.PropertyType, options ?? XmlSerializerOptions.Default);
            if (memberConverter is not null)
                propertyInfo = propertyInfo.WithConverter(memberConverter);
            properties.Add(propertyInfo);
        }
        foreach (var field in legacyFields.Concat(includedFields).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (field == namespaceDeclarationsField || excludedChoiceTargets.Contains(GetMemberIdentity(field))) continue;
            bool isIncludedMember = field.IsDefined(typeof(XmlIncludeMemberAttribute), inherit: false);
            var fieldIgnoreAttr = field.GetCustomAttribute<XmlIgnoreAttribute>(inherit: false);
            XmlIgnoreCondition? fieldIgnoreCondition = null;
            if (fieldIgnoreAttr is not null)
            {
                if (!Enum.IsDefined(fieldIgnoreAttr.Condition))
                    throw new InvalidOperationException($"Invalid XmlIgnore condition on field '{field.Name}'.");
                fieldIgnoreCondition = fieldIgnoreAttr.Condition;
            }
            bool fieldCanBeNull = !field.FieldType.IsValueType || Nullable.GetUnderlyingType(field.FieldType) is not null;
            if (fieldIgnoreCondition is null && typeIgnoreCondition is { } typeCond)
                fieldIgnoreCondition = typeCond == XmlIgnoreCondition.WhenWritingNull && !fieldCanBeNull ? XmlIgnoreCondition.Never : typeCond;
            if (fieldIgnoreCondition == XmlIgnoreCondition.Always)
                continue;
            var fieldStxArray = field.GetCustomAttribute<XmlArrayAttribute>();
            var fieldBclArray = field.GetCustomAttribute<System.Xml.Serialization.XmlArrayAttribute>();
            if (fieldStxArray is not null && fieldBclArray is not null)
                throw new InvalidOperationException($"Field '{field.Name}' cannot declare both CoreXml.Serialization.XmlArrayAttribute and System.Xml.Serialization.XmlArrayAttribute.");
            var mappings = field.GetCustomAttributesData().Where(a => a.AttributeType == typeof(XmlElementAttribute)).ToArray();
            choiceToTarget.TryGetValue(GetMemberIdentity(field), out MemberInfo? fieldChoiceTarget);
            ChoiceElementSpec[] fieldChoiceSpecs = [];
            bool fieldIsChoice = isIncludedMember && TryExtractChoiceElements(field, fieldChoiceTarget?.Name, out fieldChoiceSpecs, out _);
            if ((mappings.Length > 0 || fieldIsChoice) && (fieldStxArray is not null || fieldBclArray is not null))
                throw new InvalidOperationException($"Conflicting XML mapping on field '{field.Name}'.");
            string name;
            string ns;
            if (fieldIsChoice)
            {
                name = ResolveChoiceBranchName(fieldChoiceSpecs[0], field.Name);
                ns = fieldChoiceSpecs[0].Namespace;
            }
            else if (mappings.Length == 0 && (isIncludedMember || fieldStxArray is not null || fieldBclArray is not null))
            {
                string? fieldArrayName = fieldStxArray is not null
                    ? (string.IsNullOrEmpty(fieldStxArray.ElementName) ? null : fieldStxArray.ElementName)
                    : fieldBclArray is not null
                        ? (string.IsNullOrEmpty(fieldBclArray.ElementName) ? null : fieldBclArray.ElementName)
                        : null;
                name = fieldArrayName ?? ResolveImplicitMemberName(field, typeNamingPolicy, propertyNamingPolicy);
                ns = (fieldStxArray is not null ? fieldStxArray.Namespace : fieldBclArray?.Namespace) ?? "";
            }
            else
            {
                if (mappings.Length != 1 || mappings[0].ConstructorArguments.Count != 1 ||
                    mappings[0].ConstructorArguments[0].ArgumentType != typeof(string) ||
                    mappings[0].ConstructorArguments[0].Value is not string explicitName || explicitName.Length == 0 ||
                    mappings[0].NamedArguments.Count > 1 || mappings[0].NamedArguments.Any(a => a.IsField ||
                        !string.Equals(a.MemberName, nameof(XmlElementAttribute.Namespace), StringComparison.Ordinal) || a.TypedValue.ArgumentType != typeof(string) ||
                        a.TypedValue.Value is not string))
                    throw new NotSupportedException($"Field '{field.Name}' has an invalid XmlElement payload.");
                name = explicitName;
                ns = mappings[0].NamedArguments.Count == 0 ? "" : (string)mappings[0].NamedArguments[0].TypedValue.Value!;
            }
            if (field.FieldType.IsByRefLike || field.FieldType.IsPointer || field.FieldType.IsFunctionPointer)
                throw new NotSupportedException($"Field '{field.Name}' on '{type}' has unsupported type '{field.FieldType}'.");
            var nullable = nullableContext.Create(field);
            Func<object, object?> fieldGet;
            Action<object, object?>? fieldSet = null;
            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                var objParam = Expression.Parameter(typeof(object), "o");
                Expression instanceExpr = field.DeclaringType!.IsValueType
                    ? Expression.Unbox(objParam, field.DeclaringType!)
                    : Expression.Convert(objParam, field.DeclaringType!);
                var fieldExpr = Expression.Field(instanceExpr, field);
                fieldGet = Expression.Lambda<Func<object, object?>>(Expression.Convert(fieldExpr, typeof(object)), objParam).Compile();
                if (!field.IsInitOnly)
                {
                    var valParam = Expression.Parameter(typeof(object), "v");
                    fieldSet = Expression.Lambda<Action<object, object?>>(Expression.Assign(fieldExpr, Expression.Convert(valParam, field.FieldType)), objParam, valParam).Compile();
                }
            }
            else
            {
                fieldGet = field.GetValue;
                if (!field.IsInitOnly)
                    fieldSet = field.SetValue;
            }
            var fieldProp = new XmlPropertyInfo(name, field.FieldType, fieldGet, fieldSet,
                XmlMemberKind.Element, ns, false, 0, null,
                fieldCanBeNull && nullable?.ReadState != NullabilityState.NotNull,
                fieldCanBeNull && nullable?.WriteState != NullabilityState.NotNull,
                fieldIgnoreCondition);
            fieldProp.ClrField = field;
            var fieldStxArrayItems = field.GetCustomAttributes<XmlArrayItemAttribute>().ToArray();
            var fieldBclArrayItems = field.GetCustomAttributes<System.Xml.Serialization.XmlArrayItemAttribute>().ToArray();
            if (fieldIsChoice)
            {
                if (fieldStxArrayItems.Length > 0 || fieldBclArrayItems.Length > 0)
                    throw new InvalidOperationException($"Conflicting XML mapping on field '{field.Name}'.");
                fieldProp = ApplyChoiceMetadata(fieldProp, field, field.FieldType, fieldChoiceSpecs, fieldChoiceTarget);
            }
            else
            {
                fieldProp = ApplyArrayItems(fieldProp, fieldStxArrayItems, fieldBclArrayItems);
                if ((fieldStxArray is not null && !fieldStxArray.IsNullable) || (fieldBclArray is not null && !fieldBclArray.IsNullable))
                    fieldProp = fieldProp.WithCollectionNullability(false);
            }
            if (field.GetCustomAttribute<System.ComponentModel.DefaultValueAttribute>(inherit: false) is { } fieldDefaultAttr)
                fieldProp = fieldProp.WithDefaultValue(fieldDefaultAttr.Value);
            XmlConverter? fieldConverter = XmlConverterResolver.ResolveForMember(field, field.FieldType, options ?? XmlSerializerOptions.Default);
            if (fieldConverter is not null)
                fieldProp = fieldProp.WithConverter(fieldConverter);
            properties.Add(fieldProp);
        }
        if (isSupportedStruct &&
            type != typeof(ValueTuple) &&
            root is null &&
            properties.Count == 0 &&
            extensionDataProperty is null && extensionDataField is null &&
            namespaceDeclarationsProperty is null && namespaceDeclarationsField is null &&
            mixedContentProperty is null && mixedContentField is null &&
            wildcards is null &&
            HasInstanceFields(type))
        {
            throw new NotSupportedException(
                $"Struct '{type}' has no serializable XML members; expose public properties, annotate fields with [XmlIncludeMember], or register an XmlConverter.");
        }
        bool callbacks = !Scalar.IsSupported(type) && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
        Func<object>? createObject = CreateZeroOrOutOnlyFactory(constructor)
            ?? (hasImplicitStructFactory ? () => RuntimeHelpers.GetUninitializedObject(type) : null);
        var info = new XmlTypeInfo(type, root?.Name ?? ResolveDefaultRootName(type),
            createObject, properties, root?.Namespace ?? "",
            callbacks && typeof(IXmlOnSerializing).IsAssignableFrom(type) ? static o => ((IXmlOnSerializing)o).OnSerializing() : null,
            callbacks && typeof(IXmlOnSerialized).IsAssignableFrom(type) ? static o => ((IXmlOnSerialized)o).OnSerialized() : null,
            callbacks && typeof(IXmlOnDeserializing).IsAssignableFrom(type) ? static o => ((IXmlOnDeserializing)o).OnDeserializing() : null,
            callbacks && typeof(IXmlOnDeserialized).IsAssignableFrom(type) ? static o => ((IXmlOnDeserialized)o).OnDeserialized() : null,
            type.GetCustomAttribute<XmlUnmappedMemberHandlingAttribute>(inherit: false)?.UnmappedMemberHandling);
        info = AttachTypeConverterAndExtensionData(info, type, typeConverter, extensionDataProperty, extensionDataField);
        info = AttachNamespaceDeclarations(info, type, namespaceDeclarationsProperty, namespaceDeclarationsField);
        info = AttachWildcards(info, wildcards);
        info = AttachMixedContent(info, type, mixedContentProperty, mixedContentField);
        if (hasPolymorphism)
        {
            if (hasParameterizedPlan)
                throw new NotSupportedException("Root polymorphism requires unwrapped ordinary parameterless class contracts.");
            var derivedEntries = new List<KeyValuePair<string, XmlTypeInfo>>();
            var seenDerivedTypes = new HashSet<Type>();
            var seenTokens = new HashSet<string>(StringComparer.Ordinal);
            var registrations = new List<(Type TargetType, string? ExplicitToken, bool IsFromInclude)>();

            if (hasExplicitRegistrations)
            {
                foreach (var derivedAttr in derivedAttrs)
                {
                    Type targetType = derivedAttr.DerivedType ?? throw new ArgumentException("XmlDerivedType type cannot be null.", nameof(type));
                    targetType = ResolveExplicitDerivedTarget(type, targetType);
                    registrations.Add((targetType, derivedAttr.TypeDiscriminator, IsFromInclude: false));
                }
                foreach (var include in includes)
                {
                    Type targetType = include.Type ?? throw new ArgumentException("XmlInclude type cannot be null.", nameof(type));
                    targetType = ResolveExplicitDerivedTarget(type, targetType);
                    registrations.Add((targetType, null, IsFromInclude: true));
                }
            }
            else
            {
                if (closedDirectDerived is not { Length: > 0 })
                {
                    if (type.IsAbstract)
                        throw new InvalidOperationException($"Closed hierarchy '{type}' declares no concrete derived types.");
                    return info;
                }
                List<Type> inferred = OpenGenericDerivedTypeBinder.CollectClosedDerivedTypes(type, closedDirectDerived);
                if (inferred.Count == 0)
                {
                    if (type.IsAbstract)
                        throw new InvalidOperationException($"Closed hierarchy '{type}' has no assignable concrete derived types for '{type}'.");
                    return info;
                }
                foreach (Type inferredType in inferred)
                    registrations.Add((inferredType, OpenGenericDerivedTypeBinder.GetDefaultDiscriminatorToken(inferredType), IsFromInclude: false));
            }

            foreach (var (targetType, explicitToken, isFromInclude) in registrations)
            {
                var includedInfo = GetTypeInfoCore(targetType, inferClosedTypePolymorphism, preserveInitOnlyPropertyDefaults, propertyNamingPolicy, options)!;
                var includedBase = includedInfo.PolymorphicBase ?? includedInfo;
                if (!targetType.IsAbstract)
                {
                    string token = explicitToken
                        ?? (isFromInclude && !targetType.IsGenericType
                            ? includedBase.RootName.Name
                            : OpenGenericDerivedTypeBinder.GetDefaultDiscriminatorToken(targetType));
                    if (!seenTokens.Add(token))
                    {
                        if (useClosedInference)
                            throw new InvalidOperationException($"Duplicate inferred XML discriminator '{token}' on closed hierarchy '{type}'. Assign distinct [XmlRoot] names or register explicit [XmlDerivedType] attributes.");
                        throw new ArgumentException("Derived contracts require unique tokens and strictly derived types.", nameof(type));
                    }
                    if (!seenDerivedTypes.Add(includedBase.Type))
                        throw new ArgumentException("Derived contracts require unique tokens and strictly derived types.", nameof(type));
                    derivedEntries.Add(new KeyValuePair<string, XmlTypeInfo>(token, includedBase));
                }
                if (includedInfo.DerivedTypes is not null)
                {
                    foreach (var nested in includedInfo.DerivedTypes)
                    {
                        if (seenDerivedTypes.Add(nested.Value.Type))
                        {
                            if (!seenTokens.Add(nested.Key))
                            {
                                if (useClosedInference)
                                    throw new InvalidOperationException($"Duplicate inferred XML discriminator '{nested.Key}' on closed hierarchy '{type}'. Assign distinct [XmlRoot] names or register explicit [XmlDerivedType] attributes.");
                                throw new ArgumentException("Derived contracts require unique tokens and strictly derived types.", nameof(type));
                            }
                            derivedEntries.Add(nested);
                        }
                    }
                }
            }
            return info.WithDerivedTypes(derivedEntries);
        }
        if (!hasParameterizedPlan) return info;
        ParameterInfo[] allRawParams = parameterized?.GetParameters() ?? [];
        bool hasByRefParam = allRawParams.Any(p => p.ParameterType.IsByRef);
        ConstructorInvoker? invoker = parameterized is null || hasByRefParam ? null : ConstructorInvoker.Create(parameterized);
        int[] inputParamRawPositions = allRawParams
            .Select((p, rawIdx) => (p, rawIdx))
            .Where(x => !IsOutParameter(x.p))
            .Select(x => x.rawIdx)
            .ToArray();
        var initInvokers = new MethodInvoker[initializers.Length];
        for (int i = 0; i < initializers.Length; i++)
            initInvokers[i] = MethodInvoker.Create(initializers[i].SetMethod!);
        var parameters = parameterIndices.Select(i => properties[i]).ToArray();
        int constructorCount = constructorParameters.Length;
        var defaults = constructorParameters.Select(ConstructorDefault).Concat(initializers.Select(p => DefaultValueForType(p.PropertyType))).ToArray();
        var paramInfo = new XmlTypeInfo(type, info.RootName.Name, null, properties, info.RootName.Namespace,
            info.OnSerializing, info.OnSerialized, info.OnDeserializing, info.OnDeserialized, info.UnmappedMemberHandling,
            args =>
            {
                object value;
                if (useImplicitStructInit)
                {
                    value = RuntimeHelpers.GetUninitializedObject(type);
                }
                else if (invoker is not null)
                {
                    value = invoker.Invoke(args.AsSpan(0, constructorCount));
                }
                else
                {
                    var rawArgs = new object?[allRawParams.Length];
                    for (int i = 0; i < constructorCount; i++)
                        rawArgs[inputParamRawPositions[i]] = args[i];
                    try { value = parameterized!.Invoke(rawArgs); }
                    catch (TargetInvocationException ex) when (ex.InnerException is not null)
                    {
                        ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                        throw;
                    }
                }
                for (int i = 0; i < initInvokers.Length; i++)
                {
                    try { initInvokers[i].Invoke(value, args[constructorCount + i]); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                }
                return value;
            }, parameters, defaults, constructorParameters.Select((p, index) => (p, index))
                .Where(v => !v.p.HasDefaultValue).Select(v => parameters[v.index]));
        if (parameterized is not null && !hasByRefParam && !preserveInitOnlyPropertyDefaults)
        {
            paramInfo.ClrParameterizedCtor = parameterized;
            paramInfo.ClrInitializerProperties = initializers;
        }
        return AttachMixedContent(
            AttachWildcards(
                AttachNamespaceDeclarations(
                    AttachTypeConverterAndExtensionData(paramInfo, type, typeConverter, extensionDataProperty, extensionDataField),
                    type, namespaceDeclarationsProperty, namespaceDeclarationsField),
                wildcards),
            type, mixedContentProperty, mixedContentField);
    }

    private static XmlTypeInfo AttachTypeConverterAndExtensionData(
        XmlTypeInfo info,
        Type type,
        XmlConverter? typeConverter,
        PropertyInfo? extensionDataProperty,
        FieldInfo? extensionDataField)
    {
        if (typeConverter is not null)
            info = info.WithConverter(typeConverter);
        if (extensionDataProperty is not null)
        {
            if (extensionDataProperty.GetMethod is null)
                throw new InvalidOperationException($"[XmlExtensionData] property '{extensionDataProperty.Name}' on '{type}' requires a getter.");
            var extGetInvoker = MethodInvoker.Create(extensionDataProperty.GetMethod);
            Func<object, object?> extGet = o =>
            {
                try { return extGetInvoker.Invoke(o); }
                catch (Exception ex) { throw new TargetInvocationException(ex); }
            };
            Action<object, object?>? extSet = null;
            if (extensionDataProperty.SetMethod is { } extSetMethod)
            {
                var extSetInvoker = MethodInvoker.Create(extSetMethod);
                extSet = (o, v) =>
                {
                    try { extSetInvoker.Invoke(o, v); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
            }
            info = info.WithExtensionData(extensionDataProperty.PropertyType, extGet, extSet);
        }
        else if (extensionDataField is not null)
        {
            Func<object, object?> extGet = extensionDataField.GetValue;
            Action<object, object?>? extSet = extensionDataField.IsInitOnly ? null : extensionDataField.SetValue;
            info = info.WithExtensionData(extensionDataField.FieldType, extGet, extSet);
        }
        return info;
    }

    private static XmlPropertyInfo ApplyArrayItems(
        XmlPropertyInfo propertyInfo,
        XmlArrayItemAttribute[] stxItems,
        System.Xml.Serialization.XmlArrayItemAttribute[] bclItems)
    {
        if (stxItems.Length > 0)
        {
            if (stxItems.Length == 1 &&
                stxItems[0].Type is null && stxItems[0].IsNullable && stxItems[0].NestingLevel == 0)
            {
                return propertyInfo.WithCollectionItem(stxItems[0].ElementName, stxItems[0].Namespace);
            }
            for (int i = 0; i < stxItems.Length; i++)
            {
                var a = stxItems[i];
                propertyInfo = propertyInfo.WithCollectionItem(a.ElementName, a.Namespace, a.Type, a.IsNullable, a.NestingLevel);
            }
            return propertyInfo;
        }
        for (int i = 0; i < bclItems.Length; i++)
        {
            var a = bclItems[i];
            string? elemName = string.IsNullOrEmpty(a.ElementName) ? null : a.ElementName;
            propertyInfo = propertyInfo.WithCollectionItem(elemName, a.Namespace, a.Type, a.IsNullable, a.NestingLevel);
        }
        return propertyInfo;
    }

    private static bool IsNamespaceDeclarationsMember(MemberInfo member) =>
        member.IsDefined(typeof(XmlNamespaceDeclarationsAttribute), inherit: false) ||
        member.IsDefined(typeof(System.Xml.Serialization.XmlNamespaceDeclarationsAttribute), inherit: false);

    private static void ValidateNoConflictingNamespaceDeclarationsAttributes(MemberInfo member, Type ownerType)
    {
        if (member.IsDefined(typeof(XmlElementAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlAttributeAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlTextAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlRequiredAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlExtensionDataAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlAnyElementAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlAnyAttributeAttribute), inherit: false) ||
            member.IsDefined(typeof(XmlIgnoreAttribute), inherit: false))
        {
            throw new InvalidOperationException($"[XmlNamespaceDeclarations] member '{member.Name}' on '{ownerType}' cannot be combined with other XML mapping attributes.");
        }
    }

    private static XmlTypeInfo AttachNamespaceDeclarations(
        XmlTypeInfo info,
        Type type,
        PropertyInfo? nsProperty,
        FieldInfo? nsField)
    {
        if (nsProperty is not null)
        {
            Func<object, object?>? nsGet = null;
            if (nsProperty.GetMethod is { } nsGetMethod)
            {
                var getInvoker = MethodInvoker.Create(nsGetMethod);
                nsGet = o =>
                {
                    try { return getInvoker.Invoke(o); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
            }
            Action<object, object?>? nsSet = null;
            if (nsProperty.SetMethod is { } nsSetMethod)
            {
                var setInvoker = MethodInvoker.Create(nsSetMethod);
                nsSet = (o, v) =>
                {
                    try { setInvoker.Invoke(o, v); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
            }
            info = info.WithNamespaceDeclarations(nsProperty.PropertyType, nsGet, nsSet);
        }
        else if (nsField is not null)
        {
            Func<object, object?> nsGet = nsField.GetValue;
            Action<object, object?>? nsSet = nsField.IsInitOnly ? null : nsField.SetValue;
            info = info.WithNamespaceDeclarations(nsField.FieldType, nsGet, nsSet);
        }
        return info;
    }

    private static string ResolveImplicitMemberName(MemberInfo member, XmlNamingPolicy? typeNamingPolicy, XmlNamingPolicy? optionsNamingPolicy)
    {
        XmlNamingPolicy? policy = member.GetCustomAttribute<XmlNamingPolicyAttribute>(inherit: false)?.NamingPolicy
            ?? typeNamingPolicy
            ?? optionsNamingPolicy;
        if (policy is null)
            return member.Name;
        string? converted = policy.ConvertName(member.Name);
        if (converted is null)
            throw new InvalidOperationException($"Naming policy '{policy.GetType()}' returned null for member '{member.Name}'.");
        return converted;
    }

    private static bool IsExplicitlyIncluded(PropertyInfo property) =>
        Attribute.IsDefined(property, typeof(XmlIncludeMemberAttribute), inherit: true);

    private static bool HasReadableGetter(PropertyInfo property) =>
        property.GetMethod is not null && (property.GetMethod.IsPublic || IsExplicitlyIncluded(property));

    private static bool HasWritableSetter(PropertyInfo property) =>
        property.SetMethod is not null && (property.SetMethod.IsPublic || IsExplicitlyIncluded(property));

    private static bool IsOutParameter(ParameterInfo parameter) =>
        parameter.ParameterType.IsByRef && parameter.IsOut;

    private static Type GetParameterElementType(ParameterInfo parameter) =>
        parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;

    [RequiresUnreferencedCode("Inspects non-public properties decorated with XmlIncludeMemberAttribute via reflection.")]
    private static PropertyInfo[] DiscoverProperties(Type type, out PropertyInfo? extensionDataProperty,
        out PropertyInfo? namespaceDeclarationsProperty, out PropertyInfo? mixedContentProperty, out List<PropertyInfo>? wildcards)
    {
        wildcards = null;
        extensionDataProperty = null;
        namespaceDeclarationsProperty = null;
        mixedContentProperty = null;
        PropertyInfo[] rawPublicProps = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        var publicProps = new List<PropertyInfo>(rawPublicProps.Length);
        foreach (PropertyInfo prop in rawPublicProps)
        {
            if (IsNamespaceDeclarationsMember(prop))
            {
                if (prop.GetIndexParameters().Length != 0)
                    throw new InvalidOperationException($"[XmlNamespaceDeclarations] property '{prop.Name}' on '{type}' cannot be an indexer.");
                ValidateNoConflictingNamespaceDeclarationsAttributes(prop, type);
                if (namespaceDeclarationsProperty is not null)
                    throw new InvalidOperationException($"Type '{type}' cannot declare more than one [XmlNamespaceDeclarations] member.");
                namespaceDeclarationsProperty = prop;
                continue;
            }
            if (prop.GetIndexParameters().Length == 0 && IsMixedContentCandidate(prop, prop.PropertyType))
            {
                if (mixedContentProperty is not null)
                    throw new InvalidOperationException($"Type '{type}' cannot declare more than one mixed-content member.");
                mixedContentProperty = prop;
                continue;
            }
            if (CollectWildcard(prop, ref wildcards)) continue;
            if (prop.IsDefined(typeof(XmlExtensionDataAttribute), inherit: false))
            {
                if (prop.GetIndexParameters().Length != 0)
                    throw new InvalidOperationException($"[XmlExtensionData] property '{prop.Name}' on '{type}' cannot be an indexer.");
                if (extensionDataProperty is not null)
                    throw new InvalidOperationException($"Type '{type}' cannot declare more than one [XmlExtensionData] member.");
                extensionDataProperty = prop;
                continue;
            }
            publicProps.Add(prop);
        }
        List<PropertyInfo>? extra = null;
        HashSet<MethodInfo>? seenGetters = null;
        for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            foreach (PropertyInfo prop in current.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (IsNamespaceDeclarationsMember(prop))
                    throw new InvalidOperationException($"[XmlNamespaceDeclarations] property '{prop.Name}' on '{type}' must be an instance property.");
                CollectWildcard(prop, ref wildcards);
            }
            foreach (PropertyInfo prop in current.GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (IsNamespaceDeclarationsMember(prop))
                {
                    if (prop.GetIndexParameters().Length != 0)
                        throw new InvalidOperationException($"[XmlNamespaceDeclarations] property '{prop.Name}' on '{type}' cannot be an indexer.");
                    ValidateNoConflictingNamespaceDeclarationsAttributes(prop, type);
                    if (namespaceDeclarationsProperty is not null)
                        throw new InvalidOperationException($"Type '{type}' cannot declare more than one [XmlNamespaceDeclarations] member.");
                    namespaceDeclarationsProperty = prop;
                    continue;
                }
                if (prop.GetIndexParameters().Length == 0 && Attribute.IsDefined(prop, typeof(XmlIncludeMemberAttribute), inherit: true) &&
                    IsMixedContentCandidate(prop, prop.PropertyType))
                {
                    if (mixedContentProperty is not null)
                        throw new InvalidOperationException($"Type '{type}' cannot declare more than one mixed-content member.");
                    mixedContentProperty = prop;
                    continue;
                }
                if (CollectWildcard(prop, ref wildcards)) continue;
                if (prop.IsDefined(typeof(XmlExtensionDataAttribute), inherit: false))
                {
                    if (prop.GetIndexParameters().Length != 0)
                        throw new InvalidOperationException($"[XmlExtensionData] property '{prop.Name}' on '{type}' cannot be an indexer.");
                    if (extensionDataProperty is not null)
                        throw new InvalidOperationException($"Type '{type}' cannot declare more than one [XmlExtensionData] member.");
                    extensionDataProperty = prop;
                    continue;
                }
                if (prop.GetIndexParameters().Length != 0 || !Attribute.IsDefined(prop, typeof(XmlIncludeMemberAttribute), inherit: true))
                    continue;
                if (prop.GetMethod is null)
                    continue;
                if (seenGetters is null)
                {
                    seenGetters = new HashSet<MethodInfo>();
                    foreach (PropertyInfo pub in publicProps)
                    {
                        if (pub.GetMethod is { } g)
                            seenGetters.Add(g.GetBaseDefinition());
                    }
                }
                if (!seenGetters.Add(prop.GetMethod.GetBaseDefinition()))
                    continue;
                extra ??= new List<PropertyInfo>(publicProps.Count + 4);
                extra.Add(prop);
            }
        }
        if (extra is null)
            return publicProps.ToArray();
        var all = new PropertyInfo[publicProps.Count + extra.Count];
        publicProps.CopyTo(all, 0);
        extra.CopyTo(all, publicProps.Count);
        return all;
    }

    private static Func<object>? CreateZeroOrOutOnlyFactory(ConstructorInfo? constructor)
    {
        if (constructor is null)
            return null;
        ParameterInfo[] rawParams = constructor.GetParameters();
        if (rawParams.Length == 0)
        {
            var ctorInvoker = ConstructorInvoker.Create(constructor);
            return () =>
            {
                try { return ctorInvoker.Invoke(); }
                catch (Exception ex) { throw new TargetInvocationException(ex); }
            };
        }
        int count = rawParams.Length;
        return () => constructor.Invoke(new object?[count]);
    }

    [RequiresUnreferencedCode("Open generic derived type binding inspects generic base types and interfaces via reflection.")]
    [RequiresDynamicCode("Open generic derived type binding calls Type.MakeGenericType at runtime.")]
    private static Type ResolveExplicitDerivedTarget(Type baseType, Type candidateType)
    {
        if (candidateType.IsGenericTypeDefinition)
        {
            if (!OpenGenericDerivedTypeBinder.TryResolveOpenGenericDerivedType(baseType, candidateType, out Type? closed, out string? reason))
                throw new InvalidOperationException($"Cannot bind open generic derived type '{candidateType}' to '{baseType}': {reason}");
            return closed;
        }

        bool isDerived = baseType.IsInterface
            ? baseType.IsAssignableFrom(candidateType) && candidateType != baseType
            : candidateType.IsSubclassOf(baseType);
        if (!isDerived)
            throw new ArgumentException($"Included type '{candidateType}' must derive from '{baseType}'.", nameof(baseType));
        return candidateType;
    }

    private static XmlIgnoreCondition? GetIgnoreCondition(PropertyInfo property)
    {
        var condition = property.GetCustomAttribute<XmlIgnoreAttribute>()?.Condition;
        if (condition is not (null or XmlIgnoreCondition.Never or XmlIgnoreCondition.Always or XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull or XmlIgnoreCondition.WhenWriting or XmlIgnoreCondition.WhenReading))
            throw new InvalidOperationException($"Invalid XmlIgnore condition on property '{property.Name}'.");
        return condition;
    }

    [RequiresDynamicCode("Default value creation for unreferenced value types may require runtime code generation.")]
    private static object? ConstructorDefault(ParameterInfo parameter)
    {
        var type = GetParameterElementType(parameter);
        object? value = parameter.IsOptional && parameter.HasDefaultValue ? parameter.DefaultValue : null;
        if (ReferenceEquals(value, DBNull.Value) || ReferenceEquals(value, Missing.Value))
            throw new NotSupportedException("A constructor default must be a typed value, not a reflection sentinel.");
        if (value is null)
            return DefaultValueForType(type);
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsEnum ? Enum.ToObject(underlying, value) : value;
    }

    [RequiresDynamicCode("Default value creation for unreferenced value types may require runtime code generation.")]
    private static object? DefaultValueForType(Type type) =>
        type.IsValueType && Nullable.GetUnderlyingType(type) is null ? Array.CreateInstance(type, 1).GetValue(0) : null;

    private static bool IsInitOnly(PropertyInfo property) =>
        property.SetMethod?.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)) == true;

    private static bool IsSupportedParameterizedMemberType(Type memberType) =>
        !memberType.IsByRefLike &&
        !memberType.IsPointer &&
        !memberType.IsFunctionPointer &&
        !XmlTypeInfo.IsAsyncEnumerableType(memberType);

    private static bool IsChoiceMember(MemberInfo member)
    {
        bool inherit = !HasDeclaredElementOrChoiceAttribute(member);
        var stxElements = member.GetCustomAttributes<XmlElementAttribute>(inherit).ToArray();
        if (stxElements.Length > 0)
            return stxElements.Length > 1 || stxElements[0].Type is not null;
        var bclElements = member.GetCustomAttributes<System.Xml.Serialization.XmlElementAttribute>(inherit).ToArray();
        return bclElements.Length > 0 && (bclElements.Length > 1 || bclElements[0].Type is not null);
    }

    private static bool IsUserErrorObsolete(ConstructorInfo ctor)
    {
        var obsolete = ctor.GetCustomAttribute<ObsoleteAttribute>();
        if (obsolete?.IsError != true)
            return false;
        // The C# compiler emits [Obsolete(..., true)] paired with [CompilerFeatureRequired("RequiredMembers")]
        // on constructors of types declaring `required` members without [SetsRequiredMembers].
        if (string.Equals(obsolete.Message, "Constructors of types with required members are not supported in this version of your compiler.", StringComparison.Ordinal) &&
            obsolete.DiagnosticId is null &&
            ctor.GetCustomAttributes<CompilerFeatureRequiredAttribute>()
                .Any(a => string.Equals(a.FeatureName, CompilerFeatureRequiredAttribute.RequiredMembers, StringComparison.Ordinal)))
        {
            return false;
        }
        return true;
    }

    private static bool IsRecordEqualityContract(PropertyInfo property) =>
        string.Equals(property.Name, "EqualityContract", StringComparison.Ordinal) &&
        property.PropertyType == typeof(Type) &&
        property.GetMethod is { IsPublic: false, IsStatic: false } &&
        property.GetMethod.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);

    private static bool HasInstanceFields(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields)]
        Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly).Length > 0;

    private static bool IsKeyValuePairType(Type type) =>
        type.IsValueType && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);

    private static bool IsGenericValueTupleType(Type type)
    {
        if (!type.IsValueType || !type.IsGenericType)
            return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(ValueTuple<>)
            || def == typeof(ValueTuple<,>)
            || def == typeof(ValueTuple<,,>)
            || def == typeof(ValueTuple<,,,>)
            || def == typeof(ValueTuple<,,,,>)
            || def == typeof(ValueTuple<,,,,,>)
            || def == typeof(ValueTuple<,,,,,,>)
            || def == typeof(ValueTuple<,,,,,,,>);
    }

    private static bool IsGenericTupleType(Type type)
    {
        if (!type.IsClass || !type.IsGenericType)
            return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(Tuple<>)
            || def == typeof(Tuple<,>)
            || def == typeof(Tuple<,,>)
            || def == typeof(Tuple<,,,>)
            || def == typeof(Tuple<,,,,>)
            || def == typeof(Tuple<,,,,,>)
            || def == typeof(Tuple<,,,,,,>)
            || def == typeof(Tuple<,,,,,,,>);
    }

    private static string ResolveDefaultRootName(Type type)
    {
        string name = type.Name;
        if (IsKeyValuePairType(type) || IsGenericValueTupleType(type) || IsGenericTupleType(type))
        {
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            if (tick >= 0)
                name = name[..tick];
        }
        return XmlNameCharacters.EncodeLocalName(name);
    }

    private static readonly string[] s_valueTupleFieldNames = ["Item1", "Item2", "Item3", "Item4", "Item5", "Item6", "Item7", "Rest"];

    [RequiresUnreferencedCode("Reflection-based XML contracts inspect public fields and constructors of ValueTuple types.")]
    [RequiresDynamicCode("Reflection-based XML contracts may require runtime code generation for ValueTuple accessors and defaults.")]
    private static XmlTypeInfo BuildValueTupleTypeInfo(
        Type type,
        XmlNamingPolicy? typeNamingPolicy,
        XmlNamingPolicy? propertyNamingPolicy,
        XmlSerializerOptions? options)
    {
        ConstructorInfo[] ctors = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public);
        if (ctors.Length != 1)
            throw new NotSupportedException($"'{type}' is not a supported concrete object contract.");
        ConstructorInfo ctor = ctors[0];
        ParameterInfo[] ctorParams = ctor.GetParameters();
        if (ctorParams.Length == 8 &&
            ctorParams[7].ParameterType != typeof(ValueTuple) &&
            !IsGenericValueTupleType(ctorParams[7].ParameterType))
            throw new NotSupportedException($"'{type}' is not a supported concrete object contract.");
        var properties = new XmlPropertyInfo[ctorParams.Length];
        var defaults = new object?[ctorParams.Length];
        var nullableContext = new NullabilityInfoContext();
        XmlSerializerOptions effectiveOptions = options ?? XmlSerializerOptions.Default;

        for (int i = 0; i < ctorParams.Length; i++)
        {
            string clrFieldName = s_valueTupleFieldNames[i];
            FieldInfo? field = type.GetField(clrFieldName, BindingFlags.Instance | BindingFlags.Public);
            if (field is null || field.FieldType != ctorParams[i].ParameterType || !IsSupportedParameterizedMemberType(field.FieldType))
                throw new NotSupportedException($"'{type}' is not a supported concrete object contract.");

            bool canBeNull = !field.FieldType.IsValueType || Nullable.GetUnderlyingType(field.FieldType) is not null;
            NullabilityInfo nullable = nullableContext.Create(field);
            Func<object, object?> fieldGet;
            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                var objParam = Expression.Parameter(typeof(object), "o");
                var fieldExpr = Expression.Field(Expression.Unbox(objParam, type), field);
                fieldGet = Expression.Lambda<Func<object, object?>>(Expression.Convert(fieldExpr, typeof(object)), objParam).Compile();
            }
            else
            {
                fieldGet = field.GetValue;
            }

            string wireName = ResolveImplicitMemberName(field, typeNamingPolicy, propertyNamingPolicy);
            var propInfo = new XmlPropertyInfo(
                wireName,
                field.FieldType,
                fieldGet,
                set: null,
                XmlMemberKind.Element,
                namespaceUri: "",
                isRequired: false,
                order: 0,
                shouldSerialize: null,
                isGetNullable: canBeNull && nullable.ReadState != NullabilityState.NotNull,
                isSetNullable: canBeNull && nullable.WriteState != NullabilityState.NotNull,
                ignoreCondition: null);
            propInfo.ClrField = field;
            XmlConverter? memberConverter = XmlConverterResolver.ResolveForMember(field, field.FieldType, effectiveOptions);
            if (memberConverter is not null)
                propInfo = propInfo.WithConverter(memberConverter);

            properties[i] = propInfo;
            defaults[i] = DefaultValueForType(field.FieldType);
        }

        ConstructorInvoker invoker = ConstructorInvoker.Create(ctor);
        return new XmlTypeInfo(
            type,
            ResolveDefaultRootName(type),
            createObject: null,
            properties,
            namespaceUri: "",
            onSerializing: null,
            onSerialized: null,
            onDeserializing: null,
            onDeserialized: null,
            unmappedMemberHandling: null,
            createObjectWithArgs: args => invoker.Invoke(args.AsSpan()),
            constructorParameters: properties,
            constructorParameterDefaults: defaults,
            requiredConstructorParameters: properties);
    }

    [RequiresUnreferencedCode("Reflection-based XML contracts inspect declared properties across the inheritance hierarchy.")]
    private static bool ConstructorHierarchy(Type type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (Type? current = type; current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
        {
            if (current is null || !current.IsVisible || current.ContainsGenericParameters) return false;
            foreach (string name in current.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                BindingFlags.Static | BindingFlags.DeclaredOnly).Where(p => !IsRecordEqualityContract(p)).Select(p => p.Name).Distinct(StringComparer.Ordinal))
                if (!names.Add(name)) return false;
        }
        return true;
    }

    [RequiresUnreferencedCode("Reflection-based XML contracts inspect public constructors and declared members.")]
    private static ConstructorInfo? ParameterizedConstructor(
        Type type,
        PropertyInfo[] members,
        List<FieldInfo> includedFields,
        ConstructorInfo? selected,
        bool preserveInitOnlyPropertyDefaults,
        bool hasNonPublicParameterlessCtor,
        out int[] parameterIndices,
        out PropertyInfo[] initializers,
        out bool useImplicitStructInit)
    {
        parameterIndices = []; initializers = []; useImplicitStructInit = false;
        if (!type.IsVisible || type.ContainsGenericParameters || Scalar.IsSupported(type) ||
            typeof(System.Collections.IEnumerable).IsAssignableFrom(type) || XmlTypeInfo.IsAsyncEnumerableType(type)) return null;
        var zero = selected is null ? type.GetConstructor(Type.EmptyTypes) : null;
        var constructors = zero is not null ? new[] { zero } : selected is null
            ? type.GetConstructors(BindingFlags.Instance | BindingFlags.Public).Take(2).ToArray() : new[] { selected };
        bool implicitStructZero = type.IsValueType && !hasNonPublicParameterlessCtor && selected is null && zero is null && constructors.Length == 0;
        if (!implicitStructZero && (constructors.Length != 1 || IsUserErrorObsolete(constructors[0]) ||
            constructors[0].CallingConvention.HasFlag(CallingConventions.VarArgs))) return null;
        var allRawParams = implicitStructZero ? [] : constructors[0].GetParameters();
        var parameters = allRawParams.Where(p => !IsOutParameter(p)).ToArray();
        var properties = members.Where(p => HasReadableGetter(p) && p.GetIndexParameters().Length == 0 &&
            GetIgnoreCondition(p) != XmlIgnoreCondition.Always).ToArray();
        if (parameters.Length == 0)
        {
            if (preserveInitOnlyPropertyDefaults || !properties.Any(IsInitOnly)) return null;
            // Zero-INIT excludes required members throughout the chain, even with SetsRequiredMembers.
            for (var current = type; current is not null; current = current.BaseType)
                if (current.GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Any(m => m.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute)))) return null;
        }
        if (parameters.Length > 32 || properties.Length < 1 || properties.Length + includedFields.Count > 32 || parameters.Length > properties.Length ||
            properties.Any(p => !IsSupportedParameterizedMemberType(p.PropertyType) || p.GetMethod!.ReturnType.IsByRef ||
                p.GetCustomAttribute<XmlObjectCreationHandlingAttribute>()?.Handling == XmlObjectCreationHandling.Populate ||
                IsChoiceMember(p)) ||
            includedFields.Exists(f => f.IsInitOnly || !IsSupportedParameterizedMemberType(f.FieldType) || IsChoiceMember(f)) ||
            allRawParams.Any(p => (!IsOutParameter(p) && p.IsOptional != p.HasDefaultValue) ||
                p.IsDefined(typeof(ParamArrayAttribute), inherit: false))) return null;
        if (type.BaseType != typeof(object) && type.BaseType != typeof(ValueType) && !ConstructorHierarchy(type)) return null;
        var indices = new int[parameters.Length]; var seen = new HashSet<int>();
        // ponytail: at most 32 members; index CLR keys if the admission limit grows.
        for (int i = 0; i < parameters.Length; i++)
        {
            Type elemType = GetParameterElementType(parameters[i]);
            var matches = properties.Select((p, index) => (p, index)).Where(v => v.p.PropertyType == elemType &&
                string.Equals(v.p.Name, parameters[i].Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length != 1 || !seen.Add(matches[0].index)) return null;
            indices[i] = matches[0].index;
        }
        if (properties.Where((property, index) => !seen.Contains(index)).Any(p => !HasWritableSetter(p))) return null;
        initializers = preserveInitOnlyPropertyDefaults
            ? []
            : properties.Where((property, index) => !seen.Contains(index) && IsInitOnly(property))
                .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        parameterIndices = indices.Concat(initializers.Select(p => Array.IndexOf(properties, p))).ToArray();
        if (implicitStructZero)
        {
            useImplicitStructInit = true;
            return null;
        }
        return constructors[0];
    }
}
