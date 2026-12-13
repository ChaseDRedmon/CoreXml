// Invoke each real benchmark method separately. No timings or memory measurements.
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 2 || args[0] is not ("control" or "count"))
    throw new ArgumentException("Expected control or count, then the case list.");

const int Repeats = 256;
const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
var core = Assembly.Load("System.Text.Xml");
var host = Assembly.Load("System.Text.Xml.Benchmarks");
var probe = core.GetType("System.Text.Xml.TaskSites");
if ((probe != null) != (args[0] == "count"))
    throw new InvalidOperationException("Wrong core assembly.");
var snapshot = probe?.GetMethod("Snapshot", PrivateStatic)?.CreateDelegate<Func<int[]>>();
if (probe != null && (snapshot == null || snapshot().Length != 50))
    throw new InvalidOperationException("Missing site counter.");
var eventHash = host.GetType("P4Performance.NamespaceTokenBench", true)!.GetMethod("EventHash", PrivateStatic)!;

static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
static string Image(Assembly assembly) => Digest(File.ReadAllBytes(assembly.Location));

Console.WriteLine($"IMAGES {Environment.Version} {Environment.ProcessorCount} {Image(host)} {Image(core)} {Image(Assembly.GetExecutingAssembly())}");
foreach (string line in File.ReadLines(args[1]))
{
    string[] fields = line.Split(',');
    string family = fields[0], name = fields[1], parameters = fields[2], expectedHash = fields[3];
    int bytes = int.Parse(fields[4]);
    int repetitions = parameters.Length == 0 ? 1 : int.Parse(parameters.Split('=')[1]);
    var type = host.GetType("P4Performance." + family, true)!;
    using var fixture = (IDisposable)Activator.CreateInstance(type)!;
    if (parameters.Length != 0)
        type.GetProperty("Repetitions")!.SetValue(fixture, repetitions);
    var setup = (Task)type.GetMethod("Setup")!.Invoke(fixture, null)!;
    setup.GetAwaiter().GetResult();

    var method = type.GetMethod(name)!;
    if (!method.CustomAttributes.Any(a => a.AttributeType.FullName == "BenchmarkDotNet.Attributes.BenchmarkAttribute"))
        throw new InvalidOperationException("Unmarked operation.");
    string expectedText = string.Concat(Enumerable.Repeat("Ω & Co", repetitions));
    // Record per-invocation slots. A fast path can bypass the Task call entirely.
    int[]? slots = snapshot == null ? null : new int[Repeats];
    for (int i = 0; i < Repeats; ++i)
    {
        int[]? before = snapshot?.Invoke();
        var task = (Task)method.Invoke(fixture, null)!;
        task.GetAwaiter().GetResult();
        if (snapshot != null)
        {
            int[] after = snapshot();
            int visit = -1;
            for (int slot = 0; slot < after.Length; ++slot)
            {
                int observed = after[slot] - before![slot];
                if (observed == 0) continue;
                if (observed != 1 || visit != -1)
                    throw new InvalidOperationException($"Multiple or invalid visits in {line}");
                visit = slot;
            }
            slots![i] = visit;
        }

        object result = method.ReturnType.GetProperty("Result")!.GetValue(task)!;
        bool valid = result switch
        {
            long length => length == bytes && CheckStream(method.DeclaringType!, fixture, bytes, expectedHash),
            string text => text == expectedText,
            byte[] wire => wire.Length == bytes && Digest(wire) == expectedHash,
            Array tokens => tokens.Length == 963 && (string)eventHash.Invoke(null, [tokens])! ==
                "2AA6E0EEDF95C13D5D340806423C38183A0298D1B99DB132D050E35526528AAA",
            _ => false
        };
        if (!valid) throw new InvalidOperationException($"Output mismatch in {line}");
    }
    Console.WriteLine("CASE " + JsonSerializer.Serialize(new { family, name, parameters, bytes, expectedHash,
        repeats = Repeats, slots }));
}

// All output verification runs after the observation window.
static bool CheckStream(Type owner, IDisposable fixture, int bytes, string hash)
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    var stream = (Stream)owner.GetField("_output", Flags)!.GetValue(fixture)!;
    byte[] buffer = (byte[])stream.GetType().GetMethod("GetBuffer", Flags | BindingFlags.Public)!
        .Invoke(stream, null)!;
    return stream.Length == bytes && stream.Position == bytes && Digest(buffer.AsSpan(0, bytes)) == hash;
}
