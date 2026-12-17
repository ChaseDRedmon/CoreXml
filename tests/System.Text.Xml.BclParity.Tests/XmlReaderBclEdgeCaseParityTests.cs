using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Xml;
using Xunit;

namespace SystemTextXml.BclParity.Tests;

/// <summary>
/// Differential reader/writer quirk tests modeled on classic dotnet/runtime System.Xml.RW.XmlReader.Tests:
/// interleaved comments/CDATA/PIs, xml:space scoping, split UTF-8 surrogates, ReadValueChunk,
/// entity/char references, namespace undeclaration, and writer Reset lifecycle.
/// </summary>
public sealed class XmlReaderBclEdgeCaseParityTests
{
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

    private sealed class ShortReadStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;
        public bool WasDisposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, maxChunk), data.Length - _pos);
            if (n <= 0) return 0;
            Buffer.BlockCopy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed record ReaderEvent(string NodeType, string Name, string Ns, string Value, int Depth, bool IsEmpty);

    private static List<ReaderEvent> DrainBcl(string xml)
    {
        var events = new List<ReaderEvent>();
        using var sr = new StringReader(xml);
        using var xr = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = false, IgnoreProcessingInstructions = false, IgnoreWhitespace = false });
        while (xr.Read())
        {
            events.Add(new ReaderEvent(xr.NodeType.ToString(), xr.LocalName, xr.NamespaceURI, xr.Value, xr.Depth, xr.IsEmptyElement));
        }
        return events;
    }

    private static List<ReaderEvent> DrainCoreReaderStream(byte[] utf8, int chunkSize = 0)
    {
        var events = new List<ReaderEvent>();
        var opts = new XmlSerializerOptions();
        using Stream stream = chunkSize > 0 ? new ShortReadStream(utf8, chunkSize) : new MemoryStream(utf8, writable: false);
        using CoreXmlReader reader = opts.CreateReader(stream);
        while (reader.Read())
        {
            events.Add(new ReaderEvent(reader.NodeType.ToString(), reader.LocalName, reader.NamespaceURI, reader.Value, reader.Depth, reader.IsEmptyElement));
        }
        return events;
    }

    private static List<ReaderEvent> DrainCoreReaderText(string xml)
    {
        var events = new List<ReaderEvent>();
        var opts = new XmlSerializerOptions();
        using var sr = new StringReader(xml);
        using CoreXmlReader reader = opts.CreateReader(sr);
        while (reader.Read())
        {
            events.Add(new ReaderEvent(reader.NodeType.ToString(), reader.LocalName, reader.NamespaceURI, reader.Value, reader.Depth, reader.IsEmptyElement));
        }
        return events;
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-8\"?><!--prolog--><?pi1 d1?><r a='1' b=\"2\"><!--mid-->hi<![CDATA[<raw>&amp;]]>end<?pi2?></r><!--epilog-->")]
    [InlineData("<root xmlns=\"urn:a\" xmlns:p=\"urn:p\"><p:child xmlns=\"\" p:x=\"1\"><inner/></p:child></root>")]
    [InlineData("<r xml:space=\"preserve\">  \t\n  <c xml:space=\"default\">   </c>  </r>")]
    [InlineData("<r><![CDATA[]]><![CDATA[part1]]><![CDATA[part2]]></r>")]
    [InlineData("<r>&#65;&#x42;&#x00000043;&#x1F600;&lt;&gt;&amp;&apos;&quot;</r>")]
    [InlineData("<r>\r\nline1\rline2\nline3</r>")]
    public void CoreXmlReader_StreamShortReadAndTextReader_MatchBclXmlReaderEvents(string xml)
    {
        List<ReaderEvent> bcl = DrainBcl(xml);
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);
        List<ReaderEvent> stxStream = DrainCoreReaderStream(utf8);
        List<ReaderEvent> stxShortRead = DrainCoreReaderStream(utf8, chunkSize: 1);
        List<ReaderEvent> stxText = DrainCoreReaderText(xml);

        Assert.Equal(bcl, stxStream);
        Assert.Equal(bcl, stxShortRead);
        Assert.Equal(bcl, stxText);
    }

    [Fact]
    public void CoreXmlReader_ReadValueChunk_MatchesFullTextAcrossSurrogateBoundaries()
    {
        string text = "prefix-" + string.Concat(Enumerable.Repeat("Ω😀𐐷", 128)) + "-suffix";
        string xml = $"<root>{text}</root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        using var ms = new ShortReadStream(utf8, maxChunk: 3);
        using CoreXmlReader reader = new XmlSerializerOptions().CreateReader(ms);

        Assert.True(reader.CanReadValueChunk);
        while (reader.Read() && reader.NodeType != CoreXmlNodeType.Text)
        {
        }

        Assert.Equal(CoreXmlNodeType.Text, reader.NodeType);
        var sb = new StringBuilder();
        char[] chunk = new char[7]; // Deliberately odd small buffer to split surrogate pairs cleanly
        int read;
        while ((read = reader.ReadValueChunk(chunk, 0, chunk.Length)) > 0)
            sb.Append(chunk, 0, read);

        Assert.Equal(text, sb.ToString());
    }

    [Fact]
    public void Utf8XmlReader_OneByteSequenceSegments_MatchContiguousSpanOnSurrogatesEntitiesAndCdata()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!--c--><a:root xmlns:a=\"urn:a\" attr=\"&amp;&#x1F600;x\">" +
            "hello Ω 😀 𐐷 <![CDATA[literal <tag> &amp;]]><?pi val?><empty/>" +
            "</a:root>";
        byte[] utf8 = Encoding.UTF8.GetBytes(xml);

        // Build 1-byte multi-segment ReadOnlySequence<byte> with interleaved empty segments.
        var first = new ByteSegment(utf8.AsMemory(0, 1));
        ByteSegment last = first;
        for (int i = 1; i < utf8.Length; i++)
        {
            last = last.Append(ReadOnlyMemory<byte>.Empty);
            last = last.Append(utf8.AsMemory(i, 1));
        }
        var seq = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);

        var spanTokens = new List<(XmlTokenType, string, string)>();
        var rSpan = new Utf8XmlReader(utf8);
        while (rSpan.Read())
            spanTokens.Add((rSpan.TokenType, rSpan.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction ? rSpan.GetName() : "", rSpan.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement ? "" : rSpan.GetString()));

        var seqTokens = new List<(XmlTokenType, string, string)>();
        var rSeq = new Utf8XmlReader(seq);
        while (rSeq.Read())
            seqTokens.Add((rSeq.TokenType, rSeq.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement or XmlTokenType.Attribute or XmlTokenType.ProcessingInstruction ? rSeq.GetName() : "", rSeq.TokenType is XmlTokenType.StartElement or XmlTokenType.EndElement ? "" : rSeq.GetString()));

        Assert.Equal(spanTokens, seqTokens);
    }

    [Fact]
    public void CoreXmlReader_LeavesBorrowedStreamAndTextReaderOpenOnDispose()
    {
        byte[] utf8 = Encoding.UTF8.GetBytes("<r>ok</r>");
        using var stream = new ShortReadStream(utf8, maxChunk: 2);
        using (CoreXmlReader r = new XmlSerializerOptions().CreateReader(stream))
        {
            while (r.Read()) { }
        }
        Assert.False(stream.WasDisposed);

        bool textReaderDisposed = false;
        using var tr = new TrackingStringReader("<r>ok</r>", () => textReaderDisposed = true);
        using (CoreXmlReader r = new XmlSerializerOptions().CreateReader(tr))
        {
            while (r.Read()) { }
        }
        Assert.False(textReaderDisposed);
    }

    [Fact]
    public void Utf8XmlWriter_Reset_ClearsNamespacesAndEditionStateAcrossDocuments()
    {
        var buf1 = new ArrayBufferWriter<byte>();
        var buf2 = new ArrayBufferWriter<byte>();

        using var writer = new Utf8XmlWriter(buf1, new XmlWriterOptions { NamespaceMode = true, XmlEdition = Xml10Edition.Fifth });
        writer.StartElement("a:root");
        writer.Attribute("xmlns:a", "urn:first");
        writer.Text("doc1");
        writer.EndElement();
        writer.Complete();

        writer.Reset(buf2, new XmlWriterOptions { NamespaceMode = true, XmlEdition = Xml10Edition.Fourth });
        writer.StartElement("root");
        writer.Text("doc2");
        writer.EndElement();
        writer.Complete();

        string xml1 = Encoding.UTF8.GetString(buf1.WrittenSpan);
        string xml2 = Encoding.UTF8.GetString(buf2.WrittenSpan);
        Assert.Contains("xmlns:a=\"urn:first\"", xml1, StringComparison.Ordinal);
        Assert.DoesNotContain("urn:first", xml2, StringComparison.Ordinal);
        Assert.Equal("<root>doc2</root>", xml2);
    }

    private sealed class TrackingStringReader(string s, Action onDispose) : StringReader(s)
    {
        protected override void Dispose(bool disposing)
        {
            onDispose();
            base.Dispose(disposing);
        }
    }
}
