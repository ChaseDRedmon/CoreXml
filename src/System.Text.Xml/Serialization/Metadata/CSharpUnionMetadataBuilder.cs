using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml.Internal;
using System.Text.Xml.Internal.Platform;

namespace System.Text.Xml.Serialization.Metadata;

internal static class CSharpUnionMetadataBuilder
{
    [RequiresUnreferencedCode("Reflection-based C# union discovery reflects over union constructors and TryGetValue accessors.")]
    [RequiresDynamicCode("Reflection-based C# union discovery may activate union values dynamically.")]
    internal static XmlTypeInfo Build(Type unionType)
    {
        if (!unionType.IsVisible || unionType.ContainsGenericParameters || unionType.IsAbstract || unionType.IsInterface)
            throw new NotSupportedException($"'{unionType}' is not a supported concrete C# union contract.");

        ConstructorInfo[] ctors = unionType.GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var caseConstructors = new List<(Type CaseType, ConstructorInfo Ctor, bool IsNullable)>();
        var seenTypes = new HashSet<Type>();
        var nullabilityContext = new NullabilityInfoContext();

        foreach (ConstructorInfo ctor in ctors)
        {
            ParameterInfo[] parameters = ctor.GetParameters();
            if (parameters.Length != 1)
                continue;
            if (ctor.CallingConvention.HasFlag(CallingConventions.VarArgs) ||
                ctor.GetCustomAttribute<ObsoleteAttribute>()?.IsError == true)
                continue;

            ParameterInfo param = parameters[0];
            if (param.IsOut || param.ParameterType.IsByRef || param.ParameterType.IsPointer || param.ParameterType.IsByRefLike)
                continue;

            Type caseType = param.ParameterType;
            if (caseType == unionType)
                continue;

            if (!seenTypes.Add(caseType))
                continue;

            bool isNullable = Nullable.GetUnderlyingType(caseType) is not null;
            if (!isNullable && !caseType.IsValueType)
            {
                NullabilityInfo nullability = nullabilityContext.Create(param);
                isNullable = nullability.ReadState == NullabilityState.Nullable;
            }

            caseConstructors.Add((caseType, ctor, isNullable));
        }

        if (caseConstructors.Count == 0)
            throw new NotSupportedException($"Union type '{unionType}' does not declare any supported single-parameter case constructors.");

        var cases = new XmlUnionCaseInfo[caseConstructors.Count];
        var ctorMap = new Dictionary<Type, ConstructorInfo>(caseConstructors.Count);
        for (int i = 0; i < caseConstructors.Count; i++)
        {
            (Type caseType, ConstructorInfo ctor, bool isNullable) = caseConstructors[i];
            cases[i] = new XmlUnionCaseInfo(caseType, name: null, namespaceUri: "", isNullable: isNullable);
            ctorMap[caseType] = ctor;
        }

        Func<Type, object?, object> constructor = (caseType, value) =>
        {
            if (!ctorMap.TryGetValue(caseType, out ConstructorInfo? ctor))
                throw new InvalidOperationException($"Case type '{caseType}' is not declared on union '{unionType}'.");
            return ctor.Invoke([value]);
        };

        Func<object, (Type? CaseType, object? CaseValue)> deconstructor = BuildDeconstructor(unionType, cases);
        Func<object>? defaultFactory = unionType.IsValueType
            ? () => Activator.CreateInstance(unionType)!
            : null;

        XmlRootAttribute? rootAttr = unionType.GetCustomAttribute<XmlRootAttribute>();
        XmlUnionAttribute? unionAttr = unionType.GetCustomAttribute<XmlUnionAttribute>();
        (XmlUnionTypeClassifierFactory? attrFactory, XmlUnionTypeClassifier? attrInstance) =
            XmlUnionMetadata.InstantiateClassifier(unionAttr?.TypeClassifier);

        XmlUnionRepresentation representation = unionAttr?.Representation ?? XmlUnionRepresentation.Tagged;
        if (unionAttr is not null && unionAttr.Representation == XmlUnionRepresentation.Tagged &&
            unionAttr.TypeClassifier == typeof(XmlUnionStructuralClassifier))
        {
            // Convenience parity with STJ 11: [XmlUnion(TypeClassifier = typeof(XmlUnionStructuralClassifier))]
            // selects Unwrapped structural matching unless Representation was explicitly set otherwise.
            representation = XmlUnionRepresentation.Unwrapped;
        }

        string rawRoot = rootAttr?.Name is { Length: > 0 } rn ? rn : CleanClrTypeName(unionType);
        string rootName = XmlNameCharacters.EncodeLocalName(rawRoot);
        string rootNs = rootAttr?.Namespace ?? string.Empty;

        var metadata = new XmlUnionMetadata(
            unionType,
            cases,
            representation,
            constructor,
            deconstructor,
            defaultFactory,
            attrFactory,
            attrInstance,
            customClassifier: null,
            unionAttr?.DiscriminatorAttributeName,
            unionAttr?.DiscriminatorNamespace);

        return XmlTypeInfo.CreateUnionCore(unionType, rootName, rootNs, metadata);
    }

    [RequiresUnreferencedCode("Reflection-based C# union deconstruction inspects TryGetValue/HasValue members when IUnion is not implemented.")]
    private static Func<object, (Type? CaseType, object? CaseValue)> BuildDeconstructor(Type unionType, XmlUnionCaseInfo[] cases)
    {
        if (UnionCompat.ImplementsIUnion(unionType))
        {
            return unionValue =>
            {
                if (!UnionCompat.TryDeconstructIUnion(unionValue, out object? val) || val is null)
                    return (null, null);

                Type runtimeType = val.GetType();
                for (int i = 0; i < cases.Length; i++)
                {
                    Type declared = cases[i].CaseType;
                    Type unwrapped = Nullable.GetUnderlyingType(declared) ?? declared;
                    if (unwrapped == runtimeType)
                        return (declared, val);
                }

                for (int i = 0; i < cases.Length; i++)
                {
                    Type declared = cases[i].CaseType;
                    Type unwrapped = Nullable.GetUnderlyingType(declared) ?? declared;
                    if (unwrapped.IsAssignableFrom(runtimeType))
                        return (declared, val);
                }

                throw new NotSupportedException($"Union '{unionType}' holds runtime value of undeclared case type '{runtimeType}'.");
            };
        }

        // Custom boxing-free [Union] pattern: optional bool HasValue property + bool TryGetValue(out TCase value) methods.
        PropertyInfo? hasValueProp = unionType.GetProperty("HasValue", BindingFlags.Public | BindingFlags.Instance);
        if (hasValueProp is not null && hasValueProp.PropertyType != typeof(bool))
            hasValueProp = null;

        var tryGetters = new List<(Type CaseType, MethodInfo Method)>(cases.Length);
        MethodInfo[] methods = unionType.GetMethods(BindingFlags.Public | BindingFlags.Instance);
        foreach (XmlUnionCaseInfo c in cases)
        {
            Type outParamType = c.CaseType.MakeByRefType();
            MethodInfo? match = null;
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (!string.Equals(m.Name, "TryGetValue", StringComparison.Ordinal) || m.ReturnType != typeof(bool))
                    continue;
                ParameterInfo[] p = m.GetParameters();
                if (p.Length == 1 && p[0].IsOut && p[0].ParameterType == outParamType)
                {
                    match = m;
                    break;
                }
            }
            if (match is null)
                throw new NotSupportedException($"Custom [Union] type '{unionType}' must implement IUnion or provide TryGetValue(out {c.CaseType.Name}) for every case.");
            tryGetters.Add((c.CaseType, match));
        }

        return unionValue =>
        {
            if (hasValueProp is not null && hasValueProp.GetValue(unionValue) is false)
                return (null, null);

            object?[] args = new object?[1];
            for (int i = 0; i < tryGetters.Count; i++)
            {
                args[0] = null;
                if (tryGetters[i].Method.Invoke(unionValue, args) is true)
                    return (tryGetters[i].CaseType, args[0]);
            }

            return (null, null);
        };
    }

    internal static string CleanClrTypeName(Type type)
    {
        string name = type.Name;
        int tick = name.IndexOf('`', StringComparison.Ordinal);
        return tick >= 0 ? name[..tick] : name;
    }
}
