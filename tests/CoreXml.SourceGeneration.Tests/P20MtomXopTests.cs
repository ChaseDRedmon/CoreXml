using System.Security.Cryptography;
using System.Text;
using CoreXml;
using CoreXml.Mtom;
using CoreXml.Serialization;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[XmlRoot("Document", Namespace = "urn:ihe:iti:xds-b:2007")]
public sealed class P20XdsDocument
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlText]
    public Stream? Content { get; set; }
}

[XmlRoot("DocumentBytes", Namespace = "urn:ihe:iti:xds-b:2007")]
public sealed class P20XdsDocumentBytes
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlText]
    public byte[]? Content { get; set; }
}

[XmlRoot("ProvideDocumentRequest", Namespace = "urn:ihe:iti:xds-b:2007")]
public sealed class P20MtomRequest
{
    public string? SubmissionId { get; set; }
    public byte[]? SmallThumbnail { get; set; }
    public byte[]? LargeBinary { get; set; }
    public ReadOnlyMemory<byte> ExtraPayload { get; set; }
    public Stream? AttachmentStream { get; set; }
    public P20XdsDocument? XdsDocument { get; set; }
    public P20XdsDocumentBytes? XdsDocumentBytes { get; set; }
}

[XmlRoot("BadStreamAttr")]
public sealed class P20BadStreamAttr
{
    [XmlAttribute("data")]
    public Stream? Data { get; set; }
}

[XmlSerializable(typeof(P20MtomRequest))]
[XmlSerializable(typeof(P20XdsDocument))]
[XmlSerializable(typeof(P20XdsDocumentBytes))]
public partial class P20MtomGenContext : XmlSerializerContext;

public sealed class P20MtomXopTests
{
    private static byte[] MakeDeterministicBytes(int length, byte seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
            data[i] = unchecked((byte)((i * 31 + seed) & 0xFF));
        return data;
    }

    [Test]
    public void Mtom_threshold_externalizes_large_binary_and_inlines_small_binary()
    {
        byte[] small = MakeDeterministicBytes(64, 1);
        byte[] large = MakeDeterministicBytes(2048, 2);
        byte[] extra = MakeDeterministicBytes(1500, 3);
        byte[] streamed = MakeDeterministicBytes(4096, 4);
        byte[] xdsDocBytes = MakeDeterministicBytes(3000, 5);
        byte[] xdsBytesProp = MakeDeterministicBytes(2500, 6);

        var req = new P20MtomRequest
        {
            SubmissionId = "SUB-001",
            SmallThumbnail = small,
            LargeBinary = large,
            ExtraPayload = extra,
            AttachmentStream = new MemoryStream(streamed, writable: false),
            XdsDocument = new P20XdsDocument { Id = "urn:uuid:doc-1", Content = new MemoryStream(xdsDocBytes, writable: false) },
            XdsDocumentBytes = new P20XdsDocumentBytes { Id = "urn:uuid:doc-2", Content = xdsBytesProp }
        };

        using var wire = new MemoryStream();
        string contentType = XmlMtomSerializer.Serialize(wire, req);

        contentType.ShouldStartWith("multipart/related;",Shouldly.Case.Sensitive);
        contentType.ShouldContain("application/xop+xml",Shouldly.Case.Sensitive);

        wire.Position = 0;
        using XmlMtomDeserializationResult<P20MtomRequest> result = XmlMtomSerializer.Deserialize<P20MtomRequest>(wire, contentType);
        P20MtomRequest back = result.Value.ShouldBeOfType<P20MtomRequest>();

        // 5 attachments: LargeBinary, ExtraPayload, AttachmentStream, XdsDocument.Content, XdsDocumentBytes.Content (SmallThumbnail stayed inline!)
        result.Package.AttachmentContentIds.Count.ShouldBe(5);
        string rootXml = Encoding.UTF8.GetString(result.Package.RootXmlBytes.Span);
        rootXml.ShouldContain("<xop:Include",Shouldly.Case.Sensitive);
        rootXml.ShouldContain(Convert.ToBase64String(small),Shouldly.Case.Sensitive);
        rootXml.ShouldNotContain(Convert.ToBase64String(large),Shouldly.Case.Sensitive);

        back.SubmissionId.ShouldBe("SUB-001");
        back.SmallThumbnail.ShouldBe(small);
        back.LargeBinary.ShouldBe(large);
        back.ExtraPayload.ToArray().ShouldBe(extra);

        using var ms1 = new MemoryStream();
        back.AttachmentStream!.CopyTo(ms1);
        ms1.ToArray().ShouldBe(streamed);

        back.XdsDocument!.Id.ShouldBe("urn:uuid:doc-1");
        using var ms2 = new MemoryStream();
        back.XdsDocument.Content!.CopyTo(ms2);
        ms2.ToArray().ShouldBe(xdsDocBytes);

        back.XdsDocumentBytes!.Id.ShouldBe("urn:uuid:doc-2");
        back.XdsDocumentBytes.Content.ShouldBe(xdsBytesProp);
    }

    [Test]
    public async Task Large_10MiB_streaming_attachment_spills_to_temp_file_and_round_trips_async_with_source_gen()
    {
        const int payloadSize = 10 * 1024 * 1024 + 137; // > 10 MiB, unaligned to 3
        byte[] payload = MakeDeterministicBytes(payloadSize, 42);
        byte[] expectedHash = SHA256.HashData(payload);

        var limits = new XmlXopLimits
        {
            MaxInMemoryPartBytes = 64 * 1024, // Force temp-file spill!
            MaxPartBytes = 32 * 1024 * 1024,
            MaxTotalAttachmentBytes = 64 * 1024 * 1024
        };

        var req = new P20MtomRequest
        {
            SubmissionId = "ITI-41-10MIB",
            XdsDocument = new P20XdsDocument
            {
                Id = "urn:uuid:ccda-10mib",
                Content = new MemoryStream(payload, writable: false)
            }
        };

        using var wire = new MemoryStream();
        string contentType = await XmlMtomSerializer.SerializeAsync(wire, req, P20MtomGenContext.Default, limits);
        (wire.Length > payloadSize).ShouldBeTrue();
        (wire.Length < payloadSize + 16 * 1024).ShouldBeTrue(); // Raw binary, NOT +33% base64 bloat!

        wire.Position = 0;
        await using XmlMtomDeserializationResult<P20MtomRequest> res =
            await XmlMtomSerializer.DeserializeAsync<P20MtomRequest>(wire, contentType, P20MtomGenContext.Default, limits);

        res.Value.ShouldNotBeNull();
        res.Value!.SubmissionId.ShouldBe("ITI-41-10MIB");
        res.Value.XdsDocument!.Id.ShouldBe("urn:uuid:ccda-10mib");
        res.Value.XdsDocument.Content!.Length.ShouldBe(payloadSize);

        // Confirm it actually spilled to disk (not in-memory bytes)
        string cid = res.Package.AttachmentContentIds.ShouldHaveSingleItem();
        res.Package.Resolver.TryReadAttachmentBytes(cid, out _).ShouldBeFalse();

        byte[] actualHash = await SHA256.HashDataAsync(res.Value.XdsDocument.Content);
        actualHash.ShouldBe(expectedHash);
    }

    [Test]
    public void One_byte_chunked_stream_reads_MIME_boundaries_without_corruption()
    {
        byte[] bin = MakeDeterministicBytes(2000, 9);
        var req = new P20MtomRequest
        {
            SubmissionId = "ONE-BYTE",
            LargeBinary = bin
        };

        using var wire = new MemoryStream();
        string ct = XmlMtomSerializer.Serialize(wire, req);
        using var oneByteStream = new OneByteReadStream(wire.ToArray());
        using XmlMtomDeserializationResult<P20MtomRequest> res = XmlMtomSerializer.Deserialize<P20MtomRequest>(oneByteStream, ct);
        res.Value!.SubmissionId.ShouldBe("ONE-BYTE");
        res.Value.LargeBinary.ShouldBe(bin);
    }

    [Test]
    public async Task One_byte_chunked_stream_and_folded_headers_work_async()
    {
        const string ct = "multipart/related; type=\"application/xop+xml\"; start=\"<root@h>\"; boundary=\"b1\"";
        const string foldedPkg =
            "--b1\r\n" +
            "Content-ID: <root@h>\r\n" +
            "Content-Type: application/xop+xml;\r\n" +
            " charset=utf-8;\r\n" +
            " type=\"application/xml\"\r\n" +
            "\r\n" +
            "<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\">\n  <LargeBinary xmlns=\"\">\n    <xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:att1@h\" />\n  </LargeBinary>\n</ProvideDocumentRequest>\r\n" +
            "--b1\r\n" +
            "Content-ID: <att1@h>\r\n" +
            "Content-Transfer-Encoding: binary\r\n" +
            "\r\n" +
            "HELLO-MTOM\r\n" +
            "--b1--\r\n";

        using var oneByte = new OneByteReadStream(Encoding.ASCII.GetBytes(foldedPkg));
        await using XmlMtomDeserializationResult<P20MtomRequest> res =
            await XmlMtomSerializer.DeserializeAsync<P20MtomRequest>(oneByte, ct);
        res.Value!.LargeBinary.ShouldBe(Encoding.ASCII.GetBytes("HELLO-MTOM"));
    }

    [Test]
    public void Plain_xml_fallback_serializes_and_deserializes_Stream_property_as_inline_base64()
    {
        byte[] payload = MakeDeterministicBytes(5000, 17);
        var doc = new P20XdsDocument { Id = "plain-1", Content = new MemoryStream(payload, writable: false) };

        string xml = StxSerializer.Serialize(doc, P20MtomGenContext.Default);
        xml.ShouldNotContain("xop:Include",Shouldly.Case.Sensitive);
        xml.ShouldContain(Convert.ToBase64String(payload),Shouldly.Case.Sensitive);

        P20XdsDocument back = StxSerializer.Deserialize<P20XdsDocument>(xml, P20MtomGenContext.Default)!;
        back.Id.ShouldBe("plain-1");
        using var ms = new MemoryStream();
        back.Content!.CopyTo(ms);
        ms.ToArray().ShouldBe(payload);
    }
    [TestCase("http://evil.example/ssrf")]
    [TestCase("https://evil.example/ssrf")]
    [TestCase("file:///etc/passwd")]
    [TestCase("../traversal")]
    [TestCase("cid:bad%00null@host")]
    [TestCase("cid:bad%0D%0Aheader@host")]
    [TestCase("cid:bad..traversal@host")]
    [TestCase("cid:malformed%ZZ@host")]
    [TestCase("")]
    public void Security_rejects_malicious_or_malformed_xop_Include_href(string badHref)
    {
        var resolver = new XmlInMemoryXopResolver();
        resolver.AddAttachment("good@host", new byte[] { 1, 2, 3 });
        var opts = new XmlSerializerOptions { XopResolver = resolver };

        string xml = $"<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\"><LargeBinary xmlns=\"\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"{badHref}\" /></LargeBinary></ProvideDocumentRequest>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P20MtomRequest>(xml, opts));
    }

    [Test]
    public void Security_rejects_xop_Include_without_resolver_or_missing_cid_or_mixed_base64()
    {
        const string validXopXml =
            "<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\">" +
            "<LargeBinary xmlns=\"\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:missing@host\" /></LargeBinary>" +
            "</ProvideDocumentRequest>";

        // Fail closed when no XopResolver is configured
        Should.Throw<Exception>(() => StxSerializer.Deserialize<P20MtomRequest>(validXopXml));

        // Fail closed when CID is missing in resolver
        var resolver = new XmlInMemoryXopResolver();
        var opts = new XmlSerializerOptions { XopResolver = resolver };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P20MtomRequest>(validXopXml, opts));

        // Reject mixing inline base64 with <xop:Include>
        resolver.AddAttachment("ok@host", new byte[] { 1, 2, 3, 4 });
        const string mixedXml =
            "<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\">" +
            "<LargeBinary xmlns=\"\">AAAA<xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:ok@host\" /></LargeBinary>" +
            "</ProvideDocumentRequest>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P20MtomRequest>(mixedXml, opts));
    }

    [Test]
    public void Security_enforces_duplicate_cid_truncated_package_and_quotas()
    {
        const string boundary = "b1";
        const string ct = "multipart/related; type=\"application/xop+xml\"; start=\"<root@h>\"; boundary=\"b1\"";

        // Duplicate Content-ID
        const string dupPkg =
            "--b1\r\nContent-ID: <root@h>\r\nContent-Type: application/xop+xml\r\n\r\n<Root/>\r\n" +
            "--b1\r\nContent-ID: <dup@h>\r\nContent-Transfer-Encoding: binary\r\n\r\nABC\r\n" +
            "--b1\r\nContent-ID: <dup@h>\r\nContent-Transfer-Encoding: binary\r\n\r\nDEF\r\n" +
            "--b1--\r\n";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(dupPkg)), ct));

        // Truncated (no closing --b1--)
        const string truncPkg =
            "--b1\r\nContent-ID: <root@h>\r\nContent-Type: application/xop+xml\r\n\r\n<Root/>\r\n";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(truncPkg)), ct));

        // MaxPartBytes quota exceeded
        const string bigPartPkg =
            "--b1\r\nContent-ID: <root@h>\r\nContent-Type: application/xop+xml\r\n\r\n<Root/>\r\n" +
            "--b1\r\nContent-ID: <a1@h>\r\nContent-Transfer-Encoding: binary\r\n\r\n0123456789ABCDEF\r\n" +
            "--b1--\r\n";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(
                new MemoryStream(Encoding.ASCII.GetBytes(bigPartPkg)),
                ct,
                new XmlXopLimits { MaxPartBytes = 8 }));

        // MaxParts quota exceeded
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(
                new MemoryStream(Encoding.ASCII.GetBytes(bigPartPkg)),
                ct,
                new XmlXopLimits { MaxParts = 1 }));

        // Reject Stream mapped to [XmlAttribute]
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
            StxSerializer.Serialize(new P20BadStreamAttr { Data = new MemoryStream() }));
        _ = boundary;
    }

    private sealed class OneByteReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length || count == 0) return 0;
            buffer[offset] = data[_pos++];
            return 1;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Test]
    public void XmlXopCid_PublicApi_RoundTripsAndRejectsUnsafeInputs()
    {
        XmlXopCid.NormalizeHeaderContentId(" <part1@example.org> ").ShouldBe("part1@example.org");
        XmlXopCid.TryNormalizeHeaderContentId("<part1@example.org>", out string? norm).ShouldBeTrue();
        norm.ShouldBe("part1@example.org");
        XmlXopCid.TryNormalizeHeaderContentId("../escape@example.org", out _).ShouldBeFalse();
        XmlXopCid.TryNormalizeHeaderContentId("bad\r\nid", out _).ShouldBeFalse();

        // RFC 2392 keeps '@' unescaped while percent-encoding reserved characters like '/'
        string href = XmlXopCid.FormatCidHref("part/1+a=b@example.org");
        href.ShouldBe("cid:part%2F1+a=b@example.org");
        XmlXopCid.ParseCidHref(href).ShouldBe("part/1+a=b@example.org");
        XmlXopCid.TryParseCidHref(href, out string? parsed).ShouldBeTrue();
        parsed.ShouldBe("part/1+a=b@example.org");

        XmlXopCid.TryParseCidHref("http://example.org/a", out _).ShouldBeFalse();
        XmlXopCid.TryParseCidHref("cid:bad%2", out _).ShouldBeFalse();
        XmlXopCid.TryParseCidHref("cid:a%00b", out _).ShouldBeFalse();
        XmlXopCid.TryParseCidHref("cid:a..b@example.org", out _).ShouldBeFalse();
        XmlXopCid.IsValidNormalizedContentId("ok-1@example.org".AsSpan()).ShouldBeTrue();
        XmlXopCid.IsValidNormalizedContentId("bad<id>".AsSpan()).ShouldBeFalse();
    }

    [Test]
    public async Task MtomPackageReader_ReadAsync_StreamsBase64AttachmentWithAsyncSpillToDisk()
    {
        byte[] payload = new byte[12 * 1024 + 5];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)((i * 17 + 3) & 0xFF);

        string b64 = Convert.ToBase64String(payload, Base64FormattingOptions.InsertLineBreaks);
        const string boundary = "stx-b64-spill-boundary";
        string ct = $"multipart/related; type=\"application/xop+xml\"; start=\"<root@stx>\"; start-info=\"application/soap+xml\"; boundary=\"{boundary}\"";
        string wire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; charset=UTF-8; type=\"application/soap+xml\"\r\n" +
            "Content-Transfer-Encoding: 8bit\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root><data><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:att@stx\"/></data></root>\r\n" +
            $"--{boundary}\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-Transfer-Encoding: base64\r\n" +
            "Content-ID: <att@stx>\r\n\r\n" +
            b64 + "\r\n" +
            $"--{boundary}--\r\n";

        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(wire));
        using XmlMtomPackageReader pkg = await XmlMtomPackageReader.ReadAsync(
            stream,
            ct,
            new XmlXopLimits { MaxInMemoryPartBytes = 2048, MaxPartBytes = 64 * 1024 });

        pkg.Resolver.TryReadAttachmentBytes("att@stx", out _).ShouldBeFalse();
        pkg.Resolver.TryOpenAttachment("att@stx", out Stream? attStream).ShouldBeTrue();
        await using (attStream)
        {
            using var readBack = new MemoryStream();
            await attStream.CopyToAsync(readBack);
            readBack.ToArray().ShouldBe(payload);
        }

        // Unbounded whitespace flood inside a Base64 MIME part must fail closed with MaxSizeExceeded.
        string wsFloodWire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; charset=UTF-8; type=\"application/soap+xml\"\r\n" +
            "Content-Transfer-Encoding: 8bit\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-Transfer-Encoding: base64\r\n" +
            "Content-ID: <flood@stx>\r\n\r\n" +
            new string(' ', 8192) + "\r\n" +
            $"--{boundary}--\r\n";

        var floodLimits = new XmlXopLimits { MaxPartBytes = 64, MaxTotalAttachmentBytes = 64 };
        var syncEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(wsFloodWire)), ct, floodLimits));
        syncEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);

        var asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            XmlMtomPackageReader.ReadAsync(new MemoryStream(Encoding.ASCII.GetBytes(wsFloodWire)), ct, floodLimits).AsTask());
        asyncEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
    }

    [Test]
    public async Task Issue1259_Mtom_RejectsDuplicateRootContentId_NonXmlRootContentType_And_NonUtf8RootCharset()
    {
        const string boundary = "mtom1259";
        const string ct = $"multipart/related; boundary={boundary}; type=\"application/xop+xml\"; start=\"<root@stx>\"";

        // 1. Attachment shadowing root Content-ID <root@stx>
        string dupRootCidWire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; charset=UTF-8\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "evil\r\n" +
            $"--{boundary}--\r\n";

        // 2. Non-XML Content-Type on root XOP part
        string badRootMediaWire =
            $"--{boundary}\r\n" +
            "Content-Type: image/png\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}--\r\n";

        // 3. Conflicting non-UTF-8 charset on root XOP part
        string badRootCharsetWire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; charset=utf-16le\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}--\r\n";

        // 4. Bare token parameter smuggling before charset, empty trailing charset=, and inner type="..." non-UTF-8 charset
        string smuggledBareParamCharsetWire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; foo; charset=utf-16le\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}--\r\n";

        string emptyTrailingCharsetWire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; charset=\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}--\r\n";

        string innerTypeBadCharsetWire =
            $"--{boundary}\r\n" +
            "Content-Type: application/xop+xml; type=\"application/soap+xml; charset=utf-16le\"\r\n" +
            "Content-ID: <root@stx>\r\n\r\n" +
            "<root/>\r\n" +
            $"--{boundary}--\r\n";

        foreach (string wire in new[] { dupRootCidWire, badRootMediaWire, badRootCharsetWire, smuggledBareParamCharsetWire, emptyTrailingCharsetWire, innerTypeBadCharsetWire })
        {
            byte[] bytes = Encoding.ASCII.GetBytes(wire);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlMtomPackageReader.Read(new MemoryStream(bytes), ct));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => XmlMtomPackageReader.ReadAsync(new MemoryStream(bytes), ct).AsTask());
        }
    }
}
