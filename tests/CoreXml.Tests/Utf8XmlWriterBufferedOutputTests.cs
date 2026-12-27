using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlWriterBufferedOutputTests
{
    private static readonly XmlEncodedText s_root = XmlEncodedText.EncodeName("root");
    private static readonly XmlEncodedText s_item = XmlEncodedText.EncodeName("item");
    private static readonly XmlEncodedText s_attrId = XmlEncodedText.EncodeName("id");
    private static readonly XmlEncodedText s_attrCode = XmlEncodedText.EncodeName("code");
    private static readonly XmlEncodedText s_attrEnc = XmlEncodedText.EncodeName("enc");
    private static readonly XmlEncodedText s_preEscAttr = XmlEncodedText.EncodeAttributeValue("a&b\"<c>");
    private static readonly XmlEncodedText s_preEscText = XmlEncodedText.EncodeText("hello <world> & Ω");
    private static readonly XmlScalarElement s_intElem = new("n");
    private static readonly XmlScalarElement s_longElem = new("l");
    private static readonly XmlScalarElement s_boolElem = new("b");
    private static readonly XmlScalarElement s_decElem = new("d");
    private static readonly XmlScalarElement s_dblElem = new("f");
    private static readonly XmlScalarElement s_guidElem = new("g");
    private static readonly XmlScalarElement s_dtElem = new("dt");
    private static readonly XmlScalarElement s_dtoElem = new("dto");
    private static readonly XmlScalarElement s_strElem = new("s");

    private static void WriteFullDocument(Utf8XmlWriter w)
    {
        var dt = new DateTime(2026, 12, 21, 14, 30, 0, DateTimeKind.Utc);
        var dto = new DateTimeOffset(2026, 12, 21, 14, 30, 0, TimeSpan.FromHours(2));
        var guid = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

        w.XmlDeclaration(includeEncoding: true, standalone: true);
        w.Comment("lead comment");
        w.ProcessingInstruction("pi-target", "data=1");
        w.StartElement(s_root);
        w.Attribute(s_attrId, "r1");
        w.Attribute(s_attrCode, s_preEscAttr);
        w.AttributeUtf8("utf8attr"u8, "val&1"u8);

        w.StartElement("child");
        w.AttributeUtf8(s_attrEnc, "ok"u8);
        w.Text("plain ascii text");
        w.EndElement();

        w.StartElementUtf8("utf8el"u8);
        w.Text(s_preEscText);
        w.EndElement();

        w.StartElement("vals");
        w.TextValue(42);
        w.TextValue(9876543210L);
        w.TextValue(true);
        w.TextValue(12.34m);
        w.TextValue(3.14159);
        w.TextValue(double.PositiveInfinity);
        w.TextValue(double.NegativeZero);
        w.TextValue(guid);
        w.TextValue(dt);
        w.TextValue(dto);
        w.EndElement();

        w.WriteScalarElement(s_intElem, -7);
        w.WriteScalarElement(s_longElem, 1234567890123L);
        w.WriteScalarElement(s_boolElem, false);
        w.WriteScalarElement(s_decElem, 99.95m);
        w.WriteScalarElement(s_dblElem, 2.5);
        w.WriteScalarElement(s_dblElem, double.NaN);
        w.WriteScalarElement(s_guidElem, guid);
        w.WriteScalarElement(s_dtElem, dt);
        w.WriteScalarElement(s_dtoElem, dto);
        w.WriteScalarElement(s_strElem, "alpha & beta"u8);

        w.StartElement("bin");
        w.Base64Value([1, 2, 3, 4, 5, 6, 7]);
        w.EndElement();

        w.StartElement("hex");
        w.BinHex([0x0A, 0xBC, 0xDE, 0xF0]);
        w.EndElement();

        w.StartElement("raw");
        w.WriteRawUtf8("<x a=\"1\">ok</x>"u8);
        w.EndElement();

        w.StartElement("cdata");
        w.CData("literal <data>");
        w.CDataSections("a]]>b");
        w.EndElement();

        w.StartElement("empty");
        w.FullEndElement();

        w.StartElement("escaped");
        w.Text(new string('A', 200) + " & " + "日本語😀" + new string(']', 2));
        w.EndElement();

        w.StartElement(s_item);
        w.EndElement();

        w.EndElement();
        w.Complete();
    }

    private static void WriteNamespaceDocument(Utf8XmlWriter w)
    {
        w.StartElement("p:root");
        w.Attribute("xmlns:p", "urn:example:p");
        w.AttributeUtf8(s_attrCode, "x&y"u8);
        w.WriteAttributeElement(XmlEncodedText.EncodeName("code"), XmlEncodedText.EncodeName("val"), "abc&1"u8);
        w.StartElement("p:child");
        w.FinishStartAttributeUtf8(XmlEncodedText.EncodeName("k"), "v"u8);
        w.Text("ns-text");
        w.EndElement();
        w.EndElement();
        w.Complete();
    }

    [Test]
    public void Buffered_and_immediate_modes_produce_identical_bytes_across_all_apis()
    {
        var immediateSink = new ArrayBufferWriter<byte>();
        var bufferedSink = new ArrayBufferWriter<byte>();

        var optsImm = new XmlWriterOptions { LexicalMode = true, BufferedOutput = false };
        var optsBuf = new XmlWriterOptions { LexicalMode = true, BufferedOutput = true };

        using (var w = new Utf8XmlWriter(immediateSink, optsImm))
            WriteFullDocument(w);
        using (var w = new Utf8XmlWriter(bufferedSink, optsBuf))
        {
            WriteFullDocument(w);
            w.BytesPending.ShouldBe(0);
            w.BytesWritten.ShouldBe(bufferedSink.WrittenCount);
        }

        bufferedSink.WrittenSpan.ToArray().ShouldBe(immediateSink.WrittenSpan.ToArray());
    }

    [Test]
    public void Buffered_mode_matches_immediate_in_namespace_fragment_xml11_and_fourth_edition()
    {
        var immNs = new ArrayBufferWriter<byte>();
        var bufNs = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(immNs, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true }))
            WriteNamespaceDocument(w);
        using (var w = new Utf8XmlWriter(bufNs, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true, BufferedOutput = true }))
            WriteNamespaceDocument(w);
        bufNs.WrittenSpan.ToArray().ShouldBe(immNs.WrittenSpan.ToArray());

        var immFrag = new ArrayBufferWriter<byte>();
        var bufFrag = new ArrayBufferWriter<byte>();
        static void WriteFrag(Utf8XmlWriter w)
        {
            w.StartElement("a"); w.Text("1"); w.EndElement();
            w.StartElement("b"); w.Text("2"); w.EndElement();
            w.Complete();
        }
        using (var w = new Utf8XmlWriter(immFrag, new XmlWriterOptions { FragmentMode = true }))
            WriteFrag(w);
        using (var w = new Utf8XmlWriter(bufFrag, new XmlWriterOptions { FragmentMode = true, BufferedOutput = true }))
            WriteFrag(w);
        bufFrag.WrittenSpan.ToArray().ShouldBe(immFrag.WrittenSpan.ToArray());

        var imm11 = new ArrayBufferWriter<byte>();
        var buf11 = new ArrayBufferWriter<byte>();
        static void Write11(Utf8XmlWriter w)
        {
            w.XmlDeclaration(includeEncoding: true, standalone: null);
            w.StartElement("r"); w.Text("ok"); w.EndElement();
            w.Complete();
        }
        using (var w = new Utf8XmlWriter(imm11, new XmlWriterOptions { LexicalMode = true, XmlVersion = XmlVersion.Xml11 }))
            Write11(w);
        using (var w = new Utf8XmlWriter(buf11, new XmlWriterOptions { LexicalMode = true, XmlVersion = XmlVersion.Xml11, BufferedOutput = true }))
            Write11(w);
        buf11.WrittenSpan.ToArray().ShouldBe(imm11.WrittenSpan.ToArray());

        var imm4e = new ArrayBufferWriter<byte>();
        var buf4e = new ArrayBufferWriter<byte>();
        static void Write4e(Utf8XmlWriter w)
        {
            w.XmlDeclaration(includeEncoding: true, standalone: false);
            w.StartElement("r"); w.WriteScalarElement(s_intElem, 12); w.EndElement();
            w.Complete();
        }
        using (var w = new Utf8XmlWriter(imm4e, new XmlWriterOptions { LexicalMode = true, XmlEdition = Xml10Edition.Fourth }))
            Write4e(w);
        using (var w = new Utf8XmlWriter(buf4e, new XmlWriterOptions { LexicalMode = true, XmlEdition = Xml10Edition.Fourth, BufferedOutput = true }))
            Write4e(w);
        buf4e.WrittenSpan.ToArray().ShouldBe(imm4e.WrittenSpan.ToArray());
    }

    [Test]
    public void Immediate_mode_retains_zero_flush_visibility_and_buffered_mode_defers_until_flush_or_complete()
    {
        var immSink = new TrackingBufferWriter(256);
        using (var w = new Utf8XmlWriter(immSink, new XmlWriterOptions { BufferedOutput = false }))
        {
            w.StartElement("root");
            (immSink.WrittenBytes > 0).ShouldBeTrue();
            w.BytesPending.ShouldBe(0);
            w.Flush(); // no-op
            w.Text("hi");
            (immSink.WrittenBytes > 5).ShouldBeTrue();
            w.EndElement();
            w.Complete();
            w.Flush(); // no-op after Complete
        }

        var bufSink = new TrackingBufferWriter(256);
        using (var w = new Utf8XmlWriter(bufSink, new XmlWriterOptions { BufferedOutput = true }))
        {
            w.StartElement("root");
            bufSink.WrittenBytes.ShouldBe(0);
            bufSink.AdvanceCalls.ShouldBe(0);
            w.BytesPending.ShouldBe(5);
            w.BytesWritten.ShouldBe(5);

            w.Text("hello");
            bufSink.WrittenBytes.ShouldBe(0);
            w.BytesPending.ShouldBe(11); // "<root>hello"

            w.Flush();
            bufSink.WrittenBytes.ShouldBe(11);
            bufSink.AdvanceCalls.ShouldBe(1);
            w.BytesPending.ShouldBe(0);

            w.EndElement();
            bufSink.WrittenBytes.ShouldBe(11);
            w.BytesPending.ShouldBe(7); // "</root>"

            w.Complete();
            bufSink.WrittenBytes.ShouldBe(18);
            bufSink.AdvanceCalls.ShouldBe(2);
            w.BytesPending.ShouldBe(0);
            w.Flush(); // no-op after Complete
            bufSink.AdvanceCalls.ShouldBe(2);
        }

        Encoding.UTF8.GetString(bufSink.ToArray()).ShouldBe("<root>hello</root>");
    }

    [Test]
    public void Small_chunks_and_non_array_memory_manager_produce_exact_output()
    {
        var expectedSink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(expectedSink, new XmlWriterOptions { LexicalMode = true }))
            WriteFullDocument(w);
        byte[] expected = expectedSink.WrittenSpan.ToArray();

        // 17-byte chunk forces frequent flushes and refills.
        var smallSink = new TrackingBufferWriter(17);
        using (var w = new Utf8XmlWriter(smallSink, new XmlWriterOptions { LexicalMode = true, BufferedOutput = true }))
            WriteFullDocument(w);
        smallSink.ToArray().ShouldBe(expected);
        (smallSink.GetMemoryCalls > 10).ShouldBeTrue();

        // Non-array MemoryManager exercises the _chunkArray == null fallback path.
        using var nonArraySink = new NonArrayBufferWriter(32);
        using (var w = new Utf8XmlWriter(nonArraySink, new XmlWriterOptions { LexicalMode = true, BufferedOutput = true }))
            WriteFullDocument(w);
        nonArraySink.ToArray().ShouldBe(expected);
    }

    [Test]
    public async Task PipeWriter_works_with_buffered_output_and_incremental_flush()
    {
        var pipe = new Pipe();
        using (var w = new Utf8XmlWriter(pipe.Writer, new XmlWriterOptions { BufferedOutput = true }))
        {
            w.StartElement("root");
            for (int i = 0; i < 50; i++)
            {
                w.StartElement("item");
                w.TextValue(i);
                w.EndElement();
                if (i == 24)
                    w.Flush();
            }
            w.EndElement();
            w.Complete();
        }
        await pipe.Writer.CompleteAsync();

        ReadResult read = await pipe.Reader.ReadAsync();
        string xml = Encoding.UTF8.GetString(read.Buffer);
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();

        xml.ShouldStartWith("<root><item>0</item>",Shouldly.Case.Sensitive);
        xml.ShouldEndWith("<item>49</item></root>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Reset_and_Dispose_discard_uncommitted_bytes_without_advancing_sink()
    {
        var sink1 = new TrackingBufferWriter(256);
        var sink2 = new TrackingBufferWriter(256);
        using var w = new Utf8XmlWriter(sink1, new XmlWriterOptions { BufferedOutput = true });

        w.StartElement("abandoned");
        (w.BytesPending > 0).ShouldBeTrue();
        sink1.WrittenBytes.ShouldBe(0);

        // Reset with same sink discards pending bytes without advancing.
        w.Reset();
        w.BytesPending.ShouldBe(0);
        sink1.WrittenBytes.ShouldBe(0);
        sink1.AdvanceCalls.ShouldBe(0);

        // Switch to immediate mode via Reset(sink2, options).
        w.Reset(sink2, new XmlWriterOptions { BufferedOutput = false });
        w.StartElement("ok");
        (sink2.WrittenBytes > 0).ShouldBeTrue();
        w.EndElement();
        w.Complete();

        // Dispose with pending buffered bytes must NOT advance sink.
        w.Reset(sink1, new XmlWriterOptions { BufferedOutput = true });
        w.StartElement("never-flushed");
        (w.BytesPending > 0).ShouldBeTrue();
        w.Dispose();
        sink1.WrittenBytes.ShouldBe(0);
        sink1.AdvanceCalls.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => w.Flush());
    }

    [Test]
    public void Reentrancy_sink_failures_and_quota_enforcement_fail_closed()
    {
        // Reentrancy inside GetMemory, Advance on Flush, AND Advance+GetMemory during RefillBufferedChunk
        var reenterSink = new ReentrantBufferWriter();
        using (var w = new Utf8XmlWriter(reenterSink, new XmlWriterOptions { BufferedOutput = true }))
        {
            reenterSink.OnGetMemory = () => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
            w.StartElement("r");
            reenterSink.OnGetMemory = null;
            reenterSink.OnAdvance = () => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
            w.EndElement();
            w.Complete();
        }

        // RefillBufferedChunk triggers both Advance (via FlushActiveChunk) and GetMemory inside one write.
        var refillSink = new ReentrantBufferWriter(chunkSize: 16);
        using (var w = new Utf8XmlWriter(refillSink, new XmlWriterOptions { BufferedOutput = true }))
        {
            w.StartElement("root"); // 5 B buffered
            refillSink.OnAdvance = () => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Text("x"));
            refillSink.OnGetMemory = () => ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.EndElement());
            w.Text("0123456789abcdef"); // forces refill (> 16 B remaining)
            refillSink.OnAdvance = null;
            refillSink.OnGetMemory = null;
            w.EndElement();
            w.Complete();
        }
        Encoding.UTF8.GetString(refillSink.ToArray()).ShouldBe("<root>0123456789abcdef</root>");

        // Advance throwing during Flush faults writer
        var throwSink = new TrackingBufferWriter(256) { ThrowOnAdvance = true };
        using (var w = new Utf8XmlWriter(throwSink, new XmlWriterOptions { BufferedOutput = true }))
        {
            w.StartElement("r");
            ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => w.Flush());
            w.BytesPending.ShouldBe(0);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Flush());
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.EndElement());
        }

        // MaxDocumentBytes enforced exactly
        var exact = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(exact, new XmlWriterOptions { BufferedOutput = true, MaxDocumentBytes = 10 }))
        {
            w.StartElement("a"); // 2 B
            w.Text("123"); // 1 (>) + 3 = 4 -> 6 B
            w.EndElement(); // 4 B -> 10 B exact
            w.Complete();
        }
        Encoding.UTF8.GetString(exact.WrittenSpan).ShouldBe("<a>123</a>");

        var over = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(over, new XmlWriterOptions { BufferedOutput = true, MaxDocumentBytes = 9 }))
        {
            w.StartElement("a");
            w.Text("123");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.EndElement());
        }
    }

    [Test]
    public async Task Utf8XmlStreamWriter_ignores_BufferedOutput_to_preserve_atomic_staging()
    {
        using var ms = new MemoryStream();
        var opts = new XmlWriterOptions { BufferedOutput = true };
        await using var sw = new Utf8XmlStreamWriter(ms, opts);
        await sw.StartElementAsync("root");
        (ms.Length > 0).ShouldBeTrue();
        await sw.TextAsync("hello");
        await sw.EndElementAsync();
        await sw.CompleteAsync();
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe("<root>hello</root>");

        ms.SetLength(0);
        sw.Reset(ms, new XmlWriterOptions { BufferedOutput = true });
        await sw.StartElementAsync("r2");
        (ms.Length > 0).ShouldBeTrue();
        await sw.EndElementAsync();
        await sw.CompleteAsync();
        Encoding.UTF8.GetString(ms.ToArray()).ShouldBe("<r2/>");
    }

    private sealed class TrackingBufferWriter(int maxChunkSize) : IBufferWriter<byte>
    {
        private readonly List<byte> _output = [];
        private byte[]? _current;

        public int WrittenBytes => _output.Count;
        public int AdvanceCalls { get; private set; }
        public int GetMemoryCalls { get; private set; }
        public bool ThrowOnAdvance { get; set; }

        public void Advance(int count)
        {
            if (ThrowOnAdvance)
                throw new IOException("sink advance failure");
            AdvanceCalls++;
            if (count > 0)
                _output.AddRange(_current.AsSpan(0, count));
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            GetMemoryCalls++;
            int len = Math.Max(sizeHint, maxChunkSize);
            _current = new byte[len];
            return _current;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        public byte[] ToArray() => _output.ToArray();
    }

    private sealed class ReentrantBufferWriter(int chunkSize = 128) : IBufferWriter<byte>
    {
        private readonly List<byte> _output = [];
        private byte[] _current = new byte[chunkSize];
        public Action? OnGetMemory { get; set; }
        public Action? OnAdvance { get; set; }

        public void Advance(int count)
        {
            OnAdvance?.Invoke();
            if (count > 0)
                _output.AddRange(_current.AsSpan(0, count));
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            OnGetMemory?.Invoke();
            int len = Math.Max(sizeHint, chunkSize);
            if (_current.Length != len)
                _current = new byte[len];
            return _current;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        public byte[] ToArray() => _output.ToArray();
    }

    private sealed unsafe class UnmanagedMemoryManager(int length) : MemoryManager<byte>
    {
        private readonly nint _ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(length);
        private bool _disposed;

        public override Span<byte> GetSpan() => new((void*)_ptr, length);
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                System.Runtime.InteropServices.Marshal.FreeHGlobal(_ptr);
            }
        }
    }

    private sealed class NonArrayBufferWriter(int maxChunkSize) : IBufferWriter<byte>, IDisposable
    {
        private readonly List<byte> _output = [];
        private UnmanagedMemoryManager? _mgr;

        public void Advance(int count)
        {
            if (count > 0 && _mgr is not null)
                _output.AddRange(_mgr.Memory.Span[..count]);
            DisposeCurrent();
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            DisposeCurrent();
            _mgr = new UnmanagedMemoryManager(Math.Max(sizeHint, maxChunkSize));
            return _mgr.Memory;
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;
        public byte[] ToArray() => _output.ToArray();

        public void Dispose() => DisposeCurrent();

        private void DisposeCurrent()
        {
            if (_mgr is not null)
            {
                ((IDisposable)_mgr).Dispose();
                _mgr = null;
            }
        }
    }
}
