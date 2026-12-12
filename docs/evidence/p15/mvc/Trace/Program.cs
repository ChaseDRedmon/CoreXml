using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

using var log = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args.Single()));
Console.Error.WriteLine($"Total {log.EventCount} lost {log.EventsLost}");
if (log.EventsLost != 0) throw new InvalidDataException("Lost trace events");
int active = -1, done = 0;
var counts = new Dictionary<(int sample, string kind, string type, long size, string stack), int>();
void Record(string kind, string type, long size, string stack)
{
    var key = (active, kind, type, size, stack);
    counts[key] = counts.GetValueOrDefault(key) + 1;
}
foreach (var e in log.Events)
{
    if (e.ProviderName == "XmlMvcIntervals")
    {
        if ((int)e.ID == 1 && active == -1 && (int)e.PayloadValue(0) == done)
            active = done;
        else if ((int)e.ID == 2 && active == done && (int)e.PayloadValue(0) == active)
        {
            active = -1;
            done++;
        }
        else throw new InvalidDataException(e.ToString());
        continue;
    }
    if (active < 0) continue;
    if (e.ProviderName == "System.Buffers.ArrayPoolEventSource" && (int)e.ID is 2 or 4 or 6)
    {
        Record(e.EventName, "buffer", Convert.ToInt64(e.PayloadValue(1)), "");
    }
    else if (e is GCAllocationTickTraceData tick && tick.ObjectSize >= 32768)
    {
        var calls = new List<string>();
        for (var entry = e.CallStack(); entry is not null; entry = entry.Caller)
        {
            string name = entry.CodeAddress.FullMethodName;
            if (name.Contains("System.Text.Xml.") || name.Contains("ArrayPool"))
                calls.Add(name);
            if (calls.Count == 4) break;
        }
        Record("sample", tick.TypeName, tick.ObjectSize, string.Join(" <- ", calls));
    }
}
if (done != 5 || active != -1 || !counts.Any(pair => pair.Key.kind == "sample"))
    throw new InvalidDataException("Incomplete intervals or no allocation samples");
Console.WriteLine("interval\tkind\ttype\tsize\tcount\tstack");
foreach (var (key, count) in counts.OrderBy(p => p.Key))
    Console.WriteLine($"{key.sample}\t{key.kind}\t{key.type}\t{key.size}\t{count}\t{key.stack}");
