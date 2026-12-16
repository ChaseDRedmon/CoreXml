using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace SystemTextXml.TestSupport;

internal static class AsyncMetadataInspector
{
    private const int RuntimeAsyncFlagBits = 0x2000;

    internal sealed record Summary(
        int RuntimeAsyncMethodCount,
        int CompilerAsyncStateMachineCount,
        int AsyncIteratorStateMachineCount,
        int BoolTaskConfigureAwaitCount,
        int OptionsTaskConfigureAwaitCount,
        IReadOnlyList<string> BoolTaskConfigureAwaitEntries);

    internal static Summary InspectFile(string assemblyPath)
    {
        using FileStream stream = File.OpenRead(assemblyPath);
        return InspectStream(stream);
    }

    internal static Summary InspectBytes(byte[] peBytes)
    {
        using var stream = new MemoryStream(peBytes, writable: false);
        return InspectStream(stream);
    }

    internal static Summary InspectStream(Stream stream)
    {
        using var peReader = new PEReader(stream);
        MetadataReader reader = peReader.GetMetadataReader();

        int runtimeAsyncMethodCount = 0;
        int compilerAsyncStateMachineCount = 0;
        int asyncIteratorStateMachineCount = 0;

        foreach (MethodDefinitionHandle methodHandle in reader.MethodDefinitions)
        {
            MethodDefinition method = reader.GetMethodDefinition(methodHandle);
            if (((int)method.ImplAttributes & RuntimeAsyncFlagBits) != 0)
                runtimeAsyncMethodCount++;

            foreach (CustomAttributeHandle attrHandle in method.GetCustomAttributes())
            {
                CustomAttribute attr = reader.GetCustomAttribute(attrHandle);
                string? attrName = GetCustomAttributeTypeName(reader, attr);
                if (string.Equals(attrName, "AsyncStateMachineAttribute", StringComparison.Ordinal))
                    compilerAsyncStateMachineCount++;
                else if (string.Equals(attrName, "AsyncIteratorStateMachineAttribute", StringComparison.Ordinal))
                    asyncIteratorStateMachineCount++;
            }
        }

        int boolCount = 0;
        int optionsCount = 0;
        var boolEntries = new List<string>();

        foreach (MemberReferenceHandle handle in reader.MemberReferences)
        {
            MemberReference memberRef = reader.GetMemberReference(handle);
            if (memberRef.GetKind() != MemberReferenceKind.Method ||
                !string.Equals(reader.GetString(memberRef.Name), "ConfigureAwait", StringComparison.Ordinal))
                continue;

            string? targetType = null;
            if (memberRef.Parent.Kind == HandleKind.TypeReference)
            {
                TypeReference typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                if (string.Equals(reader.GetString(typeRef.Namespace), "System.Threading.Tasks", StringComparison.Ordinal) &&
                    string.Equals(reader.GetString(typeRef.Name), "Task", StringComparison.Ordinal))
                {
                    targetType = "System.Threading.Tasks.Task";
                }
            }
            else if (memberRef.Parent.Kind == HandleKind.TypeSpecification)
            {
                TypeSpecification typeSpec = reader.GetTypeSpecification((TypeSpecificationHandle)memberRef.Parent);
                string decoded = typeSpec.DecodeSignature(TypeNameProvider.Instance, genericContext: null);
                if (decoded.StartsWith("System.Threading.Tasks.Task`1<", StringComparison.Ordinal) && decoded.EndsWith('>'))
                    targetType = decoded;
            }

            if (targetType is null)
                continue;

            MethodSignature<string> signature = memberRef.DecodeMethodSignature(TypeNameProvider.Instance, genericContext: null);
            if (signature.ParameterTypes.Length != 1)
                continue;

            string parameterType = signature.ParameterTypes[0];
            if (string.Equals(parameterType, "System.Boolean", StringComparison.Ordinal))
            {
                boolCount++;
                boolEntries.Add($"{targetType}::ConfigureAwait({parameterType})");
            }
            else if (string.Equals(parameterType, "System.Threading.Tasks.ConfigureAwaitOptions", StringComparison.Ordinal))
            {
                optionsCount++;
            }
        }

        return new Summary(
            runtimeAsyncMethodCount,
            compilerAsyncStateMachineCount,
            asyncIteratorStateMachineCount,
            boolCount,
            optionsCount,
            boolEntries);
    }

    private static string? GetCustomAttributeTypeName(MetadataReader reader, CustomAttribute attr)
    {
        if (attr.Constructor.Kind == HandleKind.MemberReference)
        {
            MemberReference memberRef = reader.GetMemberReference((MemberReferenceHandle)attr.Constructor);
            if (memberRef.Parent.Kind == HandleKind.TypeReference)
            {
                TypeReference typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
                if (string.Equals(reader.GetString(typeRef.Namespace), "System.Runtime.CompilerServices", StringComparison.Ordinal))
                    return reader.GetString(typeRef.Name);
            }
        }
        else if (attr.Constructor.Kind == HandleKind.MethodDefinition)
        {
            MethodDefinition methodDef = reader.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor);
            TypeDefinition typeDef = reader.GetTypeDefinition(methodDef.GetDeclaringType());
            if (string.Equals(reader.GetString(typeDef.Namespace), "System.Runtime.CompilerServices", StringComparison.Ordinal))
                return reader.GetString(typeDef.Name);
        }

        return null;
    }

    private sealed class TypeNameProvider : ISignatureTypeProvider<string, object?>
    {
        internal static readonly TypeNameProvider Instance = new();

        public string GetArrayType(string elementType, ArrayShape shape) => $"{elementType}[]";
        public string GetByReferenceType(string elementType) => $"{elementType}&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) =>
            $"{genericType}<{string.Join(", ", typeArguments)}>";
        public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";
        public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => $"{elementType}*";
        public string GetSZArrayType(string elementType) => $"{elementType}[]";

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode switch
        {
            PrimitiveTypeCode.Boolean => "System.Boolean",
            PrimitiveTypeCode.Void => "System.Void",
            PrimitiveTypeCode.Int32 => "System.Int32",
            PrimitiveTypeCode.String => "System.String",
            PrimitiveTypeCode.Object => "System.Object",
            _ => typeCode.ToString(),
        };

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            TypeDefinition td = reader.GetTypeDefinition(handle);
            string ns = reader.GetString(td.Namespace);
            string name = reader.GetString(td.Name);
            return ns.Length == 0 ? name : $"{ns}.{name}";
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference tr = reader.GetTypeReference(handle);
            string ns = reader.GetString(tr.Namespace);
            string name = reader.GetString(tr.Name);
            return ns.Length == 0 ? name : $"{ns}.{name}";
        }

        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}
