using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using CoreXml.XInclude;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class P29PrimitivesTests
{
    private sealed class MultiSegmentBuffer : ReadOnlySequenceSegment<byte>
    {
        public MultiSegmentBuffer(ReadOnlyMemory<byte> memory) => Memory = memory;

        public MultiSegmentBuffer Append(ReadOnlyMemory<byte> memory)
        {
            var next = new MultiSegmentBuffer(memory)
            {
                RunningIndex = RunningIndex + Memory.Length,
            };
            Next = next;
            return next;
        }
    }

    private static ReadOnlySequence<byte> SplitIntoSegments(ReadOnlyMemory<byte> data, int segmentSize)
    {
        if (data.Length <= segmentSize)
            return new ReadOnlySequence<byte>(data);

        var first = new MultiSegmentBuffer(data[..segmentSize]);
        MultiSegmentBuffer last = first;
        int offset = segmentSize;
        while (offset < data.Length)
        {
            int len = Math.Min(segmentSize, data.Length - offset);
            last = last.Append(data.Slice(offset, len));
            offset += len;
        }
        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class NonSeekableTrackingStream : MemoryStream
    {
        public bool Disposed { get; private set; }
        public bool AsyncDisposed { get; private set; }

        public NonSeekableTrackingStream(byte[] data) : base(data) { }

        public override bool CanSeek => false;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Disposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            AsyncDisposed = true;
            return base.DisposeAsync();
        }
    }

    private sealed class SeekableTrackingStream : MemoryStream
    {
        public bool Disposed { get; private set; }
        public bool AsyncDisposed { get; private set; }

        public SeekableTrackingStream(byte[] data) : base(data) { }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Disposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            AsyncDisposed = true;
            return base.DisposeAsync();
        }
    }

    [Test]
    public void Utf8XmlReader_NameLengthAndCopyHelpers_WorkSingleAndMultiSegment_ZeroAlloc()
    {
        byte[] xml = "<ns:Envelope attr=\"1\" p:item=\"2\"><ns:Empty/></ns:Envelope>"u8.ToArray();
        ReadOnlySequence<byte> seq = SplitIntoSegments(xml, 2);

        Span<byte> buf = stackalloc byte[32];

        // Single-segment verification
        var single = new Utf8XmlReader(xml);
        single.Read().ShouldBeTrue(); // <ns:Envelope
        single.NameByteLength.ShouldBe(11);
        single.PrefixByteLength.ShouldBe(2);
        single.LocalNameByteLength.ShouldBe(8);
        single.TryCopyNameTo(buf[..10], out int written).ShouldBeFalse();
        written.ShouldBe(0);
        single.TryCopyNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("ns:Envelope");
        single.TryCopyPrefixTo(buf[..1], out written).ShouldBeFalse();
        written.ShouldBe(0);
        single.TryCopyPrefixTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("ns");
        single.TryCopyLocalNameTo(buf[..7], out written).ShouldBeFalse();
        written.ShouldBe(0);
        single.TryCopyLocalNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("Envelope");

        single.Read().ShouldBeTrue(); // attr="1"
        single.NameByteLength.ShouldBe(4);
        single.PrefixByteLength.ShouldBe(0);
        single.LocalNameByteLength.ShouldBe(4);
        single.TryCopyPrefixTo(Span<byte>.Empty, out written).ShouldBeTrue();
        written.ShouldBe(0);
        single.TryCopyLocalNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("attr");

        // Multi-segment verification
        var multi = new Utf8XmlReader(seq);
        multi.Read().ShouldBeTrue(); // <ns:Envelope
        multi.HasNameSequence.ShouldBeTrue();
        multi.NameByteLength.ShouldBe(11);
        multi.PrefixByteLength.ShouldBe(2);
        multi.LocalNameByteLength.ShouldBe(8);
        multi.TryCopyNameTo(buf[..10], out written).ShouldBeFalse();
        written.ShouldBe(0);
        multi.TryCopyNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("ns:Envelope");
        multi.TryCopyPrefixTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("ns");
        multi.TryCopyLocalNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("Envelope");

        multi.Read().ShouldBeTrue(); // attr="1"
        multi.NameByteLength.ShouldBe(4);
        multi.PrefixByteLength.ShouldBe(0);
        multi.LocalNameByteLength.ShouldBe(4);

        multi.Read().ShouldBeTrue(); // p:item="2"
        multi.NameByteLength.ShouldBe(6);
        multi.PrefixByteLength.ShouldBe(1);
        multi.LocalNameByteLength.ShouldBe(4);
        multi.TryCopyPrefixTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("p");
        multi.TryCopyLocalNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("item");

        multi.Read().ShouldBeTrue(); // <ns:Empty
        multi.Read().ShouldBeTrue(); // synthetic </ns:Empty>
        multi.TokenType.ShouldBe(XmlTokenType.EndElement);
        multi.NameByteLength.ShouldBe(8);
        multi.PrefixByteLength.ShouldBe(2);
        multi.LocalNameByteLength.ShouldBe(5);
        multi.TryCopyNameTo(buf, out written).ShouldBeTrue();
        Encoding.UTF8.GetString(buf[..written]).ShouldBe("ns:Empty");

        // Zero-alloc check across multi-segment iteration
        for (int i = 0; i < 40; i++)
        {
            var warmLoop = new Utf8XmlReader(seq);
            while (warmLoop.Read())
            {
                _ = warmLoop.NameByteLength;
                _ = warmLoop.PrefixByteLength;
                _ = warmLoop.LocalNameByteLength;
                _ = warmLoop.TryCopyNameTo(buf, out _);
                _ = warmLoop.TryCopyPrefixTo(buf, out _);
                _ = warmLoop.TryCopyLocalNameTo(buf, out _);
            }
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        var loopReader = new Utf8XmlReader(seq);
        while (loopReader.Read())
        {
            _ = loopReader.NameByteLength;
            _ = loopReader.PrefixByteLength;
            _ = loopReader.LocalNameByteLength;
            _ = loopReader.TryCopyNameTo(buf, out _);
            _ = loopReader.TryCopyPrefixTo(buf, out _);
            _ = loopReader.TryCopyLocalNameTo(buf, out _);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        allocated.ShouldBe(0);
    }

    [Test]
    public void Utf8XmlStartTag_Preconditions_And_Staging_And_ZeroAllocReuse()
    {
        using var tag = new Utf8XmlStartTag(initialByteCapacity: 512, initialAttributeCapacity: 8, zeroBuffersOnDispose: true);
        tag.ZeroBuffersOnDispose.ShouldBeTrue();
        tag.MaxBytes.ShouldBe(int.MaxValue);
        tag.HasElement.ShouldBeFalse();

        byte[] xml = "<s:Header xmlns:s=\"urn:soap\" xmlns:wsu=\"urn:wsu\" s:mustUnderstand=\"1\" wsu:Id=\"a&amp;b&#x31;\" flag=\"x\">hi</s:Header>"u8.ToArray();
        ReadOnlySequence<byte> seq = SplitIntoSegments(xml, 3);
        var reader = new Utf8XmlReader(seq);

        try { tag.SetElement(in reader); NUnit.Framework.Assert.Fail("Expected InvalidOperationException"); }
        catch (InvalidOperationException) { }

        try { tag.AddAttribute(in reader); NUnit.Framework.Assert.Fail("Expected InvalidOperationException"); }
        catch (InvalidOperationException) { }

        try { tag.TryReadStartTag(ref reader); NUnit.Framework.Assert.Fail("Expected InvalidOperationException"); }
        catch (InvalidOperationException) { }

        using var resolver = new Utf8XmlNamespaceResolver();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => tag.ResolveNamespaces(resolver));

        reader.Read().ShouldBeTrue(); // <s:Header
        try { tag.AddAttribute(in reader); NUnit.Framework.Assert.Fail("Expected InvalidOperationException"); }
        catch (InvalidOperationException) { }

        tag.TryReadStartTag(ref reader, resolver, stageNamespaceDeclarations: false, checkDuplicateExpandedAttributes: true).ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.Text);
        tag.HasElement.ShouldBeTrue();
        tag.ElementDepth.ShouldBe(1);
        tag.ElementTokenStartIndex.ShouldBe(0L);
        Encoding.UTF8.GetString(tag.ElementNameUtf8).ShouldBe("s:Header");
        Encoding.UTF8.GetString(tag.ElementPrefixUtf8).ShouldBe("s");
        Encoding.UTF8.GetString(tag.ElementLocalNameUtf8).ShouldBe("Header");
        Encoding.UTF8.GetString(tag.ElementNamespaceUriUtf8).ShouldBe("urn:soap");
        (tag.ElementTokenStartIndex + 1 + tag.ElementNameUtf8.Length).ShouldBe(9L);

        tag.AttributeCount.ShouldBe(3);
        Encoding.UTF8.GetString(tag.GetAttributeNameUtf8(0)).ShouldBe("s:mustUnderstand");
        Encoding.UTF8.GetString(tag.GetAttributePrefixUtf8(0)).ShouldBe("s");
        Encoding.UTF8.GetString(tag.GetAttributeLocalNameUtf8(0)).ShouldBe("mustUnderstand");
        Encoding.UTF8.GetString(tag.GetAttributeNamespaceUriUtf8(0)).ShouldBe("urn:soap");
        Encoding.UTF8.GetString(tag.GetAttributeValueUtf8(0)).ShouldBe("1");
        tag.GetAttributeValueIsEscaped(0).ShouldBeFalse();
        tag.GetAttributeIsNamespaceDeclaration(0).ShouldBeFalse();

        tag.GetAttributeValueIsEscaped(1).ShouldBeTrue();
        Encoding.UTF8.GetString(tag.GetAttributeValueUtf8(1)).ShouldBe("a&b1");
        tag.TryGetAttributeValue("urn:wsu"u8, "Id"u8, out ReadOnlySpan<byte> idVal).ShouldBeTrue();
        Encoding.UTF8.GetString(idVal).ShouldBe("a&b1");
        tag.TryGetAttributeValue("flag"u8, out ReadOnlySpan<byte> flagVal).ShouldBeTrue();
        Encoding.UTF8.GetString(flagVal).ShouldBe("x");
        tag.TryGetAttributeValue("urn:soap"u8, "flag"u8, out _).ShouldBeFalse();

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => tag.GetAttributeNameUtf8(-1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => tag.GetAttributeNameUtf8(3));

        // Pop scope on EndElement
        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.EndElement);
        resolver.PopScope();
        resolver.CurrentDepth.ShouldBe(0);

        // Zero-alloc reuse on single-segment buffer
        byte[] simple = "<p:Node xmlns:p=\"urn:p\" p:k=\"v\"/>"u8.ToArray();
        // Warm up resolver + tag past Tier-1 JIT threshold
        for (int i = 0; i < 40; i++)
        {
            var warm = new Utf8XmlReader(simple);
            warm.Read().ShouldBeTrue();
            tag.TryReadStartTag(ref warm, resolver).ShouldBeTrue();
            resolver.PopScope();
            tag.Clear();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            var r = new Utf8XmlReader(simple);
            r.Read();
            tag.TryReadStartTag(ref r, resolver);
            resolver.PopScope();
            tag.Clear();
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        allocated.ShouldBe(0);
    }

    [Test]
    public void Utf8XmlStartTag_Rollback_And_Quota_And_Dispose()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag(initialByteCapacity: 32, initialAttributeCapacity: 4, zeroBuffersOnDispose: true, maxBytes: 16);
        tag.MaxBytes.ShouldBe(16);

        // 1. Truncated chunk mid-tag returns false and rolls back resolver scope
        byte[] partial = "<a xmlns:p=\"urn:1\" p:x=\"1"u8.ToArray();
        var partialReader = new Utf8XmlReader(partial, isFinalBlock: false);
        partialReader.Read().ShouldBeTrue();
        tag.TryReadStartTag(ref partialReader, resolver).ShouldBeFalse();
        resolver.CurrentDepth.ShouldBe(0);
        tag.HasElement.ShouldBeFalse();

        // 2. Duplicate expanded attribute throws FormatException and rolls back resolver scope
        byte[] dupXml = "<e xmlns:a=\"urn:1\" xmlns:b=\"urn:1\" a:x=\"1\" b:x=\"2\"/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
        {
            var r = new Utf8XmlReader(dupXml);
            r.Read();
            tag.TryReadStartTag(ref r, resolver, checkDuplicateExpandedAttributes: true);
        });
        resolver.CurrentDepth.ShouldBe(0);
        tag.HasElement.ShouldBeFalse();

        // 3. Unbound prefix throws FormatException and rolls back resolver scope
        byte[] unboundXml = "<missing:e/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
        {
            var r = new Utf8XmlReader(unboundXml);
            r.Read();
            tag.TryReadStartTag(ref r, resolver);
        });
        resolver.CurrentDepth.ShouldBe(0);
        tag.HasElement.ShouldBeFalse();

        // 4. MaxBytes exceeded throws XmlProcessingException(MaxSizeExceeded) and rolls back
        byte[] bigXml = "<root attr=\"0123456789abcdef\"/>"u8.ToArray();
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader(bigXml);
            r.Read();
            tag.TryReadStartTag(ref r, resolver);
        });
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        resolver.CurrentDepth.ShouldBe(0);
        tag.HasElement.ShouldBeFalse();

        // 5. Escaped value that unescapes within MaxBytes (root=4 + a=1 + "<<"=2 => 7 <= 16; raw=13)
        byte[] escapedFits = "<root a=\"&lt;&lt;&lt;\"/>"u8.ToArray();
        var fitReader = new Utf8XmlReader(escapedFits);
        fitReader.Read().ShouldBeTrue();
        tag.TryReadStartTag(ref fitReader, resolver).ShouldBeTrue();
        Encoding.UTF8.GetString(tag.GetAttributeValueUtf8(0)).ShouldBe("<<<");
        resolver.PopScope();

        tag.Dispose();
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => tag.Clear());
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _=tag.HasElement);
    }

    [Test]
    public void L07_Utf8XmlStartTag_HugeEscapedAttribute_RejectsWithoutHugePoolRent()
    {
        // 10 MiB escaped attribute against maxBytes = 1024 must fail closed without renting 10 MiB.
        byte[] hugeXml = Encoding.UTF8.GetBytes("<r a=\"&amp;" + new string('x', 10 * 1024 * 1024) + "\"/>");
        var resolver = new Utf8XmlNamespaceResolver();
        using var tag = new Utf8XmlStartTag(maxBytes: 1024);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var reader = new Utf8XmlReader(hugeXml);
        reader.Read().ShouldBeTrue();
        XmlProcessingException? ex = null;
        try
        {
            tag.TryReadStartTag(ref reader, resolver);
        }
        catch (XmlProcessingException caught)
        {
            ex = caught;
        }
        long alloc = GC.GetAllocatedBytesForCurrentThread() - before;

        ex.ShouldNotBeNull();
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        (alloc < 1024 * 1024).ShouldBeTrue($"Huge escaped attribute allocated {alloc:N0} bytes (expected < 1 MiB)");

        // Multi-segment escaped attribute shrinking within maxBytes succeeds cleanly.
        byte[] p1 = "<r a=\"&lt;&lt;&lt;"u8.ToArray();
        byte[] p2 = "&gt;&gt;&gt;\"/>"u8.ToArray();
        var head = new TestSequenceSegment(p1, 0);
        var tail = head.Append(p2);
        var seg = new System.Buffers.ReadOnlySequence<byte>(head, 0, tail, tail.Memory.Length);
        var segReader = new Utf8XmlReader(seg, isFinalBlock: true);
        segReader.Read().ShouldBeTrue();
        tag.TryReadStartTag(ref segReader, resolver).ShouldBeTrue();
        Encoding.UTF8.GetString(tag.GetAttributeValueUtf8(0)).ShouldBe("<<<>>>");
        resolver.PopScope();
    }

    private sealed class TestSequenceSegment : ReadOnlySequenceSegment<byte>
    {
        public TestSequenceSegment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public TestSequenceSegment Append(ReadOnlyMemory<byte> next)
        {
            var seg = new TestSequenceSegment(next, RunningIndex + Memory.Length);
            Next = seg;
            return seg;
        }
    }

    [Test]
    public async Task FragmentMode_Writer_And_StreamWriter_And_InheritedNamespaces()
    {
        var writerBuf = new XmlPooledBufferWriter();
        var options = new XmlWriterOptions
        {
            NamespaceMode = true,
            LexicalMode = true,
            FragmentMode = true,
        };

        using var writer = new Utf8XmlWriter(writerBuf, options);
        writer.AddInheritedNamespace("wsu", "urn:wsu");
        writer.AddInheritedNamespaceUtf8("soap"u8, "urn:soap"u8);

        // Empty fragment completes cleanly
        writer.Complete();
        writerBuf.WrittenCount.ShouldBe(0);

        // Reset clears inherited bindings
        writer.Reset();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
        {
            writer.StartElement("wsu:Timestamp");
            writer.EndElement();
        });

        // Re-seed after Reset and emit full mixed fragment (no XML decl allowed)
        writer.Reset();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.XmlDeclaration(includeEncoding: false, standalone: null));

        writer.Reset();
        writer.AddInheritedNamespace("wsu", "urn:wsu");
        writer.AddInheritedNamespaceUtf8("soap"u8, "urn:soap"u8);
        writer.Text("lead ");
        writer.Comment("c");
        writer.ProcessingInstruction("pi", "data");
        writer.CData("raw<>");
        writer.StartElement("wsu:Timestamp");
        writer.Attribute("wsu:Id", "ts1");
        writer.WriteRawUtf8("<soap:Body>ok</soap:Body>"u8);
        writer.EndElement();
        writer.StartElement("wsu:Second");
        writer.EndElement();
        writer.TextValidatedAscii("42"u8);
        writer.Complete();

        string xml = Encoding.UTF8.GetString(writerBuf.WrittenSpan);
        xml.ShouldBe("lead <!--c--><?pi data?><![CDATA[raw<>]]><wsu:Timestamp wsu:Id=\"ts1\"><soap:Body>ok</soap:Body></wsu:Timestamp><wsu:Second/>42");

        // Cannot register inherited namespace after content started
        writer.Reset();
        writer.Text("x");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.AddInheritedNamespace("p", "urn:p"));

        // Non-namespace mode rejects AddInheritedNamespace
        writer.Reset(writerBuf, new XmlWriterOptions { NamespaceMode = false, FragmentMode = true });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.AddInheritedNamespace("p", "urn:p"));

        // Invalid prefix / reserved binding rejections
        writer.Reset(writerBuf, options);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.AddInheritedNamespace("bad:prefix", "urn:p"));
        writer.Reset(writerBuf, options);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => writer.AddInheritedNamespace("xmlns", "urn:p"));
        writer.Reset(writerBuf, options);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => writer.AddInheritedNamespace("p", ""));
        writer.Reset(writerBuf, options);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => writer.AddInheritedNamespace("xml", "urn:evil"));

        // StreamWriter parity
        using var ms = new MemoryStream();
        using var sw = new Utf8XmlStreamWriter(ms, options);
        sw.AddInheritedNamespace("p", "urn:p");
        sw.AddInheritedNamespaceUtf8("q"u8, "urn:q"u8);
        await sw.TextAsync("a");
        await sw.StartElementAsync("p:x");
        await sw.AttributeAsync("q:k", "v");
        await sw.EndElementAsync();
        await sw.StartElementAsync("p:y");
        await sw.EndElementAsync();
        await sw.CompleteAsync();
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe("a<p:x q:k=\"v\"/><p:y/>");

        // StreamWriter Reset clears inherited bindings and forwards FragmentMode
        ms.SetLength(0);
        sw.Reset(ms, options);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(async () =>
        {
            await sw.StartElementAsync("p:x");
            await sw.EndElementAsync();
        });
    }

    [Test]
    public void FragmentMode_Reader_And_RawXmlFragmentValidator()
    {
        var optsDefault = new Utf8XmlReaderOptions();
        var optsFrag = new Utf8XmlReaderOptions { FragmentMode = true };
        optsFrag.ShouldNotBe(optsDefault);
        optsFrag.GetHashCode().ShouldNotBe(optsDefault.GetHashCode());
        new Utf8XmlReaderOptions { FragmentMode = true }.ShouldBe(optsFrag);

        // Empty input valid
        var emptyReader = new Utf8XmlReader(ReadOnlySpan<byte>.Empty, isFinalBlock: true, new Utf8XmlReaderState(optsFrag));
        emptyReader.Read().ShouldBeFalse();

        // Depth-0 text, CDATA, multiple roots (single and multi-segment)
        byte[] fragBytes = "hello <![CDATA[world]]><a/><b/>  tail"u8.ToArray();
        var multi = new Utf8XmlReader(SplitIntoSegments(fragBytes, 4), isFinalBlock: true, new Utf8XmlReaderState(optsFrag));
        int count = 0;
        while (multi.Read())
            count++;
        count.ShouldBe(7); // Text, CData, Start(a), End(a), Start(b), End(b), Text

        // XML declaration rejected in fragment mode (single & multi-segment)
        byte[] xmlDeclFrag = "<?xml version=\"1.0\"?><a/>"u8.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
        {
            var r = new Utf8XmlReader(xmlDeclFrag, isFinalBlock: true, new Utf8XmlReaderState(optsFrag));
            while (r.Read()) { }
        });
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
        {
            var r = new Utf8XmlReader(SplitIntoSegments(xmlDeclFrag, 3), isFinalBlock: true, new Utf8XmlReaderState(optsFrag));
            while (r.Read()) { }
        });

        // DTD rejected in fragment mode
        var dtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<!DOCTYPE a><a/>"u8, isFinalBlock: true, new Utf8XmlReaderState(optsFrag));
            while (r.Read()) { }
        });
        dtdEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);

        // MaxDepth applies directly without wrapper inflation
        var depth1Opts = new Utf8XmlReaderOptions { FragmentMode = true, MaxDepth = 1 };
        var okDepth1 = new Utf8XmlReader("<a/><b/>"u8, isFinalBlock: true, new Utf8XmlReaderState(depth1Opts));
        while (okDepth1.Read()) { }

        var overDepth1 = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
        {
            var r = new Utf8XmlReader("<a><b/></a>"u8, isFinalBlock: true, new Utf8XmlReaderState(depth1Opts));
            while (r.Read()) { }
        });
        overDepth1.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        // RawXmlFragmentValidator via WriteRawUtf8: split ]]> detection & MaxDepth parity
        using var outBuf = new XmlPooledBufferWriter();
        using var writer = new Utf8XmlWriter(outBuf, new XmlWriterOptions { MaxDepth = 2, NamespaceMode = true, LexicalMode = true });
        writer.StartElement("r");
        writer.Attribute("xmlns:p", "urn:p");
        writer.Text("]]");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.WriteRawUtf8(">"u8));

        writer.Reset();
        writer.StartElement("r");
        writer.Attribute("xmlns:p", "urn:p");
        writer.StartElement("inner"); // depth == MaxDepth (2), remainingDepth == 0
        writer.WriteRawUtf8("text-only-allowed"u8);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.WriteRawUtf8("<child/>"u8));

        writer.Reset();
        writer.StartElement("r");
        writer.Attribute("xmlns:p", "urn:p");
        writer.WriteRawUtf8("<p:ok p:a=\"1\"/>"u8);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.WriteRawUtf8("<p:tooDeep><p:leaf/></p:tooDeep>"u8));
    }

    [Test]
    public async Task XmlPooledBufferWriter_MaxBytes_And_TryReadFrom_Contracts()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlPooledBufferWriter(16, false, 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlPooledBufferWriter(16, false, -5));

        using var writer = new XmlPooledBufferWriter(16, zeroBuffersOnDispose: true, maxBytes: 10);
        writer.MaxBytes.ShouldBe(10);

        // EnsureCapacity throws MaxSizeExceeded when exceeding MaxBytes
        var capEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.GetSpan(11));
        capEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        // Pre-existing bytes + stream boundary == MaxBytes succeeds
        writer.WritePrefix("abc"u8);
        using (var sExact = new NonSeekableTrackingStream("defghij"u8.ToArray()))
        {
            writer.TryReadFrom(sExact).ShouldBeTrue();
            Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe("abcdefghij");
        }

        // Pre-existing bytes + stream > MaxBytes resets writer and returns false
        writer.Reset();
        writer.WritePrefix("abc"u8);
        using (var sOver = new NonSeekableTrackingStream("defghijk"u8.ToArray()))
        {
            writer.TryReadFrom(sOver).ShouldBeFalse();
            writer.WrittenCount.ShouldBe(0);
        }

        // Seekable stream fast-reject resets writer and returns false
        writer.WritePrefix("abc"u8);
        using (var seekOver = new SeekableTrackingStream("defghijk"u8.ToArray()))
        {
            (await writer.TryReadFromAsync(seekOver)).ShouldBeFalse();
            writer.WrittenCount.ShouldBe(0);
        }

        // Async stream exact boundary succeeds
        writer.WritePrefix("abc"u8);
        using (var sAsyncOk = new NonSeekableTrackingStream("1234567"u8.ToArray()))
        {
            (await writer.TryReadFromAsync(sAsyncOk)).ShouldBeTrue();
            Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe("abc1234567");
        }

        // PipeReader multi-segment within MaxBytes succeeds
        writer.Reset();
        writer.WritePrefix("ab"u8);
        var pipeOk = new Pipe();
        await pipeOk.Writer.WriteAsync("1234"u8.ToArray());
        await pipeOk.Writer.FlushAsync();
        await pipeOk.Writer.WriteAsync("5678"u8.ToArray());
        await pipeOk.Writer.CompleteAsync();
        (await writer.TryReadFromAsync(pipeOk.Reader)).ShouldBeTrue();
        Encoding.UTF8.GetString(writer.WrittenSpan).ShouldBe("ab12345678");

        // PipeReader overflow resets writer and returns false
        writer.Reset();
        writer.WritePrefix("ab"u8);
        var pipeOver = new Pipe();
        await pipeOver.Writer.WriteAsync("123456789"u8.ToArray());
        await pipeOver.Writer.CompleteAsync();
        (await writer.TryReadFromAsync(pipeOver.Reader)).ShouldBeFalse();
        writer.WrittenCount.ShouldBe(0);
    }

    [Test]
    public async Task XmlPrefixedReadStream_And_XmlWhitespace_And_XIncludeCatch()
    {
        byte[] prefix = "hello "u8.ToArray();
        byte[] tail = "world!"u8.ToArray();

        // Sync + leaveOpen: true
        using var innerKeep = new SeekableTrackingStream(tail);
        using (var prefixed = new XmlPrefixedReadStream(prefix.AsMemory(), innerKeep, leaveOpen: true))
        {
            prefixed.CanRead.ShouldBeTrue();
            prefixed.CanSeek.ShouldBeFalse();
            prefixed.CanWrite.ShouldBeFalse();
            byte[] buf = new byte[4];
            int r1 = prefixed.Read(buf, 0, 4);
            Encoding.UTF8.GetString(buf, 0, r1).ShouldBe("hell");
            prefixed.ReadByte().ShouldBe((byte)'o');
            prefixed.ReadByte().ShouldBe((byte)' ');
            int r2 = prefixed.Read(buf.AsSpan());
            Encoding.UTF8.GetString(buf, 0, r2).ShouldBe("worl");
            int r3 = prefixed.Read(buf.AsSpan());
            Encoding.UTF8.GetString(buf, 0, r3).ShouldBe("d!");
            prefixed.Read(buf.AsSpan()).ShouldBe(0);
        }
        innerKeep.Disposed.ShouldBeFalse();

        // Async + byte[] ctor + leaveOpen: false + DisposeAsync
        var innerClose = new SeekableTrackingStream(tail);
        var asyncPrefixed = new XmlPrefixedReadStream(prefix, 1, 5, innerClose, leaveOpen: false);
        byte[] all = new byte[16];
        int total = 0;
        while (true)
        {
            int n = await asyncPrefixed.ReadAsync(all.AsMemory(total));
            if (n == 0) break;
            total += n;
        }
        Encoding.UTF8.GetString(all, 0, total).ShouldBe("ello world!");
        await asyncPrefixed.DisposeAsync();
        innerClose.AsyncDisposed.ShouldBeTrue();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(async () => _ = await asyncPrefixed.ReadAsync(all.AsMemory()));

        // XmlWhitespace helpers
        XmlWhitespace.IsAllXmlWhitespace(ReadOnlySpan<byte>.Empty).ShouldBeTrue();
        XmlWhitespace.IsAllXmlWhitespace(ReadOnlySpan<char>.Empty).ShouldBeTrue();
        XmlWhitespace.IsAllXmlWhitespace(" \t\r\n"u8).ShouldBeTrue();
        XmlWhitespace.IsAllXmlWhitespace(" \t\r\n".AsSpan()).ShouldBeTrue();
        XmlWhitespace.IsAllXmlWhitespace(" \t a \n"u8).ShouldBeFalse();
        XmlWhitespace.IsAllXmlWhitespace(" \t a \n".AsSpan()).ShouldBeFalse();
        "  \t\nab".AsSpan().IndexOfAnyExcept(XmlWhitespace.CharSearchValues).ShouldBe(4);
        "  \t\nab"u8.IndexOfAnyExcept(XmlWhitespace.Utf8SearchValues).ShouldBe(4);

        // XmlIncludeProcessor preserves XmlProcessingFailureKind from XmlDocument.Parse
        var depthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlIncludeProcessor.Process("<a><b><c/></b></a>", new XmlIncludeOptions { MaxElementDepth = 2 }));
        depthEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);

        var dtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlIncludeProcessor.Process("<!DOCTYPE a><a/>", new XmlIncludeOptions()));
        dtdEx.FailureKind.ShouldBe(XmlProcessingFailureKind.DtdProhibited);
    }
}

file static class BufferWriterTestExtensions
{
    public static void WritePrefix(this XmlPooledBufferWriter writer, ReadOnlySpan<byte> bytes)
    {
        Span<byte> dest = writer.GetSpan(bytes.Length);
        bytes.CopyTo(dest);
        writer.Advance(bytes.Length);
    }
}
