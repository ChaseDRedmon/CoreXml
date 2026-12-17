using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;

namespace DocumentStreaming;

// One writer per slot. The control plane is separate from HTTP and carries no payload.
internal enum Slot
{
    WarmServerDone, Warmed, Armed, Finished, ServerDone, First, Prefix, Acknowledged, Produced, Consumed,
    Paused, AtPause, Before, After, Cancel, RequestAborted, SourceDisposed, SinkDisposed,
}

internal sealed class Control : IDisposable
{
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _map;

    internal Control(string directory)
    {
        _file = MemoryMappedFile.CreateFromFile(Path.Combine(directory, "control"), FileMode.Open, null, 4096);
        _map = _file.CreateViewAccessor();
    }

    internal int this[Slot slot]
    {
        get
        {
            int value = _map.ReadInt32((int)slot * 64);
            Thread.MemoryBarrier();
            return value;
        }
        set
        {
            Thread.MemoryBarrier();
            _map.Write((int)slot * 64, value);
        }
    }

    internal bool Wait(Slot slot, int milliseconds = 30000)
    {
        long deadline = Environment.TickCount64 + milliseconds;
        while (this[slot] == 0)
        {
            if (Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(2);
        }
        return true;
    }

    internal void Require(Slot slot)
    {
        if (!Wait(slot)) throw new TimeoutException($"Missing {slot}.");
    }

    internal Dictionary<string, int> Snapshot() => Enum.GetValues<Slot>().ToDictionary(s => s.ToString(), s => this[s], StringComparer.Ordinal);

    public void Dispose()
    {
        _map.Dispose();
        _file.Dispose();
    }
}

internal sealed record Case(string Directory, string Shape, string Mode, string Direction, string Experiment, int Size)
{
    internal bool Upload => string.Equals(Direction, "upload", StringComparison.Ordinal);
    internal bool Cancel => string.Equals(Experiment, "cancel", StringComparison.Ordinal);
    internal bool Quota => string.Equals(Experiment, "quota", StringComparison.Ordinal);
    internal const int Block = 16 * 1024;
    internal const int Buffer = 64 * 1024;
    internal const int Prefix = 256 * 1024;
    internal const int Small = 1024 * 1024;
    internal const int Limit = 128 * Small;
    internal long ReceiveLimit(bool server) => Quota && server == Upload ? 512 * 1024 : Limit;
}

internal sealed class Meter
{
    private readonly Process _process = Process.GetCurrentProcess();
    private long _baseline, _rss, _peak, _start, _allocated;
    private long _sample, _retained;
    private int _collections;

    internal void Start()
    {
        _baseline = GC.GetTotalMemory(true);
        _process.Refresh();
        _rss = _process.WorkingSet64;
        _peak = _process.PeakWorkingSet64;
        _collections = GC.CollectionCount(2);
        _allocated = GC.GetTotalAllocatedBytes(true);
        _start = Stopwatch.GetTimestamp();
    }

    // The sink-pause experiment is separate from the unpaused transfer.
    internal void Sample(bool collect = false)
    {
        long value = GC.GetTotalMemory(false);
        long current;
        do
        {
            current = Interlocked.Read(ref _sample);
            if (current >= value) break;
        } while (Interlocked.CompareExchange(ref _sample, value, current) != current);
        if (collect) _retained = GC.GetTotalMemory(true);
    }

    internal object Finish()
    {
        TimeSpan elapsed = Stopwatch.GetElapsedTime(_start);
        long allocated = GC.GetTotalAllocatedBytes(true) - _allocated;
        int collections = GC.CollectionCount(2) - _collections;
        Sample();
        _process.Refresh();
        long peak = _process.PeakWorkingSet64;
        long after = GC.GetTotalMemory(true);
        _process.Dispose();
        return new { elapsed.TotalMilliseconds, allocated, collections, baseline = _baseline, sampled = _sample,
            pausedLive = _retained, after, startRss = _rss, startPeakRss = _peak, peakRss = peak };
    }
}

internal sealed class Trial(Case spec, Control control, bool server)
{
    internal readonly Case Spec = spec;
    internal readonly Control Signals = control;
    internal readonly Meter Meter = new();
    internal volatile bool Measuring;
    private Task? _pausedSample;
    internal int Length => Measuring ? Spec.Size : Case.Prefix;
    internal string? Digest;
    internal string? Formatter;
    internal string? StreamType;
    internal string? Failure;
    internal int ServiceCalls;
    internal PatternSource? Source;
    internal bool? DisposedByChannel;
    internal bool? ClosedAfterRead;
    internal string? TransferMode;
    internal string? Encoder;
    internal int StatusCode;
    internal bool IsProducer => server != Spec.Upload;

    internal void Record(Exception error)
    {
        List<string> types = [];
        for (Exception? e = error; e is not null; e = e.InnerException)
        {
            types.Add(e.GetType().Name);
            Console.Error.WriteLine($"{e.GetType().Name} {e.Message}");
        }
        Failure = string.Join("/", types);
    }

    internal void Begin()
    {
        Source?.Dispose();
        Source = null;
        Digest = Failure = StreamType = Formatter = null;
        ClosedAfterRead = DisposedByChannel = null;
        ServiceCalls = 0;
        StatusCode = 0;
        Measuring = true;
        if (IsProducer && string.Equals(Spec.Experiment, "pause", StringComparison.Ordinal))
        {
            // Observe the producer even when a transport write is suspended.
            _pausedSample = Task.Factory.StartNew(() =>
            {
                Signals.Require(Slot.Paused);
                Thread.Sleep(200);
                Meter.Sample(collect: true);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        Meter.Start();
    }

    internal object Result()
    {
        _pausedSample?.GetAwaiter().GetResult();
        var memory = Meter.Finish();
        if (Source is { } supplied)
        {
            DisposedByChannel = supplied.Closed;
            supplied.Dispose();
        }
        return new { role = server ? "server" : "client", runtime = Environment.Version.ToString(),
            Spec.Shape, Spec.Mode, Spec.Direction, Spec.Experiment, Spec.Size, TransferMode, Encoder,
            Formatter, StreamType, ServiceCalls, StatusCode, Failure, Digest, DisposedByChannel,
            ClosedAfterRead, memory, signals = Signals.Snapshot() };
    }

    internal void BeforeRead(int position)
    {
        if (Measuring && string.Equals(Spec.Experiment, "prefix", StringComparison.Ordinal) && position == Case.Prefix && Signals[Slot.Prefix] == 0)
        {
            Signals[Slot.Prefix] = 1;
            Signals[Slot.Acknowledged] = Signals.Wait(Slot.First, 3000) ? 1 : -1;
        }
    }

    internal void Produced(int total)
    {
        if (!Measuring) return;
        Signals[Slot.Produced] = total;
        if ((total & (Case.Small - 1)) == 0) Meter.Sample();
    }

    internal void Consumed(int total)
    {
        if (!Measuring) return;
        int before = Signals[Slot.Consumed];
        Signals[Slot.Consumed] = total;
        if (before == 0) Signals[Slot.First] = total;
        if (Spec.Experiment is "pause" or "cancel" && before < Case.Prefix && total >= Case.Prefix)
        {
            Signals[Slot.AtPause] = total;
            Signals[Slot.Before] = Signals[Slot.Produced];
            Signals[Slot.Paused] = 1;
            if (Spec.Cancel)
            {
                Signals.Require(Slot.Cancel);
                throw new OperationCanceledException("Consumer canceled while paused.");
            }
            Thread.Sleep(200);
            Meter.Sample(collect: true);
            Thread.Sleep(200);
            Signals[Slot.After] = Signals[Slot.Produced];
        }
        if (total / Case.Small != before / Case.Small) Meter.Sample();
    }

    internal async Task<string> ReadAsync(Stream delivery, CancellationToken token = default)
    {
        StreamType = delivery.GetType().FullName;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[Case.Block];
        int total = 0;
        try
        {
            int count;
            while ((count = await delivery.ReadAsync(buffer.AsMemory(), token)) != 0)
            {
                digest.AppendData(buffer, 0, count);
                total += count;
                Consumed(total);
            }
            if (total != Length) throw new InvalidDataException("Wrong document length.");
            Digest = Convert.ToHexStringLower(digest.GetHashAndReset());
            return Digest;
        }
        finally
        {
            await delivery.DisposeAsync();
            ClosedAfterRead = !delivery.CanRead;
            if (Measuring) Signals[Slot.SinkDisposed] = 1;
        }
    }
}

// Same synthetic byte pattern as the first XDS document. Source state never grows
// with the transfer and callers cannot ask for the length or seek.
internal sealed class PatternSource(Trial trial) : Stream
{
    private int _position;
    internal bool Closed { get; private set; }
    public override bool CanRead => !Closed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        trial.BeforeRead(_position);
        int n = Math.Min(Math.Min(destination.Length, Case.Block), trial.Length - _position);
        if (_position < Case.Prefix) n = Math.Min(n, Case.Prefix - _position);
        if (n == 0) return 0;
        for (int i = 0; i < n; i++)
        {
            int offset = _position + i;
            destination[i] = (byte)((offset * 31) ^ (offset >> 9));
        }
        _position += n;
        trial.Produced(_position);
        return n;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return new(Read(destination.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Read(buffer, offset, count));
    }

    protected override void Dispose(bool disposing)
    {
        Closed = true;
        if (trial.Measuring) trial.Signals[Slot.SourceDisposed] = 1;
        base.Dispose(disposing);
    }
}
