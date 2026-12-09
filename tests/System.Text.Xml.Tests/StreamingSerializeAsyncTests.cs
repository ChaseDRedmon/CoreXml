using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;

namespace SystemTextXml.Tests;

[XmlSerializable(typeof(StreamingOrder))]
[XmlSerializable(typeof(StreamingCustomer))]
[XmlSerializable(typeof(StreamingLine))]
public partial class StreamingOrderContext : XmlSerializerContext
{
}

public enum StreamingPriority
{
    Low = 0,
    Normal = 1,
    High = 2
}

public sealed class StreamingOrder
{
    [XmlAttribute("id")]
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public TimeSpan Duration { get; set; }
    public Guid CorrelationId { get; set; }
    public StreamingPriority Priority { get; set; }
    public StreamingCustomer? Customer { get; set; }
    public List<StreamingLine> Lines { get; set; } = [];
    public Dictionary<string, int> Counts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Tags { get; set; } = new(StringComparer.Ordinal);
}

public sealed class StreamingCustomer
{
    public string Name { get; set; } = string.Empty;
    public int? Tier { get; set; }
}

public sealed class StreamingLine
{
    [XmlAttribute("sku")]
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed class StreamingSerializeAsyncTests
{
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    private static StreamingOrder CreateSampleOrder() => new()
    {
        Id = 1042,
        Code = "ORD-<2026>&\"Ω😀\"",
        Total = 199.95m,
        CreatedUtc = new DateTime(2026, 4, 5, 12, 30, 45, DateTimeKind.Utc),
        UpdatedAt = new DateTimeOffset(2026, 4, 5, 14, 30, 0, TimeSpan.FromHours(2)),
        Duration = TimeSpan.FromMinutes(95),
        CorrelationId = new Guid("01234567-89ab-cdef-0123-456789abcdef"),
        Priority = StreamingPriority.High,
        Customer = new StreamingCustomer { Name = "Ada Lovelace", Tier = 3 },
        Lines =
        [
            new StreamingLine { Sku = "A-1", Quantity = 2, UnitPrice = 49.50m },
            new StreamingLine { Sku = "B-2", Quantity = 1, UnitPrice = 100.95m },
        ],
        Counts = new Dictionary<string, int>(StringComparer.Ordinal) { ["alpha"] = 1, ["beta"] = 42 },
        Tags = new Dictionary<string, string>(StringComparer.Ordinal) { ["env"] = "prod", ["note"] = "<ok>&" }
    };

    private static async Task<string> ReadPipeAsync(Func<PipeWriter, Task> writeAction, int pauseThreshold = 64 * 1024)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: pauseThreshold, resumeWriterThreshold: pauseThreshold / 2));
        using var output = new MemoryStream();
        Task readerTask = Task.Run(async () =>
        {
            while (true)
            {
                ReadResult result = await pipe.Reader.ReadAsync();
                foreach (ReadOnlyMemory<byte> seg in result.Buffer)
                    output.Write(seg.Span);
                pipe.Reader.AdvanceTo(result.Buffer.End);
                if (result.IsCompleted) break;
            }
            await pipe.Reader.CompleteAsync();
        });

        await writeAction(pipe.Writer);
        await pipe.Writer.CompleteAsync();
        await readerTask;
        return s_utf8.GetString(output.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task All_stream_and_pipewriter_overloads_match_sync_for_nested_graphs_and_context(bool indented)
    {
        StreamingOrder order = CreateSampleOrder();
        var options = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        string expected = XmlSerializer.Serialize(order, options);

        // 1. Stream generic + XmlSerializerOptions
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, options);
            Assert.True(ms.CanWrite);
            Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));
        }

        // 2. Stream non-generic Type + XmlSerializerOptions
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, typeof(StreamingOrder), options);
            Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));
        }

        // 3. Stream XmlTypeInfo<T> (generated) and XmlTypeInfo (reflection)
        var ctx = new StreamingOrderContext(new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" });
        XmlTypeInfo<StreamingOrder> typedInfo = ctx.StreamingOrder;
        XmlTypeInfo reflectionInfo = options.GetTypeInfo(typeof(StreamingOrder));
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, ctx.Options, typedInfo);
            Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));
        }
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, (object)order, options, reflectionInfo);
            Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));
        }

        // 4. PipeWriter generic, non-generic Type, XmlTypeInfo<T>, XmlTypeInfo
        Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, options)));
        Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, typeof(StreamingOrder), options)));
        Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, ctx.Options, typedInfo)));
        Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, (object)order, options, reflectionInfo)));

        // 5. Source-generated XmlSerializerContext (Stream & PipeWriter, generic & non-generic)
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, ctx);
            Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));
        }
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, typeof(StreamingOrder), ctx);
            Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));
        }
        Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, ctx)));
        Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, typeof(StreamingOrder), ctx)));

        // 6. Top-level scalars & collections over Stream and PipeWriter
        List<int> nums = [1, -2, 3, 42];
        string expectedList = XmlSerializer.Serialize(nums, options);
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, nums, options);
            Assert.Equal(expectedList, s_utf8.GetString(ms.ToArray()));
        }
        Assert.Equal(expectedList, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, nums, options)));

        decimal dec = 12345.6789m;
        string expectedDec = XmlSerializer.Serialize(dec, options);
        Assert.Equal(expectedDec, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, dec, options)));
    }

    [Fact]
    public async Task Multi_megabyte_collection_and_long_string_flush_incrementally_with_bounded_buffers()
    {
        const int itemCount = 30_000;
        var lines = new List<StreamingLine>(itemCount);
        for (int i = 0; i < itemCount; i++)
        {
            lines.Add(new StreamingLine
            {
                Sku = "SKU-" + i.ToString(CultureInfo.InvariantCulture),
                Quantity = i,
                UnitPrice = 12.34m
            });
        }

        var options = new XmlSerializerOptions { DefaultBufferSize = 16 * 1024 };

        // Stream incremental flush check
        using var countingStream = new CountingWriteStream();
        await XmlSerializer.SerializeAsync(countingStream, lines, options);
        Assert.True(countingStream.TotalBytes > 2 * 1024 * 1024, $"Expected >2 MiB payload, got {countingStream.TotalBytes}");
        Assert.True(countingStream.WriteCalls >= 100, $"Expected >=100 incremental writes, got {countingStream.WriteCalls}");
        Assert.True(countingStream.MaxWriteBytes <= 32 * 1024, $"Expected bounded write slices <=32 KiB, got {countingStream.MaxWriteBytes}");
        Assert.Equal(1, countingStream.FlushCalls);

        // PipeWriter incremental flush & exact byte parity
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 64 * 1024, resumeWriterThreshold: 32 * 1024));
        long pipeBytes = 0;
        int pipeReads = 0;
        Task drain = Task.Run(async () =>
        {
            while (true)
            {
                ReadResult r = await pipe.Reader.ReadAsync();
                pipeBytes += r.Buffer.Length;
                pipeReads++;
                pipe.Reader.AdvanceTo(r.Buffer.End);
                if (r.IsCompleted) break;
            }
            await pipe.Reader.CompleteAsync();
        });
        await XmlSerializer.SerializeAsync(pipe.Writer, lines, options);
        await pipe.Writer.CompleteAsync();
        await drain;
        Assert.Equal(countingStream.TotalBytes, pipeBytes);
        Assert.True(pipeReads >= 10, $"Expected incremental pipe reads, got {pipeReads}");

        // Multi-megabyte single string streams in bounded chunks
        string bigString = string.Concat(Enumerable.Repeat("Hello <world> & Ω😀 ", 100_000));
        using var stringStream = new CountingWriteStream();
        await XmlSerializer.SerializeAsync(stringStream, bigString, options);
        Assert.True(stringStream.TotalBytes > 2 * 1024 * 1024);
        Assert.True(stringStream.WriteCalls >= 100);
        Assert.True(stringStream.MaxWriteBytes <= 32 * 1024);
    }

    [Fact]
    public async Task PipeWriter_backpressure_suspends_lazy_enumeration_until_reader_consumes()
    {
        int yielded = 0;
        IEnumerable<int> LazyItems()
        {
            for (int i = 0; i < 100_000; i++)
            {
                yielded++;
                yield return i;
            }
        }

        // Small pauseWriterThreshold ensures PipeWriter.FlushAsync suspends once buffer fills.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        var options = new XmlSerializerOptions { DefaultBufferSize = 8 * 1024 };

        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, LazyItems(), options);

        // Wait briefly for writer to hit backpressure without draining the pipe.
        await Task.Delay(50);
        Assert.False(writeTask.IsCompleted);
        int pausedYielded = yielded;
        Assert.InRange(pausedYielded, 1, 10_000);

        // Now drain the pipe and verify serialization finishes cleanly.
        long totalBytes = 0;
        Task readTask = Task.Run(async () =>
        {
            while (true)
            {
                ReadResult r = await pipe.Reader.ReadAsync();
                totalBytes += r.Buffer.Length;
                pipe.Reader.AdvanceTo(r.Buffer.End);
                if (r.IsCompleted) break;
            }
            await pipe.Reader.CompleteAsync();
        });

        await writeTask.WaitAsync(TimeSpan.FromSeconds(10));
        await pipe.Writer.CompleteAsync();
        await readTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(100_000, yielded);
        Assert.True(totalBytes > 1_000_000);
    }

    [Fact]
    public async Task Options_DefaultBufferSize_cancellation_and_fault_contracts()
    {
        var opts = new XmlSerializerOptions();
        Assert.Equal(16 * 1024, opts.DefaultBufferSize);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.DefaultBufferSize = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => opts.DefaultBufferSize = -1);
        opts.DefaultBufferSize = 8192;
        var copy = new XmlSerializerOptions(opts);
        Assert.Equal(8192, copy.DefaultBufferSize);
        opts.MakeReadOnly();
        Assert.Throws<InvalidOperationException>(() => opts.DefaultBufferSize = 4096);

        // Pre-canceled token rejects synchronously before transport
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var pipe = new Pipe();
        Assert.ThrowsAny<OperationCanceledException>(() => { _ = XmlSerializer.SerializeAsync(pipe.Writer, CreateSampleOrder(), cancellationToken: cts.Token); });
        Assert.ThrowsAny<OperationCanceledException>(() => { _ = XmlSerializer.SerializeAsync(Stream.Null, CreateSampleOrder(), typeof(StreamingOrder), cancellationToken: cts.Token); });

        // Primary stream fault propagates without flush or close
        var fault = new IOException("simulated failure");
        using var failingStream = new CountingWriteStream { Fault = fault };
        var bigList = Enumerable.Range(0, 5000).ToList();
        IOException thrown = await Assert.ThrowsAsync<IOException>(() =>
            XmlSerializer.SerializeAsync(failingStream, bigList, new XmlSerializerOptions { DefaultBufferSize = 1024 }));
        Assert.Same(fault, thrown);
        Assert.Equal(0, failingStream.FlushCalls);
        Assert.True(failingStream.CanWrite);

        // Missing resolver fails synchronously before touching PipeWriter
        var closedOptions = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        Assert.Throws<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync(pipe.Writer, CreateSampleOrder(), closedOptions); });

        // Null inputType throws ArgumentNullException (not NullReferenceException) on all 4 Type overloads
        var ctx = new StreamingOrderContext();
        Assert.Throws<ArgumentNullException>("inputType", () => { _ = XmlSerializer.SerializeAsync(pipe.Writer, new object(), (Type)null!); });
        Assert.Throws<ArgumentNullException>("inputType", () => { _ = XmlSerializer.SerializeAsync(pipe.Writer, new object(), (Type)null!, ctx); });
        Assert.Throws<ArgumentNullException>("inputType", () => { _ = XmlSerializer.SerializeAsync(Stream.Null, new object(), (Type)null!); });
        Assert.Throws<ArgumentNullException>("inputType", () => { _ = XmlSerializer.SerializeAsync(Stream.Null, new object(), (Type)null!, ctx); });
    }

    [Fact]
    public async Task PipeWriter_early_reader_completion_stops_lazy_enumeration_and_cancel_pending_flush_throws()
    {
        // 1. FlushResult.IsCompleted stops enumeration cleanly without enumerating the full sequence
        int yielded = 0;
        IEnumerable<int> LazyItems()
        {
            for (int i = 0; i < 100_000; i++)
            {
                yielded++;
                yield return i;
            }
        }

        var completedPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        await completedPipe.Reader.CompleteAsync();
        await XmlSerializer.SerializeAsync(completedPipe.Writer, LazyItems(), new XmlSerializerOptions { DefaultBufferSize = 2048 });
        Assert.InRange(yielded, 1, 5_000);

        // 2. FlushResult.IsCanceled (via CancelPendingFlush) throws OperationCanceledException
        var canceledPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        Task pending = XmlSerializer.SerializeAsync(canceledPipe.Writer, Enumerable.Range(0, 50_000).ToList(),
            new XmlSerializerOptions { DefaultBufferSize = 4096 });
        await Task.Delay(50);
        Assert.False(pending.IsCompleted);
        canceledPipe.Writer.CancelPendingFlush();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
        await canceledPipe.Reader.CompleteAsync();
        await canceledPipe.Writer.CompleteAsync();
    }

    [Fact]
    public async Task Surrogate_pair_at_chunk_boundary_matches_sync_output_exactly()
    {
        // Place a 2-char UTF-16 surrogate pair ("😀") right across the 4096-char chunk boundary (indices 4095..4096)
        string text = new string('a', 4095) + "😀" + new string('b', 4094) + "😀<&>\r\n" + new string('c', 5000);
        var options = new XmlSerializerOptions { DefaultBufferSize = 2048 };
        string expected = XmlSerializer.Serialize(text, options);

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, text, options);
        Assert.Equal(expected, s_utf8.GetString(ms.ToArray()));

        string fromPipe = await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, text, options), pauseThreshold: 4096);
        Assert.Equal(expected, fromPipe);
    }

    [Fact]
    public async Task Sync_parity_for_converters_polymorphism_nulls_cycles_xmltext_namespaces_depth_and_fourth_edition()
    {
        // 1. Custom converter
        var convOpts = new XmlSerializerOptions();
        convOpts.Converters.Add(new CustomStreamingIntConverter());
        string expectedConv = XmlSerializer.Serialize(42, convOpts);
        Assert.Equal(expectedConv, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, 42, convOpts)));
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, 42, convOpts);
            Assert.Equal(expectedConv, s_utf8.GetString(ms.ToArray()));
        }

        // 2. Root & nested polymorphism (UseXsiTypeDiscriminator = true & false)
        var baseInfo = new XmlTypeInfo<PolyBase>("Shape", () => new PolyBase(), [new XmlPropertyInfo("Name", typeof(string), o => ((PolyBase)o).Name, null)]);
        var derivedInfo = new XmlTypeInfo<PolyDerived>("Circle", () => new PolyDerived(), [
            new XmlPropertyInfo("Name", typeof(string), o => ((PolyBase)o).Name, null),
            new XmlPropertyInfo("Radius", typeof(int), o => ((PolyDerived)o).Radius, null)]);
        var polyBase = baseInfo.WithDerivedTypes([new KeyValuePair<string, XmlTypeInfo>("circle", derivedInfo)]);
        PolyBase shape = new PolyDerived { Name = "c1", Radius = 7 };
        foreach (bool useXsi in new[] { false, true })
        {
            var polyOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = useXsi };
            string expectedPoly = XmlSerializer.Serialize(shape, polyOpts, polyBase);
            Assert.Equal(expectedPoly, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, shape, polyOpts, polyBase)));
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, shape, polyOpts, polyBase);
            Assert.Equal(expectedPoly, s_utf8.GetString(ms.ToArray()));
        }

        // 3. IgnoreNullValues & DefaultIgnoreCondition
        var nullableSample = new StreamingCustomer { Name = "Ada", Tier = null };
        foreach (var opts in new[]
        {
            new XmlSerializerOptions { IgnoreNullValues = true },
            new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault }
        })
        {
            string expected = XmlSerializer.Serialize(nullableSample, opts);
            Assert.Equal(expected, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, nullableSample, opts)));
        }

        // 4. IgnoreReferenceCycles (true emits xsi:nil, false throws XmlProcessingException)
        var cyclic = new CyclicNode { Label = "root" };
        cyclic.Next = cyclic;
        var cycleAllow = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        string expectedCycle = XmlSerializer.Serialize(cyclic, cycleAllow);
        Assert.Equal(expectedCycle, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, cyclic, cycleAllow)));
        await Assert.ThrowsAsync<XmlProcessingException>(() => ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, cyclic)));

        // 5. [XmlText] + namespaces + xml:space="preserve"
        var nsModel = new NamespacedTextModel { Space = "preserve", Text = "  kept  " };
        var nsOpts = new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" };
        string expectedNs = XmlSerializer.Serialize(nsModel, nsOpts);
        Assert.Equal(expectedNs, await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, nsModel, nsOpts)));

        // 6. MaxDepth enforcement
        var deep = new CyclicNode { Label = "a", Next = new CyclicNode { Label = "b" } };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, deep, new XmlSerializerOptions { MaxDepth = 1 })));

        // 7. XML 1.0 Fourth Edition name enforcement
        var fifthOnlyInfo = new XmlTypeInfo<StreamingCustomer>("elem\u037F", () => new StreamingCustomer(), []);
        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        Assert.Throws<XmlProcessingException>(() => { _ = XmlSerializer.SerializeAsync(new Pipe().Writer, new StreamingCustomer(), fourthOpts, fifthOnlyInfo); });
        Assert.Equal("<elem\u037F />", await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, new StreamingCustomer(), new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth }, fifthOnlyInfo)));
    }

    private sealed class CustomStreamingIntConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options) =>
            int.Parse(reader.ReadElementContentAsString().AsSpan(2), CultureInfo.InvariantCulture);

        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options) =>
            writer.WriteString("V:" + value.ToString(CultureInfo.InvariantCulture));
    }

    private class PolyBase { public string Name { get; set; } = string.Empty; }
    private sealed class PolyDerived : PolyBase { public int Radius { get; set; } }
    public sealed class CyclicNode { public string Label { get; set; } = string.Empty; public CyclicNode? Next { get; set; } }

    [XmlRoot("Msg", Namespace = "urn:stream:ns")]
    public sealed class NamespacedTextModel
    {
        [XmlAttribute("space", Namespace = "http://www.w3.org/XML/1998/namespace")]
        public string Space { get; set; } = "preserve";

        [XmlText]
        public string Text { get; set; } = string.Empty;
    }

    private sealed class CountingWriteStream : Stream
    {
        public long TotalBytes { get; private set; }
        public int WriteCalls { get; private set; }
        public int MaxWriteBytes { get; private set; }
        public int FlushCalls { get; private set; }
        public IOException? Fault { get; set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => TotalBytes;
        public override long Position { get => TotalBytes; set => throw new NotSupportedException(); }

        public override void Flush() => FlushCalls++;
        public override Task FlushAsync(CancellationToken cancellationToken) { FlushCalls++; return Task.CompletedTask; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Fault is not null) throw Fault;
            WriteCalls++;
            TotalBytes += count;
            if (count > MaxWriteBytes) MaxWriteBytes = count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Fault is not null) return ValueTask.FromException(Fault);
            WriteCalls++;
            TotalBytes += buffer.Length;
            if (buffer.Length > MaxWriteBytes) MaxWriteBytes = buffer.Length;
            return ValueTask.CompletedTask;
        }
    }
}
