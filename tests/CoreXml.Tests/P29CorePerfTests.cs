using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Dom;
using CoreXml.Mtom;
using CoreXml.Nodes;
using CoreXml.Serialization;
using CoreXml.XInclude;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[XmlRoot("Flat")]
public sealed class P29FlatItem
{
    public int Id { get; set; }
    public bool Active { get; set; }
    public double Score { get; set; }
    public string Name { get; set; } = string.Empty;
}

[XmlRoot("ScalarCollections")]
public sealed class P29ScalarCollections
{
    public int[] IntArray { get; set; } = [];
    public List<int> IntList { get; set; } = [];
    public double[] DoubleArray { get; set; } = [];
    public List<DateTime> DateList { get; set; } = [];
    public int?[] NullableIntArray { get; set; } = [];
}

[XmlRoot("Metrics")]
public sealed class P29MetricItem
{
    public double D { get; set; }
    public float F { get; set; }
    public DateTime Dt { get; set; }
    public DateTimeOffset Dto { get; set; }
    public TimeSpan Ts { get; set; }
}

[XmlRoot("MetricBag")]
public sealed class P29MetricBag
{
    public List<P29MetricItem> Items { get; set; } = [];
}

[XmlRoot("NsMetrics")]
public sealed class P29NsMetricItem
{
    [XmlElement("Val", Namespace = "urn:m4:test")]
    public double Val { get; set; }

    public System.Xml.XmlQualifiedName? QName { get; set; }
}

[XmlRoot("WrappedWrap", Namespace = "urn:ns:wrap")]
public sealed class P29WrappedDefaultNsModel
{
    [XmlArray("Numbers", Namespace = "urn:ns:wrap")]
    public List<int> Numbers { get; set; } = [];
}

[XmlSerializable(typeof(P29FlatItem))]
[XmlSerializable(typeof(P29MetricBag))]
public partial class P29PerfContext : XmlSerializerContext { }

[NonParallelizable]
public sealed class P29CorePerfTests
{
    private static long MeasureAllocations(Action action, int warmup = 4)
    {
        int rounds = Math.Max(warmup, 8);
        for (int i = 0; i < rounds; i++)
            action();
        long min = long.MaxValue;
        for (int sample = 0; sample < 3; sample++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            if (delta < min) min = delta;
        }
        return min;
    }

    private static async Task<long> MeasureAllocationsAsync(Func<Task> action, int warmup = 8)
    {
        int rounds = Math.Max(warmup, 8);
        for (int i = 0; i < rounds; i++)
            await action().ConfigureAwait(false);
        long min = long.MaxValue;
        for (int sample = 0; sample < 10; sample++)
        {
            int startThread = Environment.CurrentManagedThreadId;
            long beforeThread = GC.GetAllocatedBytesForCurrentThread();
            long beforeTotal = GC.GetTotalAllocatedBytes(precise: true);
            Task task = action();
            bool completedSync = task.IsCompleted;
            await task.ConfigureAwait(false);
            long delta = completedSync && Environment.CurrentManagedThreadId == startThread
                ? GC.GetAllocatedBytesForCurrentThread() - beforeThread
                : GC.GetTotalAllocatedBytes(precise: true) - beforeTotal;
            if (delta < min) min = delta;
        }
        return min;
    }

    [Test]
    public void Utf8XmlWriter_NamespaceMode_StartElementAndAttributeUtf8_Allocations()
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        byte[] root = "root"u8.ToArray();
        byte[] xmlns = "xmlns"u8.ToArray();
        byte[] ns = "urn:test"u8.ToArray();
        byte[] item = "item"u8.ToArray();
        byte[] attrId = "id"u8.ToArray();
        byte[] attrVal = "12345"u8.ToArray();
        byte[] pAttr = "p:code"u8.ToArray();
        byte[] pXmlns = "xmlns:p"u8.ToArray();
        byte[] pNs = "urn:p"u8.ToArray();

        void Run()
        {
            buffer.Clear();
            using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });
            writer.StartElementUtf8(root);
            writer.AttributeUtf8(xmlns, ns);
            writer.AttributeUtf8(pXmlns, pNs);
            for (int i = 0; i < 50; i++)
            {
                writer.StartElementUtf8(item);
                writer.AttributeUtf8(attrId, attrVal);
                writer.AttributeUtf8(pAttr, attrVal);
                writer.EndElement();
            }
            writer.EndElement();
            writer.Complete();
        }

        long bytes = MeasureAllocations(Run);
        global::NUnit.Framework.TestContext.Out.WriteLine($"Utf8XmlWriter_NamespaceMode alloc: {bytes} B");
        Encoding.UTF8.GetString(buffer.WrittenSpan).ShouldContain("p:code=\"12345\"",Shouldly.Case.Sensitive);
        (bytes <= 4096).ShouldBeTrue($"Expected <= 4096 B, got {bytes} B");

        // Edge cases: duplicate attribute detection across UTF-8 & UTF-16, escaping, and >= 8 attribute HashSet promotion
        buffer.Clear();
        using var edgeWriter = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });
        edgeWriter.StartElementUtf8("r"u8);
        edgeWriter.AttributeUtf8("a1"u8, "v & \"q\" < 1"u8);
        edgeWriter.AttributeUtf8("a2"u8, "2"u8);
        edgeWriter.AttributeUtf8("a3"u8, "3"u8);
        edgeWriter.AttributeUtf8("a4"u8, "4"u8);
        edgeWriter.AttributeUtf8("a5"u8, "5"u8);
        edgeWriter.AttributeUtf8("a6"u8, "6"u8);
        edgeWriter.AttributeUtf8("a7"u8, "7"u8);
        edgeWriter.AttributeUtf8("a8"u8, "8"u8);
        edgeWriter.AttributeUtf8("a9"u8, "9"u8);
        edgeWriter.StartElementUtf8("child"u8);
        edgeWriter.EndElement();
        edgeWriter.EndElement();
        edgeWriter.Complete();
        Encoding.UTF8.GetString(buffer.WrittenSpan).ShouldContain("a1=\"v &amp; &quot;q&quot; &lt; 1\"",Shouldly.Case.Sensitive);

        buffer.Clear();
        using var dupWriter = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });
        dupWriter.StartElementUtf8("r"u8);
        dupWriter.AttributeUtf8("a1"u8, "1"u8);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => dupWriter.Attribute("a1", "dup"));
    }

    [Test]
    public void ReflectionFastPath_NonStringScalarCollections_RoundTrips()
    {
        var model = new P29ScalarCollections
        {
            IntArray = [1, 2, 3, 4, 5, 6, 7, 8],
            IntList = [10, 20, 30, 40, 50],
            DoubleArray = [1.5, -2.25, 3.75],
            DateList = [new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc)],
            NullableIntArray = [7, null, 9]
        };

        var buffer = new ArrayBufferWriter<byte>(4096);
        byte[] bytes = [];
        P29ScalarCollections? roundTripped = null;

        long writeBytes = MeasureAllocations(() =>
        {
            buffer.Clear();
            XmlSerializer.Serialize(buffer, model);
        }, warmup: 3);
        bytes = buffer.WrittenSpan.ToArray();

        long readBytes = MeasureAllocations(() =>
        {
            roundTripped = XmlSerializer.Deserialize<P29ScalarCollections>(bytes);
        }, warmup: 3);

        global::NUnit.Framework.TestContext.Out.WriteLine($"ReflectionFast scalar write alloc: {writeBytes} B, read alloc: {readBytes} B");
        roundTripped.ShouldNotBeNull();
        roundTripped.IntArray.ShouldBe(model.IntArray);
        roundTripped.IntList.ShouldBe(model.IntList);
        roundTripped.DoubleArray.ShouldBe(model.DoubleArray);
        roundTripped.DateList.ShouldBe(model.DateList);
        roundTripped.NullableIntArray.ShouldBe(model.NullableIntArray);
        (writeBytes <= 256).ShouldBeTrue($"Expected scalar collection write <= 256 B, got {writeBytes} B");
        (readBytes <= 2048).ShouldBeTrue($"Expected scalar collection read <= 2048 B, got {readBytes} B");

        // CoreWriter indented path + IBufferWriter serializer path
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        byte[] indentedBytes = XmlSerializer.SerializeToUtf8Bytes(model, indentedOpts);
        var indentedRoundTrip = XmlSerializer.Deserialize<P29ScalarCollections>(indentedBytes, indentedOpts);
        indentedRoundTrip!.IntArray.ShouldBe(model.IntArray);
        indentedRoundTrip.NullableIntArray.ShouldBe(model.NullableIntArray);
    }

    [Test]
    public async Task AsyncWrite_AsyncSequenceWrite_AsyncStreamWrite_And_AsyncRead_Allocations()
    {
        var flat = new P29FlatItem { Id = 42, Active = true, Score = 12.5, Name = "alpha" };
        using var stream = new MemoryStream(1024);

        long flatWriteAlloc = await MeasureAllocationsAsync(async () =>
        {
            stream.Position = 0;
            stream.SetLength(0);
            await XmlSerializer.SerializeAsync(stream, flat);
        });

        using var nonMemoryStream = new NonMemoryWriteStream(stream);
        long contextNonMemoryWriteAlloc = await MeasureAllocationsAsync(async () =>
        {
            stream.Position = 0;
            stream.SetLength(0);
            await XmlSerializer.SerializeAsync(nonMemoryStream, flat, P29PerfContext.Default);
        });

        static async IAsyncEnumerable<P29FlatItem> Sequence([EnumeratorCancellation] CancellationToken ct = default)
        {
            var item = new P29FlatItem { Id = 1, Active = true, Score = 1.5, Name = "item" };
            for (int i = 0; i < 20; i++)
            {
                ct.ThrowIfCancellationRequested();
                yield return item;
            }
            await Task.CompletedTask;
        }

        long seqAlloc = await MeasureAllocationsAsync(async () =>
        {
            stream.Position = 0;
            stream.SetLength(0);
            await XmlSerializer.SerializeAsyncEnumerable(stream, Sequence(), XmlAsyncSequenceMode.FramedDocuments);
        });

        var bag = new P29MetricBag();
        for (int i = 0; i < 20; i++)
        {
            bag.Items.Add(new P29MetricItem
            {
                D = 12.345 + i,
                F = 6.5f + i,
                Dt = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc),
                Dto = new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)),
                Ts = TimeSpan.FromMinutes(95)
            });
        }
        long contextBagNonMemoryWriteAlloc = await MeasureAllocationsAsync(async () =>
        {
            stream.Position = 0;
            stream.SetLength(0);
            await XmlSerializer.SerializeAsync(nonMemoryStream, bag, P29PerfContext.Default);
        });
        byte[] bagBytes = XmlSerializer.SerializeToUtf8Bytes(bag, P29PerfContext.Default);
        P29MetricBag? readBag = null;

        long asyncReadBagAlloc = await MeasureAllocationsAsync(async () =>
        {
            using var ms = new MemoryStream(bagBytes, writable: false);
            readBag = await XmlSerializer.DeserializeAsync<P29MetricBag>(ms);
        });

        byte[] scalarXml = "<Int32 xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\">     </Int32>"u8.ToArray();
        int? scalarRead = -1;
        long asyncScalarReadAlloc = await MeasureAllocationsAsync(async () =>
        {
            using var ms = new MemoryStream(scalarXml, writable: false);
            scalarRead = await XmlSerializer.DeserializeAsync<int?>(ms);
        });

        byte[] nsXml = "<NsMetrics xmlns:n=\"urn:m4:test\"><n:Val>42.5</n:Val><QName>n:Item</QName></NsMetrics>"u8.ToArray();
        P29NsMetricItem? nsItem = null;
        long nsReadAlloc = await MeasureAllocationsAsync(async () =>
        {
            using var ms = new MemoryStream(nsXml, writable: false);
            nsItem = await XmlSerializer.DeserializeAsync<P29NsMetricItem>(ms);
        });

        global::NUnit.Framework.TestContext.Out.WriteLine($"AsyncWrite flat alloc: {flatWriteAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"AsyncStreamWrite context (non-memory Stream flat/bag) alloc: {contextNonMemoryWriteAlloc} B / {contextBagNonMemoryWriteAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"AsyncSequenceWrite (20 items) alloc: {seqAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"AsyncStreamRead MetricBag alloc: {asyncReadBagAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"AsyncRead nil scalar alloc: {asyncScalarReadAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"AsyncStreamRead NsMetric alloc: {nsReadAlloc} B");

        (readBag?.Items.Count).ShouldBe(20);
        scalarRead.ShouldBeNull();
        (nsItem?.Val).ShouldBe(42.5);
        (nsItem?.QName?.Namespace).ShouldBe("urn:m4:test");
        (contextNonMemoryWriteAlloc <= 1024).ShouldBeTrue($"Expected non-memory flat context write <= 1024 B, got {contextNonMemoryWriteAlloc} B");
        (contextBagNonMemoryWriteAlloc <= 1536).ShouldBeTrue($"Expected non-memory bag context write <= 1536 B, got {contextBagNonMemoryWriteAlloc} B");
        // Debug builds without runtime-async compile async state machines as heap-allocated classes
        // (for Edit-and-Continue), inflating per-item async sequence allocations.
        long seqBudget =
#if DEBUG
            32768;
#else
            4096;
#endif
        (seqAlloc <= seqBudget).ShouldBeTrue($"Expected framed async sequence <= {seqBudget} B, got {seqAlloc} B");
    }

    private sealed class NonMemoryWriteStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => inner.WriteAsync(buffer, cancellationToken);
    }

    [Test]
    public async Task XInclude_Allocations()
    {
        string xml = "<root><a/><b>text</b><c>more</c></root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        var opts = new XmlIncludeOptions();
        using var outMs = new MemoryStream();

        long syncDocAlloc = MeasureAllocations(() =>
        {
            using XmlDocument doc = XmlIncludeProcessor.ProcessToDocument(utf8, opts);
        });

        long asyncStreamAlloc = await MeasureAllocationsAsync(async () =>
        {
            using var inMs = new MemoryStream(utf8, writable: false);
            outMs.Position = 0;
            outMs.SetLength(0);
            await XmlIncludeProcessor.ProcessAsync(inMs, outMs, opts);
        });

        global::NUnit.Framework.TestContext.Out.WriteLine($"XInclude ProcessToDocument alloc: {syncDocAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"XInclude ProcessAsync(Stream,Stream) alloc: {asyncStreamAlloc} B");
        (outMs.Length > 0).ShouldBeTrue();
        XmlIncludeProcessor.Process(xml, opts).ShouldBe("<root><a/><b>text</b><c>more</c></root>");
        (await XmlIncludeProcessor.ProcessAsync(xml, opts)).ShouldBe("<root><a/><b>text</b><c>more</c></root>");
    }

    [Test]
    public async Task Mtom_WriteAndReadAsync_Base64_Allocations()
    {
        byte[] payload = new byte[32 * 1024];
        new Random(42).NextBytes(payload);
        string b64 = Convert.ToBase64String(payload);

        using var pkgStream = new MemoryStream();
        string contentType = string.Empty;

        long writeAlloc = MeasureAllocations(() =>
        {
            pkgStream.Position = 0;
            pkgStream.SetLength(0);
            using var writer = new XmlMtomPackageWriter(pkgStream, boundary: "test-boundary-1");
            contentType = writer.ContentTypeHeader;
            using (Stream root = writer.OpenRootXmlStream())
            {
                root.Write("<root/>"u8);
            }
            writer.RegisterAttachment(payload, "application/octet-stream");
            writer.Complete();
        });

        // Build a Base64-transfer-encoded MIME multipart package to exercise Utf8XmlBase64Decoder + XmlMultipartReader
        string b64Part =
            "--b64boundary\r\n" +
            "Content-ID: <root@example.org>\r\n" +
            "Content-Type: application/xop+xml; charset=utf-8; type=\"application/soap+xml\"\r\n" +
            "Content-Transfer-Encoding: 8bit\r\n" +
            "\r\n" +
            "<root/>\r\n" +
            "--b64boundary\r\n" +
            "Content-ID: <att@example.org>\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-Transfer-Encoding: base64\r\n" +
            "X-Extra-One: value-one\r\n" +
            "X-Extra-Two: value-two\r\n" +
            "\r\n" +
            b64 +
            "\r\n--b64boundary--\r\n";
        byte[] b64Bytes = Encoding.ASCII.GetBytes(b64Part);
        string b64Ct = "multipart/related; type=\"application/xop+xml\"; start=\"<root@example.org>\"; boundary=\"b64boundary\"";

        byte[] resolved = new byte[payload.Length];
        long readAlloc = await MeasureAllocationsAsync(async () =>
        {
            using var inMs = new MemoryStream(b64Bytes, writable: false);
            await using XmlMtomPackageReader pkg = await XmlMtomPackageReader.ReadAsync(inMs, b64Ct);
            pkg.Resolver.TryOpenAttachment("att@example.org", out Stream? attStream).ShouldBeTrue();
            using (attStream!)
            {
                await attStream.ReadExactlyAsync(resolved);
            }
        });

        global::NUnit.Framework.TestContext.Out.WriteLine($"MTOM write alloc: {writeAlloc} B");
        global::NUnit.Framework.TestContext.Out.WriteLine($"MTOM base64 readAsync alloc: {readAlloc} B");
        contentType.ShouldContain("test-boundary-1",Shouldly.Case.Sensitive);
        (writeAlloc <= 1536).ShouldBeTrue($"Expected MTOM write <= 1536 B, got {writeAlloc} B");
        (readAlloc <= 48000).ShouldBeTrue($"Expected MTOM base64 readAsync <= 48000 B, got {readAlloc} B");
    }

    [Test]
    public void Nodes_InDocumentOrder_And_SpanFallback_Allocations()
    {
        var sb = new StringBuilder("<root>");
        for (int i = 0; i < 64; i++)
            sb.Append(CultureInfo.InvariantCulture, $"<group id='{i}'><a/><b/><c/></group>");
        sb.Append("</root>");
        byte[] xmlBytes = Encoding.UTF8.GetBytes(sb.ToString());
        XmlDocumentNode doc = XmlDocumentNode.Parse(xmlBytes);
        XmlElementNode root = doc.Root!;
        var toSort = new List<XmlElementNode>();
        foreach (XmlElementNode child in root.Elements())
        {
            foreach (XmlElementNode grand in child.Elements())
                toSort.Add(grand);
        }
        toSort.Reverse();

        XmlElementNode[]? ordered = null;
        long orderAlloc = MeasureAllocations(() =>
        {
            ordered = toSort.InDocumentOrder().ToArray();
        });

        global::NUnit.Framework.TestContext.Out.WriteLine($"InDocumentOrder (192 nodes) alloc: {orderAlloc} B");
        (ordered?.Length).ShouldBe(192);
        ordered![0].LocalName.ShouldBe("a");
        ordered[^1].LocalName.ShouldBe("c");
        (orderAlloc <= 16384).ShouldBeTrue($"Expected InDocumentOrder <= 16384 B, got {orderAlloc} B");

        // Ancestor vs descendant and disjoint roots
        XmlElementNode firstGroup = root.Elements().First();
        XmlElementNode[] mixed = new[] { firstGroup.Elements().First(), root, firstGroup }.InDocumentOrder().ToArray();
        mixed[0].ShouldBeSameAs(root);
        mixed[1].ShouldBeSameAs(firstGroup);
        XmlDocumentNode otherDoc = XmlDocumentNode.Parse("<other />"u8);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => new[] { root, otherDoc.Root! }.InDocumentOrder().ToArray());
    }

    [Test]
    public void TryWriteScalarCollectionFast_DoesNotInheritDefaultElementNamespace_OnWrappedItems()
    {
        var model = new P29WrappedDefaultNsModel { Numbers = [10, 20] };
        using var ms = new MemoryStream();
        XmlSerializer.Serialize(ms, model);
        string xml = Encoding.UTF8.GetString(ms.ToArray());
        xml.ShouldContain("<Numbers><Item xmlns=\"\">10</Item><Item xmlns=\"\">20</Item></Numbers>",Shouldly.Case.Sensitive);
        var roundTrip = XmlSerializer.Deserialize<P29WrappedDefaultNsModel>(xml);
        roundTrip!.Numbers.ShouldBe([10, 20]);
    }

    [Test]
    public async Task StartStreamingToStreamAsync_Fault_DoesNotFlushRemainingPipeBytes()
    {
        var bag = new P29MetricBag();
        for (int i = 0; i < 200; i++)
        {
            bag.Items.Add(new P29MetricItem
            {
                D = 1.5 + i,
                F = 2.5f + i,
                Dt = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc),
                Dto = new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.Zero),
                Ts = TimeSpan.FromMinutes(1)
            });
        }
        using var probe = new FailOnWriteStream(failOnWriteCount: 2);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => XmlSerializer.SerializeAsync(probe, bag, P29PerfContext.Default));
        probe.WriteCalls.ShouldBe(2);
    }

    private sealed class FailOnWriteStream(int failOnWriteCount) : Stream
    {
        public int WriteCalls { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCalls++;
            if (WriteCalls >= failOnWriteCount) throw new IOException("probe write failure");
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCalls++;
            if (WriteCalls >= failOnWriteCount) return ValueTask.FromException(new IOException("probe write failure"));
            return ValueTask.CompletedTask;
        }
    }
}
