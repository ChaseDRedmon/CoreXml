using Microsoft.Diagnostics.Tracing;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 2) throw new ArgumentException("Pass a trace and the directory of its host.");
string dir = Path.GetFullPath(args[1]);
var targets = new HashSet<string>(StringComparer.Ordinal)
{
    "System.Text.Xml", "System.Text.Xml.CoreWCF", "CoreWCF.Primitives", "CoreWCF.Http",
    "System.Text.Xml.IntegrationBenchmarks", "System.Text.Xml.Healthcare.Contracts"
};
var modules = new Dictionary<string, string>();
var loaded = new Dictionary<string, string>(StringComparer.Ordinal);
var marks = new List<(double Time, string Mode, int Phase, int Requests)>();
var methods = new List<(double Time, string Module, string Tier)>();
var gcs = new List<(double Time, int Depth)>();
var threads = new List<(double Time, int Goal, string Reason)>();
using var trace = new EventPipeEventSource(args[0]);
trace.Dynamic.All += e =>
{
    if (e.ProviderName == "SystemTextXml-ITI38-Windows" && (int)e.ID == 1)
        marks.Add((e.TimeStampRelativeMSec, (string)e.PayloadValue(0), (int)e.PayloadValue(1), (int)e.PayloadValue(2)));
};
trace.Clr.LoaderModuleLoad += e =>
{
    if (string.IsNullOrWhiteSpace(e.ModuleILPath)) return;
    string name = Path.GetFileNameWithoutExtension(e.ModuleILPath);
    modules[e.ModuleID.ToString()] = name;
    if (!targets.Contains(name)) return;
    if (!Path.IsPathFullyQualified(e.ModuleILPath) || Path.GetDirectoryName(e.ModuleILPath) != dir)
        throw new InvalidDataException($"Unexpected load path for {name}.");
    using var file = File.OpenRead(e.ModuleILPath);
    loaded.Add(name, Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant());
};
trace.Clr.MethodLoadVerbose += e =>
{
    if (e.IsJitted) methods.Add((e.TimeStampRelativeMSec, e.ModuleID.ToString(), e.OptimizationTier.ToString()));
};
trace.Clr.GCStart += e => gcs.Add((e.TimeStampRelativeMSec, e.Depth));
trace.Clr.ThreadPoolWorkerThreadAdjustmentAdjustment += e =>
    threads.Add((e.TimeStampRelativeMSec, e.NewWorkerThreadCount, e.Reason.ToString()));
trace.Process();
if (trace.EventsLost != 0 || !targets.SetEquals(loaded.Keys) || marks.Count != 12 || methods.Count == 0 || gcs.Count == 0)
    throw new InvalidDataException($"Incomplete trace. Lost {trace.EventsLost}, {loaded.Count} modules, {marks.Count} boundaries, {methods.Count} methods and {gcs.Count} GCs.");
marks.Sort((a, b) => a.Time.CompareTo(b.Time));
string[] modes = ["native", "stx-reflection", "stx-sourcegen"];
var windows = new List<object>();
for (int i = 0; i < marks.Count; i++)
{
    var (time, mode, phase, requests) = marks[i];
    if (phase != i % 4 || mode != modes[i / 4] || (i > 0 && time <= marks[i - 1].Time))
        throw new InvalidDataException("Unexpected marker order.");
    if (phase == 0) continue;
    double start = marks[i - 1].Time;
    var loads = methods.Where(m => start <= m.Time && m.Time < time)
        .GroupBy(m => new { Assembly = modules.GetValueOrDefault(m.Module, "unknown"), m.Tier })
        .OrderBy(g => g.Key.Assembly, StringComparer.Ordinal).ThenBy(g => g.Key.Tier, StringComparer.Ordinal)
        .Select(g => new { g.Key.Assembly, g.Key.Tier, Count = g.Count() }).ToArray();
    var collections = gcs.Where(g => start <= g.Time && g.Time < time).Select(g => g.Depth).ToArray();
    var changes = threads.Where(t => start <= t.Time && t.Time < time)
        .Select(t => new { t.Goal, t.Reason }).ToArray();
    windows.Add(new { Mode = mode, Phase = phase, Start = start, End = time,
        Before = marks[i - 1].Requests, After = requests, Loads = loads, Collections = collections, Changes = changes });
}
Console.WriteLine(JsonSerializer.Serialize(new { trace.EventsLost, Modules = loaded, Windows = windows }));
