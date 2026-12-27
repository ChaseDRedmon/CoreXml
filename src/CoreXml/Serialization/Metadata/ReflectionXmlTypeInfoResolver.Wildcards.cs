using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using CoreXml.Nodes;

namespace CoreXml.Serialization.Metadata;

public sealed partial class ReflectionXmlTypeInfoResolver
{
    private static readonly MethodInfo s_createWildcardGetterMethod = typeof(ReflectionXmlTypeInfoResolver)
        .GetMethod(nameof(CreateTypedWildcardGetter), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_createWildcardSetterMethod = typeof(ReflectionXmlTypeInfoResolver)
        .GetMethod(nameof(CreateTypedWildcardSetter), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static bool CollectWildcard(PropertyInfo property, ref List<PropertyInfo>? wildcards)
    {
        bool elements = property.IsDefined(typeof(XmlAnyElementAttribute), inherit: false);
        bool attributes = property.IsDefined(typeof(XmlAnyAttributeAttribute), inherit: false);
        if (!elements && !attributes) return false;
        Type expected = elements ? typeof(List<XmlElementNode>) : typeof(List<XmlAttributeNode>);
        if (elements == attributes || property.PropertyType != expected || property.GetIndexParameters().Length != 0 ||
            property.GetMethod is not { IsPublic: true, IsStatic: false } ||
            property.SetMethod is not { IsPublic: true, IsStatic: false } setter ||
            setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) ||
            property.IsDefined(typeof(RequiredMemberAttribute), inherit: false))
            throw new InvalidOperationException($"'{property.Name}' requires one wildcard attribute and a public read-write '{expected}' property.");

        // Parity with source generator: reject nullable element types (List<XmlElementNode?> / List<XmlAttributeNode?>).
        var nullability = new NullabilityInfoContext().Create(property);
        if (nullability.GenericTypeArguments.Length == 1 &&
            nullability.GenericTypeArguments[0].ReadState == NullabilityState.Nullable)
            throw new InvalidOperationException($"Wildcard '{property.Name}' requires a non-nullable element type '{expected}'.");

        foreach (var metadata in property.CustomAttributes)
            if (metadata.AttributeType.Assembly == typeof(XmlAnyElementAttribute).Assembly &&
                metadata.AttributeType != typeof(XmlAnyElementAttribute) && metadata.AttributeType != typeof(XmlAnyAttributeAttribute))
                throw new InvalidOperationException($"Wildcard '{property.Name}' cannot have another XML member mapping.");
        (wildcards ??= []).Add(property);
        return true;
    }

    [RequiresUnreferencedCode("Creates compiled property delegates for reflection-discovered wildcard members.")]
    [RequiresDynamicCode("Creates compiled property delegates for reflection-discovered wildcard members.")]
    private static XmlTypeInfo AttachWildcards(XmlTypeInfo info, List<PropertyInfo>? wildcards)
    {
        if (wildcards is null) return info;
        if (!info.Type.IsClass)
            throw new InvalidOperationException("XML wildcards require an ordinary class without an extension-data member.");
        foreach (var property in wildcards)
        {
            if (property.PropertyType == typeof(List<XmlElementNode>))
            {
                var get = CreateWildcardGetter<List<XmlElementNode>>(property);
                var set = CreateWildcardSetter<List<XmlElementNode>>(property);
                var attrs = (XmlAnyElementAttribute[])property.GetCustomAttributes(typeof(XmlAnyElementAttribute), inherit: false);
                bool hasUnfiltered = false;
                List<XmlWildcardElementFilter>? filters = null;
                foreach (XmlAnyElementAttribute attr in attrs)
                {
                    if (attr.Name is null)
                    {
                        hasUnfiltered = true;
                    }
                    else
                    {
                        (filters ??= []).Add(new XmlWildcardElementFilter(attr.Name, attr.Namespace ?? string.Empty));
                    }
                }
                if (hasUnfiltered && filters is not null)
                    throw new InvalidOperationException($"Wildcard '{property.Name}' cannot mix filtered and unfiltered [XmlAnyElement] attributes.");
                if (hasUnfiltered && attrs.Length > 1)
                    throw new InvalidOperationException($"Wildcard '{property.Name}' cannot repeat unfiltered [XmlAnyElement].");
                info = info.WithAnyElementsCore(filters?.ToArray(), get, set);
            }
            else
            {
                var get = CreateWildcardGetter<List<XmlAttributeNode>>(property);
                var set = CreateWildcardSetter<List<XmlAttributeNode>>(property);
                info = info.WithAnyAttributes(get, set);
            }
        }
        return info;
    }

    [RequiresUnreferencedCode("Constructs closed generic delegate wrappers for wildcard getters.")]
    [RequiresDynamicCode("Constructs closed generic delegate wrappers for wildcard getters.")]
    private static Func<object, TList?> CreateWildcardGetter<TList>(PropertyInfo property) where TList : class
    {
        MethodInfo getter = property.GetMethod!;
        Type declaringType = getter.DeclaringType!;
        return (Func<object, TList?>)s_createWildcardGetterMethod
            .MakeGenericMethod(declaringType, typeof(TList))
            .Invoke(null, [getter])!;
    }

    [RequiresUnreferencedCode("Constructs closed generic delegate wrappers for wildcard setters.")]
    [RequiresDynamicCode("Constructs closed generic delegate wrappers for wildcard setters.")]
    private static Action<object, TList> CreateWildcardSetter<TList>(PropertyInfo property) where TList : class
    {
        MethodInfo setter = property.SetMethod!;
        Type declaringType = setter.DeclaringType!;
        return (Action<object, TList>)s_createWildcardSetterMethod
            .MakeGenericMethod(declaringType, typeof(TList))
            .Invoke(null, [setter])!;
    }

    private static Func<object, TList?> CreateTypedWildcardGetter<TTarget, TList>(MethodInfo getter)
        where TTarget : class
        where TList : class
    {
        var open = (Func<TTarget, TList?>)Delegate.CreateDelegate(typeof(Func<TTarget, TList?>), getter);
        return o => open((TTarget)o);
    }

    private static Action<object, TList> CreateTypedWildcardSetter<TTarget, TList>(MethodInfo setter)
        where TTarget : class
        where TList : class
    {
        var open = (Action<TTarget, TList>)Delegate.CreateDelegate(typeof(Action<TTarget, TList>), setter);
        return (o, v) => open((TTarget)o, v);
    }
}
