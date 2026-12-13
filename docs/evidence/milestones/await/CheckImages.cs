// Check the retained benchmark child assemblies without loading them for execution.
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length != 2)
    throw new ArgumentException("Expected the 24-warmup and 96-warmup output directories.");

Console.WriteLine("target,arm,trial,role,short_sha256,long_sha256,bytes,different_bytes,short_job,long_job,checked_sha256,method_count,il_sha256");
foreach (int n in new[] { 10, 11 })
foreach (var arm in new[] { "bool", "enum" })
foreach (int trial in new[] { 1, 2 })
foreach (var role in new[] { "core", "host" })
{
    string part = n == 10 ? "bin/Release/net10.0" : "1/b";
    string name = role == "core" ? "System.Text.Xml" : "System.Text.Xml.Benchmarks";
    var pair = args.Select(root => Inspect(Path.Combine(root, $"{n}-{arm}-{trial}", "generated", part,
        name + ".dll"), n, name)).ToArray();
    var (a, b) = (pair[0], pair[1]);
    Require(a.Image.AsSpan().SequenceEqual(b.Image) && a.Methods == b.Methods && a.IL == b.IL);
    int changes = a.Original.Zip(b.Original).Count(k => k.First != k.Second);
    Require(n == 11 ? changes == 0 : changes > 0 && changes <= 78 && a.Job != b.Job);
    Console.WriteLine($"{n},{arm},{trial},{role},{Hash(a.Original)},{Hash(b.Original)},{a.Image.Length},{changes},{a.Job},{b.Job},{Hash(a.Image)},{a.Methods},{a.IL}");
}

static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

static void Require(bool condition)
{
    if (!condition) throw new InvalidDataException("Unexpected child assembly identity.");
}

static (byte[] Original, byte[] Image, string Job, int Methods, string IL) Inspect(string path, int n, string name)
{
    var data = File.ReadAllBytes(path);
    var image = data.ToArray();
    using var pe = new PEReader(new MemoryStream(data, writable: false));
    var reader = pe.GetMetadataReader();
    Require(reader.GetString(reader.GetAssemblyDefinition().Name) == name);
    using var il = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var handle in reader.MethodDefinitions)
    {
        var method = reader.GetMethodDefinition(handle);
        il.AppendData(BitConverter.GetBytes(MetadataTokens.GetToken(handle)));
        il.AppendData(BitConverter.GetBytes((int)method.ImplAttributes));
        if (method.RelativeVirtualAddress == 0) continue;
        var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
        il.AppendData(BitConverter.GetBytes(body.Length));
        il.AppendData(body);
    }

    string job = "";
    if (n == 10)
    {
        // Compare every byte except the six documented PE and PDB identity fields.
        // Confirm each value and its location before clearing it in an in-memory copy.
        void Exclude(int offset, byte[] expected)
        {
            var field = image.AsSpan(offset, expected.Length);
            Require(field.SequenceEqual(expected));
            field.Clear();
        }

        var headers = pe.PEHeaders;
        Exclude(headers.CoffHeaderStartOffset + 4, BitConverter.GetBytes(headers.CoffHeader.TimeDateStamp));
        GuidHandle id = reader.GetModuleDefinition().Mvid;
        Require(!id.IsNil && MetadataTokens.GetHeapOffset(id) == 1);
        Exclude(headers.MetadataStartOffset + reader.GetHeapMetadataOffset(HeapIndex.Guid), reader.GetGuid(id).ToByteArray());

        var entries = pe.ReadDebugDirectory();
        var cv = entries.Single(e => e.Type == DebugDirectoryEntryType.CodeView);
        var code = pe.ReadCodeViewDebugDirectoryData(cv);
        Require(headers.TryGetDirectoryOffset(headers.PEHeader!.DebugTableDirectory, out int offset));
        Exclude(offset + 28 * entries.IndexOf(cv) + 4, BitConverter.GetBytes(cv.Stamp));
        Require(data.AsSpan(cv.DataPointer, 4).SequenceEqual("RSDS"u8) && code.Age == 1);
        Exclude(cv.DataPointer + 4, code.Guid.ToByteArray());

        string pdb = code.Path;
        var matches = Regex.Matches(pdb, @"/System\.Text\.Xml\.Benchmarks-Job-([A-Z0-9]{6})-1/obj/");
        Require(matches.Count == 1 && Path.GetFileName(pdb) == name + ".pdb");
        var token = matches[0].Groups[1];
        job = token.Value;
        int prefix = Encoding.UTF8.GetByteCount(pdb.AsSpan(0, token.Index));
        Exclude(cv.DataPointer + 24 + prefix, Encoding.ASCII.GetBytes(job));

        var checksum = entries.Single(e => e.Type == DebugDirectoryEntryType.PdbChecksum);
        var value = pe.ReadPdbChecksumDebugDirectoryData(checksum);
        Require(value.AlgorithmName == "SHA256" && value.Checksum.Length == 32);
        Require(data.AsSpan(checksum.DataPointer, 7).SequenceEqual("SHA256\0"u8));
        Exclude(checksum.DataPointer + 7, value.Checksum.ToArray());
    }
    return (data, image, job, reader.MethodDefinitions.Count, Convert.ToHexStringLower(il.GetHashAndReset()));
}
