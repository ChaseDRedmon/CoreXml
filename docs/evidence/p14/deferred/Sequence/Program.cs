using System.Diagnostics;
using System.Globalization;
using System.Text.Xml.CoreWCF.Tests;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string mode = args.Single();
const int warm = 256;
const int pairs = 512;
Console.WriteLine("runtime,mode,warm_pairs,pairs,discoveries,http_exchanges,B_per_discovery,discoveries_per_s,p95_pair_ms,gen0,gen1,gen2");
await DeferredDiscoveryTests.WithGateways(mode, supported: true, async gateways =>
{
    async Task ExecutePair()
    {
        var a = await gateways.Send(1, "a");
        var b = await gateways.Send(2, "b");
        if (a.Completion.Task.IsCompleted || b.Completion.Task.IsCompleted) throw new InvalidDataException();
        var (destinationB, resultB) = gateways.Responder.Release(b.MessageId);
        await gateways.Deliver(destinationB, resultB, b.MessageId, "b", "AA");
        var second = await gateways.Initiator.WaitAsync(b, TimeSpan.FromSeconds(5));
        if (second.Id.Extension != "RSP-0002" || a.Completion.Task.IsCompleted) throw new InvalidDataException();
        var (destinationA, resultA) = gateways.Responder.Release(a.MessageId);
        await gateways.Deliver(destinationA, resultA, a.MessageId, "a", "AA");
        var first = await gateways.Initiator.WaitAsync(a, TimeSpan.FromSeconds(5));
        if (first.Id.Extension != "RSP-0001") throw new InvalidDataException();
    }

    for (int i = 0; i < warm; i++) await ExecutePair();
    double[] durations = new double[pairs];
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
    long bytes = GC.GetTotalAllocatedBytes(precise: true);
    long start = Stopwatch.GetTimestamp();
    for (int i = 0; i < pairs; i++)
    {
        long tick = Stopwatch.GetTimestamp();
        await ExecutePair();
        durations[i] = Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
    }
    double wall = Stopwatch.GetElapsedTime(start).TotalSeconds;
    double allocation = (GC.GetTotalAllocatedBytes(precise: true) - bytes) / (double)(pairs * 2);
    int c0 = GC.CollectionCount(0) - g0, c1 = GC.CollectionCount(1) - g1, c2 = GC.CollectionCount(2) - g2;
    if (gateways.Initiator.Received != 2 * (warm + pairs)) throw new InvalidDataException();
    Array.Sort(durations);
    double p95 = durations[(int)Math.Ceiling(pairs * 0.95) - 1];
    Console.WriteLine($"{Environment.Version},{mode},{warm},{pairs},{2 * pairs},{4 * pairs},{allocation:F2},{2 * pairs / wall:F3},{p95:F3},{c0},{c1},{c2}");
});
