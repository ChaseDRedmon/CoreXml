using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

using var log = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args.Single()));
Console.Error.WriteLine($"Total {log.EventCount} lost {log.EventsLost}");
if (log.EventsLost > 0) throw new InvalidDataException("Lost events");
long ticks = 0;
foreach (var e in log.Events.ByEventType<GCAllocationTickTraceData>())
{
    var calls = new List<string>();
    for (var entry = e.CallStack(); entry is not null; entry = entry.Caller)
        calls.Add(entry.CodeAddress.FullMethodName);
    Console.WriteLine(JsonSerializer.Serialize(new { e.TypeName, e.ObjectSize, e.AllocationAmount64, calls }));
    ticks++;
}
Console.Error.WriteLine($"Allocation ticks {ticks}");
if (ticks == 0) throw new InvalidDataException("No allocation ticks");
