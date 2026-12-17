using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

[XmlRoot("Entry")]
public sealed class P18SeqEntry
{
    [XmlAttribute("id")]
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    [XmlElement("Tag", IsUnwrapped = true)]
    public List<string> Tags { get; set; } = [];
}

[XmlPolymorphic]
[XmlDerivedType(typeof(P18SeqEventCreated), "Created")]
[XmlDerivedType(typeof(P18SeqEventClosed), "Closed")]
public abstract class P18SeqEvent
{
    public string Id { get; set; } = string.Empty;
}

public sealed class P18SeqEventCreated : P18SeqEvent
{
    public string Owner { get; set; } = string.Empty;
}

public sealed class P18SeqEventClosed : P18SeqEvent
{
    public int Code { get; set; }
}

[XmlRoot("ChoiceSeqItem")]
public sealed class P18ChoiceSeqItem
{
    [XmlElement("Text", typeof(string))]
    [XmlElement("Count", typeof(int))]
    public object? Value { get; set; }
}

[XmlRoot("SharedNode")]
public sealed class P18SharedRefItem
{
    public string Label { get; set; } = string.Empty;
    public P18SharedRefItem? Peer { get; set; }
}

[XmlRoot("NestedBatch")]
public sealed class P18NestedAsyncBatch
{
    public string BatchId { get; set; } = string.Empty;

    [XmlArray("Entries")]
    [XmlArrayItem("Entry")]
    public IAsyncEnumerable<P18SeqEntry>? Entries { get; set; }

    [XmlElement("Code", IsUnwrapped = true)]
    public IAsyncEnumerable<int>? Codes { get; set; }
}

[XmlRoot("DualUnwrapped")]
public sealed class P18DualUnwrappedAsyncBatch
{
    [XmlElement("A", IsUnwrapped = true)]
    public IAsyncEnumerable<int>? First { get; set; }

    [XmlElement("B", IsUnwrapped = true)]
    public IAsyncEnumerable<string>? Second { get; set; }
}

[XmlSerializable(typeof(P18SeqEntry))]
[XmlSerializable(typeof(P18SeqEvent))]
[XmlSerializable(typeof(P18ChoiceSeqItem))]
[XmlSerializable(typeof(P18SharedRefItem))]
[XmlSerializable(typeof(P18NestedAsyncBatch))]
[XmlSerializable(typeof(P18DualUnwrappedAsyncBatch))]
public sealed partial class P18SeqContext : XmlSerializerContext;

public sealed class P18AsyncSequenceReadTests
{

    private static async IAsyncEnumerable<T> AsAsync<T>(IEnumerable<T> items, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (T item in items)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return item;
        }
    }

    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Expected async read.");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_pos >= data.Length) return new ValueTask<int>(0);
            int take = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _pos);
            data.AsSpan(_pos, take).CopyTo(buffer.Span);
            _pos += take;
            return new ValueTask<int>(take);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task WrappedDocument_ComplexItems_RoundTrips_Stream_PipeReader_Reflection_Context_And_TypeInfo()
    {
        P18SeqEntry[] expected =
        [
            new P18SeqEntry { Id = 1, Name = "alpha", Tags = ["a", "b"] },
            new P18SeqEntry { Id = 2, Name = "beta", Tags = ["c"] },
            new P18SeqEntry { Id = 3, Name = "gamma", Tags = [] }
        ];

        using var ms = new MemoryStream();
        await Serializer.SerializeAsyncEnumerable(ms, AsAsync(expected), XmlAsyncSequenceMode.WrappedDocument);
        byte[] utf8 = ms.ToArray();

        // 1. Default Stream overload (reflection, 1-byte chunks)
        List<P18SeqEntry?> fromStreamRefl = [];
        await using (var chunked = new ChunkedReadStream(utf8, chunkSize: 1))
        {
            await foreach (P18SeqEntry? item in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(chunked))
                fromStreamRefl.Add(item);
        }
        AssertEntriesEqual(expected, fromStreamRefl);

        // 2. Context Stream overload (source-generated)
        List<P18SeqEntry?> fromStreamCtx = [];
        using (var s2 = new MemoryStream(utf8))
        {
            await foreach (P18SeqEntry? item in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(s2, P18SeqContext.Default))
                fromStreamCtx.Add(item);
        }
        AssertEntriesEqual(expected, fromStreamCtx);

        // 3. Explicit XmlTypeInfo<T> PipeReader overload
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(utf8);
        await pipe.Writer.CompleteAsync();
        XmlSerializerOptions opts = P18SeqContext.Default.Options;
        XmlTypeInfo<P18SeqEntry> typeInfo = (XmlTypeInfo<P18SeqEntry>)opts.GetTypeInfo(typeof(P18SeqEntry));
        List<P18SeqEntry?> fromPipeTypeInfo = [];
        await foreach (P18SeqEntry? item in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(pipe.Reader, opts, typeInfo))
            fromPipeTypeInfo.Add(item);
        await pipe.Reader.CompleteAsync();
        AssertEntriesEqual(expected, fromPipeTypeInfo);
    }

    [Fact]
    public async Task WrappedDocument_PipeReader_Yields_Item_Before_Next_Item_Is_Written()
    {
        var pipe = new Pipe();
        await using IAsyncEnumerator<P18SeqEntry?> enumerator = Serializer
            .DeserializeAsyncEnumerable<P18SeqEntry>(pipe.Reader, P18SeqContext.Default)
            .GetAsyncEnumerator();

        // Write ONLY the wrapper open tag + item 1 (do NOT complete pipe or write item 2 yet!)
        await pipe.Writer.WriteAsync("<List><Item id=\"10\"><Name>first</Name><Tag>live</Tag></Item>"u8.ToArray());
        await pipe.Writer.FlushAsync();

        Assert.True(await enumerator.MoveNextAsync());
        Assert.NotNull(enumerator.Current);
        Assert.Equal(10, enumerator.Current!.Id);
        Assert.Equal("first", enumerator.Current.Name);
        Assert.Equal(["live"], enumerator.Current.Tags);

        // Now write item 2 + close tag + complete pipe
        await pipe.Writer.WriteAsync("<Item id=\"20\"><Name>second</Name></Item></List>"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(20, enumerator.Current!.Id);
        Assert.Equal("second", enumerator.Current.Name);
        Assert.False(await enumerator.MoveNextAsync());
        await pipe.Reader.CompleteAsync();
    }

    [Fact]
    public async Task FramedDocuments_PipeReader_Yields_Item_Immediately_And_RoundTrips_With_SerializeAsyncEnumerable()
    {
        // 1. Live incremental delivery: item 1 yields before item 2 is written
        var livePipe = new Pipe();
        await using (IAsyncEnumerator<P18SeqEntry?> enumerator = Serializer
            .DeserializeAsyncEnumerable<P18SeqEntry>(livePipe.Reader, P18SeqContext.Default, XmlAsyncSequenceMode.FramedDocuments)
            .GetAsyncEnumerator())
        {
            byte[] frame1 = [0x1E, .. Encoding.UTF8.GetBytes("<Entry id=\"1\"><Name>one</Name></Entry>")];
            await livePipe.Writer.WriteAsync(frame1);
            await livePipe.Writer.FlushAsync();

            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(1, enumerator.Current!.Id);
            Assert.Equal("one", enumerator.Current.Name);

            byte[] frame2 = [0x1E, .. Encoding.UTF8.GetBytes("<Entry id=\"2\"><Name>two</Name></Entry>")];
            await livePipe.Writer.WriteAsync(frame2);
            await livePipe.Writer.CompleteAsync();

            Assert.True(await enumerator.MoveNextAsync());
            Assert.Equal(2, enumerator.Current!.Id);
            Assert.Equal("two", enumerator.Current.Name);
            Assert.False(await enumerator.MoveNextAsync());
        }
        await livePipe.Reader.CompleteAsync();

        // 2. Full round-trip with SerializeAsyncEnumerable(FramedDocuments) in single buffer & 1-byte chunks
        P18SeqEntry[] expected =
        [
            new P18SeqEntry { Id = 1, Name = "doc-1", Tags = ["x"] },
            new P18SeqEntry { Id = 2, Name = "doc-2", Tags = ["y", "z"] }
        ];
        using var ms = new MemoryStream();
        await Serializer.SerializeAsyncEnumerable(ms, AsAsync(expected), XmlAsyncSequenceMode.FramedDocuments);
        byte[] framedBytes = ms.ToArray();

        List<P18SeqEntry?> readChunked = [];
        await using (var chunked = new ChunkedReadStream(framedBytes, chunkSize: 1))
        {
            await foreach (P18SeqEntry? item in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(chunked, XmlAsyncSequenceMode.FramedDocuments))
                readChunked.Add(item);
        }
        AssertEntriesEqual(expected, readChunked);

        // 3. Empty framed stream yields 0 items
        List<P18SeqEntry?> empty = [];
        using (var emptyMs = new MemoryStream())
        {
            await foreach (P18SeqEntry? item in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(emptyMs, XmlAsyncSequenceMode.FramedDocuments))
                empty.Add(item);
        }
        Assert.Empty(empty);
    }

    [Fact]
    public async Task WrappedDocument_RootOverride_ItemName_DefaultElementNamespace_And_UnknownSiblings()
    {
        const string xml = """
            <Bundle xmlns="urn:fhir:test">
              <Meta>ignored-sibling</Meta>
              <Resource id="1"><Name>PatientA</Name><Tag>t1</Tag></Resource>
              <Resource id="2"><Name>PatientB</Name></Resource>
            </Bundle>
            """;

        var rootOverride = new XmlRootOverride
        {
            RootName = "Bundle",
            RootNamespace = "urn:fhir:test",
            DefaultElementNamespace = "urn:fhir:test"
        };
        var itemName = new XmlExpandedName("Resource", "urn:fhir:test");

        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        List<P18SeqEntry?> results = [];
        using (var ms = new MemoryStream(utf8))
        {
            await foreach (P18SeqEntry? item in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(
                ms, P18SeqContext.Default, XmlAsyncSequenceMode.WrappedDocument, rootOverride, itemName))
            {
                results.Add(item);
            }
        }

        Assert.Equal(2, results.Count);
        Assert.Equal((1, "PatientA"), (results[0]!.Id, results[0]!.Name));
        Assert.Equal(["t1"], results[0]!.Tags);
        Assert.Equal((2, "PatientB"), (results[1]!.Id, results[1]!.Name));

        // Unqualified child (<Name xmlns="">) must NOT bind under DefaultElementNamespace
        const string unqualifiedChildXml = """
            <Bundle xmlns="urn:fhir:test">
              <Resource id="1"><Name xmlns="">Unqualified</Name></Resource>
            </Bundle>
            """;
        var disallowUnqual = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        using (var msUnqual = new MemoryStream(Encoding.UTF8.GetBytes(unqualifiedChildXml)))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (P18SeqEntry? _ in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(
                    msUnqual, XmlAsyncSequenceMode.WrappedDocument, disallowUnqual, rootOverride, itemName))
                { }
            });
        }

        // Disallow rejects unknown <Meta> sibling
        var disallow = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        using var msDisallow = new MemoryStream(utf8);
        await Assert.ThrowsAsync<XmlProcessingException>(async () =>
        {
            await foreach (P18SeqEntry? _ in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(
                msDisallow, XmlAsyncSequenceMode.WrappedDocument, disallow, rootOverride, itemName))
            { }
        });
    }

    [Fact]
    public async Task Polymorphic_Choice_And_ReferencePreserved_Items_Stream_In_Both_Modes()
    {
        // 1. Polymorphic [XmlDerivedType] items (WrappedDocument + FramedDocuments)
        P18SeqEvent[] events =
        [
            new P18SeqEventCreated { Id = "e1", Owner = "alice" },
            new P18SeqEventClosed { Id = "e2", Code = 200 }
        ];

        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsyncEnumerable(ms, AsAsync(events), P18SeqContext.Default, XmlAsyncSequenceMode.WrappedDocument);
            ms.Position = 0;
            List<P18SeqEvent?> actual = [];
            await foreach (P18SeqEvent? ev in Serializer.DeserializeAsyncEnumerable<P18SeqEvent>(ms, P18SeqContext.Default, XmlAsyncSequenceMode.WrappedDocument))
                actual.Add(ev);
            Assert.Equal(2, actual.Count);
            Assert.IsType<P18SeqEventCreated>(actual[0]);
            Assert.Equal("alice", ((P18SeqEventCreated)actual[0]!).Owner);
            Assert.IsType<P18SeqEventClosed>(actual[1]);
            Assert.Equal(200, ((P18SeqEventClosed)actual[1]!).Code);
        }

        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsyncEnumerable(ms, AsAsync(events), P18SeqContext.Default, XmlAsyncSequenceMode.FramedDocuments);
            ms.Position = 0;
            List<P18SeqEvent?> actual = [];
            await foreach (P18SeqEvent? ev in Serializer.DeserializeAsyncEnumerable<P18SeqEvent>(ms, P18SeqContext.Default, XmlAsyncSequenceMode.FramedDocuments))
                actual.Add(ev);
            Assert.Equal(2, actual.Count);
            Assert.IsType<P18SeqEventCreated>(actual[0]);
            Assert.IsType<P18SeqEventClosed>(actual[1]);
        }

        // 2. Choice items (O(single-item) captured fallback)
        P18ChoiceSeqItem[] choices =
        [
            new P18ChoiceSeqItem { Value = "hello" },
            new P18ChoiceSeqItem { Value = 42 }
        ];
        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsyncEnumerable(ms, AsAsync(choices), P18SeqContext.Default, XmlAsyncSequenceMode.WrappedDocument);
            ms.Position = 0;
            List<P18ChoiceSeqItem?> actual = [];
            await foreach (P18ChoiceSeqItem? c in Serializer.DeserializeAsyncEnumerable<P18ChoiceSeqItem>(ms, P18SeqContext.Default))
                actual.Add(c);
            Assert.Equal(2, actual.Count);
            Assert.Equal("hello", actual[0]!.Value);
            Assert.Equal(42, actual[1]!.Value);
        }

        // 3. Reference preservation across items in WrappedDocument
        var shared = new P18SharedRefItem { Label = "shared" };
        P18SharedRefItem[] refItems = [shared, new P18SharedRefItem { Label = "holder", Peer = shared }, shared];
        var refOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsyncEnumerable(ms, AsAsync(refItems), XmlAsyncSequenceMode.WrappedDocument, refOpts);
            ms.Position = 0;
            List<P18SharedRefItem?> actual = [];
            await foreach (P18SharedRefItem? r in Serializer.DeserializeAsyncEnumerable<P18SharedRefItem>(ms, refOpts))
                actual.Add(r);
            Assert.Equal(3, actual.Count);
            Assert.Same(actual[0], actual[1]!.Peer);
            Assert.Same(actual[0], actual[2]);
        }
    }

    [Fact]
    public async Task Nested_IAsyncEnumerable_Supports_Contiguous_And_Rejects_Interleaved_Unwrapped_Streams()
    {
        // Contiguous multiple unwrapped IAsyncEnumerable<T> properties succeed
        const string contiguous = "<DualUnwrapped><A>1</A><A>2</A><B>x</B><B>y</B></DualUnwrapped>";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(contiguous)))
        {
            P18DualUnwrappedAsyncBatch? batch = await Serializer.DeserializeAsync<P18DualUnwrappedAsyncBatch>(ms, P18SeqContext.Default);
            Assert.NotNull(batch);
            List<int> first = [];
            await foreach (int v in batch!.First!) first.Add(v);
            List<string> second = [];
            await foreach (string v in batch.Second!) second.Add(v);
            Assert.Equal([1, 2], first);
            Assert.Equal(["x", "y"], second);
        }

        // Interleaved unwrapped IAsyncEnumerable<T> properties fail with clear NotSupportedException
        const string interleaved = "<DualUnwrapped><A>1</A><B>x</B><A>2</A></DualUnwrapped>";
        using (var msRefl = new MemoryStream(Encoding.UTF8.GetBytes(interleaved)))
        {
            NotSupportedException ex = await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await Serializer.DeserializeAsync<P18DualUnwrappedAsyncBatch>(msRefl));
            Assert.Contains("Interleaved unwrapped IAsyncEnumerable<T>", ex.Message, StringComparison.Ordinal);
        }
        using (var msCtx = new MemoryStream(Encoding.UTF8.GetBytes(interleaved)))
        {
            NotSupportedException ex = await Assert.ThrowsAsync<NotSupportedException>(async () =>
                await Serializer.DeserializeAsync<P18DualUnwrappedAsyncBatch>(msCtx, P18SeqContext.Default));
            Assert.Contains("Interleaved unwrapped IAsyncEnumerable<T>", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Quotas_Truncation_MalformedTrailing_And_Cancellation_Fail_Deterministically()
    {
        // 1. FramedDocuments per-frame MaxCharactersInDocument: multiple small frames exceeding limit in aggregate succeed,
        // while a single oversized frame fails deterministically after yielding earlier frames.
        var smallLimit = new XmlSerializerOptions { MaxCharactersInDocument = 60 };
        string okFrame = "<Entry id=\"1\"><Name>short</Name></Entry>"; // 40 chars
        string bigFrame = "<Entry id=\"2\"><Name>" + new string('z', 80) + "</Name></Entry>";
        byte[] mixedFramed =
        [
            0x1E, .. Encoding.UTF8.GetBytes(okFrame),
            0x1E, .. Encoding.UTF8.GetBytes(okFrame),
            0x1E, .. Encoding.UTF8.GetBytes(bigFrame)
        ];
        using (var ms = new MemoryStream(mixedFramed))
        {
            await using IAsyncEnumerator<P18SeqEntry?> it = Serializer
                .DeserializeAsyncEnumerable<P18SeqEntry>(ms, XmlAsyncSequenceMode.FramedDocuments, smallLimit)
                .GetAsyncEnumerator();
            Assert.True(await it.MoveNextAsync());
            Assert.True(await it.MoveNextAsync());
            await Assert.ThrowsAsync<XmlProcessingException>(async () => await it.MoveNextAsync());
        }

        // 2. Malformed trailing item in FramedDocuments fails after valid item 1
        byte[] badTailFramed = [0x1E, .. Encoding.UTF8.GetBytes(okFrame), 0x1E, .. Encoding.UTF8.GetBytes("<Entry id=\"2\"><Name>cut")];
        using (var ms = new MemoryStream(badTailFramed))
        {
            await using IAsyncEnumerator<P18SeqEntry?> it = Serializer
                .DeserializeAsyncEnumerable<P18SeqEntry>(ms, XmlAsyncSequenceMode.FramedDocuments)
                .GetAsyncEnumerator();
            Assert.True(await it.MoveNextAsync());
            Assert.Equal(1, it.Current!.Id);
            await Assert.ThrowsAsync<XmlProcessingException>(async () => await it.MoveNextAsync());
        }

        // 3. Missing 0x1E prefix or empty frame (0x1E 0x1E) fails deterministically
        using (var noSep = new MemoryStream(Encoding.UTF8.GetBytes(okFrame)))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (P18SeqEntry? _ in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(noSep, XmlAsyncSequenceMode.FramedDocuments)) { }
            });
        }
        using (var emptyFrame = new MemoryStream([0x1E, 0x1E]))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (P18SeqEntry? _ in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(emptyFrame, XmlAsyncSequenceMode.FramedDocuments)) { }
            });
        }

        // 4. Truncated WrappedDocument fails after yielding item 1
        using (var trunc = new MemoryStream("<List><Item id=\"1\"><Name>ok</Name></Item><Item id=\"2\"><Name>broken"u8.ToArray()))
        {
            await using IAsyncEnumerator<P18SeqEntry?> it = Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(trunc).GetAsyncEnumerator();
            Assert.True(await it.MoveNextAsync());
            Assert.Equal(1, it.Current!.Id);
            await Assert.ThrowsAsync<XmlProcessingException>(async () => await it.MoveNextAsync());
        }

        // 5. MaxDepth enforcement in WrappedDocument
        var depth2 = new XmlSerializerOptions { MaxDepth = 2 };
        using (var deep = new MemoryStream("<List><Item id=\"1\"><Name>too-deep</Name></Item></List>"u8.ToArray()))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (P18SeqEntry? _ in Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(deep, depth2)) { }
            });
        }

        // 6. Cancellation token stops enumeration deterministically
        using var cts = new CancellationTokenSource();
        using (var ms = new MemoryStream("<List><Item id=\"1\"><Name>a</Name></Item><Item id=\"2\"><Name>b</Name></Item></List>"u8.ToArray()))
        {
            await using IAsyncEnumerator<P18SeqEntry?> it = Serializer
                .DeserializeAsyncEnumerable<P18SeqEntry>(ms, P18SeqContext.Default)
                .GetAsyncEnumerator(cts.Token);
            Assert.True(await it.MoveNextAsync());
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await it.MoveNextAsync());
        }

        // 7. Single-use enforcement & early disposal without draining tail
        using (var ms = new MemoryStream("<List><Item id=\"1\"><Name>ok</Name></Item><BROKEN"u8.ToArray()))
        {
            IAsyncEnumerable<P18SeqEntry?> seq = Serializer.DeserializeAsyncEnumerable<P18SeqEntry>(ms);
            await using (IAsyncEnumerator<P18SeqEntry?> first = seq.GetAsyncEnumerator())
            {
                Assert.True(await first.MoveNextAsync());
                Assert.Equal(1, first.Current!.Id);
            }
            Assert.Throws<InvalidOperationException>(() => seq.GetAsyncEnumerator());
        }
    }

    private static void AssertEntriesEqual(P18SeqEntry[] expected, List<P18SeqEntry?> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.NotNull(actual[i]);
            Assert.Equal(expected[i].Id, actual[i]!.Id);
            Assert.Equal(expected[i].Name, actual[i]!.Name);
            Assert.Equal(expected[i].Tags, actual[i]!.Tags);
        }
    }
}
