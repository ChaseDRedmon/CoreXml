using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length == 0) throw new ArgumentException("Expected assembly paths.");
foreach (string path in args)
{
    using var file = File.OpenRead(path);
    var digest = Convert.ToHexString(SHA256.HashData(file));
    file.Position = 0;
    using var pe = new PEReader(file);
    var reader = pe.GetMetadataReader();
    var methods = reader.MethodDefinitions.Select(reader.GetMethodDefinition)
        .Where(m => ((int)m.ImplAttributes & 0x2000) != 0).Select(m => reader.GetString(m.Name)).ToArray();
    using var ilHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var handle in reader.MethodDefinitions)
    {
        var method = reader.GetMethodDefinition(handle);
        ilHash.AppendData(System.Text.Encoding.UTF8.GetBytes(reader.GetString(method.Name)));
        ilHash.AppendData(BitConverter.GetBytes((int)method.ImplAttributes));
        if (method.RelativeVirtualAddress == 0) continue;
        var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
        ilHash.AppendData(BitConverter.GetBytes(il.Length));
        ilHash.AppendData(il);
    }
    string name = reader.GetString(reader.GetAssemblyDefinition().Name);
    using var buffer = new MemoryStream();
    using (var writer = new Utf8JsonWriter(buffer))
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("sha256", digest);
        writer.WriteString("methodIL", Convert.ToHexString(ilHash.GetHashAndReset()));
        writer.WriteNumber("definitions", reader.MethodDefinitions.Count);
        writer.WriteNumber("count", methods.Length);
        writer.WriteStartArray("methods");
        foreach (var method in methods) writer.WriteStringValue(method);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
    Console.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
}
