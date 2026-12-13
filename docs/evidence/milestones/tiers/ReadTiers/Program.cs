using Microsoft.Diagnostics.Tracing;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length is < 2 or > 4) throw new ArgumentException("Expected a trace, child folder and optional entry assembly name and warmup count.");
int warmups = args.Length == 4 ? int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 24;
if (warmups is not (24 or 96)) throw new ArgumentOutOfRangeException(nameof(warmups));
string entry = args.Length >= 3 ? args[2] : "System.Text.Xml.Benchmarks-gen";
string folder = Path.GetFullPath(args[1]);
var ids = new Dictionary<string, string>(StringComparer.Ordinal);
var projects = new Dictionary<string, string>(StringComparer.Ordinal);
var markers = new List<(int Id, double Time, long Operations)>();
var workers = new List<(double Time, int Goal, string Reason)>();
var loads = new List<(double Time, string Module, string Method, string Tier, string Name)>();
var targets = new HashSet<string>(StringComparer.Ordinal)
{
    "System.Text.Xml", "System.Text.Xml.Benchmarks", entry, "BenchmarkDotNet"
};
using var source = new EventPipeEventSource(args[0]);
source.Dynamic.All += ev =>
{
    if (ev.ProviderName == "BenchmarkDotNet.EngineEventSource" && (int)ev.ID is >= 13 and <= 16)
        markers.Add(((int)ev.ID, ev.TimeStampRelativeMSec, Convert.ToInt64(ev.PayloadValue(0))));
};
source.Clr.LoaderModuleLoad += ev =>
{
    if (string.IsNullOrWhiteSpace(ev.ModuleILPath)) return;
    string name = Path.GetFileNameWithoutExtension(ev.ModuleILPath);
    ids[ev.ModuleID.ToString()] = name;
    if (!targets.Contains(name)) return;
    if (!Path.IsPathFullyQualified(ev.ModuleILPath) || Path.GetDirectoryName(ev.ModuleILPath) != folder)
        throw new InvalidDataException($"Wrong path for {name}.");
    using var file = File.OpenRead(ev.ModuleILPath);
    projects.Add(name, Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant());
};
source.Clr.ThreadPoolWorkerThreadAdjustmentAdjustment += ev =>
    workers.Add((ev.TimeStampRelativeMSec, ev.NewWorkerThreadCount, ev.Reason.ToString()));
source.Clr.MethodLoadVerbose += ev =>
{
    if (ev.IsJitted)
        loads.Add((ev.TimeStampRelativeMSec, ev.ModuleID.ToString(), ev.MethodID.ToString(), ev.OptimizationTier.ToString(),
            ev.MethodNamespace + "." + ev.MethodName));
};
source.Process();
if (source.EventsLost != 0 || !targets.SetEquals(projects.Keys) || loads.Count == 0)
    throw new InvalidDataException($"Trace incomplete. Lost {source.EventsLost}, modules {projects.Count}, JIT loads {loads.Count}.");
markers.Sort((a, b) => a.Time.CompareTo(b.Time));
int boundaries = (warmups + 24) * 2;
if (markers.Count != boundaries) throw new InvalidDataException($"Expected {boundaries} iteration boundaries, found {markers.Count}.");

// Convert module and method identifiers into stable per-trace ordinals.
// Preserve distinct generic instances without retaining process addresses.
var modules = new Dictionary<string, int>();
var keys = new Dictionary<(string Module, string Method), int>();
loads.Sort((a, b) => a.Time.CompareTo(b.Time));
var rounds = new List<object>();
double previous = -1;
for (int i = 0; i < markers.Count; i += 2)
{
    var (first, start, operations) = markers[i];
    var (last, end, stopOperations) = markers[i + 1];
    if (operations < 1 || operations != stopOperations)
        throw new InvalidDataException("Inconsistent operation count.");
    if (first != (i < warmups * 2 ? 13 : 15) || last != first + 1 || start < previous || end <= start)
        throw new InvalidDataException("Unexpected iteration ordering.");
    var observed = loads.Where(e => e.Time > previous && e.Time <= end)
        .Select(e => new { e.Time, Assembly = ids.GetValueOrDefault(e.Module, "unresolved"), e.Module, e.Method, e.Tier, e.Name })
        .ToArray();
    var tiers = observed.GroupBy(e => (Group: targets.Contains(e.Assembly) ? e.Assembly : "other",
                                     e.Tier, During: e.Time >= start))
        .Select(g => new { g.Key.Group, g.Key.Tier, g.Key.During, Count = g.Count() }).ToArray();
    var methods = new List<object>();
    foreach (var load in observed.Where(e => targets.Contains(e.Assembly)))
    {
        var key = (load.Module, load.Method);
        modules.TryAdd(load.Module, modules.Count);
        keys.TryAdd(key, keys.Count);
        methods.Add(new { Module = modules[load.Module], Method = keys[key], load.Assembly, load.Name, load.Tier,
                          load.Time, During = load.Time >= start });
    }
    var adjustments = workers.Where(e => e.Time > previous && e.Time <= end)
        .Select(e => new { e.Goal, e.Reason, During = e.Time >= start }).ToArray();
    rounds.Add(new { Stage = first == 13 ? "warmup" : "actual", Index = i / 2 - (first == 13 ? 0 : warmups) + 1, Start = start, End = end,
                     Operations = operations, Tiers = tiers, Methods = methods, Adjustments = adjustments });
    previous = end;
}
Console.WriteLine(JsonSerializer.Serialize(new { source.EventsLost, Modules = projects, Rounds = rounds }));
