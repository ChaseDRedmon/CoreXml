using Microsoft.Diagnostics.Tracing;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

using var trace = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args.Single()));
if (trace.EventsLost != 0) throw new InvalidDataException($"Lost {trace.EventsLost} events.");
var groups = new Dictionary<(string Type, long Bytes, string Frame), int>();
int all = 0, writing = 0, closures = 0, enumerators = 0;
foreach (var tick in trace.Events.ByEventType<GCAllocationTickTraceData>())
{
    all++;
    string? method = null;
    for (var s = tick.CallStack(); s is not null; s = s.Caller)
    {
        string frame = s.CodeAddress.FullMethodName ?? "";
        if (frame.Contains("System.Text.Xml.XmlSerializer.WriteElementStreamingAsync(", StringComparison.Ordinal) ||
            frame.Contains("System.Text.Xml.XmlSerializer+<WriteElementStreamingAsync>", StringComparison.Ordinal))
        {
            method = frame.Split('(')[0];
            break;
        }
    }
    if (method is null) continue;
    writing++;
    if (tick.TypeName.StartsWith("<>c__DisplayClass", StringComparison.Ordinal)) closures++;
    if (tick.TypeName.StartsWith("Enumerator[", StringComparison.Ordinal)) enumerators++;
    var key = (tick.TypeName, tick.ObjectSize, method);
    groups[key] = groups.GetValueOrDefault(key) + 1;
}
if (all == 0) throw new InvalidDataException("Empty allocation trace");
Console.WriteLine(JsonSerializer.Serialize(new
{
    trace.EventsLost, all, writing, closures, enumerators,
    ticks = groups.OrderByDescending(g => g.Value).Select(g => new
    {
        g.Key.Type, g.Key.Bytes, g.Key.Frame, Count = g.Value
    })
}, new JsonSerializerOptions { WriteIndented = true }));
