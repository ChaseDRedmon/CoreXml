using System.Security.Cryptography;
using System.Text;
using CoreXml;
using CoreXml.Mtom;
using CoreXml.Serialization;
using Xunit;
using StxSerializer = CoreXml.XmlSerializer;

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

    [Fact]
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

        Assert.StartsWith("multipart/related;", contentType, StringComparison.Ordinal);
        Assert.Contains("application/xop+xml", contentType, StringComparison.Ordinal);

        wire.Position = 0;
        using XmlMtomDeserializationResult<P20MtomRequest> result = XmlMtomSerializer.Deserialize<P20MtomRequest>(wire, contentType);
        P20MtomRequest back = Assert.IsType<P20MtomRequest>(result.Value);

        // 5 attachments: LargeBinary, ExtraPayload, AttachmentStream, XdsDocument.Content, XdsDocumentBytes.Content (SmallThumbnail stayed inline!)
        Assert.Equal(5, result.Package.AttachmentContentIds.Count);
        string rootXml = Encoding.UTF8.GetString(result.Package.RootXmlBytes.Span);
        Assert.Contains("<xop:Include", rootXml, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(small), rootXml, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(large), rootXml, StringComparison.Ordinal);

        Assert.Equal("SUB-001", back.SubmissionId);
        Assert.Equal(small, back.SmallThumbnail);
        Assert.Equal(large, back.LargeBinary);
        Assert.Equal(extra, back.ExtraPayload.ToArray());

        using var ms1 = new MemoryStream();
        back.AttachmentStream!.CopyTo(ms1);
        Assert.Equal(streamed, ms1.ToArray());

        Assert.Equal("urn:uuid:doc-1", back.XdsDocument!.Id);
        using var ms2 = new MemoryStream();
        back.XdsDocument.Content!.CopyTo(ms2);
        Assert.Equal(xdsDocBytes, ms2.ToArray());

        Assert.Equal("urn:uuid:doc-2", back.XdsDocumentBytes!.Id);
        Assert.Equal(xdsBytesProp, back.XdsDocumentBytes.Content);
    }

    [Fact]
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
        Assert.True(wire.Length > payloadSize);
        Assert.True(wire.Length < payloadSize + 16 * 1024); // Raw binary, NOT +33% base64 bloat!

        wire.Position = 0;
        await using XmlMtomDeserializationResult<P20MtomRequest> res =
            await XmlMtomSerializer.DeserializeAsync<P20MtomRequest>(wire, contentType, P20MtomGenContext.Default, limits);

        Assert.NotNull(res.Value);
        Assert.Equal("ITI-41-10MIB", res.Value!.SubmissionId);
        Assert.Equal("urn:uuid:ccda-10mib", res.Value.XdsDocument!.Id);
        Assert.Equal(payloadSize, res.Value.XdsDocument.Content!.Length);

        // Confirm it actually spilled to disk (not in-memory bytes)
        string cid = Assert.Single(res.Package.AttachmentContentIds);
        Assert.False(res.Package.Resolver.TryReadAttachmentBytes(cid, out _));

        byte[] actualHash = await SHA256.HashDataAsync(res.Value.XdsDocument.Content);
        Assert.Equal(expectedHash, actualHash);
    }

    [Fact]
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
        Assert.Equal("ONE-BYTE", res.Value!.SubmissionId);
        Assert.Equal(bin, res.Value.LargeBinary);
    }

    [Fact]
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
        Assert.Equal(Encoding.ASCII.GetBytes("HELLO-MTOM"), res.Value!.LargeBinary);
    }

    [Fact]
    public void Plain_xml_fallback_serializes_and_deserializes_Stream_property_as_inline_base64()
    {
        byte[] payload = MakeDeterministicBytes(5000, 17);
        var doc = new P20XdsDocument { Id = "plain-1", Content = new MemoryStream(payload, writable: false) };

        string xml = StxSerializer.Serialize(doc, P20MtomGenContext.Default);
        Assert.DoesNotContain("xop:Include", xml, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(payload), xml, StringComparison.Ordinal);

        P20XdsDocument back = StxSerializer.Deserialize<P20XdsDocument>(xml, P20MtomGenContext.Default)!;
        Assert.Equal("plain-1", back.Id);
        using var ms = new MemoryStream();
        back.Content!.CopyTo(ms);
        Assert.Equal(payload, ms.ToArray());
    }

    [Theory]
    [InlineData("http://evil.example/ssrf")]
    [InlineData("https://evil.example/ssrf")]
    [InlineData("file:///etc/passwd")]
    [InlineData("../traversal")]
    [InlineData("cid:bad%00null@host")]
    [InlineData("cid:bad%0D%0Aheader@host")]
    [InlineData("cid:bad..traversal@host")]
    [InlineData("cid:malformed%ZZ@host")]
    [InlineData("")]
    public void Security_rejects_malicious_or_malformed_xop_Include_href(string badHref)
    {
        var resolver = new XmlInMemoryXopResolver();
        resolver.AddAttachment("good@host", new byte[] { 1, 2, 3 });
        var opts = new XmlSerializerOptions { XopResolver = resolver };

        string xml = $"<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\"><LargeBinary xmlns=\"\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"{badHref}\" /></LargeBinary></ProvideDocumentRequest>";
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<P20MtomRequest>(xml, opts));
    }

    [Fact]
    public void Security_rejects_xop_Include_without_resolver_or_missing_cid_or_mixed_base64()
    {
        const string validXopXml =
            "<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\">" +
            "<LargeBinary xmlns=\"\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:missing@host\" /></LargeBinary>" +
            "</ProvideDocumentRequest>";

        // Fail closed when no XopResolver is configured
        Assert.ThrowsAny<Exception>(() => StxSerializer.Deserialize<P20MtomRequest>(validXopXml));

        // Fail closed when CID is missing in resolver
        var resolver = new XmlInMemoryXopResolver();
        var opts = new XmlSerializerOptions { XopResolver = resolver };
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<P20MtomRequest>(validXopXml, opts));

        // Reject mixing inline base64 with <xop:Include>
        resolver.AddAttachment("ok@host", new byte[] { 1, 2, 3, 4 });
        const string mixedXml =
            "<ProvideDocumentRequest xmlns=\"urn:ihe:iti:xds-b:2007\">" +
            "<LargeBinary xmlns=\"\">AAAA<xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:ok@host\" /></LargeBinary>" +
            "</ProvideDocumentRequest>";
        Assert.Throws<XmlProcessingException>(() => StxSerializer.Deserialize<P20MtomRequest>(mixedXml, opts));
    }

    [Fact]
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
        Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(dupPkg)), ct));

        // Truncated (no closing --b1--)
        const string truncPkg =
            "--b1\r\nContent-ID: <root@h>\r\nContent-Type: application/xop+xml\r\n\r\n<Root/>\r\n";
        Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(truncPkg)), ct));

        // MaxPartBytes quota exceeded
        const string bigPartPkg =
            "--b1\r\nContent-ID: <root@h>\r\nContent-Type: application/xop+xml\r\n\r\n<Root/>\r\n" +
            "--b1\r\nContent-ID: <a1@h>\r\nContent-Transfer-Encoding: binary\r\n\r\n0123456789ABCDEF\r\n" +
            "--b1--\r\n";
        Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(
                new MemoryStream(Encoding.ASCII.GetBytes(bigPartPkg)),
                ct,
                new XmlXopLimits { MaxPartBytes = 8 }));

        // MaxParts quota exceeded
        Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(
                new MemoryStream(Encoding.ASCII.GetBytes(bigPartPkg)),
                ct,
                new XmlXopLimits { MaxParts = 1 }));

        // Reject Stream mapped to [XmlAttribute]
        Assert.Throws<NotSupportedException>(() =>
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

    [Fact]
    public void XmlXopCid_PublicApi_RoundTripsAndRejectsUnsafeInputs()
    {
        Assert.Equal("part1@example.org", XmlXopCid.NormalizeHeaderContentId(" <part1@example.org> "));
        Assert.True(XmlXopCid.TryNormalizeHeaderContentId("<part1@example.org>", out string? norm));
        Assert.Equal("part1@example.org", norm);
        Assert.False(XmlXopCid.TryNormalizeHeaderContentId("../escape@example.org", out _));
        Assert.False(XmlXopCid.TryNormalizeHeaderContentId("bad\r\nid", out _));

        // RFC 2392 keeps '@' unescaped while percent-encoding reserved characters like '/'
        string href = XmlXopCid.FormatCidHref("part/1+a=b@example.org");
        Assert.Equal("cid:part%2F1+a=b@example.org", href);
        Assert.Equal("part/1+a=b@example.org", XmlXopCid.ParseCidHref(href));
        Assert.True(XmlXopCid.TryParseCidHref(href, out string? parsed));
        Assert.Equal("part/1+a=b@example.org", parsed);

        Assert.False(XmlXopCid.TryParseCidHref("http://example.org/a", out _));
        Assert.False(XmlXopCid.TryParseCidHref("cid:bad%2", out _));
        Assert.False(XmlXopCid.TryParseCidHref("cid:a%00b", out _));
        Assert.False(XmlXopCid.TryParseCidHref("cid:a..b@example.org", out _));
        Assert.True(XmlXopCid.IsValidNormalizedContentId("ok-1@example.org".AsSpan()));
        Assert.False(XmlXopCid.IsValidNormalizedContentId("bad<id>".AsSpan()));
    }

    [Fact]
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

        Assert.False(pkg.Resolver.TryReadAttachmentBytes("att@stx", out _));
        Assert.True(pkg.Resolver.TryOpenAttachment("att@stx", out Stream? attStream));
        await using (attStream)
        {
            using var readBack = new MemoryStream();
            await attStream.CopyToAsync(readBack);
            Assert.Equal(payload, readBack.ToArray());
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
        var syncEx = Assert.Throws<XmlProcessingException>(() =>
            XmlMtomPackageReader.Read(new MemoryStream(Encoding.ASCII.GetBytes(wsFloodWire)), ct, floodLimits));
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, syncEx.FailureKind);

        var asyncEx = await Assert.ThrowsAsync<XmlProcessingException>(() =>
            XmlMtomPackageReader.ReadAsync(new MemoryStream(Encoding.ASCII.GetBytes(wsFloodWire)), ct, floodLimits).AsTask());
        Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, asyncEx.FailureKind);
    }

    [Fact]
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
            Assert.Throws<XmlProcessingException>(() => XmlMtomPackageReader.Read(new MemoryStream(bytes), ct));
            await Assert.ThrowsAsync<XmlProcessingException>(() => XmlMtomPackageReader.ReadAsync(new MemoryStream(bytes), ct).AsTask());
        }
    }
}
