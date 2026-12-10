using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml.Serialization;
using Xunit;

namespace System.Text.Xml.Tests;

[XmlRoot("StreamOrder", Namespace = "urn:stx:stream")]
public sealed class StreamOrder
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlPropertyOrder(1)]
    [XmlElement("Customer", Namespace = "urn:stx:stream")]
    public string? Customer { get; set; }

    [XmlPropertyOrder(2)]
    [XmlElement("Lines", Namespace = "urn:stx:stream")]
    [XmlArrayItem("Line", Namespace = "urn:stx:stream")]
    public List<StreamLine>? Lines { get; set; }

    [XmlPropertyOrder(3)]
    [XmlElement("Tags", Namespace = "urn:stx:stream", IsUnwrapped = true)]
    public string[]? Tags { get; set; }

    [XmlPropertyOrder(4)]
    [XmlElement("Notes", Namespace = "urn:stx:stream")]
    public IEnumerable<string>? Notes { get; set; }

    [XmlPropertyOrder(5)]
    [XmlElement("Attachment", Namespace = "urn:stx:stream")]
    public byte[]? Attachment { get; set; }
}

public sealed class StreamLine
{
    [XmlAttribute("seq")]
    public int Sequence { get; set; }

    [XmlElement("Sku", Namespace = "urn:stx:stream")]
    public string? Sku { get; set; }

    [XmlElement("Qty", Namespace = "urn:stx:stream")]
    public int Quantity { get; set; }

    [XmlElement("Price", Namespace = "urn:stx:stream")]
    public decimal Price { get; set; }
}

public sealed class StreamRequiredUnwrapped
{
    [XmlRequired]
    [XmlElement("Item", IsUnwrapped = true)]
    public List<string>? Items { get; set; }
}

public sealed class StreamOuterNested
{
    public string? Header { get; set; }
    public StreamOrder? Inner { get; set; }
    public string? Footer { get; set; }
}

public sealed class StreamBinaryText
{
    [XmlAttribute("name")]
    public string? Name { get; set; }

    [XmlText]
    public byte[]? Data { get; set; }
}

public sealed class StreamCompactOrder
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    public List<StreamLine>? Lines { get; set; }
}

[XmlSerializable(typeof(StreamOrder))]
[XmlSerializable(typeof(StreamLine))]
[XmlSerializable(typeof(StreamRequiredUnwrapped))]
[XmlSerializable(typeof(StreamOuterNested))]
[XmlSerializable(typeof(StreamBinaryText))]
[XmlSerializable(typeof(StreamCompactOrder))]
public sealed partial class StreamTestContext : XmlSerializerContext
{
}

public sealed class SourceGenPipeStreamingTests
{

    private sealed class CountingPipeWriter : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _inner = new();
        private readonly int _cancelOnFlushNumber;
        private readonly int _completeOnFlushNumber;
        private readonly CancellationTokenSource? _cts;

        public CountingPipeWriter(int cancelOnFlushNumber = -1, int completeOnFlushNumber = -1, CancellationTokenSource? cts = null)
        {
            _cancelOnFlushNumber = cancelOnFlushNumber;
            _completeOnFlushNumber = completeOnFlushNumber;
            _cts = cts;
        }

        public int FlushCount { get; private set; }
        public int MaxUnflushedBytes { get; private set; }
        private int _currentUnflushed;

        public byte[] ToArray() => _inner.WrittenSpan.ToArray();

        public override void Advance(int bytes)
        {
            _inner.Advance(bytes);
            _currentUnflushed += bytes;
            if (_currentUnflushed > MaxUnflushedBytes)
                MaxUnflushedBytes = _currentUnflushed;
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => _inner.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _inner.GetSpan(sizeHint);
        public override void CancelPendingFlush() { }
        public override void Complete(Exception? exception = null) { }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            FlushCount++;
            _currentUnflushed = 0;
            if (_cancelOnFlushNumber > 0 && FlushCount == _cancelOnFlushNumber)
            {
                _cts?.Cancel();
                return new ValueTask<FlushResult>(new FlushResult(isCanceled: true, isCompleted: false));
            }
            if (_completeOnFlushNumber > 0 && FlushCount == _completeOnFlushNumber)
            {
                return new ValueTask<FlushResult>(new FlushResult(isCanceled: false, isCompleted: true));
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<FlushResult>(new FlushResult(isCanceled: false, isCompleted: false));
        }
    }

    private static StreamOrder CreateLargeOrder(int lineCount, int attachmentBytes)
    {
        var lines = new List<StreamLine>(lineCount);
        for (int i = 0; i < lineCount; i++)
        {
            lines.Add(new StreamLine
            {
                Sequence = i + 1,
                Sku = $"SKU-{i:D6}&<test>",
                Quantity = (i % 7) + 1,
                Price = 12.34m + i * 0.01m,
            });
        }

        byte[]? attachment = null;
        if (attachmentBytes > 0)
        {
            attachment = new byte[attachmentBytes];
            for (int i = 0; i < attachment.Length; i++)
                attachment[i] = (byte)(i * 31 + 7);
        }

        return new StreamOrder
        {
            Id = "ORD-999",
            Customer = "Acme Health & Wellness",
            Lines = lines,
            Tags = ["urgent", "priority", "healthcare"],
            Notes = YieldNotes(40),
            Attachment = attachment,
        };

        static IEnumerable<string> YieldNotes(int count)
        {
            for (int i = 0; i < count; i++)
                yield return $"note-{i:D3}";
        }
    }

    [Theory]
    [InlineData(false, XmlIgnoreCondition.Never)]
    [InlineData(true, XmlIgnoreCondition.Never)]
    [InlineData(false, XmlIgnoreCondition.WhenWritingNull)]
    [InlineData(true, XmlIgnoreCondition.WhenWritingNull)]
    [InlineData(false, XmlIgnoreCondition.WhenWritingDefault)]
    [InlineData(true, XmlIgnoreCondition.WhenWritingDefault)]
    public async Task LargeOrder_StreamsInChunks_AndMatchesBufferedOutputByteForByte(bool indented, XmlIgnoreCondition ignoreCondition)
    {
        var options = new XmlSerializerOptions
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = ignoreCondition,
            DefaultBufferSize = 4096,
        };
        var context = new StreamTestContext(options);
        StreamOrder order = CreateLargeOrder(lineCount: 400, attachmentBytes: 18_000);

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(order, context);

        var pipe = new CountingPipeWriter();
        Assert.True(context.TrySerializeAsync(typeof(StreamOrder), order, pipe, CancellationToken.None, out Task? task));
        await task!;

        Assert.Equal(expected, pipe.ToArray());
        Assert.True(pipe.FlushCount >= 10, $"Expected incremental chunk flushing (>= 10 flushes), got {pipe.FlushCount}.");
        Assert.True(pipe.MaxUnflushedBytes < expected.Length / 2, $"Expected bounded chunking, got max unflushed {pipe.MaxUnflushedBytes} vs total {expected.Length}.");

        // Also verify via XmlSerializer.SerializeAsync(PipeWriter, ...) end-to-end dispatch
        var pipeViaApi = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(pipeViaApi, order, context);
        Assert.Equal(expected, pipeViaApi.ToArray());
        Assert.True(pipeViaApi.FlushCount >= 10);
    }

    [Fact]
    public async Task SmallOrder_UsesSyncPipeFastPath_AndMatchesBufferedOutput()
    {
        var context = new StreamTestContext();
        var small = new StreamCompactOrder
        {
            Id = "SM-1",
            Lines =
            [
                new StreamLine { Sequence = 1, Sku = "A", Quantity = 2, Price = 9.99m },
                new StreamLine { Sequence = 2, Sku = "B", Quantity = 1, Price = 4.50m },
            ],
        };

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(small, context);
        var pipe = new CountingPipeWriter();
        Assert.True(context.TrySerializeAsync(typeof(StreamCompactOrder), small, pipe, CancellationToken.None, out Task? task));
        Assert.True(task!.IsCompletedSuccessfully);
        await task;

        Assert.Equal(expected, pipe.ToArray());
        Assert.Equal(1, pipe.FlushCount);

        // Pre-canceled token must not write any bytes before returning a canceled Task.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceledPipe = new CountingPipeWriter();
        Assert.True(context.TrySerializeAsync(typeof(StreamCompactOrder), small, canceledPipe, cts.Token, out Task? canceledTask));
        Assert.True(canceledTask!.IsCanceled);
        Assert.Empty(canceledPipe.ToArray());
        Assert.Equal(0, canceledPipe.FlushCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyAndNullMembers_SelfCloseAndMatchBufferedOutput(bool indented)
    {
        var options = new XmlSerializerOptions
        {
            WriteIndented = indented,
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
            DefaultBufferSize = 4096,
        };
        var context = new StreamTestContext(options);
        var emptyOrder = new StreamOrder();

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(emptyOrder, context);
        var pipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(pipe, emptyOrder, context);

        Assert.Equal(expected, pipe.ToArray());
        Assert.Equal("<StreamOrder xmlns=\"urn:stx:stream\" />", Encoding.UTF8.GetString(pipe.ToArray()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedStreamableModel_AndBinaryXmlText_MatchBufferedOutput(bool indented)
    {
        var options = new XmlSerializerOptions
        {
            WriteIndented = indented,
            DefaultBufferSize = 4096,
        };
        var context = new StreamTestContext(options);

        var outer = new StreamOuterNested
        {
            Header = "H1",
            Inner = CreateLargeOrder(lineCount: 150, attachmentBytes: 12_000),
            Footer = "F1",
        };
        byte[] expectedOuter = XmlSerializer.SerializeToUtf8Bytes(outer, context);
        var outerPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(outerPipe, outer, context);
        Assert.Equal(expectedOuter, outerPipe.ToArray());
        Assert.True(outerPipe.FlushCount >= 5);

        byte[] rawBinary = new byte[20_000];
        for (int i = 0; i < rawBinary.Length; i++) rawBinary[i] = (byte)(i & 0xFF);
        var bin = new StreamBinaryText { Name = "payload.bin", Data = rawBinary };
        byte[] expectedBin = XmlSerializer.SerializeToUtf8Bytes(bin, context);
        var binPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(binPipe, bin, context);
        Assert.Equal(expectedBin, binPipe.ToArray());
        Assert.True(binPipe.FlushCount >= 5);

        var emptyBin = new StreamBinaryText { Name = "empty.bin", Data = [] };
        byte[] expectedEmptyBin = XmlSerializer.SerializeToUtf8Bytes(emptyBin, context);
        var emptyBinPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(emptyBinPipe, emptyBin, context);
        Assert.Equal(expectedEmptyBin, emptyBinPipe.ToArray());
        Assert.Equal("<StreamBinaryText name=\"empty.bin\"></StreamBinaryText>", Encoding.UTF8.GetString(emptyBinPipe.ToArray()));
    }

    [Fact]
    public async Task NonNamespacedUnwrappedCollection_MatchesBufferedOutputWithoutSpuriousXmlns()
    {
        var context = new StreamTestContext(new XmlSerializerOptions { DefaultBufferSize = 4096 });
        var items = new List<string>(60);
        for (int i = 0; i < 60; i++)
            items.Add(i % 10 == 0 ? string.Empty : $"val-{i:D3}");
        var model = new StreamRequiredUnwrapped { Items = items };

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, context);
        var pipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(pipe, model, context);

        Assert.Equal(expected, pipe.ToArray());
        Assert.DoesNotContain("xmlns=\"\"", Encoding.UTF8.GetString(pipe.ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequiredUnwrappedCollection_WhenNull_ReturnsFaultedTaskWithXmlProcessingException(bool indented)
    {
        var context = new StreamTestContext(new XmlSerializerOptions { WriteIndented = indented });
        var model = new StreamRequiredUnwrapped { Items = null };
        var pipe = new CountingPipeWriter();

        // Must return a faulted Task rather than throwing synchronously even on compact small-payload fast path.
        Task serializeTask = XmlSerializer.SerializeAsync(pipe, model, context);
        var ex = await Assert.ThrowsAsync<XmlProcessingException>(() => serializeTask);
        Assert.Equal("Required member 'Item' is null.", ex.Message);
    }

    [Fact]
    public async Task MidStreamCancellation_ThrowsOperationCanceledException()
    {
        var context = new StreamTestContext(new XmlSerializerOptions { DefaultBufferSize = 4096 });
        StreamOrder order = CreateLargeOrder(lineCount: 400, attachmentBytes: 0);

        using var cts = new CancellationTokenSource();
        var pipe = new CountingPipeWriter(cancelOnFlushNumber: 3, cts: cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => XmlSerializer.SerializeAsync(pipe, order, context, cts.Token));
        Assert.Equal(3, pipe.FlushCount);
    }

    [Fact]
    public async Task EarlyPipeCompletion_StopsStreamingGracefully()
    {
        var context = new StreamTestContext(new XmlSerializerOptions { DefaultBufferSize = 4096 });
        StreamOrder order = CreateLargeOrder(lineCount: 400, attachmentBytes: 0);

        var pipe = new CountingPipeWriter(completeOnFlushNumber: 2);
        await XmlSerializer.SerializeAsync(pipe, order, context);

        Assert.Equal(2, pipe.FlushCount);
    }
}
