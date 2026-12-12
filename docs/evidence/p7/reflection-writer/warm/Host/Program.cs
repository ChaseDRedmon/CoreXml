using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;

const string host = "System.Text.Xml.IntegrationBenchmarks";
const string mode = "stx-sourcegen";
const string path = "fhir/Organization?_include=Organization:endpoint&_count=5000";
const int bytes = 13_442_515;
if (args.Length != 1 || System.Runtime.GCSettings.IsServerGC) throw new InvalidOperationException("Expected workstation GC.");
var expected = File.ReadLines(args[0]).ToDictionary(x => x[66..].TrimStart('.', '/'), x => x[..64]);
var assemblies = new Dictionary<string, string>();
foreach (string name in new[] { host, "System.Text.Xml", "System.Text.Xml.AspNetCore", "System.Text.Xml.Healthcare.Contracts" })
{
    string dll = name + ".dll";
    var asm = Assembly.Load(name);
    string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location)));
    if (!actual.Equals(expected[dll], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(dll);
    assemblies.Add(dll, actual);
}
var benchmark = Assembly.Load(host);
var fixture = benchmark.GetType(host + ".FhirDirectoryBenchmarks", true)!;
const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
var start = fixture.GetMethod("StartHostAsync", flags)!.CreateDelegate<Func<string, Task<WebApplication>>>();
var client = fixture.GetMethod("CreateHttpClient", flags)!.CreateDelegate<Func<string, HttpClient>>();
var get = fixture.GetMethod("GetFhirXmlAsync", flags)!.CreateDelegate<Func<HttpClient, string, string, Task<byte[]>>>();
var drain = fixture.GetMethod("SendGetDrainAsync", flags)!.CreateDelegate<Func<HttpClient, string, Task<(int, double)>>>();
var measure = benchmark.GetType(host + ".BenchmarkMetrics", true)!.GetMethod("MeasureAsync", flags)!;

await using var app = await start(mode);
using var http = client(app.Urls.Single());
Func<Task<(int, double)>> call = () => drain(http, path);
async Task<string> Hash()
{
    byte[] data = await get(http, path, mode);
    if (data.Length != bytes) throw new InvalidDataException("Wire length changed.");
    return Convert.ToHexString(SHA256.HashData(data));
}

string wire = await Hash();
var intervals = new List<object>();
// Invoke the original metric collector. Its timers start after warmup and
// full GC and stop before accessing the returned row through reflection.
for (int i = 0; i < 6; i++)
{
    int warm = i == 0 ? 3 : i == 1 ? 128 : 0;
    int count = i == 0 ? 10 : 40;
    var pending = (Task)measure.Invoke(null,
        ["fhir-aspnetcore", "bundle-5000", "GET", mode, 1, 0, warm, count, call, 0L, true])!;
    await pending;
    object row = pending.GetType().GetProperty("Result")!.GetValue(pending)!;
    intervals.Add(new { warm, row });
}
if (await Hash() != wire) throw new InvalidDataException("Wire bytes changed.");
Console.WriteLine(JsonSerializer.Serialize(new
{
    runtime = Environment.Version.ToString(), Environment.ProcessorCount, assemblies, wire, intervals
}));
