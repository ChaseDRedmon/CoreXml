using System.Globalization;
using System.Text.Json;
using DocumentStreaming;

if (args is not ["server" or "client", _, "text" or "mtom" or "document", "stock" or "reflection" or "generated", "upload" or "download",
    "wire" or "flow" or "prefix" or "pause" or "cancel" or "quota", "1" or "64", ..])
    throw new ArgumentException("Expected role, shared directory, shape, mode, direction, test and size in MiB.");

bool server = string.Equals(args[0], "server", StringComparison.Ordinal);
var spec = new Case(args[1], args[2], args[3], args[4], args[5], int.Parse(args[6], CultureInfo.InvariantCulture) * Case.Small);
if (string.Equals(spec.Shape, "document", StringComparison.Ordinal) && spec.Experiment is not ("wire" or "flow" or "pause"))
    throw new ArgumentException("A buffered DTO supports the wire, flow and pause controls only.");
using var signals = new Control(spec.Directory);
var trial = new Trial(spec, signals, server);
if (server)
{
    bool typed = string.Equals(spec.Shape, "document", StringComparison.Ordinal);
    await using var app = typed ? await Buffered.StartAsync(trial) : await DocumentStreaming.Host.StartAsync(trial);
    string ready = Path.Combine(spec.Directory, "ready");
    File.WriteAllText(ready + ".tmp", app.Urls.Single() + "/" + (typed ? spec.Mode : "transfer"));
    File.Move(ready + ".tmp", ready);
    signals.Require(Slot.Warmed);
    signals.Require(Slot.WarmServerDone);
    if (trial.ServiceCalls != 1) throw new InvalidDataException("Warmup dispatch failed.");
    trial.Begin();
    signals[Slot.Armed] = 1;
    signals.Require(Slot.Finished);
    signals.Require(Slot.ServerDone);
    Console.WriteLine(JsonSerializer.Serialize(trial.Result()));
    await app.StopAsync(TimeSpan.FromSeconds(5));
}
else
{
    if (string.Equals(spec.Shape, "document", StringComparison.Ordinal)) await Buffered.RunAsync(trial, args[7]);
    else await Client.RunAsync(trial, args[7]);
    Console.WriteLine(JsonSerializer.Serialize(trial.Result()));
}
