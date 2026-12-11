using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace System.Text.Xml.Serialization.Metadata;

/// <summary>
/// Resolves <see cref="XmlConverterAttribute"/> declarations on types and members, including
/// closed converters, <see cref="XmlConverterFactory"/> implementations, custom attribute subclasses,
/// and .NET 11 open generic converter attributes (<c>[XmlConverter(typeof(MyConverter&lt;&gt;))]</c>).
/// </summary>
internal static class XmlConverterResolver
{
    [RequiresUnreferencedCode("Resolving [XmlConverter] attributes may inspect converter constructors and generic arguments.")]
    [RequiresDynamicCode("Closing open generic [XmlConverter] types requires MakeGenericType at runtime.")]
    internal static XmlConverter? ResolveForType(Type type, XmlSerializerOptions options)
    {
        Type? underlying = Nullable.GetUnderlyingType(type);
        XmlConverterAttribute? attr = type.GetCustomAttribute<XmlConverterAttribute>(inherit: false);
        if (attr is not null)
            return ResolveFromAttribute(attr, type, owner: type, member: null, options);

        if (underlying is not null)
        {
            attr = underlying.GetCustomAttribute<XmlConverterAttribute>(inherit: false);
            if (attr is not null)
                return ResolveFromAttribute(attr, underlying, owner: underlying, member: null, options);
        }

        return null;
    }

    [RequiresUnreferencedCode("Resolving [XmlConverter] attributes may inspect converter constructors and generic arguments.")]
    [RequiresDynamicCode("Closing open generic [XmlConverter] types requires MakeGenericType at runtime.")]
    internal static XmlConverter? ResolveForMember(MemberInfo member, Type memberType, XmlSerializerOptions options)
    {
        XmlConverterAttribute? attr = member.GetCustomAttribute<XmlConverterAttribute>(inherit: false);
        if (attr is null)
            return null;

        return ResolveFromAttribute(attr, memberType, owner: member.DeclaringType ?? memberType, member: member, options);
    }

    [RequiresUnreferencedCode("Resolving [XmlConverter] attributes may inspect converter constructors and generic arguments.")]
    [RequiresDynamicCode("Closing open generic [XmlConverter] types requires MakeGenericType at runtime.")]
    private static XmlConverter ResolveFromAttribute(
        XmlConverterAttribute attribute,
        Type targetType,
        Type owner,
        MemberInfo? member,
        XmlSerializerOptions options)
    {
        Type? converterType = attribute.ConverterType;
        XmlConverter? converter;
        if (converterType is null)
        {
            converter = attribute.CreateConverter(targetType);
            if (converter is null)
                throw CreateInvalidConverterException(owner, member, $"Custom XmlConverterAttribute.CreateConverter returned null for '{targetType}'.");
        }
        else
        {
            Type effectiveTarget = targetType;
            if (converterType.IsGenericTypeDefinition)
            {
                Type? underlying = Nullable.GetUnderlyingType(targetType);
                if (targetType.IsGenericType && underlying is null &&
                    converterType.GetGenericArguments().Length == targetType.GetGenericArguments().Length)
                {
                    converterType = CloseOpenGenericConverter(converterType, targetType.GetGenericArguments(), owner, member);
                }
                else if (underlying is { IsGenericType: true } &&
                    converterType.GetGenericArguments().Length == underlying.GetGenericArguments().Length)
                {
                    effectiveTarget = underlying;
                    converterType = CloseOpenGenericConverter(converterType, underlying.GetGenericArguments(), owner, member);
                }
                else
                {
                    throw CreateInvalidConverterException(
                        owner,
                        member,
                        $"Open generic converter '{converterType}' cannot be closed with '{targetType}'; generic arity must match.");
                }
            }

            if (!typeof(XmlConverter).IsAssignableFrom(converterType) || converterType.IsAbstract)
                throw CreateInvalidConverterException(owner, member, $"Converter type '{converterType}' must be a concrete XmlConverter.");

            ConstructorInfo? ctor = converterType.GetConstructor(BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
            if (ctor is null)
                throw CreateInvalidConverterException(owner, member, $"Converter type '{converterType}' requires a public parameterless constructor.");

            converter = (XmlConverter)Activator.CreateInstance(converterType)!;
            if (converter is XmlConverterFactory factory)
                return ResolveFactory(factory, effectiveTarget, targetType, owner, member, options);

            if (converter.Type == targetType || converter.Type == effectiveTarget)
                return converter;

            Type? nullableUnderlying = Nullable.GetUnderlyingType(targetType);
            if (nullableUnderlying is not null && converter.Type == nullableUnderlying)
                return converter;

            throw CreateInvalidConverterException(owner, member, $"Converter '{converterType}' converts '{converter.Type}', not '{targetType}'.");
        }

        if (converter is XmlConverterFactory customFactory)
            return ResolveFactory(customFactory, targetType, targetType, owner, member, options);

        Type? targetUnderlying = Nullable.GetUnderlyingType(targetType);
        if (converter.Type != targetType && (targetUnderlying is null || converter.Type != targetUnderlying))
            throw CreateInvalidConverterException(owner, member, $"Converter '{converter.GetType()}' converts '{converter.Type}', not '{targetType}'.");

        return converter;
    }

    private static XmlConverter ResolveFactory(
        XmlConverterFactory factory,
        Type effectiveTarget,
        Type originalTarget,
        Type owner,
        MemberInfo? member,
        XmlSerializerOptions options)
    {
        Type? resolvedFor = null;
        if (factory.CanConvert(originalTarget))
            resolvedFor = originalTarget;
        else if (effectiveTarget != originalTarget && factory.CanConvert(effectiveTarget))
            resolvedFor = effectiveTarget;
        else if (Nullable.GetUnderlyingType(originalTarget) is { } underlying && factory.CanConvert(underlying))
            resolvedFor = underlying;

        if (resolvedFor is null)
            throw CreateInvalidConverterException(owner, member, $"Converter factory '{factory.GetType()}' cannot convert '{originalTarget}'.");

        XmlConverter? created = factory.CreateConverter(resolvedFor, options);
        if (created is null || created is XmlConverterFactory || created.Type != resolvedFor)
            throw CreateInvalidConverterException(owner, member, $"Converter factory '{factory.GetType()}' returned an invalid converter for '{resolvedFor}'.");

        return created;
    }

    [RequiresUnreferencedCode("Closing open generic [XmlConverter] types requires MakeGenericType at runtime.")]
    [RequiresDynamicCode("Closing open generic [XmlConverter] types requires MakeGenericType at runtime.")]
    private static Type CloseOpenGenericConverter(Type openConverterType, Type[] typeArguments, Type owner, MemberInfo? member)
    {
        try
        {
            return openConverterType.MakeGenericType(typeArguments);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException(
                FormatOwnerPrefix(owner, member) + $"Open generic converter '{openConverterType}' failed generic constraint validation for '{string.Join(", ", typeArguments.Select(static t => t.Name))}'.",
                ex);
        }
    }

    private static InvalidOperationException CreateInvalidConverterException(Type owner, MemberInfo? member, string message) =>
        new(FormatOwnerPrefix(owner, member) + message);

    private static string FormatOwnerPrefix(Type owner, MemberInfo? member) =>
        member is null ? $"Type '{owner}': " : $"Member '{owner}.{member.Name}': ";
}
