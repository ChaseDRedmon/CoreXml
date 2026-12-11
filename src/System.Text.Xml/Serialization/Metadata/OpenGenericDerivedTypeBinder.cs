using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Platform;

namespace System.Text.Xml.Serialization.Metadata;

/// <summary>
/// Runtime reflection helpers for P7D (#134): C# 15 closed hierarchy discovery and
/// open generic derived-type parameter unification and constraint verification.
/// </summary>
internal static class OpenGenericDerivedTypeBinder
{
    /// <summary>
    /// Computes the deterministic default XML discriminator token for a derived type:
    /// explicit <see cref="XmlRootAttribute.Name"/> if declared, otherwise the XML-encoded
    /// simple CLR name with any generic arity suffix (<c>`N</c>) removed.
    /// </summary>
    internal static string GetDefaultDiscriminatorToken(Type derivedType)
    {
        XmlRootAttribute? root = derivedType.GetCustomAttribute<XmlRootAttribute>(inherit: false);
        if (root is { Name.Length: > 0 })
            return root.Name;

        string name = derivedType.Name;
        int tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
            name = name[..tick];
        return XmlNameCharacters.EncodeLocalName(name);
    }

    /// <summary>
    /// Recursively collects concrete derived types from C# 15 <c>closed</c> hierarchy metadata,
    /// walking nested closed branches, validating accessibility and open-abstract prohibitions,
    /// and binding open generic derived types to <paramref name="baseType"/>.
    /// </summary>
    [RequiresUnreferencedCode("Closed hierarchy polymorphism discovery inspects derived types and binds open generic derived types via reflection.")]
    [RequiresDynamicCode("Binding open generic derived types requires MakeGenericType at runtime.")]
    internal static List<Type> CollectClosedDerivedTypes(Type baseType, Type[] directDerivedTypes)
    {
        var results = new List<Type>(directDerivedTypes.Length);
        var visited = new HashSet<Type>();
        Walk(baseType, directDerivedTypes, results, visited);
        return results;
    }

    [RequiresUnreferencedCode("Closed hierarchy polymorphism discovery inspects derived types and binds open generic derived types via reflection.")]
    [RequiresDynamicCode("Binding open generic derived types requires MakeGenericType at runtime.")]
    private static void Walk(Type baseType, Type[] candidates, List<Type> results, HashSet<Type> visited)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            Type candidate = candidates[i];
            Type def = candidate.IsGenericType ? candidate.GetGenericTypeDefinition() : candidate;
            if (!visited.Add(def))
                continue;

            if (ClosedHierarchyCompat.TryGetClosedDerivedTypes(def, out Type[]? nestedDerived))
            {
                if (nestedDerived is { Length: > 0 })
                    Walk(baseType, nestedDerived, results, visited);
                continue;
            }

            if (candidate.IsAbstract)
            {
                throw new InvalidOperationException(
                    $"Closed hierarchy '{baseType}' cannot infer abstract non-closed descendant '{candidate}'.");
            }

            if (!candidate.IsVisible)
            {
                throw new InvalidOperationException(
                    $"Inferred closed hierarchy derived type '{candidate}' is not publicly accessible for base '{baseType}'.");
            }

            if (candidate.IsGenericTypeDefinition)
            {
                if (!baseType.IsGenericType)
                {
                    throw new InvalidOperationException(
                        $"Open generic derived type '{candidate}' cannot be bound to non-generic base type '{baseType}'.");
                }

                if (!TryResolveOpenGenericDerivedType(baseType, candidate, out Type? closedDerived, out string? reason))
                {
                    throw new InvalidOperationException(
                        $"Cannot bind open generic derived type '{candidate}' to '{baseType}': {reason}");
                }

                results.Add(closedDerived!);
            }
            else if (baseType.IsAssignableFrom(candidate))
            {
                results.Add(candidate);
            }
            else if (!baseType.IsGenericType)
            {
                throw new InvalidOperationException(
                    $"Inferred derived type '{candidate}' is not assignable to '{baseType}'.");
            }
            // Note: for generic closed bases (e.g. GResult<string>), a closed sibling specialization
            // targeting a different type argument (e.g. GIntSpecial : GResult<int>) is naturally
            // skipped because it does not derive from GResult<string>.
        }
    }

    /// <summary>
    /// Unifies <paramref name="openDerivedType"/> against closed generic <paramref name="baseType"/>,
    /// supporting direct binding, reordered parameters, partially concrete arguments, nested generics,
    /// arrays, multi-level inheritance, generic interfaces, and generic constraint verification.
    /// </summary>
    [RequiresUnreferencedCode("Binding open generic derived types inspects generic inheritance graphs via reflection.")]
    [RequiresDynamicCode("Binding open generic derived types calls Type.MakeGenericType at runtime.")]
    internal static bool TryResolveOpenGenericDerivedType(
        Type baseType,
        Type openDerivedType,
        [NotNullWhen(true)] out Type? closedDerivedType,
        [NotNullWhen(false)] out string? failureReason)
    {
        closedDerivedType = null;
        failureReason = null;

        if (!openDerivedType.IsGenericTypeDefinition)
        {
            failureReason = $"'{openDerivedType}' is not an open generic type definition.";
            return false;
        }

        if (!baseType.IsGenericType)
        {
            failureReason = $"Base type '{baseType}' is not a generic type.";
            return false;
        }

        Type baseTypeDef = baseType.GetGenericTypeDefinition();
        if (openDerivedType == baseTypeDef)
        {
            failureReason = $"Derived type '{openDerivedType}' must strictly derive from '{baseTypeDef}'.";
            return false;
        }

        Type[] baseTypeArgs = baseType.GetGenericArguments();

        List<Type> matchingBases = GetMatchingGenericBaseTypes(openDerivedType, baseTypeDef);
        if (matchingBases.Count == 0)
        {
            failureReason = $"Derived type '{openDerivedType}' does not derive from or implement '{baseTypeDef}'.";
            return false;
        }

        Type[] derivedParams = openDerivedType.GetGenericArguments();
        var referencedParams = new HashSet<Type>();
        for (int i = 0; i < matchingBases.Count; i++)
        {
            Type[] patternArgs = matchingBases[i].GetGenericArguments();
            for (int j = 0; j < patternArgs.Length; j++)
                CollectReferencedParameters(patternArgs[j], referencedParams);
        }

        for (int i = 0; i < derivedParams.Length; i++)
        {
            if (!referencedParams.Contains(derivedParams[i]))
            {
                failureReason = $"Type parameter '{derivedParams[i].Name}' of '{openDerivedType}' cannot be inferred from '{baseType}'.";
                return false;
            }
        }

        Type[]? resolvedArgs = null;
        int matchCount = 0;
        for (int i = 0; i < matchingBases.Count; i++)
        {
            Type[] patternArgs = matchingBases[i].GetGenericArguments();
            if (patternArgs.Length != baseTypeArgs.Length)
                continue;

            var substitution = new Dictionary<Type, Type>(derivedParams.Length);
            bool unified = true;
            for (int j = 0; j < patternArgs.Length; j++)
            {
                if (!TryUnify(patternArgs[j], baseTypeArgs[j], substitution))
                {
                    unified = false;
                    break;
                }
            }

            if (!unified)
                continue;

            var candidateArgs = new Type[derivedParams.Length];
            bool allBound = true;
            for (int k = 0; k < derivedParams.Length; k++)
            {
                if (!substitution.TryGetValue(derivedParams[k], out Type? bound))
                {
                    allBound = false;
                    break;
                }
                candidateArgs[k] = bound;
            }

            if (allBound)
            {
                matchCount++;
                if (matchCount > 1)
                {
                    failureReason = $"Multiple ambiguous generic bindings match '{baseType}'.";
                    return false;
                }
                resolvedArgs = candidateArgs;
            }
        }

        if (matchCount == 0 || resolvedArgs is null)
        {
            failureReason = $"Generic type arguments of '{baseType}' do not match '{openDerivedType}'.";
            return false;
        }

        for (int i = 0; i < derivedParams.Length; i++)
        {
            if (Nullable.GetUnderlyingType(resolvedArgs[i]) is not null && HasNotNullConstraint(derivedParams[i]))
            {
                failureReason = $"Resolved type argument '{resolvedArgs[i]}' violates 'notnull' constraint on '{derivedParams[i].Name}'.";
                return false;
            }
        }

        try
        {
            Type constructed = openDerivedType.MakeGenericType(resolvedArgs);
            bool isStrictlyDerived = baseType.IsInterface
                ? baseType.IsAssignableFrom(constructed) && constructed != baseType
                : constructed.IsSubclassOf(baseType);
            if (!isStrictlyDerived)
            {
                failureReason = $"Resolved type '{constructed}' does not strictly derive from '{baseType}'.";
                return false;
            }

            closedDerivedType = constructed;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or TypeLoadException)
        {
            failureReason = $"Resolved type arguments violate generic constraints of '{openDerivedType}'.";
            return false;
        }
    }

    private static bool HasNotNullConstraint(Type genericParam)
    {
        byte? directFlag = TryReadNullableByte(genericParam.GetCustomAttributesData(), "System.Runtime.CompilerServices.NullableAttribute");
        if (directFlag.HasValue)
            return directFlag.Value == 1;

        for (Type? declaring = genericParam.DeclaringType; declaring is not null; declaring = declaring.DeclaringType)
        {
            byte? contextFlag = TryReadNullableByte(declaring.GetCustomAttributesData(), "System.Runtime.CompilerServices.NullableContextAttribute");
            if (contextFlag.HasValue)
                return contextFlag.Value == 1;
        }

        return TryReadNullableByte(genericParam.Module.GetCustomAttributesData(), "System.Runtime.CompilerServices.NullableContextAttribute") == 1;
    }

    private static byte? TryReadNullableByte(IList<CustomAttributeData> attrs, string fullName)
    {
        for (int i = 0; i < attrs.Count; i++)
        {
            CustomAttributeData attr = attrs[i];
            if (!string.Equals(attr.AttributeType.FullName, fullName, StringComparison.Ordinal))
                continue;
            if (attr.ConstructorArguments.Count != 1)
                continue;
            object? val = attr.ConstructorArguments[0].Value;
            if (val is byte b)
                return b;
            if (val is IReadOnlyCollection<CustomAttributeTypedArgument> arr && arr.Count > 0)
            {
                foreach (CustomAttributeTypedArgument first in arr)
                    return first.Value as byte?;
            }
        }
        return null;
    }

    [RequiresUnreferencedCode("Inspects implemented interfaces on open generic types via reflection.")]
    private static List<Type> GetMatchingGenericBaseTypes(Type openDerivedType, Type baseTypeDef)
    {
        var matches = new List<Type>();
        if (baseTypeDef.IsInterface)
        {
            Type[] interfaces = openDerivedType.GetInterfaces();
            for (int i = 0; i < interfaces.Length; i++)
            {
                Type iface = interfaces[i];
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == baseTypeDef)
                    matches.Add(iface);
            }
        }
        else
        {
            for (Type? current = openDerivedType.BaseType; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && current.GetGenericTypeDefinition() == baseTypeDef)
                {
                    matches.Add(current);
                    break;
                }
            }
        }
        return matches;
    }

    private static void CollectReferencedParameters(Type pattern, HashSet<Type> referenced)
    {
        if (pattern.IsGenericParameter)
        {
            referenced.Add(pattern);
            return;
        }

        if (pattern.HasElementType)
        {
            if (pattern.GetElementType() is { } elem)
                CollectReferencedParameters(elem, referenced);
            return;
        }

        if (pattern.IsGenericType)
        {
            Type[] args = pattern.GetGenericArguments();
            for (int i = 0; i < args.Length; i++)
                CollectReferencedParameters(args[i], referenced);
        }
    }

    private static bool TryUnify(Type pattern, Type target, Dictionary<Type, Type> substitution)
    {
        if (pattern.IsGenericParameter)
        {
            if (substitution.TryGetValue(pattern, out Type? existing))
                return existing == target;
            substitution[pattern] = target;
            return true;
        }

        if (pattern.IsArray)
        {
            if (!target.IsArray ||
                pattern.GetArrayRank() != target.GetArrayRank() ||
                pattern.IsSZArray != target.IsSZArray)
            {
                return false;
            }
            return TryUnify(pattern.GetElementType()!, target.GetElementType()!, substitution);
        }

        if (pattern.IsPointer)
            return target.IsPointer && TryUnify(pattern.GetElementType()!, target.GetElementType()!, substitution);

        if (pattern.IsByRef)
            return target.IsByRef && TryUnify(pattern.GetElementType()!, target.GetElementType()!, substitution);

        if (pattern.IsGenericType)
        {
            if (!target.IsGenericType || pattern.GetGenericTypeDefinition() != target.GetGenericTypeDefinition())
                return false;

            Type[] pArgs = pattern.GetGenericArguments();
            Type[] tArgs = target.GetGenericArguments();
            if (pArgs.Length != tArgs.Length)
                return false;

            for (int i = 0; i < pArgs.Length; i++)
            {
                if (!TryUnify(pArgs[i], tArgs[i], substitution))
                    return false;
            }
            return true;
        }

        return pattern == target;
    }
}
