using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Serialization;

/// <summary>Internal hook allowing <see cref="XmlSerializer"/> to query DataContract root and collection item names.</summary>
internal interface IDataContractMetadataProvider
{
    XmlExpandedName GetRootName(Type type);
    bool TryGetCollectionItemInfo(Type collectionType, Type itemType, out string itemName, out string itemNamespace);
}

/// <summary>Configures DataContract serialization behavior for <see cref="DataContractXmlTypeInfoResolver"/>.</summary>
public sealed class XmlDataContractOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether object references are preserved for all reference types
    /// using <c>z:Id</c>/<c>z:Ref</c> attributes in <see cref="XmlReferenceHandler.DataContractReferenceNamespace"/>.
    /// When <see langword="false"/> (the default), reference preservation is still applied to types marked with
    /// <c>[DataContract(IsReference = true)]</c>.
    /// </summary>
    public bool PreserveObjectReferences { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="IExtensibleDataObject"/> round-trip extension data is ignored.
    /// Defaults to <see langword="false"/>.
    /// </summary>
    public bool IgnoreExtensionDataObject { get; set; }

    /// <summary>
    /// Gets the collection of additional known types registered globally for polymorphic <c>xsi:type</c> resolution.
    /// </summary>
    public IList<Type> KnownTypes { get; } = new List<Type>();

    internal XmlDataContractOptions Clone()
    {
        var copy = new XmlDataContractOptions
        {
            PreserveObjectReferences = PreserveObjectReferences,
            IgnoreExtensionDataObject = IgnoreExtensionDataObject
        };
        for (int i = 0; i < KnownTypes.Count; i++)
            copy.KnownTypes.Add(KnownTypes[i]);
        return copy;
    }
}

/// <summary>
/// Reflection-backed <see cref="IXmlTypeInfoResolver"/> implementing WCF <see cref="DataContractSerializer"/>
/// contract discovery (<see cref="DataContractAttribute"/>, <see cref="DataMemberAttribute"/>,
/// <see cref="KnownTypeAttribute"/>, <see cref="IgnoreDataMemberAttribute"/>, <see cref="CollectionDataContractAttribute"/>,
/// <see cref="EnumMemberAttribute"/>, <see cref="IExtensibleDataObject"/>, and serialization lifecycle callbacks).
/// </summary>
public sealed class DataContractXmlTypeInfoResolver : IXmlTypeInfoResolver, IOptionsAwareXmlTypeInfoResolver, IDataContractMetadataProvider
{
    private readonly XmlDataContractOptions _options;
    private readonly ConcurrentDictionary<Type, XmlTypeInfo> _cache = new();

    /// <summary>Gets the shared default <see cref="DataContractXmlTypeInfoResolver"/> instance.</summary>
    public static DataContractXmlTypeInfoResolver Instance
    {
        [RequiresUnreferencedCode("Reflection-based DataContract discovery may reference members removed by trimming.")]
        [RequiresDynamicCode("Reflection-based DataContract discovery may require runtime code generation.")]
        get;
    } = CreateInstance();

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public Instance getter warns when obtaining the reflection resolver.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The public Instance getter warns when obtaining the reflection resolver.")]
    private static DataContractXmlTypeInfoResolver CreateInstance() => new();

    /// <summary>Initializes a new <see cref="DataContractXmlTypeInfoResolver"/> with optional DataContract settings.</summary>
    [RequiresUnreferencedCode("Reflection-based DataContract discovery may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based DataContract discovery may require runtime code generation.")]
    public DataContractXmlTypeInfoResolver(XmlDataContractOptions? options = null)
    {
        _options = options?.Clone() ?? new XmlDataContractOptions();
    }

    /// <summary>
    /// Creates a preconfigured <see cref="XmlSerializerOptions"/> instance for WCF <see cref="DataContractSerializer"/>
    /// wire compatibility (DataContract resolver, <c>xsi:type</c> polymorphism, <c>z:Id</c>/<c>z:Ref</c> reference
    /// preservation, and DataContract enum/dictionary/<see cref="DateTimeOffset"/> converters).
    /// </summary>
    [RequiresUnreferencedCode("Reflection-based DataContract discovery may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based DataContract discovery may require runtime code generation.")]
    public static XmlSerializerOptions CreateOptions(XmlDataContractOptions? options = null)
    {
        var resolver = new DataContractXmlTypeInfoResolver(options);
        var serializerOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = resolver,
            UseXsiTypeDiscriminator = true,
            DefaultIgnoreCondition = XmlIgnoreCondition.Never,
            ReferenceHandler = resolver._options.PreserveObjectReferences
                ? XmlReferenceHandler.PreserveDataContract
                : XmlReferenceHandler.PreserveDataContractIsReference
        };
        serializerOptions.Converters.Add(DataContractDateTimeOffsetConverter.Instance);
        serializerOptions.Converters.Add(DataContractNullableDateTimeOffsetConverter.Instance);
        serializerOptions.Converters.Add(DataContractEnumConverterFactory.Instance);
        serializerOptions.Converters.Add(DataContractDictionaryConverterFactory.Instance);
        return serializerOptions;
    }

    /// <inheritdoc />
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    public XmlTypeInfo? GetTypeInfo(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return GetTypeInfoCore(type);
    }

    internal XmlTypeInfo? TryGetTypeInfoNoSideEffects(Type type)
    {
        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        if (_cache.TryGetValue(actualType, out XmlTypeInfo? cached))
            return cached;
        if (HasKnownTypeProviderMethod(actualType))
            return null;
        return GetTypeInfo(actualType);
    }

    private static bool HasKnownTypeProviderMethod(Type type)
    {
        for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            foreach (KnownTypeAttribute attr in current.GetCustomAttributes<KnownTypeAttribute>(inherit: false))
            {
                if (!string.IsNullOrEmpty(attr.MethodName))
                    return true;
            }
        }
        return false;
    }

    XmlTypeInfo? IOptionsAwareXmlTypeInfoResolver.GetTypeInfo(Type type, XmlSerializerOptions options) =>
        GetTypeInfo(type);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    XmlExpandedName IDataContractMetadataProvider.GetRootName(Type type) =>
        new(DataContractNaming.GetWireName(type), DataContractNaming.GetNamespace(type));

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The public constructor and Instance getter warn when obtaining a reflection resolver.")]
    bool IDataContractMetadataProvider.TryGetCollectionItemInfo(Type collectionType, Type itemType, out string itemName, out string itemNamespace)
    {
        (itemName, itemNamespace) = DataContractNaming.GetCollectionItemInfo(collectionType, itemType);
        return true;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based DataContract discovery may require runtime code generation.")]
    private XmlTypeInfo? GetTypeInfoCore(Type type)
    {
        XmlSerializerOptions.VerifyReflectionContractDiscoveryEnabled();
        Type actualType = Nullable.GetUnderlyingType(type) ?? type;
        if (actualType == typeof(object) || actualType.ContainsGenericParameters)
            throw new NotSupportedException($"'{type}' is not a supported DataContract type.");

        if (_cache.TryGetValue(actualType, out XmlTypeInfo? cached))
            return cached;

        XmlTypeInfo built = BuildTypeInfo(actualType);
        return _cache.GetOrAdd(actualType, built);
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery may reference members removed by trimming.")]
    [RequiresDynamicCode("Reflection-based DataContract discovery may require runtime code generation.")]
    private XmlTypeInfo BuildTypeInfo(Type type)
    {
        string rootName = DataContractNaming.GetWireName(type);
        string rootNamespace = DataContractNaming.GetNamespace(type);
        bool isReference = ResolveIsReference(type);

        List<XmlPropertyInfo> properties = DiscoverMembers(type);

        Action<object>? onSerializing = BuildCallbackChain<OnSerializingAttribute>(type);
        Action<object>? onSerialized = BuildCallbackChain<OnSerializedAttribute>(type);
        Action<object>? onDeserializing = BuildCallbackChain<OnDeserializingAttribute>(type);
        Action<object>? onDeserialized = BuildCallbackChain<OnDeserializedAttribute>(type);

        Func<object>? factory = type.IsAbstract || type.IsInterface ? null : BuildObjectFactory(type);

        XmlTypeInfo info = new(
            type,
            rootName,
            factory,
            properties,
            rootNamespace,
            onSerializing,
            onSerialized,
            onDeserializing,
            onDeserialized);

        if (isReference)
            info = info.WithIsReference(true);

        if (!_options.IgnoreExtensionDataObject && typeof(IExtensibleDataObject).IsAssignableFrom(type))
        {
            info = info.WithExtensionData(
                typeof(ExtensionDataObject),
                static obj => ((IExtensibleDataObject)obj).ExtensionData,
                static (obj, value) => ((IExtensibleDataObject)obj).ExtensionData = (ExtensionDataObject?)value);
        }

        List<Type> knownTypes = DiscoverKnownTypes(type);
        if (knownTypes.Count > 0)
        {
            var derivedEntries = new List<KeyValuePair<string, XmlTypeInfo>>(knownTypes.Count);
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Type derivedType in knownTypes)
            {
                if (derivedType.IsAbstract || derivedType.IsInterface)
                    continue;
                XmlTypeInfo? derivedInfo = GetTypeInfoCore(derivedType);
                if (derivedInfo is null)
                    continue;
                XmlTypeInfo leafInfo = derivedInfo.PolymorphicBase ?? derivedInfo;
                string discriminator = leafInfo.RootName.Name;
                if (seenNames.Add(discriminator))
                    derivedEntries.Add(new KeyValuePair<string, XmlTypeInfo>(discriminator, leafInfo));
            }
            if (derivedEntries.Count > 0)
                info = info.WithDerivedTypes(derivedEntries);
        }

        return info;
    }

    private static bool ResolveIsReference(Type type)
    {
        for (Type? current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            if (current.GetCustomAttribute<DataContractAttribute>(inherit: false) is { } dc)
            {
                if (dc.IsReferenceSetExplicitly)
                    return dc.IsReference;
            }
        }
        return false;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects object constructors.")]
    private static Func<object> BuildObjectFactory(Type type)
    {
        if (type.IsValueType)
            return () => RuntimeHelpers.GetUninitializedObject(type);

        ConstructorInfo? defaultCtor = type.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            Type.EmptyTypes,
            modifiers: null);

        if (defaultCtor is { IsPublic: true })
        {
            var ctorInvoker = ConstructorInvoker.Create(defaultCtor);
            return () =>
            {
                try { return ctorInvoker.Invoke(); }
                catch (Exception ex) { throw new TargetInvocationException(ex); }
            };
        }

        return () => RuntimeHelpers.GetUninitializedObject(type);
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects members across the inheritance hierarchy.")]
    private static List<XmlPropertyInfo> DiscoverMembers(Type type)
    {
        var hierarchy = new List<Type>();
        for (Type? current = type; current is not null && current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
            hierarchy.Add(current);
        hierarchy.Reverse();

        var result = new List<XmlPropertyInfo>();
        var nullableContext = new NullabilityInfoContext();
        int globalOrder = 0;

        foreach (Type declaring in hierarchy)
        {
            bool hasDataContract = declaring.IsDefined(typeof(DataContractAttribute), inherit: false);
            string declaringNs = DataContractNaming.GetNamespace(declaring);
            var levelMembers = new List<(int Order, string WireName, XmlPropertyInfo Prop)>();

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            foreach (PropertyInfo prop in declaring.GetProperties(flags))
            {
                if (prop.GetIndexParameters().Length != 0)
                    continue;
                if (prop.GetMethod is not null && prop.GetMethod.GetBaseDefinition() != prop.GetMethod)
                    continue;

                DataMemberAttribute? dm = prop.GetCustomAttribute<DataMemberAttribute>(inherit: false);
                if (hasDataContract)
                {
                    if (dm is null)
                        continue;
                }
                else
                {
                    if (prop.IsDefined(typeof(IgnoreDataMemberAttribute), inherit: false))
                        continue;
                    if (prop.GetMethod is not { IsPublic: true } || prop.SetMethod is not { IsPublic: true })
                        continue;
                    if (typeof(IExtensibleDataObject).IsAssignableFrom(declaring) &&
                        string.Equals(prop.Name, nameof(IExtensibleDataObject.ExtensionData), StringComparison.Ordinal) &&
                        prop.PropertyType == typeof(ExtensionDataObject))
                        continue;
                }

                if (prop.GetMethod is null)
                    throw new InvalidOperationException($"DataMember property '{declaring.Name}.{prop.Name}' must have a getter.");

                string wireName = dm?.IsNameSetExplicitly == true && !string.IsNullOrEmpty(dm.Name)
                    ? Internal.XmlNameCharacters.EncodeLocalName(dm.Name)
                    : Internal.XmlNameCharacters.EncodeLocalName(prop.Name);
                int dcOrder = dm?.Order ?? -1;
                bool emitDefault = dm?.EmitDefaultValue ?? true;
                bool isRequired = (dm?.IsRequired ?? false) || prop.IsDefined(typeof(RequiredMemberAttribute), inherit: false);

                var getInvoker = MethodInvoker.Create(prop.GetMethod);
                Func<object, object?> getter = obj =>
                {
                    try { return getInvoker.Invoke(obj); }
                    catch (Exception ex) { throw new TargetInvocationException(ex); }
                };
                Action<object, object?>? setter = null;
                if (prop.SetMethod is { } setMethod)
                {
                    var setInvoker = MethodInvoker.Create(setMethod);
                    setter = (obj, val) =>
                    {
                        try { setInvoker.Invoke(obj, val); }
                        catch (Exception ex) { throw new TargetInvocationException(ex); }
                    };
                }

                PropertyInfo nullabilityProp = declaring != type && declaring.IsGenericType
                    ? FindReflectedProperty(type, prop)
                    : prop;
                XmlPropertyInfo xmlProp = CreateDataContractProperty(
                    wireName, prop.PropertyType, getter, setter, declaringNs, isRequired, emitDefault, nullableContext, prop, nullabilityProp);
                levelMembers.Add((dcOrder, wireName, xmlProp));
            }

            foreach (FieldInfo field in declaring.GetFields(flags))
            {
                if (field.IsLiteral || field.IsStatic)
                    continue;
                if (field.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                    continue;

                DataMemberAttribute? dm = field.GetCustomAttribute<DataMemberAttribute>(inherit: false);
                if (hasDataContract)
                {
                    if (dm is null)
                        continue;
                }
                else
                {
                    if (field.IsDefined(typeof(IgnoreDataMemberAttribute), inherit: false) ||
                        field.IsDefined(typeof(NonSerializedAttribute), inherit: false))
                        continue;
                    if (!field.IsPublic || field.IsInitOnly)
                        continue;
                }

                string wireName = dm?.IsNameSetExplicitly == true && !string.IsNullOrEmpty(dm.Name)
                    ? Internal.XmlNameCharacters.EncodeLocalName(dm.Name)
                    : Internal.XmlNameCharacters.EncodeLocalName(field.Name);
                int dcOrder = dm?.Order ?? -1;
                bool emitDefault = dm?.EmitDefaultValue ?? true;
                bool isRequired = (dm?.IsRequired ?? false) || field.IsDefined(typeof(RequiredMemberAttribute), inherit: false);

                Func<object, object?> getter;
                Action<object, object?> setter;
                if (RuntimeFeature.IsDynamicCodeSupported)
                {
                    ParameterExpression objParam = Expression.Parameter(typeof(object), "o");
                    MemberExpression fieldExpr = Expression.Field(Expression.Convert(objParam, field.DeclaringType!), field);
                    getter = Expression.Lambda<Func<object, object?>>(Expression.Convert(fieldExpr, typeof(object)), objParam).Compile();
                    if (!field.IsInitOnly && !field.DeclaringType!.IsValueType)
                    {
                        ParameterExpression valParam = Expression.Parameter(typeof(object), "v");
                        setter = Expression.Lambda<Action<object, object?>>(
                            Expression.Assign(fieldExpr, Expression.Convert(valParam, field.FieldType)),
                            objParam,
                            valParam).Compile();
                    }
                    else
                    {
                        setter = (obj, val) => field.SetValue(obj, val);
                    }
                }
                else
                {
                    getter = obj => field.GetValue(obj);
                    setter = (obj, val) => field.SetValue(obj, val);
                }

                FieldInfo nullabilityField = declaring != type && declaring.IsGenericType
                    ? FindReflectedField(type, field)
                    : field;
                XmlPropertyInfo xmlProp = CreateDataContractProperty(
                    wireName, field.FieldType, getter, setter, declaringNs, isRequired, emitDefault, nullableContext, clrProperty: null, nullabilityProperty: null, clrField: field, nullabilityField: nullabilityField);
                levelMembers.Add((dcOrder, wireName, xmlProp));
            }

            levelMembers.Sort(static (a, b) =>
            {
                int cmp = a.Order.CompareTo(b.Order);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.WireName, b.WireName);
            });

            foreach ((int _, string _, XmlPropertyInfo propInfo) in levelMembers)
            {
                result.Add(propInfo.WithOrder(globalOrder++));
            }
        }

        return result;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects inherited generic member nullability.")]
    private static PropertyInfo FindReflectedProperty(Type derivedType, PropertyInfo declaredProperty)
    {
        foreach (PropertyInfo candidate in derivedType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (candidate.MetadataToken == declaredProperty.MetadataToken && candidate.Module == declaredProperty.Module)
                return candidate;
        }
        return declaredProperty;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects inherited generic member nullability.")]
    private static FieldInfo FindReflectedField(Type derivedType, FieldInfo declaredField)
    {
        foreach (FieldInfo candidate in derivedType.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (candidate.MetadataToken == declaredField.MetadataToken && candidate.Module == declaredField.Module)
                return candidate;
        }
        return declaredField;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects member types.")]
    private static XmlPropertyInfo CreateDataContractProperty(
        string wireName,
        Type memberType,
        Func<object, object?> getter,
        Action<object, object?>? setter,
        string namespaceUri,
        bool isRequired,
        bool emitDefaultValue,
        NullabilityInfoContext nullableContext,
        PropertyInfo? clrProperty,
        PropertyInfo? nullabilityProperty = null,
        FieldInfo? clrField = null,
        FieldInfo? nullabilityField = null)
    {
        bool isNonScalarStruct = memberType.IsValueType &&
                                 Nullable.GetUnderlyingType(memberType) is null &&
                                 !Scalar.IsSupported(memberType);

        Func<object, object?, bool>? shouldSerialize = null;
        XmlIgnoreCondition ignoreCondition;
        if (!emitDefaultValue && isNonScalarStruct)
        {
            object defaultVal = RuntimeHelpers.GetUninitializedObject(memberType);
            shouldSerialize = (_, value) => value is not null && !Equals(value, defaultVal);
            ignoreCondition = XmlIgnoreCondition.Never;
        }
        else
        {
            ignoreCondition = emitDefaultValue ? XmlIgnoreCondition.Never : XmlIgnoreCondition.WhenWritingDefault;
        }

        bool canBeNull = !memberType.IsValueType || Nullable.GetUnderlyingType(memberType) is not null;
        NullabilityInfo? nullable = (nullabilityProperty ?? clrProperty) is { } targetProp
            ? nullableContext.Create(targetProp)
            : (nullabilityField ?? clrField) is { } targetField
                ? nullableContext.Create(targetField)
                : null;
        bool isGetNullable = canBeNull && nullable?.ReadState != NullabilityState.NotNull;
        bool isSetNullable = canBeNull && nullable?.WriteState != NullabilityState.NotNull;
        var xmlProp = new XmlPropertyInfo(
            wireName,
            memberType,
            getter,
            setter,
            XmlMemberKind.Element,
            namespaceUri,
            isRequired,
            order: 0,
            shouldSerialize,
            isGetNullable: isGetNullable,
            isSetNullable: isSetNullable,
            ignoreCondition: ignoreCondition);
        xmlProp.ClrProperty = clrProperty;
        xmlProp.ClrField = clrField;

        if (DataContractNaming.IsCollectionType(memberType, out Type? itemType))
        {
            (string itemName, string itemNs) = DataContractNaming.GetCollectionItemInfo(memberType, itemType);
            xmlProp = xmlProp.WithCollectionItem(itemName, itemNs);
        }

        return xmlProp;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects KnownTypeAttribute and static provider methods.")]
    private List<Type> DiscoverKnownTypes(Type baseType)
    {
        var discovered = new List<Type>();
        var visited = new HashSet<Type> { baseType };
        var queue = new Queue<Type>();

        void EnqueueCandidate(Type candidate)
        {
            if (candidate == baseType || candidate.ContainsGenericParameters)
                return;
            if (!baseType.IsAssignableFrom(candidate))
                return;
            if (visited.Add(candidate))
            {
                discovered.Add(candidate);
                queue.Enqueue(candidate);
            }
        }

        void ScanType(Type t)
        {
            foreach (KnownTypeAttribute attr in t.GetCustomAttributes<KnownTypeAttribute>(inherit: false))
            {
                if (attr.Type is not null)
                {
                    EnqueueCandidate(attr.Type);
                }
                else if (!string.IsNullOrEmpty(attr.MethodName))
                {
                    MethodInfo? method = t.GetMethod(
                        attr.MethodName,
                        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                        binder: null,
                        Type.EmptyTypes,
                        modifiers: null);
                    if (method is null)
                        throw new InvalidOperationException($"KnownType method '{attr.MethodName}' was not found on '{t}'.");
                    if (method.Invoke(null, null) is IEnumerable<Type> types)
                    {
                        foreach (Type candidate in types)
                        {
                            if (candidate is not null)
                                EnqueueCandidate(candidate);
                        }
                    }
                }
            }
        }

        ScanType(baseType);
        for (int i = 0; i < _options.KnownTypes.Count; i++)
        {
            Type globalKnown = _options.KnownTypes[i];
            if (globalKnown is not null)
                EnqueueCandidate(globalKnown);
        }

        while (queue.Count > 0)
        {
            Type next = queue.Dequeue();
            ScanType(next);
        }

        return discovered;
    }

    [RequiresUnreferencedCode("Reflection-based DataContract discovery inspects serialization callback methods.")]
    private static Action<object>? BuildCallbackChain<TAttribute>(Type type) where TAttribute : Attribute
    {
        var hierarchy = new List<Type>();
        for (Type? current = type; current is not null && current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
            hierarchy.Add(current);
        hierarchy.Reverse();

        var methods = new List<MethodInfo>();
        foreach (Type current in hierarchy)
        {
            foreach (MethodInfo method in current.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!method.IsDefined(typeof(TAttribute), inherit: false))
                    continue;
                ParameterInfo[] parameters = method.GetParameters();
                if (method.ReturnType != typeof(void) || parameters.Length != 1 || parameters[0].ParameterType != typeof(StreamingContext))
                    throw new InvalidOperationException($"DataContract callback '{current.Name}.{method.Name}' must have signature 'void Method(StreamingContext)'.");
                methods.Add(method);
            }
        }

        if (methods.Count == 0)
            return null;

        MethodInfo[] captured = methods.ToArray();
        return instance =>
        {
            object[] args = [default(StreamingContext)];
            for (int i = 0; i < captured.Length; i++)
                captured[i].Invoke(instance, args);
        };
    }
}
