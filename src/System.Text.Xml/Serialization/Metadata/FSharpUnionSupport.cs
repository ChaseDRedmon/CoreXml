using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml.Internal;

namespace System.Text.Xml.Serialization.Metadata;

internal sealed class FSharpUnionFieldPlan
{
    internal FSharpUnionFieldPlan(string clrName, string xmlName, string namespaceUri, Type fieldType, bool isAttribute)
    {
        ClrName = clrName;
        XmlName = xmlName;
        NamespaceUri = namespaceUri;
        FieldType = fieldType;
        IsAttribute = isAttribute;
    }

    internal string ClrName { get; }
    internal string XmlName { get; }
    internal string NamespaceUri { get; }
    internal Type FieldType { get; }
    internal bool IsAttribute { get; }
}

internal sealed class FSharpUnionCasePlan
{
    internal FSharpUnionCasePlan(
        int tag,
        string clrName,
        string xmlName,
        string namespaceUri,
        FSharpUnionFieldPlan[] fields,
        Func<object, object?[]> readFields,
        Func<object?[], object> construct)
    {
        Tag = tag;
        ClrName = clrName;
        XmlName = xmlName;
        NamespaceUri = namespaceUri;
        Fields = fields;
        ReadFields = readFields;
        Construct = construct;
    }

    internal int Tag { get; }
    internal string ClrName { get; }
    internal string XmlName { get; }
    internal string NamespaceUri { get; }
    internal FSharpUnionFieldPlan[] Fields { get; }
    internal Func<object, object?[]> ReadFields { get; }
    internal Func<object?[], object> Construct { get; }
}

internal sealed class FSharpUnionPlan
{
    internal FSharpUnionPlan(Type unionType, Func<object, int> readTag, FSharpUnionCasePlan[] cases)
    {
        UnionType = unionType;
        ReadTag = readTag;
        Cases = cases;
    }

    internal Type UnionType { get; }
    internal Func<object, int> ReadTag { get; }
    internal FSharpUnionCasePlan[] Cases { get; }
}

/// <summary>
/// Reflection-only F# discriminated union support with zero compile-time <c>FSharp.Core</c> dependency.
/// Dynamically binds to <c>Microsoft.FSharp.Reflection.FSharpType</c> / <c>FSharpValue</c> from the DU's
/// own <c>CompilationMappingAttribute</c> assembly (mirroring <c>System.Text.Json</c> 11's
/// <c>FSharpCoreReflectionProxy</c>).
/// </summary>
internal static class FSharpUnionSupport
{
    private const string CompilationMappingAttributeName = "Microsoft.FSharp.Core.CompilationMappingAttribute";
    private const string FSharpListTypePrefix = "Microsoft.FSharp.Collections.FSharpList`1";
    private const int SourceConstructFlagsKindMask = 0x1F;
    private const int SourceConstructFlagsSumType = 1;

    internal static bool IsFSharpUnion(Type type)
    {
        if (type.ContainsGenericParameters || type.IsInterface)
            return false;
        if (type.FullName is { } fullName && fullName.StartsWith(FSharpListTypePrefix, StringComparison.Ordinal))
            return false;

        return TryGetCompilationMappingAttribute(type, out _, out int flags) &&
               (flags & SourceConstructFlagsKindMask) == SourceConstructFlagsSumType;
    }

    [RequiresUnreferencedCode("F# discriminated union serialization uses reflection over FSharp.Core and is not trim-safe.")]
    [RequiresDynamicCode("F# discriminated union serialization uses FSharp.Reflection dynamic invocation and is not AOT-safe.")]
    internal static XmlTypeInfo Build(Type unionType)
    {
        if (!TryGetCompilationMappingAttribute(unionType, out Assembly? fsharpCoreAssembly, out int flags) ||
            (flags & SourceConstructFlagsKindMask) != SourceConstructFlagsSumType ||
            fsharpCoreAssembly is null)
        {
            throw new NotSupportedException($"'{unionType}' is not an F# discriminated union.");
        }

        Type fsharpType = fsharpCoreAssembly.GetType("Microsoft.FSharp.Reflection.FSharpType", throwOnError: true)!;
        Type fsharpValue = fsharpCoreAssembly.GetType("Microsoft.FSharp.Reflection.FSharpValue", throwOnError: true)!;
        Type unionCaseInfoType = fsharpCoreAssembly.GetType("Microsoft.FSharp.Reflection.UnionCaseInfo", throwOnError: true)!;

        // FSharpOption<BindingFlags> is passed as null (None) to use default public+nonpublic access via BindingFlags? overload.
        MethodInfo getUnionCases = FindMethod(fsharpType, "GetUnionCases", 2);
        MethodInfo preComputeTagReader = FindMethod(fsharpValue, "PreComputeUnionTagReader", 2);
        MethodInfo preComputeReader = FindMethod(fsharpValue, "PreComputeUnionReader", 2);
        MethodInfo preComputeCtor = FindMethod(fsharpValue, "PreComputeUnionConstructor", 2);

        object? noneFlags = null; // FSharpOption<BindingFlags>.None is represented as null at runtime.
        Array rawCases = (Array)getUnionCases.Invoke(null, [unionType, noneFlags])!;
        if (rawCases.Length == 0)
            throw new NotSupportedException($"F# discriminated union '{unionType}' has no cases.");

        object fsharpTagFunc = preComputeTagReader.Invoke(null, [unionType, noneFlags])!;
        MethodInfo tagInvoke = fsharpTagFunc.GetType().GetMethod("Invoke", [typeof(object)])!;
        Func<object, int> readTag = Bind<object, int>(tagInvoke, fsharpTagFunc);

        PropertyInfo tagProp = unionCaseInfoType.GetProperty("Tag")!;
        PropertyInfo nameProp = unionCaseInfoType.GetProperty("Name")!;
        MethodInfo getFieldsMethod = unionCaseInfoType.GetMethod("GetFields", Type.EmptyTypes)!;
        MethodInfo getCustomAttrsMethod = unionCaseInfoType.GetMethod("GetCustomAttributes", [typeof(Type)])!;

        var casePlans = new FSharpUnionCasePlan[rawCases.Length];
        for (int i = 0; i < rawCases.Length; i++)
        {
            object uci = rawCases.GetValue(i)!;
            int tag = (int)tagProp.GetValue(uci)!;
            string clrName = (string)nameProp.GetValue(uci)!;

            object[] caseElemAttrs = (object[])getCustomAttrsMethod.Invoke(uci, [typeof(XmlElementAttribute)])!;
            XmlElementAttribute? caseElemAttr = caseElemAttrs.Length > 0 ? (XmlElementAttribute)caseElemAttrs[0] : null;
            string caseXmlName = XmlNameCharacters.EncodeLocalName(
                caseElemAttr?.Name is { Length: > 0 } en ? en : clrName);
            string caseNs = caseElemAttr?.Namespace ?? string.Empty;

            PropertyInfo[] rawFields = (PropertyInfo[])getFieldsMethod.Invoke(uci, null)!;
            var fields = new FSharpUnionFieldPlan[rawFields.Length];
            for (int f = 0; f < rawFields.Length; f++)
            {
                PropertyInfo prop = rawFields[f];
                XmlElementAttribute? fieldElem = prop.GetCustomAttribute<XmlElementAttribute>();
                XmlAttributeAttribute? fieldAttr = prop.GetCustomAttribute<XmlAttributeAttribute>();
                bool isAttr = fieldAttr is not null;
                string rawFieldName = isAttr
                    ? (fieldAttr!.Name is { Length: > 0 } an ? an : prop.Name)
                    : (fieldElem?.Name is { Length: > 0 } fn ? fn : prop.Name);
                string fieldNs = isAttr ? (fieldAttr!.Namespace ?? string.Empty) : (fieldElem?.Namespace ?? string.Empty);
                fields[f] = new FSharpUnionFieldPlan(
                    prop.Name,
                    XmlNameCharacters.EncodeLocalName(rawFieldName),
                    fieldNs,
                    prop.PropertyType,
                    isAttr);
            }

            object fsharpReadFunc = preComputeReader.Invoke(null, [uci, noneFlags])!;
            MethodInfo readInvoke = fsharpReadFunc.GetType().GetMethod("Invoke", [typeof(object)])!;
            Func<object, object?[]> readFields = Bind<object, object?[]>(readInvoke, fsharpReadFunc);

            object fsharpCtorFunc = preComputeCtor.Invoke(null, [uci, noneFlags])!;
            MethodInfo ctorInvoke = fsharpCtorFunc.GetType().GetMethod("Invoke", [typeof(object[])])!;
            Func<object?[], object> construct = Bind<object?[], object>(ctorInvoke, fsharpCtorFunc);

            casePlans[i] = new FSharpUnionCasePlan(tag, clrName, caseXmlName, caseNs, fields, readFields, construct);
        }

        XmlRootAttribute? rootAttr = unionType.GetCustomAttribute<XmlRootAttribute>();
        XmlUnionAttribute? unionAttr = unionType.GetCustomAttribute<XmlUnionAttribute>();
        XmlUnionRepresentation representation = unionAttr?.Representation ?? XmlUnionRepresentation.Tagged;
        if (representation == XmlUnionRepresentation.Unwrapped)
            throw new NotSupportedException($"F# discriminated union '{unionType}' does not support Unwrapped representation.");

        string rawRoot = rootAttr?.Name is { Length: > 0 } rn ? rn : CSharpUnionMetadataBuilder.CleanClrTypeName(unionType);
        string rootName = XmlNameCharacters.EncodeLocalName(rawRoot);
        string rootNs = rootAttr?.Namespace ?? string.Empty;

        var plan = new FSharpUnionPlan(unionType, readTag, casePlans);
        Func<object>? defaultFactory = unionType.IsValueType ? () => Activator.CreateInstance(unionType)! : null;
        var metadata = new XmlUnionMetadata(
            unionType,
            Array.Empty<XmlUnionCaseInfo>(),
            representation,
            constructor: null,
            deconstructor: null,
            defaultFactory,
            discriminatorAttributeName: unionAttr?.DiscriminatorAttributeName,
            discriminatorNamespace: unionAttr?.DiscriminatorNamespace,
            fsharpPlan: plan);

        return XmlTypeInfo.CreateUnionCore(unionType, rootName, rootNs, metadata);
    }

    private static Func<T, TResult> Bind<T, TResult>(MethodInfo invoke, object target)
    {
        var accessor = invoke.CreateDelegate<Func<T, TResult>>(target);
        return value =>
        {
            try
            {
                return accessor(value);
            }
            catch (Exception ex)
            {
                // Preserve MethodInfo.Invoke's public failure shape for F# accessors.
                throw new TargetInvocationException(ex);
            }
        };
    }

    private static bool TryGetCompilationMappingAttribute(Type type, out Assembly? fsharpCoreAssembly, out int sourceConstructFlags)
    {
        // Inspect CustomAttributeData without instantiating attributes so lookalike/unrelated custom attributes
        // on non-F# types are never constructed during discovery.
        IList<CustomAttributeData> attrs = CustomAttributeData.GetCustomAttributes(type);
        for (int i = 0; i < attrs.Count; i++)
        {
            CustomAttributeData cad = attrs[i];
            if (string.Equals(cad.AttributeType.FullName, CompilationMappingAttributeName, StringComparison.Ordinal) &&
                cad.ConstructorArguments.Count >= 1 &&
                cad.ConstructorArguments[0].Value is { } val)
            {
                fsharpCoreAssembly = cad.AttributeType.Assembly;
                sourceConstructFlags = Convert.ToInt32(val, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
        }

        fsharpCoreAssembly = null;
        sourceConstructFlags = 0;
        return false;
    }

    [RequiresUnreferencedCode("Reflects over FSharp.Core methods.")]
    private static MethodInfo FindMethod(Type type, string name, int paramCount)
    {
        MethodInfo[] methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static);
        for (int i = 0; i < methods.Length; i++)
        {
            if (string.Equals(methods[i].Name, name, StringComparison.Ordinal) &&
                methods[i].GetParameters().Length == paramCount)
            {
                return methods[i];
            }
        }
        throw new MissingMethodException(type.FullName, name);
    }
}
