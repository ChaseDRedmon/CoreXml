using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace P4Performance;

// Separate from BDN allocation/timing: process-local observations after explicit full collections.
internal static class NestedRetentionProbe
{
    private static readonly string[] Routes = ["native-write", "reflection-write", "default-write", "metadata-write",
        "native-read", "reflection-read", "default-read", "metadata-read"];
    private const int Warmups = 5, Operations = 20, Items = 32768;
    private const string WireHash = "1ED3BF4A1465D0EDF36DBB59BD6C565551F4970885AC0F90C93EB2874D303A7A";

    internal static void Verify(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("--nested-retention-verify takes no additional arguments.");
        foreach (string route in Routes)
        {
            var (fixture, operation, write) = Prepare(route);
            Exercise(fixture, operation, write, Targets(write ? 1 : 5), 0);
        }
        Console.WriteLine("NESTED-RETENTION-VERIFY: 8/8 fixture routes passed (no heap measurements).");
    }

    internal static void Run(string[] args)
    {
        if (args.Length != 1 || !Routes.Contains(args[0], StringComparer.Ordinal))
            throw new ArgumentException("--nested-retention requires exactly one route: " + string.Join(", ", Routes));
        string route = args[0];
        var (fixture, operation, write) = Prepare(route);
        string[] slots = write ? ["bytes"] : ["root", "firstItem", "lastItem", "firstCode", "lastCode"];
        int stride = slots.Length;
        // All weak handles and counters exist at the baseline; outputs do not become strong roots.
        var warmTargets = Targets(Warmups * stride);
        var targets = Targets(Operations * stride);
        var warmAlive = new int[stride];
        var alive = new int[stride];
        for (int i = 0; i < Warmups; i++) Exercise(fixture, operation, write, warmTargets, i * stride);
        HeapObservation baseline = Collect();
        CountAlive(warmTargets, warmAlive);
        for (int i = 0; i < Operations; i++) Exercise(fixture, operation, write, targets, i * stride);
        HeapObservation after = Collect();
        CountAlive(targets, alive);
        if (after.Index <= baseline.Index || after.Gen2Collections <= baseline.Gen2Collections)
            throw new InvalidOperationException("Missing second full collection observation.");
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(fixture.Wire)), WireHash, StringComparison.Ordinal))
            throw new InvalidOperationException("Nested input changed.");
        // Keep the fixture, selected cached backend, and tracking storage alive over both observations.
        GC.KeepAlive(fixture); GC.KeepAlive(operation); GC.KeepAlive(warmTargets); GC.KeepAlive(targets);
        var assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic &&
            a.GetName().Name is string name && (string.Equals(name, "System.Text.Xml", StringComparison.Ordinal) || string.Equals(name, "System.Text.Xml.Benchmarks", StringComparison.Ordinal) ||
string.Equals(name, "System.Private.Xml", StringComparison.Ordinal) || name.StartsWith("System.Xml.", StringComparison.Ordinal)))
            .Select(a => new { Name = a.GetName().Name, Path = a.Location, Mvid = a.ManifestModule.ModuleVersionId,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location))) }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Profile = "process-fresh-nested-post-full-gc-v1", Route = route, ProcessId = Environment.ProcessId,
            Items, WireBytes = fixture.Wire.Length, WireSha256 = WireHash, Warmups, Operations, Slots = slots,
            WarmAlive = warmAlive, Alive = alive, Baseline = baseline, After = after,
            EstimatedManagedDeltaBytes = after.EstimatedManagedBytes - baseline.EstimatedManagedBytes,
            Valid = true, Framework = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
            AssembliesAfterOperation = assemblies
        }));
    }

    private static (NestedBench Fixture, Func<object> Operation, bool Write) Prepare(string route)
    {
        var fixture = new NestedBench { Items = Items };
        fixture.PrepareFixture(route[..route.IndexOf('-')]);
        if (fixture.Wire.Length != 2632314 || !string.Equals(Convert.ToHexString(SHA256.HashData(fixture.Wire)), WireHash, StringComparison.Ordinal))
            throw new InvalidOperationException("Wrong nested fixture.");
        Func<object> operation = route switch
        {
            "native-write" => fixture.NativeWrite, "native-read" => fixture.NativeRead,
            "reflection-write" => fixture.ReflectionWrite, "reflection-read" => fixture.ReflectionRead,
            "default-write" => fixture.GeneratedDefaultWrite, "default-read" => fixture.GeneratedDefaultRead,
            "metadata-write" => fixture.GeneratedMetadataWrite, "metadata-read" => fixture.GeneratedMetadataRead,
            _ => throw new ArgumentException("Unsupported route.", nameof(route))
        };
        return (fixture, operation, route.EndsWith("-write", StringComparison.Ordinal));
    }

    private static WeakReference<object>[] Targets(int count)
    {
        var references = new WeakReference<object>[count];
        for (int i = 0; i < count; i++) references[i] = new WeakReference<object>(null!);
        return references;
    }

    // Never return or retain a strong output reference in the caller during collection.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Exercise(NestedBench fixture, Func<object> operation, bool write,
        WeakReference<object>[] targets, int offset)
    {
        object result = operation();
        if (write)
        {
            if (result is not byte[] bytes || !bytes.AsSpan().SequenceEqual(fixture.Wire))
                throw new InvalidOperationException("Nested output literal mismatch.");
        }
        else
        {
            var order = (Order)result;
            fixture.CheckValue(order);
            Track(targets[offset + 1], order.Items[0]); Track(targets[offset + 2], order.Items[^1]);
            Track(targets[offset + 3], order.Items[0].Code); Track(targets[offset + 4], order.Items[^1].Code);
        }
        Track(targets[offset], result);
        GC.KeepAlive(result);
    }

    private static void Track(WeakReference<object> reference, object target)
    {
        reference.SetTarget(target);
        if (!reference.TryGetTarget(out object? tracked) || !ReferenceEquals(tracked, target))
            throw new InvalidOperationException("Missing weak output witness.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CountAlive(WeakReference<object>[] targets, int[] counts)
    {
        for (int i = 0; i < targets.Length; i++)
            if (targets[i].TryGetTarget(out _)) counts[i % counts.Length]++;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct HeapObservation(long Index, int Gen2Collections, long EstimatedManagedBytes,
        long HeapSizeBytes, long FragmentedBytes, long TotalCommittedBytes);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static HeapObservation Collect()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        if (info.Generation != 2 || info.Index <= 0 || info.Concurrent)
            throw new InvalidOperationException("Missing full blocking collection.");
        return new(info.Index, GC.CollectionCount(2), GC.GetTotalMemory(false),
            info.HeapSizeBytes, info.FragmentedBytes, info.TotalCommittedBytes);
    }
}
