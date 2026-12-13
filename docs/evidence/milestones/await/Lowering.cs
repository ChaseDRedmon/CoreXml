// Read metadata only. No product assembly is loaded for execution.
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

// With eight file arguments inspect the benchmark children in runtime, trial, bool/enum order.
if (args.Length is not (2 or 8)) throw new ArgumentException("Supply two build roots or eight child DLL paths.");
Console.WriteLine("arm,config,target,library,sha256,definitions,async_flags,state_machines,iterators,method_identity_sha256,task_bool_refs,task_option_refs");
IEnumerable<(string, string, string, string[])> Pairs()
{
    string[] targets = ["net10.0", "net11.0"];
    if (args.Length == 8)
    {
        for (int i = 0; i < 8; i += 2)
            yield return ("Release", targets[i / 4], "System.Text.Xml", args[i..(i + 2)]);
        yield break;
    }
    foreach (string config in new[] { "Debug", "Release" })
    foreach (string target in targets)
    foreach (string library in new[] { "System.Text.Xml", "System.Net.Http.Xml", "System.Text.Xml.AspNetCore",
                                       target == "net10.0" ? "System.Text.Xml.Json" : "System.Text.Xml.Compression" })
        yield return (config, target, library, args.Select(root =>
            Path.Combine(root, "src", library, "bin", config, target, library + ".dll")).ToArray());
}

foreach (var (config, target, library, files) in Pairs())
{
    string? before = null;
    for (int arm = 0; arm < files.Length; arm++)
    {
        string path = files[arm];
        using var file = File.OpenRead(path);
        string digest = Convert.ToHexStringLower(SHA256.HashData(file));
        file.Position = 0;
        using var pe = new PEReader(file);
        var reader = pe.GetMetadataReader();
        if (reader.GetString(reader.GetAssemblyDefinition().Name) != library) throw new InvalidDataException(path);
        int asyncFlags = 0, machines = 0, iterators = 0;
        var ids = new StringBuilder();
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            var owner = reader.GetTypeDefinition(method.GetDeclaringType());
            bool flag = ((int)method.ImplAttributes & 0x2000) != 0;
            bool state = false, iterator = false;
            foreach (var h in method.GetCustomAttributes())
            {
                var ctor = reader.GetCustomAttribute(h).Constructor;
                if (ctor.Kind != HandleKind.MemberReference) continue;
                var parent = reader.GetMemberReference((MemberReferenceHandle)ctor).Parent;
                if (parent.Kind != HandleKind.TypeReference) continue;
                var reference = reader.GetTypeReference((TypeReferenceHandle)parent);
                if (reader.GetString(reference.Namespace) != "System.Runtime.CompilerServices") continue;
                state |= reader.GetString(reference.Name) == "AsyncStateMachineAttribute";
                iterator |= reader.GetString(reference.Name) == "AsyncIteratorStateMachineAttribute";
            }
            if (flag) asyncFlags++;
            if (state) machines++;
            if (iterator) iterators++;
            ids.Append($"{MetadataTokens.GetRowNumber(handle)} {MetadataTokens.GetRowNumber(method.GetDeclaringType())} ");
            ids.Append($"{reader.GetString(owner.Namespace)}.{reader.GetString(owner.Name)}.{reader.GetString(method.Name)} ");
            ids.Append($"{flag} {state} {iterator}\n");
        }
        var identity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ids.ToString())));
        if (arm == 0) before = identity;
        else if (before != identity) throw new InvalidDataException($"Lowering changed in {path}");

        // Count distinct overload references. Repeated calls can share a single member reference.
        int boolRefs = 0, optionRefs = 0;
        foreach (var h in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(h);
            if (reader.GetString(member.Name) != "ConfigureAwait") continue;
            var parent = member.Parent;
            if (parent.Kind == HandleKind.TypeSpecification)
            {
                var spec = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
                Require(spec.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance);
                Require(spec.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle);
                parent = spec.ReadTypeHandle();
            }
            Require(parent.Kind == HandleKind.TypeReference);
            var receiver = reader.GetTypeReference((TypeReferenceHandle)parent);
            if (reader.GetString(receiver.Namespace) != "System.Threading.Tasks" ||
                reader.GetString(receiver.Name) is not ("Task" or "Task`1")) continue;
            var sig = reader.GetBlobReader(member.Signature);
            Require(sig.ReadSignatureHeader().IsInstance && sig.ReadCompressedInteger() == 1);
            bool generic = reader.GetString(receiver.Name) == "Task`1";
            if (generic) Require(sig.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance);
            Require(sig.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle);
            sig.ReadTypeHandle();
            if (generic)
            {
                Require(sig.ReadCompressedInteger() == 1);
                Require(sig.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeParameter);
                Require(sig.ReadCompressedInteger() == 0);
            }
            var arg = sig.ReadSignatureTypeCode();
            if (arg == SignatureTypeCode.Boolean) boolRefs++;
            else
            {
                Require(arg == SignatureTypeCode.TypeHandle);
                var type = reader.GetTypeReference((TypeReferenceHandle)sig.ReadTypeHandle());
                Require(reader.GetString(type.Namespace) == "System.Threading.Tasks");
                Require(reader.GetString(type.Name) == "ConfigureAwaitOptions");
                optionRefs++;
            }
            Require(sig.RemainingBytes == 0);
            void Require(bool ok)
            {
                if (!ok) throw new InvalidDataException($"{path} {Convert.ToHexString(reader.GetBlobBytes(member.Signature))}");
            }
        }
        if (arm == 0 ? boolRefs == 0 || optionRefs != 0 : boolRefs != 0 || optionRefs == 0)
            throw new InvalidDataException($"Unexpected ConfigureAwait overloads in {path}, {boolRefs}, {optionRefs}");
        string label = arm == 0 ? "bool" : "enum";
        Console.WriteLine($"{label},{config},{target},{library},{digest},{reader.MethodDefinitions.Count},{asyncFlags},{machines},{iterators},{identity},{boolRefs},{optionRefs}");
    }
}
