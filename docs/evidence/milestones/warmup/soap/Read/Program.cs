using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Text.Json;

if (args.Length != 1) throw new ArgumentException("Pass a SOAP allocation trace.");
var markers = new List<(long Time, string Mode, int Phase, int Count)>();
using (var source = new EventPipeEventSource(args[0]))
{
    source.Dynamic.All += e =>
    {
        if (e.ProviderName == "SystemTextXml-SOAP256-Alloc" && (int)e.ID == 1)
            markers.Add((e.TimeStampQPC, (string)e.PayloadValue(0), (int)e.PayloadValue(1), (int)e.PayloadValue(2)));
    };
    source.Process();
    if (markers.Count != 6 || source.EventsLost != 0)
        throw new InvalidDataException($"Saw {markers.Count} boundaries, lost {source.EventsLost} events.");
}
markers.Sort((x, y) => x.Time.CompareTo(y.Time));
string[] modes = ["native", "stx-reflection", "stx-sourcegen"];
var windows = new List<object>();
using var log = new TraceLog(TraceLog.CreateFromEventPipeDataFile(args[0]));
if (log.EventsLost != 0) throw new InvalidDataException("Lost events during conversion.");
var samples = new Dictionary<(string Type, long Bytes, string Frames), int>[3];
for (int i = 0; i < modes.Length; ++i)
{
    var (start, mode, phase, requests) = markers[i * 2];
    if (mode != modes[i] || phase != 0 || requests != 400 || markers[i * 2 + 1].Mode != mode ||
        markers[i * 2 + 1].Phase != 1 || markers[i * 2 + 1].Count != 400 ||
        markers[i * 2 + 1].Time <= start || (i > 0 && markers[i * 2 - 1].Time >= start))
        throw new InvalidDataException("Unexpected SOAP measurement window.");
    samples[i] = new();
}
foreach (var e in log.Events.ByEventType<GCAllocationTickTraceData>())
{
    for (int i = 0; i < modes.Length; ++i)
    {
        if (e.TimeStampQPC < markers[i * 2].Time || e.TimeStampQPC >= markers[i * 2 + 1].Time) continue;
        // Keep enough of each large allocation stack to separate transport and serializer paths.
        var frames = new List<string>();
        if (e.ObjectSize >= 4096)
        {
            for (var frame = e.CallStack(); frame != null && frames.Count < 12; frame = frame.Caller)
            {
                string name = frame.CodeAddress.FullMethodName;
                if (!string.IsNullOrEmpty(name)) frames.Add(name);
            }
        }
        var key = (e.TypeName ?? "", (long)e.ObjectSize, string.Join(" <- ", frames));
        samples[i][key] = samples[i].GetValueOrDefault(key) + 1;
    }
}
for (int i = 0; i < modes.Length; ++i)
{
    var rows = samples[i].OrderByDescending(r => r.Value).ThenBy(r => r.Key.Type, StringComparer.Ordinal)
        .ThenBy(r => r.Key.Bytes).ThenBy(r => r.Key.Frames, StringComparer.Ordinal)
        .Select(r => new { r.Key.Type, r.Key.Bytes, r.Key.Frames, Ticks = r.Value }).ToArray();
    if (rows.Length == 0 || !rows.Any(r => r.Frames.Length > 0))
        throw new InvalidDataException("Missing samples or allocation stacks.");
    windows.Add(new { Mode = modes[i], Start = markers[i * 2].Time, End = markers[i * 2 + 1].Time,
        Requests = markers[i * 2].Count, Samples = rows });
}
Console.WriteLine(JsonSerializer.Serialize(new { log.EventsLost, Windows = windows }));
