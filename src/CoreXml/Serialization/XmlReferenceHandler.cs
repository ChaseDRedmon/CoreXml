using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml;
using CoreXml.Serialization.Metadata;

namespace CoreXml.Serialization;

internal enum XmlReferenceHandlingMode
{
    Preserve = 0,
    IgnoreCycles = 1
}

/// <summary>
/// Configures how <see cref="XmlSerializer"/> handles object identity, shared DAG references, and reference cycles.
/// </summary>
public abstract class XmlReferenceHandler
{
    /// <summary>The XML namespace URI used for <c>id</c> and <c>ref</c> reference preservation attributes.</summary>
    public const string ReferenceNamespace = "urn:system-text-xml:references:v1";

    /// <summary>
    /// The WCF / <see cref="System.Runtime.Serialization.DataContractSerializer"/> XML namespace URI
    /// used for <c>z:Id</c> and <c>z:Ref</c> reference preservation attributes.
    /// </summary>
    public const string DataContractReferenceNamespace = "http://schemas.microsoft.com/2003/10/Serialization/";

    /// <summary>
    /// Preserves object identity across shared DAG nodes and cyclic object graphs using
    /// <c>id</c> and <c>ref</c> attributes in <see cref="ReferenceNamespace"/>.
    /// </summary>
    public static XmlReferenceHandler Preserve { get; } = new PreserveReferenceHandler();

    /// <summary>
    /// Preserves object identity across shared DAG nodes and cyclic object graphs using WCF /
    /// <see cref="System.Runtime.Serialization.DataContractSerializer"/> wire format
    /// (<c>z:Id="i1"</c> / <c>z:Ref="i1"</c> in <see cref="DataContractReferenceNamespace"/>).
    /// </summary>
    public static XmlReferenceHandler PreserveDataContract { get; } = new DataContractReferenceHandler(trackOnlyIsReferenceTypes: false);

    /// <summary>
    /// Preserves object identity using WCF / <see cref="System.Runtime.Serialization.DataContractSerializer"/>
    /// wire format (<c>z:Id="i1"</c> / <c>z:Ref="i1"</c> in <see cref="DataContractReferenceNamespace"/>)
    /// exclusively for types whose metadata has <see cref="Metadata.XmlTypeInfo.IsReference"/> set to <see langword="true"/>
    /// (such as <c>[DataContract(IsReference = true)]</c>).
    /// </summary>
    public static XmlReferenceHandler PreserveDataContractIsReference { get; } = new DataContractReferenceHandler(trackOnlyIsReferenceTypes: true);

    /// <summary>
    /// Replaces active cyclic back-references with <c>xsi:nil="true"</c> on write without tracking identity on read.
    /// </summary>
    public static XmlReferenceHandler IgnoreCycles { get; } = new IgnoreCyclesReferenceHandler();

    /// <summary>Creates a fresh <see cref="XmlReferenceResolver"/> instance for a single serialization or deserialization operation.</summary>
    public abstract XmlReferenceResolver CreateResolver();

    internal virtual XmlReferenceHandlingMode HandlingMode => XmlReferenceHandlingMode.Preserve;
    internal virtual string ReferenceAttributeNamespace => ReferenceNamespace;
    internal virtual string IdAttributeLocalName => "id";
    internal virtual string RefAttributeLocalName => "ref";
    internal virtual bool TrackOnlyIsReferenceTypes => false;
    internal virtual bool AllowNilWithRefAttribute => false;

    internal virtual XmlReferenceResolver CreateResolver(XmlSerializerOptions options) => CreateResolver();

    private sealed class PreserveReferenceHandler : XmlReferenceHandler
    {
        public override XmlReferenceResolver CreateResolver() => new PreserveReferenceResolver(long.MaxValue, idPrefix: string.Empty);

        internal override XmlReferenceResolver CreateResolver(XmlSerializerOptions options)
        {
            long budget = options.MaxCharactersInDocument > 0
                ? Math.Max(options.MaxCharactersInDocument, 1024L)
                : 16L * 1024 * 1024;
            return new PreserveReferenceResolver(budget, idPrefix: string.Empty, options);
        }
    }

    private sealed class DataContractReferenceHandler(bool trackOnlyIsReferenceTypes) : XmlReferenceHandler
    {
        internal override string ReferenceAttributeNamespace => DataContractReferenceNamespace;
        internal override string IdAttributeLocalName => "Id";
        internal override string RefAttributeLocalName => "Ref";
        internal override bool TrackOnlyIsReferenceTypes => trackOnlyIsReferenceTypes;
        internal override bool AllowNilWithRefAttribute => true;

        public override XmlReferenceResolver CreateResolver() => new PreserveReferenceResolver(long.MaxValue, idPrefix: "i");

        internal override XmlReferenceResolver CreateResolver(XmlSerializerOptions options)
        {
            long budget = options.MaxCharactersInDocument > 0
                ? Math.Max(options.MaxCharactersInDocument, 1024L)
                : 16L * 1024 * 1024;
            return new PreserveReferenceResolver(budget, idPrefix: "i", options);
        }
    }

    private sealed class IgnoreCyclesReferenceHandler : XmlReferenceHandler
    {
        internal override XmlReferenceHandlingMode HandlingMode => XmlReferenceHandlingMode.IgnoreCycles;

        public override XmlReferenceResolver CreateResolver() =>
            throw new NotSupportedException("XmlReferenceHandler.IgnoreCycles does not create a reference resolver.");
    }
}

/// <summary>
/// An <see cref="XmlReferenceHandler"/> that creates a new <typeparamref name="T"/> resolver for each operation.
/// </summary>
public sealed class XmlReferenceHandler<T> : XmlReferenceHandler
    where T : XmlReferenceResolver, new()
{
    public override XmlReferenceResolver CreateResolver() => new T();
}

/// <summary>
/// Tracks and resolves reference IDs for a single XML serialization or deserialization operation.
/// </summary>
public abstract class XmlReferenceResolver
{
    private HashSet<object>? _defaultInConstruction;
    private HashSet<object>? _defaultVerifiedAcyclic;

    /// <summary>Associates <paramref name="referenceId"/> with <paramref name="value"/> during deserialization.</summary>
    public abstract void AddReference(string referenceId, object value);

    /// <summary>Gets or assigns a reference ID for <paramref name="value"/> during serialization.</summary>
    public abstract string GetReference(object value, out bool alreadyExists);

    /// <summary>Resolves a previously registered <paramref name="referenceId"/> during deserialization.</summary>
    public abstract object ResolveReference(string referenceId);

    internal virtual void BeginReferenceConstruction(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        (_defaultInConstruction ??= new HashSet<object>(ReferenceEqualityComparer.Instance)).Add(value);
    }

    internal virtual void EndReferenceConstruction(object value)
    {
        _defaultInConstruction?.Remove(value);
    }

    internal virtual bool IsReferenceInConstruction(object value) =>
        _defaultInConstruction is not null && _defaultInConstruction.Contains(value);

    internal virtual void ValidateHashedOrOrderedKeyOrElement(object candidate, bool requiresComparison, XmlSerializerOptions? options = null) =>
        ReferenceGraphValidator.ValidateHashedOrOrderedKeyOrElement(candidate, requiresComparison, this, ref _defaultVerifiedAcyclic, options);
}

internal sealed class PreserveReferenceResolver : XmlReferenceResolver
{
    private Dictionary<object, string>? _objectToId;
    private Dictionary<string, object>? _idToObject;
    private HashSet<object>? _inConstruction;
    private HashSet<object>? _verifiedAcyclic;
    private readonly XmlSerializerOptions? _options;
    private readonly string _idPrefix;
    private long _nextId;
    private long _remainingBudget;

    public PreserveReferenceResolver(long budget, string idPrefix = "", XmlSerializerOptions? options = null)
    {
        _remainingBudget = budget;
        _idPrefix = idPrefix;
        _options = options;
    }

    public override void AddReference(string referenceId, object value)
    {
        if (string.IsNullOrWhiteSpace(referenceId))
            throw new XmlProcessingException("XML reference id attribute cannot be empty or whitespace.");
        ArgumentNullException.ThrowIfNull(value);

        long cost = 16L + referenceId.Length;
        if (cost > _remainingBudget)
            throw new XmlProcessingException("XML reference table exceeds maximum document character budget.");
        _remainingBudget -= cost;

        _idToObject ??= new Dictionary<string, object>(StringComparer.Ordinal);
        if (!_idToObject.TryAdd(referenceId, value))
            throw new XmlProcessingException("Duplicate XML reference id.");
    }

    public override string GetReference(object value, out bool alreadyExists)
    {
        ArgumentNullException.ThrowIfNull(value);
        _objectToId ??= new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        if (_objectToId.TryGetValue(value, out string? existing))
        {
            alreadyExists = true;
            return existing;
        }
        alreadyExists = false;
        string num = (++_nextId).ToString(CultureInfo.InvariantCulture);
        string id = _idPrefix.Length == 0 ? num : string.Concat(_idPrefix, num);
        _objectToId.Add(value, id);
        return id;
    }

    public override object ResolveReference(string referenceId)
    {
        if (string.IsNullOrWhiteSpace(referenceId))
            throw new XmlProcessingException("XML reference ref attribute cannot be empty or whitespace.");
        if (_idToObject is not null && _idToObject.TryGetValue(referenceId, out object? resolved))
            return resolved;
        throw new XmlProcessingException("Unresolved XML reference id.");
    }

    internal override void BeginReferenceConstruction(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        (_inConstruction ??= new HashSet<object>(ReferenceEqualityComparer.Instance)).Add(value);
    }

    internal override void EndReferenceConstruction(object value)
    {
        _inConstruction?.Remove(value);
    }

    internal override bool IsReferenceInConstruction(object value) =>
        _inConstruction is not null && _inConstruction.Contains(value);

    internal override void ValidateHashedOrOrderedKeyOrElement(object candidate, bool requiresComparison, XmlSerializerOptions? options = null) =>
        ReferenceGraphValidator.ValidateHashedOrOrderedKeyOrElement(candidate, requiresComparison, this, ref _verifiedAcyclic, options ?? _options);
}

internal static class ReferenceGraphValidator
{
    private static readonly Type[] s_objectParamTypes = [typeof(object)];
    private static readonly ConcurrentDictionary<Type, TypeGraphMetadata> s_typeMetadata = new();

    private sealed class TypeGraphMetadata(
        bool isKnownAcyclic,
        bool overridesEqualityOrHash,
        bool implementsComparable,
        bool isBclDictionary,
        bool isBclCollection,
        bool isImmutableArray,
        FieldInfo[] referenceBearingFields)
    {
        public readonly bool IsKnownAcyclic = isKnownAcyclic;
        public readonly bool OverridesEqualityOrHash = overridesEqualityOrHash;
        public readonly bool ImplementsComparable = implementsComparable;
        public readonly bool IsBclDictionary = isBclDictionary;
        public readonly bool IsBclCollection = isBclCollection;
        public readonly bool IsImmutableArray = isImmutableArray;
        public readonly FieldInfo[] ReferenceBearingFields = referenceBearingFields;
    }

    internal static void ValidateHashedOrOrderedKeyOrElement(
        object candidate,
        bool requiresComparison,
        XmlReferenceResolver resolver,
        ref HashSet<object>? verifiedAcyclic,
        XmlSerializerOptions? options)
    {
        Type candidateType = candidate.GetType();
        if (candidateType == typeof(string) || candidateType.IsPrimitive || candidateType.IsEnum)
            return;

        TypeGraphMetadata meta = GetTypeMetadata(candidateType);
        if (meta.IsKnownAcyclic)
            return;

        bool valueSemantics = meta.OverridesEqualityOrHash || (requiresComparison && meta.ImplementsComparable);
        if (!valueSemantics)
        {
            if (resolver.IsReferenceInConstruction(candidate))
                throw new XmlProcessingException("Cannot add a reference-tracked object to a hashed or ordered collection while it is still being constructed.");
            return;
        }

        if (resolver.IsReferenceInConstruction(candidate))
            throw new XmlProcessingException("Cannot add a reference-tracked object to a hashed or ordered collection while it is still being constructed.");

        if (!candidateType.IsValueType && verifiedAcyclic is not null && verifiedAcyclic.Contains(candidate))
            return;

        HashSet<object> verified = verifiedAcyclic ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
        var onPath = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(object Node, bool Exiting)>();
        stack.Push((candidate, false));

        while (stack.Count > 0)
        {
            (object current, bool exiting) = stack.Pop();
            if (exiting)
            {
                onPath.Remove(current);
                if (!current.GetType().IsValueType)
                    verified.Add(current);
                continue;
            }

            Type currentType = current.GetType();
            if (!currentType.IsValueType && verified.Contains(current))
                continue;

            if (resolver.IsReferenceInConstruction(current))
                throw new XmlProcessingException("Cannot add an object referencing an in-construction instance to a hashed or ordered collection.");

            if (!onPath.Add(current))
                throw new XmlProcessingException("Cannot add a cyclic object graph to a hashed or ordered collection.");

            stack.Push((current, true));

            TypeGraphMetadata currentMeta = currentType == candidateType ? meta : GetTypeMetadata(currentType);
            if (!currentMeta.IsKnownAcyclic)
                PushChildReferences(current, currentMeta, stack, verified, options);
        }
    }

    private static void PushChildReferences(
        object current,
        TypeGraphMetadata meta,
        Stack<(object Node, bool Exiting)> stack,
        HashSet<object> verified,
        XmlSerializerOptions? options)
    {
        if (current is Array arr)
        {
            if (arr.Length == 0)
                return;
            if (arr.Rank == 1 && arr is object?[] objArr)
            {
                for (int i = 0; i < objArr.Length; i++)
                    TryPushChild(objArr[i], stack, verified);
                return;
            }
            foreach (object? item in arr)
                TryPushChild(item, stack, verified);
            return;
        }

        if (meta.IsBclDictionary)
        {
            if (current is IDictionary dict)
            {
                foreach (DictionaryEntry entry in dict)
                {
                    TryPushChild(entry.Key, stack, verified);
                    TryPushChild(entry.Value, stack, verified);
                }
            }
            else if (current is IEnumerable enumerable)
            {
                foreach (object? entry in enumerable)
                    TryPushChild(entry, stack, verified);
            }
            return;
        }

        if (meta.IsBclCollection)
        {
            if (current is IEnumerable enumerable)
            {
                if (meta.IsImmutableArray)
                {
                    try
                    {
                        foreach (object? item in enumerable)
                            TryPushChild(item, stack, verified);
                    }
                    catch (InvalidOperationException)
                    {
                        // default(ImmutableArray<T>) has no backing array and cannot hold references.
                    }
                }
                else
                {
                    foreach (object? item in enumerable)
                        TryPushChild(item, stack, verified);
                }
            }
            return;
        }

        if (current is ITuple tuple)
        {
            int len = tuple.Length;
            for (int i = 0; i < len; i++)
                TryPushChild(tuple[i], stack, verified);
            return;
        }

        if (options is not null && TryGetTypeInfoForGraphWalk(options, current.GetType(), out XmlTypeInfo? typeInfo))
        {
            XmlPropertyInfo[] props = typeInfo.PropertyArray;
            for (int i = 0; i < props.Length; i++)
            {
                XmlPropertyInfo p = props[i];
                if (p.IsScalar && p.ActualType != typeof(object))
                    continue;
                TryPushChild(p.Get(current), stack, verified);
            }
        }

        FieldInfo[] fields = meta.ReferenceBearingFields;
        for (int i = 0; i < fields.Length; i++)
            TryPushChild(fields[i].GetValue(current), stack, verified);

        if (current is IDictionary customDict)
        {
            foreach (DictionaryEntry entry in customDict)
            {
                TryPushChild(entry.Key, stack, verified);
                TryPushChild(entry.Value, stack, verified);
            }
        }
        else if (current is IEnumerable customEnum and not string)
        {
            foreach (object? item in customEnum)
                TryPushChild(item, stack, verified);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TryPushChild(
        object? child,
        Stack<(object Node, bool Exiting)> stack,
        HashSet<object> verified)
    {
        if (child is null)
            return;
        Type childType = child.GetType();
        if (childType == typeof(string) || childType.IsPrimitive || childType.IsEnum)
            return;
        if (!childType.IsValueType && verified.Contains(child))
            return;
        if (GetTypeMetadata(childType).IsKnownAcyclic)
            return;
        stack.Push((child, false));
    }

    private static bool TryGetTypeInfoForGraphWalk(XmlSerializerOptions options, Type runtimeType, [NotNullWhen(true)] out XmlTypeInfo? typeInfo)
    {
        if (options.TryGetCachedTypeInfo(runtimeType, out typeInfo))
            return true;
        if (options.TypeInfoResolver is XmlSerializerContext ctx)
        {
            typeInfo = ctx.GetTypeInfo(runtimeType);
            if (typeInfo is not null)
                return true;
        }
        typeInfo = null;
        return false;
    }

    private static TypeGraphMetadata GetTypeMetadata(Type type) =>
        s_typeMetadata.GetOrAdd(type, static t => BuildTypeMetadata(t));

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reference graph safety inspects runtime object equality, comparison, and instance fields only for objects participating in reference preservation.")]
    private static TypeGraphMetadata BuildTypeMetadata(Type type)
    {
        if (IsKnownAcyclicLeaf(type))
            return new TypeGraphMetadata(isKnownAcyclic: true, overridesEqualityOrHash: false, implementsComparable: false, isBclDictionary: false, isBclCollection: false, isImmutableArray: false, referenceBearingFields: []);

        bool isBclDict = IsExactBclDictionaryType(type);
        bool isBclCol = !isBclDict && IsExactBclCollectionType(type);
        bool isImmutableArray = isBclCol && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>);

        if (isBclCol && type.IsGenericType)
        {
            Type itemArg = type.GetGenericArguments()[0];
            Type actualItem = Nullable.GetUnderlyingType(itemArg) ?? itemArg;
            if (actualItem.IsSealed && IsKnownAcyclicLeaf(actualItem))
                return new TypeGraphMetadata(isKnownAcyclic: true, overridesEqualityOrHash: type.IsValueType, implementsComparable: false, isBclDictionary: false, isBclCollection: true, isImmutableArray: isImmutableArray, referenceBearingFields: []);
        }

        if (isBclDict && type.IsGenericType)
        {
            Type[] args = type.GetGenericArguments();
            if (args.Length == 2)
            {
                Type actualKey = Nullable.GetUnderlyingType(args[0]) ?? args[0];
                Type actualVal = Nullable.GetUnderlyingType(args[1]) ?? args[1];
                if (actualKey.IsSealed && IsKnownAcyclicLeaf(actualKey) && actualVal.IsSealed && IsKnownAcyclicLeaf(actualVal))
                    return new TypeGraphMetadata(isKnownAcyclic: true, overridesEqualityOrHash: false, implementsComparable: false, isBclDictionary: true, isBclCollection: false, isImmutableArray: false, referenceBearingFields: []);
            }
        }

        bool overridesEqualityOrHash = type.IsValueType;
        if (!overridesEqualityOrHash && !type.IsArray && !isBclDict && !isBclCol)
        {
            MethodInfo? getHashCode = type.GetMethod(nameof(object.GetHashCode), BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
            MethodInfo? equals = type.GetMethod(nameof(object.Equals), BindingFlags.Public | BindingFlags.Instance, binder: null, s_objectParamTypes, modifiers: null);
            if ((getHashCode is not null && getHashCode.DeclaringType != typeof(object)) ||
                (equals is not null && equals.DeclaringType != typeof(object)))
            {
                overridesEqualityOrHash = true;
            }
            else
            {
                foreach (Type iface in type.GetInterfaces())
                {
                    if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEquatable<>))
                    {
                        overridesEqualityOrHash = true;
                        break;
                    }
                }
            }
        }

        bool implementsComparable = typeof(IComparable).IsAssignableFrom(type);
        if (!implementsComparable)
        {
            foreach (Type iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IComparable<>))
                {
                    implementsComparable = true;
                    break;
                }
            }
        }

        FieldInfo[] fields = isBclDict || isBclCol || type.IsArray
            ? []
            : CollectReferenceBearingFields(type);

        return new TypeGraphMetadata(isKnownAcyclic: false, overridesEqualityOrHash, implementsComparable, isBclDict, isBclCol, isImmutableArray, fields);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Reference graph safety inspects declared instance fields only for reference-tracked object graphs.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Reference graph safety inspects declared instance fields along the inheritance hierarchy only for reference-tracked object graphs.")]
    private static FieldInfo[] CollectReferenceBearingFields(Type type)
    {
        List<FieldInfo>? result = null;
        for (Type? cur = type; cur is not null && cur != typeof(object) && cur != typeof(ValueType); cur = cur.BaseType)
        {
            if (IsExactBclDictionaryType(cur) || IsExactBclCollectionType(cur))
                break;

            FieldInfo[] declared = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            for (int i = 0; i < declared.Length; i++)
            {
                FieldInfo field = declared[i];
                if (IsFieldTypeKnownAcyclic(field.FieldType))
                    continue;
                (result ??= new List<FieldInfo>(declared.Length)).Add(field);
            }
        }
        return result is null ? [] : result.ToArray();
    }

    private static bool IsFieldTypeKnownAcyclic(Type fieldType)
    {
        Type actual = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
        return actual.IsSealed && IsKnownAcyclicLeaf(actual);
    }

    private static bool IsKnownAcyclicLeaf(Type type)
    {
        if (type.IsPrimitive || type.IsEnum || type.IsPointer)
            return true;
        if (type == typeof(string) ||
            type == typeof(decimal) ||
            type == typeof(DateTime) ||
            type == typeof(DateTimeOffset) ||
            type == typeof(TimeSpan) ||
            type == typeof(DateOnly) ||
            type == typeof(TimeOnly) ||
            type == typeof(Guid) ||
            type == typeof(Half) ||
            type == typeof(Int128) ||
            type == typeof(UInt128) ||
            type == typeof(BigInteger) ||
            type == typeof(Complex) ||
            type == typeof(Rune) ||
            type == typeof(Index) ||
            type == typeof(Range) ||
            type == typeof(Uri) ||
            type == typeof(Version) ||
            type == typeof(IPAddress) ||
            (type.IsNested && type.DeclaringType == typeof(IPAddress)) ||
            type == typeof(IPNetwork) ||
            type == typeof(IPEndPoint) ||
            type == typeof(DBNull) ||
            type == typeof(XmlQualifiedName) ||
            type == typeof(XmlExpandedName) ||
            type == typeof(XmlHexBinary) ||
            type == typeof(byte[]) ||
            type == typeof(char[]) ||
            type == typeof(ArraySegment<byte>) ||
            type == typeof(Memory<byte>) ||
            type == typeof(ReadOnlyMemory<byte>) ||
            type == typeof(Memory<char>) ||
            type == typeof(ReadOnlyMemory<char>) ||
            type == typeof(System.Runtime.Serialization.ExtensionDataObject))
        {
            return true;
        }

        if (typeof(MemberInfo).IsAssignableFrom(type) ||
            typeof(Assembly).IsAssignableFrom(type) ||
            typeof(Module).IsAssignableFrom(type) ||
            typeof(ParameterInfo).IsAssignableFrom(type) ||
            typeof(CultureInfo).IsAssignableFrom(type) ||
            typeof(RegionInfo).IsAssignableFrom(type) ||
            typeof(Encoding).IsAssignableFrom(type) ||
            typeof(TimeZoneInfo).IsAssignableFrom(type) ||
            typeof(Nodes.XmlNode).IsAssignableFrom(type) ||
            typeof(Nodes.XmlAttributeNode).IsAssignableFrom(type) ||
            typeof(System.Xml.Linq.XObject).IsAssignableFrom(type) ||
            typeof(System.Xml.XmlNode).IsAssignableFrom(type) ||
            typeof(Stream).IsAssignableFrom(type))
        {
            return true;
        }

        if (type.IsArray && type.GetElementType() is { } elem && elem.IsSealed && IsKnownAcyclicLeaf(elem))
            return true;

        return false;
    }

    private static bool IsExactBclDictionaryType(Type type)
    {
        if (type == typeof(Hashtable))
            return true;
        if (!type.IsGenericType)
            return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(Dictionary<,>) ||
               def == typeof(SortedDictionary<,>) ||
               def == typeof(SortedList<,>) ||
               def == typeof(ConcurrentDictionary<,>) ||
               def == typeof(ImmutableDictionary<,>) ||
               def == typeof(ImmutableSortedDictionary<,>) ||
               def == typeof(System.Collections.ObjectModel.ReadOnlyDictionary<,>);
    }

    private static bool IsExactBclCollectionType(Type type)
    {
        if (type == typeof(ArrayList))
            return true;
        if (!type.IsGenericType)
            return false;
        Type def = type.GetGenericTypeDefinition();
        return def == typeof(List<>) ||
               def == typeof(HashSet<>) ||
               def == typeof(SortedSet<>) ||
               def == typeof(Queue<>) ||
               def == typeof(Stack<>) ||
               def == typeof(LinkedList<>) ||
               def == typeof(ConcurrentQueue<>) ||
               def == typeof(ConcurrentStack<>) ||
               def == typeof(ConcurrentBag<>) ||
               def == typeof(System.Collections.ObjectModel.Collection<>) ||
               def == typeof(System.Collections.ObjectModel.ReadOnlyCollection<>) ||
               def == typeof(System.Collections.ObjectModel.ObservableCollection<>) ||
               def == typeof(ImmutableArray<>) ||
               def == typeof(ImmutableList<>) ||
               def == typeof(ImmutableHashSet<>) ||
               def == typeof(ImmutableSortedSet<>) ||
               def == typeof(ImmutableQueue<>) ||
               def == typeof(ImmutableStack<>);
    }
}
