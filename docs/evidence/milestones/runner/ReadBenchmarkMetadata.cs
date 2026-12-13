using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length < 2 || args[0] is not ("on" or "off")) throw new ArgumentException("on/off then assembly paths");
foreach (string path in args.Skip(1))
{
    using var file = File.OpenRead(path);
    var digest = Convert.ToHexString(SHA256.HashData(file));
    file.Position = 0;
    using var pe = new PEReader(file);
    var reader = pe.GetMetadataReader();
    var methods = reader.MethodDefinitions.Select(reader.GetMethodDefinition)
        .Where(m => ((int)m.ImplAttributes & 0x2000) != 0).Select(m => reader.GetString(m.Name)).ToArray();
    string name = reader.GetString(reader.GetAssemblyDefinition().Name);
    if ((methods.Length > 0) != (args[0] == "on")) throw new InvalidOperationException($"Unexpected async flags {name} {methods.Length}");
    using var buffer = new MemoryStream();
    using (var writer = new Utf8JsonWriter(buffer))
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("sha256", digest);
        writer.WriteNumber("count", methods.Length);
        writer.WriteStartArray("methods");
        foreach (var method in methods) writer.WriteStringValue(method);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
    Console.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
}
