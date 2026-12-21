using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using System.Text.Xml.Internal;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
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

[XmlRoot("CompactHello")]
public sealed class FlatCompactHelloMessage
{
    [XmlText]
    public string Message { get; set; } = "";
}

[XmlRoot("Hello")]
public sealed class FlatHelloMessage
{
    [XmlElement("message")]
    public string Message { get; set; } = "";
}

[XmlRoot("FlatRequired")]
public sealed class FlatRequiredMessage
{
    [XmlRequired]
    [XmlAttribute("id")]
    public string? Text { get; set; }
}

public sealed class FlatNestedChild
{
    [XmlAttribute("tag")]
    public string? Tag { get; set; }

    [XmlElement("Body")]
    public string? Body { get; set; }
}

public sealed class FlatNestedParent
{
    [XmlElement("Name")]
    public string? Name { get; set; }

    [XmlElement("Child")]
    public FlatNestedChild? Child { get; set; }
}

public sealed class FlatScalarOnly
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("Active")]
    public bool Active { get; set; }

    [XmlElement("Amount")]
    public decimal Amount { get; set; }
}

[XmlSerializable(typeof(StreamOrder))]
[XmlSerializable(typeof(StreamLine))]
[XmlSerializable(typeof(StreamRequiredUnwrapped))]
[XmlSerializable(typeof(StreamOuterNested))]
[XmlSerializable(typeof(StreamBinaryText))]
[XmlSerializable(typeof(StreamCompactOrder))]
[XmlSerializable(typeof(FlatCompactHelloMessage))]
[XmlSerializable(typeof(FlatHelloMessage))]
[XmlSerializable(typeof(FlatRequiredMessage))]
[XmlSerializable(typeof(FlatNestedChild))]
[XmlSerializable(typeof(FlatNestedParent))]
[XmlSerializable(typeof(FlatScalarOnly))]
public sealed partial class StreamTestContext : XmlSerializerContext
{
}

[XmlSerializable(typeof(FlatCompactHelloMessage))]
[XmlSerializable(typeof(FlatHelloMessage))]
[XmlSerializable(typeof(FlatRequiredMessage))]
[XmlSerializable(typeof(FlatNestedChild))]
[XmlSerializable(typeof(FlatNestedParent))]
[XmlSerializable(typeof(FlatScalarOnly))]
public sealed partial class FlatOnlyPipeTestContext : XmlSerializerContext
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

    private sealed class BackpressurePipeWriter : PipeWriter
    {
        private readonly ArrayBufferWriter<byte> _inner = new();
        private readonly TaskCompletionSource<FlushResult> _flushTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int FlushCount { get; private set; }
        public byte[] ToArray() => _inner.WrittenSpan.ToArray();

        public void CompleteFlush(bool isCanceled) =>
            _flushTcs.TrySetResult(new FlushResult(isCanceled: isCanceled, isCompleted: false));

        public override void Advance(int bytes) => _inner.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => _inner.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => _inner.GetSpan(sizeHint);
        public override void CancelPendingFlush() => _flushTcs.TrySetResult(new FlushResult(isCanceled: true, isCompleted: false));
        public override void Complete(Exception? exception = null) { }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            FlushCount++;
            return new ValueTask<FlushResult>(_flushTcs.Task);
        }
    }

    private sealed class NonMemoryWrapperStream : Stream
    {
        private readonly MemoryStream _inner = new();
        public byte[] ToArray() => _inner.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _inner.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlatModels_UseSyncPipeFastPath_InMixedAndFlatOnlyContexts(bool flatOnly)
    {
        XmlSerializerContext context = flatOnly ? new FlatOnlyPipeTestContext() : new StreamTestContext();
        var compact = new FlatCompactHelloMessage { Message = "Hello, World!" };
        var hello = new FlatHelloMessage { Message = "Hello, World!" };
        var nested = new FlatNestedParent { Name = "Parent", Child = new FlatNestedChild { Tag = "t1", Body = "Inner" } };
        var scalarOnly = new FlatScalarOnly { Id = 7, Active = true, Amount = 12.34m };

        // Generic SerializeAsync<T>
        byte[] expectedCompact = XmlSerializer.SerializeToUtf8Bytes(compact, context);
        var pipeCompact = new CountingPipeWriter();
        Task tCompact = XmlSerializer.SerializeAsync(pipeCompact, compact, context);
        Assert.True(tCompact.IsCompletedSuccessfully);
        await tCompact;
        Assert.Equal(expectedCompact, pipeCompact.ToArray());
        Assert.Equal(1, pipeCompact.FlushCount);

        // Non-generic SerializeAsync(object?, Type)
        var pipeCompactNonGen = new CountingPipeWriter();
        Task tCompactNonGen = XmlSerializer.SerializeAsync(pipeCompactNonGen, (object)compact, typeof(FlatCompactHelloMessage), context);
        Assert.True(tCompactNonGen.IsCompletedSuccessfully);
        await tCompactNonGen;
        Assert.Equal(expectedCompact, pipeCompactNonGen.ToArray());
        Assert.Equal(1, pipeCompactNonGen.FlushCount);

        // Flat [XmlElement] string model (generic & non-generic)
        byte[] expectedHello = XmlSerializer.SerializeToUtf8Bytes(hello, context);
        var pipeHello = new CountingPipeWriter();
        Task tHello = XmlSerializer.SerializeAsync(pipeHello, hello, context);
        Assert.True(tHello.IsCompletedSuccessfully);
        await tHello;
        Assert.Equal(expectedHello, pipeHello.ToArray());
        Assert.Equal(1, pipeHello.FlushCount);

        var pipeHelloNonGen = new CountingPipeWriter();
        Task tHelloNonGen = XmlSerializer.SerializeAsync(pipeHelloNonGen, (object)hello, typeof(FlatHelloMessage), context);
        Assert.True(tHelloNonGen.IsCompletedSuccessfully);
        await tHelloNonGen;
        Assert.Equal(expectedHello, pipeHelloNonGen.ToArray());
        Assert.Equal(1, pipeHelloNonGen.FlushCount);

        // Nested flat model and scalar-only flat model
        byte[] expectedNested = XmlSerializer.SerializeToUtf8Bytes(nested, context);
        var pipeNested = new CountingPipeWriter();
        Task tNested = XmlSerializer.SerializeAsync(pipeNested, nested, context);
        Assert.True(tNested.IsCompletedSuccessfully);
        await tNested;
        Assert.Equal(expectedNested, pipeNested.ToArray());
        Assert.Equal(1, pipeNested.FlushCount);

        byte[] expectedScalar = XmlSerializer.SerializeToUtf8Bytes(scalarOnly, context);
        var pipeScalar = new CountingPipeWriter();
        Task tScalar = XmlSerializer.SerializeAsync(pipeScalar, scalarOnly, context);
        Assert.True(tScalar.IsCompletedSuccessfully);
        await tScalar;
        Assert.Equal(expectedScalar, pipeScalar.ToArray());
        Assert.Equal(1, pipeScalar.FlushCount);

        // Pre-canceled token on TrySerializeAsync: canceled Task, 0 bytes, 0 flushes.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceledPipe = new CountingPipeWriter();
        Assert.True(context.TrySerializeAsync(typeof(FlatCompactHelloMessage), compact, canceledPipe, cts.Token, out Task? canceledTask));
        Assert.True(canceledTask!.IsCanceled);
        Assert.Empty(canceledPipe.ToArray());
        Assert.Equal(0, canceledPipe.FlushCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlatModels_ErrorsReturnFaultedTask_NeverThrowSynchronously(bool flatOnly)
    {
        XmlSerializerContext context = flatOnly ? new FlatOnlyPipeTestContext() : new StreamTestContext();

        // 1. Null [XmlText]
        var nullText = new FlatCompactHelloMessage { Message = null! };
        var pipe1 = new CountingPipeWriter();
        Task t1 = XmlSerializer.SerializeAsync(pipe1, nullText, context);
        Assert.True(t1.IsFaulted);
        await Assert.ThrowsAsync<XmlProcessingException>(() => t1);
        Assert.Empty(pipe1.ToArray());
        Assert.Equal(0, pipe1.FlushCount);

        // 2. Invalid XML char
        var badChar = new FlatCompactHelloMessage { Message = "bad\u0001char" };
        var pipe2 = new CountingPipeWriter();
        Task t2 = XmlSerializer.SerializeAsync(pipe2, badChar, context);
        Assert.True(t2.IsFaulted);
        await Assert.ThrowsAnyAsync<Exception>(() => t2);
        Assert.Empty(pipe2.ToArray());
        Assert.Equal(0, pipe2.FlushCount);

        // 3. Required member violation
        var reqNull = new FlatRequiredMessage { Text = null };
        var pipe3 = new CountingPipeWriter();
        Task t3 = XmlSerializer.SerializeAsync(pipe3, reqNull, context);
        Assert.True(t3.IsFaulted);
        await Assert.ThrowsAsync<XmlProcessingException>(() => t3);
        Assert.Empty(pipe3.ToArray());
        Assert.Equal(0, pipe3.FlushCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlatModels_FallbackOnOversized_SmallBuffer_AndIndented(bool flatOnly)
    {
        var defaultOpts = new XmlSerializerOptions { DefaultBufferSize = 4096 };
        XmlSerializerContext defaultCtx = flatOnly ? new FlatOnlyPipeTestContext(defaultOpts) : new StreamTestContext(defaultOpts);

        // Oversized [XmlText] string (> 4096)
        var oversized = new FlatCompactHelloMessage { Message = new string('x', 10_000) };
        var oversizedPipe = new CountingPipeWriter();
        Assert.False(defaultCtx.TrySerializeAsync(typeof(FlatCompactHelloMessage), oversized, oversizedPipe, CancellationToken.None, out Task? t1));
        Assert.Null(t1);
        await XmlSerializer.SerializeAsync(oversizedPipe, oversized, defaultCtx);
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(oversized, defaultCtx), oversizedPipe.ToArray());
        Assert.True(oversizedPipe.FlushCount > 1);

        // Oversized nested flat child
        var oversizedNested = new FlatNestedParent
        {
            Name = "Outer",
            Child = new FlatNestedChild { Tag = "t", Body = new string('y', 5_000) },
        };
        var nestedPipe = new CountingPipeWriter();
        Assert.False(defaultCtx.TrySerializeAsync(typeof(FlatNestedParent), oversizedNested, nestedPipe, CancellationToken.None, out Task? tNested));
        Assert.Null(tNested);
        await XmlSerializer.SerializeAsync(nestedPipe, oversizedNested, defaultCtx);
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(oversizedNested, defaultCtx), nestedPipe.ToArray());

        // DefaultBufferSize < 4096
        var smallBufOpts = new XmlSerializerOptions { DefaultBufferSize = 1024 };
        XmlSerializerContext smallBufCtx = flatOnly ? new FlatOnlyPipeTestContext(smallBufOpts) : new StreamTestContext(smallBufOpts);
        var compact = new FlatCompactHelloMessage { Message = "hi" };
        var smallBufPipe = new CountingPipeWriter();
        Assert.False(smallBufCtx.TrySerializeAsync(typeof(FlatCompactHelloMessage), compact, smallBufPipe, CancellationToken.None, out Task? t2));
        Assert.Null(t2);
        await XmlSerializer.SerializeAsync(smallBufPipe, compact, smallBufCtx);
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(compact, smallBufCtx), smallBufPipe.ToArray());

        // WriteIndented = true
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true, DefaultBufferSize = 4096 };
        XmlSerializerContext indentedCtx = flatOnly ? new FlatOnlyPipeTestContext(indentedOpts) : new StreamTestContext(indentedOpts);
        var hello = new FlatHelloMessage { Message = "hi" };
        var indentedPipe = new CountingPipeWriter();
        Assert.False(indentedCtx.TrySerializeAsync(typeof(FlatHelloMessage), hello, indentedPipe, CancellationToken.None, out Task? t3));
        Assert.Null(t3);
        await XmlSerializer.SerializeAsync(indentedPipe, hello, indentedCtx);
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(hello, indentedCtx), indentedPipe.ToArray());
    }

    [Fact]
    public async Task FlatModel_BackpressureFlush_AwaitsCompletion_AndThrowsOnCanceledFlushResult()
    {
        var context = new FlatOnlyPipeTestContext();
        var compact = new FlatCompactHelloMessage { Message = "backpressure" };

        var okPipe = new BackpressurePipeWriter();
        Task okTask = XmlSerializer.SerializeAsync(okPipe, compact, context);
        Assert.False(okTask.IsCompleted);
        Assert.Equal(1, okPipe.FlushCount);
        okPipe.CompleteFlush(isCanceled: false);
        await okTask;
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(compact, context), okPipe.ToArray());

        var cancelPipe = new BackpressurePipeWriter();
        Task cancelTask = XmlSerializer.SerializeAsync(cancelPipe, compact, context);
        Assert.False(cancelTask.IsCompleted);
        Assert.Equal(1, cancelPipe.FlushCount);
        cancelPipe.CompleteFlush(isCanceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelTask);
    }

    [Fact]
    public async Task Reflection_FlatCompactTextAndElement_UseBoundedSyncPath_AndNonMemoryStreamRoundTrips()
    {
        var options = new XmlSerializerOptions { DefaultBufferSize = 4096 };
        var compact = new FlatCompactHelloMessage { Message = "Hello, Reflection!" };
        byte[] expectedCompact = XmlSerializer.SerializeToUtf8Bytes(compact, options);

        // PipeWriter bounded sync fast path for reflection [XmlText]
        var pipe = new CountingPipeWriter();
        Task tSmall = XmlSerializer.SerializeAsync(pipe, compact, options);
        Assert.True(tSmall.IsCompletedSuccessfully);
        await tSmall;
        Assert.Equal(expectedCompact, pipe.ToArray());
        Assert.Equal(1, pipe.FlushCount);

        // Oversized reflection [XmlText] falls back cleanly with incremental flushing
        var oversized = new FlatCompactHelloMessage { Message = new string('z', 10_000) };
        var bigPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(bigPipe, oversized, options);
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(oversized, options), bigPipe.ToArray());
        Assert.True(bigPipe.FlushCount > 1);

        // Non-memory Stream round-trip for flat [XmlText] and [XmlElement]
        var textStream = new NonMemoryWrapperStream();
        await XmlSerializer.SerializeAsync(textStream, compact, options);
        Assert.Equal(expectedCompact, textStream.ToArray());

        var hello = new FlatHelloMessage { Message = "Hello, Stream!" };
        var elemStream = new NonMemoryWrapperStream();
        await XmlSerializer.SerializeAsync(elemStream, hello, options);
        Assert.Equal(XmlSerializer.SerializeToUtf8Bytes(hello, options), elemStream.ToArray());
    }

    [Fact]
    public void ReflectionFastWrite_ResolveAutoProperty_AcceptsStatelessCompilerLambda_RejectsCapturingClosure()
    {
        var context = new FlatOnlyPipeTestContext();
        XmlTypeInfo? generatedInfo = context.GetTypeInfo(typeof(FlatHelloMessage));
        Assert.NotNull(generatedInfo);
        Assert.NotEmpty(generatedInfo!.PropertyArray);

        MethodInfo resolveAuto = typeof(ReflectionFastWrite).GetMethod("ResolveAutoProperty", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(resolveAuto);

        // Actual source-generated static lambda getter (cached <>c.<>9 target or static) resolves.
        XmlPropertyInfo generatedProp = generatedInfo.PropertyArray[0];
        Assert.NotNull(resolveAuto.Invoke(null, [typeof(FlatHelloMessage), generatedProp]));

        // Plan constructed with that getter preserves CanPrecompute == true.
        var model = new FlatHelloMessage { Message = "check" };
        var statelessInfo = new XmlTypeInfo<FlatHelloMessage>("Hello", null, [generatedProp]);
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(model, typeof(FlatHelloMessage), XmlSerializer.DefaultOptions, rootInfo: statelessInfo, out var plan));
        Assert.NotNull(plan);
        Assert.True(plan!.CanPrecompute);

        // Capturing closure target has instance state and must be rejected.
        string prefix = "captured:";
        Func<object, object?> capturingGetter = o => prefix + ((FlatHelloMessage)o).Message;
        var capturingProp = new XmlPropertyInfo("message", typeof(string), capturingGetter, static (o, v) => ((FlatHelloMessage)o).Message = (string)v!);
        Assert.NotNull(capturingGetter.Target);
        Assert.Null(resolveAuto.Invoke(null, [typeof(FlatHelloMessage), capturingProp]));

        var capturingInfo = new XmlTypeInfo<FlatHelloMessage>("Hello", null, [capturingProp]);
        Assert.True(ReflectionFastWrite.TryGetEligiblePlan(model, typeof(FlatHelloMessage), XmlSerializer.DefaultOptions, rootInfo: capturingInfo, out var capturingPlan));
        Assert.NotNull(capturingPlan);
        Assert.False(capturingPlan!.CanPrecompute);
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
