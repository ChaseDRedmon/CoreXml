using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(false,XmlIgnoreCondition.Never)]
    [TestCase(true,XmlIgnoreCondition.Never)]
    [TestCase(false,XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(true,XmlIgnoreCondition.WhenWritingNull)]
    [TestCase(false,XmlIgnoreCondition.WhenWritingDefault)]
    [TestCase(true,XmlIgnoreCondition.WhenWritingDefault)]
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
        context.TrySerializeAsync(typeof(StreamOrder), order, pipe, CancellationToken.None, out Task? task).ShouldBeTrue();
        await task!;

        pipe.ToArray().ShouldBe(expected);
        (pipe.FlushCount >= 10).ShouldBeTrue($"Expected incremental chunk flushing (>= 10 flushes), got {pipe.FlushCount}.");
        (pipe.MaxUnflushedBytes < expected.Length / 2).ShouldBeTrue($"Expected bounded chunking, got max unflushed {pipe.MaxUnflushedBytes} vs total {expected.Length}.");

        // Also verify via XmlSerializer.SerializeAsync(PipeWriter, ...) end-to-end dispatch
        var pipeViaApi = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(pipeViaApi, order, context);
        pipeViaApi.ToArray().ShouldBe(expected);
        (pipeViaApi.FlushCount >= 10).ShouldBeTrue();
    }

    [Test]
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
        context.TrySerializeAsync(typeof(StreamCompactOrder), small, pipe, CancellationToken.None, out Task? task).ShouldBeTrue();
        task!.IsCompletedSuccessfully.ShouldBeTrue();
        await task;

        pipe.ToArray().ShouldBe(expected);
        pipe.FlushCount.ShouldBe(1);

        // Pre-canceled token must not write any bytes before returning a canceled Task.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceledPipe = new CountingPipeWriter();
        context.TrySerializeAsync(typeof(StreamCompactOrder), small, canceledPipe, cts.Token, out Task? canceledTask).ShouldBeTrue();
        canceledTask!.IsCanceled.ShouldBeTrue();
        canceledPipe.ToArray().ShouldBeEmpty();
        canceledPipe.FlushCount.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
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

        pipe.ToArray().ShouldBe(expected);
        Encoding.UTF8.GetString(pipe.ToArray()).ShouldBe("<StreamOrder xmlns=\"urn:stx:stream\" />");
    }
    [TestCase(false)]
    [TestCase(true)]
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
        outerPipe.ToArray().ShouldBe(expectedOuter);
        (outerPipe.FlushCount >= 5).ShouldBeTrue();

        byte[] rawBinary = new byte[20_000];
        for (int i = 0; i < rawBinary.Length; i++) rawBinary[i] = (byte)(i & 0xFF);
        var bin = new StreamBinaryText { Name = "payload.bin", Data = rawBinary };
        byte[] expectedBin = XmlSerializer.SerializeToUtf8Bytes(bin, context);
        var binPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(binPipe, bin, context);
        binPipe.ToArray().ShouldBe(expectedBin);
        (binPipe.FlushCount >= 5).ShouldBeTrue();

        var emptyBin = new StreamBinaryText { Name = "empty.bin", Data = [] };
        byte[] expectedEmptyBin = XmlSerializer.SerializeToUtf8Bytes(emptyBin, context);
        var emptyBinPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(emptyBinPipe, emptyBin, context);
        emptyBinPipe.ToArray().ShouldBe(expectedEmptyBin);
        Encoding.UTF8.GetString(emptyBinPipe.ToArray()).ShouldBe("<StreamBinaryText name=\"empty.bin\"></StreamBinaryText>");
    }

    [Test]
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

        pipe.ToArray().ShouldBe(expected);
        Encoding.UTF8.GetString(pipe.ToArray()).ShouldNotContain("xmlns=\"\"",Shouldly.Case.Sensitive);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task RequiredUnwrappedCollection_WhenNull_ReturnsFaultedTaskWithXmlProcessingException(bool indented)
    {
        var context = new StreamTestContext(new XmlSerializerOptions { WriteIndented = indented });
        var model = new StreamRequiredUnwrapped { Items = null };
        var pipe = new CountingPipeWriter();

        // Must return a faulted Task rather than throwing synchronously even on compact small-payload fast path.
        Task serializeTask = XmlSerializer.SerializeAsync(pipe, model, context);
        var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => serializeTask);
        ex.Message.ShouldBe("Required member 'Item' is null.");
    }

    [Test]
    public async Task MidStreamCancellation_ThrowsOperationCanceledException()
    {
        var context = new StreamTestContext(new XmlSerializerOptions { DefaultBufferSize = 4096 });
        StreamOrder order = CreateLargeOrder(lineCount: 400, attachmentBytes: 0);

        using var cts = new CancellationTokenSource();
        var pipe = new CountingPipeWriter(cancelOnFlushNumber: 3, cts: cts);

        await Should.ThrowAsync<OperationCanceledException>(            () => XmlSerializer.SerializeAsync(pipe, order, context, cts.Token));
        pipe.FlushCount.ShouldBe(3);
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
    [TestCase(false)]
    [TestCase(true)]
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
        tCompact.IsCompletedSuccessfully.ShouldBeTrue();
        await tCompact;
        pipeCompact.ToArray().ShouldBe(expectedCompact);
        pipeCompact.FlushCount.ShouldBe(1);

        // Non-generic SerializeAsync(object?, Type)
        var pipeCompactNonGen = new CountingPipeWriter();
        Task tCompactNonGen = XmlSerializer.SerializeAsync(pipeCompactNonGen, (object)compact, typeof(FlatCompactHelloMessage), context);
        tCompactNonGen.IsCompletedSuccessfully.ShouldBeTrue();
        await tCompactNonGen;
        pipeCompactNonGen.ToArray().ShouldBe(expectedCompact);
        pipeCompactNonGen.FlushCount.ShouldBe(1);

        // Flat [XmlElement] string model (generic & non-generic)
        byte[] expectedHello = XmlSerializer.SerializeToUtf8Bytes(hello, context);
        var pipeHello = new CountingPipeWriter();
        Task tHello = XmlSerializer.SerializeAsync(pipeHello, hello, context);
        tHello.IsCompletedSuccessfully.ShouldBeTrue();
        await tHello;
        pipeHello.ToArray().ShouldBe(expectedHello);
        pipeHello.FlushCount.ShouldBe(1);

        var pipeHelloNonGen = new CountingPipeWriter();
        Task tHelloNonGen = XmlSerializer.SerializeAsync(pipeHelloNonGen, (object)hello, typeof(FlatHelloMessage), context);
        tHelloNonGen.IsCompletedSuccessfully.ShouldBeTrue();
        await tHelloNonGen;
        pipeHelloNonGen.ToArray().ShouldBe(expectedHello);
        pipeHelloNonGen.FlushCount.ShouldBe(1);

        // Nested flat model and scalar-only flat model
        byte[] expectedNested = XmlSerializer.SerializeToUtf8Bytes(nested, context);
        var pipeNested = new CountingPipeWriter();
        Task tNested = XmlSerializer.SerializeAsync(pipeNested, nested, context);
        tNested.IsCompletedSuccessfully.ShouldBeTrue();
        await tNested;
        pipeNested.ToArray().ShouldBe(expectedNested);
        pipeNested.FlushCount.ShouldBe(1);

        byte[] expectedScalar = XmlSerializer.SerializeToUtf8Bytes(scalarOnly, context);
        var pipeScalar = new CountingPipeWriter();
        Task tScalar = XmlSerializer.SerializeAsync(pipeScalar, scalarOnly, context);
        tScalar.IsCompletedSuccessfully.ShouldBeTrue();
        await tScalar;
        pipeScalar.ToArray().ShouldBe(expectedScalar);
        pipeScalar.FlushCount.ShouldBe(1);

        // Pre-canceled token on TrySerializeAsync: canceled Task, 0 bytes, 0 flushes.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceledPipe = new CountingPipeWriter();
        context.TrySerializeAsync(typeof(FlatCompactHelloMessage), compact, canceledPipe, cts.Token, out Task? canceledTask).ShouldBeTrue();
        canceledTask!.IsCanceled.ShouldBeTrue();
        canceledPipe.ToArray().ShouldBeEmpty();
        canceledPipe.FlushCount.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task FlatModels_ErrorsReturnFaultedTask_NeverThrowSynchronously(bool flatOnly)
    {
        XmlSerializerContext context = flatOnly ? new FlatOnlyPipeTestContext() : new StreamTestContext();

        // 1. Null [XmlText]
        var nullText = new FlatCompactHelloMessage { Message = null! };
        var pipe1 = new CountingPipeWriter();
        Task t1 = XmlSerializer.SerializeAsync(pipe1, nullText, context);
        t1.IsFaulted.ShouldBeTrue();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => t1);
        pipe1.ToArray().ShouldBeEmpty();
        pipe1.FlushCount.ShouldBe(0);

        // 2. Invalid XML char
        var badChar = new FlatCompactHelloMessage { Message = "bad\u0001char" };
        var pipe2 = new CountingPipeWriter();
        Task t2 = XmlSerializer.SerializeAsync(pipe2, badChar, context);
        t2.IsFaulted.ShouldBeTrue();
        await Should.ThrowAsync<Exception>(() => t2);
        pipe2.ToArray().ShouldBeEmpty();
        pipe2.FlushCount.ShouldBe(0);

        // 3. Required member violation
        var reqNull = new FlatRequiredMessage { Text = null };
        var pipe3 = new CountingPipeWriter();
        Task t3 = XmlSerializer.SerializeAsync(pipe3, reqNull, context);
        t3.IsFaulted.ShouldBeTrue();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => t3);
        pipe3.ToArray().ShouldBeEmpty();
        pipe3.FlushCount.ShouldBe(0);
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task FlatModels_FallbackOnOversized_SmallBuffer_AndIndented(bool flatOnly)
    {
        var defaultOpts = new XmlSerializerOptions { DefaultBufferSize = 4096 };
        XmlSerializerContext defaultCtx = flatOnly ? new FlatOnlyPipeTestContext(defaultOpts) : new StreamTestContext(defaultOpts);

        // Oversized [XmlText] string (> 4096)
        var oversized = new FlatCompactHelloMessage { Message = new string('x', 10_000) };
        var oversizedPipe = new CountingPipeWriter();
        defaultCtx.TrySerializeAsync(typeof(FlatCompactHelloMessage), oversized, oversizedPipe, CancellationToken.None, out Task? t1).ShouldBeFalse();
        t1.ShouldBeNull();
        await XmlSerializer.SerializeAsync(oversizedPipe, oversized, defaultCtx);
        oversizedPipe.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(oversized, defaultCtx));
        (oversizedPipe.FlushCount > 1).ShouldBeTrue();

        // Oversized nested flat child
        var oversizedNested = new FlatNestedParent
        {
            Name = "Outer",
            Child = new FlatNestedChild { Tag = "t", Body = new string('y', 5_000) },
        };
        var nestedPipe = new CountingPipeWriter();
        defaultCtx.TrySerializeAsync(typeof(FlatNestedParent), oversizedNested, nestedPipe, CancellationToken.None, out Task? tNested).ShouldBeFalse();
        tNested.ShouldBeNull();
        await XmlSerializer.SerializeAsync(nestedPipe, oversizedNested, defaultCtx);
        nestedPipe.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(oversizedNested, defaultCtx));

        // DefaultBufferSize < 4096
        var smallBufOpts = new XmlSerializerOptions { DefaultBufferSize = 1024 };
        XmlSerializerContext smallBufCtx = flatOnly ? new FlatOnlyPipeTestContext(smallBufOpts) : new StreamTestContext(smallBufOpts);
        var compact = new FlatCompactHelloMessage { Message = "hi" };
        var smallBufPipe = new CountingPipeWriter();
        smallBufCtx.TrySerializeAsync(typeof(FlatCompactHelloMessage), compact, smallBufPipe, CancellationToken.None, out Task? t2).ShouldBeFalse();
        t2.ShouldBeNull();
        await XmlSerializer.SerializeAsync(smallBufPipe, compact, smallBufCtx);
        smallBufPipe.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(compact, smallBufCtx));

        // WriteIndented = true
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true, DefaultBufferSize = 4096 };
        XmlSerializerContext indentedCtx = flatOnly ? new FlatOnlyPipeTestContext(indentedOpts) : new StreamTestContext(indentedOpts);
        var hello = new FlatHelloMessage { Message = "hi" };
        var indentedPipe = new CountingPipeWriter();
        indentedCtx.TrySerializeAsync(typeof(FlatHelloMessage), hello, indentedPipe, CancellationToken.None, out Task? t3).ShouldBeFalse();
        t3.ShouldBeNull();
        await XmlSerializer.SerializeAsync(indentedPipe, hello, indentedCtx);
        indentedPipe.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(hello, indentedCtx));
    }

    [Test]
    public async Task FlatModel_BackpressureFlush_AwaitsCompletion_AndThrowsOnCanceledFlushResult()
    {
        var context = new FlatOnlyPipeTestContext();
        var compact = new FlatCompactHelloMessage { Message = "backpressure" };

        var okPipe = new BackpressurePipeWriter();
        Task okTask = XmlSerializer.SerializeAsync(okPipe, compact, context);
        okTask.IsCompleted.ShouldBeFalse();
        okPipe.FlushCount.ShouldBe(1);
        okPipe.CompleteFlush(isCanceled: false);
        await okTask;
        okPipe.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(compact, context));

        var cancelPipe = new BackpressurePipeWriter();
        Task cancelTask = XmlSerializer.SerializeAsync(cancelPipe, compact, context);
        cancelTask.IsCompleted.ShouldBeFalse();
        cancelPipe.FlushCount.ShouldBe(1);
        cancelPipe.CompleteFlush(isCanceled: true);
        await Should.ThrowAsync<OperationCanceledException>(() => cancelTask);
    }

    [Test]
    public async Task Reflection_FlatCompactTextAndElement_UseBoundedSyncPath_AndNonMemoryStreamRoundTrips()
    {
        var options = new XmlSerializerOptions { DefaultBufferSize = 4096 };
        var compact = new FlatCompactHelloMessage { Message = "Hello, Reflection!" };
        byte[] expectedCompact = XmlSerializer.SerializeToUtf8Bytes(compact, options);

        // PipeWriter bounded sync fast path for reflection [XmlText]
        var pipe = new CountingPipeWriter();
        Task tSmall = XmlSerializer.SerializeAsync(pipe, compact, options);
        tSmall.IsCompletedSuccessfully.ShouldBeTrue();
        await tSmall;
        pipe.ToArray().ShouldBe(expectedCompact);
        pipe.FlushCount.ShouldBe(1);

        // Oversized reflection [XmlText] falls back cleanly with incremental flushing
        var oversized = new FlatCompactHelloMessage { Message = new string('z', 10_000) };
        var bigPipe = new CountingPipeWriter();
        await XmlSerializer.SerializeAsync(bigPipe, oversized, options);
        bigPipe.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(oversized, options));
        (bigPipe.FlushCount > 1).ShouldBeTrue();

        // Non-memory Stream round-trip for flat [XmlText] and [XmlElement]
        var textStream = new NonMemoryWrapperStream();
        await XmlSerializer.SerializeAsync(textStream, compact, options);
        textStream.ToArray().ShouldBe(expectedCompact);

        var hello = new FlatHelloMessage { Message = "Hello, Stream!" };
        var elemStream = new NonMemoryWrapperStream();
        await XmlSerializer.SerializeAsync(elemStream, hello, options);
        elemStream.ToArray().ShouldBe(XmlSerializer.SerializeToUtf8Bytes(hello, options));
    }

    [Test]
    public void ReflectionFastWrite_ResolveAutoProperty_AcceptsStatelessCompilerLambda_RejectsCapturingClosure()
    {
        var context = new FlatOnlyPipeTestContext();
        XmlTypeInfo? generatedInfo = context.GetTypeInfo(typeof(FlatHelloMessage));
        generatedInfo.ShouldNotBeNull();
        (generatedInfo!.PropertyArray).ShouldNotBeEmpty();

        MethodInfo resolveAuto = typeof(ReflectionFastWrite).GetMethod("ResolveAutoProperty", BindingFlags.NonPublic | BindingFlags.Static)!;
        resolveAuto.ShouldNotBeNull();

        // Actual source-generated static lambda getter (cached <>c.<>9 target or static) resolves.
        XmlPropertyInfo generatedProp = generatedInfo.PropertyArray[0];
        resolveAuto.Invoke(null, [typeof(FlatHelloMessage), generatedProp]).ShouldNotBeNull();

        // Plan constructed with that getter preserves CanPrecompute == true.
        var model = new FlatHelloMessage { Message = "check" };
        var statelessInfo = new XmlTypeInfo<FlatHelloMessage>("Hello", null, [generatedProp]);
        ReflectionFastWrite.TryGetEligiblePlan(model, typeof(FlatHelloMessage), XmlSerializer.DefaultOptions, rootInfo: statelessInfo, out var plan).ShouldBeTrue();
        plan.ShouldNotBeNull();
        (plan!.CanPrecompute).ShouldBeTrue();

        // Capturing closure target has instance state and must be rejected.
        string prefix = "captured:";
        Func<object, object?> capturingGetter = o => prefix + ((FlatHelloMessage)o).Message;
        var capturingProp = new XmlPropertyInfo("message", typeof(string), capturingGetter, static (o, v) => ((FlatHelloMessage)o).Message = (string)v!);
        capturingGetter.Target.ShouldNotBeNull();
        resolveAuto.Invoke(null, [typeof(FlatHelloMessage), capturingProp]).ShouldBeNull();

        var capturingInfo = new XmlTypeInfo<FlatHelloMessage>("Hello", null, [capturingProp]);
        ReflectionFastWrite.TryGetEligiblePlan(model, typeof(FlatHelloMessage), XmlSerializer.DefaultOptions, rootInfo: capturingInfo, out var capturingPlan).ShouldBeTrue();
        capturingPlan.ShouldNotBeNull();
        (capturingPlan!.CanPrecompute).ShouldBeFalse();
    }

    [Test]
    public async Task EarlyPipeCompletion_StopsStreamingGracefully()
    {
        var context = new StreamTestContext(new XmlSerializerOptions { DefaultBufferSize = 4096 });
        StreamOrder order = CreateLargeOrder(lineCount: 400, attachmentBytes: 0);

        var pipe = new CountingPipeWriter(completeOnFlushNumber: 2);
        await XmlSerializer.SerializeAsync(pipe, order, context);

        pipe.FlushCount.ShouldBe(2);
    }
}
