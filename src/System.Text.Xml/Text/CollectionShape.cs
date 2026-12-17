using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml.Internal.Platform;

namespace System.Text.Xml;

internal sealed class CollectionShape
{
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
            var factoryType = definition == typeof(ImmutableSortedSet<>) ? typeof(ImmutableSortedSet) :
                definition == typeof(ImmutableArray<>) ? typeof(ImmutableArray) :
                definition == typeof(ImmutableQueue<>) ? typeof(ImmutableQueue) :
                definition == typeof(ImmutableStack<>) ? typeof(ImmutableStack) :
                definition == typeof(ImmutableList<>) ? typeof(ImmutableList) : typeof(ImmutableHashSet);
            var itemType = type.GetGenericArguments()[0];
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
            return new()
            {
                KeyType = args[0],
                ItemType = args[1],
                IsDictionary = true,
                Create = Factory((sorted ? typeof(SortedDictionary<,>) : typeof(Dictionary<,>)).MakeGenericType(args)),
                Complete = target => invoker.Invoke(null, target)!,
                DictionaryEntries = CreateDictionaryEnumerator(args[0], args[1])
            };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(LinkedList<>))
        {
            var itemType = type.GetGenericArguments()[0];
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
            return new() { KeyType = args[0], ItemType = args[1], IsDictionary = true, Create = Factory(concrete), DictionaryEntries = CreateDictionaryEnumerator(args[0], args[1]) };
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(HashSet<>) || type.GetGenericTypeDefinition() == typeof(SortedSet<>)))
            return SetShape(type, type.GetGenericArguments()[0]);
        if (type.IsInterface && type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(ISet<>) || type.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)))
            return SetShape(typeof(HashSet<>).MakeGenericType(type.GetGenericArguments()), type.GetGenericArguments()[0]);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Queue<>))
        {
            var itemType = type.GetGenericArguments()[0];
            var enqueue = MethodInvoker.Create(type.GetMethod(nameof(Queue<int>.Enqueue), [itemType])!);
            return new() { ItemType = itemType, Create = Factory(type), Add = (target, item) => enqueue.Invoke(target, item) };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Stack<>))
        {
            var itemType = type.GetGenericArguments()[0];
            var push = MethodInvoker.Create(type.GetMethod(nameof(Stack<int>.Push), [itemType])!);
            return new() { ItemType = itemType, Create = Factory(type), Add = (target, item) => push.Invoke(target, item) };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConcurrentQueue<>))
        {
            var itemType = type.GetGenericArguments()[0];
            var enqueue = MethodInvoker.Create(type.GetMethod(nameof(ConcurrentQueue<int>.Enqueue), [itemType])!);
            return new() { ItemType = itemType, IsConcurrentQueue = true, Create = Factory(type), Add = (target, item) => enqueue.Invoke(target, item) };
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConcurrentStack<>))
        {
            var itemType = type.GetGenericArguments()[0];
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
