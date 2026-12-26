using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;
using CoreXml.Internal.Platform;
using CoreXml.Internal.Reader;
using CoreXml.Internal.Writer;

namespace CoreXml;

internal sealed class CollectionShape
{
    private const string XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly byte[] s_nilValueCloseBytes =
        "\"><Value xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></Entry>"u8.ToArray();
    private static readonly MethodInfo s_buildArrayShape = typeof(CollectionShape).GetMethod(nameof(BuildArrayShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildImmutableArrayShape = typeof(CollectionShape).GetMethod(nameof(BuildImmutableArrayShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildListShape = typeof(CollectionShape).GetMethod(nameof(BuildListShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildObjectModelCollectionShape = typeof(CollectionShape).GetMethod(nameof(BuildObjectModelCollectionShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildReadOnlyCollectionShape = typeof(CollectionShape).GetMethod(nameof(BuildReadOnlyCollectionShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildFrozenSetShape = typeof(CollectionShape).GetMethod(nameof(BuildFrozenSetShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildHashSetShape = typeof(CollectionShape).GetMethod(nameof(BuildHashSetShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildSortedSetShape = typeof(CollectionShape).GetMethod(nameof(BuildSortedSetShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildQueueShape = typeof(CollectionShape).GetMethod(nameof(BuildQueueShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildStackShape = typeof(CollectionShape).GetMethod(nameof(BuildStackShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildConcurrentQueueShape = typeof(CollectionShape).GetMethod(nameof(BuildConcurrentQueueShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildConcurrentStackShape = typeof(CollectionShape).GetMethod(nameof(BuildConcurrentStackShape), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_buildLinkedListShape = typeof(CollectionShape).GetMethod(nameof(BuildLinkedListShape), BindingFlags.NonPublic | BindingFlags.Static)!;

    internal delegate bool RawStringDictionaryWriter(CoreUtf8XmlWriter writer, object value, out bool wroteChild);
    internal delegate bool TypedStringDictionaryEntryReader(
        CoreXmlReader reader, object target, string key, XmlSerializerOptions options);

    internal static CollectionShape None { get; } = new();
    internal Type? ItemType { get; private init; }
    internal Type? KeyType { get; private init; }
    internal bool IsDictionary { get; private init; }
    internal bool IsArray { get; private init; }
    internal bool IsConcurrentQueue { get; private init; }
    internal bool IsConcurrentStack { get; private init; }
    internal bool IsAsyncEnumerable { get; private init; }
    internal bool CanDeserializeAsync { get; private init; }
    internal Func<object>? Create { get; private init; }
    internal Action<object, object?>? Add { get; private init; }
    internal Func<object, object>? Complete { get; private init; }
    internal Func<object, IEnumerable<DictionaryEntry>>? DictionaryEntries { get; private init; }
    internal RawStringDictionaryWriter? TryWriteRawStringKeyedDictionary { get; private init; }
    internal Action<XmlByteReader, object>? ReadRawStringKeyedDictionaryEntries { get; private init; }
    internal TypedStringDictionaryEntryReader? TryReadTypedStringDictionaryEntry { get; private init; }

    [RequiresUnreferencedCode("Collection shape inspection reflects over collection constructors, methods, and interfaces.")]
    [RequiresDynamicCode("Collection shape inspection may construct generic collection types and invokers at runtime.")]
    internal static CollectionShape Inspect(Type type)
    {
        if (Scalar.IsSupported(type)) return None;
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IImmutableList<>))
            type = typeof(ImmutableList<>).MakeGenericType(type.GetGenericArguments());
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IImmutableQueue<>))
            type = typeof(ImmutableQueue<>).MakeGenericType(type.GetGenericArguments());
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IImmutableStack<>))
            type = typeof(ImmutableStack<>).MakeGenericType(type.GetGenericArguments());
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IImmutableSet<>))
            type = typeof(ImmutableHashSet<>).MakeGenericType(type.GetGenericArguments());
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IImmutableDictionary<,>))
            type = typeof(ImmutableDictionary<,>).MakeGenericType(type.GetGenericArguments());
        if (Nullable.GetUnderlyingType(type) is { IsGenericType: true } underlying &&
            underlying.GetGenericTypeDefinition() == typeof(ImmutableArray<>)) type = underlying;
        if (type.IsArray)
        {
            if (type.GetArrayRank() != 1 || !type.IsSZArray) throw new NotSupportedException("Only zero-based, one-dimensional arrays are supported.");
            var itemType = type.GetElementType()!;
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildArrayShape, itemType);

            var listType = typeof(List<>).MakeGenericType(itemType);
            var toArray = MethodInvoker.Create(listType.GetMethod(nameof(List<int>.ToArray))!);
            return new()
            {
                ItemType = itemType,
                IsArray = true,
                Create = Factory(listType),
                Complete = target => toArray.Invoke(target)!
            };
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ImmutableList<>) ||
            type.GetGenericTypeDefinition() == typeof(ImmutableHashSet<>) || type.GetGenericTypeDefinition() == typeof(ImmutableSortedSet<>) ||
            type.GetGenericTypeDefinition() == typeof(ImmutableQueue<>) || type.GetGenericTypeDefinition() == typeof(ImmutableStack<>) ||
            type.GetGenericTypeDefinition() == typeof(ImmutableArray<>)))
        {
            var definition = type.GetGenericTypeDefinition();
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported && definition == typeof(ImmutableArray<>))
                return InvokeGenericShapeBuilder(s_buildImmutableArrayShape, itemType);

            var factoryType = definition == typeof(ImmutableSortedSet<>) ? typeof(ImmutableSortedSet) :
                definition == typeof(ImmutableArray<>) ? typeof(ImmutableArray) :
                definition == typeof(ImmutableQueue<>) ? typeof(ImmutableQueue) :
                definition == typeof(ImmutableStack<>) ? typeof(ImmutableStack) :
                definition == typeof(ImmutableList<>) ? typeof(ImmutableList) : typeof(ImmutableHashSet);
            var factory = factoryType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.DeclaringType == factoryType && string.Equals(m.Name, nameof(ImmutableList.CreateRange), StringComparison.Ordinal) &&
                    m.IsGenericMethodDefinition && m.GetGenericArguments() is [var parameter] &&
                    m.GetParameters() is [var items] && items.ParameterType == typeof(IEnumerable<>).MakeGenericType(parameter) &&
                    m.ReturnType == definition.MakeGenericType(parameter));
            var invoker = MethodInvoker.Create(factory.MakeGenericMethod(itemType));
            return new()
            {
                ItemType = itemType,
                Create = Factory(typeof(List<>).MakeGenericType(itemType)),
                Complete = target => invoker.Invoke(null, target)!
            };
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ImmutableDictionary<,>) ||
            type.GetGenericTypeDefinition() == typeof(ImmutableSortedDictionary<,>)))
        {
            var definition = type.GetGenericTypeDefinition();
            bool sorted = definition == typeof(ImmutableSortedDictionary<,>);
            var factoryType = sorted ? typeof(ImmutableSortedDictionary) : typeof(ImmutableDictionary);
            var args = type.GetGenericArguments();
            if (!IsSupportedDictionaryKey(args[0])) throw new NotSupportedException("XML dictionary keys must be strings.");
            var factory = factoryType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.DeclaringType == factoryType && string.Equals(m.Name, nameof(ImmutableDictionary.CreateRange), StringComparison.Ordinal) &&
                    m.IsGenericMethodDefinition && m.GetGenericArguments() is [var key, var value] &&
                    m.GetParameters() is [var items] && items.ParameterType == typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(key, value)) &&
                    m.ReturnType == definition.MakeGenericType(key, value));
            var invoker = MethodInvoker.Create(factory.MakeGenericMethod(args));
            Type builderType = (sorted ? typeof(SortedDictionary<,>) : typeof(Dictionary<,>)).MakeGenericType(args);
            TryBindFastStringDictionaryHelpers(args[0], args[1], builderType,
                out RawStringDictionaryWriter? rawWriter,
                out Action<XmlByteReader, object>? rawReader,
                out TypedStringDictionaryEntryReader? typedEntryReader);
            return new()
            {
                KeyType = args[0],
                ItemType = args[1],
                IsDictionary = true,
                Create = Factory(builderType),
                Complete = target => invoker.Invoke(null, target)!,
                DictionaryEntries = CreateDictionaryEnumerator(args[0], args[1]),
                TryWriteRawStringKeyedDictionary = rawWriter,
                ReadRawStringKeyedDictionaryEntries = rawReader,
                TryReadTypedStringDictionaryEntry = typedEntryReader,
            };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(FrozenSet<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildFrozenSetShape, itemType);

            var factory = typeof(FrozenSet).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.DeclaringType == typeof(FrozenSet) &&
                    string.Equals(m.Name, nameof(FrozenSet.ToFrozenSet), StringComparison.Ordinal) &&
                    m.IsGenericMethodDefinition && m.GetGenericArguments() is [var parameter] &&
                    m.GetParameters() is [var items, var comparer] &&
                    items.ParameterType == typeof(IEnumerable<>).MakeGenericType(parameter) &&
                    comparer.ParameterType == typeof(IEqualityComparer<>).MakeGenericType(parameter) &&
                    m.ReturnType == typeof(FrozenSet<>).MakeGenericType(parameter));
            var invoker = MethodInvoker.Create(factory.MakeGenericMethod(itemType));
            object emptyInstance = type.GetProperty(nameof(FrozenSet<int>.Empty), BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            return new()
            {
                ItemType = itemType,
                Create = Factory(typeof(List<>).MakeGenericType(itemType)),
                Complete = target => ((ICollection)target).Count == 0 ? emptyInstance : invoker.Invoke(null, target, null)!
            };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(FrozenDictionary<,>))
        {
            var args = type.GetGenericArguments();
            if (!IsSupportedDictionaryKey(args[0])) throw new NotSupportedException("XML dictionary keys must be strings.");
            Type builderType = typeof(Dictionary<,>).MakeGenericType(args);
            Func<object> dictFactory;
            Func<object, object> complete;
            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                dictFactory = CreateFastDictionaryFactory(args[0], args[1]);
                complete = CreateFastFrozenDictionaryCompleter(args[0], args[1]);
            }
            else
            {
                var factory = typeof(FrozenDictionary).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Single(m => m.DeclaringType == typeof(FrozenDictionary) &&
                        string.Equals(m.Name, nameof(FrozenDictionary.ToFrozenDictionary), StringComparison.Ordinal) &&
                        m.IsGenericMethodDefinition && m.GetGenericArguments() is [var key, var value] &&
                        m.GetParameters() is [var items, var comparer] &&
                        items.ParameterType == typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(key, value)) &&
                        comparer.ParameterType == typeof(IEqualityComparer<>).MakeGenericType(key) &&
                        m.ReturnType == typeof(FrozenDictionary<,>).MakeGenericType(key, value));
                var invoker = MethodInvoker.Create(factory.MakeGenericMethod(args));
                object emptyInstance = type.GetProperty(nameof(FrozenDictionary<string, int>.Empty), BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
                dictFactory = Factory(builderType);
                complete = target => ((ICollection)target).Count == 0 ? emptyInstance : invoker.Invoke(null, target, null)!;
            }
            TryBindFastStringDictionaryHelpers(args[0], args[1], builderType,
                out RawStringDictionaryWriter? rawWriter,
                out Action<XmlByteReader, object>? rawReader,
                out TypedStringDictionaryEntryReader? typedEntryReader);
            return new()
            {
                KeyType = args[0],
                ItemType = args[1],
                IsDictionary = true,
                Create = dictFactory,
                Complete = complete,
                DictionaryEntries = CreateDictionaryEnumerator(args[0], args[1]),
                TryWriteRawStringKeyedDictionary = rawWriter,
                ReadRawStringKeyedDictionaryEntries = rawReader,
                TryReadTypedStringDictionaryEntry = typedEntryReader,
            };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Collections.ObjectModel.ReadOnlyCollection<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildReadOnlyCollectionShape, itemType);

            var listType = typeof(List<>).MakeGenericType(itemType);
            var ctor = type.GetConstructor([typeof(IList<>).MakeGenericType(itemType)])!;
            var ctorInvoker = ConstructorInvoker.Create(ctor);
            object emptyInstance = type.GetProperty(nameof(System.Collections.ObjectModel.ReadOnlyCollection<int>.Empty), BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            return new()
            {
                ItemType = itemType,
                Create = Factory(listType),
                Complete = target => ((ICollection)target).Count == 0 ? emptyInstance : ctorInvoker.Invoke(target)!
            };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LinkedList<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildLinkedListShape, itemType);
            var add = MethodInvoker.Create(type.GetMethod(nameof(LinkedList<int>.AddLast), [itemType])!);
            return new() { ItemType = itemType, Create = Factory(type), Add = (target, item) => add.Invoke(target, item) };
        }
        var interfaces = type.GetInterfaces().Prepend(type).ToArray();
        var dictionary = interfaces.FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        if (dictionary is null && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
            dictionary = type;
        if (dictionary is not null)
        {
            var args = dictionary.GetGenericArguments();
            if (!IsSupportedDictionaryKey(args[0])) throw new NotSupportedException("XML dictionary keys must be strings.");
            var concrete = type.IsInterface ? typeof(Dictionary<,>).MakeGenericType(args) : type;
            if (!type.IsAssignableFrom(concrete) || !typeof(IDictionary).IsAssignableFrom(concrete))
                throw new NotSupportedException("Dictionary must implement non-generic IDictionary.");
            Func<object> dictFactory = RuntimeFeature.IsDynamicCodeSupported &&
                                       concrete.IsGenericType &&
                                       concrete.GetGenericTypeDefinition() == typeof(Dictionary<,>)
                ? CreateFastDictionaryFactory(args[0], args[1])
                : Factory(concrete);
            TryBindFastStringDictionaryHelpers(args[0], args[1], concrete,
                out RawStringDictionaryWriter? rawWriter,
                out Action<XmlByteReader, object>? rawReader,
                out TypedStringDictionaryEntryReader? typedEntryReader);
            return new()
            {
                KeyType = args[0],
                ItemType = args[1],
                IsDictionary = true,
                Create = dictFactory,
                DictionaryEntries = CreateDictionaryEnumerator(args[0], args[1]),
                TryWriteRawStringKeyedDictionary = rawWriter,
                ReadRawStringKeyedDictionaryEntries = rawReader,
                TryReadTypedStringDictionaryEntry = typedEntryReader,
            };
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(HashSet<>) || type.GetGenericTypeDefinition() == typeof(SortedSet<>)))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                return InvokeGenericShapeBuilder(
                    type.GetGenericTypeDefinition() == typeof(HashSet<>) ? s_buildHashSetShape : s_buildSortedSetShape,
                    itemType);
            }
            return SetShape(type, itemType);
        }
        if (type.IsInterface && type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ISet<>) || type.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildHashSetShape, itemType);
            return SetShape(typeof(HashSet<>).MakeGenericType(type.GetGenericArguments()), itemType);
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Queue<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildQueueShape, itemType);
            var enqueue = MethodInvoker.Create(type.GetMethod(nameof(Queue<int>.Enqueue), [itemType])!);
            return new() { ItemType = itemType, Create = Factory(type), Add = (target, item) => enqueue.Invoke(target, item) };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Stack<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildStackShape, itemType);
            var push = MethodInvoker.Create(type.GetMethod(nameof(Stack<int>.Push), [itemType])!);
            return new() { ItemType = itemType, Create = Factory(type), Add = (target, item) => push.Invoke(target, item) };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConcurrentQueue<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildConcurrentQueueShape, itemType);
            var enqueue = MethodInvoker.Create(type.GetMethod(nameof(ConcurrentQueue<int>.Enqueue), [itemType])!);
            return new() { ItemType = itemType, IsConcurrentQueue = true, Create = Factory(type), Add = (target, item) => enqueue.Invoke(target, item) };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConcurrentStack<>))
        {
            var itemType = type.GetGenericArguments()[0];
            if (RuntimeFeature.IsDynamicCodeSupported)
                return InvokeGenericShapeBuilder(s_buildConcurrentStackShape, itemType);
            var push = MethodInvoker.Create(type.GetMethod(nameof(ConcurrentStack<int>.Push), [itemType])!);
            return new() { ItemType = itemType, IsConcurrentStack = true, Create = Factory(type), Add = (target, item) => push.Invoke(target, item) };
        }
        var enumerable = interfaces.FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable is not null)
        {
            var itemType = enumerable.GetGenericArguments()[0];
            var concrete = type.IsInterface ? typeof(List<>).MakeGenericType(itemType) : type;
            if (!type.IsAssignableFrom(concrete) || !typeof(IList).IsAssignableFrom(concrete))
                throw new NotSupportedException("Collection must be a List-compatible IList or an array.");
            if (RuntimeFeature.IsDynamicCodeSupported &&
                concrete.IsGenericType &&
                concrete.GetGenericTypeDefinition() == typeof(List<>))
            {
                return InvokeGenericShapeBuilder(s_buildListShape, itemType);
            }
            if (RuntimeFeature.IsDynamicCodeSupported &&
                concrete.IsGenericType &&
                concrete.GetGenericTypeDefinition() == typeof(System.Collections.ObjectModel.Collection<>))
            {
                return InvokeGenericShapeBuilder(s_buildObjectModelCollectionShape, itemType);
            }
            return new() { ItemType = itemType, Create = Factory(concrete) };
        }
        if (typeof(IEnumerable).IsAssignableFrom(type))
            throw new NotSupportedException("Non-generic enumerables are not supported.");
        var asyncEnumerable = interfaces.FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>));
        if (asyncEnumerable is not null)
        {
            var itemType = asyncEnumerable.GetGenericArguments()[0];
            bool canDeserializeAsync = type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>);
            return new() { ItemType = itemType, IsAsyncEnumerable = true, CanDeserializeAsync = canDeserializeAsync };
        }
        return None;
    }

    [RequiresDynamicCode("Instantiates closed generic collection shape helper.")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "Target Build*Shape generic methods have no DynamicallyAccessedMembers constraints.")]
    private static CollectionShape InvokeGenericShapeBuilder(MethodInfo genericBuilder, Type itemType) =>
        (CollectionShape)genericBuilder.MakeGenericMethod(itemType).Invoke(null, null)!;

    private static CollectionShape BuildArrayShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        IsArray = true,
        Create = static () => new List<TItem>(),
        Add = static (builder, item) => ((List<TItem>)builder).Add((TItem)item!),
        Complete = static builder => ((List<TItem>)builder).ToArray(),
    };

    private static CollectionShape BuildImmutableArrayShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new List<TItem>(),
        Add = static (builder, item) => ((List<TItem>)builder).Add((TItem)item!),
        Complete = static builder => ImmutableArray.Create(CollectionsMarshal.AsSpan((List<TItem>)builder)),
    };

    private static CollectionShape BuildListShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new List<TItem>(),
        Add = static (builder, item) => ((List<TItem>)builder).Add((TItem)item!),
    };

    private static CollectionShape BuildObjectModelCollectionShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new System.Collections.ObjectModel.Collection<TItem>(),
        Add = static (builder, item) => ((System.Collections.ObjectModel.Collection<TItem>)builder).Add((TItem)item!),
    };

    private static CollectionShape BuildReadOnlyCollectionShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new List<TItem>(),
        Add = static (builder, item) => ((List<TItem>)builder).Add((TItem)item!),
        Complete = static builder =>
        {
            var list = (List<TItem>)builder;
            return list.Count == 0
                ? System.Collections.ObjectModel.ReadOnlyCollection<TItem>.Empty
                : new System.Collections.ObjectModel.ReadOnlyCollection<TItem>(list);
        },
    };

    private static CollectionShape BuildFrozenSetShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new List<TItem>(),
        Add = static (builder, item) => ((List<TItem>)builder).Add((TItem)item!),
        Complete = static builder =>
        {
            var list = (List<TItem>)builder;
            return list.Count == 0 ? FrozenSet<TItem>.Empty : FrozenSet.ToFrozenSet(list);
        },
    };

    private static CollectionShape BuildHashSetShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new HashSet<TItem>(),
        Add = static (builder, item) => ((HashSet<TItem>)builder).Add((TItem)item!),
    };

    private static CollectionShape BuildSortedSetShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new SortedSet<TItem>(),
        Add = static (builder, item) => ((SortedSet<TItem>)builder).Add((TItem)item!),
    };

    private static CollectionShape BuildQueueShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new Queue<TItem>(),
        Add = static (builder, item) => ((Queue<TItem>)builder).Enqueue((TItem)item!),
    };

    private static CollectionShape BuildStackShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new Stack<TItem>(),
        Add = static (builder, item) => ((Stack<TItem>)builder).Push((TItem)item!),
    };

    private static CollectionShape BuildConcurrentQueueShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        IsConcurrentQueue = true,
        Create = static () => new ConcurrentQueue<TItem>(),
        Add = static (builder, item) => ((ConcurrentQueue<TItem>)builder).Enqueue((TItem)item!),
    };

    private static CollectionShape BuildConcurrentStackShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        IsConcurrentStack = true,
        Create = static () => new ConcurrentStack<TItem>(),
        Add = static (builder, item) => ((ConcurrentStack<TItem>)builder).Push((TItem)item!),
    };

    private static CollectionShape BuildLinkedListShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        Create = static () => new LinkedList<TItem>(),
        Add = static (builder, item) => ((LinkedList<TItem>)builder).AddLast((TItem)item!),
    };

    [RequiresDynamicCode("Binds closed Dictionary<TKey, TValue> factory.")]
    private static Func<object> CreateFastDictionaryFactory(Type keyType, Type valueType) =>
        typeof(CollectionShape)
            .GetMethod(nameof(CreateDictionaryInstance), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(keyType, valueType)
            .CreateDelegate<Func<object>>();

    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "Bound directly as Func<object> factory delegate.")]
    private static object CreateDictionaryInstance<TKey, TValue>() where TKey : notnull =>
        new Dictionary<TKey, TValue>();

    [RequiresDynamicCode("Binds closed FrozenDictionary<TKey, TValue> completer.")]
    private static Func<object, object> CreateFastFrozenDictionaryCompleter(Type keyType, Type valueType) =>
        typeof(CollectionShape)
            .GetMethod(nameof(CompleteFrozenDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(keyType, valueType)
            .CreateDelegate<Func<object, object>>();

    [SuppressMessage("Performance", "CA1859:Use concrete types when possible for improved performance", Justification = "Bound directly as Func<object, object> completion delegate.")]
    private static object CompleteFrozenDictionary<TKey, TValue>(object builder) where TKey : notnull
    {
        var dict = (Dictionary<TKey, TValue>)builder;
        return dict.Count == 0 ? FrozenDictionary<TKey, TValue>.Empty : FrozenDictionary.ToFrozenDictionary(dict);
    }

    [RequiresDynamicCode("Binds closed string-keyed scalar dictionary read/write helpers.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "TValue is verified as a value type before closing struct-constrained generic dictionary helpers, and guarded by RuntimeFeature.IsDynamicCodeSupported.")]
    private static void TryBindFastStringDictionaryHelpers(
        Type keyType,
        Type valueType,
        Type builderConcreteType,
        out RawStringDictionaryWriter? rawWriter,
        out Action<XmlByteReader, object>? rawReader,
        out TypedStringDictionaryEntryReader? typedEntryReader)
    {
        rawWriter = null;
        rawReader = null;
        typedEntryReader = null;

        if (!RuntimeFeature.IsDynamicCodeSupported || keyType != typeof(string))
            return;

        bool isExactStringDictBuilder = builderConcreteType.IsGenericType &&
                                        builderConcreteType.GetGenericTypeDefinition() == typeof(Dictionary<,>);

        if (valueType == typeof(string))
        {
            rawWriter = WriteRawStringStringDictionary;
            if (isExactStringDictBuilder)
            {
                rawReader = ReadRawStringStringDictionary;
                typedEntryReader = TryReadTypedStringStringEntry;
            }
            return;
        }

        if (valueType == typeof(byte[]))
        {
            rawWriter = WriteRawStringByteArrayDictionary;
            if (isExactStringDictBuilder)
            {
                rawReader = ReadRawStringByteArrayDictionary;
                typedEntryReader = TryReadTypedStringByteArrayEntry;
            }
            return;
        }

        if (!valueType.IsValueType)
            return;

        Type? nullableUnderlying = Nullable.GetUnderlyingType(valueType);
        Type actualType = nullableUnderlying ?? valueType;
        if (!TypedScalarSlot.IsSupportedFastScalarValueType(actualType))
            return;

        if (nullableUnderlying is not null)
        {
            rawWriter = typeof(CollectionShape)
                .GetMethod(nameof(WriteRawStringNullableStructDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(actualType)
                .CreateDelegate<RawStringDictionaryWriter>();
            if (isExactStringDictBuilder)
            {
                rawReader = typeof(CollectionShape)
                    .GetMethod(nameof(ReadRawStringNullableStructDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(actualType)
                    .CreateDelegate<Action<XmlByteReader, object>>();
                typedEntryReader = typeof(CollectionShape)
                    .GetMethod(nameof(TryReadTypedStringNullableStructEntry), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(actualType)
                    .CreateDelegate<TypedStringDictionaryEntryReader>();
            }
        }
        else
        {
            rawWriter = typeof(CollectionShape)
                .GetMethod(nameof(WriteRawStringStructDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(actualType)
                .CreateDelegate<RawStringDictionaryWriter>();
            if (isExactStringDictBuilder)
            {
                rawReader = typeof(CollectionShape)
                    .GetMethod(nameof(ReadRawStringStructDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(actualType)
                    .CreateDelegate<Action<XmlByteReader, object>>();
                typedEntryReader = typeof(CollectionShape)
                    .GetMethod(nameof(TryReadTypedStringStructEntry), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(actualType)
                    .CreateDelegate<TypedStringDictionaryEntryReader>();
            }
        }
    }

    private static void WriteRawKeyPrefix(ref FastUtf8Buffer sb, string key)
    {
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
        ArgumentNullException.ThrowIfNull(key);
#pragma warning restore MA0015
        sb.Write("<Entry key=\""u8);
        if (key.Length != 0)
            FastXmlEscape.WriteValidatedAttribute(ref sb, key);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsKnownGenuineBclGenericDictionary(Type runtimeType)
    {
        if (runtimeType.IsGenericType)
        {
            Type def = runtimeType.GetGenericTypeDefinition();
            if (def == typeof(Dictionary<,>) ||
                def == typeof(SortedDictionary<,>) ||
                def == typeof(SortedList<,>) ||
                def == typeof(ConcurrentDictionary<,>) ||
                def == typeof(ImmutableDictionary<,>) ||
                def == typeof(ImmutableSortedDictionary<,>))
            {
                return true;
            }
        }
        return IsGenuineBclFrozenDictionary(runtimeType);
    }

    private static bool IsGenuineBclFrozenDictionary(Type runtimeType)
    {
        if (runtimeType.Assembly != typeof(FrozenDictionary<,>).Assembly)
            return false;
        for (Type? cur = runtimeType; cur is not null && cur != typeof(object); cur = cur.BaseType)
        {
            if (cur.IsGenericType && cur.GetGenericTypeDefinition() == typeof(FrozenDictionary<,>))
                return true;
        }
        return false;
    }

    private static bool WriteRawStringStringDictionary(CoreUtf8XmlWriter writer, object value, out bool wroteChild)
    {
        wroteChild = false;
        if (!IsKnownGenuineBclGenericDictionary(value.GetType()))
            return false;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init);
        try
        {
            if (value is Dictionary<string, string?> exact)
            {
                if (exact.Count == 0) return true;
                foreach (KeyValuePair<string, string?> kvp in exact)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    WriteRawStringValueClose(ref sb, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else if (value is FrozenDictionary<string, string?> frozen)
            {
                if (frozen.Count == 0) return true;
                foreach (KeyValuePair<string, string?> kvp in frozen)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    WriteRawStringValueClose(ref sb, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, string?> kvp in (IEnumerable<KeyValuePair<string, string?>>)value)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    WriteRawStringValueClose(ref sb, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            if (sb.Length > 0)
                writer.CommitRawValidatedChildContent(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static void WriteRawStringValueClose(ref FastUtf8Buffer sb, string? val)
    {
        if (val is null)
        {
            sb.WriteBytes(s_nilValueCloseBytes);
            return;
        }
        if (val.Length == 0)
        {
            sb.Write("\"><Value /></Entry>"u8);
            return;
        }
        sb.Write("\"><Value>"u8);
        FastXmlEscape.WriteValidatedText(ref sb, val);
        sb.Write("</Value></Entry>"u8);
    }

    private static bool WriteRawStringByteArrayDictionary(CoreUtf8XmlWriter writer, object value, out bool wroteChild)
    {
        wroteChild = false;
        if (!IsKnownGenuineBclGenericDictionary(value.GetType()))
            return false;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init);
        try
        {
            if (value is Dictionary<string, byte[]?> exact)
            {
                if (exact.Count == 0) return true;
                foreach (KeyValuePair<string, byte[]?> kvp in exact)
                {
                    WriteRawByteArrayEntry(ref sb, kvp.Key, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else if (value is FrozenDictionary<string, byte[]?> frozen)
            {
                if (frozen.Count == 0) return true;
                foreach (KeyValuePair<string, byte[]?> kvp in frozen)
                {
                    WriteRawByteArrayEntry(ref sb, kvp.Key, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, byte[]?> kvp in (IEnumerable<KeyValuePair<string, byte[]?>>)value)
                {
                    WriteRawByteArrayEntry(ref sb, kvp.Key, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            if (sb.Length > 0)
                writer.CommitRawValidatedChildContent(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteRawByteArrayEntry(ref FastUtf8Buffer sb, string key, byte[]? val)
    {
        WriteRawKeyPrefix(ref sb, key);
        if (val is null)
            sb.WriteBytes(s_nilValueCloseBytes);
        else if (val.Length == 0)
            sb.Write("\"><Value /></Entry>"u8);
        else
        {
            sb.Write("\"><Value>"u8);
            sb.WriteBase64(val);
            sb.Write("</Value></Entry>"u8);
        }
    }

    private static bool WriteRawStringStructDictionary<TValue>(CoreUtf8XmlWriter writer, object value, out bool wroteChild)
        where TValue : struct
    {
        wroteChild = false;
        if (!IsKnownGenuineBclGenericDictionary(value.GetType()))
            return false;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init);
        try
        {
            if (value is Dictionary<string, TValue> exact)
            {
                if (exact.Count == 0) return true;
                foreach (KeyValuePair<string, TValue> kvp in exact)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    WriteRawStructValueClose(ref sb, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else if (value is FrozenDictionary<string, TValue> frozen)
            {
                if (frozen.Count == 0) return true;
                foreach (KeyValuePair<string, TValue> kvp in frozen)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    WriteRawStructValueClose(ref sb, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, TValue> kvp in (IEnumerable<KeyValuePair<string, TValue>>)value)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    WriteRawStructValueClose(ref sb, kvp.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            if (sb.Length > 0)
                writer.CommitRawValidatedChildContent(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    private static bool WriteRawStringNullableStructDictionary<TValue>(CoreUtf8XmlWriter writer, object value, out bool wroteChild)
        where TValue : struct
    {
        wroteChild = false;
        if (!IsKnownGenuineBclGenericDictionary(value.GetType()))
            return false;
        StackBuffer512<byte> initStorage = default;
        Span<byte> init = initStorage.AsSpan();
        var sb = new FastUtf8Buffer(init);
        try
        {
            if (value is Dictionary<string, TValue?> exact)
            {
                if (exact.Count == 0) return true;
                foreach (KeyValuePair<string, TValue?> kvp in exact)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    if (!kvp.Value.HasValue)
                        sb.WriteBytes(s_nilValueCloseBytes);
                    else
                        WriteRawStructValueClose(ref sb, kvp.Value.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else if (value is FrozenDictionary<string, TValue?> frozen)
            {
                if (frozen.Count == 0) return true;
                foreach (KeyValuePair<string, TValue?> kvp in frozen)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    if (!kvp.Value.HasValue)
                        sb.WriteBytes(s_nilValueCloseBytes);
                    else
                        WriteRawStructValueClose(ref sb, kvp.Value.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            else
            {
                foreach (KeyValuePair<string, TValue?> kvp in (IEnumerable<KeyValuePair<string, TValue?>>)value)
                {
                    WriteRawKeyPrefix(ref sb, kvp.Key);
                    if (!kvp.Value.HasValue)
                        sb.WriteBytes(s_nilValueCloseBytes);
                    else
                        WriteRawStructValueClose(ref sb, kvp.Value.Value);
                    wroteChild = true;
                    if (sb.Length >= 16384)
                    {
                        writer.CommitRawValidatedChildContent(sb.WrittenSpan);
                        sb.Length = 0;
                    }
                }
            }
            if (sb.Length > 0)
                writer.CommitRawValidatedChildContent(sb.WrittenSpan);
            return true;
        }
        finally
        {
            sb.Dispose();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteRawStructValueClose<TValue>(ref FastUtf8Buffer sb, TValue val) where TValue : struct
    {
        if (typeof(TValue) != typeof(XmlHexBinary) && !typeof(TValue).IsEnum)
        {
            sb.Write("\"><Value>"u8);
            TypedScalarSlot.WriteScalarUtf8ToBuffer(ref sb, val);
            sb.Write("</Value></Entry>"u8);
            return;
        }
        int before = sb.Length;
        sb.Write("\"><Value>"u8);
        int bodyPos = sb.Length;
        TypedScalarSlot.WriteScalarUtf8ToBuffer(ref sb, val);
        if (sb.Length > bodyPos)
        {
            sb.Write("</Value></Entry>"u8);
        }
        else
        {
            sb.Length = before;
            sb.Write("\"><Value /></Entry>"u8);
        }
    }

    private static void ReadRawStringStringDictionary(XmlByteReader byteReader, object target)
    {
        var dict = (Dictionary<string, string?>)target;
        while (byteReader.TryPeekRawDictionaryEntryUtf8(out string? key, out ReadOnlySpan<byte> rawVal, out bool isSelfClosing, out int nextPos))
        {
            if (dict.ContainsKey(key!))
                break;
            string parsed;
            if (isSelfClosing || rawVal.IsEmpty)
            {
                parsed = string.Empty;
            }
            else if (!Utf8XmlPrimitives.TryDecodeElementTextUtf8(rawVal, out string decoded))
            {
                break;
            }
            else
            {
                parsed = decoded;
            }
            dict.Add(key!, parsed);
            byteReader.CommitRawPosition(nextPos);
        }
    }

    private static void ReadRawStringByteArrayDictionary(XmlByteReader byteReader, object target)
    {
        var dict = (Dictionary<string, byte[]?>)target;
        while (byteReader.TryPeekRawDictionaryEntryUtf8(out string? key, out ReadOnlySpan<byte> rawVal, out bool isSelfClosing, out int nextPos))
        {
            if (dict.ContainsKey(key!))
                break;
            byte[] parsed;
            if (isSelfClosing || rawVal.IsEmpty)
            {
                parsed = [];
            }
            else if (!FastXmlReader.TryDecodeCompactBase64Utf8(Utf8XmlPrimitives.TrimXmlSpace(rawVal), out byte[] decoded))
            {
                break;
            }
            else
            {
                parsed = decoded;
            }
            dict.Add(key!, parsed);
            byteReader.CommitRawPosition(nextPos);
        }
    }

    private static void ReadRawStringStructDictionary<TValue>(XmlByteReader byteReader, object target)
        where TValue : struct
    {
        var dict = (Dictionary<string, TValue>)target;
        while (byteReader.TryPeekRawDictionaryEntryUtf8(out string? key, out ReadOnlySpan<byte> rawVal, out bool isSelfClosing, out int nextPos))
        {
            if (dict.ContainsKey(key!))
                break;
            if (!TryParseRawStructDictionaryValue(rawVal, isSelfClosing, out TValue val))
                break;
            dict.Add(key!, val);
            byteReader.CommitRawPosition(nextPos);
        }
    }

    private static void ReadRawStringNullableStructDictionary<TValue>(XmlByteReader byteReader, object target)
        where TValue : struct
    {
        var dict = (Dictionary<string, TValue?>)target;
        while (byteReader.TryPeekRawDictionaryEntryUtf8(out string? key, out ReadOnlySpan<byte> rawVal, out bool isSelfClosing, out int nextPos))
        {
            if (dict.ContainsKey(key!))
                break;
            if (!TryParseRawStructDictionaryValue(rawVal, isSelfClosing, out TValue val))
                break;
            dict.Add(key!, val);
            byteReader.CommitRawPosition(nextPos);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseRawStructDictionaryValue<TValue>(ReadOnlySpan<byte> rawVal, bool isSelfClosing, out TValue val)
        where TValue : struct
    {
        val = default;
        if (typeof(TValue) == typeof(XmlHexBinary))
        {
            ReadOnlySpan<byte> trimmedHex = Utf8XmlPrimitives.TrimXmlSpace(rawVal);
            if (isSelfClosing || trimmedHex.IsEmpty)
            {
                val = (TValue)(object)new XmlHexBinary(Array.Empty<byte>());
                return true;
            }
            if (!Ascii.IsValid(trimmedHex) || trimmedHex.ContainsAny((byte)'&', (byte)']'))
                return false;
            return TypedScalarSlot.TryParseScalarUtf8(trimmedHex, out val);
        }

        if (isSelfClosing || rawVal.IsEmpty || !Ascii.IsValid(rawVal) || !Utf8XmlPrimitives.HasNoForbiddenXmlBytes(rawVal) || rawVal.ContainsAny((byte)'&', (byte)']'))
            return false;

        if (typeof(TValue).IsEnum)
            return TypedScalarSlot.TryParseScalarUtf8(rawVal, out val);

        ReadOnlySpan<byte> trimmed = Utf8XmlPrimitives.TrimXmlSpace(rawVal);
        if (trimmed.IsEmpty)
            return false;
        return TypedScalarSlot.TryParseScalarUtf8(trimmed, out val);
    }

    private static bool TryReadTypedStringStringEntry(
        CoreXmlReader reader, object target, string key, XmlSerializerOptions options)
    {
        var dict = (Dictionary<string, string?>)target;
        if (dict.ContainsKey(key))
            ThrowDictionaryError(reader, "Duplicate dictionary key.");
        if (!AdvanceToEntryValueElement(reader))
            return false;

        if (reader.HasAttributes)
        {
            string? nil = reader.GetAttribute("nil", XsiNamespace);
            if (nil is not null && Scalar.ParseBoolean(nil))
            {
                XmlSerializer.ConsumeValidatedNilValueElement(reader, options);
                CompleteDictionaryEntry(reader);
                dict.Add(key, null);
                return true;
            }
            XmlSerializer.ValidateScalarElementAttributes(reader, options);
        }
        else if (reader is XmlByteReader byteReader && byteReader.TryReadSimpleStringElementUtf8(out string fastVal))
        {
            XmlSerializer.ThrowIfReaderFailed(reader);
            CompleteDictionaryEntry(reader);
            dict.Add(key, fastVal);
            return true;
        }

        string parsed = reader.ReadElementContentAsString();
        XmlSerializer.ThrowIfReaderFailed(reader);
        CompleteDictionaryEntry(reader);
        dict.Add(key, parsed);
        return true;
    }

    private static bool TryReadTypedStringByteArrayEntry(
        CoreXmlReader reader, object target, string key, XmlSerializerOptions options)
    {
        if (options.XopResolver is not null || reader.XopResolver is not null)
            return false;
        var dict = (Dictionary<string, byte[]?>)target;
        if (dict.ContainsKey(key))
            ThrowDictionaryError(reader, "Duplicate dictionary key.");
        if (!AdvanceToEntryValueElement(reader))
            return false;

        if (reader.HasAttributes)
        {
            string? nil = reader.GetAttribute("nil", XsiNamespace);
            if (nil is not null && Scalar.ParseBoolean(nil))
            {
                XmlSerializer.ConsumeValidatedNilValueElement(reader, options);
                CompleteDictionaryEntry(reader);
                dict.Add(key, null);
                return true;
            }
            XmlSerializer.ValidateScalarElementAttributes(reader, options);
        }
        string text = reader.ReadElementContentAsString();
        XmlSerializer.ThrowIfReaderFailed(reader);
        byte[] parsed = Scalar.Parse<byte[]>(text);
        CompleteDictionaryEntry(reader);
        dict.Add(key, parsed);
        return true;
    }

    private static bool TryReadTypedStringStructEntry<TValue>(
        CoreXmlReader reader, object target, string key, XmlSerializerOptions options)
        where TValue : struct
    {
        var dict = (Dictionary<string, TValue>)target;
        if (dict.ContainsKey(key))
            ThrowDictionaryError(reader, "Duplicate dictionary key.");
        if (!AdvanceToEntryValueElement(reader))
            return false;
        if (!TypedScalarSlot.TryReadUnboxedValue(reader, options, out TValue val))
            ThrowDictionaryError(reader, $"Null cannot represent '{typeof(TValue)}'.");
        CompleteDictionaryEntry(reader);
        dict.Add(key, val);
        return true;
    }

    private static bool TryReadTypedStringNullableStructEntry<TValue>(
        CoreXmlReader reader, object target, string key, XmlSerializerOptions options)
        where TValue : struct
    {
        var dict = (Dictionary<string, TValue?>)target;
        if (dict.ContainsKey(key))
            ThrowDictionaryError(reader, "Duplicate dictionary key.");
        if (!AdvanceToEntryValueElement(reader))
            return false;
        if (reader.HasAttributes)
        {
            string? nil = reader.GetAttribute("nil", XsiNamespace);
            if (nil is not null && Scalar.ParseBoolean(nil))
            {
                XmlSerializer.ConsumeValidatedNilValueElement(reader, options);
                CompleteDictionaryEntry(reader);
                dict.Add(key, null);
                return true;
            }
        }
        if (!TypedScalarSlot.TryReadUnboxedValue(reader, options, out TValue val))
        {
            XmlSerializer.ConsumeValidatedNilValueElement(reader, options);
            CompleteDictionaryEntry(reader);
            dict.Add(key, null);
            return true;
        }
        CompleteDictionaryEntry(reader);
        dict.Add(key, val);
        return true;
    }

    private static bool AdvanceToEntryValueElement(CoreXmlReader reader)
    {
        if (reader.IsEmptyElement)
            ThrowDictionaryError(reader, "A dictionary entry needs one Value element.");
        reader.ReadStartElement();
        XmlSerializer.ThrowIfReaderFailed(reader);
        CoreXmlNodeType valueNode = reader.MoveToContent();
        XmlSerializer.ThrowIfReaderFailed(reader);
        if (valueNode != CoreXmlNodeType.Element ||
            !string.Equals(reader.LocalName, "Value", StringComparison.Ordinal) ||
            reader.NamespaceURI.Length != 0)
        {
            ThrowDictionaryError(reader, "A dictionary entry needs one Value element.");
        }
        return true;
    }

    private static void CompleteDictionaryEntry(CoreXmlReader reader)
    {
        CoreXmlNodeType endNode = reader.MoveToContent();
        XmlSerializer.ThrowIfReaderFailed(reader);
        if (endNode != CoreXmlNodeType.EndElement)
            ThrowDictionaryError(reader, "A dictionary entry needs exactly one Value.");
        reader.ReadEndElement();
        XmlSerializer.ThrowIfReaderFailed(reader);
    }

    [DoesNotReturn]
    private static void ThrowDictionaryError(CoreXmlReader reader, string message)
    {
        bool hasLineInfo = reader.HasLineInfo();
        throw new XmlProcessingException(message, null, hasLineInfo ? reader.LineNumber : 0, hasLineInfo ? reader.LinePosition : 0);
    }

    private static readonly ConcurrentDictionary<Type, CollectionShape> s_asyncReadShapes = new();

    [RequiresUnreferencedCode("Async enumerable reflection deserialization constructs closed generic list builders.")]
    [RequiresDynamicCode("Async enumerable reflection deserialization constructs closed generic list builders.")]
    internal static CollectionShape ResolveAsyncEnumerableReadShape(Type itemType) =>
        s_asyncReadShapes.GetOrAdd(itemType, static t =>
        {
            var factory = typeof(CollectionShape).GetMethod(nameof(CreateAsyncEnumerableReadShape), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(t);
            return (CollectionShape)factory.Invoke(null, null)!;
        });

    internal static CollectionShape CreateAsyncEnumerableReadShape<TItem>() => new()
    {
        ItemType = typeof(TItem),
        IsAsyncEnumerable = true,
        CanDeserializeAsync = true,
        Create = static () => new List<TItem>(),
        Add = static (builder, item) => ((List<TItem>)builder).Add((TItem)item!),
        Complete = static builder => new MaterializedAsyncEnumerable<TItem>((List<TItem>)builder)
    };

    private sealed class MaterializedAsyncEnumerable<TItem>(List<TItem> items) : IAsyncEnumerable<TItem>
    {
        public IAsyncEnumerator<TItem> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            new Enumerator(items, cancellationToken);

        private sealed class Enumerator(List<TItem> items, CancellationToken cancellationToken) : IAsyncEnumerator<TItem>
        {
            private int _index = -1;

            public TItem Current => items[_index];

            public ValueTask<bool> MoveNextAsync()
            {
                if (cancellationToken.IsCancellationRequested)
                    return ValueTask.FromCanceled<bool>(cancellationToken);
                int next = _index + 1;
                if (next < items.Count)
                {
                    _index = next;
                    return new ValueTask<bool>(true);
                }
                return new ValueTask<bool>(false);
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    private static readonly ConcurrentDictionary<Type, Func<object, CancellationToken, IAsyncEnumerator<object?>>> s_asyncEnumeratorFactories = new();

    [RequiresUnreferencedCode("Async enumerable reflection adapter constructs closed generic enumerator wrappers.")]
    [RequiresDynamicCode("Async enumerable reflection adapter constructs closed generic enumerator wrappers.")]
    internal static IAsyncEnumerator<object?> CreateReflectionAsyncEnumerator(object source, Type itemType, CancellationToken cancellationToken)
    {
        var factory = s_asyncEnumeratorFactories.GetOrAdd(itemType, static t =>
        {
            var helper = typeof(CollectionShape).GetMethod(nameof(CreateBoxedAsyncEnumerator), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(t);
            return helper.CreateDelegate<Func<object, CancellationToken, IAsyncEnumerator<object?>>>();
        });
        return factory(source, cancellationToken);
    }

    internal static IAsyncEnumerator<object?> CreateBoxedAsyncEnumerator<TItem>(object source, CancellationToken cancellationToken) =>
        new BoxedAsyncEnumerator<TItem>(((IAsyncEnumerable<TItem>)source).GetAsyncEnumerator(cancellationToken));

    private sealed class BoxedAsyncEnumerator<TItem>(IAsyncEnumerator<TItem> inner) : IAsyncEnumerator<object?>
    {
        public object? Current => inner.Current;
        public ValueTask<bool> MoveNextAsync() => inner.MoveNextAsync();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [RequiresUnreferencedCode("Set collection inspection reflects over Add and parameterless constructor.")]
    private static CollectionShape SetShape(Type concrete, Type itemType)
    {
        var add = concrete.GetMethod(nameof(HashSet<int>.Add), new[] { itemType })!;
        var invoker = MethodInvoker.Create(add);
        return new() { ItemType = itemType, Create = Factory(concrete), Add = (target, item) => invoker.Invoke(target, item) };
    }

    [RequiresUnreferencedCode("Collection factory lookup reflects over public parameterless constructors.")]
    private static Func<object> Factory(Type type)
    {
        var constructor = type.GetConstructor(Type.EmptyTypes)
            ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
        var invoker = ConstructorInvoker.Create(constructor);
        return () => invoker.Invoke();
    }

    internal static bool IsSupportedDictionaryKey(Type keyType) =>
        keyType == typeof(string) ||
        keyType == typeof(System.Xml.XmlQualifiedName) ||
        keyType == typeof(XmlExpandedName) ||
        NumericCompat.IsExtendedNumeric(keyType);

    [RequiresUnreferencedCode("Dictionary enumeration binds generic key and item types.")]
    [RequiresDynamicCode("Dictionary enumeration binds the generic iterator for the key and item types.")]
    private static Func<object, IEnumerable<DictionaryEntry>> CreateDictionaryEnumerator(Type keyType, Type itemType)
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            return CreateReflectionDictionaryEnumerator(keyType, itemType);

        return typeof(CollectionShape).GetMethod(nameof(EnumerateDictionary), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(keyType, itemType).CreateDelegate<Func<object, IEnumerable<DictionaryEntry>>>();
    }

    private static IEnumerable<DictionaryEntry> EnumerateDictionary<TKey, TValue>(object value)
    {
        foreach (var pair in (IEnumerable<KeyValuePair<TKey, TValue>>)value)
        {
            object? key = pair.Key;
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
            ArgumentNullException.ThrowIfNull(key);
#pragma warning restore MA0015
            yield return new DictionaryEntry(key, pair.Value);
        }
    }

    [RequiresUnreferencedCode("Dictionary enumeration reflects over generic KeyValuePair and IEnumerator members.")]
    [RequiresDynamicCode("Dictionary enumeration constructs closed generic KeyValuePair and IEnumerable types.")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(IEnumerable<>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(IEnumerator<>))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(KeyValuePair<,>))]
    private static Func<object, IEnumerable<DictionaryEntry>> CreateReflectionDictionaryEnumerator(Type keyType, Type itemType)
    {
        var pairType = typeof(KeyValuePair<,>).MakeGenericType(keyType, itemType);
        var enumerable = typeof(IEnumerable<>).MakeGenericType(pairType);
        var getEnumeratorInfo = enumerable.GetMethod(nameof(IEnumerable.GetEnumerator))!;
        var getEnumerator = MethodInvoker.Create(getEnumeratorInfo);
        var current = MethodInvoker.Create(getEnumeratorInfo.ReturnType.GetProperty(nameof(IEnumerator.Current))!.GetMethod!);
        var getKey = MethodInvoker.Create(pairType.GetProperty(nameof(KeyValuePair<string, object>.Key))!.GetMethod!);
        var getValue = MethodInvoker.Create(pairType.GetProperty(nameof(KeyValuePair<string, object>.Value))!.GetMethod!);
        return value => Enumerate(value, getEnumerator, current, getKey, getValue);

        static IEnumerable<DictionaryEntry> Enumerate(object value, MethodInvoker getEnumerator,
            MethodInvoker current, MethodInvoker getKey, MethodInvoker getValue)
        {
            var cursor = (IEnumerator)getEnumerator.Invoke(value)!;
            try
            {
                while (cursor.MoveNext())
                {
                    var pair = current.Invoke(cursor)!;
                    var key = getKey.Invoke(pair);
#pragma warning disable MA0015 // Dictionary key contract pins ParamName == "key".
                    ArgumentNullException.ThrowIfNull(key);
#pragma warning restore MA0015
                    yield return new DictionaryEntry(key, getValue.Invoke(pair));
                }
            }
            finally { ((IDisposable?)cursor)?.Dispose(); }
        }
    }
}
