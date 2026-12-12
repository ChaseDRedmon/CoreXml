using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

var etlx = TraceLog.CreateFromEventPipeDataFile(args[0]);
using var log = new TraceLog(etlx);
Console.Error.WriteLine($"Total {log.EventCount} lost {log.EventsLost}");
if (log.EventsLost > 0) throw new Exception("Lost events");
long ticks = 0;
foreach (var e in log.Events.ByEventType<GCAllocationTickTraceData>())
{
    var stack = e.CallStack();
    var calls = new List<string>();
    while (stack != null)
    {
        calls.Add(stack.CodeAddress.FullMethodName);
        stack = stack.Caller;
    }
    Console.WriteLine(JsonSerializer.Serialize(new { e.TypeName, e.ObjectSize, e.AllocationAmount64, calls }));
    ticks++;
}
Console.Error.WriteLine($"Allocation ticks {ticks}");
if (ticks == 0) throw new Exception("No allocation ticks");
