using System.Diagnostics;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace P4Performance;

// Process-fresh first operation, separate from warm BDN and post-GC observations.
internal static class ColdNestedProbe
{
    private static readonly string[] Routes = ["native-write", "reflection-write", "default-write", "metadata-write",
        "native-read", "reflection-read", "default-read", "metadata-read"];
    private static readonly int[] Sizes = [10, 256];

    internal static void Verify(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("--cold-nested-verify takes no additional arguments.");
        foreach (int items in Sizes)
        foreach (string route in Routes)
        {
            var fixture = Prepare(items);
            bool write = route.EndsWith("-write", StringComparison.Ordinal);
            Validate(fixture, write, Execute(route, route[..route.IndexOf('-')], write, fixture));
        }
        Console.WriteLine("COLD-NESTED-VERIFY: 16/16 fixture routes passed (no timings).");
    }

    internal static void Run(string[] args)
    {
        if (args.Length != 2 || !Routes.Contains(args[0], StringComparer.Ordinal) ||
            !int.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out int items) || !Sizes.Contains(items))
            throw new ArgumentException("--cold-nested requires a route and item count 10 or 256.");
        string route = args[0], backend = route[..route.IndexOf('-')];
        bool write = route.EndsWith("-write", StringComparison.Ordinal);
        var fixture = Prepare(items); // Literal/model preparation only, no serializer/context setup.
        long frequency = Stopwatch.Frequency;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        object result = Execute(route, backend, write, fixture);
        long elapsed = Stopwatch.GetTimestamp() - start;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Validate(fixture, write, result); // Check the retained first result, not a repeated operation.
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic &&
            a.GetName().Name is string name && (string.Equals(name, "System.Text.Xml", StringComparison.Ordinal) || string.Equals(name, "System.Text.Xml.Benchmarks", StringComparison.Ordinal) ||
string.Equals(name, "System.Private.Xml", StringComparison.Ordinal) || string.Equals(name, "System.Private.CoreLib", StringComparison.Ordinal) || name.StartsWith("System.Xml.", StringComparison.Ordinal)))
            .Select(a => new { Name = a.GetName().Name, Path = a.Location, Mvid = a.ManifestModule.ModuleVersionId,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location))) }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Profile = "process-fresh-nested-first-operation-v1", Route = route, Items = items, ProcessId = Environment.ProcessId,
            WireBytes = fixture.Wire.Length, WireSha256 = Convert.ToHexString(SHA256.HashData(fixture.Wire)),
            ElapsedTicks = elapsed, StopwatchFrequency = frequency, CallingThreadAllocatedBytes = allocated,
            Valid = true, Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
            ReadyToRun = Environment.GetEnvironmentVariable("DOTNET_ReadyToRun"), TieredCompilation = Environment.GetEnvironmentVariable("DOTNET_TieredCompilation"),
            ComPlusReadyToRun = Environment.GetEnvironmentVariable("COMPlus_ReadyToRun"), ComPlusTieredCompilation = Environment.GetEnvironmentVariable("COMPlus_TieredCompilation"),
            AssembliesAfterOperation = assemblies
        }));
    }

    private static NestedBench Prepare(int items)
    {
        var fixture = new NestedBench { Items = items };
        fixture.PrepareInput();
        CheckWire(fixture);
        return fixture;
    }

    private static void CheckWire(NestedBench fixture)
    {
        var expected = fixture.Items == 10
            ? (908, "D60DA6847725B6662AAE78D9CBFC350B617F339EEBA3496794603CA0A07EFECA")
            : (19814, "38F678680739ADD52851C2BCB43B319E0A95BACDF7FB558E9BBA6F448E2337EB");
        if ((fixture.Wire.Length, Convert.ToHexString(SHA256.HashData(fixture.Wire))) != expected)
            throw new InvalidOperationException("Nested cold literal identity mismatch.");
    }

    private static void Validate(NestedBench fixture, bool write, object result)
    {
        CheckWire(fixture);
        if (write)
        {
            if (result is not byte[] bytes || !bytes.AsSpan().SequenceEqual(fixture.Wire))
                throw new InvalidOperationException("Nested cold write literal mismatch.");
        }
        else fixture.CheckValue((Order)result);
    }

    // Only the selected cached backend is constructed inside the first-operation window.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Execute(string route, string backend, bool write, NestedBench fixture)
    {
        fixture.PrepareBackend(backend, initializeWriter: write);
        return route switch
        {
            "native-write" => fixture.NativeWrite(), "native-read" => fixture.NativeRead(),
            "reflection-write" => fixture.ReflectionWrite(), "reflection-read" => fixture.ReflectionRead(),
            "default-write" => fixture.GeneratedDefaultWrite(), "default-read" => fixture.GeneratedDefaultRead(),
            "metadata-write" => fixture.GeneratedMetadataWrite(), "metadata-read" => fixture.GeneratedMetadataRead(),
            _ => throw new ArgumentException("Unsupported route.", nameof(route))
        };
    }
}
