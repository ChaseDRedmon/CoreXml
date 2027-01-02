using System.Text;
using System.Xml.Linq;
using CoreXml.Mtom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class MtomSoapAndStreamingBase64Tests
{
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsaNs = "http://www.w3.org/2005/08/addressing";

    [TestCase("bad\rval")]
    [TestCase("bad\nval")]
    [TestCase("bad\r\nval")]
    [TestCase("bad\0val")]
    [TestCase("val\r\n")]
    [TestCase("\r\nval")]
    [TestCase("val\0")]
    public void HeaderInjection_CrLfNul_RejectedAcrossAllMimeApis(string bad)
    {
        using var wire = new MemoryStream();

        Should.Throw<ArgumentException>(() => XmlMultipartContentType.CreateBoundary(bad));
        Should.Throw<ArgumentException>(() => XmlMultipartContentType.FormatMultipartRelated(bad));
        Should.Throw<ArgumentException>(() => XmlMultipartContentType.FormatMultipartRelated("safe-b", type: bad));
        Should.Throw<ArgumentException>(() => XmlMultipartContentType.FormatMultipartRelated("safe-b", startInfo: bad));
        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.FormatMultipartRelated("safe-b", startContentId: bad));
        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.Parse($"multipart/related; boundary=\"{bad}\""));
        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.Parse($"multipart/related; boundary=\"b1\"; start=\"{bad}\""));
        Should.Throw<XmlProcessingException>(() => XmlMultipartContentType.Parse($"multipart/related; boundary=\"b1\"; start-info=\"{bad}\""));

        Should.Throw<ArgumentException>(() => new XmlMultipartWriter(wire, boundary: bad));
        using (var mw = new XmlMultipartWriter(wire, boundary: "safe-b", leaveOpen: true))
        {
            Should.Throw<ArgumentException>(() => mw.WritePart([1], bad));
            Should.Throw<XmlProcessingException>(() => mw.WritePart([1], "text/plain", contentId: bad));
            var badHeaderName = new Dictionary<string, string>(StringComparer.Ordinal) { [bad] = "ok" };
            var badHeaderValue = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Custom"] = bad };
            Should.Throw<ArgumentException>(() => mw.WritePart([1], "text/plain", additionalHeaders: badHeaderName));
            Should.Throw<ArgumentException>(() => mw.WritePart([1], "text/plain", additionalHeaders: badHeaderValue));
        }

        Should.Throw<ArgumentException>(() => new XmlMtomPackageWriter(wire, boundary: bad));
        Should.Throw<ArgumentException>(() => new XmlMtomPackageWriter(wire, startInfo: bad));
        Should.Throw<XmlProcessingException>(() => new XmlMtomPackageWriter(wire, startContentId: bad));
        Should.Throw<ArgumentException>(() => new XmlMtomPackageWriter(wire, new XmlMtomSoap12EnvelopeOptions { Action = bad }));

        using (var pkg = new XmlMtomPackageWriter(wire, boundary: "safe-mtom", leaveOpen: true))
        {
            Should.Throw<ArgumentException>(() => pkg.RegisterAttachment(new byte[] { 1, 2, 3 }, bad));
            Should.Throw<ArgumentException>(() => pkg.OpenSoap12BodyStream(new XmlMtomSoap12EnvelopeOptions { Action = bad }));
        }

        Should.Throw<XmlProcessingException>(() => XmlXopCid.NormalizeHeaderContentId(bad));
        XmlXopCid.TryNormalizeHeaderContentId(bad, out _).ShouldBeFalse();
        wire.Length.ShouldBe(0);
    }

    [Test]
    public void MultipartReader_RejectsEmbeddedNulInHeaderValue()
    {
        byte[] raw = Encoding.ASCII.GetBytes(
            "--b\r\n" +
            "Content-Type: text/plain\r\n" +
            "X-Test: ok\0evil\r\n" +
            "\r\n" +
            "hello\r\n" +
            "--b--\r\n");

        using var reader = new XmlMultipartReader(raw, "b");
        Should.Throw<XmlProcessingException>(() => reader.ReadNextSection());
    }

    [Test]
    public void OpenSoap12BodyStream_WithWsaHeadersAdditionalHeaderNamespacesAndAttachment_RoundTrips()
    {
        byte[] attachmentPayload = [0x01, 0x02, 0x03, 0xFF, 0xFE, 0xAA];
        var soapOptions = new XmlMtomSoap12EnvelopeOptions
        {
            Action = "urn:example:service/Submit?a=1&b=2",
            To = "https://service.example/endpoint?x=1&y=2",
            From = "https://client.example/source",
            MessageId = "urn:uuid:11111111-2222-3333-4444-555555555555",
            RelatesTo = "urn:uuid:aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
            ReplyTo = "http://www.w3.org/2005/08/addressing/anonymous",
            AdditionalHeaderXmlUtf8 = "<?xml version=\"1.0\" encoding=\"utf-8\"?><ext:TraceId xmlns:ext=\"urn:example:ext\">trace-42</ext:TraceId>"u8.ToArray(),
            EmitXmlDeclaration = true,
            StripBodyXmlDeclaration = true,
            EnvelopeNamespaces = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["app"] = "urn:example:app",
            },
        };

        using var wire = new MemoryStream();
        string contentTypeHeader;
        string cid;
        using (var writer = new XmlMtomPackageWriter(wire, soapOptions, boundary: "soap-bnd-1", startContentId: "<root@example>", leaveOpen: true))
        {
            contentTypeHeader = writer.ContentTypeHeader;
            writer.StartInfo.ShouldBe("application/soap+xml; action=\"urn:example:service/Submit?a=1&b=2\"");

            XmlMultipartContentType parsedCt = XmlMultipartContentType.Parse(contentTypeHeader);
            parsedCt.StartInfo.ShouldBe(writer.StartInfo);

            using (Stream bodyStream = writer.OpenSoap12BodyStream(soapOptions))
            {
                cid = writer.RegisterAttachment(attachmentPayload, "application/octet-stream");
                string bodyWithBomAndDecl = $"\uFEFF<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n  <app:Payload><app:Blob><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:{cid}\"/></app:Blob></app:Payload>";
                byte[] bodyBytes = Encoding.UTF8.GetBytes(bodyWithBomAndDecl);
                for (int i = 0; i < bodyBytes.Length; i++)
                    bodyStream.Write(bodyBytes.AsSpan(i, 1));
            }

            writer.Complete();
        }

        using var pkg = XmlMtomPackageReader.Read(wire.ToArray(), contentTypeHeader);
        pkg.StartInfo.ShouldBe("application/soap+xml; action=\"urn:example:service/Submit?a=1&b=2\"");
        string rootXml = Encoding.UTF8.GetString(pkg.RootXmlBytes.Span);
        rootXml.ShouldStartWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>");

        XDocument doc = XDocument.Parse(rootXml);
        XNamespace s = Soap12Ns;
        XNamespace wsa = WsaNs;
        XNamespace ext = "urn:example:ext";
        XNamespace app = "urn:example:app";

        doc.Root!.Name.ShouldBe(s + "Envelope");
        XElement header = doc.Root.Element(s + "Header")!;
        header.Element(wsa + "Action")!.Value.ShouldBe(soapOptions.Action);
        header.Element(wsa + "To")!.Value.ShouldBe(soapOptions.To);
        header.Element(wsa + "From")!.Element(wsa + "Address")!.Value.ShouldBe(soapOptions.From);
        header.Element(wsa + "MessageID")!.Value.ShouldBe(soapOptions.MessageId);
        header.Element(wsa + "RelatesTo")!.Value.ShouldBe(soapOptions.RelatesTo);
        header.Element(wsa + "ReplyTo")!.Element(wsa + "Address")!.Value.ShouldBe(soapOptions.ReplyTo);
        header.Element(ext + "TraceId")!.Value.ShouldBe("trace-42");

        XElement body = doc.Root.Element(s + "Body")!;
        body.Element(app + "Payload").ShouldNotBeNull();
        body.ToString().ShouldNotContain("<?xml");

        pkg.Resolver.TryReadAttachmentBytes(cid, out ReadOnlyMemory<byte> resolved).ShouldBeTrue();
        resolved.ToArray().ShouldBe(attachmentPayload);
    }

    [Test]
    public async Task OpenSoap12BodyStreamAsync_SplitWritesAndAttachment_RoundTrips()
    {
        byte[] attachmentPayload = Encoding.UTF8.GetBytes("binary-attachment-data");
        var soapOptions = new XmlMtomSoap12EnvelopeOptions
        {
            Action = "urn:example:async/Upload",
            MessageId = "urn:uuid:00000000-0000-0000-0000-000000000001",
            StripBodyXmlDeclaration = true,
        };

        using var wire = new MemoryStream();
        string contentTypeHeader;
        string cid;
        await using (var writer = new XmlMtomPackageWriter(wire, soapOptions, boundary: "soap-async-bnd", leaveOpen: true))
        {
            contentTypeHeader = writer.ContentTypeHeader;
            Stream bodyStream = await writer.OpenSoap12BodyStreamAsync(soapOptions);
            await using (bodyStream)
            {
                cid = writer.RegisterAttachment(attachmentPayload, "application/octet-stream");
                byte[] bodyBytes = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><Item xmlns=\"urn:x\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:{cid}\"/></Item>");
                for (int i = 0; i < bodyBytes.Length; i++)
                    await bodyStream.WriteAsync(bodyBytes.AsMemory(i, 1));
            }

            await writer.CompleteAsync();
        }

        using var readStream = new MemoryStream(wire.ToArray());
        await using var pkg = await XmlMtomPackageReader.ReadAsync(readStream, contentTypeHeader);
        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(pkg.RootXmlBytes.Span));
        XNamespace s = Soap12Ns;
        XNamespace wsa = WsaNs;
        doc.Root!.Element(s + "Header")!.Element(wsa + "Action")!.Value.ShouldBe("urn:example:async/Upload");
        doc.Root.Element(s + "Body")!.Element(XName.Get("Item", "urn:x")).ShouldNotBeNull();
        pkg.Resolver.TryReadAttachmentBytes(cid, out ReadOnlyMemory<byte> resolved).ShouldBeTrue();
        resolved.ToArray().ShouldBe(attachmentPayload);
    }

    [Test]
    public async Task WriteSoap12EnvelopePart_AllOverloadsAndValidation_Work()
    {
        var options = new XmlMtomSoap12EnvelopeOptions
        {
            Action = "urn:example:WritePart",
            StripBodyXmlDeclaration = true,
        };
        byte[] body = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Ping xmlns=\"urn:ping\"/>"u8.ToArray();

        // Memory sync
        using (var ms = new MemoryStream())
        {
            using var w = new XmlMtomPackageWriter(ms, options, leaveOpen: true);
            w.WriteSoap12EnvelopePart(options, body);
            w.Complete();
            using var r = XmlMtomPackageReader.Read(ms.ToArray(), w.ContentTypeHeader);
            Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldContain("<Ping xmlns=\"urn:ping\"/>");
            Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldNotContain("<?xml");
        }

        // Memory async
        using (var ms = new MemoryStream())
        {
            await using var w = new XmlMtomPackageWriter(ms, options, leaveOpen: true);
            await w.WriteSoap12EnvelopePartAsync(options, body);
            await w.CompleteAsync();
            using var r = XmlMtomPackageReader.Read(ms.ToArray(), w.ContentTypeHeader);
            Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldContain("<Ping xmlns=\"urn:ping\"/>");
        }

        // Stream sync
        using (var ms = new MemoryStream())
        {
            using var src = new MemoryStream(body);
            using var w = new XmlMtomPackageWriter(ms, options, leaveOpen: true);
            long count = w.WriteSoap12EnvelopePart(options, src);
            count.ShouldBe(body.Length);
            w.Complete();
            using var r = XmlMtomPackageReader.Read(ms.ToArray(), w.ContentTypeHeader);
            Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldContain("<Ping xmlns=\"urn:ping\"/>");
        }

        // Stream async
        using (var ms = new MemoryStream())
        {
            using var src = new MemoryStream(body);
            await using var w = new XmlMtomPackageWriter(ms, options, leaveOpen: true);
            long count = await w.WriteSoap12EnvelopePartAsync(options, src);
            count.ShouldBe(body.Length);
            await w.CompleteAsync();
            using var r = XmlMtomPackageReader.Read(ms.ToArray(), w.ContentTypeHeader);
            Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldContain("<Ping xmlns=\"urn:ping\"/>");
        }

        // StripBodyXmlDeclaration = false preserves declaration verbatim
        using (var ms = new MemoryStream())
        {
            var keepOptions = new XmlMtomSoap12EnvelopeOptions { StripBodyXmlDeclaration = false };
            using var w = new XmlMtomPackageWriter(ms, keepOptions, leaveOpen: true);
            w.WriteSoap12EnvelopePart(keepOptions, body);
            w.Complete();
            using var r = XmlMtomPackageReader.Read(ms.ToArray(), w.ContentTypeHeader);
            Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldContain("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        }

        // AdditionalHeaderXmlUtf8 attempting to close </s:Header> fails before writing
        using (var ms = new MemoryStream())
        {
            var evilOptions = new XmlMtomSoap12EnvelopeOptions
            {
                AdditionalHeaderXmlUtf8 = "</s:Header><s:Body><Injected/>"u8.ToArray(),
            };
            using var w = new XmlMtomPackageWriter(ms, leaveOpen: true);
            Should.Throw<XmlProcessingException>(() => w.OpenSoap12BodyStream(evilOptions));
            ms.Length.ShouldBe(0);
        }
    }

    [Test]
    public void OpenSoap12BodyStream_PreservesNonDeclarationXmlPrefixAndNonBomEf_AcrossOneByteWrites()
    {
        using var ms = new MemoryStream();
        string ct;
        using (var w = new XmlMtomPackageWriter(ms, leaveOpen: true))
        {
            ct = w.ContentTypeHeader;
            using (Stream body = w.OpenSoap12BodyStream(new XmlMtomSoap12EnvelopeOptions { StripBodyXmlDeclaration = true }))
            {
                byte[] piAndRoot = "<?xml-stylesheet type=\"text/xsl\" href=\"a.xsl\"?><Root/>"u8.ToArray();
                for (int i = 0; i < piAndRoot.Length; i++)
                    body.Write(piAndRoot.AsSpan(i, 1));
            }
            w.Complete();
        }

        using var r = XmlMtomPackageReader.Read(ms.ToArray(), ct);
        Encoding.UTF8.GetString(r.RootXmlBytes.Span).ShouldContain("<?xml-stylesheet type=\"text/xsl\" href=\"a.xsl\"?><Root/>");
    }

    [TestCase(null)]
    [TestCase("binary")]
    [TestCase("BINARY")]
    [TestCase("8bit")]
    [TestCase("7bit")]
    public void GetDecodedBodyStream_PassthroughEncodings_RespectMaxDecodedBytes(string? cte)
    {
        byte[] payload = Encoding.ASCII.GetBytes("0123456789");
        byte[] raw = BuildSinglePartMultipart("b", cte, payload);

        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            using Stream s = section.GetDecodedBodyStream();
            ReadAll(s).ShouldBe(payload);
        }

        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            using Stream s = section.GetDecodedBodyStream(maxDecodedBytes: payload.Length);
            ReadAll(s).ShouldBe(payload);
        }

        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            using Stream s = section.GetDecodedBodyStream(maxDecodedBytes: payload.Length - 1);
            XmlProcessingException ex = Should.Throw<XmlProcessingException>(() => ReadAll(s));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }

        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            Should.Throw<ArgumentOutOfRangeException>(() => section.GetDecodedBodyStream(maxDecodedBytes: -1));
        }
    }

    [TestCase("quoted-printable")]
    [TestCase("uuencode")]
    [TestCase("invalid")]
    public void GetDecodedBodyStream_UnsupportedEncoding_ThrowsFailClosed(string cte)
    {
        byte[] raw = BuildSinglePartMultipart("b", cte, "hello"u8.ToArray());
        using var reader = new XmlMultipartReader(raw, "b");
        XmlMultipartSection section = reader.ReadNextSection()!;
        Should.Throw<XmlProcessingException>(() => section.GetDecodedBodyStream());
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(5)]
    [TestCase(1024)]
    public async Task GetDecodedBodyStream_ValidBase64WithWhitespace_DecodesAcrossChunkSizes(int readSize)
    {
        byte[] original = new byte[101];
        for (int i = 0; i < original.Length; i++)
            original[i] = (byte)(i * 7 + 3);

        string b64 = Convert.ToBase64String(original);
        var sb = new StringBuilder();
        for (int i = 0; i < b64.Length; i++)
        {
            sb.Append(b64[i]);
            if (i % 7 == 0) sb.Append("\r\n");
            else if (i % 5 == 0) sb.Append(' ');
            else if (i % 11 == 0) sb.Append('\t');
            else if (i % 13 == 0) sb.Append('\n');
        }
        sb.Append("  \t\r\n  ");
        byte[] raw = BuildSinglePartMultipart("b", "base64", Encoding.ASCII.GetBytes(sb.ToString()));

        // Sync
        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            using Stream decoded = section.GetDecodedBodyStream(maxDecodedBytes: original.Length);
            ReadAllWithChunkSize(decoded, readSize).ShouldBe(original);
        }

        // Async
        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = (await reader.ReadNextSectionAsync())!;
            await using Stream decoded = section.GetDecodedBodyStream(maxDecodedBytes: original.Length);
            (await ReadAllAsyncWithChunkSize(decoded, readSize)).ShouldBe(original);
        }
    }

    [TestCase("AAAA==")]
    [TestCase("AA==AAAA")]
    [TestCase("AA==\r\n  AAAA")]
    [TestCase("AA==\t\nA")]
    [TestCase("AA=A")]
    [TestCase("===")]
    [TestCase("=AAA")]
    [TestCase("A===")]
    [TestCase("AB==")]
    [TestCase("AAB=")]
    [TestCase("A")]
    [TestCase("AA")]
    [TestCase("AAA")]
    [TestCase("AA=")]
    [TestCase("AA!A")]
    [TestCase("AAAA\x0B")]
    public void GetDecodedBodyStream_InvalidBase64_ThrowsXmlProcessingException(string invalidBase64)
    {
        byte[] raw = BuildSinglePartMultipart("b", "base64", Encoding.ASCII.GetBytes(invalidBase64));
        using var reader = new XmlMultipartReader(raw, "b");
        XmlMultipartSection section = reader.ReadNextSection()!;
        using Stream decoded = section.GetDecodedBodyStream();
        Should.Throw<XmlProcessingException>(() => ReadAllWithChunkSize(decoded, 1));
    }

    [Test]
    public void GetDecodedBodyStream_CrossChunkPaddingFollowedByData_ThrowsAcrossChunkedUnderlyingStream()
    {
        // "AA==" in chunk 1, then "AAAA" in chunk 2 from underlying stream.
        byte[] raw = BuildSinglePartMultipart("b", "base64", Encoding.ASCII.GetBytes("AA==\r\nAAAA"));
        using var chunked = new FixedChunkReadStream(raw, chunkSize: 1);
        using var reader = new XmlMultipartReader(chunked, "b");
        XmlMultipartSection section = reader.ReadNextSection()!;
        using Stream decoded = section.GetDecodedBodyStream();
        Should.Throw<XmlProcessingException>(() => ReadAllWithChunkSize(decoded, 1));
    }

    [Test]
    public void GetDecodedBodyStream_Base64ExactMaxDecodedBytesBoundary()
    {
        byte[] original = [10, 20, 30, 40]; // 4 bytes -> "ChQeKA=="
        byte[] raw = BuildSinglePartMultipart("b", "base64", Encoding.ASCII.GetBytes(Convert.ToBase64String(original)));

        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            using Stream decoded = section.GetDecodedBodyStream(maxDecodedBytes: original.Length);
            ReadAllWithChunkSize(decoded, 1).ShouldBe(original);
        }

        using (var reader = new XmlMultipartReader(raw, "b"))
        {
            XmlMultipartSection section = reader.ReadNextSection()!;
            using Stream decoded = section.GetDecodedBodyStream(maxDecodedBytes: original.Length - 1);
            XmlProcessingException ex = Should.Throw<XmlProcessingException>(() => ReadAllWithChunkSize(decoded, 1));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    private static byte[] BuildSinglePartMultipart(string boundary, string? contentTransferEncoding, byte[] body)
    {
        using var ms = new MemoryStream();
        var sb = new StringBuilder();
        sb.Append("--").Append(boundary).Append("\r\n");
        sb.Append("Content-Type: application/octet-stream\r\n");
        if (contentTransferEncoding is not null)
            sb.Append("Content-Transfer-Encoding: ").Append(contentTransferEncoding).Append("\r\n");
        sb.Append("\r\n");
        ms.Write(Encoding.ASCII.GetBytes(sb.ToString()));
        ms.Write(body);
        ms.Write(Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n"));
        return ms.ToArray();
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static byte[] ReadAllWithChunkSize(Stream stream, int chunkSize)
    {
        byte[] buf = new byte[chunkSize];
        using var ms = new MemoryStream();
        int read;
        while ((read = stream.Read(buf, 0, buf.Length)) > 0)
            ms.Write(buf, 0, read);
        return ms.ToArray();
    }

    [TestCase("X-Test\r: val\r\n")]
    [TestCase("X-Test: \rval\r\n")]
    [TestCase("X-Test: val\r\r\n")]
    [TestCase("X-Test: val\r\n \rcontinued\r\n")]
    public void MultipartReader_RejectsBareEdgeCarriageReturnInHeaderOrContinuation(string badHeaderLine)
    {
        byte[] raw = Encoding.ASCII.GetBytes($"--b\r\n{badHeaderLine}\r\nbody\r\n--b--\r\n");
        using var ms = new MemoryStream(raw);
        using var reader = new XmlMultipartReader(ms, "b");
        Should.Throw<XmlProcessingException>(() => reader.ReadNextSection());
    }

    [Test]
    public async Task Soap12BodyWriteStream_OversizedXmlDecl_IsNotMaskedByDispose()
    {
        byte[] oversizedDecl = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"utf-8\" {new string(' ', 520)}?><Root/>");
        using (var ms = new MemoryStream())
        {
            using var w = new XmlMtomPackageWriter(ms, leaveOpen: true);
            XmlProcessingException ex = Should.Throw<XmlProcessingException>(() =>
            {
                using Stream body = w.OpenSoap12BodyStream(new XmlMtomSoap12EnvelopeOptions { StripBodyXmlDeclaration = true });
                body.Write(oversizedDecl);
            });
            ex.Message.ShouldContain("maximum supported length");
        }

        using (var ms = new MemoryStream())
        {
            await using var w = new XmlMtomPackageWriter(ms, leaveOpen: true);
            XmlProcessingException ex = await Should.ThrowAsync<XmlProcessingException>(async () =>
            {
                await using Stream body = await w.OpenSoap12BodyStreamAsync(new XmlMtomSoap12EnvelopeOptions { StripBodyXmlDeclaration = true });
                await body.WriteAsync(oversizedDecl);
            });
            ex.Message.ShouldContain("maximum supported length");
        }
    }

    [Test]
    public void StartInfo_WithEscapedQuotesAndBackslashes_RoundTripsThroughFormatParseAndWriter()
    {
        const string startInfo = "application/soap+xml; action=\"urn:a\\\\b\"; profile=\"p\"";
        string formatted = XmlMultipartContentType.FormatMultipartRelated("safe-b", "application/xop+xml", "<root@x>", startInfo);
        XmlMultipartContentType parsed = XmlMultipartContentType.Parse(formatted);
        parsed.StartInfo.ShouldBe(startInfo);

        using var ms = new MemoryStream();
        using var w = new XmlMtomPackageWriter(ms, startInfo: startInfo, boundary: "safe-b", leaveOpen: true);
        w.StartInfo.ShouldBe(startInfo);
        XmlMultipartContentType.Parse(w.ContentTypeHeader).StartInfo.ShouldBe(startInfo);
    }

    private static async Task<byte[]> ReadAllAsyncWithChunkSize(Stream stream, int chunkSize)
    {
        byte[] buf = new byte[chunkSize];
        using var ms = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(buf.AsMemory())) > 0)
            ms.Write(buf, 0, read);
        return ms.ToArray();
    }

    private sealed class FixedChunkReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int take = Math.Min(Math.Min(count, chunkSize), data.Length - _pos);
            if (take <= 0) return 0;
            Array.Copy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }
    }
}
