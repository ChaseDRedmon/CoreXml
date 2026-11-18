using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;

namespace System.Text.Xml;

internal sealed class CollectionShape
{
    internal static CollectionShape None { get; } = new();
    internal Type? ItemType { get; private init; }
    internal bool IsDictionary { get; private init; }
    internal bool IsArray { get; private init; }
    internal bool IsConcurrentQueue { get; private init; }
    internal bool IsConcurrentStack { get; private init; }
    internal Func<object>? Create { get; private init; }
    internal Action<object, object?>? Add { get; private init; }
    internal Func<object, object>? Complete { get; private init; }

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
            return new() { ItemType = type.GetElementType()!, IsArray = true };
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
                .Single(m => m.DeclaringType == factoryType && m.Name == nameof(ImmutableList.CreateRange) &&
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
            if (args[0] != typeof(string)) throw new NotSupportedException("XML dictionary keys must be strings.");
            var factory = factoryType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.DeclaringType == factoryType && m.Name == nameof(ImmutableDictionary.CreateRange) &&
                    m.IsGenericMethodDefinition && m.GetGenericArguments() is [var key, var value] &&
                    m.GetParameters() is [var items] && items.ParameterType == typeof(IEnumerable<>).MakeGenericType(typeof(KeyValuePair<,>).MakeGenericType(key, value)) &&
                    m.ReturnType == definition.MakeGenericType(key, value));
            var invoker = MethodInvoker.Create(factory.MakeGenericMethod(args));
            return new()
            {
                ItemType = args[1],
                IsDictionary = true,
                Create = Factory((sorted ? typeof(SortedDictionary<,>) : typeof(Dictionary<,>)).MakeGenericType(args)),
                Complete = target => invoker.Invoke(null, target)!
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
            if (args[0] != typeof(string)) throw new NotSupportedException("XML dictionary keys must be strings.");
            var concrete = type.IsInterface ? typeof(Dictionary<,>).MakeGenericType(args) : type;
            if (!type.IsAssignableFrom(concrete) || !typeof(IDictionary).IsAssignableFrom(concrete))
                throw new NotSupportedException("Dictionary must implement non-generic IDictionary.");
            return new() { ItemType = args[1], IsDictionary = true, Create = Factory(concrete) };
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(HashSet<>) || type.GetGenericTypeDefinition() == typeof(SortedSet<>)))
            return SetShape(type, type.GetGenericArguments()[0]);
        if (type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ISet<>))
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
        return None;
    }

    private static CollectionShape SetShape(Type concrete, Type itemType)
    {
        var add = concrete.GetMethod(nameof(HashSet<int>.Add), new[] { itemType })!;
        var invoker = MethodInvoker.Create(add);
        return new() { ItemType = itemType, Create = Factory(concrete), Add = (target, item) => invoker.Invoke(target, item) };
    }

    private static Func<object> Factory(Type type)
    {
        var constructor = type.GetConstructor(Type.EmptyTypes)
            ?? throw new NotSupportedException($"'{type}' needs a public parameterless constructor.");
        return () => constructor.Invoke(null);
    }
}
