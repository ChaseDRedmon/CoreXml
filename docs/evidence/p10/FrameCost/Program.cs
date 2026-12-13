using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml.Compression;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 1 || Directory.Exists(args[0])) throw new ArgumentException("Supply a fresh evidence directory.");
Directory.CreateDirectory(args[0]);

static byte[] Sample(int i) => Encoding.UTF8.GetBytes($"<entry number='{i}'><name>Organization {i % 139} 😀</name>" +
    $"<stamp>https://test.invalid/server/{i}</stamp><identifier>{i * 2711}</identifier>" +
    $"<value>{new string((char)(65 + i % 24), 32 + i % 48)}</value></entry>");

const int Count = 5000;
const int Ops = 128;
int[] keys = Enumerable.Range(0, Count).Reverse().ToArray();
byte[][] examples = Enumerable.Range(90_000, 2048).Select(Sample).ToArray();
byte[] samples = examples.SelectMany(x => x).ToArray();
int[] sizes = examples.Select(x => x.Length).ToArray();
var trained = ZstdXmlDictionary.Train("service-dictionary-1", samples, sizes);
var raw = ZstdXmlDictionary.ForHttp(samples.AsSpan(0, 32768));
using (var expected = File.Create(Path.Combine(args[0], "expected.xml")))
{
    expected.Write("<r>"u8);
    foreach (int key in keys) expected.Write(Sample(key));
    expected.Write("</r>"u8);
}

Console.WriteLine("runtime,profile,operation,keys,requests,total_B,B_req,B_entry,bytes_written");
foreach (string profile in new[] { "standard", "dcz", "trained" })
{
    ZstdXmlDictionary? dictionary = profile switch { "dcz" => raw, "trained" => trained, _ => null };
    using var builder = new ZstdXmlDirectoryBuilder<int>("<r>"u8, "</r>"u8, dictionary);
    for (int i = 0; i < Count; ++i) builder.Add(i, Sample(i));
    using var directory = builder.Build(1);
    string prefix = Path.Combine(args[0], profile);
    if (dictionary is not null) File.WriteAllBytes(prefix + ".dict", dictionary.Export());
    using (var file = File.Create(prefix + ".zst"))
    {
        PipeWriter transport = PipeWriter.Create(file, new StreamPipeWriterOptions(leaveOpen: true));
        await directory.WriteConcatenatedFramesAsync(transport, keys);
        await transport.CompleteAsync();
    }

    var sink = new Discard();
    foreach (bool decode in new[] { false, true })
    {
        foreach (int size in new[] { 1, 128, 1024, Count })
        {
            ReadOnlyMemory<int> selection = keys.AsMemory(0, size);
            Measure(64);
            long bytes = sink.Total;
            long before = GC.GetAllocatedBytesForCurrentThread();
            Measure(Ops);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            long written = sink.Total - bytes;
            if (written <= 0 || (size == Count && written != (decode ? directory.XmlBytes : directory.CompressedBytes) * Ops))
                throw new InvalidDataException("Short write.");
            string operation = decode ? "decode" : "copy";
            Console.WriteLine($"{Environment.Version},{profile},{operation},{size},{Ops},{allocated},{allocated / (double)Ops:F2},{allocated / (double)(Ops * size):F8},{written}");

            void Measure(int requests)
            {
                for (int rep = 0; rep < requests; ++rep)
                {
                    ValueTask write = decode
                        ? directory.WriteDecompressedAsync(sink, selection)
                        : directory.WriteConcatenatedFramesAsync(sink, selection);
                    if (!write.IsCompletedSuccessfully) throw new InvalidOperationException("Asynchronous completion invalidates per-thread accounting.");
                    write.GetAwaiter().GetResult();
                }
            }
        }
    }
}

internal sealed class Discard : PipeWriter
{
    private readonly byte[] _bytes = new byte[64 * 1024];
    internal long Total { get; private set; }
    public override void Advance(int bytes)
    {
        if ((uint)bytes > _bytes.Length) throw new ArgumentOutOfRangeException(nameof(bytes));
        Total += bytes;
    }
    public override Memory<byte> GetMemory(int sizeHint = 0) => _bytes;
    public override Span<byte> GetSpan(int sizeHint = 0) => _bytes;
    public override void CancelPendingFlush() => throw new NotSupportedException();
    public override void Complete(Exception? exception = null) => throw new NotSupportedException();
    public override ValueTask<FlushResult> FlushAsync(CancellationToken token = default) => new(default(FlushResult));
}
