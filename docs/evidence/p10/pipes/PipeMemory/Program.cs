using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Compression;
using System.Text.Xml.Serialization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 3 || args[0] is not ("stream" or "graph"))
    throw new ArgumentException("stream|graph MiB operations");

bool graph = args[0] == "graph";
int mib = int.Parse(args[1], CultureInfo.InvariantCulture);
int count = int.Parse(args[2], CultureInfo.InvariantCulture);
ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mib);
ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
// Returned UTF-16 objects share a constrained heap with the original graph.
ArgumentOutOfRangeException.ThrowIfGreaterThan(mib, graph ? 8 : 64);
const int Chunk = 16 * 1024;
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
CancellationToken token = timeout.Token;
using var pool = new CountingPool();
var pipe = new Pipe(new PipeOptions(pool, pauseWriterThreshold: 32_768, resumeWriterThreshold: 16_384, useSynchronizationContext: false));
await using var encoder = new ZstandardPipeWriter(pipe.Writer, leaveOpen: false);
using var decoder = new ZstandardPipeReader(pipe.Reader, leaveOpen: false, maxDecompressedBytes: checked((long)(mib + 1) * 1_048_576));
var observer = new ObservedReader(decoder);
byte[] scratch = new byte[Chunk];
DirectoryDocument? document = graph ? Create(mib) : null;

for (int i = 0; i < 3; i++) await Run();
GC.Collect();
GC.WaitForPendingFinalizers();
GC.Collect();
pool.Restart();
observer.Restart();
int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
long start = GC.GetTotalAllocatedBytes(true);
long stamp = Stopwatch.GetTimestamp();
for (int i = 0; i < count; i++) await Run();
TimeSpan elapsed = Stopwatch.GetElapsedTime(stamp);
long allocated = GC.GetTotalAllocatedBytes(true) - start;
long bytes = observer.Bytes / count;
if (observer.Bytes % count != 0 || bytes < (long)mib * 1_048_576 || pool.Peak == 0)
    throw new InvalidOperationException("Incorrect byte accounting.");
long peak = Process.GetCurrentProcess().PeakWorkingSet64;
string mode = RuntimeFeature.IsDynamicCodeSupported ? "jit" : "aot";
Console.WriteLine($"{mode},{Environment.Version},{args[0]},{mib},{count},{bytes},{observer.MaxBorrowed},{pool.Peak},{pool.Current},{peak},{allocated / (double)count:F1},{GC.CollectionCount(0)-g0},{GC.CollectionCount(1)-g1},{GC.CollectionCount(2)-g2},{elapsed.TotalMilliseconds / count:F3}");

async Task Run()
{
    if (document is null)
    {
        Task<byte[]> incoming = Produce();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true)
        {
            ReadResult result = await observer.ReadAsync(token);
            foreach (ReadOnlyMemory<byte> segment in result.Buffer) hash.AppendData(segment.Span);
            observer.AdvanceTo(result.Buffer.End);
            if (result.IsCanceled) throw new OperationCanceledException(token);
            if (result.IsCompleted) break;
        }
        byte[] expected = await incoming;
        if (!hash.GetHashAndReset().AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("The complete XML digests differ.");
    }
    else
    {
        Task write = encoder.SerializeAsync(document, DirectoryContext.Default, token);
        DirectoryDocument? parsed = await XmlSerializer.DeserializeAsync<DirectoryDocument>(observer, DirectoryContext.Default, token);
        await write;
        if (parsed is null || !document.Entries.SequenceEqual(parsed.Entries))
            throw new InvalidDataException("Incomplete round trip.");
    }

    await observer.CompleteAsync();
    pipe.Reset();
    encoder.Reset(pipe.Writer);
    decoder.Reset(pipe.Reader);
}

async Task<byte[]> Produce()
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    await Send("<Directory>"u8.ToArray());
    var random = new Random(1234);
    for (long i = 0; i < 64L * mib; i++)
    {
        Fill(scratch, random);
        await Send(scratch);
    }
    await Send("</Directory>"u8.ToArray());
    await encoder.CompleteAsync();
    return hash.GetHashAndReset();

    async ValueTask Send(ReadOnlyMemory<byte> bytes)
    {
        hash.AppendData(bytes.Span);
        FlushResult result = await encoder.WriteAsync(bytes, token);
        if (result.IsCanceled || result.IsCompleted) throw new InvalidOperationException("Short write.");
    }
}

static DirectoryDocument Create(int size)
{
    var bytes = new byte[Chunk];
    var random = new Random(1234);
    var value = new DirectoryDocument();
    for (long i = 0; i < 64L * size; i++)
    {
        Fill(bytes, random);
        value.Entries.Add(Encoding.ASCII.GetString(bytes, 7, bytes.Length - 15));
    }
    return value;
}

static void Fill(Span<byte> block, Random random)
{
    random.NextBytes(block);
    ReadOnlySpan<byte> alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"u8;
    for (int i = 0; i < block.Length; i++) block[i] = alphabet[block[i] & 63];
    "<Entry>"u8.CopyTo(block);
    "</Entry>"u8.CopyTo(block[^8..]);
}

[XmlRoot("Directory")]
public sealed class DirectoryDocument
{
    [XmlElement("Entry", IsUnwrapped = true)]
    public List<string> Entries { get; set; } = [];
}

[XmlSerializable(typeof(DirectoryDocument))]
public sealed partial class DirectoryContext : XmlSerializerContext;

internal sealed class ObservedReader(PipeReader source) : PipeReader
{
    private ReadOnlySequence<byte> _current;
    public long MaxBorrowed { get; private set; }
    public long Bytes { get; private set; }
    public void Restart() => Bytes = MaxBorrowed = 0;
    public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);
    public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
    {
        Bytes += _current.Slice(0, consumed).Length;
        _current = default;
        source.AdvanceTo(consumed, examined);
    }
    public override void Complete(Exception? exception = null) => source.Complete(exception);
    public override ValueTask CompleteAsync(Exception? exception = null) => source.CompleteAsync(exception);
    public override void CancelPendingRead() => source.CancelPendingRead();
    public override async ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default) =>
        Observe(await source.ReadAsync(cancellationToken));
    public override bool TryRead(out ReadResult result)
    {
        if (!source.TryRead(out result)) return false;
        Observe(result);
        return true;
    }
    private ReadResult Observe(ReadResult result)
    {
        _current = result.Buffer;
        MaxBorrowed = Math.Max(MaxBorrowed, _current.Length);
        return result;
    }
}

internal sealed class CountingPool : MemoryPool<byte>
{
    private long _current;
    private long _peak;
    public long Current => Interlocked.Read(ref _current);
    public long Peak => Interlocked.Read(ref _peak);
    public void Restart() => Interlocked.Exchange(ref _peak, Current);
    public override int MaxBufferSize => Array.MaxLength;
    protected override void Dispose(bool disposing) { }
    public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
    {
        byte[] bytes = ArrayPool<byte>.Shared.Rent(Math.Max(minBufferSize, 4096));
        long active = Interlocked.Add(ref _current, bytes.Length);
        long peak = Peak;
        while (active > peak && Interlocked.CompareExchange(ref _peak, active, peak) != peak) peak = Peak;
        return new Lease(this, bytes);
    }
    private sealed class Lease(CountingPool pool, byte[] bytes) : IMemoryOwner<byte>
    {
        public Memory<byte> Memory => bytes;
        public void Dispose()
        {
            Interlocked.Add(ref pool._current, -bytes.Length);
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }
}
