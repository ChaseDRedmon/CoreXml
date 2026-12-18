using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace System.Text.Xml.Analyzers.Core;

/// <summary>
/// Compilation-scoped index of concrete <c>XmlSerializerContext</c> subclasses and their registered
/// <c>[XmlSerializable(typeof(T))]</c> root types (plus generated <c>XmlTypeInfo&lt;T&gt;</c> properties).
/// </summary>
internal sealed class XmlSerializerContextIndex
{
    private readonly ImmutableDictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>> _contextToTypes;
    private readonly ImmutableDictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>> _typeToContexts;

    private XmlSerializerContextIndex(
        ImmutableDictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>> contextToTypes,
        ImmutableDictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>> typeToContexts)
    {
        _contextToTypes = contextToTypes;
        _typeToContexts = typeToContexts;
    }

    public static XmlSerializerContextIndex Empty { get; } = new(
        ImmutableDictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>>.Empty.WithComparers(SymbolEqualityComparer.Default),
        ImmutableDictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>>.Empty.WithComparers(SymbolEqualityComparer.Default));

    public static XmlSerializerContextIndex Build(Compilation compilation, WellKnownSymbols symbols)
    {
        if (symbols.StxXmlSerializerContext is null || symbols.StxXmlSerializableAttribute is null)
        {
            return Empty;
        }

        INamedTypeSymbol? xmlTypeInfoOfT = compilation.GetTypeByMetadataName("System.Text.Xml.Serialization.Metadata.XmlTypeInfo`1");
        var contextMap = new Dictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>.Builder>(SymbolEqualityComparer.Default);
        var reverseMap = new Dictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>.Builder>(SymbolEqualityComparer.Default);

        VisitNamespace(compilation.Assembly.GlobalNamespace, symbols, xmlTypeInfoOfT, contextMap, reverseMap);

        ImmutableDictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>>.Builder ctxBuilder =
            ImmutableDictionary.CreateBuilder<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>>(SymbolEqualityComparer.Default);
        foreach (KeyValuePair<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>.Builder> entry in contextMap)
        {
            ctxBuilder[entry.Key] = entry.Value.ToImmutable();
        }

        ImmutableDictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>>.Builder revBuilder =
            ImmutableDictionary.CreateBuilder<ITypeSymbol, ImmutableArray<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
        foreach (KeyValuePair<ITypeSymbol, ImmutableArray<INamedTypeSymbol>.Builder> entry in reverseMap)
        {
            revBuilder[entry.Key] = entry.Value.ToImmutable();
        }

        return new XmlSerializerContextIndex(ctxBuilder.ToImmutable(), revBuilder.ToImmutable());
    }

    public bool IsKnownGeneratedContext(INamedTypeSymbol contextType) =>
        _contextToTypes.ContainsKey(contextType);

    public bool IsTypeRegisteredOrBuiltIn(INamedTypeSymbol contextType, ITypeSymbol targetType)
    {
        if (!_contextToTypes.TryGetValue(contextType, out ImmutableHashSet<ITypeSymbol>? registered))
        {
            return true; // Custom/hand-written XmlSerializerContext (no [XmlSerializable] attributes): do not false-positive
        }

        ITypeSymbol unwrapped = UnwrapNullable(targetType);

        if (IsNativelySupportedScalarOrObject(unwrapped))
        {
            return true;
        }

        if (registered.Contains(unwrapped))
        {
            return true;
        }

        // Collections/arrays of registered types or scalars (not valid direct [XmlSerializable] targets)
        if (unwrapped is IArrayTypeSymbol arrayType)
        {
            return IsTypeRegisteredOrBuiltIn(contextType, arrayType.ElementType);
        }

        if (unwrapped is INamedTypeSymbol { IsGenericType: true } genericNamed
            && IsCollectionType(genericNamed))
        {
            foreach (ITypeSymbol arg in genericNamed.TypeArguments)
            {
                if (!IsTypeRegisteredOrBuiltIn(contextType, arg))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    public INamedTypeSymbol? FindUniqueContextForType(ITypeSymbol targetType)
    {
        if (_typeToContexts.TryGetValue(targetType, out ImmutableArray<INamedTypeSymbol> contexts)
            && contexts.Length == 1
            && HasPublicDefaultProperty(contexts[0]))
        {
            return contexts[0];
        }

        return null;
    }

    public INamedTypeSymbol? FindSinglePublicDefaultContext()
    {
        INamedTypeSymbol? match = null;
        foreach (INamedTypeSymbol ctx in _contextToTypes.Keys)
        {
            if (ctx.DeclaredAccessibility == Accessibility.Public
                && ctx.ContainingType is null
                && !ctx.IsGenericType
                && HasPublicDefaultProperty(ctx))
            {
                if (match is not null)
                {
                    return null;
                }

                match = ctx;
            }
        }

        return match;
    }

    public static ITypeSymbol UnwrapNullable(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable)
        {
            return nullable.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        }

        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }

    public static bool IsNativelySupportedScalarOrObject(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
        {
            return true;
        }

        if (type.SpecialType is SpecialType.System_Object
            or SpecialType.System_Boolean
            or SpecialType.System_Char
            or SpecialType.System_SByte
            or SpecialType.System_Byte
            or SpecialType.System_Int16
            or SpecialType.System_UInt16
            or SpecialType.System_Int32
            or SpecialType.System_UInt32
            or SpecialType.System_Int64
            or SpecialType.System_UInt64
            or SpecialType.System_Single
            or SpecialType.System_Double
            or SpecialType.System_Decimal
            or SpecialType.System_String
            or SpecialType.System_DateTime)
        {
            return true;
        }

        if (type is not INamedTypeSymbol { ContainingType: null, Arity: 0 } named)
        {
            return false;
        }

        return named.Name switch
        {
            "Guid" or "DateTime" or "DateTimeOffset" or "TimeSpan" or "DateOnly" or "TimeOnly"
                or "Uri" or "Half" or "Int128" or "UInt128"
                => IsSystemNamespace(named.ContainingNamespace),
            "BFloat16" or "Decimal128"
                => IsSystemChildNamespace(named.ContainingNamespace, "Numerics"),
            "XmlQualifiedName"
                => IsSystemChildNamespace(named.ContainingNamespace, "Xml"),
            _ => false,
        };
    }

    private static bool IsSystemNamespace(INamespaceSymbol? ns) =>
        ns is { Name: "System", ContainingNamespace.IsGlobalNamespace: true };

    private static bool IsSystemChildNamespace(INamespaceSymbol? ns, string childName) =>
        ns is not null
        && string.Equals(ns.Name, childName, StringComparison.Ordinal)
        && IsSystemNamespace(ns.ContainingNamespace);

    public static bool IsCollectionType(INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            return false;
        }

        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (iface.SpecialType == SpecialType.System_Collections_IEnumerable)
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasPublicDefaultProperty(INamedTypeSymbol contextType)
    {
        foreach (ISymbol member in contextType.GetMembers("Default"))
        {
            if (member is IPropertySymbol { IsStatic: true, DeclaredAccessibility: Accessibility.Public })
            {
                return true;
            }
        }

        return false;
    }

    public static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = type?.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static void VisitNamespace(
        INamespaceSymbol ns,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlTypeInfoOfT,
        Dictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>.Builder> contextMap,
        Dictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>.Builder> reverseMap)
    {
        foreach (INamedTypeSymbol type in ns.GetTypeMembers())
        {
            VisitType(type, symbols, xmlTypeInfoOfT, contextMap, reverseMap);
        }

        foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
        {
            VisitNamespace(child, symbols, xmlTypeInfoOfT, contextMap, reverseMap);
        }
    }

    private static void VisitType(
        INamedTypeSymbol type,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlTypeInfoOfT,
        Dictionary<INamedTypeSymbol, ImmutableHashSet<ITypeSymbol>.Builder> contextMap,
        Dictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>.Builder> reverseMap)
    {
        if (!type.IsAbstract && DerivesFrom(type, symbols.StxXmlSerializerContext!))
        {
            bool isUsablePublicContext = type.DeclaredAccessibility == Accessibility.Public
                && type.ContainingType is null
                && !type.IsGenericType;

            ImmutableHashSet<ITypeSymbol>.Builder? registered = null;
            foreach (AttributeData attr in type.GetAttributes())
            {
                if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.StxXmlSerializableAttribute)
                    && attr.ConstructorArguments.Length > 0
                    && attr.ConstructorArguments[0].Value is ITypeSymbol targetType)
                {
                    registered ??= ImmutableHashSet.CreateBuilder<ITypeSymbol>(SymbolEqualityComparer.Default);
                    if (registered.Add(targetType) && isUsablePublicContext)
                    {
                        AddReverseEntry(reverseMap, targetType, type);
                    }
                }
            }

            if (registered is not null)
            {
                // Also include transitively generated XmlTypeInfo<T> properties emitted on the context
                if (xmlTypeInfoOfT is not null)
                {
                    foreach (ISymbol member in type.GetMembers())
                    {
                        if (member is IPropertySymbol { Type: INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } propType }
                            && SymbolEqualityComparer.Default.Equals(propType.OriginalDefinition, xmlTypeInfoOfT))
                        {
                            ITypeSymbol generatedModel = propType.TypeArguments[0];
                            if (registered.Add(generatedModel) && isUsablePublicContext)
                            {
                                AddReverseEntry(reverseMap, generatedModel, type);
                            }
                        }
                    }
                }

                contextMap[type] = registered;
            }
        }

        foreach (INamedTypeSymbol nested in type.GetTypeMembers())
        {
            VisitType(nested, symbols, xmlTypeInfoOfT, contextMap, reverseMap);
        }
    }

    private static void AddReverseEntry(
        Dictionary<ITypeSymbol, ImmutableArray<INamedTypeSymbol>.Builder> reverseMap,
        ITypeSymbol targetType,
        INamedTypeSymbol contextType)
    {
        if (!reverseMap.TryGetValue(targetType, out ImmutableArray<INamedTypeSymbol>.Builder? list))
        {
            list = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
            reverseMap[targetType] = list;
        }

        if (!list.Contains(contextType, SymbolEqualityComparer.Default))
        {
            list.Add(contextType);
        }
    }
}
