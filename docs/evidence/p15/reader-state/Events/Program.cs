using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

if (args.Length != 1) throw new ArgumentException("Expected one trace.");
using var log = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0]));
if (log.EventsLost != 0) throw new InvalidDataException("Dropped trace events.");

var groups = new Dictionary<(string Type, long Bytes, string Site), int>();
int ticks = 0;
foreach (var e in log.Events.ByEventType<GCAllocationTickTraceData>())
{
    string? method = null;
    for (var entry = e.CallStack(); entry is not null; entry = entry.Caller)
    {
        string name = (entry.CodeAddress.FullMethodName ?? "").Split('(')[0];
        if (name.StartsWith("System.Text.Xml.", StringComparison.Ordinal) ||
            name.StartsWith("System.Net.Http.Xml.", StringComparison.Ordinal) ||
            name.StartsWith("System.IO.Pipelines.", StringComparison.Ordinal))
        {
            method = name;
            break;
        }
    }
    ticks++;
    var key = (e.TypeName, e.ObjectSize, method ?? "(no matching frame)");
    groups[key] = groups.GetValueOrDefault(key) + 1;
}
if (ticks == 0 || !groups.Keys.Any(k => k.Site.StartsWith("System.Text.Xml.", StringComparison.Ordinal)))
    throw new InvalidDataException("No resolved serializer allocations.");
Console.WriteLine(JsonSerializer.Serialize(new
{
    log.EventsLost, ticks,
    sites = groups.OrderByDescending(pair => pair.Value).Select(k => new
    {
        k.Key.Type, k.Key.Bytes, k.Key.Site, Count = k.Value
    })
}, new JsonSerializerOptions { WriteIndented = true }));
