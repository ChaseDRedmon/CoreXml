using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

string etlx = TraceLog.CreateFromEventPipeDataFile(args[0]);
using var log = new TraceLog(etlx);
Console.Error.WriteLine($"Total {log.EventCount} lost {log.EventsLost}");
if (log.EventsLost > 0) throw new InvalidDataException("Lost trace events.");
long ticks = 0;
foreach (var tick in log.Events.ByEventType<GCAllocationTickTraceData>())
{
    var calls = new List<string>();
    for (var stack = tick.CallStack(); stack != null; stack = stack.Caller)
        calls.Add(stack.CodeAddress.FullMethodName);
    Console.WriteLine(JsonSerializer.Serialize(new { tick.TypeName, tick.ObjectSize, tick.AllocationAmount64, calls }));
    ++ticks;
}
Console.Error.WriteLine($"Allocation ticks {ticks}");
if (ticks == 0) throw new InvalidDataException("No allocation ticks.");
