using System.Text.Json;
using DocumentStreaming;

if (args is not ["server" or "client", _, "text" or "mtom", "stock" or "reflection" or "generated", "upload" or "download",
    "wire" or "flow" or "prefix" or "pause" or "cancel" or "quota", "1" or "64", ..])
    throw new ArgumentException("Expected role, shared directory, shape, mode, direction, test and size in MiB.");

bool server = args[0] == "server";
var spec = new Case(args[1], args[2], args[3], args[4], args[5], int.Parse(args[6]) * Case.Small);
using var signals = new Control(spec.Directory);
var trial = new Trial(spec, signals, server);
if (server)
{
    await using var app = await DocumentStreaming.Host.StartAsync(trial);
    Console.WriteLine("READY " + app.Urls.Single() + "/transfer");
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
    await Client.RunAsync(trial, args[7]);
    Console.WriteLine(JsonSerializer.Serialize(trial.Result()));
}
