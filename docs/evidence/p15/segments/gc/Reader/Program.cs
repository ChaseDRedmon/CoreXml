using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

if (args.Length != 1) throw new ArgumentException("Expected one .nettrace file.");
using var trace = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0]));
if (trace.EventsLost != 0) throw new InvalidDataException("Lost trace events.");

// Capture scalar values in the loop, as trace records can be reused.
var starts = new List<(int Number, int Depth, int Reason, string Name, string Kind)>();
var histories = new List<(long Budget, long Before, long After, long Live, long Fragmentation)>();
var heaps = new List<(long Loh, long Promoted)>();
var large = new Dictionary<(string Type, long Bytes, string Site), int>();
int allocations = 0;
foreach (var e in trace.Events)
{
    switch (e)
    {
        case GCStartTraceData start:
            starts.Add((start.Count, start.Depth, (int)start.Reason, start.Reason.ToString(), start.Type.ToString()));
            break;
        case GCPerHeapHistoryTraceData history when history.NumGenerations > (int)Gens.GenLargeObj:
            var data = history.GenData(Gens.GenLargeObj);
            histories.Add((data.Budget, data.SizeBefore, data.SizeAfter, data.ObjSizeAfter, data.Fragmentation));
            break;
        case GCHeapStatsTraceData heap:
            heaps.Add((heap.GenerationSize3, heap.TotalPromotedSize3));
            break;
        case GCAllocationTickTraceData tick:
            allocations++;
            if (tick.ObjectSize < 85_000) break;
            string site = "(no serializer frame)";
            for (var s = tick.CallStack(); s is not null; s = s.Caller)
            {
                string method = (s.CodeAddress.FullMethodName ?? "").Split('(')[0];
                if (!method.StartsWith("System.Text.Xml.XmlSerializer", StringComparison.Ordinal)) continue;
                site = method;
                break;
            }
            var key = (tick.TypeName, tick.ObjectSize, site);
            large[key] = large.GetValueOrDefault(key) + 1;
            break;
    }
}

static object Distribution(IEnumerable<long> values)
{
    var all = values.Order().ToArray();
    if (all.Length == 0) return new { Count = 0 };
    return new
    {
        Count = all.Length,
        Min = all[0],
        P25 = all[all.Length / 4],
        Median = all[all.Length / 2],
        P75 = all[all.Length * 3 / 4],
        Max = all[^1],
    };
}
if (allocations == 0 || starts.Count == 0 || heaps.Count == 0 || !starts.Any(x => x.Depth == 2))
    throw new InvalidDataException("No GC evidence.");
if (histories.Count == 0 || !histories.Any(h => h.Budget > 0))
    throw new InvalidDataException("No usable per-heap budget events.");
if (large.Count == 0 || !large.Keys.Any(k => k.Type == "System.String" &&
    k.Bytes >= 2_000_000 && k.Site.StartsWith("System.Text.Xml.XmlSerializer", StringComparison.Ordinal)))
    throw new InvalidDataException("No resolved serializer frame for a large string.");
Console.WriteLine(JsonSerializer.Serialize(new
{
    trace.EventsLost, AllocationTicks = allocations, Collections = starts.Count,
    Reasons = starts.GroupBy(x => (x.Depth, x.Reason, x.Name, x.Kind)).Select(g => new
    {
        g.Key.Depth, g.Key.Reason, g.Key.Name, g.Key.Kind, Count = g.Count(),
    }),
    History = new
    {
        Budget = Distribution(histories.Select(x => x.Budget)),
        Before = Distribution(histories.Select(x => x.Before)),
        After = Distribution(histories.Select(x => x.After)),
        Live = Distribution(histories.Select(x => x.Live)),
        Fragmentation = Distribution(histories.Select(x => x.Fragmentation)),
    },
    HeapStats = new
    {
        Loh = Distribution(heaps.Select(x => x.Loh)),
        Promoted = Distribution(heaps.Select(x => x.Promoted)),
    },
    LargeTicks = large.OrderByDescending(pair => pair.Value).Select(pair => new
    {
        pair.Key.Type, pair.Key.Bytes, pair.Key.Site, Count = pair.Value,
    }),
}, new JsonSerializerOptions { WriteIndented = true }));
