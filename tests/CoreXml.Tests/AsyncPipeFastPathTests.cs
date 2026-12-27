using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class AsyncPipeFastPathTests
{
    public sealed class AsyncItem
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Notes { get; set; }
    }

    public sealed class AsyncBatch
    {
        public string? BatchId { get; set; }
        public List<AsyncItem>? Items { get; set; }
    }

    [DataContract(Name = "DcAsyncOrder", Namespace = "http://schemas.example.com/async")]
    public sealed class DcAsyncOrder
    {
        [DataMember(Order = 1)]
        public int OrderId { get; set; }

        [DataMember(Order = 2)]
        public string? Customer { get; set; }

        [DataMember(Order = 3)]
        public List<DcAsyncLine>? Lines { get; set; }
    }

    [DataContract(Name = "DcAsyncLine", Namespace = "http://schemas.example.com/async")]
    public sealed class DcAsyncLine
    {
        [DataMember(Order = 1)]
        public string? Sku { get; set; }

        [DataMember(Order = 2)]
        public int Quantity { get; set; }
    }

    [DataContract(Name = "DcRefNode", Namespace = "http://schemas.example.com/ref", IsReference = true)]
    public sealed class DcRefNode
    {
        [DataMember(Order = 1)]
        public string? Name { get; set; }

        [DataMember(Order = 2)]
        public DcRefNode? First { get; set; }

        [DataMember(Order = 3)]
        public DcRefNode? Second { get; set; }
    }

    [DataContract(Name = "DcEnvelopeWithRefChild", Namespace = "http://schemas.example.com/ref")]
    public sealed class DcEnvelopeWithRefChild
    {
        [DataMember(Order = 1)]
        public string? Label { get; set; }

        [DataMember(Order = 2)]
        public DcRefNode? Root { get; set; }
    }

    private sealed class ChunkedReadOnlyStream(byte[] payload, int chunkSize) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, chunkSize), payload.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(payload, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int n = Math.Min(Math.Min(buffer.Length, chunkSize), payload.Length - _pos);
            if (n <= 0) return ValueTask.FromResult(0);
            payload.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return ValueTask.FromResult(n);
        }
    }

    private sealed class ChunkedCompletedPipeReader : PipeReader
    {
        private readonly ReadOnlySequence<byte> _sequence;
        private SequencePosition _consumed;

        public ChunkedCompletedPipeReader(byte[] payload, int chunkSize)
        {
            _sequence = BuildMultiSegmentSequence(payload, chunkSize);
            _consumed = _sequence.Start;
        }

        public int ReadCalls { get; private set; }
        public bool AdvancedToEnd => _consumed.Equals(_sequence.End);

        public override bool TryRead(out ReadResult result)
        {
            result = new ReadResult(_sequence.Slice(_consumed), isCanceled: false, isCompleted: true);
            return true;
        }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCalls++;
            return new ValueTask<ReadResult>(new ReadResult(_sequence.Slice(_consumed), isCanceled: false, isCompleted: true));
        }

        public override void AdvanceTo(SequencePosition consumed) => _consumed = consumed;

        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) => _consumed = consumed;

        public override void CancelPendingRead() { }

        public override void Complete(Exception? exception = null) { }

        private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
        {
            public ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

            public ByteSegment Append(ReadOnlyMemory<byte> memory)
            {
                var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
                Next = next;
                return next;
            }
        }

        private static ReadOnlySequence<byte> BuildMultiSegmentSequence(byte[] data, int chunkSize)
        {
            if (data.Length == 0)
                return ReadOnlySequence<byte>.Empty;

            int firstLen = Math.Min(chunkSize, data.Length);
            var first = new ByteSegment(data.AsMemory(0, firstLen));
            var last = first;
            int offset = firstLen;
            while (offset < data.Length)
            {
                int len = Math.Min(chunkSize, data.Length - offset);
                last = last.Append(data.AsMemory(offset, len));
                offset += len;
            }
            return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        }
    }

    private sealed class TrackingNonMemoryStream : Stream
    {
        private readonly MemoryStream _inner = new();

        public int WriteCalls { get; private set; }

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
        public override void Write(byte[] buffer, int offset, int count) { WriteCalls++; _inner.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { WriteCalls++; _inner.Write(buffer); }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCalls++;
            return _inner.WriteAsync(buffer, cancellationToken);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
    [TestCase(5,128)]     // <= 2048 bytes across multiple segments (stackalloc coalesce)
    [TestCase(120,4096)]  // ~14 KB across 4 KB Kestrel-sized segments (pooled coalesce)
    [TestCase(800,4096)]  // > 64 KB across 4 KB segments (falls back to StreamingDeserializer)
    public async Task PipeReader_CompletedMultiSegment_RoundTripsAccurately(int itemCount, int chunkSize)
    {
        var batch = new AsyncBatch
        {
            BatchId = "BATCH-001",
            Items = Enumerable.Range(0, itemCount).Select(i => new AsyncItem
            {
                Id = i,
                Name = $"Item-{i:D4}",
                Notes = i % 10 == 0 ? "A & B <C>" : "plain-ascii-payload"
            }).ToList()
        };

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(batch);
        var reader = new ChunkedCompletedPipeReader(utf8, chunkSize);

        AsyncBatch? result = await XmlSerializer.DeserializeAsync<AsyncBatch>(reader);

        result.ShouldNotBeNull();
        reader.AdvancedToEnd.ShouldBeTrue();
        result.BatchId.ShouldBe(batch.BatchId);
        (result.Items?.Count).ShouldBe(itemCount);
        result.Items![0].Notes.ShouldBe("A & B <C>");
        result.Items![^1].Name.ShouldBe($"Item-{itemCount - 1:D4}");
    }

    [Test]
    public async Task PipeReader_CompletedMultiSegment_EnforcesMaxCharactersAndEntityQuotas()
    {
        var batch = new AsyncBatch
        {
            BatchId = "QUOTA",
            Items = Enumerable.Range(0, 40).Select(i => new AsyncItem
            {
                Id = i,
                Name = $"N{i}",
                Notes = "x &amp; y"
            }).ToList()
        };
        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(batch);
        (utf8.Length > 256).ShouldBeTrue();

        var docLimitOptions = new XmlSerializerOptions { MaxCharactersInDocument = 128 };
        var reader1 = new ChunkedCompletedPipeReader(utf8, 64);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<AsyncBatch>(reader1, docLimitOptions));

        // Entity quota smaller than document length still succeeds via fallback when actual entity expansion is within quota.
        var entityOptions = new XmlSerializerOptions { MaxCharactersFromEntities = 1024 };
        var reader2 = new ChunkedCompletedPipeReader(utf8, 256);
        AsyncBatch? parsed = await XmlSerializer.DeserializeAsync<AsyncBatch>(reader2, entityOptions);
        parsed.ShouldNotBeNull();
        (parsed.Items?.Count).ShouldBe(40);
    }

    [Test]
    public async Task PipeReader_CompletedMultiSegment_MalformedXml_ThrowsXmlProcessingException()
    {
        byte[] malformed = Encoding.UTF8.GetBytes("<AsyncBatch><BatchId>unclosed");
        var reader = new ChunkedCompletedPipeReader(malformed, 8);

        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<AsyncBatch>(reader));
        reader.AdvancedToEnd.ShouldBeFalse();
    }

    [Test]
    public async Task PipeReader_CompletedMultiSegment_EncodingDeclarationUtf16BomAndUtf8Transport_RoundTrip()
    {
        var batch = new AsyncBatch
        {
            BatchId = "ENC-01",
            Items = [new AsyncItem { Id = 7, Name = "Café", Notes = "ok" }]
        };
        string xmlText = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + XmlSerializer.Serialize(batch);

        // XML declaration in multi-segment UTF-8 PipeReader
        var declReader = new ChunkedCompletedPipeReader(Encoding.UTF8.GetBytes(xmlText), 16);
        AsyncBatch? fromDecl = await XmlSerializer.DeserializeAsync<AsyncBatch>(declReader);
        fromDecl.ShouldNotBeNull();
        fromDecl.Items![0].Name.ShouldBe("Café");

        // UTF-16LE with BOM in multi-segment PipeReader
        byte[] utf16WithBom = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(XmlSerializer.Serialize(batch))];
        var utf16Reader = new ChunkedCompletedPipeReader(utf16WithBom, 17);
        AsyncBatch? fromUtf16 = await XmlSerializer.DeserializeAsync<AsyncBatch>(utf16Reader);
        fromUtf16.ShouldNotBeNull();
        fromUtf16.Items![0].Name.ShouldBe("Café");

        // Explicit UTF-8 transport PipeReader (multi-segment, both regular and DataContract)
        var transportReader = new ChunkedCompletedPipeReader(XmlSerializer.SerializeToUtf8Bytes(batch), 13);
        var fromTransport = (AsyncBatch?)await XmlSerializer.DeserializeUtf8TransportAsync(transportReader, typeof(AsyncBatch));
        fromTransport.ShouldNotBeNull();
        fromTransport.Items![0].Name.ShouldBe("Café");

        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        var order = new DcAsyncOrder { OrderId = 9, Customer = "TransportDC" };
        var dcTransportReader = new ChunkedCompletedPipeReader(XmlSerializer.SerializeToUtf8Bytes(order, dcOptions), 19);
        var fromDcTransport = (DcAsyncOrder?)await XmlSerializer.DeserializeUtf8TransportAsync(dcTransportReader, typeof(DcAsyncOrder), dcOptions);
        fromDcTransport.ShouldNotBeNull();
        fromDcTransport.Customer.ShouldBe("TransportDC");
    }

    [Test]
    public async Task DataContract_NonMemoryStreamAndLargeMultiSegmentPipe_AndWireRefFallback_WorkCleanly()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();

        // 1. Non-memory stream read (DeserializeUnionFromStreamAsync fast path) + >64 KB multi-segment PipeReader (fastAfterDrain)
        var largeOrder = new DcAsyncOrder
        {
            OrderId = 500,
            Customer = "LargeBatch",
            Lines = Enumerable.Range(0, 1200).Select(i => new DcAsyncLine
            {
                Sku = $"SKU-LONG-ITEM-IDENTIFIER-{i:D5}",
                Quantity = i
            }).ToList()
        };
        byte[] largeUtf8 = XmlSerializer.SerializeToUtf8Bytes(largeOrder, dcOptions);
        (largeUtf8.Length > 64 * 1024).ShouldBeTrue();

        await using (var nonMem = new ChunkedReadOnlyStream(largeUtf8, 4096))
        {
            DcAsyncOrder? fromNonMem = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(nonMem, dcOptions);
            fromNonMem.ShouldNotBeNull();
            (fromNonMem.Lines?.Count).ShouldBe(1200);
            fromNonMem.Lines![^1].Sku.ShouldBe("SKU-LONG-ITEM-IDENTIFIER-01199");
        }

        var largePipe = new ChunkedCompletedPipeReader(largeUtf8, 4096);
        DcAsyncOrder? fromLargePipe = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(largePipe, dcOptions);
        fromLargePipe.ShouldNotBeNull();
        largePipe.AdvancedToEnd.ShouldBeTrue();
        (fromLargePipe.Lines?.Count).ShouldBe(1200);

        // 2. Wire z:Id / z:Ref fallback on non-IsReference parent across non-zero MemoryStream, non-memory Stream, and PipeReader
        string wireWithRef =
            "<DcAsyncOrder xmlns=\"http://schemas.example.com/async\" xmlns:z=\"http://schemas.microsoft.com/2003/10/Serialization/\" z:Id=\"i1\">" +
            "<OrderId>77</OrderId><Customer>WithWireRef</Customer></DcAsyncOrder>";
        byte[] wireBytes = Encoding.UTF8.GetBytes(wireWithRef);

        byte[] padded = [0xAA, 0xBB, 0xCC, .. wireBytes];
        using (var nonZeroMs = new MemoryStream(padded))
        {
            nonZeroMs.Position = 3;
            DcAsyncOrder? parsedMs = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(nonZeroMs, dcOptions);
            parsedMs.ShouldNotBeNull();
            parsedMs.OrderId.ShouldBe(77);
            parsedMs.Customer.ShouldBe("WithWireRef");
        }

        await using (var refStream = new ChunkedReadOnlyStream(wireBytes, 16))
        {
            DcAsyncOrder? parsedStream = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(refStream, dcOptions);
            parsedStream.ShouldNotBeNull();
            parsedStream.OrderId.ShouldBe(77);
        }

        var refPipe = new ChunkedCompletedPipeReader(wireBytes, 16);
        DcAsyncOrder? parsedPipe = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(refPipe, dcOptions);
        parsedPipe.ShouldNotBeNull();
        parsedPipe.OrderId.ShouldBe(77);

        // 3. Nested [DataContract(IsReference = true)] child inside non-IsReference parent preserves reference identity
        var shared = new DcRefNode { Name = "NestedShared" };
        var env = new DcEnvelopeWithRefChild
        {
            Label = "Outer",
            Root = new DcRefNode { Name = "InnerRoot", First = shared, Second = shared }
        };
        byte[] envExpected = XmlSerializer.SerializeToUtf8Bytes(env, dcOptions);
        var envPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await XmlSerializer.SerializeAsync(envPipe.Writer, env, dcOptions);
        await envPipe.Writer.CompleteAsync();
        ReadResult envRead = await envPipe.Reader.ReadAsync();
        byte[] envWritten = envRead.Buffer.ToArray();
        envPipe.Reader.AdvanceTo(envRead.Buffer.End);
        await envPipe.Reader.CompleteAsync();
        envWritten.ShouldBe(envExpected);

        var envReadPipe = new ChunkedCompletedPipeReader(envWritten, 32);
        DcEnvelopeWithRefChild? roundEnv = await XmlSerializer.DeserializeAsync<DcEnvelopeWithRefChild>(envReadPipe, dcOptions);
        (roundEnv?.Root).ShouldNotBeNull();
        roundEnv.Root.Second.ShouldBeSameAs(roundEnv!.Root!.First);
        (roundEnv.Root.First?.Name).ShouldBe("NestedShared");
    }
    [TestCase(2,false)]
    [TestCase(2,true)]
    [TestCase(120,false)]
    [TestCase(120,true)]
    public async Task DataContract_AsyncPipeWriterAndStream_MatchSyncOutputAndRoundTrip(int lineCount, bool indented)
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOptions.WriteIndented = indented;

        var order = new DcAsyncOrder
        {
            OrderId = 42,
            Customer = "Ada & Grace",
            Lines = Enumerable.Range(0, lineCount).Select(i => new DcAsyncLine
            {
                Sku = $"SKU-{i:D4}",
                Quantity = i + 1
            }).ToList()
        };

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(order, dcOptions);

        // 1. PipeWriter (small bounded + large streaming threshold)
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await XmlSerializer.SerializeAsync(pipe.Writer, order, dcOptions);
        await pipe.Writer.CompleteAsync();
        ReadResult read = await pipe.Reader.ReadAsync();
        byte[] pipeBytes = read.Buffer.ToArray();
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();
        pipeBytes.ShouldBe(expected);

        // 2. Direct MemoryStream async write + async read
        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, order, dcOptions);
        ms.ToArray().ShouldBe(expected);

        ms.Position = 0;
        DcAsyncOrder? fromMs = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(ms, dcOptions);
        fromMs.ShouldNotBeNull();
        fromMs.OrderId.ShouldBe(order.OrderId);
        fromMs.Customer.ShouldBe(order.Customer);
        (fromMs.Lines?.Count).ShouldBe(lineCount);
        fromMs.Lines![^1].Sku.ShouldBe($"SKU-{lineCount - 1:D4}");

        // 3. Non-memory Stream async write
        using var tracking = new TrackingNonMemoryStream();
        await XmlSerializer.SerializeAsync(tracking, order, dcOptions);
        tracking.ToArray().ShouldBe(expected);
        (tracking.WriteCalls >= 1).ShouldBeTrue();

        // 4. Completed multi-segment PipeReader async read (DataContract PreserveDataContractIsReference)
        var chunkedReader = new ChunkedCompletedPipeReader(expected, chunkSize: 256);
        DcAsyncOrder? fromPipe = await XmlSerializer.DeserializeAsync<DcAsyncOrder>(chunkedReader, dcOptions);
        fromPipe.ShouldNotBeNull();
        chunkedReader.AdvancedToEnd.ShouldBeTrue();
        fromPipe.OrderId.ShouldBe(order.OrderId);
        fromPipe.Customer.ShouldBe(order.Customer);
        (fromPipe.Lines?.Count).ShouldBe(lineCount);
    }

    [Test]
    public async Task DataContract_IsReferenceTrue_AsyncPipeAndStream_PreserveIdentity()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        var shared = new DcRefNode { Name = "SharedLeaf" };
        var root = new DcRefNode { Name = "Root", First = shared, Second = shared };

        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(root, dcOptions);
        Encoding.UTF8.GetString(expected).ShouldContain("Id=",Shouldly.Case.Sensitive);
        Encoding.UTF8.GetString(expected).ShouldContain("Ref=",Shouldly.Case.Sensitive);

        // PipeWriter
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await XmlSerializer.SerializeAsync(pipe.Writer, root, dcOptions);
        await pipe.Writer.CompleteAsync();
        ReadResult read = await pipe.Reader.ReadAsync();
        byte[] pipeBytes = read.Buffer.ToArray();
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();
        pipeBytes.ShouldBe(expected);

        // PipeReader multi-segment
        var chunkedReader = new ChunkedCompletedPipeReader(pipeBytes, chunkSize: 32);
        DcRefNode? roundPipe = await XmlSerializer.DeserializeAsync<DcRefNode>(chunkedReader, dcOptions);
        roundPipe.ShouldNotBeNull();
        roundPipe.Second.ShouldBeSameAs(roundPipe.First);
        (roundPipe.First?.Name).ShouldBe("SharedLeaf");

        // MemoryStream
        using var ms = new MemoryStream(pipeBytes);
        DcRefNode? roundStream = await XmlSerializer.DeserializeAsync<DcRefNode>(ms, dcOptions);
        roundStream.ShouldNotBeNull();
        roundStream.Second.ShouldBeSameAs(roundStream.First);
    }

    [Test]
    public async Task DataContract_AsyncPipeWriter_HonorsPreCanceledToken()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        var order = new DcAsyncOrder { OrderId = 1, Customer = "Canceled" };
        var pipe = new Pipe();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await XmlSerializer.SerializeAsync(pipe.Writer, order, dcOptions, cts.Token));
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();
    }
}
