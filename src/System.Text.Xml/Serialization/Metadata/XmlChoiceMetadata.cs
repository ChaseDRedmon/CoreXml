using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Serialization.Metadata;

/// <summary>Describes a single allowlisted element branch of an <c>xsd:choice</c> member.</summary>
public sealed class XmlChoiceBranch
{
    public XmlChoiceBranch(
        string name,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type type,
        string namespaceUri = "",
        object? identifierValue = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(namespaceUri);
        if (!XmlNameCharacters.IsNCName(name.AsSpan()))
            XmlNameValidation.VerifyFourthEditionNCName(name);
        if (string.Equals(namespaceUri, "http://www.w3.org/2000/xmlns/", StringComparison.Ordinal))
            throw new ArgumentException("The xmlns namespace is reserved.", nameof(namespaceUri));

        Name = name;
        Type = type;
        ActualType = Nullable.GetUnderlyingType(type) ?? type;
        NamespaceUri = namespaceUri;
        IdentifierValue = identifierValue;
        IsNullable = !type.IsValueType || ActualType != type;
    }

    public string Name { get; }
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type Type { get; }
    public string NamespaceUri { get; }
    public object? IdentifierValue { get; }

    internal Type ActualType { get; }
    internal bool IsNullable { get; }
}

/// <summary>Describes the companion enum (or enum collection) member referenced by <see cref="XmlChoiceIdentifierAttribute"/>.</summary>
public sealed class XmlChoiceIdentifierInfo
{
    internal XmlChoiceIdentifierInfo(
        Type identifierType,
        Type enumType,
        bool isCollection,
        Func<object, object?> get,
        Action<object, object?>? set,
        Func<List<object>, object>? completeCollection)
    {
        ArgumentNullException.ThrowIfNull(identifierType);
        ArgumentNullException.ThrowIfNull(enumType);
        ArgumentNullException.ThrowIfNull(get);
        if (!enumType.IsEnum)
            throw new ArgumentException($"Choice identifier enum type '{enumType}' must be an enumeration.", nameof(enumType));

        IdentifierType = identifierType;
        EnumType = enumType;
        IsCollection = isCollection;
        Get = get;
        Set = set;
        CompleteCollection = completeCollection;
    }

    public Type IdentifierType { get; }
    public Type EnumType { get; }
    public bool IsCollection { get; }
    public Func<object, object?> Get { get; }
    public Action<object, object?>? Set { get; }

    internal Func<List<object>, object>? CompleteCollection { get; }

    /// <summary>Creates AOT-safe choice identifier metadata for a scalar <typeparamref name="TEnum"/> (or <see cref="Nullable{T}"/>) member.</summary>
    public static XmlChoiceIdentifierInfo CreateScalar<TEnum>(Func<object, object?> get, Action<object, object?>? set)
        where TEnum : struct, Enum =>
        new(typeof(TEnum), typeof(TEnum), isCollection: false, get, set, completeCollection: null);

    /// <summary>Creates AOT-safe choice identifier metadata for a <typeparamref name="TEnum"/>[] collection member.</summary>
    public static XmlChoiceIdentifierInfo CreateArray<TEnum>(Func<object, object?> get, Action<object, object?>? set)
        where TEnum : struct, Enum =>
        new(typeof(TEnum[]), typeof(TEnum), isCollection: true, get, set, static values =>
        {
            var array = new TEnum[values.Count];
            for (int i = 0; i < values.Count; i++)
                array[i] = (TEnum)values[i];
            return array;
        });

    /// <summary>Creates AOT-safe choice identifier metadata for a <see cref="List{T}"/> of <typeparamref name="TEnum"/> member.</summary>
    public static XmlChoiceIdentifierInfo CreateList<TEnum>(Func<object, object?> get, Action<object, object?>? set)
        where TEnum : struct, Enum =>
        new(typeof(List<TEnum>), typeof(TEnum), isCollection: true, get, set, static values =>
        {
            var list = new List<TEnum>(values.Count);
            for (int i = 0; i < values.Count; i++)
                list.Add((TEnum)values[i]);
            return list;
        });

    [RequiresDynamicCode("Dynamic choice identifier array/collection creation uses reflection.")]
    [RequiresUnreferencedCode("Dynamic choice identifier array/collection creation uses reflection.")]
    internal static XmlChoiceIdentifierInfo CreateReflection(
        Type identifierType,
        Type enumType,
        bool isCollection,
        Func<object, object?> get,
        Action<object, object?>? set)
    {
        Func<List<object>, object>? complete = null;
        if (isCollection)
        {
            if (identifierType.IsArray)
            {
                complete = values =>
                {
                    Array array = Array.CreateInstance(enumType, values.Count);
                    for (int i = 0; i < values.Count; i++)
                        array.SetValue(values[i], i);
                    return array;
                };
            }
            else
            {
                CollectionShape shape = CollectionShape.Inspect(identifierType);
                if (shape.ItemType is null || shape.IsDictionary || shape.ItemType != enumType || shape.Create is null)
                    throw new InvalidOperationException($"Choice identifier collection type '{identifierType}' must be an array or supported collection of '{enumType}'.");
                complete = values =>
                {
                    object builder = shape.Create();
                    for (int i = 0; i < values.Count; i++)
                    {
                        if (shape.Add is { } add) add(builder, values[i]);
                        else ((IList)builder).Add(values[i]);
                    }
                    return shape.Complete is { } comp ? comp(builder) : builder;
                };
            }
        }
        return new(identifierType, enumType, isCollection, get, set, complete);
    }
}

internal sealed class XmlChoiceInfo
{
    public readonly XmlChoiceBranch[] Branches;
    public readonly ReadOnlyCollection<XmlChoiceBranch> BranchesReadOnly;
    public readonly XmlChoiceIdentifierInfo? Identifier;
    public readonly bool IsCollection;
    public readonly Type TargetItemType;
    public readonly Dictionary<(string Name, string Ns), XmlChoiceBranch> ByExpandedName;
    public readonly Dictionary<Type, XmlChoiceBranch>? ByRuntimeType;
    public readonly Dictionary<object, XmlChoiceBranch>? ByIdentifierValue;

    public XmlChoiceInfo(
        Type propertyType,
        IEnumerable<XmlChoiceBranch> branches,
        XmlChoiceIdentifierInfo? identifier)
    {
        ArgumentNullException.ThrowIfNull(branches);
        XmlChoiceBranch[] arr = branches.ToArray();
        if (arr.Length == 0)
            throw new ArgumentException("Choice metadata requires at least one branch.", nameof(branches));

        bool isCollection = TryGetCollectionItemTypeAotSafe(propertyType, out Type? itemType);
        Type targetItemType = isCollection ? itemType! : propertyType;

        if (identifier is not null && identifier.IsCollection != isCollection)
            throw new InvalidOperationException(isCollection
                ? "Collection choice properties require a collection [XmlChoiceIdentifier] member."
                : "Scalar choice properties require a scalar [XmlChoiceIdentifier] member.");

        var byName = new Dictionary<(string Name, string Ns), XmlChoiceBranch>(arr.Length);
        var byType = new Dictionary<Type, XmlChoiceBranch>(arr.Length);
        Dictionary<object, XmlChoiceBranch>? byId = identifier is not null ? new Dictionary<object, XmlChoiceBranch>(arr.Length) : null;
        bool hasDuplicateRuntimeType = false;

        for (int i = 0; i < arr.Length; i++)
        {
            XmlChoiceBranch branch = arr[i] ?? throw new ArgumentException("Null choice branch.", nameof(branches));
            if (!byName.TryAdd((branch.Name, branch.NamespaceUri), branch))
                throw new InvalidOperationException($"Duplicate choice branch element '{branch.Name}' in namespace '{branch.NamespaceUri}'.");

            if (!IsAssignableBranchType(targetItemType, branch.Type))
                throw new InvalidOperationException($"Choice branch type '{branch.Type}' is not assignable to '{targetItemType}'.");

            if (!byType.TryAdd(branch.ActualType, branch))
                hasDuplicateRuntimeType = true;

            if (identifier is not null)
            {
                if (branch.IdentifierValue is null || branch.IdentifierValue.GetType() != identifier.EnumType)
                    throw new InvalidOperationException($"Choice branch '{branch.Name}' must provide an identifier value of enum type '{identifier.EnumType}'.");
                if (!byId!.TryAdd(branch.IdentifierValue, branch))
                    throw new InvalidOperationException($"Duplicate choice identifier value '{branch.IdentifierValue}' on branch '{branch.Name}'.");
            }
        }

        if (hasDuplicateRuntimeType && identifier is null)
            throw new InvalidOperationException("Multiple XML choice branches share the same CLR type without an [XmlChoiceIdentifier] member.");

        Branches = arr;
        BranchesReadOnly = new ReadOnlyCollection<XmlChoiceBranch>(arr);
        Identifier = identifier;
        IsCollection = isCollection;
        TargetItemType = targetItemType;
        ByExpandedName = byName;
        ByRuntimeType = hasDuplicateRuntimeType ? null : byType;
        ByIdentifierValue = byId;
    }

    internal static bool TryGetCollectionItemTypeAotSafe(Type propertyType, [NotNullWhen(true)] out Type? itemType)
    {
        if (propertyType == typeof(string) || propertyType == typeof(byte[]))
        {
            itemType = null;
            return false;
        }
        if (propertyType.IsArray && propertyType.GetArrayRank() == 1)
        {
            itemType = propertyType.GetElementType()!;
            return true;
        }
        if (propertyType.IsGenericType)
        {
            Type def = propertyType.GetGenericTypeDefinition();
            if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) ||
                def == typeof(IEnumerable<>) || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>) ||
                def == typeof(Collection<>) || def == typeof(ReadOnlyCollection<>))
            {
                itemType = propertyType.GetGenericArguments()[0];
                return true;
            }
        }
        itemType = null;
        return false;
    }

    private static bool IsAssignableBranchType(Type targetType, Type branchType)
    {
        if (targetType.IsAssignableFrom(branchType))
            return true;
        Type? targetUnderlying = Nullable.GetUnderlyingType(targetType);
        Type branchActual = Nullable.GetUnderlyingType(branchType) ?? branchType;
        return targetUnderlying is not null && targetUnderlying.IsAssignableFrom(branchActual);
    }

    public bool TryMatchRead(string localName, string ns, string defaultElementNamespace, bool caseInsensitive, [NotNullWhen(true)] out XmlChoiceBranch? branch)
    {
        if (!caseInsensitive)
        {
            if (ByExpandedName.TryGetValue((localName, ns), out branch))
                return true;
            if (defaultElementNamespace.Length != 0 && string.Equals(ns, defaultElementNamespace, StringComparison.Ordinal) &&
                ByExpandedName.TryGetValue((localName, ""), out branch))
                return true;
            return false;
        }

        for (int i = 0; i < Branches.Length; i++)
        {
            XmlChoiceBranch b = Branches[i];
            if (!string.Equals(b.Name, localName, StringComparison.OrdinalIgnoreCase))
                continue;
            string effectiveNs = b.NamespaceUri.Length != 0 ? b.NamespaceUri : defaultElementNamespace;
            if (string.Equals(effectiveNs, ns, StringComparison.Ordinal) || string.Equals(b.NamespaceUri, ns, StringComparison.Ordinal))
            {
                branch = b;
                return true;
            }
        }
        branch = null;
        return false;
    }

    public XmlChoiceBranch ResolveWriteBranch(object? value, object? identifierValue, XmlSerializerOptions options)
    {
        if (ByIdentifierValue is not null)
        {
            if (identifierValue is null || !ByIdentifierValue.TryGetValue(identifierValue, out XmlChoiceBranch? idBranch))
                throw new InvalidOperationException($"Choice identifier value '{identifierValue ?? "(null)"}' does not match any declared choice branch.");
            if (value is not null)
            {
                VerifyAllowedRuntimeType(idBranch, value, options);
            }
            return idBranch;
        }

        if (value is null)
        {
            if (Branches.Length == 1 && Branches[0].IsNullable)
                return Branches[0];
            throw new InvalidOperationException("Cannot determine XML choice element name for a null item without [XmlChoiceIdentifier].");
        }

        Type runtimeType = value.GetType();
        if (ByRuntimeType is not null && ByRuntimeType.TryGetValue(runtimeType, out XmlChoiceBranch? direct))
            return direct;

        // Allow explicitly registered polymorphic base branch only if exact match failed and nested polymorphism is enabled.
        if (options.UsesNestedDiscriminator)
        {
            for (int i = 0; i < Branches.Length; i++)
            {
                XmlChoiceBranch candidate = Branches[i];
                if (candidate.ActualType.IsAssignableFrom(runtimeType) &&
                    options.TryGetTypeInfoCore(candidate.ActualType, out XmlTypeInfo? baseInfo) &&
                    baseInfo.PolymorphicBase is not null)
                {
                    return candidate;
                }
            }
        }

        throw new NotSupportedException($"Runtime type '{runtimeType}' is not an allowlisted XML choice branch.");
    }

    private static void VerifyAllowedRuntimeType(XmlChoiceBranch branch, object value, XmlSerializerOptions options)
    {
        Type runtimeType = value.GetType();
        if (runtimeType == branch.ActualType)
            return;
        if (options.UsesNestedDiscriminator &&
            branch.ActualType.IsAssignableFrom(runtimeType) &&
            options.TryGetTypeInfoCore(branch.ActualType, out XmlTypeInfo? baseInfo) &&
            baseInfo.PolymorphicBase is not null)
            return;
        throw new NotSupportedException($"Runtime type '{runtimeType}' does not match selected XML choice branch '{branch.Name}' ({branch.Type}).");
    }

    public static List<object> ReadIdentifierValues(object? rawCollection)
    {
        var result = new List<object>();
        if (rawCollection is null) return result;
        if (rawCollection is IEnumerable enumerable)
        {
            foreach (object? item in enumerable)
            {
                if (item is null)
                    throw new InvalidOperationException("Choice identifier collection cannot contain null enum elements.");
                result.Add(item);
            }
        }
        return result;
    }
}
