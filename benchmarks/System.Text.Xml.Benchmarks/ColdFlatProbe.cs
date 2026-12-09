using System.Diagnostics;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using NativeSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace P4Performance;

// This profile is separate from BDN: no setup or diagnoser may call the target before timing.
internal static class ColdFlatProbe
{
    private static readonly string[] Routes = ["native-write", "reflection-write", "default-write", "metadata-write",
        "native-read", "reflection-read", "default-read", "metadata-read"];
    private const string Literal = "<Flat><Id>42</Id><Name>Ω &amp; Co</Name><Active>true</Active></Flat>";

    internal static void Verify(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("--cold-flat-verify takes no additional arguments.");
        byte[] wire = Encoding.UTF8.GetBytes(Literal);
        var sample = CreateSample();
        foreach (string route in Routes) Validate(route, Execute(route, sample, wire), wire);
        Console.WriteLine("COLD-FLAT-VERIFY: 8/8 fixture routes passed (no timings).");
    }

    internal static void Run(string[] args)
    {
        if (args.Length != 1 || !Routes.Contains(args[0], StringComparer.Ordinal))
            throw new ArgumentException("--cold-flat requires exactly one route: " + string.Join(", ", Routes));
        string route = args[0];
        byte[] wire = Encoding.UTF8.GetBytes(Literal);
        var sample = CreateSample();
        long frequency = Stopwatch.Frequency;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        object result = Execute(route, sample, wire);
        long elapsed = Stopwatch.GetTimestamp() - start;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        // Validate the retained first result, never repeat the operation for an oracle.
        Validate(route, result, wire);
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic &&
            a.GetName().Name is string name && (string.Equals(name, "System.Text.Xml", StringComparison.Ordinal) || string.Equals(name, "System.Text.Xml.Benchmarks", StringComparison.Ordinal) ||
string.Equals(name, "System.Private.Xml", StringComparison.Ordinal) || name.StartsWith("System.Xml.", StringComparison.Ordinal)))
            .Select(a => new { Name = a.GetName().Name, Path = a.Location, Mvid = a.ManifestModule.ModuleVersionId,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location))) }).ToArray();
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            Profile = "process-fresh-flat-first-operation-v1", Route = route, ProcessId = Environment.ProcessId,
            WireBytes = wire.Length, WireSha256 = Convert.ToHexString(SHA256.HashData(wire)),
            ElapsedTicks = elapsed, StopwatchFrequency = frequency, CallingThreadAllocatedBytes = allocated,
            Valid = true, Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
            ReadyToRun = Environment.GetEnvironmentVariable("DOTNET_ReadyToRun"),
            TieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
            ComPlusReadyToRun = Environment.GetEnvironmentVariable("COMPlus_ReadyToRun"),
            ComPlusTieredCompilation = Environment.GetEnvironmentVariable("COMPlus_TieredCompilation"),
            AssembliesAfterOperation = assemblies
        }));
    }

    private static Flat CreateSample() => new() { Id = 42, Name = "Ω & Co", Active = true };

    private static void Validate(string route, object result, byte[] wire)
    {
        if (route.EndsWith("-write", StringComparison.Ordinal))
        {
            if (result is byte[] bytes && bytes.AsSpan().SequenceEqual(wire)) return;
        }
        else if (result is Flat flat && (flat.Id, flat.Name, flat.Active) == (42, "Ω & Co", true)) return;
        throw new InvalidOperationException($"{route}: first-operation literal/value mismatch.");
    }

    // Enter the operation only after the timestamp. No earlier serializer/context construction,
    // shared preflight, or handler discovery in this process. Includes fresh operation setup.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Execute(string route, Flat sample, byte[] wire) => route switch
    {
        "native-write" => Native(sample, wire, true), "native-read" => Native(sample, wire, false),
        "reflection-write" => Reflection(sample, wire, true), "reflection-read" => Reflection(sample, wire, false),
        "default-write" => Default(sample, wire, true), "default-read" => Default(sample, wire, false),
        "metadata-write" => Metadata(sample, wire, true), "metadata-read" => Metadata(sample, wire, false),
        _ => throw new ArgumentException("Unsupported route.", nameof(route))
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Native(Flat sample, byte[] wire, bool write)
    {
        var serializer = new NativeSerializer(typeof(Flat));
        if (!write)
        {
            using var input = new MemoryStream(wire, writable: false);
#pragma warning disable CA5369 // Benchmark intentionally measures native System.Xml.Serialization.XmlSerializer.Deserialize(Stream).
            return serializer.Deserialize(input)!;
#pragma warning restore CA5369
        }
        using var output = new MemoryStream();
        var namespaces = new System.Xml.Serialization.XmlSerializerNamespaces();
        namespaces.Add("", "");
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false, true), OmitXmlDeclaration = true, Indent = false,
            CloseOutput = false, CheckCharacters = true, NewLineHandling = NewLineHandling.Entitize,
            ConformanceLevel = ConformanceLevel.Document
        })) serializer.Serialize(writer, sample, namespaces);
        return output.ToArray();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Reflection(Flat sample, byte[] wire, bool write)
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        return write ? StxSerializer.SerializeToUtf8Bytes(sample, options) : StxSerializer.Deserialize<Flat>(wire.AsSpan(), options)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Default(Flat sample, byte[] wire, bool write)
    {
        var context = new DefaultContext();
        return write ? StxSerializer.SerializeToUtf8Bytes(sample, context) : StxSerializer.Deserialize<Flat>(wire.AsSpan(), context)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Metadata(Flat sample, byte[] wire, bool write)
    {
        var context = new MetadataContext();
        return write ? StxSerializer.SerializeToUtf8Bytes(sample, context) : StxSerializer.Deserialize<Flat>(wire.AsSpan(), context)!;
    }
}
