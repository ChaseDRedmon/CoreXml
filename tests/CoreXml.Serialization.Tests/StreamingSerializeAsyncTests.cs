using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false)]
    [TestCase(true)]
    public async Task All_stream_and_pipewriter_overloads_match_sync_for_nested_graphs_and_context(bool indented)
    {
        StreamingOrder order = CreateSampleOrder();
        var options = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        string expected = XmlSerializer.Serialize(order, options);

        // 1. Stream generic + XmlSerializerOptions
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, options);
            ms.CanWrite.ShouldBeTrue();
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }

        // 2. Stream non-generic Type + XmlSerializerOptions
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, typeof(StreamingOrder), options);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }

        // 3. Stream XmlTypeInfo<T> (generated) and XmlTypeInfo (reflection)
        var ctx = new StreamingOrderContext(new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" });
        XmlTypeInfo<StreamingOrder> typedInfo = ctx.StreamingOrder;
        XmlTypeInfo reflectionInfo = options.GetTypeInfo(typeof(StreamingOrder));
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, ctx.Options, typedInfo);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, (object)order, options, reflectionInfo);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }

        // 4. PipeWriter generic, non-generic Type, XmlTypeInfo<T>, XmlTypeInfo
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, options))).ShouldBe(expected);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, typeof(StreamingOrder), options))).ShouldBe(expected);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, ctx.Options, typedInfo))).ShouldBe(expected);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, (object)order, options, reflectionInfo))).ShouldBe(expected);

        // 5. Source-generated XmlSerializerContext (Stream & PipeWriter, generic & non-generic)
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, ctx);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, typeof(StreamingOrder), ctx);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, ctx))).ShouldBe(expected);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, typeof(StreamingOrder), ctx))).ShouldBe(expected);

        // 6. Top-level scalars & collections over Stream and PipeWriter
        List<int> nums = [1, -2, 3, 42];
        string expectedList = XmlSerializer.Serialize(nums, options);
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, nums, options);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expectedList);
        }
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, nums, options))).ShouldBe(expectedList);

        decimal dec = 12345.6789m;
        string expectedDec = XmlSerializer.Serialize(dec, options);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, dec, options))).ShouldBe(expectedDec);
    }

    [Test]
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
        (countingStream.TotalBytes > 2 * 1024 * 1024).ShouldBeTrue($"Expected >2 MiB payload, got {countingStream.TotalBytes}");
        (countingStream.WriteCalls >= 100).ShouldBeTrue($"Expected >=100 incremental writes, got {countingStream.WriteCalls}");
        (countingStream.MaxWriteBytes <= 32 * 1024).ShouldBeTrue($"Expected bounded write slices <=32 KiB, got {countingStream.MaxWriteBytes}");
        countingStream.FlushCalls.ShouldBe(1);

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
        pipeBytes.ShouldBe(countingStream.TotalBytes);
        (pipeReads >= 10).ShouldBeTrue($"Expected incremental pipe reads, got {pipeReads}");

        // Multi-megabyte single string streams in bounded chunks
        string bigString = string.Concat(Enumerable.Repeat("Hello <world> & Ω😀 ", 100_000));
        using var stringStream = new CountingWriteStream();
        await XmlSerializer.SerializeAsync(stringStream, bigString, options);
        (stringStream.TotalBytes > 2 * 1024 * 1024).ShouldBeTrue();
        (stringStream.WriteCalls >= 100).ShouldBeTrue();
        (stringStream.MaxWriteBytes <= 32 * 1024).ShouldBeTrue();
    }

    [Test]
    public async Task PipeWriter_backpressure_suspends_lazy_enumeration_until_reader_consumes()
    {
        int yielded = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEnumerable<int> LazyItems()
        {
            for (int i = 0; i < 100_000; i++)
            {
                yielded++;
                if (yielded == 1) started.TrySetResult();
                yield return i;
            }
        }

        // Small pauseWriterThreshold ensures PipeWriter.FlushAsync suspends once buffer fills.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        var options = new XmlSerializerOptions { DefaultBufferSize = 8 * 1024 };

        Task writeTask = XmlSerializer.SerializeAsync(pipe.Writer, LazyItems(), options);

        // Wait deterministically for enumeration to start, then briefly for writer to hit backpressure.
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        writeTask.IsCompleted.ShouldBeFalse();
        int pausedYielded = yielded;
        pausedYielded.ShouldBeInRange(1, 10_000);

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
        yielded.ShouldBe(100_000);
        (totalBytes > 1_000_000).ShouldBeTrue();
    }

    [Test]
    public async Task Options_DefaultBufferSize_cancellation_and_fault_contracts()
    {
        var opts = new XmlSerializerOptions();
        opts.DefaultBufferSize.ShouldBe(16 * 1024);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => opts.DefaultBufferSize = 0);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => opts.DefaultBufferSize = -1);
        opts.DefaultBufferSize = 8192;
        var copy = new XmlSerializerOptions(opts);
        copy.DefaultBufferSize.ShouldBe(8192);
        opts.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => opts.DefaultBufferSize = 4096);

        // Pre-canceled token rejects synchronously before transport
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var pipe = new Pipe();
        Should.Throw<OperationCanceledException>(() => { _ = XmlSerializer.SerializeAsync(pipe.Writer, CreateSampleOrder(), cancellationToken: cts.Token); });
        Should.Throw<OperationCanceledException>(() => { _ = XmlSerializer.SerializeAsync(Stream.Null, CreateSampleOrder(), typeof(StreamingOrder), cancellationToken: cts.Token); });

        // Primary stream fault propagates without flush or close
        var fault = new IOException("simulated failure");
        using var failingStream = new CountingWriteStream { Fault = fault };
        var bigList = Enumerable.Range(0, 5000).ToList();
        IOException thrown = await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() =>
            XmlSerializer.SerializeAsync(failingStream, bigList, new XmlSerializerOptions { DefaultBufferSize = 1024 }));
        thrown.ShouldBeSameAs(fault);
        failingStream.FlushCalls.ShouldBe(0);
        failingStream.CanWrite.ShouldBeTrue();

        // Missing resolver fails synchronously before touching PipeWriter
        var closedOptions = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync(pipe.Writer, CreateSampleOrder(), closedOptions); });

        // Null inputType throws ArgumentNullException (not NullReferenceException) on all 4 Type overloads
        var ctx = new StreamingOrderContext();
        ShouldlyTestExtensions.ShouldThrowExactParam<ArgumentNullException>("inputType",() => { _ = XmlSerializer.SerializeAsync(pipe.Writer, new object(), (Type)null!); });
        ShouldlyTestExtensions.ShouldThrowExactParam<ArgumentNullException>("inputType",() => { _ = XmlSerializer.SerializeAsync(pipe.Writer, new object(), (Type)null!, ctx); });
        ShouldlyTestExtensions.ShouldThrowExactParam<ArgumentNullException>("inputType",() => { _ = XmlSerializer.SerializeAsync(Stream.Null, new object(), (Type)null!); });
        ShouldlyTestExtensions.ShouldThrowExactParam<ArgumentNullException>("inputType",() => { _ = XmlSerializer.SerializeAsync(Stream.Null, new object(), (Type)null!, ctx); });
    }

    [Test]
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
        yielded.ShouldBeInRange(1,5_000);

        // 2. FlushResult.IsCanceled (via CancelPendingFlush) throws OperationCanceledException
        var canceledPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEnumerable<int> LazyCancelItems()
        {
            for (int i = 0; i < 50_000; i++)
            {
                if (i == 0) cancelStarted.TrySetResult();
                yield return i;
            }
        }

        Task pending = XmlSerializer.SerializeAsync(canceledPipe.Writer, LazyCancelItems(),
            new XmlSerializerOptions { DefaultBufferSize = 4096 });
        await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        pending.IsCompleted.ShouldBeFalse();
        canceledPipe.Writer.CancelPendingFlush();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(10)));
        await canceledPipe.Reader.CompleteAsync();
        await canceledPipe.Writer.CompleteAsync();
    }

    [Test]
    public async Task Surrogate_pair_at_chunk_boundary_matches_sync_output_exactly()
    {
        // Place a 2-char UTF-16 surrogate pair ("😀") right across the 4096-char chunk boundary (indices 4095..4096)
        string text = new string('a', 4095) + "😀" + new string('b', 4094) + "😀<&>\r\n" + new string('c', 5000);
        var options = new XmlSerializerOptions { DefaultBufferSize = 2048 };
        string expected = XmlSerializer.Serialize(text, options);

        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, text, options);
        s_utf8.GetString(ms.ToArray()).ShouldBe(expected);

        string fromPipe = await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, text, options), pauseThreshold: 4096);
        fromPipe.ShouldBe(expected);
    }

    [Test]
    public async Task Sync_parity_for_converters_polymorphism_nulls_cycles_xmltext_namespaces_depth_and_fourth_edition()
    {
        // 1. Custom converter
        var convOpts = new XmlSerializerOptions();
        convOpts.Converters.Add(new CustomStreamingIntConverter());
        string expectedConv = XmlSerializer.Serialize(42, convOpts);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, 42, convOpts))).ShouldBe(expectedConv);
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, 42, convOpts);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expectedConv);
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
            (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, shape, polyOpts, polyBase))).ShouldBe(expectedPoly);
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, shape, polyOpts, polyBase);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expectedPoly);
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
            (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, nullableSample, opts))).ShouldBe(expected);
        }

        // 4. IgnoreReferenceCycles (true emits xsi:nil, false throws XmlProcessingException)
        var cyclic = new CyclicNode { Label = "root" };
        cyclic.Next = cyclic;
        var cycleAllow = new XmlSerializerOptions { IgnoreReferenceCycles = true };
        string expectedCycle = XmlSerializer.Serialize(cyclic, cycleAllow);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, cyclic, cycleAllow))).ShouldBe(expectedCycle);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, cyclic)));

        // 5. [XmlText] + namespaces + xml:space="preserve"
        var nsModel = new NamespacedTextModel { Space = "preserve", Text = "  kept  " };
        var nsOpts = new XmlSerializerOptions { WriteIndented = true, NewLine = "\n" };
        string expectedNs = XmlSerializer.Serialize(nsModel, nsOpts);
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, nsModel, nsOpts))).ShouldBe(expectedNs);

        // 6. MaxDepth enforcement
        var deep = new CyclicNode { Label = "a", Next = new CyclicNode { Label = "b" } };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, deep, new XmlSerializerOptions { MaxDepth = 1 })));

        // 7. XML 1.0 Fourth Edition name enforcement
        var fifthOnlyInfo = new XmlTypeInfo<StreamingCustomer>("elem\u037F", () => new StreamingCustomer(), []);
        var fourthOpts = new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { _ = XmlSerializer.SerializeAsync(new Pipe().Writer, new StreamingCustomer(), fourthOpts, fifthOnlyInfo); });
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, new StreamingCustomer(), new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth }, fifthOnlyInfo))).ShouldBe("<elem\u037F />");
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Large_poco_order_streams_incrementally_with_exact_sync_parity_on_pipe_and_stream(bool indented)
    {
        const int lineCount = 8_000;
        var lines = new List<StreamingLine>(lineCount);
        for (int i = 0; i < lineCount; i++)
        {
            lines.Add(new StreamingLine
            {
                Sku = "SKU-" + i.ToString(CultureInfo.InvariantCulture),
                Quantity = (i % 7) + 1,
                UnitPrice = 10.25m + (i % 50) * 0.50m
            });
        }

        var order = new StreamingFastOrder
        {
            OrderId = 42_000,
            Customer = "Contoso & Sons <West>",
            Total = 123_456.78m,
            CreatedUtc = new DateTime(2026, 6, 15, 12, 30, 45, DateTimeKind.Utc),
            Lines = lines
        };

        var options = new XmlSerializerOptions
        {
            WriteIndented = indented,
            NewLine = "\n",
            DefaultBufferSize = 16 * 1024
        };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(order, options);
        (expected.Length > 500_000).ShouldBeTrue();

        // Stream incremental flush check
        using var countingStream = new CountingWriteStream();
        await XmlSerializer.SerializeAsync(countingStream, order, options);
        countingStream.TotalBytes.ShouldBe(expected.Length);
        (countingStream.WriteCalls >= 25).ShouldBeTrue($"Expected >=25 chunked writes, got {countingStream.WriteCalls}");
        (countingStream.MaxWriteBytes <= 32 * 1024).ShouldBeTrue($"Expected bounded write slices <=32 KiB, got {countingStream.MaxWriteBytes}");
        countingStream.FlushCalls.ShouldBe(1);

        // Stream byte-for-byte parity
        using (var ms = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(ms, order, options);
            ms.ToArray().ShouldBe(expected);
        }

        // PipeWriter byte-for-byte parity
        string pipeText = await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, order, options));
        pipeText.ShouldBe(s_utf8.GetString(expected));
    }

    [Test]
    public async Task Fast_streaming_poco_handles_empty_root_nested_collections_large_strings_and_errors()
    {
        // 1. Empty root & empty nested elements with IgnoreNullValues / WhenWritingDefault
        var emptyOrder = new StreamingFastOrder { OrderId = 0, Customer = null, Total = 0m, CreatedUtc = default, Lines = null };
        foreach (var opts in new[]
        {
            new XmlSerializerOptions { IgnoreNullValues = true },
            new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault },
            new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault, WriteIndented = true, NewLine = "\n" }
        })
        {
            string expected = XmlSerializer.Serialize(emptyOrder, opts);
            (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, emptyOrder, opts))).ShouldBe(expected);
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, emptyOrder, opts);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }

        // 2. Nested wrapper containing a large inner collection + large string with surrogate pair across 4096-char boundary
        var wrapper = new StreamingFastWrapper
        {
            Tag = "wrap&1",
            EmptyChild = new StreamingFastOrder { OrderId = 0, Customer = null, Total = 0m, CreatedUtc = default, Lines = null },
            BigNote = new string('x', 4095) + "😀" + new string('y', 5000) + "<&>\r\n",
            Strings = [new string('a', 4095) + "😀" + new string('b', 4500), "", null, "ok"],
            Inner = new StreamingFastOrder
            {
                OrderId = 7,
                Customer = "Inner",
                Total = 9.99m,
                CreatedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                Lines = Enumerable.Range(0, 600).Select(i => new StreamingLine { Sku = "S-" + i.ToString(CultureInfo.InvariantCulture), Quantity = 1, UnitPrice = 1.5m }).ToList()
            }
        };

        foreach (bool indented in new[] { false, true })
        {
            var opts = new XmlSerializerOptions
            {
                WriteIndented = indented,
                NewLine = "\n",
                DefaultBufferSize = 4096,
                DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault
            };
            string expected = XmlSerializer.Serialize(wrapper, opts);
            (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, wrapper, opts), pauseThreshold: 8192)).ShouldBe(expected);
            using var ms = new MemoryStream();
            await XmlSerializer.SerializeAsync(ms, wrapper, opts);
            s_utf8.GetString(ms.ToArray()).ShouldBe(expected);
        }

        // 3. Early PipeReader completion stops cleanly without throwing
        var completedPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        await completedPipe.Reader.CompleteAsync();
        await XmlSerializer.SerializeAsync(completedPipe.Writer, wrapper, new XmlSerializerOptions { DefaultBufferSize = 2048 });

        // 4. Invalid XML char in large POCO string throws ArgumentException cleanly
        var badWrapper = new StreamingFastWrapper { BigNote = new string('z', 5000) + "\ud800" };
        using var badStream = new CountingWriteStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentException>(() => XmlSerializer.SerializeAsync(badStream, badWrapper, new XmlSerializerOptions { DefaultBufferSize = 2048 }));
        badStream.FlushCalls.ShouldBe(0);

        // 5. Multi-megabyte string inside a flat nested POCO property & inside List<FlatPoco> streams in bounded chunks
        string bigSurrogateBody = new string('m', 4095) + "😀" + string.Concat(Enumerable.Repeat("chunk<&>Ω ", 60_000));
        var flatLeafWrapper = new StreamingFlatLeafWrapper
        {
            Leaf = new StreamingFlatLeaf { Id = 1, Body = bigSurrogateBody },
            Leaves =
            [
                new StreamingFlatLeaf { Id = 2, Body = "short" },
                new StreamingFlatLeaf { Id = 3, Body = bigSurrogateBody },
                new StreamingFlatLeaf { Id = 4, Body = "tail" }
            ]
        };
        var boundedOpts = new XmlSerializerOptions { DefaultBufferSize = 16 * 1024 };
        byte[] expectedFlat = XmlSerializer.SerializeToUtf8Bytes(flatLeafWrapper, boundedOpts);

        using var leafCountingStream = new CountingWriteStream();
        await XmlSerializer.SerializeAsync(leafCountingStream, flatLeafWrapper, boundedOpts);
        leafCountingStream.TotalBytes.ShouldBe(expectedFlat.Length);
        (leafCountingStream.WriteCalls >= 50).ShouldBeTrue($"Expected >=50 chunked writes for flat leaf strings, got {leafCountingStream.WriteCalls}");
        (leafCountingStream.MaxWriteBytes <= 32 * 1024).ShouldBeTrue($"Expected bounded writes <=32 KiB for flat leaf strings, got {leafCountingStream.MaxWriteBytes}");
        leafCountingStream.FlushCalls.ShouldBe(1);

        using (var leafMs = new MemoryStream())
        {
            await XmlSerializer.SerializeAsync(leafMs, flatLeafWrapper, boundedOpts);
            leafMs.ToArray().ShouldBe(expectedFlat);
        }
        (await ReadPipeAsync(pw => XmlSerializer.SerializeAsync(pw, flatLeafWrapper, boundedOpts))).ShouldBe(s_utf8.GetString(expectedFlat));

        // Top-level List<FlatPoco> with large string also stays bounded
        using var topListStream = new CountingWriteStream();
        await XmlSerializer.SerializeAsync(topListStream, flatLeafWrapper.Leaves, boundedOpts);
        (topListStream.WriteCalls >= 25).ShouldBeTrue();
        (topListStream.MaxWriteBytes <= 32 * 1024).ShouldBeTrue();

        // 6. Non-SZ 1D array with non-zero lower bound rejects with NotSupportedException (matching sync Serialize)
        Array nonZeroBound = Array.CreateInstance(typeof(int), [3], [1]);
        nonZeroBound.SetValue(10, 1);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(nonZeroBound, nonZeroBound.GetType()));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync(Stream.Null, nonZeroBound, nonZeroBound.GetType()); });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => { _ = XmlSerializer.SerializeAsync(new Pipe().Writer, nonZeroBound, nonZeroBound.GetType()); });
    }

    public sealed class StreamingFlatLeaf
    {
        public int Id { get; set; }
        public string Body { get; set; } = string.Empty;
    }

    public sealed class StreamingFlatLeafWrapper
    {
        public StreamingFlatLeaf? Leaf { get; set; }
        public List<StreamingFlatLeaf> Leaves { get; set; } = [];
    }

    [XmlRoot("FastOrder", Namespace = "urn:fast:order")]
    public sealed class StreamingFastOrder
    {
        [XmlAttribute("id")]
        public int OrderId { get; set; }
        public string? Customer { get; set; }
        public decimal Total { get; set; }
        public DateTime CreatedUtc { get; set; }

        [XmlArrayItem("Line")]
        public List<StreamingLine>? Lines { get; set; }
    }

    public sealed class StreamingFastWrapper
    {
        [XmlAttribute("tag")]
        public string? Tag { get; set; }
        public StreamingFastOrder? EmptyChild { get; set; }
        public string? BigNote { get; set; }
        public List<string?>? Strings { get; set; }
        public StreamingFastOrder? Inner { get; set; }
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
