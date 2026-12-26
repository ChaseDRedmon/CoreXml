using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using CoreXml.Internal;
using System.Text;

namespace CoreXml.Serialization.Metadata;

public enum XmlMemberKind { Element, Attribute, Text }

public interface IXmlTypeInfoResolver
{
    XmlTypeInfo? GetTypeInfo(Type type);
}

internal sealed record XmlCollectionItemRule(
    string? ElementName,
    string? NamespaceUri,
    Type? ItemType,
    bool IsNullable,
    int NestingLevel);

public sealed class XmlPropertyInfo
{
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false)
    {
        ArgumentNullException.ThrowIfNull(propertyType);
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        // Invalid/null/empty names retain the existing exception type and validation order.
        if (kind != XmlMemberKind.Text && !XmlNameCharacters.IsNCName(name.AsSpan()))
            XmlNameValidation.VerifyFourthEditionNCName(name);
        if (string.Equals(namespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal) || (kind == XmlMemberKind.Attribute && string.Equals(name, "xmlns", StringComparison.Ordinal)))
            throw new ArgumentException("Namespace declarations are not object members.", nameof(name));
        if (kind == XmlMemberKind.Attribute && string.Equals(name, "nil", StringComparison.Ordinal) && string.Equals(namespaceUri, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal))
            throw new ArgumentException("The xsi:nil attribute is reserved for null values.", nameof(name));
        if (kind == XmlMemberKind.Attribute &&
            (((string.Equals(name, "id", StringComparison.Ordinal) || string.Equals(name, "ref", StringComparison.Ordinal)) &&
              string.Equals(namespaceUri, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal)) ||
             ((string.Equals(name, "Id", StringComparison.Ordinal) || string.Equals(name, "Ref", StringComparison.Ordinal)) &&
              string.Equals(namespaceUri, XmlReferenceHandler.DataContractReferenceNamespace, StringComparison.Ordinal))))
            throw new ArgumentException("Reference id and ref attributes are reserved for reference preservation.", nameof(name));
        Name = name;
        PropertyType = propertyType;
        Get = get;
        Set = set;
        Kind = kind;
        NamespaceUri = namespaceUri;
        IsRequired = isRequired;
        ActualType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        IsNullableValueType = ActualType != propertyType;
        IsScalar = Scalar.IsSupported(ActualType);
        IsGetNullable = IsSetNullable = !propertyType.IsValueType || IsNullableValueType;
    }

    /// <summary>Constructs an immutable member with signed output order; the original overload uses zero.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired) => Order = order;

    /// <summary>Constructs an immutable member with a write predicate evaluated after its getter.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order) => ShouldSerialize = shouldSerialize;

    /// <summary>Constructs an immutable member with independently declared output and input nullability.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize,
        bool isGetNullable, bool isSetNullable)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order, shouldSerialize)
    {
        if (!IsGetNullable && (isGetNullable || isSetNullable))
            throw new ArgumentException("A nonnullable value type cannot declare nullable access.", isGetNullable ? nameof(isGetNullable) : nameof(isSetNullable));
        IsGetNullable = isGetNullable;
        IsSetNullable = isSetNullable;
    }

    /// <summary>Constructs an immutable member with an optional local ignore condition.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize,
        bool isGetNullable, bool isSetNullable, XmlIgnoreCondition? ignoreCondition)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order, shouldSerialize, isGetNullable, isSetNullable)
    {
        if (ignoreCondition is not (null or XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull or XmlIgnoreCondition.WhenWriting or XmlIgnoreCondition.WhenReading))
            throw new ArgumentOutOfRangeException(nameof(ignoreCondition));
        if (kind == XmlMemberKind.Text && ignoreCondition is XmlIgnoreCondition.WhenWritingDefault or XmlIgnoreCondition.WhenWritingNull)
            throw new NotSupportedException("Text members do not support conditional default or null omission.");
        if (kind == XmlMemberKind.Text && ignoreCondition is XmlIgnoreCondition.WhenWriting or XmlIgnoreCondition.WhenReading)
            throw new NotSupportedException("Text members do not support directional omission.");
        if (ignoreCondition == XmlIgnoreCondition.WhenReading && isRequired)
            throw new InvalidOperationException("Required members cannot ignore input.");
        if (ignoreCondition == XmlIgnoreCondition.WhenWritingNull && propertyType.IsValueType && Nullable.GetUnderlyingType(propertyType) is null)
            throw new ArgumentException("WhenWritingNull requires a reference or nullable value type.", nameof(ignoreCondition));
        IgnoreCondition = ignoreCondition;
    }

    /// <summary>Constructs immutable metadata with an explicit property creation policy.</summary>
    public XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize,
        bool isGetNullable, bool isSetNullable, XmlIgnoreCondition? ignoreCondition, XmlObjectCreationHandling objectCreationHandling)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order, shouldSerialize, isGetNullable, isSetNullable, ignoreCondition)
    {
        if (!Enum.IsDefined(objectCreationHandling)) throw new ArgumentOutOfRangeException(nameof(objectCreationHandling));
        if (objectCreationHandling == XmlObjectCreationHandling.Populate &&
            (propertyType != typeof(List<int>) || kind != XmlMemberKind.Element || ignoreCondition == XmlIgnoreCondition.WhenReading))
            throw new NotSupportedException("Populate requires an input-enabled List<int> element.");
        ObjectCreationHandling = objectCreationHandling;
    }

    public XmlObjectCreationHandling ObjectCreationHandling { get; }

    internal readonly Func<object, bool>? DefaultValueTest;
    internal readonly Type ActualType;
    internal readonly bool IsNullableValueType;
    internal readonly bool IsScalar;
    internal PropertyInfo? ClrProperty;
    internal FieldInfo? ClrField;
    private object? _typedSlot;
    private static readonly object s_noTypedSlot = new();

    internal TypedScalarSlot? GetOrCreateTypedScalarSlot()
    {
        object? cached = Volatile.Read(ref _typedSlot);
        if (cached is TypedScalarSlot slot) return slot;
        if (ReferenceEquals(cached, s_noTypedSlot)) return null;
        TypedScalarSlot? created = TypedScalarSlot.TryCreate(this);
        Volatile.Write(ref _typedSlot, (object?)created ?? s_noTypedSlot);
        return created;
    }
    internal XmlCollectionItemRule[]? CollectionItemRules { get; }
    internal XmlChoiceInfo? ChoiceInfo { get; }
    public IReadOnlyList<XmlChoiceBranch>? ChoiceBranches => ChoiceInfo?.BranchesReadOnly;
    public XmlChoiceIdentifierInfo? ChoiceIdentifier => ChoiceInfo?.Identifier;
    public bool HasDefaultValue { get; }
    public object? DefaultValue { get; }
    public bool IsCollectionNullable { get; } = true;

    private XmlPropertyInfo(
        XmlPropertyInfo source,
        string? collectionItemName,
        string? collectionItemNamespace,
        bool isUnwrappedCollection,
        XmlConverter? converter,
        Func<object, CancellationToken, IAsyncEnumerator<object?>>? asyncEnumeratorFactory = null,
        bool? hasDefaultValue = null,
        object? defaultValue = null,
        Func<object, bool>? defaultValueTest = null,
        bool? isCollectionNullable = null,
        XmlCollectionItemRule[]? collectionItemRules = null,
        XmlChoiceInfo? choiceInfo = null,
        CollectionShape? asyncReadShape = null,
        string? namespaceUri = null,
        int? order = null)
    {
        Name = source.Name;
        PropertyType = source.PropertyType;
        ActualType = source.ActualType;
        IsNullableValueType = source.IsNullableValueType;
        IsScalar = source.IsScalar;
        Get = source.Get;
        Set = source.Set;
        Kind = source.Kind;
        NamespaceUri = namespaceUri ?? source.NamespaceUri;
        IsRequired = source.IsRequired;
        Order = order ?? source.Order;
        ShouldSerialize = source.ShouldSerialize;
        IsGetNullable = source.IsGetNullable;
        IsSetNullable = source.IsSetNullable;
        IgnoreCondition = source.IgnoreCondition;
        ObjectCreationHandling = source.ObjectCreationHandling;
        HasDefaultValue = hasDefaultValue ?? source.HasDefaultValue;
        DefaultValue = hasDefaultValue.HasValue ? defaultValue : source.DefaultValue;
        DefaultValueTest = defaultValueTest ?? source.DefaultValueTest;
        ClrProperty = source.ClrProperty;
        ClrField = source.ClrField;
        CollectionItemName = collectionItemName;
        CollectionItemNamespace = collectionItemNamespace;
        IsCollectionNullable = isCollectionNullable ?? source.IsCollectionNullable;
        CollectionItemRules = collectionItemRules ?? source.CollectionItemRules;
        ChoiceInfo = choiceInfo ?? source.ChoiceInfo;
        IsUnwrappedCollection = isUnwrappedCollection;
        Converter = converter;
        AsyncEnumeratorFactory = asyncEnumeratorFactory ?? source.AsyncEnumeratorFactory;
        AsyncReadShape = asyncReadShape ?? source.AsyncReadShape;
    }

    /// <summary>Returns an immutable copy with an updated XML namespace URI while preserving all member metadata.</summary>
    public XmlPropertyInfo WithNamespace(string namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (string.Equals(namespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            throw new ArgumentException("Namespace declarations are not object members.", nameof(namespaceUri));
        if (Kind == XmlMemberKind.Attribute && string.Equals(Name, "nil", StringComparison.Ordinal) &&
            string.Equals(namespaceUri, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal))
            throw new ArgumentException("The xsi:nil attribute is reserved for null values.", nameof(namespaceUri));
        if (Kind == XmlMemberKind.Attribute &&
            (((string.Equals(Name, "id", StringComparison.Ordinal) || string.Equals(Name, "ref", StringComparison.Ordinal)) &&
              string.Equals(namespaceUri, XmlReferenceHandler.ReferenceNamespace, StringComparison.Ordinal)) ||
             ((string.Equals(Name, "Id", StringComparison.Ordinal) || string.Equals(Name, "Ref", StringComparison.Ordinal)) &&
              string.Equals(namespaceUri, XmlReferenceHandler.DataContractReferenceNamespace, StringComparison.Ordinal))))
            throw new ArgumentException("Reference id and ref attributes are reserved for reference preservation.", nameof(namespaceUri));
        if (string.Equals(NamespaceUri, namespaceUri, StringComparison.Ordinal))
            return this;
        return new(this, CollectionItemName, CollectionItemNamespace, IsUnwrappedCollection, Converter, namespaceUri: namespaceUri);
    }

    internal XmlPropertyInfo WithOrder(int order) =>
        order == Order
            ? this
            : new(this, CollectionItemName, CollectionItemNamespace, IsUnwrappedCollection, Converter, order: order);

    /// <summary>Returns an immutable copy configured with an explicit default value used by <see cref="XmlIgnoreCondition.WhenWritingDefault"/> and <see cref="XmlSerializerOptions.ApplyDefaultValuesOnRead"/>.</summary>
    public XmlPropertyInfo WithDefaultValue(object? defaultValue)
    {
        object? normalized = NormalizeDefaultValue(defaultValue, PropertyType, ActualType);
        Func<object, bool> test = normalized is null
            ? static v => v is null
            : ActualType == typeof(string)
                ? v => v is string s && string.Equals(s, (string)normalized, StringComparison.Ordinal)
                : v => Equals(normalized, v);
        return new(this, CollectionItemName, CollectionItemNamespace, IsUnwrappedCollection, Converter,
            hasDefaultValue: true, defaultValue: normalized, defaultValueTest: test);
    }

    private static object? NormalizeDefaultValue(object? defaultValue, Type propertyType, Type actualType)
    {
        if (defaultValue is null)
        {
            if (propertyType.IsValueType && Nullable.GetUnderlyingType(propertyType) is null)
                throw new ArgumentException($"Null cannot be used as a default value for non-nullable value type '{propertyType}'.", nameof(defaultValue));
            return null;
        }
        if (actualType.IsInstanceOfType(defaultValue))
            return defaultValue;
        if (actualType.IsEnum)
        {
            if (defaultValue is string enumStr)
                return Scalar.ParseEnum(enumStr, actualType);
            if (defaultValue is sbyte or byte or short or ushort or int or uint or long or ulong)
                return Enum.ToObject(actualType, defaultValue);
        }
        if (defaultValue is IConvertible &&
            (actualType == typeof(sbyte) || actualType == typeof(byte) || actualType == typeof(short) || actualType == typeof(ushort) ||
             actualType == typeof(int) || actualType == typeof(uint) || actualType == typeof(long) || actualType == typeof(ulong) ||
             actualType == typeof(float) || actualType == typeof(double) || actualType == typeof(decimal) || actualType == typeof(bool) || actualType == typeof(char)))
        {
            try
            {
                return Convert.ChangeType(defaultValue, actualType, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
            {
                throw new ArgumentException($"Default value '{defaultValue}' cannot be converted to '{propertyType}'.", nameof(defaultValue), ex);
            }
        }
        throw new ArgumentException($"Default value of type '{defaultValue.GetType()}' is not assignable to '{propertyType}'.", nameof(defaultValue));
    }

    /// <summary>Returns an immutable copy configuring whether a null collection container emits <c>xsi:nil="true"</c> (when <see langword="true"/>) or is omitted/disallowed (when <see langword="false"/>).</summary>
    public XmlPropertyInfo WithCollectionNullability(bool isNullable)
    {
        if (Kind != XmlMemberKind.Element)
            throw new NotSupportedException("Collection nullability requires an element member.");
        if (IsUnwrappedCollection || ChoiceInfo is not null)
            throw new NotSupportedException("Unwrapped or choice collections cannot configure outer array nullability.");
        return new(this, CollectionItemName, CollectionItemNamespace, IsUnwrappedCollection, Converter,
            isCollectionNullable: isNullable);
    }

    /// <summary>Returns an immutable copy with an explicit non-dictionary collection item element name and optional namespace.</summary>
    public XmlPropertyInfo WithCollectionItem(string? elementName, string? namespaceUri = null)
    {
        if (IsUnwrappedCollection || ChoiceInfo is not null)
            throw new NotSupportedException("Unwrapped or choice collections cannot also specify a collection item name or namespace.");
        if ((elementName is not null || namespaceUri is not null) && Kind != XmlMemberKind.Element)
            throw new NotSupportedException("Collection item mapping requires an element member.");
        if (elementName is not null && !XmlNameCharacters.IsNCName(elementName.AsSpan()))
            XmlNameValidation.VerifyFourthEditionNCName(elementName);
        if (string.Equals(namespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            throw new ArgumentException("The xmlns namespace is reserved.", nameof(namespaceUri));
        return new(this, elementName, namespaceUri, isUnwrappedCollection: false, Converter);
    }

    /// <summary>Returns an immutable copy adding a collection item rule with optional concrete type, nullability, and jagged nesting level.</summary>
    public XmlPropertyInfo WithCollectionItem(string? elementName, string? namespaceUri, Type? itemType, bool isNullable = true, int nestingLevel = 0)
    {
        if (IsUnwrappedCollection || ChoiceInfo is not null)
            throw new NotSupportedException("Unwrapped or choice collections cannot also specify collection item rules.");
        if (Kind != XmlMemberKind.Element)
            throw new NotSupportedException("Collection item mapping requires an element member.");
        ArgumentOutOfRangeException.ThrowIfNegative(nestingLevel);
        string? normalizedName = string.IsNullOrEmpty(elementName) ? null : elementName;
        if (normalizedName is not null && !XmlNameCharacters.IsNCName(normalizedName.AsSpan()))
            XmlNameValidation.VerifyFourthEditionNCName(normalizedName);
        if (string.Equals(namespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            throw new ArgumentException("The xmlns namespace is reserved.", nameof(namespaceUri));
        var rule = new XmlCollectionItemRule(normalizedName, namespaceUri, itemType, isNullable, nestingLevel);
        XmlCollectionItemRule[] existing = CollectionItemRules ?? [];
        for (int i = 0; i < existing.Length; i++)
        {
            if (existing[i].NestingLevel != nestingLevel) continue;
            if (existing[i].ItemType == itemType)
                throw new InvalidOperationException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Duplicate collection item rule for nesting level {nestingLevel} and type '{itemType?.Name ?? "(default)"}'."));
            if (normalizedName is not null && existing[i].ElementName is not null &&
                string.Equals(existing[i].ElementName, normalizedName, StringComparison.Ordinal) &&
                string.Equals(existing[i].NamespaceUri ?? string.Empty, namespaceUri ?? string.Empty, StringComparison.Ordinal))
                throw new InvalidOperationException(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Duplicate collection item element name '{normalizedName}' at nesting level {nestingLevel}."));
        }
        var nextRules = new XmlCollectionItemRule[existing.Length + 1];
        Array.Copy(existing, nextRules, existing.Length);
        nextRules[existing.Length] = rule;
        string? nextItemName = nestingLevel == 0 && itemType is null ? (normalizedName ?? CollectionItemName) : CollectionItemName;
        string? nextItemNs = nestingLevel == 0 && itemType is null ? (namespaceUri ?? CollectionItemNamespace) : CollectionItemNamespace;
        return new(this, nextItemName, nextItemNs, isUnwrappedCollection: false, Converter, collectionItemRules: nextRules);
    }

    /// <summary>Returns an immutable copy configured to serialize and deserialize a non-dictionary collection as unwrapped repeated sibling elements.</summary>
    public XmlPropertyInfo WithUnwrappedCollection()
    {
        if (Kind != XmlMemberKind.Element)
            throw new NotSupportedException("Unwrapped collection mapping requires an element member.");
        if (CollectionItemName is not null || CollectionItemNamespace is not null || !IsCollectionNullable || CollectionItemRules is not null)
            throw new NotSupportedException("Unwrapped collections cannot also specify collection item or array nullability rules.");
        if (IsScalar)
            throw new NotSupportedException("Unwrapped collection mapping requires a non-dictionary collection type.");
        return new(this, null, null, isUnwrappedCollection: true, Converter);
    }

    /// <summary>Returns an immutable copy bound to a member-level custom <see cref="XmlConverter"/>.</summary>
    public XmlPropertyInfo WithConverter(XmlConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        if (converter is XmlConverterFactory)
            throw new InvalidOperationException("Member metadata requires a resolved XmlConverter, not an XmlConverterFactory.");
        if (Kind != XmlMemberKind.Element)
            throw new NotSupportedException("Member-level XmlConverter requires an element member.");
        if (ChoiceInfo is not null)
            throw new NotSupportedException("Choice members cannot combine a member-level XmlConverter.");
        if (converter.Type != PropertyType && converter.Type != ActualType)
            throw new InvalidOperationException($"Converter '{converter.GetType()}' converts '{converter.Type}', not '{PropertyType}'.");
        return new(this, CollectionItemName, CollectionItemNamespace, IsUnwrappedCollection, converter);
    }

    /// <summary>Returns an immutable copy configured as an <c>xsd:choice</c> element member with allowlisted branches and an optional companion <see cref="XmlChoiceIdentifierInfo"/>.</summary>
    public XmlPropertyInfo WithChoice(IEnumerable<XmlChoiceBranch> branches, XmlChoiceIdentifierInfo? choiceIdentifier = null)
    {
        if (Kind != XmlMemberKind.Element)
            throw new NotSupportedException("XML choice mapping requires an element member.");
        if (Converter is not null)
            throw new NotSupportedException("Choice members cannot combine a member-level XmlConverter.");
        if (ObjectCreationHandling == XmlObjectCreationHandling.Populate)
            throw new NotSupportedException("Choice members do not support XmlObjectCreationHandling.Populate.");
        if (CollectionItemName is not null || CollectionItemNamespace is not null || CollectionItemRules is not null || !IsCollectionNullable)
            throw new NotSupportedException("Choice members cannot combine XmlArray or XmlArrayItem rules.");
        var choice = new XmlChoiceInfo(PropertyType, branches, choiceIdentifier);
        return new(this, null, null, isUnwrappedCollection: choice.IsCollection, Converter, choiceInfo: choice);
    }

    /// <summary>Returns an immutable copy bound to an AOT-safe async enumerator adapter for an <see cref="IAsyncEnumerable{T}"/> member.</summary>
    public XmlPropertyInfo WithAsyncEnumerable<TItem>()
    {
        if (Kind != XmlMemberKind.Element)
            throw new NotSupportedException("Async enumerable binding requires an element member.");
        if (!typeof(IAsyncEnumerable<TItem>).IsAssignableFrom(PropertyType))
            throw new InvalidOperationException($"Property type '{PropertyType}' does not implement IAsyncEnumerable<{typeof(TItem)}>.");
        CollectionShape? readShape = PropertyType == typeof(IAsyncEnumerable<TItem>)
            ? CollectionShape.CreateAsyncEnumerableReadShape<TItem>()
            : null;
        return new(this, CollectionItemName, CollectionItemNamespace, IsUnwrappedCollection, Converter,
            static (source, ct) => CollectionShape.CreateBoxedAsyncEnumerator<TItem>(source, ct),
            asyncReadShape: readShape);
    }

    public string? CollectionItemName { get; }
    public string? CollectionItemNamespace { get; }
    public bool IsUnwrappedCollection { get; }
    /// <summary>Optional member-level converter; takes precedence over <see cref="XmlSerializerOptions.Converters"/> and type-level <see cref="XmlConverterAttribute"/>.</summary>
    public XmlConverter? Converter { get; }
    internal Func<object, CancellationToken, IAsyncEnumerator<object?>>? AsyncEnumeratorFactory { get; }
    internal CollectionShape? AsyncReadShape { get; }

    private XmlPropertyInfo(string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type propertyType,
        Func<object, object?> get, Action<object, object?>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order, Func<object, object?, bool>? shouldSerialize,
        Func<object, bool> defaultValueTest, XmlIgnoreCondition? ignoreCondition)
        : this(name, propertyType, get, set, kind, namespaceUri, isRequired, order, shouldSerialize, false, false, ignoreCondition) =>
        DefaultValueTest = defaultValueTest;

    /// <summary>Creates immutable typed member metadata with a declared default-comparison plan.</summary>
    /// <remarks>Only reached optional element/attribute writes under WhenWritingDefault invoke the default-left
    /// EqualityComparer&lt;T&gt;.Default comparison. It may execute user equality and throw. Metadata creation does not
    /// invoke accessors, predicates, equality or a value-type constructor. Reads, required members and Text retain their rules.</remarks>
    public static XmlPropertyInfo Create<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(
        string name, Func<object, T> get, Action<object, T>? set,
        XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false,
        int order = 0, Func<object, T, bool>? shouldSerialize = null) where T : struct =>
        Create(name, get, set, kind, namespaceUri, isRequired, order, shouldSerialize, null);

    /// <summary>Creates immutable typed metadata with a local ignore condition and the same declared default-comparison plan.</summary>
    public static XmlPropertyInfo Create<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(
        string name, Func<object, T> get, Action<object, T>? set,
        XmlMemberKind kind, string namespaceUri, bool isRequired, int order,
        Func<object, T, bool>? shouldSerialize, XmlIgnoreCondition? ignoreCondition) where T : struct
    {
        ArgumentNullException.ThrowIfNull(get);
        return new XmlPropertyInfo(name, typeof(T), o => get(o), set is null ? null : (o, v) => set(o, (T)v!),
            kind, namespaceUri, isRequired, order, shouldSerialize is null ? null : (o, v) => shouldSerialize(o, (T)v!),
            static value => EqualityComparer<T>.Default.Equals(default, (T)value), ignoreCondition);
    }

    /// <summary>Null inherits actual global/legacy write omission; explicit conditions override it.</summary>
    /// <remarks>WhenReading writes like Never and skips known input without member effects. WhenWriting leaves reads unchanged.
    /// Required output, predicate authority and XML representation retain their rules. Whole-property exclusion is owner membership, not this slot.</remarks>
    public XmlIgnoreCondition? IgnoreCondition { get; }

    /// <summary>Whether a non-omitted getter result may be null when RespectNullableAnnotations is enabled.</summary>
    public bool IsGetNullable { get; }
    /// <summary>Whether a present member input may be null; automatic constructor-bound members use the selected parameter's input annotation.</summary>
    /// <remarks>Not an occurrence requirement or validation of missing defaults. Legacy constructors allow null whenever the declared CLR type can represent it.</remarks>
    public bool IsSetNullable { get; }

    /// <summary>Optional write predicate; false omits optional members and rejects suppression of required members.</summary>
    public Func<object, object?, bool>? ShouldSerialize { get; }
    /// <summary>Output order within the attribute/content phases; equal values retain definition-list order.</summary>
    public int Order { get; }
    public string Name { get; }
    public string NamespaceUri { get; }
    /// <summary>Declared member type; retains public parameterless constructors for concrete collection construction.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type PropertyType { get; }
    public Func<object, object?> Get { get; }
    public Action<object, object?>? Set { get; }
    public XmlMemberKind Kind { get; }
    public bool IsRequired { get; }
}

public partial class XmlTypeInfo
{
    /// <summary>Indicates that direct UTF-8 handler metadata supports namespace-free scalar attributes.
    /// Generators use this capability to retain metadata-only binding against earlier Core versions.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectAttributeHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for namespace-free nullable int/bool elements.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectNullableElementHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for optional namespace-free nullable int/bool attributes in flat non-text contracts.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectNullableAttributeHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for a string text member with optional int/bool attributes.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectTextHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for flat ordinary default namespace mappings.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectDefaultNamespaceHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for optional nullable scalar element null omission.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectNullOmissionHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for namespace-free Int64 and Decimal elements,
    /// nullable elements and nonnullable attributes in flat non-text contracts.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectWideNumericHandlers = true;

    /// <summary>Indicates direct UTF-8 handler support for namespace-free nonnullable sbyte, byte,
    /// short, ushort, uint and ulong elements and attributes in flat non-text contracts.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public const bool SupportsDirectIntegralWidthHandlers = true;

    private static readonly IEqualityComparer<(string Name, string NamespaceUri, XmlMemberKind Kind)> CaseInsensitiveMemberComparer =
        EqualityComparer<(string Name, string NamespaceUri, XmlMemberKind Kind)>.Create(
            static (x, y) => StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name) && string.Equals(x.NamespaceUri, y.NamespaceUri, StringComparison.Ordinal) && x.Kind == y.Kind,
            static key => HashCode.Combine(key.Name is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name), key.NamespaceUri, key.Kind));

    internal readonly Dictionary<(string, string, XmlMemberKind), int> Lookup = new();
    private object? _caseInsensitiveCache;
    private Utf8MemberLookup? _utf8Lookup;
    private Utf8MemberLookup? _utf8LookupIgnoreCase;
    internal readonly XmlPropertyInfo[] PropertyArray;
    internal readonly bool HasNonScalarElement;
    internal readonly bool HasAttributes;
    internal readonly bool HasPopulateProperties;
    internal readonly bool HasRequiredProperties;
    internal readonly bool HasExplicitDefaultValues;
    internal readonly bool HasChoiceProperties;
    internal readonly bool HasDirectNullableProperty;
    internal readonly bool IsFlatIndentedDirectEligible;
    internal readonly int DirectAttributeCount;
    internal readonly int DirectMaxPropertyNameLength;
    internal const string DiscriminatorNamespace = "urn:system-text-xml:polymorphism:v1";
    internal XmlTypeInfo? PolymorphicBase { get; }
    public IReadOnlyDictionary<string, XmlTypeInfo>? DerivedTypes { get; }
    internal XmlUnionMetadata? UnionMetadata { get; }
    public bool IsUnion => UnionMetadata is not null;
    public IReadOnlyList<XmlUnionCaseInfo>? UnionCases => UnionMetadata?.Cases;
    public XmlUnionRepresentation UnionRepresentation => UnionMetadata?.Representation ?? XmlUnionRepresentation.Tagged;
    public Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? UnionClassifier => UnionMetadata?.CustomClassifier;
    internal Action<Utf8XmlWriter, object>? SerializeHandler { get; }
    internal object? FastWritePlan;
    internal object? FastReadPlan;

    /// <summary>Creates an immutable AOT-safe union metadata contract for <typeparamref name="T"/>.</summary>
    public static XmlTypeInfo<T> CreateUnion<T>(
        string rootName,
        IEnumerable<XmlUnionCaseInfo> cases,
        Func<Type, object?, T> constructor,
        Func<T, (Type? CaseType, object? CaseValue)> deconstructor,
        string namespaceUri = "",
        XmlUnionRepresentation representation = XmlUnionRepresentation.Tagged,
        XmlUnionTypeClassifierFactory? classifierFactory = null,
        Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? classifier = null,
        string? discriminatorAttributeName = null,
        string? discriminatorNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(constructor);
        ArgumentNullException.ThrowIfNull(deconstructor);
        XmlUnionCaseInfo[] snapshot = cases.ToArray();
        if (snapshot.Length == 0)
            throw new ArgumentException("At least one union case is required.", nameof(cases));
        for (int i = 0; i < snapshot.Length; i++)
            ArgumentNullException.ThrowIfNull(snapshot[i], nameof(cases));
        Func<object>? defaultFactory = typeof(T).IsValueType ? static () => default(T)! : null;
        var metadata = new XmlUnionMetadata(
            typeof(T),
            new ReadOnlyCollection<XmlUnionCaseInfo>(snapshot),
            representation,
            (caseType, val) => constructor(caseType, val)!,
            unionValue => deconstructor((T)unionValue),
            defaultFactory,
            attributeClassifierFactory: classifierFactory,
            attributeClassifierInstance: null,
            customClassifier: classifier,
            discriminatorAttributeName: discriminatorAttributeName,
            discriminatorNamespace: discriminatorNamespace);
        return new XmlTypeInfo<T>(rootName, namespaceUri, metadata);
    }

    internal static XmlTypeInfo CreateUnionCore(Type type, string rootName, string namespaceUri, XmlUnionMetadata unionMetadata) =>
        new(type, rootName, namespaceUri, unionMetadata);

    /// <summary>Returns an immutable copy of this union contract with a highest-precedence custom classifier delegate.</summary>
    public XmlTypeInfo WithUnionClassifier(Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?> classifier)
    {
        if (UnionMetadata is null)
            throw new InvalidOperationException($"'{Type}' is not a union contract.");
        return new XmlTypeInfo(this, UnionMetadata.WithCustomClassifier(classifier));
    }

    /// <summary>Returns an immutable copy of this union contract with an updated XML representation and optional discriminator naming.</summary>
    public XmlTypeInfo WithUnionRepresentation(
        XmlUnionRepresentation representation,
        string? discriminatorAttributeName = null,
        string? discriminatorNamespace = null)
    {
        if (UnionMetadata is null)
            throw new InvalidOperationException($"'{Type}' is not a union contract.");
        return new XmlTypeInfo(this, UnionMetadata.WithRepresentation(representation, discriminatorAttributeName, discriminatorNamespace));
    }

    private protected XmlTypeInfo(Type type, string rootName, string namespaceUri, XmlUnionMetadata unionMetadata)
        : this(type, rootName, unionMetadata.DefaultValueFactory, Array.Empty<XmlPropertyInfo>(), namespaceUri)
    {
        UnionMetadata = unionMetadata;
    }

    private protected XmlTypeInfo(XmlTypeInfo definition, XmlUnionMetadata unionMetadata)
        : this(definition.Type, definition.RootName.Name, unionMetadata.DefaultValueFactory, Array.Empty<XmlPropertyInfo>(), definition.RootName.Namespace)
    {
        if (definition.Wildcards is not null)
            throw new InvalidOperationException("An XML wildcard cannot be composed with a union wrapper.");
        UnionMetadata = unionMetadata;
    }

    /// <summary>Snapshots explicit, exact derived root contracts. Nested values do not participate.</summary>
    /// <remarks>Only registration membership is copied; explicit contract instances and their collaborators remain shared.
    /// Selection is limited to the document root. Options-only roots owned by opaque converters do not discover registrations;
    /// participating roots reject an opaque converter only for the selected contract, including a nil base.</remarks>
    public XmlTypeInfo WithDerivedTypes(IEnumerable<KeyValuePair<string, XmlTypeInfo>> derivedTypes) => new(this, derivedTypes);

    /// <summary>Returns an immutable copy bound to a type-level custom <see cref="XmlConverter"/>.</summary>
    public XmlTypeInfo WithConverter(XmlConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        if (converter is XmlConverterFactory)
            throw new InvalidOperationException("Type metadata requires a resolved XmlConverter, not an XmlConverterFactory.");
        Type actualType = Nullable.GetUnderlyingType(Type) ?? Type;
        if (converter.Type != Type && converter.Type != actualType)
            throw new InvalidOperationException($"Converter '{converter.GetType()}' converts '{converter.Type}', not '{Type}'.");
        return new XmlTypeInfo(this, converter: converter, extensionData: ExtensionData);
    }

    /// <summary>Gets a value indicating whether this type opts into reference-identity preservation (for example <c>[DataContract(IsReference = true)]</c>).</summary>
    public bool IsReference { get; }

    /// <summary>Returns an immutable copy configured with per-type reference-identity preservation.</summary>
    public XmlTypeInfo WithIsReference(bool isReference) => new(this, isReference: isReference);

    private protected XmlTypeInfo(XmlTypeInfo source, bool isReference)
        : this(source)
    {
        IsReference = isReference;
        if (isReference)
            SerializeHandler = null;
    }

    /// <summary>Returns an immutable copy configured with an <see cref="XmlExtensionDataAttribute"/> overflow member.</summary>
    public XmlTypeInfo WithExtensionData(Type memberType, Func<object, object?> get, Action<object, object?>? set)
    {
        if (ConstructorParameterIndices is not null)
            throw new NotSupportedException("Extension-data contracts require a parameterless constructor.");
        if (HasMixedContent)
            throw new InvalidOperationException("Mixed-content contracts cannot also declare [XmlExtensionData].");
        if (UnmappedMemberHandling == XmlUnmappedMemberHandling.Disallow)
            throw new InvalidOperationException($"Type '{Type}' cannot combine [XmlExtensionData] with XmlUnmappedMemberHandling.Disallow.");
        XmlExtensionDataInfo ext = XmlExtensionDataInfo.Create(memberType, get, set);
        return new XmlTypeInfo(this, converter: Converter, extensionData: ext);
    }

    private protected XmlTypeInfo(XmlTypeInfo source, XmlConverter? converter, XmlExtensionDataInfo? extensionData)
        : this(source)
    {
        if (source.Wildcards is not null)
            throw new InvalidOperationException("An XML wildcard cannot be composed with extension data or a converter.");
        Converter = converter;
        ExtensionData = extensionData;
        if (converter is not null || extensionData is not null)
            SerializeHandler = null;
    }

    private protected XmlTypeInfo(XmlTypeInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Type = source.Type;
        RootName = source.RootName;
        CreateObject = source.CreateObject;
        CreateObjectWithArgs = source.CreateObjectWithArgs;
        ConstructorParameters = source.ConstructorParameters;
        ConstructorParameterDefaults = source.ConstructorParameterDefaults;
        RequiredConstructorParameters = source.RequiredConstructorParameters;
        ConstructorParameterIndices = source.ConstructorParameterIndices;
        RequiredConstructorParameterIndices = source.RequiredConstructorParameterIndices;
        ClrParameterizedCtor = source.ClrParameterizedCtor;
        ClrInitializerProperties = source.ClrInitializerProperties;
        UnwrappedCreateObject = source.UnwrappedCreateObject;
        UnwrappedCreateObjectWithArgs = source.UnwrappedCreateObjectWithArgs;
        Properties = source.Properties;
        PropertyArray = source.PropertyArray;
        Lookup = source.Lookup;
        _caseInsensitiveCache = Volatile.Read(ref source._caseInsensitiveCache);
        _utf8Lookup = Volatile.Read(ref source._utf8Lookup);
        _utf8LookupIgnoreCase = Volatile.Read(ref source._utf8LookupIgnoreCase);
        HasNonScalarElement = source.HasNonScalarElement;
        HasAttributes = source.HasAttributes;
        HasPopulateProperties = source.HasPopulateProperties;
        HasRequiredProperties = source.HasRequiredProperties;
        HasExplicitDefaultValues = source.HasExplicitDefaultValues;
        HasChoiceProperties = source.HasChoiceProperties;
        HasDirectNullableProperty = source.HasDirectNullableProperty;
        IsFlatIndentedDirectEligible = source.IsFlatIndentedDirectEligible;
        DirectAttributeCount = source.DirectAttributeCount;
        DirectMaxPropertyNameLength = source.DirectMaxPropertyNameLength;
        TextIndex = source.TextIndex;
        PolymorphicBase = source.PolymorphicBase;
        DerivedTypes = source.DerivedTypes;
        UnionMetadata = source.UnionMetadata;
        SerializeHandler = source.SerializeHandler;
        OnSerializing = source.OnSerializing;
        OnSerialized = source.OnSerialized;
        OnDeserializing = source.OnDeserializing;
        OnDeserialized = source.OnDeserialized;
        UnmappedMemberHandling = source.UnmappedMemberHandling;
        Converter = source.Converter;
        ExtensionData = source.ExtensionData;
        Wildcards = source.Wildcards;
        NamespaceDeclarations = source.NamespaceDeclarations;
        MixedContent = source.MixedContent;
        IsReference = source.IsReference;
    }

    private protected XmlTypeInfo(XmlTypeInfo definition, IEnumerable<KeyValuePair<string, XmlTypeInfo>> derivedTypes)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(derivedTypes);
        ValidatePolymorphicContract(definition, false);
        var tokens = new Dictionary<string, XmlTypeInfo>(StringComparer.Ordinal);
        var types = new HashSet<Type>();
        foreach (var entry in derivedTypes)
        {
            XmlNameValidation.VerifyFourthEditionNCName(entry.Key);
            ArgumentNullException.ThrowIfNull(entry.Value, nameof(derivedTypes));
            ValidatePolymorphicContract(entry.Value, true);
            bool isStrictlyDerived = definition.Type.IsInterface
                ? definition.Type.IsAssignableFrom(entry.Value.Type) && entry.Value.Type != definition.Type
                : entry.Value.Type.IsSubclassOf(definition.Type);
            if (!isStrictlyDerived || !tokens.TryAdd(entry.Key, entry.Value) || !types.Add(entry.Value.Type))
                throw new ArgumentException("Derived contracts require unique tokens and strictly derived types.", nameof(derivedTypes));
        }
        if (tokens.Count == 0) throw new ArgumentException("At least one derived contract is required.", nameof(derivedTypes));
        PolymorphicBase = definition;
        DerivedTypes = new ReadOnlyDictionary<string, XmlTypeInfo>(tokens);
        Type = definition.Type;
        RootName = definition.RootName;
        CreateObject = definition.CreateObject;
        UnwrappedCreateObject = definition.UnwrappedCreateObject;
        Properties = definition.Properties;
        PropertyArray = definition.PropertyArray;
        Lookup = definition.Lookup;
        _caseInsensitiveCache = definition._caseInsensitiveCache;
        HasNonScalarElement = definition.HasNonScalarElement;
        HasAttributes = definition.HasAttributes;
        HasPopulateProperties = definition.HasPopulateProperties;
        HasRequiredProperties = definition.HasRequiredProperties;
        HasExplicitDefaultValues = definition.HasExplicitDefaultValues;
        HasChoiceProperties = definition.HasChoiceProperties;
        HasDirectNullableProperty = definition.HasDirectNullableProperty;
        IsFlatIndentedDirectEligible = definition.IsFlatIndentedDirectEligible;
        DirectAttributeCount = definition.DirectAttributeCount;
        DirectMaxPropertyNameLength = definition.DirectMaxPropertyNameLength;
        TextIndex = definition.TextIndex;
        OnSerializing = definition.OnSerializing;
        OnSerialized = definition.OnSerialized;
        OnDeserializing = definition.OnDeserializing;
        OnDeserialized = definition.OnDeserialized;
        UnmappedMemberHandling = definition.UnmappedMemberHandling;
        Converter = definition.Converter;
        ExtensionData = definition.ExtensionData;
        NamespaceDeclarations = definition.NamespaceDeclarations;
        MixedContent = definition.MixedContent;
        IsReference = definition.IsReference;
    }

    private static void ValidatePolymorphicContract(XmlTypeInfo info, bool derived)
    {
        bool validKind = derived ? info.Type.IsClass : (info.Type.IsClass || info.Type.IsInterface);
        if (info.PolymorphicBase is not null || info.IsUnion || info.Wildcards is not null || !validKind || info.Type.ContainsGenericParameters ||
            info.Type == typeof(object) || Scalar.IsSupported(info.Type) ||
            typeof(System.Collections.IEnumerable).IsAssignableFrom(info.Type) || info.CreateObjectWithArgs is not null ||
            (derived && info.Type.IsAbstract) || (!info.Type.IsAbstract && !info.Type.IsInterface && info.CreateObject is null))
            throw new NotSupportedException("Root polymorphism requires unwrapped ordinary parameterless class contracts.");
        if (info.Properties.Any(p => p.Kind == XmlMemberKind.Attribute && string.Equals(p.Name, "type", StringComparison.Ordinal) && string.Equals(p.NamespaceUri, DiscriminatorNamespace, StringComparison.Ordinal)))
        {
#pragma warning disable MA0015 // Internal contract validation; preserve ParamName == null.
            throw new ArgumentException("The root discriminator conflicts with a mapped attribute.");
#pragma warning restore MA0015
        }
    }

    internal readonly int TextIndex = -1;
    internal readonly int[]? ConstructorParameterIndices;
    internal readonly int[] RequiredConstructorParameterIndices = [];
    internal ConstructorInfo? ClrParameterizedCtor;
    internal PropertyInfo[]? ClrInitializerProperties;
    internal Delegate? UnwrappedCreateObject;
    internal Delegate? UnwrappedCreateObjectWithArgs;

    private static TItem[] ConstructorSequence<TItem>(IEnumerable<TItem> items, string name)
    {
        ArgumentNullException.ThrowIfNull(items, name);
        var snapshot = items.Take(33).ToArray();
        if (snapshot.Length is 0 or > 32) throw new ArgumentException("Constructor metadata requires 1–32 members and arguments.", name);
        return snapshot;
    }

    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject,
        IEnumerable<XmlPropertyInfo> properties, string namespaceUri = "")
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        // All overloads share Fifth Edition admission; invalid names keep existing diagnostics.
        if (!XmlNameCharacters.IsNCName(rootName.AsSpan())) XmlNameValidation.VerifyFourthEditionNCName(rootName);
        if (string.Equals(namespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            throw new ArgumentException("The xmlns namespace is reserved.", nameof(namespaceUri));
        Type = type;
        RootName = new XmlExpandedName(rootName, namespaceUri);
        CreateObject = createObject;
        var members = properties.OrderBy(p => p?.Order ?? 0).ToArray();
        Lookup.EnsureCapacity(members.Length);
        PropertyArray = members;
        Properties = new ReadOnlyCollection<XmlPropertyInfo>(members);
        bool hasDirectNullable = false;
        bool isFlatIndentedDirectEligible = namespaceUri.Length == 0;
        int directAttributeCount = 0;
        int directMaxPropertyNameLength = 0;
        for (int i = 0; i < members.Length; i++)
        {
            var p = members[i] ?? throw new ArgumentException("Null property metadata.", nameof(properties));
            if (p.ChoiceInfo is { } choice)
            {
                for (int b = 0; b < choice.Branches.Length; b++)
                {
                    XmlChoiceBranch branch = choice.Branches[b];
                    if (!Lookup.TryAdd((branch.Name, branch.NamespaceUri, XmlMemberKind.Element), i))
                        throw new ArgumentException($"Duplicate XML member '{branch.Name}'.", nameof(properties));
                }
                HasChoiceProperties = true;
                HasNonScalarElement = true;
            }
            else if (!Lookup.TryAdd((p.Name, p.NamespaceUri, p.Kind), i))
            {
                throw new ArgumentException($"Duplicate XML member '{p.Name}'.", nameof(properties));
            }
            if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate &&
                (!type.IsClass || type == typeof(object) || type.IsAbstract || createObject is null ||
                 typeof(System.Collections.IEnumerable).IsAssignableFrom(type) || Scalar.IsSupported(type)))
                throw new NotSupportedException("Populate requires an ordinary reference owner with parameterless activation.");
            if (p.Kind == XmlMemberKind.Text)
            {
                if (TextIndex >= 0) throw new ArgumentException("Only one text member is supported.", nameof(properties));
                TextIndex = i;
            }
            if (p.Kind == XmlMemberKind.Attribute)
            {
                HasAttributes = true;
                directAttributeCount++;
            }
            if (p.Kind == XmlMemberKind.Element && !p.IsScalar)
                HasNonScalarElement = true;
            if (p.ObjectCreationHandling == XmlObjectCreationHandling.Populate)
                HasPopulateProperties = true;
            if (p.IsRequired)
                HasRequiredProperties = true;
            if (p.HasDefaultValue)
                HasExplicitDefaultValues = true;
            if (p.Name is not null && p.Name.Length > directMaxPropertyNameLength)
                directMaxPropertyNameLength = p.Name.Length;
            if (p.PropertyType == typeof(string) ||
                p.PropertyType == typeof(int?) || p.PropertyType == typeof(bool?) ||
                p.PropertyType == typeof(long?) || p.PropertyType == typeof(decimal?))
                hasDirectNullable = true;
            if (isFlatIndentedDirectEligible &&
                !(p.Kind == XmlMemberKind.Element && p.NamespaceUri.Length == 0 &&
                  (p.PropertyType == typeof(int) || p.PropertyType == typeof(bool) ||
                   p.PropertyType == typeof(long) || p.PropertyType == typeof(decimal))))
                isFlatIndentedDirectEligible = false;
            if (p.Kind != XmlMemberKind.Element && !p.IsScalar && !(p.Kind == XmlMemberKind.Text && p.PropertyType == typeof(Stream)))
                throw new NotSupportedException("Attribute and text members must have built-in scalar types.");
        }
        HasDirectNullableProperty = hasDirectNullable;
        IsFlatIndentedDirectEligible = isFlatIndentedDirectEligible;
        DirectAttributeCount = directAttributeCount;
        DirectMaxPropertyNameLength = directMaxPropertyNameLength;
        if (TextIndex >= 0 && members.Any(p => p.Kind == XmlMemberKind.Element))
            throw new NotSupportedException("Mixed-content object binding requires a lossless content model; use System.Xml.Linq.");
    }

    internal Dictionary<(string, string, XmlMemberKind), int> GetCaseInsensitiveLookup()
    {
        object? cached = Volatile.Read(ref _caseInsensitiveCache);
        if (cached is Dictionary<(string, string, XmlMemberKind), int> map) return map;
        if (cached is string ambiguousName)
            throw new InvalidOperationException($"Case-insensitive XML member name '{ambiguousName}' is ambiguous.");

        map = new Dictionary<(string, string, XmlMemberKind), int>(Lookup.Count, CaseInsensitiveMemberComparer);
        foreach (var (key, index) in Lookup)
        {
            if (!map.TryAdd(key, index))
            {
                Interlocked.CompareExchange(ref _caseInsensitiveCache, key.Item1, null);
                throw new InvalidOperationException($"Case-insensitive XML member name '{(string)Volatile.Read(ref _caseInsensitiveCache)!}' is ambiguous.");
            }
        }
        object? winner = Interlocked.CompareExchange(ref _caseInsensitiveCache, map, null);
        return winner is Dictionary<(string, string, XmlMemberKind), int> existing ? existing : map;
    }

    internal Utf8MemberLookup GetUtf8MemberLookup(bool caseInsensitive)
    {
        if (!caseInsensitive)
        {
            Utf8MemberLookup? existing = Volatile.Read(ref _utf8Lookup);
            if (existing is not null) return existing;
            var built = new Utf8MemberLookup(PropertyArray, caseInsensitive: false);
            return Interlocked.CompareExchange(ref _utf8Lookup, built, null) ?? built;
        }
        // Ensure case-insensitive ambiguity validation runs identically to GetCaseInsensitiveLookup().
        _ = GetCaseInsensitiveLookup();
        Utf8MemberLookup? existingCi = Volatile.Read(ref _utf8LookupIgnoreCase);
        if (existingCi is not null) return existingCi;
        var builtCi = new Utf8MemberLookup(PropertyArray, caseInsensitive: true);
        return Interlocked.CompareExchange(ref _utf8LookupIgnoreCase, builtCi, null) ?? builtCi;
    }

    private protected XmlTypeInfo(Type type, string rootName, Func<object>? createObject,
        IEnumerable<XmlPropertyInfo> properties, string namespaceUri, Action<Utf8XmlWriter, object> serializeHandler)
        : this(type, rootName, createObject, properties, namespaceUri)
    {
        ArgumentNullException.ThrowIfNull(serializeHandler);
        bool defaultNamespace = namespaceUri.Length != 0;
        if ((defaultNamespace || TextIndex >= 0) && Properties.Any(p => WideNumeric(p.PropertyType)))
            throw new NotSupportedException("Direct Int64/Decimal handlers require namespace-free non-text contracts.");
        if ((defaultNamespace || TextIndex >= 0) && Properties.Any(p => AdditionalIntegral(p.PropertyType)))
            throw new NotSupportedException("Direct additional integral handlers require namespace-free non-text contracts.");
        if (defaultNamespace && (!DirectNamespace(namespaceUri) || TextIndex >= 0 ||
            !Properties.Any(p => p.Kind == XmlMemberKind.Element) ||
            Properties.Any(p => p.Kind == XmlMemberKind.Attribute
                ? p.NamespaceUri.Length != 0 || (p.PropertyType != typeof(int) && p.PropertyType != typeof(bool))
                : !DirectNamespace(p.NamespaceUri) || Nullable.GetUnderlyingType(p.PropertyType) is not null)))
            throw new NotSupportedException("Direct default namespace handlers require ordinary flat int/bool/string elements and namespace-free int/bool attributes.");
        if (Properties.Any(p => p.IgnoreCondition == XmlIgnoreCondition.WhenWritingNull &&
            (defaultNamespace || TextIndex >= 0 || p.Kind != XmlMemberKind.Element || p.IsRequired ||
             (p.PropertyType != typeof(string) && p.PropertyType != typeof(int?) && p.PropertyType != typeof(bool?) &&
              p.PropertyType != typeof(long?) && p.PropertyType != typeof(decimal?)))))
            throw new NotSupportedException("Direct null omission requires optional namespace-free string or nullable int/bool/long/decimal elements in a flat non-text contract.");
        if (!type.IsClass || !type.IsPublic || !type.IsSealed || type.IsAbstract || type.IsNested || type.IsGenericType ||
            type.BaseType != typeof(object) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ||
            Properties.Count == 0 || HasChoiceProperties ||
            Properties.Any(p => p.Kind is not (XmlMemberKind.Element or XmlMemberKind.Attribute or XmlMemberKind.Text) ||
                (!defaultNamespace && p.NamespaceUri.Length != 0) ||
                (p.Kind == XmlMemberKind.Text && p.PropertyType != typeof(string)) ||
                (TextIndex >= 0 && p.Kind == XmlMemberKind.Attribute && p.PropertyType == typeof(string)) ||
                (p.PropertyType != typeof(int) && p.PropertyType != typeof(bool) && p.PropertyType != typeof(string) &&
                 p.PropertyType != typeof(long) && p.PropertyType != typeof(decimal) && !AdditionalIntegral(p.PropertyType) &&
                 !(p.Kind == XmlMemberKind.Element && (p.PropertyType == typeof(int?) || p.PropertyType == typeof(bool?) ||
                    p.PropertyType == typeof(long?) || p.PropertyType == typeof(decimal?))) &&
                 !(p.Kind == XmlMemberKind.Attribute && !defaultNamespace && TextIndex < 0 && !p.IsRequired &&
                    (p.PropertyType == typeof(int?) || p.PropertyType == typeof(bool?)))) ||
                p.IgnoreCondition is not (null or XmlIgnoreCondition.Never or XmlIgnoreCondition.WhenWritingNull) || p.ShouldSerialize is not null ||
                p.ObjectCreationHandling != XmlObjectCreationHandling.Replace))
            throw new NotSupportedException("Direct UTF-8 handlers require a public sealed nonnested nongeneric direct-object class with nonempty namespace-free int/bool/string/long/decimal elements or attributes, nullable int/bool/long/decimal elements, optional nullable int/bool attributes and nonnullable sbyte/byte/short/ushort/uint/ulong elements or attributes in flat non-text contracts, or one string text member with optional int/bool attributes, and no unsupported omission or predicates.");
        SerializeHandler = serializeHandler;

        static bool WideNumeric(Type type) => type == typeof(long) || type == typeof(decimal) ||
            type == typeof(long?) || type == typeof(decimal?);
        static bool AdditionalIntegral(Type type) => type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) ||
            type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong);

        // Keep direct admission conservative; other URI spellings retain ordinary metadata binding.
        static bool DirectNamespace(string uri) => uri is not ("http://www.w3.org/XML/1998/namespace" or "http://www.w3.org/2000/xmlns/") &&
            uri.AsSpan().IndexOfAnyExceptInRange('!', '~') < 0;
    }

    /// <summary>Constructs an ordinary-class definition with object-local lifecycle callbacks.</summary>
    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
        string namespaceUri, Action<object>? onSerializing, Action<object>? onSerialized,
        Action<object>? onDeserializing, Action<object>? onDeserialized)
        : this(type, rootName, createObject, properties, namespaceUri)
    {
        if ((onSerializing is not null || onSerialized is not null || onDeserializing is not null || onDeserialized is not null) &&
            (!type.IsClass || Scalar.IsSupported(type) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type)))
            throw new NotSupportedException("Lifecycle callbacks require a non-scalar, non-enumerable class contract.");
        OnSerializing = onSerializing; OnSerialized = onSerialized;
        OnDeserializing = onDeserializing; OnDeserialized = onDeserialized;
    }

    /// <summary>Constructs an ordinary-class definition with an optional object-binding unmapped-member override.</summary>
    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
        string namespaceUri, Action<object>? onSerializing, Action<object>? onSerialized,
        Action<object>? onDeserializing, Action<object>? onDeserialized, XmlUnmappedMemberHandling? unmappedMemberHandling)
        : this(type, rootName, createObject, properties, namespaceUri, onSerializing, onSerialized, onDeserializing, onDeserialized)
    {
        if (unmappedMemberHandling is { } handling)
        {
            if (!Enum.IsDefined(handling)) throw new ArgumentOutOfRangeException(nameof(unmappedMemberHandling));
            if (!type.IsClass || Scalar.IsSupported(type) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
                throw new NotSupportedException("Unmapped-member handling requires a non-scalar, non-enumerable class contract.");
        }
        UnmappedMemberHandling = unmappedMemberHandling;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Rejecting IAsyncEnumerable<T> contracts only inspects interfaces preserved on the runtime type.")]
    internal static bool IsAsyncEnumerableType(Type type)
    {
        if (Scalar.IsSupported(type))
            return false;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            return true;
        foreach (Type iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
                return true;
        }
        return false;
    }

    internal static bool IsSupportedStructType(Type type) =>
        type.IsValueType &&
        !type.IsPrimitive &&
        !type.IsEnum &&
        !type.IsByRefLike &&
        type != typeof(void) &&
        type != typeof(TypedReference) &&
        type != typeof(ArgIterator) &&
        type != typeof(RuntimeArgumentHandle) &&
        type != typeof(RuntimeTypeHandle) &&
        type != typeof(RuntimeMethodHandle) &&
        type != typeof(RuntimeFieldHandle) &&
        type != typeof(ModuleHandle) &&
        type != typeof(CancellationToken) &&
        type != typeof(ValueTask) &&
        Nullable.GetUnderlyingType(type) is null &&
        !type.ContainsGenericParameters &&
        !IsExcludedBclStruct(type) &&
        !Scalar.IsSupported(type) &&
        !typeof(System.Collections.IEnumerable).IsAssignableFrom(type) &&
        !IsAsyncEnumerableType(type);

    private static bool IsExcludedBclStruct(Type type)
    {
        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            return def == typeof(Memory<>)
                || def == typeof(ReadOnlyMemory<>)
                || def == typeof(ValueTask<>)
                || (string.Equals(def.Namespace, "System.Numerics", StringComparison.Ordinal) &&
                    string.Equals(def.Name, "Complex`1", StringComparison.Ordinal))
                || (string.Equals(def.Namespace, "System.Runtime.InteropServices", StringComparison.Ordinal) &&
                    (string.Equals(def.Name, "GCHandle`1", StringComparison.Ordinal) ||
                     string.Equals(def.Name, "WeakGCHandle`1", StringComparison.Ordinal) ||
                     string.Equals(def.Name, "PinnedGCHandle`1", StringComparison.Ordinal)));
        }

        return string.Equals(type.Namespace, "System.Runtime.InteropServices", StringComparison.Ordinal) &&
               string.Equals(type.Name, "GCHandle", StringComparison.Ordinal);
    }

    /// <summary>Constructs parameterized object metadata with creator arguments and optional remaining writable members.</summary>
    /// <remarks>Parameter member identities and defaults are shallow snapshots in argument order, independent of output order.
    /// Supply null for createObject. Associate 1–32 distinct members with arguments; at most 32 total members are supported.
    /// Unbound members require setters. Missing arguments use typed defaults; missing unbound members retain constructor state.
    /// XmlRequired still requires occurrence. After creation and OnDeserializing, present unbound setters run in read order.
    /// Creators receive a fresh owned array which is never cleared, pooled or reused, even after failure.</remarks>
    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
        string namespaceUri, Action<object>? onSerializing, Action<object>? onSerialized,
        Action<object>? onDeserializing, Action<object>? onDeserialized, XmlUnmappedMemberHandling? unmappedMemberHandling,
        Func<object?[], object> createObjectWithArgs, IEnumerable<XmlPropertyInfo> constructorParameters,
        IEnumerable<object?> constructorParameterDefaults)
        : this(type, rootName, createObject, ConstructorSequence(properties, nameof(properties)), namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized, unmappedMemberHandling)
    {
        ArgumentNullException.ThrowIfNull(createObjectWithArgs);
        if (createObject is not null) throw new ArgumentException("Specify only one object creator.", nameof(createObject));
        if ((!type.IsClass && !IsSupportedStructType(type)) || !type.IsVisible || type.IsAbstract || type == typeof(object) || type.ContainsGenericParameters ||
            Scalar.IsSupported(type) || typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ||
            IsAsyncEnumerableType(type) || HasChoiceProperties)
            throw new NotSupportedException("Parameterized metadata requires a visible concrete ordinary class or struct without choice or IAsyncEnumerable members.");
        for (int i = 0; i < PropertyArray.Length; i++)
        {
            XmlPropertyInfo p = PropertyArray[i];
            if (p.PropertyType.IsByRefLike || p.PropertyType.IsPointer || p.PropertyType.IsFunctionPointer ||
                p.AsyncEnumeratorFactory is not null || p.AsyncReadShape is not null || IsAsyncEnumerableType(p.PropertyType))
                throw new NotSupportedException("Parameterized metadata does not support ref-like, pointer, or IAsyncEnumerable members.");
        }
        var parameters = ConstructorSequence(constructorParameters, nameof(constructorParameters));
        var defaults = ConstructorSequence(constructorParameterDefaults, nameof(constructorParameterDefaults));
        if (parameters.Length > Properties.Count || defaults.Length != parameters.Length)
            throw new ArgumentException("Every constructor parameter needs one distinct member and typed default.", nameof(constructorParameters));
        var members = Properties.Select((property, index) => (property, index)).ToDictionary(p => p.property, p => p.index);
        var indices = new int[parameters.Length];
        var seen = new HashSet<int>();
        for (int i = 0; i < parameters.Length; i++)
        {
            if (parameters[i] is null || !members.TryGetValue(parameters[i], out indices[i]) || !seen.Add(indices[i]))
                throw new ArgumentException("Constructor parameters must be distinct member instances from this definition.", nameof(constructorParameters));
            if (parameters[i].IgnoreCondition == XmlIgnoreCondition.WhenReading)
                throw new NotSupportedException("Creator-associated members cannot ignore input.");
            var parameterType = parameters[i].PropertyType;
            var nullable = Nullable.GetUnderlyingType(parameterType);
            if (defaults[i] is null ? parameterType.IsValueType && nullable is null : !(nullable ?? parameterType).IsInstanceOfType(defaults[i]))
                throw new ArgumentException("A constructor default is incompatible with its member type.", nameof(constructorParameterDefaults));
        }
        if (Properties.Where((property, index) => !seen.Contains(index)).Any(property => property.Set is null))
            throw new ArgumentException("Every unbound member requires a setter.", nameof(properties));
        ConstructorParameterIndices = indices;
        ConstructorParameters = Array.AsReadOnly(parameters);
        ConstructorParameterDefaults = Array.AsReadOnly(defaults);
        CreateObjectWithArgs = createObjectWithArgs;
    }

    /// <summary>Constructs a scalar root definition with an explicit input-presence subset of its creator arguments.</summary>
    /// <remarks>The subset is a shallow, ordered snapshot of exact argument-member instances, not CLR parameter facts.
    /// It is checked only when RespectRequiredConstructorParameters is enabled. Empty preserves legacy behavior.
    /// This does not change whole-property IsRequired, nullable annotations, write behavior or creator authority.</remarks>
    public XmlTypeInfo(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
        string namespaceUri, Action<object>? onSerializing, Action<object>? onSerialized,
        Action<object>? onDeserializing, Action<object>? onDeserialized, XmlUnmappedMemberHandling? unmappedMemberHandling,
        Func<object?[], object> createObjectWithArgs, IEnumerable<XmlPropertyInfo> constructorParameters,
        IEnumerable<object?> constructorParameterDefaults, IEnumerable<XmlPropertyInfo> requiredConstructorParameters)
        : this(type, rootName, createObject, properties, namespaceUri, onSerializing, onSerialized,
            onDeserializing, onDeserialized, unmappedMemberHandling, createObjectWithArgs, constructorParameters, constructorParameterDefaults)
    {
        ArgumentNullException.ThrowIfNull(requiredConstructorParameters);
        var required = requiredConstructorParameters.Take(33).ToArray();
        var seen = new HashSet<XmlPropertyInfo>();
        // ponytail: at most 32 slots; index argument identities if the limit grows.
        if (required.Length > 32 || required.Any(p => p is null || !ConstructorParameters.Contains(p) || !seen.Add(p)))
            throw new ArgumentException("Required constructor parameters must be distinct argument-member instances from this definition.", nameof(requiredConstructorParameters));
        RequiredConstructorParameters = Array.AsReadOnly(required);
        RequiredConstructorParameterIndices = required.Select(p => Lookup[(p.Name, p.NamespaceUri, p.Kind)]).ToArray();
    }

    /// <summary>Overrides options for unknown attributes/elements during ordinary object binding; null inherits options.</summary>
    /// <remarks>Nil, scalar, collection and structural hosts retain options policy. Does not cascade to other contracts.</remarks>
    public XmlUnmappedMemberHandling? UnmappedMemberHandling { get; }

    /// <summary>Runs before ordinary object member getters, after contract compatibility checks.</summary>
    public Action<object>? OnSerializing { get; }
    /// <summary>Runs after successful object content, not after host close, flush or document completion.</summary>
    public Action<object>? OnSerialized { get; }
    /// <summary>Runs after a compatible instance is constructed, before ordinary assignments.</summary>
    public Action<object>? OnDeserializing { get; }
    /// <summary>Runs after successful object binding and required checks, not after document completion.</summary>
    public Action<object>? OnDeserialized { get; }
    internal bool HasCallbacks => OnSerializing is not null || OnSerialized is not null || OnDeserializing is not null || OnDeserialized is not null;

    /// <summary>Optional type-level converter declared via <see cref="XmlConverterAttribute"/>; lower precedence than <see cref="XmlSerializerOptions.Converters"/> and member-level converters.</summary>
    public XmlConverter? Converter { get; }
    internal XmlExtensionDataInfo? ExtensionData { get; }
    internal bool HasOverflowMembers => ExtensionData is not null || Wildcards is not null || NamespaceDeclarations is not null || MixedContent is not null;
    internal bool HasMemberConverters
    {
        get
        {
            for (int i = 0; i < PropertyArray.Length; i++)
                if (PropertyArray[i].Converter is not null) return true;
            return false;
        }
    }

    public Type Type { get; }
    public XmlExpandedName RootName { get; }
    public Func<object>? CreateObject { get; }
    /// <summary>Scalar root creator; null for legacy zero-argument definitions.</summary>
    public Func<object?[], object>? CreateObjectWithArgs { get; }
    /// <summary>Creator argument order, associated by exact member instance rather than wire or CLR names.</summary>
    public IReadOnlyList<XmlPropertyInfo> ConstructorParameters { get; } = Array.Empty<XmlPropertyInfo>();
    /// <summary>Shallow typed defaults for absent arguments; referenced objects are not cloned or frozen.</summary>
    public IReadOnlyList<object?> ConstructorParameterDefaults { get; } = Array.Empty<object?>();
    /// <summary>Input-only creator-argument subset checked by RespectRequiredConstructorParameters; all older overloads leave it empty.</summary>
    /// <remarks>Owner-declared logical slots, not inferred CLR parameters. Does not change property IsRequired or output omission.</remarks>
    public IReadOnlyList<XmlPropertyInfo> RequiredConstructorParameters { get; } = Array.Empty<XmlPropertyInfo>();
    public IReadOnlyList<XmlPropertyInfo> Properties { get; }
}

internal sealed class Utf8MemberLookup
{
    internal readonly struct Entry(byte[] localNameUtf8, byte[] namespaceUtf8, string namespaceUri, int propertyIndex, uint hash)
    {
        public readonly byte[] LocalNameUtf8 = localNameUtf8;
        public readonly byte[] NamespaceUtf8 = namespaceUtf8;
        public readonly string NamespaceUri = namespaceUri;
        public readonly int PropertyIndex = propertyIndex;
        public readonly uint Hash = hash;
    }

    private readonly Entry[] _elements;
    private readonly Entry[] _attributes;
    private readonly int[]? _elementBuckets;
    private readonly int _elementMask;
    private readonly bool _caseInsensitive;
    private readonly bool _allAscii;

    public Utf8MemberLookup(XmlPropertyInfo[] properties, bool caseInsensitive)
    {
        _caseInsensitive = caseInsensitive;
        int elemCount = 0;
        int attrCount = 0;
        for (int i = 0; i < properties.Length; i++)
        {
            XmlPropertyInfo p = properties[i];
            if (p.ChoiceInfo is { } choice)
                elemCount += choice.Branches.Length;
            else if (p.Kind == XmlMemberKind.Element)
                elemCount++;
            else if (p.Kind == XmlMemberKind.Attribute)
                attrCount++;
        }

        _elements = elemCount == 0 ? [] : new Entry[elemCount];
        _attributes = attrCount == 0 ? [] : new Entry[attrCount];
        bool allAscii = true;
        int ei = 0;
        int ai = 0;
        for (int i = 0; i < properties.Length; i++)
        {
            XmlPropertyInfo p = properties[i];
            if (p.Kind == XmlMemberKind.Text) continue;
            if (p.ChoiceInfo is { } choice)
            {
                for (int b = 0; b < choice.Branches.Length; b++)
                {
                    XmlChoiceBranch branch = choice.Branches[b];
                    byte[] bNameBytes = Encoding.UTF8.GetBytes(branch.Name);
                    byte[] bNsBytes = branch.NamespaceUri.Length == 0 ? [] : Encoding.UTF8.GetBytes(branch.NamespaceUri);
                    if (caseInsensitive && !Ascii.IsValid(bNameBytes)) allAscii = false;
                    uint bHash = ComputeHash(bNameBytes, caseInsensitive);
                    _elements[ei++] = new Entry(bNameBytes, bNsBytes, branch.NamespaceUri, i, bHash);
                }
                continue;
            }
            byte[] nameBytes = Encoding.UTF8.GetBytes(p.Name);
            byte[] nsBytes = p.NamespaceUri.Length == 0 ? [] : Encoding.UTF8.GetBytes(p.NamespaceUri);
            if (caseInsensitive && !Ascii.IsValid(nameBytes)) allAscii = false;
            uint hash = ComputeHash(nameBytes, caseInsensitive);
            var entry = new Entry(nameBytes, nsBytes, p.NamespaceUri, i, hash);
            if (p.Kind == XmlMemberKind.Element) _elements[ei++] = entry;
            else _attributes[ai++] = entry;
        }
        _allAscii = allAscii;

        if (_elements.Length > 12)
        {
            int cap = 16;
            while (cap < _elements.Length * 2) cap <<= 1;
            int[] buckets = new int[cap];
            int mask = cap - 1;
            for (int i = 0; i < _elements.Length; i++)
            {
                int slot = (int)(_elements[i].Hash & (uint)mask);
                while (buckets[slot] != 0) slot = (slot + 1) & mask;
                buckets[slot] = i + 1;
            }
            _elementBuckets = buckets;
            _elementMask = mask;
        }
    }

    public bool TryGetElement(ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8, out int propertyIndex, out bool needsStringFallback)
    {
        if (_elements.Length == 0)
        {
            propertyIndex = -1;
            needsStringFallback = false;
            return false;
        }
        if (_caseInsensitive && (!_allAscii || !Ascii.IsValid(localUtf8)))
        {
            propertyIndex = -1;
            needsStringFallback = true;
            return false;
        }
        needsStringFallback = false;
        if (_elementBuckets is null)
        {
            Entry[] elems = _elements;
            for (int i = 0; i < elems.Length; i++)
            {
                ref readonly Entry e = ref elems[i];
                if (e.LocalNameUtf8.Length == localUtf8.Length &&
                    e.NamespaceUtf8.Length == nsUtf8.Length &&
                    MatchesName(e.LocalNameUtf8, localUtf8, _caseInsensitive) &&
                    e.NamespaceUtf8.AsSpan().SequenceEqual(nsUtf8))
                {
                    propertyIndex = e.PropertyIndex;
                    return true;
                }
            }
            propertyIndex = -1;
            return false;
        }

        uint hash = ComputeHash(localUtf8, _caseInsensitive);
        int slot = (int)(hash & (uint)_elementMask);
        int[] buckets = _elementBuckets;
        while (true)
        {
            int stored = buckets[slot];
            if (stored == 0)
            {
                propertyIndex = -1;
                return false;
            }
            ref readonly Entry e = ref _elements[stored - 1];
            if (e.Hash == hash &&
                e.LocalNameUtf8.Length == localUtf8.Length &&
                e.NamespaceUtf8.Length == nsUtf8.Length &&
                MatchesName(e.LocalNameUtf8, localUtf8, _caseInsensitive) &&
                e.NamespaceUtf8.AsSpan().SequenceEqual(nsUtf8))
            {
                propertyIndex = e.PropertyIndex;
                return true;
            }
            slot = (slot + 1) & _elementMask;
        }
    }

    public bool TryGetElement(ReadOnlySpan<byte> localUtf8, string namespaceUri, out int propertyIndex, out bool needsStringFallback)
    {
        if (_elements.Length == 0)
        {
            propertyIndex = -1;
            needsStringFallback = false;
            return false;
        }
        if (_caseInsensitive && (!_allAscii || !Ascii.IsValid(localUtf8)))
        {
            propertyIndex = -1;
            needsStringFallback = true;
            return false;
        }
        needsStringFallback = false;
        if (_elementBuckets is null)
        {
            Entry[] elems = _elements;
            for (int i = 0; i < elems.Length; i++)
            {
                ref readonly Entry e = ref elems[i];
                if (e.LocalNameUtf8.Length == localUtf8.Length &&
                    string.Equals(e.NamespaceUri, namespaceUri, StringComparison.Ordinal) &&
                    MatchesName(e.LocalNameUtf8, localUtf8, _caseInsensitive))
                {
                    propertyIndex = e.PropertyIndex;
                    return true;
                }
            }
            propertyIndex = -1;
            return false;
        }

        uint hash = ComputeHash(localUtf8, _caseInsensitive);
        int slot = (int)(hash & (uint)_elementMask);
        int[] buckets = _elementBuckets;
        while (true)
        {
            int stored = buckets[slot];
            if (stored == 0)
            {
                propertyIndex = -1;
                return false;
            }
            ref readonly Entry e = ref _elements[stored - 1];
            if (e.Hash == hash &&
                e.LocalNameUtf8.Length == localUtf8.Length &&
                string.Equals(e.NamespaceUri, namespaceUri, StringComparison.Ordinal) &&
                MatchesName(e.LocalNameUtf8, localUtf8, _caseInsensitive))
            {
                propertyIndex = e.PropertyIndex;
                return true;
            }
            slot = (slot + 1) & _elementMask;
        }
    }

    public bool TryGetAttribute(ReadOnlySpan<byte> localUtf8, string namespaceUri, out int propertyIndex, out bool needsStringFallback)
    {
        if (_attributes.Length == 0)
        {
            propertyIndex = -1;
            needsStringFallback = false;
            return false;
        }
        if (_caseInsensitive && (!_allAscii || !Ascii.IsValid(localUtf8)))
        {
            propertyIndex = -1;
            needsStringFallback = true;
            return false;
        }
        needsStringFallback = false;
        Entry[] attrs = _attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            ref readonly Entry e = ref attrs[i];
            if (e.LocalNameUtf8.Length == localUtf8.Length &&
                string.Equals(e.NamespaceUri, namespaceUri, StringComparison.Ordinal) &&
                MatchesName(e.LocalNameUtf8, localUtf8, _caseInsensitive))
            {
                propertyIndex = e.PropertyIndex;
                return true;
            }
        }
        propertyIndex = -1;
        return false;
    }

    public bool TryGetAttribute(ReadOnlySpan<byte> localUtf8, ReadOnlySpan<byte> nsUtf8, out int propertyIndex, out bool needsStringFallback)
    {
        if (_attributes.Length == 0)
        {
            propertyIndex = -1;
            needsStringFallback = false;
            return false;
        }
        if (_caseInsensitive && (!_allAscii || !Ascii.IsValid(localUtf8)))
        {
            propertyIndex = -1;
            needsStringFallback = true;
            return false;
        }
        needsStringFallback = false;
        Entry[] attrs = _attributes;
        for (int i = 0; i < attrs.Length; i++)
        {
            ref readonly Entry e = ref attrs[i];
            if (e.LocalNameUtf8.Length == localUtf8.Length &&
                e.NamespaceUtf8.Length == nsUtf8.Length &&
                MatchesName(e.LocalNameUtf8, localUtf8, _caseInsensitive) &&
                e.NamespaceUtf8.AsSpan().SequenceEqual(nsUtf8))
            {
                propertyIndex = e.PropertyIndex;
                return true;
            }
        }
        propertyIndex = -1;
        return false;
    }

    private static bool MatchesName(byte[] expected, ReadOnlySpan<byte> actual, bool caseInsensitive) =>
        caseInsensitive ? Ascii.EqualsIgnoreCase(expected, actual) : expected.AsSpan().SequenceEqual(actual);

    private static uint ComputeHash(ReadOnlySpan<byte> utf8, bool caseInsensitive)
    {
        uint h = 2166136261u;
        if (!caseInsensitive)
        {
            for (int i = 0; i < utf8.Length; i++)
                h = (h ^ utf8[i]) * 16777619u;
        }
        else
        {
            for (int i = 0; i < utf8.Length; i++)
            {
                byte b = utf8[i];
                if ((uint)(b - (byte)'A') <= ('Z' - 'A')) b = (byte)(b + 32);
                h = (h ^ b) * 16777619u;
            }
        }
        return h;
    }
}

/// <summary>Immutable metadata associated with T; factory binding is typed, other members retain the base API.</summary>
public sealed partial class XmlTypeInfo<T> : XmlTypeInfo
{
    internal XmlTypeInfo(XmlTypeInfo source)
        : base(source)
    {
        if (source.Type != typeof(T))
            throw new InvalidOperationException($"Cannot project metadata for '{source.Type}' as XmlTypeInfo<{typeof(T)}>.");
    }

    private XmlTypeInfo(XmlTypeInfo<T> definition, IEnumerable<KeyValuePair<string, XmlTypeInfo>> derivedTypes)
        : base(definition, derivedTypes) { }

    internal XmlTypeInfo(string rootName, string namespaceUri, XmlUnionMetadata unionMetadata)
        : base(typeof(T), rootName, namespaceUri, unionMetadata) { }

    private XmlTypeInfo(XmlTypeInfo<T> definition, XmlUnionMetadata unionMetadata)
        : base(definition, unionMetadata) { }

    /// <summary>Returns an immutable copy of this union contract with a highest-precedence custom classifier delegate.</summary>
    public new XmlTypeInfo<T> WithUnionClassifier(Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?> classifier)
    {
        if (UnionMetadata is null)
            throw new InvalidOperationException($"'{Type}' is not a union contract.");
        return new XmlTypeInfo<T>(this, UnionMetadata.WithCustomClassifier(classifier));
    }

    /// <summary>Returns an immutable copy of this union contract with an updated XML representation and optional discriminator naming.</summary>
    public new XmlTypeInfo<T> WithUnionRepresentation(
        XmlUnionRepresentation representation,
        string? discriminatorAttributeName = null,
        string? discriminatorNamespace = null)
    {
        if (UnionMetadata is null)
            throw new InvalidOperationException($"'{Type}' is not a union contract.");
        return new XmlTypeInfo<T>(this, UnionMetadata.WithRepresentation(representation, discriminatorAttributeName, discriminatorNamespace));
    }

    /// <summary>Snapshots explicitly registered derived document-root contracts.</summary>
    /// <remarks>Registration membership is shallow-copied; contracts remain shared. Nested values do not participate.
    /// Options-only roots owned by opaque converters do not discover registrations; participating roots reject converters
    /// only on the selected contract, including a nil base.</remarks>
    public new XmlTypeInfo<T> WithDerivedTypes(IEnumerable<KeyValuePair<string, XmlTypeInfo>> derivedTypes) => new(this, derivedTypes);

    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri = "")
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri)
    {
        UnwrappedCreateObject = createObject;
    }

    /// <summary>Constructs immutable metadata with a trusted synchronous UTF-8 document handler.</summary>
    /// <remarks>The definition must describe a public sealed nonnested nongeneric class directly based on object,
    /// not an enumerable, with at least one int/bool/string element or attribute or nullable int/bool element,
    /// or one string text member with optional int/bool attributes. The handler is trusted executable metadata, not
    /// inspected or proven equivalent to the getters. It must write the complete declared root, attributes before elements,
    /// in definition order within each group, invoking each getter once, with the same getter effects,
    /// values and compact XML representation as ordinary serialization. It must not retain or complete the writer;
    /// the serializer calls Complete. Failures propagate without retry. Only owned synchronous byte output may use
    /// it, for a nonnull exact-type value with actual default-omission, default-cycle options, no converters
    /// and MaxDepth at least two. Indentation is supported only for namespace-free int/bool element-only
    /// definitions (the Core writer applies layout); other definitions require compact output.
    /// Definitions containing string or nullable members additionally require RespectNullableAnnotations=false.
    /// Nonnull elements use Text and full end tags, including empty strings. Optional namespace-free string or
    /// nullable int/bool elements in a flat non-text contract may specify WhenWritingNull; the handler must
    /// evaluate the getter once and omit the entire element when null. Otherwise null elements use
    /// xsi:nil="true" followed by the xmlns:xsi declaration for the XML Schema instance URI
    /// and a spaced empty close. Null string attributes and optional namespace-free nullable int/bool attributes
    /// in flat non-text contracts are omitted. A string text member is written directly,
    /// including empty text with a full end tag; null text throws the ordinary binding error.
    /// Attribute-only roots use a spaced empty close.
    /// Namespace-free flat non-text contracts may also use nonnullable sbyte/byte/short/ushort/uint/ulong
    /// elements and attributes, formatted with invariant numeric text; their indented operations use metadata.
    /// A nonempty ordinary default namespace root may have flat int/bool/string elements with inherited,
    /// changed or reset default namespaces and namespace-free int/bool attributes. Direct namespace URI
    /// spellings are restricted to visible ASCII, excluding the reserved xml/xmlns URIs.
    /// Other operations use ordinary metadata. Other namespace shapes, member types,
    /// other omission conditions and predicates are unsupported; wrapping metadata does not inherit the handler.</remarks>
    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<Utf8XmlWriter, T> serializeHandler)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            serializeHandler is null ? null! : (writer, value) => serializeHandler(writer, (T)value))
    {
        UnwrappedCreateObject = createObject;
    }

    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<object>? onSerializing, Action<object>? onSerialized, Action<object>? onDeserializing, Action<object>? onDeserialized)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized)
    {
        UnwrappedCreateObject = createObject;
    }

    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<object>? onSerializing, Action<object>? onSerialized, Action<object>? onDeserializing, Action<object>? onDeserialized,
        XmlUnmappedMemberHandling? unmappedMemberHandling)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized, unmappedMemberHandling)
    {
        UnwrappedCreateObject = createObject;
    }

    /// <summary>Constructs a scalar root constructor definition with typed creation.</summary>
    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<object>? onSerializing, Action<object>? onSerialized, Action<object>? onDeserializing, Action<object>? onDeserialized,
        XmlUnmappedMemberHandling? unmappedMemberHandling, Func<object?[], T> createObjectWithArgs,
        IEnumerable<XmlPropertyInfo> constructorParameters, IEnumerable<object?> constructorParameterDefaults)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized, unmappedMemberHandling,
            createObjectWithArgs is null ? null! : args => createObjectWithArgs(args)!, constructorParameters, constructorParameterDefaults)
    {
        UnwrappedCreateObject = createObject;
        UnwrappedCreateObjectWithArgs = createObjectWithArgs;
    }

    /// <summary>Constructs typed scalar root metadata with an explicit input-presence argument subset.</summary>
    public XmlTypeInfo(string rootName, Func<T>? createObject, IEnumerable<XmlPropertyInfo> properties, string namespaceUri,
        Action<object>? onSerializing, Action<object>? onSerialized, Action<object>? onDeserializing, Action<object>? onDeserialized,
        XmlUnmappedMemberHandling? unmappedMemberHandling, Func<object?[], T> createObjectWithArgs,
        IEnumerable<XmlPropertyInfo> constructorParameters, IEnumerable<object?> constructorParameterDefaults,
        IEnumerable<XmlPropertyInfo> requiredConstructorParameters)
        : base(typeof(T), rootName, createObject is null ? null : () => createObject()!, properties, namespaceUri,
            onSerializing, onSerialized, onDeserializing, onDeserialized, unmappedMemberHandling,
            createObjectWithArgs is null ? null! : args => createObjectWithArgs(args)!, constructorParameters, constructorParameterDefaults,
            requiredConstructorParameters)
    {
        UnwrappedCreateObject = createObject;
        UnwrappedCreateObjectWithArgs = createObjectWithArgs;
    }

    /// <summary>Returns a strongly typed immutable copy bound to a type-level custom <see cref="XmlConverter"/>.</summary>
    public new XmlTypeInfo<T> WithConverter(XmlConverter converter) => new(base.WithConverter(converter));

    /// <summary>Returns a strongly typed immutable copy configured with per-type reference-identity preservation.</summary>
    public new XmlTypeInfo<T> WithIsReference(bool isReference) => new(base.WithIsReference(isReference));

    /// <summary>Returns a strongly typed immutable copy configured with an <see cref="XmlExtensionDataAttribute"/> overflow member.</summary>
    public new XmlTypeInfo<T> WithExtensionData(Type memberType, Func<object, object?> get, Action<object, object?>? set) =>
        new(base.WithExtensionData(memberType, get, set));
}
