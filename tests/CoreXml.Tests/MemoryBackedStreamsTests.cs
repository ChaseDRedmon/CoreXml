using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using CoreXml.TestSupport;
using Shouldly;

namespace CoreXml.Tests;

[XmlRoot("p7b-order", Namespace = "urn:p7b")]
public sealed class P7BOrder
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    [XmlElement("customer", Namespace = "urn:p7b")]
    public string Customer { get; set; } = string.Empty;

    [XmlElement("item", Namespace = "urn:p7b", IsUnwrapped = true)]
    public List<string> Items { get; set; } = [];
}

[XmlSerializable(typeof(P7BOrder))]
public sealed partial class P7BOrderContext : XmlSerializerContext;

public sealed partial class MemoryBackedStreamsTests
{
    private const string MultibyteCustomer = "José € 漢字 🚀";

    private static P7BOrder CreateSampleOrder(int itemCount = 4)
    {
        var items = new List<string>(itemCount);
        for (int i = 0; i < itemCount; i++)
        {
            items.Add($"item-{i}-café-€-漢-🚀");
        }

        return new P7BOrder
        {
            Id = 711,
            Customer = MultibyteCustomer,
            Items = items
        };
    }

    private static void AssertOrderEqual(P7BOrder expected, P7BOrder? actual)
    {
        actual.ShouldNotBeNull();
        actual.Id.ShouldBe(expected.Id);
        actual.Customer.ShouldBe(expected.Customer);
        actual.Items.ShouldBe(expected.Items);
    }

    private static ReadOnlySequence<byte> BuildSegmentedSequence(byte[] data, int[] chunkSizes, bool includeEmptySegments = false, int slicePrefix = 0, int sliceSuffix = 0)
    {
        byte[] padded = new byte[slicePrefix + data.Length + sliceSuffix];
        Array.Fill(padded, (byte)'!');
        Buffer.BlockCopy(data, 0, padded, slicePrefix, data.Length);

        ChunkSegment? first = null;
        ChunkSegment? last = null;
        int offset = 0;
        int chunkIdx = 0;
        while (offset < padded.Length)
        {
            if (includeEmptySegments && first is not null)
            {
                last = last!.Append(ReadOnlyMemory<byte>.Empty);
            }

            int take = Math.Min(chunkSizes[chunkIdx % chunkSizes.Length], padded.Length - offset);
            chunkIdx++;
            ReadOnlyMemory<byte> slice = padded.AsMemory(offset, take);
            if (first is null)
            {
                first = new ChunkSegment(slice);
                last = first;
            }
            else
            {
                last = last!.Append(slice);
            }

            offset += take;
        }

        if (first is null)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        var full = new ReadOnlySequence<byte>(first, 0, last!, last!.Memory.Length);
        return full.Slice(slicePrefix, data.Length);
    }

    private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
    {
        public ChunkSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public ChunkSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ChunkSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length
            };
            Next = next;
            return next;
        }
    }

    private sealed class BoundedChunkRecordingStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _maxChunkSize;
        private int _pos;

        public BoundedChunkRecordingStream(byte[] data, int maxChunkSize)
        {
            _data = data;
            _maxChunkSize = maxChunkSize;
        }

        public int MaxObservedBufferSize { get; private set; }
        public int ReadCalls { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ReadCalls++;
            if (buffer.Length > MaxObservedBufferSize)
            {
                MaxObservedBufferSize = buffer.Length;
            }

            int remaining = _data.Length - _pos;
            if (remaining <= 0 || buffer.Length == 0)
            {
                return 0;
            }

            int take = Math.Min(Math.Min(remaining, buffer.Length), _maxChunkSize);
            _data.AsSpan(_pos, take).CopyTo(buffer);
            _pos += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ValueTask<int>(Read(buffer.Span));
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task MemoryStream_direct_fast_path_preserves_slice_position_and_open_state(bool publiclyVisible, bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(12);
        byte[] payload = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);
        byte[] backing = new byte[payload.Length + 16];
        Array.Fill(backing, (byte)'X');
        Buffer.BlockCopy(payload, 0, backing, 8, payload.Length);

        using var ms = new MemoryStream(backing, 8, payload.Length, writable: false, publiclyVisible: publiclyVisible);

        P7BOrder? syncResult = useSourceGen
            ? Serializer.Deserialize<P7BOrder>(ms, P7BOrderContext.Default)
            : Serializer.Deserialize<P7BOrder>(ms);
        AssertOrderEqual(expected, syncResult);
        ms.CanRead.ShouldBeTrue();
        ms.Position.ShouldBe(payload.Length);

        ms.Position = 0;
        P7BOrder? asyncResult = useSourceGen
            ? await Serializer.DeserializeAsync<P7BOrder>(ms, P7BOrderContext.Default)
            : await Serializer.DeserializeAsync<P7BOrder>(ms);
        AssertOrderEqual(expected, asyncResult);
        ms.CanRead.ShouldBeTrue();
        ms.Position.ShouldBe(payload.Length);

        // Guard bytes outside the borrowed slice remain untouched.
        for (int i = 0; i < 8; i++)
        {
            backing[i].ShouldBe((byte)'X');
            backing[backing.Length - 1 - i].ShouldBe((byte)'X');
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task SerializeAsync_MemoryStream_direct_fast_path_round_trips_and_enforces_unwritable_and_disposed(bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(16);

        using var ms = new MemoryStream();
        if (useSourceGen)
        {
            await Serializer.SerializeAsync(ms, expected, P7BOrderContext.Default);
        }
        else
        {
            await Serializer.SerializeAsync(ms, expected);
        }

        ms.CanWrite.ShouldBeTrue();
        (ms.Length > 0).ShouldBeTrue();
        ms.Position = 0;
        AssertOrderEqual(expected, Serializer.Deserialize<P7BOrder>(ms, P7BOrderContext.Default));

        // Non-writable MemoryStream throws NotSupportedException.
        using var readOnlyMs = new MemoryStream(new byte[512], writable: false);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
        {
            if (useSourceGen)
            {
                await Serializer.SerializeAsync(readOnlyMs, expected, P7BOrderContext.Default);
            }
            else
            {
                await Serializer.SerializeAsync(readOnlyMs, expected);
            }
        });

        // Disposed MemoryStream throws ObjectDisposedException.
        var disposed = new MemoryStream();
        disposed.Dispose();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(async () =>
        {
            if (useSourceGen)
            {
                await Serializer.SerializeAsync(disposed, expected, P7BOrderContext.Default);
            }
            else
            {
                await Serializer.SerializeAsync(disposed, expected);
            }
        });
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task PipeReader_ReadOnlySequence_handles_single_byte_empty_and_multibyte_segment_boundaries(bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(10);
        byte[] payload = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);

        // Split into 1/2/3-byte chunks with empty segments and non-zero slice padding so UTF-8
        // multibyte sequences (é, €, 漢, 🚀) are torn across segment boundaries.
        ReadOnlySequence<byte> seq = BuildSegmentedSequence(payload, [1, 2, 3, 1, 5], includeEmptySegments: true, slicePrefix: 3, sliceSuffix: 4);
        seq.IsSingleSegment.ShouldBeFalse();

        PipeReader reader = PipeReader.Create(seq);
        P7BOrder? actual = useSourceGen
            ? await Serializer.DeserializeAsync<P7BOrder>(reader, P7BOrderContext.Default)
            : await Serializer.DeserializeAsync<P7BOrder>(reader);
        await reader.CompleteAsync();

        AssertOrderEqual(expected, actual);
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task Bomless_utf16_xml_declaration_works_across_sync_and_async_including_one_byte_chunks(bool bigEndian, bool useSourceGen)
    {
        P7BOrder expected = CreateSampleOrder(4);
        string body = Serializer.Serialize(expected, P7BOrderContext.Default);
        string declaredEncoding = bigEndian ? "utf-16be" : "utf-16le";
        string xml = $"<?xml version=\"1.0\" encoding=\"{declaredEncoding}\"?>" + body;
        Encoding encoding = new UnicodeEncoding(bigEndian: bigEndian, byteOrderMark: false, throwOnInvalidBytes: true);
        byte[] utf16Bytes = encoding.GetBytes(xml);

        // Confirm no BOM prefix — relies strictly on XML 1.0 Appendix F.1 (3C 00 3F 00 or 00 3C 00 3F).
        if (bigEndian)
        {
            utf16Bytes[0].ShouldBe((byte)0x00);
            utf16Bytes[1].ShouldBe((byte)0x3C);
        }
        else
        {
            utf16Bytes[0].ShouldBe((byte)0x3C);
            utf16Bytes[1].ShouldBe((byte)0x00);
        }

        // Sync MemoryStream
        using (var ms = new MemoryStream(utf16Bytes, writable: false))
        {
            P7BOrder? syncActual = useSourceGen
                ? Serializer.Deserialize<P7BOrder>(ms, P7BOrderContext.Default)
                : Serializer.Deserialize<P7BOrder>(ms);
            AssertOrderEqual(expected, syncActual);
        }

        // Async MemoryStream (ensures direct-memory fast path declines UTF-16 cleanly to transcoding)
        using (var ms = new MemoryStream(utf16Bytes, writable: false))
        {
            P7BOrder? asyncMsActual = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(ms, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(ms);
            AssertOrderEqual(expected, asyncMsActual);
        }

        // Async 1-byte chunked stream (exercises DetectEncoding needMoreBytes loop)
        using (var chunked = new BoundedChunkRecordingStream(utf16Bytes, maxChunkSize: 1))
        {
            P7BOrder? asyncChunkedActual = useSourceGen
                ? await Serializer.DeserializeAsync<P7BOrder>(chunked, P7BOrderContext.Default)
                : await Serializer.DeserializeAsync<P7BOrder>(chunked);
            AssertOrderEqual(expected, asyncChunkedActual);
        }
    }
    [TestCase(false,"<?pi?>")]
    [TestCase(true,"<?pi?>")]
    [TestCase(false,"<?pi data?>")]
    [TestCase(true,"<?pi data?>")]
    [TestCase(false,"<?xml version=\"1.0\"?>")]
    [TestCase(true,"<?xml version=\"1.0\"?>")]
    [TestCase(false,"<?xml version=\"1.0\" encoding=\"utf-16be\"?>")]
    [TestCase(true,"<?xml version=\"1.0\" encoding=\"utf-16le\"?>")]
    [TestCase(false,"<?xml version=\"1.0\" encoding=\"unicode\"?>")]
    [TestCase(true,"<?xml version=\"1.0\" encoding=\"unicodefffe\"?>")]
    [TestCase(false,"<?xml version=\"1.0\" encoding=\"ucs-2\"?>")]
    [TestCase(true,"<?xml version=\"1.0\" encoding=\"iso-10646-ucs-2\"?>")]
    public async Task Bomless_utf16_invalid_prolog_or_excluded_alias_is_rejected_across_sync_and_async(bool bigEndian, string prolog)
    {
        P7BOrder sample = CreateSampleOrder(2);
        string xml = prolog + Serializer.Serialize(sample, P7BOrderContext.Default);
        Encoding encoding = new UnicodeEncoding(bigEndian: bigEndian, byteOrderMark: false, throwOnInvalidBytes: true);
        byte[] utf16Bytes = encoding.GetBytes(xml);

        // Sync
        using (var ms = new MemoryStream(utf16Bytes, writable: false))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<P7BOrder>(ms, P7BOrderContext.Default));
        }

        // Async contiguous MemoryStream
        using (var ms = new MemoryStream(utf16Bytes, writable: false))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<P7BOrder>(ms, P7BOrderContext.Default));
        }

        // Async 1-byte chunked stream (exercises multi-segment Utf8XmlReader PI/decl path)
        using (var chunked = new BoundedChunkRecordingStream(utf16Bytes, maxChunkSize: 1))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<P7BOrder>(chunked, P7BOrderContext.Default));
        }
    }

    [Test]
    public async Task Async_stream_rejects_utf32le_bom_without_misclassifying_as_utf16le()
    {
        string xml = "<?xml version=\"1.0\" encoding=\"utf-32\"?><p7b-order xmlns=\"urn:p7b\" id=\"1\"><customer>a</customer></p7b-order>";
        var utf32 = new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true);
        byte[] bom = utf32.GetPreamble();
        byte[] body = utf32.GetBytes(xml);
        byte[] full = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, full, 0, bom.Length);
        Buffer.BlockCopy(body, 0, full, bom.Length, body.Length);

        using var ms = new MemoryStream(full, writable: false);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await Serializer.DeserializeAsync<P7BOrder>(ms, P7BOrderContext.Default));
    }

    [Test]
    public async Task Unseekable_large_stream_reads_incrementally_without_flattening()
    {
        P7BOrder expected = CreateSampleOrder(4000);
        byte[] payload = Serializer.SerializeToUtf8Bytes(expected, P7BOrderContext.Default);
        (payload.Length > 128 * 1024).ShouldBeTrue($"Expected >128 KiB payload, got {payload.Length} B.");

        using var syncStream = new BoundedChunkRecordingStream(payload, maxChunkSize: 4096);
        P7BOrder? syncActual = Serializer.Deserialize<P7BOrder>(syncStream, P7BOrderContext.Default);
        AssertOrderEqual(expected, syncActual);
        (syncStream.ReadCalls > 16).ShouldBeTrue();
        (syncStream.MaxObservedBufferSize <= 16 * 1024).ShouldBeTrue($"Unexpectedly large sync read buffer: {syncStream.MaxObservedBufferSize}");

        using var asyncStream = new BoundedChunkRecordingStream(payload, maxChunkSize: 4096);
        P7BOrder? asyncActual = await Serializer.DeserializeAsync<P7BOrder>(asyncStream, P7BOrderContext.Default);
        AssertOrderEqual(expected, asyncActual);
        (asyncStream.ReadCalls > 16).ShouldBeTrue();
        (asyncStream.MaxObservedBufferSize <= 32 * 1024).ShouldBeTrue($"Unexpectedly large async read buffer: {asyncStream.MaxObservedBufferSize}");
    }
}
