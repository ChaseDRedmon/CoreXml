using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

/// <summary>Independent byte-level #148 oracles for owned public processing and direct historical controls.</summary>
public sealed class Utf8BomDeclarationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    [TestCase("iso-8859-1")]
    [TestCase("latin1")]
    [TestCase("ISO_8859-1")]
    [TestCase("us-ascii")]
    [TestCase("utf-16")]
    [TestCase("utf-16BE")]
    public async Task Utf8_bom_rejects_incompatible_declaration_before_content(string encoding)
    {
        for (int route = 0; route < 4; route++)
        foreach (int chunk in new[] { 1, 2, 4096 })
        foreach (bool malformed in new[] { false, true })
        {
            // The same declaration failure must precede even deliberately invalid content.
            using var stream = new Input(Utf8(Declaration(encoding) + (malformed ? "<" : Body(route, "ok")), true), chunk, route >= 2);
            // Retire native binder/async diagnostic comparisons: all four routes now use the owned parser.
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(route, stream));
            OwnedReaderFailureAssertions.AssertParserFailure(error, ParserErrorCode.InvalidEncoding,
string.Equals(encoding, "utf-16", StringComparison.Ordinal) ? "Generic UTF-16 requires a matching byte-order mark."
                    : "XML encoding declaration contradicts the byte-order mark or signature.");
            stream.Closed.ShouldBeFalse();
            if (route >= 2) (stream.AsyncReads > 0).ShouldBeTrue();
        }
    }
    [TestCase(null)]
    [TestCase("UTF-8")]
    [TestCase("utf-8")]
    [TestCase("uTf-8")]
    public async Task Utf8_bom_controls_preserve_non_ascii_content(string? encoding)
    {
        for (int route = 0; route < 4; route++)
        {
            using var stream = new Input(Utf8((encoding is null ? "" : Declaration(encoding)) + Body(route, "éΩ"), true), 1, route >= 2);
            (await Read(route, stream)).ShouldBe("éΩ");
            stream.Closed.ShouldBeFalse();
        }
    }

    [Test]
    public void Public_reader_rejects_canonical_latin1_before_exposing_declaration()
    {
        // Valid ASCII content rules out a later decoding/content error as the cause.
        using var stream = new Input(Utf8(Declaration("iso-8859-1") + "<String>ok</String>", true), 1, false);
        using var reader = HistoricalNativeReaderFactory.CreateReader(stream, new XmlSerializerOptions());
        var error = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => reader.Read());
        error.Message.ShouldContain("UTF-8 byte order mark",Shouldly.Case.Sensitive);
        error.Message.ShouldBe(new XmlException("The XML encoding declaration conflicts with the UTF-8 byte order mark.",
            null, error.LineNumber, error.LinePosition).Message);
        reader.ReadState.ShouldBe(CoreXmlReadState.Error);
        stream.Closed.ShouldBeFalse();
    }
    [TestCase("latin1")]
    [TestCase("ISO_8859-1")]
    public async Task Supported_latin1_aliases_without_bom_preserve_content(string encoding)
    {
        for (int route = 0; route < 4; route++)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(Declaration(encoding) + Body(route, "é"));
            AssertHistoricalValue(route, bytes, "é");
            using var stream = new Input(bytes, 1, route >= 2);
            await AssertUnsupported(route, stream);
            stream.Closed.ShouldBeFalse();
        }
    }
    [TestCase("utf8")]
    [TestCase("unicode-1-1-utf-8")]
    [TestCase("x-stx-unknown-encoding")]
    public async Task Other_names_match_native_on_identical_bytes(string encoding)
    {
        for (int route = 0; route < 4; route++)
        foreach (bool bom in new[] { false, true })
        {
            byte[] bytes = Utf8(Declaration(encoding) + Body(route, "éΩ"), bom);
            string? nativeValue = null;
            var nativeError = TestRecord.Exception(() =>
            {
                using var nativeStream = new MemoryStream(bytes);
                using var native = XmlReader.Create(nativeStream, new XmlReaderSettings { XmlResolver = null });
                native.MoveToContent();
                if (route == 3) { native.ReadStartElement("List"); native.MoveToContent(); }
                nativeValue = native.ReadElementContentAsString();
            });
            // Preserve the original direct BCL oracle against the actual relocated historical factory,
            // not a reconstructed native serializer binder or asynchronous pipeline.
            using (var historicalStream = new Input(bytes, 1, false))
            {
                string? historicalValue = null;
                var historicalError = TestRecord.Exception(() => { historicalValue = ReadHistorical(route, historicalStream); });
                if (nativeError is null)
                {
                    nativeValue.ShouldBe("éΩ");
                    historicalError.ShouldBeNull();
                    historicalValue.ShouldBe(nativeValue);
                }
                else
                {
                    historicalError.ShouldNotBeNull();
                    historicalError.GetType().ShouldBe(nativeError.GetType());
                    historicalError.Message.ShouldBe(nativeError.Message);
                }
                historicalStream.Closed.ShouldBeFalse();
            }
            using var stream = new Input(bytes, 1, route >= 2);
            await AssertUnsupported(route, stream);
            stream.Closed.ShouldBeFalse();
        }
    }

    [Test]
    public async Task No_bom_latin1_and_utf16_bom_remain_encoding_aware()
    {
        for (int route = 0; route < 4; route++)
        foreach (var encoding in new Encoding[] { Encoding.Latin1, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            string name = encoding.Equals(Encoding.Latin1) ? "iso-8859-1" : "utf-16";
            byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(Declaration(name) + Body(route, "é"))).ToArray();
            AssertHistoricalValue(route, bytes, "é");
            using var stream = new Input(bytes, 1, route >= 2);
            if (encoding.Equals(Encoding.Latin1)) await AssertUnsupported(route, stream);
            else (await Read(route, stream)).ShouldBe("é");
            stream.Closed.ShouldBeFalse();
        }
    }

    [Test]
    public async Task Current_stream_position_is_the_logical_start()
    {
        for (int route = 0; route < 4; route++)
        foreach (bool incompatible in new[] { false, true })
        {
            byte[] payload = Utf8(Declaration(incompatible ? "iso-8859-1" : "utf-8") + Body(route, "é"), true);
            using var stream = new MemoryStream(new byte[] { 0, 255, 0, 255 }.Concat(payload).ToArray());
            stream.Position = 4;
            using (var historicalStream = new MemoryStream(stream.ToArray()))
            {
                historicalStream.Position = 4;
                if (incompatible)
                {
                    var historicalError = ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => ReadHistorical(route, historicalStream));
                    historicalError.Message.ShouldContain("UTF-8 byte order mark",Shouldly.Case.Sensitive);
                    historicalError.Message.ShouldBe(new XmlException("The XML encoding declaration conflicts with the UTF-8 byte order mark.",
                        null, historicalError.LineNumber, historicalError.LinePosition).Message);
                }
                else ReadHistorical(route, historicalStream).ShouldBe("é");
                historicalStream.CanRead.ShouldBeTrue();
            }
            if (incompatible)
            {
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(route, stream));
                OwnedReaderFailureAssertions.AssertParserFailure(error, ParserErrorCode.InvalidEncoding,
                    "XML encoding declaration contradicts the byte-order mark or signature.");
            }
            else (await Read(route, stream)).ShouldBe("é");
            stream.CanRead.ShouldBeTrue();
        }
    }

    [Test]
    public async Task Interior_bom_is_content_not_an_encoding_signal()
    {
        for (int route = 0; route < 4; route++)
        {
            // UTF8 bytes EF BB BF inside Latin1 content represent three ordinary characters.
            string text = Declaration("iso-8859-1") + Body(route, "ï»¿");
            byte[] bytes = Encoding.Latin1.GetBytes(text);
            AssertHistoricalValue(route, bytes, "ï»¿");
            using var stream = new Input(bytes, 1, route >= 2);
            await AssertUnsupported(route, stream);
            stream.Closed.ShouldBeFalse();
        }
    }

    [Test]
    public void TextReader_has_no_observable_byte_order_mark_or_original_encoding()
    {
        string xml = Declaration("iso-8859-1") + "<String>éΩ</String>";
        using var text = new StringReader(xml);
        using (var reader = new XmlSerializerOptions().CreateReader(text))
        {
            reader.MoveToContent();
            reader.ReadElementContentAsString().ShouldBe("éΩ");
            reader.Read().ShouldBeFalse();
        }
        text.Peek().ShouldBe(-1); // Reader disposal must not close borrowed decoded input.
        XmlSerializer.Deserialize<string>(xml).ShouldBe("éΩ");
    }
    [TestCase(2)]
    [TestCase(3)]
    public async Task Prefix_reads_propagate_transport_fault_and_cancellation_without_closing(int route)
    {
        var fault = new IOException("BOM prefix read failed");
        using (var stream = new Input(Utf8(Declaration("utf-8") + Body(route, "ok"), true), 1, true) { FaultAt = 2, Fault = fault })
        {
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Read(route, stream))).ShouldBeSameAs(fault);
            stream.Closed.ShouldBeFalse();
            (stream.AsyncReads > 0).ShouldBeTrue();
        }
        using var cts = new CancellationTokenSource();
        using var canceled = new Input(Utf8(Declaration("utf-8") + Body(route, "ok"), true), 1, true)
        { FaultAt = 2, Cancel = cts };
        await Should.ThrowAsync<OperationCanceledException>(() => Read(route, canceled, cts.Token));
        canceled.LastToken.IsCancellationRequested.ShouldBeTrue();
        canceled.Closed.ShouldBeFalse();
        (canceled.AsyncReads > 0).ShouldBeTrue();
    }
    [TestCase(2)]
    [TestCase(3)]
    public async Task Prefix_reads_reject_negative_transport_count_without_closing(int route)
    {
        using var stream = new Input(Utf8(Declaration("utf-8") + Body(route, "ok"), true), 1, true)
        { FaultAt = 2, InvalidCount = true };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => Read(route, stream));
        stream.Closed.ShouldBeFalse();
        (stream.AsyncReads > 0).ShouldBeTrue();
    }

    private static string Declaration(string encoding) => $"<?xml version='1.0' encoding='{encoding}'?>";
    private static string Body(int route, string value) => route == 3 ? $"<List><Item>{value}</Item></List>" : $"<String>{value}</String>";
    private static byte[] Utf8(string xml, bool bom) => (bom ? new byte[] { 0xef, 0xbb, 0xbf } : Array.Empty<byte>()).Concat(Encoding.UTF8.GetBytes(xml)).ToArray();

    private static void AssertHistoricalValue(int route, byte[] bytes, string expected)
    {
        // Each old decoding positive gets identical bytes on fresh synchronous borrowed input.
        using var stream = new Input(bytes, 1, false);
        ReadHistorical(route, stream).ShouldBe(expected);
        stream.Closed.ShouldBeFalse();
    }

    private static string ReadHistorical(int route, Stream stream)
    {
        using var reader = HistoricalNativeReaderFactory.CreateReader(stream, new XmlSerializerOptions());
        reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
        reader.LocalName.ShouldBe(route == 3 ? "List" : "String");
        reader.NamespaceURI.ShouldBe(string.Empty);
        if (route == 3)
        {
            reader.ReadStartElement("List");
            reader.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            reader.LocalName.ShouldBe("Item");
            reader.NamespaceURI.ShouldBe(string.Empty);
        }
        string value = reader.ReadElementContentAsString();
        if (route == 3)
        {
            reader.NodeType.ShouldBe(CoreXmlNodeType.EndElement);
            reader.LocalName.ShouldBe("List");
            reader.NamespaceURI.ShouldBe(string.Empty);
            reader.ReadEndElement();
        }
        reader.Read().ShouldBeFalse();
        reader.EOF.ShouldBeTrue();
        return value;
    }

    private static async Task AssertUnsupported(int route, Stream stream)
    {
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Read(route, stream));
        OwnedReaderFailureAssertions.AssertOwnedFailure(error, ParserErrorCode.UnsupportedEncoding);
    }

    private static async Task<string?> Read(int route, Stream stream, CancellationToken token = default)
    {
        // Await settlement before callers dispose input; synchronous hangs need the external host bound.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Limit);
        token = deadline.Token;
        var options = new XmlSerializerOptions();
        switch (route)
        {
            case 0:
                using (var reader = options.CreateReader(stream))
                {
                    reader.MoveToContent();
                    string value = reader.ReadElementContentAsString();
                    reader.Read().ShouldBeFalse();
                    return value;
                }
            case 1: return XmlSerializer.Deserialize<string>(stream, options);
            case 2: return await XmlSerializer.DeserializeAsync<string>(stream, options, token);
            default:
                await using (var iterator = XmlSerializer.DeserializeAsyncEnumerable<string>(stream, options, token).GetAsyncEnumerator(CancellationToken.None))
                {
                    (await iterator.MoveNextAsync()).ShouldBeTrue();
                    string? value = iterator.Current;
                    (await iterator.MoveNextAsync()).ShouldBeFalse();
                    return value;
                }
        }
    }

    private sealed class Input(byte[] bytes, int chunk, bool asyncOnly) : Stream
    {
        private int offset;
        public bool Closed;
        public int AsyncReads;
        public int FaultAt = -1;
        public Exception? Fault;
        public bool InvalidCount;
        public CancellationTokenSource? Cancel;
        public CancellationToken LastToken { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int start, int count)
        {
            if (asyncOnly) throw new InvalidOperationException("Synchronous fallback");
            return Copy(buffer.AsSpan(start, count));
        }
        private int Copy(Span<byte> target)
        {
            int count = Math.Min(Math.Min(chunk, target.Length), bytes.Length - offset);
            bytes.AsSpan(offset, count).CopyTo(target);
            offset += count;
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int start, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(start, count), token).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            AsyncReads++;
            LastToken = token;
            // Exercise suspension without queueing a scheduler turn for every fixture byte.
            if (AsyncReads == 1) await Task.Yield();
            if (offset == FaultAt)
            {
                if (Fault is not null) throw Fault;
                if (InvalidCount) return -1;
                Cancel?.Cancel();
            }
            token.ThrowIfCancellationRequested();
            return Copy(buffer.Span);
        }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
