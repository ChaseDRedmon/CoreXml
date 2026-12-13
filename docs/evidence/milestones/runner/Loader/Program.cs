using Microsoft.Diagnostics.Tracing;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 2) throw new ArgumentException("Expected trace and host directory.");
string directory = Path.GetFullPath(args[1]);
var records = new Dictionary<string, string>(StringComparer.Ordinal);
var service = new HashSet<string>(StringComparer.Ordinal)
{
    "CoreWCF.Http", "CoreWCF.Primitives", "System.ServiceModel.Http", "System.ServiceModel.Primitives"
};
using var source = new EventPipeEventSource(args[0]);
source.Clr.LoaderModuleLoad += data =>
{
    string path = data.ModuleILPath;
    if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".dll", StringComparison.Ordinal)) return;
    string assembly = Path.GetFileNameWithoutExtension(path);
    if (!service.Contains(assembly) && assembly != "System.Net.Http.Xml" &&
        assembly != "System.Text.Xml" && !assembly.StartsWith("System.Text.Xml.", StringComparison.Ordinal))
        return;
    if (!Path.IsPathFullyQualified(path) || Path.GetDirectoryName(Path.GetFullPath(path)) != directory)
        throw new InvalidDataException($"Unexpected load path for {assembly}.");
    using var file = File.OpenRead(path);
    string digest = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    if (!records.TryAdd(assembly, digest))
        throw new InvalidDataException($"Multiple loads of {assembly}.");
};
source.Process();
if (source.EventsLost != 0 || !records.ContainsKey("System.Text.Xml.IntegrationBenchmarks"))
    throw new InvalidDataException("Incomplete trace.");
Console.WriteLine(JsonSerializer.Serialize(new { source.EventsLost, records }));
